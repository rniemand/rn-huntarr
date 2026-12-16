import { api, get, put } from './api';
import type { QueueItem } from './player.svelte';

// LIKE-01: liked Lidarr tracks, saved in RnHuntarr. Loaded once per page load, on first use; a like button updates at once.
const keys = $state<Record<string, true>>({});
const dislikedKeys = $state<Record<string, true>>({}); // LIKE-03
let loaded: Promise<void> | null = null;
const key = (instanceId: string, trackId: number) => `${instanceId}:${trackId}`;

export function loadLikes() {
  type Saved = { instance_id: string; track_id: number }[];
  loaded ??= Promise.all([get<Saved>('/api/likes'), get<Saved>('/api/dislikes')])
    .then(([likes, dislikes]) => {
      likes.forEach((l) => (keys[key(l.instance_id, l.track_id)] = true));
      dislikes.forEach((l) => (dislikedKeys[key(l.instance_id, l.track_id)] = true));
    })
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
  const wasDisliked = !!dislikedKeys[k];
  if (like) keys[k] = true;
  else delete keys[k];
  delete dislikedKeys[k]; // the server undoes a dislike on a like
  try {
    await (like
      ? put(url, { title: item.title, artist: item.artist, album: item.album, artist_id: item.artistId ?? 0, album_id: item.albumId ?? 0 })
      : api('DELETE', url));
  } catch (e) {
    if (like) delete keys[k];
    else keys[k] = true;
    if (wasDisliked) dislikedKeys[k] = true;
    throw e;
  }
}

export const isDisliked = (item: Pick<QueueItem, 'instanceId' | 'trackId'>) =>
  item.trackId != null && !!dislikedKeys[key(item.instanceId, item.trackId)];

/** LIKE-03: dislikes the track (which unlikes it); on failure both go back and the error is thrown. */
export async function dislike(item: QueueItem) {
  if (item.trackId == null) return;
  const k = key(item.instanceId, item.trackId);
  const wasLiked = !!keys[k];
  dislikedKeys[k] = true;
  delete keys[k];
  try {
    await put(`/api/instances/${item.instanceId}/dislikes/${item.trackId}`,
      { title: item.title, artist: item.artist, album: item.album, artist_id: item.artistId ?? 0, album_id: item.albumId ?? 0 });
  } catch (e) {
    delete dislikedKeys[k];
    if (wasLiked) keys[k] = true;
    throw e;
  }
}

/** LIKE-03: takes the dislike off a track. */
export async function undislike(instanceId: string, trackId: number) {
  await api('DELETE', `/api/instances/${instanceId}/dislikes/${trackId}`);
  delete dislikedKeys[key(instanceId, trackId)];
}
