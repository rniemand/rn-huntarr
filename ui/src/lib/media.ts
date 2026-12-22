// MEDIA-04/09/10: My Media's titles, and how its grids sort, filter and search them.
export interface MediaTitle {
  kind: 'movie' | 'show'; instance_id: string; instance_name: string | null; id: number; title: string; year: number; added: string | null; rating: number | null;
  genres: string[]; poster: string | null; watched: boolean; unwatched: number; position: number; duration: number;
}
export interface MediaTitles { titles: MediaTitle[]; unreachable: { name: string; error: string; age: number | null }[] }

const byTitle = new Intl.Collator(undefined, { numeric: true }).compare;
/** '' is A–Z; the others put the largest first and ties A–Z. */
export const sorts: Record<string, [string, (t: MediaTitle) => number]> = {
  added: ['Recently added', (t) => Date.parse(t.added ?? '') || 0], year: ['Newest', (t) => t.year], rating: ['Highest rated', (t) => t.rating ?? -1],
};
export function sorted(titles: MediaTitle[], sort: string): MediaTitle[] {
  const value = sorts[sort]?.[1];
  return [...titles].sort((a, b) => (value ? value(b) - value(a) : 0) || byTitle(a.title, b.title));
}

/** "47 min", "2 h 10 min"; null when the length isn't known. */
export const lasts = (minutes: number) => (minutes > 0 ? [minutes >= 60 && `${Math.floor(minutes / 60)} h`, minutes % 60 && `${minutes % 60} min`].filter(Boolean).join(' ') : null);

/** MEDIA-12: the first episode not watched, else the first; specials only when there is nothing else. The list is in order, specials first. */
export function firstUp<T extends { season_number: number }>(episodes: T[], watched: (e: T) => boolean): T | undefined {
  const list = episodes.some((e) => e.season_number > 0) ? episodes.filter((e) => e.season_number > 0) : episodes;
  return list.find((e) => !watched(e)) ?? list[0];
}

export interface Filter { genre: string; unwatched: boolean }
export const keep = (t: MediaTitle, f: Filter) => (!f.genre || t.genres.includes(f.genre)) && (!f.unwatched || !t.watched);

const plain = (s: string) => s.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();
/** Titles with the text in them, accents ignored; those that start with it first. */
export function search(titles: MediaTitle[], text: string): MediaTitle[] {
  const q = plain(text.trim());
  if (!q) return [];
  const starts = (t: MediaTitle) => (plain(t.title).startsWith(q) ? 0 : 1);
  return titles.filter((t) => plain(t.title).includes(q)).sort((a, b) => starts(a) - starts(b) || byTitle(a.title, b.title));
}
