const letters = Array.from({ length: 26 }, (_, i) => String.fromCharCode(65 + i));
const digits = Array.from({ length: 10 }, (_, i) => i);
const functionKeys = Array.from({ length: 12 }, (_, i) => i + 1);

const VK_VALUES = {
  BACK: 0x08, TAB: 0x09, RETURN: 0x0d, SHIFT: 0x10, CONTROL: 0x11, MENU: 0x12, PAUSE: 0x13, CAPITAL: 0x14, ESCAPE: 0x1b, SPACE: 0x20,
  PRIOR: 0x21, NEXT: 0x22, END: 0x23, HOME: 0x24, LEFT: 0x25, UP: 0x26, RIGHT: 0x27, DOWN: 0x28, SNAPSHOT: 0x2c, INSERT: 0x2d, DELETE: 0x2e,
  LWIN: 0x5b, RWIN: 0x5c, APPS: 0x5d, MULTIPLY: 0x6a, ADD: 0x6b, SUBTRACT: 0x6d, DECIMAL: 0x6e, DIVIDE: 0x6f, NUMLOCK: 0x90, SCROLL: 0x91,
  VOLUME_MUTE: 0xad, VOLUME_DOWN: 0xae, VOLUME_UP: 0xaf, MEDIA_NEXT: 0xb0, MEDIA_PREV: 0xb1, MEDIA_STOP: 0xb2, MEDIA_PLAY_PAUSE: 0xb3,
  OEM_1: 0xba, OEM_PLUS: 0xbb, OEM_COMMA: 0xbc, OEM_MINUS: 0xbd, OEM_PERIOD: 0xbe, OEM_2: 0xbf, OEM_3: 0xc0, OEM_4: 0xdb, OEM_5: 0xdc, OEM_6: 0xdd, OEM_7: 0xde
};
for (const letter of letters) VK_VALUES[letter] = letter.charCodeAt(0);
for (const digit of digits) {
  VK_VALUES['D' + digit] = 0x30 + digit;
  VK_VALUES['NUMPAD' + digit] = 0x60 + digit;
}
for (const number of functionKeys) VK_VALUES['F' + number] = 0x6f + number;

export const VK = Object.freeze(VK_VALUES);

const NAMES = new Map([
  [VK.BACK, 'Backspace'], [VK.TAB, 'Tab'], [VK.RETURN, 'Enter'], [VK.SHIFT, 'Shift'], [VK.CONTROL, 'Ctrl'], [VK.MENU, 'Alt'], [VK.PAUSE, 'Pause'],
  [VK.CAPITAL, 'CapsLock'], [VK.ESCAPE, 'Esc'], [VK.SPACE, 'Space'], [VK.PRIOR, 'PgUp'], [VK.NEXT, 'PgDn'], [VK.END, 'End'], [VK.HOME, 'Home'],
  [VK.LEFT, '←'], [VK.UP, '↑'], [VK.RIGHT, '→'], [VK.DOWN, '↓'], [VK.SNAPSHOT, 'PrtSc'], [VK.INSERT, 'Insert'], [VK.DELETE, 'Delete'],
  [VK.LWIN, 'Win'], [VK.RWIN, 'Win phải'], [VK.APPS, 'Menu'], [VK.MULTIPLY, 'Num *'], [VK.ADD, 'Num +'], [VK.SUBTRACT, 'Num -'], [VK.DECIMAL, 'Num .'],
  [VK.DIVIDE, 'Num /'], [VK.NUMLOCK, 'NumLock'], [VK.SCROLL, 'ScrollLock'], [0xa0, 'Shift'], [0xa1, 'Shift phải'], [0xa2, 'Ctrl'], [0xa3, 'Ctrl phải'],
  [0xa4, 'Alt'], [0xa5, 'AltGr'], [VK.VOLUME_MUTE, 'Tắt tiếng'], [VK.VOLUME_DOWN, 'Giảm âm'], [VK.VOLUME_UP, 'Tăng âm'], [VK.MEDIA_NEXT, 'Bài kế'],
  [VK.MEDIA_PREV, 'Bài trước'], [VK.MEDIA_STOP, 'Dừng phát'], [VK.MEDIA_PLAY_PAUSE, 'Phát/Dừng'], [VK.OEM_1, ';'], [VK.OEM_PLUS, '='], [VK.OEM_COMMA, ','],
  [VK.OEM_MINUS, '-'], [VK.OEM_PERIOD, '.'], [VK.OEM_2, '/'], [VK.OEM_3, '`'], [VK.OEM_4, '['], [VK.OEM_5, '\\'], [VK.OEM_6, ']'], [VK.OEM_7, "'"]
]);
for (const letter of letters) NAMES.set(VK[letter], letter);
for (const digit of digits) {
  NAMES.set(VK['D' + digit], String(digit));
  NAMES.set(VK['NUMPAD' + digit], 'Num ' + digit);
}
for (let i = 1; i <= 24; i++) NAMES.set(0x6f + i, 'F' + i);

export const keyName = vk => NAMES.get(vk) || '0x' + (vk >>> 0).toString(16).toUpperCase().padStart(2, '0');

export const comboText = keys => Array.from(keys || [], keyName).join(' + ');

const CODES = new Map([
  ['Backspace', VK.BACK], ['Tab', VK.TAB], ['Enter', VK.RETURN], ['NumpadEnter', VK.RETURN], ['ShiftLeft', VK.SHIFT], ['ShiftRight', VK.SHIFT],
  ['ControlLeft', VK.CONTROL], ['ControlRight', VK.CONTROL], ['AltLeft', VK.MENU], ['AltRight', VK.MENU], ['MetaLeft', VK.LWIN], ['MetaRight', VK.RWIN],
  ['OSLeft', VK.LWIN], ['OSRight', VK.RWIN], ['Pause', VK.PAUSE], ['CapsLock', VK.CAPITAL], ['Escape', VK.ESCAPE], ['Space', VK.SPACE], ['PageUp', VK.PRIOR],
  ['PageDown', VK.NEXT], ['End', VK.END], ['Home', VK.HOME], ['ArrowLeft', VK.LEFT], ['ArrowUp', VK.UP], ['ArrowRight', VK.RIGHT], ['ArrowDown', VK.DOWN],
  ['PrintScreen', VK.SNAPSHOT], ['Insert', VK.INSERT], ['Delete', VK.DELETE], ['ContextMenu', VK.APPS], ['NumpadMultiply', VK.MULTIPLY], ['NumpadAdd', VK.ADD],
  ['NumpadSubtract', VK.SUBTRACT], ['NumpadDecimal', VK.DECIMAL], ['NumpadDivide', VK.DIVIDE], ['NumLock', VK.NUMLOCK], ['ScrollLock', VK.SCROLL],
  ['AudioVolumeMute', VK.VOLUME_MUTE], ['AudioVolumeDown', VK.VOLUME_DOWN], ['AudioVolumeUp', VK.VOLUME_UP], ['VolumeMute', VK.VOLUME_MUTE],
  ['VolumeDown', VK.VOLUME_DOWN], ['VolumeUp', VK.VOLUME_UP], ['MediaTrackNext', VK.MEDIA_NEXT], ['MediaTrackPrevious', VK.MEDIA_PREV],
  ['MediaStop', VK.MEDIA_STOP], ['MediaPlayPause', VK.MEDIA_PLAY_PAUSE], ['Semicolon', VK.OEM_1], ['Equal', VK.OEM_PLUS], ['Comma', VK.OEM_COMMA],
  ['Minus', VK.OEM_MINUS], ['Period', VK.OEM_PERIOD], ['Slash', VK.OEM_2], ['Backquote', VK.OEM_3], ['BracketLeft', VK.OEM_4], ['Backslash', VK.OEM_5],
  ['BracketRight', VK.OEM_6], ['Quote', VK.OEM_7], ['IntlBackslash', 0xe2], ['IntlRo', 0xc1], ['IntlYen', VK.OEM_5], ['NumpadEqual', VK.OEM_PLUS],
  ['NumpadComma', 0xc2]
]);
for (const letter of letters) CODES.set('Key' + letter, VK[letter]);
for (const digit of digits) {
  CODES.set('Digit' + digit, VK['D' + digit]);
  CODES.set('Numpad' + digit, VK['NUMPAD' + digit]);
}
for (let i = 1; i <= 24; i++) CODES.set('F' + i, 0x6f + i);

const NAMED_KEYS = new Set(['Backspace', 'Tab', 'Enter', 'Escape', 'PageUp', 'PageDown', 'End', 'Home', 'ArrowLeft', 'ArrowUp', 'ArrowRight', 'ArrowDown', 'Insert', 'Delete']);

export function vkFromEvent(event) {
  const code = event.code || '';
  if (code !== '' && code !== 'Unidentified') return CODES.get(code) || 0;
  return NAMED_KEYS.has(event.key) ? CODES.get(event.key) : 0;
}

const CHARACTERS = new Map([[' ', [VK.SPACE]]]);
for (const letter of letters) {
  CHARACTERS.set(letter.toLowerCase(), [VK[letter]]);
  CHARACTERS.set(letter, [VK.SHIFT, VK[letter]]);
}
for (const digit of digits) {
  CHARACTERS.set(String(digit), [VK['D' + digit]]);
  CHARACTERS.set(')!@#$%^&*('[digit], [VK.SHIFT, VK['D' + digit]]);
}
for (const [plain, shifted, vk] of [
  [';', ':', VK.OEM_1], ['=', '+', VK.OEM_PLUS], [',', '<', VK.OEM_COMMA], ['-', '_', VK.OEM_MINUS], ['.', '>', VK.OEM_PERIOD], ['/', '?', VK.OEM_2],
  ['`', '~', VK.OEM_3], ['[', '{', VK.OEM_4], ['\\', '|', VK.OEM_5], [']', '}', VK.OEM_6], ["'", '"', VK.OEM_7]
]) {
  CHARACTERS.set(plain, [vk]);
  CHARACTERS.set(shifted, [VK.SHIFT, vk]);
}

export const keysForCharacter = character => CHARACTERS.get(character) || null;
