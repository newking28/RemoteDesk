import { VK, keyName } from '../core/index.js';

const entry = (label, icon, ...keys) => ({ label, icon, keys });
const { CONTROL, SHIFT, MENU, LWIN } = VK;

const copy = entry('Sao chép', 'copy', CONTROL, VK.C);
const paste = entry('Dán', 'paste', CONTROL, VK.V);
const cut = entry('Cắt', 'cut', CONTROL, VK.X);
const undo = entry('Hoàn tác', 'undo', CONTROL, VK.Z);
const redo = entry('Làm lại', 'redo', CONTROL, VK.Y);
const selectAll = entry('Chọn tất cả', 'selectAll', CONTROL, VK.A);
const altTab = entry('Chuyển cửa sổ', 'windows', MENU, VK.TAB);
const secure = entry('Màn hình bảo mật (Ctrl+Alt+Del)', 'shield', CONTROL, MENU, VK.DELETE);
const start = entry('Mở menu Start', 'start', LWIN);

export const favourites = [copy, paste, cut, undo, selectAll, altTab, secure, start];

export const editing = [
  copy, paste, cut, undo, redo, selectAll,
  entry('Lưu', 'save', CONTROL, VK.S),
  entry('Tìm kiếm', 'search', CONTROL, VK.F),
  entry('In', 'print', CONTROL, VK.P),
  entry('Tạo mới / cửa sổ mới', 'plus', CONTROL, VK.N),
  entry('Mở tab mới', 'tabNew', CONTROL, VK.T),
  entry('Đóng tab', 'tabClose', CONTROL, VK.W),
  entry('Mở lại tab vừa đóng', 'history', CONTROL, SHIFT, VK.T),
  entry('Cửa sổ ẩn danh / thư mục mới', 'folderNew', CONTROL, SHIFT, VK.N)
];

export const system = [
  secure,
  entry('Trình quản lý tác vụ (Task Manager)', 'speed', CONTROL, SHIFT, VK.ESCAPE),
  altTab,
  entry('Đóng cửa sổ / ứng dụng', 'close', MENU, VK.F4),
  start,
  entry('Hiện màn hình nền', 'desktop', LWIN, VK.D),
  entry('Mở File Explorer', 'folder', LWIN, VK.E),
  entry('Hộp thoại Run', 'terminal', LWIN, VK.R),
  entry('Khóa máy', 'lock', LWIN, VK.L),
  entry('Xem các cửa sổ (Task View)', 'taskView', LWIN, VK.TAB),
  entry('Cài đặt Windows', 'settings', LWIN, VK.I),
  entry('Menu nhanh hệ thống', 'list', LWIN, VK.X),
  entry('Chụp một vùng màn hình', 'crop', LWIN, SHIFT, VK.S),
  entry('Chụp toàn màn hình (PrtSc)', 'camera', VK.SNAPSHOT),
  entry('Menu chuột phải', 'menu', SHIFT, VK.F10),
  entry('Làm mới', 'refresh', VK.F5)
];

export const singleKeys = [
  [VK.ESCAPE, 'Thoát'], [VK.TAB, 'Chuyển ô'], [VK.BACK, 'Xóa lùi'], [VK.RETURN, 'Xác nhận'],
  [VK.DELETE, 'Xóa'], [VK.INSERT, 'Chèn'], [VK.UP, 'Lên'], [VK.SPACE, 'Phím cách'],
  [VK.HOME, 'Đầu dòng'], [VK.LEFT, 'Trái'], [VK.DOWN, 'Xuống'], [VK.RIGHT, 'Phải'],
  [VK.END, 'Cuối dòng'], [VK.PRIOR, 'Lên trang'], [VK.NEXT, 'Xuống trang']
];

export const functionKeys = Array.from({ length: 12 }, (_, i) => VK['F' + (i + 1)]);

export const otherKeys = [
  entry('Phím Menu (chuột phải)', 'menu', VK.APPS),
  entry('Bật/tắt chữ hoa', 'arrowUp', VK.CAPITAL),
  entry('Bật/tắt bàn phím số', 'keyboard', VK.NUMLOCK),
  entry('Scroll Lock', 'lock', VK.SCROLL),
  entry('Pause / Break', 'mediaPlay', VK.PAUSE),
  entry('Tăng âm lượng', 'volumeUp', VK.VOLUME_UP),
  entry('Giảm âm lượng', 'volumeDown', VK.VOLUME_DOWN),
  entry('Tắt / bật tiếng', 'volumeMute', VK.VOLUME_MUTE),
  entry('Phát / tạm dừng', 'mediaPlay', VK.MEDIA_PLAY_PAUSE),
  entry('Bài kế tiếp', 'mediaNext', VK.MEDIA_NEXT),
  entry('Bài trước', 'mediaPrev', VK.MEDIA_PREV),
  entry('Dừng phát', 'mediaStop', VK.MEDIA_STOP)
];

export const stripKeys = [VK.ESCAPE, VK.TAB, VK.LEFT, VK.UP, VK.DOWN, VK.RIGHT, VK.DELETE];

export const stripCombos = [copy, paste, cut, undo, selectAll];

export const stripMore = [VK.HOME, VK.END, VK.PRIOR, VK.NEXT, VK.INSERT, ...functionKeys];

const range = (first, length) => Array.from({ length }, (_, i) => first + i);

export const keyGroups = [
  ['Chữ cái', range(VK.A, 26)],
  ['Chữ số', range(VK.D0, 10)],
  ['F1 – F12', functionKeys],
  ['Phím điều khiển', [...singleKeys.map(([vk]) => vk), VK.SNAPSHOT, VK.PAUSE, VK.APPS, VK.CAPITAL, VK.NUMLOCK, VK.SCROLL]],
  ['Dấu câu', [VK.OEM_1, VK.OEM_PLUS, VK.OEM_COMMA, VK.OEM_MINUS, VK.OEM_PERIOD, VK.OEM_2, VK.OEM_3, VK.OEM_4, VK.OEM_5, VK.OEM_6, VK.OEM_7]],
  ['Bàn phím số', [...range(VK.NUMPAD0, 10), VK.MULTIPLY, VK.ADD, VK.SUBTRACT, VK.DECIMAL, VK.DIVIDE]],
  ['Âm lượng và phát nhạc', [VK.VOLUME_MUTE, VK.VOLUME_DOWN, VK.VOLUME_UP, VK.MEDIA_PLAY_PAUSE, VK.MEDIA_NEXT, VK.MEDIA_PREV, VK.MEDIA_STOP]]
];

const short = new Map([[VK.DELETE, 'Del'], [VK.INSERT, 'Ins'], [VK.BACK, '⌫']]);

export const capName = vk => short.get(vk) ?? keyName(vk);

export const capIcon = vk => ({ [VK.LEFT]: 'arrowLeft', [VK.UP]: 'arrowUp', [VK.RIGHT]: 'arrowRight', [VK.DOWN]: 'arrowDown' })[vk] ?? null;
