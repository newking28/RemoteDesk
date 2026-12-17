import { HmacSha256, sha256 } from './sha256.js';
import { FormatError, Reader, Writer, toUtf8 } from './wire.js';

const P = BigInt('0x' +
  'ffffffffffffffffc90fdaa22168c234c4c6628b80dc1cd129024e088a67cc74020bbea63b139b22514a08798e3404ddef9519b3cd3a431b302b0a6df25f1437' +
  '4fe1356d6d51c245e485b576625e7ec6f44c42e9a637ed6b0bff5cb6f406b7edee386bfb5a899fa5ae9f24117c4b1fe649286651ece45b3dc2007cb8a163bf05' +
  '98da48361c55d39a69163fa8fd24cf5f83655d23dca3ad961c62f356208552bb9ed529077096966d670c354e4abc9804f1746c08ca18217c32905e462e36ce3b' +
  'e39e772c180e86039b2783a2ec07a28fb5c55df06f4c52c9de2bcbf6955817183995497cea956ae515d2261898fa051015728e5a8aacaa68ffffffffffffffff');
const M = BigInt('0x' +
  '22f22cab4582fb7ae5601c34bcda0e7f7e07ec8861ba7ac042a35c27b5bbce75442d1e93a06314488c7325acc1507d033abd28a24ee933eb82d3c1d448264bd8' +
  '366ee7fb274be0e7b74a2286d15e516d235bffcd23f19264dd3958bcbe30e39291a83fd577bc565d22eb98f81fde98ffa672f7c32266f314e130032b5fcb1158' +
  '6a4ed02e18f96abad0e57a7b5459bc9de2b5f3f5a3036747b3955e970144ef5f657cb6722bba46dd75ffb5321998aec8301db83f2fdbefab6ec6b3fa282b3634' +
  'f89c2335823edfd295211374d6b5df953600091f2604d20b5f08991f2c8fdedc8856f272280223e0eb6f221414b2115a2e674b9f084e458b3a0e00cccd8c3fbe');
const N_INVERSE = BigInt('0x' +
  'cc3259b2b898d4399592963639dfd5be408bcb4efe9e2b31b41e045f1cb179b78b6249a06e969bc8cac8b3804f51e7e8bf6704579864ab050bbecaf27a9b74ca' +
  '9377a1dd2d53d9b66daf301ac8396a87fa63186241d0fa287ffe261895554731f80fa8bda39ab46b8eddfdcb75ae5da4643ccc63b36651c0e4ed3bbd74a968ef' +
  'c63e3019e9ca2ec2e4385648babb9864bb734ac3dfca42bae5ec385b6583f48397844e455c68d0523535d1d29153b7e2e82553f5fe54ca49c83157f8a32a061f' +
  '43608c904c6256f05ce91c56f5abd87a5131cad9bc772952e3c11a306c99d6dda87fd47dfaf7c72a2b434b353e269fcd845979bcc86851ef6b9135c0e2d1ee1b');
const Q = (P - 1n) / 2n;
const ELEMENT = 256;
const SECRET_DIGITS = 80;
const PASSWORD_DIGITS = 64;
const PROOF = 32;
const VERSION = 1;
const MAGIC = toUtf8('RDSK');
const TRANSCRIPT = toUtf8('RDSK2');
const PASSWORD_LABEL = 'RemoteDesk-SPAKE2-pw|';
const KEPT_BY_WINDOWS = /[\u0130\u01c5\u01c8\u01cb\u01f2\u037f\u03f4\u0524-\u052e\u10c7\u10cd\u13a0-\u13f5\u1c89\u1c90-\u1cbf\u1e9e\u2126\u212a\u212b\u2c2f\u2c70\u2c7e\u2c7f\u2ceb-\u2ced\u2cf2\ua660\ua698-\ua69a\ua78d\ua790-\ua792\ua796-\ua7dc\ua7f5]/;

export function normalizePassword(password) {
  let text = '';
  for (const c of password.trim()) text += KEPT_BY_WINDOWS.test(c) ? c : c.toLowerCase();
  return text;
}

function toNumber(bytes) {
  let text = '0x0';
  for (const b of bytes) text += b.toString(16).padStart(2, '0');
  return BigInt(text);
}

function toElement(value) {
  const text = value.toString(16).padStart(ELEMENT * 2, '0');
  const bytes = new Uint8Array(ELEMENT);
  for (let i = 0; i < ELEMENT; i++) bytes[i] = parseInt(text.slice(i * 2, i * 2 + 2), 16);
  return bytes;
}

function toDigits(exponent, count) {
  return Array.from(exponent.toString(16).padStart(count, '0'), c => parseInt(c, 16));
}

function powersOf(base) {
  const table = [1n, base];
  for (let i = 2; i < 16; i++) table.push(table[i - 1] * base % P);
  return table;
}

function timesDigit(value, table, digit) {
  const product = value * table[digit || 1] % P;
  return digit ? product : value;
}

function raise16(value) {
  let result = value * value % P;
  result = result * result % P;
  result = result * result % P;
  return result * result % P;
}

export function power(base, exponent, count) {
  const table = powersOf(base);
  const digits = toDigits(exponent, count);
  let result = table[digits[0]];
  for (let i = 1; i < digits.length; i++) result = timesDigit(raise16(result), table, digits[i]);
  return result;
}

export function maskedShare(secret, password) {
  const table = powersOf(M);
  const x = toDigits(secret, SECRET_DIGITS);
  const w = toDigits(password, x.length);
  const skipped = x.length - PASSWORD_DIGITS;
  let result = 1n;
  for (let i = 0; i < x.length; i++) {
    result = (raise16(result) << BigInt(x[i])) % P;
    if (i >= skipped) result = timesDigit(result, table, w[i]);
  }
  return result;
}

export function isQuadraticResidue(value) {
  let a = value;
  let n = P;
  let positive = true;
  while (a !== 0n) {
    let zeros = 0n;
    while (((a >> zeros) & 1n) === 0n) zeros++;
    a >>= zeros;
    const residue = n & 7n;
    if ((zeros & 1n) === 1n && (residue === 3n || residue === 5n)) positive = !positive;
    if ((a & 3n) === 3n && (n & 3n) === 3n) positive = !positive;
    [a, n] = [n % a, a];
  }
  return n === 1n && positive;
}

export function readElement(bytes) {
  if (bytes.length !== ELEMENT) throw new FormatError('element size');
  const value = toNumber(bytes);
  if (value <= 1n || value >= P - 1n || !isQuadraticResidue(value)) throw new FormatError('element');
  return value;
}

export function passwordScalar(password) {
  return toNumber(sha256(toUtf8(PASSWORD_LABEL + normalizePassword(password)))) % Q || 1n;
}

export function sameBytes(a, b, count = a.length) {
  let difference = a.length < count || b.length < count ? 1 : 0;
  for (let i = 0; i < count; i++) difference |= a[i] ^ b[i];
  return difference === 0;
}

function labelled(mac, label, hash) {
  const text = new Writer(64).raw(toUtf8(label));
  if (hash) text.raw(hash);
  return mac.sign(text.bytes, 0, text.length).slice();
}

function framed(writer) {
  writer.view.setUint32(0, writer.length - 4, true);
  return writer.bytes.slice(0, writer.length);
}

function randomSecret() {
  for (;;) {
    const value = toNumber(crypto.getRandomValues(new Uint8Array(40)));
    if (value !== 0n) return value;
  }
}

export class Login {
  constructor(password, { secret, nonce } = {}) {
    this.secret = secret ? toNumber(secret) % Q : randomSecret();
    this.nonce = nonce || crypto.getRandomValues(new Uint8Array(16));
    const scalar = passwordScalar(password);
    this.share = toElement(maskedShare(this.secret, scalar));
    this.unmask = power(N_INVERSE, scalar, PASSWORD_DIGITS);
  }

  hello() {
    return framed(new Writer(320, 4).raw(MAGIC).i32(VERSION).block(this.share).raw(this.nonce));
  }

  answer(payload) {
    const reader = new Reader(payload);
    if (!sameBytes(MAGIC, reader.raw(4))) throw new FormatError('magic');
    const version = reader.i32();
    const status = reader.u8();
    const nonce = reader.raw(16);
    const count = reader.count(2);
    if (status !== 0) return { status };
    if (version !== VERSION) return { status: 3 };
    let index = -1;
    let proof = new Uint8Array(0);
    let keys = null;
    for (let i = 0; i < count; i++) {
      const candidate = this.check(i, reader.block(), reader.block(), nonce);
      if (!candidate || index >= 0) continue;
      index = i;
      ({ proof, keys } = candidate);
    }
    return { status, index, keys, confirm: framed(new Writer(64, 4).i32(index).block(proof)) };
  }

  check(index, element, confirmation, nonce) {
    if (confirmation.length !== PROOF) throw new FormatError('confirmation size');
    const shared = power(readElement(element) * this.unmask % P, this.secret, SECRET_DIGITS);
    const transcript = new Writer(1024).raw(TRANSCRIPT);
    transcript.view.setUint32(transcript.room(4), index, false);
    transcript.raw(this.share).raw(element).raw(this.nonce).raw(nonce);
    const hash = sha256(transcript.bytes.subarray(0, transcript.length));
    const key = sha256(transcript.raw(toElement(shared)).bytes.subarray(0, transcript.length));
    const mac = new HmacSha256(key);
    if (!sameBytes(labelled(mac, 'host', hash), confirmation)) return null;
    return {
      proof: labelled(mac, 'view', hash),
      keys: {
        sendKey: labelled(mac, 'enc-v2h'),
        sendMac: labelled(mac, 'mac-v2h'),
        receiveKey: labelled(mac, 'enc-h2v'),
        receiveMac: labelled(mac, 'mac-h2v')
      }
    };
  }
}
