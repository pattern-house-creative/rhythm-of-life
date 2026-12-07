import { createHash, randomBytes } from "node:crypto";
import { readFileSync } from "node:fs";
import { expect, it, vi } from "vitest";
import { GET as hostedSources } from "../api/sources";
import { enrolWatch } from "../server/enrolWatch";
import { routes } from "../server/routes";
import { cookieValue, maxAgeSeconds, newSession } from "../server/viewerScope";
import { watchSetting } from "../server/watchSession";
import { allAppTools, appToken, called, rpc, withEngine } from "./engine";

const digest = (key: string) => createHash("sha256").update(key).digest("hex");
const invite = "Code for the screen watch-daily: ABCD-EFGH-JKMN";
const start = () =>
  withEngine({
    timezone: "UTC",
    extra: "app:\n  viewers: required\nmemory:\n  scopes: on",
    tools: [...allAppTools, "app_viewer"],
  });
const request = (path: string, key = "", extra: Record<string, string> = {}) =>
  new Request(`https://watch.example.invalid${path}`, {
    headers: { ...(key ? { authorization: "Bearer " + key } : {}), ...extra },
  });

it("uses the installed key only for its verified Household screen and denies its next read after revocation", async () => {
  start();
  const key = randomBytes(32).toString("base64url");
  vi.stubEnv("RHYTHM_WATCH_DAILY_SHA256", digest(key));
  const fixture = JSON.parse(
    readFileSync("../contracts/fixtures/app_insights.example.json", "utf8"),
  );
  const family = {
    ...fixture.insights[0],
    title: "Synthetic household focus",
    generatedAt: new Date().toISOString(),
  };
  let credential = "";
  let active = true;
  let identity = {
    person: null as string | null,
    screen: "watch-daily",
    admin: false,
  };
  const scopes: string[] = [];
  vi.mocked(fetch).mockImplementation(async (_, init) => {
    const { name, arguments: args } = called(init);
    const auth = new Headers(init?.headers).get("authorization");
    if (
      name === "app_viewer" &&
      args.op === "enrol" &&
      auth === "Bearer " + appToken
    ) {
      credential = args.credential;
      return rpc({ person: null, screen: "watch-daily" });
    }
    if (!active || !credential || auth !== "Bearer " + credential)
      return new Response(null, { status: 401 });
    scopes.push(name);
    if (name === "app_viewer" && args.op === "whoami") return rpc(identity);
    if (name === "app_insights") return rpc({ insights: [family] });
    throw new Error("Unexpected fixture call");
  });
  const assignment = await enrolWatch("daily", invite);
  const [setting, enrollment] = assignment.split("=");
  expect(setting).toBe("RHYTHM_WATCH_DAILY_ENROLLMENT");
  expect(assignment).not.toContain(credential);
  expect(credential).not.toBe(key);
  vi.stubEnv(setting, enrollment);
  const path = "/api/watch/daily";
  const read = (headers?: Record<string, string>) =>
    routes[path](request(path, key, headers));
  const adultCookie =
    "__Host-rhythm-viewer=" + cookieValue(appToken, newSession());
  const result = await read({ cookie: adultCookie, "X-Rhythm-Person": "sam" });
  expect(result.status).toBe(200);
  expect(await result.json()).toMatchObject({
    title: family.title,
    detail: family.summary,
  });
  expect(result.headers.get("cache-control")).toContain("no-store");
  expect(scopes).toEqual(["app_viewer", "app_insights"]);
  for (const wrong of [
    { person: "alex", screen: "watch-daily", admin: false },
    { person: null, screen: "watch-training", admin: false },
    { person: null, screen: "watch-daily", admin: true },
  ]) {
    identity = wrong;
    expect((await read()).status).toBe(403);
  }
  expect(scopes.filter((tool) => tool === "app_insights")).toHaveLength(1);
  active = false;
  const revoked = await read({ cookie: adultCookie });
  expect(revoked.status).toBe(403);
  expect(await revoked.json()).toEqual({});
  const calls = vi.mocked(fetch).mock.calls.length;
  for (const other of Object.keys(routes).filter(
    (p) => ![path, "/api/viewer", "/api/health"].includes(p),
  ))
    expect([other, (await routes[other](request(other, key))).status]).toEqual([
      other,
      401,
    ]);
  expect(
    (await hostedSources(request("/api/sources?route=watch/daily", key)))
      .status,
  ).toBe(401);
  expect(
    (await routes[path](request(path, "", { cookie: adultCookie }))).status,
  ).toBe(401);
  for (const invalid of [
    "",
    "malformed",
    `${Math.floor(Date.now() / 1000) - maxAgeSeconds}.${enrollment.split(".")[1]}`,
  ]) {
    vi.stubEnv(setting, invalid);
    expect((await read()).status).toBe(403);
  }
  expect(vi.mocked(fetch).mock.calls).toHaveLength(calls);
});

it.each(["glucose", "glucose-now"] as const)(
  "binds %s to its unique key and fixed subject",
  async (feature) => {
    start();
    const key = randomBytes(32).toString("base64url");
    vi.stubEnv(watchSetting(feature, "SHA256"), digest(key));
    vi.stubEnv("RHYTHM_WATCH_SUBJECT", "alex");
    let credential = "";
    const seen: string[] = [];
    vi.mocked(fetch).mockImplementation(async (_, init) => {
      const { name, arguments: args } = called(init);
      if (name === "app_viewer" && args.op === "enrol") {
        credential = args.credential;
        return rpc({ person: null, screen: `watch-${feature}` });
      }
      if (
        new Headers(init?.headers).get("authorization") !==
        "Bearer " + credential
      )
        return new Response(null, { status: 401 });
      seen.push(name);
      if (name === "app_viewer")
        return rpc({ person: null, screen: `watch-${feature}`, admin: false });
      expect(args).toEqual({ subject: "alex" });
      return rpc({
        subject: "alex",
        complete: true,
        selection: "latest",
        rows: [],
      });
    });
    const enrollment = (
      await enrolWatch(feature, invite.replace("daily", feature))
    ).split("=")[1];
    vi.stubEnv(watchSetting(feature, "ENROLLMENT"), enrollment);
    const path = "/api/watch/" + feature;
    const read = () => routes[path](request(path, key));
    expect(await (await read()).json()).toEqual({ source: "missing" });
    vi.stubEnv("RHYTHM_WATCH_SUBJECT", "sam");
    expect((await read()).status).toBe(403);
    vi.stubEnv("RHYTHM_WATCH_SUBJECT", "alex");
    vi.stubEnv("RHYTHM_WATCH_TRAINING_SHA256", digest(key));
    expect((await read()).status).toBe(403);
    expect(seen).toEqual(["app_viewer", "app_latest_glucose"]);
  },
);

it("keeps both training reads on the enrolled screen and drops the plan when Garmin denies access", async () => {
  start();
  const key = randomBytes(32).toString("base64url");
  const id = "6d3c2a10-0000-4000-8000-00000000d001";
  vi.stubEnv("RHYTHM_WATCH_TRAINING_SHA256", digest(key));
  vi.stubEnv("RHYTHM_WATCH_TRAINING_DASHBOARD", id);
  vi.stubEnv("RHYTHM_WATCH_SUBJECT", "alex");
  let credential = "",
    denied = false;
  const now = new Date().toISOString();
  const day = now.slice(0, 10);
  const plan = {
    kind: "contents",
    status: "ok",
    format: "markdown",
    truncated: false,
    asOf: now,
    title: "Fixture",
    star: { graphId: "notes:synthetic-plan", title: "Fixture" },
    text: `| Date | Session | Distance |\n| --- | --- | --- |\n| ${day} | Run | 5 km |`,
  };
  const reads: string[] = [];
  vi.mocked(fetch).mockImplementation(async (_, init) => {
    const { name, arguments: args } = called(init);
    if (name === "app_viewer" && args.op === "enrol") {
      credential = args.credential;
      return rpc({ person: null, screen: "watch-training" });
    }
    if (
      new Headers(init?.headers).get("authorization") !==
      "Bearer " + credential
    )
      return new Response(null, { status: 401 });
    if (name === "app_viewer")
      return rpc({ person: null, screen: "watch-training", admin: false });
    reads.push(name);
    if (name === "app_dashboards") {
      expect(args).toEqual({ id, data: true });
      return rpc({ asOf: now, dashboard: { id, version: 1 }, feeds: { plan } });
    }
    expect(args).toEqual({ subject: "alex" });
    return denied
      ? new Response(null, { status: 403 })
      : rpc({ subject: "alex", today: day });
  });
  const assignment = await enrolWatch(
    "training",
    invite.replace("daily", "training"),
  );
  vi.stubEnv("RHYTHM_WATCH_TRAINING_ENROLLMENT", assignment.split("=")[1]);
  const path = "/api/watch/training";
  const read = () => routes[path](request(path, key));
  expect(await (await read()).json()).toMatchObject({
    title: "Plan: 5 km Run",
  });
  expect(reads.sort()).toEqual(["app_dashboards", "app_garmin_summary"]);
  denied = true;
  const rejected = await read();
  expect(rejected.status).toBe(403);
  expect(await rejected.json()).toEqual({});
  vi.stubEnv("RHYTHM_WATCH_TRAINING_DASHBOARD", id.replace("d001", "d002"));
  expect((await read()).status).toBe(403);
});

it("refuses mismatched invitations and ends a mislabeled person's enrollment", async () => {
  start();
  vi.stubEnv(
    "RHYTHM_WATCH_DAILY_SHA256",
    digest(randomBytes(32).toString("base64url")),
  );
  await expect(
    enrolWatch("daily", invite.replace("watch-daily", "kitchen")),
  ).rejects.toThrow();
  expect(fetch).not.toHaveBeenCalled();
  vi.mocked(fetch)
    .mockResolvedValueOnce(rpc({ person: "sam", screen: null }))
    .mockResolvedValueOnce(rpc({ ended: true }));
  await expect(enrolWatch("daily", invite)).rejects.toThrow("did not enroll");
  const [opened, ended] = vi.mocked(fetch).mock.calls;
  expect(called(ended[1])).toEqual({
    name: "app_viewer",
    arguments: { op: "end" },
  });
  expect(new Headers(ended[1]?.headers).get("authorization")).toBe(
    "Bearer " + called(opened[1]).arguments.credential,
  );
});

it("keeps optional sign-in watch reads disabled and denies an engine that cannot verify a screen", async () => {
  const path = "/api/watch/daily";
  const key = randomBytes(32).toString("base64url");
  const fresh = newSession();
  vi.stubEnv("RHYTHM_WATCH_DAILY_SHA256", digest(key));
  vi.stubEnv(
    "RHYTHM_WATCH_DAILY_ENROLLMENT",
    `${fresh.issued}.${fresh.handle}`,
  );
  withEngine({ extra: "app:\n  viewers: on" });
  expect((await routes[path](request(path, key))).status).toBe(503);
  withEngine({ extra: "app:\n  viewers: required", tools: allAppTools });
  expect((await routes[path](request(path, key))).status).toBe(403);
  expect(fetch).not.toHaveBeenCalled();
});
