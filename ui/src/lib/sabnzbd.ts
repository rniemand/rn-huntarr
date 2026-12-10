// SABnzbd instances and queue (SPEC §21, SAB-01..06).

export interface SabInstance {
  id: string | null; // null = not saved yet
  name: string;
  api_url: string;
  has_api_key: boolean;
  enabled: boolean;
  primary: boolean; // SAB-06: shown on Home; set via POST .../primary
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
}

export interface SabQueue {
  status: string;
  paused: boolean;
  kb_per_sec: number;
  size_left: string;
  time_left: string;
  total_items: number;
  version: string | null;
  items: SabItem[];
}

export interface SabQueueResult {
  online: boolean;
  error: string | null;
  queue: SabQueue | null;
}

export function speed(kbPerSec: number): string {
  if (kbPerSec >= 1024 * 1024) return `${(kbPerSec / 1024 / 1024).toFixed(1)} GB/s`;
  if (kbPerSec >= 1024) return `${(kbPerSec / 1024).toFixed(1)} MB/s`;
  return `${Math.round(kbPerSec)} KB/s`;
}
