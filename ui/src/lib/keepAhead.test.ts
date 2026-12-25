// @vitest-environment jsdom
// @vitest-environment-options { "url": "http://localhost/" }
import { beforeEach, expect, test, vi } from 'vitest';

const page = (globalThis as unknown as { jsdom: { window: Window & typeof globalThis } }).jsdom.window;
for (const name of ['localStorage', 'Storage'] as const) Object.defineProperty(globalThis, name, { value: page[name], configurable: true });

const calls = vi.hoisted(() => ({ asked: [] as number[], removed: [] as number[], deleted: [] as string[], saved: [] as { id: number; file: string; instance: string; kept?: string; done: number; size: number }[],
  server: [] as { id: number; instance_id: string; item_id: number; height: number; state: string; error: string | null; file: string }[], watched: [] as number[], next: null as number | null }));
const episodes = [[9, 0, 1], [1, 1, 1], [2, 1, 2], [3, 1, 3], [4, 2, 1], [5, 2, 2]].map(([id, season_number, episode_number]) => ({ id, season_number, episode_number, has_file: true, episode_file_id: id * 10 }));

vi.mock('./api', () => ({ api: async (_: string, url: string) => void calls.deleted.push(url), get: async () => episodes, message: String, ApiError: class extends Error { status = 0; } }));
vi.mock('./offline.svelte', () => ({ canSave: true, who: () => 'kim' }));
vi.mock('./quality.svelte', () => ({ onMobile: () => false }));
vi.mock('./session.svelte', () => ({ session: {} }));
vi.mock('./watch', () => ({ loadContinue: async () => (calls.next ? { item_id: calls.next } : null), loadProgress: async () => Object.fromEntries(calls.watched.map((i) => [i, { watched: true }])) }));
vi.mock('./phoneVideos.svelte', () => ({ phoneVideos: { get list() { return calls.server; } }, loadPhoneVideos: async () => {},
  askPhoneVideo: async (instance_id: string, file: number, height: number) => {
    calls.asked.push(file);
    const made = { id: file + 1, instance_id, item_id: file / 10, height, state: 'waiting', error: null, file: `/api/instances/a/videofiles/${file}/phone/${file + 1}` };
    calls.server.push(made);
    return made;
  } }));
vi.mock('./savedVideos.svelte', () => ({ videos: { playing: null, error: '' }, savedVideos: () => calls.saved, isWhole: () => true,
  removeVideo: async (id: number) => { calls.removed.push(id); calls.saved = calls.saved.filter((v) => v.id !== id); },
  saveVideos: async ([v]: { id: number; file: string }[], kept: string) => void calls.saved.push({ id: v.id, file: v.file, instance: 'a', kept, done: 1, size: 1 }) }));

const { nextFiles, keepShow, catchUpShows, keptShows, leaveOut, dropShow } = await import('./keepAhead.svelte');
const done = () => vi.waitFor(async () => { const { ahead } = await import('./keepAhead.svelte'); expect(ahead.busy).toBe(false); });

beforeEach(() => vi.useRealTimers());

test('the next files: from the one to go on with, without what was watched, and no specials', () => {
  const seen = (...ids: number[]) => (id: number) => ids.includes(id);
  expect(nextFiles(episodes, seen(), null, 2)).toEqual([10, 20]);
  expect(nextFiles(episodes, seen(1), 3, 2)).toEqual([30, 40]); // 2 was passed over
  expect(nextFiles(episodes, seen(3, 4), 2, 3)).toEqual([20, 50]);
  expect(nextFiles(episodes, seen(1, 2, 3, 4, 5), null, 3)).toEqual([]);
  expect(nextFiles([{ ...episodes[1] }, { ...episodes[2], episode_file_id: 10 }, episodes[3]], seen(), null, 2)).toEqual([10, 30]); // two episodes in one file
});

test('asks, saves what is ready, and lets a watched one go for the next', async () => {
  keepShow('a', '7', 'Show', 2, 720);
  await done();
  expect(calls.asked).toEqual([10, 20]);
  expect(keptShows()[0]).toMatchObject({ waiting: 2, asked: [11, 21] });

  calls.server[0].state = 'ready';
  calls.server[1].state = 'failed';
  await catchUpShows(true);
  expect(calls.saved.map((v) => [v.id, v.kept])).toEqual([[11, 'a/7']]);
  expect(calls.asked).toEqual([10, 20]); // the one that failed isn't asked for again and again
  expect(keptShows()[0]).toMatchObject({ waiting: 0, asked: [21], problem: expect.stringMatching(/smaller/) });
  expect(calls.deleted).toEqual(['/api/phone-videos/11']);

  calls.saved.push({ id: 99, file: '/api/instances/a/videofiles/50/phone/99', instance: 'a', done: 1, size: 1 }); // saved by hand
  [calls.watched, calls.next] = [[1, 2], 3];
  await catchUpShows(true);
  expect(calls.removed).toEqual([11]);
  expect(calls.asked).toEqual([10, 20, 30, 40]);

  for (const v of calls.server) if (v.state === 'waiting') v.state = 'ready';
  await catchUpShows(true);
  leaveOut(calls.saved.find((v) => v.id === 31) as never);
  calls.saved = calls.saved.filter((v) => v.id !== 31);
  await catchUpShows(true);
  expect(calls.saved.map((v) => v.id)).toEqual([99, 41]); // taken off by hand: it stays away

  await dropShow(keptShows()[0]);
  expect(calls.saved.map((v) => v.id)).toEqual([99]);
  expect(keptShows()).toEqual([]);
});
