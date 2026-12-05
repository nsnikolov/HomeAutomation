// Service worker for Web Push only. It has no fetch handler, so it never intercepts page, API or Vite dev-server requests (hot reload keeps
// working). A push shows a system notification; a click focuses an open app window on the notification's page or opens one.
self.addEventListener('install', () => self.skipWaiting())
self.addEventListener('activate', event => event.waitUntil(self.clients.claim()))

self.addEventListener('push', event => {
  let data = {}
  try { data = event.data ? event.data.json() : {} } catch { data = { title: 'Home Automation', body: event.data ? event.data.text() : '' } }
  const title = data.title || 'Home Automation'
  event.waitUntil(self.registration.showNotification(title, {
    body: data.body || '', tag: data.tag || undefined, renotify: Boolean(data.tag), data: { url: data.url || '/' }, lang: 'bg',
  }))
})

self.addEventListener('notificationclick', event => {
  event.notification.close()
  const target = new URL(event.notification.data?.url || '/', self.location.origin).href
  event.waitUntil((async () => {
    const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true })
    for (const client of windows)
      if (new URL(client.url).origin === self.location.origin && 'focus' in client) {
        await client.focus()
        if ('navigate' in client) return client.navigate(target)
        return
      }
    return self.clients.openWindow(target)
  })())
})
