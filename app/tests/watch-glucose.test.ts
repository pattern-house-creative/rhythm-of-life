import { createServer } from "node:http";
import type { AddressInfo } from "node:net";
import { GET } from "../api/sources";
import { createAppServer } from "../server/node";
import { createHash, randomBytes } from "node:crypto";
import { expect, it, vi } from "vitest";
import { appToken, called, rpc, withEngine } from "./engine";
import {
  handleWatchGlucose,
  handleWatchGlucoseNow,
} from "../server/watchGlucose";

it("authenticates the read, matches the synthetic CGM source and never re-dates it on a later fetch", async () => {
  withEngine();
  const key = randomBytes(32).toString("base64url");
  vi.stubEnv(
    "RHYTHM_WATCH_GLUCOSE_SHA256",
    createHash("sha256").update(key).digest("hex"),
  );
  vi.stubEnv("RHYTHM_WATCH_SUBJECT", "alex");
  const url = "https://watch.example.invalid/api/watch/glucose";
  const req = new Request(url, { headers: { authorization: "Bearer " + key } });
  const now = Date.parse("2026-03-01T10:00:00Z");
  const at = new Date(now - 60_000).toISOString();
  const iso = (n: number) => new Date(n).toISOString();
  const row = {
    subject_id: "alex",
    provider: "carelink",
    metric: "glucose",
    source_kind: "carelink-live-day",
    unit: "mg/dL",
    value: 144,
    resource_id: "fixture",
    sample_key: "fiction",
    quality: "time_basis=explicit-offset",
    observed_at: at,
    total_samples: 1,
    source_updated_at: null,
    local_date: "2026-03-01",
  };
  let rows: unknown[] = [row];
  const read = vi.fn<typeof fetch>(async (_, init) => {
    const call = called(init);
    expect(call.arguments).toEqual({ subject: "alex" });
    expect(new Headers(init?.headers).get("authorization")).not.toContain(key);
    return rpc(
      call.name === "app_latest_glucose"
        ? { selection: "latest", subject: "alex", complete: true, rows }
        : {
            selection: "history",
            subject: "alex",
            complete: true,
            today: "2026-03-01",
            start: iso(now - 86400000),
            end: iso(now),
            lastSyncedAt: null,
            rows: [
              {
                ...row,
                value: 104,
                observed_at: iso(Date.parse(at) - 1200000),
              },
              row,
            ],
          },
    );
  });
  expect((await handleWatchGlucose(new Request(url), read)).status).toBe(401);
  expect(
    (
      await handleWatchGlucose(
        new Request(url + "?subject=other", { headers: req.headers }),
        read,
      )
    ).status,
  ).toBe(400);
  expect(read).not.toHaveBeenCalled();
  expect(
    (
      await GET(
        new Request(
          "https://watch.example.invalid/api/sources?route=watch/glucose",
        ),
      )
    ).status,
  ).toBe(401);
  const first = await (await handleWatchGlucose(req, read, () => now)).json();
  expect(first).toEqual({
    source: "available",
    mgdl: 144,
    observed: Date.parse(at) / 1000,
    trend: "up",
    arrows: 2,
  });
  expect(
    await (await handleWatchGlucose(req, read, () => now + 3600000)).json(),
  ).toEqual({ ...first, trend: null, arrows: 0 });
  rows = [
    { ...row, value: 40, quality: "time_basis=explicit-offset;comparison=<" },
  ];
  expect(
    await (await handleWatchGlucose(req, read, () => now)).json(),
  ).toMatchObject({ mgdl: 40, limit: "<", arrows: 0 });
  expect(
    (
      await handleWatchGlucose(
        req,
        vi.fn().mockResolvedValue(new Response(null, { status: 403 })),
      )
    ).status,
  ).toBe(403);
  for (const invalid of [
    [],
    [{ ...row, observed_at: "invalid" }],
    [{ ...row, quality: "comparison=<" }],
    [{ ...row, observed_at: iso(now + 1000) }],
    [{ ...row, subject_id: "sam" }],
  ]) {
    rows = invalid;
    expect(
      await (await handleWatchGlucose(req, read, () => now)).json(),
    ).toEqual({ source: "missing" });
  }
  expect(
    (await handleWatchGlucose(req, vi.fn().mockRejectedValue(Error("offline"))))
      .status,
  ).toBe(503);
});

it("serves the private phone relay route through the Node HTTP entry point and its authenticated engine client", async () => {
  vi.unstubAllGlobals();
  const observed = new Date(Date.now() - 5 * 60_000).toISOString();
  const engine = createServer(async (req, res) => {
    if (req.headers.authorization !== "Bearer " + appToken) {
      res.writeHead(401).end();
      return;
    }
    let body = "";
    for await (const chunk of req) body += chunk;
    const call = JSON.parse(body).params;
    const answer = rpc(
      call.name === "app_latest_glucose" && call.arguments.subject === "alex"
        ? {
            selection: "latest",
            complete: true,
            subject: "alex",
            rows: [
              {
                subject_id: "alex",
                provider: "carelink",
                metric: "glucose",
                source_kind: "carelink-live-day",
                unit: "mg/dL",
                value: 116,
                resource_id: "synthetic",
                sample_key: "one",
                quality: "time_basis=explicit-offset",
                observed_at: observed,
                total_samples: 1,
              },
            ],
          }
        : {},
    );
    res
      .writeHead(200, { "content-type": "application/json" })
      .end(await answer.text());
  });
  const app = createAppServer(process.cwd());
  try {
    await new Promise<void>((done) => engine.listen(0, "127.0.0.1", done));
    withEngine({
      url: "http://127.0.0.1:" + (engine.address() as AddressInfo).port,
    });
    const key = randomBytes(32).toString("base64url");
    vi.stubEnv(
      "RHYTHM_WATCH_GLUCOSE_SHA256",
      createHash("sha256").update(key).digest("hex"),
    );
    vi.stubEnv("RHYTHM_WATCH_SUBJECT", "alex");
    await new Promise<void>((done) => app.listen(0, "127.0.0.1", done));
    const url =
      "http://127.0.0.1:" +
      (app.address() as AddressInfo).port +
      "/api/watch/glucose";
    const headers = { "x-forwarded-proto": "https" };
    expect((await fetch(url, { headers })).status).toBe(401);
    const reply = await fetch(url, {
      headers: { ...headers, authorization: "Bearer " + key },
    });
    expect(reply.status).toBe(200);
    expect(reply.headers.get("cache-control")).toContain("no-store");
    expect(await reply.json()).toMatchObject({
      mgdl: 116,
      observed: Math.floor(Date.parse(observed) / 1000),
    });
    const widgetKey = randomBytes(32).toString("base64url");
    vi.stubEnv(
      "RHYTHM_WATCH_GLUCOSE_NOW_SHA256",
      createHash("sha256").update(widgetKey).digest("hex"),
    );
    const widgetHeaders = { ...headers, authorization: "Bearer " + widgetKey };
    expect(
      (
        await fetch(url + "-now", {
          headers: { ...headers, authorization: "Bearer " + key },
        })
      ).status,
    ).toBe(401);
    expect((await fetch(url, { headers: widgetHeaders })).status).toBe(401);
    const widget = await fetch(url + "-now", { headers: widgetHeaders });
    expect(widget.status).toBe(200);
    expect(widget.headers.get("cache-control")).toContain("no-store");
    expect(await widget.json()).toEqual({
      source: "available",
      mgdl: 116,
      observed: Math.floor(Date.parse(observed) / 1000),
      trend: null,
      arrows: 0,
    });
  } finally {
    app.closeAllConnections();
    engine.closeAllConnections();
    app.close();
    engine.close();
  }
});

it("projects a bounded same-source chart with original times and fails closed on denial", async () => {
  withEngine();
  const key = randomBytes(32).toString("base64url");
  vi.stubEnv(
    "RHYTHM_WATCH_GLUCOSE_NOW_SHA256",
    createHash("sha256").update(key).digest("hex"),
  );
  vi.stubEnv("RHYTHM_WATCH_SUBJECT", "alex");
  const url = "https://watch.example.invalid/api/watch/glucose-now";
  const req = new Request(url, { headers: { authorization: "Bearer " + key } });
  const now = Date.parse("2026-03-01T10:00:00Z"),
    at = now - 60000;
  const iso = (time: number) => new Date(time).toISOString();
  const row = {
    subject_id: "alex",
    provider: "cgm",
    source_kind: "sensor-live",
    metric: "glucose",
    unit: "mg/dL",
    value: 145,
    quality: "time_basis=explicit-offset",
    resource_id: "fiction",
    sample_key: "fixture",
    local_date: "2026-03-01",
    observed_at: iso(at),
    source_updated_at: null,
    total_samples: 1,
  };
  const samples = Array.from({ length: 14 }, (_, index) => ({
    ...row,
    value: row.value - 5 * index,
    observed_at: iso(at - index * 300000),
  }));
  const h = {
    selection: "history",
    complete: true,
    subject: "alex",
    today: row.local_date,
    start: iso(now - 86400000),
    end: iso(now),
    lastSyncedAt: null,
    rows: [
      ...samples,
      { ...row, provider: "other", value: 300 },
      { ...row, observed_at: iso(at + 1000), value: 300 },
      {
        ...row,
        quality: "time_basis=explicit-offset;comparison=>",
        value: 400,
      },
      { ...row, demo: true, value: 300 },
    ],
  };
  let history = () => rpc(h);
  const read = vi.fn<typeof fetch>(async (_, init) => {
    const call = called(init);
    expect(call.arguments).toEqual({ subject: "alex" });
    return call.name === "app_latest_glucose"
      ? rpc({
          selection: "latest",
          complete: true,
          subject: "alex",
          rows: [row],
        })
      : history();
  });
  const project = () => handleWatchGlucoseNow(req, read, () => now);
  for (const path of ["glucose", "daily", "training"]) {
    expect(
      (
        await GET(
          new Request(url.replace("glucose-now", path), {
            headers: req.headers,
          }),
        )
      ).status,
    ).toBe(401);
  }
  expect(
    (
      await GET(
        new Request(
          url.replace("watch/glucose-now", "sources?route=watch/glucose-now"),
        ),
      )
    ).status,
  ).toBe(401);
  expect(
    (
      await handleWatchGlucoseNow(
        new Request(url + "?subject=sam", { headers: req.headers }),
        read,
      )
    ).status,
  ).toBe(400);
  expect(read).not.toHaveBeenCalled();
  const full = await (await project()).text();
  const onlyLatest = {
    source: "available",
    mgdl: row.value,
    observed: at / 1000,
    trend: null,
    arrows: 0,
  };
  expect(JSON.parse(full)).toEqual({
    ...onlyLatest,
    trend: "up",
    arrows: 1,
    chart: samples
      .slice(0, 13)
      .reverse()
      .map((r) => [Date.parse(r.observed_at) / 1000, r.value]),
  });
  expect(Buffer.byteLength(full)).toBe(307);
  expect(read.mock.calls.map(([, init]) => called(init).name)).toEqual([
    "app_latest_glucose",
    "app_recent_glucose",
  ]);
  const later = now + 21 * 60000;
  history = () => rpc({ ...h, start: iso(later - 86400000), end: iso(later) });
  const replay = await (
    await handleWatchGlucoseNow(req, read, () => later)
  ).json();
  expect(replay).toEqual({ ...onlyLatest, chart: JSON.parse(full).chart });
  expect(
    await (await handleWatchGlucoseNow(req, read, () => at + 3600000)).json(),
  ).toEqual(onlyLatest);
  for (const invalid of [
    { ...h, complete: false },
    { ...h, subject: "sam" },
    { ...h, demo: true },
    { ...h, rows: [] },
    { ...h, rows: samples.map((r) => ({ ...r, provider: "different" })) },
    { ...h, rows: samples.map((r) => ({ ...r, subject_id: "sam" })) },
    { ...h, rows: samples.map((r) => ({ ...r, source_kind: "cgm-archive" })) },
    { ...h, rows: samples.map((r) => ({ ...r, quality: "unknown" })) },
    { ...h, rows: samples.map((r) => ({ ...r, value: r.value + 1 })) },
  ]) {
    history = () => rpc(invalid);
    expect(await (await project()).json()).toEqual(onlyLatest);
  }
  history = () => new Response(null, { status: 503 });
  expect(await (await project()).json()).toEqual(onlyLatest);
  history = () => new Response(null, { status: 403 });
  expect((await project()).status).toBe(403);
  vi.stubEnv("RHYTHM_WATCH_SUBJECT", "unknown");
  expect((await project()).status).toBe(403);
});
