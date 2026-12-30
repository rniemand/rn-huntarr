// SABnzbd instances and queue (SPEC §21, SAB-01..06).

export interface SabInstance {
  id: string | null; // null = not saved yet
  name: string;
  api_url: string;
  has_api_key: boolean;
  enabled: boolean;
  primary: boolean; // SAB-06: shown on Home; set via POST .../primary
  watching_limit_kb?: number; // SAB-27: 0: none
  slowed?: boolean; // SAB-27: it has that limit now
}

export interface SabItem {
  id: string;
  name: string;
  status: string;
  percentage: number;
  size: string;
  size_left: string;
  time_left: string;
  category: string | null;
  priority: string | null;
  labels: string[]; // SAB-12: why SABnzbd flagged or paused it (ENCRYPTED, DUPLICATE, TOO LARGE, …)
}

export interface SabQueue {
  status: string;
  paused: boolean;
  kb_per_sec: number;
  size_left: string;
  time_left: string;
  total_items: number; // the whole queue
  matching_items: number; // SAB-21: those the search matched, on all pages
  version: string | null;
  limit_kb: number; // SAB-26: 0: none
  items: SabItem[];
}

export interface SabQueueResult {
  online: boolean;
  error: string | null;
  queue: SabQueue | null;
  speeds: SabSpeed[];
}

/** SAB-15: the download speed at one moment (`at`: the server's clock, in ms), oldest first; null where SABnzbd could not be read. */
export interface SabSpeed { at: number; kb: number | null }

/** SAB-07: bytes downloaded today, this week, this month and ever. */
export interface SabStats {
  day: number;
  week: number;
  month: number;
  total: number;
  servers?: SabServer[]; // SAB-13
}

/** SAB-13: one news server's totals and its downloads per day (oldest first, days with data only; `date` is yyyy-MM-dd). */
export interface SabServer {
  name: string; day: number; week: number; month: number; total: number;
  daily: { date: string; bytes: number; articles_tried: number | null; articles_success: number | null }[];
}

export interface SabStatsResult {
  online: boolean;
  error: string | null;
  stats: SabStats | null;
}

/** SAB-26, SAB-27, SCHED-18: the speed limits to choose from, in KB/s. */
export const limitChoices = [1, 2, 5, 10, 20, 50, 100].map((mb) => mb * 1024);

/** LIMIT-03: today's SABnzbd downloads (all enabled instances) against the daily limit; 0 GB is off. */
export interface DailyLimit { limit_gb: number; downloaded: number | null; reached: boolean; resumes_at: string | null; error: string | null }

/** SAB-08: one finished (or post-processing) download; `completed` is null until it is done. */
export interface SabHistoryItem {
  id: string;
  name: string;
  status: string;
  size: string;
  category: string | null;
  fail_message: string | null;
  can_retry: boolean; // SAB-23
  completed: string | null;
  how_long_ago: string;
}

export interface SabHistoryResult {
  online: boolean;
  error: string | null;
  history: { entries: SabHistoryItem[]; total_entries: number; total_pages: number; current_page: number } | null;
}

/** SAB-12: a label that stops its download, or will fail it. */
const badLabels = ['ENCRYPTED', 'TOO LARGE', 'INCOMPLETE', 'UNWANTED', 'FILTERED'];
export const isBadLabel = (l: string) => badLabels.some((b) => l.toUpperCase().startsWith(b));

/** Bytes as e.g. "1.2 GB" (1024-based, as SABnzbd shows them). */
export function bytes(n: number): string {
  const units = ['B', 'KB', 'MB', 'GB', 'TB', 'PB'];
  let i = 0;
  while (n >= 1024 && i < units.length - 1) { n /= 1024; i++; }
  return `${i === 0 ? n : n.toFixed(n >= 100 ? 0 : 1)} ${units[i]}`;
}

export function speed(kbPerSec: number): string {
  if (kbPerSec >= 1024 * 1024) return `${(kbPerSec / 1024 / 1024).toFixed(1)} GB/s`;
  if (kbPerSec >= 1024) return `${(kbPerSec / 1024).toFixed(1)} MB/s`;
  return `${Math.round(kbPerSec)} KB/s`;
}
