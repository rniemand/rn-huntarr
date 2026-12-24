import { expect, it } from 'vitest';
import { searchAgain, searchNote } from './history';

it('searches again for what each kind of entry was about', () => {
  const url = (entity_key: string) => searchAgain({ instance_id: 'i', entity_key });
  expect(url('episode:5')).toBe('/api/instances/i/episodes/5/search');
  expect(url('season:7_0')).toBe('/api/instances/i/series/7/seasons/0/search');
  expect(url('series:7')).toBe('/api/instances/i/series/7/search-missing');
  expect(url('movie:3')).toBe('/api/instances/i/movies/3/search');
  expect(url('album:4')).toBe('/api/instances/i/albums/4/search');
  expect(url('artist:9')).toBe('/api/instances/i/artists/9/search-missing');
  for (const bad of ['', 'book:1', 'season:7', 'movie:3_1', 'movie:../x']) expect(url(bad)).toBeNull();
});

it('says what a search found', () => {
  expect(searchNote('Dune', undefined)).toBe('Search finished for Dune.');
  expect(searchNote('Dune', { grabbed: 0 })).toBe('Found nothing to download for Dune.');
  expect(searchNote('Dune', { grabbed: 1 })).toBe('Found a download for Dune.');
  expect(searchNote('Dune', { grabbed: 3 })).toBe('Found 3 downloads for Dune.');
  expect(searchNote('Dune', { running: true })).toMatch(/^Still searching/);
});
