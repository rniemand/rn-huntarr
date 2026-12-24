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
