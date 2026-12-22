import { get } from './api';

// SYS-01: the server's resource use, the last 60 seconds of it. The sidebar widget polls; the Performance page reads the same copy.
export interface LoadSample {
  time: string;
  cpu: number | null; memory_used: number | null; memory_total: number | null; // null when the server has no /proc (not Linux)
  app_cpu: number; app_memory: number;
  encoder_cpu: number; encoder_memory: number; encoder_processes: number;
  cpu_cores: number[] | null; // SYS-03: each core's own use
}

/** `encodes` (ENC-27): how far each file encoding now is, 0–1; null while that isn't known. */
interface Load { cores: number; samples: LoadSample[]; encodes: (number | null)[] }
export const load = $state<Load>({ cores: 0, samples: [], encodes: [] });

export async function loadLoad() {
  Object.assign(load, await get<Load>('/api/system/load'));
}

export const pct = (n: number | null | undefined) => (n == null ? '—' : `${Math.round(n)}%`);

/** CSS colour for a percentage: accent, then warning from 80 %, error from 95 %. */
export const level = (n: number | null | undefined) => ((n ?? 0) >= 95 ? 'var(--error)' : (n ?? 0) >= 80 ? 'var(--warning)' : 'var(--accent)');
