import { button, el } from './dom.js';
import { gesture } from './icons.js';

const direct = [
  ['tap', 'Chạm', 'Nhấp chuột trái'],
  ['double', 'Chạm hai lần', 'Nhấp đúp để mở'],
  ['hold', 'Chạm giữ nửa giây', 'Nhấp chuột phải khi vòng tròn đầy'],
  ['drag', 'Kéo một ngón', 'Kéo thả, bôi đen'],
  ['scroll', 'Vuốt hai ngón', 'Cuộn trang'],
  ['pinch', 'Chụm, mở hai ngón', 'Thu nhỏ, phóng to'],
  ['pan', 'Kéo ba ngón', 'Di chuyển vùng đang xem'],
  ['twoTap', 'Chạm nhanh hai ngón', 'Nhấp chuột phải']
];

const touchpad = [
  ['move', 'Di một ngón', 'Di chuyển con trỏ'],
  ['tap', 'Chạm', 'Nhấp chuột trái tại con trỏ'],
  ['twoTap', 'Chạm nhanh hai ngón', 'Nhấp chuột phải'],
  ['drag', 'Chạm rồi chạm giữ và kéo', 'Kéo thả'],
  ['scroll', 'Vuốt hai ngón', 'Cuộn trang'],
  ['pinch', 'Chụm, mở hai ngón', 'Thu nhỏ, phóng to']
];

const viewing = [
  ['double', 'Chạm hai lần', 'Phóng to hoặc thu nhỏ tại điểm chạm'],
  ['drag', 'Kéo một ngón', 'Di chuyển vùng đang xem'],
  ['pinch', 'Chụm, mở hai ngón', 'Thu nhỏ, phóng to']
];

const tips = {
  direct: 'Nút bàn tay hiện khi phóng to: bật lên để kéo màn hình bằng một ngón. Cần bấm nút thật nhỏ? Chọn Chuột → Touchpad.',
  touchpad: 'Khi phóng to, màn hình tự chạy theo con trỏ. Muốn chạm thẳng vào màn hình? Chọn Chuột → Chạm trực tiếp.',
  view: 'Đang ở chế độ chỉ xem nên thao tác của bạn không gửi sang máy kia.'
};

export function showGestures(overlays, mode, { first = false, onClose } = {}) {
  const all = mode === 'view' ? viewing : mode === 'touchpad' ? touchpad : direct;
  const rows = first ? all.slice(0, 6) : all;
  const finish = () => {
    close();
    onClose?.();
  };
  const close = overlays.sheet({
    title: first ? 'Điều khiển bằng ngón tay' : 'Hướng dẫn cử chỉ cảm ứng',
    note: mode === 'view' ? 'Chế độ chỉ xem' : mode === 'touchpad' ? 'Chế độ Touchpad' : 'Chế độ chạm trực tiếp',
    className: 'help',
    onDismiss: onClose,
    content: [
      el('ul', { class: 'gestures' }, rows.map(([name, action, effect]) => el('li', {}, gesture(name), el('div', {}, el('b', { text: action }), el('span', { text: effect }))))),
      mode === 'view' || first ? null : el('p', { class: 'tip' }, el('b', { text: 'Ctrl, Alt, Shift, Win: ' }), 'chạm một lần để giữ cho thao tác kế tiếp, chạm hai lần để khóa giữ, chạm nữa để nhả.'),
      el('p', { class: 'tip', text: first && mode === 'direct' ? 'Cần bấm nút thật nhỏ? Chọn Chuột → Touchpad. Xem lại hướng dẫn này trong mục Thêm.' : tips[mode] ?? tips.direct })
    ],
    actions: [button('Đã hiểu', { className: 'primary wide', id: 'help-done', onClick: finish })]
  });
  return close;
}
