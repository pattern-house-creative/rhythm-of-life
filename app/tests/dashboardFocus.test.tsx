import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, render, waitFor } from "@testing-library/react";
import { PageFrame } from "../src/PageFrame";
import { focusMs, forgetHandedFocus, handFocus, holdFocus, isFocus, receiveFocus, takeFocus } from "../src/dashboardFocus";
import { dashboardStarId } from "../src/dashboards";
import type { Dashboard, DashboardData } from "../src/dashboards";

// A focus (docs/dev/screens.md 10.9, Focus): a page that opens another dashboard names one thing on it to open at (Agent
// Team's Approve, a crate dropped on a planet's house: the Projects board at that ticket). The app holds it for that
// dashboard for a minute; the next frame of that dashboard to connect takes it, once, and hands it to its page with each
// delivery as `focus`, with how many focuses that frame has handed its page (`focusAsked`). Every dashboard and ticket
// is made up.

const board = "abcdabcd-0000-4000-8000-0000000000b0", team = "abcdabcd-0000-4000-8000-0000000000a0";
const ticket = "memory:memory:abcdabcd-0000-4000-8000-0000000000c1",
  other = "memory:memory:abcdabcd-0000-4000-8000-0000000000c2";

describe("a focus the app holds for a dashboard", () => {
  it("is a star's id only, taken once, and gone after a minute", () => {
    expect([isFocus(ticket), isFocus("rhythm:dashboard:abc"), isFocus("not a star"), isFocus("javascript:alert(1)"), isFocus("a".repeat(201)), isFocus(7)])
      .toEqual([true, true, false, false, false, false]);
    holdFocus(board, ticket, 1000);
    expect([takeFocus(board, 1000), takeFocus(board, 1000)]).toEqual([ticket, null]);
    holdFocus(board, "not a star", 1000);
    expect(takeFocus(board, 1000)).toBeNull();
    holdFocus(board, ticket, 1000);
    expect(takeFocus(board, 1000 + focusMs + 1)).toBeNull();
  });
});

// In the launcher each dashboard is a document of its own (launcherCards.ts): the focus goes there through this device's storage.
describe("a focus handed to another card", () => {
  const stored = () => localStorage.getItem("rhythm-of-life.focus");
  afterEach(() => localStorage.clear());
  it("is taken once, by its own dashboard alone, within the minute, and leaves nothing stored", () => {
    const now = Date.now();
    holdFocus(board, ticket, now);
    handFocus(board);
    expect(takeFocus(board, now)).toBeNull();
    expect([receiveFocus(team, now), takeFocus(team, now)]).toEqual([false, null]);
    expect([receiveFocus(board, now), takeFocus(board, now), stored(), receiveFocus(board, now)]).toEqual([true, ticket, null, false]);
    // Too late, whichever dashboard looks.
    holdFocus(board, ticket, now);
    handFocus(board);
    expect([receiveFocus(team, now + focusMs + 1), stored()]).toEqual([false, null]);
  });
  it("goes with the next one, with nothing named, and when everything is forgotten", () => {
    holdFocus(board, ticket);
    handFocus(board);
    handFocus(team);
    expect(stored()).toBeNull();
    holdFocus(board, ticket);
    handFocus(board);
    forgetHandedFocus();
    expect(receiveFocus(board)).toBe(false);
    for (const odd of ["not json", "7", JSON.stringify({ dashboard: board, star: "<b>not a star</b>", at: Date.now() }), JSON.stringify({ dashboard: board })]) {
      localStorage.setItem("rhythm-of-life.focus", odd);
      expect([receiveFocus(board), takeFocus(board)]).toEqual([false, null]);
    }
  });
});

const channels: MessageChannel[] = [];
const Channel = globalThis.MessageChannel;
beforeEach(() => {
  vi.stubGlobal("MessageChannel", class extends Channel { constructor() { super(); channels.push(this); } });
  vi.stubGlobal("IntersectionObserver", class { observe() {} disconnect() {} });
});
afterEach(() => { takeFocus(board); takeFocus(team); });

const dashboard = (id: string): Dashboard => ({ id, version: 2, title: "DEMO", html: "<p>DEMO</p>", feeds: [] }) as unknown as Dashboard;
const data = (id: string) => ({ asOf: "2026-11-30T12:00:00Z", dashboard: { id, version: 2 }, feeds: {} }) as unknown as DashboardData;
// A dashboard's frame as the app draws it, with its data: what its page hears, and a way to speak as the page.
async function frame(id: string, onOpenStar = vi.fn()) {
  const before = channels.length;
  const props = { edits: false, drawn: true, onDrawn() {}, onFail() {}, onStopped() {}, onWrite() {}, onOpenStar };
  render(<PageFrame dashboard={dashboard(id)} data={data(id)} hidden={false} {...props} />);
  await waitFor(() => expect(channels.length).toBeGreaterThan(before));
  const port = channels.at(-1)!.port2;
  const heard: { type: string; payload?: { focus?: string | null; focusAsked?: number } }[] = [];
  port.onmessage = (e) => heard.push(e.data);
  await waitFor(() => expect(heard.some((m) => m.type === "data")).toBe(true));
  return { heard, onOpenStar, say: (m: unknown) => act(async () => { port.postMessage(m); await new Promise((r) => setTimeout(r, 10)); }) };
}

describe("a page that opens a dashboard at one thing on it", () => {
  it("has the app hold the focus for that dashboard, whose next frame hands it to its page, once", async () => {
    const from = await frame(team);
    expect(from.heard.find((m) => m.type === "data")!.payload!.focus).toBeNull();
    await from.say({ type: "open", star: dashboardStarId(board), focus: ticket });
    expect(from.onOpenStar).toHaveBeenCalledWith(dashboardStarId(board));
    const opened = await frame(board);
    expect(opened.heard.filter((m) => m.type === "data").map((m) => m.payload!.focus)).toEqual([ticket]);
    // The first focus this frame handed its page: a count of 1 (a page with none hears 0).
    expect(opened.heard.find((m) => m.type === "data")!.payload!.focusAsked).toBe(1);
    expect(from.heard.find((m) => m.type === "data")!.payload!.focusAsked).toBe(0);
    // Taken: another frame of that dashboard opens at its top.
    const again = await frame(board);
    expect(again.heard.find((m) => m.type === "data")!.payload!).toMatchObject({ focus: null, focusAsked: 0 });
  });

  it("keeps no focus that isn't a star's id, nor one for a star that isn't a dashboard", async () => {
    const from = await frame(team);
    await from.say({ type: "open", star: dashboardStarId(board), focus: "<b>not a star</b>" });
    await from.say({ type: "open", star: ticket, focus: ticket });
    expect(from.onOpenStar.mock.calls).toEqual([[dashboardStarId(board)], [ticket]]);
    const opened = await frame(board);
    expect(opened.heard.find((m) => m.type === "data")!.payload!.focus).toBeNull();
  });
});

// Open the ticket on Agent Team: the ticket's star and the saved dashboard that shows it (the Projects board). The same
// as opening that board with the ticket as its focus (Approve's mark), so its host shows it in the board, wherever that is.
describe("a page that names a star and the dashboard that shows it", () => {
  it("opens that dashboard with the star as its focus, and only for a star's id with a dashboard's star", async () => {
    const from = await frame(team);
    await from.say({ type: "open", star: ticket, beside: dashboardStarId(board) });
    expect(from.onOpenStar.mock.calls).toEqual([[dashboardStarId(board)]]);
    const opened = await frame(board);
    expect(opened.heard.find((m) => m.type === "data")!.payload!).toMatchObject({ focus: ticket, focusAsked: 1 });
    // Beside something that is no dashboard's star, a dashboard's own star beside another, or a star that can't be a
    // focus: a star like any other, and nothing held.
    await from.say({ type: "open", star: ticket, beside: other });
    await from.say({ type: "open", star: dashboardStarId(team), beside: dashboardStarId(board) });
    await from.say({ type: "open", star: "<b>not a star</b>", beside: dashboardStarId(board) });
    expect(from.onOpenStar.mock.calls.slice(1)).toEqual([[ticket], [dashboardStarId(team)], ["<b>not a star</b>"]]);
    expect([takeFocus(board), takeFocus(team)]).toEqual([null, null]);
  });
});

// Dashboards side by side (docs/dev/screens.md): the dashboard a page opens may be open already, in another pane, whose
// frame has handed its page data. Asked by its host (focusAsk), that frame takes a focus held since and hands its page
// the data it has again with it; with none held it sends nothing.
describe("a frame open already when a page opens its dashboard at one thing", () => {
  it("takes the focus when its host asks, and hands it to its page with the data it has", async () => {
    const props = { edits: false, drawn: true, onDrawn() {}, onFail() {}, onStopped() {}, onWrite() {}, onOpenStar: vi.fn() };
    // The same version and the same read throughout, as a pane that only shows a page's mark has them.
    const shown = dashboard(board), read = data(board);
    const before = channels.length;
    const view = render(<PageFrame dashboard={shown} data={read} hidden={false} {...props} />);
    await waitFor(() => expect(channels.length).toBeGreaterThan(before));
    const heard: { type: string; payload?: { focus?: string | null; focusAsked?: number } }[] = [];
    channels.at(-1)!.port2.onmessage = (e) => heard.push(e.data);
    await waitFor(() => expect(heard.some((m) => m.type === "data")).toBe(true));
    const sent = () => heard.filter((m) => m.type === "data").map((m) => m.payload!.focus);
    expect(sent()).toEqual([null]);
    // Asked with nothing held: nothing is sent.
    view.rerender(<PageFrame dashboard={shown} data={read} hidden={false} {...props} focusAsk={1} />);
    await new Promise((r) => setTimeout(r, 20));
    expect(sent()).toEqual([null]);
    // Another pane's page opened this dashboard at a ticket.
    holdFocus(board, ticket);
    view.rerender(<PageFrame dashboard={shown} data={read} hidden={false} {...props} focusAsk={2} />);
    await waitFor(() => expect(sent()).toEqual([null, ticket]));
    // Taken: it is the focus from now on, and no other frame finds it held.
    expect(takeFocus(board)).toBeNull();
  });

  // A second Approve on the same ticket, in a pane whose page has shown it already: the same star again, with a count
  // that went up, so a page tells it from the data read again; a refresh keeps the count as it was.
  it("counts each focus it hands its page, the same star again included, and never a refresh", async () => {
    const props = { edits: false, drawn: true, onDrawn() {}, onFail() {}, onStopped() {}, onWrite() {}, onOpenStar: vi.fn() };
    const shown = dashboard(board);
    holdFocus(board, ticket);
    const before = channels.length;
    const view = render(<PageFrame dashboard={shown} data={data(board)} hidden={false} {...props} />);
    // The feeds read again (a new read) is a refresh; the same read with a new ask only hands a focus.
    const again = data(board);
    await waitFor(() => expect(channels.length).toBeGreaterThan(before));
    const heard: { type: string; payload?: { focus?: string | null; focusAsked?: number } }[] = [];
    channels.at(-1)!.port2.onmessage = (e) => heard.push(e.data);
    const sent = () => heard.filter((m) => m.type === "data").map((m) => [m.payload!.focus, m.payload!.focusAsked]);
    await waitFor(() => expect(sent()).toEqual([[ticket, 1]]));
    // The feeds read again: the same focus, the same count.
    view.rerender(<PageFrame dashboard={shown} data={again} hidden={false} {...props} />);
    await waitFor(() => expect(sent()).toEqual([[ticket, 1], [ticket, 1]]));
    // Approve on the same ticket again, from another pane.
    holdFocus(board, ticket);
    view.rerender(<PageFrame dashboard={shown} data={again} hidden={false} {...props} focusAsk={1} />);
    await waitFor(() => expect(sent()).toEqual([[ticket, 1], [ticket, 1], [ticket, 2]]));
    // Asked again with nothing held: nothing more is sent, and the count stays.
    view.rerender(<PageFrame dashboard={shown} data={again} hidden={false} {...props} focusAsk={2} />);
    await new Promise((r) => setTimeout(r, 20));
    expect(sent()).toEqual([[ticket, 1], [ticket, 1], [ticket, 2]]);
    // Another ticket after it.
    holdFocus(board, other);
    view.rerender(<PageFrame dashboard={shown} data={again} hidden={false} {...props} focusAsk={3} />);
    await waitFor(() => expect(sent().at(-1)).toEqual([other, 3]));
  });
});
