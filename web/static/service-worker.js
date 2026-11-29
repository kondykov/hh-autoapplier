importScripts("/push-events.js");

const offlinePage = `<!doctype html>
<html lang="ru">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <meta name="color-scheme" content="light dark">
  <title>Нет связи · hh-autoapplier</title>
</head>
<body>
  <main>
    <h1>Нет связи</h1>
    <p>Проверьте подключение к сети и попробуйте снова.</p>
    <button type="button" onclick="location.reload()">Повторить</button>
  </main>
</body>
</html>`;

// Ответы приложения идут из сети. Для экрана без связи достаточно HTML внутри скрипта.
self.addEventListener("install", (event) => event.waitUntil(self.skipWaiting()));
self.addEventListener("activate", (event) => event.waitUntil(self.clients.claim()));
self.addEventListener("fetch", (event) => {
  const { request } = event;
  if (request.mode !== "navigate" || request.method !== "GET") return;
  const url = new URL(request.url);
  if (url.origin !== self.location.origin || /^\/(?:api|health|openapi|scalar)(?:\/|$)/i.test(url.pathname)) return;

  event.respondWith(fetch(request).catch(() => new Response(offlinePage, {
    status: 503,
    headers: { "Content-Type": "text/html; charset=utf-8", "Cache-Control": "no-store" },
  })));
});
