import { get } from './api';

/** REFRESH-01: how often the UI reloads each app's data, in seconds; the general settings hold them (same defaults). */
export const refreshDefaults = {
  sonarr_status_refresh: 30, sonarr_stats_refresh: 60, sonarr_queue_refresh: 30,
  radarr_status_refresh: 30, radarr_stats_refresh: 60, radarr_queue_refresh: 30,
  lidarr_status_refresh: 30, lidarr_stats_refresh: 60, lidarr_queue_refresh: 30,
  sabnzbd_queue_refresh: 3, sabnzbd_stats_refresh: 15, sabnzbd_history_refresh: 30,
  prowlarr_status_refresh: 30, prowlarr_sent_refresh: 30,
  profilarr_status_refresh: 30,
};
export type RefreshKey = keyof typeof refreshDefaults;

/** The saved intervals, the defaults until they load; reactive, so timers set up in an $effect follow a change. */
export const refresh = $state({ ...refreshDefaults });

let loading: Promise<void> | null = null;
/** Loads the saved intervals once per page load (again after a failure). */
export function loadRefresh() {
  loading ??= get<Record<string, unknown>>('/api/settings/general')
    .then((s) => setRefresh(s))
    .catch(() => { loading = null; });
}

export function setRefresh(settings: Record<string, unknown>) {
  for (const key of Object.keys(refreshDefaults) as RefreshKey[]) {
    if (typeof settings[key] === 'number') refresh[key] = settings[key];
  }
}

/** The interval of `key` in ms, read when called, for poller(). */
export const every = (...keys: RefreshKey[]) => () => {
  loadRefresh();
  return Math.min(...keys.map((k) => refresh[k])) * 1000;
};
