const GLIDE_MS = 325;
const MIN_FLING = 0.25;
const MAX_FLING = 5;
const STOP_SPEED = 0.02;

export const clamp = (value, low, high) => value < low ? low : value > high ? high : value;

const easeOut = t => 1 - (1 - t) ** 3;

function stretch(value, low, high, size) {
  if (value >= low && value <= high) return value;
  const edge = value < low ? low : high;
  const over = Math.abs(value - edge);
  const give = (1 - 1 / (over * 0.55 / size + 1)) * size;
  return value < low ? edge - give : edge + give;
}

const sameInsets = (a, b) => a.top === b.top && a.right === b.right && a.bottom === b.bottom && a.left === b.left;

export class View {
  #raw = { x: 0, y: 0, scale: 1 };
  #motion = null;
  #handle = 0;
  #returnTo = null;
  #memory = null;
  #schedule;
  #cancel;
  #now;
  #onChange;

  constructor({ onChange = () => {}, schedule, cancel, now, pixelRatio = 1 } = {}) {
    this.#onChange = onChange;
    this.#schedule = schedule ?? (callback => requestAnimationFrame(callback));
    this.#cancel = cancel ?? (handle => cancelAnimationFrame(handle));
    this.#now = now ?? (() => performance.now());
    this.pixelRatio = pixelRatio;
    this.density = 1;
    this.width = 1;
    this.height = 1;
    this.insets = { top: 0, right: 0, bottom: 0, left: 0 };
    this.frameWidth = 0;
    this.frameHeight = 0;
    this.mode = 'fit';
    this.scale = 1;
    this.x = 0;
    this.y = 0;
  }

  get ready() {
    return this.frameWidth > 0 && this.frameHeight > 0;
  }

  get zoomed() {
    return this.mode === 'free';
  }

  get moving() {
    return this.#motion?.kind === 'fling';
  }

  get inner() {
    const { top, right, bottom, left } = this.insets;
    return { x: left, y: top, width: Math.max(1, this.width - left - right), height: Math.max(1, this.height - top - bottom) };
  }

  get center() {
    const area = this.inner;
    return { x: area.x + area.width / 2, y: area.y + area.height / 2 };
  }

  get fitScale() {
    if (!this.ready) return 1;
    const area = this.inner;
    return Math.min(area.width / this.frameWidth, area.height / this.frameHeight);
  }

  get fillScale() {
    if (!this.ready) return 1;
    const area = this.inner;
    return Math.max(area.width / this.frameWidth, area.height / this.frameHeight);
  }

  get maxScale() {
    return Math.max(4, this.fitScale * 2);
  }

  get closeScale() {
    const step = 1 / this.pixelRatio;
    const crisp = Math.ceil(0.62 * this.density / step - 1e-6) * step;
    return clamp(Math.max(crisp, this.fitScale * 1.6), this.fitScale, this.maxScale);
  }

  toFrame(x, y) {
    return { x: (x - this.x) / this.scale, y: (y - this.y) / this.scale };
  }

  toStage(x, y) {
    return { x: this.x + x * this.scale, y: this.y + y * this.scale };
  }

  pixel(x, y) {
    const point = this.toFrame(x, y);
    return {
      x: clamp(Math.floor(point.x), 0, Math.max(0, this.frameWidth - 1)),
      y: clamp(Math.floor(point.y), 0, Math.max(0, this.frameHeight - 1))
    };
  }

  limits(scale = this.scale) {
    const area = this.inner;
    const axis = (start, size, content) => {
      if (content > size) return [start + size - content, start];
      const middle = start + (size - content) / 2;
      return [middle, middle];
    };
    const [minX, maxX] = axis(area.x, area.width, this.frameWidth * scale);
    const [minY, maxY] = axis(area.y, area.height, this.frameHeight * scale);
    return { minX, maxX, minY, maxY };
  }

  setFrame(width, height) {
    if (width === this.frameWidth && height === this.frameHeight) return;
    const known = this.ready;
    const ratio = known ? this.frameWidth / width : 1;
    const sameShape = known && Math.abs(this.frameWidth / this.frameHeight - width / height) < 0.01;
    const keep = this.zoomed && sameShape ? { at: this.toFrame(this.center.x, this.center.y), scale: this.scale * ratio } : null;
    this.stop();
    this.frameWidth = width;
    this.frameHeight = height;
    this.#returnTo = null;
    if (keep) {
      this.#centerOn(keep.at.x / ratio, keep.at.y / ratio, keep.scale);
    } else {
      this.#memory = null;
      this.mode = 'fit';
      this.#applyFit();
    }
    this.#changed();
  }

  setStage(width, height, insets) {
    const resized = width !== this.width || height !== this.height;
    if (!resized && sameInsets(insets, this.insets)) return;
    const at = this.zoomed ? this.toFrame(this.center.x, this.center.y) : null;
    this.stop();
    this.width = width;
    this.height = height;
    this.insets = { ...insets };
    this.#returnTo = null;
    if (at) this.#centerOn(at.x, at.y, Math.max(this.scale, this.fitScale));
    else this.#applyFit();
    this.#changed();
  }

  setInsets(insets, { focus = null, animate = true } = {}) {
    if (sameInsets(insets, this.insets)) return;
    const before = this.insets;
    this.insets = { ...insets };
    if (!this.ready) return;
    if (!this.zoomed) {
      this.#go(this.#fitTarget(), animate ? 220 : 0);
      return;
    }
    const back = this.#returnTo;
    if (back && sameInsets(back.insets, insets)) {
      this.#returnTo = null;
      this.#go(this.#clamped(back), animate ? 220 : 0);
      return;
    }
    const start = this.#motion?.to ?? this;
    let target = { x: start.x, y: start.y, scale: this.scale };
    if (focus) target = this.#revealed(target, focus.x, focus.y, 56);
    target = this.#clamped(target);
    if (target.x !== this.x || target.y !== this.y) {
      if (!back) this.#returnTo = { x: this.x, y: this.y, scale: this.scale, insets: before };
      this.#go(target, animate ? 220 : 0);
    }
  }

  halt() {
    if (!this.moving) return false;
    this.stop();
    return true;
  }

  grab() {
    const wasMoving = this.moving;
    this.stop();
    this.#raw = { x: this.x, y: this.y, scale: this.scale };
    this.#returnTo = null;
    return wasMoving;
  }

  panBy(dx, dy, firm = false) {
    if (!this.ready) return;
    this.#raw.x += dx;
    this.#raw.y += dy;
    this.#place(firm);
  }

  pinch(from, to, factor) {
    if (!this.ready) return;
    const low = this.fitScale;
    const wanted = this.#raw.scale * factor;
    this.#raw.scale = wanted;
    const next = wanted < low ? low * (wanted / low) ** 0.35 : wanted > this.maxScale ? this.maxScale * (wanted / this.maxScale) ** 0.35 : wanted;
    const ratio = next / this.scale;
    this.#raw.x = to.x - (from.x - this.#raw.x) * ratio;
    this.#raw.y = to.y - (from.y - this.#raw.y) * ratio;
    this.scale = next;
    this.mode = 'free';
    this.#place(false);
  }

  #place(firm) {
    const { minX, maxX, minY, maxY } = this.limits();
    const area = this.inner;
    if (firm) {
      this.#raw.x = clamp(this.#raw.x, minX, maxX);
      this.#raw.y = clamp(this.#raw.y, minY, maxY);
    }
    this.x = stretch(this.#raw.x, minX, maxX, area.width);
    this.y = stretch(this.#raw.y, minY, maxY, area.height);
    this.#changed();
  }

  release(vx = 0, vy = 0) {
    if (!this.ready) return;
    if (this.scale <= this.fitScale * 1.03) {
      this.fit();
      return;
    }
    if (this.scale > this.maxScale) {
      const middle = this.center;
      const at = this.toFrame(middle.x, middle.y);
      const scale = this.maxScale;
      this.#go(this.#clamped({ scale, x: middle.x - at.x * scale, y: middle.y - at.y * scale }), 200);
      return;
    }
    const target = this.#clamped(this);
    if (Math.abs(target.x - this.x) > 0.5 || Math.abs(target.y - this.y) > 0.5) {
      this.#go(target, 260);
      return;
    }
    const { minX, maxX, minY, maxY } = this.limits();
    const speedX = minX === maxX ? 0 : clamp(vx, -MAX_FLING, MAX_FLING);
    const speedY = minY === maxY ? 0 : clamp(vy, -MAX_FLING, MAX_FLING);
    if (Math.hypot(speedX, speedY) >= MIN_FLING) {
      this.#motion = { kind: 'fling', vx: speedX, vy: speedY, at: this.#now() };
      this.#tick();
      return;
    }
    this.#snap();
  }

  fit(animate = true) {
    if (!this.ready) return;
    this.mode = 'fit';
    this.#returnTo = null;
    this.#go(this.#fitTarget(), animate ? 220 : 0);
  }

  zoomTo(scale, anchor = null, animate = true) {
    if (!this.ready) return;
    const next = clamp(scale, this.fitScale, this.maxScale);
    if (next <= this.fitScale * 1.03) {
      this.fit(animate);
      return;
    }
    const point = anchor ?? this.center;
    const at = this.toFrame(point.x, point.y);
    this.mode = 'free';
    this.#returnTo = null;
    this.#go(this.#clamped({ scale: next, x: point.x - at.x * next, y: point.y - at.y * next }), animate ? 220 : 0);
  }

  showFrame(x, y, scale = this.closeScale, animate = true) {
    if (!this.ready) return;
    const next = clamp(scale, this.fitScale, this.maxScale);
    const middle = this.center;
    this.mode = 'free';
    this.#returnTo = null;
    this.#go(this.#clamped({ scale: next, x: middle.x - x * next, y: middle.y - y * next }), animate ? 240 : 0);
  }

  toggle({ anchor = null, frame = null } = {}) {
    if (!this.ready) return;
    if (this.zoomed) {
      const middle = this.center;
      this.#memory = { ...this.toFrame(middle.x, middle.y), scale: this.scale };
      this.fit();
      return;
    }
    const scale = Math.max(this.#memory?.scale ?? 0, this.fitScale * 1.3, this.#memory ? 0 : this.closeScale);
    if (anchor) this.zoomTo(scale, anchor);
    else if (frame) this.showFrame(frame.x, frame.y, scale);
    else if (this.#memory) this.showFrame(this.#memory.x, this.#memory.y, scale);
    else this.showFrame(this.frameWidth / 2, this.frameHeight / 2, scale);
  }

  reveal(x, y, margin = 48) {
    if (!this.zoomed) return;
    const target = this.#clamped(this.#revealed(this, x, y, margin));
    if (target.x === this.x && target.y === this.y) return;
    this.stop();
    this.x = target.x;
    this.y = target.y;
    this.#raw = { x: this.x, y: this.y, scale: this.scale };
    this.#returnTo = null;
    this.#changed();
  }

  canPan(dx, dy) {
    const { minX, maxX, minY, maxY } = this.limits();
    return (dx > 0 && this.x < maxX - 0.5) || (dx < 0 && this.x > minX + 0.5) || (dy > 0 && this.y < maxY - 0.5) || (dy < 0 && this.y > minY + 0.5);
  }

  visible() {
    const area = this.inner;
    const from = this.toFrame(area.x, area.y);
    const to = this.toFrame(area.x + area.width, area.y + area.height);
    const left = clamp(from.x / this.frameWidth, 0, 1);
    const top = clamp(from.y / this.frameHeight, 0, 1);
    return { left, top, width: clamp(to.x / this.frameWidth, 0, 1) - left, height: clamp(to.y / this.frameHeight, 0, 1) - top };
  }

  forget() {
    this.#memory = null;
    this.#returnTo = null;
  }

  save() {
    if (!this.zoomed) return { mode: 'fit' };
    const middle = this.center;
    return { mode: 'free', scale: this.scale, ...this.toFrame(middle.x, middle.y), frameWidth: this.frameWidth, frameHeight: this.frameHeight };
  }

  restore(saved) {
    if (!this.ready) return;
    if (saved?.mode !== 'free' || saved.frameWidth !== this.frameWidth || saved.frameHeight !== this.frameHeight) {
      this.fit(false);
      return;
    }
    this.showFrame(saved.x, saved.y, saved.scale, false);
  }

  stop() {
    if (this.#handle) this.#cancel(this.#handle);
    this.#handle = 0;
    this.#motion = null;
    this.#raw = { x: this.x, y: this.y, scale: this.scale };
  }

  #fitTarget() {
    const scale = this.fitScale;
    const { minX, minY } = this.limits(scale);
    return { scale, x: minX, y: minY };
  }

  #applyFit() {
    const target = this.#fitTarget();
    this.scale = target.scale;
    this.x = target.x;
    this.y = target.y;
    this.#raw = { ...target };
  }

  #centerOn(x, y, scale) {
    const next = clamp(scale, this.fitScale, this.maxScale);
    if (next <= this.fitScale * 1.03) {
      this.mode = 'fit';
      this.#applyFit();
      return;
    }
    const middle = this.center;
    const target = this.#clamped({ scale: next, x: middle.x - x * next, y: middle.y - y * next });
    this.mode = 'free';
    this.scale = target.scale;
    this.x = target.x;
    this.y = target.y;
    this.#raw = { ...target };
  }

  #clamped({ x, y, scale }) {
    const { minX, maxX, minY, maxY } = this.limits(scale);
    return { scale, x: clamp(x, minX, maxX), y: clamp(y, minY, maxY) };
  }

  #revealed({ x, y, scale }, frameX, frameY, margin) {
    const area = this.inner;
    const edgeX = Math.min(margin, area.width / 4);
    const edgeY = Math.min(margin, area.height / 4);
    const px = x + frameX * scale;
    const py = y + frameY * scale;
    return {
      scale,
      x: x + clamp(px, area.x + edgeX, area.x + area.width - edgeX) - px,
      y: y + clamp(py, area.y + edgeY, area.y + area.height - edgeY) - py
    };
  }

  #go(target, duration) {
    this.stop();
    const still = Math.abs(target.x - this.x) < 0.3 && Math.abs(target.y - this.y) < 0.3 && Math.abs(target.scale - this.scale) < 1e-5;
    if (!duration || still) {
      this.x = target.x;
      this.y = target.y;
      this.scale = target.scale;
      this.#snap();
      return;
    }
    this.#motion = { kind: 'ease', from: { x: this.x, y: this.y, scale: this.scale }, to: target, at: this.#now(), duration };
    this.#tick();
  }

  #tick() {
    this.#handle = this.#schedule(() => {
      this.#handle = 0;
      this.#step();
    });
  }

  #step() {
    const motion = this.#motion;
    if (!motion) return;
    const now = this.#now();
    if (motion.kind === 'ease') {
      const t = clamp((now - motion.at) / motion.duration, 0, 1);
      const k = easeOut(t);
      this.x = motion.from.x + (motion.to.x - motion.from.x) * k;
      this.y = motion.from.y + (motion.to.y - motion.from.y) * k;
      this.scale = motion.from.scale + (motion.to.scale - motion.from.scale) * k;
      if (t >= 1) {
        this.#motion = null;
        this.#snap();
        return;
      }
    } else {
      const dt = clamp(now - motion.at, 1, 50);
      motion.at = now;
      const { minX, maxX, minY, maxY } = this.limits();
      const x = this.x + motion.vx * dt;
      const y = this.y + motion.vy * dt;
      this.x = clamp(x, minX, maxX);
      this.y = clamp(y, minY, maxY);
      const decay = Math.exp(-dt / GLIDE_MS);
      motion.vx = this.x === x ? motion.vx * decay : 0;
      motion.vy = this.y === y ? motion.vy * decay : 0;
      if (Math.hypot(motion.vx, motion.vy) < STOP_SPEED) {
        this.#motion = null;
        this.#snap();
        return;
      }
    }
    this.#changed();
    this.#tick();
  }

  #snap() {
    this.x = Math.round(this.x * this.pixelRatio) / this.pixelRatio;
    this.y = Math.round(this.y * this.pixelRatio) / this.pixelRatio;
    this.#raw = { x: this.x, y: this.y, scale: this.scale };
    this.#changed();
  }

  #changed() {
    this.#onChange(this);
  }
}
