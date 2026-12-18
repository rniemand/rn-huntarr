import { tick } from 'svelte';
import { get, post } from './api';

export type AuthMode = 'login' | 'local_bypass' | 'no_login';

interface ModeResponse {
  mode: AuthMode;
  authenticated: boolean;
  setup_required: boolean;
  username: string | null;
}

export const session = $state({
  ready: false,
  mode: 'login' as AuthMode,
  authenticated: false,
  setupRequired: false,
  username: null as string | null,
  /** True while the setup wizard runs past the account step, so it isn't redirected away. */
  wizard: false,
});

export async function refreshSession() {
  const m = await get<ModeResponse>('/api/auth/mode');
  session.mode = m.mode;
  session.authenticated = m.authenticated;
  session.setupRequired = m.setup_required;
  session.username = m.username;
  session.ready = true;
}

export const returnKey = 'rn-huntarr.return-to'; // UI-49: the page to go back to after signing in (sessionStorage)

export async function logout() {
  await post('/api/auth/logout');
  await refreshSession();
  await tick(); // App.svelte has gone to /login by then
  sessionStorage.removeItem(returnKey); // signed out on purpose: the next sign-in starts at Home
}
