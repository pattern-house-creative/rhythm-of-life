import { act, render, screen, waitFor } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import { dashboardCache } from "../src/dashboardCache";
import { dashboardStarId } from "../src/dashboards";
import type { Dashboard } from "../src/dashboards";
import { createDemoDashboards } from "../src/demoDashboards";
import { holdFocus, receiveFocus, takeFocus } from "../src/dashboardFocus";
import LauncherReader from "../src/LauncherReader";

// What the reader draws and hands over to, reduced to what it was asked: the dashboard full screen shows its title
// and keeps the mark callback a page would call (DashboardView's onOpenStar); Home's app shows its entry.
const marks = vi.hoisted(() => ({
  open: undefined as undefined | ((id: string) => void),
}));
const opened = vi.hoisted(() => [] as unknown[]);
vi.mock("../src/FullScreen", () => ({
  FullScreen: (props: {
    id: string;
    title: string;
    onOpenStar: (id: string) => void;
  }) => {
    marks.open = props.onOpenStar;
    return <section aria-label={`${props.title}, full screen`} />;
  },
}));
vi.mock("../src/App", () => ({
  default: (props: { entry?: unknown }) => {
    opened.push(props.entry);
    return <p>Home app</p>;
  },
}));
afterEach(() => {
  dashboardCache.clear();
  opened.length = 0;
  history.replaceState(null, "", "/");
  localStorage.clear();
  vi.restoreAllMocks();
});

it("follows a mark to a saved dashboard here, to a readable star in Home's app, and nowhere else", async () => {
  const boards = createDemoDashboards();
  const first = boards.list()[0];
  const second: Dashboard = {
    ...boards.get(first.id)!,
    id: "6d3c2a10-0000-4000-8000-0000000d0009",
    title: "Second",
    layout: null,
  };
  const session = {
    dashboard: vi.fn(async (id: string) =>
      id === second.id ? second : boards.get(id),
    ),
    dashboardData: vi.fn(async () => null),
    dashboards: vi.fn(async () => [
      ...boards.list(),
      { ...first, id: second.id, title: "Second" },
    ]),
    retrieve: vi.fn(async (_operation: string, value: string) => ({
      nodes: value === "fixture:star" ? [{ id: value }] : [],
      edges: [],
    })) as never,
  };
  render(
    <LauncherReader
      entry={{ kind: "dashboard", id: first.id }}
      session={session as never}
    />,
  );
  expect(
    await screen.findByRole("region", { name: `${first.title}, full screen` }),
  ).toBeInTheDocument();
  // A star that cannot be read, and a dashboard that is not saved, lead nowhere.
  await act(async () => marks.open!("fixture:missing"));
  await act(async () =>
    marks.open!(dashboardStarId("6d3c2a10-0000-4000-8000-00000000dead")),
  );
  await waitFor(() => expect(session.retrieve).toHaveBeenCalledTimes(1));
  expect(
    screen.getByRole("region", { name: `${first.title}, full screen` }),
  ).toBeInTheDocument();
  expect(opened).toEqual([]);
  // A saved dashboard opens here, with no Home app.
  await act(async () => marks.open!(dashboardStarId(second.id)));
  expect(
    await screen.findByRole("region", { name: "Second, full screen" }),
  ).toBeInTheDocument();
  expect(opened).toEqual([]);
  // A readable star opens in Home's app, at that star.
  await act(async () => marks.open!("fixture:star"));
  expect(await screen.findByText("Home app")).toBeInTheDocument();
  expect(opened.at(-1)).toEqual({ kind: "star", id: "fixture:star" });
});

// A launcher that gives each dashboard a card of its own (its address says cards=1): the page asks for the card and stays.
it("asks the launcher for another dashboard's card, and the sky's for a readable star, and stays as it is", async () => {
  const boards = createDemoDashboards();
  const first = boards.list()[0];
  const other = "6d3c2a10-0000-4000-8000-0000000d0009",
    ticket = "memory:memory:6d3c2a10-0000-4000-8000-0000000000c1";
  const session = {
    dashboard: vi.fn(async (id: string) => boards.get(id)),
    dashboardData: vi.fn(async () => null),
    dashboards: vi.fn(async () => boards.list()),
    retrieve: vi.fn(async (_operation: string, value: string) => ({
      nodes: value === "fixture:a star" ? [{ id: value }] : [],
      edges: [],
    })) as never,
  };
  history.replaceState(null, "", "/launcher.html?openOriginal=1&cards=1#rhythm-launcher=dashboard:" + first.id);
  const asks = vi.spyOn(window, "open").mockReturnValue(null);
  render(<LauncherReader entry={{ kind: "dashboard", id: first.id }} session={session as never} />);
  const shown = await screen.findByRole("region", { name: `${first.title}, full screen` });
  // At once, while the tap counts, with the ticket its page named for the card to take.
  holdFocus(other, ticket);
  await act(async () => marks.open!(dashboardStarId(other)));
  expect(asks.mock.calls).toEqual([["/launcher.html?open=1#rhythm-launcher=dashboard:" + other, "_self"]]);
  expect([takeFocus(other), receiveFocus(other), takeFocus(other)]).toEqual([null, true, ticket]);
  await act(async () => marks.open!("fixture:missing"));
  expect(asks).toHaveBeenCalledTimes(1);
  await act(async () => marks.open!("fixture:a star"));
  expect(asks.mock.lastCall).toEqual(["/launcher.html?open=1#rhythm-launcher=star:fixture%3Aa%20star", "_self"]);
  expect(shown).toBeInTheDocument();
  expect(opened).toEqual([]);
  // Read too long after the tap for the launcher to open a card: the star opens here.
  vi.stubGlobal("navigator", Object.create(navigator, { userActivation: { value: { isActive: false } } }));
  await act(async () => marks.open!("fixture:a star"));
  vi.unstubAllGlobals();
  expect(asks).toHaveBeenCalledTimes(2);
  expect(opened.at(-1)).toEqual({ kind: "star", id: "fixture:a star" });
});
