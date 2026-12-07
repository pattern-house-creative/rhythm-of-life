import { readdirSync, readFileSync, writeFileSync } from "node:fs";
import { join, resolve } from "node:path";
import { afterEach, expect, it, vi } from "vitest";
import { routes } from "../server/routes";
import { GET, OPTIONS, POST } from "../api/sources";
import { rpc, withEngine } from "./engine";

// The hosted sign-in guard below needs app.viewers accepted; nothing else here sets it.
vi.mock("../server/viewerGate", () => ({ viewersAccepted: true }));

// SB-X-04: the hosted recipe (deploy/vercel/) deploys each app/api/*.ts as one Vercel Function, and
// Vercel Hobby takes at most twelve in a deployment. /api/status, /api/sync, /api/memories and
// /api/connections share one,
// app/api/sources.ts, through vercel.json's rewrites; a new route folds into a function in the
// same way rather than adding one.
afterEach(() => {
  vi.unstubAllEnvs();
  vi.restoreAllMocks();
});
const app = (...path: string[]) => resolve(process.cwd(), ...path);
// Vercel serves no function from a file whose name starts with an underscore (a shared helper).
const functions = readdirSync(app("api")).filter(
  (n) => /\.[cm]?[jt]s$/.test(n) && !n.startsWith("_"),
);
const recipe = JSON.parse(readFileSync(app("vercel.json"), "utf8")) as {
  rewrites?: { source: string; destination: string }[];
  functions?: Record<string, unknown>;
};

it("deploys at most twelve functions", () => {
  expect(functions.length).toBeGreaterThan(0);
  expect(functions.length).toBeLessThanOrEqual(12);
});

it("reaches every route of the app's server, by its own function or a rewrite to one", () => {
  const rewrites = new Map(
    (recipe.rewrites ?? []).map((r) => [r.source, r.destination]),
  );
  const own = new Set(
    functions.map((n) => `/api/${n.replace(/\.[^.]+$/, "")}`),
  );
  for (const path of Object.keys(routes)) {
    // A hosted front end has no sessions (docs/security.md, Signing in): /api/viewer,
    // /api/members and /api/vault (locked things) are the Node server's own.
    if (path === "/api/viewer" || path === "/api/members" || path === "/api/vault") continue;
    // Dashboard sharing needs the household's own share container behind Cloudflare Access, so a hosted front end
    // doesn't offer it (server/sharing.ts): /api/sharing is the Node server's own.
    if (path === "/api/sharing") continue;
    const target = rewrites.get(path)?.split("?")[0];
    expect(own.has(path) !== Boolean(target), path).toBe(true);
    if (target) expect(own.has(target), `${path} -> ${target}`).toBe(true);
  }
  // Every rewrite lands on a function, and every function vercel.json configures exists.
  for (const target of rewrites.values())
    expect(own.has(target.split("?")[0]), target).toBe(true);
  for (const name of Object.keys(recipe.functions ?? {}))
    expect(functions, name).toContain(name.replace(/^api\//, ""));
});

const ask = (url: string, init: RequestInit = {}) =>
  new Request(`http://rhythm.example.invalid${url}`, init);
const read = async (answer: Promise<Response> | Response) => {
  const response = await answer;
  return { status: response.status, body: await response.json() };
};

it("answers /api/status, /api/sync, /api/memories and /api/connections through the rewrite as their own routes do", async () => {
  // Demo mode first, then a live engine; each path's answer is the same by either way in.
  const pairs: [string, string, RequestInit?][] = [
    ["/api/status", "/api/sources?route=status"],
    ["/api/sync", "/api/sources?route=sync"],
    [
      "/api/sync",
      "/api/sources?route=sync",
      {
        method: "POST",
        headers: { "content-type": "application/json" },
        body: JSON.stringify({ adapter: "drive" }),
      },
    ],
    ["/api/status", "/api/sources?route=status", { method: "POST" }],
    // The Memories view (SB-P3-12): its availability and one op, folded into the same function.
    ["/api/memories", "/api/sources?route=memories"],
    [
      "/api/memories",
      "/api/sources?route=memories",
      {
        method: "POST",
        headers: { "content-type": "application/json" },
        body: JSON.stringify({ op: "list" }),
      },
    ],
    // Connections in Sources & settings: the list and one change, folded into the same function.
    ["/api/connections", "/api/sources?route=connections"],
    [
      "/api/connections",
      "/api/sources?route=connections",
      {
        method: "POST",
        headers: { "content-type": "application/json" },
        body: JSON.stringify({
          op: "check",
          connection: "00000000-0000-4000-8000-0000000000c1",
        }),
      },
    ],
  ];
  const handler = (init?: RequestInit) =>
    init?.method === "POST" ? POST : GET;
  for (const live of [false, true]) {
    if (live) {
      withEngine();
      vi.mocked(fetch).mockImplementation(async () =>
        rpc({ version: "0.0.0-test", schema: 1, models: [], adapters: [] }),
      );
    }
    for (const [path, rewritten, init] of pairs) {
      const direct = await read(routes[path](ask(path, init)));
      // The function as Vercel runs it: the rewritten URL, or the path the browser asked for.
      expect(
        await read(handler(init)(ask(rewritten, init))),
        rewritten,
      ).toEqual(direct);
      expect(await read(handler(init)(ask(path, init))), path).toEqual(direct);
    }
  }
  expect((await read(GET(ask("/api/sources")))).status).toBe(404);
  expect((await read(GET(ask("/api/sources?route=graph")))).status).toBe(404);
  expect(
    (
      await read(
        OPTIONS(ask("/api/sources?route=status", { method: "OPTIONS" })),
      )
    ).status,
  ).toBe(
    (
      await read(
        routes["/api/status"](ask("/api/status", { method: "OPTIONS" })),
      )
    ).status,
  );
});

// A hosted front end has no sessions (docs/security.md, Signing in): with app.viewers: required each
// function answers 401 {signIn: true} without asking the engine, as the Node server does a request
// with no session; with settings it can't read, 503. /api/health names no record and still answers.
it("answers 401 from every hosted function but health while sign-in is required, and 503 when settings can't be read", async () => {
  const dir = withEngine({ extra: "app:\n  viewers: required" });
  const calls = vi.mocked(fetch).mock.calls.length;
  const methods = ["GET", "POST", "OPTIONS"] as const;
  type Function = Partial<
    Record<
      (typeof methods)[number],
      (request: Request) => Promise<Response> | Response
    >
  >;
  const hosted = await Promise.all(
    functions.map(async (n) => {
      const name = n.replace(/\.[^.]+$/, "");
      return [name, (await import(`../api/${name}.ts`)) as Function] as const;
    }),
  );
  const answers = async () => {
    const seen: [string, string, number][] = [];
    for (const [name, exported] of hosted)
      for (const method of methods) {
        const handler = exported[method];
        if (!handler || name === "health") continue;
        const response = await handler(
          ask(`/api/${name}`, {
            method,
            headers: {
              "content-type": "application/json",
              Cookie: "rhythm-viewer=v1.1.x.y",
            },
            ...(method === "POST" ? { body: "{}" } : {}),
          }),
        );
        seen.push([name, method, response.status]);
      }
    return seen;
  };
  const required = await answers();
  expect(required.length).toBeGreaterThan(20);
  for (const [name, method, status] of required)
    expect([name, method, status]).toEqual([name, method, 401]);
  expect(vi.mocked(fetch).mock.calls.length).toBe(calls);
  const health = hosted.find(([name]) => name === "health")?.[1].GET;
  expect(health).toBeDefined();
  expect((await health!(ask("/api/health"))).status).not.toBe(401);
  writeFileSync(join(dir, "rhythm.yaml"), "version: 1\napp:\n  viewers: [\n");
  const { resetSettings } = await import("../server/config");
  resetSettings();
  const before = vi.mocked(fetch).mock.calls.length;
  for (const [name, method, status] of await answers())
    expect([name, method, status]).toEqual([name, method, 503]);
  expect(vi.mocked(fetch).mock.calls.length).toBe(before);
});
