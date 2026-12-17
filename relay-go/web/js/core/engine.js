import { BulkCipher, PacketCipher, TamperedError } from './channel.js';
import { FrameDecoder, release } from './frames.js';
import { FormatError } from './wire.js';
import { Login } from './spake2.js';
import { Type } from './messages.js';

const SYNC_OPEN_LIMIT = 1024;

const textOf = error => String(error && error.message || error);

export class Engine {
  constructor(decodeJpeg, reply) {
    this.reply = reply;
    this.decoder = new FrameDecoder(decodeJpeg);
    this.login = null;
    this.cipher = null;
    this.bulk = null;
    this.needKey = false;
    this.stopped = false;
    this.tail = Promise.resolve();
  }

  handle(message) {
    if (this.stopped) return;
    switch (message.type) {
      case 'login':
        this.guard('hello', () => {
          this.login = new Login(message.password, message.seed);
          return { frame: this.login.hello() };
        });
        break;
      case 'answer':
        this.guard('answer', () => this.answer(message.payload));
        break;
      case 'packet':
        this.accept(message);
        break;
      case 'recycle':
        this.decoder.pool.give(message.buffer);
        break;
      case 'stop':
        this.stopped = true;
        break;
    }
  }

  guard(type, action) {
    try {
      this.reply({ type, ...action() });
    } catch (error) {
      this.reply({ type, error: error instanceof FormatError ? 'format' : textOf(error) });
    }
  }

  answer(payload) {
    const answer = this.login.answer(payload);
    this.login = null;
    if (answer.keys) {
      this.cipher = new PacketCipher(answer.keys.receiveKey, answer.keys.receiveMac);
      this.bulk = new BulkCipher(answer.keys.receiveKey, answer.keys.receiveMac);
    }
    return answer;
  }

  accept(job) {
    const opened = this.open(job);
    opened.catch(() => {});
    this.tail = this.tail.then(() => this.process(job, opened)).catch(error => this.lose(error));
  }

  async open({ buffer, length, counter }) {
    const packet = new Uint8Array(buffer);
    return length <= SYNC_OPEN_LIMIT ? this.cipher.open(packet, length, counter) : this.bulk.open(packet, length, counter);
  }

  async process({ buffer, early }, opened) {
    if (this.stopped) return;
    let plain;
    try {
      plain = await opened;
    } catch (error) {
      this.lose(error);
      return;
    }
    const body = plain.subarray(1);
    if (plain[0] !== Type.Frame) {
      const copy = body.slice();
      this.reply({ type: 'message', kind: plain[0], body: copy }, [copy.buffer]);
      return;
    }
    await this.decode(body, buffer, early);
  }

  lose(error) {
    if (this.stopped) return;
    this.stopped = true;
    this.reply({ type: 'lost', tampered: error instanceof TamperedError, reason: textOf(error) });
  }

  async decode(body, buffer, early) {
    const started = performance.now();
    const id = body.length >= 4 ? body[0] | (body[1] << 8) | (body[2] << 16) | (body[3] << 24) : 0;
    if (this.needKey && (body[8] & 1) === 0) {
      this.reply({ type: 'skipped', id, buffer }, [buffer]);
      return;
    }
    if (early) this.reply({ type: 'started', id });
    let frame;
    try {
      frame = await this.decoder.decode(body);
    } catch (error) {
      if (this.stopped) return;
      this.needKey = true;
      this.reply({ type: 'broken', id, buffer, reason: textOf(error) }, [buffer]);
      return;
    }
    if (this.stopped) {
      release(frame.images);
      return;
    }
    this.needKey = false;
    const transfer = [buffer, frame.ops.buffer];
    if (frame.pixels) transfer.push(frame.pixels);
    for (const image of frame.images) transfer.push(image.encoded ? image.encoded.buffer : image);
    this.reply({ type: 'frame', ...frame, buffer, ms: performance.now() - started }, transfer);
  }
}
