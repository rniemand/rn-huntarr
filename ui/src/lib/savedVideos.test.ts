// @vitest-environment jsdom
// @vitest-environment-options { "url": "http://localhost/" }
import { beforeEach, expect, test, vi } from 'vitest';
import type { PhoneVideo } from './phoneVideos.svelte';

// Newer Node versions have a localStorage of their own, which hides the browser one
const page = (globalThis as unknown as { jsdom: { window: Window & typeof globalThis } }).jsdom.window;
for (const name of ['localStorage', 'Storage'] as const) Object.defineProperty(globalThis, name, { value: page[name], configurable: true });

const MB = 1024 * 1024;
let kept: Map<string, Response>;
let asked: string[];
let up: boolean;
let breaksAt: number; // the part whose answer has an error
let quota: number;
let theirs: { item_id: number; position: number; updated_at: string }[];
const video = (id: number, size: number): PhoneVideo => ({ id, title: `Film ${id}`, url: `/media/movie/a/${id}`, height: 720, size, state: 'ready', progress: null, error: null, kept_until: null, instance_id: 'a', item_id: id, file_id: id, file: `/api/phone/${id}` });

beforeEach(() => {
  vi.resetModules();
  localStorage.clear();
  localStorage.setItem('rnh-offline-user', 'kim');
  document.cookie = 'XSRF-TOKEN=t';
  [kept, asked, up, breaksAt, quota, theirs] = [new Map(), [], true, -1, 1e12, []];
  vi.stubGlobal('isSecureContext', true);
  const stores: Record<string, Map<string, Response>> = { 'rnh-videos': kept };
  vi.stubGlobal('caches', { delete: async (n: string) => { stores[n]?.clear(); }, open: async (n: string) => { const files = (stores[n] ??= new Map()); return { put: async (k: string, v: Response) => void files.set(k, v), addAll: async () => {},
    keys: async () => [...files.keys()].map((k) => ({ url: `http://localhost${k}` })), delete: async (r: { url: string } | string) => files.delete(typeof r === 'string' ? r : new URL(r.url).pathname) }; } });
  Object.defineProperty(navigator, 'serviceWorker', { value: { register: async () => {} }, configurable: true });
  Object.defineProperty(navigator, 'storage', { value: { estimate: async () => ({ quota, usage: 0 }), persist: async () => true }, configurable: true });
  vi.stubGlobal('fetch', async (url: string, init: RequestInit = {}) => {
    if (!up) throw new TypeError('Failed to fetch');
    const range = /bytes=(\d+)-(\d+)/.exec(new Headers(init.headers).get('Range') ?? '');
    asked.push(`${init.method ?? 'GET'} ${url}${range ? ` ${Number(range[1]) / (8 * MB)}` : ''}${init.body ? ` ${JSON.parse(init.body as string).position}` : ''}`);
    if (url === '/offline.json') return Response.json({ files: [] });
    if (url.endsWith('/subtitles')) return Response.json([{ language: 'en', label: 'English', forced: false, sdh: false, text: 'WEBVTT' }]);
    if (url.includes('/watch')) return init.method === 'PUT' ? new Response(null, { status: 204 }) : Response.json(theirs);
    if (Number(range![1]) === breaksAt * 8 * MB) return Response.json({ error: 'The disk is gone.' }, { status: 500 });
    const res = new Response(null, { status: 206 });
    res.blob = async () => ({ size: Number(range![2]) - Number(range![1]) + 1 }) as Blob;
    return res;
  });
  vi.stubGlobal('Response', class extends Response { constructor(body?: unknown, init?: ResponseInit) { super(typeof body === 'string' ? body : null, init); } });
});
const load = () => import('./savedVideos.svelte');

test('a save that breaks off goes on where it was, and removing leaves nothing (MEDIA-75)', async () => {
  const s = await load();
  breaksAt = 2;
  await s.saveVideos([video(1, 20 * MB)]);
  expect([s.videos.error, s.savedAs(1)!.done, s.isWhole(s.savedAs(1)!)]).toEqual(['The disk is gone.', 2, false]);
  [breaksAt, asked] = [-1, []];
  await s.saveVideos();
  expect(asked.filter((a) => a.includes('/api/phone'))).toEqual(['GET /api/phone/1 2']);
  expect(s.isWhole(s.savedAs(1)!)).toBe(true);
  expect([...kept.keys()]).toEqual(['/api/phone/1/subtitles/0', '/api/phone/1/info', '/api/phone/1/part/0', '/api/phone/1/part/1', '/api/phone/1/part/2']);
  await s.saveVideos([video(1, 20 * MB), video(12, MB)]); // the first is here already
  expect(s.savedVideos().map((v) => v.id)).toEqual([1, 12]);
  await s.removeVideo(1);
  expect([...kept.keys()].every((k) => k.startsWith('/api/phone/12/'))).toBe(true);
  await s.removeVideo(12);
  expect([kept.size, localStorage.getItem('rnh-offline-videos')]).toEqual([0, null]);
});
test('what has no room is refused before it starts', async () => {
  const s = await load();
  quota = 500e6;
  await expect(s.saveVideos([video(1, 450e6)])).rejects.toThrow('too little room');
  expect(s.savedVideos()).toEqual([]);
});
test('the place is told once RnHuntarr answers, and the later one counts', async () => {
  const s = await load();
  await s.saveVideos([video(1, MB)]);
  up = false;
  s.keepPlace(1, 600, 6000);
  await s.tellPlaces();
  expect([s.savedAs(1)!.told, await s.placeFor(s.savedAs(1)!)]).toEqual([false, 595]);
  [up, asked] = [true, []];
  await s.tellPlaces();
  await s.tellPlaces();
  expect(asked).toEqual(['PUT /api/instances/a/watch/1/progress 600']);
  expect(s.savedAs(1)!.told).toBe(true);
  theirs = [{ item_id: 1, position: 3000, updated_at: '2100-01-01T00:00:00Z' }]; // went on elsewhere
  expect(await s.placeFor(s.savedAs(1)!)).toBe(2995);
  theirs = [];
  s.keepPlace(1, 5900, 6000);
  expect([s.savedAs(1)!.watched, await s.placeFor(s.savedAs(1)!)]).toEqual([true, 0]);
  await s.tellPlaces();
  up = false; // seen to the end again, and opened once more, without a connection
  s.keepPlace(1, 5950, 6000);
  await new Promise((r) => setTimeout(r, 5));
  s.keepPlace(1, 12, 6000);
  await s.tellPlaces();
  [up, asked] = [true, []];
  await s.tellPlaces();
  expect(asked).toEqual(['PUT /api/instances/a/watch/1/progress 6000', 'PUT /api/instances/a/watch/1/progress 12']);
});

test('the next episode on this device, and whether one is missing in between (MEDIA-81)', async () => {
  const s = await load();
  const at = (id: number, title: string, more = {}) => ({ id, title, url: '/media/show/a/7', size: MB, done: 1, ...more }) as unknown as Parameters<typeof s.nextSaved>[1];
  const list = [at(5, 'Show S02E01 · E'), at(1, 'Show S01E01 · A'), at(2, 'Show S01E02-E03 · B'), at(4, 'Show S01E05'), at(9, 'Show S01E04 · Not whole', { done: 0 }), at(8, 'Other S01E02', { url: '/media/show/a/8' }), at(7, 'Film (2000)')];
  const next = (id: number) => { const n = s.nextSaved(list, list.find((v) => v.id === id)!); return n && [n.video.id, n.follows]; };
  expect([next(1), next(2), next(4), next(5), next(7)]).toEqual([[2, true], [4, false], [5, false], null, null]);
});
