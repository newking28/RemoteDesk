import { Inflater, SLACK } from './inflate.js';
import { FormatError, fromUtf8, toUtf8 } from './wire.js';

export const Type = {
  SessionRequest: 0x01,
  SessionInfo: 0x02,
  SessionOptions: 0x03,
  Disconnect: 0x04,
  Ping: 0x05,
  Pong: 0x06,
  Notice: 0x07,
  Permissions: 0x08,
  MonitorsChanged: 0x09,
  SessionPending: 0x0a,
  Frame: 0x10,
  FrameAck: 0x11,
  CursorShape: 0x12,
  CursorPos: 0x13,
  RequestKeyFrame: 0x14,
  Mouse: 0x20,
  Key: 0x21,
  Text: 0x22,
  KeyCombo: 0x23,
  Touch: 0x24,
  ReleaseAll: 0x25,
  Clipboard: 0x30,
  ClipboardRequest: 0x31,
  Chat: 0x40,
  SysInfo: 0x60,
  SysInfoResult: 0x61,
  SystemAction: 0x66,
  ActionResult: 0x6f
};

export const Permission = { Control: 1, Clipboard: 2, Tools: 8 };
export const Capability = { SecureDesktop: 2, Touch: 4 };
export const MouseKind = { Move: 0, Down: 1, Up: 2, Wheel: 3, HorizontalWheel: 4 };

const MAX_MONITORS = 64;
const MAX_ITEMS = 10000;
const MAX_CURSOR = 256;
const MAX_TEXT_BYTES = 33554432;
const MAX_LABEL = 128;
const MAX_NOTICE = 500;
const MAX_CHAT = 20000;
const STORED_LIMIT = 16384;
const STORED_BLOCK = 65535;
const TICKS_AT_EPOCH = 621355968000000000n;
const TICKS_PER_MS = 10000n;

const inflater = new Inflater();

function unpack(packed, size) {
  if (size === 0) return new Uint8Array(0);
  const out = new Uint8Array(size + SLACK);
  inflater.inflate(packed, 0, packed.length, out, size);
  return out.subarray(0, size);
}

function readMonitors(r) {
  const monitors = [];
  for (let i = r.count(MAX_MONITORS); i > 0; i--) {
    monitors.push({ index: r.i32(), name: r.text(MAX_LABEL), x: r.i32(), y: r.i32(), width: r.i32(), height: r.i32(), primary: r.bool() });
  }
  return monitors;
}

export const read = {
  sessionInfo: r => ({
    protocolVersion: r.i32(),
    hostId: r.text(MAX_LABEL),
    hostName: r.text(MAX_LABEL),
    userName: r.text(MAX_LABEL),
    osName: r.text(MAX_LABEL),
    appVersion: r.text(MAX_LABEL),
    monitors: readMonitors(r),
    activeMonitor: r.i32(),
    capabilities: r.u32(),
    permissions: r.u32()
  }),

  monitorsChanged: r => ({ monitors: readMonitors(r), activeMonitor: r.i32() }),

  notice: r => ({ level: r.u8(), text: r.text(MAX_NOTICE) }),

  cursorPosition: r => ({ x: r.i32(), y: r.i32(), visible: r.bool(), shapeId: r.i32() }),

  cursorShape(r) {
    const id = r.i32();
    const hotX = r.i16();
    const hotY = r.i16();
    const width = r.u16();
    const height = r.u16();
    const size = r.i32();
    if (width < 1 || height < 1 || width > MAX_CURSOR || height > MAX_CURSOR || size !== width * height * 4) throw new FormatError('cursor size');
    const pixels = unpack(r.block(), size);
    let visible = false;
    for (let i = 3; i < size && !visible; i += 4) visible = pixels[i] !== 0;
    const rgba = new Uint8ClampedArray(size);
    for (let i = 0; i < size; i += 4) {
      rgba[i] = pixels[i + 2];
      rgba[i + 1] = pixels[i + 1];
      rgba[i + 2] = pixels[i];
      rgba[i + 3] = visible ? pixels[i + 3] : (pixels[i] | pixels[i + 1] | pixels[i + 2]) !== 0 ? 255 : 0;
    }
    return { id, width, height, hotX: Math.max(0, Math.min(width - 1, hotX)), hotY: Math.max(0, Math.min(height - 1, hotY)), rgba };
  },

  clipboard(r) {
    const format = r.u8();
    if (format === 1) {
      const size = r.i32();
      if (size < 0 || size > MAX_TEXT_BYTES) throw new FormatError('clipboard size');
      return { kind: 'text', text: fromUtf8(unpack(r.block(), size)) };
    }
    if (format !== 2) throw new FormatError('clipboard format');
    const file = r.block();
    return { kind: 'image', blob: new Blob([file], { type: file[0] === 0xff ? 'image/jpeg' : 'image/png' }) };
  },

  chat: r => ({ sender: r.text(MAX_LABEL), text: r.text(MAX_CHAT), time: new Date(Number((r.i64() - TICKS_AT_EPOCH) / TICKS_PER_MS)) }),

  actionResult: r => ({ requestId: r.i32(), ok: r.bool(), message: r.text(MAX_NOTICE) }),

  systemInfo(r) {
    const requestId = r.i32();
    const items = [];
    for (let i = r.count(MAX_ITEMS); i > 0; i--) items.push({ key: r.text(MAX_LABEL), value: r.text(MAX_NOTICE) });
    return { requestId, items };
  }
};

export const write = {
  sessionRequest: (w, mode, name, version) => w.u8(mode).string(name).string('').string(version),

  sessionOptions: (w, o) => w.i32(o.monitor).u8(o.quality).u8(o.fps).u8(o.scale).bool(o.viewOnly).bool(o.clipboardSync).bool(o.grayscale),

  frameAck: (w, id, ms) => w.i32(id).u16(Math.max(0, Math.min(65535, Math.round(ms)))),

  mouse: (w, kind, button, x, y, delta) => w.u8(kind).u8(button).i32(x).i32(y).u16(delta),

  key: (w, vk, up) => w.u16(vk).u16(0).u8(up ? 1 : 0),

  combo(w, keys) {
    w.i32(keys.length);
    for (const vk of keys) w.u16(vk);
  },

  touch(w, contacts) {
    w.i32(contacts.length);
    for (const c of contacts) w.i32(c.id | 0).i32(c.x).i32(c.y).u8(c.flags);
  },

  chat: (w, sender, text, unixMs) => w.string(sender).string(text).i64(TICKS_AT_EPOCH + BigInt(unixMs) * TICKS_PER_MS),

  clipboardText: (w, { size, packed }) => w.u8(1).i32(size).block(packed)
};

export function storeBlocks(data) {
  const blocks = Math.max(1, Math.ceil(data.length / STORED_BLOCK));
  const out = new Uint8Array(data.length + blocks * 5);
  for (let i = 0, from = 0, to = 0; i < blocks; i++) {
    const piece = data.subarray(from, from + STORED_BLOCK);
    const length = piece.length;
    out[to] = i === blocks - 1 ? 1 : 0;
    out[to + 1] = length;
    out[to + 2] = length >> 8;
    out[to + 3] = ~length;
    out[to + 4] = ~length >> 8;
    out.set(piece, to + 5);
    from += length;
    to += length + 5;
  }
  return out;
}

async function compress(data) {
  const stream = new CompressionStream('deflate-raw');
  const writer = stream.writable.getWriter();
  const writing = writer.write(data).then(() => writer.close());
  writing.catch(() => {});
  const packed = new Uint8Array(await new Response(stream.readable).arrayBuffer());
  await writing;
  return packed;
}

export function packText(text) {
  const data = toUtf8(text);
  const stored = () => ({ size: data.length, packed: storeBlocks(data) });
  if (data.length <= STORED_LIMIT || typeof CompressionStream !== 'function') return stored();
  return compress(data).then(packed => ({ size: data.length, packed }), stored);
}
