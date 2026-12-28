// MEDIA-94: the rules of a movie and show list that fills itself, as the server keeps them.
import { seens, type Seen } from './media';

export interface ListRules { kind: 'movie' | 'show' | null; genre: string | null; seen: Seen | null; under: number | null; from_year: number | null; to_year: number | null; min_rating: number | null; order: string | null; limit: number }
export const newListRules = (): ListRules => ({ kind: null, genre: null, seen: 'unwatched', under: null, from_year: null, to_year: null, min_rating: null, order: 'added', limit: 100 });
export const listOrders: [string, string][] = [['added', 'the last added first'], ['newest', 'the newest first'], ['rating', 'the highest rated first'], ['title', 'A–Z']];

/** "Not watched · Comedy · movies · under 100 min · up to 100, the last added first" */
export function listRulesText(r: ListRules): string {
  const years = r.from_year && r.to_year ? (r.from_year === r.to_year ? `from ${r.from_year}` : `${r.from_year}–${r.to_year}`) : r.from_year ? `from ${r.from_year} on` : r.to_year ? `up to ${r.to_year}` : '';
  return [r.kind === 'movie' ? 'Movies' : r.kind === 'show' ? 'Shows' : 'Movies and shows', r.genre, r.seen && seens[r.seen][0].toLowerCase(), r.under && `under ${r.under} min`, years, r.min_rating && `★ ${r.min_rating} or higher`,
    `up to ${r.limit}, ${(listOrders.find(([k]) => k === r.order) ?? listOrders[0])[1]}`].filter(Boolean).join(' · ');
}
