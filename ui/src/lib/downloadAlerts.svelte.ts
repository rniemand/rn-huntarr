// UI-39: a browser notification when a SABnzbd download finishes (or fails) while RnHuntarr's tab is in the background.
// Turned on per browser (it needs the browser's permission); while on, SABnzbd's history is checked every 30 seconds.
import { get } from './api';
import type { SabInstance, SabHistoryResult } from './sabnzbd';

const key = 'rn-huntarr.download-alerts';
const supported = 'Notification' in window;
export const downloadAlerts = $state({ on: supported && localStorage.getItem(key) === '1' && Notification.permission === 'granted' });

/** Turns the alerts on (asking the browser first) or off; returns why it couldn't, or null. */
export async function setDownloadAlerts(on: boolean): Promise<string | null> {
  if (on && !supported) return "This browser can't show notifications.";
  if (on && (await Notification.requestPermission()) !== 'granted') return 'Notifications are blocked for RnHuntarr in this browser’s site settings.';
  downloadAlerts.on = on;
  localStorage.setItem(key, on ? '1' : '0');
  return null;
}

/** Checks every 30 seconds until the returned function is called. Downloads already in the history when it starts are not announced. */
export function watchDownloads(): () => void {
  const seen = new Set<string>();
  let first = true;
  async function check() {
    try {
      const instances = (await get<SabInstance[]>('/api/sabnzbd/instances')).filter((i) => i.enabled && i.id);
      for (const i of instances) {
        const r = await get<SabHistoryResult>(`/api/sabnzbd/instances/${i.id}/history?page=1&page_size=20`);
        for (const e of r.history?.entries ?? []) {
          const id = `${i.id}:${e.id}`;
          if (!e.completed || seen.has(id)) continue;
          seen.add(id);
          if (first || !document.hidden) continue;
          const failed = e.status.toLowerCase() === 'failed';
          new Notification(failed ? 'Download failed' : 'Downloaded', { body: `${e.name}${failed && e.fail_message ? `\n${e.fail_message}` : ''}`, tag: id });
        }
      }
      first = false;
    } catch {
      // try again next time
    }
  }
  check();
  const timer = setInterval(check, 30_000);
  return () => clearInterval(timer);
}
