import { get, post, message } from './api';

// QUEUE-02: the playlists (saved queues), shared by My Songs' side panel and the album page's Add to playlist.
export interface Playlist { id: number; name: string; track_count: number; updated_at: string }
/** A song as the server saves it in a playlist. */
export interface SongIn { instance_id: string; track_id: number; artist_id: number; album_id: number; title: string; artist: string; album: string }

export const playlists = $state<{ list: Playlist[] | null; error: string }>({ list: null, error: '' });

export const loadPlaylists = () => get<Playlist[]>('/api/saved-queues')
  .then((list) => { playlists.list = list; playlists.error = ''; })
  .catch((e) => { playlists.error = message(e); });

export const songCount = (n: number) => `${n.toLocaleString()} ${n === 1 ? 'song' : 'songs'}`;

/** QUEUE-03: adds songs to the end of a playlist (ones it has already are skipped); says what happened. */
export async function addToPlaylist(p: Pick<Playlist, 'id' | 'name'>, songs: SongIn[]): Promise<string> {
  const r = await post<{ added: number; skipped: number }>(`/api/saved-queues/${p.id}/tracks`, songs);
  loadPlaylists();
  return `Added ${songCount(r.added)} to “${p.name}”${r.skipped ? ` (${songCount(r.skipped)} already in it)` : ''}.`;
}

/** QUEUE-04: the drag data of a song row, so a playlist in the side panel can take it. */
export const SONG_DRAG = 'application/x-rn-huntarr-song';
