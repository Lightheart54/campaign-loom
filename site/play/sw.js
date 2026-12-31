// Keeps this page on the phone, so it opens without internet. Publishing puts a
// number made from all files here in place of VERSION, so a phone gets the page again when any of them changed: see site.yml.
const name = "loom-play-VERSION";
const files = ["./", "play.css", "play.js", "codes.js", "jsqr.js", "manifest.webmanifest", "icon-192.png", "icon-512.png"];
self.addEventListener("install", e => e.waitUntil(caches.open(name).then(c => c.addAll(files.map(f => new Request(f, { cache: "reload" })))).then(() => self.skipWaiting())));
self.addEventListener("activate", e => e.waitUntil((async () => {
    for (const key of await caches.keys()) if (key.startsWith("loom-play-") && key !== name) await caches.delete(key);
    await clients.claim();
})()));
self.addEventListener("fetch", e => {
    if (e.request.method === "GET" && new URL(e.request.url).origin === location.origin)
        e.respondWith((async () => await (await caches.open(name)).match(e.request, { ignoreSearch: true }) ?? fetch(e.request))());
});
