// @vitest-environment jsdom
// @vitest-environment-options { "url": "http://localhost/" }
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import type { Cast } from './cast.svelte';

// Newer Node versions have a localStorage of their own, which hides the browser one
const page = (globalThis as unknown as { jsdom: { window: Window & typeof globalThis } }).jsdom.window;
Object.defineProperty(globalThis, 'localStorage', { value: page.localStorage, configurable: true });

const { apply, Busy, cast, castMusic, control, FarAudio, look, music, placeOf, queueChanged, slide, tracks, castTitle, lastDevice } = await import('./cast.svelte');
const { entry, next, player } = await import('./player.svelte');
const { toasts } = await import('./toast.svelte');

const song = (n: number) => entry({ instanceId: 'i', trackFileId: n, trackId: n, title: `Song ${n}`, artist: 'A', album: 'B', albumUrl: '/', cover: null });
const there = (over: Partial<Cast> = {}): Cast => ({ id: 'c', device_id: 'd', device: 'Kitchen', state: 'playing', over: null, error: null, position: 10, duration: 200, volume: 0.5, muted: false, video: null, songs_left: 3, later: [], by: null, asking: false, sleep_at: null, sleep_end: false, screen: null,
  song: { key: player.queue[player.index]?.key ?? 'gone', instance_id: 'i', track_file_id: 1, track_id: 1, title: '', artist: '', album: '', cover: null }, ...over });
let sent: [string, string, Record<string, unknown> | undefined][] = [];
let answer: (method: string, path: string) => unknown;

beforeEach(() => {
  vi.useFakeTimers();
  Object.assign(player, { queue: [song(1), song(2), song(3)], index: 0, paused: true, position: 0, repeat: 'off', continuous: null, ended: false });
  Object.assign(cast, { list: [], follow: null });
  toasts.length = 0;
  sent = [];
  answer = () => there();
  vi.stubGlobal('fetch', async (path: string, init?: RequestInit) => {
    if (path.startsWith('/api/cast')) sent.push([init?.method ?? 'GET', path, init?.body ? JSON.parse(init.body as string) : undefined]);
    return new Response(JSON.stringify(answer(init?.method ?? 'GET', path)), { headers: { 'Content-Type': 'application/json' } });
  });
});
afterEach(() => { vi.useRealTimers(); vi.unstubAllGlobals(); });

test('the queue goes to a speaker, and the player goes along with it (PLAY-45)', async () => {
  await castMusic('d', 42, false);
  expect(sent[0].slice(0, 2)).toEqual(['POST', '/api/cast']);
  expect(sent[0][2]).toMatchObject({ device: 'd', position: 42, repeat: 'off', over: false, songs: [{ track_file_id: 1 }, { track_file_id: 2 }, { track_file_id: 3 }] });
  expect([music()?.device, player.paused]).toEqual(['Kitchen', false]);

  const second = player.queue[1].key;
  apply([there({ song: { ...there().song!, key: second } })]); // the first one is over
  expect([player.queue.length, player.queue[player.index].key]).toEqual([2, second]);
  queueChanged();
  await vi.runAllTimersAsync();
  expect(sent).toHaveLength(1); // the speaker knows

  apply([there({ state: 'paused' })]); // with the speaker's own button
  expect(player.paused).toBe(true);
  apply([there({ state: 'ended', over: 'stopped', position: 77 })]);
  expect([music(), player.paused, player.position]).toEqual([null, true, 77]);
});

test('another song picked here plays there (PLAY-45)', async () => {
  await castMusic('d', 0, false);
  next();
  const picked = player.queue[player.index].key;
  apply([there({ song: { ...there().song!, key: player.queue[0].key } })]); // asked before the speaker heard of it
  expect(player.queue[player.index].key).toBe(picked);
  queueChanged();
  await vi.runAllTimersAsync();
  expect(sent[1].slice(0, 2)).toEqual(['PUT', '/api/cast/c']);
  expect(sent[1][2]).toMatchObject({ songs: [{ key: picked }, {}] });
});

test('a page opened later finds its music there, but not that of another queue (CAST-06)', () => {
  apply([there({ song: { ...there().song!, key: 'elsewhere' } })]);
  expect(music()).toBeNull();
  apply([there({ state: 'paused' })]);
  expect([music()?.id, player.paused]).toEqual(['c', true]);
});

test('its place moves on between two looks, and a command shows at once', async () => {
  apply([there()]);
  const far = new FarAudio('c');
  cast.now += 3000;
  expect(placeOf(cast.list[0])).toBe(13);
  far.pause();
  expect([far.paused, far.currentTime]).toEqual([true, 13]);
  await vi.runAllTimersAsync();
  for (const to of [20, 30, 40]) void slide('c', 'seek', to);
  expect(far.currentTime).toBe(40);
  void look(); // what the server says now is from before
  await vi.runAllTimersAsync();
  expect(sent.map(([m, p, b]) => [m, p, b?.value])).toEqual([['POST', '/api/cast/c/pause', 0], ['POST', '/api/cast/c/seek', 40]]);
});

const film = (): Cast => there({ song: null, video: { instance_id: 'i', item_id: 7, app: 'sonarr', title: 'Bluey', detail: null, poster: null, series_id: 3, subtitle: null, audio_track: 1, skips: [], next: null,
  subtitles: [{ key: 's2', language: 'en', label: 'English', forced: false, sdh: false, picture: false, late: 0 }], audio_tracks: [{ key: 1, language: 'en', label: 'English' }, { key: 2, language: 'fr', label: 'French' }] } });

test('a title goes to a TV from anywhere, in this account\'s languages (CAST-10, 12)', async () => {
  localStorage.setItem('rn-huntarr.subtitles', 'en');
  localStorage.setItem('rn-huntarr.watch-shows', JSON.stringify({ 'i/3': { subtitles: 'de' } }));
  const opened: Record<string, unknown>[] = [];
  const cast = globalThis.fetch;
  vi.stubGlobal('matchMedia', () => ({ matches: false }));
  vi.stubGlobal('fetch', (path: string, init?: RequestInit) => {
    if (!path.includes('/watch/')) return cast(path, init);
    opened.push(JSON.parse(init!.body as string));
    return Promise.resolve(new Response('{"session":"s"}', { headers: { 'Content-Type': 'application/json' } }));
  });
  answer = film;
  await castTitle('d', 'i', 7, 3, false);
  expect(opened[0]).toMatchObject({ tv: true, burn: null, burn_language: 'de' });
  expect(sent[0][2]).toMatchObject({ device: 'd', session: 's', position: null, wants: { auto_next: true, subtitles: 'de', any_subtitles: 'en' } });
  expect(lastDevice()).toBe('d');
  localStorage.clear();
});

test('what is chosen on the remote is remembered, unless it is someone else\'s (CAST-11, 13)', async () => {
  answer = film;
  await tracks({ ...film(), by: 'anna' }, 's2', 2);
  expect(localStorage.getItem('rn-huntarr.audio')).toBeNull();
  await tracks(film(), 's2', 2);
  expect(sent[1]).toEqual(['PUT', '/api/cast/c/tracks', { subtitle: 's2', audio_track: 2 }]);
  expect([localStorage.getItem('rn-huntarr.subtitles'), localStorage.getItem('rn-huntarr.audio')]).toEqual(['en', 'fr']);
  localStorage.clear();
});

test('someone else\'s music is not this player\'s (CAST-13)', () => {
  apply([there({ by: 'anna' })]);
  expect(music()).toBeNull();
});

test('only a TV that may be in use can be insisted on (CAST-14)', async () => {
  const refuse = (body: object) => vi.stubGlobal('fetch', async () => new Response(JSON.stringify(body), { status: 409, headers: { 'Content-Type': 'application/json' } }));
  refuse({ error: 'Somebody may be watching.', busy: '' });
  await expect(castMusic('d', 0, false)).rejects.toBeInstanceOf(Busy);
  refuse({ error: 'Nothing can be started before 23:00.' });
  const no = await castMusic('d', 0, true).catch((e) => e);
  expect([no instanceof Busy, no.message]).toEqual([false, 'Nothing can be started before 23:00.']);
});

test('one that failed says why, once', async () => {
  apply([there({ id: 'f' })]);
  const gone = there({ id: 'f', state: 'ended', over: 'failed', error: 'Kitchen went away.' });
  apply([gone]);
  apply([gone]);
  expect(toasts.map((t) => t.text)).toEqual(['Kitchen went away.']);
  await control('f', 'stop');
});
