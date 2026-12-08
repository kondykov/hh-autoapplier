// Подключается из общего service worker. Push открывает только известные разделы приложения.
const pushPaths = new Set(["/review", "/dialogs", "/dialogs?tab=external", "/vacancies?status=Queued"]);

self.addEventListener("push", event => {
  let payload;
  try { payload = event.data?.json(); } catch { return; }
  if (!pushPaths.has(payload?.path) || typeof payload.title !== "string" || typeof payload.body !== "string")
    return;
  // Значок приложения и монохромный badge (#159): без них Android и Windows показывают значок браузера
  event.waitUntil(self.registration.showNotification(payload.title, {
    body: payload.body, tag: payload.tag, data: { path: payload.path },
    icon: "/pwa/app-192.png", badge: "/pwa/badge-96.png", lang: "ru", timestamp: Date.now(),
  }));
});

self.addEventListener("notificationclick", event => {
  event.notification.close();
  const path = event.notification.data?.path;
  if (!pushPaths.has(path))
    return;
  const target = new URL(path, self.location.origin).href;
  event.waitUntil((async () => {
    for (const client of await self.clients.matchAll({ type: "window", includeUncontrolled: true })) {
      if (client.url === target) {
        await client.focus();
        return;
      }
    }
    await self.clients.openWindow(target);
  })());
});
