// BillBox service worker: shows reminders and routes notification taps to the scanner.
self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', e => e.waitUntil(self.clients.claim()));

self.addEventListener('notificationclick', e => {
  const n = e.notification, d = n.data || {};
  n.close();
  if (e.action === 'snooze' && d.paymentId) {
    // Snooze needs the sign-in token, which the service worker doesn't hold: open the app instead.
    e.waitUntil(self.clients.openWindow(new URL('./#scan/' + encodeURIComponent(d.paymentId), self.registration.scope).href));
    return;
  }
  const target = new URL('./#scan/' + encodeURIComponent(d.paymentId || ''), self.registration.scope).href;
  e.waitUntil((async () => {
    const wins = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
    for (const c of wins) {
      if (new URL(c.url).origin === self.location.origin) {
        await c.focus();
        c.postMessage({ type: 'open', hash: '#scan/' + (d.paymentId || '') });
        return;
      }
    }
    await self.clients.openWindow(target);
  })());
});
