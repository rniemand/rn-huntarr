// REQ-11: shows RnHuntarr's messages. PLAY-42, MEDIA-75: plays the songs and videos saved on this device, and opens the app while the server is out of reach.
const SONGS = 'rnh-songs';
const VIDEOS = 'rnh-videos';
const SHELL = 'rnh-shell';
addEventListener('install', () => skipWaiting()); // else a new version waits until every tab is closed
addEventListener('activate', (e) => e.waitUntil(clients.claim()));

addEventListener('push', (e) => {
  const { title, body, url, request, time, unread } = e.data.json();
  // NOTIFY-24: the number on the installed app's icon; not every system has one
  if (unread !== undefined) e.waitUntil(Promise.resolve(navigator.setAppBadge?.(unread)).catch(() => {}));
  // REQ-27, USERS-41: an admin answers from the message; an iPhone shows no buttons, there a tap opens the page
  e.waitUntil(registration.showNotification(title, { body, icon: '/icon-192.png', data: request || time ? { url, request, time } : url,
    ...(request && { actions: [{ action: 'approve', title: 'Approve' }, { action: 'decline', title: 'Decline' }] }),
    ...(time && { actions: [{ action: '15', title: '15 minutes' }, { action: '30', title: '30 minutes' }] }) }));
});
// REQ-15: in a window that is open and says it is free (not the video player), else a new one. The browser allows this for about a second after the tap.
const free = (tab) => new Promise((done) => {
  const { port1, port2 } = new MessageChannel();
  port1.onmessage = () => done(tab);
  setTimeout(() => done(null), 500);
  tab.postMessage({ free: true }, [port2]);
});
async function show(url) {
  const tabs = await clients.matchAll({ type: 'window', includeUncontrolled: true }); // the last used first
  const tab = (await Promise.all(tabs.map(free))).find(Boolean);
  if (!tab) return clients.openWindow(url);
  await tab.focus();
  tab.postMessage({ open: url });
}
/** REQ-27: as this admin added last. The page opens when it can't be done from here: signed out, answered already, or a browser that keeps its cookies to itself. */
async function answer(action, title, { url, request, time }) {
  const [path, body, done] = time ? [`/api/users/${time}/screen-time/more`, { minutes: Number(action), asked: true }, `Gave ${action} minutes`]
    : [`/api/media/requests/${request}/${action === 'approve' ? 'approve?usual=true' : 'decline'}`, {}, action === 'approve' ? 'Approved' : 'Declined'];
  try {
    const token = await cookieStore.get('XSRF-TOKEN');
    const res = await fetch(path,
      { method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': decodeURIComponent(token.value) }, body: JSON.stringify(body) });
    if (!res.ok) throw new Error(String(res.status));
    await registration.showNotification(done, { body: title, icon: '/icon-192.png', data: url });
  } catch {
    await show(url);
  }
}
addEventListener('notificationclick', (e) => {
  const { data, title } = e.notification;
  e.notification.close();
  e.waitUntil(e.action && (data?.request || data?.time) ? answer(e.action, title, data) : show(data?.url ?? data));
});

/** PLAY-42: a saved song, or the part of it that is asked for: <audio> asks in ranges, and a cache only keeps whole files. */
async function saved(request) {
  const path = new URL(request.url).pathname;
  const range = /^bytes=(\d+)-(\d*)$/.exec(request.headers.get('Range') ?? '');
  const videos = await caches.open(VIDEOS);
  const info = await videos.match(`${path}/info`);
  if (info) return video(videos, path, await info.json(), range);
  const kept = (await (await caches.open(SONGS)).match(path)) ?? (await videos.match(path)); // or a video's subtitles
  if (!kept) return fetch(request);
  if (!range) return kept;
  const file = await kept.blob();
  const from = Number(range[1]);
  const to = Math.min(range[2] ? Number(range[2]) : Infinity, file.size - 1);
  if (from > to) return new Response(null, { status: 416, headers: { 'Content-Range': `bytes */${file.size}` } });
  return new Response(file.slice(from, to + 1), { status: 206, headers: { 'Content-Type': kept.headers.get('Content-Type') ?? '', 'Accept-Ranges': 'bytes',
    'Content-Range': `bytes ${from}-${to}/${file.size}`, 'Content-Length': String(to + 1 - from) } });
}
/** MEDIA-75: a video is kept in parts. An answer ends with its part, whatever was asked for: <video> then asks for what follows, and nothing large is ever read at once. */
async function video(cache, path, { size, part }, range) {
  const at = async (n) => { const kept = await cache.match(`${path}/part/${n}`); return kept && kept.blob(); };
  if (!range) {
    const all = await Promise.all(Array.from({ length: Math.ceil(size / part) }, (_, n) => at(n)));
    return all.every(Boolean) ? new Response(new Blob(all), { headers: { 'Content-Type': 'video/mp4', 'Accept-Ranges': 'bytes', 'Content-Length': String(size) } }) : new Response(null, { status: 404 });
  }
  const from = Number(range[1]);
  const n = Math.floor(from / part);
  const to = Math.min(range[2] ? Number(range[2]) : Infinity, size - 1, (n + 1) * part - 1);
  if (from > to) return new Response(null, { status: 416, headers: { 'Content-Range': `bytes */${size}` } });
  const file = await at(n);
  if (!file) return new Response(null, { status: 404 });
  return new Response(file.slice(from - n * part, to + 1 - n * part), { status: 206, headers: { 'Content-Type': 'video/mp4', 'Accept-Ranges': 'bytes',
    'Content-Range': `bytes ${from}-${to}/${size}`, 'Content-Length': String(to + 1 - from) } });
}
/** The app itself, as it was last read: only when nobody answers. Behind a proxy that says so with an error of its own. */
async function shell(request, path) {
  const kept = async () => (await caches.open(SHELL)).match(path);
  try {
    const res = await fetch(request);
    return [502, 503, 521, 522, 523, 530].includes(res.status) ? ((await kept()) ?? res) : res;
  } catch (e) {
    const page = await kept();
    if (page) return page;
    throw e;
  }
}
addEventListener('fetch', (e) => {
  const url = new URL(e.request.url);
  if (e.request.method !== 'GET' || url.origin !== location.origin) return;
  if (url.searchParams.has('saved')) e.respondWith(saved(e.request));
  else if (e.request.mode === 'navigate') { if (!url.pathname.startsWith('/api/')) e.respondWith(shell(e.request, '/')); }
  else if (/^\/(assets\/|theme\.js$|favicon\.svg$|icon-192\.png$)/.test(url.pathname)) e.respondWith(shell(e.request, url.pathname));
});
