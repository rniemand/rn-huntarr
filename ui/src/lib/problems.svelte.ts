// PROB: what users report about a movie or an episode. Read by the page, the links to it and the side panel's count.
import { get } from './api';

export interface Problem { id: number; kind: string; type: 'movie' | 'show'; instance_id: string; item_id: number; media_id: number; season: number; title: string; episode: string | null; note: string | null;
  username: string; mine: boolean; created_at: string; solved_at: string | null; answer: string | null; seen: boolean; replacing: boolean }

export const kinds: [string, string][] = [
  ['subtitles', 'Subtitles are wrong or missing'], ['sound', 'The sound is bad'], ['broken', "It doesn't play properly"], ['wrong', "It's another movie or episode"], ['other', 'Something else'],
];
export const kindText = (kind: string) => kinds.find(([k]) => k === kind)?.[1] ?? kind;
export const problems = $state<{ list: Problem[] | null }>({ list: null });
export const loadProblems = async () => void (problems.list = await get<Problem[]>('/api/media/problems'));
export const isOpen = (p: Problem) => !p.solved_at;
/** PROB-04: solved since this user last looked. */
export const unseen = (list: Problem[]) => list.filter((p) => p.mine && !isOpen(p) && !p.seen);
export const nameOf = (p: Problem) => [p.title, p.episode].filter(Boolean).join(' ');
export const solvedText = (list: Problem[]) => (list.length > 1 ? `${list.length} problems you reported are solved.` : `Solved: ${nameOf(list[0])}.${list[0].answer ? ` “${list[0].answer}”` : ''}`);
