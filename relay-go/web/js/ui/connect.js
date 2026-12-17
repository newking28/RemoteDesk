import { formatId, normalizeId, queryStatus } from '../core/index.js';
import { button, el, iconButton, segments, setPressed, toggle } from './dom.js';
import { avatarColor, initials, parseInvite, relativeTime } from './format.js';
import { icon, logo } from './icons.js';
import { copyText, isSafariIOS, isStandalone, isTouchFirst, readClipboard, sharesFromMenu } from './platform.js';
import { machineTitle } from './store.js';

const STATUS_EVERY = 30000;
const BAD_ID = 'ID phải gồm đúng 9 chữ số (ví dụ: 123 456 789).';
const marked = /[^\u0000-\u007f]/;

const groupDigits = text => text.replace(/\D/g, '').slice(0, 9).replace(/(\d{3})(?=\d)/g, '$1 ');

function idField({ id, value = '', onChange = () => {}, onFull = () => {}, onInvite = () => {} }) {
  const input = el('input', {
    id,
    class: 'field id',
    type: 'text',
    inputmode: 'numeric',
    autocomplete: 'off',
    autocorrect: 'off',
    spellcheck: 'false',
    placeholder: '123 456 789',
    enterkeyhint: 'next',
    maxlength: '40'
  });
  input.value = groupDigits(value);
  input.addEventListener('paste', event => {
    const text = event.clipboardData?.getData('text') ?? '';
    const invite = parseInvite(text);
    if (!invite.id) return;
    event.preventDefault();
    onInvite(invite);
  });
  input.addEventListener('input', () => {
    const before = input.value.slice(0, input.selectionStart ?? input.value.length).replace(/\D/g, '').length;
    const old = input.dataset.digits ?? '';
    const next = groupDigits(input.value);
    const digits = next.replace(/ /g, '');
    if (input.value !== next) {
      input.value = next;
      let at = 0;
      for (let seen = 0; at < next.length && seen < before; at++) if (next[at] !== ' ') seen++;
      input.setSelectionRange(at, at);
    }
    input.dataset.digits = digits;
    onChange(digits);
    if (digits.length === 9 && old.length < 9 && before === 9) onFull();
  });
  return input;
}

function passwordField({ id, placeholder = 'Mật khẩu của máy đó', onEnter = () => {}, hint = 'go' }) {
  const input = el('input', {
    id,
    class: 'field',
    type: 'password',
    autocomplete: 'off',
    autocorrect: 'off',
    autocapitalize: 'none',
    spellcheck: 'false',
    placeholder,
    enterkeyhint: hint,
    maxlength: '200'
  });
  const warning = el('p', { class: 'field-note', hidden: true, text: 'Mật khẩu đang có chữ có dấu. Nếu không đúng, hãy chuyển sang bàn phím tiếng Anh rồi nhập lại.' });
  const eye = iconButton('eye', 'Hiện mật khẩu', () => {
    const shown = input.type === 'text';
    input.type = shown ? 'password' : 'text';
    eye.replaceChildren(icon(shown ? 'eye' : 'eyeOff'));
    eye.setAttribute('aria-label', shown ? 'Hiện mật khẩu' : 'Ẩn mật khẩu');
    setPressed(eye, !shown);
  });
  eye.addEventListener('mousedown', event => event.preventDefault());
  input.addEventListener('input', () => {
    warning.hidden = !marked.test(input.value);
  });
  input.addEventListener('keydown', event => {
    if (event.key !== 'Enter' || event.isComposing) return;
    event.preventDefault();
    onEnter();
  });
  return { input, node: el('div', { class: 'with-icon' }, input, eye), warning };
}

export class ConnectScreen {
  #store;
  #toasts;
  #overlays;
  #onConnect;
  #tab = null;
  #online = new Map();
  #timer = 0;
  #asked = 0;
  #shownId = null;
  #triedId = null;
  #keep = false;

  constructor({ store, toasts, overlays, onConnect }) {
    this.#store = store;
    this.#toasts = toasts;
    this.#overlays = overlays;
    this.#onConnect = onConnect;
    this.#build();
    document.addEventListener('visibilitychange', () => {
      if (!document.hidden && !this.node.hidden) this.#refreshStatus();
    });
  }

  #build() {
    this.idInput = idField({
      id: 'id-input',
      onChange: () => this.#idChanged(),
      onFull: () => {
        if (!this.#known()?.password) this.password.input.focus();
        else if (isTouchFirst) this.idInput.blur();
      },
      onInvite: invite => this.#fill(invite)
    });
    this.idInput.addEventListener('keydown', event => {
      if (event.key !== 'Enter') return;
      event.preventDefault();
      if (this.#known()?.password) this.#submit();
      else this.password.input.focus();
    });
    this.password = passwordField({ id: 'password-input', onEnter: () => this.#submit() });
    this.password.input.addEventListener('input', () => this.#error(null));
    this.mode = segments([{ value: 'control', label: 'Điều khiển', icon: 'mouse' }, { value: 'view', label: 'Chỉ xem', icon: 'eye' }], {
      label: 'Chế độ kết nối',
      value: this.#store.prefs.mode,
      onChange: mode => this.#store.setPrefs({ mode })
    });
    this.mode.id = 'mode';
    this.remember = toggle('Ghi nhớ mật khẩu trên máy này', {
      id: 'remember',
      hint: 'Lần sau chạm một lần là kết nối',
      onChange: on => {
        this.#keep = on;
      }
    });
    this.errorBox = el('div', { class: 'error-box', id: 'connect-error', role: 'alert', hidden: true });
    this.knownLabel = el('span', { class: 'known' });
    this.connectButton = button('Kết nối', { icon: 'arrowRight', className: 'primary large wide', id: 'connect-button', onClick: () => this.#submit() });
    const paste = el('button', { type: 'button', class: 'inline-button', id: 'paste-invite', 'aria-label': 'Dán ID và mật khẩu', text: 'Dán', on: { click: () => this.#pasteInvite() } });
    const form = el('section', { class: 'card', id: 'connect-form' },
      el('h1', {}, el('span', { class: 'card-icon' }, icon('laptop')), 'Điều khiển máy tính khác'),
      el('div', { class: 'label-row' }, el('label', { for: 'id-input', text: 'ID của máy tính' }), this.knownLabel),
      el('div', { class: 'with-icon' }, this.idInput, paste),
      el('label', { for: 'password-input', text: 'Mật khẩu' }),
      this.password.node,
      this.password.warning,
      this.errorBox,
      this.remember,
      this.mode,
      this.connectButton,
      el('p', { class: 'form-note', text: 'ID và mật khẩu hiện trong cửa sổ RemoteDesk trên máy tính cần điều khiển.' }));
    this.list = el('div', { class: 'machines', id: 'machines' });
    this.tabs = segments([{ value: 'saved', label: 'Danh bạ', icon: 'contacts' }, { value: 'recent', label: 'Gần đây', icon: 'history' }], {
      label: 'Danh sách máy',
      value: 'saved',
      onChange: tab => {
        this.#tab = tab;
        this.#drawList();
      }
    });
    this.tabs.id = 'list-tabs';
    const machines = el('section', { class: 'card lists' },
      el('div', { class: 'list-head' }, this.tabs, iconButton('plus', 'Thêm máy vào danh bạ', () => this.#edit(null), 'add', { id: 'add-machine' })),
      this.list);
    this.node = el('main', { id: 'connect', class: 'connect' },
      el('header', { class: 'top' },
        el('div', { class: 'top-inner' }, logo(), el('span', { class: 'brand', text: 'RemoteDesk' }), iconButton('help', 'Cách kết nối', () => this.#showGuide(), 'light', { id: 'guide' }))),
      el('div', { class: 'page' }, el('div', { class: 'columns' }, form, machines)));
    this.#installHint();
    this.refresh();
  }

  show({ request = null, error = null } = {}) {
    this.node.hidden = false;
    this.node.scrollTop = 0;
    this.refresh();
    if (request) {
      this.idInput.value = groupDigits(request.id);
      this.password.input.value = '';
      this.mode.select(request.mode);
      this.#idChanged();
    }
    if (error) this.fail(request, error);
    else if (!isTouchFirst) this.idInput.focus({ preventScroll: true });
    this.#refreshStatus();
    clearInterval(this.#timer);
    this.#timer = setInterval(() => {
      if (!document.hidden) this.#refreshStatus();
    }, STATUS_EVERY);
  }

  hide() {
    this.#keep = false;
    this.#triedId = null;
    clearInterval(this.#timer);
    this.node.hidden = true;
    this.password.input.value = '';
    this.password.warning.hidden = true;
    this.#error(null);
  }

  fail(request, error) {
    const code = error.code;
    if (request) this.#triedId = request.id;
    if (request && normalizeId(this.idInput.value) !== request.id) {
      this.idInput.value = groupDigits(request.id);
      this.#keep = Boolean(request.remember);
      this.#idChanged();
    }
    let message = error.message || 'Không kết nối được tới máy kia.';
    if (code === 'wrong-password') {
      const known = request ? this.#store.find(request.id) : null;
      if (known?.password && known.password === request.password) {
        this.#store.update(request.id, { password: null });
        this.#keep = true;
        this.#drawList();
        this.#idChanged();
        message = 'Mật khẩu đã lưu không còn đúng. Hãy nhập mật khẩu mới.';
      } else message += ' Nếu sai 5 lần trong 5 phút, máy kia sẽ tạm khóa đăng nhập.';
      this.password.input.value = '';
    }
    if (code === 'locked-out') message += ' Hãy chờ khoảng 5 phút.';
    this.#error(message, code === 'bad-id' || code === 'offline' ? this.idInput : code === 'wrong-password' ? this.password.input : null);
    if (code === 'offline' && request) {
      this.#online.set(request.id, false);
      this.#drawList();
    }
    this.node.scrollTop = 0;
    this.errorBox.scrollIntoView({ block: 'nearest' });
  }

  refresh() {
    const saved = this.#store.saved.length;
    const recent = this.#store.recent.length;
    if (!this.#tab || (this.#tab === 'saved' && !saved && recent)) this.#tab = saved || !recent ? 'saved' : 'recent';
    this.tabs.select(this.#tab);
    this.node.classList.toggle('fresh', !saved && !recent);
    this.#drawList();
    this.#idChanged();
  }

  progress(request, onCancel) {
    const started = performance.now();
    const text = el('p', { class: 'progress-text', text: 'Đang chuẩn bị kết nối...' });
    const note = el('p', { class: 'progress-note' });
    const clockLabel = el('span', { class: 'progress-time' });
    const mode = request.mode === 'view' ? 'Chỉ xem' : 'Điều khiển';
    const id = formatId(request.id);
    const box = el('div', { id: 'connecting' },
      el('div', { class: 'progress-head' }, el('span', { class: 'spinner large' }), el('div', {}, el('h2', { text: 'Đang kết nối tới ' + (request.name || id) }), el('p', { text: 'ID ' + id + ' · ' + mode }))),
      text, note,
      el('div', { class: 'row' }, clockLabel, button('Hủy', { icon: 'close', className: 'secondary', id: 'connect-cancel', onClick: () => stop() })));
    const close = this.#overlays.show(box, { kind: 'alert', label: 'Đang kết nối', onDismiss: () => onCancel(), sticky: true });
    const stop = () => {
      close();
      onCancel();
    };
    const timer = setInterval(() => {
      const seconds = Math.floor((performance.now() - started) / 1000);
      clockLabel.textContent = seconds < 1 ? '' : 'Đã chờ ' + seconds + ' giây';
    }, 500);
    return {
      update: ({ stage, text: next }) => {
        text.textContent = next;
        note.textContent = stage === 'waiting' ? 'Nhờ người đang ngồi ở máy kia bấm “Cho phép”.' : '';
      },
      close: () => {
        clearInterval(timer);
        close();
      }
    };
  }

  #known() {
    const id = normalizeId(this.idInput.value);
    return id ? this.#store.find(id) : null;
  }

  #idChanged() {
    const known = this.#known();
    this.idInput.dataset.digits = this.idInput.value.replace(/\D/g, '');
    this.knownLabel.textContent = known ? machineTitle(known, formatId) : '';
    this.password.input.placeholder = known?.password ? 'Đã lưu mật khẩu' : 'Mật khẩu của máy đó';
    const id = normalizeId(this.idInput.value);
    if (id !== this.#shownId) {
      if (this.#shownId !== null && this.#shownId === this.#triedId) this.#keep = false;
      this.#shownId = id;
    }
    this.remember.input.checked = Boolean(known?.password) || this.#keep;
    this.#error(null);
  }

  #error(message, field = null) {
    this.errorBox.hidden = !message;
    this.errorBox.replaceChildren(...(message ? [icon('alert'), el('span', { text: message })] : []));
    for (const input of [this.idInput, this.password.input]) {
      input.classList.toggle('bad', input === field);
      if (input === field) input.setAttribute('aria-invalid', 'true');
      else input.removeAttribute('aria-invalid');
    }
    if (field && !isTouchFirst) field.focus();
  }

  #fill({ id, password }) {
    if (id) this.idInput.value = groupDigits(id);
    if (password) this.password.input.value = password;
    this.#idChanged();
    this.password.warning.hidden = !marked.test(this.password.input.value);
    if (id && password) this.#toasts.show('Đã điền ID và mật khẩu', { level: 'success' });
    else if (id && !this.#known()?.password) this.password.input.focus();
  }

  async #pasteInvite() {
    const text = await readClipboard();
    if (text === null) {
      this.#toasts.show('Chưa đọc được clipboard. Hãy chạm giữ vào ô ID rồi chọn Dán.', { level: 'warning', duration: 5000 });
      return;
    }
    const invite = parseInvite(text);
    if (invite.id) this.#fill(invite);
    else this.#toasts.show('Clipboard không có ID 9 chữ số', { level: 'warning', duration: 4000 });
  }

  #submit() {
    const digits = this.idInput.value.replace(/\D/g, '');
    const id = normalizeId(this.idInput.value);
    if (!id) {
      this.#error(digits ? BAD_ID : 'Hãy nhập ID của máy cần điều khiển.', this.idInput);
      if (isTouchFirst) this.idInput.focus();
      return;
    }
    const known = this.#store.find(id);
    const typed = this.password.input.value;
    const password = typed.trim() ? typed : known?.password ?? '';
    if (!password) {
      this.#error('Vui lòng nhập mật khẩu của máy đó.', this.password.input);
      if (isTouchFirst) this.password.input.focus();
      return;
    }
    this.#start({ id, password, mode: this.mode.dataset.value, remember: this.remember.input.checked, usedSaved: !typed.trim() });
  }

  #start(request) {
    document.activeElement?.blur?.();
    this.#triedId = request.id;
    this.#error(null);
    const known = this.#store.find(request.id);
    this.#onConnect({ ...request, name: known ? machineTitle(known, formatId) : '' });
  }

  #open(entry, mode) {
    const machine = this.#store.find(entry.id) ?? entry;
    if (machine.password) {
      this.#start({ id: machine.id, password: machine.password, mode, remember: true, usedSaved: true });
      return;
    }
    const field = passwordField({ id: 'ask-password', onEnter: () => go() });
    const remember = toggle('Ghi nhớ mật khẩu trên máy này', { id: 'ask-remember' });
    const note = el('p', { class: 'combo-preview bad', role: 'alert' });
    const go = () => {
      if (!field.input.value.trim()) {
        note.textContent = 'Vui lòng nhập mật khẩu của máy đó.';
        field.input.focus();
        return;
      }
      close();
      this.#start({ id: machine.id, password: field.input.value, mode, remember: remember.input.checked, usedSaved: false });
    };
    const close = this.#overlays.sheet({
      title: machineTitle(machine, formatId),
      note: 'ID ' + formatId(machine.id) + (mode === 'view' ? ' · Chỉ xem' : ''),
      focus: field.input,
      content: el('div', { class: 'form' }, el('label', { class: 'caption', for: 'ask-password', text: 'Mật khẩu' }), field.node, field.warning, note, remember),
      actions: [button('Kết nối', { icon: 'arrowRight', className: 'primary wide', id: 'ask-connect', onClick: go })]
    });
  }

  #drawList() {
    const saved = this.#tab === 'saved';
    const machines = saved ? this.#store.saved : this.#store.recent;
    if (!machines.length) {
      const text = saved ? 'Danh bạ đang trống. Bật “Ghi nhớ mật khẩu” khi kết nối hoặc bấm dấu cộng để lưu các máy hay dùng.' : 'Chưa có kết nối nào gần đây. Các máy bạn đã kết nối sẽ hiện ở đây.';
      this.list.replaceChildren(el('p', { class: 'empty', text }));
      return;
    }
    const rows = machines.map(machine => this.#row(machine, saved));
    if (!saved) rows.push(button('Xóa lịch sử', { icon: 'trash', className: 'plain wide', id: 'clear-recent', onClick: () => this.#clearRecent() }));
    this.list.replaceChildren(...rows);
  }

  #row(machine, saved) {
    const title = machineTitle(machine, formatId);
    const online = this.#online.get(machine.id);
    const avatar = el('span', { class: 'avatar', 'aria-hidden': 'true', text: initials(title) });
    avatar.style.backgroundColor = avatarColor(title);
    const state = online === undefined ? null : el('span', { class: online ? 'presence on' : 'presence', text: online ? 'Trực tuyến' : 'Ngoại tuyến' });
    const detail = saved || machine.id === title.replace(/ /g, '') ? formatId(machine.id) : relativeTime(machine.usedAt);
    return el('div', { class: 'machine', data: { id: machine.id } },
      avatar,
      el('div', { class: 'machine-text' }, el('b', { text: title }), el('span', { class: 'machine-detail' }, el('span', { text: detail }), state)),
      el('button', { type: 'button', class: 'button primary compact', 'aria-label': 'Kết nối tới ' + title, on: { click: () => this.#open(machine, machine.mode) } }, el('span', { class: 'label', text: 'Kết nối' })),
      iconButton('more', 'Tùy chọn cho ' + title, () => this.#menu(machine), 'quiet'));
  }

  #menu(entry) {
    const machine = this.#store.find(entry.id) ?? entry;
    const title = machineTitle(machine, formatId);
    this.#overlays.menu({
      title,
      note: 'ID ' + formatId(machine.id),
      items: [
        { name: 'control', label: 'Điều khiển', icon: 'mouse', run: () => this.#open(machine, 'control') },
        { name: 'view', label: 'Chỉ xem màn hình', icon: 'eye', run: () => this.#open(machine, 'view') },
        machine.saved
          ? { name: 'edit', label: 'Sửa thông tin', icon: 'pencil', run: () => this.#edit(machine) }
          : { name: 'save', label: 'Lưu vào danh bạ', icon: 'save', run: () => this.#edit(machine) },
        {
          name: 'copy',
          label: 'Sao chép ID',
          icon: 'copy',
          run: async () => this.#toasts.show(await copyText(formatId(machine.id)) ? 'Đã sao chép ' + formatId(machine.id) : 'Chưa sao chép được')
        },
        machine.password
          ? {
            name: 'forget',
            label: 'Quên mật khẩu đã lưu',
            icon: 'key',
            run: () => {
              this.#store.update(machine.id, { password: null });
              this.#toasts.show('Đã xóa mật khẩu đã lưu của ' + title);
              this.refresh();
            }
          }
          : null,
        { name: 'delete', label: this.#tab === 'saved' ? 'Xóa khỏi danh bạ' : 'Xóa khỏi lịch sử', icon: 'trash', danger: true, run: () => this.#remove(machine, title) }
      ]
    });
  }

  async #remove(machine, title) {
    if (this.#tab === 'saved') {
      if (!await this.#overlays.confirm({ title: 'Xóa khỏi danh bạ', message: 'Xóa “' + title + '” khỏi danh bạ?', ok: 'Xóa', danger: true })) return;
      this.#store.removeSaved(machine.id);
      this.#toasts.show('Đã xóa ' + title + ' khỏi danh bạ');
    } else {
      this.#store.removeRecent(machine.id);
    }
    this.refresh();
  }

  async #clearRecent() {
    if (!await this.#overlays.confirm({ title: 'Xóa lịch sử', message: 'Xóa toàn bộ lịch sử kết nối gần đây?', ok: 'Xóa', danger: true })) return;
    this.#store.clearRecent();
    this.refresh();
  }

  #edit(machine) {
    const fresh = !machine;
    const name = el('input', { id: 'machine-name', class: 'field', type: 'text', maxlength: '60', autocomplete: 'off', placeholder: 'Ví dụ: Máy bán hàng', enterkeyhint: 'next', value: machine ? machine.name || machine.host : '' });
    const password = passwordField({ id: 'machine-password', placeholder: machine?.password ? 'Giữ mật khẩu đã lưu' : 'Để trống nếu không muốn lưu', hint: 'done', onEnter: () => save() });
    const id = idField({ id: 'machine-id', value: machine?.id ?? '', onFull: () => name.focus(), onInvite: invite => {
      id.value = groupDigits(invite.id);
      if (invite.password) password.input.value = invite.password;
    } });
    if (!fresh) id.disabled = true;
    const note = el('p', { class: 'combo-preview bad', role: 'alert' });
    const save = () => {
      const value = normalizeId(id.value);
      if (!value) {
        note.textContent = BAD_ID;
        return;
      }
      const typed = password.input.value.trim();
      const entry = this.#store.update(value, { name: name.value.trim(), saved: true, ...(typed ? { password: password.input.value } : {}) });
      close();
      this.#tab = 'saved';
      this.refresh();
      this.#refreshStatus();
      this.#toasts.show(fresh || !machine.saved ? 'Đã thêm ' + machineTitle(entry, formatId) + ' vào danh bạ' : 'Đã lưu thay đổi', { level: 'success' });
    };
    const close = this.#overlays.sheet({
      title: fresh ? 'Thêm máy vào danh bạ' : machine.saved ? 'Sửa thông tin' : 'Lưu vào danh bạ',
      content: el('div', { class: 'form' },
        el('label', { class: 'caption', for: 'machine-id', text: 'ID của máy tính' }), id,
        el('label', { class: 'caption', for: 'machine-name', text: 'Tên hiển thị' }), name,
        el('label', { class: 'caption', for: 'machine-password', text: 'Mật khẩu (lưu trên máy này)' }), password.node, password.warning,
        note),
      actions: [button('Hủy', { className: 'secondary', onClick: () => close() }), button('Lưu', { className: 'primary', id: 'machine-save', onClick: save })]
    });
  }

  async #refreshStatus() {
    const ids = [...new Set([...this.#store.saved, ...this.#store.recent].map(m => m.id))];
    if (!ids.length) return;
    const turn = ++this.#asked;
    const online = await queryStatus(ids);
    if (turn !== this.#asked || this.node.hidden) return;
    let changed = false;
    for (const [id, value] of online) {
      if (this.#online.get(id) !== value) changed = true;
      this.#online.set(id, value);
    }
    if (changed) this.#drawList();
  }

  #showGuide() {
    const steps = [
      'Mở RemoteDesk trên máy tính Windows cần điều khiển và để máy bật.',
      'Xem ID (9 chữ số) và mật khẩu trong khung “Cho phép điều khiển máy này”.',
      'Nhập ID và mật khẩu vào đây rồi bấm Kết nối.'
    ];
    const close = this.#overlays.sheet({
      title: 'Cách kết nối',
      content: [
        el('ol', { class: 'steps' }, steps.map(text => el('li', { text }))),
        el('p', { class: 'tip', text: 'Trên máy tính, bấm “Sao chép ID và mật khẩu” rồi gửi cho mình qua Zalo. Ở đây chạm nút “Dán” trong ô ID, cả hai ô sẽ tự điền.' }),
        el('p', { class: 'tip', text: 'Hình ảnh và thao tác được mã hóa đầu-cuối. Mật khẩu không bao giờ gửi qua mạng.' })
      ],
      actions: [button('Đã hiểu', { className: 'primary wide', onClick: () => close() })]
    });
  }

  #installHint() {
    if (!isSafariIOS || isStandalone() || this.#store.hasSeen('install')) return;
    const hint = el('aside', { class: 'install', id: 'install-hint' },
      icon(sharesFromMenu ? 'more' : 'share', 'install-icon'),
      sharesFromMenu
        ? el('p', {}, 'Dùng như ứng dụng: mở menu cạnh thanh địa chỉ (•••) → ', el('b', { text: 'Chia sẻ' }), ' → ', el('b', { text: 'Thêm vào Màn hình chính' }))
        : el('p', {}, 'Dùng như ứng dụng: chạm ', el('b', { text: 'Chia sẻ' }), ' → ', el('b', { text: 'Thêm vào MH chính' })),
      iconButton('close', 'Không hiện lại', () => {
        this.#store.markSeen('install');
        hint.remove();
        this.node.classList.remove('hinted');
      }, 'quiet', { id: 'install-close' }));
    this.node.classList.add('hinted');
    this.node.append(hint);
  }
}
