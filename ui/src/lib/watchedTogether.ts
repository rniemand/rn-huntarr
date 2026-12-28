/** MEDIA-87: what a message "watched it with you" is about: its page, with the movie or episode behind ?watched=. Null: another address. */
export function watchedTogether(url: string) {
  const m = url.match(/^\/media\/(movie|show)\/([0-9a-f-]{36})\/(\d+)(?:\/\d+)?\?watched=(\d+)$/);
  if (!m) return null;
  const [, kind, id, of, item] = m;
  return { path: `/api/media/${id}/watched`, item: Number(item), body: { watched: true, ...(kind === 'movie' ? { movie_id: Number(of) } : { series_id: Number(of), episode_id: Number(item) }) } };
}
