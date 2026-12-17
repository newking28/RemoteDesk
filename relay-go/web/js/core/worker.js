import './aes.js';
import './channel.js';
import './frames.js';
import './inflate.js';
import './messages.js';
import './sha256.js';
import './spake2.js';
import './wire.js';
import { Engine } from './engine.js';
import { decodeBitmap, sampleJpeg } from './images.js';

const send = (message, transfer = []) => self.postMessage(message, transfer);
let bitmaps = decodeBitmap(sampleJpeg()).then(image => {
  send({ type: 'ready', image }, [image]);
  return true;
}).catch(() => {
  send({ type: 'ready', image: null });
  return false;
});
const decodeJpeg = async bytes => await bitmaps ? decodeBitmap(bytes) : { encoded: bytes.slice() };
const createEngine = run => new Engine(decodeJpeg, (message, transfer) => send({ ...message, run }, transfer));
let engine = createEngine(0);

self.addEventListener('message', ({ data }) => {
  if (data.type === 'bitmaps') {
    bitmaps = data.enabled;
  } else if (data.type === 'reset') {
    engine.handle({ type: 'stop' });
    engine = createEngine(data.run);
  } else {
    engine.handle(data);
  }
});
