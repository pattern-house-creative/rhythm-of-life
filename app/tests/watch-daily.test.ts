import { createHash, randomBytes } from "node:crypto";
import { readFileSync } from "node:fs";
import { expect, it, vi } from "vitest";
import { GET } from "../api/sources";
import { handleWatchDaily } from "../server/watchDaily";
import { watchDay } from "../server/watchDay";
import { called, rpc, withEngine } from "./engine";

it("projects today's visible insight in the install zone, clears an older day and reports an outage", async () => {
  withEngine({ timezone: "America/New_York" });
  const key = randomBytes(32).toString("base64url");
  vi.stubEnv(
    "RHYTHM_WATCH_DAILY_SHA256",
    createHash("sha256").update(key).digest("hex"),
  );
  const url = "https://watch.example.invalid/api/watch/daily";
  const req = new Request(url, { headers: { authorization: "Bearer " + key } });
  const fixture = JSON.parse(
    readFileSync("../contracts/fixtures/app_insights.example.json", "utf8"),
  );
  const insight = {
    ...fixture.insights[0],
    title: "Synthetic focus",
    generatedAt: "2026-10-28T23:30:00Z",
  };
  const read = vi.fn<typeof fetch>(async (_, init) => {
    expect(called(init)).toEqual({
      name: "app_insights",
      arguments: { limit: 50 },
    });
    return rpc({ insights: [insight] });
  });
  expect((await handleWatchDaily(new Request(url), read)).status).toBe(401);
  expect(read).not.toHaveBeenCalled();
  expect(
    (
      await GET(
        new Request(
          "https://watch.example.invalid/api/sources?route=watch/daily",
        ),
      )
    ).status,
  ).toBe(401);
  expect(
    (
      await handleWatchDaily(
        req,
        vi.fn().mockResolvedValue(new Response(null, { status: 403 })),
      )
    ).status,
  ).toBe(403);
  const load = async (date: string) =>
    (await handleWatchDaily(req, read, () => Date.parse(date))).json();
  const today = await load("2026-10-29T03:59:59Z");
  expect(today).toMatchObject({
    title: "Synthetic focus",
    day: "2026-10-28",
    asOf: Date.parse(insight.generatedAt) / 1000,
    expires: Date.parse("2026-10-29T04:00:00Z") / 1000,
  });
  expect(today).not.toHaveProperty("sources");
  expect(await load("2026-10-29T04:00:00Z")).toMatchObject({
    title: "No insight today",
  });
  expect(
    (await handleWatchDaily(req, vi.fn().mockRejectedValue(Error("offline"))))
      .status,
  ).toBe(503);
  expect(
    watchDay(Date.parse("2026-11-01T04:00:00Z"), "America/New_York").expires,
  ).toBe(Date.parse("2026-11-02T05:00:00Z") / 1000);
});
