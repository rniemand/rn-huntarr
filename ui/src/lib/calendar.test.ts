import { expect, test } from 'vitest';
import { byDay, itemOf, toEntries } from './calendar';

const episode = (id: number, air: string | null, more = {}) =>
  ({ id, series_id: 7, series_title: 'Show', season_number: 1, episode_number: id, title: null, air_date_utc: air, has_file: false, monitored: true, ...more });
const movie = { id: 1, title: 'Film', year: 2020, in_cinemas: '2020-03-10T00:00:00Z', digital_release: '2020-05-01T00:00:00Z', physical_release: null, has_file: true, monitored: true, is_available: true };
const album = { id: 1, title: 'Album', artist_id: 3, artist_name: 'Band', album_type: 'EP', release_date: '2020-03-10T00:00:00Z', monitored: true, statistics: null };
const local = (hour: number) => new Date(2020, 2, 10, hour).toISOString(); // 10 March, in the browser's own time

test('LIB-22/23/24: each app links to its own page and says its status', () => {
  const [e] = toEntries('sonarr', 'x', [episode(2, local(20)), episode(3, null)]);
  expect([e.href, e.tone, e.tip]).toEqual(['/sonarr/x/7/1', 'bad', 'Show S01E02 · Missing']);
  expect(toEntries('radarr', 'x', [movie]).map((m) => [m.meta, m.day.getMonth(), m.day.getDate(), m.tone])).toEqual([['In cinemas', 2, 10, 'good'], ['Digital', 4, 1, 'good']]);
  const [a] = toEntries('lidarr', 'x', [album]);
  expect([a.href, a.title, a.meta, a.tip]).toEqual(['/lidarr/x/3/1', 'Band', 'Album', 'Band – Album (EP) · Missing']);
});

test('LIB-67: a day has its episodes by time, then movies, then albums, whichever app answered first', () => {
  const all = [...toEntries('lidarr', 'c', [album]), ...toEntries('radarr', 'b', [movie]), ...toEntries('sonarr', 'a2', [episode(1, local(21))]), ...toEntries('sonarr', 'a1', [episode(1, local(9))])];
  expect(byDay(all).get(new Date(2020, 2, 10).toDateString())?.map((e) => e.key)).toEqual(['a1/1', 'a2/1', 'b/1-In cinemas', 'c/1']);
  expect(new Set(all.map((e) => e.key)).size).toBe(all.length);
});

test('LIB-77: the same episode in two instances is listed by their names, whichever answered first', () => {
  const at = (id: string, from: string) => toEntries('sonarr', id, [episode(1, local(9))]).map((e) => ({ ...e, from }));
  expect(byDay([...at('b', 'Sonarr 4K'), ...at('a', 'Sonarr')]).get(new Date(2020, 2, 10).toDateString())?.map((e) => e.from)).toEqual(['Sonarr', 'Sonarr 4K']);
});

test('CAL-04: an entry says which movie, show or artist it is of', () => {
  expect([toEntries('sonarr', 'a', [episode(1, local(9))]), toEntries('radarr', 'b', [movie]), toEntries('lidarr', 'c', [album])].map(([e]) => itemOf(e))).toEqual(['a/7', 'b/1', 'c/3']);
});
