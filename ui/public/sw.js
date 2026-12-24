// REQ-11: only shows RnHuntarr's messages. It keeps no pages: without the server there is nothing to show.
addEventListener('push', (e) => {
  const { title, body, url } = e.data.json();
  e.waitUntil(registration.showNotification(title, { body, icon: '/icon-192.png', data: url }));
});
addEventListener('notificationclick', (e) => {
  e.notification.close();
  e.waitUntil(clients.openWindow(e.notification.data));
});
