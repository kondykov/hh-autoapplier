importScripts("/push-events.js");

const offlinePage = "__PWA_OFFLINE_PAGE__";

// Ответы приложения идут из сети. Для экрана без связи достаточно HTML внутри скрипта.
self.addEventListener("install", (event) => event.waitUntil(self.skipWaiting()));
self.addEventListener("activate", (event) => event.waitUntil(self.clients.claim()));
function offlineResponse() {
  return new Response(offlinePage, {
    status: 503,
    headers: { "Content-Type": "text/html; charset=utf-8", "Cache-Control": "no-store" },
  });
}

self.addEventListener("fetch", (event) => {
  const { request } = event;
  if (request.mode !== "navigate" || request.method !== "GET") return;
  const url = new URL(request.url);
  if (url.origin !== self.location.origin || /^\/(?:api|health|openapi|scalar)(?:\/|$)/i.test(url.pathname)) return;

  event.respondWith(fetch(request)
    .then((response) => [502, 503, 504].includes(response.status) ? offlineResponse() : response)
    .catch(offlineResponse));
});
