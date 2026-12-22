import { api, get, message, put } from './api';
import type { QueueItem } from './player.svelte';
import { toast } from './toast.svelte';

// SKIP-01/02: the artists and albums the signed-in user leaves out of Shuffle and continuous play, saved in RnHuntarr. Loaded once
// per page load, on first use; a change shows at once.
export interface SkippedArtist { instance_id: string; artist_id: number; artist: string; skipped_at: string }
export interface SkippedAlbum extends SkippedArtist { album_id: number; album: string }
export const skippedArtists = $state<Record<string, SkippedArtist>>({});
export const skippedAlbums = $state<Record<string, SkippedAlbum>>({});
let loaded: Promise<string> | null = null;
const key = (instanceId: string, itemId: number) => `${instanceId}:${itemId}`;

/** Resolves to '', or to what went wrong. */
export function loadSkipped() {
  loaded ??= Promise.all([get<SkippedArtist[]>('/api/skipped-artists'), get<SkippedAlbum[]>('/api/skipped-albums')])
    .then(([artists, albums]) => {
      artists.forEach((a) => (skippedArtists[key(a.instance_id, a.artist_id)] = a));
      albums.forEach((a) => (skippedAlbums[key(a.instance_id, a.album_id)] = a));
      return '';
    })
    .catch((e) => {
      loaded = null; // try again next time
      return message(e);
    });
  return loaded;
}

export const isArtistSkipped = (instanceId: string, artistId?: number) => artistId != null && key(instanceId, artistId) in skippedArtists;
export const isAlbumSkipped = (instanceId: string, albumId?: number) => albumId != null && key(instanceId, albumId) in skippedAlbums;
/** Whether Shuffle and continuous play leave the song out. */
export const isSkipped = (song: Pick<QueueItem, 'instanceId' | 'artistId' | 'albumId'>) =>
  isArtistSkipped(song.instanceId, song.artistId) || isAlbumSkipped(song.instanceId, song.albumId);

/** Skips it, or stops skipping, and says so with an Undo; a failure puts it back, says why and returns the message. */
async function toggle<T extends SkippedArtist>(store: Record<string, T>, k: string, url: string, name: string, item: T) {
  const was = store[k];
  if (was) delete store[k];
  else store[k] = item;
  try {
    await (was ? api('DELETE', url) : put(url, item));
    toast(was ? `${name} can come up in Shuffle and continuous play again.` : `Shuffle and continuous play now skip ${name}.`, true,
      { label: 'Undo', run: () => toggle(store, k, url, name, item) });
  } catch (e) {
    if (was) store[k] = was;
    else delete store[k];
    toast(message(e), false);
    return message(e);
  }
}

export const toggleArtist = (instanceId: string, artistId: number, artist: string) =>
  toggle(skippedArtists, key(instanceId, artistId), `/api/instances/${instanceId}/skipped-artists/${artistId}`, artist,
    { instance_id: instanceId, artist_id: artistId, artist, skipped_at: new Date().toISOString() });
export const toggleAlbum = (instanceId: string, albumId: number, album: string, artistId: number, artist: string) =>
  toggle(skippedAlbums, key(instanceId, albumId), `/api/instances/${instanceId}/skipped-albums/${albumId}`, album,
    { instance_id: instanceId, album_id: albumId, album, artist_id: artistId, artist, skipped_at: new Date().toISOString() });
