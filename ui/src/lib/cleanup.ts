import type { Unreachable } from './media';

export type Reason = 'watched' | 'started' | 'unplayed';
export type CleanupTab = Reason | 'leaving' | 'kept';
/** CLEAN-01/03: a movie or show that could be deleted; since: last played, or for an unplayed one added. */
export interface CleanupTitle { kind: 'movie' | 'show'; instance_id: string; instance_name: string | null; id: number; title: string; year: number; reason: Reason;
  since: string | null; size: number; files: number; continuing: boolean; kept: boolean;
  leaves_on: string | null; kept_by: string | null; auto: boolean } // CLEAN-08, 10, 12
export interface CleanupTitles { titles: CleanupTitle[]; unreachable: Unreachable[]; unchecked: number }

export const keyOf = (t: CleanupTitle) => `${t.instance_id}/${t.id}`;
export const tabOf = (t: CleanupTitle): CleanupTab => (t.kept ? 'kept' : t.leaves_on ? 'leaving' : t.reason);

/** CLEAN-03: at least this many months ago; 0: any age. Without a date it can't be said to be old enough. */
export function oldEnough(since: string | null, months: number, now = new Date()): boolean {
  if (!months) return true;
  if (!since) return false;
  const limit = new Date(now);
  limit.setMonth(limit.getMonth() - months);
  return Date.parse(since) <= limit.getTime();
}
