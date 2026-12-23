// Подключается из общего service worker. Push открывает только известные разделы приложения.
const pushPaths = new Set(["/review", "/dialogs", "/dialogs?tab=external", "/vacancies?status=Queued",
  "/vacancies?status=Skipped", "/llm", "/system"]);

self.addEventListener("push", event => {
  let payload;
  try { payload = event.data?.json(); } catch { return; }
  if (!pushPaths.has(payload?.path) || typeof payload.title !== "string" || typeof payload.body !== "string")
    return;
  // Значок приложения и монохромный badge (#159): без них Android и Windows показывают значок браузера
  event.waitUntil(self.registration.showNotification(payload.title, {
    body: payload.body, silent: payload.silent === true, tag: payload.tag, data: { path: payload.path },
    icon: "/pwa/app-192.png", badge: "/pwa/badge-96.png", lang: "ru", timestamp: Date.now(),
  }));
});

// Просьба окну перейти в раздел; ответ — true, если перешло
function openInApp(client, path) {
  return new Promise(resolve => {
    const { port1, port2 } = new MessageChannel();
    const done = value => { clearTimeout(timer); port1.close(); resolve(value); };
    const timer = setTimeout(() => done(false), 1000);
    port1.onmessage = event => done(event.data === true);
    client.postMessage({ type: "open", path }, [port2]);
  });
}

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
    // Раздел не открыт — переход внутри уже открытого приложения, без перезагрузки. Окно с несохранённым вводом
    // отказывается (или не отвечает вовсе) — тогда новое окно, чтобы черновик не пропал
    for (const client of windows) {
      if (!await openInApp(client, path)) continue;
      await client.focus();
      return;
    }
    await self.clients.openWindow(target);
  })());
});
