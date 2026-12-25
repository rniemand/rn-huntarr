// CAST-01..07: Chromecasts. RnHuntarr tells the TV what to play and follows it; this page is only its remote, and asks every 2 seconds how it is while something plays.
import { ApiError, get, message, post, put } from './api';
import { current, finished, playAt, player, type QueueItem } from './player.svelte';
import { toast } from './toast.svelte';
import { autoNext, endStream, languageOf, preferred, savedHeight, startStream, type Next, type Stream } from './watch';

export interface Device { id: string; name: string; model: string | null }
interface Following extends Next { series_id: number }
export interface CastVideo { session: string; instance_id: string; item_id: number; app: 'sonarr' | 'radarr'; title: string; detail: string | null; poster: string | null; next: Following | null }
interface CastSong { key: string; instance_id: string; track_file_id: number; track_id: number | null; title: string; artist: string; album: string; cover: string | null }
export interface Cast { id: string; device_id: string; device: string; state: 'opening' | 'playing' | 'paused' | 'waiting' | 'ended'; over: 'finished' | 'stopped' | 'failed' | null; error: string | null;
  position: number; duration: number; volume: number | null; muted: boolean; video: CastVideo | null; song: CastSong | null; songs_left: number }

/** The TV plays something of someone else's: ask first. */
export class Busy extends Error {}

/** got: when `list` was right; now: moves on while something plays. follow: the music that this page's player steers. */
export const cast = $state({ list: [] as Cast[], got: 0, now: 0, follow: null as string | null });
export const running = () => cast.list.filter((c) => c.state !== 'ended');
export const placeOf = (c: Cast) => Math.min(c.duration || Infinity, c.position + (c.state === 'playing' ? Math.max(0, cast.now - cast.got) / 1000 : 0));
/** The music on a TV or speaker that the player bar is the remote of. */
export const music = () => (cast.follow ? cast.list.find((c) => c.id === cast.follow && c.state !== 'ended') ?? null : null);

let doing = 0; // commands on their way: how it was before them is no news
let done = 0; // and those that were
let told = ''; // the queue as the TV has it
const seen = new Set<string>(); // the ones whose end was dealt with

const waiting = () => [...player.queue.slice(player.index), ...(player.repeat === 'all' ? player.queue.slice(0, player.index) : [])].slice(0, 1000);
const sign = () => `${player.repeat} ${waiting().map((q) => q.key).join()}`;
const song = (q: QueueItem): CastSong => ({ key: q.key, instance_id: q.instanceId, track_file_id: q.trackFileId, track_id: q.trackId ?? null, title: q.title, artist: q.artist, album: q.album, cover: q.cover });

/** What the server said. */
export function apply(list: Cast[]) {
  const before = cast.list;
  [cast.list, cast.got, cast.now] = [list, Date.now(), Date.now()];
  // music that was started before this page was loaded, or on another device with the same queue
  if (!cast.follow) {
    const mine = list.find((c) => c.song && c.state !== 'ended' && player.queue.some((q) => q.key === c.song!.key));
    if (mine) [cast.follow, told] = [mine.id, sign()];
  }
  for (const c of list) if (c.state === 'ended' && !seen.has(c.id)) {
    seen.add(c.id);
    if (before.some((b) => b.id === c.id && b.state !== 'ended') || c.id === cast.follow) over(c);
  }
  if (cast.follow) steer(list.find((c) => c.id === cast.follow) ?? null);
}

function over(c: Cast) {
  if (c.over === 'failed') toast(c.error ?? `${c.device} stopped.`, false);
  if (c.over === 'finished' && c.video?.next && autoNext()) void castNext(c).catch((e) => { if (!(e instanceof Busy)) toast(message(e), false); });
}

/** The player bar goes along with the TV: its song, and whether it is paused. */
function steer(c: Cast | null) {
  if (!c || c.state === 'ended') {
    cast.follow = null;
    if (c?.over === 'finished' && player.queue.length) finished();
    else if (c) player.position = c.position; // on from there, here, when they want to
    player.paused = true;
    return;
  }
  if (sign() !== told) return; // the queue changed here: the TV is about to hear of it
  const key = c.song?.key;
  if (key && key !== current()?.key) {
    const at = player.queue.findIndex((q) => q.key === key);
    if (at < 0) return void (cast.follow = null); // another page gave it another queue: the remote bar has it now
    if (at === player.index + 1) finished();
    else playAt(at);
    if (player.repeat !== 'all') told = sign(); // else the song that is over is in the queue again, by another key
  }
  player.paused = c.state === 'paused';
}

let asking = false;
export async function look() {
  if (asking || doing) return;
  asking = true;
  const was = done;
  try {
    const list = await get<Cast[]>('/api/cast');
    if (!doing && was === done) apply(list);
  } catch { /* the next time */ } finally {
    asking = false;
  }
}

/** Follows what plays while a page is open. */
export function watchCasts() {
  void look();
  const t = setInterval(() => { if (cast.list.length && document.visibilityState === 'visible') void look(); }, 2000);
  const tick = setInterval(() => { if (cast.list.some((c) => c.state === 'playing')) cast.now = Date.now(); }, 500);
  const back = () => { if (document.visibilityState === 'visible') void look(); };
  document.addEventListener('visibilitychange', back);
  return () => {
    clearInterval(t);
    clearInterval(tick);
    document.removeEventListener('visibilitychange', back);
  };
}

async function tell(what: () => Promise<Cast>) {
  doing++;
  try {
    const now = await what();
    done++;
    if (doing === 1) apply([...cast.list.filter((c) => c.id !== now.id), now]);
    return now;
  } catch (e) {
    done++;
    if (e instanceof ApiError && e.status === 404) setTimeout(() => void look()); // it is over
    throw e;
  } finally {
    doing--;
  }
}

function foresee(id: string, what: string, value: number) {
  const c = cast.list.find((l) => l.id === id);
  if (!c || what === 'stop') return;
  for (const l of cast.list) l.position = l === c && what === 'seek' ? value : placeOf(l);
  cast.got = cast.now = Date.now();
  if (what === 'play' && c.state === 'paused') c.state = 'waiting';
  if (what === 'pause') c.state = 'paused';
  if (what === 'volume') [c.volume, c.muted] = [value, false];
  if (what === 'mute') c.muted = value > 0;
}

/** Shows it at once; what the TV makes of it follows. */
export function control(id: string, what: 'play' | 'pause' | 'stop' | 'seek' | 'volume' | 'mute', value = 0) {
  foresee(id, what, value);
  return tell(() => post<Cast>(`/api/cast/${id}/${what}`, { value })).catch((e) => { if (!(e instanceof ApiError && e.status === 404)) toast(message(e), false); });
}

const later: Record<string, { value: number } | undefined> = {};
/** For a slider: the last value counts. */
export async function slide(id: string, what: 'seek' | 'volume', value: number) {
  const key = `${id} ${what}`;
  foresee(id, what, value);
  if (later[key]) return void (later[key]!.value = value);
  const mine = (later[key] = { value });
  doing++;
  await new Promise((r) => setTimeout(r, 250));
  doing--;
  later[key] = undefined;
  await control(id, what, mine.value);
}

async function start(body: Record<string, unknown>): Promise<Cast> {
  try {
    return await tell(() => post<Cast>('/api/cast', body));
  } catch (e) {
    throw e instanceof ApiError && e.status === 409 ? new Busy(e.message) : e;
  }
}

/** PLAY-45: the queue from the current song on, from where it is. */
export async function castMusic(device: string, position: number, overIt: boolean) {
  const songs = waiting();
  if (!songs.length) return;
  const queue = sign();
  const c = await start({ device, songs: songs.map(song), repeat: player.repeat, position, over: overIt });
  [cast.follow, told, player.paused] = [c.id, queue, false];
}

/** After every change of the queue, while the music is on a TV or speaker. */
export function queueChanged() {
  const c = music();
  const now = sign();
  if (!c || now === told) return;
  told = now;
  if (!player.queue.length) return void control(c.id, 'stop');
  void tell(() => put<Cast>(`/api/cast/${c.id}`, { songs: waiting().map(song), repeat: player.repeat })).catch((e) => toast(message(e), false));
}

export interface ToCast { instance: string; item: string; app: 'sonarr' | 'radarr'; burn: string | null; audio: number | null; height: number | null; late: number; position: number }
const openForTv = (v: Omit<ToCast, 'position' | 'app'>) => startStream(v.instance, v.item, false, v.burn, v.audio, v.height, { late: v.late });

/** WATCH-58 */
export async function castVideo(device: string, v: ToCast, overIt: boolean, after: string | null = null, opened?: Stream) {
  const s = opened ?? (await openForTv(v));
  try {
    return await start({ device, position: v.position, over: overIt, after, video: { session: s.session, instance_id: v.instance, item_id: Number(v.item), app: v.app, title: s.title, detail: s.detail, poster: s.poster,
      next: s.next && { ...s.next, series_id: s.series_id } } });
  } catch (e) {
    endStream(s.session);
    throw e;
  }
}

/** The next episode, on the same TV, in the same languages. */
export async function castNext(c: Cast) {
  const { next, instance_id: instance, app } = c.video!;
  const v = { instance, item: String(next!.item_id), app, burn: null as string | null, audio: null, height: savedHeight(), late: 0 };
  let s = await openForTv(v);
  v.burn = preferred(s.subtitles, languageOf('subtitles', `${instance}/${next!.series_id}`))?.key ?? null;
  if (v.burn) { // it is drawn into the picture
    endStream(s.session);
    s = await openForTv(v);
  }
  return castVideo(c.device_id, { ...v, position: s.position }, false, c.state === 'ended' ? c.id : null, s);
}

/** PLAY-45: stands in for the player's <audio> element: the player bar steers it the same way. */
export class FarAudio {
  readonly readyState = 0; // nothing is loaded here, so nothing has to be put back where it was
  readonly error = null;
  volume = 1;
  muted = false;
  playbackRate = 1;
  defaultPlaybackRate = 1;
  constructor(private id: string) {}
  private get c() { return cast.list.find((c) => c.id === this.id); }
  get paused() { return this.c?.state === 'paused'; }
  get duration() { return this.c?.duration ?? 0; }
  get currentTime() { return this.c ? placeOf(this.c) : 0; }
  set currentTime(to: number) { void slide(this.id, 'seek', to); }
  play() { void control(this.id, 'play'); return Promise.resolve(); }
  pause() { void control(this.id, 'pause'); }
  load() {}
}
