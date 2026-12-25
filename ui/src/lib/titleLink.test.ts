import { expect, test } from 'vitest';
import { isTitleLink, sharedTerm } from './titleLink';

test('a link to a title is told from other links and names (REQ-28)', () => {
  for (const yes of ['https://www.imdb.com/title/tt0113277/?ref_=x', 'https://m.imdb.com/de/title/tt0113277', 'https://www.themoviedb.org/movie/949-heat', 'https://www.themoviedb.org/tv/1437']) expect(isTitleLink(yes)).toBe(true);
  for (const no of ['Heat', 'https://www.imdb.com/name/nm0000199/', 'https://example.com/title/tt0113277']) expect(isTitleLink(no)).toBe(false);
});
test('what another app shares becomes a search (REQ-28)', () => {
  const of = (q: Record<string, string>) => sharedTerm(new URLSearchParams(q));
  expect(of({ title: 'Heat (1995)', text: 'Heat (1995) - https://www.imdb.com/title/tt0113277/?ref_=ext_shr' })).toBe('https://www.imdb.com/title/tt0113277');
  expect(of({ url: 'https://www.themoviedb.org/movie/949-heat' })).toBe('https://www.themoviedb.org/movie/949');
  expect(of({ title: 'Heat', url: 'https://example.com/heat' })).toBe('Heat');
  expect(of({ text: 'Heat https://example.com/heat' })).toBe('Heat');
  expect(of({})).toBe('');
});
