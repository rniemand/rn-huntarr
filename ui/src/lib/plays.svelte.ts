import { ApiError, get, post } from './api';
import { keepPlay, tellPlays } from './latePlays';
import { who } from './offline.svelte';
import { traceless } from './traceless.svelte';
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

/** Counts one play. A song queued before track ids were kept has none, so it isn't counted. One while RnHuntarr is out of reach is told later (PLAY-44). */
export function countPlay(item: Song) {
  const [trackId, user, at] = [item.trackId, who(), new Date().toISOString()];
  if (trackId == null || traceless()) return;
  post<Plays>(`/api/instances/${item.instanceId}/plays/${trackId}`).then(set).catch((e) => { if (user && away(e)) keepPlay({ user, instanceId: item.instanceId, trackId, at }); });
}
const away = (e: unknown) => !(e instanceof ApiError) || e.status === 0 || e.status === 401 || e.status >= 500;
/** PLAY-44: once RnHuntarr answers. One it refuses (its Lidarr is gone) is dropped. */
export const catchUpPlays = () => tellPlays(who(), (p) => post<Plays>(`/api/instances/${p.instanceId}/plays/${p.trackId}?at=${encodeURIComponent(p.at)}`).then((r) => { set(r); return true; }, (e) => !away(e)));
