import { matches } from './library';
import { formatCount } from './count';

// LIB-69: a Radarr collection (film series) and its movies, in the library or not.
export interface CollectionMovie {
  tmdb_id: number; title: string; year: number; out: boolean; ignored: boolean; link: string; poster: string | null;
  movie_id: number | null; has_file: boolean; monitored: boolean;
}
export interface MovieCollection {
  id: number; title: string; overview: string | null; monitored: boolean; root_folder: string | null; quality_profile_id: number;
  search_on_add: boolean; movies: CollectionMovie[];
}

/** Missing: not in the library, though it's out and wasn't ignored. */
export const isMissing = (m: CollectionMovie) => m.movie_id === null && m.out && !m.ignored;

/** The collections to list: a search matches the collection's title or one of its movies'. */
export const listed = (all: MovieCollection[], text: string, missingOnly: boolean) => all.filter((c) =>
  (!missingOnly || c.movies.some(isMissing)) && (matches(c.title, text) || c.movies.some((m) => matches(m.title, text))));

/** LIB-104: how many are missing, for sorting; fewest first leaves the complete ones to the end. */
const lacks = (c: MovieCollection) => c.movies.filter(isMissing).length;
export const collectionSorts: Record<string, [string, (c: MovieCollection) => number]> = {
  nearly: ['Nearly complete first', (c) => -(lacks(c) || Infinity)], missing: ['Most missing first', lacks],
};

/** "2 of 4 in your library · 1 missing · 1 not out yet · 1 ignored" */
export function tally(c: MovieCollection): string {
  const n = (test: (m: CollectionMovie) => boolean) => c.movies.filter(test).length;
  const rest: [number, string][] = [[n(isMissing), 'missing'], [n((m) => m.movie_id === null && !m.out && !m.ignored), 'not out yet'], [n((m) => m.ignored), 'ignored']];
  return [`${formatCount(n((m) => m.movie_id !== null))} of ${formatCount(c.movies.length)} in your library`, ...rest.filter(([k]) => k).map(([k, what]) => `${k} ${what}`)].join(' · ');
}
