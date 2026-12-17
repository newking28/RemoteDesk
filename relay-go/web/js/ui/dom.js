import { icon } from './icons.js';

export function el(tag, props = {}, ...children) {
  const node = document.createElement(tag);
  for (const [key, value] of Object.entries(props)) {
    if (value === undefined || value === null || value === false) continue;
    if (key === 'class') node.className = value;
    else if (key === 'text') node.textContent = value;
    else if (key === 'value') node.value = value;
    else if (key === 'data') Object.assign(node.dataset, value);
    else if (key === 'on') for (const [type, handler] of Object.entries(value)) node.addEventListener(type, handler);
    else node.setAttribute(key, value === true ? '' : value);
  }
  node.append(...children.flat().filter(child => child !== null && child !== undefined && child !== false));
  return node;
}

export function button(label, { icon: name, className = '', onClick, id, title, ...rest } = {}) {
  return el('button', {
    type: 'button',
    id,
    class: ('button ' + className).trim(),
    'aria-label': label ? undefined : title,
    ...rest,
    on: { click: onClick }
  }, name ? icon(name) : null, label ? el('span', { class: 'label', text: label }) : null);
}

export function iconButton(name, title, onClick, className = '', rest = {}) {
  return el('button', { type: 'button', class: ('icon-button ' + className).trim(), 'aria-label': title, title, ...rest, on: { click: onClick } }, icon(name));
}

export function setPressed(node, pressed) {
  node.setAttribute('aria-pressed', pressed ? 'true' : 'false');
  node.classList.toggle('on', Boolean(pressed));
}

export function replaceIcon(node, name) {
  node.querySelector('.icon')?.replaceWith(icon(name));
}

export function toggle(label, { id, checked = false, hint = '', onChange, className = '' } = {}) {
  const input = el('input', { type: 'checkbox', id, role: 'switch', on: { change: () => onChange?.(input.checked) } });
  input.checked = checked;
  return Object.assign(el('label', { class: ('toggle ' + className).trim() },
    el('span', { class: 'toggle-text' }, el('span', { text: label }), hint ? el('small', { text: hint }) : null),
    input,
    el('span', { class: 'knob', 'aria-hidden': 'true' })), { input });
}

export function segments(options, { value, label, onChange, className = '' } = {}) {
  const buttons = new Map();
  const node = el('div', { class: ('segments ' + className).trim(), role: 'radiogroup', 'aria-label': label });
  const select = next => {
    node.dataset.value = String(next);
    for (const [key, item] of buttons) {
      const on = key === next;
      item.classList.toggle('on', on);
      item.setAttribute('aria-checked', on ? 'true' : 'false');
    }
  };
  for (const option of options) {
    const item = el('button', {
      type: 'button',
      role: 'radio',
      class: 'segment',
      data: { value: String(option.value) },
      on: {
        click: () => {
          select(option.value);
          onChange?.(option.value);
        }
      }
    }, option.icon ? icon(option.icon) : null, el('span', { text: option.label }));
    buttons.set(option.value, item);
    node.append(item);
  }
  select(value);
  return Object.assign(node, { select });
}

const inside = (event, node, slack = 14) => {
  const r = node.getBoundingClientRect();
  return event.clientX >= r.left - slack && event.clientX <= r.right + slack && event.clientY >= r.top - slack && event.clientY <= r.bottom + slack;
};

export function holdable(node, { tap, press, repeat, release, delay = 420, interval = 60 }) {
  let active = null;
  let touchedAt = -Infinity;
  const finish = (event, commit) => {
    if (!active || (event && event.pointerId !== active.id)) return;
    const { repeating, timer } = active;
    clearTimeout(timer);
    clearInterval(timer);
    active = null;
    touchedAt = performance.now();
    node.classList.remove('down');
    if (repeating) release?.();
    else if (commit) tap?.();
  };
  node.addEventListener('pointerdown', event => {
    if (active || node.disabled || event.button > 0) return;
    active = { id: event.pointerId, repeating: false, timer: 0 };
    node.classList.add('down');
    if (!press) return;
    active.timer = setTimeout(() => {
      if (!active) return;
      active.repeating = true;
      press();
      active.timer = repeat ? setInterval(repeat, interval) : 0;
    }, delay);
  });
  node.addEventListener('pointerup', event => finish(event, inside(event, node)));
  node.addEventListener('pointercancel', event => finish(event, false));
  node.addEventListener('contextmenu', event => event.preventDefault());
  node.addEventListener('click', event => {
    if (event.detail === 0 && !node.disabled && performance.now() - touchedAt > 700) tap?.();
  });
  return () => finish(null, false);
}

export function pressable(node, { press, release }) {
  let id = null;
  const end = event => {
    if (id === null || (event && event.pointerId !== id)) return;
    id = null;
    node.classList.remove('down');
    release?.();
  };
  node.addEventListener('pointerdown', event => {
    if (id !== null || node.disabled || event.button > 0) return;
    id = event.pointerId;
    node.classList.add('down');
    press?.();
  });
  node.addEventListener('pointerup', end);
  node.addEventListener('pointercancel', end);
  node.addEventListener('lostpointercapture', end);
  node.addEventListener('contextmenu', event => event.preventDefault());
  return () => end(null);
}

export function keepFocus(node) {
  node.addEventListener('mousedown', event => {
    if (!event.target.closest('input, textarea, select')) event.preventDefault();
  });
}

export class Emitter {
  #handlers = new Map();

  on(event, handler) {
    if (!this.#handlers.has(event)) this.#handlers.set(event, new Set());
    this.#handlers.get(event).add(handler);
    return () => this.#handlers.get(event).delete(handler);
  }

  emit(event, payload) {
    for (const handler of [...(this.#handlers.get(event) ?? [])]) {
      try {
        handler(payload);
      } catch (error) {
        console.error(error);
      }
    }
  }
}
