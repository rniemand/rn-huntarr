// REQ: what users ask for. Read by the page, the links to it and, for admins, the side panel's count.
import { get } from './api';

export interface MediaRequest { id: number; kind: 'movie' | 'show'; instance_id: string; key: number; title: string; year: number; poster: string | null; username: string; created_at: string;
  approved: boolean | null; item_id: number | null; ready: boolean; reason: string | null }
export interface RequestHit { key: number; title: string; year: number | null; overview: string | null; poster: string | null; here: boolean; requested: boolean }

export const requests = $state<{ list: MediaRequest[] | null }>({ list: null });
export const loadRequests = async () => void (requests.list = await get<MediaRequest[]>('/api/media/requests'));

/** Nobody answered it, and it isn't in the library: an admin added it by hand otherwise. */
export const waits = (r: MediaRequest) => r.approved === null && r.item_id === null;
export const state = (r: MediaRequest): [string, 'good' | 'muted' | 'warn'] =>
  r.ready ? ['Ready to watch', 'good'] : r.item_id !== null || r.approved ? ['On its way', 'good'] : r.approved === false ? ['Declined', 'warn'] : ['Waiting for an answer', 'muted'];

// REQ-08: the answers this user hasn't seen yet, on any of their devices (UI-24): what they saw last of each request, by id.
const seenKey = 'rn-huntarr.requests-seen';
const readSeen = (): Record<string, string> => { try { return JSON.parse(localStorage.getItem(seenKey) ?? '{}') ?? {}; } catch { return {}; } };
const answers = $state({ seen: readSeen() });
export const answer = (r: MediaRequest) => (r.ready ? 'ready' : r.approved === false && r.item_id === null ? 'declined' : '');
export const unseen = (list: MediaRequest[], seen: Record<string, string>) => list.filter((r) => answer(r) && seen[r.id] !== answer(r));
export const news = () => unseen(requests.list ?? [], answers.seen);
export function sawAnswers() {
  answers.seen = Object.fromEntries((requests.list ?? []).filter(answer).map((r) => [r.id, answer(r)]));
  localStorage.setItem(seenKey, JSON.stringify(answers.seen));
}
/** What a message says of them. */
export const newsText = (list: MediaRequest[]) => list.length > 1 ? `${list.length} of your requests were answered.`
  : answer(list[0]) === 'ready' ? `You asked for ${list[0].title}: it is ready to watch.` : `Your request for ${list[0].title} was declined.`;
