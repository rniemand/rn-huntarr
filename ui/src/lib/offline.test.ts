// @vitest-environment jsdom
// @vitest-environment-options { "url": "http://localhost/" }
import { beforeEach, expect, test, vi } from 'vitest';

// Newer Node versions have a localStorage of their own, which hides the browser one
const page = (globalThis as unknown as { jsdom: { window: Window & typeof globalThis } }).jsdom.window;
for (const name of ['localStorage', 'Storage'] as const) Object.defineProperty(globalThis, name, { value: page[name], configurable: true });

let playlists: Record<string, { name: string; songs: number[]; errors?: string[] } | undefined>;
let asked: string[];
let up: boolean;
let refused: number; // a play's status
const song = (n: number) => ({ instance_id: 'a', track_id: n, track_file_id: n, title: `Song ${n}`, artist: 'X', album: 'Y', artist_id: 1, album_id: 1, album_images: null });

beforeEach(() => {
  vi.resetModules();
  localStorage.clear();
  localStorage.setItem('rnh-offline-user', 'kim');
  document.cookie = 'XSRF-TOKEN=t';
  [playlists, asked, up, refused] = [{}, [], true, 0];
  vi.stubGlobal('isSecureContext', true);
  const files = new Map<string, Response>();
  vi.stubGlobal('caches', { open: async () => ({ put: async (k: string, v: Response) => void files.set(k, v), add: async () => {}, addAll: async () => {}, match: async (k: string) => files.get(k),
    keys: async () => [...files.keys()].map((k) => ({ url: `http://localhost${k}` })), delete: async (r: { url: string } | string) => files.delete(typeof r === 'string' ? r : new URL(r.url).pathname) }), delete: async () => files.clear() });
  Object.defineProperty(navigator, 'serviceWorker', { value: { register: async () => {} }, configurable: true });
  vi.stubGlobal('fetch', async (url: string, init: RequestInit = {}) => {
    if (!up) throw new TypeError('Failed to fetch');
    asked.push(`${init.method ?? 'GET'} ${url}`);
    if (url === '/offline.json') return Response.json({ files: [] });
    const list = /saved-queues\/(\d+)/.exec(url)?.[1];
    if (list) {
      const p = playlists[list];
      return p ? Response.json({ name: p.name, tracks: p.songs.map(song), errors: p.errors ?? [] }) : Response.json({ error: 'gone' }, { status: 404 });
    }
    if (url.includes('/plays/')) return refused ? Response.json({ error: 'no' }, { status: refused }) : Response.json({ instance_id: 'a', track_id: 1, count: 5 });
    return url.includes('trackfiles/404/') ? Response.json({ error: 'lost' }, { status: 404 }) : new Response('music');
  });
});
const load = async () => ({ o: await import('./offline.svelte'), q: await import('./quality.svelte'), t: await import('./savedTracks') });
const ids = (list: { trackFileId: number }[]) => list.map((s) => s.trackFileId).sort((a, b) => a - b);

test('a kept playlist follows what is added to and removed from it (PLAY-44)', async () => {
  const { o, t } = await load();
  await o.saveSongs([t.toItem(song(1))]); // by itself
  playlists[7] = { name: 'Run', songs: [1, 2, 3] };
  expect(await o.keepList(7)).toBe(2);
  expect(o.isKept(7)).toBe(true);
  playlists[7] = { name: 'Running', songs: [3, 4, 404] };
  expect(await o.catchUp()).toBe(1); // a lost file doesn't keep the rest away
  expect(ids(o.savedSongs())).toEqual([1, 3, 4]);
  expect(o.keptLists()[0].name).toBe('Running');
  expect(await o.catchUp()).toBe(0); // looked a moment ago
  playlists[7] = { name: 'Running', songs: [4], errors: ["Lidarr doesn't answer"] };
  await o.catchUp(true);
  expect(ids(o.savedSongs())).toEqual([1, 3, 4]); // perhaps only out of reach
  await o.removeSongs([{ instanceId: 'a', trackFileId: 4 }]);
  playlists[7] = { name: 'Running', songs: [3, 4] };
  await o.catchUp(true);
  expect(ids(o.savedSongs())).toEqual([1, 3]); // taken off by hand: it stays away
  await o.dropList(7);
  expect(ids(o.savedSongs())).toEqual([1]);
  expect(o.isKept(7)).toBe(false);
});
test('a song of two kept playlists goes with the last of them, and a deleted playlist leaves its songs (PLAY-44)', async () => {
  const { o } = await load();
  [playlists[7], playlists[8]] = [{ name: 'A', songs: [1, 2] }, { name: 'B', songs: [2, 3] }];
  await o.keepList(7);
  await o.keepList(8);
  await o.dropList(7);
  expect(ids(o.savedSongs())).toEqual([2, 3]);
  delete playlists[8];
  await o.catchUp(true);
  expect([o.isKept(8), ids(o.savedSongs())]).toEqual([false, [2, 3]]);
});
test('songs are asked for smaller when this device wants that (PLAY-43)', async () => {
  const { o, q, t } = await load();
  const at = (n: number) => o.streamOf({ instanceId: 'a', trackFileId: n });
  expect(at(1)).toBe('/api/instances/a/trackfiles/1/stream');
  q.setMusicQuality('light');
  expect(at(1)).toBe('/api/instances/a/trackfiles/1/stream?light=true');
  await o.saveSongs([t.toItem(song(1))]);
  expect(asked).toContain('GET /api/instances/a/trackfiles/1/stream?light=true');
  expect(at(1)).toBe('/api/instances/a/trackfiles/1/stream?saved');
  q.setMusicQuality('mobile'); // on Wi-Fi, or a browser that doesn't say
  expect(at(2)).toBe('/api/instances/a/trackfiles/2/stream');
  Object.defineProperty(navigator, 'connection', { value: { type: 'cellular' }, configurable: true });
  expect(at(2)).toBe('/api/instances/a/trackfiles/2/stream?light=true');
  Object.defineProperty(navigator, 'connection', { value: undefined, configurable: true });
});
test('plays without the server are told later, each once (PLAY-44)', async () => {
  const { countPlay, catchUpPlays, playsOf } = await import('./plays.svelte');
  const waiting = () => JSON.parse(localStorage.getItem('rnh-late-plays') ?? '[]').length;
  up = false;
  countPlay({ instanceId: 'a', trackId: 1 });
  countPlay({ instanceId: 'a', trackId: 1 });
  await vi.waitFor(() => expect(waiting()).toBe(2));
  await catchUpPlays();
  expect(waiting()).toBe(2); // still out of reach
  up = true;
  await Promise.all([catchUpPlays(), catchUpPlays()]);
  expect(asked.filter((a) => /POST \/api\/instances\/a\/plays\/1\?at=20/.test(a))).toHaveLength(2);
  expect([waiting(), playsOf({ instanceId: 'a', trackId: 1 })]).toEqual([0, 5]);
  localStorage.setItem('rnh-late-plays', JSON.stringify([{ user: 'someone', instanceId: 'a', trackId: 1, at: 'x' }, { user: 'kim', instanceId: 'a', trackId: 1, at: 'x' }]));
  refused = 404;
  await catchUpPlays();
  expect(waiting()).toBe(1); // its Lidarr is gone; another account's stay for them
});
