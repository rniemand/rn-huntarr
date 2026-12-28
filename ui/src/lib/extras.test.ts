// @vitest-environment jsdom
// @vitest-environment-options { "url": "http://localhost/" }
import { beforeEach, expect, test, vi } from 'vitest';
import { someOf, spokenText } from './spoken';
import { filterProblems, kindText, solvedText, unseen, type Problem } from './problems.svelte';

// Newer Node versions have a localStorage of their own, which hides the browser one
const page = (globalThis as unknown as { jsdom: { window: Window & typeof globalThis } }).jsdom.window;
for (const name of ['localStorage', 'Storage'] as const) Object.defineProperty(globalThis, name, { value: page[name], configurable: true });

beforeEach(() => { vi.resetModules(); vi.unstubAllGlobals(); localStorage.clear(); });

test('says what a title can be heard and read in (MEDIA-63)', () => {
  expect(spokenText({ audio: ['en', 'fr'], subtitles: ['nl'] }).short).toBe('Sound: English, French · Subtitles: Dutch');
  expect(spokenText({ audio: [], subtitles: null }).short).toBe('');
  expect([someOf([...'abcdefg']), someOf([...'abcdefgh'])]).toEqual(['a, b, c, d, e, f, g', 'a, b, c, d, e, f and 2 more']); // never "and 1 more"
});

test('turns louder songs down, and none up (PLAY-40)', async () => {
  const { gain } = await import('./loudness.svelte');
  expect(gain(-10)).toBeCloseTo(0.501, 3);
  expect([gain(-16), gain(-25), gain(null), gain(undefined)]).toEqual([1, 1, 1, 1]);
});

test('measures one song at a time, the latest wish first (PLAY-40)', async () => {
  const asked: string[] = [];
  const answers: (() => void)[] = [];
  vi.stubGlobal('fetch', (url: string) => new Promise((done) => { asked.push(url.split('/')[5]); answers.push(() => done(Response.json({ lufs: -9 }))); }));
  const { loudness, measure } = await import('./loudness.svelte');
  const song = (n: number) => ({ instanceId: 'l', trackFileId: n });
  const answer = async () => { answers.shift()!(); await new Promise((r) => setTimeout(r, 5)); };
  void measure([song(1), song(2)]);
  void measure([song(3), song(1)]); // skipped on meanwhile
  await answer();
  expect(asked).toEqual(['1', '3']);
  await answer();
  void measure([song(1), song(4)]);
  await vi.waitFor(() => expect(asked).toEqual(['1', '3', '4']));
  expect([loudness(song(1)), loudness(song(2))]).toEqual([-9, undefined]);
});

const problem = (p: Partial<Problem>): Problem => ({ id: 1, kind: 'sound', type: 'movie', instance_id: 'r', item_id: 1, media_id: 1, season: 0, title: 'Heat', episode: null, note: null, username: 'anna', mine: true, created_at: '',
  solved_at: null, answer: null, seen: false, replacing: false, messages: [], new: false, ...p });
test('a message about a problem is news until it is seen (PROB-08)', () => {
  const [open, told] = [problem({}), problem({ id: 2, new: true, messages: [{ username: 'kim', mine: false, text: 'Which one?', at: '' }, { username: 'anna', mine: true, text: 'This', at: '' }] })];
  expect(unseen([open, told]).map((p) => p.id)).toEqual([2]);
  expect(solvedText([told])).toBe('kim wrote about Heat: “Which one?”');
  expect(solvedText([problem({ solved_at: 'x' })])).toBe('Solved: Heat.');
});

// QUEUE-26
const queue = (...ids: number[]) => ids.map((n) => ({ key: `k${n}`, instanceId: 'l', trackFileId: n, title: `Song ${n}`, artist: '', album: '', albumUrl: '', cover: null }));
const store = (index: number, position: number, ...ids: number[]): Record<string, string> => ({ 'rn-huntarr.player': JSON.stringify({ queue: queue(...ids), index, continuous: null, picked: null, repeat: 'off' }),
  'rn-huntarr.player-position': JSON.stringify({ key: `k${ids[index]}`, position }) });
async function open(server: { prefs: Record<string, string> }) {
  document.cookie = 'XSRF-TOKEN=t';
  vi.stubGlobal('fetch', async (_url: string, init: RequestInit = {}) => {
    if (init.method !== 'PUT') return Response.json({ user: 1, prefs: server.prefs });
    Object.assign(server.prefs, JSON.parse(String(init.body)));
    return new Response(null, { status: 204 });
  });
  const prefs = await import('./prefs');
  await prefs.pullPrefs();
  return { ...(await import('./player.svelte')), ...prefs };
}

test('a page that is open already carries on with what was played elsewhere', async () => {
  const server = { prefs: store(0, 10, 1, 2) };
  const { player, current, takeOver } = await open(server);
  expect([await takeOver(), player.position]).toEqual([false, 10]); // nothing new
  server.prefs = store(0, 95, 1, 2); // further in the same song
  expect([await takeOver(), current()?.key, player.position]).toEqual([true, 'k1', 95]);
  server.prefs = store(1, 30, 1, 2);
  expect([await takeOver(), current()?.key, player.position, player.paused]).toEqual([true, 'k2', 30, true]);
  server.prefs = store(0, 5, 7);
  player.paused = false; // it plays here: nothing is taken over
  expect([await takeOver(), current()?.key]).toEqual([false, 'k2']);
});

test('a change made here goes first', async () => {
  const server = { prefs: store(0, 10, 1, 2) };
  const { current, takeOver, next, player, savePrefs } = await open(server);
  next();
  player.paused = true;
  expect([await takeOver(), current()?.key]).toEqual([false, 'k2']);
  await savePrefs();
  expect(JSON.parse(server.prefs['rn-huntarr.player']).index).toBe(1);
});

test('problems are found by name, person and state, and music is named its own way (PROB-09, 10)', () => {
  const list = [problem({}), problem({ id: 2, title: 'Dummy by Portishead', episode: 'Roads', type: 'music', solved_at: 'x', username: 'kim' })];
  const ids = (search: string, state = '') => filterProblems(list, search, state).map((p) => p.id);
  expect([ids(''), ids('roads'), ids('anna'), ids('', 'open'), ids('heat', 'solved')]).toEqual([[1, 2], [2], [1], [1], []]);
  expect(solvedText([list[1]])).toBe('Solved: Roads on Dummy by Portishead.');
  expect(kindText('wrong', 'music')).toBe("It's another song or album");
});
