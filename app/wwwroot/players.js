// Turns a handout into what goes to the phones, and draws the codes. codes.js has the format, and qrcode.js draws one code.
const load = src => new Promise((done, failed) => document.head.append(Object.assign(document.createElement("script"), { src, onload: done, onerror: failed })));
const ready = Promise.all([load("/codes.js"), load("/qrcode.js")]);
const play = "https://campaignloom.net/play/";
let turn = 0, big = null;

async function shrink(src, most) {
    const picture = await createImageBitmap(await (await fetch(src)).blob());
    let best = null;
    for (const [side, quality] of [[1600, .75], [1200, .7], [1000, .6], [1000, .4], [800, .35], [600, .3], [400, .3]]) {
        const size = Math.min(1, side / Math.max(picture.width, picture.height)), canvas = document.createElement("canvas"), draw = canvas.getContext("2d");
        [canvas.width, canvas.height] = [Math.max(1, Math.round(picture.width * size)), Math.max(1, Math.round(picture.height * size))];
        draw.fillStyle = "#fff";
        draw.fillRect(0, 0, canvas.width, canvas.height);
        draw.drawImage(picture, 0, 0, canvas.width, canvas.height);
        const as = type => new Promise(r => canvas.toBlob(r, type, quality));
        let blob = await as("image/webp");
        // A browser that can't make WebP gives a PNG, which is far bigger.
        if (blob?.type !== "image/webp") blob = await as("image/jpeg");
        best = { type: blob.type, bytes: new Uint8Array(await blob.arrayBuffer()) };
        if (best.bytes.length <= most) break;
    }
    return best;
}

function draw(canvas, text) {
    const qr = qrcode(0, "L");
    qr.addData(text, "Byte");
    qr.make();
    const n = qr.getModuleCount(), cell = Math.max(2, Math.floor(900 / (n + 8))), pen = canvas.getContext("2d");
    if (canvas.width !== cell * (n + 8)) canvas.width = canvas.height = cell * (n + 8);
    pen.fillStyle = "#fff";
    pen.fillRect(0, 0, canvas.width, canvas.height);
    pen.fillStyle = "#000";
    for (let y = 0; y < n; y++) for (let x = 0; x < n; x++) if (qr.isDark(y, x)) pen.fillRect((x + 4) * cell, (y + 4) * cell, cell, cell);
}

// Shows a handout as a code, one that moves if it is too big for a still one. Says how long that takes, and the link if it is short enough for a chat.
export async function show(canvas, handout, sources) {
    const mine = ++turn;
    await ready;
    const pictures = async all => Promise.all(sources.map(s => shrink(s, all / sources.length)));
    const small = await codes.pack(handout, await pictures(45000)), link = `${play}#h=${codes.toText(small)}`;
    big = await codes.pack(handout, await pictures(180000));
    if (mine !== turn) return null;
    const still = link.length <= 900;
    if (still) draw(canvas, link);
    else {
        let n = 0;
        const next = () => {
            if (mine !== turn || !canvas.isConnected) return;
            draw(canvas, String.fromCharCode(...codes.piece(small, n)));
            n = (n + 1) % 65536;
            setTimeout(next, 140);
        };
        next();
    }
    return { seconds: still ? 0 : Math.ceil(codes.pieces(small) * .14 * 1.3), link: link.length <= 1900 ? link : null, tooBig: small.length > 250000 };
}

export const forTable = () => big;
export async function address(canvas, url) { await ready; draw(canvas, url); }
export const copy = text => navigator.clipboard.writeText(text);
