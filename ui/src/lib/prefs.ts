// UI-24: the UI's remembered choices (page sizes, sorts, tabs, the player's queue…) follow the signed-in user to any browser. Pages
// keep using localStorage; this mirrors the `rn-huntarr.*` keys to the server: pulled into localStorage before the app starts (and
// after a sign-in), and each change pushed in batches. A few stay with the device.
import { put } from './api';

const PREFIX = 'rn-huntarr.';
const USER_KEY = 'rn-huntarr.prefs-user'; // whose prefs this browser holds
const DEVICE = new Set([USER_KEY, 'rn-huntarr.volume', 'rn-huntarr.sidebar.apps-collapsed', 'rn-huntarr.mini-lyrics', 'rn-huntarr.download-alerts']);
export const syncs = (key: string) => key.startsWith(PREFIX) && !DEVICE.has(key) && !key.endsWith('.results'); // Prowlarr's cached results: too big

const proto = Storage.prototype;
const setItem = proto.setItem;
const removeItem = proto.removeItem;
const keys = () => Array.from({ length: localStorage.length }, (_, i) => localStorage.key(i)!).filter(syncs);

let pulled = false;
export const prefsPulled = () => pulled;
/** Signed out: stop pushing; the next sign-in pulls (maybe another user's) again. */
export function forgetPrefs() {
  pulled = false;
}
const pending = new Map<string, string | null>();
let timer: ReturnType<typeof setTimeout> | null = null;

function queue(key: string, value: string | null) {
  pending.set(key, value);
  timer ??= setTimeout(flush, 15_000); // the player saves its position every few seconds: send at most every 15
}

function take() {
  if (timer) clearTimeout(timer);
  timer = null;
  const batch = Object.fromEntries([...pending].slice(0, 50));
  for (const k of Object.keys(batch)) pending.delete(k);
  if (pending.size) timer = setTimeout(flush, 1000);
  return batch;
}

async function flush() {
  const batch = take();
  if (Object.keys(batch).length) await put('/api/prefs', batch).catch(() => {}); // shortcut: a failed save is dropped, not retried; fine for UI prefs
}

proto.setItem = function (this: Storage, key: string, value: string) {
  const changed = this === localStorage && pulled && syncs(key) && this.getItem(key) !== String(value);
  setItem.call(this, key, value);
  if (changed) queue(key, String(value));
};
proto.removeItem = function (this: Storage, key: string) {
  const changed = this === localStorage && pulled && syncs(key) && this.getItem(key) !== null;
  removeItem.call(this, key);
  if (changed) queue(key, null);
};

// Leaving the page: send what's waiting (keepalive lets the request finish after the page is gone).
addEventListener('pagehide', () => {
  const batch = take();
  if (!Object.keys(batch).length) return;
  const csrf = decodeURIComponent(document.cookie.match(/(?:^|;\s*)XSRF-TOKEN=([^;]*)/)?.[1] ?? '');
  fetch('/api/prefs', { method: 'PUT', keepalive: true, credentials: 'same-origin',
    headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': csrf }, body: JSON.stringify(batch) }).catch(() => {});
});

/** Loads the user's prefs into localStorage. True when that changed anything (the page then reloads to read them). False when
 *  not signed in yet. Another user's prefs left in this browser are cleared; a user with none saved yet takes this browser's. */
export async function pullPrefs(): Promise<boolean> {
  const r = await fetch('/api/prefs', { headers: { Accept: 'application/json' }, credentials: 'same-origin' });
  if (!r.ok) return false;
  const { user, prefs } = (await r.json()) as { user: number; prefs: Record<string, string> };
  const before = localStorage.getItem(USER_KEY);
  let changed = false;
  if (before !== null && before !== String(user)) {
    for (const k of keys()) {
      if (k in prefs) continue;
      removeItem.call(localStorage, k);
      changed = true;
    }
  }
  for (const [k, v] of Object.entries(prefs)) {
    if (!syncs(k) || localStorage.getItem(k) === v) continue;
    setItem.call(localStorage, k, v);
    changed = true;
  }
  setItem.call(localStorage, USER_KEY, String(user));
  pulled = true;
  if (!Object.keys(prefs).length && (before === null || before === String(user))) {
    for (const k of keys()) queue(k, localStorage.getItem(k)); // first time: this browser's choices become the user's
    void flush();
  }
  return changed;
}
