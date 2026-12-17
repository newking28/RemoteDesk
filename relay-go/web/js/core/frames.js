import { BufferPool } from './channel.js';
import { Inflater, SLACK } from './inflate.js';
import { FormatError } from './wire.js';

export const OP_PIXELS = 0;
export const OP_FILL = 1;
export const OP_IMAGE = 2;
export const OP_SIZE = 6;

const TILE = 64;
const HEADER = 17;
const MAX_PIXELS = 83886080;
const MAX_OVERDRAW = 4;
const SOLID = 0;
const PALETTE = 1;
const JPEG = 2;
const RAW = 3;
const RECT_SIZE = 7;
const KEY_FRAME = 1;
const KNOWN_FLAGS = 3;
const OPAQUE = -16777216;

function checkJpeg(bytes, start, length, width, height) {
  const end = start + length;
  if (length < 4 || bytes[start] !== 0xff || bytes[start + 1] !== 0xd8) throw new FormatError('jpeg start');
  let at = start + 2;
  let sized = false;
  for (;;) {
    while (end - at >= 2 && bytes[at] === 0xff && bytes[at + 1] === 0xff) at++;
    if (end - at < 4 || bytes[at] !== 0xff) throw new FormatError('jpeg structure');
    const marker = bytes[at + 1];
    const segment = (bytes[at + 2] << 8) | bytes[at + 3];
    if (marker < 0x02 || (marker >= 0xd0 && marker <= 0xd9) || segment < 2 || segment > end - at - 2) throw new FormatError('jpeg segment');
    if (marker === 0xda) break;
    if (marker === 0xc0 || marker === 0xc1) {
      if (sized || segment < 8) throw new FormatError('jpeg frame');
      const components = bytes[at + 9];
      if (bytes[at + 4] !== 8 || (components !== 1 && components !== 3) || segment !== 8 + 3 * components) throw new FormatError('jpeg format');
      if (((bytes[at + 7] << 8) | bytes[at + 8]) !== width || ((bytes[at + 5] << 8) | bytes[at + 6]) !== height) throw new FormatError('jpeg size');
      sized = true;
    } else if (marker >= 0xc2 && marker <= 0xcf && marker !== 0xc4 && marker !== 0xcc) {
      throw new FormatError('jpeg kind');
    }
    at += 2 + segment;
  }
  if (!sized) throw new FormatError('jpeg frame');
}

function expandBytes(raw, from, colors, out, spot, width) {
  const whole = width & ~3;
  let valid = OPAQUE;
  let x = 0;
  for (; x < whole; x += 4) {
    const a = colors[raw[from + x]];
    const b = colors[raw[from + x + 1]];
    const c = colors[raw[from + x + 2]];
    const d = colors[raw[from + x + 3]];
    valid &= a & b & c & d;
    out[spot + x] = a;
    out[spot + x + 1] = b;
    out[spot + x + 2] = c;
    out[spot + x + 3] = d;
  }
  for (; x < width; x++) {
    const color = colors[raw[from + x]];
    valid &= color;
    out[spot + x] = color;
  }
  return valid;
}

function expandNibbles(raw, from, colors, out, spot, width) {
  const whole = width & ~1;
  let valid = OPAQUE;
  for (let x = 0; x < whole; x += 2) {
    const packed = raw[from++];
    const a = colors[packed >> 4];
    const b = colors[packed & 15];
    valid &= a & b;
    out[spot + x] = a;
    out[spot + x + 1] = b;
  }
  if (whole === width) return valid;
  const last = colors[raw[from] >> 4];
  out[spot + whole] = last;
  return valid & last;
}

function expandBits(raw, from, colors, out, spot, width, bits) {
  const mask = (1 << bits) - 1;
  let valid = OPAQUE;
  for (let x = 0; x < width;) {
    const packed = raw[from++];
    for (let shift = 8 - bits; shift >= 0 && x < width; shift -= bits) {
      const color = colors[(packed >> shift) & mask];
      valid &= color;
      out[spot + x++] = color;
    }
  }
  return valid;
}

export function release(images) {
  for (const image of images) if (image && image.close) image.close();
}

export class FrameDecoder {
  constructor(decodeJpeg) {
    this.decodeJpeg = decodeJpeg;
    this.inflater = new Inflater();
    this.pool = new BufferPool();
    this.raw = new Uint8Array(65536 + SLACK);
    this.rects = new Int32Array(128 * RECT_SIZE);
    this.slots = new Int32Array(512);
    this.colors = new Int32Array(256);
    this.ops = [];
  }

  async decode(body) {
    const view = new DataView(body.buffer, body.byteOffset, body.byteLength);
    if (body.length < HEADER) throw new FormatError('header');
    const id = view.getInt32(0, true);
    const width = view.getUint16(4, true);
    const height = view.getUint16(6, true);
    const flags = body[8];
    const rawLength = view.getInt32(9, true);
    const packedLength = view.getInt32(13, true);
    if (width < 1 || height < 1 || width * height > MAX_PIXELS) throw new FormatError('frame size');
    if ((flags & ~KNOWN_FLAGS) !== 0) throw new FormatError('flags');
    const columns = Math.ceil(width / TILE);
    const rows = Math.ceil(height / TILE);
    if (rawLength < 0 || rawLength > width * height * 3 + columns * rows * 1024 + 4096) throw new FormatError('raw length');
    if (packedLength < 0 || packedLength > body.length - HEADER - 2) throw new FormatError('packed length');
    if (rawLength > 0 && packedLength === 0) throw new FormatError('packed length');
    if (rawLength > packedLength * 1032 + 1024) throw new FormatError('raw ratio');
    const count = view.getUint16(HEADER + packedLength, true);
    const images = this.readRects(body, view, HEADER + packedLength + 2, count, width, height, rawLength);
    const ordered = !this.place(count, width, height, columns, rows);
    const decoding = images.length > 0 ? this.decodeImages(body, images) : null;
    let pixels;
    try {
      if (rawLength > 0) this.unpack(body, HEADER, packedLength, rawLength);
      pixels = this.plan(count, width, height, columns, rows, ordered);
    } catch (error) {
      if (decoding) decoding.then(release, () => {});
      throw error;
    }
    const result = { id, width, height, key: (flags & KEY_FRAME) !== 0, ops: new Int32Array(this.ops), pixels, images: [] };
    if (decoding) {
      try {
        result.images = await decoding;
      } catch (error) {
        this.pool.give(pixels);
        throw error;
      }
    }
    return result;
  }

  readRects(body, view, start, count, width, height, rawLength) {
    const end = body.length;
    const limit = width * height * MAX_OVERDRAW;
    const images = [];
    let at = start;
    let area = 0;
    if (count * 13 > end - at) throw new FormatError('rect count');
    if (this.rects.length < count * RECT_SIZE) this.rects = new Int32Array(count * 2 * RECT_SIZE);
    const { rects } = this;
    for (let i = 0, r = 0; i < count; i++, r += RECT_SIZE) {
      if (end - at < 13) throw new FormatError('rect');
      const x = view.getUint16(at, true);
      const y = view.getUint16(at + 2, true);
      const w = view.getUint16(at + 4, true);
      const h = view.getUint16(at + 6, true);
      const codec = body[at + 8];
      if (w < 1 || h < 1 || x + w > width || y + h > height) throw new FormatError('rect outside');
      area += w * h;
      if (area > limit) throw new FormatError('overdraw');
      const first = view.getInt32(at + 9, true);
      let second = 0;
      at += 13;
      if (codec === PALETTE || codec === RAW) {
        if (end - at < 4) throw new FormatError('slice');
        second = view.getInt32(at, true);
        at += 4;
        if (first < 0 || second < 0 || first > rawLength - second) throw new FormatError('slice');
      } else if (codec === JPEG) {
        if (first <= 0 || first > end - at) throw new FormatError('jpeg length');
        checkJpeg(body, at, first, w, h);
        second = images.length;
        images.push({ at, length: first, width: w, height: h });
        at += first;
      } else if (codec !== SOLID) {
        throw new FormatError('codec');
      }
      rects[r] = x;
      rects[r + 1] = y;
      rects[r + 2] = w;
      rects[r + 3] = h;
      rects[r + 4] = codec;
      rects[r + 5] = first;
      rects[r + 6] = second;
    }
    if (at !== end) throw new FormatError('left over');
    return images;
  }

  unpack(body, start, length, size) {
    if (this.raw.length < size + SLACK) this.raw = new Uint8Array(Math.max(size, Math.min(this.raw.length * 2, 16777216)) + SLACK);
    this.inflater.inflate(body, start, start + length, this.raw, size);
  }

  place(count, width, height, columns, rows) {
    const tiles = columns * rows;
    if (this.slots.length < tiles) this.slots = new Int32Array(tiles);
    const { rects, slots } = this;
    slots.fill(0, 0, tiles);
    for (let i = 0, r = 0; i < count; i++, r += RECT_SIZE) {
      const x = rects[r];
      const y = rects[r + 1];
      const right = x + rects[r + 2];
      const bottom = y + rects[r + 3];
      if (x % TILE !== 0 || y % TILE !== 0 || (right % TILE !== 0 && right !== width) || (bottom % TILE !== 0 && bottom !== height)) return false;
      const codec = rects[r + 4];
      const tiled = codec === PALETTE || codec === RAW;
      if (tiled && (right - x > TILE || bottom - y > TILE)) return false;
      const mark = tiled ? i + 1 : -1;
      const lastColumn = Math.ceil(right / TILE);
      const lastRow = Math.ceil(bottom / TILE);
      for (let row = y / TILE; row < lastRow; row++) {
        for (let slot = row * columns + x / TILE, stop = row * columns + lastColumn; slot < stop; slot++) {
          if (slots[slot] !== 0) return false;
          slots[slot] = mark;
        }
      }
    }
    return true;
  }

  plan(count, width, height, columns, rows, ordered) {
    const { rects, slots, ops } = this;
    ops.length = 0;
    let size = 0;
    const spots = new Int32Array(count * 2);
    for (let i = 0, r = 0; i < count; i++, r += RECT_SIZE) {
      const codec = rects[r + 4];
      if (codec !== PALETTE && codec !== RAW) {
        if (ordered) this.addOther(r);
        continue;
      }
      const x = rects[r];
      const y = rects[r + 1];
      if (ordered) {
        ops.push(OP_PIXELS, x, y, rects[r + 2], rects[r + 3], size * 4);
        spots[i * 2] = size;
        spots[i * 2 + 1] = rects[r + 2];
        size += rects[r + 2] * rects[r + 3];
        continue;
      }
      const column = x / TILE;
      const row = y / TILE;
      if (slots[row * columns + column] !== i + 1) continue;
      let lastColumn = column + 1;
      while (lastColumn < columns && slots[row * columns + lastColumn] > 0) lastColumn++;
      let lastRow = row + 1;
      while (lastRow < rows && this.filled(lastRow * columns, column, lastColumn)) lastRow++;
      const w = Math.min(width, lastColumn * TILE) - x;
      const h = Math.min(height, lastRow * TILE) - y;
      for (let b = row; b < lastRow; b++) {
        for (let a = column; a < lastColumn; a++) {
          const slot = b * columns + a;
          const tile = slots[slot] - 1;
          spots[tile * 2] = size + (b - row) * TILE * w + (a - column) * TILE;
          spots[tile * 2 + 1] = w;
          slots[slot] = -1;
        }
      }
      ops.push(OP_PIXELS, x, y, w, h, size * 4);
      size += w * h;
    }
    if (!ordered) {
      for (let i = 0, r = 0; i < count; i++, r += RECT_SIZE) if (rects[r + 4] === SOLID) this.addOther(r);
      for (let i = 0, r = 0; i < count; i++, r += RECT_SIZE) if (rects[r + 4] === JPEG) this.addOther(r);
    }
    if (size === 0) return null;
    const pixels = this.pool.take(size * 4);
    try {
      this.paintTiles(count, spots, new Int32Array(pixels, 0, size));
    } catch (error) {
      this.pool.give(pixels);
      throw error;
    }
    return pixels;
  }

  filled(start, from, to) {
    const { slots } = this;
    for (let slot = start + from; slot < start + to; slot++) if (slots[slot] <= 0) return false;
    return true;
  }

  addOther(r) {
    const { rects, ops } = this;
    const first = rects[r + 5];
    if (rects[r + 4] === JPEG) ops.push(OP_IMAGE, rects[r], rects[r + 1], rects[r + 2], rects[r + 3], rects[r + 6]);
    else ops.push(OP_FILL, rects[r], rects[r + 1], rects[r + 2], rects[r + 3], first & 0xffffff);
  }

  paintTiles(count, spots, out) {
    const { rects } = this;
    for (let i = 0, r = 0; i < count; i++, r += RECT_SIZE) {
      const codec = rects[r + 4];
      if (codec === PALETTE) this.paintPalette(rects[r + 5], rects[r + 6], rects[r + 2], rects[r + 3], out, spots[i * 2], spots[i * 2 + 1]);
      else if (codec === RAW) this.paintRaw(rects[r + 5], rects[r + 6], rects[r + 2], rects[r + 3], out, spots[i * 2], spots[i * 2 + 1]);
    }
  }

  paintPalette(start, length, w, h, out, spot, stride) {
    const { raw, colors } = this;
    if (length < 1) throw new FormatError('palette');
    const count = raw[start] + 1;
    const bits = count <= 2 ? 1 : count <= 4 ? 2 : count <= 16 ? 4 : 8;
    const rowBytes = (w * bits + 7) >> 3;
    let from = start + 1 + count * 3;
    if (from + rowBytes * h > start + length) throw new FormatError('palette cut');
    for (let i = 0, p = start + 1; i < count; i++, p += 3) colors[i] = OPAQUE | (raw[p] << 16) | (raw[p + 1] << 8) | raw[p + 2];
    colors.fill(0, count, 1 << bits);
    const expand = bits === 8 ? expandBytes : bits === 4 ? expandNibbles : expandBits;
    let valid = OPAQUE;
    for (let y = 0; y < h; y++, from += rowBytes, spot += stride) valid &= expand(raw, from, colors, out, spot, w, bits);
    if (valid !== OPAQUE) throw new FormatError('palette index');
  }

  paintRaw(start, length, w, h, out, spot, stride) {
    const { raw } = this;
    if (length !== w * h * 3) throw new FormatError('raw slice');
    for (let y = 0, from = start; y < h; y++) {
      for (let o = spot + y * stride, stop = o + w; o < stop; o++, from += 3) out[o] = OPAQUE | (raw[from] << 16) | (raw[from + 1] << 8) | raw[from + 2];
    }
  }

  async decodeImages(body, images) {
    const results = await Promise.allSettled(images.map(({ at, length, width, height }) => this.decodeJpeg(body.subarray(at, at + length), width, height)));
    const decoded = results.map(r => r.value);
    const failed = results.find(r => r.status === 'rejected');
    if (!failed) return decoded;
    release(decoded);
    throw failed.reason;
  }
}
