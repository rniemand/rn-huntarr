// CAST-01..15: Chromecasts. RnHuntarr tells the TV what to play and follows it; this page is only its remote, and asks every 2 seconds how it is while something plays.
import { traceless } from './traceless.svelte';
import { ApiError, api, get, message, post, put } from './api';
import { current, finished, playAt, player, type QueueItem } from './player.svelte';
import { toast } from './toast.svelte';
import { autoNext, autoSkip, endStream, languageOf, rememberAudio, rememberSubtitle, savedHeight, startStream, type AudioTrack, type ScreenTime, type Skip, type Subtitle } from './watch';

export interface Device { id: string; name: string; model: string | null; shared: boolean;
  ask: boolean; from: string | null; until: string | null; closed: string | null } // CAST-14; closed: until when nothing can be started there now
/** Of a list, the title is in `code` (CAST-10). */
interface Following { item_id: number; code: string; title: string | null; instance_id: string | null; app: string | null }
export interface CastVideo { instance_id: string; item_id: number; app: 'sonarr' | 'radarr'; title: string; detail: string | null; poster: string | null; series_id: number; subtitles: Subtitle[]; subtitle: string | null;
  audio_tracks: AudioTrack[]; audio_track: number | null; skips: Skip[]; next: Following | null }
interface CastSong { key: string; instance_id: string; track_file_id: number; track_id: number | null; title: string; artist: string; album: string; cover: string | null }
export interface Cast { id: string; device_id: string; device: string; state: 'opening' | 'playing' | 'paused' | 'waiting' | 'ended'; over: 'finished' | 'stopped' | 'failed' | null; error: string | null;
  position: number; duration: number; volume: number | null; muted: boolean; video: CastVideo | null; song: CastSong | null; songs_left: number; later: Later[];
  by: string | null; asking: boolean; sleep_at: string | null; sleep_end: boolean; screen: ScreenTime | null } // screen: your own time left (CAST-16); by: someone else's (CAST-13); asking: "Still watching?" (CAST-10)

/** CAST-15: waits its turn; by: someone else's. */
export interface Later { key: string; instance_id: string; item_id: number; app: string; title: string; detail: string | null; by: string | null }

/** The TV plays something of someone else's, or somebody may be watching it (CAST-14): ask first. */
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
    const mine = list.find((c) => c.song && !c.by && c.state !== 'ended' && player.queue.some((q) => q.key === c.song!.key));
    if (mine) [cast.follow, told] = [mine.id, sign()];
  }
  for (const c of list) if (c.state === 'ended' && !seen.has(c.id)) {
    seen.add(c.id);
    if (before.some((b) => b.id === c.id && b.state !== 'ended') || c.id === cast.follow) over(c);
  }
  if (cast.follow) steer(list.find((c) => c.id === cast.follow) ?? null);
}

function over(c: Cast) {
  if (c.over !== 'failed' || c.by) return;
  toast(c.error ?? `${c.device} stopped.`, false, c.screen?.why && !c.screen.asked ? { label: 'Ask for more', run: () => // CAST-16
    post('/api/media/screen-time/ask').then(() => toast('You asked for more.')).catch((e) => toast(message(e), false)) } : undefined);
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
  let idle = 0;
  // now and then without any too: someone else may have started one on a shared TV
  const t = setInterval(() => { if (document.visibilityState === 'visible' && (cast.list.length || ++idle % 10 === 0)) void look(); }, 2000);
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
export function control(id: string, what: 'play' | 'pause' | 'stop' | 'seek' | 'volume' | 'mute' | 'next' | 'sleep', value = 0) {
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

/** CAST-12: the one used last here comes first in the list. */
const lastKey = 'rn-huntarr.cast.last';
export const lastDevice = () => localStorage.getItem(lastKey);

async function start(body: Record<string, unknown>): Promise<Cast> {
  try {
    const c = await tell(() => post<Cast>('/api/cast', { ...body, private: traceless() }));
    localStorage.setItem(lastKey, c.device_id);
    return c;
  } catch (e) {
    throw e instanceof ApiError && e.status === 409 && 'busy' in e.data ? new Busy(e.message) : e;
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

/** CAST-10: how it goes on when this page is closed, as this browser would. show: `instance/series`, null for a movie. */
const wants = (show: string | null, list: number | null, late?: number) => ({ auto_next: autoNext(), auto_skip: autoSkip(), subtitles: languageOf('subtitles', show), audio: languageOf('audio', show),
  any_subtitles: languageOf('subtitles', null), any_audio: languageOf('audio', null), height: savedHeight(), list, late });

async function send(device: string, session: string, over: boolean, position: number | null, how: ReturnType<typeof wants>) {
  try {
    return await start({ device, session, over, position, wants: how });
  } catch (e) {
    endStream(session);
    throw e;
  }
}

export interface ToCast { instance: string; item: string; show: string | null; burn: string | null; audio: number | null; height: number | null; late: number; position: number; list: number | null }
/** WATCH-58: what the player shows, as it shows it. */
export async function castVideo(device: string, v: ToCast, over: boolean) {
  const s = await startStream(v.instance, v.item, false, v.burn, v.audio, v.height, { late: v.late });
  return send(device, s.session, over, v.position, wants(v.show, v.list, v.late));
}

/** CAST-12: from anywhere: where this account was in it, or `position`, in its languages. */
export async function castTitle(device: string, instance: string, item: number, series: number | null, over: boolean, position: number | null = null) {
  const show = series ? `${instance}/${series}` : null;
  const s = await startStream(instance, String(item), false, null, null, savedHeight(), { subtitles: languageOf('subtitles', show) });
  return send(device, s.session, over, position, wants(show, null));
}

/** CAST-15: after what plays there, and what waits already. */
export async function castAfter(c: Cast, instance: string, item: number, series: number | null, position: number | null = null) {
  const now = await tell(() => post<Cast>(`/api/cast/${c.id}/later`, { instance_id: instance, item_id: item, position, wants: wants(series ? `${instance}/${series}` : null, null) }));
  const title = now.later.at(-1)?.title ?? 'It';
  toast(now.later.length > 1 ? `${title} is number ${now.later.length} in line on ${c.device}.` : `${title} plays next on ${c.device}.`);
}
/** by: -1 up, 1 down, 0 off. */
export const rearrange = (c: Cast, key: string, by: number) =>
  tell(() => (by ? put<Cast>(`/api/cast/${c.id}/later/${key}`, { by }) : api<Cast>('DELETE', `/api/cast/${c.id}/later/${key}`))).catch((e) => toast(message(e), false));

/** CAST-11: by their keys; null: no subtitles. */
export async function tracks(c: Cast, subtitle: string | null, audio: number | null) {
  const v = c.video!;
  await tell(() => put<Cast>(`/api/cast/${c.id}/tracks`, { subtitle, audio_track: audio }));
  if (c.by) return; // their languages, not this account's
  const show = v.series_id ? `${v.instance_id}/${v.series_id}` : null;
  if (subtitle !== v.subtitle) rememberSubtitle(v.subtitles.find((t) => t.key === subtitle) ?? null, show);
  const sound = v.audio_tracks.find((t) => t.key === audio);
  if (sound && audio !== v.audio_track) rememberAudio(sound, show);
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
