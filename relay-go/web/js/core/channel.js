import { AesCtr } from './aes.js';
import { HmacSha256 } from './sha256.js';
import { Writer } from './wire.js';

export const HEAD = 12;
export const TAG = 16;
const WIRE_START = 8;
const MAX_LENGTH = 67108865;
const SMALL_PACKET = 4096;
const MEGABYTE = 1048576;
const SYNC_SEAL_LIMIT = 16384;
const MAX_SEND = 65536;
const STALLED_BYTES = 4096;
const MAX_POOLED = 4;
const MIN_POOLED_BYTES = 16384;
const MAX_POOLED_BYTES = 16777216;
const WRITER_BYTES = 1024;
const MAX_WRITER_BYTES = 262144;

export class TamperedError extends Error {}

function stamp(packet, counter, length) {
  const high = Math.floor(counter / 0x100000000);
  const low = counter >>> 0;
  packet[0] = high >>> 24;
  packet[1] = high >>> 16;
  packet[2] = high >>> 8;
  packet[3] = high;
  packet[4] = low >>> 24;
  packet[5] = low >>> 16;
  packet[6] = low >>> 8;
  packet[7] = low;
  packet[8] = length >>> 24;
  packet[9] = length >>> 16;
  packet[10] = length >>> 8;
  packet[11] = length;
}

function finishWire(packet, length, digest) {
  for (let i = 0; i < TAG; i++) packet[HEAD + length + i] = digest[i];
  packet[8] = length;
  packet[9] = length >>> 8;
  packet[10] = length >>> 16;
  packet[11] = length >>> 24;
  return packet.subarray(WIRE_START, HEAD + length + TAG);
}

function checkTag(packet, length, digest) {
  let difference = 0;
  for (let i = 0; i < TAG; i++) difference |= packet[HEAD + length + i] ^ digest[i];
  if (difference !== 0) throw new TamperedError('tag');
}

export class PacketCipher {
  constructor(key, mac) {
    this.aes = new AesCtr(key);
    this.hmac = new HmacSha256(mac);
  }

  typeOf(counter, firstByte) {
    return firstByte ^ this.aes.firstByte(Math.floor(counter / 0x100000000), counter >>> 0);
  }

  seal(packet, length, counter) {
    stamp(packet, counter, length);
    this.aes.apply(Math.floor(counter / 0x100000000), counter >>> 0, packet, HEAD, HEAD + length);
    return finishWire(packet, length, this.hmac.sign(packet, 0, HEAD + length));
  }

  open(packet, length, counter) {
    stamp(packet, counter, length);
    checkTag(packet, length, this.hmac.sign(packet, 0, HEAD + length));
    this.aes.apply(Math.floor(counter / 0x100000000), counter >>> 0, packet, HEAD, HEAD + length);
    return packet.subarray(HEAD, HEAD + length);
  }
}

export class BulkCipher {
  constructor(key, mac) {
    const { subtle } = crypto;
    this.keys = Promise.all([
      subtle.importKey('raw', key, 'AES-CTR', false, ['encrypt', 'decrypt']),
      subtle.importKey('raw', mac, { name: 'HMAC', hash: 'SHA-256' }, false, ['sign'])
    ]);
    this.keys.catch(() => {});
  }

  algorithm(packet) {
    const counter = new Uint8Array(16);
    counter.set(packet.subarray(0, 8));
    return { name: 'AES-CTR', counter, length: 64 };
  }

  async sign(mac, packet, length) {
    return new Uint8Array(await crypto.subtle.sign('HMAC', mac, packet.subarray(0, HEAD + length)));
  }

  async seal(packet, length, counter) {
    const [aes, mac] = await this.keys;
    stamp(packet, counter, length);
    const content = packet.subarray(HEAD, HEAD + length);
    content.set(new Uint8Array(await crypto.subtle.encrypt(this.algorithm(packet), aes, content)));
    return finishWire(packet, length, await this.sign(mac, packet, length));
  }

  async open(packet, length, counter) {
    const [aes, mac] = await this.keys;
    stamp(packet, counter, length);
    checkTag(packet, length, await this.sign(mac, packet, length));
    return new Uint8Array(await crypto.subtle.decrypt(this.algorithm(packet), aes, packet.subarray(HEAD, HEAD + length)));
  }
}

function roundUp(size) {
  if (size > MEGABYTE) return Math.ceil(size / MEGABYTE) * MEGABYTE;
  let capacity = MIN_POOLED_BYTES;
  while (capacity < size) capacity *= 2;
  return capacity;
}

export class BufferPool {
  constructor() {
    this.free = [];
    this.bytes = 0;
  }

  take(size) {
    const { free } = this;
    let best = -1;
    for (let i = 0; i < free.length; i++) {
      if (free[i].byteLength >= size && (best < 0 || free[i].byteLength < free[best].byteLength)) best = i;
    }
    if (best < 0) return new ArrayBuffer(roundUp(size));
    const [buffer] = free.splice(best, 1);
    this.bytes -= buffer.byteLength;
    return buffer;
  }

  give(buffer) {
    if (!buffer || buffer.byteLength < MIN_POOLED_BYTES || buffer.byteLength > MAX_POOLED_BYTES) return;
    this.free.push(buffer);
    this.bytes += buffer.byteLength;
    while (this.free.length > MAX_POOLED || this.bytes > 2 * MAX_POOLED_BYTES) this.bytes -= this.free.shift().byteLength;
  }
}

export class PacketStream {
  constructor(deliver) {
    this.deliver = deliver;
    this.pool = new BufferPool();
    this.head = new Uint8Array(4);
    this.small = new Uint8Array(HEAD + SMALL_PACKET + TAG);
    this.reset();
  }

  reset() {
    this.packet = null;
    this.filled = 0;
    this.size = 0;
    this.length = 0;
  }

  begin() {
    const { head } = this;
    const length = (head[0] | (head[1] << 8) | (head[2] << 16) | (head[3] << 24)) >>> 0;
    if (length < 1 || length > MAX_LENGTH) throw new TamperedError('length');
    this.length = length;
    this.size = HEAD + length + TAG;
    this.filled = HEAD;
    this.packet = length <= SMALL_PACKET ? this.small : new Uint8Array(this.pool.take(Math.min(this.size, MEGABYTE)));
  }

  grow(needed) {
    const packet = new Uint8Array(Math.min(this.size, Math.max(needed, this.packet.length * 2)));
    packet.set(this.packet.subarray(0, this.filled));
    this.packet = packet;
  }

  feed(chunk) {
    for (let at = 0; at < chunk.length;) {
      if (this.packet === null) {
        this.head[this.filled++] = chunk[at++];
        if (this.filled === 4) this.begin();
        continue;
      }
      const count = Math.min(chunk.length - at, this.size - this.filled);
      if (this.filled + count > this.packet.length) this.grow(this.filled + count);
      this.packet.set(count === chunk.length ? chunk : chunk.subarray(at, at + count), this.filled);
      this.filled += count;
      at += count;
      if (this.filled < this.size) continue;
      const { packet, length } = this;
      this.reset();
      this.deliver(packet, length, packet === this.small);
    }
  }
}

export class Outbox {
  constructor(keys, socket) {
    this.cipher = new PacketCipher(keys.sendKey, keys.sendMac);
    this.bulk = null;
    this.keys = keys;
    this.socket = socket;
    this.counter = 0;
    this.queue = null;
    this.writer = new Writer(WRITER_BYTES, HEAD);
  }

  get stalled() {
    return this.queue !== null || this.socket.bufferedAmount > STALLED_BYTES;
  }

  begin(type) {
    const { writer } = this;
    if (writer.bytes.length > MAX_WRITER_BYTES) writer.adopt(new Uint8Array(WRITER_BYTES));
    writer.length = HEAD;
    return writer.u8(type);
  }

  commit() {
    const { writer } = this;
    const length = writer.length - HEAD;
    if (this.queue !== null || length > SYNC_SEAL_LIMIT) {
      this.later(writer.take());
      return;
    }
    writer.room(TAG);
    this.transmit(this.cipher.seal(writer.bytes, length, this.counter++));
  }

  later(message) {
    if (this.queue !== null) {
      this.queue.push(message);
      return;
    }
    this.queue = [message];
    this.drain();
  }

  async drain() {
    while (this.queue.length > 0) {
      const message = await Promise.resolve(this.queue.shift()).catch(() => null);
      if (message === null) continue;
      const packet = new Uint8Array(HEAD + message.length + TAG);
      packet.set(message, HEAD);
      if (message.length <= SYNC_SEAL_LIMIT) {
        this.transmit(this.cipher.seal(packet, message.length, this.counter++));
        continue;
      }
      if (!this.bulk) this.bulk = new BulkCipher(this.keys.sendKey, this.keys.sendMac);
      this.transmit(await this.bulk.seal(packet, message.length, this.counter++));
    }
    this.queue = null;
  }

  transmit(wire) {
    if (wire.length <= MAX_SEND) {
      this.socket.send(wire);
      return;
    }
    for (let at = 0; at < wire.length; at += MAX_SEND) this.socket.send(wire.subarray(at, at + MAX_SEND));
  }
}
