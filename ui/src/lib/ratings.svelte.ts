import { api, get, put } from './api';
import type { QueueItem } from './player.svelte';

// RATE-01: the signed-in user's 1–5 song ratings, saved in RnHuntarr. Loaded once per page load, on first use; a change shows at once.
const ratings = $state<Record<string, number>>({});
let loaded: Promise<void> | null = null;
const key = (instanceId: string, trackId: number) => `${instanceId}:${trackId}`;

export function loadRatings() {
  loaded ??= get<{ instance_id: string; track_id: number; rating: number }[]>('/api/ratings')
    .then((list) => list.forEach((r) => (ratings[key(r.instance_id, r.track_id)] = r.rating)))
    .catch(() => {
      loaded = null; // try again next time
    });
  return loaded;
}

/** 0 when not rated. */
export const ratingOf = (item: Pick<QueueItem, 'instanceId' | 'trackId'>) =>
  item.trackId == null ? 0 : (ratings[key(item.instanceId, item.trackId)] ?? 0);

/** RATE-02: whether the user has rated any song of this instance (so a page knows whether to fetch tracks to summarise). */
export const ratedIn = (instanceId: string) => Object.keys(ratings).some((k) => k.startsWith(`${instanceId}:`));

/** RATE-02: how many of these tracks are rated, and their average rating (0 when none). */
export function summary(instanceId: string, trackIds: number[]) {
  let [sum, n] = [0, 0];
  for (const t of trackIds) {
    const r = ratings[key(instanceId, t)];
    if (r) [sum, n] = [sum + r, n + 1];
  }
  return { n, avg: n ? sum / n : 0 };
}

/** Rates the track 1–5, or clears it with 0; on failure it goes back and the error is thrown. */
export async function rate(item: Pick<QueueItem, 'instanceId' | 'trackId'>, rating: number) {
  if (item.trackId == null) return;
  const k = key(item.instanceId, item.trackId);
  const was = ratings[k];
  if (rating) ratings[k] = rating;
  else delete ratings[k];
  const url = `/api/instances/${item.instanceId}/ratings/${item.trackId}`;
  try {
    await (rating ? put(url, { rating }) : api('DELETE', url));
  } catch (e) {
    if (was) ratings[k] = was;
    else delete ratings[k];
    throw e;
  }
}
