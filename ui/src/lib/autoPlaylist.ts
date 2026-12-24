// QUEUE-24: the rules of a playlist that fills itself, as the server keeps them.
import { formatCount } from './count';

export interface AutoRules { genre: string | null; min_rating: number | null; liked: boolean; not_played_days: number | null; from_year: number | null; to_year: number | null; order: string | null; limit: number }
export const newRules = (): AutoRules => ({ genre: null, min_rating: null, liked: false, not_played_days: null, from_year: null, to_year: null, order: 'random', limit: 100 });
export const orders: [string, string][] = [['random', 'in a random order'], ['rating', 'the highest rated first'], ['played', 'the most played first'], ['newest', 'the newest first']];

/** "Rock · rated 4 and up · not played for 30 days · up to 100 songs, in a random order" */
export function rulesText(r: AutoRules): string {
  const years = r.from_year && r.to_year ? (r.from_year === r.to_year ? `from ${r.from_year}` : `${r.from_year}–${r.to_year}`) : r.from_year ? `from ${r.from_year} on` : r.to_year ? `up to ${r.to_year}` : '';
  return [r.genre, r.min_rating && (r.min_rating === 5 ? 'rated 5' : `rated ${r.min_rating} and up`), r.liked && 'liked', years,
    r.not_played_days && `not played for ${r.not_played_days} ${r.not_played_days === 1 ? 'day' : 'days'}`,
    `up to ${formatCount(r.limit)} ${r.limit === 1 ? 'song' : 'songs'}, ${(orders.find(([k]) => k === r.order) ?? orders[0])[1]}`].filter(Boolean).join(' · ');
}
