import { VK } from '../core/index.js';
import { Emitter } from './dom.js';

export const MODIFIERS = [
  { name: 'ctrl', label: 'Ctrl', vk: VK.CONTROL },
  { name: 'alt', label: 'Alt', vk: VK.MENU },
  { name: 'shift', label: 'Shift', vk: VK.SHIFT },
  { name: 'win', label: 'Win', vk: VK.LWIN }
];

export class Remote {
  #link;
  #onRefused;
  #refusedAt = -Infinity;
  hasFrame = false;
  before = () => {};

  constructor(link, onRefused) {
    this.#link = link;
    this.#onRefused = onRefused;
  }

  get session() {
    return this.#link.session;
  }

  get blocked() {
    const session = this.session;
    return session ? session.blockedReason() : 'Phiên đã kết thúc';
  }

  ready() {
    return this.hasFrame && this.#link.isOpen && !this.blocked;
  }

  explain() {
    const now = performance.now();
    if (now - this.#refusedAt < 2500) return;
    this.#refusedAt = now;
    this.#onRefused(this.blocked ?? 'Chưa có hình ảnh từ máy kia');
  }

  #run(action) {
    this.before();
    return this.#send(action);
  }

  #send(action) {
    const session = this.session;
    const done = session ? action(session) : false;
    if (done === false) this.explain();
    return done !== false;
  }

  move(x, y) {
    return this.session?.move(x, y) ?? false;
  }

  down(x, y, button) {
    return this.#run(s => s.down(x, y, button));
  }

  up(x, y, button) {
    return this.session?.up(x, y, button) ?? false;
  }

  click(x, y, button, count = 1) {
    return this.#run(s => s.click(x, y, button, count));
  }

  wheel(x, y, dy, dx) {
    return this.session?.wheel(x, y, dy, dx) ?? false;
  }

  wheelEnd() {
    return this.session?.wheelEnd() ?? false;
  }

  keyDown(vk) {
    return this.#run(s => s.keyDown(vk));
  }

  keyUp(vk) {
    return this.session?.keyUp(vk) ?? false;
  }

  keyTap(vk) {
    return this.#run(s => s.keyTap(vk));
  }

  combo(keys) {
    const session = this.session;
    const secure = keys.length === 3 && keys.includes(VK.CONTROL) && keys.includes(VK.MENU) && keys.includes(VK.DELETE);
    if (secure && session && session.blockedReason() && session.can.ctrlAltDel) return session.systemAction('ctrlAltDel');
    if (keys.length === 1 && !MODIFIERS.some(m => m.vk === keys[0])) return this.keyTap(keys[0]);
    return this.#run(s => s.combo(keys));
  }

  typeText(text) {
    return this.#send(s => s.typeText(text));
  }

  backspace(count) {
    return this.#send(s => {
      for (let i = 0; i < count; i++) if (s.keyTap(VK.BACK) === false) return false;
      return true;
    });
  }

  tapModifier(name) {
    return this.#run(s => s.modifiers.tap(name));
  }

  get modifiers() {
    return this.session?.modifiers.state ?? { ctrl: 'off', alt: 'off', shift: 'off', win: 'off' };
  }

  get holdsCommand() {
    const { ctrl, alt, win } = this.modifiers;
    return ctrl !== 'off' || alt !== 'off' || win !== 'off';
  }

  releaseModifiers() {
    this.session?.modifiers.release();
  }

  releaseAll() {
    this.before();
    if (this.#link.isOpen) this.session.releaseAll();
  }
}

export class Mouse extends Emitter {
  #remote;
  #position;
  rightArmed = false;
  leftLocked = false;

  constructor(remote, position) {
    super();
    this.#remote = remote;
    this.#position = position;
  }

  armRight(on = !this.rightArmed) {
    if (on && !this.#remote.ready()) {
      this.#remote.explain();
      return;
    }
    if (this.rightArmed === on) return;
    this.rightArmed = on;
    this.emit('change');
  }

  takeRight() {
    if (!this.rightArmed) return false;
    this.rightArmed = false;
    this.emit('change');
    return true;
  }

  lockLeft(on = !this.leftLocked) {
    if (this.leftLocked === on) return;
    const { x, y } = this.#position();
    if (on) {
      if (!this.#remote.ready()) {
        this.#remote.explain();
        return;
      }
      if (!this.#remote.down(x, y, 0)) return;
    } else {
      this.#remote.up(x, y, 0);
    }
    this.leftLocked = on;
    this.emit('change');
  }

  clickHere(button, count = 1) {
    const { x, y } = this.#position();
    return this.#remote.click(x, y, button, count);
  }

  scroll(units) {
    const { x, y } = this.#position();
    if (!this.#remote.ready()) {
      this.#remote.explain();
      return;
    }
    this.#remote.wheel(x, y, units, 0);
  }

  scrollEnd() {
    this.#remote.wheelEnd();
  }

  reset() {
    const changed = this.rightArmed || this.leftLocked;
    this.rightArmed = false;
    this.leftLocked = false;
    if (changed) this.emit('change');
  }
}
