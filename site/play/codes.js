// How a handout gets from the GM's screen to a phone without a network. A small one fits in a link, which is also what a still code holds.
// A bigger one, with a picture, is cut into pieces, and a code that keeps moving shows them. After the first round every code holds a mix of
// pieces, so it doesn't matter which ones a phone misses: any as many as there are pieces, and one or two more, are enough.
// site/play/codes.js and app/wwwroot/codes.js are the same file. Change both: a test compares them.
"use strict";
(() => {
    const SIZE = 500, HEAD = 10, MOST = 400000, TEXT = 300000;

    const through = async (bytes, stream, most) => {
        const read = new Blob([bytes]).stream().pipeThrough(stream).getReader(), parts = [];
        let length = 0;
        for (;;) {
            const { done, value } = await read.read();
            if (done) break;
            // Something small can be made to unpack into something huge.
            if ((length += value.length) > most) { read.cancel(); throw new Error("too big"); }
            parts.push(value);
        }
        return join(parts, length);
    };
    const join = (parts, length = parts.reduce((n, p) => n + p.length, 0)) => { const all = new Uint8Array(length); let at = 0; for (const p of parts) { all.set(p, at); at += p.length; } return all; };
    const table = Uint32Array.from({ length: 256 }, (_, n) => { for (let k = 0; k < 8; k++) n = n & 1 ? 0xedb88320 ^ (n >>> 1) : n >>> 1; return n; });
    const check = bytes => { let c = -1; for (const b of bytes) c = table[(c ^ b) & 255] ^ (c >>> 8); return ~c >>> 0; };

    // The handout as bytes: a checksum, how long the words are, the words, and then the pictures.
    async function pack(handout, pictures = []) {
        const words = await through(new TextEncoder().encode(JSON.stringify({ ...handout, pictures: pictures.map(p => [p.type, p.bytes.length]) })), new CompressionStream("deflate-raw"), TEXT);
        const length = new Uint8Array(4);
        new DataView(length.buffer).setUint32(0, words.length);
        const rest = join([length, words, ...pictures.map(p => p.bytes)]), sum = new Uint8Array(4);
        new DataView(sum.buffer).setUint32(0, check(rest));
        return join([sum, rest]);
    }

    async function unpack(bytes) {
        const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
        if (view.getUint32(0) !== check(bytes.subarray(4))) throw new Error("damaged");
        let at = 8 + view.getUint32(4);
        const handout = JSON.parse(new TextDecoder().decode(await through(bytes.subarray(8, at), new DecompressionStream("deflate-raw"), TEXT)));
        handout.pictures = handout.pictures.map(([type, length]) => ({ type, bytes: bytes.slice(at, at += length) }));
        return handout;
    }

    const toText = bytes => btoa(Array.from(bytes, b => String.fromCharCode(b)).join("")).replaceAll("+", "-").replaceAll("/", "_").replace(/=+$/, "");
    const fromText = text => Uint8Array.from(atob(text.replaceAll("-", "+").replaceAll("_", "/")), c => c.charCodeAt(0));

    // Which pieces code number n holds. Both sides work it out from the number, so it doesn't have to be sent.
    function mix(n, count) {
        const which = new Uint8Array(count);
        if (n < count) { which[n] = 1; return which; }
        let s = (n * 2654435761) >>> 0;
        for (let i = 0; i < count; i++) {
            s = (s + 0x6d2b79f5) >>> 0;
            let t = Math.imul(s ^ (s >>> 15), 1 | s);
            t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
            which[i] = (t ^ (t >>> 14)) & 1;
        }
        return which;
    }
    const add = (to, from) => { for (let i = 0; i < to.length; i++) to[i] ^= from[i]; };

    const pieces = bytes => Math.ceil(bytes.length / SIZE);
    function piece(bytes, n) {
        const count = pieces(bytes), made = new Uint8Array(HEAD + SIZE), body = made.subarray(HEAD), head = new DataView(made.buffer);
        mix(n, count).forEach((yes, i) => { if (yes) add(body.subarray(0, Math.min(SIZE, bytes.length - i * SIZE)), bytes.subarray(i * SIZE, (i + 1) * SIZE)); });
        made.set([0x4c, 0x6d]);
        head.setUint16(2, new DataView(bytes.buffer, bytes.byteOffset).getUint16(0));
        head.setUint32(4, bytes.length);
        head.setUint16(8, n);
        return made;
    }

    // Collects codes until the handout is complete. A code of another handout starts over.
    function reader() {
        let id = null, length = 0, count = 0, rows = [], have = 0, seen = new Set();
        return {
            // What it has so far, or null if this isn't one of these codes. Bytes is there once it is complete.
            take(code) {
                if (code.length !== HEAD + SIZE || code[0] !== 0x4c || code[1] !== 0x6d) return null;
                const head = new DataView(Uint8Array.from(code).buffer), whose = `${head.getUint16(2)} ${head.getUint32(4)}`, n = head.getUint16(8);
                if (head.getUint32(4) < 1 || head.getUint32(4) > MOST) return null;
                if (whose !== id) { id = whose; length = head.getUint32(4); count = Math.ceil(length / SIZE); rows = Array(count); have = 0; seen = new Set(); }
                if (!seen.has(n) && have < count) {
                    seen.add(n);
                    const which = mix(n, count), body = Uint8Array.from(code).slice(HEAD);
                    for (let i = 0; i < count; i++) {
                        if (!which[i]) continue;
                        if (rows[i]) { add(which, rows[i].which); add(body, rows[i].body); }
                        else { rows[i] = { which, body }; have++; break; }
                    }
                }
                if (have < count) return { have, count };
                for (let i = count - 1; i >= 0; i--) for (let j = i + 1; j < count; j++) if (rows[i].which[j]) { rows[i].which[j] = 0; add(rows[i].body, rows[j].body); }
                return { have, count, bytes: join(rows.map(r => r.body)).slice(0, length) };
            },
        };
    }

    globalThis.codes = { pack, unpack, toText, fromText, pieces, piece, reader };
})();
