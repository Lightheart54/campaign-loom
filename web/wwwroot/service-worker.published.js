// Keeps the app on the device, so it opens without internet. The build writes the list of its files, with a version that changes when any of them does.
importScripts("service-worker-assets.js", "pictures.js");
const cacheName = `loom-app-${self.assetsManifest.version}`, base = new URL("./", self.location);
const kept = self.assetsManifest.assets.filter(a => !/^service-worker(\.published)?\.js$|\.(gz|br|map|pdb)$/.test(a.url));
const known = new Set(kept.map(a => new URL(a.url, base).href));

self.addEventListener("install", e => e.waitUntil((async () => {
    // Each file has to be exactly the one this version was built with, or none of it is used.
    await (await caches.open(cacheName)).addAll(kept.map(a => new Request(a.url, { integrity: a.hash, cache: "no-cache" })));
})()));
self.addEventListener("message", e => { if (e.data === "start") self.skipWaiting(); });
self.addEventListener("activate", e => e.waitUntil((async () => {
    for (const key of await caches.keys()) if (key.startsWith("loom-app-") && key !== cacheName) await caches.delete(key);
    await clients.claim();
})()));
self.addEventListener("fetch", e => {
    if (e.request.method !== "GET") return;
    const shown = picture(e.request);
    if (shown) { e.respondWith(shown); return; }
    // Every address inside the app is the same page. The app looks at the address itself.
    const url = new URL(e.request.url); url.hash = "";
    const page = e.request.mode === "navigate" && !known.has(url.href);
    if (!page && !known.has(url.href)) return;
    e.respondWith((async () => await (await caches.open(cacheName)).match(page ? "index.html" : e.request) ?? fetch(e.request))());
});
