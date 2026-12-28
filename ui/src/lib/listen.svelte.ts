// PLAY-47: listening together. The player stays what it was; this watches its queue, tells the room what changed here, and puts here what changed there.
import { ApiError, get, message, post } from './api';
import { albumCover, lateAdditions, type ListenState, type RoomSong } from './listen';
import { current, player, save, type QueueItem } from './player.svelte';
import { expected, follow, jumped } from './together';
import { toast } from './toast.svelte';

const now = () => performance.now() / 1000;
const toSong = (q: QueueItem): RoomSong => ({ key: q.key, instance_id: q.instanceId, track_file_id: q.trackFileId, track_id: q.trackId ?? 0, artist_id: q.artistId ?? 0, album_id: q.albumId ?? 0,
  title: q.title, artist: q.artist, album: q.album });
const toItem = (s: RoomSong): QueueItem => ({ key: s.key, instanceId: s.instance_id, trackFileId: s.track_file_id, trackId: s.track_id || undefined, artistId: s.artist_id || undefined, albumId: s.album_id || undefined,
  title: s.title, artist: s.artist, album: s.album, albumUrl: `/lidarr/${s.instance_id}/${s.artist_id}/${s.album_id}`, cover: s.album_id ? albumCover(s.instance_id, s.album_id) : null });
const keysOf = () => player.queue.map((q) => q.key);

/** The player's <audio> and the length of its song. */
interface Sound { audio: () => HTMLAudioElement | null; length: () => number }
let sound: Sound = { audio: () => null, length: () => 0 };
export const listenWith = (s: Sound) => void (sound = s);

type Before = Pick<typeof player, 'queue' | 'index' | 'position' | 'continuous' | 'picked' | 'repeat'>;

class Listening {
  code = $state('');
  members = $state.raw<string[]>([]);

  private events: EventSource | null = null;
  private before: Before | null = null; // the queue of whoever joined, to give back
  private member = '';
  private queue = 0; // the room's version of what is known here:
  private keys: string[] = [];
  private index = 0;
  private paused = true;
  private heard: { state: { position: number; running: boolean }; at: number } | null = null;
  private telling = false;
  private waiting: ListenState | null = null; // heard while something was being told
  private least = 0;
  private seek: { key: string; position: number } | null = null; // the last place gone to that wasn't told yet
  private target: number | null = null; // where we are seeking to ourselves
  private soughtAt = -Infinity;

  async start() {
    const songs = player.queue.filter((q) => q.trackFileId > 0);
    if (!songs.length || songs.length < player.queue.length) throw new Error('Play some music first.');
    const { code } = await post<ListenState>('/api/listen-together', { songs: songs.map(toSong), index: player.index, position: sound.audio()?.currentTime ?? player.position, paused: player.paused });
    this.enter(code);
  }
  join(code: string) {
    const { queue, index, position, continuous, picked, repeat } = player;
    this.before = { queue: [...queue], index, position, continuous, picked, repeat };
    this.enter(code);
    [player.continuous, player.picked] = [null, null]; // whoever started it adds the random songs
  }
  private enter(code: string) {
    [this.code, player.room, player.repeat] = [code, true, 'off'];
    this.connect();
  }
  private connect() {
    this.events?.close();
    const events = (this.events = new EventSource(`/api/listen-together/${this.code}/events`));
    events.onmessage = (e: MessageEvent<string>) => {
      const { member, state } = JSON.parse(e.data) as { member: string; state: ListenState };
      this.member = member;
      if (this.telling) this.waiting = { ...state, songs: state.songs ?? this.waiting?.songs ?? null };
      else this.take(state);
    };
    events.onerror = () => { if (events.readyState === EventSource.CLOSED && this.events === events) this.leave('Nobody is listening together there any more.', false); }; // else it tries again by itself
  }

  leave(said = 'You listen by yourself again.', ok = true) {
    if (!this.code) return;
    this.events?.close();
    const { before } = this;
    [this.events, this.before, this.member, this.code, this.members, player.room] = [null, null, '', '', [], false];
    [this.queue, this.keys, this.heard, this.waiting, this.least, this.seek, this.target, this.telling] = [0, [], null, null, 0, null, null, false];
    toast(said, ok, before?.queue.length ? { label: 'My own queue', run: () => {
      Object.assign(player, before, { paused: true, error: '', ended: false });
      save(before.position);
    } } : undefined);
  }

  private take(state: ListenState) {
    if (state.version < this.least) return;
    this.least = state.version;
    this.members = state.members;
    this.heard = { state: { position: state.position, running: !state.paused }, at: now() };
    this.paused = state.paused;
    if (state.songs && state.queue_version !== this.queue) this.adopt(state);
    player.paused = state.paused;
    this.step(true);
  }
  private adopt({ songs, index, queue_version, position }: ListenState) {
    const have = new Map(player.queue.map((q) => [q.key, q]));
    const was = current()?.key;
    player.queue = songs!.map((s) => have.get(s.key) ?? toItem(s));
    [player.index, player.error, player.ended] = [index, '', false];
    [this.queue, this.keys, this.index] = [queue_version, songs!.map((s) => s.key), index];
    if (current()?.key !== was) this.target = null;
    save(position);
  }

  /** Something of the player changed: if the room doesn't know, it was done here. */
  noticed() {
    if (!this.code || !this.member || this.telling) return;
    if (!player.queue.length) return this.leave();
    const keys = keysOf();
    if (player.index !== this.index || keys.length !== this.keys.length || keys.some((k, i) => k !== this.keys[i]))
      return void this.tell({ songs: player.queue.map(toSong), index: player.index, paused: player.paused, position: Math.max(0, player.position) }, keys);
    const key = current()!.key;
    if (this.seek) {
      const { key: of, position } = this.seek;
      this.seek = null;
      if (of === key) return void this.tell({ key, position, paused: player.paused });
    }
    if (player.paused === this.paused) return;
    const [time, length] = [sound.audio()?.currentTime ?? 0, sound.length()];
    if (player.paused && length > 0 && time >= length - 1) return; // a song that ends pauses first
    void this.tell({ key, paused: player.paused, position: time });
  }

  private async tell(change: { songs?: RoomSong[]; index?: number; key?: string; paused: boolean; position: number }, keys?: string[]) {
    const { code } = this;
    this.telling = true;
    this.heard = { state: { position: change.position, running: !change.paused }, at: now() }; // at once here
    let lost = false;
    try {
      const state = await post<ListenState>(`/api/listen-together/${code}`, { member: this.member, queue_version: this.queue, ...change });
      if (this.code !== code) return;
      if (keys) [this.queue, this.keys, this.index] = [state.queue_version, keys, change.index!];
      this.paused = state.paused;
      this.least = Math.max(this.least, state.version);
      if (state.songs && !this.waiting) this.waiting = state;
    } catch (e) {
      if (this.code !== code) return;
      if (e instanceof ApiError && e.status === 409) { // somebody else was first
        const now = e.data as unknown as ListenState;
        const added = lateAdditions(player.queue, this.keys, now.songs!);
        this.adopt(now);
        [player.paused, this.paused, this.least] = [now.paused, now.paused, now.version];
        this.heard = { state: { position: now.position, running: !now.paused }, at: performance.now() / 1000 };
        player.queue.push(...added);
        save(now.position);
      } else lost = true;
    } finally {
      if (this.code === code) this.telling = false;
    }
    if (lost) { // its events say how it is now, or that it is gone
      this.queue = 0;
      return void setTimeout(() => this.code === code && this.connect(), 2000);
    }
    const waiting = this.waiting;
    this.waiting = null;
    const mine = keysOf().join() !== this.keys.join() || player.index !== this.index || player.paused !== this.paused || this.seek; // done meanwhile
    if (waiting && !mine) this.take(waiting);
    else if (waiting?.songs && waiting.queue_version !== this.queue) this.take(waiting);
    this.noticed();
  }

  /** Keeps the song where the room is. */
  step(fresh = false) {
    const audio = sound.audio();
    if (!this.heard || !audio || audio.readyState < 1 || this.telling || this.seek || current()?.key !== this.keys[this.index]) return;
    const { seek, rate } = follow(this.heard, now(), { time: audio.currentTime, duration: sound.length() });
    if (seek !== null && this.target === null && (fresh || now() - this.soughtAt > 3)) {
      this.soughtAt = now();
      audio.currentTime = this.target = seek;
    }
    if (audio.playbackRate !== rate) audio.playbackRate = rate;
  }
  /** The place in the song changed: by us, or by whoever listens. */
  sought() {
    const audio = sound.audio();
    if (!this.heard || !audio || (this.target !== null && Math.abs(audio.currentTime - this.target) < 1)) return;
    if (!jumped(this.heard, now(), { time: audio.currentTime, duration: sound.length() })) return;
    this.target = null;
    this.heard = { state: { ...this.heard.state, position: audio.currentTime }, at: now() };
    this.seek = { key: current()!.key, position: audio.currentTime };
    this.noticed();
  }
  arrived() {
    this.target = null;
  }
  /** Where the song is now, to start it there. */
  get position() {
    return this.heard ? Math.max(0, expected(this.heard, now())) : 0;
  }
}
export const listening = new Listening();

export const listenRooms = () => get<ListenState[]>('/api/listen-together');
export async function startListening() {
  try {
    await listening.start();
    return true;
  } catch (e) {
    toast(message(e), false);
    return false;
  }
}
