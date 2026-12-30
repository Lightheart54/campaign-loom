// What the app needs from the browser: its database, which keeps the campaigns on this device. service-worker.published.js reads pictures from it too.
"use strict";
window.device = (() => {
    const db = new Promise((done, failed) => {
        const r = indexedDB.open("campaign-loom", 1);
        r.onupgradeneeded = () => { r.result.createObjectStore("campaigns", { keyPath: "slug" }); r.result.createObjectStore("files"); };
        r.onsuccess = () => done(r.result);
        r.onerror = () => failed(r.error);
    });
    const ask = r => new Promise((done, failed) => { r.onsuccess = () => done(r.result); r.onerror = () => failed(r.error); });
    const all = slug => IDBKeyRange.bound([slug], [slug, []]);
    const change = async work => {
        const t = (await db).transaction(["campaigns", "files"], "readwrite");
        work(t.objectStore("campaigns"), t.objectStore("files"));
        await new Promise((done, failed) => { t.oncomplete = done; t.onerror = t.onabort = () => failed(t.error); });
    };
    let coming = new Map();
    return {
        list: async () => JSON.stringify(await ask((await db).transaction("campaigns").objectStore("campaigns").getAll())),
        async texts(slug) {
            const files = (await db).transaction("files").objectStore("files");
            const [keys, bytes] = await Promise.all([ask(files.getAllKeys(all(slug))), ask(files.getAll(all(slug)))]);
            const read = new TextDecoder();
            return JSON.stringify(Object.fromEntries(keys.map((k, n) => [k[1], bytes[n]]).filter(([path]) => path.endsWith(".md")).map(([path, b]) => [path, read.decode(b)])));
        },
        begin: () => { coming = new Map(); },
        add: (path, bytes) => { coming.set(path, bytes); },
        // All of it or nothing, so a phone that is switched off halfway still has the campaign as it was.
        async keep(json) {
            const kept = JSON.parse(json), wanted = new Set(kept.files.map(f => f.path));
            const old = await ask((await db).transaction("files").objectStore("files").getAllKeys(all(kept.slug)));
            await change((campaigns, files) => {
                for (const key of old) if (!wanted.has(key[1])) files.delete(key);
                for (const [path, bytes] of coming) files.put(bytes, [kept.slug, path]);
                campaigns.put(kept);
            });
            coming = new Map();
            // Asks the browser not to clear it when space runs low. It decides that itself, mostly without asking anyone.
            try { await navigator.storage?.persist?.(); } catch { }
        },
        remove: slug => change((campaigns, files) => { campaigns.delete(slug); files.delete(all(slug)); }),
        // Whether the app itself is on the device and opens without a connection.
        async ready() {
            if (!("serviceWorker" in navigator)) return false;
            return Boolean((await navigator.serviceWorker.getRegistration())?.active);
        },
        show: id => { const e = document.getElementById(id); if (e) { e.scrollIntoView({ block: "center" }); } },
        top: () => scrollTo(0, 0),
    };
})();

// A new version downloads by itself, and starts when the GM says so or the app is opened the next time.
if ("serviceWorker" in navigator) (async () => {
    const r = await navigator.serviceWorker.register("service-worker.js", { updateViaCache: "none" });
    const offer = () => { if (r.waiting && navigator.serviceWorker.controller) document.getElementById("newer").hidden = false; };
    offer();
    r.addEventListener("updatefound", () => r.installing?.addEventListener("statechange", offer));
    document.getElementById("newer").querySelector("button").addEventListener("click", () => {
        navigator.serviceWorker.addEventListener("controllerchange", () => location.reload(), { once: true });
        r.waiting?.postMessage("start");
    });
})().catch(e => console.warn("This browser can't keep the app for use without internet.", e));
