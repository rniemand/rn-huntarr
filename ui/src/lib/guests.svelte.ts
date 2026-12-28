// PLAY-51: guests add songs to the queue of this page's player, which asks for them every few seconds while it is open.
import { api, ApiError, get, message, post } from './api';
import { current, entry, playAsked, player } from './player.svelte';
import { toast } from './toast.svelte';

export interface Song { instance_id: string; track_id: number; track_file_id: number; artist_id: number; album_id: number; title: string; artist: string; album: string; image: string | null }
interface Asked { id: number; by: string; song: Song }
interface Started { url: string; qr_code: string | null; ends: string; taken: number }

const key = 'rn-huntarr.guests'; // the last song this page has, so that a reload goes on after it
/** on: this page takes the songs. */
export const guests = $state<{ on: boolean; link: Started | null }>({ on: false, link: null });
let after = 0;
let timer: ReturnType<typeof setInterval> | undefined;
let busy = false;

const keep = () => sessionStorage.setItem(key, String(after));
function end() {
  clearInterval(timer);
  timer = undefined;
  Object.assign(guests, { on: false, link: null });
  sessionStorage.removeItem(key);
}
async function take() {
  if (busy) return;
  busy = true;
  try {
    const now = current();
    const { songs } = await post<{ songs: Asked[] }>('/api/guests/take', { after, title: now?.title ?? null, artist: now?.artist ?? null, next: player.queue.slice(player.index + 1, player.index + 6).map((q) => `${q.title} · ${q.artist}`) });
    const fresh = songs.filter((s) => s.id > after);
    if (!fresh.length || !guests.on) return;
    after = fresh.at(-1)!.id;
    keep();
    playAsked(fresh.map(({ by, song: s }) => entry({ instanceId: s.instance_id, trackFileId: s.track_file_id, trackId: s.track_id, artistId: s.artist_id, albumId: s.album_id,
      title: s.title, artist: s.artist, album: s.album, albumUrl: `/lidarr/${s.instance_id}/${s.artist_id}/${s.album_id}`, cover: s.image, asked: by })));
    toast(fresh.length === 1 ? `${fresh[0].by || 'A guest'} added ${fresh[0].song.title}.` : `Guests added ${fresh.length} songs.`);
  } catch (e) {
    if (e instanceof ApiError && e.status === 404) end(); // over, or stopped on another device
  } finally {
    busy = false;
  }
}
function run() {
  guests.on = true;
  keep();
  timer ??= setInterval(() => void take(), 3000); // also while the tab is hidden: the music plays on there
  void take();
}

/** Also to see the link again. */
export async function letGuests() {
  try {
    const link = await post<Started>('/api/guests', { origin: location.origin });
    if (!guests.on) after = link.taken;
    guests.link = link;
    run();
  } catch (e) {
    toast(message(e), false);
  }
}
export async function stopGuests() {
  try {
    await api('DELETE', '/api/guests');
    end();
  } catch (e) {
    toast(message(e), false);
  }
}
/** After a reload of this page. */
export function resumeGuests() {
  const was = sessionStorage.getItem(key);
  if (was === null || guests.on) return;
  after = Number(was) || 0;
  run();
}
/** Whether guests can add now, on whichever device that was turned on. */
export const guestsOn = async () => (await get<{ on: boolean }>('/api/guests')).on;
