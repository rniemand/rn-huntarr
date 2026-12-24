// MEDIA-63, 64: the languages a title's files can be heard and read in, as codes.
import { languageName } from './subtitles.svelte';

export interface Spoken { audio: string[]; subtitles: string[] }
const names = (codes: string[]) => codes.map(languageName);
/** "English, French and 12 more": some files have subtitles in thirty languages. */
export const someOf = (list: string[], most = 6) => (list.length > most + 1 ? `${list.slice(0, most).join(', ')} and ${list.length - most} more` : list.join(', '));
/** What a page says of them; short is '' when nothing is known. */
export function spokenText(s: { audio?: string[] | null; subtitles?: string[] | null } | null | undefined): { short: string; whole: string } {
  const parts = [['Sound', names(s?.audio ?? [])], ['Subtitles', names(s?.subtitles ?? [])]].filter(([, l]) => l.length) as [string, string[]][];
  return { short: parts.map(([what, l]) => `${what}: ${someOf(l)}`).join(' · '), whole: parts.map(([what, l]) => `${what}: ${l.join(', ')}`).join(' · ') };
}
/** The codes for a filter, by name. */
export const byName = (codes: Iterable<string>) => [...new Set(codes)].sort((a, b) => languageName(a).localeCompare(languageName(b)));
