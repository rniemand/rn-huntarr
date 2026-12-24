// REQ: what users ask for. Read by the page, the links to it and, for admins, the side panel's count.
import { get } from './api';

export interface MediaRequest { id: number; kind: 'movie' | 'show'; instance_id: string; key: number; title: string; year: number; poster: string | null; username: string; created_at: string;
  approved: boolean | null; item_id: number | null; ready: boolean }
export interface RequestHit { key: number; title: string; year: number | null; overview: string | null; poster: string | null; here: boolean; requested: boolean }

export const requests = $state<{ list: MediaRequest[] | null }>({ list: null });
export const loadRequests = async () => void (requests.list = await get<MediaRequest[]>('/api/media/requests'));

/** Nobody answered it, and it isn't in the library: an admin added it by hand otherwise. */
export const waits = (r: MediaRequest) => r.approved === null && r.item_id === null;
export const state = (r: MediaRequest): [string, 'good' | 'muted' | 'warn'] =>
  r.ready ? ['Ready to watch', 'good'] : r.item_id !== null || r.approved ? ['On its way', 'good'] : r.approved === false ? ['Declined', 'warn'] : ['Waiting for an answer', 'muted'];
