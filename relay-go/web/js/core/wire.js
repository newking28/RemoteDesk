const encoder = new TextEncoder();
const decoder = new TextDecoder('utf-8', { ignoreBOM: true });

export class FormatError extends Error {}

export const toUtf8 = text => encoder.encode(text);
export const fromUtf8 = bytes => decoder.decode(bytes);

export class Writer {
  constructor(capacity = 256, start = 0) {
    this.start = start;
    this.length = start;
    this.adopt(new Uint8Array(capacity));
  }

  adopt(bytes) {
    this.bytes = bytes;
    this.view = new DataView(bytes.buffer);
  }

  room(count) {
    const at = this.length;
    const end = at + count;
    if (end > this.bytes.length) {
      const bytes = new Uint8Array(Math.max(end, this.bytes.length * 2));
      bytes.set(this.bytes.subarray(0, at));
      this.adopt(bytes);
    }
    this.length = end;
    return at;
  }

  u8(value) {
    const at = this.room(1);
    this.bytes[at] = value;
    return this;
  }

  bool(value) {
    return this.u8(value ? 1 : 0);
  }

  u16(value) {
    const at = this.room(2);
    this.view.setUint16(at, value, true);
    return this;
  }

  i32(value) {
    const at = this.room(4);
    this.view.setInt32(at, value, true);
    return this;
  }

  i64(value) {
    const at = this.room(8);
    this.view.setBigInt64(at, BigInt(value), true);
    return this;
  }

  raw(bytes) {
    const at = this.room(bytes.length);
    this.bytes.set(bytes, at);
    return this;
  }

  block(bytes) {
    return this.i32(bytes.length).raw(bytes);
  }

  string(text) {
    const at = this.room(4 + text.length * 3);
    const { written } = encoder.encodeInto(text, this.bytes.subarray(at + 4));
    this.view.setInt32(at, written, true);
    this.length = at + 4 + written;
    return this;
  }

  take() {
    return this.bytes.slice(this.start, this.length);
  }
}

export class Reader {
  constructor(bytes) {
    this.bytes = bytes;
    this.view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
    this.at = 0;
  }

  get left() {
    return this.bytes.length - this.at;
  }

  need(count) {
    const at = this.at;
    if (count < 0 || count > this.bytes.length - at) throw new FormatError('truncated');
    this.at = at + count;
    return at;
  }

  u8() {
    return this.bytes[this.need(1)];
  }

  bool() {
    return this.u8() !== 0;
  }

  u16() {
    return this.view.getUint16(this.need(2), true);
  }

  i16() {
    return this.view.getInt16(this.need(2), true);
  }

  i32() {
    return this.view.getInt32(this.need(4), true);
  }

  u32() {
    return this.view.getUint32(this.need(4), true);
  }

  i64() {
    return this.view.getBigInt64(this.need(8), true);
  }

  raw(count) {
    const at = this.need(count);
    return this.bytes.subarray(at, at + count);
  }

  block() {
    const count = this.i32();
    return count === -1 ? this.raw(0) : this.raw(count);
  }

  string() {
    return fromUtf8(this.block());
  }

  text(limit) {
    const text = fromUtf8(this.block().subarray(0, limit * 4)).slice(0, limit);
    const last = text.charCodeAt(text.length - 1);
    return last >= 0xd800 && last < 0xdc00 ? text.slice(0, -1) : text;
  }

  count(limit) {
    const count = this.i32();
    if (count < 0 || count > limit) throw new FormatError('count');
    return count;
  }
}
