import { el } from './dom.js';
import { Gestures } from './gestures.js';
import { arrowCursor, ring } from './icons.js';
import { View, clamp } from './view.js';

const PREDICT_MS = 400;
const SETTLE_MS = 950;
const MAX_SHAPES = 48;
const MAP_WIDTH = 108;
const MAP_LINGER = 1100;
const WHEEL_PAUSE = 180;

const put = (node, x, y, scale = 1) => {
  node.style.transform = 'translate3d(' + x.toFixed(2) + 'px,' + y.toFixed(2) + 'px,0)' + (scale === 1 ? '' : ' scale(' + scale + ')');
};

export class Cursor {
  #view;
  #settings;
  #ready;
  #remote = { x: 0, y: 0, visible: true, at: -Infinity };
  #local = { x: 0, y: 0, at: -Infinity };
  #virtual = { x: 0, y: 0, ready: false, at: -Infinity };
  #shapes = new Map();
  #shape = null;
  #timer = 0;
  #busy = () => false;
  onShape = () => {};
  localMouse = false;

  constructor(view, settings, ready) {
    this.#view = view;
    this.#settings = settings;
    this.#ready = ready;
    this.arrow = arrowCursor();
    this.node = el('div', { class: 'cursor', 'aria-hidden': 'true' }, this.arrow);
  }

  set busy(check) {
    this.#busy = check;
  }

  get touchpad() {
    return this.#settings.touchMode === 'touchpad' && this.#ready();
  }

  reset() {
    this.#remote = { x: 0, y: 0, visible: true, at: -Infinity };
    this.#local.at = -Infinity;
    this.#virtual.ready = false;
    this.#shapes.clear();
    this.#use(null);
    this.place();
  }

  renew() {
    this.#shapes.clear();
    this.#use(null);
    this.place();
  }

  update({ x, y, visible, shape }) {
    this.#remote = { x, y, visible, at: performance.now() };
    if (shape?.id !== this.#shape?.id) this.#use(shape);
    if (this.#virtual.ready && this.touchpad) this.#later(SETTLE_MS);
    this.place();
  }

  note(x, y) {
    this.#local = { x, y, at: performance.now() };
    this.#later(PREDICT_MS + 20);
    this.place();
  }

  best() {
    const now = performance.now();
    if (this.touchpad && this.#virtual.ready) return this.pixel();
    const remote = this.#remote;
    const local = this.#local;
    const source = local.at > -Infinity && (now - local.at <= PREDICT_MS || local.at >= remote.at) ? local : remote.at > -Infinity ? remote : { x: this.#view.frameWidth / 2, y: this.#view.frameHeight / 2 };
    return this.#inside(source.x, source.y);
  }

  get known() {
    return Math.max(this.#local.at, this.#virtual.at) > -Infinity;
  }

  detach() {
    this.#virtual.ready = false;
  }

  begin() {
    if (this.#virtual.ready) return;
    const { x, y } = this.best();
    this.#virtual = { x, y, ready: true, at: -Infinity };
    this.place();
  }

  moveBy(dx, dy, elapsed) {
    this.begin();
    const speed = Math.hypot(dx, dy) / elapsed;
    const gain = 0.7 + clamp((speed - 0.05) / 0.25, 0, 1) * 0.7 + clamp((speed - 0.3) * 0.8, 0, 1.2);
    const { scale, frameWidth, frameHeight } = this.#view;
    this.#virtual.x = clamp(this.#virtual.x + dx * gain / scale, 0, frameWidth - 1);
    this.#virtual.y = clamp(this.#virtual.y + dy * gain / scale, 0, frameHeight - 1);
    this.#virtual.at = performance.now();
    this.#view.reveal(this.#virtual.x, this.#virtual.y);
    this.place();
  }

  pixel() {
    return this.#inside(this.#virtual.x, this.#virtual.y);
  }

  place() {
    const spot = this.#shown();
    this.node.classList.toggle('away', !spot);
    if (!spot) return;
    const at = this.#view.toStage(spot.x, spot.y);
    const scale = clamp(this.#view.scale, 0.75, 2);
    const hot = this.#shape ?? { hotX: 1, hotY: 1 };
    put(this.node, at.x - hot.hotX * scale, at.y - hot.hotY * scale, scale);
  }

  #inside(x, y) {
    return { x: clamp(Math.floor(x), 0, Math.max(0, this.#view.frameWidth - 1)), y: clamp(Math.floor(y), 0, Math.max(0, this.#view.frameHeight - 1)) };
  }

  #shown() {
    if (!this.#view.ready) return null;
    if (this.touchpad && this.#virtual.ready) return this.#virtual;
    if (!this.#settings.showCursor || this.localMouse) return null;
    const known = this.#remote.at > -Infinity;
    if (performance.now() - this.#local.at <= PREDICT_MS) return this.#remote.visible || !known ? this.#local : null;
    return known && this.#remote.visible ? this.#remote : null;
  }

  #later(ms) {
    clearTimeout(this.#timer);
    this.#timer = setTimeout(() => {
      const now = performance.now();
      if (this.touchpad && this.#virtual.ready && this.#remote.at > this.#virtual.at) {
        if (this.#busy() || now - this.#virtual.at < 900 || now - this.#local.at < 900) {
          this.#later(400);
          return;
        }
        this.#virtual.x = this.#remote.x;
        this.#virtual.y = this.#remote.y;
      }
      this.place();
    }, ms);
  }

  #use(shape) {
    if (!shape) {
      this.#shape = null;
      this.node.replaceChildren(this.arrow);
      this.onShape(null);
      return;
    }
    let entry = this.#shapes.get(shape.id);
    if (!entry) {
      const canvas = el('canvas', { width: shape.width, height: shape.height });
      canvas.getContext('2d').putImageData(new ImageData(shape.rgba, shape.width, shape.height), 0, 0);
      entry = { id: shape.id, canvas, hotX: shape.hotX, hotY: shape.hotY, css: null };
      if (this.#shapes.size >= MAX_SHAPES) this.#shapes.delete(this.#shapes.keys().next().value);
      this.#shapes.set(shape.id, entry);
    }
    this.#shape = entry;
    this.node.replaceChildren(entry.canvas);
    this.onShape(entry);
  }
}

class Effects {
  constructor() {
    this.layer = el('div', { class: 'effects', 'aria-hidden': 'true' });
    this.ringNode = el('div', { class: 'press' }, ring());
    this.pillNode = el('div', { class: 'drag-pill', text: 'Đang kéo' });
    this.layer.append(this.ringNode, this.pillNode);
  }

  ring(x, y) {
    if (x === null) {
      this.ringNode.classList.remove('run');
      return;
    }
    put(this.ringNode, x, y);
    this.ringNode.classList.remove('run');
    void this.ringNode.offsetWidth;
    this.ringNode.classList.add('run');
  }

  ripple(x, y, right) {
    const node = el('div', { class: right ? 'ripple right' : 'ripple' }, el('i'));
    put(node, x, y);
    this.layer.append(node);
    setTimeout(() => node.remove(), 480);
  }

  pill(x, y) {
    if (x === null) {
      this.pillNode.classList.remove('shown');
      return;
    }
    const above = y - 74;
    put(this.pillNode, clamp(x, 54, Math.max(54, this.layer.clientWidth - 54)), above < 60 ? y + 60 : above);
    this.pillNode.classList.add('shown');
  }

  buzz() {
    navigator.vibrate?.(12);
  }
}

class Overview {
  #view;
  #screen;
  #timer = 0;
  #drawnAt = 0;
  #shown = false;

  constructor(view, screen) {
    this.#view = view;
    this.#screen = screen;
    this.picture = el('canvas');
    this.frame = el('i');
    this.node = el('div', { class: 'overview', 'aria-hidden': 'true' }, this.picture, this.frame);
  }

  update(moved) {
    if (!this.#view.zoomed || !this.#view.ready) {
      this.hide();
      return;
    }
    if (!moved && !this.#shown) return;
    const height = clamp(Math.round(MAP_WIDTH * this.#view.frameHeight / this.#view.frameWidth), 24, 150);
    const width = Math.round(height * this.#view.frameWidth / this.#view.frameHeight);
    const now = performance.now();
    if (now - this.#drawnAt > 700) {
      this.#drawnAt = now;
      const ratio = Math.min(2, devicePixelRatio || 1);
      this.picture.width = Math.round(width * ratio);
      this.picture.height = Math.round(height * ratio);
      this.node.style.width = width + 'px';
      this.node.style.height = height + 'px';
      try {
        this.picture.getContext('2d').drawImage(this.#screen, 0, 0, this.picture.width, this.picture.height);
      } catch {
        this.#drawnAt = now;
      }
    }
    const part = this.#view.visible();
    const style = this.frame.style;
    style.left = part.left * 100 + '%';
    style.top = part.top * 100 + '%';
    style.width = part.width * 100 + '%';
    style.height = part.height * 100 + '%';
    if (!moved) return;
    this.#shown = true;
    this.node.classList.add('shown');
    clearTimeout(this.#timer);
    this.#timer = setTimeout(() => this.hide(), MAP_LINGER);
  }

  hide() {
    clearTimeout(this.#timer);
    this.#shown = false;
    this.node.classList.remove('shown');
  }
}

export class Stage {
  #origin = { x: 0, y: 0 };
  #wheelTimer = 0;
  #buttons = new Set();
  #panning = null;
  #zoomTimer = 0;
  zooming = false;
  onActivity = () => {};
  onViewMode = () => {};
  ctrlDown = () => false;

  constructor({ canvas, remote, mouse, settings, onThreeTap, onBlocked }) {
    this.remote = remote;
    this.mouse = mouse;
    this.canvas = canvas;
    this.view = new View({ pixelRatio: window.devicePixelRatio || 1, onChange: () => this.render() });
    this.cursor = new Cursor(this.view, settings, () => remote.ready());
    this.effects = new Effects();
    this.overview = new Overview(this.view, this.canvas);
    this.node = el('div', { id: 'stage', class: 'stage', role: 'application', 'aria-label': 'Màn hình máy kia' }, this.canvas, this.cursor.node, this.effects.layer);
    const pointer = {
      ready: () => remote.ready(),
      move: (x, y) => {
        this.cursor.note(x, y);
        return remote.move(x, y);
      },
      down: (x, y, button) => {
        this.cursor.note(x, y);
        return remote.down(x, y, button);
      },
      up: (x, y, button) => {
        this.cursor.note(x, y);
        return remote.up(x, y, button);
      },
      click: (x, y, button) => {
        this.cursor.note(x, y);
        return remote.click(x, y, button);
      },
      wheel: (x, y, dy, dx) => remote.wheel(x, y, dy, dx),
      wheelEnd: () => remote.wheelEnd()
    };
    this.pointer = pointer;
    this.gestures = new Gestures({ view: this.view, remote: pointer, cursor: this.cursor, effects: this.effects, mouse, settings, onThreeTap, onBlocked });
    this.cursor.busy = () => this.gestures.active;
    this.cursor.onShape = shape => this.#matchShape(shape);
    this.#touches();
    this.#mouse();
  }

  render() {
    const { x, y, scale, zoomed } = this.view;
    put(this.canvas, x, y, scale);
    const pixels = scale * this.view.pixelRatio;
    this.canvas.classList.toggle('crisp', pixels > 1.9 && Math.abs(pixels - Math.round(pixels)) < 0.01);
    this.cursor.place();
    this.overview.update(this.gestures.active || this.view.moving || this.zooming || Boolean(this.#panning));
    if (this.wasZoomed !== zoomed) {
      this.wasZoomed = zoomed;
      this.onViewMode(zoomed);
    }
  }

  announceZoom() {
    this.zooming = true;
    clearTimeout(this.#zoomTimer);
    this.#zoomTimer = setTimeout(() => {
      this.zooming = false;
    }, 320);
  }

  cancel() {
    this.gestures.cancel();
    for (const button of this.#buttons) {
      const { x, y } = this.cursor.best();
      this.remote.up(x, y, button);
    }
    this.#buttons.clear();
    this.#panning = null;
  }

  #locate() {
    const r = this.node.getBoundingClientRect();
    this.#origin = { x: r.left, y: r.top };
  }

  #local(event) {
    return { x: event.clientX - this.#origin.x, y: event.clientY - this.#origin.y };
  }

  #touches() {
    const list = event => Array.from(event.changedTouches, touch => ({ id: touch.identifier, ...this.#local(touch) }));
    const listen = (type, handler) => this.node.addEventListener(type, event => {
      if (event.cancelable) event.preventDefault();
      handler(event);
    }, { passive: false });
    listen('touchstart', event => {
      if (!this.gestures.active) this.#locate();
      this.cursor.localMouse = false;
      this.gestures.start(list(event));
      this.onActivity('start');
    });
    listen('touchmove', event => this.gestures.move(list(event)));
    listen('touchend', event => {
      this.gestures.end(list(event));
      this.onActivity('end');
    });
    listen('touchcancel', () => {
      this.gestures.cancel();
      this.onActivity('end');
    });
  }

  #mouse() {
    const buttons = { 0: 0, 1: 2, 2: 1, 3: 3, 4: 4 };
    this.node.addEventListener('contextmenu', event => event.preventDefault());
    this.node.addEventListener('dragstart', event => event.preventDefault());
    this.node.addEventListener('mousedown', event => {
      event.preventDefault();
      if (document.activeElement && document.activeElement !== document.body && !document.activeElement.classList.contains('ghost')) document.activeElement.blur();
      this.#locate();
      this.onActivity('start');
      const at = this.#local(event);
      if (!this.remote.ready()) {
        this.view.grab();
        this.#panning = at;
        this.gestures.onBlocked();
        return;
      }
      const pixel = this.view.pixel(at.x, at.y);
      const button = event.button === 0 && this.mouse.takeRight() ? 1 : buttons[event.button] ?? 0;
      this.#buttons.add(button);
      this.pointer.down(pixel.x, pixel.y, button);
    });
    window.addEventListener('mousemove', event => {
      const inside = this.node.contains(event.target);
      if (!this.#buttons.size && !this.#panning && !inside) {
        if (this.cursor.localMouse) {
          this.cursor.localMouse = false;
          this.cursor.place();
        }
        return;
      }
      if (inside && !this.#buttons.size && !this.#panning) this.#locate();
      const at = this.#local(event);
      if (this.#panning) {
        this.view.panBy(at.x - this.#panning.x, at.y - this.#panning.y);
        this.#panning = at;
        return;
      }
      if (!this.remote.ready()) return;
      this.cursor.localMouse = inside;
      const pixel = this.view.pixel(at.x, at.y);
      this.pointer.move(pixel.x, pixel.y);
    });
    window.addEventListener('mouseup', event => {
      if (this.#panning) {
        this.#panning = null;
        this.view.release();
        return;
      }
      const plain = buttons[event.button] ?? 0;
      const button = this.#buttons.has(plain) ? plain : plain === 0 && this.#buttons.has(1) ? 1 : -1;
      if (button < 0) return;
      this.#buttons.delete(button);
      const at = this.#local(event);
      const pixel = this.view.pixel(at.x, at.y);
      this.pointer.up(pixel.x, pixel.y, button);
      this.onActivity('end');
    });
    this.node.addEventListener('wheel', event => {
      event.preventDefault();
      this.#locate();
      const at = this.#local(event);
      if (event.ctrlKey && !this.ctrlDown()) {
        this.view.zoomTo(this.view.scale * Math.exp(-event.deltaY * 0.01), at, false);
        return;
      }
      const lines = event.deltaMode === 1;
      if (!this.remote.ready()) {
        const factor = lines ? 16 : 1;
        this.view.grab();
        this.view.panBy(-event.deltaX * factor, -event.deltaY * factor, true);
        return;
      }
      const pixel = this.view.pixel(at.x, at.y);
      const factor = lines ? 40 : 1.2;
      this.remote.wheel(pixel.x, pixel.y, -event.deltaY * factor, event.deltaX * factor);
      clearTimeout(this.#wheelTimer);
      this.#wheelTimer = setTimeout(() => this.remote.wheelEnd(), WHEEL_PAUSE);
    }, { passive: false });
  }

  #matchShape(shape) {
    if (!shape) {
      this.node.style.cursor = 'default';
      return;
    }
    try {
      shape.css ??= 'url(' + shape.canvas.toDataURL() + ') ' + clamp(shape.hotX, 0, shape.canvas.width - 1) + ' ' + clamp(shape.hotY, 0, shape.canvas.height - 1) + ', default';
      this.node.style.cursor = shape.css;
    } catch {
      this.node.style.cursor = 'default';
    }
  }
}
