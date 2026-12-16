import { get } from './api';

// SYS-01: the server's resource use, the last 60 seconds of it. The sidebar widget polls; the Performance page reads the same copy.
export interface LoadSample {
  time: string;
  cpu: number | null; memory_used: number | null; memory_total: number | null; // null when the server has no /proc (not Linux)
  app_cpu: number; app_memory: number;
  encoder_cpu: number; encoder_memory: number; encoder_processes: number;
}

export const load = $state<{ cores: number; samples: LoadSample[] }>({ cores: 0, samples: [] });

export async function loadLoad() {
  Object.assign(load, await get<{ cores: number; samples: LoadSample[] }>('/api/system/load'));
}

export const pct = (n: number | null | undefined) => (n == null ? '—' : `${Math.round(n)}%`);

/** CSS colour for a percentage: accent, then warning from 80 %, error from 95 %. */
export const level = (n: number | null | undefined) => ((n ?? 0) >= 95 ? 'var(--error)' : (n ?? 0) >= 80 ? 'var(--warning)' : 'var(--accent)');
