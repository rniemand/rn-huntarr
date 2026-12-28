// MEDIA-75: videos kept on this device, in the browser's own storage, so they play while RnHuntarr is out of reach. In parts, so a save that breaks off goes on where it was; sw.js puts them together.
import { api, ApiError, get } from './api';
import { unanswered } from './connection.svelte';
import { canSave, keepApp, videosKey, who } from './offline.svelte';
import type { PhoneVideo } from './phoneVideos.svelte';

export interface SavedSubtitle { language: string | null; label: string; forced: boolean; sdh: boolean }
export interface SavedVideo { id: number; file: string; instance: string; item: number; title: string; url: string; height: number; size: number;
  /** Parts here; all of them: it plays. */ done: number; subtitles: SavedSubtitle[]; /** its subtitles couldn't be read */ bare?: boolean;
  /** MEDIA-76: `instance/series`: a show that keeps its next episodes here brought it, and takes it away again */ kept?: string;
  place: number; duration: number; watched: boolean; /** when it was over, until RnHuntarr knows */ over?: string | null; /** when the place was reached */ at: string | null; /** RnHuntarr knows the place */ told: boolean }

const VIDEOS = 'rnh-videos'; // as in sw.js
export const PART = 8 * 1024 * 1024;
const WATCHED = 0.9; // as on the server (WATCH-06)
const ROOM = 100e6; // for the app itself and what else a page keeps
type Lists = Record<string, SavedVideo[]>;
const read = (): Lists => { try { return JSON.parse(localStorage.getItem(videosKey) ?? '{}') ?? {}; } catch { return {}; } };

export const videos = $state<{ lists: Lists; saving: number | null; error: string; playing: number | null }>({ lists: read(), saving: null, error: '', playing: null });
export const savedVideos = () => videos.lists[who()] ?? [];
export const partsOf = (v: Pick<SavedVideo, 'size'>) => Math.ceil(v.size / PART);
export const isWhole = (v: SavedVideo) => v.done >= partsOf(v);
/** "Show S02E04-E05 · Name": the season and its first and last episode; null: not an episode. */
function episodeOf(title: string) {
  const m = / S(\d+)((?:-?E\d+)+)(?: · |$)/.exec(title);
  if (!m) return null;
  const numbers = [...m[2].matchAll(/\d+/g)].map(Number);
  return { season: Number(m[1]), first: numbers[0], last: numbers.at(-1)! };
}
/** MEDIA-81: the show's next episode on this device. follows: none is missing in between, as far as can be told from here. */
export function nextSaved(list: SavedVideo[], v: SavedVideo): { video: SavedVideo; follows: boolean } | null {
  const now = episodeOf(v.title);
  if (!now) return null;
  const later = list.flatMap((o) => { const e = o.url === v.url && isWhole(o) ? episodeOf(o.title) : null; return e && (e.season > now.season || (e.season === now.season && e.first > now.last)) ? [{ video: o, e }] : []; })
    .sort((a, b) => a.e.season - b.e.season || a.e.first - b.e.first)[0];
  return later ? { video: later.video, follows: later.e.season === now.season && later.e.first === now.last + 1 } : null;
}
export const savedAs = (id: number) => savedVideos().find((v) => v.id === id);

function change(user: string, run: (list: SavedVideo[]) => SavedVideo[]) {
  const lists = read(); // another tab may have changed it
  lists[user] = run(lists[user] ?? []);
  if (!lists[user].length) delete lists[user];
  if (Object.keys(lists).length) localStorage.setItem(videosKey, JSON.stringify(lists));
  else localStorage.removeItem(videosKey);
  videos.lists = lists;
}
const update = (user: string, id: number, to: Partial<SavedVideo>) => change(user, (l) => l.map((v) => (v.id === id ? { ...v, ...to } : v)));

let stop: AbortController | null = null;
export const stopVideos = () => stop?.abort();

/** Adds them to what is to be saved here, and saves until nothing is left. */
export async function saveVideos(list: PhoneVideo[] = [], kept?: string) {
  if (!canSave) throw new Error("This browser doesn't let RnHuntarr keep videos.");
  if (videos.saving === null) await navigator.serviceWorker.register('/sw.js').catch((e) => { throw new Error(e instanceof TypeError && !navigator.onLine ? "Can't reach RnHuntarr." : "This browser doesn't let RnHuntarr keep videos."); });
  const user = who();
  const fresh = list.filter((v) => v.file && !savedAs(v.id));
  const free = await navigator.storage?.estimate?.().catch(() => null);
  const needed = [...fresh.map((v) => v.size), ...savedVideos().map((v) => v.size - Math.min(v.size, v.done * PART))].reduce((a, b) => a + b, 0);
  if (free?.quota && free.quota - (free.usage ?? 0) < needed + ROOM) throw new Error('This device has too little room for that.');
  change(user, (l) => [...l, ...fresh.map((v) => ({ id: v.id, file: v.file!, instance: v.instance_id, item: v.item_id, title: v.title, url: v.url, height: v.height, size: v.size, done: 0, subtitles: [],
    place: 0, duration: 0, watched: false, at: null, told: true, ...(kept && { kept }) }))]);
  if (videos.saving !== null) return; // what saves now goes on with these
  const run = () => saveAll(user);
  if (!navigator.locks) return run();
  await navigator.locks.request('rnh-videos', { ifAvailable: true }, (lock) => { if (!lock) throw new Error('Another window of RnHuntarr is saving videos already.'); return run(); });
}

async function saveAll(user: string) {
  stop = new AbortController();
  const { signal } = stop;
  videos.error = '';
  let awake: WakeLockSentinel | null = null;
  const wake = async () => { awake = await navigator.wakeLock?.request('screen').catch(() => null) ?? null; }; // a phone that sleeps stops it
  const again = () => { if (!document.hidden) void wake(); };
  document.addEventListener('visibilitychange', again);
  try {
    void wake();
    void navigator.storage?.persist?.().catch(() => {});
    await keepApp(true);
    for (let v; (v = (read()[user] ?? []).find((x) => !isWhole(x))) && !signal.aborted; ) {
      videos.saving = v.id;
      await saveOne(user, v, signal);
    }
  } catch (e) {
    if (signal.aborted) return;
    videos.error = e instanceof DOMException && e.name === 'QuotaExceededError' ? 'This device has no room for more.' : e instanceof TypeError ? "Can't reach RnHuntarr." : e instanceof Error ? e.message : String(e);
  } finally {
    videos.saving = null;
    document.removeEventListener('visibilitychange', again);
    void (awake as WakeLockSentinel | null)?.release().catch(() => {});
  }
}

async function saveOne(user: string, v: SavedVideo, signal: AbortSignal) {
  const cache = await caches.open(VIDEOS);
  if (!v.done) {
    const texts = await get<(SavedSubtitle & { text: string })[]>(`${v.file}/subtitles`).catch((e) => { if (e instanceof ApiError && e.status && e.status !== 401) return null; throw e; });
    for (const [i, t] of (texts ?? []).entries()) await cache.put(`${v.file}/subtitles/${i}`, new Response(t.text, { headers: { 'Content-Type': 'text/vtt' } }));
    update(user, v.id, { subtitles: (texts ?? []).map(({ text: _, ...s }) => s), bare: !texts });
    await cache.put(`${v.file}/info`, Response.json({ size: v.size, part: PART }));
  }
  for (let n = v.done; n < partsOf(v); n++) {
    const part = await fetchPart(v, n, signal);
    if (!read()[user]?.some((x) => x.id === v.id)) return void (await clean()); // removed meanwhile
    await cache.put(`${v.file}/part/${n}`, new Response(part));
    update(user, v.id, { done: n + 1 });
  }
}

const rest = (ms: number) => new Promise((r) => setTimeout(r, ms));
async function fetchPart(v: SavedVideo, n: number, signal: AbortSignal): Promise<Blob> {
  const [from, to] = [n * PART, Math.min((n + 1) * PART, v.size) - 1];
  for (let attempt = 0; ; attempt++) {
    try {
      const res = await fetch(v.file, { headers: { Range: `bytes=${from}-${to}` }, credentials: 'same-origin', signal });
      if (res.status === 404) throw new Error(`${v.title} isn't on the server any more. Remove it here, and ask for it again.`);
      if (unanswered(res)) throw new TypeError('no answer');
      if (res.status !== 206) throw new Error((await res.json().catch(() => null))?.error ?? `${v.title} can't be read (${res.status}).`);
      const part = await res.blob();
      if (part.size !== to - from + 1) throw new TypeError('cut off');
      return part;
    } catch (e) {
      if (signal.aborted || !(e instanceof TypeError) || attempt === 3) throw e;
      await rest(1000 * 2 ** attempt); // from one network to another
    }
  }
}

/** Deletes the files no list on this device has. */
async function clean() {
  const cache = await caches.open(VIDEOS);
  const kept = Object.values(read()).flat().map((v) => `${v.file}/`);
  for (const r of await cache.keys()) { const path = new URL(r.url).pathname; if (!kept.some((k) => path.startsWith(k))) await cache.delete(r); }
}
export async function removeVideo(id: number) {
  await tellPlaces();
  change(who(), (l) => l.filter((v) => v.id !== id));
  await clean();
  await keepApp();
}

/** Where to begin: the later of here and RnHuntarr, when that answers soon. As WATCH-07. */
export async function placeFor(v: SavedVideo): Promise<number> {
  const show = v.url.includes('/show/') ? `?series_id=${v.url.split('/').pop()}` : '';
  const theirs = v.item ? await Promise.race([get<{ item_id: number; position: number; updated_at: string }[]>(`/api/instances/${v.instance}/watch${show}`).catch(() => []), rest(1500).then(() => [])]) : [];
  const there = theirs.find((p) => p.item_id === v.item);
  const place = there && (!v.at || Date.parse(there.updated_at) > Date.parse(v.at)) ? there.position : v.place;
  if (there?.position !== place && v.duration && place >= v.duration * WATCHED) return 0;
  return place > 30 ? place - 5 : 0;
}
export function keepPlace(id: number, position: number, duration: number) {
  const watched = position >= duration * WATCHED;
  const was = savedAs(id);
  if (!was || !(duration > 0)) return;
  const at = new Date().toISOString();
  update(who(), id, { place: position, duration, watched: was.watched || watched, ...(watched && { over: at }), at, told: false });
  void tellPlaces();
}
let telling: Promise<void> | null = null;
/** WATCH-06, when RnHuntarr answers. A place it refuses (the movie is gone) is dropped. */
export function tellPlaces(): Promise<void> {
  telling ??= (async () => {
    const user = who();
    for (const v of savedVideos().filter((x) => !x.told && x.at)) {
      try {
        const tell = (position: number, at: string) => api('PUT', `/api/instances/${v.instance}/watch/${v.item}/progress`, { position, duration: v.duration, at }, true);
        if (v.item && v.over && v.over !== v.at) await tell(v.duration, v.over); // seen to the end, and opened again since
        if (v.item) await tell(v.place, v.at!);
      } catch (e) {
        if (!(e instanceof ApiError) || e.status === 0 || e.status === 401 || e.status >= 500) return;
      }
      if (savedAs(v.id)?.at === v.at) update(user, v.id, { told: true, over: null }); // else it went on meanwhile
    }
  })().finally(() => (telling = null));
  return telling;
}
