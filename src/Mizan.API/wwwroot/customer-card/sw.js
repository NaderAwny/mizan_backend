// كارت العميل — Service Worker: إشعارات التذكير فقط
self.addEventListener('install', event => { self.skipWaiting(); });
self.addEventListener('activate', event => { event.waitUntil(self.clients.claim()); });

self.addEventListener('push', event => {
  let data = { title: 'تذكير من ميزان', body: 'عندك قسط مستحق، افتح كارتك للرد بدوسة واحدة.' };
  try { if (event.data) data = Object.assign(data, event.data.json()); } catch (e) { /* نص افتراضي */ }
  event.waitUntil(self.registration.showNotification(data.title, {
    body: data.body,
    icon: '/customer-card/icon.svg',
    badge: '/customer-card/icon.svg',
    dir: 'rtl',
    lang: 'ar',
    data: { url: data.url || '/customer-card/' }
  }));
});

self.addEventListener('notificationclick', event => {
  event.notification.close();
  const url = (event.notification.data && event.notification.data.url) || '/customer-card/';
  event.waitUntil(clients.matchAll({ type: 'window', includeUncontrolled: true }).then(list => {
    for (const client of list) {
      if ('focus' in client) return client.focus();
    }
    return clients.openWindow(url);
  }));
});
