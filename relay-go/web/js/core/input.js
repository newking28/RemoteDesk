import { MouseKind, Type, write } from './messages.js';
import { VK, keysForCharacter } from './keys.js';

const NAMES = ['ctrl', 'alt', 'shift', 'win'];
const MODIFIER_KEYS = [VK.CONTROL, VK.MENU, VK.SHIFT, VK.LWIN];
const CTRL = 0;
const ALT = 1;
const WIN = 3;
const FAMILIES = new Map([
  [VK.CONTROL, 0], [0xa2, 0], [0xa3, 0], [VK.MENU, 1], [0xa4, 1], [0xa5, 1], [VK.SHIFT, 2], [0xa0, 2], [0xa1, 2], [VK.LWIN, 3], [VK.RWIN, 3]
]);
const MENU_MASK = 0xe8;
const PACKET = 0xe7;
const RELOCK_MS = 400;
const MOVE_INTERVAL_MS = 8;
const STALLED_RETRY_MS = 15;
const MAX_WHEEL = 32000;
const MAX_COMBO = 16;
const MAX_CONTACTS = 10;
const MAX_TEXT = 100000;
const TOUCH_FLAGS = { down: 1, move: 2, up: 4, cancel: 12 };

const validKey = vk => Number.isInteger(vk) && vk > 0 && vk <= 0xfe && vk !== PACKET;
const validButton = button => Number.isInteger(button) && button >= 0 && button <= 4;
const familyOf = vk => FAMILIES.has(vk) ? FAMILIES.get(vk) : -1;

function clampTo(value, size) {
  const whole = Math.floor(value);
  return whole > 0 ? Math.min(whole, size - 1) : 0;
}

export function cutText(text, limit) {
  if (text.length <= limit) return text;
  const last = text.charCodeAt(limit - 1);
  return text.slice(0, last >= 0xd800 && last < 0xdc00 ? limit - 1 : limit);
}

export class Input {
  constructor(host) {
    this.host = host;
    this.modes = ['off', 'off', 'off', 'off'];
    this.usedAt = [0, 0, 0, 0];
    this.keys = new Set();
    this.swallowed = new Set();
    this.moving = false;
    this.nextX = 0;
    this.nextY = 0;
    this.lastX = -1;
    this.lastY = -1;
    this.sentAt = 0;
    this.timer = 0;
    this.wheelX = 0;
    this.wheelY = 0;
    this.contacts = null;
    this.downs = new Map();
  }

  get state() {
    const [ctrl, alt, shift, win] = this.modes;
    return { ctrl, alt, shift, win };
  }

  ready() {
    return this.host.width > 0 && this.host.allowed();
  }

  sendMouse(kind, button, x, y, delta) {
    const { outbox } = this.host;
    write.mouse(outbox.begin(Type.Mouse), kind, button, x, y, delta);
    outbox.commit();
    this.lastX = x;
    this.lastY = y;
    this.sentAt = performance.now();
    if (kind === MouseKind.Down || kind === MouseKind.Up) this.track({ button, x, y }, kind === MouseKind.Down);
  }

  sendKey(vk, up) {
    const { outbox } = this.host;
    write.key(outbox.begin(Type.Key), vk, up);
    outbox.commit();
    this.track({ vk }, !up);
  }

  track(item, down) {
    const id = item.vk ?? -1 - item.button;
    if (down) this.downs.set(id, { ...item, until: Infinity });
    else if (this.downs.has(id)) this.downs.set(id, { ...item, until: performance.now() });
  }

  unreleased(heardAt) {
    const items = [...this.downs.values()].filter(item => item.until > heardAt);
    return items.length > 0 ? items.map(({ until, ...item }) => item) : null;
  }

  letGo(items) {
    if (!this.ready()) return;
    if (items.some(({ vk }) => familyOf(vk) === ALT || familyOf(vk) === WIN)) {
      this.sendKey(MENU_MASK, false);
      this.sendKey(MENU_MASK, true);
    }
    for (const { vk, button, x, y } of items) {
      if (vk === undefined) this.sendMouse(MouseKind.Up, button, clampTo(x, this.host.width), clampTo(y, this.host.height), 0);
      else this.sendKey(vk, true);
    }
  }

  aim(x, y) {
    this.nextX = clampTo(x, this.host.width);
    this.nextY = clampTo(y, this.host.height);
    this.moving = true;
  }

  move(x, y) {
    if (!this.ready()) return false;
    this.aim(x, y);
    if (this.timer === 0) this.pump();
    return true;
  }

  pump() {
    this.timer = 0;
    if (!this.moving && !this.contacts) return;
    if (!this.ready()) {
      this.moving = false;
      this.contacts = null;
      return;
    }
    const wait = this.host.outbox.stalled ? STALLED_RETRY_MS : this.sentAt + MOVE_INTERVAL_MS - performance.now();
    if (wait > 0) this.timer = setTimeout(() => this.pump(), Math.ceil(wait));
    else this.flush();
  }

  flush() {
    const { contacts } = this;
    if (contacts) {
      this.contacts = null;
      this.sendTouch(contacts);
    }
    if (!this.moving) return;
    this.moving = false;
    if (this.nextX !== this.lastX || this.nextY !== this.lastY) this.sendMouse(MouseKind.Move, 0, this.nextX, this.nextY, 0);
  }

  button(kind, x, y, button) {
    if (!validButton(button) || !this.ready()) return false;
    this.aim(x, y);
    this.flush();
    this.sendMouse(kind, button, this.lastX, this.lastY, 0);
    return true;
  }

  down(x, y, button) {
    return this.button(MouseKind.Down, x, y, button);
  }

  up(x, y, button) {
    if (!this.button(MouseKind.Up, x, y, button)) return false;
    this.releaseOnce();
    return true;
  }

  click(x, y, button, count) {
    const times = Math.max(1, Math.min(10, Math.floor(count) || 1));
    for (let i = 0; i < times; i++) {
      if (!this.button(MouseKind.Down, x, y, button)) return false;
      this.button(MouseKind.Up, x, y, button);
    }
    this.releaseOnce();
    return true;
  }

  wheel(x, y, dy, dx) {
    if (!this.ready()) return false;
    this.wheelY += Number(dy) || 0;
    this.wheelX += Number(dx) || 0;
    const vertical = Math.trunc(this.wheelY);
    const horizontal = Math.trunc(this.wheelX);
    if (vertical === 0 && horizontal === 0) return true;
    this.wheelY -= vertical;
    this.wheelX -= horizontal;
    this.aim(x, y);
    this.flush();
    this.roll(MouseKind.Wheel, vertical);
    this.roll(MouseKind.HorizontalWheel, horizontal);
    return true;
  }

  roll(kind, total) {
    for (let left = total; left !== 0;) {
      const part = Math.max(-MAX_WHEEL, Math.min(MAX_WHEEL, left));
      left -= part;
      this.sendMouse(kind, 0, this.lastX, this.lastY, part);
    }
  }

  wheelEnd() {
    this.wheelX = 0;
    this.wheelY = 0;
    if (!this.host.allowed()) return false;
    this.releaseOnce();
    return true;
  }

  holds(index) {
    if (this.modes[index] !== 'off') return true;
    for (const vk of this.keys) if (familyOf(vk) === index) return true;
    return false;
  }

  takeAction(vk) {
    const ctrl = this.holds(CTRL);
    const alt = this.holds(ALT);
    const secure = vk === VK.DELETE && ctrl && alt;
    const lock = vk === VK.L && this.holds(WIN) && !ctrl && !alt;
    if (!secure && !lock) return false;
    if (!this.swallowed.has(vk)) this.host.action(secure ? 'ctrlAltDel' : 'lock');
    this.swallowed.add(vk);
    return true;
  }

  keyDown(vk) {
    if (!validKey(vk) || !this.host.allowed()) return false;
    this.flush();
    if (familyOf(vk) < 0 && this.takeAction(vk)) return true;
    this.sendKey(vk, false);
    this.keys.add(vk);
    return true;
  }

  keyUp(vk) {
    if (!validKey(vk)) return false;
    this.keys.delete(vk);
    const swallowed = this.swallowed.delete(vk);
    if (!this.host.allowed()) return false;
    this.flush();
    if (!swallowed) this.sendKey(vk, true);
    const family = familyOf(vk);
    if (family < 0) this.releaseOnce();
    else if (this.modes[family] !== 'off') this.setMode(family, 'off');
    return true;
  }

  keyTap(vk) {
    if (!this.keyDown(vk)) return false;
    this.keyUp(vk);
    this.releaseOnce();
    return true;
  }

  combo(keys) {
    const list = Array.from(keys || []);
    if (list.length < 1 || list.length > MAX_COMBO || !list.every(validKey) || !this.host.allowed()) return false;
    this.flush();
    const held = NAMES.map((_, index) => this.holds(index));
    const wanted = held.slice();
    const others = [];
    for (const vk of list) {
      const family = familyOf(vk);
      if (family < 0) others.push(vk);
      else wanted[family] = true;
    }
    const onlyLock = others.length > 0 && others.every(vk => vk === VK.L) && wanted[WIN] && !wanted[CTRL] && !wanted[ALT];
    if (wanted[CTRL] && wanted[ALT] && others.includes(VK.DELETE)) this.host.action('ctrlAltDel');
    else if (onlyLock) this.host.action('lock');
    else this.sendCombo([...new Set(list)].filter(vk => familyOf(vk) < 0 || !held[familyOf(vk)]));
    this.releaseOnce();
    return true;
  }

  sendCombo(keys) {
    if (keys.length === 0) return;
    const { outbox } = this.host;
    write.combo(outbox.begin(Type.KeyCombo), keys);
    outbox.commit();
  }

  typeText(value) {
    const text = String(value ?? '').replace(/\r\n?/g, '\n');
    if (text === '' || !this.host.allowed()) return false;
    if (text.length === 1 && (this.holds(CTRL) || this.holds(ALT) || this.holds(WIN))) {
      const keys = keysForCharacter(text);
      if (keys) return this.combo(keys);
    }
    this.flush();
    this.releaseOnce();
    const { outbox } = this.host;
    outbox.begin(Type.Text).string(cutText(text, MAX_TEXT));
    outbox.commit();
    if (text.length > MAX_TEXT) this.host.notice('warning', 'Văn bản quá dài nên chỉ gửi 100.000 ký tự đầu tiên');
    return true;
  }

  setMode(index, mode, usedAt = 0) {
    this.modes[index] = mode;
    this.usedAt[index] = usedAt;
    this.host.modifiersChanged(this.state);
  }

  tap(name) {
    const index = NAMES.indexOf(name);
    if (index < 0 || !this.host.allowed()) return false;
    const mode = this.modes[index];
    if (mode === 'once') {
      this.setMode(index, 'locked');
      return true;
    }
    this.flush();
    this.sendKey(MODIFIER_KEYS[index], mode === 'locked');
    const quick = this.usedAt[index] > 0 && performance.now() - this.usedAt[index] <= RELOCK_MS;
    this.setMode(index, mode === 'locked' ? 'off' : quick ? 'locked' : 'once');
    return true;
  }

  releaseOnce() {
    let changed = false;
    for (let i = NAMES.length - 1; i >= 0; i--) {
      if (this.modes[i] !== 'once') continue;
      this.sendKey(MODIFIER_KEYS[i], true);
      this.modes[i] = 'off';
      this.usedAt[i] = performance.now();
      changed = true;
    }
    if (changed) this.host.modifiersChanged(this.state);
  }

  releaseModifiers() {
    if (!this.host.allowed()) return false;
    if (this.modes.every(mode => mode === 'off')) return true;
    this.flush();
    if (this.modes[WIN] !== 'off' || this.modes[ALT] !== 'off') {
      this.sendKey(MENU_MASK, false);
      this.sendKey(MENU_MASK, true);
    }
    for (let i = NAMES.length - 1; i >= 0; i--) if (this.modes[i] !== 'off') this.sendKey(MODIFIER_KEYS[i], true);
    this.forgetModifiers();
    return true;
  }

  forgetModifiers() {
    const changed = this.modes.some(mode => mode !== 'off');
    this.modes.fill('off');
    this.usedAt.fill(0);
    if (changed) this.host.modifiersChanged(this.state);
  }

  releaseAll() {
    this.forget();
    if (!this.host.allowed()) return false;
    this.host.outbox.begin(Type.ReleaseAll);
    this.host.outbox.commit();
    return true;
  }

  forget() {
    clearTimeout(this.timer);
    this.timer = 0;
    this.moving = false;
    this.contacts = null;
    this.keys.clear();
    this.swallowed.clear();
    this.wheelX = 0;
    this.wheelY = 0;
    this.lastX = -1;
    const now = performance.now();
    for (const item of this.downs.values()) item.until = Math.min(item.until, now);
    this.forgetModifiers();
  }

  resized() {
    this.moving = false;
    this.contacts = null;
    this.lastX = -1;
  }

  touch(list) {
    const contacts = Array.from(list || [], c => ({ id: c.id, x: clampTo(c.x, this.host.width), y: clampTo(c.y, this.host.height), flags: TOUCH_FLAGS[c.phase] }));
    if (contacts.length < 1 || contacts.length > MAX_CONTACTS || contacts.some(c => !c.flags) || !this.ready() || !this.host.touchable()) return false;
    if (contacts.every(c => c.flags === TOUCH_FLAGS.move)) {
      this.contacts = contacts;
      if (this.timer === 0) this.pump();
      return true;
    }
    this.contacts = null;
    this.flush();
    this.sendTouch(contacts);
    if (contacts.every(c => c.flags >= TOUCH_FLAGS.up)) this.releaseOnce();
    return true;
  }

  sendTouch(contacts) {
    const { outbox } = this.host;
    write.touch(outbox.begin(Type.Touch), contacts);
    outbox.commit();
    this.sentAt = performance.now();
  }
}
