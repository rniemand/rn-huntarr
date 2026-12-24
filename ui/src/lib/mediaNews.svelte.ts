// MEDIA-48: what the numbers beside My Media, and beside Requests and Problems in it, count and say.
import { isOpen, problems, unseen } from './problems.svelte';
import { news, requests, waits } from './requests.svelte';
import { formatCount } from './count';

export interface News { requests: number; open: number; solved: number }
/** Requests: those waiting for an admin, or a user's own that were answered. */
export const mediaNews = (admin: boolean): News => {
  const reported = problems.list ?? [];
  return { requests: admin ? (requests.list ?? []).filter(waits).length : news().length, open: admin ? reported.filter(isOpen).length : 0, solved: unseen(reported).length };
};
export const requestsText = (n: number, admin: boolean) => admin ? `${formatCount(n)} ${n === 1 ? 'request waits' : 'requests wait'} for an answer` : `${formatCount(n)} of your requests ${n === 1 ? 'was' : 'were'} answered`;
export const problemsText = ({ open, solved }: Pick<News, 'open' | 'solved'>) => [open && `${formatCount(open)} open ${open === 1 ? 'problem' : 'problems'}`,
  solved && `${formatCount(solved)} ${solved === 1 ? 'problem' : 'problems'} you reported solved`].filter(Boolean).join(', ');
export const newsLabel = (n: News, admin: boolean) => [n.requests && requestsText(n.requests, admin), problemsText(n)].filter(Boolean).join(', ');
