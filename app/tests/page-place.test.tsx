import { JSDOM } from "jsdom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, render, waitFor } from "@testing-library/react";
import type { Dashboard, DashboardData } from "../src/dashboards";
import { frameDocument } from "../src/dashboardFrame";
import { demoInstance } from "../src/instance";
import { keptBytes } from "../src/kept";
import { launcherReturns, launcherTarget } from "../src/launcherNavigation";

// Where an open dashboard was left in the launcher's reader (docs/dev/screens.md 10.9, Place): kept per dashboard, put
// back only when the launcher brought the page back, and forgotten with the login. The scrolling itself is measured in a
// real browser (tests/page-place-browser.py). Everything here is made up.

const id = "abcdabcd-0000-4000-8000-0000000000f1";
const other = "abcdabcd-0000-4000-8000-0000000000f2";
const ticket = "memory:memory:abcdabcd-0000-4000-8000-0000000000f3";
const key = (board: string) => `rhythm-of-life.place.${board}`;
const open = { tab: "work", ticket: "t1" };

// The app's own modules, fresh for each test as for each document; `reader` says how the launcher opened it.
async function app(reader?: { returning: boolean; at?: string }, scope?: string) {
  vi.resetModules();
  const place = await import("../src/pagePlace");
  const { setInstance } = await import("../src/instance");
  setInstance({ ...demoInstance, mode: "live", ...(scope ? { readScope: scope } : {}) });
  if (reader) place.keepPlaces(reader.at ?? id, reader.returning);
  return place;
}

const channels: MessageChannel[] = [];
const Channel = globalThis.MessageChannel;
beforeEach(() => {
  localStorage.clear();
  vi.stubGlobal("MessageChannel", class extends Channel { constructor() { super(); channels.push(this); } });
});
afterEach(() => vi.restoreAllMocks());

it("reads the launcher's return mark after the id, and nothing else as one", () => {
  const at = `#rhythm-launcher=dashboard:${id}`;
  const target = { kind: "dashboard", id };
  expect([launcherTarget(at), launcherReturns(at)]).toEqual([target, false]);
  expect([launcherTarget(`${at}&return=1`), launcherReturns(`${at}&return=1`)]).toEqual([target, true]);
  // An id's own "&" is percent-encoded, so it is never the mark; and only the one mark at the end is.
  const star = "#rhythm-launcher=star:drive%3Aa%26return%3D1";
  expect(launcherTarget(star)).toEqual({ kind: "star", id: "drive:a&return=1" });
  for (const hash of ["", "&return=1", "#&return=1", star, `${at}&return=0`, `${at}&return=1&x`, `${at}?return=1`])
    expect(launcherReturns(hash)).toBe(false);
  // A mark with no id opens nothing.
  expect(launcherTarget("#rhythm-launcher=dashboard:&return=1")).toBeNull();
});

describe("a dashboard's place on this device", () => {
  it("keeps the scroll, the arranged column's and the page's own small value, each without the others", async () => {
    const place = await app({ returning: false });
    place.savePlace(id, { top: 812.6 });
    place.savePlace(id, { page: JSON.stringify(open) });
    place.savePlace(id, { column: 40 });
    expect(place.savedPlace(id)).toEqual({ top: 813, column: 40, page: open });
    expect(place.savedPlace(other)).toEqual({ top: 0, column: 0, page: null });
    // What is no distance, no JSON text, or too long, is ignored: what was kept stays.
    for (const bad of [{ top: "9" }, { top: undefined }, { page: "{no" }, { page: open }, { page: JSON.stringify("x".repeat(keptBytes)) }, { page: JSON.stringify("é".repeat(keptBytes / 2)) }])
      place.savePlace(id, bad);
    expect(place.savedPlace(id)).toEqual({ top: 813, column: 40, page: open });
    for (const [top, kept] of [[-5, 0], [Number.POSITIVE_INFINITY, 0], [1e12, 10_000_000]]) {
      place.savePlace(id, { top });
      expect(place.savedPlace(id).top).toBe(kept);
    }
    // The start of a page that gave nothing is no record at all.
    place.savePlace(id, { top: 0 });
    place.savePlace(id, { column: 0 });
    place.savePlace(id, { page: "null" });
    expect(localStorage.getItem(key(id))).toBeNull();
    // A record that no longer reads is the start.
    for (const broken of ["{broken", "7", "[]", '{"top":"9","column":null}']) {
      localStorage.setItem(key(id), broken);
      expect(place.savedPlace(id)).toEqual({ top: 0, column: 0, page: null });
    }
  });

  it("is forgotten at once when access is lost, and a page on its way out leaves nothing after it", async () => {
    for (const event of ["observatory-access-lost", "rhythm:reader-denied"]) {
      const place = await app({ returning: true });
      place.savePlace(id, { top: 500 });
      place.savePlace(other, { page: JSON.stringify(open) });
      localStorage.setItem("rhythm-of-life.kept." + id, "{}");
      window.dispatchEvent(new Event(event));
      expect(Object.keys(localStorage)).toEqual(["rhythm-of-life.kept." + id]);
      place.savePlace(id, { top: 700 });
      expect(localStorage.getItem(key(id))).toBeNull();
      // Nor is the return still owed: opened again after that, it opens at its start, and keeps its place from there.
      expect(place.openPlace(id, false)).toBeNull();
      place.savePlace(id, { top: 90 });
      expect(place.savedPlace(id).top).toBe(90);
      localStorage.clear();
    }
    // Going offline is no loss of access.
    const place = await app({ returning: false });
    place.savePlace(id, { top: 500 });
    window.dispatchEvent(new Event("offline"));
    expect(place.savedPlace(id).top).toBe(500);
  });

  it("is one login's: another read scope forgets every one, and an unread household decides nothing", async () => {
    let place = await app({ returning: false }, "a".repeat(32));
    place.savePlace(id, { top: 500 });
    place.savePlace(other, { top: 60 });
    place = await app({ returning: true }, "a".repeat(32));
    expect(place.openPlace(id, false)).toMatchObject({ top: 500 });
    const { setInstance } = await import("../src/instance");
    setInstance(demoInstance);
    expect(place.savedPlace(id).top).toBe(500);
    place = await app({ returning: true }, "b".repeat(32));
    expect(place.openPlace(id, false)).toBeNull();
    expect(localStorage.getItem(key(other))).toBeNull();
    // Signed out to the household view, where there is no scope at all.
    place.savePlace(id, { top: 500 });
    place = await app({ returning: true });
    expect(place.openPlace(id, false)).toBeNull();
    expect(Object.keys(localStorage)).toEqual([]);
  });

  it("is forgotten when someone else signs in on this browser, with what pages kept", async () => {
    const place = await app({ returning: false });
    const { keepLogin } = await import("../src/signInState");
    const who = (name: string) => ({ available: true, required: false, person: { id: name, name }, screen: null, admin: false });
    keepLogin(who("alex"));
    place.savePlace(id, { top: 500 });
    keepLogin(who("alex"));
    expect(place.savedPlace(id).top).toBe(500);
    keepLogin(who("sam"));
    expect(localStorage.getItem(key(id))).toBeNull();
  });

  it("works without storage, and keeps nothing outside the launcher's reader", async () => {
    let place = await app();
    place.savePlace(id, { top: 500 });
    expect([place.placesKept(), localStorage.length, place.openPlace(id, false), place.columnToReturnTo(id)]).toEqual([false, 0, null, 0]);
    place = await app({ returning: true });
    vi.stubGlobal("localStorage", new Proxy({}, { get() { throw new Error("DEMO storage is off"); } }));
    expect(() => { place.savePlace(id, { top: 5 }); place.forgetPlace(id); place.forgetPlaces(); }).not.toThrow();
    expect(place.savedPlace(id)).toEqual({ top: 0, column: 0, page: null });
  });
});

const board = (at = id, version = 2) => ({ id: at, version, title: "DEMO board", html: "<p>DEMO</p>", feeds: [] }) as unknown as Dashboard;
const read = (at = id, version = 2): DashboardData => ({ asOf: "2026-12-06T12:00:00Z", dashboard: { id: at, version }, feeds: {} });
type Told = { returning: boolean; place: unknown; scroll: number | null | undefined; focus: string | null };
async function frame(more: { keep?: boolean; guest?: boolean; still?: boolean; at?: string; version?: number } = { keep: true }) {
  const { PageFrame } = await import("../src/PageFrame");
  const before = channels.length;
  const props = { edits: false, drawn: true, hidden: false, onDrawn() {}, onFail() {}, onStopped() {}, onOpenStar() {}, onWrite() {} };
  const draw = (data: DashboardData, focusAsk?: number) => (
    <PageFrame dashboard={board(more.at, more.version)} data={data} keep={more.keep} guest={more.guest} still={more.still} focusAsk={focusAsk} {...props} />
  );
  const view = render(draw(read(more.at, more.version)));
  await waitFor(() => expect(channels.length).toBeGreaterThan(before));
  const port = channels.at(-1)!.port2;
  const heard: { type: string; scroll?: number | null; payload?: Omit<Told, "scroll"> }[] = [];
  port.onmessage = (e) => heard.push(e.data);
  const told = (): Told[] => heard.filter((m) => m.type === "data")
    .map((m) => ({ returning: m.payload!.returning, place: m.payload!.place, scroll: m.scroll, focus: m.payload!.focus }));
  await waitFor(() => expect(told().length).toBeGreaterThan(0));
  return {
    view, told,
    refresh: async (focusAsk?: number) => {
      const n = told().length;
      view.rerender(draw(read(more.at, more.version), focusAsk));
      await waitFor(() => expect(told().length).toBeGreaterThan(n));
    },
    say: (m: unknown) => act(async () => { port.postMessage(m); await new Promise((r) => setTimeout(r, 10)); }),
  };
}
const afresh = { returning: false, place: null, scroll: null, focus: null };
const back = { returning: true, place: open, scroll: 640, focus: null };
const leave = async (at = id) => {
  const f = await frame({ keep: true, at });
  await f.say({ type: "ready" });
  await f.say({ type: "scroll", top: 640 });
  await f.say({ type: "place", value: JSON.stringify(open) });
  f.view.unmount();
};

describe("a dashboard's page and its place", () => {
  it("is told of a marked return with its place, until it has drawn, and never again in that document", async () => {
    await app({ returning: false });
    await leave();
    await app({ returning: true });
    const f = await frame();
    await f.refresh();
    expect(f.told()).toEqual([back, back]);
    await f.say({ type: "ready" });
    await f.refresh();
    expect(f.told().at(-1)).toEqual(afresh);
    // It is where it was: killed again before anything is touched, it comes back there again.
    expect(JSON.parse(localStorage.getItem(key(id))!)).toEqual({ top: 640, column: 0, page: open });
    f.view.unmount();
    // The same dashboard opened again here, from a mark on another page, is opened afresh.
    const again = await frame();
    expect(again.told()).toEqual([afresh]);
    again.view.unmount();
  });

  it("opens at its start without the mark, and that opening's place is the one a later return finds", async () => {
    await app({ returning: false });
    await leave();
    await app({ returning: false });
    const f = await frame();
    expect(f.told()).toEqual([afresh]);
    f.view.unmount();
    await app({ returning: true });
    const later = await frame();
    expect(later.told()).toEqual([{ returning: true, place: null, scroll: 0, focus: null }]);
    later.view.unmount();
  });

  it("goes back in the version that draws, when the newest one doesn't, and only in the dashboard that was brought back", async () => {
    await app({ returning: false });
    await leave();
    await leave(other);
    await app({ returning: true });
    const elsewhere = await frame({ keep: true, at: other });
    expect(elsewhere.told()).toEqual([afresh]);
    elsewhere.view.unmount();
    const broken = await frame({ keep: true, version: 3 });
    expect(broken.told()).toEqual([back]);
    await broken.say({ type: "error", message: "DEMO stopped" });
    broken.view.unmount();
    const before = await frame();
    expect(before.told()).toEqual([back]);
    before.view.unmount();
  });

  it("gives way to a focus asked for now", async () => {
    await app({ returning: false });
    await leave();
    await app({ returning: true });
    const { holdFocus } = await import("../src/dashboardFocus");
    holdFocus(id, ticket);
    const f = await frame();
    expect(f.told()).toEqual([{ ...afresh, focus: ticket }]);
    f.view.unmount();
    // And to one asked for before the page that came back has drawn.
    await leave();
    await app({ returning: true });
    const pending = await frame();
    expect(pending.told()).toEqual([back]);
    (await import("../src/dashboardFocus")).holdFocus(id, ticket);
    await pending.refresh(1);
    expect(pending.told().at(-1)).toEqual({ ...afresh, focus: ticket });
    pending.view.unmount();
  });

  it("is neither told nor kept in any other frame: a guest's, a still, a draft in Studio, the web app's own", async () => {
    await app({ returning: false });
    await leave();
    const was = localStorage.getItem(key(id));
    for (const more of [{ guest: true }, { still: true }, {}, { keep: true, guest: true }, { keep: true, still: true }]) {
      await app({ returning: true });
      const f = await frame(more);
      expect(f.told()).toEqual([{ ...afresh, scroll: undefined }]);
      await f.say({ type: "scroll", top: 3 });
      await f.say({ type: "place", value: "null" });
      expect(localStorage.getItem(key(id))).toBe(was);
      f.view.unmount();
    }
    await app();
    const web = await frame();
    expect(web.told()).toEqual([{ ...afresh, scroll: undefined }]);
    await web.say({ type: "scroll", top: 3 });
    expect(localStorage.getItem(key(id))).toBe(was);
    web.view.unmount();
  });

  it("is apart from what the page keeps: neither overwrites the other", async () => {
    await app({ returning: false });
    const f = await frame();
    await f.say({ type: "keep", value: '{"sort":"recent"}' });
    await f.say({ type: "place", value: JSON.stringify(open) });
    await f.say({ type: "keep", value: "null" });
    expect(Object.keys(localStorage)).toEqual([key(id)]);
    await f.say({ type: "keep", value: '{"sort":"recent"}' });
    await f.say({ type: "place", value: "null" });
    expect(Object.keys(localStorage)).toEqual(["rhythm-of-life.kept." + id]);
    f.view.unmount();
  });
});

describe("the bridge", () => {
  const start = (html = "<script>window.got=[];rhythm.onData((d)=>{got.push([d.returning,d.place])})</script>") => {
    const { window } = new JSDOM(frameDocument(html), { runScripts: "dangerously", pretendToBeVisual: true });
    const sent: { type: string; top?: number }[] = [];
    const port = { postMessage: (m: { type: string }) => sent.push(m), onmessage: null as null | ((e: { data: unknown }) => void) };
    const went: unknown[] = [];
    let height = 2000;
    Object.defineProperty(window, "scrollTo", { value: (to: { top: number }) => { went.push(to); Object.defineProperty(window, "scrollY", { value: to.top, configurable: true }); } });
    Object.defineProperty(window.document.documentElement, "scrollHeight", { get: () => height });
    Object.defineProperty(window.document.documentElement, "clientHeight", { value: 800 });
    window.dispatchEvent(Object.assign(new window.Event("message"), { data: { type: "rhythm:init" }, source: window, ports: [port] }));
    const scroll = (top: number) => {
      Object.defineProperty(window, "scrollY", { value: top, configurable: true });
      window.document.dispatchEvent(new window.Event("scroll"));
    };
    const deliver = (message: object) => port.onmessage!({ data: { type: "data", payload: {}, ...message } });
    return { window, sent, went, scroll, deliver, grow: (to: number) => { height = to; }, places: () => sent.filter((m) => m.type === "scroll").map((m) => m.top) };
  };
  const rest = (ms: number) => new Promise((r) => setTimeout(r, ms));

  it("sends rhythm.place as plain JSON text of at most 4 KB, and drops what isn't", () => {
    const { window, sent } = start();
    const rhythm = (window as unknown as { rhythm: { place: (value?: unknown) => void } }).rhythm;
    for (const value of [open, null, undefined, () => 1, "x".repeat(keptBytes)]) rhythm.place(value);
    expect(sent).toEqual([{ type: "place", value: JSON.stringify(open) }, { type: "place", value: "null" }]);
    window.close();
  });

  it("says where a scroll came to rest, once, and only where the app follows it", async () => {
    const quiet = start();
    quiet.deliver({});
    quiet.scroll(300);
    const f = start();
    f.deliver({ scroll: null });
    await rest(20);
    for (const top of [100, 200, 300.4]) f.scroll(top);
    await rest(300);
    f.scroll(300);
    await rest(300);
    expect([f.places(), f.went, quiet.places()]).toEqual([[300], [], []]);
    // Left before the scroll rested: said as the page is hidden.
    f.scroll(450);
    Object.defineProperty(f.window.document, "hidden", { value: true });
    f.window.document.dispatchEvent(new f.window.Event("visibilitychange"));
    expect(f.places()).toEqual([300, 450]);
    f.window.close();
    quiet.window.close();
  });

  it("goes back once the first delivery has drawn, before it says so, and not at a later one", async () => {
    const f = start();
    f.deliver({ scroll: 700 });
    await rest(20);
    expect(f.went).toEqual([{ top: 700, behavior: "instant" }]);
    expect(f.sent.map((m) => m.type)).toEqual(["ready"]);
    f.deliver({ scroll: 700 });
    await rest(20);
    expect(f.went).toHaveLength(1);
    f.window.close();
  });

  it("waits for a page still growing, and lands at the end of one that grew shorter", async () => {
    const f = start();
    f.grow(900);
    f.deliver({ scroll: 700 });
    await rest(60);
    expect(f.went.at(-1)).toEqual({ top: 100, behavior: "instant" });
    f.grow(2000);
    await rest(60);
    expect(f.went.at(-1)).toEqual({ top: 700, behavior: "instant" });
    const n = f.went.length;
    f.window.close();
    const short = start();
    short.grow(900);
    short.deliver({ scroll: 700 });
    await rest(2200);
    expect(short.went.at(-1)).toEqual({ top: 100, behavior: "instant" });
    const given = short.went.length;
    short.grow(2000);
    await rest(60);
    // Given up: a page that grows later stays where the person sees it, and landing at its end was no scroll of theirs.
    expect([short.went.length, short.places(), f.went.length]).toEqual([given, [], n]);
    short.window.close();
  });

  it("stops as soon as the person touches the page", async () => {
    for (const touch of ["pointerdown", "touchstart", "wheel", "keydown"]) {
      const f = start();
      f.grow(900);
      f.deliver({ scroll: 700 });
      await rest(40);
      f.window.document.body.dispatchEvent(new f.window.Event(touch, { bubbles: true }));
      const n = f.went.length;
      f.grow(2000);
      await rest(40);
      expect(f.went).toHaveLength(n);
      f.scroll(20);
      await rest(260);
      expect(f.places()).toEqual([20]);
      f.window.close();
    }
  });
});
