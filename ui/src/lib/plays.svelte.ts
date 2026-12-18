import { get, post } from './api';
import type { QueueItem } from './player.svelte';

// PLAY-29: how often the signed-in user has played each song, saved in RnHuntarr. Loaded once per page load, on first use.
type Song = Pick<QueueItem, 'instanceId' | 'trackId'>;
interface Plays { instance_id: string; track_id: number; count: number }
const plays = $state<Record<string, number>>({});
let loaded: Promise<void> | null = null;
const set = (p: Plays) => (plays[`${p.instance_id}:${p.track_id}`] = p.count);

export function loadPlays() {
  loaded ??= get<Plays[]>('/api/plays').then((list) => list.forEach(set)).catch(() => {
    loaded = null; // try again next time
  });
}

export const playsOf = (item: Song) => plays[`${item.instanceId}:${item.trackId}`] ?? 0;

/** Counts one play. A song queued before track ids were kept has none, so it isn't counted; nor is one while RnHuntarr is out of reach. */
export function countPlay(item: Song) {
  if (item.trackId != null) post<Plays>(`/api/instances/${item.instanceId}/plays/${item.trackId}`).then(set).catch(() => {});
}
