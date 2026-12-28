import { expect, test } from 'vitest';
import { watchedTogether } from './watchedTogether';

const id = '11111111-2222-3333-4444-555555555555';
test('what was watched together is read from the address of the message', () => {
  expect(watchedTogether(`/media/movie/${id}/7?watched=7`)).toEqual({ path: `/api/media/${id}/watched`, item: 7, body: { movie_id: 7, watched: true } });
  expect(watchedTogether(`/media/show/${id}/3/2?watched=45`)).toEqual({ path: `/api/media/${id}/watched`, item: 45, body: { series_id: 3, episode_id: 45, watched: true } });
  for (const other of [`/media/movie/${id}/7`, '/media/requests', `/media/show/${id}/3?watched=x`]) expect(watchedTogether(other)).toBeNull();
});
