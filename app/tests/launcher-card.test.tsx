import { act, screen } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import fixture from "../../contracts/fixtures/app_dashboards.dashboard.example.json";
import { cleanDashboard, type Dashboard, type DashboardData } from "../src/dashboards";
import { loginKey, loginWatch } from "../src/loginStorage";

// The launcher's card entry (launcherCard.tsx) as the launcher runs it: one page per card, paused whenever the card is
// off screen. The card must keep its reading across that, and still never draw another login's.
const readScope = "a".repeat(32);
const board = {
  ...cleanDashboard(fixture)!,
  title: "Garden journal",
  feeds: [{ name: "garden", kind: "data" as const, star: "fixture:garden" }],
  readScope,
};
const data: DashboardData = {
  dashboard: { id: board.id, version: board.version },
  asOf: "2026-11-14T00:00:00Z",
  readScope,
  feeds: {
    garden: {
      kind: "data",
      status: "ok",
      asOf: "2026-11-14T00:00:00Z",
      by: "day",
      star: { graphId: "fixture:garden", title: "Garden" },
      metrics: [{ metric: "temperature", label: "Temperature", unit: "°C" }],
      rows: [{ metric: "temperature", unit: "°C", date: "2026-11-13", mean: 21 }],
    },
  },
};
const session = vi.hoisted(() => ({
  dashboard: vi.fn<(id: string, version?: number, signal?: AbortSignal) => Promise<Dashboard | null>>(),
  dashboardData: vi.fn<() => Promise<DashboardData | null>>(),
}));
vi.mock("../src/apiClient", () => ({ createApiSession: () => session }));

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  localStorage.clear();
});

it("says once that the kept login is another one", () => {
  localStorage.setItem(loginKey, "person:alex");
  const moved = loginWatch();
  expect(moved()).toBe(false);
  localStorage.setItem(loginKey, "person:sam");
  expect(moved()).toBe(true);
  expect(moved()).toBe(false);
  localStorage.clear();
  expect(moved()).toBe(true);
});

it("keeps its reading off screen, and starts over when another login was kept meanwhile", async () => {
  session.dashboard.mockImplementation(async () => board);
  session.dashboardData.mockImplementation(async () => data);
  vi.stubGlobal(
    "fetch",
    vi.fn(
      async () =>
        new Response(
          JSON.stringify({
            name: "Fixture household",
            people: [{ id: "alex", name: "Alex" }],
            timezone: "UTC",
            mode: "live",
            readScope,
          }),
          { headers: { "content-type": "application/json" } },
        ),
    ),
  );
  localStorage.setItem(loginKey, "person:alex");
  document.body.innerHTML = '<div id="root"></div>';
  location.hash = `#dashboard=${board.id}`;
  const hidden = vi.spyOn(document, "hidden", "get").mockReturnValue(false);
  const turn = async (to: boolean) => {
    hidden.mockReturnValue(to);
    await act(async () => document.dispatchEvent(new Event("visibilitychange")));
  };
  await act(async () => {
    await import("../src/launcherCard");
  });
  expect(await screen.findByText("21 °C")).toBeVisible();
  expect(session.dashboard).toHaveBeenCalledTimes(1);

  await turn(true);
  expect(screen.getByText("21 °C")).toBeVisible();
  await turn(false);
  expect(screen.getByText("21 °C")).toBeVisible();
  expect(session.dashboard).toHaveBeenCalledTimes(1);

  // Someone else signs in on this phone while the card is paused, and the paused page hears no storage event.
  await turn(true);
  localStorage.setItem(loginKey, "person:sam");
  session.dashboard.mockImplementation(() => new Promise(() => {}));
  await turn(false);
  expect(screen.queryByText("21 °C")).toBeNull();
  expect(screen.getByRole("status")).toHaveTextContent("Loading preview");
  expect(session.dashboard).toHaveBeenCalledTimes(2);
});
