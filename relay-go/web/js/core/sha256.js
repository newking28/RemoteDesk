const K = new Int32Array([
  0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5, 0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
  0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da, 0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
  0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85, 0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
  0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3, 0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2
]);
const INITIAL = new Int32Array([0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19]);
const W = new Int32Array(64);

function compress(state, bytes, at) {
  for (let i = 0; i < 16; i++, at += 4) W[i] = (bytes[at] << 24) | (bytes[at + 1] << 16) | (bytes[at + 2] << 8) | bytes[at + 3];
  for (let i = 16; i < 64; i++) {
    const x = W[i - 15];
    const y = W[i - 2];
    const s0 = ((x >>> 7) | (x << 25)) ^ ((x >>> 18) | (x << 14)) ^ (x >>> 3);
    const s1 = ((y >>> 17) | (y << 15)) ^ ((y >>> 19) | (y << 13)) ^ (y >>> 10);
    W[i] = (W[i - 16] + s0 + W[i - 7] + s1) | 0;
  }
  let a = state[0];
  let b = state[1];
  let c = state[2];
  let d = state[3];
  let e = state[4];
  let f = state[5];
  let g = state[6];
  let h = state[7];
  for (let i = 0; i < 64; i++) {
    const s1 = ((e >>> 6) | (e << 26)) ^ ((e >>> 11) | (e << 21)) ^ ((e >>> 25) | (e << 7));
    const first = (h + s1 + ((e & f) ^ (~e & g)) + K[i] + W[i]) | 0;
    const s0 = ((a >>> 2) | (a << 30)) ^ ((a >>> 13) | (a << 19)) ^ ((a >>> 22) | (a << 10));
    const second = (s0 + ((a & b) ^ (a & c) ^ (b & c))) | 0;
    h = g;
    g = f;
    f = e;
    e = (d + first) | 0;
    d = c;
    c = b;
    b = a;
    a = (first + second) | 0;
  }
  state[0] += a;
  state[1] += b;
  state[2] += c;
  state[3] += d;
  state[4] += e;
  state[5] += f;
  state[6] += g;
  state[7] += h;
}

const tail = new Uint8Array(128);

function finish(state, bytes, from, to, before) {
  let at = from;
  for (; to - at >= 64; at += 64) compress(state, bytes, at);
  const left = to - at;
  const size = left < 56 ? 64 : 128;
  for (let i = 0; i < left; i++) tail[i] = bytes[at + i];
  tail[left] = 0x80;
  tail.fill(0, left + 1, size);
  const total = before + to - from;
  const high = Math.floor(total / 0x20000000);
  const low = total << 3;
  for (let i = 0; i < 4; i++) {
    tail[size - 5 - i] = high >>> (8 * i);
    tail[size - 1 - i] = low >>> (8 * i);
  }
  compress(state, tail, 0);
  if (size === 128) compress(state, tail, 64);
}

function store(state, out, at, size) {
  for (let i = 0; i < size; i++) out[at + i] = state[i >> 2] >>> (24 - 8 * (i & 3));
}

export function sha256(bytes) {
  const state = INITIAL.slice();
  finish(state, bytes, 0, bytes.length, 0);
  const out = new Uint8Array(32);
  store(state, out, 0, 32);
  return out;
}

export class HmacSha256 {
  constructor(key) {
    const block = new Uint8Array(64);
    block.set(key.length > 64 ? sha256(key) : key);
    this.inner = INITIAL.slice();
    this.outer = INITIAL.slice();
    this.state = new Int32Array(8);
    this.digest = new Uint8Array(32);
    for (let i = 0; i < 64; i++) block[i] ^= 0x36;
    compress(this.inner, block, 0);
    for (let i = 0; i < 64; i++) block[i] ^= 0x36 ^ 0x5c;
    compress(this.outer, block, 0);
    block.fill(0);
  }

  sign(bytes, from, to) {
    const { state, digest } = this;
    state.set(this.inner);
    finish(state, bytes, from, to, 64);
    store(state, digest, 0, 32);
    state.set(this.outer);
    finish(state, digest, 0, 32, 64);
    store(state, digest, 0, 32);
    return digest;
  }
}
