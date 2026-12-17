const KEY = 'remotedesk.v1';
const MAX_RECENT = 20;

const defaults = {
  machines: [],
  shortcuts: [],
  prefs: {
    mode: 'control',
    touchMode: 'direct',
    dragPans: false,
    doubleTapZoom: false,
    mouseRow: null,
    showCursor: true,
    autoHide: true,
    holdWords: false,
    quality: null,
    fps: null,
    scale: null,
    grayscale: false,
    clipboardSync: false
  },
  seen: {}
};

const text = (value, max) => typeof value === 'string' ? value.slice(0, max) : '';

function cleanMachine(entry) {
  if (!entry || !/^\d{9}$/.test(entry.id ?? '')) return null;
  return {
    id: entry.id,
    name: text(entry.name, 60),
    host: text(entry.host, 80),
    password: typeof entry.password === 'string' && entry.password ? entry.password.slice(0, 200) : null,
    saved: entry.saved === true,
    usedAt: Number.isFinite(entry.usedAt) ? entry.usedAt : 0,
    mode: entry.mode === 'view' ? 'view' : 'control'
  };
}

function cleanShortcut(entry) {
  if (!entry || !Array.isArray(entry.keys)) return null;
  const keys = entry.keys.filter(key => Number.isInteger(key) && key > 0 && key < 255).slice(0, 6);
  return keys.length ? { label: text(entry.label, 40), keys } : null;
}

export class Store {
  #backend;
  #data;

  constructor(backend = null) {
    this.#backend = backend ?? openBackend();
    this.#data = this.#read();
    window.addEventListener?.('storage', event => {
      if (event.key === KEY) this.#data = this.#read();
    });
  }

  #read() {
    let raw = null;
    try {
      raw = JSON.parse(this.#backend.getItem(KEY) ?? 'null');
    } catch {
      raw = null;
    }
    const prefs = { ...defaults.prefs };
    for (const key of Object.keys(prefs)) {
      const value = raw?.prefs?.[key];
      if (value !== undefined && (prefs[key] === null || typeof value === typeof prefs[key])) prefs[key] = value;
    }
    const seen = new Map();
    for (const entry of Array.isArray(raw?.machines) ? raw.machines.map(cleanMachine) : []) if (entry && !seen.has(entry.id)) seen.set(entry.id, entry);
    return {
      machines: [...seen.values()],
      shortcuts: (Array.isArray(raw?.shortcuts) ? raw.shortcuts : []).map(cleanShortcut).filter(Boolean),
      prefs,
      seen: raw?.seen && typeof raw.seen === 'object' ? { ...raw.seen } : {}
    };
  }

  #write() {
    try {
      this.#backend.setItem(KEY, JSON.stringify(this.#data));
      return true;
    } catch {
      return false;
    }
  }

  get prefs() {
    return this.#data.prefs;
  }

  setPrefs(partial) {
    Object.assign(this.#data.prefs, partial);
    this.#write();
  }

  hasSeen(name) {
    return this.#data.seen[name] === true;
  }

  markSeen(name) {
    if (this.hasSeen(name)) return;
    this.#data.seen[name] = true;
    this.#write();
  }

  get saved() {
    return this.#data.machines.filter(m => m.saved).sort((a, b) => (a.name || a.host || a.id).localeCompare(b.name || b.host || b.id, 'vi'));
  }

  get recent() {
    return this.#data.machines.filter(m => m.usedAt > 0).sort((a, b) => b.usedAt - a.usedAt).slice(0, MAX_RECENT);
  }

  find(id) {
    return this.#data.machines.find(m => m.id === id) ?? null;
  }

  update(id, partial) {
    const merged = cleanMachine({ ...(this.find(id) ?? { id }), ...partial, id });
    if (!merged) return null;
    this.#data.machines = this.#data.machines.filter(m => m.id !== id);
    if (merged.saved || merged.usedAt > 0) this.#data.machines.push(merged);
    if (!merged.saved) {
      const keep = new Set(this.recent.map(m => m.id));
      this.#data.machines = this.#data.machines.filter(m => m.saved || keep.has(m.id));
    }
    this.#write();
    return merged;
  }

  recordUse(id, { host, mode, password, remember }) {
    const known = this.find(id);
    return this.update(id, {
      host: host || known?.host || '',
      name: known?.name || host || '',
      usedAt: Date.now(),
      mode,
      password: remember ? password : null,
      saved: Boolean(known?.saved || remember)
    });
  }

  removeSaved(id) {
    return this.update(id, { saved: false, password: null });
  }

  removeRecent(id) {
    const known = this.find(id);
    if (!known) return null;
    return this.update(id, { usedAt: 0, ...(known.saved ? {} : { password: null }) });
  }

  clearRecent() {
    for (const entry of this.recent) this.removeRecent(entry.id);
  }

  get shortcuts() {
    return [...this.#data.shortcuts];
  }

  addShortcut(label, keys) {
    const entry = cleanShortcut({ label, keys });
    if (!entry) return null;
    this.#data.shortcuts.push(entry);
    this.#write();
    return entry;
  }

  removeShortcut(index) {
    this.#data.shortcuts.splice(index, 1);
    this.#write();
  }
}

function openBackend() {
  try {
    const storage = window.localStorage;
    const probe = KEY + '.probe';
    storage.setItem(probe, '1');
    storage.removeItem(probe);
    return storage;
  } catch {
    const memory = new Map();
    return { getItem: key => memory.get(key) ?? null, setItem: (key, value) => memory.set(key, value) };
  }
}

export const machineTitle = (machine, formatId) => machine.name || machine.host || formatId(machine.id);
