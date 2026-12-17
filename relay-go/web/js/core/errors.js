const MESSAGES = {
  'bad-id': 'ID phải gồm đúng 9 chữ số (ví dụ: 123 456 789).',
  unsupported: 'Trình duyệt này quá cũ hoặc trang không mở qua HTTPS. Hãy dùng Safari 16.4 trở lên hoặc Chrome mới.',
  relay: 'Không kết nối được máy chủ trung gian. Hãy kiểm tra kết nối mạng.',
  offline: 'Máy có ID này hiện không trực tuyến. Hãy kiểm tra lại ID và đảm bảo RemoteDesk đang chạy trên máy đó.',
  'no-answer': 'Máy kia không phản hồi qua máy chủ trung gian. Vui lòng thử lại sau ít phút.',
  'relay-busy': 'Máy chủ trung gian đang bận. Vui lòng thử lại sau ít phút.',
  'wrong-password': 'Sai mật khẩu. Vui lòng kiểm tra lại.',
  'host-busy': 'Máy kia đang bận. Vui lòng thử lại sau.',
  'locked-out': 'Nhập sai mật khẩu quá nhiều lần, vui lòng thử lại sau ít phút.',
  version: 'Phiên bản phần mềm hai máy không tương thích. Hãy cập nhật RemoteDesk trên máy kia.',
  disabled: 'Máy kia đang tắt chức năng cho phép điều khiển.',
  refused: 'Máy kia từ chối kết nối.',
  timeout: 'Máy kia không phản hồi. Vui lòng thử lại.',
  cancelled: 'Đã hủy kết nối.',
  local: 'Đã ngắt kết nối',
  remote: 'Máy kia đã ngắt kết nối',
  network: 'Mất kết nối mạng',
  inactive: 'Mất kết nối (quá thời gian chờ)',
  tampered: 'Dữ liệu bị lỗi hoặc bị can thiệp, đã ngắt kết nối',
  decode: 'Lỗi giải mã hình ảnh'
};

const RELAY_CODES = { OFFLINE: 'offline', TIMEOUT: 'no-answer', BUSY: 'relay-busy' };
const HOST_CODES = { 1: 'host-busy', 2: 'locked-out', 3: 'version', 4: 'disabled' };

export class RemoteError extends Error {
  constructor(code, message = MESSAGES[code]) {
    super(message);
    this.name = 'RemoteError';
    this.code = code;
  }
}

export const messageFor = code => MESSAGES[code];

export function relayError(line) {
  const reply = (line.startsWith('ERR ') ? line.slice(4) : line).replace(/[^\x20-\x7e]/g, '?').trim().slice(0, 32);
  if (RELAY_CODES[reply]) return new RemoteError(RELAY_CODES[reply]);
  if (reply === 'BADREQ') return new RemoteError('relay', 'Máy chủ trung gian không hiểu yêu cầu kết nối.');
  return new RemoteError('relay', 'Máy chủ trung gian báo lỗi (' + reply + ').');
}

export const hostError = status => HOST_CODES[status] ? new RemoteError(HOST_CODES[status]) : new RemoteError('refused', 'Máy kia từ chối kết nối (' + status + ').');
