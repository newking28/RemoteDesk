import { VK, vkFromEvent } from '../core/index.js';
import { el } from './dom.js';
import { isApple } from './platform.js';
import { TextBridge } from './typing.js';

const MODIFIER_KEYS = new Set([VK.SHIFT, VK.CONTROL, VK.MENU, VK.LWIN, VK.RWIN]);
const SPECIAL = new Set([
  VK.ESCAPE, VK.TAB, VK.LEFT, VK.UP, VK.RIGHT, VK.DOWN, VK.HOME, VK.END, VK.PRIOR, VK.NEXT, VK.DELETE, VK.INSERT,
  VK.SNAPSHOT, VK.PAUSE, VK.APPS, ...Array.from({ length: 12 }, (_, i) => VK['F' + (i + 1)])
]);

const UNDO = /^history/;
const PASTE_GUARD_MS = 800;
const CARET_MS = 200;

const typesText = node => Boolean(node) && (node.tagName === 'TEXTAREA' || node.tagName === 'SELECT' || (node.tagName === 'INPUT' && !/checkbox|radio|button/.test(node.type)));

export class Keyboard {
  #remote;
  #bridge;
  #enabled;
  #onToggle;
  #onEscape;
  #gesturing;
  #pressed = new Map();
  #handledEnter = false;
  #keepUntil = 0;
  #touchedAt = -Infinity;
  #caretTimer = 0;

  constructor({ remote, store, preview, enabled, gesturing, onToggle, onEscape }) {
    this.#remote = remote;
    this.#enabled = enabled;
    this.#onToggle = onToggle;
    this.#onEscape = onEscape;
    this.#gesturing = gesturing;
    this.field = el('textarea', {
      id: 'typing',
      class: 'ghost',
      rows: '1',
      autocomplete: 'off',
      autocorrect: 'off',
      autocapitalize: 'none',
      spellcheck: 'false',
      writingsuggestions: 'false',
      enterkeyhint: 'enter',
      tabindex: '-1',
      'data-gramm': 'false',
      'aria-label': 'Gõ phím sang máy kia'
    });
    this.#bridge = new TextBridge({
      field: this.field,
      type: text => remote.typeText(text),
      backspace: count => remote.backspace(count),
      held: () => remote.holdsCommand,
      preview,
      holdWords: store.prefs.holdWords,
      learned: () => store.setPrefs({ holdWords: true })
    });
    this.#listen();
  }

  get open() {
    return document.activeElement === this.field;
  }

  get controlDown() {
    return [...this.#pressed.values()].includes(VK.CONTROL);
  }

  show() {
    this.#bridge.open();
    this.field.focus({ preventScroll: true });
  }

  hide() {
    this.#keepUntil = 0;
    this.field.blur();
  }

  hold() {
    if (this.open) this.#keepUntil = performance.now() + 350;
  }

  touched() {
    this.#touchedAt = performance.now();
  }

  toggle() {
    if (this.open) this.hide();
    else this.show();
  }

  settle() {
    if (this.open || this.#bridge.pending) this.#bridge.settle();
  }

  reset() {
    this.#pressed.clear();
    this.#bridge.discard();
  }

  #listen() {
    const { field } = this;
    field.addEventListener('focus', () => {
      this.#bridge.open();
      this.#onToggle(true);
    });
    field.addEventListener('blur', () => {
      if (performance.now() < this.#keepUntil && !document.hidden) {
        this.#keepUntil = 0;
        field.focus({ preventScroll: true });
        if (this.open) return;
      }
      this.#bridge.settle();
      this.#onToggle(false);
    });
    field.addEventListener('compositionstart', () => this.#bridge.compose(true));
    field.addEventListener('compositionend', () => this.#bridge.compose(false));
    field.addEventListener('beforeinput', event => {
      if (UNDO.test(event.inputType) || (event.inputType === 'insertFromPaste' && this.#slipped())) {
        event.preventDefault();
        return;
      }
      if (event.inputType !== 'insertLineBreak' && event.inputType !== 'insertParagraph') return;
      if (event.cancelable) {
        event.preventDefault();
        this.#enter();
      }
    });
    field.addEventListener('input', event => {
      const kind = event.inputType ?? '';
      if (UNDO.test(kind)) this.#bridge.discard();
      else this.#bridge.input(kind);
    });
    field.addEventListener('keydown', event => this.#fieldKey(event));
    document.addEventListener('selectionchange', () => {
      clearTimeout(this.#caretTimer);
      if (this.open) this.#caretTimer = setTimeout(() => this.open && this.#bridge.steady(), CARET_MS);
    });
    document.addEventListener('keydown', event => this.#down(event));
    document.addEventListener('keyup', event => this.#up(event));
    document.addEventListener('keypress', event => this.#press(event));
    window.addEventListener('blur', () => this.#forget());
  }

  #slipped() {
    return this.#gesturing() || performance.now() - this.#touchedAt < PASTE_GUARD_MS;
  }

  #enter() {
    if (this.#handledEnter) return;
    this.#handledEnter = true;
    setTimeout(() => {
      this.#handledEnter = false;
    }, 0);
    this.#bridge.settle();
    this.#remote.keyTap(VK.RETURN);
  }

  #fieldKey(event) {
    if (event.isComposing || event.keyCode === 229) return;
    if (event.key === 'Enter') {
      event.preventDefault();
      this.#enter();
      return;
    }
    const vk = vkFromEvent(event);
    if (!vk || MODIFIER_KEYS.has(vk)) return;
    const command = !event.getModifierState?.('AltGraph') && (event.ctrlKey || event.metaKey || (event.altKey && !isApple));
    if (!command && !SPECIAL.has(vk)) return;
    event.preventDefault();
    const keys = [];
    if (event.ctrlKey || (isApple && event.metaKey)) keys.push(VK.CONTROL);
    if (event.altKey) keys.push(VK.MENU);
    if (event.shiftKey) keys.push(VK.SHIFT);
    if (event.metaKey && !isApple) keys.push(VK.LWIN);
    keys.push(vk);
    this.#remote.combo(keys);
  }

  #down(event) {
    if (!this.#enabled() || typesText(document.activeElement) || event.isComposing) return;
    let vk = vkFromEvent(event);
    if (!vk) return;
    if (document.activeElement?.closest?.('button, a, [role=switch]') && (vk === VK.RETURN || vk === VK.SPACE || vk === VK.TAB)) return;
    if (vk === VK.ESCAPE && this.#onEscape()) {
      event.preventDefault();
      return;
    }
    const meta = vk === VK.LWIN || vk === VK.RWIN;
    if (isApple && meta) vk = VK.CONTROL;
    event.preventDefault();
    if (isApple && event.metaKey && !meta) {
      this.#remote.keyTap(vk);
      return;
    }
    this.#pressed.set(event.code, vk);
    this.#remote.keyDown(vk);
  }

  #press(event) {
    if (!this.#enabled() || typesText(document.activeElement) || event.ctrlKey || event.metaKey) return;
    if (document.activeElement?.closest?.('button, a, [role=switch]') || Array.from(event.key ?? '').length !== 1) return;
    event.preventDefault();
    this.#remote.before();
    this.#remote.typeText(event.key);
  }

  #up(event) {
    const vk = this.#pressed.get(event.code);
    if (!vk) return;
    this.#pressed.delete(event.code);
    event.preventDefault();
    this.#remote.keyUp(vk);
  }

  #forget() {
    if (!this.#pressed.size) return;
    this.#pressed.clear();
    this.#remote.releaseAll();
  }
}
