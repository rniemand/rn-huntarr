// PLAY-02: the app-wide music player's queue. It lives outside the pages, so music keeps playing while you navigate, and is
// saved in this browser (with the position in the current track), so a reload brings it back, paused.

export interface QueueItem {
  key: string; // unique per queue entry: the same track can be queued twice
  instanceId: string;
  trackFileId: number;
  trackId?: number; // Lidarr's track id, for likes (LIKE-01); absent in queues saved before likes
  artistId?: number;
  albumId?: number;
  title: string;
  artist: string;
  album: string;
  albumUrl: string;
  cover: string | null;
}

const storageKey = 'rn-huntarr.player';
const saved = (() => {
  try {
    const s = JSON.parse(localStorage.getItem(storageKey) ?? 'null');
    return Array.isArray(s?.queue) ? { queue: s.queue as QueueItem[], index: Number(s.index) || 0, position: Number(s.position) || 0 } : null;
  } catch {
    return null;
  }
})();

export const player = $state({
  queue: saved?.queue ?? ([] as QueueItem[]),
  index: Math.min(saved?.index ?? 0, Math.max(0, (saved?.queue.length ?? 1) - 1)),
  paused: true, // never autoplays after a reload: browsers block that anyway
  position: saved?.position ?? 0, // where to start the current track when it loads (a restored queue)
  error: '',
});

let counter = 0;
/** A queue entry for a track; give each a fresh key. */
export const entry = (item: Omit<QueueItem, 'key'>): QueueItem => ({ ...item, key: `${Date.now()}-${counter++}` });

export const current = () => player.queue[player.index] ?? null;

export function save(position = player.position) {
  player.position = position;
  localStorage.setItem(storageKey, JSON.stringify({ queue: player.queue, index: player.index, position }));
}

function go(index: number, play = true) {
  [player.index, player.position, player.error] = [index, 0, ''];
  if (play) player.paused = false;
  save(0);
}

/** Replaces the queue with these tracks and plays the one at `start`. */
export function playNow(items: QueueItem[], start = 0) {
  player.queue = items;
  go(start);
}

/** Adds tracks to the end of the queue; an empty queue starts playing them. */
export function enqueue(items: QueueItem[]) {
  const wasEmpty = player.queue.length === 0;
  player.queue.push(...items);
  if (wasEmpty) go(0);
  else save();
}

/** PLAY-06: the current song finished: it leaves the queue and the one after it plays. After the last, any songs skipped
 *  past (earlier in the queue) stay, paused at the first; an empty queue closes the player. */
export function finished() {
  player.queue.splice(player.index, 1);
  if (player.queue.length === 0) clear();
  else if (player.index < player.queue.length) go(player.index);
  else {
    player.paused = true;
    go(0, false);
  }
}

export const playAt = (index: number) => index >= 0 && index < player.queue.length && go(index);
export const next = () => (player.index + 1 < player.queue.length ? go(player.index + 1) : (player.paused = true));
export const previous = () => go(Math.max(0, player.index - 1));

export function remove(index: number) {
  const wasCurrent = index === player.index;
  player.queue.splice(index, 1);
  if (index < player.index) player.index--;
  if (player.queue.length === 0) return clear();
  if (wasCurrent) go(Math.min(player.index, player.queue.length - 1), !player.paused);
  else save();
}

export function clear() {
  [player.queue, player.index, player.paused, player.error] = [[], 0, true, ''];
  save(0);
}

/** Moves an entry one place up (-1) or down (+1), keeping the current track current. */
export function move(index: number, by: -1 | 1) {
  const to = index + by;
  if (to < 0 || to >= player.queue.length) return;
  const [item] = player.queue.splice(index, 1);
  player.queue.splice(to, 0, item);
  if (player.index === index) player.index = to;
  else if (player.index === to) player.index = index;
  save();
}

// PLAY-05: where the player is shown. It sits at the bottom of every page, except where a page gives it a slot (the dashboard,
// at the top). It is moved there rather than drawn again, so the one <audio> keeps playing. Moving is synchronous, so a page
// that goes away hands the player back before the browser could notice it was detached and pause it.
const dock: { box: HTMLElement | null; home: HTMLElement | null; slot: HTMLElement | null } = { box: null, home: null, slot: null };
const place = () => dock.box && (dock.slot ?? dock.home)?.appendChild(dock.box);

/** PlayerBar: the player's own element and its usual place. */
export function dockPlayer(box: HTMLElement, home: HTMLElement) {
  [dock.box, dock.home] = [box, home];
  place();
}

/** A Svelte action for a page's player slot. */
export function playerSlot(node: HTMLElement) {
  dock.slot = node;
  place();
  return {
    destroy() {
      if (dock.slot === node) dock.slot = null;
      place();
    },
  };
}
