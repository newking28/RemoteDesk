import { comboText, keyName } from '../core/index.js';
import { button, el, holdable, iconButton, keepFocus, segments, setPressed, toggle } from './dom.js';
import { LEFT, MIDDLE, RIGHT } from './gestures.js';
import { icon } from './icons.js';
import { chatPanel, clipboardPanel } from './panels-text.js';
import { isTouchFirst } from './platform.js';
import { MODIFIERS } from './remote.js';
import { capIcon, editing, favourites, functionKeys, keyGroups, otherKeys, singleKeys, system } from './shortcuts.js';

const SCROLL_STEP = 120;
const UNDER_MORE = ['clipboard', 'chat', 'monitors', 'quality', 'tools'];

function flash(node) {
  node.classList.remove('flash');
  void node.offsetWidth;
  node.classList.add('flash');
}

function tile(label, name, onClick, { note = '', className = '', data } = {}) {
  const node = el('button', {
    type: 'button',
    class: ('tile ' + className).trim(),
    data,
    on: {
      click: () => {
        flash(node);
        onClick(node);
      }
    }
  }, icon(name), el('span', { class: 'tile-text' }, el('span', { text: label }), note ? el('small', { text: note }) : null));
  return node;
}

export function keyCap(vk, label, remote, note = '') {
  const node = el('button', {
    type: 'button',
    class: 'cap',
    data: { vk: String(vk) },
    'aria-label': note ? keyName(vk) + ' — ' + note : keyName(vk)
  }, capIcon(vk) ? icon(capIcon(vk)) : el('b', { text: label }), note ? el('small', { text: note }) : null);
  holdable(node, {
    tap: () => {
      flash(node);
      remote.keyTap(vk);
    },
    press: () => remote.keyDown(vk),
    repeat: () => remote.session?.keyDown(vk),
    release: () => remote.keyUp(vk)
  });
  return node;
}

export function comboCap(entry, remote) {
  const node = el('button', { type: 'button', class: 'cap word', data: { combo: comboText(entry.keys) }, 'aria-label': entry.label + ' ' + comboText(entry.keys) }, el('b', { text: entry.label }));
  holdable(node, {
    tap: () => {
      flash(node);
      remote.combo(entry.keys);
    }
  });
  return node;
}

export function modifierRow(ctx) {
  const buttons = new Map();
  const node = el('div', { class: 'mod-row' });
  for (const { name, label } of MODIFIERS) {
    const item = el('button', {
      type: 'button',
      class: 'mod',
      data: { mod: name },
      'aria-label': 'Phím ' + label + ': chạm 1 lần giữ cho thao tác kế tiếp, chạm 2 lần khóa giữ, chạm nữa để nhả',
      on: { click: () => ctx.tapModifier(name) }
    }, el('b', { text: label }), el('small', { text: '' }));
    buttons.set(name, item);
    node.append(item);
  }
  const refresh = () => {
    const state = ctx.remote.modifiers;
    for (const [name, item] of buttons) {
      const mode = state[name];
      item.dataset.state = mode;
      item.lastChild.textContent = mode === 'once' ? 'giữ 1 lần' : mode === 'locked' ? 'đang khóa' : '';
      item.setAttribute('aria-pressed', mode === 'off' ? 'false' : 'true');
    }
  };
  refresh();
  return { node, refresh };
}

function choice(label, { note = '', checked, onSelect, data }) {
  return el('button', {
    type: 'button',
    role: 'radio',
    'aria-checked': checked ? 'true' : 'false',
    class: checked ? 'choice on' : 'choice',
    data,
    on: { click: onSelect }
  }, el('span', { class: 'choice-mark', 'aria-hidden': 'true' }), el('span', { class: 'tile-text' }, el('span', { text: label }), note ? el('small', { text: note }) : null));
}

const heading = text => el('h3', { text });

function shortcutsPanel(ctx) {
  const tabs = [['favourites', 'Hay dùng'], ['editing', 'Chỉnh sửa'], ['system', 'Hệ thống'], ['single', 'Phím đơn'], ['custom', 'Tùy chỉnh']];
  const body = el('div', { class: 'scroll' });
  const strip = el('div', { class: 'tabs', role: 'tablist' });
  const mods = modifierRow(ctx);
  const run = entry => tile(entry.label, entry.icon ?? 'keyboard', () => ctx.remote.combo(entry.keys), { note: comboText(entry.keys), data: { combo: comboText(entry.keys) } });
  const pages = {
    favourites: () => [el('div', { class: 'tiles' }, favourites.map(run))],
    editing: () => [el('div', { class: 'tiles' }, editing.map(run))],
    system: () => [el('div', { class: 'tiles' }, system.map(run))],
    single: () => [
      el('div', { class: 'caps' }, singleKeys.map(([vk, note]) => keyCap(vk, keyName(vk), ctx.remote, note))),
      heading('F1 – F12'),
      el('div', { class: 'caps six' }, functionKeys.map(vk => keyCap(vk, keyName(vk), ctx.remote))),
      heading('Phím khác'),
      el('div', { class: 'tiles' }, otherKeys.map(run))
    ],
    custom: () => {
      const own = ctx.store.shortcuts;
      return [
        own.length ? null : el('p', { class: 'empty', text: 'Chưa có phím tắt tùy chỉnh. Tạo tổ hợp phím bạn hay dùng để gửi bằng một lần chạm.' }),
        own.length ? el('div', { class: 'own' }, own.map(ownRow)) : null,
        button('Thêm phím tắt...', { icon: 'plus', className: 'soft wide', id: 'add-shortcut', onClick: () => editShortcut(ctx, () => show('custom')) })
      ];
    }
  };
  const ownRow = (entry, index) => {
    const text = comboText(entry.keys);
    return el('div', { class: 'own-row' },
      tile(entry.label || text, 'star', () => ctx.remote.combo(entry.keys), { note: !entry.label || entry.label === text ? 'Tùy chỉnh' : text, data: { combo: text } }),
      iconButton('trash', 'Xóa phím tắt ' + (entry.label || text), () => remove(entry, index), 'quiet'));
  };
  const remove = async (entry, index) => {
    const text = comboText(entry.keys);
    const label = entry.label || text;
    if (!await ctx.overlays.confirm({ title: 'Xóa phím tắt', message: 'Xóa phím tắt “' + label + '” (' + text + ')?', ok: 'Xóa', danger: true })) return;
    ctx.store.removeShortcut(index);
    ctx.toasts.show('Đã xóa phím tắt “' + label + '”');
    show('custom');
  };
  const show = name => {
    ctx.memory.tab = name;
    for (const item of strip.children) {
      const on = item.dataset.tab === name;
      item.classList.toggle('on', on);
      item.setAttribute('aria-selected', on ? 'true' : 'false');
      if (on && strip.isConnected) strip.scrollTo({ left: item.offsetLeft - strip.clientWidth / 2 + item.offsetWidth / 2, behavior: 'smooth' });
    }
    body.replaceChildren(...pages[name]().filter(Boolean));
    body.scrollTop = 0;
  };
  for (const [name, label] of tabs) strip.append(el('button', { type: 'button', role: 'tab', class: 'tab', data: { tab: name }, text: label, on: { click: () => show(name) } }));
  show(ctx.memory.tab ?? 'favourites');
  return { title: 'Phím tắt', head: strip, body: [el('div', { class: 'panel-mods' }, mods.node), body], refresh: mods.refresh, size: 'tall' };
}

function editShortcut(ctx, done) {
  const chosen = new Set();
  const preview = el('p', { class: 'combo-preview' });
  const picker = el('select', { id: 'shortcut-key', class: 'field', on: { change: () => update() } }, el('option', { value: '0', text: '(Không có phím chính)' }));
  for (const [label, keys] of keyGroups) picker.append(el('optgroup', { label }, keys.map(vk => el('option', { value: String(vk), text: keyName(vk) }))));
  const name = el('input', {
    id: 'shortcut-name',
    class: 'field',
    type: 'text',
    maxlength: '40',
    autocomplete: 'off',
    placeholder: 'Ví dụ: Mở phần mềm bán hàng',
    enterkeyhint: 'done',
    on: { keydown: event => event.key === 'Enter' && name.blur() }
  });
  const keys = () => [...MODIFIERS.filter(m => chosen.has(m.name)).map(m => m.vk), ...(picker.value === '0' ? [] : [Number(picker.value)])];
  const update = (warn = false) => {
    const current = keys();
    preview.classList.toggle('bad', warn && !current.length);
    preview.textContent = current.length ? 'Tổ hợp: ' + comboText(current) : warn ? 'Hãy chọn ít nhất một phím.' : 'Tổ hợp: (chưa chọn phím nào)';
  };
  const mods = el('div', { class: 'mod-row light' }, MODIFIERS.map(m => {
    const item = el('button', {
      type: 'button',
      class: 'mod',
      'aria-pressed': 'false',
      data: { mod: m.name, state: 'off' },
      on: {
        click: () => {
          if (!chosen.delete(m.name)) chosen.add(m.name);
          setPressed(item, chosen.has(m.name));
          item.dataset.state = chosen.has(m.name) ? 'once' : 'off';
          update();
        }
      }
    }, el('b', { text: m.label }));
    return item;
  }));
  update();
  const save = () => {
    const current = keys();
    if (!current.length) {
      update(true);
      return;
    }
    const entry = ctx.store.addShortcut(name.value.trim() || comboText(current), current);
    close();
    ctx.toasts.show('Đã thêm phím tắt “' + entry.label + '”');
    done();
  };
  const close = ctx.overlays.sheet({
    title: 'Thêm phím tắt tùy chỉnh',
    content: el('div', { class: 'form' },
      el('span', { class: 'caption', text: '1. Chọn phím bổ trợ (có thể chọn nhiều phím)' }), mods,
      el('label', { class: 'caption', for: 'shortcut-key', text: '2. Chọn phím chính (có thể bỏ trống)' }), picker,
      el('label', { class: 'caption', for: 'shortcut-name', text: '3. Tên hiển thị (không bắt buộc)' }), name,
      preview),
    actions: [
      button('Hủy', { className: 'secondary', onClick: () => close() }),
      button('Lưu phím tắt', { className: 'primary', id: 'save-shortcut', onClick: save })
    ]
  });
}

function mousePanel(ctx) {
  const { remote, mouse, store } = ctx;
  const describe = mode => mode === 'touchpad' ? 'Di ngón tay để di chuyển con trỏ, chạm để nhấp. Chính xác nhất với nút nhỏ.' : 'Chạm để nhấp, chạm giữ để nhấp chuột phải.';
  const note = el('p', { class: 'note', text: describe(store.prefs.touchMode) });
  const modes = segments([{ value: 'direct', label: 'Chạm trực tiếp', icon: 'tap' }, { value: 'touchpad', label: 'Touchpad', icon: 'touchpad' }], {
    label: 'Chế độ cảm ứng',
    value: store.prefs.touchMode,
    className: 'dark',
    onChange: mode => {
      note.textContent = describe(mode);
      ctx.setTouchMode(mode);
      const row = document.getElementById('mouse-row');
      if (row) row.checked = ctx.mouseRow;
    }
  });
  const act = (label, name, run, data) => tile(label, name, () => {
    if (!remote.ready()) remote.explain();
    else run();
  }, { data: { mouse: data } });
  const right = act('Nhấp chuột phải ở lần chạm tới', 'mouseRight', () => {
    mouse.armRight();
    if (mouse.rightArmed) ctx.closePanel();
  }, 'arm-right');
  const left = act('Giữ chuột trái để kéo thả', 'mouseLeft', () => {
    mouse.lockLeft();
    if (mouse.leftLocked) ctx.closePanel();
  }, 'lock-left');
  const scroller = (label, name, units, data) => {
    const node = el('button', { type: 'button', class: 'tile', data: { mouse: data } }, icon(name), el('span', { class: 'tile-text' }, el('span', { text: label }), el('small', { text: 'giữ để cuộn tiếp' })));
    holdable(node, {
      tap: () => {
        flash(node);
        mouse.scroll(units * 3);
        mouse.scrollEnd();
      },
      press: () => mouse.scroll(units),
      repeat: () => mouse.scroll(units / 2),
      release: () => mouse.scrollEnd(),
      delay: 300,
      interval: 50
    });
    return node;
  };
  const viewOnly = toggle('Chế độ chỉ xem (không gửi thao tác)', { id: 'view-only', checked: Boolean(ctx.options?.viewOnly), onChange: on => ctx.setViewOnly(on) });
  const refresh = () => {
    setPressed(right, mouse.rightArmed);
    setPressed(left, mouse.leftLocked);
    viewOnly.input.checked = Boolean(ctx.options?.viewOnly);
  };
  refresh();
  const touchOptions = isTouchFirst
    ? [
      ctx.portrait ? toggle('Hiện hàng nút chuột và con lăn', { id: 'mouse-row', hint: 'Tiện khi dùng một tay', checked: ctx.mouseRow, onChange: on => ctx.setMouseRow(on) }) : null,
      toggle('Kéo một ngón để di chuyển màn hình', { id: 'drag-pans', hint: 'Dùng khi đã phóng to; tắt để kéo thả', checked: store.prefs.dragPans, onChange: on => ctx.setDragPans(on) }),
      toggle('Chạm hai lần để phóng to', { id: 'double-zoom', hint: 'Thay cho nhấp đúp', checked: store.prefs.doubleTapZoom, onChange: on => store.setPrefs({ doubleTapZoom: on }) })
    ]
    : [];
  return {
    title: 'Chuột',
    size: 'tall',
    refresh,
    body: el('div', { class: 'scroll' },
      isTouchFirst ? [modes, note] : [],
      el('div', { class: 'tiles' },
        right, left,
        act('Nhấp đúp', 'pointer', () => mouse.clickHere(LEFT, 2), 'double'),
        act('Nhấp chuột giữa', 'mouseMiddle', () => mouse.clickHere(MIDDLE), 'middle'),
        scroller('Cuộn lên', 'arrowUp', SCROLL_STEP, 'scroll-up'),
        scroller('Cuộn xuống', 'arrowDown', -SCROLL_STEP, 'scroll-down'),
        act('Nhấp chuột phải tại con trỏ', 'mouseRight', () => mouse.clickHere(RIGHT), 'right')),
      el('div', { class: 'options' }, touchOptions,
        toggle('Hiện con trỏ máy kia', { id: 'show-cursor', checked: store.prefs.showCursor, onChange: on => ctx.setShowCursor(on) }),
        viewOnly),
      isTouchFirst ? button('Hướng dẫn cử chỉ cảm ứng...', { icon: 'help', className: 'soft wide', id: 'gesture-help', onClick: () => ctx.showHelp() }) : null)
  };
}

function qualityPanel(ctx) {
  const presets = [
    ['auto', 'Tự động', 'Tự cân đối theo tốc độ mạng'],
    ['high', 'Chất lượng cao', 'Nét hơn, tốn dung lượng hơn'],
    ['balanced', 'Cân bằng', 'Vừa nét vừa nhanh'],
    ['fast', 'Tốc độ', 'Nhanh nhất, hợp với 4G'],
    ['lossless', 'Nét tuyệt đối (lossless)', 'Giống hệt màn hình gốc, cần mạng rất nhanh']
  ];
  const body = el('div', { class: 'scroll' });
  const refresh = () => {
    const options = ctx.options ?? {};
    const top = body.scrollTop;
    const rows = presets.map(([value, label, note]) => choice(label, {
      note,
      checked: options.quality === value,
      data: { quality: value },
      onSelect: () => ctx.setOptions({ quality: value }, 'Chất lượng hình ảnh: ' + label)
    }));
    body.replaceChildren(
      el('div', { class: 'choices', role: 'radiogroup', 'aria-label': 'Chất lượng hình ảnh' }, rows),
      heading('Tốc độ khung hình (hình/giây)'),
      segments([10, 15, 24, 30, 60].map(value => ({ value, label: String(value) })), {
        label: 'Tốc độ khung hình',
        value: options.fps,
        className: 'dark',
        onChange: fps => ctx.setOptions({ fps }, 'Tốc độ tối đa: ' + fps + ' khung hình/giây')
      }),
      heading('Độ phân giải'),
      segments([100, 75, 50].map(value => ({ value, label: value + '%' + (value === 100 ? ' (gốc)' : '') })), {
        label: 'Độ phân giải',
        value: options.scale,
        className: 'dark',
        onChange: scale => ctx.setOptions({ scale }, 'Độ phân giải truyền: ' + scale + '%')
      }),
      el('div', { class: 'options' }, toggle('Đen trắng (tiết kiệm băng thông)', {
        id: 'grayscale',
        checked: Boolean(options.grayscale),
        onChange: grayscale => ctx.setOptions({ grayscale }, grayscale ? 'Đã bật hình đen trắng (tiết kiệm băng thông)' : 'Đã tắt hình đen trắng')
      }))
    );
    body.scrollTop = top;
  };
  refresh();
  return { title: 'Chất lượng', body, refresh, size: 'tall' };
}

function monitorPanel(ctx) {
  const body = el('div', { class: 'scroll' });
  const refresh = () => {
    const session = ctx.link.session;
    const monitors = session?.monitors ?? [];
    const current = ctx.options?.monitor;
    const rows = monitors.map((monitor, i) => {
      const label = 'Màn hình ' + (i + 1) + (monitor.primary ? ' (chính)' : '');
      return choice(label, {
        note: monitor.width + '×' + monitor.height,
        checked: current === monitor.index,
        data: { monitor: String(monitor.index) },
        onSelect: () => ctx.selectMonitor(monitor.index, label)
      });
    });
    if (monitors.length > 1 && session.can.allMonitors) {
      rows.push(choice('Tất cả màn hình', {
        note: 'Hiện chung trong một hình',
        checked: current === -1,
        data: { monitor: '-1' },
        onSelect: () => ctx.selectMonitor(-1, 'Tất cả màn hình')
      }));
    }
    body.replaceChildren(
      rows.length ? el('div', { class: 'choices', role: 'radiogroup', 'aria-label': 'Màn hình' }, rows) : el('p', { class: 'empty', text: 'Chưa có thông tin màn hình của máy kia' }),
      button('Làm mới hình ảnh', { icon: 'refresh', className: 'soft wide', id: 'refresh-image', onClick: () => ctx.refreshImage() })
    );
  };
  refresh();
  return { title: 'Màn hình', body, refresh };
}

function toolsPanel(ctx) {
  const body = el('div', { class: 'scroll' });
  const refresh = () => {
    const can = ctx.link.session?.can ?? {};
    const row = (label, name, action, allowed) => {
      const node = tile(label, name, () => ctx.runSystem(action), { data: { system: action } });
      node.disabled = !allowed;
      return node;
    };
    body.replaceChildren(
      el('div', { class: 'tiles' },
        row('Gửi Ctrl+Alt+Del', 'shield', 'ctrlAltDel', can.ctrlAltDel),
        row('Khóa máy', 'lock', 'lock', can.lock),
        row('Khởi động lại...', 'refresh', 'restart', can.tools),
        row('Tắt máy...', 'power', 'shutdown', can.tools),
        row('Ngủ...', 'moon', 'sleep', can.tools),
        row('Đăng xuất...', 'logout', 'logoff', can.tools)),
      can.tools
        ? button('Thông tin hệ thống', { icon: 'info', className: 'soft wide', id: 'system-info', onClick: () => ctx.showSystemInfo() })
        : el('p', { class: 'empty', text: 'Máy kia không cho phép dùng công cụ hệ thống' })
    );
  };
  refresh();
  return { title: 'Công cụ', body, refresh };
}

function morePanel(ctx) {
  const body = el('div', { class: 'scroll' });
  const refresh = () => {
    const session = ctx.link.session;
    const control = ctx.request?.mode !== 'view';
    const unread = ctx.chat.unread;
    const square = (label, name, run, data) => tile(label, name, run, { className: 'square', data: { open: data } });
    const open = (label, name, panel) => square(label, name, () => ctx.openPanel(panel), panel);
    const chat = open('Chat', 'chat', 'chat');
    if (unread) chat.append(el('span', { class: 'badge', text: unread > 9 ? '9+' : String(unread) }));
    const several = (session?.monitors.length ?? 0) > 1;
    body.replaceChildren(
      el('div', { class: 'grid' },
        control ? open('Clipboard', 'clipboard', 'clipboard') : null,
        chat,
        several ? open('Màn hình', 'monitors', 'monitors') : square('Làm mới hình', 'refresh', () => ctx.refreshImage(), 'refresh'),
        open('Chất lượng', 'quality', 'quality'),
        square('Chụp màn hình', 'camera', () => ctx.capture(), 'capture'),
        open('Công cụ', 'tools', 'tools'),
        ctx.canFullscreen ? square(ctx.isFullscreen ? 'Thoát toàn màn hình' : 'Toàn màn hình', ctx.isFullscreen ? 'fullscreenExit' : 'fullscreen', () => ctx.toggleFullscreen(), 'fullscreen') : null,
        isTouchFirst ? square('Hướng dẫn', 'help', () => ctx.showHelp(), 'help') : null),
      ctx.compact ? el('div', { class: 'options' }, toggle('Tự ẩn thanh công cụ khi phóng to', { id: 'auto-hide', checked: ctx.store.prefs.autoHide, onChange: on => ctx.setAutoHide(on) })) : '',
      button('Ngắt kết nối', { icon: 'close', className: 'danger wide', id: 'disconnect', onClick: () => ctx.disconnect() })
    );
  };
  refresh();
  return { title: 'Thêm', body, refresh };
}

const builders = {
  shortcuts: shortcutsPanel,
  mouse: mousePanel,
  quality: qualityPanel,
  monitors: monitorPanel,
  tools: toolsPanel,
  more: morePanel,
  clipboard: clipboardPanel,
  chat: chatPanel
};

export class Panels {
  #ctx;
  #onChange;
  current = null;

  constructor(ctx, onChange) {
    this.#ctx = ctx;
    this.#onChange = onChange;
    this.node = el('aside', { id: 'panel', class: 'panel', hidden: true });
    keepFocus(this.node);
  }

  open(name) {
    if (this.current?.name === name) return;
    this.current?.dispose?.();
    const built = builders[name](this.#ctx);
    this.current = { ...built, name };
    this.node.dataset.panel = name;
    this.node.dataset.size = built.size ?? 'auto';
    this.node.setAttribute('aria-label', built.title);
    this.node.replaceChildren(
      el('header', { class: 'panel-head' },
        UNDER_MORE.includes(name) ? iconButton('left', 'Quay lại', () => this.open('more'), 'quiet back') : null,
        built.head ?? el('h2', { text: built.title }),
        iconButton('down', 'Đóng', () => this.close(), 'quiet close')),
      ...[built.body].flat());
    this.node.hidden = false;
    this.#onChange(name);
    built.opened?.();
  }

  close() {
    if (!this.current) return;
    this.current.dispose?.();
    this.current = null;
    if (this.node.contains(document.activeElement)) document.activeElement.blur();
    this.node.hidden = true;
    this.node.replaceChildren();
    this.#onChange(null);
  }

  toggle(name) {
    const open = this.current?.name;
    if (open === name || (name === 'more' && this.#ctx.compact && UNDER_MORE.includes(open))) this.close();
    else this.open(name);
  }

  refresh() {
    this.current?.refresh?.();
  }
}
