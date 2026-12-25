// PLAY-42: songs kept on this device, in the browser's own storage, so they play while RnHuntarr is out of reach. sw.js serves them.
import { ApiError, get } from './api';
import { entry, type QueueItem } from './player.svelte';
import { LIGHT, lighter, onMobile, savesLighter } from './quality.svelte';
import { toItem, type SavedTrack } from './savedTracks';
import { session } from './session.svelte';

export type SavedSong = Omit<QueueItem, 'key'> & { size: number };
const SONGS = 'rnh-songs'; // as in sw.js
const SHELL = 'rnh-shell';
// Not named rn-huntarr.*: what is on this device is not the account's on another one, and stays when another account signs in here.
const listKey = 'rnh-offline';
/** MEDIA-75: the videos here (savedVideos.svelte.ts); they need the app as well. */
export const videosKey = 'rnh-offline-videos';
const hasVideos = () => localStorage.getItem(videosKey) !== null;
const userKey = 'rnh-offline-user';
const keptKey = 'rnh-offline-lists';

export const canSave = typeof isSecureContext !== 'undefined' && isSecureContext && 'caches' in globalThis && 'serviceWorker' in navigator;
type Lists = Record<string, SavedSong[]>;
const read = (): Lists => { try { return JSON.parse(localStorage.getItem(listKey) ?? '{}') ?? {}; } catch { return {}; } };
/** PLAY-44: a playlist (0: the liked songs) that stays up to date here. songs: those it brought, which go when they leave it; not: those taken off by hand, which stay away. */
export interface KeptList { id: number; name: string; songs: string[]; not?: string[]; at: string }
type Kept = Record<string, KeptList[]>;
const readKept = (): Kept => { try { return JSON.parse(localStorage.getItem(keptKey) ?? '{}') ?? {}; } catch { return {}; } };
export const offline = $state<{ lists: Lists; kept: Kept; busy: { done: number; of: number } | null; checking: boolean }>({ lists: read(), kept: readKept(), busy: null, checking: false });
/** Whose songs: whoever is signed in, or was last; nobody after signing out. */
export const who = () => session.username ?? (session.ready ? '' : localStorage.getItem(userKey)) ?? '';
export const rememberUser = (name: string | null) => (name ? localStorage.setItem(userKey, name) : localStorage.removeItem(userKey));
export const savedSongs = () => offline.lists[who()] ?? [];
export const keptLists = () => offline.kept[who()] ?? [];
export const isKept = (id: number) => keptLists().some((l) => l.id === id);

type Song = Pick<QueueItem, 'instanceId' | 'trackFileId'>;
const pathOf = (s: Song) => `/api/instances/${s.instanceId}/trackfiles/${s.trackFileId}/stream`;
const same = (a: Song) => (b: Song) => a.instanceId === b.instanceId && a.trackFileId === b.trackFileId;
export const isSaved = (s: Song) => savedSongs().some(same(s));
const keyOf = (s: Song) => `${s.instanceId}/${s.trackFileId}`;
/** ?saved: sw.js answers it, with what is on this device. A cover may have a query of its own. */
export const streamOf = (s: Song) => pathOf(s) + (canSave && isSaved(s) ? '?saved' : lighter() ? LIGHT : '');
const coverPath = (cover: string) => new URL(cover, location.href).pathname;
export const toEntry = ({ size: _, ...s }: SavedSong) => entry({ ...s, cover: s.cover && `${coverPath(s.cover)}?saved` });
export const sizeText = (bytes: number) => (bytes >= 1e9 ? `${(bytes / 1e9).toFixed(1)} GB` : `${Math.max(1, Math.round(bytes / 1e6))} MB`);

function change(run: (lists: Lists) => void) {
  const lists = read(); // another tab may have changed it
  run(lists);
  localStorage.setItem(listKey, JSON.stringify(lists));
  offline.lists = lists;
}
function changeKept(run: (lists: KeptList[]) => KeptList[]) {
  const [all, user] = [readKept(), who()];
  const lists = run(all[user] ?? []);
  if (lists.length) all[user] = lists;
  else delete all[user];
  localStorage.setItem(keptKey, JSON.stringify(all));
  offline.kept = all;
}

/** The app itself: its page, scripts and styles; hls.js only plays video. What an older build left goes. */
/** needed: something is about to be saved. */
export async function keepApp(needed = false) {
  if (!canSave) return;
  if (!needed && !Object.keys(read()).length && !hasVideos()) return void (await caches.delete(SHELL));
  const { files } = (await (await fetch('/offline.json', { cache: 'no-store' })).json()) as { files: string[] };
  const cache = await caches.open(SHELL);
  const had = new Set((await cache.keys()).map((r) => new URL(r.url).pathname));
  await cache.addAll(files.filter((f) => !had.has(f) || !f.startsWith('/assets/')));
  await Promise.all([...had].filter((f) => !files.includes(f)).map((f) => cache.delete(f)));
}

let stopped = false;
export const stopSaving = () => (stopped = true);
/** One at a time; what is there already is passed over. The number saved. */
export async function saveSongs(items: QueueItem[], list?: number): Promise<number> {
  if (offline.busy) throw new Error('Songs are being saved already. Wait until that is done.');
  const user = who();
  // chosen by themselves: from now on no playlist takes them along when they leave it
  if (list === undefined && keptLists().length) {
    const own = (key: string) => !items.some((s) => keyOf(s) === key);
    changeKept((l) => l.map((k) => ({ ...k, songs: k.songs.filter(own), not: k.not?.filter(own) })));
  }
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
      const res = await fetch(pathOf(song) + (savesLighter() ? LIGHT : ''), { credentials: 'same-origin' });
      if (!res.ok && list !== undefined && [404, 415].includes(res.status)) continue; // one that is lost doesn't keep the rest of a playlist away
      if (!res.ok) throw new Error((await res.json().catch(() => null))?.error ?? `${song.title} can't be read (${res.status}).`);
      const file = await res.blob();
      await cache.put(pathOf(song), new Response(file, { headers: { 'Content-Type': res.headers.get('Content-Type') ?? file.type } }));
      if (song.cover) await cache.add(coverPath(song.cover)).catch(() => {}); // a song without its cover still plays
      change((l) => (l[user] ??= []).push({ ...song, size: file.size }));
      if (list !== undefined) changeKept((l) => l.map((k) => (k.id === list ? { ...k, songs: [...k.songs, keyOf(song)] } : k)));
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

/** By hand: a playlist that is kept here doesn't bring them back. */
export async function removeSongs(songs: Song[]) {
  const keys = songs.map(keyOf);
  await takeOff(songs);
  if (keptLists().length) changeKept((l) => (savedSongs().length ? l.map((k) => ({ ...k, songs: k.songs.filter((s) => !keys.includes(s)), not: [...new Set([...(k.not ?? []), ...k.songs.filter((s) => keys.includes(s))])] })) : []));
}
/** Another account's list may have the same song: then the file stays. */
async function takeOff(songs: Song[]) {
  const user = who();
  change((l) => {
    l[user] = (l[user] ?? []).filter((s) => !songs.some(same(s)));
    if (!l[user].length) delete l[user];
  });
  const left = Object.values(offline.lists).flat();
  const cache = await caches.open(SONGS);
  const kept = new Set(left.flatMap((s) => [pathOf(s), s.cover ? coverPath(s.cover) : '']));
  for (const r of await cache.keys()) if (!kept.has(new URL(r.url).pathname)) await cache.delete(r);
  if (!left.length && !hasVideos()) await caches.delete(SHELL);
}

/** What leaves this device when a list no longer has it: what it brought, unless another list here did too. */
export const leaving = (list: KeptList, others: KeptList[], now: Set<string>) => list.songs.filter((k) => !now.has(k) && !others.some((o) => o.id !== list.id && o.songs.includes(k)));
const removeKeys = (keys: string[]) => takeOff(savedSongs().filter((s) => keys.includes(keyOf(s))));

/** PLAY-44: its songs as they are now. null: the playlist is gone; whole: every library in it answered. */
async function songsOf(id: number): Promise<{ name: string; items: QueueItem[]; whole: boolean } | null> {
  try {
    const read = await get<{ name?: string; tracks: SavedTrack[]; errors: string[] }>(id ? `/api/saved-queues/${id}` : '/api/likes/tracks');
    return { name: read.name ?? 'Liked songs', items: read.tracks.filter((t) => t.track_file_id > 0).map(toItem), whole: !read.errors.length };
  } catch (e) {
    if (e instanceof ApiError && e.status === 404) return null;
    throw e;
  }
}
/** Keeps a playlist on this device, or brings one that is up to date. The number of songs saved. */
export async function keepList(id: number): Promise<number> {
  if (offline.busy) throw new Error('Songs are being saved already. Wait until that is done.');
  stopped = false;
  const now = await songsOf(id);
  if (!now) {
    changeKept((l) => l.filter((k) => k.id !== id)); // its songs stay: they were chosen, and whoever deleted it may be someone else
    return 0;
  }
  const keys = new Set(now.items.map(keyOf));
  changeKept((l) => {
    // another list's song in this one is brought by both; one that was here by itself stays its own
    const shared = l.flatMap((k) => (k.id === id ? [] : k.songs)).filter((k) => keys.has(k));
    const was = l.find((k) => k.id === id);
    const list = { ...was, id, name: now.name, songs: [...new Set([...(was?.songs ?? []), ...shared])], at: was?.at ?? '' };
    return was ? l.map((k) => (k.id === id ? list : k)) : [...l, list];
  });
  const list = keptLists().find((k) => k.id === id)!;
  if (now.whole) {
    const gone = leaving(list, keptLists(), keys);
    if (gone.length) await removeKeys(gone);
    changeKept((l) => l.map((k) => (k.id === id ? { ...k, songs: k.songs.filter((s) => keys.has(s)) } : k)));
  }
  const saved = await saveSongs(now.items.filter((s) => !list.not?.includes(keyOf(s))), id);
  if (!stopped) changeKept((l) => l.map((k) => (k.id === id ? { ...k, at: new Date().toISOString() } : k)));
  return saved;
}
/** The list and what it brought. */
export async function dropList(id: number) {
  const list = keptLists().find((k) => k.id === id);
  if (!list) return;
  const gone = leaving(list, keptLists(), new Set());
  changeKept((l) => l.filter((k) => k.id !== id));
  await removeKeys(gone);
}
let checked = 0;
/** PLAY-44: the kept playlists as they are now: when the app opens or is back, at most once an hour. Not by itself on mobile data. */
export async function catchUp(asked = false): Promise<number> {
  if (!canSave || !keptLists().length || offline.busy || offline.checking || (!asked && (onMobile() || Date.now() - checked < 3_600_000))) return 0;
  const run = async () => {
    [offline.checking, checked] = [true, Date.now()];
    let saved = 0;
    stopped = false;
    try {
      for (const { id } of keptLists()) {
        saved += await keepList(id);
        if (stopped) break;
      }
    } catch (e) {
      checked = 0; // again as soon as RnHuntarr is back
      throw e;
    } finally {
      offline.checking = false;
    }
    return saved;
  };
  return navigator.locks ? navigator.locks.request('rnh-offline', { ifAvailable: true }, (lock) => (lock ? run() : 0)) : run(); // one tab
}
