import { expect, test } from 'vitest';
import { sortGallery } from './library';
import { collectionSorts, listed, tally, type CollectionMovie, type MovieCollection } from './collections';

const movie = (title: string, m: Partial<CollectionMovie> = {}): CollectionMovie =>
  ({ tmdb_id: 1, title, year: 2000, out: true, ignored: false, link: '', poster: null, movie_id: null, has_file: false, monitored: false, ...m });
const collection = (title: string, movies: CollectionMovie[]): MovieCollection =>
  ({ id: 1, title, overview: null, monitored: false, root_folder: null, quality_profile_id: 1, search_on_add: true, movies });

const dune = collection('Dune Collection', [movie('Dune', { movie_id: 5 }), movie('Dune: Part Two'), movie('Dune 3', { out: false })]);
const done = collection('Alien Collection', [movie('Alien', { movie_id: 6 }), movie('Aliens', { ignored: true }), movie('Alien 9', { out: false })]);

test('only movies that are out and not ignored count as missing', () => {
  expect(listed([dune, done], '', true)).toEqual([dune]);
  expect(listed([dune, done], '', false)).toEqual([dune, done]);
});

test('a search matches the collection or one of its movies', () => {
  expect(listed([dune, done], 'part two', false)).toEqual([dune]);
  expect(listed([dune, done], 'alien coll', false)).toEqual([done]);
});

test('nearly complete first puts what lacks nothing last', () => {
  const alone = collection('Zorro Collection', [movie('Zorro'), movie('Zorro 2')]);
  const order = (key: string) => sortGallery([done, dune, alone], collectionSorts[key]?.[1], (c) => c.title);
  expect(order('')).toEqual([done, dune, alone]);
  expect(order('nearly')).toEqual([dune, alone, done]);
  expect(order('missing')).toEqual([alone, dune, done]);
});

test('the tally leaves out what there is none of', () => {
  expect(tally(dune)).toBe('1 of 3 in your library · 1 missing · 1 not out yet');
  expect(tally(done)).toBe('1 of 3 in your library · 1 not out yet · 1 ignored');
});
