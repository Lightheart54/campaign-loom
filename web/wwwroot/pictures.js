// Shows the pictures of a campaign, which are in the browser's database: see device.js. Both service workers use this.
const types = { png: "image/png", jpg: "image/jpeg", gif: "image/gif", webp: "image/webp" };
function picture(request) {
    const url = new URL(request.url), base = new URL("image/", self.registration.scope);
    if (url.origin !== base.origin || !url.pathname.startsWith(base.pathname)) return null;
    const [slug, name] = url.pathname.slice(base.pathname.length).split("/").map(decodeURIComponent);
    const type = types[name?.split(".").pop().toLowerCase()];
    return (async () => {
        const db = await new Promise((done, failed) => { const r = indexedDB.open("campaign-loom", 1); r.onsuccess = () => done(r.result); r.onerror = () => failed(r.error); r.onupgradeneeded = () => r.transaction.abort(); });
        try {
            const bytes = await new Promise((done, failed) => { const r = db.transaction("files").objectStore("files").get([slug, `images/${name}`]); r.onsuccess = () => done(r.result); r.onerror = () => failed(r.error); });
            return bytes && type ? new Response(bytes, { headers: { "Content-Type": type, "X-Content-Type-Options": "nosniff" } }) : new Response(null, { status: 404 });
        } finally { db.close(); }
    })().catch(() => new Response(null, { status: 404 }));
}
