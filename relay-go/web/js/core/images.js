const SAMPLE_SIZE = 8;
const SAMPLE_GRAY = 128;

export function sampleJpeg() {
  const table = kind => [0xff, 0xc4, 0, 20, kind, 1, ...new Array(15).fill(0), 0];
  return Uint8Array.from([
    0xff, 0xd8, 0xff, 0xdb, 0, 67, 0, ...new Array(64).fill(1), 0xff, 0xc0, 0, 11, 8, 0, SAMPLE_SIZE, 0, SAMPLE_SIZE, 1, 1, 0x11, 0,
    ...table(0), ...table(0x10), 0xff, 0xda, 0, 8, 1, 1, 0, 0, 63, 0, 0x3f, 0xff, 0xd9
  ]);
}

export function drawsSample(image) {
  if (image.width !== SAMPLE_SIZE || image.height !== SAMPLE_SIZE) return false;
  const canvas = document.createElement('canvas');
  canvas.width = SAMPLE_SIZE;
  canvas.height = SAMPLE_SIZE;
  const context = canvas.getContext('2d', { willReadFrequently: true });
  context.drawImage(image, 0, 0);
  const [red, green, blue, alpha] = context.getImageData(4, 4, 1, 1).data;
  return alpha === 255 && [red, green, blue].every(value => Math.abs(value - SAMPLE_GRAY) < 8);
}

export const decodeBitmap = bytes => createImageBitmap(new Blob([bytes], { type: 'image/jpeg' }));

async function decodeElement(bytes) {
  const url = URL.createObjectURL(new Blob([bytes], { type: 'image/jpeg' }));
  try {
    const image = new Image();
    image.src = url;
    await image.decode();
    return image;
  } finally {
    URL.revokeObjectURL(url);
  }
}

export const decodeHere = bytes => typeof createImageBitmap === 'function' ? decodeBitmap(bytes).catch(() => decodeElement(bytes)) : decodeElement(bytes);
