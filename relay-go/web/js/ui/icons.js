const SPACE = 'http://www.w3.org/2000/svg';

const clip = 'M9 4.5H7A1.5 1.5 0 0 0 5.5 6v13A1.5 1.5 0 0 0 7 20.5h10a1.5 1.5 0 0 0 1.5-1.5V6A1.5 1.5 0 0 0 17 4.5h-2M9.5 3h5a.5.5 0 0 1 .5.5v2a.5.5 0 0 1-.5.5h-5a.5.5 0 0 1-.5-.5v-2a.5.5 0 0 1 .5-.5z';
const lens = 'M10.5 4a6.5 6.5 0 1 1 0 13 6.5 6.5 0 0 1 0-13zM15.3 15.3l5.2 5.2';
const pane = 'M4 5h16a1 1 0 0 1 1 1v12a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1z';
const folder = 'M3.5 7A1.5 1.5 0 0 1 5 5.5h4.2l2 2.5H19a1.5 1.5 0 0 1 1.5 1.5V17a1.5 1.5 0 0 1-1.5 1.5H5A1.5 1.5 0 0 1 3.5 17z';
const screen = 'M3.5 4.5h17A1.5 1.5 0 0 1 22 6v9.5a1.5 1.5 0 0 1-1.5 1.5h-17A1.5 1.5 0 0 1 2 15.5V6a1.5 1.5 0 0 1 1.5-1.5z';
const rodent = 'M12 3a5.5 5.5 0 0 1 5.5 5.5v7a5.5 5.5 0 0 1-11 0v-7A5.5 5.5 0 0 1 12 3z';
const eye = 'M2.5 12S6 5.5 12 5.5 21.5 12 21.5 12 18 18.5 12 18.5 2.5 12 2.5 12zM12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z';
const speaker = 'M4 9.5v5h3.5l4.5 4v-13l-4.5 4z';
const disc = 'M12 3.5a8.5 8.5 0 1 0 0 17 8.5 8.5 0 0 0 0-17z';

const paths = {
  bolt: 'M13.2 2.5 5 13.5h6l-1.2 8L18 10.5h-6z',
  keyboard: 'M3.5 6h17A1.5 1.5 0 0 1 22 7.5v9a1.5 1.5 0 0 1-1.5 1.5h-17A1.5 1.5 0 0 1 2 16.5v-9A1.5 1.5 0 0 1 3.5 6zM6 10h.01M9 10h.01M12 10h.01M15 10h.01M18 10h.01M8 14h8',
  keyboardHide: 'M4 3.5h16a1 1 0 0 1 1 1v9a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1v-9a1 1 0 0 1 1-1zM7 7.5h.01M10.3 7.5h.01M13.7 7.5h.01M17 7.5h.01M8.5 11h7M9 18l3 3 3-3',
  mouse: rodent + 'M12 7v3.5',
  mouseLeft: { d: rodent + 'M12 3v7.5M6.5 10.5h11', f: 'M12 3a5.5 5.5 0 0 0-5.5 5.5v2H12z' },
  mouseRight: { d: rodent + 'M12 3v7.5M6.5 10.5h11', f: 'M12 3a5.5 5.5 0 0 1 5.5 5.5v2H12z' },
  mouseMiddle: { d: rodent, f: 'M12 6a1.3 1.3 0 0 1 1.3 1.3v3a1.3 1.3 0 0 1-2.6 0v-3A1.3 1.3 0 0 1 12 6z' },
  zoomIn: lens + 'M10.5 7.8v5.4M7.8 10.5h5.4',
  zoomOut: lens + 'M7.8 10.5h5.4',
  search: lens,
  more: { f: 'M5.5 10.3a1.7 1.7 0 1 1 0 3.4 1.7 1.7 0 0 1 0-3.4zM12 10.3a1.7 1.7 0 1 1 0 3.4 1.7 1.7 0 0 1 0-3.4zM18.5 10.3a1.7 1.7 0 1 1 0 3.4 1.7 1.7 0 0 1 0-3.4z' },
  clipboard: clip,
  paste: clip + 'M9 11h6M9 14.5h6',
  chat: 'M12 4c4.7 0 8.5 3.1 8.5 7s-3.8 7-8.5 7c-1.1 0-2.1-.2-3-.5L4.5 19l1.2-3.4c-1.4-1.2-2.2-2.8-2.2-4.6 0-3.9 3.8-7 8.5-7zM8.5 9.7h7M8.5 12.7h4.5',
  monitor: screen + 'M12 17v3M8 20h8',
  monitors: 'M3 6.5h10a1 1 0 0 1 1 1v6a1 1 0 0 1-1 1H3a1 1 0 0 1-1-1v-6a1 1 0 0 1 1-1zM8 14.5v3M5 17.5h6M17 6.5h4a1 1 0 0 1 1 1v6a1 1 0 0 1-1 1h-4M19 14.5v3M17 17.5h4',
  quality: 'M15.5 5a2.2 2.2 0 1 0 0 4.4 2.2 2.2 0 0 0 0-4.4zM8.5 14.6a2.2 2.2 0 1 0 0 4.4 2.2 2.2 0 0 0 0-4.4zM4 7.2h9.3M17.7 7.2H20M4 16.8h2.3M10.7 16.8H20',
  camera: 'M4 7.5h3L8.5 5h7L17 7.5h3A1.5 1.5 0 0 1 21.5 9v9a1.5 1.5 0 0 1-1.5 1.5H4A1.5 1.5 0 0 1 2.5 18V9A1.5 1.5 0 0 1 4 7.5zM12 9.5a3.75 3.75 0 1 0 0 7.5 3.75 3.75 0 0 0 0-7.5z',
  tools: 'M20.2 6.6 17.5 9.3l-2.8-2.8 2.7-2.7a5 5 0 0 0-6.6 6.2L4 16.8a2 2 0 0 0 0 2.9l.3.3a2 2 0 0 0 2.9 0l6.8-6.8a5 5 0 0 0 6.2-6.6z',
  fullscreen: 'M4 9V4h5M20 9V4h-5M4 15v5h5M20 15v5h-5',
  fullscreenExit: 'M9 4v5H4M15 4v5h5M9 20v-5H4M15 20v-5h5',
  close: 'M6 6l12 12M18 6 6 18',
  power: 'M12 3v8M7.1 6.1a7.5 7.5 0 1 0 9.8 0',
  refresh: 'M19.5 12a7.5 7.5 0 1 1-2.2-5.3L19.5 9M19.5 4v5h-5',
  lock: 'M7 10.5h10a1.5 1.5 0 0 1 1.5 1.5v7a1.5 1.5 0 0 1-1.5 1.5H7A1.5 1.5 0 0 1 5.5 19v-7A1.5 1.5 0 0 1 7 10.5zM8 10.5V8a4 4 0 0 1 8 0v2.5',
  shield: 'M12 3l7.5 2.8v5.4c0 4.6-3 8.2-7.5 9.8-4.5-1.6-7.5-5.2-7.5-9.8V5.8z',
  copy: 'M9.5 8h9A1.5 1.5 0 0 1 20 9.5v10a1.5 1.5 0 0 1-1.5 1.5h-9A1.5 1.5 0 0 1 8 19.5v-10A1.5 1.5 0 0 1 9.5 8zM16 5v-.5A1.5 1.5 0 0 0 14.5 3h-9A1.5 1.5 0 0 0 4 4.5v10A1.5 1.5 0 0 0 5.5 16',
  cut: 'M6.5 5a2.5 2.5 0 1 0 0 5 2.5 2.5 0 0 0 0-5zM6.5 14a2.5 2.5 0 1 0 0 5 2.5 2.5 0 0 0 0-5zM8.6 8.9 20 17.5M8.6 15.1 20 6.5',
  undo: 'M8 5 4 9l4 4M4 9h10a5.5 5.5 0 0 1 0 11h-3',
  redo: 'M16 5l4 4-4 4M20 9H10a5.5 5.5 0 0 0 0 11h3',
  selectAll: 'M4 7V5.5A1.5 1.5 0 0 1 5.5 4H7M10.5 4h3M17 4h1.5A1.5 1.5 0 0 1 20 5.5V7M20 10.5v3M20 17v1.5a1.5 1.5 0 0 1-1.5 1.5H17M13.5 20h-3M7 20H5.5A1.5 1.5 0 0 1 4 18.5V17M4 13.5v-3M8.5 8.5h7v7h-7z',
  save: 'M5.5 4h11L20 7.5v11a1.5 1.5 0 0 1-1.5 1.5h-13A1.5 1.5 0 0 1 4 18.5v-13A1.5 1.5 0 0 1 5.5 4zM8 4v4.5h7V4M7.5 20v-6.5h9V20',
  print: 'M7 9V3.5h10V9M7 17H5a1.5 1.5 0 0 1-1.5-1.5v-5A1.5 1.5 0 0 1 5 9h14a1.5 1.5 0 0 1 1.5 1.5v5A1.5 1.5 0 0 1 19 17h-2M7 14h10v6.5H7z',
  plus: 'M12 5v14M5 12h14',
  minus: 'M5 12h14',
  tabNew: pane + 'M3 9h18M12 11.5v5M9.5 14h5',
  tabClose: pane + 'M3 9h18M10 12l4 4M14 12l-4 4',
  history: 'M4.5 12a7.5 7.5 0 1 0 2.2-5.3L4.5 9M4.5 4v5h5M12 8v4.5l3 1.8',
  folder,
  folderNew: folder + 'M12 10.8v5M9.5 13.3h5',
  windows: 'M8 8h11.5a1 1 0 0 1 1 1v9.5a1 1 0 0 1-1 1H8a1 1 0 0 1-1-1V9a1 1 0 0 1 1-1zM7 11.5h13.5M4 15.5V6a1 1 0 0 1 1-1h11',
  start: { f: 'M4 4h7.4v7.4H4zM12.6 4H20v7.4h-7.4zM4 12.6h7.4V20H4zM12.6 12.6H20V20h-7.4z' },
  desktop: screen + 'M6 13.5h5M12 17v3M8 20h8',
  terminal: pane + 'M7 9.5l3 2.5-3 2.5M12.5 15H17',
  taskView: 'M4 5.5h7v6H4zM13 5.5h7v6h-7zM4 14h16v4.5H4z',
  settings: 'M10.3 3.5h3.4l.5 2.4 1.9 1.1 2.3-.8 1.7 3-1.8 1.6v2.3l1.8 1.6-1.7 3-2.3-.8-1.9 1.1-.5 2.5h-3.4l-.5-2.5-1.9-1.1-2.3.8-1.7-3 1.8-1.6v-2.3L3.9 9.2l1.7-3 2.3.8 1.9-1.1zM12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z',
  list: 'M4 7h16M4 12h16M4 17h10',
  crop: 'M7 3v14h14M3 7h14v14',
  menu: 'M7 4h10a1 1 0 0 1 1 1v14a1 1 0 0 1-1 1H7a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1zM9 8h6M9 12h6M9 16h4',
  hand: 'M8.5 12V5.8a1.5 1.5 0 0 1 3 0V11M11.5 10.5v-6a1.5 1.5 0 0 1 3 0V11M14.5 11V6a1.5 1.5 0 0 1 3 0v7.5c0 4-2.3 7-6 7-2.7 0-4.2-1.2-5.6-3.6l-2-3.5a1.4 1.4 0 0 1 2.4-1.5l2.2 2.6z',
  tap: 'M9.5 13V7a1.7 1.7 0 0 1 3.4 0v5l4.3.9a2 2 0 0 1 1.6 2.2l-.5 3a3.5 3.5 0 0 1-3.5 3h-2.6a4 4 0 0 1-3.2-1.6l-3.3-4.1a1.5 1.5 0 0 1 2.2-2zM6.7 8.7a4.8 4.8 0 1 1 9 0',
  touchpad: pane + 'M3 14.5h18M12 14.5V19',
  pointer: 'M6 4l12.5 7.8-5.7 1.5-2.6 5.5z',
  up: 'M6 15l6-6 6 6',
  down: 'M6 9l6 6 6-6',
  left: 'M15 6l-6 6 6 6',
  right: 'M9 6l6 6-6 6',
  arrowUp: 'M12 19V5M6 11l6-6 6 6',
  arrowDown: 'M12 5v14M6 13l6 6 6-6',
  arrowLeft: 'M19 12H5M11 6l-6 6 6 6',
  arrowRight: 'M5 12h14M13 6l6 6-6 6',
  eye,
  eyeOff: eye + 'M4 3.5l16 17',
  laptop: 'M5.5 5h13A1.5 1.5 0 0 1 20 6.5V15H4V6.5A1.5 1.5 0 0 1 5.5 5zM2.5 18.5h19',
  contacts: 'M12 4a4 4 0 1 0 0 8 4 4 0 0 0 0-8zM4.5 20c.6-3.6 3.7-5.5 7.5-5.5s6.9 1.9 7.5 5.5',
  pencil: 'M4 20l1-4.5L16.5 4 20 7.5 8.5 19zM14 6.5l3.5 3.5',
  trash: 'M4.5 7h15M9.5 7V4.5h5V7M6.5 7l1 13h9l1-13M10 10.5v6M14 10.5v6',
  key: 'M14.8 3.8a5.4 5.4 0 1 1-3.8 9.2L4 20M6.5 17.5l2 2M9 15l1.8 1.8M16.2 7.8h.01',
  info: disc + 'M12 11v5.5M12 7.8h.01',
  help: disc + 'M9.6 9.6a2.5 2.5 0 1 1 3.4 2.3c-.7.3-1 .8-1 1.6M12 16.6h.01',
  share: 'M12 15V3.5M8 7l4-4 4 4M7.5 10.5h-2v10h13v-10h-2',
  moon: 'M19.5 14.5a8 8 0 0 1-10-10 8 8 0 1 0 10 10z',
  logout: 'M10 4H5.5A1.5 1.5 0 0 0 4 5.5v13A1.5 1.5 0 0 0 5.5 20H10M9.5 12h11M16.5 8l4 4-4 4',
  send: 'M3.5 11.5 20.5 4 15 20.5l-3.5-7zM11.5 13.5l9-9.5',
  star: 'M12 3.5l2.6 5.4 5.9.8-4.3 4.1 1 5.9-5.2-2.8-5.2 2.8 1-5.9-4.3-4.1 5.9-.8z',
  check: 'M5 12.5l4.5 4.5L19 7.5',
  alert: 'M12 4 2.8 19.5h18.4zM12 10v4.5M12 17h.01',
  offline: 'M3 3l18 18M8.5 16a5 5 0 0 1 7 0M5.3 12.6a9.5 9.5 0 0 1 4-2.3M14.5 10.2a9.5 9.5 0 0 1 4.2 2.4M2.5 9a14 14 0 0 1 4.3-2.7M11 5a14 14 0 0 1 10.5 4M12 19.5h.01',
  download: 'M12 4v11M7.5 10.5 12 15l4.5-4.5M5 19.5h14',
  upload: 'M12 15V4M7.5 8.5 12 4l4.5 4.5M5 19.5h14',
  image: 'M5.5 4.5h13a1 1 0 0 1 1 1v13a1 1 0 0 1-1 1h-13a1 1 0 0 1-1-1v-13a1 1 0 0 1 1-1zM4.5 16l4.5-4.5 4 4 2.5-2.5 4 4M15 8.5h.01',
  fit: 'M4 9V5.5A1.5 1.5 0 0 1 5.5 4H9M15 4h3.5A1.5 1.5 0 0 1 20 5.5V9M20 15v3.5a1.5 1.5 0 0 1-1.5 1.5H15M9 20H5.5A1.5 1.5 0 0 1 4 18.5V15M8.5 9.5h7v5h-7z',
  phone: 'M8 2.5h8A1.5 1.5 0 0 1 17.5 4v16a1.5 1.5 0 0 1-1.5 1.5H8A1.5 1.5 0 0 1 6.5 20V4A1.5 1.5 0 0 1 8 2.5zM11 18.5h2',
  volumeUp: speaker + 'M15.5 9a4.2 4.2 0 0 1 0 6M18 6.5a8 8 0 0 1 0 11',
  volumeDown: speaker + 'M15.5 9a4.2 4.2 0 0 1 0 6',
  volumeMute: speaker + 'M16 9.5l5 5M21 9.5l-5 5',
  mediaPlay: 'M4.5 5.5l8 6.5-8 6.5zM16 6v12M20 6v12',
  mediaNext: 'M5 5.5l9.5 6.5L5 18.5zM18.5 5.5v13',
  mediaPrev: 'M19 5.5 9.5 12l9.5 6.5zM5.5 5.5v13',
  mediaStop: 'M6 6h12v12H6z',
  backspace: 'M9 5.5h10.5a1 1 0 0 1 1 1v11a1 1 0 0 1-1 1H9L3 12zM11.5 9.5l5 5M16.5 9.5l-5 5',
  enter: 'M19.5 5v6a2 2 0 0 1-2 2H5M9 9l-4 4 4 4',
  speed: 'M4.7 18a9 9 0 1 1 14.6 0M12 14.5l4-5.5M12 13.5a1.2 1.2 0 1 0 0 2.4 1.2 1.2 0 0 0 0-2.4z'
};

function shape(tag, attributes) {
  const node = document.createElementNS(SPACE, tag);
  for (const [key, value] of Object.entries(attributes)) node.setAttribute(key, value);
  return node;
}

function root(box, className) {
  return shape('svg', { viewBox: box, class: className, 'aria-hidden': 'true', focusable: 'false' });
}

export function icon(name, className = '') {
  const svg = root('0 0 24 24', ('icon ' + className).trim());
  const entry = paths[name] ?? paths.info;
  const { d, f } = typeof entry === 'string' ? { d: entry } : entry;
  if (f) svg.append(shape('path', { d: f, class: 'solid' }));
  if (d) svg.append(shape('path', { d }));
  return svg;
}

export function logo(className = '') {
  const svg = root('0 0 100 100', ('logo ' + className).trim());
  svg.append(
    shape('rect', { x: 20, y: 22, width: 60, height: 40, rx: 5, class: 'line' }),
    shape('path', { d: 'M50 62v12M34 76h32', class: 'line' }),
    shape('path', { d: 'M45 30v23l5.5-5.5L55 56l3.5-2-4.5-8h7.5z', class: 'fill' })
  );
  return svg;
}

const fingers = {
  tap: [['finger', 20, 20]],
  double: [['finger', 20, 20], ['path', 'M20 7a13 13 0 1 0 .01 0']],
  hold: [['finger', 20, 20], ['path', 'M20 6a14 14 0 1 1-14 14', 'hot']],
  drag: [['finger', 10, 20], ['path', 'M19 20h14M28 14.5l6 5.5-6 5.5']],
  twoTap: [['finger', 13, 20], ['finger', 27, 20]],
  scroll: [['finger', 11, 20], ['finger', 29, 20], ['path', 'M20 6v28M16 10l4-4 4 4M16 30l4 4 4-4']],
  pinch: [['finger', 15.5, 24.5], ['finger', 24.5, 15.5], ['path', 'M6.5 28v5.5H12M33.5 12V6.5H28M7 33l3.5-3.5M33 7l-3.5 3.5']],
  pan: [['finger', 9, 24], ['finger', 20, 21], ['finger', 31, 24], ['path', 'M8 10h24M12 6l-4 4 4 4M28 6l4 4-4 4']],
  move: [['finger', 20, 20], ['path', 'M20 11V5M17 8l3-3 3 3M20 29v6M17 32l3 3 3-3M11 20H5M8 17l-3 3 3 3M29 20h6M32 17l3 3-3 3']]
};

export function gesture(name) {
  const svg = root('0 0 40 40', 'gesture');
  for (const [kind, first, second] of fingers[name]) {
    if (kind === 'finger') svg.append(shape('circle', { cx: first, cy: second, r: 5.5, class: 'finger' }));
    else svg.append(shape('path', { d: first, class: second || '' }));
  }
  return svg;
}

export function ring() {
  const svg = root('0 0 80 80', 'ring');
  svg.append(shape('circle', { cx: 40, cy: 40, r: 34, class: 'track' }), shape('circle', { cx: 40, cy: 40, r: 34, class: 'fill', pathLength: 100 }));
  return svg;
}

export function arrowCursor() {
  const svg = root('0 0 15 22', 'arrow-cursor');
  svg.append(shape('path', { d: 'M1 1v17l4.2-4 3 6.6 2.6-1.2-2.9-6.4H13z' }));
  return svg;
}
