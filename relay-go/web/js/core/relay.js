import { FormatError } from './wire.js';

const MAX_LINE = 512;
const MAX_HANDSHAKE_FRAME = 65536;
const IDS_PER_LINE = 50;

export class LinkError extends Error {
  constructor(kind, clean = false) {
    super(kind);
    this.kind = kind;
    this.clean = clean;
  }
}

export function normalizeId(text) {
  const id = String(text ?? '').replace(/[  -]/g, '');
  return /^[0-9]{9}$/.test(id) ? id : null;
}

export function formatId(text) {
  const id = normalizeId(text);
  return id === null ? String(text ?? '') : id.slice(0, 3) + ' ' + id.slice(3, 6) + ' ' + id.slice(6);
}

export function defaultUrl() {
  const { protocol, host } = globalThis.location;
  return (protocol === 'http:' ? 'ws://' : 'wss://') + host + '/ws';
}

export class Link {
  constructor(url, Socket = globalThis.WebSocket) {
    this.chunks = [];
    this.size = 0;
    this.connected = false;
    this.ended = null;
    this.wake = null;
    this.onData = null;
    this.onEnd = null;
    const socket = new Socket(url);
    socket.binaryType = 'arraybuffer';
    socket.onopen = () => {
      this.connected = true;
      this.signal();
    };
    socket.onmessage = event => {
      if (this.ended) return;
      if (!(event.data instanceof ArrayBuffer)) {
        this.end(new LinkError('text'));
        socket.close();
        return;
      }
      const chunk = new Uint8Array(event.data);
      if (this.onData) {
        this.onData(chunk);
        return;
      }
      this.chunks.push(chunk);
      this.size += chunk.length;
      this.signal();
    };
    socket.onerror = () => {};
    socket.onclose = event => this.end(new LinkError('closed', Boolean(event.wasClean) && event.code === 1000));
    this.socket = socket;
  }

  signal() {
    const { wake } = this;
    this.wake = null;
    if (wake) wake();
  }

  end(error) {
    if (this.ended) return;
    this.ended = error;
    this.signal();
    if (this.onEnd) this.onEnd(error);
  }

  async until(condition, deadline) {
    while (!condition()) {
      if (this.ended) throw this.ended;
      const left = deadline - performance.now();
      if (left <= 0) throw new LinkError('timeout');
      let timer = 0;
      await new Promise(resolve => {
        this.wake = resolve;
        timer = setTimeout(resolve, left);
      });
      clearTimeout(timer);
    }
  }

  opened(deadline) {
    return this.until(() => this.connected, deadline);
  }

  take(count) {
    const out = new Uint8Array(count);
    let filled = 0;
    while (filled < count) {
      const chunk = this.chunks[0];
      const part = Math.min(chunk.length, count - filled);
      out.set(chunk.subarray(0, part), filled);
      filled += part;
      if (part === chunk.length) this.chunks.shift();
      else this.chunks[0] = chunk.subarray(part);
    }
    this.size -= count;
    return out;
  }

  async read(count, deadline) {
    await this.until(() => this.size >= count, deadline);
    return this.take(count);
  }

  async readLine(deadline) {
    let text = '';
    for (;;) {
      const [byte] = await this.read(1, deadline);
      if (byte === 10) return text.endsWith('\r') ? text.slice(0, -1) : text;
      text += String.fromCharCode(byte);
      if (text.length > MAX_LINE + 1) throw new FormatError('line');
    }
  }

  async readFrame(deadline) {
    const head = await this.read(4, deadline);
    const length = new DataView(head.buffer).getUint32(0, true);
    if (length < 1 || length > MAX_HANDSHAKE_FRAME) throw new FormatError('handshake frame');
    return this.read(length, deadline);
  }

  sendLine(text) {
    this.socket.send(Uint8Array.from(text + '\n', c => c.charCodeAt(0)));
  }

  stream(onData, onEnd) {
    this.onData = onData;
    this.onEnd = onEnd;
    const { chunks } = this;
    this.chunks = [];
    this.size = 0;
    for (const chunk of chunks) onData(chunk);
    if (this.ended) onEnd(this.ended);
  }

  close() {
    this.onData = null;
    this.onEnd = null;
    this.ended = this.ended || new LinkError('closed', true);
    this.signal();
    try {
      this.socket.close(1000);
    } catch {
      this.socket.close();
    }
  }
}

async function queryLine(ids, url, deadline, Socket) {
  const link = new Link(url, Socket);
  try {
    await link.opened(deadline);
    link.sendLine('STAT ' + ids.join(','));
    const answer = /^STAT ([01](?:,[01])*)$/.exec(await link.readLine(deadline));
    const states = answer ? answer[1].split(',') : [];
    return states.length === ids.length ? states.map(s => s === '1') : [];
  } finally {
    link.close();
  }
}

export async function queryStatus(ids, { url, timeoutMs = 5000, WebSocket: Socket } = {}) {
  const online = new Map();
  try {
    const target = url || defaultUrl();
    const deadline = performance.now() + timeoutMs;
    const unique = [...new Set(Array.from(ids || [], normalizeId).filter(Boolean))];
    const parts = [];
    for (let at = 0; at < unique.length; at += IDS_PER_LINE) parts.push(unique.slice(at, at + IDS_PER_LINE));
    await Promise.allSettled(parts.map(async part => {
      const states = await queryLine(part, target, deadline, Socket);
      states.forEach((state, i) => online.set(part[i], state));
    }));
  } catch (error) {
    console.warn('queryStatus', error);
  }
  return online;
}
