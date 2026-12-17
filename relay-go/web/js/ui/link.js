import { RemoteSession, queryStatus } from '../core/index.js';
import { Emitter } from './dom.js';

const FORWARDED = ['resize', 'frame', 'cursor', 'clipboard', 'chat', 'notice', 'permissions', 'monitors', 'options', 'modifiers', 'stats'];
const LOST = new Set(['network', 'inactive']);
const PATIENT = new Set(['network', 'inactive', 'relay', 'offline', 'no-answer', 'relay-busy', 'host-busy', 'timeout']);
const DELAYS = [0, 2, 5, 10, 20, 30];
const MAX_TRIES = 14;
const LOGIN_WINDOW = 5 * 60 * 1000;
const MAX_BROKEN_LOGINS = 3;
const CHECK_AFTER = 1500;
const CHECK_MS = 3000;
const SLEEP_MS = 12000;
const AWAKE_MS = 20000;
const STALE_TRY_MS = 4000;
const QUIET_MS = 4000;
const QUIET_TICKS = 2;
const PROBE_AFTER_MS = 6000;
const PROBE_MS = 2500;
const LOST_SIGNAL = 'Mất kết nối mạng';
const SILENT_END = 'Máy kia đã ngắt kết nối';
const GOODBYE = 'Người điều khiển đã đóng phiên';

export class Link extends Emitter {
  #canvas;
  #request = null;
  #session = null;
  #attempt = null;
  #run = 0;
  #wake = null;
  #hiddenAt = 0;
  #sleptFor = 0;
  #wokeAt = 0;
  #brokenLogins = [];
  #checking = false;
  #reason = '';
  #silentTicks = 0;
  #probing = false;
  #asked = false;
  #unreleased = null;
  quiet = false;

  constructor(canvas) {
    super();
    this.#canvas = canvas;
    this.phase = 'idle';
    document.addEventListener('visibilitychange', () => this.#visibility());
    window.addEventListener('pageshow', event => {
      if (event.persisted) this.#visibility();
    });
    window.addEventListener('pagehide', event => {
      if (!event.persisted) this.#stop();
    });
    window.addEventListener('online', () => {
      if (this.#wake) this.#wake();
      else this.#session?.checkAlive(CHECK_MS);
    });
  }

  get session() {
    return this.#session;
  }

  get request() {
    return this.#request;
  }

  get isOpen() {
    return this.#session?.state === 'open';
  }

  async connect(request, onProgress) {
    this.#stop();
    this.#brokenLogins = [];
    this.#unreleased = null;
    this.#request = { ...request };
    const run = ++this.#run;
    this.phase = 'connecting';
    try {
      const info = await this.#open(onProgress);
      if (run !== this.#run) throw Object.assign(new Error('Đã hủy kết nối.'), { code: 'cancelled' });
      this.#setPhase('open', { again: false });
      return info;
    } catch (error) {
      if (run === this.#run) this.phase = 'idle';
      throw error;
    }
  }

  cancel() {
    this.#run++;
    const attempt = this.#attempt;
    this.#attempt = null;
    attempt?.close(GOODBYE);
    this.phase = 'idle';
  }

  close() {
    this.#stop();
    this.#request = null;
    this.phase = 'idle';
  }

  retry() {
    if (this.quiet && this.#session) {
      this.#renew();
      return;
    }
    if (!this.#request || this.isOpen) return;
    if (this.#wake) this.#wake(true);
    else if (this.phase !== 'trying') this.#reconnect('', true);
  }

  #stop() {
    this.#run++;
    this.#wake = null;
    const attempt = this.#attempt;
    const session = this.#session;
    this.#attempt = null;
    this.#session = null;
    this.#heard();
    attempt?.close(GOODBYE);
    session?.close(GOODBYE);
  }

  #heard() {
    this.#silentTicks = 0;
    this.quiet = false;
  }

  #listen(silent) {
    if (silent < QUIET_MS || document.hidden) {
      const back = this.quiet;
      this.#heard();
      if (back) this.#setPhase('open', { again: false });
      return;
    }
    if (++this.#silentTicks < QUIET_TICKS) return;
    if (!this.quiet) {
      this.quiet = true;
      this.emit('phase', { phase: 'quiet' });
    }
    if (silent >= PROBE_AFTER_MS && !this.#asked) this.#probe();
  }

  async #probe() {
    if (this.#probing) return;
    this.#probing = true;
    const session = this.#session;
    const answers = await queryStatus([this.#request.id], { timeoutMs: PROBE_MS });
    this.#probing = false;
    if (!answers.size || this.#session !== session || session.stats.silentMs < QUIET_MS) return;
    this.#renew();
  }

  #renew() {
    const session = this.#session;
    this.#session = null;
    session.close(GOODBYE);
    this.#unreleased = session.unreleased;
    this.#reconnect(LOST_SIGNAL, false);
  }

  async #open(onProgress) {
    const request = this.#request;
    const session = new RemoteSession({
      id: request.id,
      password: request.password,
      mode: request.mode,
      viewerName: request.viewerName,
      canvas: this.#canvas,
      release: this.#unreleased,
      options: { ...request.options }
    });
    this.#attempt = session;
    let stage = '';
    let asked = false;
    session.on('progress', progress => {
      stage = progress.stage;
      asked ||= stage === 'waiting';
      if (this.#attempt === session) onProgress?.(progress);
    });
    const early = [];
    let adopted = false;
    let ended = null;
    const deliver = (event, payload) => {
      if (this.#session !== session) return;
      if (event === 'options') request.options = { ...payload.options };
      this.emit(event, payload);
      if (event === 'stats') this.#listen(payload.silentMs ?? 0);
    };
    for (const event of FORWARDED) {
      session.on(event, payload => {
        if (adopted) deliver(event, payload);
        else early.push([event, payload]);
      });
    }
    session.on('closed', closed => {
      ended = closed;
      if (adopted && this.#session === session) this.#lost(closed);
    });
    try {
      const info = await session.open();
      if (this.#attempt !== session) {
        session.close(GOODBYE);
        throw Object.assign(new Error('Đã hủy kết nối.'), { code: 'cancelled' });
      }
      this.#attempt = null;
      this.#session = session;
      this.#asked = asked;
      this.#heard();
      this.#brokenLogins = [];
      setTimeout(() => {
        adopted = true;
        for (const [event, payload] of early.splice(0)) deliver(event, payload);
        if (ended && this.#session === session) this.#lost(ended);
      }, 0);
      return info;
    } catch (error) {
      if (this.#attempt === session) this.#attempt = null;
      if (stage === 'auth') this.#brokenLogins.push(Date.now());
      throw error;
    }
  }

  #lost({ code, reason }) {
    const open = this.#session;
    this.#session = null;
    this.#heard();
    if (!open || !this.#request) return;
    this.#unreleased = open.unreleased;
    const asleep = code === 'remote' && reason === SILENT_END && (document.hidden || (this.#sleptFor > SLEEP_MS && Date.now() - this.#wokeAt < AWAKE_MS));
    if (LOST.has(code) || asleep) this.#reconnect(asleep ? 'Mất kết nối trong lúc màn hình tắt' : reason, false);
    else this.#setPhase('ended', { code, reason });
  }

  async #reconnect(reason, manual) {
    const run = ++this.#run;
    this.#heard();
    let last = reason;
    this.#reason = reason;
    for (let attempt = 0; attempt < MAX_TRIES; attempt++) {
      const seconds = DELAYS[Math.min(attempt, DELAYS.length - 1)];
      if (!await this.#pause(seconds, run, last)) return;
      this.#setPhase('trying', { reason: last });
      try {
        await this.#open(progress => this.emit('progress', progress));
        if (run !== this.#run) return;
        this.#setPhase('open', { again: true });
        return;
      } catch (error) {
        if (run !== this.#run) return;
        last = error.message;
        const now = Date.now();
        this.#brokenLogins = this.#brokenLogins.filter(at => now - at < LOGIN_WINDOW);
        const risky = this.#brokenLogins.length >= MAX_BROKEN_LOGINS;
        if (!PATIENT.has(error.code) || risky || (manual && attempt === 0 && error.code === 'offline')) {
          this.#setPhase('failed', { code: error.code, reason: last, risky });
          return;
        }
      }
    }
    this.#setPhase('failed', { code: 'network', reason: last, risky: false });
  }

  #pause(seconds, run, reason) {
    return new Promise(resolve => {
      let left = seconds;
      let timer = 0;
      const blocked = () => document.hidden || navigator.onLine === false;
      const finish = () => {
        clearInterval(timer);
        if (this.#wake === wake) this.#wake = null;
        resolve(run === this.#run);
      };
      const wake = forced => {
        left = 0;
        if (forced === true || !blocked()) finish();
      };
      const show = () => this.#setPhase('waiting', { seconds: left, reason, offline: navigator.onLine === false });
      this.#wake = wake;
      if (!left && !blocked()) {
        finish();
        return;
      }
      show();
      timer = setInterval(() => {
        if (run !== this.#run) {
          finish();
          return;
        }
        left = Math.max(0, left - 1);
        if (left || blocked()) show();
        else finish();
      }, 1000);
    });
  }

  async #visibility() {
    if (document.hidden) {
      this.#hiddenAt = Date.now();
      return;
    }
    if (this.#hiddenAt) {
      this.#sleptFor = Date.now() - this.#hiddenAt;
      this.#wokeAt = Date.now();
      this.#hiddenAt = 0;
    }
    if (this.#wake) {
      this.#wake();
      return;
    }
    if (this.phase === 'trying' && this.#sleptFor > STALE_TRY_MS) {
      const attempt = this.#attempt;
      this.#attempt = null;
      this.#reconnect(this.#reason, false);
      attempt?.close(GOODBYE);
      return;
    }
    const session = this.#session;
    if (!session || session.state !== 'open' || this.#checking || this.#sleptFor < CHECK_AFTER) return;
    this.#checking = true;
    const slow = setTimeout(() => {
      if (this.#session === session) this.emit('checking', true);
    }, 500);
    try {
      if (await session.checkAlive(CHECK_MS)) session.refresh();
    } finally {
      clearTimeout(slow);
      this.#checking = false;
      this.emit('checking', false);
    }
  }

  #setPhase(phase, details = {}) {
    this.phase = phase;
    this.emit('phase', { phase, ...details });
  }
}
