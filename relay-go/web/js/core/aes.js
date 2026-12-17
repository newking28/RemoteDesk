const ROUNDS = 14;
const ROUND_CONSTANTS = [1, 2, 4, 8, 16, 32, 64];

function swapBits(q, a, b, shift, low) {
  const x = q[a];
  const y = q[b];
  q[a] = (x & low) | ((y & low) << shift);
  q[b] = ((x >>> shift) & low) | (y & ~low);
}

function orthogonalize(q) {
  swapBits(q, 0, 1, 1, 0x55555555);
  swapBits(q, 2, 3, 1, 0x55555555);
  swapBits(q, 4, 5, 1, 0x55555555);
  swapBits(q, 6, 7, 1, 0x55555555);
  swapBits(q, 0, 2, 2, 0x33333333);
  swapBits(q, 1, 3, 2, 0x33333333);
  swapBits(q, 4, 6, 2, 0x33333333);
  swapBits(q, 5, 7, 2, 0x33333333);
  swapBits(q, 0, 4, 4, 0x0f0f0f0f);
  swapBits(q, 1, 5, 4, 0x0f0f0f0f);
  swapBits(q, 2, 6, 4, 0x0f0f0f0f);
  swapBits(q, 3, 7, 4, 0x0f0f0f0f);
}

function substitute(q) {
  const x0 = q[7];
  const x1 = q[6];
  const x2 = q[5];
  const x3 = q[4];
  const x4 = q[3];
  const x5 = q[2];
  const x6 = q[1];
  const x7 = q[0];
  const y14 = x3 ^ x5;
  const y13 = x0 ^ x6;
  const y9 = x0 ^ x3;
  const y8 = x0 ^ x5;
  const t0 = x1 ^ x2;
  const y1 = t0 ^ x7;
  const y4 = y1 ^ x3;
  const y12 = y13 ^ y14;
  const y2 = y1 ^ x0;
  const y5 = y1 ^ x6;
  const y3 = y5 ^ y8;
  const t1 = x4 ^ y12;
  const y15 = t1 ^ x5;
  const y20 = t1 ^ x1;
  const y6 = y15 ^ x7;
  const y10 = y15 ^ t0;
  const y11 = y20 ^ y9;
  const y7 = x7 ^ y11;
  const y17 = y10 ^ y11;
  const y19 = y10 ^ y8;
  const y16 = t0 ^ y11;
  const y21 = y13 ^ y16;
  const y18 = x0 ^ y16;
  const t2 = y12 & y15;
  const t4 = (y3 & y6) ^ t2;
  const t6 = (y4 & x7) ^ t2;
  const t7 = y13 & y16;
  const t9 = (y5 & y1) ^ t7;
  const t11 = (y2 & y7) ^ t7;
  const t12 = y9 & y11;
  const t14 = (y14 & y17) ^ t12;
  const t16 = (y8 & y10) ^ t12;
  const t21 = t4 ^ t14 ^ y20;
  const t22 = t6 ^ t16 ^ y19;
  const t23 = t9 ^ t14 ^ y21;
  const t24 = t11 ^ t16 ^ y18;
  const t25 = t21 ^ t22;
  const t26 = t21 & t23;
  const t27 = t24 ^ t26;
  const t29 = (t25 & t27) ^ t22;
  const t33 = ((t23 ^ t24) & (t22 ^ t26)) ^ t24;
  const t36 = t24 & (t27 ^ t33);
  const t37 = t36 ^ t23 ^ t33;
  const t40 = t25 ^ (t29 & (t27 ^ t36));
  const t41 = t40 ^ t37;
  const t42 = t29 ^ t33;
  const t43 = t29 ^ t40;
  const t44 = t33 ^ t37;
  const t45 = t42 ^ t41;
  const z0 = t44 & y15;
  const z1 = t37 & y6;
  const z2 = t33 & x7;
  const z3 = t43 & y16;
  const z4 = t40 & y1;
  const z5 = t29 & y7;
  const z6 = t42 & y11;
  const z7 = t45 & y17;
  const z8 = t41 & y10;
  const z9 = t44 & y12;
  const z10 = t37 & y3;
  const z11 = t33 & y4;
  const z12 = t43 & y13;
  const z13 = t40 & y5;
  const z14 = t29 & y2;
  const z15 = t42 & y9;
  const z16 = t45 & y14;
  const z17 = t41 & y8;
  const t46 = z15 ^ z16;
  const t48 = z5 ^ z13;
  const t53 = z0 ^ z3;
  const t57 = z2 ^ z12 ^ t53;
  const t58 = z4 ^ t46;
  const t59 = z3 ^ z6 ^ z7;
  const t60 = t46 ^ t57;
  const t62 = z7 ^ z8 ^ t58;
  const t63 = z9 ^ z10 ^ t58;
  const t64 = z4 ^ t59;
  const t65 = z14 ^ t57 ^ t62;
  const t66 = z1 ^ t63;
  const t67 = t64 ^ t65;
  const s3 = t53 ^ t66;
  q[7] = t59 ^ t63;
  q[6] = t64 ^ ~s3;
  q[5] = z16 ^ z17 ^ ~t67;
  q[4] = s3;
  q[3] = z2 ^ z5 ^ t66;
  q[2] = z10 ^ z11 ^ t65;
  q[1] = z12 ^ t48 ^ ~t62;
  q[0] = t48 ^ ~t60;
}

function shiftRows(x) {
  return (x & 0xff) | ((x & 0xfc00) >>> 2) | ((x & 0x300) << 6) | ((x & 0xf00000) >>> 4) | ((x & 0xf0000) << 4) | ((x & 0xc0000000) >>> 6) | ((x & 0x3f000000) << 2);
}

function encrypt(q, schedule) {
  for (let i = 0; i < 8; i++) q[i] ^= schedule[i];
  for (let round = 1; round < ROUNDS; round++) {
    const at = round << 3;
    substitute(q);
    const q0 = shiftRows(q[0]);
    const q1 = shiftRows(q[1]);
    const q2 = shiftRows(q[2]);
    const q3 = shiftRows(q[3]);
    const q4 = shiftRows(q[4]);
    const q5 = shiftRows(q[5]);
    const q6 = shiftRows(q[6]);
    const q7 = shiftRows(q[7]);
    const r0 = (q0 >>> 8) | (q0 << 24);
    const r1 = (q1 >>> 8) | (q1 << 24);
    const r2 = (q2 >>> 8) | (q2 << 24);
    const r3 = (q3 >>> 8) | (q3 << 24);
    const r4 = (q4 >>> 8) | (q4 << 24);
    const r5 = (q5 >>> 8) | (q5 << 24);
    const r6 = (q6 >>> 8) | (q6 << 24);
    const r7 = (q7 >>> 8) | (q7 << 24);
    const h0 = q0 ^ r0;
    const h1 = q1 ^ r1;
    const h2 = q2 ^ r2;
    const h3 = q3 ^ r3;
    const h4 = q4 ^ r4;
    const h5 = q5 ^ r5;
    const h6 = q6 ^ r6;
    const h7 = q7 ^ r7;
    q[0] = h7 ^ r0 ^ ((h0 << 16) | (h0 >>> 16)) ^ schedule[at];
    q[1] = h0 ^ h7 ^ r1 ^ ((h1 << 16) | (h1 >>> 16)) ^ schedule[at + 1];
    q[2] = h1 ^ r2 ^ ((h2 << 16) | (h2 >>> 16)) ^ schedule[at + 2];
    q[3] = h2 ^ h7 ^ r3 ^ ((h3 << 16) | (h3 >>> 16)) ^ schedule[at + 3];
    q[4] = h3 ^ h7 ^ r4 ^ ((h4 << 16) | (h4 >>> 16)) ^ schedule[at + 4];
    q[5] = h4 ^ r5 ^ ((h5 << 16) | (h5 >>> 16)) ^ schedule[at + 5];
    q[6] = h5 ^ r6 ^ ((h6 << 16) | (h6 >>> 16)) ^ schedule[at + 6];
    q[7] = h6 ^ r7 ^ ((h7 << 16) | (h7 >>> 16)) ^ schedule[at + 7];
  }
  substitute(q);
  for (let i = 0; i < 8; i++) q[i] = shiftRows(q[i]) ^ schedule[(ROUNDS << 3) + i];
}

function substituteWord(word) {
  const q = new Int32Array(8).fill(word);
  orthogonalize(q);
  substitute(q);
  orthogonalize(q);
  return q[0];
}

function expandKey(key) {
  const words = new Int32Array((ROUNDS + 1) * 4);
  const source = new DataView(key.buffer, key.byteOffset, 32);
  for (let i = 0; i < 8; i++) words[i] = source.getInt32(i * 4, true);
  for (let i = 8; i < words.length; i++) {
    let word = words[i - 1];
    if (i % 8 === 0) word = substituteWord((word << 24) | (word >>> 8)) ^ ROUND_CONSTANTS[i / 8 - 1];
    else if (i % 8 === 4) word = substituteWord(word);
    words[i] = word ^ words[i - 8];
  }
  const schedule = new Int32Array((ROUNDS + 1) * 8);
  const q = new Int32Array(8);
  for (let round = 0; round <= ROUNDS; round++) {
    for (let i = 0; i < 4; i++) q[i * 2] = q[i * 2 + 1] = words[round * 4 + i];
    orthogonalize(q);
    schedule.set(q, round * 8);
  }
  return schedule;
}

const swapBytes = word => (word << 24) | ((word & 0xff00) << 8) | ((word >>> 8) & 0xff00) | (word >>> 24);

export class AesCtr {
  constructor(key) {
    if (key.length !== 32) throw new RangeError('AES-256 key');
    this.schedule = expandKey(key);
    this.state = new Int32Array(8);
    this.stream = new Uint8Array(32);
    this.cachedHigh = -1;
    this.cachedLow = -1;
  }

  generate(high, low, block) {
    const q = this.state;
    q[0] = q[1] = swapBytes(high);
    q[2] = q[3] = swapBytes(low);
    q[4] = q[5] = 0;
    q[6] = swapBytes(block);
    q[7] = swapBytes(block + 1);
    orthogonalize(q);
    encrypt(q, this.schedule);
    orthogonalize(q);
    const out = this.stream;
    for (let i = 0; i < 4; i++) {
      const first = q[i * 2];
      const second = q[i * 2 + 1];
      const at = i * 4;
      out[at] = first;
      out[at + 1] = first >>> 8;
      out[at + 2] = first >>> 16;
      out[at + 3] = first >>> 24;
      out[at + 16] = second;
      out[at + 17] = second >>> 8;
      out[at + 18] = second >>> 16;
      out[at + 19] = second >>> 24;
    }
  }

  start(high, low) {
    if (this.cachedHigh === high && this.cachedLow === low) return;
    this.generate(high, low, 0);
    this.cachedHigh = high;
    this.cachedLow = low;
  }

  firstByte(high, low) {
    this.start(high, low);
    return this.stream[0];
  }

  apply(high, low, bytes, from, to) {
    const stream = this.stream;
    this.start(high, low);
    for (let at = from, block = 0; at < to; at += 32, block += 2) {
      if (block > 0) this.generate(high, low, block);
      const end = Math.min(32, to - at);
      for (let i = 0; i < end; i++) bytes[at + i] ^= stream[i];
    }
    if (to - from > 32) this.cachedHigh = -1;
  }
}
