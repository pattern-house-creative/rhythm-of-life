import { expect, it } from "vitest";
import { waitFor } from "@testing-library/react";
import { earlyDashboardReads } from "../src/earlyDashboardReads";
import { household, page } from "./handHousehold";

it("asks for a dashboard's version at once and that version's data as soon as it answers, and hands each over once", async () => {
  const { session, asked, answer } = household();
  const early = earlyDashboardReads(session, page.id, true);
  expect(asked).toEqual([`version ${page.id} latest`]);
  await answer(`version ${page.id} latest`);
  // The data read names the version, as the page's own read does, so the launcher's read ahead of it matches.
  await waitFor(() =>
    expect(asked).toEqual([
      `version ${page.id} latest`,
      `data ${page.id} ${page.version} preview`,
    ]),
  );
  await answer(`data ${page.id} ${page.version} preview`);
  const version = await early.session.dashboard!(page.id);
  expect(version?.version).toBe(page.version);
  const data = await early.session.dashboardData!(
    page.id,
    page.version,
    undefined,
    true,
  );
  expect(data?.dashboard).toEqual({ id: page.id, version: page.version });
  expect(asked).toHaveLength(2);
  // A second read, a refresh, goes to the household again.
  void early.session.dashboard!(page.id);
  void early.session.dashboardData!(page.id, page.version, undefined, true);
  expect(asked.slice(2)).toEqual([
    `version ${page.id} latest`,
    `data ${page.id} ${page.version} preview`,
  ]);
});

it("never answers another size or another version from the early read", async () => {
  const { session, asked, answer } = household();
  const early = earlyDashboardReads(session, page.id, false);
  await answer(`version ${page.id} latest`);
  await waitFor(() =>
    expect(asked.at(-1)).toBe(`data ${page.id} ${page.version}`),
  );
  // The data at preview size is not the one read early.
  void early.session.dashboardData!(page.id, page.version, undefined, true);
  expect(asked.at(-1)).toBe(`data ${page.id} ${page.version} preview`);
  // The early read is handed to the first ask of its own size; that ask names another version, so it reads for itself.
  const other = early.session.dashboardData!(page.id, page.version - 1);
  await answer(`data ${page.id} ${page.version}`);
  await waitFor(() =>
    expect(asked.at(-1)).toBe(`data ${page.id} ${page.version - 1}`),
  );
  void other.catch(() => undefined);
});

it("lets a cancelled caller go without waiting for the early read", async () => {
  const { session } = household();
  const early = earlyDashboardReads(session, page.id, false);
  const stop = new AbortController();
  const read = early.session.dashboard!(page.id, undefined, stop.signal);
  stop.abort();
  await expect(read).rejects.toMatchObject({ name: "AbortError" });
});
