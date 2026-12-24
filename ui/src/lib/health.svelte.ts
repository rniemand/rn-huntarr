import { api, get, post } from './api';

// HEALTH-03/04: each app's own problems, as RnHuntarr last checked them (every 5 minutes on the server).
export type HealthLevel = 'error' | 'warning' | 'notice';
export interface HealthIssue { source: string; level: HealthLevel; message: string; link: string | null }
/** DISK-01: the space on a root folder's disk, in bytes. */
export interface DiskFolder { path: string; free: number; total: number | null; low: boolean; full_in_days: number | null }
/** DISK-03: "full in about 5 weeks". */
export const fullIn = (days: number) => `full in about ${days < 14 ? `${Math.max(1, days)} ${days < 2 ? 'day' : 'days'}` : days < 70 ? `${Math.round(days / 7)} weeks` : `${Math.round(days / 30.4)} months`}`;
export interface InstanceHealth {
  instance_id: string; app: string; name: string; url: string; online: boolean; checked_at: string; error: string | null;
  issues: HealthIssue[]; hidden: number;
  hidden_issues: HealthIssue[]; // HEALTH-07: not in issues, badges or dots
  disks: DiskFolder[]; // DISK-01
}

/** `open`: the instance whose issues the dialog shows. */
export const health = $state<{ list: InstanceHealth[]; open: string | null }>({ list: [], open: null });

export const PROWLARR_ID = '00000000-0000-0000-0000-00000000b001';
export const toneOf: Record<HealthLevel, string> = { error: 'bad', warning: 'warn', notice: 'muted' };

export async function loadHealth() {
  health.list = await get<InstanceHealth[]>('/api/health');
}

export async function checkHealth() {
  health.list = await post<InstanceHealth[]>('/api/health/check');
}

/** HEALTH-07: hide an issue (until it goes away and comes back) or show it again. */
export async function setHidden(h: InstanceHealth, issue: HealthIssue, hide: boolean) {
  await api(hide ? 'POST' : 'DELETE', '/api/health/hide', { instance_id: h.instance_id, source: issue.source, message: issue.message });
  await loadHealth();
}

export const healthOf = (id: string) => health.list.find((h) => h.instance_id === id) ?? null;

/** HEALTH-05: the worst error or warning among an app's reachable instances, for the sidebar dot. */
export function appLevel(app: string): 'error' | 'warning' | null {
  const levels = health.list.filter((h) => h.app === app && h.online).flatMap((h) => h.issues.map((i) => i.level));
  return levels.includes('error') ? 'error' : levels.includes('warning') ? 'warning' : null;
}

/** HEALTH-08: the newer of the hunt loop's last look and the health check's. */
export function onlineOf(id: string, loopOnline: boolean | null, loopAt: string | null): boolean | null {
  const h = healthOf(id);
  if (!h || (loopAt && new Date(loopAt) >= new Date(h.checked_at))) return loopOnline;
  return h.online;
}
