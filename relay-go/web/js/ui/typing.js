const PAD_LENGTH = 24;
const PAD_LOW = 10;
const MIRROR_MAX = 240;
const QUICK_MS = 45;
const DIRECT_MS = 80;
const WORD_MS = 700;
const COMPOSE_MS = 1200;
const PAIR_MS = 60;
const WORD_STEP = 5;

const pad = '\n'.repeat(PAD_LENGTH);
const letter = /[\p{L}\p{M}\p{N}]/u;
const wordTail = /[\p{L}\p{M}\p{N}]+$/u;

export function commonPrefix(a, b) {
  const limit = Math.min(a.length, b.length);
  let i = 0;
  while (i < limit && a.charCodeAt(i) === b.charCodeAt(i)) i++;
  if (i > 0 && i < Math.max(a.length, b.length)) {
    const code = a.charCodeAt(i - 1);
    if (code >= 0xd800 && code <= 0xdbff) i--;
  }
  return i;
}

const segmenter = typeof Intl !== 'undefined' && Intl.Segmenter ? new Intl.Segmenter('vi', { granularity: 'grapheme' }) : null;

export function characters(text) {
  if (!text) return 0;
  return segmenter ? [...segmenter.segment(text)].length : Array.from(text).length;
}

export class TextBridge {
  #field;
  #type;
  #backspace;
  #held;
  #preview;
  #learned;
  #now;
  #setTimer;
  #clearTimer;
  #timer = 0;
  #quick = false;
  #padLeft = PAD_LENGTH;
  #raw = pad;
  #text = '';
  #sent = '';
  #extra = 0;
  #deletedAt = -Infinity;
  #composing = false;

  constructor({ field, type, backspace, held = () => false, preview = () => {}, learned = () => {}, holdWords = false, now, setTimer, clearTimer }) {
    this.#field = field;
    this.#type = type;
    this.#backspace = backspace;
    this.#held = held;
    this.#preview = preview;
    this.#learned = learned;
    this.#now = now ?? (() => performance.now());
    this.#setTimer = setTimer ?? ((callback, ms) => setTimeout(callback, ms));
    this.#clearTimer = clearTimer ?? (handle => clearTimeout(handle));
    this.holdWords = holdWords;
  }

  get pending() {
    return this.#text !== this.#sent || this.#extra > 0;
  }

  open() {
    this.#composing = false;
    this.#rebase();
  }

  compose(active) {
    this.#composing = active;
    if (active) return;
    this.input();
    if (this.pending) this.#schedule(false);
  }

  steady() {
    const { value, selectionStart } = this.#field;
    if (!this.#composing && selectionStart < value.length) this.#field.setSelectionRange?.(value.length, value.length);
  }

  input(kind = '') {
    const value = this.#aligned(this.#field.value);
    if (value === this.#raw) return;
    const common = commonPrefix(this.#raw, value);
    this.#raw = value;
    let typed = value.slice(this.#padLeft);
    if (common < this.#padLeft) {
      const lost = this.#padLeft - common;
      this.#extra += /word|line/i.test(kind) ? WORD_STEP : Math.min(lost, 3);
      this.#padLeft = common;
      typed = value.slice(common);
    }
    const before = this.#text;
    const next = typed.normalize('NFC');
    this.#text = next;
    const shared = commonPrefix(before, next);
    const removed = before.slice(shared);
    const added = next.slice(shared);
    const now = this.#now();
    if (added && this.#held()) {
      this.#sendHeld(before, added);
      return;
    }
    if (added && (removed ? letter.test(removed[0]) && letter.test(added[0]) : now - this.#deletedAt < PAIR_MS && letter.test(added[0]))) this.#learn();
    this.#deletedAt = !added && (removed || common < PAD_LENGTH) ? now : -Infinity;
    this.#show();
    if (next.endsWith('\n')) {
      this.settle();
      return;
    }
    this.#schedule(!added);
  }

  flush() {
    this.#stop();
    if (!this.pending) {
      this.#tidy();
      return true;
    }
    const next = this.#text;
    const shared = this.#extra ? 0 : commonPrefix(this.#sent, next);
    const remove = this.#extra + characters(this.#sent.slice(shared));
    const add = next.slice(shared);
    this.#extra = 0;
    this.#sent = next;
    const done = (!remove || this.#backspace(remove) !== false) && (!add || this.#type(add) !== false);
    if (!done) {
      this.#rebase();
      return false;
    }
    this.#show();
    this.#tidy();
    return true;
  }

  settle() {
    const done = this.flush();
    if (this.#raw !== pad || this.#sent) this.#rebase();
    return done;
  }

  discard() {
    this.#stop();
    this.#rebase();
  }

  #aligned(value) {
    const raw = this.#raw;
    const start = commonPrefix(raw, value);
    if (start >= this.#padLeft) return value;
    const limit = Math.min(raw.length, value.length) - start;
    let after = 0;
    while (after < limit && raw.at(-1 - after) === value.at(-1 - after)) after++;
    const added = value.slice(start, value.length - after);
    const letters = Array.from(raw.slice(this.#padLeft));
    const misplaced = added ? raw.length - after < this.#padLeft : letters.length > 0 && raw.length - after <= this.#padLeft;
    if (!misplaced) return value;
    if (this.#composing) return raw;
    const lost = added ? 0 : raw.length - value.length;
    const kept = letters.slice(0, Math.max(0, letters.length - lost)).join('');
    const fixed = '\n'.repeat(this.#padLeft - Math.max(0, lost - letters.length)) + kept + added;
    this.#field.value = fixed;
    this.#field.setSelectionRange?.(fixed.length, fixed.length);
    return fixed;
  }

  #learn() {
    if (this.holdWords) return;
    this.holdWords = true;
    this.#learned();
  }

  #sendHeld(before, added) {
    this.#text = before;
    this.flush();
    for (const character of Array.from(added)) this.#type(character);
    this.#rebase();
  }

  #schedule(deleting) {
    const repairs = this.#extra > 0 || commonPrefix(this.#sent, this.#text) < this.#sent.length;
    if (deleting && repairs && this.#quick) {
      if (this.#padLeft < PAD_LOW && !this.#composing) this.flush();
      return;
    }
    this.#stop();
    if (!this.pending) return;
    if (deleting) {
      this.#arm(repairs ? QUICK_MS : this.#composing ? COMPOSE_MS : WORD_MS);
      this.#quick = repairs;
      return;
    }
    const last = this.#text.at(-1);
    if (last && !letter.test(last) && !this.#composing) {
      this.flush();
      return;
    }
    this.#arm(this.#composing ? COMPOSE_MS : this.holdWords || repairs ? WORD_MS : DIRECT_MS);
  }

  #arm(ms) {
    this.#timer = this.#setTimer(() => {
      this.#timer = 0;
      this.flush();
    }, ms);
  }

  #stop() {
    if (this.#timer) this.#clearTimer(this.#timer);
    this.#timer = 0;
    this.#quick = false;
  }

  #tidy() {
    if (this.#composing) return;
    const finished = !wordTail.test(this.#sent);
    if (finished && (this.#padLeft < PAD_LOW || this.#sent.length > MIRROR_MAX)) this.#rebase();
  }

  #rebase() {
    this.#stop();
    this.#padLeft = PAD_LENGTH;
    this.#raw = pad;
    this.#text = '';
    this.#sent = '';
    this.#extra = 0;
    if (this.#field.value !== pad) this.#field.value = pad;
    this.#field.setSelectionRange?.(pad.length, pad.length);
    this.#show();
  }

  #show() {
    if (!this.pending) {
      this.#preview('');
      return;
    }
    const shared = commonPrefix(this.#sent, this.#text);
    const head = this.#text.slice(0, shared).match(wordTail)?.[0] ?? '';
    this.#preview(head + this.#text.slice(shared));
  }
}
