import { get, post } from './api';
import { clearAll } from './dirty.svelte';
import { setBadge } from './inbox.svelte';
import { pushOff } from './push';
import { forgetPrefs, savePrefs } from './prefs';

export type AuthMode = 'login' | 'local_bypass' | 'no_login';

export type Role = 'admin' | 'user';

interface ModeResponse {
  mode: AuthMode;
  authenticated: boolean;
  setup_required: boolean;
  username: string | null;
  role: Role | null;
  must_change_password: boolean;
  other_accounts: boolean;
  screen_time: boolean;
  limited: boolean;
  created_at: string | null;
}

export const session = $state({
  ready: false,
  mode: 'login' as AuthMode,
  authenticated: false,
  setupRequired: false,
  username: null as string | null,
  role: null as Role | null, // admin for a bypass
  mustChangePassword: false, // USERS-18
  otherAccounts: false, // USERS-06: known to admins and during setup
  createdAt: null as string | null, // UPD-03
  screenTime: false, // USERS-38: this account has one
  limited: false, // WATCH-67: it has an age limit or screen time
  /** True while the setup wizard runs past the account step, so it isn't redirected away. */
  wizard: false,
});

export async function refreshSession() {
  const m = await get<ModeResponse>('/api/auth/mode');
  session.mode = m.mode;
  session.authenticated = m.authenticated;
  session.setupRequired = m.setup_required;
  session.username = m.username;
  session.role = m.role;
  session.mustChangePassword = m.must_change_password;
  session.otherAccounts = m.other_accounts;
  session.screenTime = m.screen_time;
  session.limited = m.limited;
  session.createdAt = m.created_at;
  session.ready = true;
  if (!m.authenticated) setBadge(0); // NOTIFY-24: not the last account's
}

export const returnKey = 'rn-huntarr.return-to'; // UI-49: the page to go back to after signing in (sessionStorage)

export async function logout() {
  await savePrefs();
  await pushOff().catch(() => {}); // REQ-11: the next one here gets no messages of this account
  await post('/api/auth/logout');
  startAfresh('/'); // signed out on purpose: the next sign-in starts at Home
}

// USERS-24: another account, or none, in this browser: this page and the other open tabs load afresh, so nothing of the last one stays.
const tabs = new BroadcastChannel('rn-huntarr.session');
let over = false;
function load(path?: string) {
  over = true;
  forgetPrefs(); // what this page still holds is not the next account's
  clearAll(); // no question about unsaved changes
  if (path) location.replace(path);
  else location.reload();
}
tabs.onmessage = () => load();
export function startAfresh(path?: string) {
  tabs.postMessage(null);
  load(path);
}
addEventListener('pageshow', (e) => e.persisted && over && location.reload()); // Back to a page the browser kept as it was
