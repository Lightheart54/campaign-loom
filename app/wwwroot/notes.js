// The notes box belongs to the browser while the GM writes, so typing never waits for the server.
// Text goes to the file through .NET. Until that works it is also kept in this browser.
(() => {
    const open = new WeakMap();
    const store = key => `gm-studio:notes:${key}`;
    const read = key => { try { return JSON.parse(localStorage.getItem(store(key))); } catch { return null; } };
    const keep = s => { try { localStorage.setItem(store(s.key), JSON.stringify({ text: s.box.value, basis: s.saved })); } catch { } };
    const forget = key => { try { localStorage.removeItem(store(key)); } catch { } };

    function save(s) {
        clearTimeout(s.timer);
        // A journal entry is saved by its own button. Until then its text is only kept here.
        if (!s.net) return;
        // One at a time, so an older text can't land after a newer one.
        s.saving = (s.saving ?? Promise.resolve()).then(async () => {
            const text = s.box.value;
            if (text === s.saved) { forget(s.key); return; }
            try {
                if (!await s.net.invokeMethodAsync("Save", text)) return;
                s.saved = text;
                if (s.box.value === text) forget(s.key); else keep(s);
            } catch { /* The connection is gone. The kept text comes back when the page is next opened. */ }
        });
        return s.saving;
    }

    // Where the caret is on screen, measured with a hidden copy of the text before it.
    function caret(box, at) {
        const copy = document.createElement("div"), style = getComputedStyle(box);
        for (const p of ["font", "lineHeight", "letterSpacing", "padding", "border", "boxSizing", "tabSize"]) copy.style[p] = style[p];
        Object.assign(copy.style, { position: "absolute", visibility: "hidden", whiteSpace: "pre-wrap", overflowWrap: "break-word", width: `${box.offsetWidth}px`, top: 0 });
        copy.textContent = box.value.slice(0, at);
        const mark = copy.appendChild(document.createElement("span"));
        mark.textContent = "\u200b";
        box.parentNode.appendChild(copy);
        const spot = { left: mark.offsetLeft, top: mark.offsetTop + mark.offsetHeight - box.scrollTop };
        copy.remove();
        return spot;
    }

    function hide(s) {
        s.list?.remove();
        s.list = null;
        s.box.removeAttribute("aria-activedescendant");
    }

    function suggest(s) {
        const { box } = s, at = box.selectionStart;
        const typed = at === box.selectionEnd && box.value.slice(0, at).match(/\[\[([^\[\]|\n]*)$/);
        if (!typed) return hide(s);
        const q = typed[1].trim().toLowerCase();
        const rank = n => n === q ? 0 : n.startsWith(q) ? 1 : 2;
        s.found = s.names.filter(n => n.name.toLowerCase().includes(q))
            .sort((a, b) => rank(a.name.toLowerCase()) - rank(b.name.toLowerCase()) || a.name.localeCompare(b.name)).slice(0, 8);
        if (q && !s.names.some(n => n.name.toLowerCase() === q)) s.found.push({ name: typed[1].trim(), kind: "New page", link: `[[${typed[1].trim()}]]` });
        if (!s.found.length) return hide(s);
        s.from = at - typed[0].length;
        s.active = 0;
        if (!s.list) {
            s.list = document.createElement("ul");
            s.list.className = "suggest";
            s.list.id = "suggest";
            s.list.setAttribute("role", "listbox");
            s.list.setAttribute("aria-label", "Pages to link to");
            box.parentNode.appendChild(s.list);
        }
        s.list.replaceChildren(...s.found.map((n, i) => {
            const li = document.createElement("li"), kind = document.createElement("span");
            li.id = `suggest-${i}`;
            li.setAttribute("role", "option");
            li.textContent = n.name;
            kind.textContent = n.kind;
            li.append(kind);
            li.onmousedown = e => { e.preventDefault(); pick(s, i); };
            return li;
        }));
        const spot = caret(box, s.from);
        s.list.style.top = `${spot.top + 4}px`;
        s.list.style.left = `${Math.max(0, Math.min(spot.left, box.offsetWidth - s.list.offsetWidth))}px`;
        mark(s);
    }

    function mark(s) {
        [...s.list.children].forEach((li, i) => li.setAttribute("aria-selected", i === s.active));
        s.list.children[s.active].scrollIntoView({ block: "nearest" });
        s.box.setAttribute("aria-activedescendant", `suggest-${s.active}`);
    }

    function pick(s, i) {
        const { box } = s, link = s.found[i].link;
        let end = box.selectionStart;
        if (box.value.startsWith("]]", end)) end += 2;
        box.setSelectionRange(s.from, end);
        // insertText keeps undo working.
        if (!document.execCommand("insertText", false, link)) {
            box.setRangeText(link, s.from, end, "end");
            box.dispatchEvent(new Event("input"));
        }
        hide(s);
    }

    window.notes = {
        hasDraft: key => !!read(key),
        open(box, net, key, text, names, quiet) {
            const draft = read(key);
            const s = { box, net, key, names, saved: draft?.basis ?? text };
            open.set(box, s);
            box.value = draft?.text ?? text;
            box.setAttribute("aria-autocomplete", "list");
            box.addEventListener("input", () => {
                keep(s);
                suggest(s);
                clearTimeout(s.timer);
                s.timer = setTimeout(() => save(s), 600);
            });
            box.addEventListener("click", () => suggest(s));
            box.addEventListener("blur", () => { hide(s); save(s); });
            box.addEventListener("keydown", e => {
                if (!s.list) {
                    if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) box.form?.requestSubmit();
                    return;
                }
                const step = { ArrowDown: 1, ArrowUp: -1 }[e.key];
                if (step) { s.active = (s.active + step + s.found.length) % s.found.length; mark(s); }
                else if (e.key === "Enter" || e.key === "Tab") pick(s, s.active);
                else if (e.key === "Escape") hide(s);
                else return;
                e.preventDefault();
            });
            if (!quiet) box.focus();
            return draft;
        },
        flush(box, always) {
            const s = open.get(box);
            if (!s) return;
            if (always) s.saved = null;
            return save(s);
        },
        names: (box, names) => { if (open.has(box)) open.get(box).names = names; },
        follow(box, text) {
            const s = open.get(box);
            if (!s || box.value !== s.saved) return false;
            const at = box.selectionStart;
            box.value = s.saved = text;
            box.setSelectionRange(at, at);
            return true;
        },
        replace(box, text) {
            const s = open.get(box);
            if (!s) return;
            clearTimeout(s.timer);
            box.value = s.saved = text;
            forget(s.key);
        },
        text: box => box.value,
    };

    // Turns a selection on the page into its place in the entry's file. The server marks each piece of text with where it starts.
    const watched = new WeakMap();
    function selected() {
        const sel = getSelection();
        if (!sel.rangeCount || sel.isCollapsed) return null;
        const range = sel.getRangeAt(0);
        const entry = n => (n.nodeType === 1 ? n : n.parentElement)?.closest("[data-entry]");
        const home = entry(range.startContainer) ?? entry(range.endContainer);
        if (!home) return null;
        let start = -1, end = -1;
        for (const piece of home.querySelectorAll("[data-at]")) {
            if (!range.intersectsNode(piece)) continue;
            const at = +piece.dataset.at, len = +(piece.dataset.len ?? piece.textContent.length), text = piece.firstChild;
            // A link is taken whole.
            const whole = piece.dataset.len !== undefined;
            const from = !whole && range.startContainer === text ? range.startOffset : 0;
            const to = !whole && range.endContainer === text ? range.endOffset : len;
            if (to <= from) continue;
            if (start < 0) start = at + from;
            end = at + to;
        }
        return start < 0 ? null : { id: home.dataset.entry, start, end };
    }
    window.journal = {
        watch(root, net) {
            let timer, last = "";
            const changed = () => {
                clearTimeout(timer);
                timer = setTimeout(() => {
                    const s = selected();
                    if (s && !root.contains(document.querySelector(`[data-entry="${CSS.escape(s.id)}"]`))) return;
                    const now = JSON.stringify(s);
                    if (now === last) return;
                    last = now;
                    net.invokeMethodAsync("Selected", s?.id ?? null, s?.start ?? 0, s?.end ?? 0).catch(() => { });
                }, 200);
            };
            // Pressing a button must not lose the selection it is about.
            const hold = e => { if (e.target.closest("[data-promote]")) e.preventDefault(); };
            document.addEventListener("selectionchange", changed);
            root.addEventListener("mousedown", hold);
            watched.set(root, () => { clearTimeout(timer); document.removeEventListener("selectionchange", changed); });
        },
        stop(root) { watched.get(root)?.(); },
    };

    Object.assign(window.studio, {
        finder(net) { this.net = net; },
        find() { studio.net?.invokeMethodAsync("Open").catch(() => { }); },
        keepCaret(e) { if (["ArrowUp", "ArrowDown", "Enter"].includes(e.key)) e.preventDefault(); },
    });
    addEventListener("keydown", e => {
        if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") { e.preventDefault(); studio.find(); }
    });
    addEventListener("click", e => { if (e.target.closest?.("[data-find]")) studio.find(); });
})();
