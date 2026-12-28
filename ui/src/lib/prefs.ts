// UI-24: the UI's remembered choices (page sizes, sorts, tabs, the player's queue…) follow the signed-in user to any browser. Pages
// keep using localStorage; this mirrors the `rn-huntarr.*` keys to the server: pulled into localStorage before the app starts (and
// after a sign-in), and each change pushed in batches. A few stay with the device.
import { ApiError, put } from './api';

const PREFIX = 'rn-huntarr.';
const USER_KEY = 'rn-huntarr.prefs-user'; // whose prefs this browser holds
// The keys changed here that the server hasn't taken yet. Kept in the browser, so a reload sends them instead of putting the server's
// older value back.
const UNSAVED_KEY = 'rn-huntarr.prefs-unsaved';
const DEVICE = new Set([USER_KEY, UNSAVED_KEY, 'rn-huntarr.volume', 'rn-huntarr.traceless', 'rn-huntarr.sound', 'rn-huntarr.text-size', 'rn-huntarr.night', 'rn-huntarr.subtitles-size', 'rn-huntarr.sidebar.apps-collapsed', 'rn-huntarr.mini-lyrics', 'rn-huntarr.download-alerts', 'rn-huntarr.remote', 'rn-huntarr.music-quality', 'rn-huntarr.watch-height']);
const personal = (key: string) => key.startsWith(PREFIX) && !DEVICE.has(key);
export const syncs = (key: string) => personal(key) && !key.endsWith('.results'); // Prowlarr's cached results: too big

const proto = Storage.prototype;
const setItem = proto.setItem;
const removeItem = proto.removeItem;
const keys = () => Array.from({ length: localStorage.length }, (_, i) => localStorage.key(i)!).filter(personal);

let owner: string | null = null; // whose prefs this page works with
/** False too once another tab has brought in another account's: this page's changes must not reach those. */
export const prefsPulled = () => owner !== null && localStorage.getItem(USER_KEY) === owner;
/** Signed out: stop pushing; the next sign-in pulls (maybe another user's) again. */
export function forgetPrefs() {
  owner = null;
}
function unsaved(): string[] {
  try {
    const list = JSON.parse(localStorage.getItem(UNSAVED_KEY) ?? '[]');
    return Array.isArray(list) ? list.filter((k) => typeof k === 'string' && syncs(k)) : [];
  } catch {
    return [];
  }
}
const setUnsaved = (list: string[]) => setItem.call(localStorage, UNSAVED_KEY, JSON.stringify(list));

const refused = new Set<string>(); // values the server won't take (too big): not sent again until they change
let timer: ReturnType<typeof setTimeout> | null = null;
const later = (ms: number) => (timer ??= setTimeout(savePrefs, ms));

function queue(key: string) {
  refused.delete(key);
  const list = unsaved();
  if (!list.includes(key)) setUnsaved([...list, key]);
  later(15_000); // the player saves its position every few seconds: send at most every 15
}

const valuesOf = (list: string[]) => Object.fromEntries(list.map((k) => [k, localStorage.getItem(k)]));
/** The server has these values: they're saved, unless they changed again meanwhile. */
const done = (sent: Record<string, string | null>) => setUnsaved(unsaved().filter((k) => !(k in sent) || localStorage.getItem(k) !== sent[k]));

/** Saves these keys. When the server refuses the lot, one at a time, so one bad value doesn't hold up the others. */
async function send(list: string[]) {
  const batch = valuesOf(list);
  try {
    await put('/api/prefs', batch);
    if (prefsPulled()) done(batch);
  } catch (e) {
    if (!(e instanceof ApiError && (e.status === 400 || e.status === 413))) throw e;
    if (list.length === 1) refused.add(list[0]);
    else for (const k of list) await send([k]);
  }
}

let sending = false;
/** Sends the changes the server doesn't have yet. */
export async function savePrefs() {
  if (timer) clearTimeout(timer);
  timer = null;
  if (!prefsPulled()) return; // signed out: they wait for this user's next sign-in here
  if (sending) return void later(1000);
  const list = unsaved().filter((k) => !refused.has(k));
  if (!list.length) return;
  sending = true;
  try {
    await send(list.slice(0, 50));
    if (list.length > 50) later(1000);
  } catch {
    later(60_000); // RnHuntarr is out of reach: try again
  } finally {
    sending = false;
  }
}

proto.setItem = function (this: Storage, key: string, value: string) {
  const changed = this === localStorage && prefsPulled() && syncs(key) && this.getItem(key) !== String(value);
  setItem.call(this, key, value);
  if (changed) queue(key);
};
proto.removeItem = function (this: Storage, key: string) {
  const changed = this === localStorage && prefsPulled() && syncs(key) && this.getItem(key) !== null;
  removeItem.call(this, key);
  if (changed) queue(key);
};

// Leaving the page: send what's waiting (keepalive lets the request finish after the page is gone). The browser takes at most 64 KB
// that way; what doesn't fit stays unsaved and goes with the next visit. What is sent counts as saved: no answer can come any more.
addEventListener('pagehide', () => {
  if (!prefsPulled()) return;
  const batch: Record<string, string | null> = {};
  let size = 0;
  for (const [k, v] of Object.entries(valuesOf(unsaved().filter((k) => !refused.has(k))))) {
    const bytes = new TextEncoder().encode(JSON.stringify({ [k]: v })).length;
    if (size + bytes > 60_000 || Object.keys(batch).length === 50) continue;
    batch[k] = v;
    size += bytes;
  }
  if (!size) return;
  done(batch);
  const csrf = decodeURIComponent(document.cookie.match(/(?:^|;\s*)XSRF-TOKEN=([^;]*)/)?.[1] ?? '');
  fetch('/api/prefs', { method: 'PUT', keepalive: true, credentials: 'same-origin',
    headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': csrf }, body: JSON.stringify(batch) }).catch(() => {});
});

/** QUEUE-26: brings in just these, on a page that is open already. False: nothing came, or this browser's own changes to them go first. */
export async function pullSome(keys: string[]): Promise<boolean> {
  if (!prefsPulled()) return false;
  if (keys.some((k) => unsaved().includes(k))) return void savePrefs(), false;
  const r = await fetch(`/api/prefs?only=${keys.join(',')}`, { headers: { Accept: 'application/json' }, credentials: 'same-origin' });
  if (!r.ok) return false;
  const { user, prefs } = (await r.json()) as { user: number; prefs: Record<string, string> };
  if (String(user) !== owner || !prefsPulled() || keys.some((k) => unsaved().includes(k))) return false; // changed here meanwhile
  for (const k of keys) if (k in prefs) setItem.call(localStorage, k, prefs[k]);
  return true;
}

/** Loads the user's prefs into localStorage. True when that changed anything (the page then reloads to read them). False when
 *  not signed in yet. A change made here that the server doesn't have yet stays, and is sent. Another user's prefs left in this browser are cleared; a user with none saved yet takes this browser's. */
export async function pullPrefs(): Promise<boolean> {
  const r = await fetch('/api/prefs', { headers: { Accept: 'application/json' }, credentials: 'same-origin' });
  if (!r.ok) return false;
  const { user, prefs } = (await r.json()) as { user: number; prefs: Record<string, string> };
  const before = localStorage.getItem(USER_KEY);
  let changed = false;
  if (before !== null && before !== String(user)) {
    setUnsaved([]);
    for (const k of keys()) {
      if (k in prefs) continue;
      removeItem.call(localStorage, k);
      changed = true;
    }
  }
  const mine = new Set(unsaved());
  for (const [k, v] of Object.entries(prefs)) {
    if (!syncs(k) || mine.has(k) || localStorage.getItem(k) === v) continue;
    setItem.call(localStorage, k, v);
    changed = true;
  }
  setItem.call(localStorage, USER_KEY, String(user));
  owner = String(user);
  if (!Object.keys(prefs).length && (before === null || before === String(user))) {
    for (const k of keys().filter(syncs)) queue(k); // first time: this browser's choices become the user's
  }
  void savePrefs();
  return changed;
}
