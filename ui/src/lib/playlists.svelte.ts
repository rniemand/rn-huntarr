import { get, post, message } from './api';
import { formatCount } from './count';
import { findTitles } from './library';

// QUEUE-02: the playlists (saved queues), shared by My Songs' side panel and the album page's Add to playlist.
export interface Playlist { id: number; name: string; track_count: number; updated_at: string; auto?: boolean; // auto: QUEUE-24
  shared?: boolean; owner?: string | null } // QUEUE-25; owner: whose shared playlist it is; null: your own
/** A song as the server saves it in a playlist. */
export interface SongIn { instance_id: string; track_id: number; artist_id: number; album_id: number; title: string; artist: string; album: string }

export const playlists = $state<{ list: Playlist[] | null; error: string }>({ list: null, error: '' });

export const loadPlaylists = () => get<Playlist[]>('/api/saved-queues')
  .then((list) => { playlists.list = list; playlists.error = ''; })
  .catch((e) => { playlists.error = message(e); });

/** QUEUE-21: with more playlists than this there's a box to find one. */
export const manyPlaylists = () => (playlists.list?.length ?? 0) > 7;
export const findPlaylists = (text: string) =>
  (manyPlaylists() ? findTitles((playlists.list ?? []).map((p) => ({ ...p, title: p.name })), text) : playlists.list ?? []);
/** QUEUE-25: "Kim's", "Shared" or nothing. */
export const sharing = (p: Pick<Playlist, 'shared' | 'owner'>) => (p.owner ? `${p.owner}'s` : p.shared ? 'Shared' : '');
/** QUEUE-24: those songs can be added to: one that fills itself takes none. */
export const ownPlaylists = () => (playlists.list ?? []).filter((p) => !p.auto);

/** QUEUE-07: the My Songs list last open (/liked, /disliked, /queues or /queues/{id}), kept in this browser: the sidebar's My Songs opens it. */
const lastKey = 'rn-huntarr.my-songs';
export const mySongs = $state({ path: localStorage.getItem(lastKey) ?? '/liked' });
export function rememberMySongs(path: string) {
  mySongs.path = path;
  localStorage.setItem(lastKey, path);
}

export const songCount = (n: number) => `${formatCount(n)} ${n === 1 ? 'song' : 'songs'}`;

/** QUEUE-03: adds songs to the end of a playlist (ones it has already are skipped); says what happened. */
export async function addToPlaylist(p: Pick<Playlist, 'id' | 'name'>, songs: SongIn[]): Promise<string> {
  const r = await post<{ added: number; skipped: number }>(`/api/saved-queues/${p.id}/tracks`, songs);
  loadPlaylists();
  return `Added ${songCount(r.added)} to “${p.name}”${r.skipped ? ` (${songCount(r.skipped)} already in it)` : ''}.`;
}

/** QUEUE-04/15: the drag data of song rows, so a playlist in the side panel can take them. */
export const SONG_DRAG = 'application/x-rn-huntarr-songs';
export function dragSongs(e: DragEvent, songs: SongIn[]) {
  e.dataTransfer?.setData(SONG_DRAG, JSON.stringify(songs));
  e.dataTransfer?.setData('text/plain', songs.map((s) => `${s.artist} – ${s.title}`).join('\n'));
}
