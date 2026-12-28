// PLAY-41: the end of a song and the start of the next one play over each other.
import type { QueueItem } from './player.svelte';

const key = 'rn-huntarr.crossfade'; // follows the account (UI-24)
export const crossfades = [0, 3, 6, 10];
export const savedCrossfade = () => crossfades.find((s) => String(s) === localStorage.getItem(key)) ?? 0;
export const saveCrossfade = (seconds: number) => localStorage.setItem(key, String(seconds));

type Song = Pick<QueueItem, 'instanceId' | 'albumId'>;
/** Songs of one album after another stay as they are: many run on into the next. Neither does a short one, which would be mostly fade. */
export const blends = (song: Song, next: Song | undefined, duration: number, seconds: number) =>
  seconds > 0 && !!next && duration > seconds * 3 && !(song.albumId != null && song.albumId === next.albumId && song.instanceId === next.instanceId);
/** How loud each is with `left` of `seconds` to go: together as loud as one. */
export function levels(left: number, seconds: number) {
  const at = Math.min(1, Math.max(0, 1 - left / seconds)) * (Math.PI / 2);
  return { out: Math.cos(at), into: Math.sin(at) };
}

/** PLAY-46: how loud the music still is this many ms before the sleep timer stops it: it fades over the last 30 seconds. */
export const sleepLevel = (left: number) => Math.min(1, Math.max(0, left / 30_000));
