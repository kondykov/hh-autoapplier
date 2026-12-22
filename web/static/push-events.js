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
    const windows = await self.clients.matchAll({ type: "window", includeUncontrolled: true });
    const exact = windows.find(client => client.url === target);
    if (exact) {
      await exact.focus();
      return;
    }
    // Раздел не открыт — переходим в уже открытом окне приложения, а не плодим новые.
    // navigate отказывает окну, которым этот worker не управляет, — тогда новое окно
    for (const client of windows) {
      try {
        const focused = await client.focus();
        if (await focused.navigate(target)) return;
      } catch { /* следующее окно */ }
    }
    await self.clients.openWindow(target);
  })());
});
