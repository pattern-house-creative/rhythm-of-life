import {
  act,
  fireEvent,
  render,
  screen,
  waitFor,
} from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import fixture from "../../contracts/fixtures/app_dashboards.dashboard.example.json";
import {
  cleanDashboard,
  type DashboardData,
  type FeedPayload,
} from "../src/dashboards";
import {
  hasAuthoredLauncherPreview,
  launcherSummary,
} from "../src/launcherPreviewModel";
import LauncherPreview, {
  previewDrawMs,
  previewRefreshMs,
} from "../src/LauncherPreview";
import { ReadFailed } from "../src/readDeadline";
const board = {
  ...cleanDashboard(fixture)!,
  title: "Garden journal",
  feeds: [{ name: "garden", kind: "data" as const, star: "fixture:garden" }],
};
const feed: FeedPayload = {
  kind: "data",
  status: "ok",
  asOf: "2026-11-14T00:00:00Z",
  by: "day",
  star: { graphId: "fixture:garden", title: "Garden" },
  metrics: [{ metric: "temperature", label: "Temperature", unit: "°C" }],
  rows: [
    { metric: "temperature", unit: "°C", date: "2026-11-12", mean: 18 },
    { metric: "temperature", unit: "°C", date: "2026-11-13", mean: 21 },
    { metric: "humidity", unit: "%", date: "2026-11-14", mean: 70 },
  ],
};
const data: DashboardData = {
  dashboard: { id: board.id, version: board.version },
  asOf: feed.asOf,
  feeds: { garden: feed },
};
const summary = (f: FeedPayload) =>
  launcherSummary(
    { ...board, feeds: [{ name: "garden", kind: f.kind }] },
    { ...data, feeds: { garden: f } },
  );
afterEach(() => vi.useRealTimers());
it("automatically composes an old dashboard without preview metadata from real, unit-matched daily data", () => {
  expect(hasAuthoredLauncherPreview(board.html)).toBe(false);
  expect(launcherSummary(board, data)).toMatchObject({
    kind: "generated",
    value: "21 °C",
    label: "Temperature",
    detail: "Daily mean · 2026-11-13",
    points: [18, 21],
    partial: false,
  });
});
it("does not invent meanings for unsupported values, or read unavailable and undeclared feeds", () => {
  expect(summary({ ...feed, rows: undefined, balance: 1234 })).toMatchObject({
    kind: "fallback",
    value: "Open for details",
  });
  expect(
    summary({ ...feed, status: "unavailable", secret: "hidden" }),
  ).toMatchObject({
    kind: "fallback",
    label: "Dashboard data unavailable",
    partial: true,
  });
  // A dashboard that declares no feeds has nothing unavailable.
  expect(launcherSummary({ ...board, feeds: [] }, { ...data, feeds: {} })).toMatchObject({
    kind: "fallback",
    label: "Dashboard",
    partial: false,
  });
  expect(
    launcherSummary(board, { ...data, feeds: { secret: feed } }).kind,
  ).toBe("fallback");
});
it("keeps truncation visible and avoids guessing a total, goal or completion percentage", () => {
  expect(
    summary({
      ...feed,
      kind: "log",
      log: "garden",
      entries: [{ note: "Plant basil", date: "2026-11-13" }],
      truncated: true,
    }),
  ).toMatchObject({
    value: "1+ entries",
    detail: "Plant basil",
    partial: true,
  });
  expect(
    summary({
      ...feed,
      kind: "links",
      stars: [{ title: "Seed plan" }],
      truncated: true,
    }),
  ).toMatchObject({ value: "1+", detail: "Seed plan", partial: true });
  expect(
    summary({
      ...feed,
      kind: "contents",
      text: "# Plant basil\nWater after sowing",
    }),
  ).toMatchObject({ detail: "Plant basil Water after sowing" });
});
it("ignores nonfinite and malformed measurements and orders actual readings", () => {
  expect(
    summary({
      ...feed,
      by: "reading",
      rows: [
        { metric: "walk", unit: "min", date: "2026-11-14", value: 12 },
        { metric: "walk", unit: "min", date: "2026-11-13", value: 8 },
        { metric: "walk", unit: "min", date: "2026-11-15", value: Infinity },
      ],
    }),
  ).toMatchObject({ value: "12 min", points: [8, 12] });
});
it("requires an explicit inert authored marker rather than detecting a script or compact mode", () => {
  expect(
    hasAuthoredLauncherPreview(
      '<script>var x="rhythm-launcher-preview"</script>',
    ),
  ).toBe(false);
  expect(
    hasAuthoredLauncherPreview(
      '<meta name="rhythm-launcher-preview" content="1">',
    ),
  ).toBe(true);
});
it("renders an automatic preview with current data and truthful provenance", async () => {
  const session = {
    dashboard: vi.fn(async () => board),
    dashboardData: vi.fn(async () => data),
  };
  render(<LauncherPreview id={board.id} session={session} />);
  expect(await screen.findByText("21 °C")).toBeVisible();
  // When the dashboard's data was read, and the title with its opening arrow on one line.
  expect(screen.getByRole("contentinfo")).toHaveTextContent(/^Data read (Nov 1\d, )?\d/);
  expect(screen.getByRole("contentinfo").querySelector("time")).toHaveAttribute(
    "datetime",
    data.asOf,
  );
  expect(screen.getByRole("heading", { name: "Garden journal" })).toBeVisible();
  expect(document.querySelector(".preview-head .lucide-arrow-up-right")).not.toBeNull();
  expect(screen.getByRole("img")).toHaveAccessibleName(/Last 2 values/);
  // The card asks for the preview read: each feed's shape and freshness, fewer rows.
  expect(session.dashboardData).toHaveBeenCalledWith(
    board.id,
    board.version,
    expect.any(AbortSignal),
    true,
  );
});
it("draws the same card from a preview read: the newest rows are whole, and a cut count says so", () => {
  // The preview keeps the newest rows of a long series and says how many there are.
  const rows = Array.from({ length: 200 }, (_, i) => ({
    metric: "temperature",
    unit: "°C",
    date: `2026-${String(5 + Math.floor(i / 28)).padStart(2, "0")}-${String((i % 28) + 1).padStart(2, "0")}`,
    mean: 10 + (i % 9),
  }));
  const full = summary({ ...feed, rows });
  const preview = summary({ ...feed, rows: rows.slice(-200), previewOf: 365 });
  expect(preview).toEqual(full);
  expect(preview).toMatchObject({ kind: "generated", partial: false });
  // A log's count from a preview is marked as more, never as a total; cut short is still partial.
  expect(
    summary({
      ...feed,
      kind: "log",
      log: "garden",
      entries: [{ note: "Plant basil", date: "2026-11-13" }],
      previewOf: 40,
    }),
  ).toMatchObject({ value: "1+ entries", partial: false });
  expect(summary({ ...feed, rows, previewOf: 365, truncated: true })).toMatchObject({
    partial: true,
  });
});
it("keeps a ready card while covered, sleeps while hidden and refreshes when due on return", async () => {
  vi.useFakeTimers();
  const hidden = vi.spyOn(document, "hidden", "get").mockReturnValue(false);
  const session = { dashboard: vi.fn(async () => board), dashboardData: vi.fn(async () => data) };
  render(<LauncherPreview id={board.id} session={session} />);
  await act(() => vi.advanceTimersByTimeAsync(1));
  expect(screen.getByText("21 °C")).toBeVisible();
  hidden.mockReturnValue(true);
  await act(async () => document.dispatchEvent(new Event("visibilitychange")));
  await act(() => vi.advanceTimersByTimeAsync(previewRefreshMs));
  expect(session.dashboardData).toHaveBeenCalledTimes(1);
  hidden.mockReturnValue(false);
  await act(async () => document.dispatchEvent(new Event("visibilitychange")));
  expect(screen.getByText("21 °C")).toBeVisible();
  expect(session.dashboardData).toHaveBeenCalledTimes(2);
  hidden.mockRestore();
});
it("clears previous data on refresh failure and reads a newer version coherently", async () => {
  vi.useFakeTimers();
  const session = {
    dashboard: vi.fn(async () => board),
    dashboardData: vi.fn(async (): Promise<DashboardData | null> => data),
  };
  render(<LauncherPreview id={board.id} session={session} />);
  await act(() => vi.advanceTimersByTimeAsync(1));
  expect(screen.getByText("21 °C")).toBeVisible();
  session.dashboardData.mockResolvedValueOnce(null);
  await act(() => vi.advanceTimersByTimeAsync(previewRefreshMs));
  expect(screen.queryByText("21 °C")).toBeNull();
  expect(screen.getByRole("status")).toHaveTextContent("Preview unavailable");
  session.dashboard.mockResolvedValue({ ...board, version: 3 });
  session.dashboardData.mockResolvedValue({
    ...data,
    dashboard: { id: board.id, version: 3 },
  });
  await act(() => vi.advanceTimersByTimeAsync(previewRefreshMs));
  expect(screen.getByText("21 °C")).toBeVisible();
  expect(session.dashboardData).toHaveBeenLastCalledWith(
    board.id,
    3,
    expect.any(AbortSignal),
    true,
  );
});
it("aborts an interrupted preview and rejects mismatched data versions", async () => {
  let signal: AbortSignal | undefined;
  const session = {
    dashboard: vi.fn(async (_id, _version, s) => {
      signal = s;
      return board;
    }),
    dashboardData: vi.fn(async () => ({
      ...data,
      dashboard: { id: board.id, version: 99 },
    })),
  };
  const view = render(<LauncherPreview id={board.id} session={session} />);
  expect(await screen.findByRole("status")).toBeVisible();
  await waitFor(() =>
    expect(screen.getByRole("status")).toHaveTextContent("Preview unavailable"),
  );
  view.unmount();
  expect(signal).toBeDefined();
  const pending = {
    dashboard: vi.fn((_id, _version, s) => {
      signal = s;
      return new Promise<null>(() => {});
    }),
  };
  const next = render(<LauncherPreview id={board.id} session={pending} />);
  next.unmount();
  expect(signal?.aborted).toBe(true);
});

it("keeps a visibly stale reading only while the same login and version are confirmed", async () => {
  vi.useFakeTimers();
  const readScope = "a".repeat(32);
  const session = {
    dashboard: vi.fn(async () => ({ ...board, readScope })),
    dashboardData: vi.fn(async () => ({ ...data, readScope })),
  };
  render(<LauncherPreview id={board.id} session={session} />);
  await act(() => vi.advanceTimersByTimeAsync(1));
  let unavailable!: (error: Error) => void;
  session.dashboardData.mockImplementationOnce(() => new Promise((_resolve, reject) => { unavailable = reject; }));
  await act(() => vi.advanceTimersByTimeAsync(previewRefreshMs));
  expect(screen.getByText("21 °C")).toBeVisible();
  expect(screen.getByRole("status")).toHaveTextContent("Last reading");
  await act(async () => unavailable(new ReadFailed(503)));
  expect(screen.queryByText("21 °C")).toBeNull();
  await act(() => vi.advanceTimersByTimeAsync(2400));
  expect(screen.queryByText(/Last reading/)).toBeNull();
  session.dashboard.mockResolvedValue({ ...board, readScope: "b".repeat(32) });
  await act(() => vi.advanceTimersByTimeAsync(previewRefreshMs));
  expect(screen.queryByText("21 °C")).toBeNull();
  session.dashboard.mockRejectedValue(new ReadFailed(404));
  await act(() => vi.advanceTimersByTimeAsync(2400));
  expect(screen.getByRole("status")).toHaveTextContent("Dashboard access unavailable");
  expect(screen.queryByText("Garden journal")).toBeNull();
});

// A signed-in card can return from an off-screen pause without losing its reading.
const hideThenShow = (hidden: { mockReturnValue(value: boolean): unknown }) => ({
  hide: async () => {
    hidden.mockReturnValue(true);
    await act(async () => document.dispatchEvent(new Event("visibilitychange")));
  },
  show: async () => {
    hidden.mockReturnValue(false);
    await act(async () => document.dispatchEvent(new Event("visibilitychange")));
  },
});
it("keeps a signed-in card's reading off screen and reads nothing on a quick return", async () => {
  vi.useFakeTimers();
  const hidden = vi.spyOn(document, "hidden", "get").mockReturnValue(false);
  const { hide, show } = hideThenShow(hidden);
  const readScope = "a".repeat(32);
  const session = {
    dashboard: vi.fn(async () => ({ ...board, readScope })),
    dashboardData: vi.fn(async () => ({ ...data, readScope })),
  };
  try {
    render(<LauncherPreview id={board.id} session={session} acceptsScope={async () => true} />);
    await act(() => vi.advanceTimersByTimeAsync(1));
    expect(screen.getByText("21 °C")).toBeVisible();
    await hide();
    expect(screen.getByText("21 °C")).toBeVisible();
    await act(() => vi.advanceTimersByTimeAsync(60_000));
    await show();
    expect(screen.getByText("21 °C")).toBeVisible();
    expect(screen.queryByRole("status")).toBeNull();
    expect(session.dashboard).toHaveBeenCalledTimes(1);
    expect(session.dashboardData).toHaveBeenCalledTimes(1);
  } finally {
    hidden.mockRestore();
  }
});
it("marks the last reading on a return after the refresh interval, and drops it for another login or a refusal", async () => {
  vi.useFakeTimers();
  const hidden = vi.spyOn(document, "hidden", "get").mockReturnValue(false);
  const { hide, show } = hideThenShow(hidden);
  const readScope = "a".repeat(32);
  const session = {
    dashboard: vi.fn(async () => ({ ...board, readScope })),
    dashboardData: vi.fn(async (): Promise<DashboardData> => ({ ...data, readScope })),
  };
  try {
    render(<LauncherPreview id={board.id} session={session} />);
    await act(() => vi.advanceTimersByTimeAsync(1));
    await hide();
    await act(() => vi.advanceTimersByTimeAsync(previewRefreshMs));
    expect(session.dashboard).toHaveBeenCalledTimes(1);
    let answer!: (read: DashboardData) => void;
    session.dashboardData.mockImplementationOnce(() => new Promise((resolve) => { answer = resolve; }));
    await show();
    await act(() => vi.advanceTimersByTimeAsync(1));
    expect(screen.getByText("21 °C")).toBeVisible();
    expect(screen.getByRole("status")).toHaveTextContent("Last reading");
    await act(async () => answer({ ...data, readScope }));
    expect(screen.getByText("21 °C")).toBeVisible();
    expect(screen.queryByRole("status")).toBeNull();
    // Away again, and the household now answers for another login: nothing of the earlier one is drawn.
    await hide();
    await act(() => vi.advanceTimersByTimeAsync(previewRefreshMs));
    session.dashboard.mockResolvedValueOnce({ ...board, readScope: "b".repeat(32) });
    session.dashboardData.mockImplementationOnce(() => new Promise(() => {}));
    await show();
    await act(() => vi.advanceTimersByTimeAsync(1));
    expect(screen.queryByText("21 °C")).toBeNull();
  } finally {
    hidden.mockRestore();
  }
});
it("drops a kept reading when access is refused on return", async () => {
  vi.useFakeTimers();
  const hidden = vi.spyOn(document, "hidden", "get").mockReturnValue(false);
  const { hide, show } = hideThenShow(hidden);
  const readScope = "a".repeat(32);
  const session = {
    dashboard: vi.fn(async () => ({ ...board, readScope })),
    dashboardData: vi.fn(async () => ({ ...data, readScope })),
  };
  try {
    render(<LauncherPreview id={board.id} session={session} />);
    await act(() => vi.advanceTimersByTimeAsync(1));
    await hide();
    await act(() => vi.advanceTimersByTimeAsync(previewRefreshMs));
    session.dashboard.mockRejectedValue(new ReadFailed(403));
    await show();
    await act(() => vi.advanceTimersByTimeAsync(1));
    expect(screen.queryByText("21 °C")).toBeNull();
    expect(screen.getByRole("status")).toHaveTextContent("Dashboard access unavailable");
  } finally {
    hidden.mockRestore();
  }
});
it("lets a read on its way finish while the card is off screen", async () => {
  vi.useFakeTimers();
  const hidden = vi.spyOn(document, "hidden", "get").mockReturnValue(false);
  const { hide, show } = hideThenShow(hidden);
  let answer!: (read: DashboardData) => void;
  let signal: AbortSignal | undefined;
  const session = {
    dashboard: vi.fn(async () => board),
    dashboardData: vi.fn(
      (_id: string, _version?: number, s?: AbortSignal) =>
        new Promise<DashboardData>((resolve) => {
          signal = s;
          answer = resolve;
        }),
    ),
  };
  try {
    render(<LauncherPreview id={board.id} session={session} />);
    await act(() => vi.advanceTimersByTimeAsync(1));
    await hide();
    expect(signal?.aborted).toBe(false);
    await act(async () => answer(data));
    await show();
    expect(screen.getByText("21 °C")).toBeVisible();
    expect(session.dashboardData).toHaveBeenCalledTimes(1);
  } finally {
    hidden.mockRestore();
  }
});

it("backs off three times then waits for the ordinary refresh after a sustained outage", async () => {
  vi.useFakeTimers();
  const session = { dashboard: vi.fn(async () => { throw new ReadFailed(503); }) };
  render(<LauncherPreview id={board.id} session={session} />);
  await act(() => vi.advanceTimersByTimeAsync(20_000));
  expect(session.dashboard).toHaveBeenCalledTimes(4);
  await act(() => vi.advanceTimersByTimeAsync(60_000));
  expect(session.dashboard).toHaveBeenCalledTimes(4);
});

it("replaces a removed feed with the remaining readable feed and retries the partial snapshot", async () => {
  vi.useFakeTimers();
  const garden = board.feeds[0];
  const dashboard = { ...board, feeds: [garden, { ...garden, name: "orchard" }] };
  const orchard = { ...feed, rows: [{ metric: "temperature", unit: "°C", date: "2026-11-13", mean: 12 }] };
  const complete = { ...data, feeds: { garden: feed, orchard } };
  const session = { dashboard: async () => dashboard, dashboardData: vi.fn(async (): Promise<DashboardData> => complete) };
  render(<LauncherPreview id={board.id} session={session} />);
  await act(() => vi.advanceTimersByTimeAsync(1));
  expect(screen.getByText("21 °C")).toBeVisible();
  session.dashboardData.mockResolvedValueOnce({ ...data, feeds: { orchard } });
  await act(() => vi.advanceTimersByTimeAsync(previewRefreshMs));
  expect(screen.queryByText("21 °C")).toBeNull();
  expect(screen.getByText("12 °C")).toBeVisible();
  expect(screen.getByText(/partial/)).toBeVisible();
  await act(() => vi.advanceTimersByTimeAsync(2400));
  expect(screen.getByText("21 °C")).toBeVisible();
  expect(screen.queryByText(/partial/)).toBeNull();
});
it("falls back to the generated summary if an authored preview never draws", async () => {
  vi.useFakeTimers();
  const session = {
    dashboard: async () => ({
      ...board,
      html: '<meta name="rhythm-launcher-preview" content="1"><div>silent</div>',
    }),
    dashboardData: async () => data,
  };
  render(<LauncherPreview id={board.id} session={session} />);
  await act(() => vi.advanceTimersByTimeAsync(1));
  const frame = screen.getByTitle("Garden journal launcher preview");
  expect(frame).toHaveAttribute("sandbox", "allow-scripts");
  expect(frame.getAttribute("srcdoc")).toContain('data-shape=\\"launcher\\"');
  await act(() => vi.advanceTimersByTimeAsync(previewDrawMs));
  expect(screen.queryByTitle("Garden journal launcher preview")).toBeNull();
  expect(screen.getByText("21 °C")).toBeVisible();
  expect(screen.getByText("Summary · authored preview failed")).toBeVisible();
});
it("keeps authored messages isolated: read-only launcher shape, no native open, and failure fallback", async () => {
  const ports: {
    onmessage: ((event: { data: unknown }) => void) | null;
    postMessage: ReturnType<typeof vi.fn>;
    close: ReturnType<typeof vi.fn>;
  }[] = [];
  vi.stubGlobal(
    "MessageChannel",
    class {
      port1 = { onmessage: null, postMessage: vi.fn(), close: vi.fn() };
      port2 = {};
      constructor() {
        ports.push(this.port1);
      }
    },
  );
  const session = {
    dashboard: async () => ({
      ...board,
      html: '<meta name="rhythm-launcher-preview" content="1"><script>rhythm.onData(()=>{})</script>',
    }),
    dashboardData: async () => data,
  };
  render(<LauncherPreview id={board.id} session={session} />);
  const frame = await screen.findByTitle("Garden journal launcher preview");
  if (!ports.length) fireEvent.load(frame);
  const port = ports.at(-1)!;
  expect(port.postMessage).toHaveBeenCalledWith(
    expect.objectContaining({
      payload: expect.objectContaining({
        mode: "card",
        shape: "launcher",
        edits: false,
        kept: null,
        returning: false,
        place: null,
      }),
    }),
  );
  await act(() => port.onmessage?.({ data: { type: "ready" } }));
  expect(frame).toHaveClass("drawn");
  await act(() => port.onmessage?.({ data: { type: "write", id: 4 } }));
  expect(port.postMessage).toHaveBeenLastCalledWith(
    expect.objectContaining({
      type: "written",
      answer: expect.objectContaining({ ok: false }),
    }),
  );
  await act(() => port.onmessage?.({ data: { type: "error" } }));
  expect(screen.getByText("21 °C")).toBeVisible();
  expect(port.close).toHaveBeenCalled();
});
