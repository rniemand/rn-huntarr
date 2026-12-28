import { expect, test } from 'vitest';
import { showLeft, takes, toWatch, afterFilm, near, notHere, about, first, firstUp, genreLinks, isFact, keep, lastSeen, lasts, readFilter, search, sorted, upNext, upTo, writeFilter, type Filter, type MediaCard, type MediaHome, type MediaTitle } from './media';

const title = (name: string, more: Partial<MediaTitle> = {}): MediaTitle => ({ kind: 'movie', instance_id: 'i', instance_name: null, id: 1, title: name, year: 2000,
  added: null, rating: null, genres: [], poster: null, watched: false, unwatched: 0, position: 0, duration: 0, listed: null, started: false, codec: null, uhd: null, runtime: 0, place: 0, here: true, hidden: false, ...more });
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

const any: Filter = { genre: '', seen: '', picture: '', codec: '', length: '', decade: '', rating: '', sound: '', subtitles: '' };
test('filters by decade and by the least rating', () => {
  const list = [title('Old', { year: 1994, rating: 8.4 }), title('New', { year: 2003, rating: 6.9 }), title('Unknown', { year: 0, rating: null })];
  expect(names(list.filter((t) => keep(t, { ...any, decade: '1990' })))).toEqual(['Old']);
  expect(names(list.filter((t) => keep(t, { ...any, rating: '6' })))).toEqual(['Old', 'New']);
  expect(names(list.filter((t) => keep(t, { ...any, rating: '7' })))).toEqual(['Old']);
  expect(readFilter(new URLSearchParams('decade=1990s&rating=7'))).toEqual({ ...any, rating: '7' });
});
test('filters by length, without those whose length is not known', () => {
  const list = [title('Short', { runtime: 85 }), title('Long', { runtime: 120 }), title('Unknown')];
  expect(names(list.filter((t) => keep(t, { ...any, length: '100' })))).toEqual(['Short']);
  expect(names(list.filter((t) => keep(t, { ...any, length: 'long' })))).toEqual(['Long']);
});
test('filters by genre and unwatched together', () => {
  const list = [title('A', { genres: ['Drama'], watched: true }), title('B', { genres: ['Drama'] }), title('C')];
  expect(names(list.filter((t) => keep(t, { ...any, genre: 'Drama', seen: 'unwatched' })))).toEqual(['B']);
  expect(names(list.filter((t) => keep(t, any)))).toEqual(['A', 'B', 'C']);
});

test('filters by how far it is watched, and keeps the filters in the address (MEDIA-29)', () => {
  const list = [title('Seen', { watched: true }), title('Halfway', { started: true }), title('New')];
  expect((['unwatched', 'started', 'watched'] as const).map((seen) => names(list.filter((t) => keep(t, { ...any, seen }))))).toEqual([['Halfway', 'New'], ['Halfway'], ['Seen']]);
  const params = new URLSearchParams('q=dune&codec=AV1');
  const filter: Filter = { genre: 'Sci-Fi & Fantasy', seen: 'started', picture: '4K HDR', codec: '', length: '90', decade: '1990', rating: '7', sound: 'ja', subtitles: 'en' };
  writeFilter(params, filter);
  expect(params.has('codec')).toBe(false);
  expect(params.get('q')).toBe('dune');
  expect(readFilter(new URLSearchParams(params.toString()))).toEqual(filter);
  expect([readFilter(new URLSearchParams('q=dune')), readFilter(new URLSearchParams('seen=toString&length=toString'))]).toEqual([null, any]);
});

test('filters by picture and codec, on what the files are', () => {
  const files = { A: { codecs: ['HEVC MKV'], uhd: '4K HDR' }, B: { codecs: ['H.264 MKV', 'HEVC MKV'], uhd: 'HDR' }, C: { codecs: ['H.264 MKV'], uhd: '4K' }, D: { codecs: [], uhd: null } };
  const kept = (f: Partial<typeof any>) => [...Object.entries(files), ['E', undefined] as const].filter(([n, of]) => keep(title(n), { ...any, ...f }, of)).map(([n]) => n).join('');
  expect([kept({}), kept({ picture: '4K' }), kept({ picture: 'HDR' }), kept({ picture: '4K HDR' })]).toEqual(['ABCDE', 'AC', 'AB', 'A']);
  expect([kept({ codec: 'HEVC MKV' }), kept({ codec: 'H.264 MKV', picture: '4K' })]).toEqual(['AB', 'C']);
});

test('filters by the languages of the sound and the subtitles (MEDIA-64)', () => {
  const spoken = { A: { audio: ['en', 'ja'], subtitles: ['en'] }, B: { audio: ['ja'], subtitles: [] } };
  const kept = (f: Partial<typeof any>) => [...Object.entries(spoken), ['C', undefined] as const].filter(([n, of]) => keep(title(n), { ...any, ...f }, undefined, of)).map(([n]) => n).join('');
  expect([kept({}), kept({ sound: 'ja' }), kept({ sound: 'ja', subtitles: 'en' }), kept({ sound: 'fr' })]).toEqual(['ABC', 'AB', 'A', '']);
});

test('a genre links to its titles', () => {
  const [link] = genreLinks('shows', ['Sci-Fi & Fantasy']);
  expect(readFilter(new URL(link.href, 'http://x').searchParams)?.genre).toBe('Sci-Fi & Fantasy');
  expect([genreLinks('movies', null), 0, '', null, 2020, [link]].filter(isFact)).toEqual([2020, [link]]);
});

test('names the days around today, by the calendar and not by 24 hours (MEDIA-53)', () => {
  const now = new Date(2026, 2, 1, 23, 30);
  const day = (...at: [number, number, number, number]) => near(new Date(...at).toISOString(), now);
  expect([day(2026, 1, 27, 23), day(2026, 1, 28, 1), day(2026, 2, 1, 0), day(2026, 2, 2, 0), day(2026, 2, 3, 0)]).toEqual([null, 'yesterday', 'today', 'tomorrow', null]);
});

test('says how long something lasts', () => {
  expect([47, 60, 130, 0].map(lasts)).toEqual(['47 min', '1 h', '2 h 10 min', null]);
});

test('a show starts at its first episode not watched, and not with its specials', () => {
  const list = [[0, 1], [1, 1], [1, 2]].map(([season_number, n]) => ({ season_number, n }));
  const up = (episodes: typeof list, ...seen: number[]) => firstUp(episodes, (e) => seen.includes(e.n))?.n;
  expect([up(list), up(list, 1), up(list, 1, 2), up(list.slice(0, 1)), up([])]).toEqual([1, 2, 1, 1, undefined]);
});

const card = (title: string, more: Partial<MediaCard> = {}): MediaCard => ({ kind: 'movie', instance_id: 'i', instance_name: null, id: 1, series_id: 0, title, year: 2000,
  at: '2024-01-01T00:00:00Z', poster: null, fanart: null, overview: null, watched: false, position: 0, duration: 0, code: null, episode_title: null, season: 0, new: 0, picture: null, ...more });

test('Home opens with what was watched last, else with what is newest', () => {
  const old = card('Old'), fresh = card('Fresh', { kind: 'show', at: '2024-06-01T00:00:00Z' });
  const rows = (more: Partial<MediaHome>): MediaHome => ({ continue: [], movies: [], episodes: [], aired: [], soon: [], list: [], leaving: [], unreachable: [], ...more });
  expect(first(rows({ continue: [old], episodes: [fresh] }))?.title).toBe('Old');
  expect(first(rows({ movies: [old], episodes: [fresh] }))?.title).toBe('Fresh');
  expect(first(rows({ movies: [old] }))?.title).toBe('Old');
  expect(first(rows({ list: [old] }))?.title).toBe('Old');
  expect(first(rows({ aired: [old] }))?.title).toBe('Old');
  expect(first(rows({}))).toBeUndefined();
});

test('a card opens the season of its episodes, and a show from My List its own choice', () => {
  const show = { kind: 'show' as const, series_id: 7, season: 2 };
  expect([about(card('', { ...show, new: 1 })), about(card('', { ...show, season: 0 })), about(card('', { ...show, kind: 'episode' })), about(card(''))])
    .toEqual(['/media/show/i/7/2', '/media/show/i/7', '/media/show/i/7/2', '/media/movie/i/1']);
});

test('says how much of a card is left', () => {
  expect([{ position: 3000, duration: 7200 }, { position: 5990, duration: 6000 }, { position: 10, duration: 6000 }, {}].map((c) => upNext(card('', c)))).toEqual(['1 h 10 min left', '1 min left', 'Next', 'Next']);
});

test('upTo (MEDIA-27) keeps specials apart and takes a file whole', () => {
  const all = [[0, 1, 9], [1, 1, 1], [1, 2, 2], [2, 1, 3], [2, 2, 3], [2, 3, 4]].map(([season_number, episode_number, episode_file_id]) => ({ season_number, episode_number, episode_file_id }));
  const codes = (n: number) => upTo(all, all[n]).map((e) => `${e.season_number}x${e.episode_number}`).join(' ');
  expect([codes(0), codes(2), codes(3)]).toEqual(['0x1', '1x1 1x2', '1x1 1x2 2x1 2x2']);
});

test('episodes that are not here are still to come, without a date, or missing', () => {
  const e = (id: number, air_date_utc: string | null, has_file = false) => ({ id, has_file, air_date_utc });
  const { coming, undated, missing } = notHere([e(1, '2024-01-01T00:00:00Z', true), e(2, '2024-01-02T00:00:00Z'), e(3, '2024-03-01T00:00:00Z'), e(4, '2024-02-01T00:00:00Z'), e(5, null)], Date.parse('2024-01-15T00:00:00Z'));
  expect([coming, undated, missing].map((list) => list.map((x) => x.id))).toEqual([[4, 3], [5], [2]]);
});

test('after a film: at most four like it, none watched or begun (WATCH-57)', () => {
  const similar = [title('Seen', { watched: true }), title('Begun', { started: true }), ...['A', 'B', 'C', 'D', 'E'].map((n) => title(n))];
  expect(names(afterFilm({ similar }))).toEqual(['A', 'B', 'C', 'D']);
});

test('tells the last watched episodes before the one to go on with, after two weeks away (MEDIA-79)', () => {
  const now = Date.parse('2026-06-30T00:00:00Z');
  const episodes = [0, 1, 1, 1, 1, 1, 2].map((season_number, id) => ({ id, season_number, overview: id === 2 ? null : `story ${id}` }));
  const seen = (ids: number[], day: string) => Object.fromEntries(ids.map((id) => [id, { watched: true, updated_at: `${day}T00:00:00Z` }]));
  const ids = (progress: Parameters<typeof lastSeen>[2], up = 6) => lastSeen(episodes, episodes[up], progress, now).map((e) => e.id);
  expect(ids(seen([0, 1, 2, 3, 4, 5], '2026-06-01'))).toEqual([3, 4, 5]);
  expect(ids(seen([0, 1, 2, 3], '2026-06-01'), 4)).toEqual([1, 3]); // no story, and a special
  expect(ids(seen([1, 3, 5], '2026-06-01'), 4)).toEqual([1, 3]); // nothing after it
  expect(ids({ ...seen([1, 3], '2026-06-01'), ...seen([4], '2026-06-20') })).toEqual([]); // not long ago
  expect(ids({ 5: { watched: false, updated_at: '2026-06-01T00:00:00Z' } })).toEqual([]);
  expect(lastSeen(episodes, undefined, seen([1], '2026-06-01'), now)).toEqual([]);
});

test('says how much of a show or list is left, and when it is done at the pace of the last two weeks', () => {
  const day = 24 * 3600_000;
  const now = Date.UTC(2026, 11, 28);
  const episodes = Array.from({ length: 12 }, (_, i) => ({ id: i, season_number: i ? 1 : 0, runtime: i === 11 ? 0 : 60 }));
  const seen = (ago: number) => ({ watched: true, position: 0, updated_at: new Date(now - ago * day).toISOString() });
  const halfway = { watched: false, position: 1800 };
  expect(showLeft(episodes, { 1: seen(6), 2: seen(3), 3: seen(1), 4: halfway }, 30, now)).toEqual({ episodes: 8, minutes: 30 + 6 * 60 + 30, done: new Date(now + 16 * day).toISOString() }); // 3 in 6 days
  expect(showLeft(episodes, { 1: seen(1), 2: seen(1), 3: seen(1) }, 30, now).done).toBeNull(); // marked in one go
  expect(showLeft(episodes, { 1: seen(40), 2: seen(39), 3: seen(38) }, 30, now).done).toBeNull();
  expect([takes(47), takes(150), takes(540)]).toEqual(['47 min', '2 h 30 min', 'about 9 hours']);
  expect(toWatch([title('Seen', { runtime: 90, watched: true }), title('Halfway', { runtime: 100, position: 3000 }), title('Show', { kind: 'show', runtime: 30, unwatched: 4 }), title('Gone', { runtime: 90, here: false })])).toBe(170);
});
