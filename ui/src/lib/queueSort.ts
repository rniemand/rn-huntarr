import { lasts } from './media';
import { byTitle } from './titleSort';

interface Item { title: string; tracked_status: string | null; status: string | null; size: number; size_left: number; time_left: string | null }

/** The *arrs' "d.hh:mm:ss" in seconds; what has none goes last. */
export function seconds(left: string | null): number {
  const [, d, h, m, s] = left?.match(/^(?:(\d+)\.)?(\d+):(\d+):(\d+)/) ?? [];
  return h === undefined ? Infinity : Number(d ?? 0) * 86_400 + Number(h) * 3600 + Number(m) * 60 + Number(s);
}
/** HOME-24: the same to read: "1 day 2 h", "2 h 5 min". */
export function timeLeft(left: string | null): string {
  const s = seconds(left);
  if (!Number.isFinite(s) || s === 0) return '—';
  if (s < 60) return 'under a minute';
  const days = Math.floor(s / 86_400);
  if (!days) return lasts(Math.round(s / 60))!;
  const h = Math.floor((s % 86_400) / 3600);
  return `${days} ${days === 1 ? 'day' : 'days'}${h ? ` ${h} h` : ''}`;
}
/** SAB-28: how far SABnzbd itself says a download is. */
export interface Progress { status: string; percentage: number; time_left: string }
const stages: Record<string, string> = { Downloading: 'downloading', Paused: 'paused', Queued: 'queued' };
/** The *arr's item with what SABnzbd says now. Never back from what the *arr has: it may have looked later. */
export function withProgress<T extends Item>(item: T, now: Progress | undefined): T {
  if (!now || !stages[now.status] || !['downloading', 'paused', 'queued'].includes(item.status ?? '')) return item;
  return { ...item, status: stages[now.status], time_left: now.time_left || item.time_left, size_left: Math.min(item.size_left, item.size * (1 - now.percentage / 100)) };
}
const trouble = (i: Item) => (i.tracked_status === 'error' || i.status === 'failed' ? 0 : i.tracked_status === 'warning' || i.status === 'warning' ? 1 : 2);
const done = (i: Item) => (i.size > 0 ? 1 - i.size_left / i.size : 0);
const less = (a: number, b: number) => (a === b ? 0 : a < b ? -1 : 1); // Infinity - Infinity isn't 0

/** HOME-23: the orders of an *arr's download queue; '' is the *arr's own. */
export const queueOrders = {
  '': 'Queue order', problems: 'Problems first', soonest: 'Done soonest', least: 'Least finished', size: 'Largest first', title: 'A–Z',
};
export type QueueOrder = keyof typeof queueOrders;
export function sortQueue<T extends Item>(items: T[], order: QueueOrder): T[] {
  if (!order) return items;
  const by: Record<Exclude<QueueOrder, ''>, (a: T, b: T) => number> = {
    problems: (a, b) => trouble(a) - trouble(b), soonest: (a, b) => less(seconds(a.time_left), seconds(b.time_left)),
    least: (a, b) => done(a) - done(b), size: (a, b) => b.size - a.size, title: (a, b) => byTitle(a.title, b.title),
  };
  return [...items].sort(by[order]);
}
