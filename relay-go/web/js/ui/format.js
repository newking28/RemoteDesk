const palette = ['#0078d4', '#107c10', '#ca5010', '#881798', '#0099bc', '#c239b3', '#4e525e', '#0063b1', '#8e562f', '#498205'];

export function avatarColor(seed) {
  let hash = 2166136261;
  for (let i = 0; i < seed.length; i++) {
    hash ^= seed.charCodeAt(i);
    hash = Math.imul(hash, 16777619) >>> 0;
  }
  return palette[hash % palette.length];
}

export function initials(text) {
  const words = String(text ?? '').normalize('NFC').replace(/[([{].*?[)\]}]/g, ' ').match(/[\p{L}\p{N}]+/gu) ?? [];
  if (!words.length) return '?';
  const first = Array.from(words[0])[0];
  const last = words.length > 1 ? Array.from(words.at(-1))[0] : '';
  return (first + last).toLocaleUpperCase('vi');
}

const two = value => String(value).padStart(2, '0');

export const clock = date => two(date.getHours()) + ':' + two(date.getMinutes());

const dayStart = date => new Date(date.getFullYear(), date.getMonth(), date.getDate()).getTime();

export function relativeTime(stamp, now = new Date()) {
  if (!stamp) return '';
  const date = new Date(stamp);
  const passed = now.getTime() - date.getTime();
  if (Math.abs(passed) < 60000) return 'Vừa xong';
  if (passed > 0 && passed < 3600000) return Math.floor(passed / 60000) + ' phút trước';
  const days = Math.round((dayStart(now) - dayStart(date)) / 86400000);
  if (days === 0) return clock(date) + ' hôm nay';
  if (days === 1) return 'Hôm qua';
  const day = two(date.getDate()) + '/' + two(date.getMonth() + 1);
  return date.getFullYear() === now.getFullYear() ? day : day + '/' + date.getFullYear();
}

export function speed(kilobytes) {
  if (!(kilobytes > 0)) return '0 KB/s';
  if (kilobytes < 1000) return (kilobytes < 10 ? kilobytes.toFixed(1) : Math.round(kilobytes).toString()).replace('.', ',') + ' KB/s';
  return (kilobytes / 1024).toFixed(1).replace('.', ',') + ' MB/s';
}

export function elapsed(milliseconds) {
  const total = Math.max(0, Math.floor(milliseconds / 1000));
  const hours = Math.floor(total / 3600);
  return (hours ? two(hours) + ':' : '') + two(Math.floor(total / 60) % 60) + ':' + two(total % 60);
}

export function fileName(name, extension, date = new Date()) {
  const clean = String(name ?? '').replace(/[\\/:*?"<>|\u0000-\u001f]/g, '_').trim().replace(/^\.+|\.+$/g, '').slice(0, 60) || 'RemoteDesk';
  const stamp = date.getFullYear() + two(date.getMonth() + 1) + two(date.getDate()) + '_' + two(date.getHours()) + two(date.getMinutes()) + two(date.getSeconds());
  return clean + '_' + stamp + '.' + extension;
}

export function shorten(text, max = 80) {
  const flat = cleanLine(String(text ?? '').slice(0, max * 20));
  const letters = Array.from(flat);
  return letters.length > max ? letters.slice(0, max - 1).join('') + '…' : flat;
}

export function cleanLine(text) {
  return String(text ?? '').replace(/[\u202a-\u202e\u2066-\u2069\u200e\u200f\u061c]/g, '').replace(/[\s\u0000-\u001f]+/g, ' ').trim();
}

export const count = value => new Intl.NumberFormat('vi-VN').format(value);

export function parseInvite(text) {
  const source = String(text ?? '').slice(0, 2000).normalize('NFC').replace(/\u00a0/g, ' ');
  const id = source.match(/\bID\D{0,12}(\d{3}[ .-]?\d{3}[ .-]?\d{3})(?!\d)/i) ?? source.match(/(?:^|\D)(\d{3}[ .-]?\d{3}[ .-]?\d{3})(?!\d)/);
  const password = source.match(/(?:mật khẩu|mat khau|password|pass|mk)\s*[:=]?\s*([^\s]+)/i);
  return { id: id ? id[1].replace(/\D/g, '') : null, password: password ? password[1] : null };
}
