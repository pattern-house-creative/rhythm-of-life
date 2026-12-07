import { JSDOM } from "jsdom";
import { expect, it } from "vitest";
import {
  cleanDashboard,
  cleanDashboardData,
  cleanLevelAnswer,
  cleanMoves,
  cleanSummaries,
  dashboardIdOf,
  dashboardStarId,
  isDashboardId,
  isDashboardStar,
  listedMax,
  listedSummaries,
  markLeadsTo,
  withDashboards,
} from "../src/dashboards";
import {
  framePolicy,
  frameDocument,
  resizeLoopNotice,
  sandboxDocument,
  wrapperPolicy,
} from "../src/dashboardFrame";
import { createDemoDashboards } from "../src/demoDashboards";
import { emptyGraph } from "../src/liveGraph";
import type { GraphNode } from "../src/knowledge";

const boards = createDemoDashboards();
const [summary] = boards.list();
const id = summary.id;

it("keeps only dashboards that match the contract, failing closed", () => {
  expect(cleanSummaries({ dashboards: [summary] })).toEqual([summary]);
  for (const broken of [
    { ...summary, id: "not-a-uuid" },
    { ...summary, title: "" },
    { ...summary, version: 3 },
    {
      ...summary,
      stars: Array.from({ length: 13 }, (_, i) => ({
        graphId: `notes:notes:${i}.md`,
        title: "x",
      })),
    },
    { ...summary, stars: [{ graphId: "", title: "x" }] },
    {
      ...summary,
      versions: [
        { version: 1, note: "", restoredFrom: null, savedAt: summary.savedAt },
      ],
    },
  ])
    expect(cleanSummaries({ dashboards: [broken, summary] })).toEqual([
      summary,
    ]);
  expect(cleanSummaries({ dashboards: "nope" })).toEqual([]);
  expect(cleanSummaries({ dashboards: [summary, summary] })).toHaveLength(1);
  // Read as the engine's answer, a malformed envelope is a failed read, not "no dashboards".
  expect(
    listedSummaries({ dashboards: [summary, { ...summary, id: "x" }] }),
  ).toEqual([summary]);
  expect(listedSummaries({ dashboards: [] })).toEqual([]);
  for (const envelope of [
    null,
    { dashboards: "nope" },
    { boards: [summary] },
    { dashboards: Array.from({ length: listedMax + 1 }, () => summary) },
  ])
    expect(() => listedSummaries(envelope)).toThrow();
  // A version needs its page and feeds; unknown fields are left behind.
  const dashboard = boards.get(id)!;
  expect(cleanDashboard({ dashboard: { ...dashboard, extra: "x" } })).toEqual(
    dashboard,
  );
  expect(cleanDashboard({ dashboard: { ...dashboard, html: "" } })).toBeNull();
  expect(
    cleanDashboard({
      dashboard: {
        ...dashboard,
        feeds: [{ name: "Bad", kind: "data", star: "x" }],
      },
    }),
  ).toBeNull();
  expect(cleanDashboard(dashboard)).toBeNull();
  // What the feeds hold passes through; a feed without a status or star does not.
  const data = boards.data(id)!;
  expect(cleanDashboardData(data)).toEqual(data);
  expect(
    cleanDashboardData({
      ...data,
      feeds: { ...data.feeds, plan: { ...data.feeds.plan, status: "maybe" } },
    }),
  ).toBeNull();
  expect(
    cleanDashboardData({ ...data, feeds: { "1x": data.feeds.plan } }),
  ).toBeNull();
  expect(
    cleanDashboardData({ ...data, dashboard: { id: "x", version: 1 } }),
  ).toBeNull();
});

it("keeps a contents feed's fullText, which gives its card the whole text, and no other star feed's", () => {
  const dashboard = boards.get(id)!;
  const plan = {
    name: "plan",
    kind: "contents",
    star: "fixture:plan",
    fullText: true,
  };
  const feeds = (list: unknown[]) =>
    cleanDashboard({ dashboard: { ...dashboard, feeds: list } })?.feeds;
  expect(feeds([plan])).toEqual([plan]);
  expect(feeds([{ ...plan, fullText: false }])).toEqual([
    { ...plan, fullText: false },
  ]);
  // Not a boolean, or on a feed kind that has none: left out, as the feed's
  // other unknown members are.
  expect(feeds([{ ...plan, fullText: "yes" }])).toEqual([
    { name: "plan", kind: "contents", star: "fixture:plan" },
  ]);
  expect(
    feeds([{ name: "steps", kind: "data", star: "fixture:steps", fullText: true }]),
  ).toEqual([{ name: "steps", kind: "data", star: "fixture:steps" }]);
});

it("keeps a dashboard that reads memories by filter, which may name no star", () => {
  // A memories feed names no star, and a dashboard whose feeds read memories may
  // name none of its own; its filters pass through as the engine stored them.
  const starless = { ...summary, stars: [] };
  expect(cleanSummaries({ dashboards: [starless] })).toEqual([starless]);
  const dashboard = boards.get(id)!;
  const memories = {
    name: "items",
    kind: "memories",
    where: { project: ["demo-garden"], state: { not: ["done", "cancelled"] } },
    fullText: true,
    limit: 500,
  };
  expect(
    cleanDashboard({ dashboard: { ...dashboard, feeds: [memories] } })?.feeds,
  ).toEqual([memories]);
  expect(
    cleanDashboard({
      dashboard: { ...dashboard, feeds: [{ name: "items", kind: "memories" }] },
    })?.feeds,
  ).toEqual([{ name: "items", kind: "memories" }]);
  for (const broken of [
    { ...memories, star: "memory:memory:x" },
    { ...memories, where: "project" },
    { ...memories, fullText: "yes" },
    { ...memories, limit: 1001 },
  ])
    expect(
      cleanDashboard({ dashboard: { ...dashboard, feeds: [broken] } }),
    ).toBeNull();
  // Its payload has no star, as a log's has none.
  const data = boards.data(id)!;
  const read = {
    kind: "memories",
    status: "ok",
    asOf: data.asOf,
    where: memories.where,
    limit: 500,
    count: 0,
    memories: [],
    truncated: false,
  };
  expect(cleanDashboardData({ ...data, feeds: { items: read } })).toEqual({
    ...data,
    feeds: { items: read },
  });
  expect(
    cleanDashboardData({
      ...data,
      feeds: { items: { ...read, star: { graphId: "x", title: null } } },
    }),
  ).toBeNull();
});

it("puts each dashboard on the sky as a star linked to the stars it reads", () => {
  const star = (graphId: string): GraphNode => ({
    id: graphId,
    title: graphId,
    type: "record",
    overview: "",
    provenance: {
      sourceId: "garmin",
      recordId: graphId,
      observedAt: "2026-10-18T20:00:00Z",
      demo: true,
    },
    resource: {
      identity: { provider: "garmin", account: "fixture", externalId: graphId },
      canonicalUrl: null,
      sourceUrl: null,
      sourceModifiedAt: null,
      retrievedAt: "2026-10-18T20:00:00Z",
      revision: null,
      owner: "fixture",
      access: { scope: "demo", canRead: true, canOpen: false },
      availability: "available",
      content: null,
    },
  });
  const [training, run] = summary.stars.map((s) => s.graphId);
  const page = { ...emptyGraph(), nodes: [star(training), star(run)] };
  const sky = withDashboards(page, [summary], true);
  const board = sky.nodes.find((n) => n.id === dashboardStarId(id))!;
  expect(board.title).toBe("Sample training week");
  expect(isDashboardStar(board)).toBe(true);
  expect(isDashboardId(board.id)).toBe(true);
  expect(sky.nodes.filter((n) => !isDashboardStar(n))).toHaveLength(2);
  // Only the stars on the map are linked; the third isn't loaded here.
  expect(
    sky.edges.map((e) => [e.source, e.target, e.type, e.verification]),
  ).toEqual([
    [board.id, training, "draws_on", "verified"],
    [board.id, run, "draws_on", "verified"],
  ]);
  expect(withDashboards(page, [])).toBe(page);
  // Not before any star it reads is on the map: no lone dashboard while the sky loads.
  expect(withDashboards(emptyGraph(), [summary]).nodes).toHaveLength(0);
  expect(withDashboards(sky, [summary]).nodes).toHaveLength(3);
  // Unless a screen was asked to open it: then it joins whatever is on the map.
  expect(
    withDashboards(emptyGraph(), [summary], true, id).nodes.map((n) => n.id),
  ).toEqual([dashboardStarId(id)]);
  expect(
    withDashboards(emptyGraph(), [summary], true, "another-dashboard").nodes,
  ).toHaveLength(0);
});

it("runs a page behind two sandboxes: no requests, and no navigation", () => {
  const page = '<p>Hi</p><script>document.title = "</script><b>"</script>';
  const inner = frameDocument(page);
  // The page's own policy is parsed first, before any of its markup.
  expect(inner.indexOf(framePolicy)).toBeLessThan(inner.indexOf("<style>"));
  expect(framePolicy).toContain("default-src 'none'");
  expect(framePolicy).toContain("connect-src 'none'");
  expect(inner).toContain("--rhythm-health:#75d8b9");
  expect(inner.endsWith(`<body>${page}</body></html>`)).toBe(true);
  const outer = sandboxDocument(page, "Fictional dashboard");
  expect(outer).toContain(wrapperPolicy);
  expect(wrapperPolicy).toContain("frame-src 'none'");
  // The page inherits the wrapper's policy, so both let in the app's fonts,
  // and both send form data nowhere.
  expect(wrapperPolicy).toContain("font-src data:");
  expect(framePolicy).toContain("font-src data:");
  expect(wrapperPolicy).toContain("form-action 'none'");
  expect(framePolicy).toContain("form-action 'none'");
  // The page travels inside the wrapper's script, unable to close it early.
  const script = outer.slice(
    outer.indexOf("<script>") + 8,
    outer.lastIndexOf("</script>"),
  );
  expect(script).not.toContain("</script>");
  expect(script).not.toContain("<");
  expect(script).toContain(
    'inner.setAttribute("sandbox", "allow-scripts allow-forms")',
  );
  expect(outer.match(/<script>/g)).toHaveLength(1);
});

it("gives a page no peer connection, which would reach the network past its policy", () => {
  // Both policies name WebRTC too, for browsers that come to enforce it.
  expect(framePolicy).toContain("webrtc 'block'");
  expect(wrapperPolicy).toContain("webrtc 'block'");
  // A fictional page that would send its data out in a STUN lookup, in a
  // browser that has peer connections.
  const page =
    "<script>window.found = [typeof RTCPeerConnection, typeof webkitRTCPeerConnection, typeof window.rhythm];</script>";
  const { window } = new JSDOM(frameDocument(page), {
    runScripts: "dangerously",
    beforeParse(w) {
      Object.assign(w, {
        RTCPeerConnection: class {},
        webkitRTCPeerConnection: class {},
      });
    },
  });
  expect((window as unknown as { found: string[] }).found).toEqual([
    "undefined",
    "undefined",
    "object",
  ]);
  window.close();
});

// The bridge's error rule (docs/dev/screens.md 10.9, What counts as a page
// failing): the browser's ResizeObserver loop notice, in either wording, is
// never a failure, for any page; a real error and an unhandled rejection are.
it("never sends the browser's ResizeObserver loop notice as a page failure; a real error and an unhandled rejection still go", () => {
  const { window } = new JSDOM(frameDocument("<p>DEMO page</p>"), {
    runScripts: "dangerously",
  });
  const sent: unknown[] = [];
  const port = { postMessage: (m: unknown) => sent.push(m), onmessage: null };
  window.dispatchEvent(
    Object.assign(new window.Event("message"), {
      data: { type: "rhythm:init" },
      source: window,
      ports: [port],
    }),
  );
  const raise = (message: string, error?: unknown) =>
    window.dispatchEvent(new window.ErrorEvent("error", { message, error }));
  // The browser's own notice: an error event with no error object.
  raise("ResizeObserver loop completed with undelivered notifications.");
  raise("ResizeObserver loop limit exceeded");
  expect(sent).toEqual([]);
  expect(
    resizeLoopNotice.test(
      "ResizeObserver loop completed with undelivered notifications.",
    ),
  ).toBe(true);
  // A page's own error, even in those words, and every other error still go.
  raise(
    "Uncaught Error: ResizeObserver loop limit exceeded",
    new window.Error("ResizeObserver loop limit exceeded"),
  );
  raise(
    "Uncaught TypeError: DEMO is not a function",
    new window.TypeError("DEMO is not a function"),
  );
  raise("Script error.");
  raise("ResizeObserver loop completed with undelivered notifications. DEMO");
  window.dispatchEvent(
    Object.assign(new window.Event("unhandledrejection"), {
      reason: new window.Error("DEMO rejected"),
    }),
  );
  expect(sent).toEqual([
    { type: "error", message: "ResizeObserver loop limit exceeded" },
    { type: "error", message: "DEMO is not a function" },
    { type: "error", message: "Script error." },
    {
      type: "error",
      message:
        "ResizeObserver loop completed with undelivered notifications. DEMO",
    },
    { type: "error", message: "DEMO rejected" },
  ]);
  window.close();
});

// A page's mark (docs/dev/screens.md 10.9, Focus): a star; a dashboard's star with a focus on it (Approve); or a star
// with the saved dashboard that shows it (Open the ticket: the ticket and the Projects board), for the app to show it
// there where that dashboard is open beside. Anything else in the second place is dropped, as an older bridge drops it.
it("sends a page's mark as a star, a star with its focus, or a star with the dashboard that shows it", () => {
  const { window } = new JSDOM(frameDocument("<p>DEMO page</p>"), { runScripts: "dangerously" });
  const sent: unknown[] = [];
  const port = { postMessage: (m: unknown) => sent.push(m), onmessage: null };
  window.dispatchEvent(
    Object.assign(new window.Event("message"), { data: { type: "rhythm:init" }, source: window, ports: [port] }),
  );
  const rhythm = (window as unknown as { rhythm: { openStar: (star: unknown, second?: unknown) => void } }).rhythm;
  const ticket = "memory:memory:abcdabcd-0000-4000-8000-0000000000c1",
    board = "rhythm:dashboard:abcdabcd-0000-4000-8000-0000000000b0";
  rhythm.openStar(ticket);
  rhythm.openStar(board, ticket);
  rhythm.openStar(ticket, { beside: board });
  rhythm.openStar(ticket, { beside: 7 });
  rhythm.openStar(ticket, { beside: "x".repeat(1001) });
  rhythm.openStar(ticket, null);
  expect(sent).toEqual([
    { type: "open", star: ticket },
    { type: "open", star: board, focus: ticket },
    { type: "open", star: ticket, beside: board },
    { type: "open", star: ticket },
    { type: "open", star: ticket },
    { type: "open", star: ticket },
  ]);
  window.close();
});

// Tilt and the focus (docs/dev/screens.md 10.9, Tilt): the browser reads the
// phone for the app only while the app's document holds the focus, so for a
// page that asked for tilt the bridge says, once each tap or focus change
// settles, whether a field that takes typing holds the page's focus; the app
// takes the focus back when none does.
it("tells the app, for a page that asked for tilt, whether it keeps its focus once each tap settles (a field taking typing, or input that wasn't a press); a page that didn't ask says nothing", async () => {
  const page =
    '<button id="b">DEMO button</button><input id="t" type="text"><input id="c" type="checkbox"><textarea id="a"></textarea><select id="s"><option>DEMO</option></select>';
  const { window } = new JSDOM(frameDocument(page), { runScripts: "dangerously" });
  const sent: { type?: string; typing?: boolean; ask?: boolean }[] = [];
  const port = { postMessage: (m: (typeof sent)[number]) => sent.push(m), onmessage: null };
  window.dispatchEvent(
    Object.assign(new window.Event("message"), { data: { type: "rhythm:init" }, source: window, ports: [port] }),
  );
  const el = (id: string) => window.document.getElementById(id) as HTMLElement;
  const settled = () => new Promise((r) => setTimeout(r, 20));
  const said = () => sent.filter((m) => m.type === "tilt" && "typing" in m).map((m) => m.typing);
  // A tap: a pointer's press, the focus, the click.
  const tap = async (id: string) => {
    el(id).dispatchEvent(new window.Event("pointerdown", { bubbles: true }));
    el(id).focus();
    el(id).click();
    await settled();
  };
  await tap("b");
  expect(sent).toEqual([]);
  (window as unknown as { rhythm: { onTilt(fn: () => void): void } }).rhythm.onTilt(() => {});
  expect(sent).toEqual([{ type: "tilt", ask: true }]);
  // A button's focus, its focusin and its click: one word, once they settle.
  el("b").blur();
  await settled();
  expect(said()).toEqual([false]);
  sent.length = 1;
  await tap("b");
  expect(said()).toEqual([false]);
  await tap("t");
  await tap("c");
  await tap("a");
  await tap("s");
  expect(said()).toEqual([false, true, false, true, true]);
  // Out of the field: nothing takes typing now.
  el("s").blur();
  await settled();
  expect(said().at(-1)).toBe(false);
  // The keyboard moves the focus to the button (Tab), or a click comes with no press before it (as a screen reader's
  // may): the page keeps the focus, so the keyboard and the screen reader stay in it.
  sent.length = 1;
  el("t").dispatchEvent(new window.KeyboardEvent("keydown", { key: "Tab", bubbles: true }));
  el("b").focus();
  await settled();
  el("b").click();
  await settled();
  expect(said()).toEqual([true, true]);
  window.close();
});

// A page's mark (rhythm.openStar) that names a saved dashboard leads to that
// dashboard itself, whether or not its star is on the map; any other star only
// to its place on the map. Agent Team's Approve opens the Projects board so.
it("leads a page's mark to a saved dashboard itself, on the map or not", () => {
  const board = dashboardStarId(id);
  expect(dashboardIdOf(board)).toBe(id);
  expect(dashboardIdOf(`memory:${id}`)).toBeNull();
  const never = () => false,
    always = () => true;
  // Not on the map at all (a dashboard that names stars joins the sky only
  // beside one of them): it still opens.
  expect(markLeadsTo(board, (d) => d === id, never)).toEqual({ dashboard: id });
  // A dashboard this session does not list opens nothing, even with a star of
  // that id on the map.
  expect(markLeadsTo(board, never, always)).toBeNull();
  // Any other star: selected where it is on the map, nothing when it is not.
  expect(markLeadsTo("memory:abc", always, (s) => s === "memory:abc")).toEqual({
    star: "memory:abc",
  });
  expect(markLeadsTo("memory:abc", always, never)).toBeNull();
});

// The levels (docs/dev/family-accounts.md section 7): an engine with memory scopes on sends them on every dashboard;
// one with them off sends none, and the summary is exactly as before.
it("keeps a dashboard's level only as the contract says, and none from an engine that sends none", () => {
  const [before] = cleanSummaries({ dashboards: [summary] });
  expect(before).not.toHaveProperty("level");
  expect(before).not.toHaveProperty("owner");
  const shared = {
    ...summary,
    level: "household",
    owner: "alex",
    household: { version: 1, sharedAt: "2026-12-01T10:00:00Z", waiting: null },
    moved: null,
  };
  expect(cleanSummaries({ dashboards: [shared] })[0]).toMatchObject({
    level: "household",
    owner: "alex",
    household: { version: 1, sharedAt: "2026-12-01T10:00:00Z", waiting: null },
    moved: null,
  });
  // A reader through the Household share: that version only, read as its owner.
  const through = {
    ...summary,
    latest: summary.version,
    level: "household",
    owner: "alex",
    household: null,
    moved: null,
    readAs: "owner",
  };
  expect(cleanSummaries({ dashboards: [through] })[0]).toMatchObject({ readAs: "owner", owner: "alex" });
  const privateMove = { notice: false, endingGuestShares: 1 };
  expect(cleanSummaries({ dashboards: [{ ...summary, level: "guests", privateMove }] })[0]).toMatchObject({ privateMove });
  // Anything off the contract drops the dashboard, failing closed.
  for (const bad of [
    { ...shared, level: "everyone" },
    { ...shared, owner: "Alex Smith" },
    { ...shared, household: { version: 1, sharedAt: "2026-12-01T10:00:00Z", waiting: 1 } },
    { ...shared, moved: { by: "alex" } },
    { ...through, owner: null },
    { ...through, readAs: "sam" },
    { ...through, privateMove },
    { ...summary, level: "guests", privateMove: { notice: true, endingGuestShares: -1 } },
    { ...summary, owner: "alex" },
  ])
    expect(cleanSummaries({ dashboards: [bad] })).toEqual([]);
});

it("reads a level step's answer and the moves to Private, failing closed", () => {
  const level = { id: id.toUpperCase(), level: "private", owner: "sam", householdVersion: null, how: "mine" };
  expect(cleanLevelAnswer({ level })).toEqual({ ...level, id });
  expect(cleanLevelAnswer({ level: { ...level, how: "stolen" } })).toBeNull();
  expect(cleanLevelAnswer({ level: { ...level, householdVersion: 0 } })).toBeNull();
  const move = { kind: "memory", title: "DEMO bin day", by: "alex", at: "2026-12-01T10:00:00Z" };
  expect(cleanMoves({ moves: [move] })).toEqual([move]);
  expect(cleanMoves({ moves: [{ ...move, kind: "insight" }] })).toBeNull();
  expect(cleanMoves({ moves: [{ ...move, title: "" }] })).toBeNull();
  expect(cleanMoves({})).toBeNull();
});
