// The players' page, at campaignloom.net/play and on the GM's laptop at the table. Handouts and notes stay in this browser until the player
// sends notes: through a chat, or to the laptop.
"use strict";
const $ = id => document.getElementById(id);
const problem = text => { $("problem").textContent = text ?? ""; $("problem").hidden = !text; if (text) scrollTo(0, 0); };
const standalone = matchMedia("(display-mode: standalone)").matches || navigator.standalone === true;

// ---- On the GM's laptop ----
// The address the laptop shows ends in a key. The page there isn't secure for a browser, so it has no camera and doesn't open without the laptop.
const table = (() => {
    if (location.protocol !== "http:") return null;
    const given = /#t=(\w+)/.exec(location.hash)?.[1];
    try {
        if (given) { localStorage.setItem("loom-play:table", given); history.replaceState(null, "", location.pathname); }
        return given ?? localStorage.getItem("loom-play:table");
    } catch { return given ?? null; }
})();

// ---- What is kept ----
const db = new Promise((done, failed) => {
    const r = indexedDB.open("loom-play", 1);
    r.onupgradeneeded = () => { r.result.createObjectStore("handouts", { keyPath: "id" }); r.result.createObjectStore("notes", { keyPath: "id" }); };
    r.onsuccess = () => done(r.result);
    r.onerror = () => failed(r.error);
});
const all = async where => { const r = (await db).transaction(where).objectStore(where).getAll(); return new Promise((done, failed) => { r.onsuccess = () => done(r.result); r.onerror = () => failed(r.error); }); };
const change = async (where, work) => {
    const t = (await db).transaction(where, "readwrite");
    work(t.objectStore(where));
    await new Promise((done, failed) => { t.oncomplete = done; t.onerror = t.onabort = () => failed(t.error); });
    navigator.storage?.persist?.().catch(() => { });
};
const guard = work => async (...given) => { try { return await work(...given); } catch (e) { console.error(e); problem("This browser couldn't keep that. In a private window nothing can be kept, and a full phone has no room for it."); } };
const day = at => new Date(at).toLocaleDateString("en-US", { month: "long", day: "numeric" });
const make = (tag, text, cls) => { const e = document.createElement(tag); if (text !== undefined) e.textContent = text; if (cls) e.className = cls; return e; };

// ---- Tabs ----
function tab(name) {
    for (const t of ["handouts", "notes"]) { $(t).hidden = t !== name; $(`tab-${t}`).setAttribute("aria-selected", t === name); }
    try { localStorage.setItem("loom-play:tab", name); } catch { }
}
$("tab-handouts").onclick = () => tab("handouts");
$("tab-notes").onclick = () => tab("notes");

// ---- Handouts ----
// Only plain formatting gets through, whatever the handout says. Everything is built anew, so nothing in it can run or load.
const formats = new Set("details summary small mark ins caption figure figcaption p br hr h1 h2 h3 h4 h5 h6 strong b em i u s del sub sup ul ol li blockquote table thead tbody tr th td div span pre code dl dt dd".split(" "));
const looks = new Set(["stat-block", "item-card", "read-aloud"]);
function copy(from, to, deep = 0) {
    for (const n of from.childNodes) {
        if (n.nodeType === Node.TEXT_NODE) to.append(n.data);
        else if (n.nodeType === Node.ELEMENT_NODE && !["script", "style", "template", "title"].includes(n.localName)) {
            const e = formats.has(n.localName) && deep < 60 ? make(n.localName) : null;
            const look = e && [...n.classList].filter(c => looks.has(c)).join(" ");
            if (look) e.className = look;
            if (deep < 200) copy(n, e ?? to, deep + 1);
            if (e) to.append(e);
        }
    }
}

let shown = null, addresses = [];
async function show(h) {
    shown = h;
    $("open-title").textContent = h.title;
    $("open-from").textContent = [h.campaign, day(h.got)].filter(Boolean).join(" · ");
    $("open-text").replaceChildren();
    copy(new DOMParser().parseFromString(h.html, "text/html").body, $("open-text"));
    addresses.forEach(URL.revokeObjectURL);
    addresses = h.pictures.map(p => URL.createObjectURL(new Blob([p.bytes], { type: ["image/webp", "image/jpeg", "image/png"].includes(p.type) ? p.type : "image/jpeg" })));
    $("open-pictures").replaceChildren(...addresses.map(a => { const i = make("img"); i.src = a; i.alt = `Picture of ${h.title}. Tap to make it bigger.`; i.onclick = () => i.classList.toggle("big"); return i; }));
    if (!$("open").open) $("open").showModal();
    $("open").scrollTop = 0;
    if (h.unread) { h.unread = false; await change("handouts", s => s.put(h)); await list(); }
}
$("close").onclick = () => $("open").close();
$("remove").onclick = guard(async () => {
    if ($("remove").dataset.sure !== shown.id) { $("remove").dataset.sure = shown.id; $("remove").textContent = "Tap again to remove it"; return; }
    await change("handouts", s => s.delete(shown.id));
    $("open").close();
    await list();
});
$("open").addEventListener("close", () => { delete $("remove").dataset.sure; $("remove").textContent = "Remove this handout"; });

const list = guard(async () => {
    const kept = (await all("handouts")).sort((a, b) => b.got - a.got);
    $("none").hidden = kept.length > 0;
    $("list").replaceChildren(...kept.map(h => {
        const li = make("li"), b = make("button");
        b.append(make("strong", h.title), make("span", `${h.unread ? "New · " : ""}${[h.campaign, day(h.got)].filter(Boolean).join(" · ")}`, h.unread ? "new" : "quiet"));
        b.onclick = guard(() => show(h));
        li.append(b);
        return li;
    }));
});

// Keeps a handout and opens it. One that comes again takes the place of the older one.
async function unpacked(bytes) {
    const h = await codes.unpack(bytes);
    if (typeof h.id !== "string" || !h.id || typeof h.title !== "string" || typeof h.html !== "string") throw new Error("incomplete");
    return { id: h.id.slice(0, 80), title: h.title.slice(0, 200) || "Handout", campaign: String(h.campaign ?? "").slice(0, 200), html: h.html, pictures: h.pictures.slice(0, 12), got: Date.now(), unread: true };
}
async function receive(bytes) {
    let kept;
    try { kept = await unpacked(bytes); }
    catch (e) { console.error(e); problem("That handout is damaged or from a newer version. Ask your GM to show it again."); return false; }
    problem();
    tab("handouts");
    // Shown even if it can't be kept.
    await guard(() => change("handouts", s => s.put(kept)))();
    await guard(() => show(kept))();
    await list();
    return true;
}

// What a player takes along from the GM's laptop: all handouts and notes in one link.
async function bring(text) {
    try {
        const all = await codes.unpack(codes.fromText(text));
        let at = 0;
        const handouts = all.handouts.map(h => ({ id: String(h.id), title: String(h.title), campaign: String(h.campaign), html: String(h.html), got: Number(h.got), pictures: all.pictures.slice(at, at += h.pictures) }));
        const notes = all.notes.map(n => ({ id: String(n.id), at: Number(n.at), text: String(n.text), sent: n.sent === true, ...n.photos > 0 && { photos: all.pictures.slice(at, at += n.photos).map(p => p.bytes) } }));
        await guard(async () => {
            await change("handouts", s => handouts.forEach(h => s.put(h)));
            await change("notes", s => notes.forEach(n => s.put(n)));
            if (all.name && !$("name").value) { $("name").value = String(all.name).slice(0, 60); keep("name", $("name").value); }
            say(all.left ? "Your handouts and notes are kept here now. Some pictures were too big to come along." : "Your handouts and notes are kept here now.");
        })();
        await list();
        await written();
    } catch (e) { console.error(e); problem("Those handouts and notes didn't arrive complete. Try again from the page on your GM's laptop."); }
}

const inLink = text => /#h=([\w-]+)/.exec(text)?.[1];
async function open(text) {
    const held = inLink(text);
    if (!held) return false;
    let bytes;
    try { bytes = codes.fromText(held); } catch { problem("That link isn't complete. Copy all of it."); return false; }
    return receive(bytes);
}
async function address() {
    const brought = /#k=([\w-]+)/.exec(location.hash)?.[1];
    if (brought) { history.replaceState(null, "", location.pathname); await bring(brought); return; }
    if (!inLink(location.hash)) return;
    const hash = location.hash;
    history.replaceState(null, "", location.pathname);
    await open(hash);
}
addEventListener("hashchange", address);
$("link").oninput = async () => {
    const text = $("link").value;
    if (!text.trim()) return;
    if (!inLink(text)) { problem("That isn't a link to a handout."); return; }
    if (await open(text)) $("link").value = "";
};

// ---- The camera ----
let scanning = false;
$("stop").onclick = () => { scanning = false; };
$("camera").addEventListener("cancel", () => { scanning = false; });
$("scan").onclick = async () => {
    if (scanning) return;
    problem();
    const video = $("camera").querySelector("video"), canvas = document.createElement("canvas"), draw = canvas.getContext("2d", { willReadFrequently: true });
    let stream, lock, got = null;
    scanning = true;
    try {
        stream = await navigator.mediaDevices.getUserMedia({ video: { facingMode: "environment", width: { ideal: 1280 }, height: { ideal: 720 }, frameRate: { ideal: 30 } } });
        $("aim").textContent = "Point it at the code on your GM's screen.";
        $("part").hidden = true;
        $("camera").showModal();
        video.srcObject = stream;
        await video.play();
        lock = await navigator.wakeLock?.request("screen").catch(() => null);
        const parts = codes.reader();
        let look = 0;
        while (scanning && !got) {
            const side = Math.min(video.videoWidth, video.videoHeight);
            if (side) {
                // The whole picture now and then, for a code that is near the edge. Otherwise the middle, which is quicker to go through.
                const whole = look++ % 4 === 3, w = whole ? video.videoWidth : side, h = whole ? video.videoHeight : side, size = Math.min(1, 720 / Math.max(w, h));
                [canvas.width, canvas.height] = [Math.round(w * size), Math.round(h * size)];
                draw.drawImage(video, (video.videoWidth - w) / 2, (video.videoHeight - h) / 2, w, h, 0, 0, canvas.width, canvas.height);
                const found = jsQR(draw.getImageData(0, 0, canvas.width, canvas.height).data, canvas.width, canvas.height, { inversionAttempts: "dontInvert" });
                const part = found && parts.take(found.binaryData);
                if (part) {
                    $("part").hidden = false;
                    [$("part").max, $("part").value] = [part.count, part.have];
                    $("aim").textContent = `Hold still. ${Math.floor(100 * part.have / part.count)}% is here.`;
                    got = part.bytes ?? null;
                } else if (found && inLink(found.data)) got = codes.fromText(inLink(found.data));
                else if (found?.data) $("aim").textContent = "That is a different code. Point it at the one your GM is showing.";
            }
            await new Promise(r => setTimeout(r, 15));
        }
    } catch (e) {
        problem(e.name === "NotAllowedError" ? "This page may not use the camera. Allow it in your browser's settings for this page, or ask your GM for a link." : "The camera couldn't be started. Close other apps that use it, or ask your GM for a link.");
    } finally {
        scanning = false;
        stream?.getTracks().forEach(t => t.stop());
        lock?.release();
        video.srcObject = null;
        if ($("camera").open) $("camera").close();
    }
    if (got) { navigator.vibrate?.(80); await receive(got); }
};

// ---- Notes ----
const read = key => { try { return localStorage.getItem(`loom-play:${key}`) ?? ""; } catch { return ""; } };
const keep = (key, value) => { try { localStorage.setItem(`loom-play:${key}`, value); } catch { } };
$("note").value = read("draft");
$("note").oninput = () => { keep("draft", $("note").value); changed = true; };
$("name").value = read("name");
$("name").oninput = () => { keep("name", $("name").value); changed = true; $("name").removeAttribute("aria-invalid"); };

// Small enough to send, and big enough to read handwriting on.
async function shrink(file) {
    const at = URL.createObjectURL(file), i = new Image();
    try {
        i.src = at;
        await i.decode();
        const size = Math.min(1, 1800 / Math.max(i.naturalWidth, i.naturalHeight)), canvas = document.createElement("canvas");
        [canvas.width, canvas.height] = [Math.round(i.naturalWidth * size), Math.round(i.naturalHeight * size)];
        const draw = canvas.getContext("2d");
        draw.fillStyle = "#fff";
        draw.fillRect(0, 0, canvas.width, canvas.height);
        draw.drawImage(i, 0, 0, canvas.width, canvas.height);
        const blob = await new Promise(r => canvas.toBlob(r, "image/jpeg", .8));
        return new Uint8Array(await blob.arrayBuffer());
    } finally { URL.revokeObjectURL(at); }
}
// Saved at once. A phone can close this page while its camera is open, and then only what is saved is still there.
$("photo").onchange = async () => {
    const files = [...$("photo").files];
    let photos;
    problem();
    try { photos = await Promise.all(files.slice(0, 10).map(shrink)); }
    catch (e) { console.error(e); problem("That photo couldn't be read. Try a screenshot of it."); return; }
    finally { $("photo").value = ""; }
    if (photos.length) await guard(() => save($("note").value.trim(), photos))();
};

// The laptop keeps a copy of all this, because a phone can lose it: in a private window, in the browser inside a camera app, or when the laptop gets
// another address. A phone that has nothing yet is offered what one that is gone had.
let changed = true, phone = read("phone");
if (!phone) { phone = Array.from(crypto.getRandomValues(new Uint8Array(12)), b => b.toString(16).padStart(2, "0")).join(""); keep("phone", phone); }
const post = (at, body) => fetch(at, { method: "POST", headers: { "Content-Type": "application/json", "X-Table": table }, body: JSON.stringify(body), signal: AbortSignal.timeout(60000) });
async function backUp() {
    if (!changed) return;
    changed = false;
    try {
        const notes = await all("notes"), draft = $("note").value;
        if (!notes.length && !draft.trim()) return;
        const r = await post("keep", { id: phone, name: $("name").value.trim(), draft, notes: notes.map(n => ({ id: n.id, at: n.at, text: n.text, sent: n.sent, photos: n.photos?.length ?? 0 })) });
        if (!r.ok) throw new Error("keep");
        for (const id of await r.json()) await post("keep/photos", { phone, note: id, photos: notes.find(n => n.id === id).photos.map(plain) });
    } catch (e) { console.error(e); changed = true; }
}
async function offer(kept) {
    const mine = $("name").value.trim().toLowerCase(), now = JSON.stringify((await all("notes")).length ? [] : kept.filter(k => !mine || !k.name || k.name.toLowerCase() === mine));
    if ($("lost").dataset.now === now) return;
    $("lost").dataset.now = now;
    $("lost").hidden = now === "[]";
    $("back").replaceChildren(...JSON.parse(now).map(k => {
        const b = make("button", `${k.name || "No name"}, ${k.notes === 1 ? "1 note" : `${k.notes} notes`}`);
        b.onclick = guard(async () => {
            const r = await post(`kept/${k.id}`, {});
            if (!r.ok) { problem("Those notes are on a phone that is here again."); return; }
            const back = await r.json(), bytes = t => Uint8Array.from(atob(t), c => c.charCodeAt(0));
            await change("notes", s => back.notes.forEach(n => s.put({ id: n.id, at: n.at, text: n.text, sent: n.sent, ...n.photos && { photos: n.photos.map(bytes) } })));
            phone = back.id;
            keep("phone", phone);
            $("note").value = [back.draft, $("note").value].filter(t => t.trim()).join("\n\n");
            $("name").value = back.name || $("name").value;
            keep("draft", $("note").value);
            keep("name", $("name").value);
            $("lost").hidden = true;
            tab("notes");
            await written();
        });
        return b;
    }));
}

let seenPhotos = [];
const written = guard(async () => {
    changed = true;
    const notes = (await all("notes")).sort((a, b) => b.at - a.at), fresh = notes.filter(n => !n.sent).length;
    seenPhotos.forEach(URL.revokeObjectURL);
    seenPhotos = [];
    $("written").replaceChildren(...notes.map(n => {
        const li = make("li"), text = make("div"), edit = make("button", "Edit", "link"), gone = make("button", "Delete", "link");
        if (n.text) text.append(make("p", n.text));
        for (const p of n.photos ?? []) { const i = make("img"); i.src = URL.createObjectURL(new Blob([p], { type: "image/jpeg" })); i.alt = "Your photo"; seenPhotos.push(i.src); text.append(i); }
        edit.onclick = () => {
            const box = make("textarea"), save = make("button", "Save");
            box.value = n.text; box.rows = 4; box.setAttribute("aria-label", "The note");
            save.onclick = guard(async () => { if (box.value.trim() || n.photos) await change("notes", s => s.put({ ...n, text: box.value.trim(), sent: n.sent && box.value.trim() === n.text })); await written(); });
            li.replaceChildren(box, save);
            box.focus();
        };
        gone.onclick = guard(async () => { if (gone.textContent === "Delete") { gone.textContent = "Tap again to delete"; return; } await change("notes", s => s.delete(n.id)); await written(); });
        li.append(make("span", `${day(n.at)}${n.sent ? " · Sent" : ""}`, "quiet"), text, edit, gone);
        return li;
    }));
    $("sending").hidden = notes.length === 0;
    $("send").textContent = fresh === 0 ? "All of them are sent" : fresh === 1 ? "Send 1 new note" : `Send ${fresh} new notes`;
    $("send").disabled = fresh === 0;
    $("again").hidden = notes.length === fresh;
});
$("add").onclick = guard(async () => {
    const text = $("note").value.trim();
    if (!text) { $("note").focus(); return; }
    await save(text);
});
async function save(text, photos) {
    const at = Date.now();
    await change("notes", s => s.add({ id: `${at}-${Math.random().toString(36).slice(2)}`, at, text, sent: false, ...photos && { photos } }));
    $("note").value = "";
    keep("draft", "");
    $("sent").textContent = "";
    await written();
}

const plain = bytes => codes.toText(bytes).replaceAll("-", "+").replaceAll("_", "/").replace(/^(.*)$/, t => t.padEnd(Math.ceil(t.length / 4) * 4, "="));
let waiting = false;
async function hand(name, notes) {
    waiting = true;
    try {
        const post = async some => {
            const body = JSON.stringify({ name, notes: some.map(({ id, text, photos }) => ({ id, text, photos: photos?.map(plain) })) });
            const r = await fetch("notes", { method: "POST", headers: { "Content-Type": "application/json", "X-Table": table }, body, signal: AbortSignal.timeout(60000) });
            if (!r.ok) throw new Error(await r.text());
        };
        // Those with photos are big, so each goes on its own.
        const words = notes.filter(n => !n.photos);
        if (words.length) await post(words);
        for (const n of notes.filter(n => n.photos)) await post([n]);
    } catch (e) { console.error(e); $("sent").textContent = "Your GM's laptop didn't take them yet. They are safe here, and this page keeps trying."; return false; }
    waiting = false;
    return true;
}

async function send(which) {
    const name = $("name").value.trim();
    if (!name) { $("name").setAttribute("aria-invalid", "true"); $("name").focus(); $("sent").textContent = "Write your name first, so your GM knows whose notes these are."; return; }
    const notes = (await all("notes")).filter(which).sort((a, b) => a.at - b.at);
    if (!notes.length) return;
    if (table) {
        if (!await hand(name, notes)) return;
        await change("notes", s => notes.forEach(n => s.put({ ...n, sent: true })));
        await written();
        $("sent").textContent = "Your GM has them.";
        return;
    }
    // The PC app knows the first line: see PlayerNotes.cs.
    const text = `Notes from ${name}, ${day(Date.now())}\n\n${notes.map(n => n.text).filter(Boolean).join("\n\n")}`;
    const files = notes.flatMap(n => n.photos ?? []).map((p, i) => new File([p], `notes-${i + 1}.jpg`, { type: "image/jpeg" }));
    let how = "Shared. If something went wrong, send them again.";
    try { if (!navigator.share) throw new TypeError(); await navigator.share(files.length && navigator.canShare?.({ text, files }) ? { text, files } : { text }); if (files.length) how = "Shared. Check that your photos went along, and send any that are missing from your gallery."; }
    catch (e) {
        if (e.name === "AbortError") return;
        try { await navigator.clipboard.writeText(text); how = files.length ? "The words are copied. Paste them into a message to your GM, and add the photos from your gallery." : "Copied. Paste them into a message to your GM."; }
        catch { $("sent").textContent = "They couldn't be shared or copied. Select the text of a note and copy it by hand."; return; }
    }
    await change("notes", s => notes.forEach(n => s.put({ ...n, sent: true })));
    await written();
    $("sent").textContent = how;
}
$("send").onclick = guard(() => send(n => !n.sent));
$("again").onclick = guard(() => send(() => true));

// ---- At the table ----
const say = text => { $("news").textContent = text ?? ""; $("news").hidden = !text; };
let asking = false, last = 0;
async function ask() {
    if (asking) return;
    asking = true;
    try {
        const headers = { "X-Table": table, "X-Name": encodeURIComponent(read("name")), "X-Phone": phone };
        const get = async at => { const r = await fetch(at, { headers, cache: "no-store", signal: AbortSignal.timeout(8000) }); if (!r.ok) throw Object.assign(new Error(at), { status: r.status }); return r; };
        const now = await (await get("live")).json(), seen = new Set(read("seen").split(" "));
        for (const version of now.handouts) {
            if (seen.has(version)) continue;
            const h = await unpacked(new Uint8Array(await (await get(`handouts/${version}`)).arrayBuffer()));
            await change("handouts", s => s.put(h));
            seen.add(version);
            keep("seen", [...seen].join(" "));
            await list();
            say(`New handout: ${h.title}`);
            navigator.vibrate?.(80);
        }
        last = Date.now();
        $("table").textContent = "Connected to your GM's laptop.";
        $("table").classList.remove("off");
        await offer(now.kept ?? []);
        await backUp();
        if (waiting) await guard(() => send(n => !n.sent))();
    } catch (e) {
        console.error(e);
        $("table").textContent = e.status === 403 ? "This page is from an earlier time at the table. Scan the code on your GM's laptop again." : "Your GM's laptop can't be reached. Check that you are on the same Wi-Fi or hotspot, and that no VPN is on. What you write is safe here.";
        $("table").classList.toggle("off", Date.now() - last > 6000);
    } finally { asking = false; }
}
$("news").onclick = () => { say(); tab("handouts"); scrollTo(0, 0); };
$("take").onclick = guard(async () => {
    const handouts = await all("handouts"), notes = await all("notes");
    const pack = async (pictures, photos) => codes.toText(await codes.pack({
        name: read("name"), left: !photos, notes: notes.map(n => ({ ...n, photos: photos ? n.photos?.length ?? 0 : 0 })), handouts: handouts.map(h => ({ ...h, pictures: pictures ? h.pictures.length : 0 })),
    }, [...pictures ? handouts.flatMap(h => h.pictures) : [], ...photos ? notes.flatMap(n => (n.photos ?? []).map(bytes => ({ type: "image/jpeg", bytes }))) : []]));
    // Browsers stop at 2 million characters. The words matter most, and the player's own photos are in their gallery.
    let text = await pack(true, true);
    if (text.length > 1500000) text = await pack(true, false);
    if (text.length > 1500000) text = await pack(false, false);
    location.href = `https://campaignloom.net/play/#k=${text}`;
});

// ---- Start ----
const iphone = /iPhone|iPad|iPod/.test(navigator.userAgent) || navigator.platform === "MacIntel" && navigator.maxTouchPoints > 1;
$("iphone").hidden = !iphone || standalone || !!table;
for (const id of ["scan", "elsewhere"]) $(id).hidden = !!table;
for (const id of ["table", "home", "who"]) $(id).hidden = !table;
if (table) {
    // Asked first, so the copy on the laptop has a name.
    $("who").append(document.querySelector("label[for=name]"), $("name"));
    $("private").textContent = "Your GM sees your notes once you send them. Until then, the laptop only keeps a copy, in case this phone loses them, and tells your GM how many there are.";
}
tab(read("tab") === "notes" ? "notes" : "handouts");
(async () => {
    await list();
    await written();
    await address();
    if (table) {
        $("ready").textContent = "Keep this page open while you play.";
        document.addEventListener("visibilitychange", () => { if (!document.hidden) ask(); });
        for (;;) { await ask(); await new Promise(r => setTimeout(r, 2500)); }
    }
    if (!("serviceWorker" in navigator)) { $("ready").textContent = "This browser can't open this page without internet."; return; }
    try {
        await navigator.serviceWorker.register("sw.js", { updateViaCache: "none" });
        await navigator.serviceWorker.ready;
        $("ready").textContent = "Ready. This page also opens without internet.";
    } catch { $("ready").textContent = "This page couldn't be kept for use without internet. Open it again while you are online."; }
})();
