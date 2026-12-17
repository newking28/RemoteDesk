import { FormatError } from './wire.js';

const LENGTH_BASE = [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];
const LENGTH_EXTRA = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];
const DISTANCE_BASE = [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577];
const DISTANCE_EXTRA = [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];
const ORDER = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

const LITERAL_BITS = 10;
const DISTANCE_BITS = 9;
const CODE_BITS = 7;
const LITERAL_MASK = (1 << LITERAL_BITS) - 1;
const DISTANCE_MASK = (1 << DISTANCE_BITS) - 1;
const KIND = 0x700;
const COPY = 0x100;
const END = 0x200;
const INVALID = 0x300;
const LINK = 0x400;

export const SLACK = 264;

const codeEntry = symbol => symbol << 16;
const literalEntry = symbol => {
  if (symbol < 256) return symbol << 16;
  if (symbol === 256) return END;
  const index = symbol - 257;
  return index < 29 ? (LENGTH_BASE[index] << 16) | COPY | (LENGTH_EXTRA[index] << 4) : INVALID;
};
const distanceEntry = symbol => symbol < 30 ? (DISTANCE_BASE[symbol] << 16) | COPY | (DISTANCE_EXTRA[symbol] << 4) : INVALID;

const tableOf = (symbols, entry) => Int32Array.from({ length: symbols }, (_, i) => entry(i));
const CODE_ENTRIES = tableOf(19, codeEntry);
const LITERAL_ENTRIES = tableOf(288, literalEntry);
const DISTANCE_ENTRIES = tableOf(32, distanceEntry);

const counts = new Uint16Array(16);
const starts = new Uint16Array(16);

function build(table, root, entries, lengths, from, symbols) {
  counts.fill(0);
  for (let i = 0; i < symbols; i++) counts[lengths[from + i]]++;
  let longest = 15;
  while (longest > 0 && counts[longest] === 0) longest--;
  let space = 1;
  let code = 0;
  for (let length = 1; length <= 15; length++) {
    space = (space << 1) - counts[length];
    if (space < 0) throw new FormatError('code lengths');
    starts[length] = code;
    code = (code + counts[length]) << 1;
  }
  if (space > 0 && longest > 1) throw new FormatError('code lengths');
  const size = 1 << root;
  const subBits = Math.max(0, longest - root);
  let free = size;
  table.fill(INVALID, 0, size);
  for (let symbol = 0; symbol < symbols; symbol++) {
    const length = lengths[from + symbol];
    if (length === 0) continue;
    let reversed = 0;
    for (let i = 0, bits = starts[length]++; i < length; i++, bits >>= 1) reversed = (reversed << 1) | (bits & 1);
    const entry = entries[symbol] | length;
    if (length <= root) {
      for (let i = reversed; i < size; i += 1 << length) table[i] = entry;
      continue;
    }
    const prefix = reversed & (size - 1);
    if ((table[prefix] & KIND) !== LINK) {
      table[prefix] = (free << 16) | LINK | subBits;
      table.fill(INVALID, free, free + (1 << subBits));
      free += 1 << subBits;
    }
    const base = table[prefix] >>> 16;
    for (let i = reversed >>> root; i < 1 << subBits; i += 1 << (length - root)) table[base + i] = entry;
  }
}

let fixedLiterals = null;
let fixedDistances = null;

function buildFixed() {
  const lengths = new Uint8Array(288).fill(8, 0, 144).fill(9, 144, 256).fill(7, 256, 280).fill(8, 280, 288);
  fixedLiterals = new Int32Array(1 << LITERAL_BITS);
  build(fixedLiterals, LITERAL_BITS, LITERAL_ENTRIES, lengths, 0, 288);
  fixedDistances = new Int32Array(1 << DISTANCE_BITS);
  build(fixedDistances, DISTANCE_BITS, DISTANCE_ENTRIES, new Uint8Array(32).fill(5), 0, 32);
}

export class Inflater {
  constructor() {
    this.literals = new Int32Array(8192);
    this.distances = new Int32Array(4096);
    this.codes = new Int32Array(1 << CODE_BITS);
    this.lengths = new Uint8Array(320);
    this.position = 0;
    this.hold = 0;
    this.bits = 0;
    this.written = 0;
  }

  inflate(input, start, end, output, size) {
    if (output.length < size + SLACK) throw new RangeError('output');
    this.position = start;
    this.hold = 0;
    this.bits = 0;
    this.written = 0;
    for (let last = 0; last === 0;) {
      const header = this.read(input, 3);
      last = header & 1;
      const type = header >> 1;
      if (type === 0) {
        this.stored(input, end, output, size);
      } else if (type === 1) {
        if (!fixedLiterals) buildFixed();
        this.block(input, output, size, fixedLiterals, fixedDistances);
      } else if (type === 2) {
        this.readTables(input);
        this.block(input, output, size, this.literals, this.distances);
      } else {
        throw new FormatError('block type');
      }
      if (this.position - (this.bits >> 3) > end) throw new FormatError('deflate data cut');
    }
    if (this.written !== size) throw new FormatError('inflated size');
  }

  read(input, count) {
    while (this.bits < count) {
      this.hold |= (input[this.position++] | 0) << this.bits;
      this.bits += 8;
    }
    const value = this.hold & ((1 << count) - 1);
    this.hold >>>= count;
    this.bits -= count;
    return value;
  }

  stored(input, end, output, size) {
    this.position -= this.bits >> 3;
    this.hold = 0;
    this.bits = 0;
    const at = this.position;
    if (end - at < 4) throw new FormatError('stored block');
    const length = input[at] | (input[at + 1] << 8);
    const check = input[at + 2] | (input[at + 3] << 8);
    if ((length ^ check) !== 0xffff || length > end - at - 4 || length > size - this.written) throw new FormatError('stored block');
    output.set(input.subarray(at + 4, at + 4 + length), this.written);
    this.position = at + 4 + length;
    this.written += length;
  }

  readTables(input) {
    const { lengths } = this;
    const literals = this.read(input, 5) + 257;
    const distances = this.read(input, 5) + 1;
    const codes = this.read(input, 4) + 4;
    lengths.fill(0, 0, 19);
    for (let i = 0; i < codes; i++) lengths[ORDER[i]] = this.read(input, 3);
    build(this.codes, CODE_BITS, CODE_ENTRIES, lengths, 0, 19);
    const total = literals + distances;
    for (let i = 0; i < total;) {
      while (this.bits < CODE_BITS) {
        this.hold |= (input[this.position++] | 0) << this.bits;
        this.bits += 8;
      }
      const entry = this.codes[this.hold & ((1 << CODE_BITS) - 1)];
      if ((entry & KIND) !== 0) throw new FormatError('code length code');
      this.hold >>>= entry & 15;
      this.bits -= entry & 15;
      const symbol = entry >>> 16;
      if (symbol < 16) {
        lengths[i++] = symbol;
        continue;
      }
      if (symbol === 16 && i === 0) throw new FormatError('repeat');
      const value = symbol === 16 ? lengths[i - 1] : 0;
      const repeat = symbol === 16 ? 3 + this.read(input, 2) : symbol === 17 ? 3 + this.read(input, 3) : 11 + this.read(input, 7);
      if (i + repeat > total) throw new FormatError('repeat');
      lengths.fill(value, i, i + repeat);
      i += repeat;
    }
    if (literals > 286 || distances > 30 || lengths[256] === 0) throw new FormatError('code lengths');
    build(this.literals, LITERAL_BITS, LITERAL_ENTRIES, lengths, 0, literals);
    build(this.distances, DISTANCE_BITS, DISTANCE_ENTRIES, lengths, literals, distances);
  }

  block(input, output, size, literals, distances) {
    let position = this.position;
    let hold = this.hold;
    let bits = this.bits;
    let at = this.written;
    for (;;) {
      if (bits < 16) {
        hold |= (input[position] | (input[position + 1] << 8)) << bits;
        position += 2;
        bits += 16;
      }
      let entry = literals[hold & LITERAL_MASK];
      if ((entry & KIND) === LINK) entry = literals[(entry >>> 16) + ((hold >>> LITERAL_BITS) & ((1 << (entry & 15)) - 1))];
      let used = entry & 15;
      hold >>>= used;
      bits -= used;
      const kind = entry & KIND;
      if (kind === 0) {
        if (at >= size) throw new FormatError('inflated size');
        output[at++] = entry >>> 16;
        continue;
      }
      if (kind !== COPY) {
        if (kind === END) break;
        throw new FormatError('symbol');
      }
      if (bits < 16) {
        hold |= (input[position] | (input[position + 1] << 8)) << bits;
        position += 2;
        bits += 16;
      }
      used = (entry >>> 4) & 15;
      const length = (entry >>> 16) + (hold & ((1 << used) - 1));
      hold >>>= used;
      bits -= used;
      if (bits < 16) {
        hold |= (input[position] | (input[position + 1] << 8)) << bits;
        position += 2;
        bits += 16;
      }
      entry = distances[hold & DISTANCE_MASK];
      if ((entry & KIND) === LINK) entry = distances[(entry >>> 16) + ((hold >>> DISTANCE_BITS) & ((1 << (entry & 15)) - 1))];
      if ((entry & KIND) !== COPY) throw new FormatError('distance');
      used = entry & 15;
      hold >>>= used;
      bits -= used;
      if (bits < 16) {
        hold |= (input[position] | (input[position + 1] << 8)) << bits;
        position += 2;
        bits += 16;
      }
      used = (entry >>> 4) & 15;
      const distance = (entry >>> 16) + (hold & ((1 << used) - 1));
      hold >>>= used;
      bits -= used;
      const stop = at + length;
      let from = at - distance;
      if (from < 0 || stop > size) throw new FormatError('copy');
      if (length < 24) {
        while (at < stop) output[at++] = output[from++];
      } else if (distance === 1) {
        output.fill(output[from], at, stop);
        at = stop;
      } else if (distance >= length) {
        output.copyWithin(at, from, from + length);
        at = stop;
      } else {
        while (at < stop) output[at++] = output[from++];
      }
    }
    this.position = position;
    this.hold = hold;
    this.bits = bits;
    this.written = at;
  }
}
