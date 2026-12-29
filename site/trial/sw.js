// Keeps a copy of the test page on the device, so it opens with no internet. Raise the number when a file changes.
const copy = 'loom-trial-1';
const files = ['./', 'trial.css', 'trial.js', 'jsqr.js', 'qrcode.js', 'handout.locked', 'manifest.webmanifest', 'icon-192.png', 'icon-512.png'];
self.addEventListener('install', e => e.waitUntil(caches.open(copy)
  .then(c => c.addAll(files.map(f => new Request(f, { cache: 'reload' })))).then(() => self.skipWaiting())));
self.addEventListener('activate', e => e.waitUntil(caches.keys()
  .then(all => Promise.all(all.filter(k => k.startsWith('loom-trial-') && k !== copy).map(k => caches.delete(k)))).then(() => self.clients.claim())));
self.addEventListener('fetch', e => {
  const url = new URL(e.request.url);
  // The page asks for this one to find out whether there is internet, so it always goes out.
  if (e.request.method !== 'GET' || url.origin !== location.origin || url.searchParams.has('online')) return;
  e.respondWith(caches.open(copy).then(c => c.match(e.request, { ignoreSearch: true })).then(kept => kept || fetch(e.request)));
});
