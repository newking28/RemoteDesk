import { OP_FILL, OP_IMAGE, OP_PIXELS, OP_SIZE } from './frames.js';

const FILL_PIXELS = 262144;
const NOWHERE = { resize() {}, putRgba() {}, drawImage() {} };

export class CanvasPainter {
  constructor(canvas) {
    this.canvas = canvas;
    this.context = canvas.getContext('2d', { alpha: false });
    if (!this.context) throw new Error('canvas');
  }

  resize(width, height) {
    this.canvas.width = width;
    this.canvas.height = height;
  }

  usable() {
    const { context } = this;
    try {
      context.putImageData(new ImageData(Uint8ClampedArray.of(10, 200, 30, 255), 1, 1), 0, 0);
      return Math.abs(context.getImageData(0, 0, 1, 1).data[1] - 200) < 16;
    } catch {
      return false;
    }
  }

  paint(ops, pixels, images) {
    const { context } = this;
    for (let i = 0; i < ops.length; i += OP_SIZE) {
      const kind = ops[i];
      const x = ops[i + 1];
      const y = ops[i + 2];
      const width = ops[i + 3];
      const height = ops[i + 4];
      const value = ops[i + 5];
      if (kind === OP_PIXELS) {
        context.putImageData(new ImageData(new Uint8ClampedArray(pixels, value, width * height * 4), width, height), x, y);
      } else if (kind === OP_FILL) {
        context.fillStyle = '#' + value.toString(16).padStart(6, '0');
        context.fillRect(x, y, width, height);
      } else if (kind === OP_IMAGE) {
        context.drawImage(images[value], x, y);
      }
    }
  }
}

export class SinkPainter {
  constructor(sink) {
    this.sink = sink || NOWHERE;
    this.scratch = new Uint8ClampedArray(0);
  }

  resize(width, height) {
    this.sink.resize(width, height);
  }

  usable() {
    return true;
  }

  paint(ops, pixels, images) {
    for (let i = 0; i < ops.length; i += OP_SIZE) {
      const kind = ops[i];
      const x = ops[i + 1];
      const y = ops[i + 2];
      const width = ops[i + 3];
      const height = ops[i + 4];
      const value = ops[i + 5];
      if (kind === OP_PIXELS) this.sink.putRgba(new Uint8ClampedArray(pixels, value, width * height * 4), x, y, width, height);
      else if (kind === OP_FILL) this.fill(value, x, y, width, height);
      else if (kind === OP_IMAGE) this.sink.drawImage(images[value], x, y, width, height);
    }
  }

  fill(color, x, y, width, height) {
    const rows = Math.max(1, Math.min(height, Math.floor(FILL_PIXELS / width)));
    if (this.scratch.length < width * rows * 4) this.scratch = new Uint8ClampedArray(width * rows * 4);
    const red = color >> 16;
    const green = (color >> 8) & 255;
    const blue = color & 255;
    for (let i = 0; i < width * rows * 4; i += 4) {
      this.scratch[i] = red;
      this.scratch[i + 1] = green;
      this.scratch[i + 2] = blue;
      this.scratch[i + 3] = 255;
    }
    for (let top = 0; top < height; top += rows) {
      const part = Math.min(rows, height - top);
      this.sink.putRgba(this.scratch.subarray(0, width * part * 4), x, y + top, width, part);
    }
  }
}
