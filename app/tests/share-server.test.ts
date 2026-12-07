import { createServer, request as httpRequest } from "node:http";
import type { IncomingHttpHeaders, Server } from "node:http";
import type { AddressInfo } from "node:net";
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from "vitest";
import { guestKey, ReadLimit } from "../share/server/limit";
import { createShareServer, pagePolicy, readTimeoutMs, resetNotes, start, writeTimeoutMs } from "../share/server/server";
import { parseShareSettings, readShareSettings, ShareSettingsError } from "../share/server/settings";

// The share container's server (docs/dev/sharing.md): the guest page's files, and three reads and a write it passes to the engine's
// POST /share with the share door's token and the guest's Cloudflare Access token, nothing else. A made-up engine
// answers on this computer; every name, email and token is made up, the tokens built here at run time.

const host = "share.example.invalid",
  origin = `https://${host}`;
const shareA = "abcdabcd-0000-4000-8000-0000000000a1";
const b64 = (value: object) => Buffer.from(JSON.stringify(value)).toString("base64url");
// A Cloudflare Access token's shape: header, payload with the email, signature. Never a real one.
const accessFor = (email: string, salt = "one") =>
  [b64({ alg: "RS256", kid: "made-up" }), b64({ email, aud: ["made-up"], salt }), b64({ made: "up" })].join(".");
const door = "door-" + "x".repeat(40);

type Heard = { method?: string; url?: string; headers: IncomingHttpHeaders; body: string };
let engine: Server, enginePort = 0, heard: Heard[] = [];
let answer: (h: Heard) => { status: number; body: string; after?: number } | null = () => ({ status: 200, body: "{}" });
let dir = "", tokenFile = "", staticDir = "";
const servers: Server[] = [];

beforeAll(async () => {
  dir = mkdtempSync(join(tmpdir(), "rhythm-share-"));
  tokenFile = join(dir, "share_door_token");
  staticDir = join(dir, "page");
  mkdirSync(join(staticDir, "assets"), { recursive: true });
  writeFileSync(join(staticDir, "index.html"), "<!doctype html><title>Guest</title>");
  writeFileSync(join(staticDir, "assets", "index-made.js"), "console.log('made up');");
  writeFileSync(join(dir, "secret.txt"), "not served");
  engine = createServer((req, res) => {
    const chunks: Buffer[] = [];
    req.on("data", (c: Buffer) => chunks.push(c));
    req.on("end", () => {
      const h = { method: req.method, url: req.url, headers: req.headers, body: Buffer.concat(chunks).toString("utf8") };
      heard.push(h);
      const reply = answer(h);
      if (!reply) return; // never answers: too slow
      const send = () => {
        res.writeHead(reply.status, { "Content-Type": "application/json", "Set-Cookie": "engine=made-up" });
        res.end(reply.body);
      };
      if (reply.after) setTimeout(send, reply.after);
      else send();
    });
  });
  await new Promise<void>((done) => engine.listen(0, "127.0.0.1", done));
  enginePort = (engine.address() as AddressInfo).port;
});
afterAll(() => {
  engine.closeAllConnections();
  engine.close();
  rmSync(dir, { recursive: true, force: true });
});
beforeEach(() => {
  heard = [];
  answer = () => ({ status: 200, body: "{}" });
  writeFileSync(tokenFile, `${door}\n`);
  resetNotes();
});
afterEach(() => {
  for (const s of servers.splice(0)) {
    s.closeAllConnections();
    s.close();
  }
  vi.restoreAllMocks();
});

async function share(
  options: { limit?: ReadLimit; engineUrl?: string; timeoutMs?: number; writeTimeoutMs?: number; tokenFile?: string } = {},
) {
  const server = createShareServer({
    settings: { origin, host },
    engineUrl: options.engineUrl ?? `http://127.0.0.1:${enginePort}`,
    tokenFile: options.tokenFile ?? tokenFile,
    staticDir,
    limit: options.limit,
    timeoutMs: options.timeoutMs,
    writeTimeoutMs: options.writeTimeoutMs,
  });
  servers.push(server);
  await new Promise<void>((done) => server.listen(0, "127.0.0.1", done));
  return (server.address() as AddressInfo).port;
}

// A request exactly as given: its Host, its headers, its body.
function call(
  port: number,
  { method = "GET", path = "/", headers = {}, body }: { method?: string; path?: string; headers?: Record<string, string>; body?: string },
): Promise<{ status: number; headers: IncomingHttpHeaders; body: string }> {
  return new Promise((done, fail) => {
    const req = httpRequest({ host: "127.0.0.1", port, method, path, headers: { host, ...headers } }, (res) => {
      const chunks: Buffer[] = [];
      res.on("data", (c: Buffer) => chunks.push(c));
      res.on("end", () => done({ status: res.statusCode ?? 0, headers: res.headers, body: Buffer.concat(chunks).toString("utf8") }));
    });
    req.on("error", fail);
    req.end(body);
  });
}
// A read as the guest page sends it, through Cloudflare: the share address, its origin, JSON, the Access token.
const read = (port: number, op: string, body: unknown, token: string | null = accessFor("sam@example.invalid"), more: Record<string, string> = {}) =>
  call(port, {
    method: "POST",
    path: `/api/${op}`,
    headers: {
      origin,
      "content-type": "application/json",
      "sec-fetch-site": "same-origin",
      ...(token ? { "cf-access-jwt-assertion": token } : {}),
      ...more,
    },
    body: JSON.stringify(body),
  });
const code = (body: string) => JSON.parse(body).result.structuredContent.error.code as string;

describe("the share container's reads", () => {
  it("passes a read to the engine's door with the share door's token and the guest's Access token, and nothing else", async () => {
    const port = await share();
    const token = accessFor("sam@example.invalid");
    const page = { share: { id: shareA, title: "Race Week" }, page: { version: 3, html: "<p>DEMO</p>" } };
    answer = () => ({ status: 200, body: JSON.stringify(page) });
    const res = await call(port, {
      method: "POST",
      path: "/api/view?token=made-up",
      headers: {
        origin,
        "content-type": "application/json",
        "sec-fetch-site": "same-origin",
        "cf-access-jwt-assertion": token,
        cookie: "CF_Authorization=made-up-cookie; other=1",
        referer: `${origin}/s/${shareA}`,
        "x-forwarded-for": "192.0.2.1",
        authorization: "Bearer made-up-guest",
      },
      body: JSON.stringify({ share: shareA, op: "list", extra: true }),
    });
    expect(res.status).toBe(200);
    expect(JSON.parse(res.body)).toEqual(page);
    expect(heard).toHaveLength(1);
    const [h] = heard;
    expect([h.method, h.url]).toEqual(["POST", "/share"]);
    // Only the body the server writes: never what the guest sent.
    expect(JSON.parse(h.body)).toEqual({ op: "view", share: shareA });
    expect(h.headers.authorization).toBe(`Bearer ${door}`);
    expect(h.headers["cf-access-jwt-assertion"]).toBe(token);
    expect(h.headers["content-type"]).toBe("application/json");
    for (const name of ["origin", "cookie", "referer", "x-forwarded-for", "sec-fetch-site"])
      expect(h.headers[name], name).toBeUndefined();
    // The engine's own headers stay behind; the share server's go out.
    expect(res.headers["set-cookie"]).toBeUndefined();
    expect(res.headers["cache-control"]).toBe("no-store");
    expect(res.headers["x-content-type-options"]).toBe("nosniff");
    expect(res.headers["x-frame-options"]).toBe("DENY");
    expect(res.headers["referrer-policy"]).toBe("no-referrer");
    expect(res.headers["content-type"]).toBe("application/json; charset=utf-8");
  });

  it("asks for a list or a share's feeds the same way, and the door's token as the file holds it now", async () => {
    const port = await share();
    expect((await read(port, "list", {})).status).toBe(200);
    writeFileSync(tokenFile, `door-${"y".repeat(40)}\n`);
    expect((await read(port, "feeds", { share: shareA })).status).toBe(200);
    expect(heard.map((h) => JSON.parse(h.body))).toEqual([{ op: "list" }, { op: "feeds", share: shareA }]);
    expect(heard.map((h) => h.headers.authorization)).toEqual([`Bearer ${door}`, `Bearer door-${"y".repeat(40)}`]);
  });

  it("passes the engine's refusals back as they are: their status and their body", async () => {
    const port = await share();
    for (const [status, body] of [
      [410, '{"result":{"structuredContent":{"error":{"code":"ended","message":"This share has ended. Ask Alex if you need it again."}}}}'],
      [404, '{"result":{"structuredContent":{"error":{"code":"not_shared","message":"Not shared."}}}}'],
      [401, '{"result":{"structuredContent":{"error":{"code":"not_signed_in","message":"Signed out."}}}}'],
    ] as const) {
      answer = () => ({ status, body });
      const res = await read(port, "view", { share: shareA });
      expect([res.status, res.body]).toEqual([status, body]);
      expect(res.headers["cache-control"]).toBe("no-store");
    }
  });

  it("answers 401 not_signed_in without asking the engine when Cloudflare passed no Access token", async () => {
    const port = await share();
    for (const more of [
      {},
      { cookie: `CF_Authorization=${accessFor("sam@example.invalid")}` },
      { "cf-access-jwt-assertion": "not a token" },
      { "cf-access-jwt-assertion": "a.b" },
    ]) {
      const res = await read(port, "view", { share: shareA }, null, more);
      expect(res.status).toBe(401);
      expect(code(res.body)).toBe("not_signed_in");
    }
    const query = await read(port, `view?cf-access-jwt-assertion=${accessFor("sam@example.invalid")}`, { share: shareA }, null);
    expect(query.status).toBe(401);
    expect(heard).toHaveLength(0);
  });

  it("refuses another site's page, and a request without the share address's origin, before the engine", async () => {
    const port = await share();
    for (const more of [
      { origin: "https://elsewhere.example.invalid" },
      { origin: `http://${host}` },
      { origin: "null" },
      { "sec-fetch-site": "cross-site" },
      { "sec-fetch-site": "same-site" },
    ]) {
      const res = await read(port, "view", { share: shareA }, accessFor("sam@example.invalid"), more);
      expect(res.status, JSON.stringify(more)).toBe(403);
    }
    const bare = await call(port, {
      method: "POST",
      path: "/api/view",
      headers: { "content-type": "application/json", "cf-access-jwt-assertion": accessFor("sam@example.invalid") },
      body: JSON.stringify({ share: shareA }),
    });
    expect(bare.status).toBe(403);
    expect(heard).toHaveLength(0);
  });

  it("answers only to the share address's host name, and localhost only for its health check", async () => {
    const port = await share();
    for (const name of ["elsewhere.example.invalid", "share.example.invalid.elsewhere.example.invalid", "localhost", "127.0.0.1", "app", "engine"]) {
      for (const path of ["/", `/s/${shareA}`, "/assets/index-made.js"])
        expect((await call(port, { path, headers: { host: name } })).status, `${name} ${path}`).toBe(421);
      const res = await read(port, "view", { share: shareA }, accessFor("sam@example.invalid"), { host: name });
      expect(res.status).toBe(421);
    }
    expect((await call(port, { path: "/api/health", headers: { host: "elsewhere.example.invalid" } })).status).toBe(421);
    for (const name of ["localhost:8080", `127.0.0.1:${port}`, host, "SHARE.example.invalid.", `${host}:443`]) {
      const res = await call(port, { path: "/api/health", headers: { host: name } });
      expect([res.status, res.body], name).toEqual([200, '{"ok":true}']);
    }
    expect(heard).toHaveLength(0);
  });

  it("keeps bodies small and reads only what it knows", async () => {
    const port = await share();
    expect((await read(port, "view", { share: shareA, pad: "x".repeat(2000) })).status).toBe(413);
    expect((await read(port, "view", { share: shareA }, accessFor("sam@example.invalid"), { "content-type": "text/plain" })).status).toBe(415);
    for (const body of [{ share: "not-a-share" }, { share: shareA.toUpperCase() }, {}, [shareA], null])
      expect((await read(port, "view", body)).status, JSON.stringify(body)).toBe(400);
    expect((await call(port, { path: "/api/view" })).status).toBe(405);
    expect((await read(port, "write", { share: shareA })).status).toBe(400);
    expect((await read(port, "dashboards", {})).status).toBe(404);
    expect(heard).toHaveLength(0);
  });

  it("limits each guest's reads, counted by the email the token names, with Retry-After past the limit", async () => {
    const port = await share({ limit: new ReadLimit(3, 600_000) });
    for (let i = 0; i < 3; i++) expect((await read(port, "list", {}, accessFor("sam@example.invalid", `t${i}`))).status).toBe(200);
    // The same guest with another sign-in is the same guest.
    const over = await read(port, "list", {}, accessFor("SAM@example.invalid", "again"));
    expect(over.status).toBe(429);
    expect(code(over.body)).toBe("too_many_reads");
    expect(Number(over.headers["retry-after"])).toBeGreaterThan(500);
    expect(Number(over.headers["retry-after"])).toBeLessThanOrEqual(600);
    // Another guest reads on.
    expect((await read(port, "list", {}, accessFor("alex@example.invalid"))).status).toBe(200);
    expect(heard).toHaveLength(4);
  });

  it("says unavailable, generically, when the engine can't be reached, is too slow, or the door has no token", async () => {
    const closed = createServer();
    await new Promise<void>((done) => closed.listen(0, "127.0.0.1", done));
    const gone = (closed.address() as AddressInfo).port;
    await new Promise<void>((done) => closed.close(() => done()));
    const unreachable = await share({ engineUrl: `http://127.0.0.1:${gone}` });
    const res = await read(unreachable, "view", { share: shareA });
    expect([res.status, code(res.body)]).toEqual([503, "unavailable"]);
    answer = () => null;
    const slow = await share({ timeoutMs: 200 });
    const late = await read(slow, "view", { share: shareA });
    expect([late.status, code(late.body)]).toEqual([503, "unavailable"]);
    const before = heard.length;
    const tokenless = await share({ tokenFile: join(dir, "missing_token") });
    expect((await read(tokenless, "view", { share: shareA })).status).toBe(503);
    expect(heard.length).toBe(before);
  });

  it("logs one line per kind of refusal: its status and reason, never a token, an email or a body", async () => {
    const warn = vi.spyOn(console, "warn").mockImplementation(() => {});
    const port = await share({ limit: new ReadLimit(1, 600_000) });
    const token = accessFor("sam@example.invalid");
    await read(port, "view", { share: shareA }, null);
    await read(port, "view", { share: shareA }, null);
    await read(port, "view", { share: shareA }, token, { origin: "https://elsewhere.example.invalid" });
    await read(port, "view", { share: shareA }, token);
    await read(port, "view", { share: shareA }, token);
    answer = () => ({ status: 410, body: '{"result":{"structuredContent":{"error":{"code":"ended","message":"Ended."}}}}' });
    await read(port, "view", { share: shareA }, accessFor("alex@example.invalid"));
    const lines = warn.mock.calls.map((c) => JSON.stringify(c));
    expect(warn.mock.calls.map((c) => c[1])).toEqual([
      { status: 401, reason: "not_signed_in" },
      { status: 403, reason: "cross_origin" },
      { status: 429, reason: "too_many_reads" },
      { status: 410, reason: "engine_ended" },
    ]);
    for (const line of lines) {
      expect(line).not.toContain("example.invalid");
      expect(line).not.toContain(token.slice(0, 20));
      expect(line).not.toContain(door);
      expect(line).not.toContain(shareA);
    }
  });
});

describe("the share container's writes (guest changes)", () => {
  const request = "abcdabcd-0000-4000-8000-0000000000b1";
  const change = { revision: "7", cells: "B2", values: [[1100]] };

  it("passes a guest's change on as the body it writes itself, and the engine's answer back as it is", async () => {
    const port = await share();
    const done = { ok: true, write: { name: "cells", kind: "sheet", summary: "Set B2 in Budget 2026 › Budget", writtenAt: "2030-01-01T00:00:00Z" } };
    answer = () => ({ status: 200, body: JSON.stringify(done) });
    const token = accessFor("sam@example.invalid");
    const res = await read(port, "write", { share: shareA, request, name: "cells", change, dashboard: "made-up", version: 9, op: "list" }, token);
    expect([res.status, JSON.parse(res.body)]).toEqual([200, done]);
    expect(heard).toHaveLength(1);
    // Exactly the five members the engine takes; never a dashboard, a version or anything else the guest sent.
    expect(JSON.parse(heard[0].body)).toEqual({ op: "write", share: shareA, request, name: "cells", change });
    expect(heard[0].headers["cf-access-jwt-assertion"]).toBe(token);
    expect(heard[0].headers.authorization).toBe(`Bearer ${door}`);
    expect(res.headers["cache-control"]).toBe("no-store");
    // It decides nothing: the engine's refusal goes back as it came.
    const refused = { ok: false, code: "changes_off", reason: "Changes are off for guests on this share." };
    answer = () => ({ status: 200, body: JSON.stringify(refused) });
    expect(JSON.parse((await read(port, "write", { share: shareA, request, name: "cells", change })).body)).toEqual(refused);
    answer = () => ({ status: 429, body: '{"result":{"structuredContent":{"error":{"code":"too_many_writes","message":"Too many."}}}}' });
    expect((await read(port, "write", { share: shareA, request, name: "cells", change })).status).toBe(429);
  });

  it("waits for a write longer than the engine's own deadline for a change, and longer than for a read", async () => {
    // The engine gives Google 30 seconds and the record 10 more, whatever this server does.
    expect(writeTimeoutMs).toBeGreaterThan(40_000);
    expect(writeTimeoutMs).toBeGreaterThan(readTimeoutMs);
    const port = await share({ timeoutMs: 100, writeTimeoutMs: 2_000 });
    const done = { ok: true, write: { name: "cells", kind: "sheet", summary: "Set B2", writtenAt: "2030-01-01T00:00:00Z" } };
    answer = () => ({ status: 200, body: JSON.stringify(done), after: 400 });
    const late = await read(port, "view", { share: shareA });
    expect([late.status, code(late.body)]).toEqual([503, "unavailable"]);
    const made = await read(port, "write", { share: shareA, request, name: "cells", change });
    expect([made.status, JSON.parse(made.body)]).toEqual([200, done]);
  });

  it("checks a write's origin, sign-in, shape and size before the engine, as a read's, with room for a Doc's text", async () => {
    const port = await share();
    const ok = { share: shareA, request, name: "notes", change: { revision: "7", text: "x".repeat(50_000) } };
    expect((await read(port, "write", ok)).status).toBe(200);
    expect((await read(port, "write", { ...ok, change: { text: "x".repeat(70_000) } })).status).toBe(413);
    expect((await read(port, "write", ok, accessFor("sam@example.invalid"), { origin: "https://elsewhere.example.invalid" })).status).toBe(403);
    expect((await read(port, "write", ok, null)).status).toBe(401);
    for (const body of [
      { ...ok, request: "not-a-request" },
      { ...ok, request: request.toUpperCase() },
      { ...ok, name: "Notes!" },
      { ...ok, name: "x".repeat(41) },
      { ...ok, change: "text" },
      { ...ok, change: [1] },
      { ...ok, change: null },
      { share: shareA, request, name: "notes" },
      { ...ok, share: "not-a-share" },
    ])
      expect((await read(port, "write", body)).status, JSON.stringify(body).slice(0, 80)).toBe(400);
    // A read still takes a small body only.
    expect((await read(port, "feeds", { share: shareA, pad: "x".repeat(2000) })).status).toBe(413);
    expect(heard).toHaveLength(1);
  });

  it("counts a write in the guest's pace as a read", async () => {
    const port = await share({ limit: new ReadLimit(2, 600_000) });
    expect((await read(port, "view", { share: shareA })).status).toBe(200);
    expect((await read(port, "write", { share: shareA, request, name: "cells", change })).status).toBe(200);
    const over = await read(port, "write", { share: shareA, request, name: "cells", change });
    expect([over.status, code(over.body)]).toEqual([429, "too_many_reads"]);
    expect(heard).toHaveLength(2);
  });
});

describe("the guest page's files", () => {
  it("serves the page at the root and at a share's link, with a strict content policy, never kept", async () => {
    const port = await share();
    for (const path of ["/", `/s/${shareA}`, `/s/${shareA}/`, `/s/${shareA}?from=made-up`]) {
      const res = await call(port, { path });
      expect([res.status, res.body], path).toEqual([200, "<!doctype html><title>Guest</title>"]);
      expect(res.headers["content-type"]).toBe("text/html; charset=utf-8");
      expect(res.headers["content-security-policy"]).toBe(pagePolicy);
      expect(res.headers["cache-control"]).toBe("no-store");
      expect(res.headers["x-frame-options"]).toBe("DENY");
      expect(res.headers["x-content-type-options"]).toBe("nosniff");
      expect(res.headers["referrer-policy"]).toBe("no-referrer");
    }
    // Strict: nothing from elsewhere, no frames of other sites, no forms, never framed itself.
    for (const directive of ["default-src 'none'", "connect-src 'self'", "frame-ancestors 'none'", "form-action 'none'", "base-uri 'none'", "object-src 'none'"])
      expect(pagePolicy).toContain(directive);
    expect(pagePolicy).not.toMatch(/https?:|\*/);
    const script = await call(port, { path: "/assets/index-made.js" });
    expect([script.status, script.headers["content-type"], script.headers["cache-control"]]).toEqual([200, "text/javascript; charset=utf-8", "no-store"]);
    const head = await call(port, { method: "HEAD", path: "/" });
    expect([head.status, head.body]).toEqual([200, ""]);
  });

  it("serves nothing else: no other path, no file outside its folder, no share link that isn't one", async () => {
    const port = await share();
    for (const path of ["/index.html", "/secret.txt", "/assets/../../secret.txt", "/assets/%2e%2e/%2e%2e/secret.txt", "/s/not-a-share", `/s/${shareA.toUpperCase()}`, "/api", "/settings", "/assets/missing.js"])
      expect((await call(port, { path })).status, path).toBe(404);
    expect((await call(port, { method: "POST", path: "/", headers: { origin } })).status).toBe(405);
  });
});

describe("starting the share container", () => {
  const yaml = (text: string) => {
    const file = join(dir, `rhythm-${Math.random().toString(36).slice(2)}.yaml`);
    writeFileSync(file, text);
    return file;
  };
  const on = ["sharing:", "  enabled: on", `  address: ${origin}`].join("\n");

  it("reads sharing.enabled and sharing.address only, and only on turns it on", () => {
    expect(parseShareSettings(on)).toEqual({ origin, host });
    expect(parseShareSettings(["sharing:", "  enabled: on", "  address: https://Share.Example.invalid:8443/"].join("\n"))).toEqual({
      origin: "https://share.example.invalid:8443",
      host,
    });
    for (const text of [
      "",
      "instance:\n  name: DEMO",
      "sharing:",
      "sharing:\n  address: https://share.example.invalid",
      "sharing:\n  enabled: off\n  address: https://share.example.invalid",
      "sharing:\n  enabled: true\n  address: https://share.example.invalid",
      "sharing:\n  enabled: ''\n  address: https://share.example.invalid",
      "sharing:\n  enabled: on",
      "sharing:\n  enabled: on\n  address: http://share.example.invalid",
      "sharing:\n  enabled: on\n  address: https://share.example.invalid/guests",
      "sharing:\n  enabled: on\n  address: [https://share.example.invalid]",
      ": not yaml : [",
    ])
      expect(() => parseShareSettings(text), text).toThrow(ShareSettingsError);
    expect(() => readShareSettings(join(dir, "missing.yaml"))).toThrow(ShareSettingsError);
  });

  it("refuses to start while sharing is off, without an address, a door token or an engine address", () => {
    const env = { RHYTHM_CONFIG: yaml(on), RHYTHM_SHARE_DOOR_TOKEN_FILE: tokenFile, RHYTHM_STATIC_DIR: staticDir, HOST: "127.0.0.1", PORT: "0" };
    expect(start({ ...env, RHYTHM_CONFIG: yaml("sharing:\n  enabled: off\n") })).toEqual({
      refused: expect.stringContaining("Sharing is off"),
    });
    expect(start({ ...env, RHYTHM_CONFIG: yaml("timezone: UTC\n") })).toEqual({ refused: expect.stringContaining("Sharing is off") });
    expect(start({ ...env, RHYTHM_CONFIG: yaml("sharing:\n  enabled: on\n") })).toEqual({
      refused: expect.stringContaining("sharing.address"),
    });
    expect(start({ ...env, RHYTHM_SHARE_DOOR_TOKEN_FILE: join(dir, "missing_token") })).toEqual({
      refused: expect.stringContaining("token file"),
    });
    expect(start({ ...env, RHYTHM_ENGINE_URL: "engine:8080" })).toEqual({ refused: expect.stringContaining("RHYTHM_ENGINE_URL") });
    vi.spyOn(console, "log").mockImplementation(() => {});
    const started = start(env);
    expect("server" in started).toBe(true);
    if ("server" in started) servers.push(started.server);
  });

  it("counts a guest by a hash of their email, or of the whole token when it names none", () => {
    const a = guestKey(accessFor("sam@example.invalid", "one")),
      b = guestKey(accessFor(" Sam@Example.invalid", "two"));
    expect(a).toBe(b);
    expect(a).toMatch(/^[0-9a-f]{64}$/);
    expect(a).not.toContain("sam");
    const nameless = [b64({ alg: "none" }), b64({ sub: "made-up" }), "c2ln"].join(".");
    expect(guestKey(nameless)).not.toBe(guestKey(nameless.replace("c2ln", "c2lo")));
    expect(guestKey("not.json.here")).toMatch(/^[0-9a-f]{64}$/);
    const limit = new ReadLimit(2, 1000);
    expect([limit.take("g", 0), limit.take("g", 10), limit.take("g", 20)]).toEqual([null, null, 1]);
    expect(limit.take("g", 1000)).toBeNull();
    // Full of guests whose windows still run: a new key is refused, and no guest's count is reset by a flood of them.
    const full = new ReadLimit(2, 1000, 3);
    expect([full.take("g", 0), full.take("g", 0), full.take("g", 0)]).toEqual([null, null, 1]);
    expect([full.take("x1", 10), full.take("x2", 20)]).toEqual([null, null]);
    expect(full.take("x3", 30)).toBe(1);
    expect(full.take("g", 40)).toBe(1);
    // Once a window ends, it makes room.
    expect(full.take("x3", 1000)).toBeNull();
  });

  it("lets a guest read three tabs of an Agent Team page all day: 600 in ten minutes, the engine's own cap", () => {
    const limit = new ReadLimit();
    expect(limit.most).toBe(600);
    const guest = guestKey([b64({ alg: "RS256" }), b64({ email: "alex@example.invalid" }), "c2ln"].join("."));
    let refused = 0;
    // Three tabs opened 7 seconds apart: the list and the view on open, the feeds every 15 seconds, the view every 2
    // minutes, for 30 minutes. Every request counts here, folded or not.
    for (let second = 0; second < 30 * 60; second++)
      for (let tab = 0; tab < 3; tab++) {
        const at = second - tab * 7;
        if (at < 0) continue;
        const asks = (at === 0 ? 2 : 0) + (at % 15 === 0 ? 1 : 0) + (at > 0 && at % 120 === 0 ? 1 : 0);
        for (let i = 0; i < asks; i++) if (limit.take(guest, second * 1000) !== null) refused++;
      }
    expect(refused).toBe(0);
  });
});
