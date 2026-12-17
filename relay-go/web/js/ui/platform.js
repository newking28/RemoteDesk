const agent = navigator.userAgent;
const platform = navigator.platform || '';
const touchMac = /Mac/.test(platform) && navigator.maxTouchPoints > 1;

export const isPhoneApple = /iPhone|iPod/.test(agent);
export const isTabletApple = /iPad/.test(agent) || (touchMac && !isPhoneApple);
export const isIOS = isPhoneApple || isTabletApple;
export const isAndroid = /Android/.test(agent);
export const isApple = isIOS || /Mac/.test(platform);
export const hasTouch = navigator.maxTouchPoints > 0 || 'ontouchstart' in window;
export const isTouchFirst = isIOS || isAndroid || matchMedia('(pointer: coarse)').matches;

const otherBrowsers = /CriOS|FxiOS|EdgiOS|OPiOS|OPT\/|OPX\/|GSA\/|DuckDuckGo|YaBrowser|coc_coc|Brave|UCBrowser|Zalo|FBAN|FBAV|FB_IAB|Instagram|Messenger|Line\/|MicroMessenger|TikTok|musical_ly/i;

export const sharesFromMenu = isPhoneApple && Number(/Version\/(\d+)/.exec(agent)?.[1] ?? 0) >= 26;

export const isSafariIOS = isIOS && /Safari\//.test(agent) && /Version\//.test(agent) && !otherBrowsers.test(agent);

export function isStandalone() {
  return navigator.standalone === true || matchMedia('(display-mode: standalone)').matches || matchMedia('(display-mode: fullscreen)').matches;
}

export const deviceNoun = isPhoneApple || (isAndroid && /Mobile/.test(agent)) ? 'điện thoại' : 'máy này';

export function deviceName() {
  if (isPhoneApple) return 'iPhone';
  if (isTabletApple) return 'iPad';
  if (isAndroid) return /Mobile/.test(agent) ? 'Điện thoại Android' : 'Máy tính bảng Android';
  return 'Trình duyệt web';
}

export class ScreenLock {
  #wanted = false;
  #lock = null;
  #pending = false;

  constructor() {
    document.addEventListener('visibilitychange', () => {
      if (!document.hidden) this.#request();
    });
  }

  get held() {
    return Boolean(this.#lock);
  }

  enable() {
    this.#wanted = true;
    this.#request();
  }

  renew() {
    this.#request();
  }

  disable() {
    this.#wanted = false;
    this.#lock?.release().catch(() => {});
    this.#lock = null;
  }

  async #request() {
    if (!this.#wanted || this.#lock || this.#pending || document.hidden || !navigator.wakeLock) return;
    this.#pending = true;
    try {
      const lock = await navigator.wakeLock.request('screen');
      if (!this.#wanted) {
        lock.release().catch(() => {});
        return;
      }
      this.#lock = lock;
      lock.addEventListener('release', () => {
        if (this.#lock === lock) this.#lock = null;
      });
    } catch {
      this.#lock = null;
    } finally {
      this.#pending = false;
    }
  }
}

export const screenSize = () => ({ width: document.body.clientWidth, height: document.body.clientHeight });

const editable = node => Boolean(node && (node.tagName === 'TEXTAREA' || (node.tagName === 'INPUT' && !/checkbox|radio|button|range/.test(node.type))));

const TALL_STATUS_BAR = 24;

export class Viewport {
  #listeners = new Set();
  #timers = [];
  #state = '';
  #ruler = null;

  constructor(root) {
    this.root = root;
    this.keyboard = false;
    if (isIOS && isStandalone()) {
      this.#ruler = document.createElement('div');
      this.#ruler.className = 'ruler';
      document.body.append(this.#ruler);
    }
    const update = () => this.update();
    window.visualViewport?.addEventListener('resize', update);
    window.visualViewport?.addEventListener('scroll', update);
    window.addEventListener('resize', update);
    window.addEventListener('orientationchange', () => this.settle());
    document.addEventListener('focusin', () => this.settle());
    document.addEventListener('focusout', () => this.settle());
    document.addEventListener('visibilitychange', () => this.settle());
    this.update();
    this.settle();
  }

  onChange(listener) {
    this.#listeners.add(listener);
  }

  settle() {
    for (const timer of this.#timers) clearTimeout(timer);
    this.#timers = [60, 180, 400, 700].map(ms => setTimeout(() => this.update(), ms));
  }

  update() {
    const view = window.visualViewport;
    const full = screenSize().height;
    const visible = view ? view.height * view.scale : full;
    const focused = editable(document.activeElement);
    const keyboard = Boolean(view) && focused && full - visible > 110;
    const missing = keyboard ? 0 : this.#missing(full);
    const style = document.documentElement.style;
    if (keyboard) {
      const top = Math.max(0, view.offsetTop);
      style.setProperty('--app-top', top.toFixed(1) + 'px');
      style.setProperty('--app-bottom', Math.max(0, full - top - visible).toFixed(1) + 'px');
    } else {
      style.removeProperty('--app-top');
      if (missing) style.setProperty('--app-bottom', (-missing).toFixed(1) + 'px');
      else style.removeProperty('--app-bottom');
      if (window.scrollY || window.scrollX) window.scrollTo(0, 0);
    }
    document.documentElement.classList.toggle('kb', keyboard);
    this.keyboard = keyboard;
    const state = [screenSize().width, full, visible.toFixed(1), keyboard, view?.offsetTop ?? 0, missing].join();
    if (state === this.#state) return;
    this.#state = state;
    for (const listener of this.#listeners) listener();
    if (keyboard) this.#reveal();
  }

  #missing(full) {
    if (!this.#ruler) return 0;
    const { height, paddingTop } = getComputedStyle(this.#ruler);
    const whole = parseFloat(height) || 0;
    const statusBar = parseFloat(paddingTop) || 0;
    const missing = whole - full;
    if (statusBar < TALL_STATUS_BAR || whole > Math.max(screen.width, screen.height) + 1) return 0;
    return missing > statusBar - 15 && missing < statusBar + 4 ? missing : 0;
  }

  #reveal() {
    const node = document.activeElement;
    if (!editable(node) || node.classList.contains('ghost')) return;
    const r = node.getBoundingClientRect();
    const app = this.root.getBoundingClientRect();
    if (r.top < app.top + 8 || r.bottom > app.bottom - 8) node.scrollIntoView({ block: 'center' });
  }
}

export async function copyText(text) {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    return legacyCopy(text);
  }
}

function legacyCopy(text) {
  const area = document.createElement('textarea');
  area.className = 'offscreen';
  area.value = text;
  area.readOnly = true;
  document.body.append(area);
  const before = document.activeElement;
  area.select();
  area.setSelectionRange(0, text.length);
  let done = false;
  try {
    done = document.execCommand('copy');
  } catch {
    done = false;
  }
  area.remove();
  before?.focus?.({ preventScroll: true });
  return done;
}

export async function readClipboard() {
  if (!navigator.clipboard?.readText) return null;
  try {
    return await navigator.clipboard.readText();
  } catch {
    return null;
  }
}
