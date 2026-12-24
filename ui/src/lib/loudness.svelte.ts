// PLAY-40: even volume. How loud each song is comes from the server, which measures it the first time; the player turns the louder ones down.
import { get } from './api';
import type { QueueItem } from './player.svelte';

/** What the songs are brought down to, in LUFS: most albums are louder, and none is ever turned up, which would distort it. */
export const target = -16;
export const gain = (lufs: number | null | undefined) => (typeof lufs === 'number' ? Math.min(1, 10 ** ((target - lufs) / 20)) : 1);

type Song = Pick<QueueItem, 'instanceId' | 'trackFileId'>;
const keyOf = (s: Song) => `${s.instanceId}/${s.trackFileId}`;
const known = $state<Record<string, number | null>>({});
export const loudness = (s: Song) => known[keyOf(s)];

let wanted: Song[] = [];
let asking = false;
/** Asks for these, in this order, one at a time; those of an earlier call that didn't get their turn are dropped. */
export async function measure(songs: Song[]) {
  wanted = songs;
  if (asking) return;
  asking = true;
  for (let s; (s = wanted.find((w) => !(keyOf(w) in known))); ) {
    // null too when it can't be asked: the song plays as it is, and isn't asked about again on this page
    known[keyOf(s)] = await get<{ lufs: number | null }>(`/api/instances/${s.instanceId}/trackfiles/${s.trackFileId}/loudness`).then((r) => r.lufs, () => null);
  }
  asking = false;
}

const evenKey = 'rn-huntarr.even-volume'; // follows the account (UI-24)
export const even = $state({ on: localStorage.getItem(evenKey) === '1' });
export function setEven(on: boolean) {
  even.on = on;
  localStorage.setItem(evenKey, on ? '1' : '0');
}
/** An iPhone or iPad leaves the volume to its buttons: a page can't change it. */
export function canTurnDown() {
  const a = document.createElement('audio');
  a.volume = 0.5;
  return a.volume === 0.5;
}
