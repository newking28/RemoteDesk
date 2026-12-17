import { clamp } from './view.js';

export const LEFT = 0;
export const RIGHT = 1;
export const MIDDLE = 2;

export const LONG_PRESS_MS = 550;
const SLOP = 10;
const DOUBLE_MS = 400;
const HOVER_MS = 70;
const DRAG_WAIT_MS = 70;
const TWO_TAP_MS = 250;
const THREE_TAP_MS = 350;
const PAD_TAP_MS = 350;
const ZOOM_WAIT_MS = 280;
const GLIDE_MS = 325;
const GLIDE_START = 0.5;
const GLIDE_STOP = 0.03;
const WHEEL_SLOW = 2;
const WHEEL_FAST = 5;
const WHEEL_PER_PIXEL = 1.1;
const EDGE = 40;
const EDGE_SPEED = 9;

const distance = (ax, ay, bx, by) => Math.hypot(ax - bx, ay - by);

class Track {
  #samples = [];

  clear() {
    this.#samples = [];
  }

  add(x, y, at) {
    this.#samples.push({ x, y, at });
    if (this.#samples.length > 12) this.#samples.shift();
  }

  speed(now) {
    const last = this.#samples.at(-1);
    if (!last || now - last.at > 70) return { vx: 0, vy: 0 };
    const first = this.#samples.find(s => last.at - s.at <= 110);
    const span = last.at - first.at;
    if (span < 12) return { vx: 0, vy: 0 };
    return { vx: (last.x - first.x) / span, vy: (last.y - first.y) / span };
  }
}

export class Gestures {
  #points = new Map();
  #kind = 'none';
  #most = 0;
  #startedAt = 0;
  #secondAt = 0;
  #thirdAt = 0;
  #firstUpAt = 0;
  #travel = 0;
  #swallow = false;
  #second = false;
  #target = { x: 0, y: 0 };
  #last = { x: 0, y: 0 };
  #pressed = false;
  #tapUpAt = -Infinity;
  #tapPoint = { x: 0, y: 0 };
  #tapTarget = { x: 0, y: 0 };
  #waiting = null;
  #holdTimer = 0;
  #hoverTimer = 0;
  #dragTimer = 0;
  #edgeFrame = 0;
  #glide = null;
  #axis = '';
  #anchor = { x: 0, y: 0 };
  #from = { x: 0, y: 0 };
  #previous = { x: 0, y: 0 };
  #spreadFrom = 0;
  #spreadPrevious = 0;
  #track = new Track();
  #movedAt = 0;
  #clock;

  constructor({ view, remote, cursor, effects, mouse, settings, onThreeTap = () => {}, onBlocked = () => {}, clock }) {
    this.view = view;
    this.remote = remote;
    this.cursor = cursor;
    this.effects = effects;
    this.mouse = mouse;
    this.settings = settings;
    this.onThreeTap = onThreeTap;
    this.onBlocked = onBlocked;
    this.#clock = clock ?? {
      now: () => performance.now(),
      after: (ms, callback) => setTimeout(callback, ms),
      stop: handle => clearTimeout(handle),
      frame: callback => requestAnimationFrame(callback),
      stopFrame: handle => cancelAnimationFrame(handle)
    };
  }

  get active() {
    return this.#points.size > 0;
  }

  get kind() {
    return this.#kind;
  }

  get touchpad() {
    return this.settings.touchMode === 'touchpad';
  }

  start(touches) {
    const now = this.#clock.now();
    for (const { id, x, y } of touches) {
      if (this.#points.has(id)) continue;
      const point = { id, x, y, startX: x, startY: y, dx: 0, dy: 0, travel: 0 };
      this.#points.set(id, point);
      if (this.#points.size === 1) this.#begin(point, now);
      else this.#addFinger(now);
    }
  }

  move(touches) {
    const now = this.#clock.now();
    let moved = false;
    for (const { id, x, y } of touches) {
      const point = this.#points.get(id);
      if (!point || (point.x === x && point.y === y)) continue;
      point.dx = x - point.x;
      point.dy = y - point.y;
      point.x = x;
      point.y = y;
      point.travel = Math.max(point.travel, distance(x, y, point.startX, point.startY));
      this.#travel = Math.max(this.#travel, point.travel);
      moved = true;
    }
    if (!moved) return;
    const point = this.#first();
    switch (this.#kind) {
      case 'pending':
        if (point.travel > SLOP) this.#leavePending(point, now);
        break;
      case 'drag':
        if (this.touchpad) this.#moveCursor(point.dx, point.dy, now);
        else this.#dragTo(point);
        break;
      case 'cursor':
        this.#moveCursor(point.dx, point.dy, now);
        break;
      case 'multi':
        this.#classify(now);
        break;
      case 'pinch':
      case 'pan':
      case 'three':
        this.#followFingers(now);
        break;
      case 'scroll':
        this.#scroll(now);
        break;
    }
  }

  end(touches) {
    this.move(touches);
    const now = this.#clock.now();
    for (const { id } of touches) {
      const point = this.#points.get(id);
      if (!point) continue;
      if (!this.#firstUpAt) this.#firstUpAt = now;
      if (this.#points.size > 1) {
        this.#points.delete(id);
        this.#lifted(now);
      } else {
        this.#finish(point, now);
        this.#points.delete(id);
      }
    }
  }

  cancel() {
    if (!this.#points.size && this.#kind === 'none' && !this.#glide) return;
    this.#points.clear();
    this.#letGo();
    const kind = this.#kind;
    this.#reset();
    if (kind === 'scroll' || this.#glide) this.#endScroll();
    if (kind === 'pinch' || kind === 'pan' || kind === 'three') this.view.release();
    this.#tapUpAt = -Infinity;
  }

  flushTap() {
    const waiting = this.#waiting;
    if (!waiting) return;
    this.#waiting = null;
    this.#clock.stop(waiting.timer);
    this.#click(waiting.target, LEFT);
  }

  #first() {
    return this.#points.values().next().value;
  }

  #reset() {
    this.#clearTimers();
    this.#kind = 'none';
    this.#most = 0;
    this.#secondAt = 0;
    this.#thirdAt = 0;
    this.#firstUpAt = 0;
    this.#travel = 0;
    this.#swallow = false;
    this.#second = false;
    this.#pressed = false;
    this.#axis = '';
    this.#track.clear();
    this.effects.pill(null);
  }

  #clearTimers() {
    for (const handle of [this.#holdTimer, this.#hoverTimer, this.#dragTimer]) if (handle) this.#clock.stop(handle);
    this.#holdTimer = 0;
    this.#hoverTimer = 0;
    this.#dragTimer = 0;
    if (this.#edgeFrame) this.#clock.stopFrame(this.#edgeFrame);
    this.#edgeFrame = 0;
    this.effects.ring(null);
  }

  #begin(point, now) {
    const stopped = this.view.halt();
    const glided = Boolean(this.#glide);
    if (glided) this.#endScroll();
    this.#reset();
    this.#kind = 'pending';
    this.#most = 1;
    this.#startedAt = now;
    this.#swallow = stopped || glided;
    if (!this.remote.ready()) return;
    const soon = now - this.#tapUpAt <= DOUBLE_MS;
    if (this.touchpad) {
      this.cursor.begin();
      this.#second = soon && !this.mouse.leftLocked;
      this.#movedAt = now;
      return;
    }
    this.#second = soon && distance(point.x, point.y, this.#tapPoint.x, this.#tapPoint.y) <= SLOP * 2;
    if (this.#waiting && !this.#second) this.flushTap();
    this.#target = this.#second ? this.#tapTarget : this.view.pixel(point.x, point.y);
    if (this.#swallow) return;
    const target = this.#target;
    this.#hoverTimer = this.#clock.after(HOVER_MS, () => {
      this.#hoverTimer = 0;
      if (this.#kind === 'pending') this.remote.move(target.x, target.y);
    });
    if (this.mouse.leftLocked) return;
    this.effects.ring(point.x, point.y);
    this.#holdTimer = this.#clock.after(LONG_PRESS_MS, () => this.#longPress());
  }

  #longPress() {
    this.#holdTimer = 0;
    if (this.#kind !== 'pending' || this.#points.size !== 1 || !this.remote.ready()) return;
    this.#clearTimers();
    this.#kind = 'hold';
    this.#tapUpAt = -Infinity;
    this.mouse.takeRight();
    this.effects.buzz();
    this.#click(this.#target, RIGHT);
  }

  #addFinger(now) {
    const count = this.#points.size;
    this.#most = Math.max(this.#most, count);
    this.#clearTimers();
    this.#letGo();
    switch (this.#kind) {
      case 'hold':
      case 'done':
        this.#kind = 'done';
        return;
      case 'scroll':
        this.#endScroll();
        if (count < 3) {
          this.#kind = 'done';
          return;
        }
        this.#panWithThree(now);
        break;
      case 'pan':
      case 'pinch':
        if (count >= 3) this.#panWithThree(now);
        else this.#kind = 'pinch';
        break;
      case 'three':
        break;
      default:
        if (count === 2) {
          this.#kind = 'multi';
          this.#secondAt = now;
        } else {
          this.#panWithThree(now);
        }
    }
    this.#rebase();
  }

  #panWithThree(now) {
    if (this.#kind !== 'pan' && this.#kind !== 'pinch') this.view.grab();
    this.#kind = 'three';
    this.#thirdAt = now;
  }

  #lifted(now) {
    if (this.#kind === 'scroll') {
      this.#kind = 'done';
      this.#startGlide(now);
      return;
    }
    if (this.#kind === 'pinch' || this.#kind === 'three') this.#rebase();
  }

  #finish(point, now) {
    if (this.#kind === 'pending' && point.travel > SLOP) this.#beginMove(point, now);
    const kind = this.#kind;
    const second = this.#second;
    const swallow = this.#swallow;
    this.#clearTimers();
    switch (kind) {
      case 'pending':
        if (!swallow) this.#tap(point, now, second);
        break;
      case 'drag':
        if (this.#pressed && !this.touchpad) this.#last = this.view.pixel(point.x, point.y);
        this.#letGo();
        break;
      case 'multi':
        if (this.#most === 2 && this.#travel <= SLOP * 1.5 && this.#firstUpAt - this.#secondAt <= TWO_TAP_MS && this.#firstUpAt - this.#startedAt <= TWO_TAP_MS * 2) this.#twoTap();
        break;
      case 'three':
        if (this.#travel <= SLOP * 1.5 && this.#firstUpAt - this.#thirdAt <= THREE_TAP_MS) {
          this.view.release();
          this.onThreeTap();
          break;
        }
        this.#releaseView(now);
        break;
      case 'pinch':
      case 'pan':
        this.#releaseView(now);
        break;
      case 'scroll':
        this.#startGlide(now);
        break;
    }
    this.#reset();
  }

  #releaseView(now) {
    const { vx, vy } = this.#track.speed(now);
    this.view.release(vx, vy);
  }

  #letGo() {
    if (!this.#pressed) return;
    this.#pressed = false;
    this.remote.up(this.#last.x, this.#last.y, LEFT);
    this.effects.pill(null);
  }

  #leavePending(point, now) {
    const held = now - this.#startedAt;
    if (this.#usesButton() && held < DRAG_WAIT_MS) {
      if (!this.#dragTimer) {
        this.#dragTimer = this.#clock.after(DRAG_WAIT_MS - held, () => {
          this.#dragTimer = 0;
          if (this.#kind === 'pending' && this.#points.size === 1) this.#beginMove(this.#first(), this.#clock.now());
        });
      }
      if (this.#holdTimer) this.#clock.stop(this.#holdTimer);
      this.#holdTimer = 0;
      this.effects.ring(null);
      return;
    }
    this.#beginMove(point, now);
  }

  #usesButton() {
    return this.remote.ready() && !this.touchpad && !this.#pansWithOne();
  }

  #pansWithOne() {
    return this.settings.dragPans && this.view.zoomed && !this.mouse.leftLocked;
  }

  #beginMove(point, now) {
    this.#clearTimers();
    this.flushTap();
    this.#tapUpAt = -Infinity;
    const dx = point.x - point.startX;
    const dy = point.y - point.startY;
    if (!this.remote.ready() || (!this.touchpad && this.#pansWithOne())) {
      this.#kind = 'pan';
      this.view.grab();
      this.#rebase();
      this.#track.add(point.startX, point.startY, this.#startedAt);
      this.#track.add(point.x, point.y, now);
      return;
    }
    if (this.touchpad) {
      const press = this.#second && !this.mouse.leftLocked;
      this.#kind = press || this.mouse.leftLocked ? 'drag' : 'cursor';
      this.#movedAt = now - 16;
      this.#moveCursor(dx, dy, now);
      if (press) {
        this.#last = this.cursor.pixel();
        this.remote.down(this.#last.x, this.#last.y, LEFT);
        this.#pressed = true;
      }
      return;
    }
    if (!this.mouse.leftLocked) {
      this.remote.down(this.#target.x, this.#target.y, LEFT);
      this.#last = this.#target;
      this.#pressed = true;
    }
    this.#kind = 'drag';
    this.#dragTo(point);
    this.#watchEdges();
  }

  #dragTo(point) {
    const at = this.view.pixel(point.x, point.y);
    this.#last = at;
    this.remote.move(at.x, at.y);
    this.effects.pill(point.x, point.y);
  }

  #watchEdges() {
    this.#edgeFrame = this.#clock.frame(() => {
      this.#edgeFrame = 0;
      if (this.#kind !== 'drag') return;
      const point = this.#first();
      if (point && this.view.zoomed) {
        const area = this.view.inner;
        const pull = (low, high) => low > 0 ? Math.min(1, low / EDGE) * EDGE_SPEED : high > 0 ? -Math.min(1, high / EDGE) * EDGE_SPEED : 0;
        const dx = pull(area.x + EDGE - point.x, point.x - (area.x + area.width - EDGE));
        const dy = pull(area.y + EDGE - point.y, point.y - (area.y + area.height - EDGE));
        if ((dx || dy) && this.view.canPan(dx, dy)) {
          this.view.panBy(dx, dy, true);
          this.#dragTo(point);
        }
      }
      this.#watchEdges();
    });
  }

  #moveCursor(dx, dy, now) {
    const elapsed = Math.max(1, now - this.#movedAt);
    this.#movedAt = now;
    this.cursor.moveBy(dx, dy, elapsed);
    const at = this.cursor.pixel();
    this.#last = at;
    this.remote.move(at.x, at.y);
    if (this.#kind === 'drag') {
      const shown = this.view.toStage(at.x, at.y);
      this.effects.pill(shown.x, shown.y);
    }
  }

  #tap(point, now, second) {
    if (!this.remote.ready()) {
      const again = now - this.#tapUpAt <= DOUBLE_MS && distance(point.x, point.y, this.#tapPoint.x, this.#tapPoint.y) <= SLOP * 3;
      if (again) {
        this.#tapUpAt = -Infinity;
        this.view.toggle({ anchor: { x: point.x, y: point.y } });
        return;
      }
      this.#tapUpAt = now;
      this.#tapPoint = { x: point.x, y: point.y };
      this.onBlocked();
      return;
    }
    if (this.touchpad) {
      if (now - this.#startedAt > PAD_TAP_MS || this.mouse.leftLocked) {
        this.#tapUpAt = -Infinity;
        return;
      }
      const button = !second && this.mouse.takeRight() ? RIGHT : LEFT;
      this.#click(this.cursor.pixel(), button);
      this.#tapUpAt = button === LEFT ? now : -Infinity;
      return;
    }
    if (this.mouse.leftLocked) {
      this.#tapUpAt = -Infinity;
      return;
    }
    if (this.mouse.takeRight()) {
      this.#click(this.#target, RIGHT);
      this.#tapUpAt = -Infinity;
      return;
    }
    this.#tapUpAt = now;
    if (!second) {
      this.#tapPoint = { x: point.startX, y: point.startY };
      this.#tapTarget = this.#target;
    }
    if (!this.settings.doubleTapZoom) {
      this.#click(this.#target, LEFT);
      return;
    }
    if (this.#waiting && second) {
      this.#clock.stop(this.#waiting.timer);
      this.#waiting = null;
      this.#tapUpAt = -Infinity;
      this.view.toggle({ anchor: { x: point.startX, y: point.startY } });
      return;
    }
    const target = this.#target;
    this.#waiting = { target, timer: this.#clock.after(ZOOM_WAIT_MS, () => this.flushTap()) };
  }

  #twoTap() {
    if (!this.remote.ready()) return;
    this.mouse.takeRight();
    this.#tapUpAt = -Infinity;
    this.#click(this.touchpad ? this.cursor.pixel() : this.view.pixel(this.#from.x, this.#from.y), RIGHT);
  }

  #click(at, button) {
    this.remote.click(at.x, at.y, button);
    const shown = this.view.toStage(at.x + 0.5, at.y + 0.5);
    this.effects.ripple(shown.x, shown.y, button === RIGHT);
  }

  #middle() {
    let x = 0;
    let y = 0;
    for (const point of this.#points.values()) {
      x += point.x;
      y += point.y;
    }
    return { x: x / this.#points.size, y: y / this.#points.size };
  }

  #spread(middle) {
    if (this.#points.size < 2) return 0;
    let sum = 0;
    for (const point of this.#points.values()) sum += distance(point.x, point.y, middle.x, middle.y);
    return sum / this.#points.size * 2;
  }

  #rebase() {
    const middle = this.#middle();
    this.#from = middle;
    this.#previous = middle;
    this.#spreadFrom = this.#spread(middle);
    this.#spreadPrevious = this.#spreadFrom;
    this.#track.clear();
  }

  #classify(now) {
    if (this.#points.size < 2) return;
    const middle = this.#middle();
    const apart = Math.abs(this.#spread(middle) - this.#spreadFrom);
    const shift = distance(middle.x, middle.y, this.#from.x, this.#from.y);
    if (Math.max(apart, shift) <= SLOP) return;
    if (apart > shift || !this.remote.ready()) {
      this.#kind = 'pinch';
      this.view.grab();
      this.#previous = middle;
      this.#spreadPrevious = this.#spread(middle);
      this.#track.add(middle.x, middle.y, now);
      return;
    }
    this.#kind = 'scroll';
    const dx = Math.abs(middle.x - this.#from.x);
    const dy = Math.abs(middle.y - this.#from.y);
    this.#axis = dx > dy * 2 ? 'x' : dy > dx * 2 ? 'y' : '';
    this.#anchor = this.touchpad ? this.cursor.pixel() : this.view.pixel(this.#from.x, this.#from.y);
    this.remote.move(this.#anchor.x, this.#anchor.y);
    this.#track.add(this.#from.x, this.#from.y, now);
    this.#scroll(now);
  }

  #followFingers(now) {
    const middle = this.#middle();
    const spread = this.#spread(middle);
    if (this.#kind === 'pinch' && this.#points.size >= 2 && spread > 1 && this.#spreadPrevious > 1) this.view.pinch(this.#previous, middle, spread / this.#spreadPrevious);
    else this.view.panBy(middle.x - this.#previous.x, middle.y - this.#previous.y);
    this.#previous = middle;
    this.#spreadPrevious = spread;
    this.#track.add(middle.x, middle.y, now);
  }

  #scroll(now) {
    const middle = this.#middle();
    const dx = middle.x - this.#previous.x;
    const dy = middle.y - this.#previous.y;
    this.#previous = middle;
    this.#track.add(middle.x, middle.y, now);
    this.#wheel(dx, dy, this.#axis, this.#anchor);
  }

  #wheel(dx, dy, axis, anchor) {
    const units = clamp(WHEEL_PER_PIXEL / this.view.scale, WHEEL_SLOW, WHEEL_FAST);
    const vertical = axis === 'x' ? 0 : dy * units;
    const horizontal = axis === 'y' ? 0 : -dx * units;
    if (vertical || horizontal) this.remote.wheel(anchor.x, anchor.y, vertical, horizontal);
  }

  #startGlide(now) {
    const { vx, vy } = this.#track.speed(now);
    const glide = { vx: this.#axis === 'y' ? 0 : vx, vy: this.#axis === 'x' ? 0 : vy, axis: this.#axis, anchor: this.#anchor, at: now, frame: 0 };
    if (Math.hypot(glide.vx, glide.vy) < GLIDE_START || !this.remote.ready()) {
      this.remote.wheelEnd();
      return;
    }
    this.#glide = glide;
    const step = () => {
      if (this.#glide !== glide) return;
      const time = this.#clock.now();
      const dt = Math.min(50, Math.max(1, time - glide.at));
      glide.at = time;
      if (!this.remote.ready()) {
        this.#endScroll();
        return;
      }
      this.#wheel(glide.vx * dt, glide.vy * dt, glide.axis, glide.anchor);
      const decay = Math.exp(-dt / GLIDE_MS);
      glide.vx *= decay;
      glide.vy *= decay;
      if (Math.hypot(glide.vx, glide.vy) < GLIDE_STOP) {
        this.#endScroll();
        return;
      }
      glide.frame = this.#clock.frame(step);
    };
    glide.frame = this.#clock.frame(step);
  }

  #endScroll() {
    if (this.#glide) this.#clock.stopFrame(this.#glide.frame);
    this.#glide = null;
    this.remote.wheelEnd();
  }
}
