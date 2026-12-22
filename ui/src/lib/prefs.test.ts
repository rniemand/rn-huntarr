// @vitest-environment jsdom
// @vitest-environment-options { "url": "http://localhost/" }
import { afterEach, beforeEach, expect, test, vi } from 'vitest';

// Newer Node versions have a localStorage of their own, which hides the browser one
const page = (globalThis as unknown as { jsdom: { window: Window & typeof globalThis } }).jsdom.window;
for (const name of ['localStorage', 'Storage'] as const) Object.defineProperty(globalThis, name, { value: page[name], configurable: true });

// UI-24: a stand-in for the server's prefs, and a page load of prefs.ts for each "visit".
let server: Record<string, string>;
let user: number;
let limit: number;
let down: boolean;
const visits: (() => void)[] = [];

beforeEach(() => {
  vi.useFakeTimers();
  localStorage.clear();
  document.cookie = 'XSRF-TOKEN=t';
  [server, user, limit, down] = [{ 'rn-huntarr.known': '1' }, 1, Infinity, false];
  vi.stubGlobal('fetch', async (_url: string, init: RequestInit = {}) => {
    if (down || (init.keepalive && String(init.body).length > 65_536)) throw new TypeError('Failed to fetch');
    if (init.method !== 'PUT') return Response.json({ user, prefs: server });
    const body = JSON.parse(String(init.body)) as Record<string, string | null>;
    if (Object.values(body).some((v) => (v?.length ?? 0) > limit)) return Response.json({ error: 'Too big' }, { status: 400 });
    for (const [k, v] of Object.entries(body)) v === null ? delete server[k] : (server[k] = v);
    return new Response(null, { status: 204 });
  });
});
afterEach(() => { visits.splice(0).forEach((end) => end()); });

const proto = Storage.prototype;
const { setItem, removeItem } = proto;
async function visit() {
  visits.splice(0).forEach((end) => end());
  vi.resetModules();
  const add = vi.spyOn(window, 'addEventListener');
  const prefs = await import('./prefs');
  const leave = add.mock.calls.find(([type]) => type === 'pagehide')![1] as () => void;
  add.mockRestore();
  visits.push(() => {
    vi.clearAllTimers();
    removeEventListener('pagehide', leave);
    [proto.setItem, proto.removeItem] = [setItem, removeItem];
  });
  await prefs.pullPrefs();
  await vi.advanceTimersByTimeAsync(0);
  return { ...prefs, leave };
}
const wait = (s: number) => vi.advanceTimersByTimeAsync(s * 1000);

test('a change is saved within 15 seconds, a removal too', async () => {
  await visit();
  localStorage.setItem('rn-huntarr.a', 'x');
  localStorage.removeItem('rn-huntarr.known');
  await wait(16);
  expect(server).toEqual({ 'rn-huntarr.a': 'x' });
});

test('leaving saves what fits; what does not fit survives the reload and is saved then', async () => {
  server['rn-huntarr.player'] = 'old queue';
  const { leave } = await visit();
  const queue = 'q'.repeat(100_000);
  localStorage.setItem('rn-huntarr.player', queue);
  localStorage.setItem('rn-huntarr.a', 'x');
  leave();
  await wait(0);
  expect(server['rn-huntarr.a']).toBe('x');
  expect(server['rn-huntarr.player']).toBe('old queue');
  await visit();
  expect(localStorage.getItem('rn-huntarr.player')).toBe(queue);
  expect(server['rn-huntarr.player']).toBe(queue);
});

test('a saved value gives way to a newer one from another browser', async () => {
  const { leave } = await visit();
  localStorage.setItem('rn-huntarr.a', 'here');
  leave();
  await wait(0);
  server['rn-huntarr.a'] = 'elsewhere';
  await visit();
  expect(localStorage.getItem('rn-huntarr.a')).toBe('elsewhere');
});

test('a value the server refuses does not hold up the others, and stays in this browser', async () => {
  limit = 10;
  await visit();
  localStorage.setItem('rn-huntarr.big', 'b'.repeat(11));
  localStorage.setItem('rn-huntarr.a', 'x');
  await wait(16);
  expect(server).toEqual({ 'rn-huntarr.known': '1', 'rn-huntarr.a': 'x' });
  await visit();
  expect(localStorage.getItem('rn-huntarr.big')).toBe('b'.repeat(11));
});

test('a failed save is tried again', async () => {
  await visit();
  down = true;
  localStorage.setItem('rn-huntarr.a', 'x');
  await wait(16);
  down = false;
  await wait(61);
  expect(server['rn-huntarr.a']).toBe('x');
});

test("another account in another tab: this page's changes don't reach it, and the browser forgets this account's but not the device's", async () => {
  await visit();
  setItem.call(localStorage, 'rn-huntarr.prowlarr.results', 'mine');
  setItem.call(localStorage, 'rn-huntarr.volume', '0.5');
  const old = window.localStorage; // the page still open, with its timer running
  old.setItem('rn-huntarr.a', 'mine');
  [user, server] = [2, { 'rn-huntarr.theirs': '1' }];
  setItem.call(localStorage, 'rn-huntarr.prefs-user', '2'); // the other tab signed in
  old.setItem('rn-huntarr.b', 'mine');
  await wait(16);
  expect(server).toEqual({ 'rn-huntarr.theirs': '1' });
  setItem.call(localStorage, 'rn-huntarr.prefs-user', '1');
  await visit();
  expect(['prowlarr.results', 'a', 'volume'].map((k) => localStorage.getItem(`rn-huntarr.${k}`))).toEqual([null, null, '0.5']);
});

test("one user's unsaved changes never reach another's", async () => {
  const { forgetPrefs, pullPrefs } = await visit();
  localStorage.setItem('rn-huntarr.a', 'mine');
  forgetPrefs(); // signed out
  await wait(16);
  expect(server['rn-huntarr.a']).toBeUndefined();
  [user, server] = [2, { 'rn-huntarr.theirs': '1' }];
  await pullPrefs();
  await wait(120);
  expect(server).toEqual({ 'rn-huntarr.theirs': '1' });
  expect(localStorage.getItem('rn-huntarr.a')).toBeNull();
});
