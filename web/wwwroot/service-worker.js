// While developing, nothing is kept, so a change is seen at once. The real one is service-worker.published.js.
self.addEventListener("install", () => self.skipWaiting());
self.addEventListener("activate", e => e.waitUntil(clients.claim()));
importScripts("pictures.js");
self.addEventListener("fetch", e => { const p = picture(e.request); if (p) e.respondWith(p); });
