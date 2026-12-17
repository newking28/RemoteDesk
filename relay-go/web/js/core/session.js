import { Connection } from './connection.js';
import { RemoteError, messageFor } from './errors.js';
import { OP_SIZE, release } from './frames.js';
import { decodeHere } from './images.js';
import { Input, cutText } from './input.js';
import { Capability, Permission, Type, packText, read, write } from './messages.js';
import { CanvasPainter, SinkPainter } from './painter.js';
import { defaultUrl, normalizeId } from './relay.js';
import { Reader } from './wire.js';

const VERSION = 'web-1.0.0';
const DEFAULT_NAME = 'Trình duyệt web';
const GOODBYE = 'Người điều khiển đã đóng phiên';
const CANCELLED = 'Đã hủy kết nối';
const NO_ANSWER = 'Máy kia không phản hồi';
const LOST = 'Mất kết nối với máy kia';
const SLOW = 'Máy kia không phản hồi (hết thời gian chờ)';
const NO_TOOLS = 'Máy kia không cho phép dùng công cụ hệ thống';
const STAGES = { relay: 'Đang kết nối qua máy chủ trung gian...', auth: 'Đang xác thực...', session: 'Đang mở phiên...' };
const QUALITIES = ['auto', 'high', 'balanced', 'fast', 'lossless'];
const LEVELS = ['info', 'warning', 'error'];
const ACTIONS = { ctrlAltDel: 1, lock: 2, logoff: 3, restart: 4, shutdown: 5, sleep: 6 };
const INFO_MS = 30000;
const PERMISSION_MS = 90000;
const SILENCE_MS = 30000;
const REQUEST_MS = 20000;
const FIRST_PING_MS = 500;
const PING_MS = 2000;
const TICK_MS = 1000;
const LATE_DATA_MS = 1000;
const MAX_LATENCY_MS = 600000;
const MICROSECONDS = 1000;
const MAX_NAME = 64;
const MAX_REASON = 300;
const MAX_CHAT = 20000;
const MAX_CLIPBOARD = 8388608;
const MAX_SHAPES = 64;
const MAX_FAILURES = 3;
const GOOD_FRAMES = 100;
const MIN_SCALE = 25;
const SAFE_CANVAS_PIXELS = 16777216;

const onNextPaint = globalThis.requestAnimationFrame ? action => globalThis.requestAnimationFrame(action) : action => setTimeout(action, 16);
const clampNumber = (value, low, high, fallback) => Number.isFinite(value) ? Math.max(low, Math.min(high, Math.round(value))) : fallback;
const isTouchDevice = () => typeof globalThis.matchMedia === 'function' && globalThis.matchMedia('(pointer: coarse)').matches;

function isSupported(hooks = {}) {
  return typeof BigInt === 'function' && typeof TextDecoder === 'function' && Boolean(globalThis.crypto && globalThis.crypto.subtle)
    && (Boolean(hooks.WebSocket) || typeof WebSocket === 'function')
    && (Boolean(hooks.sink) || typeof ImageData === 'function')
    && (Boolean(hooks.decodeJpeg) || typeof createImageBitmap === 'function');
}

export const checkSupport = () => isSupported() ? null : new RemoteError('unsupported');

export class RemoteSession {
  #config;
  #hooks;
  #viewMode;
  #state = 'idle';
  #handlers = new Map();
  #opening = null;
  #settle = null;
  #cancelled = false;
  #requested = false;
  #connection = null;
  #input;
  #unreleased = null;
  #painter = null;
  #info = null;
  #infoTimer = 0;
  #monitors = [];
  #capabilities = 0;
  #permissions = 0;
  #options;
  #width = 0;
  #height = 0;
  #painting = null;
  #startedId = 0;
  #failures = 0;
  #goodFrames = 0;
  #shapes = new Map();
  #pointer = null;
  #pointerQueued = false;
  #requests = new Map();
  #requestId = 0;
  #probes = new Map();
  #timers = [];
  #ticks = 0;
  #latency = 0;
  #decodeAverage = 0;
  #window = { at: 0, frames: 0, ms: 0, bytes: 0 };
  #stats = { latencyMs: 0, fps: 0, receivedKBps: 0, decodeMs: 0 };

  constructor(config) {
    this.#config = { ...config };
    this.#hooks = this.#config.hooks || {};
    this.#viewMode = this.#config.mode === 'view';
    this.#options = this.#mergeOptions({
      quality: isTouchDevice() ? 'fast' : 'auto', fps: 30, scale: 100, monitor: null, grayscale: false, viewOnly: this.#viewMode, clipboardSync: false
    }, this.#config.options);
    this.#input = new Input(this.#inputHost());
    this.modifiers = Object.freeze(Object.defineProperty({
      tap: name => this.#input.tap(name),
      release: () => this.#input.releaseModifiers()
    }, 'state', { enumerable: true, get: () => this.#input.state }));
  }

  #inputHost() {
    const session = this;
    return {
      get width() { return session.#width; },
      get height() { return session.#height; },
      get outbox() { return session.#connection.outbox; },
      allowed: () => session.blockedReason() === null,
      touchable: () => session.can.nativeTouch,
      modifiersChanged: state => session.#emit('modifiers', state),
      notice: (level, text) => session.#emit('notice', { level, text }),
      action: name => session.#actionFromKeys(name)
    };
  }

  get state() {
    return this.#state;
  }

  get info() {
    return this.#info;
  }

  get monitors() {
    return this.#monitors.map(m => ({ ...m }));
  }

  get frameWidth() {
    return this.#width;
  }

  get frameHeight() {
    return this.#height;
  }

  get options() {
    return { ...this.#options };
  }

  get stats() {
    const silentMs = this.#state === 'open' ? Math.round(performance.now() - this.#connection.heardAt) : 0;
    return { ...this.#stats, silentMs };
  }

  get unreleased() {
    return this.#unreleased;
  }

  get can() {
    const granted = this.#state === 'open' ? this.#permissions : 0;
    const control = this.blockedReason() === null;
    const request = (granted & (Permission.Control | Permission.Tools)) !== 0;
    return {
      control,
      clipboard: !this.#viewMode && (granted & Permission.Clipboard) !== 0,
      tools: (granted & Permission.Tools) !== 0,
      lock: request,
      ctrlAltDel: request,
      secureDesktop: (this.#capabilities & Capability.SecureDesktop) !== 0,
      allMonitors: this.#monitors.length > 1,
      nativeTouch: control && (this.#capabilities & Capability.Touch) !== 0
    };
  }

  blockedReason() {
    if (this.#state !== 'open') return 'Phiên đã kết thúc';
    if (this.#viewMode) return 'Phiên này chỉ cho phép xem màn hình';
    if ((this.#permissions & Permission.Control) === 0) return 'Máy kia chưa cho phép điều khiển';
    return this.#options.viewOnly ? 'Đang bật chế độ chỉ xem' : null;
  }

  on(event, handler) {
    let handlers = this.#handlers.get(event);
    if (!handlers) this.#handlers.set(event, handlers = new Set());
    const entry = { handler };
    handlers.add(entry);
    return () => handlers.delete(entry);
  }

  #emit(event, payload) {
    const handlers = this.#handlers.get(event);
    if (!handlers) return;
    for (const { handler } of [...handlers]) {
      try {
        handler(payload);
      } catch (error) {
        console.error(error);
      }
    }
  }

  #setState(state) {
    const previous = this.#state;
    if (previous === state) return;
    this.#state = state;
    this.#emit('state', { state, previous });
  }

  open() {
    if (this.#opening) return this.#opening;
    this.#opening = new Promise((resolve, reject) => { this.#settle = { resolve, reject }; });
    this.#opening.catch(() => {});
    if (this.#state === 'closed') this.#settle.reject(new RemoteError('cancelled'));
    else this.#connect();
    return this.#opening;
  }

  async #connect() {
    const id = normalizeId(this.#config.id);
    if (id === null || !isSupported(this.#hooks)) {
      this.#refuse(new RemoteError(id === null ? 'bad-id' : 'unsupported'));
      return;
    }
    this.#setState('connecting');
    if (this.#cancelled) return;
    const stage = name => this.#progress(name, STAGES[name]);
    try {
      const { sink, seed } = this.#hooks;
      const { canvas, password, url = defaultUrl() } = this.#config;
      this.#painter = this.#createPainter(canvas, sink);
      const connection = this.#connection = new Connection(this.#hooks, {
        message: (kind, body) => this.#receive(kind, body),
        picture: message => this.#picture(message),
        ended: code => this.#ended(code)
      });
      this.#config.password = null;
      await connection.connect({ url, id, password: String(password ?? ''), seed, stage, proven: () => this.#request() });
      if (this.#cancelled) {
        this.#farewell(CANCELLED);
        return;
      }
      stage('session');
      this.#expectInfo(INFO_MS);
      this.#request();
      connection.start();
    } catch (error) {
      if (!(error instanceof RemoteError)) console.error(error);
      this.#refuse(error instanceof RemoteError ? error : new RemoteError('network'));
    }
  }

  #createPainter(canvas, sink) {
    if (sink || !canvas) return new SinkPainter(sink);
    try {
      return new CanvasPainter(canvas);
    } catch {
      throw new RemoteError('unsupported');
    }
  }

  #request() {
    if (this.#requested || this.#cancelled) return;
    this.#requested = this.#send(Type.SessionRequest, w => write.sessionRequest(w, this.#viewMode ? 1 : 0, this.#viewerName(), VERSION));
  }

  #viewerName() {
    return cutText(String(this.#config.viewerName ?? '').trim() || DEFAULT_NAME, MAX_NAME);
  }

  #progress(stage, text) {
    if (this.#state === 'connecting') this.#emit('progress', { stage, text });
  }

  #refuse(error) {
    this.#teardown();
    this.#setState('closed');
    this.#settle.reject(error);
  }

  #expectInfo(ms) {
    clearTimeout(this.#infoTimer);
    this.#infoTimer = setTimeout(() => {
      this.#say(NO_ANSWER);
      this.#refuse(new RemoteError('timeout'));
    }, ms);
  }

  #stopExpecting() {
    clearTimeout(this.#infoTimer);
    this.#infoTimer = 0;
  }

  #begin(info) {
    this.#stopExpecting();
    const { hostId, hostName, userName, osName, appVersion } = info;
    this.#info = { hostId, hostName, userName, osName, appVersion };
    this.#monitors = info.monitors;
    this.#capabilities = info.capabilities;
    this.#permissions = info.permissions;
    if (!this.#hasMonitor(this.#options.monitor)) this.#options.monitor = info.activeMonitor;
    this.#sendOptions();
    this.#window.at = performance.now();
    this.#timers = [
      setTimeout(() => this.#ping(), FIRST_PING_MS),
      setInterval(() => this.#ping(), PING_MS),
      setInterval(() => this.#tick(), TICK_MS)
    ];
    this.#setState('open');
    this.#emit('options', { options: this.options });
    this.#settle.resolve(this.#info);
  }

  #hasMonitor(index) {
    return index === -1 ? this.#monitors.length > 1 : this.#monitors.some(m => m.index === index);
  }

  #send(type, fill) {
    const connection = this.#connection;
    if (!connection || connection.closed || !connection.outbox) return false;
    const writer = connection.outbox.begin(type);
    if (fill) fill(writer);
    connection.outbox.commit();
    return true;
  }

  #say(reason) {
    this.#send(Type.Disconnect, w => w.string(reason));
  }

  #farewell(reason) {
    this.#say(reason);
    this.#teardown();
  }

  close(reason) {
    if (this.#state === 'closed') return;
    if (this.#state === 'open') {
      this.#say(String(reason || GOODBYE));
      this.#finish('local', messageFor('local'), false);
      return;
    }
    this.#cancelled = true;
    if (this.#infoTimer !== 0) this.#farewell(String(reason || CANCELLED));
    else if (this.#connection && !this.#connection.committed) this.#teardown();
    this.#setState('closed');
    if (this.#settle) this.#settle.reject(new RemoteError('cancelled'));
  }

  #ended(code) {
    if (this.#infoTimer !== 0) this.#refuse(new RemoteError(code === 'tampered' ? 'tampered' : 'network'));
    else if (this.#state === 'open') this.#finish(code, messageFor(code), code === 'remote');
    else this.#teardown();
  }

  #finish(code, reason, byRemote) {
    if (this.#state !== 'open') return;
    if (!byRemote) this.#unreleased = this.#input.unreleased(this.#connection.heardAt) ?? this.#config.release ?? null;
    this.#state = 'closed';
    this.#teardown();
    this.#input.forget();
    this.#emit('state', { state: 'closed', previous: 'open' });
    this.#emit('closed', { code, reason, byRemote });
  }

  #teardown() {
    for (const timer of this.#timers) clearTimeout(timer);
    this.#timers = [];
    this.#stopExpecting();
    if (this.#connection) this.#connection.close();
    for (const finish of [...this.#requests.values()]) finish(null);
    for (const finish of [...this.#probes.values()]) finish(false);
    this.#pointer = null;
    this.#painter = null;
    this.#shapes.clear();
  }

  #receive(kind, body) {
    try {
      this.#handle(kind, new Reader(body));
    } catch (error) {
      console.warn('message ' + kind, error);
      if (kind !== Type.SessionInfo || this.#infoTimer === 0) return;
      this.#say(NO_ANSWER);
      this.#refuse(new RemoteError('version'));
    }
  }

  #handle(kind, r) {
    switch (kind) {
      case Type.Ping:
        this.#send(Type.Pong, w => w.raw(r.raw(8)));
        break;
      case Type.Pong:
        this.#pong(Number(r.i64()));
        break;
      case Type.CursorPos:
        this.#pointer = read.cursorPosition(r);
        this.#queuePointer();
        break;
      case Type.CursorShape:
        this.#addShape(read.cursorShape(r));
        break;
      case Type.SessionPending:
        if (this.#infoTimer === 0) break;
        this.#expectInfo(PERMISSION_MS);
        this.#progress('waiting', r.text(MAX_REASON) || 'Đang chờ máy kia chấp nhận...');
        break;
      case Type.SessionInfo:
        if (this.#infoTimer !== 0) this.#begin(read.sessionInfo(r));
        break;
      case Type.Disconnect:
        this.#dismissed(r.text(MAX_REASON));
        break;
      case Type.Notice: {
        const { level, text } = read.notice(r);
        this.#emit('notice', { level: LEVELS[level] || 'info', text });
        break;
      }
      case Type.Permissions:
        this.#setPermissions(r.u32());
        break;
      case Type.MonitorsChanged:
        this.#setMonitors(read.monitorsChanged(r));
        break;
      case Type.Clipboard:
        this.#receiveClipboard(read.clipboard(r));
        break;
      case Type.Chat:
        this.#emit('chat', read.chat(r));
        break;
      case Type.ActionResult:
        this.#answer(read.actionResult(r));
        break;
      case Type.SysInfoResult:
        this.#answer(read.systemInfo(r));
        break;
    }
  }

  #dismissed(text) {
    if (this.#infoTimer !== 0) this.#refuse(new RemoteError('refused', text || messageFor('refused')));
    else this.#finish('remote', text || messageFor('remote'), true);
  }

  #setPermissions(permissions) {
    const allowed = this.blockedReason() === null;
    this.#permissions = permissions;
    if (allowed && this.blockedReason() !== null) this.#input.forget();
    this.#emit('permissions', { can: this.can });
  }

  #setMonitors({ monitors, activeMonitor }) {
    this.#monitors = monitors;
    this.#emit('monitors', { monitors: this.monitors, active: activeMonitor });
    if (this.#options.monitor === activeMonitor) return;
    this.#options.monitor = activeMonitor;
    this.#emit('options', { options: this.options });
  }

  #receiveClipboard(content) {
    if (content.kind === 'text') content.text = content.text.replace(/\r\n/g, '\n');
    this.#emit('clipboard', content);
  }

  #ping() {
    this.#ticks = Math.max(this.#ticks + 1, Math.round(performance.now() * MICROSECONDS));
    this.#send(Type.Ping, w => w.i64(this.#ticks));
    return this.#ticks;
  }

  #pong(ticks) {
    const elapsed = performance.now() - ticks / MICROSECONDS;
    if (elapsed < 0 || elapsed > MAX_LATENCY_MS) return;
    this.#latency = this.#latency === 0 || elapsed * 2 < this.#latency ? elapsed : (this.#latency * 3 + elapsed) / 4;
    this.#stats.latencyMs = Math.max(1, Math.round(this.#latency));
    this.#connection.early = this.#decodeAverage < this.#latency;
    const finish = this.#probes.get(ticks);
    if (finish) finish(true);
  }

  #tick() {
    const now = performance.now();
    const { bytes, heardAt } = this.#connection;
    if (now - heardAt > SILENCE_MS) {
      this.#finish('inactive', messageFor('inactive'), false);
      return;
    }
    const last = this.#window;
    const seconds = Math.max(0.001, (now - last.at) / 1000);
    this.#stats.fps = Math.round(last.frames / seconds);
    this.#stats.receivedKBps = Math.round((bytes - last.bytes) / 1024 / seconds);
    if (last.frames > 0) this.#stats.decodeMs = Math.round(last.ms / last.frames * 10) / 10;
    this.#window = { at: now, frames: 0, ms: 0, bytes };
    this.#emit('stats', this.stats);
  }

  checkAlive(timeoutMs = 3000) {
    if (this.#state !== 'open') return Promise.resolve(false);
    return new Promise(resolve => {
      const started = performance.now();
      const ticks = this.#ping();
      const finish = alive => {
        clearTimeout(timer);
        this.#probes.delete(ticks);
        resolve(alive);
        if (!alive) this.#finish('network', messageFor('network'), false);
      };
      const timer = setTimeout(() => finish(this.#connection.heardAt - started > LATE_DATA_MS), timeoutMs);
      this.#probes.set(ticks, finish);
    });
  }

  #acknowledge(id, ms) {
    if (id !== this.#startedId) this.#send(Type.FrameAck, w => write.frameAck(w, id, ms));
  }

  #picture(message) {
    switch (message.type) {
      case 'started':
        this.#acknowledge(message.id, this.#decodeAverage);
        this.#startedId = message.id;
        break;
      case 'frame':
        if (this.#painting || message.images.some(image => image.encoded)) this.#paintLater(message);
        else this.#paint(message);
        break;
      case 'skipped':
        this.#acknowledge(message.id, 0);
        break;
      case 'broken':
        this.#acknowledge(message.id, 0);
        this.#recover(message.reason);
        break;
    }
  }

  #paintLater(message) {
    const decoding = Promise.all(message.images.map(image => image.encoded ? decodeHere(image.encoded) : image));
    decoding.catch(() => {});
    const turn = (this.#painting || Promise.resolve()).then(() => decoding).then(images => {
      if (this.#state !== 'closed') this.#paint({ ...message, images });
    }).catch(error => {
      this.#acknowledge(message.id, 0);
      this.#recover(error);
    }).then(() => {
      if (this.#painting === turn) this.#painting = null;
    });
    this.#painting = turn;
  }

  #paint({ id, width, height, key, ops, pixels, images, ms }) {
    const started = performance.now();
    try {
      if (width !== this.#width || height !== this.#height) this.#resize(width, height);
      this.#painter.paint(ops, pixels, images);
    } catch (error) {
      this.#acknowledge(id, 0);
      this.#recover(error);
      return;
    } finally {
      release(images);
      this.#connection.recycle(pixels);
    }
    const spent = ms + performance.now() - started;
    this.#acknowledge(id, spent);
    this.#decodeAverage = this.#decodeAverage === 0 ? spent : (this.#decodeAverage * 7 + spent) / 8;
    this.#window.frames++;
    this.#window.ms += spent;
    if (++this.#goodFrames >= GOOD_FRAMES) this.#failures = 0;
    if (this.#config.release) {
      this.#input.letGo(this.#config.release);
      this.#config.release = null;
    }
    if (!this.#handlers.has('frame')) return;
    const dirty = [];
    for (let i = 0; i < ops.length; i += OP_SIZE) dirty.push({ x: ops[i + 1], y: ops[i + 2], width: ops[i + 3], height: ops[i + 4] });
    this.#emit('frame', { width, height, keyFrame: key, dirty });
  }

  #resize(width, height) {
    this.#painter.resize(width, height);
    this.#width = width;
    this.#height = height;
    this.#input.resized();
    this.#emit('resize', { width, height });
    const { scale } = this.#options;
    if (width * height <= SAFE_CANVAS_PIXELS || scale <= MIN_SCALE || this.#painter.usable()) return;
    this.setOptions({ scale: Math.floor(scale * Math.sqrt(SAFE_CANVAS_PIXELS / (width * height))) });
    this.#emit('notice', { level: 'warning', text: 'Màn hình quá lớn cho thiết bị này, đã giảm độ phân giải xuống ' + this.#options.scale + '%' });
  }

  #recover(reason) {
    if (this.#state !== 'open') return;
    console.warn('frame', reason);
    this.#goodFrames = 0;
    if (++this.#failures <= MAX_FAILURES) {
      this.refresh();
      return;
    }
    this.#say(messageFor('decode'));
    this.#finish('decode', messageFor('decode'), false);
  }

  #addShape(shape) {
    const shapes = this.#shapes;
    const current = this.#pointer ? this.#pointer.shapeId : 0;
    shapes.delete(shape.id);
    shapes.set(shape.id, shape);
    if (shapes.size > MAX_SHAPES) shapes.delete([...shapes.keys()].find(id => id !== current));
    if (current === shape.id) this.#queuePointer();
  }

  #queuePointer() {
    if (this.#pointerQueued) return;
    this.#pointerQueued = true;
    onNextPaint(() => {
      this.#pointerQueued = false;
      if (!this.#pointer) return;
      const { x, y, visible, shapeId } = this.#pointer;
      this.#emit('cursor', { x, y, visible, shape: this.#shapes.get(shapeId) || null });
    });
  }

  #mergeOptions(base, partial) {
    const wanted = partial || {};
    const options = { ...base };
    if (QUALITIES.includes(wanted.quality)) options.quality = wanted.quality;
    if (wanted.fps !== undefined) options.fps = clampNumber(wanted.fps, 1, 60, base.fps);
    if (wanted.scale !== undefined) options.scale = clampNumber(wanted.scale, MIN_SCALE, 100, base.scale);
    if (Number.isInteger(wanted.monitor) && wanted.monitor >= -1) options.monitor = wanted.monitor;
    for (const name of ['grayscale', 'viewOnly', 'clipboardSync']) if (wanted[name] !== undefined) options[name] = Boolean(wanted[name]);
    if (this.#viewMode) options.viewOnly = true;
    return options;
  }

  setOptions(partial) {
    const before = this.#options;
    const options = this.#mergeOptions(before, partial);
    if (this.#state === 'open' && !this.#hasMonitor(options.monitor)) options.monitor = before.monitor;
    if (Object.keys(options).every(name => options[name] === before[name])) return this.options;
    const allowed = this.blockedReason() === null;
    this.#options = options;
    this.#sendOptions();
    if (allowed && options.viewOnly) this.#input.forget();
    this.#emit('options', { options: this.options });
    return this.options;
  }

  #sendOptions() {
    if (this.#info) this.#send(Type.SessionOptions, w => write.sessionOptions(w, { ...this.#options, quality: QUALITIES.indexOf(this.#options.quality) }));
  }

  refresh() {
    return this.#state === 'open' && this.#send(Type.RequestKeyFrame);
  }

  screenshot() {
    const { canvas } = this.#config;
    return new Promise((resolve, reject) => {
      const fail = () => reject(new Error('Chưa có hình ảnh để chụp'));
      if (!canvas || this.#width === 0) fail();
      else canvas.toBlob(blob => blob ? resolve(blob) : fail(), 'image/png');
    });
  }

  move(x, y) {
    return this.#input.move(x, y);
  }

  down(x, y, button = 0) {
    return this.#input.down(x, y, button);
  }

  up(x, y, button = 0) {
    return this.#input.up(x, y, button);
  }

  click(x, y, button = 0, count = 1) {
    return this.#input.click(x, y, button, count);
  }

  wheel(x, y, dy, dx = 0) {
    return this.#input.wheel(x, y, dy, dx);
  }

  wheelEnd() {
    return this.#input.wheelEnd();
  }

  keyDown(vk) {
    return this.#input.keyDown(vk);
  }

  keyUp(vk) {
    return this.#input.keyUp(vk);
  }

  keyTap(vk) {
    return this.#input.keyTap(vk);
  }

  combo(keys) {
    return this.#input.combo(keys);
  }

  typeText(text) {
    return this.#input.typeText(text);
  }

  releaseAll() {
    return this.#input.releaseAll();
  }

  touch(contacts) {
    return this.#input.touch(contacts);
  }

  sendClipboardText(value) {
    if (!this.can.clipboard) return false;
    const text = String(value ?? '').replace(/\r\n?|\n/g, '\r\n');
    if (text.length > MAX_CLIPBOARD) {
      this.#emit('notice', { level: 'warning', text: 'Văn bản quá dài nên không gửi được sang máy kia' });
      return false;
    }
    const { outbox } = this.#connection;
    const packed = packText(text);
    const body = result => write.clipboardText(outbox.begin(Type.Clipboard), result);
    if (packed instanceof Promise) {
      outbox.later(packed.then(result => body(result).take()));
    } else {
      body(packed);
      outbox.commit();
    }
    return true;
  }

  requestClipboard() {
    return this.can.clipboard && this.#send(Type.ClipboardRequest);
  }

  sendChat(value) {
    const text = String(value ?? '');
    if (this.#state !== 'open' || text.trim() === '') return false;
    if (text.length > MAX_CHAT) this.#emit('notice', { level: 'warning', text: 'Tin nhắn quá dài nên chỉ gửi 20.000 ký tự đầu tiên' });
    return this.#send(Type.Chat, w => write.chat(w, this.#viewerName(), cutText(text, MAX_CHAT), Date.now()));
  }

  #ask(type, fill) {
    const requestId = ++this.#requestId;
    return new Promise(resolve => {
      const finish = answer => {
        clearTimeout(timer);
        this.#requests.delete(requestId);
        resolve(answer);
      };
      const timer = setTimeout(() => finish(undefined), REQUEST_MS);
      this.#requests.set(requestId, finish);
      this.#send(type, w => {
        w.i32(requestId);
        if (fill) fill(w);
      });
    });
  }

  #answer(result) {
    const finish = this.#requests.get(result.requestId);
    if (finish) finish(result);
  }

  async systemAction(name) {
    const failed = message => ({ ok: false, message });
    if (this.#state !== 'open') return failed(LOST);
    const action = Object.hasOwn(ACTIONS, name) ? ACTIONS[name] : 0;
    if (action === 0) return failed('Thao tác này không được hỗ trợ');
    const { lock, tools } = this.can;
    if (!(name === 'lock' || name === 'ctrlAltDel' ? lock : tools)) return failed(NO_TOOLS);
    const answer = await this.#ask(Type.SystemAction, w => w.u8(action));
    return answer ? { ok: answer.ok, message: answer.message } : failed(answer === null ? LOST : SLOW);
  }

  async #actionFromKeys(name) {
    const { ok, message } = await this.systemAction(name);
    const texts = name === 'lock' ? ['Đã khóa máy kia', 'Không khóa được máy kia'] : ['Đã gửi Ctrl+Alt+Del sang máy kia', 'Không gửi được Ctrl+Alt+Del'];
    this.#emit('notice', { level: ok ? 'info' : 'warning', text: message || texts[ok ? 0 : 1] });
  }

  async systemInfo() {
    const failed = message => ({ ok: false, message, items: [] });
    if (this.#state !== 'open') return failed(LOST);
    if (!this.can.tools) return failed(NO_TOOLS);
    const answer = await this.#ask(Type.SysInfo);
    if (!answer) return failed(answer === null ? LOST : SLOW);
    const { items } = answer;
    return items.length === 1 && items[0].key === 'Lỗi' ? failed(items[0].value) : { ok: true, message: '', items };
  }
}
