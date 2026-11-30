import { act, renderHook } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import { createDemoDashboards } from "../src/demoDashboards";
import type { Dashboard, DashboardData, DashboardFeed } from "../src/dashboards";
import { dashboardCache } from "../src/dashboardCache";
import {
  refreshFor,
  refreshMs,
  useDashboardVersion,
  watchedRefreshMs,
} from "../src/useDashboardVersion";

// How often an open dashboard's feeds are read again (docs/dev/agent-team.md): one that reads Agent Team (a team or
// sessions feed) every 15 seconds while the document is visible, every other one every two minutes, and none while
// hidden. The look for a newer version stays on its two-minute beat. Fictional dashboards only (the demo's).
afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  dashboardCache.clear();
});
const boards = createDemoDashboards();
const [, glance] = boards.list();
const feed = (kind: DashboardFeed["kind"]): DashboardFeed => ({ name: kind, kind });
// The demo's glance dashboard, reading these feeds instead.
const reading = (...kinds: DashboardFeed["kind"][]): Dashboard => ({ ...boards.get(glance.id)!, feeds: kinds.map(feed) });

function engine(board: Dashboard) {
  const data = (version: number): DashboardData => ({
    ...boards.data(board.id)!,
    asOf: new Date().toISOString(),
    dashboard: { ...boards.data(board.id)!.dashboard, version },
  });
  const session = {
    dashboard: vi.fn(async () => ({ ...board, latest: board.version })),
    dashboardData: vi.fn(async (_id: string, version: number) => data(version)),
    dashboards: vi.fn(async () => [{ ...board, latest: board.version }]),
  };
  return { session, data };
}

const later = (ms: number) => act(() => vi.advanceTimersByTimeAsync(ms));

it("reads Agent Team's feeds every 15 seconds and every other dashboard's every two minutes", () => {
  expect(watchedRefreshMs).toBe(15_000);
  expect(refreshMs).toBe(120_000);
  expect(refreshFor(reading("team"))).toBe(watchedRefreshMs);
  expect(refreshFor(reading("sessions"))).toBe(watchedRefreshMs);
  expect(refreshFor(reading("team", "sessions", "memories", "memories"))).toBe(watchedRefreshMs);
  for (const kind of ["data", "contents", "links", "log", "memories", "projects"] as const)
    expect(refreshFor(reading(kind))).toBe(refreshMs);
  expect(refreshFor(reading())).toBe(refreshMs);
  expect(refreshFor(boards.get(glance.id))).toBe(refreshMs);
  expect(refreshFor(null)).toBe(refreshMs);
  expect(refreshFor(undefined)).toBe(refreshMs);
});

it("an open Agent Team reads its feeds every 15 seconds while visible, and looks for a newer version every two minutes", async () => {
  vi.useFakeTimers();
  const { session } = engine(reading("team", "sessions", "memories"));
  renderHook(() => useDashboardVersion(glance.id, session));
  await later(0);
  // Read as it opens.
  expect(session.dashboardData).toHaveBeenCalledTimes(1);
  await later(watchedRefreshMs);
  expect(session.dashboardData).toHaveBeenCalledTimes(2);
  await later(watchedRefreshMs);
  expect(session.dashboardData).toHaveBeenCalledTimes(3);
  // The dashboards' list (for a newer version) is not read with them.
  expect(session.dashboards).not.toHaveBeenCalled();
  await later(refreshMs - 2 * watchedRefreshMs);
  expect(session.dashboardData).toHaveBeenCalledTimes(1 + refreshMs / watchedRefreshMs);
  expect(session.dashboards).toHaveBeenCalledTimes(1);
  await later(refreshMs);
  expect(session.dashboards).toHaveBeenCalledTimes(2);
});

it("any other dashboard stays at two minutes", async () => {
  vi.useFakeTimers();
  const { session } = engine(reading("memories", "projects"));
  renderHook(() => useDashboardVersion(glance.id, session));
  await later(0);
  expect(session.dashboardData).toHaveBeenCalledTimes(1);
  await later(refreshMs - 1);
  expect(session.dashboardData).toHaveBeenCalledTimes(1);
  await later(1);
  expect(session.dashboardData).toHaveBeenCalledTimes(2);
  expect(session.dashboards).toHaveBeenCalledTimes(1);
});

it("reads nothing while the document is hidden, and reads at once when it is shown again", async () => {
  vi.useFakeTimers();
  const hidden = vi.spyOn(document, "hidden", "get").mockReturnValue(false);
  const { session } = engine(reading("sessions"));
  renderHook(() => useDashboardVersion(glance.id, session));
  await later(0);
  await later(watchedRefreshMs);
  expect(session.dashboardData).toHaveBeenCalledTimes(2);
  hidden.mockReturnValue(true);
  act(() => document.dispatchEvent(new Event("visibilitychange")));
  await later(5 * refreshMs);
  expect(session.dashboardData).toHaveBeenCalledTimes(2);
  expect(session.dashboards).not.toHaveBeenCalled();
  hidden.mockReturnValue(false);
  act(() => document.dispatchEvent(new Event("visibilitychange")));
  await later(0);
  expect(session.dashboardData).toHaveBeenCalledTimes(3);
  await later(watchedRefreshMs);
  expect(session.dashboardData).toHaveBeenCalledTimes(4);
});

it("skips a beat while the last read is still under way, so a slow engine never has reads pile up", async () => {
  vi.useFakeTimers();
  const { session, data } = engine(reading("team"));
  renderHook(() => useDashboardVersion(glance.id, session));
  await later(0);
  // The engine is slow: the next read takes 40 seconds.
  let answer!: () => void;
  session.dashboardData.mockImplementationOnce(
    (_id: string, version: number) => new Promise<DashboardData>((resolve) => (answer = () => resolve(data(version)))),
  );
  await later(watchedRefreshMs);
  expect(session.dashboardData).toHaveBeenCalledTimes(2);
  await later(2 * watchedRefreshMs);
  expect(session.dashboardData).toHaveBeenCalledTimes(2);
  await act(async () => answer());
  await later(watchedRefreshMs);
  expect(session.dashboardData).toHaveBeenCalledTimes(3);
});
