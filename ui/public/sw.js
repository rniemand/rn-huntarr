// REQ-11: only shows RnHuntarr's messages. It keeps no pages: without the server there is nothing to show.
addEventListener('push', (e) => {
  const { title, body, url } = e.data.json();
  e.waitUntil(registration.showNotification(title, { body, icon: '/icon-192.png', data: url }));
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
addEventListener('notificationclick', (e) => {
  e.notification.close();
  e.waitUntil(show(e.notification.data));
});
