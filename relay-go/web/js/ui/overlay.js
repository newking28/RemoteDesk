import { button, el, iconButton } from './dom.js';
import { icon } from './icons.js';

const LEVEL_ICONS = { info: null, success: 'check', warning: 'alert', error: 'alert' };
const DURATION = { info: 3000, success: 3000, warning: 7000, error: 9000 };

export class Toasts {
  #items = [];

  constructor() {
    this.node = el('div', { id: 'toasts', class: 'toasts', role: 'status', 'aria-live': 'polite' });
  }

  show(text, { level = 'info', duration, action = null, key = text } = {}) {
    const message = String(text ?? '').trim();
    if (!message) return;
    const time = duration ?? DURATION[level] + Math.min(4000, Math.max(0, message.length - 60) * 40);
    const same = this.#items.find(item => item.key === key);
    if (same) {
      clearTimeout(same.timer);
      this.#items = this.#items.filter(item => item !== same);
      same.node.remove();
    }
    const label = el('span', { class: 'toast-text', text: message });
    const item = { key, timer: 0 };
    const name = LEVEL_ICONS[level];
    item.node = el('div', { class: 'toast ' + level }, name ? icon(name) : null, label, action
      ? el('button', {
        type: 'button',
        class: 'toast-action',
        text: action.label,
        on: {
          click: () => {
            this.#drop(item);
            action.run();
          }
        }
      })
      : null);
    item.node.addEventListener('click', event => {
      if (!event.target.closest('button')) this.#drop(item);
    });
    this.#items.push(item);
    this.node.append(item.node);
    while (this.#items.length > 2) this.#drop(this.#items[0]);
    this.#arm(item, time);
  }

  hide(key) {
    const item = this.#items.find(entry => entry.key === key);
    if (item) this.#drop(item);
  }

  clear() {
    for (const item of [...this.#items]) this.#drop(item);
  }

  #arm(item, time) {
    clearTimeout(item.timer);
    item.timer = setTimeout(() => this.#drop(item), time);
  }

  #drop(item) {
    clearTimeout(item.timer);
    this.#items = this.#items.filter(entry => entry !== item);
    item.node.classList.add('leaving');
    setTimeout(() => item.node.remove(), 180);
  }
}

export class Overlays {
  #stack = [];

  constructor(app) {
    this.app = app;
    this.node = el('div', { id: 'overlays', class: 'overlays' });
    document.addEventListener('keydown', event => {
      if (event.key !== 'Escape' || !this.#stack.length) return;
      event.preventDefault();
      event.stopImmediatePropagation();
      this.#stack.at(-1).dismiss();
    }, true);
  }

  get open() {
    return this.#stack.length > 0;
  }

  dismissTop() {
    this.#stack.at(-1)?.dismiss();
  }

  closeAll() {
    for (const entry of [...this.#stack].reverse()) entry.dismiss();
  }

  show(box, { kind = 'dialog', onDismiss = () => {}, label, focus = null, sticky = false } = {}) {
    const before = document.activeElement;
    box.classList.add('box', kind);
    box.setAttribute('role', 'dialog');
    box.setAttribute('aria-modal', 'true');
    if (label) box.setAttribute('aria-label', label);
    const shade = el('div', { class: 'shade ' + kind }, box);
    const entry = { shade, closed: false };
    entry.close = () => {
      if (entry.closed) return;
      entry.closed = true;
      this.#stack = this.#stack.filter(item => item !== entry);
      if (shade.contains(document.activeElement)) document.activeElement.blur();
      shade.classList.add('leaving');
      setTimeout(() => shade.remove(), 200);
      this.#guard();
      if (before?.isConnected && !before.matches('input, textarea')) before.focus?.({ preventScroll: true });
    };
    entry.dismiss = () => {
      entry.close();
      onDismiss();
    };
    shade.addEventListener('click', event => {
      if (event.target === shade && !sticky) entry.dismiss();
    });
    this.#stack.push(entry);
    this.node.append(shade);
    this.#guard();
    if (focus) focus.focus({ preventScroll: true });
    return entry.close;
  }

  #guard() {
    const top = this.#stack.at(-1);
    for (const child of this.app.children) if (child !== this.node && child.id !== 'toasts') child.inert = Boolean(top);
    for (const entry of this.#stack) entry.shade.inert = entry !== top;
  }

  confirm({ title, message, ok = 'Đồng ý', cancel = 'Hủy', danger = false }) {
    return new Promise(resolve => {
      const accept = button(ok, { className: danger ? 'danger' : 'primary', id: 'confirm-ok', onClick: () => finish(true) });
      const box = el('div', {}, el('h2', { text: title }), message ? el('p', { text: message }) : null,
        el('div', { class: 'row' }, button(cancel, { className: 'secondary', id: 'confirm-cancel', onClick: () => finish(false) }), accept));
      const close = this.show(box, { kind: 'alert', label: title, onDismiss: () => resolve(false) });
      const finish = value => {
        close();
        resolve(value);
      };
    });
  }

  menu({ title, note, items }) {
    const list = el('div', { class: 'menu-list' });
    const box = el('div', {}, el('header', { class: 'sheet-head' }, el('div', {}, el('h2', { text: title }), note ? el('p', { text: note }) : null), iconButton('close', 'Đóng', () => close())), list);
    for (const item of items.filter(Boolean)) {
      list.append(el('button', {
        type: 'button',
        class: item.danger ? 'menu-item danger' : 'menu-item',
        data: { action: item.name ?? '' },
        on: {
          click: () => {
            close();
            item.run();
          }
        }
      }, icon(item.icon), el('span', { text: item.label })));
    }
    const close = this.show(box, { kind: 'sheet', label: title });
    return close;
  }

  sheet({ title, note, content, actions = [], onDismiss, dark = false, focus, className = '' }) {
    const box = el('div', { class: (dark ? 'dark ' : '') + className },
      el('header', { class: 'sheet-head' }, el('div', {}, el('h2', { text: title }), note ? el('p', { text: note }) : null), iconButton('close', 'Đóng', () => {
        close();
        onDismiss?.();
      })),
      el('div', { class: 'sheet-body' }, content),
      actions.length ? el('footer', { class: 'sheet-foot row' }, actions) : null);
    const close = this.show(box, { kind: 'sheet', label: title, onDismiss, focus });
    return close;
  }
}
