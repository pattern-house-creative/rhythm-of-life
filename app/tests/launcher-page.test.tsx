import { act, screen, waitFor } from "@testing-library/react";
import type { Root } from "react-dom/client";
import { afterEach, beforeAll, beforeEach, expect, it, vi } from "vitest";
import { dashboardCache } from "../src/dashboardCache";
import type { Dashboard, DashboardData } from "../src/dashboards";
import { loginKey } from "../src/loginStorage";
import { boards, page as listed } from "./handHousehold";

// The launcher's reader page (launcherPage.tsx) as the launcher runs it, signed in as a person: one web view per open
// dashboard, hidden while its card waits in Recents. It must come back as it was left, checked behind.
const page = boards.get(listed.id)!;
const alex = "a".repeat(32),
  sam = "b".repeat(32);
const session = vi.hoisted(() => ({
  dashboard: vi.fn<(id: string, version?: number, signal?: AbortSignal) => Promise<Dashboard | null>>(),
  dashboardData: vi.fn<(id: string, version?: number, signal?: AbortSignal) => Promise<DashboardData | null>>(),
  dashboards: vi.fn<() => Promise<Dashboard[]>>(),
}));
vi.mock("../src/apiClient", () => ({ createApiSession: () => session }));
vi.mock("../src/App", () => ({ default: () => <p>Home app</p> }));

// The launcher entry creates its own React root each time Android opens a WebView.
let mountedRoot: Root | undefined;
vi.mock(import("react-dom/client"), async (importOriginal) => {
  const client = await importOriginal();
  return {
    ...client,
    createRoot(...args: Parameters<typeof client.createRoot>) {
      mountedRoot = client.createRoot(...args);
      return mountedRoot;
    },
  };
});
async function closePage() {
  await act(async () => mountedRoot?.unmount());
  mountedRoot = undefined;
}

// What GET /api/instance says now: a read scope, an HTTP status, or nobody answering.
let household: string | number | "gone";
const hidden = vi.fn(() => false);
const checks = () => vi.mocked(fetch).mock.calls.length;
const reads = () => session.dashboardData.mock.calls.length;
const turn = (away: boolean) =>
  act(async () => {
    hidden.mockReturnValue(away);
    document.dispatchEvent(new Event("visibilitychange"));
  });

beforeAll(async () => {
  await import("../src/DashboardView");
}, 30000);
beforeEach(async () => {
  household = alex;
  hidden.mockReturnValue(false);
  vi.spyOn(document, "hidden", "get").mockImplementation(() => hidden());
  vi.stubGlobal(
    "fetch",
    vi.fn(async () => {
      if (household === "gone") throw new TypeError("Failed to fetch");
      if (typeof household === "number") return new Response("{}", { status: household });
      return Response.json({ name: "Fixture", people: [], timezone: "UTC", mode: "live", readScope: household });
    }),
  );
  session.dashboard.mockImplementation(async () => ({ ...page, readScope: alex }));
  session.dashboardData.mockImplementation(async () => ({ ...boards.data(page.id, page.version)!, readScope: alex }));
  session.dashboards.mockImplementation(async () => [page]);
  localStorage.setItem(loginKey, "person:alex");
  document.body.innerHTML = '<div id="root"></div>';
  history.replaceState(null, "", `/launcher.html#rhythm-launcher=dashboard:${page.id}`);
  vi.resetModules();
  await act(async () => void (await import("../src/launcherPage")));
}, 30000);
afterEach(async () => {
  await closePage();
  dashboardCache.clear();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  vi.clearAllMocks();
  localStorage.clear();
  history.replaceState(null, "", "/");
});
const frame = () => screen.findByTitle(`${page.title} dashboard`);

it("comes back with the same frame and no cover, and checks and reads behind it", async () => {
  const opened = await frame();
  for (let pass = 0; pass < 2; pass++) {
    const checked = checks(),
      read = reads();
    await turn(true);
    // Waiting: the page stays where it is, uncovered, and asks for nothing.
    expect(opened.isConnected).toBe(true);
    expect(document.documentElement).not.toHaveClass("privacy-curtain");
    expect([checks(), reads()]).toEqual([checked, read]);
    await turn(false);
    expect(await frame()).toBe(opened);
    expect(document.querySelector("main.boot")).toBeNull();
    await waitFor(() => expect([checks(), reads()]).toEqual([checked + 1, read + 1]));
  }
});

it("stays through lost signal with its data's time, and checks and reads once the signal is back", async () => {
  const opened = await frame();
  const online = vi.spyOn(navigator, "onLine", "get").mockReturnValue(false);
  household = "gone";
  session.dashboardData.mockRejectedValue(new TypeError("Failed to fetch"));
  await act(async () => void window.dispatchEvent(new Event("offline")));
  expect(await frame()).toBe(opened);
  // Away and back without signal: the read fails, and the page says so beside the time of what it shows.
  await turn(true);
  await turn(false);
  expect(await screen.findByText(/Refresh failed/)).toBeInTheDocument();
  expect(await frame()).toBe(opened);
  online.mockReturnValue(true);
  household = alex;
  session.dashboardData.mockImplementation(async () => ({ ...boards.data(page.id, page.version)!, readScope: alex }));
  const checked = checks();
  await act(async () => void window.dispatchEvent(new Event("online")));
  await waitFor(() => expect(screen.queryByText(/Refresh failed/)).toBeNull());
  expect(checks()).toBeGreaterThan(checked);
  expect(await frame()).toBe(opened);
});

it.each([
  ["a restarting server", 503, true],
  ["refused access", 403, false],
  ["a front door's answer", 404, false],
] as const)("on return with %s (%i) the page stays: %s", async (_name, status, stays) => {
  const opened = await frame();
  await turn(true);
  household = status;
  await turn(false);
  if (stays) {
    expect(await frame()).toBe(opened);
    return;
  }
  expect(await screen.findByText("Household unavailable")).toBeInTheDocument();
  expect(opened.isConnected).toBe(false);
});

it("takes the ticket another card named for it as it comes to the front, and no other dashboard's", async () => {
  const opened = await frame();
  const key = "rhythm-of-life.focus";
  const hand = (dashboard: string) =>
    localStorage.setItem(key, JSON.stringify({ dashboard, star: "memory:memory:abcdabcd-0000-4000-8000-0000000000c1", at: Date.now() }));
  await turn(true);
  hand(page.id);
  await act(async () => void window.dispatchEvent(new Event("storage")));
  expect(localStorage.getItem(key)).not.toBeNull();
  await turn(false);
  expect(localStorage.getItem(key)).toBeNull();
  hand("another-dashboard");
  await turn(true);
  await turn(false);
  expect(localStorage.getItem(key)).not.toBeNull();
  expect(await frame()).toBe(opened);
  // Lost access forgets it with the places.
  await act(async () => void window.dispatchEvent(new Event("observatory-access-lost")));
  expect(localStorage.getItem(key)).toBeNull();
});

it("drops the page when a return finds another read scope, in the check or in the data", async () => {
  const opened = await frame();
  const answers = async () => ({ ...boards.data(page.id, page.version)!, readScope: sam });
  await turn(true);
  household = sam;
  session.dashboard.mockImplementation(async () => ({ ...page, readScope: sam }));
  // The check answers first: what was read for someone else goes, and the page opens again for the login here now.
  session.dashboardData.mockImplementationOnce(() => new Promise(() => {})).mockImplementation(answers);
  await turn(false);
  await waitFor(() => expect(opened.isConnected).toBe(false));
  const next = await frame();
  // The data answers first.
  await turn(true);
  household = alex;
  session.dashboardData.mockImplementation(async () => ({ ...(await answers()), readScope: alex }));
  vi.mocked(fetch).mockImplementation(() => new Promise(() => {}));
  await turn(false);
  expect(await screen.findByText("Household unavailable")).toBeInTheDocument();
  expect(next.isConnected).toBe(false);
});

it("drops the page at once, before any check answers, when someone else signed in here", async () => {
  const opened = await frame();
  await turn(true);
  localStorage.setItem(loginKey, "person:sam");
  vi.mocked(fetch).mockImplementation(() => new Promise(() => {}));
  await turn(false);
  expect(opened.isConnected).toBe(false);
});

it("drops the page when its dashboard is no longer readable", async () => {
  const opened = await frame();
  await turn(true);
  // The page's own copy of the class: each test opens it anew (resetModules).
  const { ReadFailed } = await import("../src/readDeadline");
  session.dashboardData.mockRejectedValue(new ReadFailed(404));
  await turn(false);
  expect(await screen.findByText("Dashboard access unavailable")).toBeInTheDocument();
  expect(opened.isConnected).toBe(false);
});

// The page Android had to end, opened again by the launcher with its return mark (docs/dev/screens.md 10.9, Place;
// dashboard navigation): two dashboards' places are kept, this one's with the scroll of its column.
const kept = () => Object.keys(localStorage).filter((key) => key.startsWith("rhythm-of-life.place.")).length;
async function broughtBack(answer: typeof household) {
  await closePage();
  document.body.innerHTML = '<div id="root"></div>';
  household = answer;
  localStorage.setItem("rhythm-of-life.place-of", alex);
  for (const id of [page.id, "another-dashboard"])
    localStorage.setItem(`rhythm-of-life.place.${id}`, JSON.stringify({ top: 1500, column: 120, page: null }));
  history.replaceState(null, "", `/launcher.html#rhythm-launcher=dashboard:${page.id}&return=1`);
  vi.resetModules();
  await act(async () => void (await import("../src/launcherPage")));
  // The page's own copy of the module, which this opening uses.
  return import("../src/pagePlace");
}

it.each([
  ["Try again", () => screen.getByRole("button", { name: "Try again" }).click()],
  ["the signal coming back", () => window.dispatchEvent(new Event("online"))],
] as const)("a return nobody answers at first keeps its place and its mark, through %s", async (_name, again) => {
  for (const nobody of ["gone", 503] as const) {
    const { columnToReturnTo } = await broughtBack(nobody);
    expect(await screen.findByText("Household unavailable")).toBeInTheDocument();
    expect([kept(), columnToReturnTo(page.id)]).toEqual([2, 120]);
    // Still nobody, then the household.
    await act(async () => again());
    expect(await screen.findByText("Household unavailable")).toBeInTheDocument();
    expect([kept(), columnToReturnTo(page.id)]).toEqual([2, 120]);
    household = alex;
    await act(async () => again());
    await frame();
    expect([kept(), columnToReturnTo(page.id)]).toEqual([2, 120]);
  }
});

it.each([
  ["refused access", 403],
  ["a front door's answer", 404],
] as const)("a return answered with %s (%i) forgets every place, and the next opening starts at the start", async (_name, status) => {
  const { columnToReturnTo, openPlace } = await broughtBack(status);
  expect(await screen.findByText("Household unavailable")).toBeInTheDocument();
  expect(kept()).toBe(0);
  household = alex;
  await act(async () => screen.getByRole("button", { name: "Try again" }).click());
  await frame();
  expect([columnToReturnTo(page.id), openPlace(page.id, false)]).toEqual([0, null]);
});

it.each([
  ["access is refused", () => void (household = 403)],
  ["another read scope answers", () => void (household = sam)],
  ["someone else signed in here", () => localStorage.setItem(loginKey, "person:sam")],
] as const)("an open page dropped because %s takes every place with it, and leaves none on its way out", async (_name, change) => {
  const { savePlace } = await broughtBack(alex);
  const opened = await frame();
  await turn(true);
  expect(kept()).toBe(2);
  change();
  vi.mocked(session.dashboard).mockImplementation(() => new Promise(() => {}));
  await turn(false);
  await waitFor(() => expect(opened.isConnected).toBe(false));
  savePlace(page.id, { top: 900 });
  expect(kept()).toBe(0);
});
