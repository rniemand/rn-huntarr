// MEDIA-99: the movie nights this account planned or was asked to.
import { get } from './api';
import { nearDay } from './media';

export interface Night { id: number; kind: 'movie' | 'show'; instance_id: string; item_id: number; title: string; note: string; at: string; host: string; mine: boolean; coming: boolean | null;
  guests: { name: string; coming: boolean | null }[]; open: boolean } // open: it can be started now
export const nights = $state<{ list: Night[] | null }>({ list: null });
export const loadNights = async () => void (nights.list = await get<Night[]>('/api/media/nights'));

export const timeOf = (at: string) => new Date(at).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
export const whenOf = (at: string) => `${nearDay(at)}, ${timeOf(at)}`;
/** What Home says something about: an invitation without an answer, and one that is about to start. */
export const toTell = (list: Night[]) => list.filter((n) => (n.open ? n.mine || n.coming !== false : !n.mine && n.coming === null));
/** For <input type="datetime-local">, in this browser's zone. */
export const localInput = (d: Date) => new Date(d.getTime() - d.getTimezoneOffset() * 60_000).toISOString().slice(0, 16);
/** This evening at eight, or tomorrow's once that is near. */
export function evening(now: Date): Date {
  const at = new Date(now);
  at.setHours(20, 0, 0, 0);
  if (at.getTime() - now.getTime() < 30 * 60_000) at.setDate(at.getDate() + 1);
  return at;
}
