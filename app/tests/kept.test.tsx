import { JSDOM } from "jsdom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, render, waitFor } from "@testing-library/react";
import { PageFrame } from "../src/PageFrame";
import { frameDocument } from "../src/dashboardFrame";
import type { Dashboard, DashboardData } from "../src/dashboards";
import { forgetKept, keptBytes, savedKept, saveKept } from "../src/kept";

// What a dashboard's page keeps on this device (docs/dev/screens.md 10.9, Kept): one small plain value per dashboard, kept
// by the app outside the sealed frame, handed back with each delivery to the open full page and to no other frame, and
// forgotten when someone else signs in (tests/sign-in-page.test.tsx). Everything here is made up.

const id = "abcdabcd-0000-4000-8000-0000000000f1";
const other = "abcdabcd-0000-4000-8000-0000000000f2";
const key = (board: string) => `rhythm-of-life.kept.${board}`;
const filters = { v: 1, state: ["ready"], sort: "recent" };

const channels: MessageChannel[] = [];
const Channel = globalThis.MessageChannel;
beforeEach(() => {
  localStorage.clear();
  vi.stubGlobal("MessageChannel", class extends Channel { constructor() { super(); channels.push(this); } });
});
afterEach(() => vi.restoreAllMocks());

describe("what a page keeps on this device", () => {
  it("is plain JSON of at most 4 KB for its dashboard; null forgets it, and anything else is ignored", () => {
    expect(savedKept(id)).toBeNull();
    saveKept(id, JSON.stringify(filters));
    expect(savedKept(id)).toEqual(filters);
    expect(savedKept(other)).toBeNull();
    // Not JSON text, no text at all, or too long (in UTF-8, so a short string of long characters too): what was kept stays.
    for (const bad of ["{not json", "", undefined, 7, { state: ["done"] }, JSON.stringify("x".repeat(keptBytes)), JSON.stringify("é".repeat(keptBytes / 2))]) {
      saveKept(id, bad);
      expect(savedKept(id)).toEqual(filters);
    }
    const largest = "x".repeat(keptBytes - 2);
    saveKept(id, JSON.stringify(largest));
    expect(savedKept(id)).toBe(largest);
    saveKept(id, "null");
    expect([savedKept(id), localStorage.getItem(key(id))]).toEqual([null, null]);
    // A value in storage that no longer reads is nothing kept.
    localStorage.setItem(key(id), "{broken");
    expect(savedKept(id)).toBeNull();
  });

  it("is all forgotten at once, and nothing else in the browser is", () => {
    saveKept(id, JSON.stringify(filters));
    saveKept(other, "[1]");
    localStorage.setItem("rhythm-of-life.tilt." + id, "off");
    forgetKept();
    expect([savedKept(id), savedKept(other), localStorage.length]).toEqual([null, null, 1]);
  });

  it("works without storage: nothing is kept, and nothing throws", () => {
    vi.stubGlobal("localStorage", new Proxy({}, { get() { throw new Error("DEMO storage is off"); } }));
    expect(() => saveKept(id, JSON.stringify(filters))).not.toThrow();
    expect(savedKept(id)).toBeNull();
    expect(() => forgetKept()).not.toThrow();
  });
});

const board = (at = id) => ({ id: at, version: 2, title: "DEMO board", html: "<p>DEMO</p>", feeds: [] }) as unknown as Dashboard;
const read = (at = id): DashboardData => ({ asOf: "2026-12-06T12:00:00Z", dashboard: { id: at, version: 2 }, feeds: {} });
async function frame(more: { keep?: boolean; guest?: boolean; still?: boolean; at?: string } = {}) {
  const before = channels.length;
  const props = { edits: false, drawn: true, hidden: false, onDrawn() {}, onFail() {}, onStopped() {}, onOpenStar() {}, onWrite() {} };
  const draw = (data: DashboardData) => (
    <PageFrame dashboard={board(more.at)} data={data} keep={more.keep} guest={more.guest} still={more.still} {...props} />
  );
  const view = render(draw(read(more.at)));
  await waitFor(() => expect(channels.length).toBeGreaterThan(before));
  const port = channels.at(-1)!.port2;
  const heard: { type: string; payload?: { kept?: unknown } }[] = [];
  port.onmessage = (e) => heard.push(e.data);
  const deliveries = () => heard.filter((m) => m.type === "data").map((m) => m.payload!.kept);
  await waitFor(() => expect(deliveries().length).toBeGreaterThan(0));
  return {
    view, deliveries,
    refresh: () => view.rerender(draw(read(more.at))),
    say: (m: unknown) => act(async () => { port.postMessage(m); await new Promise((r) => setTimeout(r, 10)); }),
  };
}

describe("a dashboard's page and what it keeps", () => {
  it("gets it back with each delivery to the open page, the first one after a reload included, each dashboard its own", async () => {
    const f = await frame({ keep: true });
    expect(f.deliveries()).toEqual([null]);
    await f.say({ type: "keep", value: JSON.stringify(filters) });
    expect(localStorage.getItem(key(id))).toBe(JSON.stringify(filters));
    f.refresh();
    await waitFor(() => expect(f.deliveries()).toEqual([null, filters]));
    f.view.unmount();
    const again = await frame({ keep: true });
    expect(again.deliveries()).toEqual([filters]);
    again.view.unmount();
    const elsewhere = await frame({ keep: true, at: other });
    expect(elsewhere.deliveries()).toEqual([null]);
    elsewhere.view.unmount();
    // Forgotten when the page says so; a message that holds no such text changes nothing.
    const last = await frame({ keep: true });
    await last.say({ type: "keep", value: filters });
    await last.say({ type: "keep" });
    expect(savedKept(id)).toEqual(filters);
    await last.say({ type: "keep", value: "null" });
    expect(localStorage.length).toBe(0);
  });

  it("is null, and keeps nothing, in every other frame: a guest's, a snapshot's, a draft in Studio", async () => {
    saveKept(id, JSON.stringify(filters));
    for (const more of [{ guest: true }, { still: true }, {}, { keep: true, guest: true }, { keep: true, still: true }]) {
      const f = await frame(more);
      expect(f.deliveries()).toEqual([null]);
      await f.say({ type: "keep", value: JSON.stringify({ state: ["done"] }) });
      await f.say({ type: "keep", value: "null" });
      expect(savedKept(id)).toEqual(filters);
      f.view.unmount();
    }
  });
});

it("the bridge's rhythm.keep sends plain JSON text of at most 4 KB, and drops what isn't", () => {
  const { window } = new JSDOM(frameDocument("<p>DEMO page</p>"), { runScripts: "dangerously" });
  const sent: unknown[] = [];
  const rhythm = (window as unknown as { rhythm: { keep: (value?: unknown) => void } }).rhythm;
  // Before the app's channel there is nowhere to send it.
  rhythm.keep(filters);
  window.dispatchEvent(
    Object.assign(new window.Event("message"), {
      data: { type: "rhythm:init" }, source: window, ports: [{ postMessage: (m: unknown) => sent.push(m), onmessage: null }],
    }),
  );
  rhythm.keep(filters);
  rhythm.keep(null);
  const round: Record<string, unknown> = {};
  round.self = round;
  for (const bad of [undefined, () => 1, round, "x".repeat(keptBytes)]) rhythm.keep(bad);
  expect(sent).toEqual([
    { type: "keep", value: JSON.stringify(filters) },
    { type: "keep", value: "null" },
  ]);
  window.close();
});
