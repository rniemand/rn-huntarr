// PLAY-42: songs kept on this device, in the browser's own storage, so they play while RnHuntarr is out of reach. sw.js serves them.
import { entry, type QueueItem } from './player.svelte';
import { session } from './session.svelte';

export type SavedSong = Omit<QueueItem, 'key'> & { size: number };
const SONGS = 'rnh-songs'; // as in sw.js
const SHELL = 'rnh-shell';
// Not named rn-huntarr.*: what is on this device is not the account's on another one, and stays when another account signs in here.
const listKey = 'rnh-offline';
const userKey = 'rnh-offline-user';

export const canSave = typeof isSecureContext !== 'undefined' && isSecureContext && 'caches' in globalThis && 'serviceWorker' in navigator;
type Lists = Record<string, SavedSong[]>;
const read = (): Lists => { try { return JSON.parse(localStorage.getItem(listKey) ?? '{}') ?? {}; } catch { return {}; } };
export const offline = $state<{ lists: Lists; busy: { done: number; of: number } | null }>({ lists: read(), busy: null });
/** Whose songs: whoever is signed in, or was last; nobody after signing out. */
const who = () => session.username ?? (session.ready ? '' : localStorage.getItem(userKey)) ?? '';
export const rememberUser = (name: string | null) => (name ? localStorage.setItem(userKey, name) : localStorage.removeItem(userKey));
export const savedSongs = () => offline.lists[who()] ?? [];

type Song = Pick<QueueItem, 'instanceId' | 'trackFileId'>;
const pathOf = (s: Song) => `/api/instances/${s.instanceId}/trackfiles/${s.trackFileId}/stream`;
const same = (a: Song) => (b: Song) => a.instanceId === b.instanceId && a.trackFileId === b.trackFileId;
export const isSaved = (s: Song) => savedSongs().some(same(s));
/** ?saved: sw.js answers it, with what is on this device. A cover may have a query of its own. */
export const streamOf = (s: Song) => pathOf(s) + (canSave && isSaved(s) ? '?saved' : '');
const coverPath = (cover: string) => new URL(cover, location.href).pathname;
export const toEntry = ({ size: _, ...s }: SavedSong) => entry({ ...s, cover: s.cover && `${coverPath(s.cover)}?saved` });
export const sizeText = (bytes: number) => (bytes >= 1e9 ? `${(bytes / 1e9).toFixed(1)} GB` : `${Math.max(1, Math.round(bytes / 1e6))} MB`);

function change(run: (lists: Lists) => void) {
  const lists = read(); // another tab may have changed it
  run(lists);
  localStorage.setItem(listKey, JSON.stringify(lists));
  offline.lists = lists;
}

/** The app itself: its page, scripts and styles; hls.js only plays video. What an older build left goes. */
export async function keepApp() {
  if (!canSave || !savedSongs().length) return;
  const { files } = (await (await fetch('/offline.json', { cache: 'no-store' })).json()) as { files: string[] };
  const cache = await caches.open(SHELL);
  const had = new Set((await cache.keys()).map((r) => new URL(r.url).pathname));
  await cache.addAll(files.filter((f) => !had.has(f) || !f.startsWith('/assets/')));
  await Promise.all([...had].filter((f) => !files.includes(f)).map((f) => cache.delete(f)));
}

let stopped = false;
export const stopSaving = () => (stopped = true);
/** One at a time; what is there already is passed over. The number saved. */
export async function saveSongs(items: QueueItem[]): Promise<number> {
  if (offline.busy) throw new Error('Songs are being saved already. Wait until that is done.');
  const user = who();
  const songs = items.filter((s, i) => s.trackFileId > 0 && !isSaved(s) && items.findIndex(same(s)) === i);
  if (!songs.length) return 0;
  [offline.busy, stopped] = [{ done: 0, of: songs.length }, false];
  let done = 0;
  try {
    await navigator.serviceWorker.register('/sw.js').catch(() => { throw new Error("This browser doesn't let RnHuntarr keep songs."); });
    void navigator.storage?.persist?.().catch(() => {}); // else the browser may throw them away when the disk fills up
    const cache = await caches.open(SONGS);
    for (const { key: _, ...song } of songs) {
      if (stopped) break;
      const res = await fetch(pathOf(song), { credentials: 'same-origin' });
      if (!res.ok) throw new Error((await res.json().catch(() => null))?.error ?? `${song.title} can't be read (${res.status}).`);
      const file = await res.blob();
      await cache.put(pathOf(song), new Response(file, { headers: { 'Content-Type': res.headers.get('Content-Type') ?? file.type } }));
      if (song.cover) await cache.add(coverPath(song.cover)).catch(() => {}); // a song without its cover still plays
      change((l) => (l[user] ??= []).push({ ...song, size: file.size }));
      offline.busy = { done: ++done, of: songs.length };
    }
    await keepApp();
    return done;
  } catch (e) {
    if (e instanceof DOMException && e.name === 'QuotaExceededError') throw new Error(`This device has no room for more. ${done} of ${songs.length} songs were saved.`);
    if (e instanceof TypeError) throw new Error(`Can't reach RnHuntarr. ${done} of ${songs.length} songs were saved.`);
    throw e;
  } finally {
    offline.busy = null;
  }
}

/** Another account's list may have the same song: then the file stays. */
export async function removeSongs(songs: Song[]) {
  const user = who();
  change((l) => {
    l[user] = (l[user] ?? []).filter((s) => !songs.some(same(s)));
    if (!l[user].length) delete l[user];
  });
  const left = Object.values(offline.lists).flat();
  const cache = await caches.open(SONGS);
  const kept = new Set(left.flatMap((s) => [pathOf(s), s.cover ? coverPath(s.cover) : '']));
  for (const r of await cache.keys()) if (!kept.has(new URL(r.url).pathname)) await cache.delete(r);
  if (!left.length) await caches.delete(SHELL);
}
