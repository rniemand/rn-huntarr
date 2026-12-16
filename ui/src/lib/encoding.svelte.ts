import { get } from './api';

// ENC-07: the encoder's state the sidebar needs (its link shows only while encoding is on, with the queue count).
export const encoding = $state({ enabled: false, paused: false, queued: 0, running: 0 });

export interface EncodeJob {
  id: number; instance_id: string; album_id: number; artist_id: number; source_path: string; output_path: string | null; backup_path: string | null;
  format: string; quality: string; status: 'queued' | 'running' | 'done' | 'skipped' | 'failed' | 'cancelled' | 'restored';
  message: string | null; size_before: number | null; size_after: number | null; created_at: string; finished_at: string | null;
}
export interface EncodeQueue { enabled: boolean; paused: boolean; queued: number; running: number; finished: number; active: EncodeJob[]; recent: EncodeJob[] }

/** Reads the queue (limit 0: counts only) and keeps the sidebar's copy current. */
export async function loadEncoding(limit = 0) {
  const q = await get<EncodeQueue>(`/api/encoding/queue?limit=${limit}`);
  Object.assign(encoding, { enabled: q.enabled, paused: q.paused, queued: q.queued, running: q.running });
  return q;
}
