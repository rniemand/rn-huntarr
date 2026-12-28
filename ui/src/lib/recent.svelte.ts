// UI-40: Recently played, the last 50 songs that started playing, newest first (a song played again moves to the top).
// Kept in this browser; as a preference (UI-24) it follows the user to their other browsers.
import { traceless } from './traceless.svelte';
import type { QueueItem } from './player.svelte';

const key = 'rn-huntarr.recent';
const max = 50;
export interface Played { item: Omit<QueueItem, 'key'>; at: string }

function read(): Played[] {
  try {
    const list = JSON.parse(localStorage.getItem(key) ?? '[]');
    return Array.isArray(list) ? list.filter((p) => p?.item?.instanceId && p.item.trackFileId > 0 && typeof p.at === 'string') : [];
  } catch {
    return [];
  }
}
export const recent = $state({ list: read() });

export function played(q: QueueItem) {
  if (traceless()) return;
  const { key: _, ...item } = q;
  const other = (p: Played) => p.item.instanceId !== item.instanceId || p.item.trackFileId !== item.trackFileId;
  recent.list = [{ item, at: new Date().toISOString() }, ...recent.list.filter(other)].slice(0, max);
  localStorage.setItem(key, JSON.stringify(recent.list));
}

/** Empties the list; returns a function that puts it back (Undo). */
export function clearRecent() {
  const before = recent.list;
  recent.list = [];
  localStorage.removeItem(key);
  return () => {
    recent.list = before;
    localStorage.setItem(key, JSON.stringify(before));
  };
}
