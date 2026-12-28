// PROB: what users report about a movie, an episode or music (PROB-09: media_id is then the album's, season the artist's, episode the song). Read by the page, the links to it and the side panel's count.
import { get } from './api';
import { matches } from './library';

export interface Problem { id: number; kind: string; type: 'movie' | 'show' | 'music'; instance_id: string; item_id: number; media_id: number; season: number; title: string; episode: string | null; note: string | null;
  username: string; mine: boolean; created_at: string; solved_at: string | null; answer: string | null; seen: boolean; replacing: boolean;
  messages: { username: string; mine: boolean; text: string; at: string }[]; new: boolean } // PROB-08; new: one of them, by the other side

export const kinds: [string, string][] = [
  ['subtitles', 'Subtitles are wrong or missing'], ['sound', 'The sound is bad'], ['broken', "It doesn't play properly"], ['wrong', "It's another movie or episode"], ['other', 'Something else'],
];
export const kindsOf = (music: boolean): [string, string][] => (music ? kinds.filter(([k]) => k !== 'subtitles').map(([k, text]) => [k, k === 'wrong' ? "It's another song or album" : text]) : kinds);
export const kindText = (kind: string, type?: Problem['type']) => kindsOf(type === 'music').find(([k]) => k === kind)?.[1] ?? kind;
/** PROB-10: every word is in its name, the note or who reported it. */
export const filterProblems = (list: Problem[], search: string, state: string) =>
  list.filter((p) => (!state || isOpen(p) === (state === 'open')) && matches(`${nameOf(p)} ${p.note ?? ''} ${p.username}`, search));
export const problems = $state<{ list: Problem[] | null }>({ list: null });
export const loadProblems = async () => void (problems.list = await get<Problem[]>('/api/media/problems'));
export const isOpen = (p: Problem) => !p.solved_at;
/** PROB-04: solved since this user last looked; PROB-08: or somebody wrote about it. */
export const unseen = (list: Problem[]) => list.filter((p) => p.new || solvedUnseen(p));
const solvedUnseen = (p: Problem) => p.mine && !isOpen(p) && !p.seen;
export const nameOf = (p: Problem) => p.type === 'music' && p.episode ? `${p.episode} on ${p.title}` : [p.title, p.episode].filter(Boolean).join(' ');
export function solvedText(list: Problem[]) {
  if (!list.some((p) => p.new && isOpen(p))) return allSolved(list);
  if (list.length > 1) return `There is news of ${list.length} reported problems.`;
  const last = list[0].messages.filter((m) => !m.mine).at(-1);
  return `${last?.username ?? 'Somebody'} wrote about ${nameOf(list[0])}${last ? `: “${last.text}”` : '.'}`;
}
const allSolved = (list: Problem[]) => (list.length > 1 ? `${list.length} problems you reported are solved.` : `Solved: ${nameOf(list[0])}.${list[0].answer ? ` “${list[0].answer}”` : ''}`);
