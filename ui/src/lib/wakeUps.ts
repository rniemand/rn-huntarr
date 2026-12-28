// CAST-17: a playlist that starts by itself on a speaker or TV.
export interface WakeUp { id: number; playlist_id: number; playlist: string | null; device: string; device_name: string; at: string; days: number; volume: number; shuffle: boolean; enabled: boolean; next: string | null; skipped: string | null; album_instance_id: string | null; album_id: number } // skipped: CAST-18: the time before next that it doesn't play; album_id: CAST-19: an album in place of the playlist, which is then its name; 0: none

/** Monday first; the bit is the server's, with Sunday the lowest. */
export const week: [number, string][] = [[2, 'Mon'], [4, 'Tue'], [8, 'Wed'], [16, 'Thu'], [32, 'Fri'], [64, 'Sat'], [1, 'Sun']];
export function daysText(days: number): string {
  if (!days) return 'Once';
  if (days === 127) return 'Every day';
  if (days === 62) return 'Weekdays';
  if (days === 65) return 'Weekends';
  return week.filter(([bit]) => days & bit).map(([, name]) => name).join(', ');
}
/** When it plays next, both in the server's time: "today", "tomorrow" or the day's name, with its date from a week on. */
export function nextText(next: string, now: string): string {
  const day = (s: string) => Date.parse(`${s.slice(0, 10)}T00:00:00Z`) / 86_400_000;
  const days = day(next) - day(now);
  return days === 0 ? 'today' : days === 1 ? 'tomorrow' : new Date(day(next) * 86_400_000).toLocaleDateString([], { weekday: 'long', timeZone: 'UTC', ...(days > 6 && { day: 'numeric', month: 'long' }) });
}
