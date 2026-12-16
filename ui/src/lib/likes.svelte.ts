import { api, get, put } from './api';
import type { QueueItem } from './player.svelte';

// LIKE-01: liked Lidarr tracks, saved in RnHuntarr. Loaded once per page load, on first use; a like button updates at once.
const keys = $state<Record<string, true>>({});
let loaded: Promise<void> | null = null;
const key = (instanceId: string, trackId: number) => `${instanceId}:${trackId}`;

export function loadLikes() {
  loaded ??= get<{ instance_id: string; track_id: number }[]>('/api/likes')
    .then((list) => list.forEach((l) => (keys[key(l.instance_id, l.track_id)] = true)))
    .catch(() => {
      loaded = null; // try again next time
    });
  return loaded;
}

export const isLiked = (item: Pick<QueueItem, 'instanceId' | 'trackId'>) => item.trackId != null && !!keys[key(item.instanceId, item.trackId)];

/** Likes or unlikes the track; on failure the button goes back and the error is thrown. */
export async function toggleLike(item: QueueItem) {
  if (item.trackId == null) return;
  const k = key(item.instanceId, item.trackId);
  const url = `/api/instances/${item.instanceId}/likes/${item.trackId}`;
  const like = !keys[k];
  if (like) keys[k] = true;
  else delete keys[k];
  try {
    await (like
      ? put(url, { title: item.title, artist: item.artist, album: item.album, artist_id: item.artistId ?? 0, album_id: item.albumId ?? 0 })
      : api('DELETE', url));
  } catch (e) {
    if (like) delete keys[k];
    else keys[k] = true;
    throw e;
  }
}
