import { checkSupport, formatId } from '../core/index.js';
import { ConnectScreen } from './connect.js';
import { el } from './dom.js';
import { shorten } from './format.js';
import { icon } from './icons.js';
import { Overlays, Toasts } from './overlay.js';
import { Viewport, deviceName } from './platform.js';
import { SessionScreen } from './session.js';
import { Store, machineTitle } from './store.js';

const COLORS = { connect: '#0078d4', session: '#1e2026' };

const app = document.getElementById('app');
const root = document.documentElement;

function paint(screen) {
  root.dataset.screen = screen;
  document.querySelector('meta[name=theme-color]')?.setAttribute('content', COLORS[screen]);
}

function refuse(message) {
  app.replaceChildren(el('div', { class: 'refused' }, icon('alert'), el('h1', { text: 'Chưa dùng được RemoteDesk' }), el('p', { text: message })));
}

function start() {
  const viewport = new Viewport(app);
  const store = new Store();
  const toasts = new Toasts();
  const overlays = new Overlays(app);
  let busy = false;

  const session = new SessionScreen({
    store,
    viewport,
    toasts,
    overlays,
    onExit: ({ request, reason }) => {
      paint('connect');
      connect.show({ request, error: reason });
    }
  });

  const connect = new ConnectScreen({
    store,
    toasts,
    overlays,
    onConnect: async request => {
      if (busy) return;
      busy = true;
      const progress = connect.progress(request, () => session.cancel());
      try {
        const info = await session.connect({ ...request, viewerName: deviceName() }, update => progress.update(update));
        const machine = store.recordUse(request.id, { host: shorten(info.hostName, 60), mode: request.mode, password: request.password, remember: request.remember });
        session.request.name = machineTitle(machine, formatId);
        progress.close();
        connect.hide();
        paint('session');
        session.enter();
        if (request.remember) navigator.storage?.persist?.().catch(() => {});
      } catch (error) {
        progress.close();
        if (error.code !== 'cancelled') connect.fail(request, error);
      } finally {
        busy = false;
      }
    }
  });

  for (const type of ['gesturestart', 'gesturechange', 'gestureend']) document.addEventListener(type, event => event.preventDefault(), { passive: false });
  document.addEventListener('touchmove', event => {
    if (event.cancelable && event.touches.length > 1) event.preventDefault();
  }, { passive: false });

  app.replaceChildren(connect.node, session.node, overlays.node, toasts.node);
  paint('connect');
  connect.show();
}

const unsupported = checkSupport();
if (unsupported) refuse(unsupported.message);
else start();
root.classList.add('ready');
