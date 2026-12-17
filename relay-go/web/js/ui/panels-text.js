import { button, el, iconButton, keepFocus, toggle } from './dom.js';
import { clock, count, shorten } from './format.js';
import { copyText, deviceNoun as device, isTouchFirst, readClipboard } from './platform.js';

const LARGE_TEXT = 20000;
const MAX_TYPED = 100000;
const MAX_CHAT = 20000;
const MAX_LOG = 300;
const replies = ['OK', 'Chờ một chút', 'Cảm ơn', 'Bạn thấy màn hình chưa?', 'Đã xong', 'Vui lòng không dùng chuột'];

const letters = text => count(Array.from(text).length);

export function clipboardPanel(ctx) {
  const { toasts, remote } = ctx;
  const box = el('textarea', {
    id: 'clip-text',
    class: 'field',
    rows: '3',
    placeholder: 'Nhập hoặc dán nội dung vào đây...',
    'aria-label': 'Nội dung cần gửi',
    on: {
      input: () => {
        ctx.memory.clip = box.value;
      }
    }
  });
  box.value = ctx.memory.clip ?? '';

  const allowed = () => {
    const session = ctx.link.session;
    if (session?.state !== 'open') {
      toasts.show('Phiên đã kết thúc');
      return null;
    }
    if (!session.can.clipboard) {
      toasts.show('Máy kia không cho phép dùng chung clipboard', { level: 'warning' });
      return null;
    }
    return session;
  };

  const send = text => {
    const session = allowed();
    if (!session) return;
    if (!session.sendClipboardText(text)) {
      toasts.show('Chưa gửi được, hãy thử lại', { level: 'warning' });
      return;
    }
    toasts.show('Đã gửi ' + letters(text) + ' ký tự vào clipboard của máy kia', {
      level: 'success',
      duration: 6000,
      key: 'clip-sent',
      action: { label: 'Dán ngay', run: () => ctx.pasteRemote() }
    });
  };

  const sendPhone = async () => {
    if (!allowed()) return;
    const text = await readClipboard();
    if (text) {
      send(text);
      return;
    }
    toasts.show(text === '' ? 'Clipboard của ' + device + ' đang trống' : 'Chưa đọc được clipboard. Hãy chạm giữ vào ô bên dưới, chọn Dán rồi bấm Gửi.', { level: 'warning', duration: 6000 });
  };

  const filled = () => {
    if (box.value) return true;
    toasts.show('Hãy nhập nội dung trước');
    box.focus();
    return false;
  };

  const type = async () => {
    if (!filled()) return;
    const text = box.value.normalize('NFC');
    if (text.length > LARGE_TEXT) {
      const limit = text.length > MAX_TYPED ? ' Máy kia chỉ nhận tối đa 100.000 ký tự đầu tiên.' : '';
      const message = 'Nội dung dài ' + count(text.length) + ' ký tự nên việc gõ có thể mất một lúc.' + limit + ' Tiếp tục?';
      if (!await ctx.overlays.confirm({ title: 'Gõ văn bản dài', message, ok: 'Gõ' })) return;
    }
    remote.before();
    if (remote.typeText(text.slice(0, MAX_TYPED))) toasts.show('Đã gõ ' + letters(text) + ' ký tự vào máy kia', { level: 'success' });
  };

  const result = el('div', { class: 'clip-result', hidden: true });

  const showImage = blob => {
    const url = URL.createObjectURL(blob);
    result.replaceChildren(
      el('img', { src: url, alt: 'Ảnh trong clipboard của máy kia', on: { load: () => URL.revokeObjectURL(url) } }),
      button('Lưu hoặc chia sẻ ảnh', { icon: 'share', className: 'primary wide', onClick: () => ctx.showPicture(blob, 'Ảnh từ máy kia') }));
  };

  const showText = content => {
    const state = el('span', { class: 'copied', text: content.copied ? 'Đã sao chép vào ' + device : '' });
    const copy = async () => {
      content.copied = await copyText(content.text);
      state.textContent = content.copied ? 'Đã sao chép vào ' + device : 'Chưa sao chép được';
    };
    result.replaceChildren(
      el('p', { class: 'clip-text', text: content.text.length > 3000 ? content.text.slice(0, 3000) + '…' : content.text }),
      el('div', { class: 'row' }, state, button('Sao chép', { icon: 'copy', className: 'primary', id: 'copy-result', onClick: copy })));
  };

  const show = content => {
    if (!content) return;
    result.hidden = false;
    if (content.kind === 'image') showImage(content.blob);
    else showText(content);
  };

  const fetch = button('Lấy clipboard của máy kia', {
    icon: 'download',
    className: 'soft wide',
    id: 'clip-get',
    onClick: async () => {
      if (!allowed()) return;
      fetch.disabled = true;
      show(await ctx.fetchClipboard());
      fetch.disabled = false;
    }
  });

  const sync = toggle('Tự nhận khi máy kia sao chép', {
    id: 'clip-sync',
    hint: 'Hiện nút Sao chép ngay khi có nội dung mới',
    checked: Boolean(ctx.options?.clipboardSync),
    onChange: on => ctx.setOptions({ clipboardSync: on }, on ? 'Đã bật tự nhận clipboard' : 'Đã tắt tự nhận clipboard')
  });

  show(ctx.inbox.last);
  return {
    title: 'Clipboard',
    size: 'tall',
    dispose: ctx.inbox.on('content', show),
    refresh: () => {
      sync.input.checked = Boolean(ctx.options?.clipboardSync);
    },
    body: el('div', { class: 'scroll' },
      button('Gửi clipboard của ' + device, { icon: 'upload', className: 'soft wide', id: 'clip-send-phone', onClick: sendPhone }),
      fetch,
      result,
      el('h3', { text: 'Gửi văn bản sang máy kia' }),
      box,
      el('div', { class: 'row' },
        button('Gửi vào clipboard', { className: 'primary', id: 'clip-send', onClick: () => filled() && send(box.value) }),
        button('Gõ vào máy kia', { className: 'secondary', id: 'clip-type', onClick: type })),
      el('div', { class: 'options' }, sync))
  };
}

export class ChatLog {
  messages = [];
  unread = 0;
  #listeners = new Set();

  onChange(listener) {
    this.#listeners.add(listener);
    return () => this.#listeners.delete(listener);
  }

  add(message) {
    this.messages.push(message);
    if (this.messages.length > MAX_LOG) this.messages.shift();
    if (message.kind === 'theirs') this.unread++;
    this.#notify();
  }

  read() {
    if (!this.unread) return;
    this.unread = 0;
    this.#notify();
  }

  clear() {
    this.messages = [];
    this.unread = 0;
    this.#notify();
  }

  #notify() {
    for (const listener of [...this.#listeners]) listener();
  }
}

export function chatPanel(ctx) {
  const list = el('div', { class: 'chat-list', role: 'log', 'aria-live': 'polite' });
  const box = el('textarea', {
    id: 'chat-text',
    class: 'field',
    rows: '1',
    placeholder: 'Nhập tin nhắn...',
    maxlength: String(MAX_CHAT),
    enterkeyhint: 'send',
    'aria-label': 'Tin nhắn'
  });

  const send = text => {
    const message = text.trim();
    if (!message) return false;
    const session = ctx.link.session;
    if (session?.state !== 'open' || !session.sendChat(message)) {
      ctx.chat.add({ kind: 'note', text: 'Không gửi được tin nhắn. Hãy thử lại sau giây lát.', time: new Date() });
      return false;
    }
    ctx.chat.add({ kind: 'mine', text: message, time: new Date() });
    return true;
  };

  const fit = () => {
    box.style.height = 'auto';
    box.style.height = Math.min(104, box.scrollHeight + 2) + 'px';
  };

  const submit = () => {
    if (send(box.value)) box.value = '';
    fit();
  };

  box.addEventListener('input', fit);
  box.addEventListener('keydown', event => {
    if (event.key !== 'Enter' || event.shiftKey || event.isComposing || event.keyCode === 229) return;
    event.preventDefault();
    submit();
  });

  const render = () => {
    const rows = [];
    let previous = '';
    for (const message of ctx.chat.messages) {
      if (message.kind === 'note') {
        rows.push(el('p', { class: 'chat-note', text: message.text }));
      } else {
        if (message.kind === 'theirs' && previous !== 'theirs') rows.push(el('span', { class: 'chat-sender', text: message.sender }));
        rows.push(el('div', { class: 'bubble ' + message.kind }, el('span', { text: message.text }), el('time', { text: clock(message.time) })));
      }
      previous = message.kind;
    }
    if (!rows.length) rows.push(el('p', { class: 'empty', text: 'Hãy gửi lời chào tới máy kia hoặc chọn một câu trả lời nhanh bên dưới.' }));
    list.replaceChildren(...rows);
    list.scrollTop = list.scrollHeight;
  };

  let drawn = -1;
  const update = () => {
    const last = ctx.chat.messages.at(-1);
    if (drawn !== last) {
      drawn = last;
      render();
    }
    ctx.chat.read();
  };
  update();

  const chips = el('div', { class: 'chips' }, replies.map(text => el('button', { type: 'button', class: 'chip', text, on: { click: () => send(text) } })));
  const composer = el('div', { class: 'composer' }, box, iconButton('send', 'Gửi tin nhắn', submit, 'send'));
  keepFocus(chips);
  keepFocus(composer);
  return {
    title: 'Chat',
    size: 'full',
    dispose: ctx.chat.onChange(update),
    body: [list, chips, composer],
    opened: () => {
      list.scrollTop = list.scrollHeight;
      if (!isTouchFirst) box.focus();
    }
  };
}

export const chatSummary = (message, total) => total > 1 ? total + ' tin nhắn mới từ ' + shorten(message.sender, 30) : shorten(message.sender, 30) + ': ' + shorten(message.text, 80);
