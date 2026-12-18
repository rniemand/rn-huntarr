import { api, post, put } from './api';
import type { QueueItem } from './player.svelte';

// LYR-01: lyrics of Lidarr tracks, found on LRCLIB or typed in, stored by the server. The player shows the current track's;
// an edit in the Lidarr library reaches it at once.
export interface LyricLine { time: number | null; text: string } // seconds; null in unsynced lyrics
export interface Lyrics { text: string; lines: LyricLine[] }
export type LyricsTrack = Pick<QueueItem, 'instanceId' | 'trackId' | 'title' | 'artist' | 'album'>;

const idOf = (t: LyricsTrack) => `${t.instanceId}:${t.trackId}`;
const url = (t: LyricsTrack) => `/api/instances/${t.instanceId}/lyrics/${t.trackId}`;
const playing = $state<{ id: string; lines: LyricLine[] }>({ id: '', lines: [] });

function keep(t: LyricsTrack, lyrics: Lyrics) {
  if (playing.id === idOf(t)) playing.lines = lyrics.lines;
  return lyrics;
}

/** The stored lyrics, else LRCLIB's; `force` asks LRCLIB even when they were deleted or not found before. Duration in seconds. */
export const findLyrics = async (t: LyricsTrack, duration: number, force = false) =>
  keep(t, await post<Lyrics>(`${url(t)}/lookup`, { title: t.title, artist: t.artist, album: t.album, duration: Number.isFinite(duration) ? Math.round(duration) : 0, force }));
export const saveLyrics = async (t: LyricsTrack, text: string) => keep(t, await put<Lyrics>(url(t), { text }));
export async function deleteLyrics(t: LyricsTrack) {
  await api('DELETE', url(t));
  return keep(t, { text: '', lines: [] });
}

/** LYR-02: the player loaded this track. No lyrics, or no answer, just means no expander. */
export function loadPlaying(t: LyricsTrack, duration: number) {
  if (playing.id !== idOf(t)) [playing.id, playing.lines] = [idOf(t), []];
  if (t.trackId != null) findLyrics(t, duration).catch(() => {});
}
export const playingLyrics = (t: LyricsTrack | null) => (t && playing.id === idOf(t) ? playing.lines : []);
