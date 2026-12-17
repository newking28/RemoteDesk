import { VK } from '../core/index.js';
import { Emitter, button, el, holdable, iconButton, keepFocus, pressable, replaceIcon, setPressed } from './dom.js';
import { fileName, shorten, speed } from './format.js';
import { LEFT, RIGHT } from './gestures.js';
import { showGestures } from './help.js';
import { icon } from './icons.js';
import { Keyboard } from './keyboard.js';
import { Link } from './link.js';
import { ChatLog, chatSummary } from './panels-text.js';
import { Panels, comboCap, keyCap, modifierRow } from './panels.js';
import { ScreenLock, copyText, deviceNoun, isIOS, isPhoneApple, isStandalone, isTouchFirst, screenSize } from './platform.js';
import { MODIFIERS, Mouse, Remote } from './remote.js';
import { capName, stripCombos, stripKeys, stripMore } from './shortcuts.js';
import { Stage } from './stage.js';

const HIDE_AFTER = 6000;
const CLIPBOARD_WAIT = 8000;
const WHEEL_STEP = 4;
const WHEEL_TAP = 240;
const MIN_STAGE = 60;

const actions = {
  ctrlAltDel: { pending: 'Đang gửi Ctrl+Alt+Del...', done: 'Đã gửi Ctrl+Alt+Del' },
  lock: { pending: 'Đang khóa máy kia...', done: 'Đã khóa máy kia' },
  logoff: {
    title: 'Đăng xuất máy kia',
    message: 'Người dùng trên máy kia sẽ bị đăng xuất. Các chương trình đang mở có thể mất dữ liệu chưa lưu. Tiếp tục?',
    ok: 'Đăng xuất',
    danger: true,
    pending: 'Đang gửi lệnh đăng xuất...',
    done: 'Máy kia đang đăng xuất'
  },
  restart: {
    title: 'Khởi động lại máy kia',
    message: 'Máy kia sẽ khởi động lại và phiên điều khiển sẽ bị ngắt. Tiếp tục?',
    ok: 'Khởi động lại',
    danger: true,
    pending: 'Đang gửi lệnh khởi động lại...',
    done: 'Máy kia đang khởi động lại'
  },
  shutdown: {
    title: 'Tắt máy kia',
    message: 'Máy kia sẽ tắt và bạn không thể kết nối lại cho đến khi máy được bật lên. Tiếp tục?',
    ok: 'Tắt máy',
    danger: true,
    pending: 'Đang gửi lệnh tắt máy...',
    done: 'Máy kia đang tắt'
  },
  sleep: {
    title: 'Cho máy kia ngủ',
    message: 'Máy kia sẽ chuyển sang chế độ ngủ và phiên điều khiển sẽ bị ngắt. Tiếp tục?',
    ok: 'Ngủ',
    pending: 'Đang gửi lệnh ngủ...',
    done: 'Máy kia đang chuyển sang chế độ ngủ'
  }
};

const layoutKind = () => {
  const { width, height } = screenSize();
  if (width >= 740 && height >= 560) return 'wide';
  return width > height ? 'landscape' : 'portrait';
};

const savedOptions = prefs => {
  const options = { grayscale: prefs.grayscale, clipboardSync: prefs.clipboardSync };
  for (const key of ['quality', 'fps', 'scale']) if (prefs[key] !== null) options[key] = prefs[key];
  return options;
};

export class SessionScreen {
  #viewport;
  #onExit;
  #lock = new ScreenLock();
  #bar = 'shown';
  #barTimer = 0;
  #full = { width: 0, height: 0 };
  #views = new Map();
  #nextView = null;
  #keptView = null;
  #stats = null;
  #clipboardWait = null;
  #leaving = false;
  #entered = false;
  #guarded = false;
  #mods = [];
  #coverParts = null;
  #coverKeeps = false;
  #swipedAt = -Infinity;
  memory = {};
  chat = new ChatLog();
  inbox = Object.assign(new Emitter(), { last: null });

  constructor({ store, viewport, toasts, overlays, onExit }) {
    this.store = store;
    this.toasts = toasts;
    this.overlays = overlays;
    this.#viewport = viewport;
    this.#onExit = onExit;
    const prefs = () => store.prefs;
    this.canvas = el('canvas', { id: 'screen', class: 'screen blank' });
    this.link = new Link(this.canvas);
    this.remote = new Remote(this.link, reason => toasts.show(reason, { level: 'warning', duration: 3000 }));
    this.mouse = new Mouse(this.remote, () => this.stage.cursor.best());
    this.stage = new Stage({
      canvas: this.canvas,
      remote: this.remote,
      mouse: this.mouse,
      settings: {
        get touchMode() { return prefs().touchMode; },
        get dragPans() { return prefs().dragPans; },
        get doubleTapZoom() { return prefs().doubleTapZoom; },
        get showCursor() { return prefs().showCursor; }
      },
      onThreeTap: () => this.#threeTap(),
      onBlocked: () => {
        if (this.request?.mode !== 'view' && this.remote.hasFrame) this.remote.explain();
      }
    });
    this.keyboard = new Keyboard({
      remote: this.remote,
      store,
      preview: text => this.#preview(text),
      enabled: () => this.#entered && !overlays.open && this.request?.mode !== 'view',
      gesturing: () => this.stage.gestures.active,
      onToggle: () => this.#typingChanged(),
      onEscape: () => {
        if (!this.panels.current) return false;
        this.panels.close();
        return true;
      }
    });
    this.stage.ctrlDown = () => this.keyboard.controlDown;
    this.remote.before = () => {
      this.stage.gestures.flushTap();
      this.keyboard.settle();
    };
    this.panels = new Panels(this, () => this.#panelChanged());
    this.#build();
    this.#bind();
  }

  get request() {
    return this.link.request;
  }

  get options() {
    return this.link.session?.options ?? null;
  }

  get hostName() {
    return this.request?.name || shorten(this.link.session?.info?.hostName, 60) || 'máy kia';
  }

  get mouseRow() {
    const { mouseRow, touchMode } = this.store.prefs;
    return isTouchFirst && this.request?.mode !== 'view' && (typeof mouseRow === 'boolean' ? mouseRow : touchMode === 'touchpad');
  }

  get compact() {
    return layoutKind() !== 'wide';
  }

  get portrait() {
    return layoutKind() === 'portrait';
  }

  get canFullscreen() {
    return !isPhoneApple && !isStandalone() && Boolean(document.fullscreenEnabled || document.webkitFullscreenEnabled);
  }

  get isFullscreen() {
    return Boolean(document.fullscreenElement || document.webkitFullscreenElement);
  }

  async connect(request, onProgress) {
    this.#entered = false;
    this.#leaving = false;
    this.#views.clear();
    this.#nextView = null;
    this.#keptView = null;
    this.#resetFrame();
    if (request.id !== this.memory.id) {
      this.chat.clear();
      this.inbox.last = null;
      this.memory = { id: request.id };
      this.stage.view.forget();
    }
    this.#lock.enable();
    try {
      return await this.link.connect({ ...request, options: savedOptions(this.store.prefs) }, onProgress);
    } catch (error) {
      this.#lock.disable();
      throw error;
    }
  }

  cancel() {
    this.link.cancel();
  }

  enter() {
    this.#entered = true;
    this.#bar = 'shown';
    this.node.hidden = false;
    this.#modeChanged();
    this.stage.view.fit(false);
    this.#lock.enable();
    this.#guard();
    this.toasts.show('Đã kết nối tới ' + this.hostName, { level: 'success', duration: 2500 });
  }

  leave(reason = null) {
    if (this.#leaving) return;
    this.#leaving = true;
    const request = this.request;
    this.#entered = false;
    this.keyboard.hide();
    this.panels.close();
    this.mouse.reset();
    this.keyboard.reset();
    this.link.close();
    this.#lock.disable();
    this.#resetFrame();
    this.#cover(null);
    this.overlays.closeAll();
    if (this.isFullscreen) this.#exitFullscreen();
    this.node.hidden = true;
    this.#unguard();
    this.#onExit({ request, reason });
  }

  back() {
    if (this.overlays.open) this.overlays.dismissTop();
    else if (this.panels.current) this.panels.close();
    else this.disconnect();
  }

  #build() {
    this.numbers = el('span', { class: 'numbers' });
    this.hostLabel = el('span', { class: 'host' });
    this.status = el('div', { class: 'status', id: 'status' }, el('i', { class: 'dot' }), this.hostLabel, this.numbers, el('span', { class: 'secure' }, icon('lock'), el('span', { text: 'Mã hóa đầu-cuối' })));
    const dockMods = modifierRow(this);
    const barMods = modifierRow(this);
    this.#mods = [dockMods, barMods];
    this.corner = el('button', { type: 'button', class: 'mod corner', id: 'corner-key', on: { click: () => this.#cornerTap() } });
    this.tools = new Map();
    const tool = (name, label, glyph, run, className = '') => {
      const node = el('button', { type: 'button', class: ('tool ' + className).trim(), id: 'tool-' + name, on: { click: () => this.#useTool(run) } }, icon(glyph), el('span', { text: label }));
      this.tools.set(name, node);
      return node;
    };
    this.dock = el('div', { class: 'dock', id: 'toolbar', role: 'toolbar', 'aria-label': 'Thanh công cụ' },
      el('div', { class: 'mods' }, dockMods.node, this.corner),
      el('div', { class: 'tools' },
        tool('shortcuts', 'Phím tắt', 'bolt', () => this.openPanel('shortcuts', true), 'main first'),
        tool('keyboard', 'Bàn phím', 'keyboard', () => this.toggleKeyboard(), 'main'),
        tool('mouse', 'Chuột', 'mouse', () => this.openPanel('mouse', true), 'main'),
        tool('clipboard', 'Clipboard', 'clipboard', () => this.openPanel('clipboard', true), 'extra rank-1'),
        tool('zoom', 'Phóng to', 'zoomIn', () => this.toggleZoom(), 'main'),
        tool('monitors', 'Màn hình', 'monitors', () => this.openPanel('monitors', true), 'extra rank-2'),
        tool('quality', 'Chất lượng', 'quality', () => this.openPanel('quality', true), 'extra rank-3'),
        tool('chat', 'Chat', 'chat', () => this.openPanel('chat', true), 'extra rank-2'),
        tool('capture', 'Chụp ảnh', 'camera', () => this.capture(), 'extra rank-3'),
        tool('tools', 'Công cụ', 'tools', () => this.openPanel('tools', true), 'extra rank-3'),
        tool('fullscreen', 'Toàn màn hình', 'fullscreen', () => this.toggleFullscreen(), 'extra rank-4'),
        tool('more', 'Thêm', 'more', () => this.openPanel('more', true), 'main'),
        tool('disconnect', 'Ngắt kết nối', 'close', () => this.disconnect(), 'extra rank-1 danger')));
    const cap = vk => keyCap(vk, capName(vk), this.remote);
    const strip = el('div', { class: 'strip' }, stripKeys.map(cap), stripCombos.map(entry => comboCap(entry, this.remote)), stripMore.map(cap));
    this.keybar = el('div', { class: 'keybar', id: 'keybar' }, el('div', { class: 'keybar-mods' }, barMods.node), strip, iconButton('keyboardHide', 'Ẩn bàn phím', () => this.keyboard.hide(), 'keybar-hide'));
    this.pull = el('button', { type: 'button', class: 'pull', id: 'pull', on: { click: () => performance.now() - this.#swipedAt > 400 && this.toggleBar() } }, icon('down'));
    this.#swipePull();
    this.handButton = iconButton('hand', 'Kéo màn hình bằng một ngón', () => this.setDragPans(!this.store.prefs.dragPans, true), 'hand', { id: 'zoom-hand' });
    this.zoomer = el('div', { class: 'zoomer', id: 'zoomer' },
      iconButton('plus', 'Phóng to thêm', () => this.#zoomBy(1.5), '', { id: 'zoom-in' }),
      iconButton('minus', 'Thu nhỏ bớt', () => this.#zoomBy(1 / 1.5), '', { id: 'zoom-out' }),
      this.handButton);
    this.mousebar = this.#buildMousebar();
    this.hints = el('div', { class: 'hints', 'aria-live': 'polite' });
    this.typed = el('div', { class: 'typed', 'aria-hidden': 'true' });
    this.wait = el('div', { class: 'wait' }, el('span', { class: 'spinner' }), el('span', { text: 'Đang chờ hình ảnh từ máy kia...' }));
    this.coverNode = el('div', { class: 'cover', id: 'cover', hidden: true });
    this.node = el('section', { id: 'session', class: 'session', hidden: true, 'aria-label': 'Phiên điều khiển' },
      this.stage.node, this.wait, this.stage.overview.node, this.status, this.hints, this.typed, this.zoomer, this.mousebar, this.keyboard.field, this.keybar, this.dock, this.pull, this.panels.node, this.coverNode);
    for (const part of [this.dock, this.keybar, this.zoomer, this.mousebar, this.pull, this.hints]) {
      keepFocus(part);
      part.addEventListener('pointerdown', () => this.keyboard.hold(), true);
    }
    this.node.addEventListener('click', () => this.#lock.renew(), true);
    this.node.addEventListener('contextmenu', event => {
      if (!event.target.closest('input, textarea, img, .clip-text, .bubble')) event.preventDefault();
    });
  }

  #buildMousebar() {
    const side = (label, buttonCode, className) => {
      const node = el('button', { type: 'button', class: 'mouse-key ' + className, 'aria-label': label }, el('span', { text: label }));
      const at = () => this.stage.cursor.best();
      pressable(node, {
        press: () => {
          const { x, y } = at();
          this.remote.down(x, y, buttonCode);
        },
        release: () => {
          const { x, y } = at();
          this.remote.up(x, y, buttonCode);
        }
      });
      return node;
    };
    const wheel = el('div', { class: 'mouse-wheel', role: 'slider', 'aria-label': 'Vuốt để cuộn trang' }, icon('up'), icon('down'));
    let last = null;
    let travel = 0;
    wheel.addEventListener('pointerdown', event => {
      last = event.clientY;
      travel = 0;
      wheel.setPointerCapture?.(event.pointerId);
      wheel.classList.add('down');
    });
    wheel.addEventListener('pointermove', event => {
      if (last === null) return;
      const moved = event.clientY - last;
      last = event.clientY;
      travel += Math.abs(moved);
      if (moved) this.mouse.scroll(-moved * WHEEL_STEP);
    });
    const stop = event => {
      if (last === null) return;
      const r = wheel.getBoundingClientRect();
      if (event.type === 'pointerup' && travel < 6) this.mouse.scroll(event.clientY < r.top + r.height / 2 ? WHEEL_TAP : -WHEEL_TAP);
      last = null;
      wheel.classList.remove('down');
      this.mouse.scrollEnd();
    };
    wheel.addEventListener('pointerup', stop);
    wheel.addEventListener('pointercancel', stop);
    return el('div', { class: 'mousebar', id: 'mousebar' }, side('Chuột trái', LEFT, 'left'), wheel, side('Chuột phải', RIGHT, 'right'));
  }

  #swipePull() {
    let from = null;
    this.pull.addEventListener('pointerdown', event => {
      from = { x: event.clientX, y: event.clientY };
    });
    this.pull.addEventListener('pointerup', event => {
      const start = from;
      from = null;
      if (!start || Math.hypot(event.clientX - start.x, event.clientY - start.y) < 18) return;
      this.#swipedAt = performance.now();
      const kind = layoutKind();
      const opens = kind === 'landscape' ? event.clientX < start.x : kind === 'wide' ? event.clientY > start.y : event.clientY < start.y;
      this.#setBar(opens ? 'shown' : 'hidden');
    });
  }

  #bind() {
    const { link, stage } = this;
    this.#viewport.onChange(() => this.layout());
    document.addEventListener('visibilitychange', () => {
      if (!document.hidden || !this.#entered) return;
      stage.cancel();
      this.mouse.reset();
      this.remote.releaseAll();
    });
    window.addEventListener('popstate', () => {
      if (!this.#guarded) return;
      history.pushState({ session: true }, '');
      this.back();
    });
    window.addEventListener('beforeunload', event => {
      if (this.#entered && !isTouchFirst) event.preventDefault();
    });
    for (const type of ['fullscreenchange', 'webkitfullscreenchange']) document.addEventListener(type, () => this.#modeChanged());
    link.on('resize', ({ width, height }) => {
      stage.view.density = 100 / (this.options?.scale || 100);
      stage.view.setFrame(width, height);
      this.#placeView();
    });
    link.on('frame', frame => this.#framed(frame));
    link.on('cursor', cursor => stage.cursor.update(cursor));
    link.on('notice', ({ level, text }) => {
      if (/clipboard/i.test(text)) this.#clipboardWait?.fail();
      this.toasts.show(shorten(text, 300), { level });
    });
    link.on('clipboard', content => this.#received(content));
    link.on('chat', message => this.#chatted(message));
    link.on('permissions', () => {
      if (this.remote.blocked) this.mouse.reset();
      this.panels.refresh();
      this.#modeChanged();
    });
    link.on('monitors', () => {
      this.toasts.show('Cấu hình màn hình của máy kia đã thay đổi');
      this.panels.refresh();
      this.#modeChanged();
    });
    link.on('options', () => {
      this.panels.refresh();
      this.#showStats();
    });
    link.on('modifiers', () => {
      for (const row of this.#mods) row.refresh();
      this.panels.refresh();
      this.#showHints();
    });
    link.on('stats', stats => {
      this.#stats = stats;
      this.#showStats();
    });
    link.on('phase', phase => this.#phase(phase));
    link.on('checking', on => {
      if (on) this.toasts.show('Đang kiểm tra kết nối...', { key: 'checking', duration: 4000 });
      else this.toasts.hide('checking');
    });
    this.mouse.on('change', () => {
      this.panels.refresh();
      this.#showHints();
    });
    this.chat.onChange(() => this.#showBadges());
    stage.onActivity = kind => {
      this.keyboard.touched();
      if (kind === 'start') {
        this.keyboard.hold();
        if (this.panels.current && !this.compact) this.panels.close();
      } else {
        this.#lock.renew();
        this.#considerHiding();
      }
    };
    stage.onViewMode = zoomed => this.#zoomChanged(zoomed);
  }

  #useTool(run) {
    clearTimeout(this.#barTimer);
    run();
  }

  #resetFrame() {
    this.remote.hasFrame = false;
    this.canvas.classList.add('blank');
    this.wait.hidden = false;
    this.stage.cancel();
    this.stage.cursor.reset();
    this.stage.overview.hide();
    this.#stats = null;
  }

  #framed(frame) {
    if (!this.remote.hasFrame) {
      this.remote.hasFrame = true;
      this.canvas.classList.remove('blank');
      this.wait.hidden = true;
      this.#placeView();
      this.#showStats();
      if (isTouchFirst && !this.store.hasSeen('gestures')) {
        this.store.markSeen('gestures');
        this.toasts.clear();
        this.showHelp(true);
      }
      return;
    }
    if (frame.keyFrame && this.#nextView) this.#placeView();
  }

  #placeView() {
    const saved = this.#nextView ?? this.#keptView;
    this.#nextView = null;
    this.#keptView = null;
    if (saved) this.stage.view.restore(saved);
  }

  layout() {
    if (this.node.hidden) return;
    const kind = layoutKind();
    const { view } = this.stage;
    const { node, dock, keybar, panels, mousebar } = this;
    const typing = this.keyboard.open;
    const control = this.request?.mode !== 'view';
    node.dataset.layout = kind;
    node.classList.toggle('typing', typing);
    node.classList.toggle('bar-off', this.#bar !== 'shown');
    node.classList.toggle('bar-hidden', this.#bar === 'hidden');
    node.classList.toggle('panel-open', Boolean(panels.current));
    node.classList.toggle('viewing', !control);
    node.classList.toggle('mouse-row', this.mouseRow);
    const width = node.clientWidth;
    const height = node.clientHeight;
    if (!this.#viewport.keyboard) this.#full = { width, height };
    const full = this.#viewport.keyboard ? (this.#full.width === width ? this.#full.height : screenSize().height) : height;
    const style = node.style;
    style.setProperty('--dock-h', dock.offsetHeight + 'px');
    style.setProperty('--dock-w', dock.offsetWidth + 'px');
    style.setProperty('--keybar-h', keybar.offsetHeight + 'px');
    style.setProperty('--mousebar-h', mousebar.offsetHeight + 'px');
    const safe = getComputedStyle(this.stage.node);
    const edge = { top: parseFloat(safe.paddingTop) || 0, right: parseFloat(safe.paddingRight) || 0, bottom: parseFloat(safe.paddingBottom) || 0, left: parseFloat(safe.paddingLeft) || 0 };
    const hidden = this.#bar === 'hidden';
    const below = full - height;
    const panel = panels.current ? panels.node : null;
    if (panel) panel.style.left = kind === 'wide' ? this.#underButton(width, panel.offsetWidth) + 'px' : '';
    const under = Boolean(this.#coverParts);
    dock.inert = under || Boolean(panel && kind === 'landscape');
    const insets = { top: 0, right: 0, bottom: below, left: 0 };
    if (kind === 'portrait') {
      insets.top = hidden ? edge.top : this.status.offsetHeight;
      insets.bottom += panel ? height - panel.offsetTop : hidden ? edge.bottom : dock.offsetHeight + keybar.offsetHeight + mousebar.offsetHeight;
    } else if (kind === 'landscape') {
      insets.left = edge.left;
      insets.right = panel ? width - panel.offsetLeft : typing || hidden ? edge.right : dock.offsetWidth;
      insets.bottom += typing ? keybar.offsetHeight : 0;
    } else {
      insets.top = hidden ? edge.top : dock.offsetHeight;
      insets.bottom += hidden ? 0 : this.status.offsetHeight;
      if (typing) insets.bottom += keybar.offsetHeight;
    }
    const covered = full - insets.top - insets.bottom < MIN_STAGE;
    if (width !== view.width || full !== view.height) view.setStage(width, full, covered ? { top: 0, right: 0, bottom: 0, left: 0 } : insets);
    else if (!covered) view.setInsets(insets, { focus: this.stage.cursor.known ? this.stage.cursor.best() : null });
    this.#showCorner();
    this.#showPull(kind);
    this.#showHints();
  }

  #underButton(width, size) {
    const name = this.panels.current.name;
    const button = this.tools.get(name);
    const anchor = button && button.offsetWidth ? button : this.tools.get('more');
    return Math.max(8, Math.min(width - size - 8, anchor.offsetLeft));
  }

  #modeChanged() {
    const control = this.request?.mode !== 'view';
    const several = (this.link.session?.monitors.length ?? 0) > 1;
    for (const name of ['shortcuts', 'keyboard', 'mouse', 'clipboard']) this.tools.get(name).hidden = !control;
    this.tools.get('monitors').hidden = !several;
    this.tools.get('fullscreen').hidden = !this.canFullscreen;
    for (const [name, main] of [['quality', !control], ['capture', !control], ['monitors', !control], ['chat', !control && !several]]) this.tools.get(name).classList.toggle('main', main);
    const full = this.tools.get('fullscreen');
    replaceIcon(full, this.isFullscreen ? 'fullscreenExit' : 'fullscreen');
    full.lastChild.textContent = this.isFullscreen ? 'Thoát toàn màn hình' : 'Toàn màn hình';
    this.hostLabel.textContent = this.hostName;
    document.title = this.#entered ? this.hostName + ' — RemoteDesk' : 'RemoteDesk';
    for (const row of this.#mods) row.refresh();
    setPressed(this.handButton, this.store.prefs.dragPans);
    this.handButton.hidden = !control || !isTouchFirst;
    this.#showBadges();
    this.#showStats();
    this.layout();
  }

  #showStats() {
    const view = this.stage.view;
    const parts = [];
    const open = this.link.isOpen;
    const stats = open ? this.#stats : null;
    const quiet = this.link.quiet;
    if (this.#entered && !open) parts.push([this.link.phase === 'ended' || this.link.phase === 'failed' ? 'Đã ngắt kết nối' : 'Đang kết nối lại...', '']);
    if (quiet) {
      parts.push(['Mất tín hiệu', '']);
    } else if (stats) {
      parts.push(['Ping ' + stats.latencyMs + ' ms', '']);
      parts.push([stats.fps + ' FPS', '']);
      parts.push(['↓ ' + speed(stats.receivedKBps), 'roomy']);
    }
    if (view.ready && open) parts.push([view.frameWidth + '×' + view.frameHeight, 'spacious']);
    const session = this.link.session;
    if (open && (this.request?.mode === 'view' || this.options?.viewOnly)) parts.push(['Chỉ xem', '']);
    else if (open && session && !session.can.control) parts.push(['Chưa được phép điều khiển', 'roomy']);
    this.numbers.replaceChildren(...parts.map(([text, className]) => el('span', { class: className, text })));
    const ping = stats?.latencyMs ?? 0;
    this.status.dataset.health = !open || quiet ? 'bad' : ping > 400 ? 'slow' : ping > 180 ? 'fair' : 'good';
  }

  #showBadges() {
    const unread = this.chat.unread;
    for (const name of ['chat', 'more']) {
      const node = this.tools.get(name);
      node.querySelector('.badge')?.remove();
      if (unread) node.append(el('span', { class: 'badge', text: unread > 9 ? '9+' : String(unread) }));
    }
    if (this.panels.current?.name === 'more') this.panels.refresh();
  }

  #showCorner() {
    const typing = this.keyboard.open;
    if (this.corner.dataset.role === String(typing)) return;
    this.corner.dataset.role = String(typing);
    this.corner.setAttribute('aria-label', typing ? 'Ẩn bàn phím' : 'Esc — Thoát');
    this.corner.replaceChildren(typing ? icon('keyboardHide') : el('b', { text: 'Esc' }));
  }

  #cornerTap() {
    if (this.keyboard.open) this.keyboard.hide();
    else this.remote.keyTap(VK.ESCAPE);
  }

  #showPull(kind) {
    const shown = this.#bar === 'shown';
    const glyph = kind === 'landscape' ? (shown ? 'right' : 'left') : kind === 'wide' ? (shown ? 'up' : 'down') : shown ? 'down' : 'up';
    this.pull.setAttribute('aria-label', shown ? 'Ẩn thanh công cụ' : 'Hiện thanh công cụ');
    if (this.pull.dataset.glyph === glyph) return;
    this.pull.dataset.glyph = glyph;
    replaceIcon(this.pull, glyph);
  }

  #showHints() {
    const pills = [];
    const pill = (text, action, run, className = '') => pills.push(el('div', { class: 'hint ' + className }, el('span', { text }), el('button', { type: 'button', text: action, on: { click: run } })));
    if (this.#entered && this.link.isOpen) {
      if (this.mouse.rightArmed) pill(this.store.prefs.touchMode === 'touchpad' ? 'Chạm một lần để nhấp chuột phải' : 'Chạm vào vị trí cần nhấp chuột phải', 'Hủy', () => this.mouse.armRight(false), 'warm');
      if (this.mouse.leftLocked) pill('Đang giữ chuột trái', 'Thả', () => this.mouse.lockLeft(false));
      const state = this.remote.modifiers;
      const held = MODIFIERS.filter(m => state[m.name] !== 'off').map(m => m.label);
      if (held.length && this.#bar !== 'shown') pill('Đang giữ ' + held.join(' + '), 'Nhả', () => this.remote.releaseModifiers());
    }
    this.hints.replaceChildren(...pills);
  }

  #preview(text) {
    if (!this.typed) return;
    this.typed.textContent = text ? Array.from(text).slice(-28).join('') : '';
    this.typed.classList.toggle('shown', Boolean(text) && this.keyboard.open);
  }

  #typingChanged() {
    if (!this.#entered) return;
    if (this.keyboard.open) {
      this.#bar = 'shown';
      clearTimeout(this.#barTimer);
      this.panels.close();
    }
    setPressed(this.tools.get('keyboard'), this.keyboard.open);
    this.layout();
  }

  #panelChanged() {
    const name = this.panels.current?.name;
    if (name === 'chat') this.toasts.hide('chat');
    if (name === 'clipboard') this.toasts.hide('clip');
    const under = { clipboard: 'more', chat: 'more', monitors: 'more', quality: 'more', tools: 'more' };
    for (const key of ['shortcuts', 'mouse', 'clipboard', 'monitors', 'quality', 'chat', 'tools', 'more']) {
      const node = this.tools.get(key);
      setPressed(node, key === name || (under[name] === key && this.compact));
    }
    if (name) {
      this.#bar = 'shown';
      clearTimeout(this.#barTimer);
    }
    this.layout();
  }

  #zoomChanged(zoomed) {
    this.node.classList.toggle('zoomed', zoomed);
    const node = this.tools.get('zoom');
    replaceIcon(node, zoomed ? 'fit' : 'zoomIn');
    node.lastChild.textContent = zoomed ? 'Vừa khung' : 'Phóng to';
    if (!zoomed && this.#bar === 'auto') this.#setBar('shown');
    if (zoomed && isTouchFirst && this.request?.mode !== 'view' && !this.store.hasSeen('hand') && !this.store.prefs.dragPans) {
      this.store.markSeen('hand');
      this.toasts.show('Chạm nút bàn tay để kéo màn hình bằng một ngón', { duration: 5000 });
    }
  }

  #considerHiding() {
    clearTimeout(this.#barTimer);
    const busy = () => this.keyboard.open || this.panels.current || this.overlays.open || this.mouse.leftLocked || Object.values(this.remote.modifiers).some(mode => mode !== 'off');
    if (!this.store.prefs.autoHide || this.#bar !== 'shown' || !this.stage.view.zoomed || !isTouchFirst || !this.compact) return;
    this.#barTimer = setTimeout(() => {
      if (this.#bar !== 'shown' || busy() || !this.stage.view.zoomed) return;
      if (this.stage.gestures.active) this.#considerHiding();
      else this.#setBar('auto');
    }, HIDE_AFTER);
  }

  #setBar(state) {
    if (this.#bar === state) return;
    clearTimeout(this.#barTimer);
    if (state !== 'shown') this.panels.close();
    this.#bar = state;
    this.layout();
    if (state !== 'shown' && !this.store.hasSeen('pull')) {
      this.store.markSeen('pull');
      this.toasts.show('Chạm nút nhỏ ở mép màn hình để hiện lại thanh công cụ', { duration: 4500 });
    }
  }

  toggleBar() {
    this.#setBar(this.#bar === 'shown' ? 'hidden' : 'shown');
  }

  openPanel(name, toggles = false) {
    if (this.keyboard.open) this.keyboard.hide();
    if (toggles) this.panels.toggle(name);
    else this.panels.open(name);
  }

  closePanel() {
    this.panels.close();
  }

  toggleKeyboard() {
    if (!this.keyboard.open && this.remote.blocked) {
      this.remote.explain();
      return;
    }
    this.keyboard.toggle();
  }

  #threeTap() {
    if (this.request?.mode === 'view') this.toggleBar();
    else this.toggleKeyboard();
  }

  toggleZoom() {
    const { view, cursor } = this.stage;
    const at = cursor.known ? cursor.best() : null;
    const moved = at && (at.x !== this.memory.zoomX || at.y !== this.memory.zoomY);
    if (!view.zoomed && at) Object.assign(this.memory, { zoomX: at.x, zoomY: at.y });
    this.stage.announceZoom();
    view.toggle({ frame: moved ? at : null });
  }

  #zoomBy(factor) {
    const { view } = this.stage;
    this.stage.announceZoom();
    view.zoomTo(view.scale * factor);
  }

  tapModifier(name) {
    this.remote.tapModifier(name);
  }

  setTouchMode(mode) {
    this.mouse.lockLeft(false);
    this.stage.cursor.detach();
    this.store.setPrefs({ touchMode: mode });
    if (mode === 'touchpad') this.stage.cursor.begin();
    this.stage.cursor.place();
    this.layout();
  }

  setMouseRow(on) {
    this.store.setPrefs({ mouseRow: on });
    this.layout();
  }

  setDragPans(on, announce = false) {
    this.store.setPrefs({ dragPans: on });
    setPressed(this.handButton, on);
    if (announce) this.toasts.show(on ? 'Kéo một ngón để di chuyển màn hình' : 'Kéo một ngón là kéo thả chuột', { key: 'hand', duration: 2500 });
  }

  setShowCursor(on) {
    this.store.setPrefs({ showCursor: on });
    this.stage.cursor.place();
  }

  setAutoHide(on) {
    this.store.setPrefs({ autoHide: on });
    if (!on) clearTimeout(this.#barTimer);
  }

  setOptions(partial, message) {
    const session = this.link.session;
    if (!session) {
      this.toasts.show('Phiên đã kết thúc');
      return;
    }
    session.setOptions(partial);
    const kept = {};
    for (const key of ['quality', 'fps', 'scale', 'grayscale', 'clipboardSync']) if (key in partial) kept[key] = partial[key];
    if (Object.keys(kept).length) this.store.setPrefs(kept);
    if (message) this.toasts.show(message, { key: 'options', duration: 2000 });
  }

  selectMonitor(index, label) {
    const current = this.options?.monitor;
    if (current === index || !this.link.session) return;
    this.#views.set(current, this.stage.view.save());
    this.#nextView = this.#views.get(index) ?? { mode: 'fit' };
    this.setOptions({ monitor: index }, 'Đang hiển thị: ' + label);
  }

  refreshImage() {
    this.link.session?.refresh();
    this.toasts.show('Đang làm mới hình ảnh...', { duration: 1500 });
  }

  setViewOnly(on) {
    if (on) {
      this.mouse.lockLeft(false);
      this.remote.releaseAll();
    }
    this.setOptions({ viewOnly: on }, on ? 'Đã bật chế độ chỉ xem: thao tác của bạn sẽ không gửi sang máy kia' : 'Đã tắt chế độ chỉ xem, bạn có thể điều khiển');
  }

  pasteRemote() {
    this.remote.combo([VK.CONTROL, VK.V]);
  }

  async runSystem(name) {
    const session = this.link.session;
    const action = actions[name];
    if (!session || !action) return;
    if (action.title && !await this.overlays.confirm(action)) return;
    this.toasts.show(action.pending, { key: 'system', duration: 2500 });
    const { ok, message } = await session.systemAction(name);
    if (ok) this.toasts.show(message || action.done, { key: 'system', level: 'success', duration: 4000 });
    else this.toasts.show('Không thực hiện được' + (message ? ': ' + message : ''), { key: 'system', level: 'warning' });
  }

  async showSystemInfo() {
    const session = this.link.session;
    if (!session) return;
    const list = el('dl', { class: 'facts' }, el('div', { class: 'wait-row' }, el('span', { class: 'spinner' }), el('span', { text: 'Đang lấy thông tin...' })));
    let text = '';
    this.overlays.sheet({
      title: 'Thông tin hệ thống',
      note: this.hostName,
      content: list,
      actions: [button('Sao chép tất cả', {
        icon: 'copy',
        className: 'secondary wide',
        onClick: async () => {
          if (text) this.toasts.show(await copyText(text) ? 'Đã sao chép' : 'Chưa sao chép được');
        }
      })]
    });
    const { ok, message, items } = await session.systemInfo();
    if (!ok || !items?.length) {
      list.replaceChildren(el('p', { class: 'empty', text: message || 'Máy kia không gửi thông tin' }));
      return;
    }
    text = items.map(item => item.key + ': ' + item.value).join('\n');
    list.replaceChildren(...items.map(item => el('div', {}, el('dt', { text: item.key }), el('dd', { text: item.value }))));
  }

  async capture() {
    const session = this.link.session;
    if (!session || !this.remote.hasFrame) {
      this.toasts.show('Chưa có hình ảnh để chụp');
      return;
    }
    let blob = null;
    try {
      blob = await session.screenshot();
    } catch {
      blob = null;
    }
    if (blob) this.showPicture(blob, 'Ảnh chụp màn hình');
    else this.toasts.show('Không chụp được ảnh màn hình', { level: 'warning' });
  }

  showPicture(blob, title) {
    const kind = blob.type === 'image/jpeg' ? 'jpg' : 'png';
    const name = fileName(this.hostName, kind);
    const url = URL.createObjectURL(blob);
    const file = new File([blob], name, { type: blob.type || 'image/png' });
    let sharable = false;
    try {
      sharable = isTouchFirst && Boolean(navigator.canShare?.({ files: [file] }));
    } catch {
      sharable = false;
    }
    const share = async () => {
      try {
        await navigator.share({ files: [file] });
      } catch (error) {
        if (error.name !== 'AbortError') this.toasts.show('Chưa chia sẻ được ảnh. Hãy chạm giữ vào ảnh rồi chọn Lưu vào Ảnh.', { level: 'warning' });
      }
    };
    const save = sharable
      ? button('Lưu hoặc chia sẻ ảnh', { icon: 'share', className: 'primary wide', id: 'picture-share', onClick: share })
      : el('a', { class: 'button primary wide', id: 'picture-save', href: url, download: name }, icon('download'), el('span', { class: 'label', text: 'Tải ảnh về máy' }));
    const done = () => setTimeout(() => URL.revokeObjectURL(url), 60000);
    this.overlays.sheet({
      title,
      note: sharable && isIOS ? 'Chọn “Lưu hình ảnh” để lưu vào ứng dụng Ảnh' : name,
      dark: true,
      className: 'picture',
      onDismiss: done,
      content: el('img', { src: url, alt: title }),
      actions: [save]
    });
  }

  fetchClipboard() {
    const session = this.link.session;
    if (!session) return Promise.resolve(null);
    this.#clipboardWait?.fail();
    let settle;
    const arrived = new Promise(resolve => {
      settle = resolve;
    });
    const wait = {
      done: content => {
        clearTimeout(timer);
        if (this.#clipboardWait === wait) this.#clipboardWait = null;
        settle(content);
      },
      fail: () => wait.done(null)
    };
    const timer = setTimeout(() => {
      this.toasts.show('Máy kia chưa trả lời, hãy thử lại', { level: 'warning' });
      wait.fail();
    }, CLIPBOARD_WAIT);
    this.#clipboardWait = wait;
    const copied = this.#copyWhenReady(arrived);
    if (!session.requestClipboard()) {
      this.toasts.show('Máy kia không cho phép dùng chung clipboard', { level: 'warning' });
      wait.fail();
    }
    return arrived.then(async content => {
      if (!content) return null;
      content.copied = await copied;
      return content;
    });
  }

  async #copyWhenReady(arrived) {
    if (typeof ClipboardItem !== 'function' || !navigator.clipboard?.write) return false;
    const text = arrived.then(content => {
      if (content?.kind !== 'text') throw new Error('no text');
      return new Blob([content.text], { type: 'text/plain' });
    });
    text.catch(() => {});
    try {
      await navigator.clipboard.write([new ClipboardItem({ 'text/plain': text })]);
      return true;
    } catch {
      return false;
    }
  }

  #received(content) {
    this.inbox.last = content;
    if (this.#clipboardWait) {
      this.#clipboardWait.done(content);
      return;
    }
    if (this.panels.current?.name === 'clipboard') {
      this.inbox.emit('content', content);
      return;
    }
    if (content.kind === 'image') {
      this.toasts.show('Máy kia vừa sao chép một ảnh', { key: 'clip', duration: 7000, action: { label: 'Xem', run: () => this.showPicture(content.blob, 'Ảnh từ máy kia') } });
      return;
    }
    this.toasts.show('Máy kia vừa sao chép: ' + shorten(content.text, 60), {
      key: 'clip',
      duration: 7000,
      action: {
        label: 'Sao chép',
        run: async () => {
          content.copied = await copyText(content.text);
          this.toasts.show(content.copied ? 'Đã sao chép' : 'Chưa sao chép được');
        }
      }
    });
  }

  #chatted({ sender, text, time }) {
    const message = { kind: 'theirs', sender: shorten(sender, 60) || this.hostName, text, time: time instanceof Date ? time : new Date() };
    this.chat.add(message);
    if (this.panels.current?.name === 'chat') return;
    this.toasts.show(chatSummary(message, this.chat.unread), { key: 'chat', duration: 6000, action: { label: 'Trả lời', run: () => this.openPanel('chat') } });
  }

  showHelp(first = false) {
    const mode = this.request?.mode === 'view' || this.options?.viewOnly ? 'view' : this.store.prefs.touchMode;
    showGestures(this.overlays, mode, { first });
  }

  toggleFullscreen() {
    if (this.isFullscreen) {
      this.#exitFullscreen();
      return;
    }
    const root = document.documentElement;
    const started = root.requestFullscreen ? root.requestFullscreen({ navigationUI: 'hide' }) : root.webkitRequestFullscreen?.();
    Promise.resolve(started).then(() => navigator.keyboard?.lock?.().catch(() => {}), () => this.toasts.show('Trình duyệt không cho mở toàn màn hình'));
  }

  #exitFullscreen() {
    navigator.keyboard?.unlock?.();
    if (document.exitFullscreen) document.exitFullscreen().catch(() => {});
    else document.webkitExitFullscreen?.();
  }

  async disconnect() {
    if (!this.link.isOpen) {
      this.leave();
      return;
    }
    const sure = await this.overlays.confirm({
      title: 'Ngắt kết nối?',
      message: 'Phiên điều khiển ' + this.hostName + ' sẽ kết thúc.',
      ok: 'Ngắt kết nối',
      danger: true
    });
    if (sure) this.leave();
  }

  #phase({ phase, code, reason, seconds, offline, again, risky }) {
    if (phase === 'open') {
      this.#cover(null);
      this.#showStats();
      if (!again) return;
      this.#lock.enable();
      this.keyboard.reset();
      this.#modeChanged();
      this.toasts.show('Đã kết nối lại tới ' + this.hostName, { level: 'success', duration: 2500 });
      return;
    }
    if (!this.#entered) return;
    this.toasts.clear();
    this.#showStats();
    const close = { label: 'Đóng', run: () => this.leave() };
    if (phase === 'quiet') {
      this.stage.cancel();
      this.mouse.lockLeft(false);
      this.#cover({ title: 'Mất tín hiệu', text: 'Đang chờ mạng. Có tín hiệu là tiếp tục ngay.', busy: true, keep: true, main: { label: 'Kết nối lại', run: () => this.link.retry() }, other: close });
      return;
    }
    if (this.remote.hasFrame) {
      this.#keptView = this.stage.view.save();
      this.remote.hasFrame = false;
      this.stage.cancel();
      this.stage.cursor.renew();
      this.mouse.reset();
      for (const row of this.#mods) row.refresh();
    }
    this.#clipboardWait?.fail();
    if (phase === 'waiting' || phase === 'trying') {
      const text = offline ? deviceNoun[0].toUpperCase() + deviceNoun.slice(1) + ' đang mất mạng. Sẽ tự kết nối lại khi có mạng.' : phase === 'waiting' && seconds ? 'Thử lại sau ' + seconds + ' giây' : 'Đang kết nối lại tới ' + this.hostName + '...';
      this.#cover({ title: 'Đang kết nối lại...', reason, text, busy: true, main: phase === 'waiting' ? { label: 'Thử ngay', run: () => this.link.retry() } : null, other: close });
      return;
    }
    if (code === 'wrong-password') {
      this.leave({ code, message: 'Máy kia đã đổi mật khẩu. Hãy nhập mật khẩu mới.' });
      return;
    }
    this.#lock.disable();
    const retry = { label: phase === 'ended' ? 'Kết nối lại' : 'Thử lại', run: () => this.link.retry() };
    this.#cover({
      title: phase === 'ended' ? 'Phiên đã kết thúc' : 'Không kết nối lại được',
      reason: reason || 'Đã ngắt kết nối',
      text: risky ? 'Đã tạm dừng tự kết nối lại để máy kia không khóa đăng nhập. Hãy thử lại khi mạng ổn định.' : code === 'locked-out' ? 'Hãy chờ khoảng 5 phút rồi thử lại.' : '',
      busy: false,
      main: retry,
      other: close
    });
  }

  #cover(content) {
    const cover = this.coverNode;
    const shown = Boolean(content);
    if (shown === cover.hidden) for (const part of this.node.children) if (part !== cover && part !== this.keyboard.field) part.inert = shown;
    if (!shown) {
      this.#coverParts = null;
      cover.hidden = true;
      cover.replaceChildren();
      return;
    }
    const { title, reason, text, busy, main, other, keep = false } = content;
    if (!keep && (cover.hidden || this.#coverKeeps)) {
      this.panels.close();
      this.overlays.closeAll();
    }
    this.#coverKeeps = keep;
    cover.hidden = false;
    const key = [title, busy, main?.label].join();
    if (this.#coverParts?.key === key) {
      this.#coverParts.reason.textContent = reason ?? '';
      this.#coverParts.text.textContent = text ?? '';
      return;
    }
    const parts = { key, reason: el('p', { class: 'reason', text: reason ?? '' }), text: el('p', { text: text ?? '' }) };
    this.#coverParts = parts;
    cover.dataset.kind = busy ? 'busy' : 'ended';
    cover.replaceChildren(el('div', { class: 'cover-card', role: 'alertdialog', 'aria-label': title },
      busy ? el('span', { class: 'spinner large' }) : icon(reason && /mạng/i.test(reason) ? 'offline' : 'info', 'cover-icon'),
      el('h2', { text: title }),
      parts.reason,
      parts.text,
      el('div', { class: 'row' },
        button(other.label, { className: 'secondary', id: 'cover-close', onClick: other.run }),
        main ? button(main.label, { className: 'primary', id: 'cover-retry', onClick: main.run }) : null)));
  }

  #guard() {
    if (this.#guarded || (isIOS && isStandalone())) return;
    this.#guarded = true;
    history.pushState({ session: true }, '');
  }

  #unguard() {
    if (!this.#guarded) return;
    this.#guarded = false;
    history.back();
  }
}
