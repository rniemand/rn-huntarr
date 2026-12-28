// NOTIFY-18..20, MEDIA-104: what this account follows, and what comes next of it.
import { nearDay } from './media';
import { releaseText, type Release } from './requests.svelte';

/** next: when a show's next episode, or an artist's next album (next_title), is out; release: why a movie isn't here yet. */
export interface Followed { instance_id: string; instance_name: string | null; id: number; title: string; year: number; poster: string | null; next: string | null; next_title: string | null; release: Release | null }

/** An album's date is a day, without a time. */
const day = (at: string) => `${at.slice(0, 10)}T00:00`;
export const nextOf = (s: Followed, kind: 'show' | 'movie' | 'music') =>
  s.release ? releaseText(s.release) : !s.next ? '' : kind === 'music' ? `${s.next_title ?? 'Next album'} · ${nearDay(day(s.next))}` : `Next episode · ${nearDay(s.next)}`;
/** What comes soonest first; what has no date keeps its order, last. */
export function byNext(list: Followed[]): Followed[] {
  const at = (s: Followed) => Date.parse(s.next ?? s.release?.at ?? '') || Infinity;
  return [...list].sort((a, b) => (at(a) === at(b) ? 0 : at(a) - at(b)));
}
