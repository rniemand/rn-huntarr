import { get } from './api';
import { navigate } from './router.svelte';
import { toast } from './toast.svelte';

// ENC-07: the job queue's state the sidebar and library pages need.
// VENC-01: sonarr / radarr: whether video encoding is on for that app.
export const encoding = $state({ enabled: false, sonarr: false, radarr: false, format: '', container: 'mkv', paused: false, queued: 0, running: 0 });

export interface EncodeJob {
  id: number; instance_id: string; app: 'sonarr' | 'radarr' | 'lidarr'; album_id: number; artist_id: number; source_path: string; output_path: string | null; backup_path: string | null;
  format: string; // 'subtitles' or 'audio' (SUBS-08/11): not an encode, but the file's non-English ones to go; 'container' (VENC-24): the file to put into the one in `quality`
  quality: string; status: 'queued' | 'running' | 'done' | 'skipped' | 'failed' | 'cancelled' | 'restored' | 'held';
  message: string | null; size_before: number | null; size_after: number | null; created_at: string; finished_at: string | null;
  command: string | null; // ENC-09
  progress: number | null; // VENC-10: while it encodes, 0–1
  eta_seconds: number | null; // ENC-13: time left while it encodes, once it can be estimated
}
export interface EncodeQueue {
  enabled: boolean; sonarr: boolean; radarr: boolean; held: number; format: string; container: string; paused: boolean; queued: number; running: number; failed: number; finished: number; matching: number; active: EncodeJob[]; recent: EncodeJob[];
  progress: number | null; // ENC-10: the file encoding now, 0–1
  watching: boolean; // ENC-47: encodes wait until nobody watches a video
  low_memory: boolean; // VENC-21/22: the next file waits for free memory or threads
}

/** ENC-45: says what was queued to encode, with a way to the queue; or why nothing was. */
export const toastQueued = (n: number, queued: string, nothing: string) =>
  toast(n ? queued : nothing, true, n ? { label: 'View jobs', run: () => navigate('/jobs') } : undefined);

export const fileName = (path: string) => path.split(/[\\/]/).pop() ?? path;
export const isContainer = (j: EncodeJob) => j.format === 'container';
/** Changes the library file in its place; its original is kept beside it. */
export const isRemoval = (j: EncodeJob) => j.format === 'subtitles' || j.format === 'audio' || isContainer(j);
/** The library page a file came from: its Lidarr album, Sonarr season (VENC-02: album_id is the season) or Radarr movie. */
export const pageOf = (j: EncodeJob) => (j.app === 'radarr' ? `/radarr/${j.instance_id}/${j.artist_id}` : `/${j.app}/${j.instance_id}/${j.artist_id}/${j.album_id}`);
export const jobLabel = (j: EncodeJob) => (isContainer(j) ? `Convert to ${j.quality.toUpperCase()}` : isRemoval(j) ? `Remove non-English ${j.format}` : j.app === 'lidarr' ? `Encode to ${j.format.toUpperCase()} ${j.quality}` : `Encode to ${j.quality} (${j.format.toUpperCase()})`);

/** Reads the queue (limit 0: counts only; `filter`: ENC-36, `&q=` and so on) and keeps the sidebar's copy current. */
export async function loadEncoding(limit = 0, activePage = 1, recentPage = 1, filter = '') {
  const q = await get<EncodeQueue>(`/api/encoding/queue?limit=${limit}&active_page=${activePage}&recent_page=${recentPage}${filter}`);
  Object.assign(encoding, { enabled: q.enabled, sonarr: q.sonarr, radarr: q.radarr, format: q.format, container: q.container, paused: q.paused, queued: q.queued, running: q.running });
  return q;
}
