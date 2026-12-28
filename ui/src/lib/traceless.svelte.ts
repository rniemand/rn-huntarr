// WATCH-67: without a trace: while it's on, nothing played in this browser is kept: no history, no place, no plays. For when a guest uses this account.
// It goes off by itself after 12 hours, and is of the account that turned it on.
import { session } from './session.svelte';

const key = 'rn-huntarr.traceless'; // stays with the device
const HOURS = 12;
const read = () => {
  const [until, who] = (localStorage.getItem(key) ?? '').split('|');
  return { until: Number(until) || 0, who: who ?? '' };
};
const state = $state({ ...read(), now: Date.now() });
let timer: ReturnType<typeof setTimeout> | undefined;
function settle() {
  Object.assign(state, read(), { now: Date.now() });
  clearTimeout(timer);
  if (state.until > state.now) timer = setTimeout(settle, Math.min(state.until - state.now, HOURS * 3600_000) + 10);
}
settle();
addEventListener('storage', (e) => e.key === key && settle()); // another tab
document.addEventListener('visibilitychange', settle); // a sleeping computer's timers are late

/** An account with an age limit or screen time doesn't get it: who looks after it can see what it watched. */
export const canTraceless = () => session.ready && !session.limited;
export const traceless = () => canTraceless() && state.until > state.now && state.who === (session.username ?? '');
export const tracelessUntil = () => new Date(state.until).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
export function setTraceless(on: boolean) {
  if (on) localStorage.setItem(key, `${Date.now() + HOURS * 3600_000}|${session.username ?? ''}`);
  else localStorage.removeItem(key);
  settle();
}
