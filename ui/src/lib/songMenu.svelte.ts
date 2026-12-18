// UI-31: one menu of song actions, opened by right-clicking a row in a song table or by its ⋮ button.
import type { QueueItem } from './player.svelte';

/** What a page adds to the menu for its own rows (Lyrics on an album, Move up in a playlist). */
export interface SongAction { label: string; run: () => unknown; disabled?: boolean }
export const songMenu = $state({ item: null as QueueItem | null, extra: [] as SongAction[], x: 0, y: 0 });

/** Right-click on a row (not on a link, which keeps the browser's menu; nor with Shift), or a click on a ⋮ button. */
export function openSongMenu(e: MouseEvent, item: QueueItem, extra: SongAction[] = []) {
  if (e.type === 'contextmenu' && (e.shiftKey || (e.target instanceof Element && e.target.closest('a, input')))) return;
  e.preventDefault();
  const button = e.type === 'click' && e.currentTarget instanceof Element ? e.currentTarget.getBoundingClientRect() : null;
  [songMenu.x, songMenu.y] = button ? [button.right, button.bottom] : [e.clientX, e.clientY];
  [songMenu.item, songMenu.extra] = [item, extra];
}

export const closeSongMenu = () => (songMenu.item = null);
