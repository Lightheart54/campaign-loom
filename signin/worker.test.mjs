// Run with: node --test signin/worker.test.mjs
import { test, beforeEach, afterEach } from "node:test";
import assert from "node:assert/strict";
import worker from "./worker.js";

const github = globalThis.fetch;
let asked;
beforeEach(() => { asked = []; globalThis.fetch = async (url, options) => { asked.push([url, Object.fromEntries(options.body)]); return Response.json({ user_code: "ABCD-1234" }); }; });
afterEach(() => { globalThis.fetch = github; });

const ask = (path, fields = {}, origin = "https://campaignloom.net", method = "POST") =>
    worker.fetch(new Request("https://sign-in.example" + path, { method, headers: origin ? { Origin: origin } : {}, body: method === "POST" ? new URLSearchParams(fields) : undefined }));

test("passes on the start of a sign-in, always for Campaign Loom", async () => {
    const r = await ask("/device/code", { client_id: "someone-else", scope: "repo" });
    assert.equal(r.status, 200);
    assert.equal(r.headers.get("Access-Control-Allow-Origin"), "https://campaignloom.net");
    assert.equal(r.headers.get("Cache-Control"), "no-store");
    assert.equal((await r.json()).user_code, "ABCD-1234");
    assert.deepEqual(asked, [["https://github.com/login/device/code", { client_id: "Iv23li0Co8PmN3u9uhqj" }]]);
});

test("passes on a finished code and a renewal, with only their own fields", async () => {
    const grant_type = "urn:ietf:params:oauth:grant-type:device_code";
    await ask("/oauth/access_token", { grant_type, device_code: "d", extra: "x" });
    await ask("/oauth/access_token", { grant_type: "refresh_token", refresh_token: "r", client_secret: "x" });
    assert.deepEqual(asked.map(a => a[1]), [{ client_id: "Iv23li0Co8PmN3u9uhqj", grant_type, device_code: "d" }, { client_id: "Iv23li0Co8PmN3u9uhqj", grant_type: "refresh_token", refresh_token: "r" }]);
});

test("refuses other sites, other questions and incomplete ones, without asking GitHub", async () => {
    assert.equal((await ask("/device/code", {}, "https://elsewhere.example")).status, 403);
    assert.equal((await ask("/device/code", {}, null)).status, 403);
    assert.equal((await ask("/constructor")).status, 404);
    assert.equal((await ask("/device/code", {}, undefined, "GET")).status, 405);
    assert.equal((await ask("/oauth/access_token", { grant_type: "password" })).status, 400);
    assert.equal((await ask("/oauth/access_token", { grant_type: "refresh_token" })).status, 400);
    assert.deepEqual(asked, []);
});

test("says so when GitHub can't be reached, in a way the page can read", async () => {
    globalThis.fetch = async () => { throw new Error("down"); };
    const r = await ask("/device/code");
    assert.equal(r.status, 502);
    assert.equal(r.headers.get("Access-Control-Allow-Origin"), "https://campaignloom.net");
});
