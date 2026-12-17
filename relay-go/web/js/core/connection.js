import { HEAD, Outbox, PacketCipher, PacketStream, TAG, TamperedError } from './channel.js';
import { Engine } from './engine.js';
import { RemoteError, hostError, relayError } from './errors.js';
import { release } from './frames.js';
import { decodeHere, drawsSample } from './images.js';
import { Type } from './messages.js';
import { Link, LinkError } from './relay.js';
import { FormatError } from './wire.js';

const RELAY_MS = 25000;
const FIRST_OPEN_MS = 8000;
const LOGIN_MS = 15000;
const WORKER_START_MS = 6000;
const PREPARE_AFTER_MS = 400;
const SYNC_OPEN_LIMIT = 4096;

function startInline(hooks, deliver) {
  const engine = new Engine(hooks.decodeJpeg || decodeHere, deliver);
  return { post: message => engine.handle(message), stop: () => engine.handle({ type: 'stop' }) };
}

class Helper {
  constructor() {
    this.state = 'starting';
    this.run = 0;
    this.release();
    try {
      this.worker = new Worker(new URL('./worker.js', import.meta.url), { type: 'module' });
    } catch {
      this.worker = null;
      this.state = 'broken';
      return;
    }
    this.worker.onmessage = ({ data }) => {
      if (data.type === 'ready') this.begin(data.image);
      else if (data.run === this.run) this.onMessage(data);
      else if (data.images) release(data.images);
    };
    this.worker.onerror = event => {
      if (event.preventDefault) event.preventDefault();
      this.state = 'broken';
      this.onBroken(event.message);
    };
  }

  release() {
    this.onReady = () => {};
    this.onBroken = () => {};
    this.onMessage = () => {};
  }

  begin(image) {
    this.state = 'ready';
    if (image) {
      if (!drawsSample(image)) this.worker.postMessage({ type: 'bitmaps', enabled: false });
      image.close();
    }
    this.onReady();
  }

  renew() {
    this.release();
    this.run++;
    this.worker.postMessage({ type: 'reset', run: this.run });
  }

  end() {
    this.release();
    this.state = 'broken';
    if (this.worker) this.worker.terminate();
  }
}

const hasWorkers = typeof Worker === 'function' && typeof document === 'object';
let spare = null;

const spareUsable = () => spare !== null && spare.state !== 'broken';

function prepareHelper() {
  if (!spareUsable()) spare = new Helper();
}

function takeHelper() {
  prepareHelper();
  const helper = spare;
  spare = null;
  return helper;
}

function returnHelper(helper) {
  if (helper.state === 'broken' || spareUsable()) {
    helper.end();
    return;
  }
  helper.renew();
  spare = helper;
}

if (hasWorkers) {
  const prepareSoon = () => setTimeout(() => prepareHelper(), PREPARE_AFTER_MS);
  if (document.readyState === 'complete') prepareSoon();
  else addEventListener('load', prepareSoon, { once: true });
}

function startEngine(hooks, deliver) {
  if (hooks.decodeJpeg || hooks.worker === false || !hasWorkers) return startInline(hooks, deliver);
  const helper = takeHelper();
  if (helper.state === 'broken') return startInline(hooks, deliver);
  const waiting = [];
  let ready = helper.state === 'ready';
  let inline = null;
  let stopped = false;
  const fallBack = () => {
    helper.end();
    inline = startInline(hooks, deliver);
    for (const [message] of waiting.splice(0)) inline.post(message);
  };
  const timer = ready ? 0 : setTimeout(fallBack, WORKER_START_MS);
  helper.onMessage = deliver;
  helper.onReady = () => {
    clearTimeout(timer);
    ready = true;
    for (const [message, transfer] of waiting.splice(0)) helper.worker.postMessage(message, transfer);
  };
  helper.onBroken = reason => {
    clearTimeout(timer);
    if (ready) deliver({ type: 'lost', tampered: false, reason });
    else fallBack();
  };
  return {
    post(message, transfer = []) {
      if (stopped) return;
      if (inline) inline.post(message);
      else if (ready) helper.worker.postMessage(message, transfer);
      else waiting.push([message, transfer]);
    },
    stop() {
      stopped = true;
      clearTimeout(timer);
      if (inline) inline.stop();
      else returnHelper(helper);
    }
  };
}

function within(promise, deadline) {
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new LinkError('timeout')), Math.max(0, deadline - performance.now()));
    promise.then(resolve, reject).finally(() => clearTimeout(timer));
  });
}

function loginError(error) {
  if (error instanceof RemoteError) return error;
  if (error instanceof LinkError) return new RemoteError(error.kind === 'timeout' ? 'timeout' : 'network');
  if (error instanceof FormatError) return new RemoteError('tampered');
  return error;
}

export class Connection {
  constructor(hooks, events) {
    this.hooks = hooks;
    this.events = events;
    this.engine = startEngine(hooks, message => this.fromEngine(message));
    this.replies = new Map();
    this.link = null;
    this.outbox = null;
    this.cipher = null;
    this.early = false;
    this.committed = false;
    this.closed = false;
    this.counter = 0;
    this.bytes = 0;
    this.heardAt = 0;
    this.stream = null;
    this.waiting = [];
    this.endCode = null;
  }

  ask(message, reply) {
    return new Promise((resolve, reject) => {
      this.replies.set(reply, answer => answer.error === undefined ? resolve(answer) : reject(answer.error === 'format' ? new FormatError(reply) : new Error(answer.error)));
      this.engine.post(message);
    });
  }

  async connect({ url, id, password, seed, stage, proven }) {
    const hello = this.ask({ type: 'login', password, seed }, 'hello');
    hello.catch(() => {});
    stage('relay');
    const deadline = performance.now() + RELAY_MS;
    if (!await this.openLink(url, performance.now() + FIRST_OPEN_MS) && !await this.openLink(url, deadline)) throw new RemoteError('relay');
    if (this.closed) throw new RemoteError('cancelled');
    this.committed = true;
    this.link.sendLine('CONN ' + id);
    let answer;
    try {
      answer = await this.link.readLine(deadline);
    } catch (error) {
      throw new RemoteError(error.kind === 'timeout' ? 'no-answer' : 'relay');
    }
    if (answer !== 'OK') throw relayError(answer);
    stage('auth');
    try {
      await this.login(hello, performance.now() + LOGIN_MS, proven);
    } catch (error) {
      throw loginError(error);
    }
  }

  async openLink(url, deadline) {
    if (this.closed) throw new RemoteError('cancelled');
    try {
      this.link = new Link(url, this.hooks.WebSocket);
      await this.link.opened(deadline);
      return true;
    } catch (error) {
      if (error.kind !== 'timeout' || this.closed) throw new RemoteError(this.closed ? 'cancelled' : 'relay');
      this.link.close();
      return false;
    }
  }

  async login(hello, deadline, proven) {
    const { link } = this;
    const { frame } = await within(hello, deadline);
    link.socket.send(frame);
    const payload = await link.readFrame(deadline);
    const answer = await within(this.ask({ type: 'answer', payload }, 'answer'), deadline);
    if (answer.status !== 0) throw hostError(answer.status);
    link.socket.send(answer.confirm);
    if (answer.index < 0) throw new RemoteError('wrong-password');
    this.outbox = new Outbox(answer.keys, link.socket);
    proven();
    const result = await link.readFrame(deadline);
    if (result.length !== 1 || result[0] !== 1) throw new RemoteError('wrong-password');
    this.cipher = new PacketCipher(answer.keys.receiveKey, answer.keys.receiveMac);
  }

  start() {
    const stream = new PacketStream((packet, length, shared) => this.accept(packet, length, shared));
    this.stream = stream;
    this.heardAt = performance.now();
    this.link.stream(chunk => {
      this.heardAt = performance.now();
      this.bytes += chunk.length;
      try {
        stream.feed(chunk);
      } catch (error) {
        this.fail(error);
      }
    }, error => {
      this.endCode = error.clean ? 'remote' : 'network';
      this.finish();
    });
  }

  finish() {
    if (!this.closed && this.endCode !== null && this.waiting.length === 0) this.events.ended(this.endCode);
  }

  fail(error) {
    if (this.closed) return;
    if (error instanceof TamperedError) this.events.ended('tampered');
    else console.error(error);
  }

  accept(packet, length, shared) {
    if (this.closed) return;
    const counter = this.counter++;
    const type = this.cipher.typeOf(counter, packet[HEAD]);
    if (type === Type.Frame || length > SYNC_OPEN_LIMIT) {
      const { buffer } = shared ? packet.slice(0, HEAD + length + TAG) : packet;
      if (type !== Type.Frame) this.waiting.push(null);
      this.engine.post({ type: 'packet', buffer, length, counter, early: this.early }, [buffer]);
      return;
    }
    if (this.waiting.length > 0) this.waiting.push([packet.slice(0, HEAD + length + TAG), length, counter]);
    else this.open(packet, length, counter);
  }

  open(packet, length, counter) {
    const plain = this.cipher.open(packet, length, counter);
    this.events.message(plain[0], plain.subarray(1));
  }

  fromEngine(message) {
    if (this.closed) return;
    const reply = this.replies.get(message.type);
    if (reply) {
      this.replies.delete(message.type);
      reply(message);
      return;
    }
    if (message.buffer && this.stream) this.stream.pool.give(message.buffer);
    if (message.type === 'message') this.resume(message);
    else if (message.type === 'lost') this.events.ended(message.tampered ? 'tampered' : 'decode');
    else this.events.picture(message);
  }

  resume({ kind, body }) {
    const { waiting } = this;
    waiting.shift();
    this.events.message(kind, body);
    try {
      while (!this.closed && waiting.length > 0 && waiting[0] !== null) this.open(...waiting.shift());
      this.finish();
    } catch (error) {
      this.fail(error);
    }
  }

  recycle(pixels) {
    if (pixels) this.engine.post({ type: 'recycle', buffer: pixels }, [pixels]);
  }

  close() {
    if (this.closed) return;
    this.closed = true;
    this.stream = null;
    this.waiting = [];
    this.engine.stop();
    if (this.link) this.link.close();
  }
}
