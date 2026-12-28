import { expect, test } from 'vitest';
import { listRulesText, newListRules } from './autoList';
import { fresh } from './reactions';
import { busiest, facts, isSeason, yearOf, type Heard, type Watched } from './year';

test('the year page opens with the year that just ended in January (MEDIA-95)', () => {
  expect([yearOf(new Date(2026, 11, 30)), yearOf(new Date(2027, 0, 3)), yearOf(new Date(2027, 1, 1))]).toEqual([2026, 2026, 2027]);
  expect([isSeason(new Date(2026, 11, 1)), isSeason(new Date(2027, 0, 31)), isSeason(new Date(2027, 1, 1))]).toEqual([true, true, false]);
});
test('only what there is is told, and the busiest month counts both', () => {
  expect(busiest([0, 5, 3], [0, 0, 4])).toBe(2);
  expect(busiest([], [])).toBeNull();
  const watched = { seconds: 7200, movies: 1, episodes: 0, months: [7200], streak: 1, titles: [] } as unknown as Watched;
  const heard = { seconds: 0, songs: 3, months: [], streak: 4 } as unknown as Heard;
  expect(facts(watched, heard).map(([k]) => k)).toEqual(['Watched', 'Movies', 'Different songs', 'Days in a row with music', 'Busiest month']);
  expect(facts(null, null)).toEqual([]);
});
test('the rules of a list in words (MEDIA-94)', () => {
  expect(listRulesText({ ...newListRules(), kind: 'movie', genre: 'Comedy', under: 100, from_year: 1980, to_year: 1989 }))
    .toBe('Movies · Comedy · not watched · under 100 min · 1980–1989 · up to 100, the last added first');
});
test('a reaction is shown once, and one nobody knows not at all (WATCH-66)', () => {
  const list = [{ id: 1, name: 'kim', what: 'heart' }, { id: 2, name: 'kim', what: 'odd' }, { id: 3, name: 'sam', what: 'clap' }];
  expect(fresh(list, 1).map((r) => r.id)).toEqual([3]);
  expect(fresh(undefined, 0)).toEqual([]);
});
