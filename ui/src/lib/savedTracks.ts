import { cover, type ArrImage } from './library';
import { entry, playNow, type QueueItem } from './player.svelte';
import { isSkipped, loadSkipped } from './skipped.svelte';
import { toast } from './toast.svelte';

// LIKE-02 / QUEUE-01: a saved Lidarr track (a like, a saved queue's song) as the server resolves it: track_file_id 0 when it
// can't be played now.
export interface SavedTrack {
  instance_id: string; track_id: number; track_file_id: number; title: string; artist: string; album: string;
  artist_id: number; album_id: number; album_images: ArrImage[] | null;
}

/** A queue entry for a saved track. */
export const toItem = (s: SavedTrack): QueueItem => entry({
  instanceId: s.instance_id, trackFileId: s.track_file_id, trackId: s.track_id, artistId: s.artist_id, albumId: s.album_id,
  title: s.title || 'Track', artist: s.artist, album: s.album, albumUrl: `/lidarr/${s.instance_id}/${s.artist_id}/${s.album_id}`,
  cover: cover(s.instance_id, s.album_images, 'cover'),
});

/** What the server saves of a song (null for a queue entry saved before likes, which has no track id). */
export const toSaved = (q: QueueItem) => q.trackId == null ? null : {
  instance_id: q.instanceId, track_id: q.trackId, artist_id: q.artistId ?? 0, album_id: q.albumId ?? 0, title: q.title, artist: q.artist, album: q.album,
};
export const savedOf = (s: SavedTrack) => ({ instance_id: s.instance_id, track_id: s.track_id, artist_id: s.artist_id, album_id: s.album_id,
  title: s.title, artist: s.artist, album: s.album });

/** A copy with fresh queue keys: the same song can be queued more than once. */
export const fresh = (items: QueueItem[]) => items.map(({ key: _, ...rest }) => entry(rest));

/** Plays a list in a random order, without the artists and albums the user skips (SKIP-01/02). */
export async function shufflePlay(items: QueueItem[]) {
  await loadSkipped();
  const rest = items.filter((i) => !isSkipped(i));
  if (rest.length) playNow(shuffled(rest));
  else toast('Nothing to shuffle: these songs are all disliked, or by artists or on albums you skip.', false);
}

function shuffled<T>(items: T[]): T[] {
  const a = [...items];
  for (let i = a.length - 1; i > 0; i--) {
    const j = Math.floor(Math.random() * (i + 1));
    [a[i], a[j]] = [a[j], a[i]];
  }
  return a;
}
