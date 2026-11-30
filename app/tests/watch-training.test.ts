import { createHash, randomBytes } from "node:crypto";
import { readFileSync } from "node:fs";
import { expect, it, vi } from "vitest";
import { GET } from "../api/sources";
import { handleWatchTraining } from "../server/watchTraining";
import { sessionOn } from "../server/watchTrainingPlan";
import { called, rpc, withEngine } from "./engine";

const weekly = [
  "| Day | Workouts | Purpose / ordering |",
  "| --- | --- | --- |",
  "| Mon | Swim 750 yd | Technique |",
  "| Tue | Rest | Recovery |",
  "",
  "| Wk | Dates | Swim total |",
  "| --- | --- | --- |",
  "| 1 | Dec 28–Jan 3 | 3000 yd |",
  "| 2 | Jan 4–Jan 10 | 3100 yd |",
  "",
  "# Race week (Jan 4–10, 2038)",
  "| Day | Plan |",
  "| --- | --- |",
  "| Mon Jan 4 | Rest |",
].join("\n");

it("selects a dated session, explicit rest and calendar override without treating weekly distances as a daily goal", () => {
  const name = "Example plan 2037–2038";
  expect(sessionOn(weekly, name, "2037-12-28")).toBe("Swim 750 yd");
  expect(sessionOn(weekly, name, "2037-12-29")).toBe("Rest");
  expect(sessionOn(weekly, name, "2038-01-04")).toBe("Rest");
  expect(sessionOn(weekly, name, "2039-01-04")).toBeNull();
  expect(() => sessionOn("Unreadable", name, "2037-12-28")).toThrow();
});

it("reads the selected dashboard and Garmin owner; keeps plan, real recorded activity and measured recovery separate", async () => {
  withEngine();
  const key = randomBytes(32).toString("base64url");
  const id = "6d3c2a10-0000-4000-8000-00000000d001";
  vi.stubEnv(
    "RHYTHM_WATCH_TRAINING_SHA256",
    createHash("sha256").update(key).digest("hex"),
  );
  vi.stubEnv("RHYTHM_WATCH_TRAINING_DASHBOARD", id);
  vi.stubEnv("RHYTHM_WATCH_SUBJECT", "alex");
  const url = "https://watch.example.invalid/api/watch/training";
  const req = new Request(url, { headers: { authorization: "Bearer " + key } });
  const now = "2026-10-28T12:00:00Z";
  const plan = {
    kind: "contents",
    status: "ok",
    format: "markdown",
    truncated: false,
    asOf: now,
    title: "Fixture",
    star: { graphId: "notes:synthetic-plan", title: "Fixture" },
    text: "| Date | Session | Distance |\n| --- | --- | --- |\n| 2026-10-28 | Run | 5 km |",
  };
  const garmin = JSON.parse(
    readFileSync(
      "../contracts/fixtures/app_garmin_summary.example.json",
      "utf8",
    ),
  );
  let garminUp = true,
    planUp = true;
  const read = vi.fn<typeof fetch>(async (_, init) => {
    const call = called(init);
    if (call.name === "app_dashboards") {
      expect(call.arguments).toEqual({ id, data: true });
      if (!planUp) throw Error("offline");
      return rpc({ asOf: now, dashboard: { id, version: 1 }, feeds: { plan } });
    }
    expect(call).toEqual({
      name: "app_garmin_summary",
      arguments: { subject: "alex" },
    });
    if (!garminUp) throw Error("offline");
    return rpc(garmin);
  });
  expect((await handleWatchTraining(new Request(url), read)).status).toBe(401);
  expect(read).not.toHaveBeenCalled();
  expect(
    (
      await GET(
        new Request(
          "https://watch.example.invalid/api/sources?route=watch/training",
        ),
      )
    ).status,
  ).toBe(401);
  expect(
    (
      await handleWatchTraining(
        req,
        vi
          .fn()
          .mockImplementation(async () => new Response(null, { status: 403 })),
      )
    ).status,
  ).toBe(403);
  const load = () => handleWatchTraining(req, read, () => Date.parse(now));
  const before = await (await load()).json();
  expect(before).toMatchObject({
    title: "Plan: 5 km Run",
    detail: "None logged",
  });
  const row = garmin.rows.find(
    (r: { metric: string }) => r.metric === "activity_distance",
  );
  row.local_date = "2026-10-28";
  row.observed_at = "2026-10-28T09:00:00Z";
  for (const activity of garmin.rows.filter(
    (r: { resource_id: string }) => r.resource_id === row.resource_id,
  )) {
    activity.local_date = row.local_date;
    activity.observed_at = row.observed_at;
  }
  const heart = garmin.rows.find(
    (r: { metric: string }) => r.metric === "resting_heart_rate",
  );
  heart.value = 60;
  garmin.lastSyncedAt = "2026-10-28T09:30:00Z";
  const after = await (await load()).json();
  expect(after).toMatchObject({
    title: before.title,
    detail: "Logged: Run 5.00 km",
    recovery: "Resting HR 60 bpm",
  });
  expect(after.sync).toContain("09:30");
  garmin.subject = "sam";
  expect(await (await load()).json()).toMatchObject({
    title: before.title,
    detail: "Garmin unavailable",
    recovery: "",
  });
  garminUp = false;
  expect(await (await load()).json()).toMatchObject({
    title: before.title,
    detail: "Garmin unavailable",
  });
  planUp = false;
  expect((await load()).status).toBe(503);
});
