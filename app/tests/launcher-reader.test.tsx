import { act, render, screen } from "@testing-library/react";
import { afterEach, beforeAll, expect, it, vi } from "vitest";
import fixture from "../../contracts/fixtures/app_dashboards.dashboard.example.json";
import { dashboardCache } from "../src/dashboardCache";
import { cleanDashboard } from "../src/dashboards";
import { earlyDashboardReads } from "../src/earlyDashboardReads";
import { household, page } from "./handHousehold";
import LauncherReader from "../src/LauncherReader";
import { pageAlone } from "../src/parts";
import { refreshMs, watchedRefreshMs } from "../src/useDashboardVersion";

// Home's app is what the reader hands over to; here it only says what it was asked to open.
const opened = vi.hoisted(() => [] as unknown[]);
vi.mock("../src/App", () => ({
  default: (props: { launcher?: boolean; entry?: unknown }) => {
    opened.push(props.entry);
    return <p>Home app: {JSON.stringify(props.entry)}</p>;
  },
}));

beforeAll(async () => {
  await import("../src/DashboardView");
}, 30000);
afterEach(() => {
  dashboardCache.clear();
  opened.length = 0;
  document.documentElement.classList.remove("privacy-curtain");
});

const arranged = cleanDashboard(fixture)!;

it("draws a page-alone dashboard from its early reads with none of Home's reads", async () => {
  const { session, asked, answer } = household();
  const early = earlyDashboardReads(session, page.id, false);
  render(
    <LauncherReader
      entry={{ kind: "dashboard", id: page.id }}
      session={early.session as never}
      first={early.version}
      ready
    />,
  );
  expect(screen.getByText("Opening this dashboard…")).toBeInTheDocument();
  await answer(`version ${page.id} latest`);
  await answer(`data ${page.id} ${page.version}`);
  const frame = await screen.findByTitle(`${page.title} dashboard`);
  expect(frame.closest(".full-screen")).toHaveClass("native-reader");
  expect(
    screen.getByRole("region", { name: `${page.title}, full screen` }),
  ).toBeInTheDocument();
  // The two early reads only: no second version or data read, no list, no map, no Home.
  expect(asked).toEqual([
    `version ${page.id} latest`,
    `data ${page.id} ${page.version}`,
  ]);
  expect(session.dashboards).not.toHaveBeenCalled();
  expect(session.retrieve).not.toHaveBeenCalled();
  expect(opened).toEqual([]);
});

it("opens a dashboard arranged with Home's parts in Home's app, as before", async () => {
  expect(pageAlone(arranged.layout)).toBe(false);
  expect(pageAlone(null)).toBe(true);
  expect(
    pageAlone({
      parts: [{ id: "page", kind: "page", x: 0, y: 0, w: 6, h: 8 }],
    }),
  ).toBe(true);
  const { session, answer } = household([arranged]);
  const early = earlyDashboardReads(session, arranged.id, false);
  render(
    <LauncherReader
      entry={{ kind: "dashboard", id: arranged.id }}
      session={early.session as never}
      first={early.version}
      ready
    />,
  );
  await answer(`version ${arranged.id} latest`);
  expect(await screen.findByText(/Home app/)).toBeInTheDocument();
  expect(opened.at(-1)).toEqual({ kind: "dashboard", id: arranged.id });
  expect(document.querySelector(".full-screen")).toBeNull();
});

it("covers the page as soon as it is hidden and shows it again once the household check passes", async () => {
  const { session, answer } = household();
  const early = earlyDashboardReads(session, page.id, false);
  const view = (ready: boolean) => (
    <LauncherReader
      entry={{ kind: "dashboard", id: page.id }}
      session={early.session as never}
      first={early.version}
      ready={ready}
    />
  );
  const { rerender } = render(view(true));
  await answer(`version ${page.id} latest`);
  await answer(`data ${page.id} ${page.version}`);
  const frame = await screen.findByTitle(`${page.title} dashboard`);
  const hidden = vi.spyOn(document, "hidden", "get");
  try {
    for (let pass = 0; pass < 2; pass++) {
      hidden.mockReturnValue(true);
      act(() => document.dispatchEvent(new Event("visibilitychange")));
      expect(document.documentElement).toHaveClass("privacy-curtain");
      rerender(view(false));
      hidden.mockReturnValue(false);
      act(() => document.dispatchEvent(new Event("visibilitychange")));
      // Still covered while the check runs.
      expect(document.documentElement).toHaveClass("privacy-curtain");
      rerender(view(true));
      expect(document.documentElement).not.toHaveClass("privacy-curtain");
      // The same frame: scroll, filters and selection stay.
      expect(screen.getByTitle(`${page.title} dashboard`)).toBe(frame);
    }
  } finally {
    hidden.mockRestore();
  }
});

it("reads an Agent Team dashboard's feeds every 15 seconds in the reader too, and any other every two minutes", async () => {
  const every = vi.spyOn(window, "setInterval");
  const team = { ...page, id: "a9e1c0de-0000-4000-8000-00000000a9e1", title: "DEMO Agent Team",
    feeds: [{ name: "team", kind: "team" as const }, { name: "sessions", kind: "sessions" as const }] };
  for (const [board, wanted, other] of [[team, watchedRefreshMs, refreshMs], [page, refreshMs, watchedRefreshMs]] as const) {
    every.mockClear();
    const { session, answer } = household([team]);
    const early = earlyDashboardReads(session, board.id, false);
    const { unmount } = render(
      <LauncherReader
        entry={{ kind: "dashboard", id: board.id }}
        session={early.session as never}
        first={early.version}
        ready
      />,
    );
    await answer(`version ${board.id} latest`);
    await answer(`data ${board.id} ${board.version}`);
    await screen.findByTitle(`${board.title} dashboard`);
    expect(every).toHaveBeenCalledWith(expect.any(Function), wanted);
    expect(every).not.toHaveBeenCalledWith(expect.any(Function), other);
    unmount();
  }
  every.mockRestore();
});
