// PLAY-02: the app-wide music player's queue. It lives outside the pages, so music keeps playing while you navigate, and is
// saved in this browser (with the position in the current track), so a reload brings it back, paused.
import { get, message } from './api';
import { cover, type ArrImage } from './library';
import { pullSome } from './prefs';
import { toast } from './toast.svelte';
import { isArtistSkipped, isSkipped, loadSkipped } from './skipped.svelte';
import { formatCount } from './count';

export interface QueueItem {
  key: string; // unique per queue entry: the same track can be queued twice
  instanceId: string;
  trackFileId: number;
  trackId?: number; // Lidarr's track id, for likes (LIKE-01); absent in queues saved before likes
  artistId?: number;
  albumId?: number;
  title: string;
  artist: string;
  album: string;
  albumUrl: string;
  cover: string | null;
  asked?: string; // PLAY-51: a guest wants it: their name, or empty
}

/** PLAY-30: only songs of this genre, by this artist, under this length; empty or 0 for any. */
export interface SongFilter { genre?: string; artistId?: number; maxSeconds?: number }
/** PLAY-31: the last songs picked with a filter: whose, and in words ("Rock songs by Tricky"), for continuous play to go on with. */
export interface Picked extends SongFilter { instanceId: string; what: string }

const storageKey = 'rn-huntarr.player';
// The place in the current song is a value of its own: it changes every few seconds, and a long queue is big to send along each time.
const positionKey = 'rn-huntarr.player-position';
/** PLAY-17: off, repeat the queue (a finished song goes to the end instead of leaving), or repeat the current song. */
export type Repeat = 'off' | 'all' | 'one';
const read = () => {
  try {
    const s = JSON.parse(localStorage.getItem(storageKey) ?? 'null');
    const at = JSON.parse(localStorage.getItem(positionKey) ?? 'null') ?? s; // before it was split off, it was in the queue's value
    const playing = s?.queue?.[Number(s.index) || 0]?.key;
    return Array.isArray(s?.queue)
      ? { queue: s.queue as QueueItem[], index: Number(s.index) || 0, position: at === s || at.key === playing ? Number(at.position) || 0 : 0,
          continuous: typeof s.continuous === 'string' ? (s.continuous as string) : null,
          picked: (s.picked?.instanceId ? s.picked : null) as Picked | null,
          repeat: (['all', 'one'].includes(s.repeat) ? s.repeat : 'off') as Repeat }
      : null;
  } catch {
    return null;
  }
};
const saved = read();
const stored = () => [localStorage.getItem(storageKey), localStorage.getItem(positionKey)].join('\n');
let mine = stored(); // as this page last read or wrote it

export const player = $state({
  queue: saved?.queue ?? ([] as QueueItem[]),
  index: Math.min(saved?.index ?? 0, Math.max(0, (saved?.queue.length ?? 1) - 1)),
  paused: true, // never autoplays after a reload: browsers block that anyway
  position: saved?.position ?? 0, // where to start the current track when it loads (a restored queue)
  error: '',
  continuous: saved?.continuous ?? null, // PLAY-11: the Lidarr instance continuous mode picks random songs from, LIKED, or null
  picked: saved?.picked ?? null, // PLAY-31: narrows continuous play from the instance it names
  repeat: saved?.repeat ?? ('off' as Repeat),
  room: false, // PLAY-47: others hear this queue too (not saved)
  moved: 0, // PLAY-49: goes up when the place in the song is to be `position`, also in one that is loaded already
  ended: false, // PLAY-20: the last song played to the end (not saved): the player offers to keep the music going
});

let counter = 0;
/** A queue entry for a track; give each a fresh key. */
export const entry = (item: Omit<QueueItem, 'key'>): QueueItem => ({ ...item, key: `${Date.now()}-${counter++}` });

export const current = () => player.queue[player.index] ?? null;

export function savePosition(position: number) {
  player.position = position;
  localStorage.setItem(positionKey, JSON.stringify({ key: current()?.key ?? null, position }));
  mine = stored();
}

export function save(position = player.position) {
  savePosition(position);
  localStorage.setItem(storageKey, JSON.stringify({ queue: player.queue, index: player.index, continuous: player.continuous, picked: player.picked, repeat: player.repeat }));
  mine = stored();
}

/** QUEUE-26: music was listened to on another device (or in another tab) since: the queue and the place in it are taken over, unless it plays here.
 *  True: the song may be the same, but at another place. */
export async function takeOver(): Promise<boolean> {
  if (!player.paused || player.room) return false;
  await pullSome([storageKey, positionKey]);
  if (!player.paused || stored() === mine) return false;
  const [now, was] = [read(), current()];
  if (!now) return false;
  const { index, position, continuous, picked, repeat } = player;
  const queue = [...player.queue];
  const songs = (list: QueueItem[]) => list.map((q) => q.key).join();
  const other = songs(now.queue) !== songs(queue);
  Object.assign(player, { ...now, index: Math.min(now.index, Math.max(0, now.queue.length - 1)), error: '', ended: false });
  mine = stored();
  const song = current();
  if (song?.key !== was?.key || (other && !song)) toast(song ? `Carries on from where you were: ${song.title}.` : 'The queue was cleared on another device.', true, queue.length ? { label: 'Undo', run: () => {
    Object.assign(player, { queue, index, continuous, picked, repeat, paused: true, error: '', ended: false });
    save(position);
  } } : undefined);
  return true;
}

/** PLAY-49: what another device needs to go on with this queue. */
export type Snapshot = Pick<typeof player, 'queue' | 'index' | 'position' | 'continuous' | 'picked' | 'repeat'>;
export const snapshot = (position: number): Snapshot => ({ queue: player.queue, index: player.index, position, continuous: player.continuous, picked: player.picked, repeat: player.repeat });
export function carryOn(from: Snapshot) {
  const { queue, position, continuous, picked, repeat } = from;
  if (!Array.isArray(queue) || !queue.length) return;
  const change = () => {
    Object.assign(player, { queue, index: Math.min(from.index, queue.length - 1), continuous, picked, repeat, paused: false, error: '', ended: false, moved: player.moved + 1 });
    save(position);
  };
  const other = player.queue.map((q) => q.key).join() !== queue.map((q) => q.key).join();
  if (player.queue.length && other) undoable(change, 'The queue of your other device took the place of this one.');
  else change();
}

function go(index: number, play = true) {
  [player.index, player.position, player.error, player.ended] = [index, 0, '', false];
  if (play) player.paused = false;
  save(0);
}

/** QUEUE-13: says the queue went, with an Undo that brings it back as it was, at the same place in the song. */
export function undoable(change: () => void, text: string, also?: () => void) {
  const { index, position, continuous, picked, paused, repeat } = player;
  const queue = [...player.queue];
  change();
  toast(text, true, { label: 'Undo', run: () => {
    Object.assign(player, { queue, index, continuous, picked, paused, repeat, error: '', ended: false });
    save(position);
    also?.();
  } });
}

/** Replaces the queue with these tracks and plays the one at `start`; Undo is offered when that loses queued songs. */
export function playNow(items: QueueItem[], start = 0) {
  const replace = () => {
    player.queue = items;
    if (!player.continuous) player.picked = null; // PLAY-31: other music: continuous play turned on later isn't about the old pick
    go(start);
  };
  const same = (a: QueueItem) => (b: QueueItem) => a.instanceId === b.instanceId && a.trackFileId === b.trackFileId;
  const loses = player.queue.length > 1 && player.queue.some((q) => !items.some(same(q)));
  if (loses) undoable(replace, `Replaced the queue (${formatCount(player.queue.length)} songs).`);
  else replace();
}

/** Adds tracks to the end of the queue; an empty queue starts playing them. */
export function enqueue(items: QueueItem[]) {
  const wasEmpty = player.queue.length === 0;
  player.queue.push(...items);
  if (wasEmpty) go(0);
  else save();
}

/** PLAY-06: the current song finished: it leaves the queue and the one after it plays. After the last, any songs skipped
 *  past (earlier in the queue) stay, paused at the first; an empty queue closes the player. PLAY-17: with `keep` (repeat
 *  all) it goes to the end of the queue instead, with a fresh key so a one-song queue plays it again. */
/** QUEUE-08: puts tracks straight after the current song; an empty queue starts playing them. */
export function playNext(items: QueueItem[]) {
  if (!player.queue.length) return playNow(items);
  player.queue.splice(player.index + 1, 0, ...items);
  save();
}

/** PLAY-51: a guest's songs go before the queue's own, after those that guests asked for earlier. */
export function playAsked(items: QueueItem[]) {
  if (!player.queue.length) return playNow(items);
  let at = player.index + 1;
  while (player.queue[at]?.asked !== undefined) at++;
  player.queue.splice(at, 0, ...items);
  save();
}

/** QUEUE-08: moves a queued song to straight after the current one. */
export function upNext(index: number) {
  if (index === player.index || index < 0 || index >= player.queue.length) return;
  const [item] = player.queue.splice(index, 1);
  if (index < player.index) player.index--;
  player.queue.splice(player.index + 1, 0, item);
  save();
}

export function finished(keep = player.repeat === 'all') {
  const [done] = player.queue.splice(player.index, 1);
  if (keep && done) player.queue.push(entry((({ key: _, asked: _by, ...rest }) => rest)(done)));
  if (player.queue.length === 0) clear();
  else if (player.index < player.queue.length) go(player.index);
  else {
    player.paused = true;
    go(0, false);
    player.ended = !player.continuous;
  }
}

export const playAt = (index: number) => index >= 0 && index < player.queue.length && go(index);
export const next = () => (player.index + 1 < player.queue.length ? go(player.index + 1) : (player.paused = true));
export const previous = () => go(Math.max(0, player.index - 1));

export function remove(index: number) {
  const wasCurrent = index === player.index;
  player.queue.splice(index, 1);
  if (index < player.index) player.index--;
  if (player.queue.length === 0) return clear();
  if (wasCurrent) go(Math.min(player.index, player.queue.length - 1), !player.paused);
  else save();
}

/** PLAY-17: the next repeat mode: off → all → one → off. */
export function cycleRepeat() {
  if (player.room) return 'off'; // PLAY-47: every player would put the song back
  player.repeat = player.repeat === 'off' ? 'all' : player.repeat === 'all' ? 'one' : 'off';
  save();
  return player.repeat;
}

/** PLAY-17: shuffles the songs after the current one; returns how many. */
export function shuffleUpcoming() {
  const rest = player.queue.splice(player.index + 1);
  for (let i = rest.length - 1; i > 0; i--) {
    const j = Math.floor(Math.random() * (i + 1));
    [rest[i], rest[j]] = [rest[j], rest[i]];
  }
  player.queue.push(...rest);
  save();
  return rest.length;
}

/** UI-23: puts a removed entry back where it was (Undo), keeping the current song current. */
export const restore = (index: number, item: QueueItem) => restoreMany([{ index, item }]);
/** QUEUE-23: the same for several, in the order they stood. */
export function restoreMany(gone: { index: number; item: QueueItem }[]) {
  if (!player.queue.length) return playNow(gone.map((g) => g.item));
  for (const { index, item } of gone) {
    const at = Math.min(index, player.queue.length);
    player.queue.splice(at, 0, item);
    if (at <= player.index) player.index++;
  }
  save();
}

/** QUEUE-23: takes several entries out; what restoreMany needs to put them back. */
export function removeMany(keys: Set<string>) {
  const gone = player.queue.flatMap((item, index) => (keys.has(item.key) ? [{ index, item }] : []));
  if (!gone.length) return gone;
  const stays = !gone.some((g) => g.index === player.index);
  const before = player.index - gone.filter((g) => g.index < player.index).length;
  player.queue = player.queue.filter((q) => !keys.has(q.key));
  if (!player.queue.length) clear();
  else if (stays) {
    player.index = before;
    save();
  } else go(Math.min(before, player.queue.length - 1), !player.paused);
  return gone;
}

/** QUEUE-23: moves several entries, in their order, to straight after the current one. */
export function upNextMany(keys: Set<string>) {
  const playing = current()?.key;
  const moves = (q: QueueItem) => keys.has(q.key) && q.key !== playing;
  const [moved, rest] = [player.queue.filter(moves), player.queue.filter((q) => !moves(q))];
  const index = rest.findIndex((q) => q.key === playing);
  rest.splice(index + 1, 0, ...moved);
  [player.queue, player.index] = [rest, index];
  save();
}

export function clear() {
  [player.queue, player.index, player.paused, player.error, player.continuous, player.picked, player.ended] = [[], 0, true, '', null, null, false];
  save(0);
}

/** QUEUE-13: empties the queue (which closes the player) at the user's request, with Undo. */
export function clearQueue() {
  if (player.queue.length) undoable(clear, 'Cleared the queue.');
}

/** QUEUE-10: moves an entry to another place (drag and drop), keeping the current track current. */
export function moveTo(from: number, to: number) {
  if (from === to || from < 0 || to < 0 || from >= player.queue.length || to >= player.queue.length) return;
  const playing = player.queue[player.index];
  const [item] = player.queue.splice(from, 1);
  player.queue.splice(to, 0, item);
  player.index = player.queue.indexOf(playing);
  save();
}
/** Moves an entry one place up (-1) or down (+1). */
export const move = (index: number, by: -1 | 1) => moveTo(index, index + by);

// PLAY-04: random downloaded songs, from random artists, of a Lidarr instance.
interface ShuffleTrack { track_id: number; track_file_id: number; title: string | null; artist_id: number; artist_name: string;
  album_id: number; album_title: string | null; album_images: ArrImage[] | null }
export async function randomTracks(instanceId: string, count: number, { genre, artistId, maxSeconds }: SongFilter = {}): Promise<QueueItem[]> {
  const query = new URLSearchParams({ count: String(count), ...(genre && { genre }), ...(artistId && { artist_id: String(artistId) }),
    ...(maxSeconds && { max_seconds: String(maxSeconds) }) });
  const tracks = await get<ShuffleTrack[]>(`/api/instances/${instanceId}/shuffle?${query}`);
  return tracks.map((t) => entry({
    instanceId, trackFileId: t.track_file_id, trackId: t.track_id, artistId: t.artist_id, albumId: t.album_id,
    title: t.title ?? 'Track', artist: t.artist_name, album: t.album_title ?? '', albumUrl: `/lidarr/${instanceId}/${t.artist_id}/${t.album_id}`,
    cover: cover(instanceId, t.album_images, 'cover'),
  }));
}

// PLAY-11: continuous mode. While it's on, a queue down to its last song gets a random one added (from that Lidarr
// instance), so the music never runs out and Next always has a song; songs queued by hand still play first.
export const LIKED = 'liked'; // PLAY-12: continuous play from the liked songs, not a Lidarr instance

/** PLAY-12: a random playable liked song, preferring ones not already in the queue. */
async function randomLiked(): Promise<QueueItem[]> {
  const { toItem } = await import('./savedTracks'); // savedTracks imports this module
  await loadSkipped();
  const { tracks } = await get<{ tracks: import('./savedTracks').SavedTrack[] }>('/api/likes/tracks');
  const playable = tracks.filter((t) => t.track_file_id > 0 && !isSkipped({ instanceId: t.instance_id, artistId: t.artist_id, albumId: t.album_id })); // SKIP-01/02
  const queued = new Set(player.queue.map((q) => `${q.instanceId}:${q.trackId}`));
  const fresh = playable.filter((t) => !queued.has(`${t.instance_id}:${t.track_id}`));
  const pool = fresh.length ? fresh : playable;
  return pool.length ? [toItem(pool[Math.floor(Math.random() * pool.length)])] : [];
}

/** PLAY-31: what continuous play from this source is narrowed to, if anything (SKIP-01: not to an artist skipped since). */
export const pickedFor = (source: string | null) =>
  (player.picked?.instanceId === source && !isArtistSkipped(player.picked.instanceId, player.picked.artistId) ? player.picked : null);

/** PLAY-31: a random song like the ones picked, preferring one not already in the queue: an artist can have few. */
async function randomPicked(picked: Picked): Promise<QueueItem[]> {
  const items = await randomTracks(picked.instanceId, 5, picked);
  const item = items.find((i) => !player.queue.some((q) => q.instanceId === i.instanceId && q.trackId === i.trackId)) ?? items[0];
  return item ? [item] : [];
}
const randomFrom = (source: string, picked: Picked | null) => (source === LIKED ? randomLiked() : picked ? randomPicked(picked) : randomTracks(source, 1));

/** PLAY-33: a radio: the song playing stays, random songs like `picked` replace the rest of the queue, and continuous play goes on
 *  with them. Repeat goes off: it would never get to them, or never past them. False: there are none.
 *  from: another song to begin with; null: none, only those. */
export async function startRadio(picked: Picked, name: string, from?: QueueItem | null): Promise<boolean> {
  const items = await randomTracks(picked.instanceId, 25, picked);
  if (!items.length) return false;
  const playing = current();
  if (from === undefined && !playing) return true; // the player was closed meanwhile
  const same = (a: QueueItem, b: QueueItem) => a.instanceId === b.instanceId && a.trackId === b.trackId;
  const goesOn = !!playing && (from === undefined || !!from && same(playing, from));
  const first = goesOn ? playing : from && entry(from);
  undoable(() => {
    player.queue = first ? [first, ...items.filter((i) => !same(i, first))] : items;
    if (goesOn) [player.index, player.paused, player.ended, player.error] = [0, false, false, ''];
    else go(0);
    player.repeat = 'off';
    setContinuous(picked.instanceId, picked);
  }, `Started ${name} radio.`);
  return true;
}

let topping = false;
export async function topUp() {
  const from = player.continuous;
  if (!from || topping || player.repeat === 'all' || player.index < player.queue.length - 1) return; // repeat all never runs out
  topping = true;
  let changed = false;
  try {
    await loadSkipped(); // pickedFor needs it
    const picked = pickedFor(from);
    const items = await randomFrom(from, picked);
    changed = player.continuous !== from || pickedFor(from) !== picked; // turned off, or on for other songs, meanwhile
    if (changed) return;
    if (!items.length) {
      [player.continuous, player.error] = [null, 'No downloaded songs to play.'];
      save();
    } else if (player.queue.length) {
      player.queue.push(...items);
      save();
    } else playNow(items);
  } catch (e) {
    player.error = message(e); // no retry loop: a queue change or turning it on again tries again
  } finally {
    topping = false;
    if (changed) topUp();
  }
}

/** Turns continuous mode on (random songs from this instance, or LIKED) or off (null), going on with the songs last picked. */
export function setContinuous(source: string | null, picked = player.picked) {
  [player.continuous, player.picked] = [source, picked];
  save();
  topUp();
}

/** Continuous play from scratch: a random song now (replacing the queue), then more for as long as it's on. False: none to play. */
export async function startContinuous(source: string, picked: Picked | null = null): Promise<boolean> {
  const items = await randomFrom(source, picked);
  if (!items.length) return false;
  playNow(items);
  player.repeat = 'off'; // or it would play this one song for ever (as PLAY-33); Undo brings it back
  setContinuous(source, picked);
  return true;
}

/** PLAY-12/34: continuous play from the liked songs, or a whole Lidarr library; says so when it can't. */
export async function playContinuous(source: string) {
  try {
    if (!(await startContinuous(source))) toast(source === LIKED ? 'No liked songs can be played.' : 'No downloaded songs to play.', false);
  } catch (e) {
    toast(message(e), false);
  }
}
