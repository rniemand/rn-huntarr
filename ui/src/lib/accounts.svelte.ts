// USERS-44, MEDIA-91: everyone with an account here, and how they look.
import { get } from './api';

export interface Account { id: number; username: string; colour: string; icon: string }
export const accounts = $state<{ list: Account[] | null }>({ list: null });
export const loadAccounts = async () => void (accounts.list = await get<Account[]>('/api/accounts'));
let asked = false;
/** For whoever shows a name: asked once; without an answer, names show with their first letter. */
export function needAccounts() {
  if (asked) return;
  asked = true;
  loadAccounts().catch(() => (asked = false));
}
export const nameOf = (id: number | null | undefined) => accounts.list?.find((a) => a.id === id)?.username;
