import { formatCount } from './count';

/** HIST-13: where a History entry's item is searched for again; null when its key isn't one of an item. */
export function searchAgain(e: { instance_id: string; entity_key: string }): string | null {
  const [, type, a, b] = e.entity_key.match(/^(episode|season|series|movie|album|artist):(\d+)(?:_(\d+))?$/) ?? [];
  if (!type || (type === 'season') !== (b !== undefined)) return null;
  const path = {
    episode: `episodes/${a}/search`, season: `series/${a}/seasons/${b}/search`, series: `series/${a}/search-missing`,
    movie: `movies/${a}/search`, album: `albums/${a}/search`, artist: `artists/${a}/search-missing`,
  }[type];
  return `/api/instances/${e.instance_id}/${path}`;
}

/** LIB-88: what a search answers: still going after 3 minutes, or how many downloads it started (nothing when the app can't say). */
export type SearchAnswer = { running?: boolean; grabbed?: number } | undefined;
export const searchNote = (name: string, r: SearchAnswer) =>
  r?.running ? `Still searching for ${name}; the search goes on by itself.`
    : r?.grabbed === undefined ? `Search finished for ${name}.`
    : r.grabbed === 0 ? `Found nothing to download for ${name}.`
    : `Found ${r.grabbed === 1 ? 'a download' : `${formatCount(r.grabbed)} downloads`} for ${name}.`;
