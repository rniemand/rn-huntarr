// MEDIA-48: what the numbers beside My Media, and beside Requests and Problems in it, count and say.
import { isOpen, problems, unseen } from './problems.svelte';
import { news, requests, together, waits } from './requests.svelte';
import { formatCount } from './count';

/** written: PROB-08, for whoever reported it; an admin's are among the open ones. */
export interface News { requests: number; open: number; solved: number; written?: number }
/** Requests: those waiting for an admin, or a user's own that were answered. */
export const mediaNews = (admin: boolean): News => {
  const reported = problems.list ?? [];
  return { requests: admin ? together((requests.list ?? []).filter(waits)).length : news().length, open: admin ? reported.filter(isOpen).length : 0, solved: unseen(reported).filter((p) => !isOpen(p)).length,
    written: admin ? 0 : unseen(reported).filter(isOpen).length };
};
export const requestsText = (n: number, admin: boolean) => admin ? `${formatCount(n)} ${n === 1 ? 'request waits' : 'requests wait'} for an answer` : `${formatCount(n)} of your requests ${n === 1 ? 'was' : 'were'} answered`;
export const problemsText = ({ open, solved, written = 0 }: Pick<News, 'open' | 'solved' | 'written'>) => [open && `${formatCount(open)} open ${open === 1 ? 'problem' : 'problems'}`,
  solved && `${formatCount(solved)} ${solved === 1 ? 'problem' : 'problems'} you reported solved`,
  written && `${formatCount(written)} ${written === 1 ? 'problem' : 'problems'} you reported with an answer`].filter(Boolean).join(', ');
export const newsLabel = (n: News, admin: boolean) => [n.requests && requestsText(n.requests, admin), problemsText(n)].filter(Boolean).join(', ');
