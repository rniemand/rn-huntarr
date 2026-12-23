import { get } from './api';

// ENC-07: the job queue's state the sidebar and library pages need.
// VENC-01: sonarr / radarr: whether video encoding is on for that app.
export const encoding = $state({ enabled: false, sonarr: false, radarr: false, format: '', paused: false, queued: 0, running: 0 });

export interface EncodeJob {
  id: number; instance_id: string; app: 'sonarr' | 'radarr' | 'lidarr'; album_id: number; artist_id: number; source_path: string; output_path: string | null; backup_path: string | null;
  format: string; // 'subtitles' or 'audio' (SUBS-08/11): not an encode, but the file's non-English ones to go
  quality: string; status: 'queued' | 'running' | 'done' | 'skipped' | 'failed' | 'cancelled' | 'restored' | 'held';
  message: string | null; size_before: number | null; size_after: number | null; created_at: string; finished_at: string | null;
  command: string | null; // ENC-09
  progress: number | null; // VENC-10: while it encodes, 0–1
  eta_seconds: number | null; // ENC-13: time left while it encodes, once it can be estimated
}
export interface EncodeQueue {
  enabled: boolean; sonarr: boolean; radarr: boolean; held: number; format: string; paused: boolean; queued: number; running: number; finished: number; active: EncodeJob[]; recent: EncodeJob[];
  progress: number | null; // ENC-10: the file encoding now, 0–1
  low_memory: boolean; // VENC-21/22: the next file waits for free memory or threads
}

/** Reads the queue (limit 0: counts only) and keeps the sidebar's copy current. */
export async function loadEncoding(limit = 0, activePage = 1, recentPage = 1) {
  const q = await get<EncodeQueue>(`/api/encoding/queue?limit=${limit}&active_page=${activePage}&recent_page=${recentPage}`);
  Object.assign(encoding, { enabled: q.enabled, sonarr: q.sonarr, radarr: q.radarr, format: q.format, paused: q.paused, queued: q.queued, running: q.running });
  return q;
}
