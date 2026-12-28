// REQ: what users ask for. Read by the page, the links to it and, for admins, the side panel's count.
import { get, post } from './api';
import { spaced } from './library';
import { onDay } from './media';

/** REQ-23: music has an mbid instead of a key; whose album it is: artist. */
export type HitKind = 'movie' | 'show' | 'artist' | 'album';
/** REQ-20: home: on disc or online from then; cinemas: from then; only_cinemas: there now; starts: a show's or season's first episode. */
export interface Release { kind: 'home' | 'cinemas' | 'only_cinemas' | 'starts' | 'unknown'; at: string | null }
export const releaseText = (r: Release) => ({ home: `Out ${r.at && onDay(r.at)}`, cinemas: `In cinemas ${r.at && onDay(r.at)}`, only_cinemas: 'Only in cinemas so far', starts: `Starts ${r.at && onDay(r.at)}`, unknown: 'Not out yet' })[r.kind];

export interface MediaRequest { id: number; kind: HitKind; instance_id: string; key: number; title: string; year: number; poster: string | null; username: string; created_at: string;
  approved: boolean | null; item_id: number | null; ready: boolean; reason: string | null;
  waits: boolean; seasons: number[] | null; progress: number | null; seconds_left: number | null;
  rest: boolean; release: Release | null; mbid: string | null; artist: string | null; album_id: number | null;
  wanted: boolean; // REQ-29: it is looked for
  note: string | null } // REQ-24; rest: the missing episodes of those seasons (REQ-22)
/** A request's hit in the app it came from. */
export type Hit = RequestHit & { kind: HitKind; instance_id: string };
export interface RequestHit { key: number; title: string; year: number | null; overview: string | null; poster: string | null; here: boolean; requested: boolean; seasons: { number: number; here: boolean }[] | null; item_id: number | null;
  mbid: string | null; artist: string | null; album_id: number | null; release: Release | null; tmdb: number | null } // tmdb: a suggested show, whose key isn't known yet (REQ-21)

export const requests = $state<{ list: MediaRequest[] | null }>({ list: null });
/** REQ-09: how far a download is costs the server a question to each app, so only the page asks. */
export async function loadRequests(progress = false) {
  const [read, had] = [await get<MediaRequest[]>(`/api/media/requests${progress ? '?progress=true' : ''}`), requests.list];
  requests.list = progress ? read : read.map((r) => { const old = had?.find((o) => o.id === r.id); return { ...r, progress: old?.progress ?? null, seconds_left: old?.seconds_left ?? null }; });
}

/** REQ-14: how many this account can ask for each month and has left (null: no limit), and what is added without an admin. */
export interface RequestRules { per_month: number | null; left: number | null; auto_movies: boolean; auto_shows: boolean }
/** Asks, and gives what to tell. */
export async function askFor(instance: string, key: number, name: string, seasons: number[] | null = null, more: { rest?: boolean; mbid?: string; album?: boolean; note?: string } = {}) {
  const answer = await post<{ approved: boolean } | undefined>('/api/media/requests', { instance_id: instance, key, seasons, ...more });
  const what = `${more.rest ? 'the missing episodes of ' : ''}${name}${seasons ? `, ${seasonText(seasons).toLowerCase()}` : ''}`;
  return answer?.approved ? `Added ${what}: it is being searched for.` : `Asked for ${what}.`;
}

/** Nobody answered it, and it isn't in the library: an admin added it by hand otherwise. */
export const waits = (r: MediaRequest) => r.waits;
/** Not that of a title which came after all; seasons of a show that is here can be. */
export const declined = (r: MediaRequest) => r.approved === false && (r.item_id === null || !!r.seasons);
export const timeLeft = (seconds: number) => (seconds < 60 ? 'under a minute left' : seconds < 5400 ? `${Math.round(seconds / 60)} min left` : `${Math.round(seconds / 3600)} h left`);
export const state = (r: MediaRequest): [string, 'good' | 'muted' | 'warn'] =>
  r.ready ? [r.mbid ? 'Ready to play' : 'Ready to watch', 'good'] : declined(r) ? ['Declined', 'warn'] : r.waits ? ['Waiting for an answer', 'muted']
    : r.progress === null && r.release ? [releaseText(r.release), 'muted'] : r.progress === null ? [r.wanted ? 'Being looked for' : 'Not looked for now', 'muted'] : [`Downloading ${Math.floor(r.progress * 100)}%${r.seconds_left ? ` · ${timeLeft(r.seconds_left)}` : ''}`, 'good'];
/** REQ-26: what several ask for is one entry, the first of them for its state. */
export function together(list: MediaRequest[]): MediaRequest[][] {
  const groups = new Map<string, MediaRequest[]>();
  for (const r of list) {
    const key = JSON.stringify([r.instance_id, r.key, r.mbid, r.seasons, r.rest, state(r)[0], r.reason]);
    groups.set(key, [...(groups.get(key) ?? []), r]);
  }
  return [...groups.values()];
}
/** REQ-25 */
export const statuses: Record<string, [string, (r: MediaRequest) => boolean]> = {
  waiting: ['Waiting for an answer', (r) => !r.ready && !declined(r) && r.waits], coming: ['Not here yet', (r) => !r.ready && !declined(r) && !r.waits], ready: ['Ready', (r) => r.ready], declined: ['Declined', (r) => !r.ready && declined(r)],
};
/** Every word is in its title, whose it is, or who asked. */
export function filterRequests(list: MediaRequest[], text: string, status: string) {
  const words = spaced(text).split(' ').filter(Boolean);
  return list.filter((r) => (!statuses[status] || statuses[status][1](r)) && words.every((w) => spaced(`${r.title} ${r.artist ?? ''} ${r.year || ''} ${r.username}`).includes(w)));
}
export const seasonText = (seasons: number[] | null) => (seasons ? `Season${seasons.length === 1 ? '' : 's'} ${seasons.join(', ')}` : '');

// REQ-08: the answers this user hasn't seen yet, on any of their devices (UI-24): what they saw last of each request, by id.
const seenKey = 'rn-huntarr.requests-seen';
const readSeen = (): Record<string, string> => { try { return JSON.parse(localStorage.getItem(seenKey) ?? '{}') ?? {}; } catch { return {}; } };
const answers = $state({ seen: readSeen() });
export const answer = (r: MediaRequest) => (r.ready ? 'ready' : declined(r) ? 'declined' : '');
export const unseen = (list: MediaRequest[], seen: Record<string, string>) => list.filter((r) => answer(r) && seen[r.id] !== answer(r));
export const news = () => unseen(requests.list ?? [], answers.seen);
export function sawAnswers() {
  answers.seen = Object.fromEntries((requests.list ?? []).filter(answer).map((r) => [r.id, answer(r)]));
  localStorage.setItem(seenKey, JSON.stringify(answers.seen));
}
/** What a message says of them. */
export const newsText = (list: MediaRequest[]) => list.length > 1 ? `${list.length} of your requests were answered.`
  : answer(list[0]) === 'ready' ? `You asked for ${list[0].title}: it is ready to ${list[0].mbid ? 'play' : 'watch'}.` : `Your request for ${list[0].title} was declined.`;
