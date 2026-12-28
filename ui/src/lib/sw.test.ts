import { expect, test } from 'vitest';
import script from '../../public/sw.js?raw';

// REQ-15: runs the service worker's script with stand-ins for what the browser gives it.
async function tap(...answers: boolean[]) {
  const did: string[] = [];
  const on: Record<string, (e: unknown) => void> = {};
  const tabs = answers.map((yes, i) => ({
    focus: async () => void did.push(`focus ${i}`),
    postMessage: (m: { free?: boolean; open?: string }, ports?: MessagePort[]) => { if (m.open) did.push(`open ${m.open} in ${i}`); else if (yes) ports![0].postMessage(true); },
  }));
  const clients = { matchAll: async () => tabs, openWindow: async (url: string) => void did.push(`new ${url}`) };
  new Function('addEventListener', 'clients', script)((name: string, run: (e: unknown) => void) => (on[name] = run), clients);
  let done: Promise<unknown> | undefined;
  on.notificationclick({ notification: { close() {}, data: '/media/problems' }, waitUntil: (p: Promise<unknown>) => (done = p) });
  await done;
  return did;
}

test('a tapped message opens in a free window, else in a new one (REQ-15)', async () => {
  expect(await tap(false, true)).toEqual(['focus 1', 'open /media/problems in 1']);
  expect(await tap(false)).toEqual(['new /media/problems']);
  expect(await tap()).toEqual(['new /media/problems']);
});

// PLAY-42: what the page gets for one request, with these saved files and a network that may be gone.
async function ask(path: string, { range = '', mode = 'cors', online = true }: { range?: string; mode?: string; online?: boolean } = {}) {
  const on: Record<string, (e: unknown) => void> = {};
  const files: Record<string, Record<string, string>> = { 'rnh-songs': { '/api/song': '0123456789' }, 'rnh-videos': { '/api/v/info': '{"size":10,"part":4}', '/api/v/part/0': '0123', '/api/v/part/1': '4567', '/api/v/part/2': '89', '/api/v/subtitles/0': 'WEBVTT',
    '/api/lost/info': '{"size":10,"part":4}' }, 'rnh-shell': { '/': 'the page', '/assets/a.js': 'a script' } };
  const caches = { open: async (name: string) => ({ match: async (at: string) => (files[name][at] === undefined ? undefined : new Response(files[name][at], { headers: { 'Content-Type': 'audio/flac' } })) }) };
  const network = async () => { if (!online) throw new TypeError('Failed to fetch'); return new Response('from the server'); };
  new Function('addEventListener', 'caches', 'fetch', 'location', script)((name: string, run: (e: unknown) => void) => (on[name] = run), caches, network, { origin: 'https://rnh' });
  let answer: Promise<Response> | undefined;
  on.fetch({ request: { method: 'GET', url: `https://rnh${path}`, mode, headers: new Headers(range ? { Range: range } : {}) }, respondWith: (r: Promise<Response>) => (answer = r) });
  if (!answer) return 'left alone';
  const res = await answer.catch(() => null);
  return res ? `${res.status} ${await res.text()}${res.headers.get('Content-Range') ? ` ${res.headers.get('Content-Range')}` : ''}` : 'no answer';
}
test('a saved song comes from the device, also in parts (PLAY-42)', async () => {
  expect(await ask('/api/song?saved')).toBe('200 0123456789');
  expect(await ask('/api/song?saved', { range: 'bytes=0-' })).toBe('206 0123456789 bytes 0-9/10');
  expect(await ask('/api/song?saved', { range: 'bytes=4-6', online: false })).toBe('206 456 bytes 4-6/10');
  expect(await ask('/api/song?saved', { range: 'bytes=10-' })).toBe('416  bytes */10');
  expect(await ask('/api/other?saved')).toBe('200 from the server');
  expect(await ask('/api/song')).toBe('left alone');
});
test('a saved video comes from its parts, one for each answer (MEDIA-75)', async () => {
  expect(await ask('/api/v?saved', { range: 'bytes=0-', online: false })).toBe('206 0123 bytes 0-3/10');
  expect(await ask('/api/v?saved', { range: 'bytes=5-9' })).toBe('206 567 bytes 5-7/10');
  expect(await ask('/api/v?saved', { range: 'bytes=8-' })).toBe('206 89 bytes 8-9/10');
  expect(await ask('/api/v?saved', { range: 'bytes=0-1' })).toBe('206 01 bytes 0-1/10');
  expect(await ask('/api/v?saved', { range: 'bytes=10-' })).toBe('416  bytes */10');
  expect(await ask('/api/v?saved')).toBe('200 0123456789');
  expect(await ask('/api/v/subtitles/0?saved', { online: false })).toBe('200 WEBVTT');
  expect(await ask('/api/lost?saved', { range: 'bytes=0-' })).toBe('404 '); // the browser threw it away
});
test('the app opens without the server, and only then from the device', async () => {
  expect(await ask('/media/music', { mode: 'navigate' })).toBe('200 from the server');
  expect(await ask('/media/music', { mode: 'navigate', online: false })).toBe('200 the page');
  expect(await ask('/assets/a.js', { online: false })).toBe('200 a script');
  expect(await ask('/assets/gone.js', { online: false })).toBe('no answer');
  expect(await ask('/api/media/home', { online: false })).toBe('left alone');
});

test('a message puts the number of unread ones on the icon, where there is one (NOTIFY-24)', async () => {
  const run = async (navigator: object, unread?: number) => {
    const did: string[] = [];
    const on: Record<string, (e: unknown) => void> = {};
    const all: Promise<unknown>[] = [];
    new Function('addEventListener', 'registration', 'navigator', script)((name: string, r: (e: unknown) => void) => (on[name] = r), { showNotification: async (t: string) => void did.push(t) }, navigator);
    on.push({ data: { json: () => ({ title: 'Heat', body: '', url: '/media', unread }) }, waitUntil: (p: Promise<unknown>) => all.push(p) });
    await Promise.all(all);
    return did;
  };
  const badges: number[] = [];
  const phone = { setAppBadge: async (n: number) => void badges.push(n) };
  expect(await run(phone, 3)).toEqual(['Heat']);
  expect(await run(phone, 0)).toEqual(['Heat']);
  expect(await run(phone)).toEqual(['Heat']); // from an older server
  expect(badges).toEqual([3, 0]);
  expect(await run({}, 3)).toEqual(['Heat']);
  expect(await run({ setAppBadge: async () => { throw new Error('not allowed'); } }, 3)).toEqual(['Heat']);
});

test('an admin answers a request from the message, and the page opens when that fails (REQ-27)', async () => {
  const run = async (status: number, action: string, about: object = { url: '/media/requests', request: 7 }) => {
    const did: string[] = [];
    const on: Record<string, (e: unknown) => void> = {};
    const registration = { showNotification: async (title: string, o: { body: string; actions?: { action: string }[] }) => void did.push(`${title}: ${o.body}${o.actions ? ` [${o.actions.map((a) => a.action)}]` : ''}`) };
    const clients = { matchAll: async () => [], openWindow: async (url: string) => void did.push(`new ${url}`) };
    const fetched = async (url: string, o: { headers: Record<string, string>; body: string }) => { did.push(`${url} ${o.headers['X-CSRF-Token']}${o.body === '{}' ? '' : ` ${o.body}`}`); return new Response(null, { status }); };
    new Function('addEventListener', 'clients', 'registration', 'fetch', 'cookieStore', script)((name: string, r: (e: unknown) => void) => (on[name] = r), clients, registration, fetched, { get: async () => ({ value: 'a%2Bb' }) });
    let done: Promise<unknown> | undefined;
    const waitUntil = (p: Promise<unknown>) => (done = p);
    on.push({ data: { json: () => ({ title: 'anna asks for Heat', body: '', ...about }) }, waitUntil });
    await done;
    on.notificationclick({ action, notification: { close() {}, title: 'anna asks for Heat', data: about }, waitUntil });
    await done;
    return did;
  };
  const asked = 'anna asks for Heat:  [approve,decline]';
  expect(await run(204, 'approve')).toEqual([asked, '/api/media/requests/7/approve?usual=true a+b', 'Approved: anna asks for Heat']);
  expect(await run(204, 'decline')).toEqual([asked, '/api/media/requests/7/decline a+b', 'Declined: anna asks for Heat']);
  expect(await run(400, 'approve')).toEqual([asked, '/api/media/requests/7/approve?usual=true a+b', 'new /media/requests']);
  expect(await run(204, '')).toEqual([asked, 'new /media/requests']);
  // USERS-41: screen time, the same way
  const [time, gave] = [{ url: '/users', time: 3 }, '/api/users/3/screen-time/more a+b {"minutes":15,"asked":true}'];
  expect(await run(204, '15', time)).toEqual(['anna asks for Heat:  [15,30]', gave, 'Gave 15 minutes: anna asks for Heat']);
  expect(await run(409, '15', time)).toEqual(['anna asks for Heat:  [15,30]', gave, 'new /users']);
});
