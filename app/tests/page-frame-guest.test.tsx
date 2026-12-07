import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, render, waitFor } from "@testing-library/react";
import { PageFrame } from "../src/PageFrame";
import type { WriteAnswer } from "../src/PageFrame";
import { takeFocus } from "../src/dashboardFocus";
import { dashboardStarId } from "../src/dashboards";
import type { DashboardData } from "../src/dashboards";

// The guest bridge (docs/dev/sharing.md, Guest bridge): a shared page runs in the same sealed frame with the same
// bridge, but nothing reaches past it. Nothing opens (a star or a link), tilt is reported unavailable and never read,
// edits are what the guest page says (on only while the share's guest changes are), there is no focus, and its writes
// go to the guest page, which sends them to the engine or refuses them. Without `guest` the
// household's frame is as it was (tests/tilt.test.tsx, tests/dashboardFocus.test.tsx). Everything is made up.

const shareId = "abcdabcd-0000-4000-8000-0000000000e1";
const board = "abcdabcd-0000-4000-8000-0000000000b0";
const ticket = "memory:memory:abcdabcd-0000-4000-8000-0000000000c1";
const sessionUrl = "https://t3.example.invalid/session/made-up";
const android =
  "Mozilla/5.0 (Linux; Android 14; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Mobile Safari/537.36";

const channels: MessageChannel[] = [];
const Channel = globalThis.MessageChannel;
let named: { mockRestore: () => void } | null = null;
beforeEach(() => {
  localStorage.clear();
  named = vi.spyOn(window.navigator, "userAgent", "get").mockImplementation(() => android);
  vi.stubGlobal("MessageChannel", class extends Channel { constructor() { super(); channels.push(this); } });
  vi.stubGlobal("IntersectionObserver", class {
    constructor(private fn: (es: { isIntersecting: boolean }[]) => void) {}
    observe() { this.fn([{ isIntersecting: true }]); }
    disconnect() {}
  });
});
afterEach(() => {
  named?.mockRestore();
  takeFocus(board);
});

const page = { id: shareId, version: 4, title: "Race Week", html: "<p>DEMO</p>" };
// What the share's feeds hold: a sessions feed with a link, so the household's frame would open it.
const data: DashboardData = {
  asOf: "2026-11-30T12:00:00Z",
  dashboard: { id: shareId, version: 4 },
  feeds: {
    team: { kind: "sessions", status: "ok", asOf: "2026-11-30T12:00:00Z", sessions: [{ link: sessionUrl }] },
  },
};

type Heard = { type: string; payload?: Record<string, unknown>; tilt?: unknown; id?: number; answer?: WriteAnswer };
async function frame(more: { guest?: boolean; still?: boolean; edits?: boolean; tilt?: boolean } = {}) {
  const before = channels.length;
  const calls = { open: vi.fn(), write: vi.fn((_n: string, _c: unknown, reply: (a: WriteAnswer) => void) => reply({ ok: false, reason: "Changes are off for guests." })) };
  const view = render(
    <PageFrame
      dashboard={page}
      data={data}
      edits={more.edits ?? false}
      drawn
      hidden={false}
      onDrawn={() => {}}
      onFail={() => {}}
      onStopped={() => {}}
      onOpenStar={calls.open}
      onWrite={calls.write}
      selection={{ revision: 2, values: { week: -1 } }}
      tilt={more.tilt}
      guest={more.guest}
      still={more.still}
    />,
  );
  await waitFor(() => expect(channels.length).toBeGreaterThan(before));
  const port = channels.at(-1)!.port2;
  const heard: Heard[] = [];
  port.onmessage = (e) => heard.push(e.data);
  await waitFor(() => expect(heard.some((m) => m.type === "data")).toBe(true));
  const say = (m: unknown) => act(async () => { port.postMessage(m); await new Promise((r) => setTimeout(r, 20)); });
  return { view, heard, calls, say };
}
const turn = () => act(async () => {
  window.dispatchEvent(Object.assign(new Event("devicemotion"), { accelerationIncludingGravity: { x: -6, y: 6, z: 0 } }));
  await new Promise((r) => setTimeout(r, 120));
});

describe("a shared page in a guest's frame", () => {
  it("hears its data with the share's id, edits off and no focus, and the guest's own selection", async () => {
    const f = await frame({ guest: true });
    const delivered = f.heard.find((m) => m.type === "data")!.payload!;
    expect(delivered).toEqual({
      feeds: data.feeds,
      asOf: data.asOf,
      dashboard: { id: shareId, version: 4, title: "Race Week" },
      mode: "full",
      edits: false,
      selection: { revision: 2, values: { week: -1 } },
      focus: null,
      focusAsked: 0,
      kept: null,
      returning: false,
      place: null,
    });
  });

  it("hears edits on only when the guest page says the share's changes are on for this guest", async () => {
    const f = await frame({ guest: true, edits: true });
    expect(f.heard.find((m) => m.type === "data")!.payload!.edits).toBe(true);
    expect(f.heard.find((m) => m.type === "data")!.payload!.focus).toBeNull();
  });

  it("opens nothing: a star only reaches onOpenStar, which says so, and no focus is held for the dashboard it names", async () => {
    const f = await frame({ guest: true });
    await f.say({ type: "open", star: dashboardStarId(board), focus: ticket });
    expect(f.calls.open).toHaveBeenCalledWith(dashboardStarId(board));
    expect(takeFocus(board)).toBeNull();
    // A star named with the dashboard that shows it: the star alone, nothing held.
    await f.say({ type: "open", star: ticket, beside: dashboardStarId(board) });
    expect(f.calls.open).toHaveBeenLastCalledWith(ticket);
    expect(takeFocus(board)).toBeNull();
  });

  it("a still frame (a snapshot's) opens nothing either: a star named beside a dashboard reaches onOpenStar alone, nothing held", async () => {
    const f = await frame({ still: true });
    await f.say({ type: "open", star: ticket, beside: dashboardStarId(board) });
    expect(f.calls.open).toHaveBeenLastCalledWith(ticket);
    expect(takeFocus(board)).toBeNull();
  });

  it("opens no link, not even one its own sessions feed gave, which the household's frame would open", async () => {
    const open = vi.spyOn(window, "open").mockImplementation(() => null);
    const guest = await frame({ guest: true });
    await guest.say({ type: "link", url: sessionUrl });
    expect(open).not.toHaveBeenCalled();
    guest.view.unmount();
    const household = await frame();
    await household.say({ type: "link", url: sessionUrl });
    expect(open).toHaveBeenCalledWith(sessionUrl, "_blank", "noopener,noreferrer");
  });

  it("tells a page that asks for tilt it isn't read here, on an Android phone too, never sends gravity, and keeps no switch", async () => {
    for (const tilt of [false, true]) {
      const f = await frame({ guest: true, tilt });
      await f.say({ type: "tilt", ask: true });
      await waitFor(() => expect(f.heard.filter((m) => m.type === "tilt").map((m) => m.tilt)).toEqual([{ available: false, on: false }]));
      await turn();
      await f.say({ type: "tilt", on: true });
      await turn();
      expect(f.heard.filter((m) => m.type === "tilt").map((m) => m.tilt)).toEqual([{ available: false, on: false }]);
      expect(localStorage.length).toBe(0);
      f.view.unmount();
    }
  });

  it("sends its writes to the guest page, whose refusal is what the page hears", async () => {
    const f = await frame({ guest: true });
    await f.say({ type: "write", id: 7, name: "log", change: { note: "made up" } });
    expect(f.calls.write).toHaveBeenCalledWith("log", { note: "made up" }, expect.any(Function));
    expect(f.heard.find((m) => m.type === "written")).toEqual({
      type: "written",
      id: 7,
      answer: { ok: false, reason: "Changes are off for guests." },
    });
  });
});
