// The sign-in service of the web app. GitHub's sign-in doesn't answer a web page of another site, so this passes the few questions on and
// lets the page read the answer. It has no secrets, keeps nothing and logs nothing. See "The sign-in service" in DESIGN.md.
const client = "Iv23li0Co8PmN3u9uhqj"; // The GitHub App of Campaign Loom. Not a secret: it is in app/appsettings.json too.
const pages = ["https://campaignloom.net", "http://localhost:5212"];
const device = "urn:ietf:params:oauth:grant-type:device_code";

// What may be asked, and the fields each question needs. Everything else is refused, so this can't be used to reach anything else.
const questions = {
    "/device/code": () => ({}),
    "/oauth/access_token": f => f.get("grant_type") === device ? pick(f, "grant_type", "device_code") : f.get("grant_type") === "refresh_token" ? pick(f, "grant_type", "refresh_token") : null,
};

function pick(fields, ...names) {
    const picked = Object.fromEntries(names.map(n => [n, fields.get(n)]));
    return Object.values(picked).every(v => typeof v === "string" && v.length > 0 && v.length < 1000) ? picked : null;
}

export default {
    async fetch(request) {
        const page = request.headers.get("Origin");
        if (!pages.includes(page)) return new Response("This is the sign-in service of campaignloom.net. There is nothing to see here.", { status: 403 });
        const say = (status, body) => new Response(body === undefined ? null : JSON.stringify(body), {
            status, headers: { "Access-Control-Allow-Origin": page, "Vary": "Origin", "Cache-Control": "no-store", "Content-Type": "application/json" },
        });
        const question = Object.hasOwn(questions, new URL(request.url).pathname) ? questions[new URL(request.url).pathname] : null;
        if (!question) return say(404, { error: "unknown_question" });
        if (request.method !== "POST") return say(405, { error: "post_only" });
        if (Number(request.headers.get("Content-Length") ?? 0) > 4000) return say(413, { error: "too_long" });
        let fields;
        try { fields = question(new URLSearchParams(await request.text())); } catch { fields = null; }
        if (!fields) return say(400, { error: "bad_question" });
        try {
            const answer = await fetch("https://github.com/login" + new URL(request.url).pathname, {
                method: "POST", body: new URLSearchParams({ client_id: client, ...fields }), headers: { Accept: "application/json", "User-Agent": "Campaign-Loom" },
            });
            return say(answer.status, await answer.json());
        } catch { return say(502, { error: "github_unreachable" }); }
    },
};
