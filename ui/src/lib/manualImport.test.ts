import { expect, test } from 'vitest';
import { code, describe as say, lacks, startTicked, toggleEpisode, type Episode, type ImportFile } from './manualImport';

const ep = (id: number, season: number, n: number): Episode => ({ id, season_number: season, episode_number: n, title: `Part ${n}` });
const file = (f: Partial<ImportFile> = {}): ImportFile => ({
  path: '/a', name: 'a', size: 1, item: { id: 1, title: 'Show', year: 2020 }, episodes: [], album: null, album_release_id: 0, tracks: [],
  quality_id: 4, quality: 'HDTV-720p', languages: [], reasons: [], ...f,
});

test('says what a file still lacks', () => {
  expect(lacks('radarr', file())).toBe('');
  expect(lacks('radarr', file({ item: null }))).toBe('a movie');
  expect(lacks('sonarr', file())).toBe('its episodes');
  expect(lacks('sonarr', file({ episodes: [ep(1, 1, 1)] }))).toBe('');
  expect(lacks('lidarr', file())).toBe('an album');
  expect(lacks('lidarr', file({ album: { id: 2, title: 'LP', year: 0 }, album_release_id: 3 }))).toBe('a track Lidarr recognises');
});

test('names what a file is', () => {
  expect(say('sonarr', file({ episodes: [ep(1, 1, 2)] }))).toBe('Show S01E02 · Part 2');
  expect(say('sonarr', file({ episodes: [ep(1, 1, 2), ep(2, 1, 3)] }))).toBe('Show S01E02-E03');
  expect(say('radarr', file())).toBe('Show (2020)');
  expect(say('lidarr', file({ album: { id: 2, title: 'LP', year: 0 }, tracks: [{ id: 5, number: '3', title: 'Song' }] }))).toBe('Show · LP · 3 Song');
  expect(say('sonarr', file({ item: null }))).toBe('');
});

test('ticks what the app has nothing against, or the only file', () => {
  const good = file({ path: '/good', episodes: [ep(1, 1, 1)] });
  const sample = file({ path: '/sample', episodes: [ep(1, 1, 1)], reasons: ['Sample'] });
  expect(startTicked('sonarr', [good, sample, file()])).toEqual(['/good']);
  expect(startTicked('sonarr', [sample])).toEqual(['/sample']);
});

test('episodes stay in one season, in order', () => {
  expect(code(toggleEpisode([ep(2, 1, 2)], ep(1, 1, 1)))).toBe('S01E01-E02');
  expect(code(toggleEpisode([ep(2, 1, 2)], ep(9, 2, 1)))).toBe('S02E01');
  expect(toggleEpisode([ep(2, 1, 2)], ep(2, 1, 2))).toEqual([]);
});
