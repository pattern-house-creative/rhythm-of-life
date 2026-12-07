import { beforeEach, describe, expect, it, vi } from "vitest";
import { allAppTools, appToken, called, engineUrl, rpc, withEngine } from "./engine";

// Family sign-in at the app's server (docs/security.md, Signing in; docs/dev/family-accounts.md
// sections 4 to 6, individual sign-in): app.viewers: required answers every data route 401 to a request with
// no session (A-SEC-1), a screen code signs a shared screen in, two people's sessions never meet,
// and the Members page is a Family admin's own session's. Everyone and everything here is
// fictional: alex, sam, the kitchen screen, the codes and the tokens.
vi.mock("../server/viewerGate", () => ({ viewersAccepted: true }));

let routes: (typeof import("../server/routes"))["routes"];
let engine: typeof import("../server/engine");
let config: typeof import("../server/config");
let members: typeof import("../server/members");
beforeEach(async () => {
  vi.resetModules();
  ({ routes } = await import("../server/routes"));
  engine = await import("../server/engine");
  config = await import("../server/config");
  members = await import("../server/members");
});

const origin = "http://rhythm.example.invalid";
const tools = [...allAppTools, "app_viewer", "app_members"];
const start = (viewers: "on" | "required") => {
  withEngine({ tools, extra: `app:\n  viewers: ${viewers}` });
  config.resetSettings();
  engine.resetEngine(tools);
};

const post = (path: string, body: unknown, cookie?: string) =>
  routes[path](
    new Request(`${origin}${path}`, {
      method: "POST",
      headers: {
        "Content-Type": "application/json",
        ...(cookie ? { Cookie: cookie } : {}),
      },
      body: JSON.stringify(body),
    }),
  );
const get = (path: string, cookie?: string) =>
  routes[path](
    new Request(`${origin}${path}`, {
      headers: cookie ? { Cookie: cookie } : {},
    }),
  );
const bearer = () =>
  (
    vi.mocked(fetch).mock.calls.at(-1)?.[1]?.headers as
      Record<string, string> | undefined
  )?.Authorization;

// Signs in with a code the engine reads as `who` (a person or a screen): the browser's cookie and
// the credential registered for it.
async function signIn(who: { person?: string; screen?: string }) {
  vi.mocked(fetch).mockResolvedValueOnce(
    rpc({ person: who.person ?? null, screen: who.screen ?? null }),
  );
  const response = await post("/api/viewer", {
    op: "enrol",
    code: "ABCD-EFGH-JKMN",
  });
  const credential = String(
    called(vi.mocked(fetch).mock.calls.at(-1)?.[1]).arguments.credential,
  );
  const cookie = (response.headers.get("set-cookie") ?? "").split(";")[0];
  return { response, cookie, credential };
}

describe("signing in, required", () => {
  it("batches simultaneous reads per session and checks again after each batch", async () => {
    start("required");
    const alex = await signIn({ person: "alex" });
    const sam = await signIn({ person: "sam" });
    const identity = vi.mocked(fetch);
    identity.mockClear();
    identity.mockImplementation(async (_url, init) => {
      const headers = new Headers(init?.headers);
      return rpc({ person: headers.get("authorization") === `Bearer ${alex.credential}` ? "alex" : "sam" });
    });
    const [first, second, other] = await Promise.all([alex, alex, sam].map(who => get("/api/instance", who.cookie)));
    expect(identity).toHaveBeenCalledTimes(2);
    const [a, b, c] = await Promise.all([first, second, other].map(response => response.json()));
    expect(a.readScope).toMatch(/^[0-9a-f]{32}$/);
    expect(b.readScope).toBe(a.readScope);
    expect(c.readScope).not.toBe(a.readScope);
    identity.mockResolvedValueOnce(new Response(null, { status: 401 }));
    expect((await get("/api/instance", alex.cookie)).status).toBe(401);
    expect(identity).toHaveBeenCalledTimes(3);
  });

  it("answers every data route 401 without a session, and reaches the engine for none of them", async () => {
    start("required");
    const calls = vi.mocked(fetch).mock.calls.length;
    const open = new Set(["/api/viewer", "/api/health"]);
    const closed = Object.keys(routes).filter((path) => !open.has(path));
    expect(closed).toContain("/api/members");
    expect(closed).toContain("/api/dashboards");
    expect(closed).toContain("/api/instance");
    for (const path of closed) {
      for (const method of ["GET", "POST"]) {
        const response = await routes[path](
          new Request(`${origin}${path}`, {
            method,
            headers: {
              "Content-Type": "application/json",
              // A person sent beside it is no session.
              "X-Rhythm-Person": "alex",
              Cookie: "person=alex",
            },
            ...(method === "POST" ? { body: "{}" } : {}),
          }),
        );
        expect([path, method, response.status]).toEqual([path, method, 401]);
        expect(await response.json()).toEqual({
          error: "Sign in to see this.",
          signIn: true,
        });
      }
    }
    expect(vi.mocked(fetch).mock.calls.length).toBe(calls);
    // A cookie this server did not make is no session either, and is cleared.
    const forged = await get("/api/insights", "rhythm-viewer=v1.1.x.y");
    expect(forged.status).toBe(401);
    expect(forged.headers.get("set-cookie")).toMatch(/Max-Age=0/);
    // The sign-in page can ask whether it is required.
    const viewer = await get("/api/viewer");
    expect(await viewer.json()).toMatchObject({
      available: true,
      required: true,
      person: null,
    });
  });

  it("answers a signed-in session with its own credential, and 401 once the engine refuses it", async () => {
    start("required");
    const { cookie, credential } = await signIn({ person: "alex" });
    vi.mocked(fetch).mockResolvedValueOnce(rpc({ person: "alex" }));
    vi.mocked(fetch).mockResolvedValueOnce(rpc({ insights: [], runs: [] }));
    const read = await get("/api/insights", cookie);
    expect(read.status).toBe(200);
    expect(bearer()).toBe(`Bearer ${credential}`);
    vi.mocked(fetch).mockResolvedValueOnce(
      new Response("{}", {
        status: 401,
        headers: { "content-type": "application/json" },
      }),
    );
    const ended = await get("/api/insights", cookie);
    expect(ended.status).toBe(401);
    expect(await ended.json()).toMatchObject({ signIn: true });
    expect(ended.headers.get("set-cookie")).toMatch(/Max-Age=0/);
  });

  it("checks the current session before serving locally held settings", async () => {
    start("required");
    const { cookie, credential } = await signIn({ screen: "kitchen" });
    vi.mocked(fetch).mockResolvedValueOnce(rpc({ screen: "kitchen" }));
    expect((await get("/api/instance", cookie)).status).toBe(200);
    expect(bearer()).toBe(`Bearer ${credential}`);

    vi.mocked(fetch).mockResolvedValueOnce(rpc({ person: null, screen: null }));
    const ended = await get("/api/instance", cookie);
    expect(ended.status).toBe(401);
    expect(ended.headers.get("set-cookie")).toMatch(/Max-Age=0/);
    expect(await ended.json()).toMatchObject({ signIn: true });
  });
});

describe("signing in, on", () => {
  it("signs a shared screen in with a screen code: no person, its screen's name", async () => {
    start("on");
    const { response, cookie, credential } = await signIn({ screen: "kitchen" });
    expect(await response.json()).toEqual({
      available: true,
      required: false,
      person: null,
      screen: "kitchen",
      admin: false,
    });
    vi.mocked(fetch).mockResolvedValueOnce(
      rpc({ person: null, screen: "kitchen", admin: false }),
    );
    const who = await get("/api/viewer", cookie);
    expect(await who.json()).toMatchObject({ person: null, screen: "kitchen" });
    expect(bearer()).toBe(`Bearer ${credential}`);
  });

  it("keeps two people's sessions apart: each request carries its own credential, and each its own listing", async () => {
    start("on");
    const alex = await signIn({ person: "alex" });
    const sam = await signIn({ person: "sam" });
    expect(alex.credential).not.toBe(sam.credential);
    expect(alex.cookie).not.toBe(sam.cookie);
    for (const [who, other] of [
      [alex, sam],
      [sam, alex],
    ]) {
      vi.mocked(fetch).mockResolvedValueOnce(rpc({ insights: [], runs: [] }));
      await get("/api/insights", who.cookie);
      expect(bearer()).toBe(`Bearer ${who.credential}`);
      expect(bearer()).not.toBe(`Bearer ${other.credential}`);
    }
    // The tool listing is kept per token: a session's is asked with its own credential.
    engine.resetEngine();
    for (const who of [alex, sam]) {
      vi.mocked(fetch).mockResolvedValueOnce(
        new Response(
          JSON.stringify({ jsonrpc: "2.0", id: 1, result: { tools: [] } }),
          { headers: { "content-type": "application/json" } },
        ),
      );
      await get("/api/members", who.cookie);
      expect(bearer()).toBe(`Bearer ${who.credential}`);
    }
  });
});

describe("every data route, two sessions", () => {
  // The audit's matrix (docs/dev/family-accounts.md section 6, App API, other person): each route a session reaches
  // asks the engine with that session's own credential alone, never the app token's or the other session's.
  it("asks the engine with the signed-in session's own credential on every route, GET and POST", async () => {
    start("on");
    const alex = await signIn({ person: "alex" });
    const sam = await signIn({ person: "sam" });
    const engineCalls = (from: number) =>
      vi
        .mocked(fetch)
        .mock.calls.slice(from)
        .filter(([url]) => String(url).startsWith(engineUrl))
        .map(([, init]) => (init?.headers as Record<string, string> | undefined)?.Authorization);
    const reached = new Set<string>();
    vi.mocked(fetch).mockImplementation(async () => rpc({}));
    for (const path of Object.keys(routes).filter((p) => p !== "/api/viewer" && p !== "/api/health")) {
      for (const [who, other] of [
        [alex, sam],
        [sam, alex],
      ]) {
        for (const method of ["GET", "POST"]) {
          const from = vi.mocked(fetch).mock.calls.length;
          await Promise.resolve(
            routes[path](
              new Request(`${origin}${path}`, {
                method,
                headers: { "Content-Type": "application/json", Cookie: who.cookie },
                ...(method === "POST" ? { body: "{}" } : {}),
              }),
            ),
          ).catch(() => undefined);
          for (const sent of engineCalls(from)) {
            reached.add(path);
            expect([path, method, sent]).toEqual([path, method, `Bearer ${who.credential}`]);
            expect(sent).not.toBe(`Bearer ${other.credential}`);
            expect(sent).not.toBe(`Bearer ${appToken}`);
          }
        }
      }
    }
    // Not a vacuous pass: these asked the engine with a plain answer (the rest refuse an empty body or need a fuller
    // answer first, and ask nothing).
    expect([...reached]).toEqual(
      expect.arrayContaining(["/api/connections", "/api/dashboards", "/api/insights", "/api/members", "/api/observatory", "/api/status", "/api/sync"]),
    );
  });
});

describe("the Members page", () => {
  it("is not asked for without a session: the household view never opens it", async () => {
    start("on");
    const calls = vi.mocked(fetch).mock.calls.length;
    expect(await (await get("/api/members")).json()).toEqual({
      available: false,
    });
    expect(
      await (await post("/api/members", { op: "code", person: "sam" })).json(),
    ).toEqual({ available: false });
    expect(vi.mocked(fetch).mock.calls.length).toBe(calls);
  });

  it("lists and makes codes as the admin's own session, and reads a refusal as not available", async () => {
    start("on");
    const { cookie, credential } = await signIn({ person: "alex" });
    const list = {
      ok: true,
      people: [
        { id: "alex", status: "current", family: "admin", sessions: [], codes: [] },
      ],
      screens: [],
    };
    vi.mocked(fetch).mockResolvedValueOnce(rpc(list));
    const page = await get("/api/members", cookie);
    expect(await page.json()).toEqual({ available: true, ...list });
    expect(bearer()).toBe(`Bearer ${credential}`);
    expect(called(vi.mocked(fetch).mock.calls.at(-1)?.[1])).toEqual({
      name: "app_members",
      arguments: { op: "list" },
    });
    vi.mocked(fetch).mockResolvedValueOnce(
      rpc({ ok: true, screen: "hall", code: "ABCD-EFGH-JKMN", expires: "2026-12-02T10:15:00Z" }),
    );
    const made = await post("/api/members", { op: "screen_code", screen: "hall", minutes: 10 }, cookie);
    expect(await made.json()).toMatchObject({ available: true, ok: true, code: "ABCD-EFGH-JKMN" });
    expect(called(vi.mocked(fetch).mock.calls.at(-1)?.[1]).arguments).toEqual({
      op: "screen_code",
      screen: "hall",
      minutes: 10,
    });
    vi.mocked(fetch).mockResolvedValueOnce(
      rpc({ ok: false, reason: "You can't remove yourself: another admin, or the operator on the host, can" }),
    );
    const self = await post("/api/members", { op: "remove", person: "alex" }, cookie);
    expect(await self.json()).toEqual({
      available: true,
      ok: false,
      reason: "You can't remove yourself: another admin, or the operator on the host, can",
    });
    // A member's session: the engine refuses it (403), read as not available.
    vi.mocked(fetch).mockResolvedValueOnce(
      rpc({ error: { code: "forbidden", message: "Not available to this caller." } }, true),
    );
    expect(await (await get("/api/members", cookie)).json()).toEqual({
      available: false,
    });
  });

  it("refuses any other shape before the engine is asked", async () => {
    start("on");
    const { cookie } = await signIn({ person: "alex" });
    const calls = vi.mocked(fetch).mock.calls.length;
    for (const body of [
      {},
      { op: "list" },
      { op: "code" },
      { op: "code", person: "Alex" },
      { op: "code", person: "sam", minutes: 61 },
      { op: "code", person: "sam", screen: "hall" },
      { op: "sign_out", person: "sam", session: "viewer-sam-1" },
      { op: "sign_out" },
      { op: "screen_code", screen: "Kitchen Screen" },
      { op: "promote", person: "sam" },
      ["code"],
    ]) {
      const response = await post("/api/members", body, cookie);
      expect([body, response.status]).toEqual([body, 400]);
    }
    expect(vi.mocked(fetch).mock.calls.length).toBe(calls);
    expect(members.membersRequest({ op: "sign_out", session: "viewer-sam-1" })).toEqual({
      op: "sign_out",
      session: "viewer-sam-1",
    });
  });
});
