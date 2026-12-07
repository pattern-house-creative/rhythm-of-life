import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { afterEach, expect, it, vi } from "vitest";
import { handleDashboards } from "../server/dashboards";
import { GET } from "../api/dashboards";
import { createDemoDashboards } from "../src/demoDashboards";
import { resetEngine } from "../server/engine";
import { allAppTools, withEngine } from "./engine";

afterEach(() => {
  vi.unstubAllEnvs();
});
// A fictional engine, reached with the one app token.
const configured = () => withEngine();
function rpc(payload: unknown) {
  return new Response(
    JSON.stringify({
      jsonrpc: "2.0",
      id: "rhythm-app",
      result: { structuredContent: payload },
    }),
    { headers: { "content-type": "application/json" } },
  );
}
const boards = createDemoDashboards();
const [summary] = boards.list();
const base = "http://rhythm.example.invalid/api/dashboards";
const ask = (query = "") => handleDashboards(new Request(base + query));
const sent = () =>
  JSON.parse(String(vi.mocked(fetch).mock.calls.at(-1)![1]?.body)).params;

it("lists dashboards with the app token, privately, and says when it couldn't", async () => {
  configured();
  vi.mocked(fetch).mockResolvedValueOnce(
    rpc({ dashboards: [summary, { ...summary, id: "bad" }] }),
  );
  const response = await ask();
  expect(response.status).toBe(200);
  expect(response.headers.get("cache-control")).toBe(
    "private, no-store, max-age=0",
  );
  expect(await response.json()).toEqual({ dashboards: [summary] });
  expect(sent()).toEqual({ name: "app_dashboards", arguments: {} });
  // A failed or unreadable read is unavailable, never an empty list, which would read as
  // every dashboard deleted (a screen's Home among them).
  vi.mocked(fetch).mockRejectedValueOnce(new Error("down"));
  const failed = await ask();
  expect(failed.status).toBe(502);
  expect(await failed.json()).not.toHaveProperty("dashboards");
  vi.mocked(fetch).mockResolvedValueOnce(rpc({ boards: [summary] }));
  expect((await ask()).status).toBe(502);
  // An engine with no dashboards answers an empty list.
  vi.mocked(fetch).mockResolvedValueOnce(rpc({ dashboards: [] }));
  expect(await (await ask()).json()).toEqual({ dashboards: [] });
});

it("opens one version and reads what its feeds hold now, sending only a checked id", async () => {
  configured();
  const dashboard = boards.get(summary.id, 1)!;
  vi.mocked(fetch).mockResolvedValueOnce(rpc({ dashboard }));
  const opened = await ask(`?id=${summary.id.toUpperCase()}&version=1`);
  expect(opened.status).toBe(200);
  expect(await opened.json()).toEqual({ dashboard });
  expect(sent()).toEqual({
    name: "app_dashboards",
    arguments: { id: summary.id, version: 1 },
  });
  const data = boards.data(summary.id)!;
  vi.mocked(fetch).mockResolvedValueOnce(rpc(data));
  const now = await ask(`?id=${summary.id}&data=1`);
  expect(await now.json()).toEqual(data);
  expect(sent()).toEqual({
    name: "app_dashboards",
    arguments: { id: summary.id, data: true },
  });
  // Another dashboard's answer, or a malformed one, is unavailable, never a lost-access 403.
  vi.mocked(fetch).mockResolvedValueOnce(
    rpc({
      dashboard: { ...dashboard, id: "00000000-0000-4000-8000-000000000001" },
    }),
  );
  expect((await ask(`?id=${summary.id}`)).status).toBe(502);
  vi.mocked(fetch).mockResolvedValueOnce(
    rpc({ ...data, feeds: { plan: { kind: "data" } } }),
  );
  expect((await ask(`?id=${summary.id}&data=1`)).status).toBe(502);
});

// A page of exactly `length` characters: a line, then a comment of `fill`.
const page = (length: number, fill: string) => {
  const head = "<p>DEMO page</p><!--",
    tail = "-->";
  return (
    head +
    fill.repeat(length).slice(0, length - head.length - tail.length) +
    tail
  );
};
// The engine's answer written as heavily as JSON can: < > & ' as six-byte
// escapes (the engine's answers write them as they are today), and control
// characters, which JSON writes as six-byte escapes itself.
const heavily = (structuredContent: unknown) =>
  new Response(
    JSON.stringify({
      jsonrpc: "2.0",
      id: "rhythm-app",
      result: { structuredContent },
    }).replace(
      /[<>&']/g,
      (c) => "\\u00" + c.charCodeAt(0).toString(16).toUpperCase(),
    ),
    { headers: { "content-type": "application/json" } },
  );

it("opens a page of 2,000,000 characters whole, however heavily the engine writes it, and not one more", async () => {
  configured();
  const dashboard = boards.get(summary.id, 1)!;
  for (const html of [
    page(2_000_000, "<>&'"),
    page(2_000_000, String.fromCharCode(1)),
  ]) {
    const answer = heavily({ dashboard: { ...dashboard, html } });
    // Each is over the old cap of 3,600,000 bytes: about six bytes a character.
    expect((await answer.clone().arrayBuffer()).byteLength).toBeGreaterThan(
      11_999_000,
    );
    vi.mocked(fetch).mockResolvedValueOnce(answer);
    const opened = await ask(`?id=${summary.id}&version=1`);
    expect(opened.status).toBe(200);
    expect((await opened.json()).dashboard.html).toBe(html);
  }
  // One character more is not a page: unavailable, as any malformed answer.
  vi.mocked(fetch).mockResolvedValueOnce(
    rpc({ dashboard: { ...dashboard, html: page(2_000_001, "<>&'") } }),
  );
  expect((await ask(`?id=${summary.id}&version=1`)).status).toBe(502);
  // One more pass: an ordinary page still opens.
  vi.mocked(fetch).mockResolvedValueOnce(rpc({ dashboard }));
  expect(await (await ask(`?id=${summary.id}&version=1`)).json()).toEqual({
    dashboard,
  });
});

it("reads a launcher card's preview from an engine that has it, and the full feeds from one that doesn't", async () => {
  const data = boards.data(summary.id)!;
  // An engine that lists `preview` among app_dashboards' arguments gets it with data.
  configured();
  resetEngine(allAppTools, { app_dashboards: ["id", "version", "data", "preview"] });
  vi.mocked(fetch).mockResolvedValueOnce(rpc(data));
  const now = await ask(`?id=${summary.id}&version=1&data=1&preview=1`);
  expect(now.status).toBe(200);
  expect(now.headers.get("cache-control")).toBe("private, no-store, max-age=0");
  expect(await now.json()).toEqual(data);
  expect(sent()).toEqual({
    name: "app_dashboards",
    arguments: { id: summary.id, version: 1, data: true, preview: true },
  });
  // The full read is asked for as before.
  vi.mocked(fetch).mockResolvedValueOnce(rpc(data));
  await ask(`?id=${summary.id}&data=1`);
  expect(sent()).toEqual({
    name: "app_dashboards",
    arguments: { id: summary.id, data: true },
  });
  // An older engine, which refuses an argument it doesn't list, reads the card the full feeds.
  resetEngine(allAppTools, { app_dashboards: ["id", "version", "data"] });
  vi.mocked(fetch).mockResolvedValueOnce(rpc(data));
  expect(await (await ask(`?id=${summary.id}&data=1&preview=1`)).json()).toEqual(data);
  expect(sent()).toEqual({
    name: "app_dashboards",
    arguments: { id: summary.id, data: true },
  });
});

it("refuses bad requests and answers nothing without the gate", async () => {
  for (const query of [
    "?id=nope",
    "?version=2",
    `?id=${summary.id}&version=0`,
    `?id=${summary.id}&data=yes`,
    `?id=${summary.id}&preview=1`,
    `?id=${summary.id}&data=1&preview=yes`,
    "?data=1",
    `?id=${summary.id}&html=1`,
  ])
    expect((await ask(query)).status).toBe(400);
  expect(fetch).not.toHaveBeenCalled();
  expect(await (await GET(new Request(base))).json()).toEqual({
    dashboards: [],
  });
  expect((await ask(`?id=${summary.id}`)).status).toBe(503);
  // POST carries one change; anything without a checked body is refused.
  expect(
    (await handleDashboards(new Request(base, { method: "POST" }))).status,
  ).toBe(400);
  expect(
    (await handleDashboards(new Request(base, { method: "DELETE" }))).status,
  ).toBe(405);
  expect(
    (
      await handleDashboards(
        new Request(base, { headers: { origin: "https://elsewhere.example" } }),
      )
    ).status,
  ).toBe(403);
  expect(fetch).not.toHaveBeenCalled();
});

// ----- Piece 3: arranging a dashboard and a map part's focused sky (docs/dev/screens.md 10.7).

const maps = boards.list()[2];
const layout = maps.layout!;
// An engine with piece 3 lists `layout` and `map` among app_dashboards' arguments.
const piece3 = () =>
  resetEngine(allAppTools, { app_dashboards: ["id", "layout", "map"] });
const post = (body: unknown) =>
  handleDashboards(
    new Request(base, {
      method: "POST",
      headers: { "content-type": "application/json" },
      body: JSON.stringify(body),
    }),
  );
it("sets and clears the fixture mark through the app dashboard tool", async () => {
  configured();
  for (const test of [true, false]) {
    vi.mocked(fetch).mockResolvedValueOnce(rpc({ id: summary.id, test }));
    const response = await post({ action: "test", id: summary.id, test });
    expect(await response.json()).toEqual({ test });
    expect(sent()).toEqual({
      name: "app_dashboards",
      arguments: { id: summary.id, test },
    });
  }
  expect(
    (await post({ action: "test", id: summary.id, test: "true" })).status,
  ).toBe(400);
});

const arranging = {
  action: "layout",
  id: maps.id,
  version: 1,
  layout,
  base: 0,
  note: "Moved the map",
};

it("saves an arrangement from an exact body to an engine that takes layouts, and never twice", async () => {
  configured();
  piece3();
  vi.mocked(fetch).mockResolvedValueOnce(
    rpc({ ok: true, layout, layoutRevision: 1 }),
  );
  const saved = await post(arranging);
  expect(await saved.json()).toEqual({
    ok: true,
    layout,
    layoutWhole: true,
    layoutRevision: 1,
  });
  expect(sent()).toEqual({
    name: "app_dashboards",
    arguments: {
      id: maps.id,
      version: 1,
      layout,
      base: 0,
      note: "Moved the map",
    },
  });
  // Changed since: the layout as it stands, to make the change on once more.
  vi.mocked(fetch).mockResolvedValueOnce(
    rpc({ ok: false, reason: "Changed since.", layout, layoutRevision: 4 }),
  );
  expect(await (await post(arranging)).json()).toMatchObject({
    ok: false,
    layoutRevision: 4,
  });
  // No answer: it may have been saved, and it isn't sent again; a screen's Undo of
  // it may be tried again later.
  const before = vi.mocked(fetch).mock.calls.length;
  vi.mocked(fetch).mockRejectedValueOnce(new Error("lost"));
  vi.spyOn(console, "warn").mockImplementation(() => {});
  expect(await (await post(arranging)).json()).toEqual({
    ok: false,
    reason: expect.stringMatching(/^The arrangement may have been saved/),
    transient: true,
  });
  expect(vi.mocked(fetch).mock.calls.length).toBe(before + 1);
});

it("refuses an arrangement that isn't one before it reaches the engine", async () => {
  configured();
  piece3();
  for (const body of [
    { ...arranging, extra: 1 },
    { ...arranging, base: -1 },
    { ...arranging, note: "" },
    { ...arranging, note: "two\nlines" },
    { ...arranging, id: "nope" },
    { ...arranging, layout: [] },
  ])
    expect((await post(body)).status).toBe(400);
  // A layout that breaks the rules says why, and changes nothing.
  const overlapping = {
    parts: layout.parts.map((p) => (p.id === "page" ? { ...p, x: 6 } : p)),
  };
  expect(
    await (await post({ ...arranging, layout: overlapping })).json(),
  ).toEqual({
    ok: false,
    reason: "The parts “map” and “page” overlap.",
  });
  expect(fetch).not.toHaveBeenCalled();
  // An engine whose tool list doesn't take layouts is never asked; that may change.
  resetEngine(allAppTools);
  expect(await (await post(arranging)).json()).toEqual({
    ok: false,
    reason: "This install's engine can't arrange dashboards yet.",
    transient: true,
  });
  expect(fetch).not.toHaveBeenCalled();
});

it("reads a map part's focused sky from an engine with piece 3 only", async () => {
  configured();
  const graph = JSON.parse(
    readFileSync(
      resolve(process.cwd(), "../contracts/fixtures/app_graph.example.json"),
      "utf8",
    ),
  );
  const query = `?id=${maps.id}&map=map&cursor=o:20`;
  expect((await ask(query)).status).toBe(503);
  expect(fetch).not.toHaveBeenCalled();
  piece3();
  vi.mocked(fetch).mockResolvedValueOnce(
    rpc({
      map: {
        part: "map",
        focus: { query: "walks" },
        matched: 42,
        ...graph,
        nextCursor: "o:40",
      },
    }),
  );
  const read = await ask(query);
  expect(read.status).toBe(200);
  expect(await read.json()).toMatchObject({
    map: {
      part: "map",
      focus: { query: "walks" },
      matched: 42,
      nextCursor: "o:40",
    },
  });
  expect(sent()).toEqual({
    name: "app_dashboards",
    arguments: { id: maps.id, map: "map", cursor: "o:20" },
  });
  for (const bad of [
    "?map=map",
    `?id=${maps.id}&map=Map`,
    `?id=${maps.id}&map=map&cursor=20`,
    // Past the engine's five digits, refused here rather than by the engine.
    `?id=${maps.id}&map=map&cursor=o:123456`,
    `?id=${maps.id}&cursor=o:20`,
    `?id=${maps.id}&map=map&data=1`,
  ])
    expect((await ask(bad)).status).toBe(400);
  // Another part's answer, or one that isn't a page of the map, is unavailable.
  vi.spyOn(console, "warn").mockImplementation(() => {});
  vi.mocked(fetch).mockResolvedValueOnce(
    rpc({ map: { part: "other", focus: null, matched: 0, ...graph } }),
  );
  expect((await ask(query)).status).toBe(502);
});

// The levels (docs/dev/family-accounts.md section 7): only to an engine that lists `level` and
// `moves`, which it does only with memory scopes on.
const levelled = ["id", "version", "level", "level=household", "level=private", "moves"];
const answered = (how: string, extra: Record<string, unknown> = {}) => ({
  level: {
    id: summary.id,
    level: "household",
    owner: "alex",
    householdVersion: 1,
    how,
    ...extra,
  },
});

it("takes a level step only from an engine that lists it, and tells a refusal in the engine's words", async () => {
  const step = post;
  configured();
  // With scopes off (no level in the listing) nothing reaches the engine.
  resetEngine(allAppTools, { app_dashboards: ["id", "version", "data"] });
  const off = await step({ action: "level", id: summary.id, level: "private" });
  expect(await off.json()).toEqual({
    ok: false,
    reason: "Sharing levels are off on this install.",
  });
  expect(fetch).not.toHaveBeenCalled();
  resetEngine(allAppTools, { app_dashboards: levelled });
  vi.mocked(fetch).mockResolvedValueOnce(rpc(answered("shared")));
  const shared = await step({
    action: "level",
    id: summary.id.toUpperCase(),
    level: "household",
    version: 1,
  });
  expect(await shared.json()).toEqual({ ok: true, ...answered("shared") });
  expect(sent()).toEqual({
    name: "app_dashboards",
    arguments: { id: summary.id, level: "household", version: 1 },
  });
  vi.mocked(fetch).mockResolvedValueOnce(
    rpc(answered("unshared", { level: "private", householdVersion: null })),
  );
  await step({ action: "level", id: summary.id, level: "private", expectedEnds: 0 });
  expect(sent()).toEqual({
    name: "app_dashboards",
    arguments: { id: summary.id, level: "private", expectedEnds: 0 },
  });
  // The engine's refusal, fit to show, passes on as it is.
  vi.mocked(fetch).mockResolvedValueOnce(
    rpc({ ok: false, reason: "Only its owner shares a Private dashboard with the Household." }),
  );
  expect(
    await (await step({ action: "level", id: summary.id, level: "household", version: 1 })).json(),
  ).toEqual({
    ok: false,
    reason: "Only its owner shares a Private dashboard with the Household.",
  });
  // A malformed answer may have moved it: the person is asked to look.
  vi.mocked(fetch).mockResolvedValueOnce(rpc(answered("sideways")));
  expect(
    (await (await step({ action: "level", id: summary.id, level: "private" })).json()).reason,
  ).toMatch(/may have been made/);
  // Shapes that aren't a step are refused before the engine.
  vi.mocked(fetch).mockClear();
  for (const bad of [
    { action: "level", id: summary.id, level: "household" },
    { action: "level", id: summary.id, level: "private", version: 1 },
    { action: "level", id: summary.id, level: "private", expectedEnds: -1 },
    { action: "level", id: summary.id, level: "guests" },
    { action: "level", id: "nope", level: "private" },
    { action: "level", id: summary.id, level: "household", version: 0 },
  ])
    expect((await step(bad)).status).toBe(400);
  expect(fetch).not.toHaveBeenCalled();
});

it("tells the moves to Private only with the levels on, and fails closed", async () => {
  configured();
  resetEngine(allAppTools, { app_dashboards: ["id", "version", "data"] });
  expect(await (await ask("?moves=1")).json()).toEqual({ moves: [], levels: false });
  expect(fetch).not.toHaveBeenCalled();
  resetEngine(allAppTools, { app_dashboards: levelled });
  const move = { kind: "dashboard", title: "DEMO Garden", by: "alex", at: "2026-12-01T10:00:00Z" };
  vi.mocked(fetch).mockResolvedValueOnce(rpc({ moves: [move, { ...move, by: "Not A Person" }] }));
  expect(await (await ask("?moves=1")).json()).toEqual({ moves: [], levels: true });
  vi.mocked(fetch).mockResolvedValueOnce(rpc({ moves: [move] }));
  expect(await (await ask("?moves=1")).json()).toEqual({ moves: [move], levels: true });
  expect(sent()).toEqual({ name: "app_dashboards", arguments: { moves: true } });
  for (const bad of ["?moves=2", `?moves=1&id=${summary.id}`, "?moves=1&pins=1"])
    expect((await ask(bad)).status).toBe(400);
});
