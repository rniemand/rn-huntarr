import { expect, test } from 'vitest';
import { firstUp, keep, lasts, search, sorted, type MediaTitle } from './media';

const title = (name: string, more: Partial<MediaTitle> = {}): MediaTitle => ({ kind: 'movie', instance_id: 'i', instance_name: null, id: 1, title: name, year: 2000,
  added: null, rating: null, genres: [], poster: null, watched: false, unwatched: 0, position: 0, duration: 0, ...more });
const names = (list: MediaTitle[]) => list.map((t) => t.title);

test('sorts by title with accents among their letters, and by a value with ties and missing ones after', () => {
  const list = [title('Zodiac', { rating: 7.7 }), title('Élite'), title('Dune', { rating: 8 }), title('Fargo', { rating: 8 }), title('10 Things')];
  expect(names(sorted(list, ''))).toEqual(['10 Things', 'Dune', 'Élite', 'Fargo', 'Zodiac']);
  expect(names(sorted(list, 'rating'))).toEqual(['Dune', 'Fargo', 'Zodiac', '10 Things', 'Élite']);
  expect(names(sorted([title('Old', { added: '2020-01-01T00:00:00Z' }), title('Never'), title('New', { added: '2024-01-01T00:00:00Z' })], 'added'))).toEqual(['New', 'Old', 'Never']);
});

test('search ignores accents and case, and puts titles that start with the text first', () => {
  const list = [title('The Amélie Story'), title('Amélie'), title('Dune')];
  expect(names(search(list, ' AMELIE '))).toEqual(['Amélie', 'The Amélie Story']);
  expect(search(list, '  ')).toEqual([]);
});

test('filters by genre and unwatched together', () => {
  const list = [title('A', { genres: ['Drama'], watched: true }), title('B', { genres: ['Drama'] }), title('C')];
  expect(names(list.filter((t) => keep(t, { genre: 'Drama', unwatched: true })))).toEqual(['B']);
  expect(names(list.filter((t) => keep(t, { genre: '', unwatched: false })))).toEqual(['A', 'B', 'C']);
});

test('says how long something lasts', () => {
  expect([47, 60, 130, 0].map(lasts)).toEqual(['47 min', '1 h', '2 h 10 min', null]);
});

test('a show starts at its first episode not watched, and not with its specials', () => {
  const list = [[0, 1], [1, 1], [1, 2]].map(([season_number, n]) => ({ season_number, n }));
  const up = (episodes: typeof list, ...seen: number[]) => firstUp(episodes, (e) => seen.includes(e.n))?.n;
  expect([up(list), up(list, 1), up(list, 1, 2), up(list.slice(0, 1)), up([])]).toEqual([1, 2, 1, 1, undefined]);
});
