// SCHED-15: when a schedule runs next, by the server's clock.
export const weekDays = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday'];
const open = 4 * 60_000; // SCHED-04: it may still run this long after its time

/** `now`: the server's wall clock, read with the UTC getters; so is the answer. Null: turned off. */
export function nextRun(s: { hour: number; minute: number; days: string[]; enabled: boolean; last_fired_on: string | null }, now: Date): Date | null {
  if (!s.enabled) return null;
  for (let ahead = 0; ahead <= 7; ahead++) {
    const at = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate() + ahead, s.hour, s.minute));
    if (at.getTime() + open <= now.getTime() || (s.last_fired_on ?? '') >= at.toISOString().slice(0, 10)) continue;
    if (!s.days.length || s.days.includes(weekDays[(at.getUTCDay() + 6) % 7])) return at;
  }
  return null;
}
