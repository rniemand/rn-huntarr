// NOTIFY-23: every message to this account, also what no device of theirs showed.
import { get, post } from './api';

export interface InboxMessage { id: number; kind: string; title: string; body: string; url: string; created_at: string; read: boolean; reply?: boolean; from?: number | null }
export const inbox = $state({ unread: 0 });
/** NOTIFY-24: on the icon of the installed app, where the system has a number there; sw.js does it for a message that comes while the app is closed. */
export const setBadge = (unread: number) => void navigator.setAppBadge?.(unread).catch(() => {});
export const loadUnread = async () => setBadge((inbox.unread = (await get<{ unread: number }>('/api/messages/count')).unread));
/** NOTIFY-24: what is about the page that is open has been seen, however it was opened. */
export async function readAbout(url: string) {
  await post('/api/messages/read', { url });
  await loadUnread();
}
