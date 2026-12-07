import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, render, waitFor } from "@testing-library/react";
import { PageFrame } from "../src/PageFrame";
import type { Dashboard } from "../src/dashboards";
import {
  fromMotion,
  fromOrientation,
  onScreen,
  saveTilt,
  savedTilt,
  takeFocusBack,
  tiltAvailable,
  wakeSensors,
  watchTilt,
} from "../src/tilt";

// Tilt for a page that asks (docs/dev/screens.md 10.9, Tilt): the app reads the phone's tilt outside the frame and hands
// the page gravity in the screen's plane, only on Android, only while the page asked, its dashboard is open, shown and on
// screen, and only with the person's switch on (kept per dashboard on this device) and less motion not asked for.

const android = "Mozilla/5.0 (Linux; Android 14; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Mobile Safari/537.36";
const iphone = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1";
const windows = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36";

const near = (v: { x: number; y: number }, x: number, y: number) => {
  expect(v.x).toBeCloseTo(x, 2);
  expect(v.y).toBeCloseTo(y, 2);
};
// What watchTilt hands on: gravity in the screen's plane, or null when the app can't read the phone now.
type Reading = { x: number; y: number } | null;

describe("the device's tilt, read by the app", () => {
  it("is read on Android only: by the platform a browser names, else by its user agent; never on an iPhone or a computer", () => {
    expect(tiltAvailable(android, undefined)).toBe(true);
    expect(tiltAvailable(iphone, undefined)).toBe(false);
    expect(tiltAvailable(windows, undefined)).toBe(false);
    expect(tiltAvailable(windows, { platform: "Android" })).toBe(true);
    expect(tiltAvailable(android, { platform: "Windows" })).toBe(false);
    expect(tiltAvailable(android, { platform: "" })).toBe(true);
  });

  it("is gravity in the screen's plane: down the screen held upright, nothing lying flat, to the low side turned, against the screen as drawn now", () => {
    // devicemotion's accelerationIncludingGravity is what the device feels: up, against gravity.
    near(fromMotion({ x: 0, y: 9.81 }), 0, 1);
    near(fromMotion({ x: 0, y: 0 }), 0, 0);
    // Its right edge lowered 45 degrees: gravity half across the screen to the right.
    near(fromMotion({ x: -6.94, y: 6.94 }), 0.71, 0.71);
    near(fromOrientation(90, 0), 0, 1);
    near(fromOrientation(0, 0), 0, 0);
    near(fromOrientation(45, 45), 0.5, 0.71);
    // Turned anticlockwise onto its side (its left edge down): with auto-rotate on, the drawing turns too (angle 90) and
    // it reads upright; with it off (angle 0), the robots' floors slope to the left.
    const side = fromMotion({ x: 9.81, y: 0 });
    near(onScreen(side, 90), 0, 1);
    near(onScreen(side, 0), -1, 0);
    near(onScreen(fromMotion({ x: -9.81, y: 0 }), 270), 0, 1);
  });

  it("is kept on this device per dashboard as the person switched it, on by default", () => {
    const id = "abcdabcd-0000-4000-8000-0000000000a1";
    expect(savedTilt(id)).toBe(true);
    saveTilt(id, false);
    expect([savedTilt(id), localStorage.getItem(`rhythm-of-life.tilt.${id}`)]).toEqual([false, "off"]);
    expect(savedTilt("abcdabcd-0000-4000-8000-0000000000a2")).toBe(true);
    saveTilt(id, true);
    expect([savedTilt(id), localStorage.getItem(`rhythm-of-life.tilt.${id}`)]).toEqual([true, null]);
  });

  it("is sent smoothed, only when it moved, at most ten times a second, ending on where the phone is", () => {
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout", "performance", "Date"] });
    try {
      const sent: Reading[] = [];
      const stop = watchTilt((v) => void sent.push(v));
      const feel = (x: number, y: number) =>
        window.dispatchEvent(Object.assign(new Event("devicemotion"), { accelerationIncludingGravity: { x, y, z: 0 } }));
      feel(0, 9.81);
      expect(sent).toEqual([{ x: 0, y: 1 }]);
      // Still: nothing more.
      for (let i = 0; i < 20; i++) { vi.advanceTimersByTime(16); feel(0, 9.81); }
      expect(sent.length).toBe(1);
      // Turned: at most one each 100 ms while it moves, and the last place once it stops.
      for (let i = 0; i < 30; i++) { vi.advanceTimersByTime(16); feel(-9.81, 0); }
      expect(sent.length).toBeGreaterThan(2);
      expect(sent.length).toBeLessThanOrEqual(1 + Math.ceil((30 * 16) / 100) + 1);
      vi.advanceTimersByTime(200);
      // Within a step of where the phone is.
      expect([Math.abs(sent.at(-1)!.x - 1) <= 0.02, Math.abs(sent.at(-1)!.y) <= 0.02]).toEqual([true, true]);
      const count = sent.length;
      stop();
      feel(0, 9.81);
      vi.advanceTimersByTime(200);
      expect(sent.length).toBe(count);
    } finally {
      vi.useRealTimers();
    }
  });
});

describe("a gravity sensor, where the browser has one", () => {
  class FakeSensor extends EventTarget {
    static made: FakeSensor[] = [];
    x: number | null = null;
    y: number | null = null;
    started = false;
    stopped = false;
    constructor(public options: unknown) { super(); FakeSensor.made.push(this); }
    start() { this.started = true; }
    stop() { this.stopped = true; }
    read(x: number, y: number) { this.x = x; this.y = y; this.dispatchEvent(new Event("reading")); }
  }
  const feel = (x: number, y: number) =>
    window.dispatchEvent(Object.assign(new Event("devicemotion"), { accelerationIncludingGravity: { x, y, z: 0 } }));
  // Where the focus is: in the app's own document (as a browser gives a sensor its readings), in a page's frame (a tap on
  // the page: the window blurs and the frame is the active element), or in no document of the app's (another app).
  const pageFrame = document.createElement("iframe");
  let focus: "app" | "frame" | "away" = "app";
  const move = (to: typeof focus) => {
    const was = focus;
    focus = to;
    if (was === "app" && to !== "app") window.dispatchEvent(new Event("blur"));
    if (to === "app" && was !== "app") window.dispatchEvent(new Event("focus"));
  };
  let spies: { mockRestore: () => void }[] = [];
  // In the app's document, its own active element (the body, or one of its own the test focuses).
  const active = Object.getOwnPropertyDescriptor(Document.prototype, "activeElement")!.get!;
  beforeEach(() => {
    FakeSensor.made = [];
    vi.stubGlobal("GravitySensor", FakeSensor);
    focus = "app";
    spies = [
      vi.spyOn(document, "hasFocus").mockImplementation(() => focus !== "away"),
      vi.spyOn(document, "activeElement", "get").mockImplementation(() => (focus === "frame" ? pageFrame : active.call(document))),
    ];
  });
  afterEach(() => { for (const s of spies) s.mockRestore(); });

  it("is read ten times a second against the screen as drawn once it reads; motion events until then, none after", () => {
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout", "performance", "Date"] });
    try {
      const sent: Reading[] = [];
      const stop = watchTilt((v) => void sent.push(v));
      const [s] = FakeSensor.made;
      expect([s.options, s.started]).toEqual([{ frequency: 10, referenceFrame: "screen" }, true]);
      // Before the sensor reads, motion events count, so tilt never waits on it.
      feel(0, 9.81);
      expect(sent).toEqual([{ x: 0, y: 1 }]);
      vi.advanceTimersByTime(100);
      s.read(-6.94, 6.94);
      expect(sent).toEqual([{ x: 0, y: 1 }, { x: 0.71, y: 0.71 }]);
      vi.advanceTimersByTime(100);
      feel(9.81, 0);
      vi.advanceTimersByTime(500);
      expect(sent.length).toBe(2);
      stop();
      expect(s.stopped).toBe(true);
    } finally {
      vi.useRealTimers();
    }
  });

  it("ends on the sensor's last reading, which comes only when the phone moves", () => {
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout", "performance", "Date"] });
    try {
      const sent: Reading[] = [];
      const stop = watchTilt((v) => void sent.push(v));
      const [s] = FakeSensor.made;
      s.read(-6.94, 6.94);
      vi.advanceTimersByTime(100);
      // Held upright again, then still: one reading, and no more.
      s.read(0, 9.81);
      vi.advanceTimersByTime(500);
      expect(sent).toEqual([{ x: 0.71, y: 0.71 }, { x: 0, y: 1 }]);
      stop();
    } finally {
      vi.useRealTimers();
    }
  });

  it("leaves motion events on when it fails, or starts and never reads within a second, and brings them back when it fails after reading", () => {
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout", "performance", "Date"] });
    try {
      for (const fail of [(s: FakeSensor) => s.dispatchEvent(new Event("error")), () => vi.advanceTimersByTime(1000)]) {
        const sent: Reading[] = [];
        const stop = watchTilt((v) => void sent.push(v));
        const s = FakeSensor.made.at(-1)!;
        fail(s);
        expect(s.stopped).toBe(true);
        feel(0, 9.81);
        vi.advanceTimersByTime(200);
        feel(-9.81, 0);
        vi.advanceTimersByTime(2000);
        expect(sent[0]).toEqual({ x: 0, y: 1 });
        expect(sent.length).toBeGreaterThan(1);
        stop();
      }
      const sent: Reading[] = [];
      const stop = watchTilt((v) => void sent.push(v));
      const s = FakeSensor.made.at(-1)!;
      s.read(0, 9.81);
      s.dispatchEvent(new Event("error"));
      vi.advanceTimersByTime(200);
      feel(-9.81, 0);
      vi.advanceTimersByTime(200);
      expect(sent.at(-1)!.x).toBeGreaterThan(0);
      stop();
    } finally {
      vi.useRealTimers();
    }
  });

  // Within a step of {x, y}: where the smoothed motion events end.
  const about = (v: Reading | undefined, x: number, y: number) =>
    expect([Math.abs(v!.x - x) <= 0.02, Math.abs(v!.y - y) <= 0.02]).toEqual([true, true]);

  it("goes on after a tap in the page once the focus is back: the sensor falls silent with no error and the motion events hold the last reading meanwhile, so nothing is taken until then; the motion events carry it at once after, and stop again once the sensor reads", () => {
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout", "performance", "Date"] });
    try {
      const sent: Reading[] = [];
      const stop = watchTilt((v) => void sent.push(v));
      const [s] = FakeSensor.made;
      // Its left edge lowered: the robots slide left.
      s.read(6.94, 6.94);
      expect(sent).toEqual([{ x: -0.71, y: 0.71 }]);
      feel(0, 9.81);
      vi.advanceTimersByTime(500);
      expect(sent.length).toBe(1);
      // A tap on a robot: the focus moves into the page's frame, and the sensor says nothing more, with no error. The
      // motion events still come, with the reading the browser held when it stopped (or, in an older browser, a real
      // one): neither is taken. The app takes the focus back within a moment (PageFrame), and nothing was sent.
      move("frame");
      for (let i = 0; i < 10; i++) { vi.advanceTimersByTime(16); feel(-6.94, 6.94); }
      expect(sent.length).toBe(1);
      move("app");
      vi.advanceTimersByTime(1000);
      expect(sent.length).toBe(1);
      // Back in the app's document, held upright now: the motion events carry it at once.
      for (let i = 0; i < 40; i++) { vi.advanceTimersByTime(16); feel(0, 9.81); }
      vi.advanceTimersByTime(200);
      about(sent.at(-1), 0, 1);
      // Another app takes the focus, and the app gets it back: the motion events again, until the sensor reads again.
      move("away");
      move("app");
      for (let i = 0; i < 40; i++) { vi.advanceTimersByTime(16); feel(-9.81, 0); }
      vi.advanceTimersByTime(200);
      about(sent.at(-1), 1, 0);
      expect([FakeSensor.made.length, s.stopped]).toEqual([1, false]);
      s.read(0, 9.81);
      vi.advanceTimersByTime(200);
      expect(sent.at(-1)).toEqual({ x: 0, y: 1 });
      const count = sent.length;
      for (let i = 0; i < 20; i++) { vi.advanceTimersByTime(16); feel(9.81, 0); }
      vi.advanceTimersByTime(500);
      expect(sent.length).toBe(count);
      stop();
    } finally {
      vi.useRealTimers();
    }
  });

  it("levels the page once the focus stays away (a field in the page taking typing, another app): what is heard then is the reading held, not news, from the sensor or the motion events; back, the next reading is sent whatever it is", () => {
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout", "performance", "Date"] });
    try {
      for (const where of ["frame", "away"] as const) {
        const sent: Reading[] = [];
        const stop = watchTilt((v) => void sent.push(v));
        const s = FakeSensor.made.at(-1)!;
        s.read(6.94, 6.94);
        move(where);
        // The motion events keep coming with the reading held when the browser stopped reading for the app.
        for (let i = 0; i < 18; i++) { vi.advanceTimersByTime(16); feel(6.94, 6.94); }
        expect(sent).toEqual([{ x: -0.71, y: 0.71 }]);
        vi.advanceTimersByTime(20);
        expect(sent).toEqual([{ x: -0.71, y: 0.71 }, null]);
        for (let i = 0; i < 100; i++) { vi.advanceTimersByTime(16); feel(-6.94, 6.94); }
        expect(sent.length).toBe(2);
        // Back in the app: the next reading, the same as the last one sent, is sent all the same.
        move("app");
        s.read(6.94, 6.94);
        expect(sent).toEqual([{ x: -0.71, y: 0.71 }, null, { x: -0.71, y: 0.71 }]);
        stop();
      }
      // A document that has had no focus since reading started (the launcher's web view before it is touched) is not
      // counted away: what it hears is taken.
      focus = "away";
      const sent: Reading[] = [];
      const stop = watchTilt((v) => void sent.push(v));
      feel(-6.94, 6.94);
      vi.advanceTimersByTime(1000);
      expect(sent).toEqual([{ x: 0.71, y: 0.71 }]);
      stop();
    } finally {
      vi.useRealTimers();
    }
  });

  it("says once when it can't read the phone now (nothing heard while the motion events carry it), then sends the next reading whatever it is; a still phone's sensor is no loss", () => {
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout", "performance", "Date"] });
    try {
      const sent: Reading[] = [];
      const stop = watchTilt((v) => void sent.push(v));
      const [s] = FakeSensor.made;
      s.read(6.94, 6.94);
      // Held still with the focus here: its sensor sends nothing more, and that is no loss.
      vi.advanceTimersByTime(10_000);
      expect(sent).toEqual([{ x: -0.71, y: 0.71 }]);
      // The focus in the page's frame, where the browser reads nothing for the app, and not given back: a moment later,
      // no reading, once.
      move("frame");
      vi.advanceTimersByTime(290);
      expect(sent.length).toBe(1);
      vi.advanceTimersByTime(20);
      expect(sent).toEqual([{ x: -0.71, y: 0.71 }, null]);
      vi.advanceTimersByTime(10_000);
      expect(sent.length).toBe(2);
      // Back in the app, the sensor's reading, the same as before, is sent all the same.
      move("app");
      s.read(6.94, 6.94);
      expect(sent).toEqual([{ x: -0.71, y: 0.71 }, null, { x: -0.71, y: 0.71 }]);
      stop();
      // With motion events alone, the same: none for a second and a half, no reading; the next one is sent as it is.
      vi.stubGlobal("GravitySensor", undefined);
      const alone: Reading[] = [];
      const stopAlone = watchTilt((v) => void alone.push(v));
      feel(-6.94, 6.94);
      vi.advanceTimersByTime(1600);
      expect(alone).toEqual([{ x: 0.71, y: 0.71 }, null]);
      feel(-6.94, 6.94);
      expect(alone).toEqual([{ x: 0.71, y: 0.71 }, null, { x: 0.71, y: 0.71 }]);
      stopAlone();
    } finally {
      vi.useRealTimers();
    }
  });

  it("offers what it could not deliver again until it is delivered, so a still phone's reading reaches the page once the curtain lifts", () => {
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout", "performance", "Date"] });
    try {
      let open = false;
      const sent: Reading[] = [];
      const stop = watchTilt((v) => (open ? void sent.push(v) : false));
      const [s] = FakeSensor.made;
      s.read(6.94, 6.94);
      vi.advanceTimersByTime(1000);
      expect(sent).toEqual([]);
      open = true;
      vi.advanceTimersByTime(100);
      expect(sent).toEqual([{ x: -0.71, y: 0.71 }]);
      vi.advanceTimersByTime(5000);
      expect(sent.length).toBe(1);
      stop();
    } finally {
      vi.useRealTimers();
    }
  });

  it("gives a sensor that never read its second only while the focus is in the app's document (it can't read elsewhere)", () => {
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout", "performance", "Date"] });
    try {
      // Back on the dashboard with the focus still in its page's frame, from a tap before: nothing it hears is taken (the
      // browser reads nothing for the app there), so the page hears that the app can't read the phone now.
      focus = "frame";
      const sent: Reading[] = [];
      const stop = watchTilt((v) => void sent.push(v));
      const [s] = FakeSensor.made;
      for (let i = 0; i < 100; i++) { vi.advanceTimersByTime(30); feel(0, 9.81); }
      expect([s.stopped, sent]).toEqual([false, [null]]);
      move("app");
      vi.advanceTimersByTime(999);
      expect(s.stopped).toBe(false);
      vi.advanceTimersByTime(1);
      expect(s.stopped).toBe(true);
      // The motion events carry it with the focus back.
      feel(0, 9.81);
      expect(sent).toEqual([null, { x: 0, y: 1 }]);
      stop();
    } finally {
      vi.useRealTimers();
    }
  });

  it("comes back after leaving the app with the focus in the page: every sensor stays silent with no error while the browser keeps the focus in the frame, so the page levels; with the window's focus back and no element of the app's focused, the browser is asked again, and the next reading is sent", () => {
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout", "performance", "Date"] });
    // Each time the browser is asked again: a hidden element of the app's takes the focus (wakeSensors).
    const asked: Element[] = [];
    const note = (e: Event) => { if ((e.target as Element).getAttribute?.("aria-hidden") === "true") asked.push(e.target as Element); };
    document.addEventListener("focusin", note);
    try {
      let sent: Reading[] = [];
      let stop = watchTilt((v) => void sent.push(v));
      FakeSensor.made[0].read(6.94, 6.94);
      expect(sent).toEqual([{ x: -0.71, y: 0.71 }]);
      // A tap in the page, and the person leaves the app before the app took the focus back: the document hides, and
      // PageFrame stops reading.
      move("frame");
      stop();
      // Back: the browser puts the focus back into the page's frame, with no focus event for the app's window, and
      // PageFrame reads afresh. Nothing at all is heard (the browser suspends every sensor of the app's document, and
      // its motion events with it), and nothing errs: the page hears once that the app can't read the phone now.
      sent = [];
      stop = watchTilt((v) => void sent.push(v));
      const s = FakeSensor.made[1];
      vi.advanceTimersByTime(1600);
      expect([sent, s.stopped, asked.length]).toEqual([[null], false, 0]);
      // The focus back in the app's document (PageFrame takes it back): a task later the browser is asked again, once,
      // and the element is gone, the focus on the app's body as before.
      move("app");
      expect(asked.length).toBe(0);
      vi.advanceTimersByTime(0);
      expect([asked.length, asked[0].isConnected, document.activeElement]).toEqual([1, false, document.body]);
      // The sensor reads again: sent whatever it is.
      s.read(0, 9.81);
      expect(sent).toEqual([null, { x: 0, y: 1 }]);
      // One more pass: the next move is sent, and nothing else moved (no new sensor, no other ask, no other null).
      vi.advanceTimersByTime(200);
      s.read(-6.94, 6.94);
      expect(sent).toEqual([null, { x: 0, y: 1 }, { x: 0.71, y: 0.71 }]);
      expect([FakeSensor.made.length, s.stopped, asked.length]).toEqual([2, false, 1]);
      // An element of the app's holding the focus (a search box) is never asked for it: another app comes and goes.
      const box = document.body.appendChild(document.createElement("input"));
      box.focus();
      move("away");
      move("app");
      vi.advanceTimersByTime(10);
      expect([asked.length, document.activeElement]).toEqual([1, box]);
      box.remove();
      stop();
    } finally {
      document.removeEventListener("focusin", note);
      vi.useRealTimers();
    }
  });
});

describe("the app taking the focus back from a page's frame", () => {
  // A browser's blur() on the frame holding the focus gives it to the app's document (its body); jsdom keeps it on the
  // frame, so here it goes through an element of the app's to the body.
  const setUp = () => {
    const pane = document.body.appendChild(document.createElement("div"));
    const el = pane.appendChild(document.createElement("iframe"));
    const via = document.body.appendChild(document.createElement("button"));
    el.blur = () => { if (document.activeElement === el) { via.focus(); via.blur(); } };
    const asked: Element[] = [];
    const note = (e: Event) => { if ((e.target as Element).getAttribute?.("aria-hidden") === "true") asked.push(e.target as Element); };
    document.addEventListener("focusin", note);
    return { pane, el, asked, done: () => { document.removeEventListener("focusin", note); pane.remove(); via.remove(); } };
  };

  it("moves it to the app's document, then asks the browser again: a hidden element beside the frame takes the focus and gives it up at once; nothing when the frame doesn't hold it or the window hasn't the focus", () => {
    const { pane, el, asked, done } = setUp();
    const windowFocus = vi.spyOn(document, "hasFocus").mockImplementation(() => true);
    try {
      el.focus();
      expect(takeFocusBack(el)).toBe(true);
      expect(document.activeElement).toBe(document.body);
      expect(asked.length).toBe(1);
      const [n] = asked as HTMLElement[];
      expect([n.tagName, n.tabIndex, n.isConnected, pane.children.length]).toEqual(["SPAN", -1, false, 1]);
      // One more pass: the frame no longer holds it, so nothing moves and nothing is asked.
      expect(takeFocusBack(el)).toBe(false);
      expect([asked.length, document.activeElement]).toEqual([1, document.body]);
      // Another app has the focus: the frame keeps it, nothing asked.
      el.focus();
      windowFocus.mockImplementation(() => false);
      expect(takeFocusBack(el)).toBe(false);
      expect([document.activeElement, asked.length]).toEqual([el, 1]);
      // An element of the app's holding the focus is never asked for it.
      const box = pane.appendChild(document.createElement("input"));
      box.focus();
      expect(wakeSensors(pane)).toBe(false);
      expect([document.activeElement, asked.length, pane.children.length]).toEqual([box, 1, 2]);
    } finally {
      windowFocus.mockRestore();
      done();
    }
  });
});

// The page's side of the channel, and the frame's place on screen as an IntersectionObserver would say it.
const channels: MessageChannel[] = [];
const Channel = globalThis.MessageChannel;
let sights: ((es: { isIntersecting: boolean }[]) => void)[] = [];
const sight = (on: boolean) => act(() => { for (const fn of sights) fn([{ isIntersecting: on }]); });
let agent = android, named: { mockRestore: () => void } | null = null;
beforeEach(() => {
  agent = android;
  sights = [];
  localStorage.clear();
  named = vi.spyOn(window.navigator, "userAgent", "get").mockImplementation(() => agent);
  vi.stubGlobal("MessageChannel", class extends Channel { constructor() { super(); channels.push(this); } });
  vi.stubGlobal("IntersectionObserver", class {
    constructor(fn: (es: { isIntersecting: boolean }[]) => void) { sights.push(fn); }
    observe() {}
    disconnect() {}
  });
});
afterEach(() => {
  named?.mockRestore();
  document.documentElement.classList.remove("privacy-curtain");
  Object.defineProperty(document, "visibilityState", { value: "visible", configurable: true });
});

const board = (id = "abcdabcd-0000-4000-8000-000000000001"): Dashboard =>
  ({ id, version: 2, title: "DEMO tower", html: "<p>DEMO</p>", feeds: [] }) as unknown as Dashboard;
async function frame({ dashboard = board(), tilt = true, hidden = false } = {}) {
  const before = channels.length;
  const props = { data: null, edits: false, drawn: true, onDrawn() {}, onFail() {}, onStopped() {}, onOpenStar() {}, onWrite() {} };
  const view = render(<PageFrame dashboard={dashboard} hidden={hidden} tilt={tilt} {...props} />);
  await waitFor(() => expect(channels.length).toBeGreaterThan(before));
  const port = channels.at(-1)!.port2;
  const heard: { type: string; tilt?: { available: boolean; on: boolean; x?: number; y?: number } }[] = [];
  port.onmessage = (e) => heard.push(e.data);
  const tilts = () => heard.filter((m) => m.type === "tilt").map((m) => m.tilt);
  return {
    view, tilts,
    say: (m: unknown) => act(async () => { port.postMessage(m); await new Promise((r) => setTimeout(r, 10)); }),
    rerender: (more: { hidden?: boolean }) => view.rerender(<PageFrame dashboard={dashboard} hidden={more.hidden ?? hidden} tilt={tilt} {...props} />),
  };
}
// The phone, its right edge lowered: each reading a little different, so each is sent.
let lean = 0;
const turn = () => act(async () => {
  lean = (lean + 1) % 5;
  window.dispatchEvent(Object.assign(new Event("devicemotion"), { accelerationIncludingGravity: { x: -6 - lean, y: 6, z: 0 } }));
  await new Promise((r) => setTimeout(r, 120));
});
const readings = (all: ({ x?: number } | undefined)[]) => all.filter((t) => typeof t?.x === "number").length;

describe("a dashboard's page and the tilt", () => {
  it("reaches only a page that asked: first whether it is read here and the switch, then gravity while the dashboard is shown and on screen", async () => {
    const f = await frame();
    await sight(true);
    await turn();
    expect(f.tilts()).toEqual([]);
    await f.say({ type: "tilt", ask: true });
    await waitFor(() => expect(f.tilts()[0]).toEqual({ available: true, on: true }));
    await turn();
    await waitFor(() => expect(readings(f.tilts())).toBe(1));
    const first = f.tilts()[1]!;
    expect([first.available, first.on, first.x! > 0.5, first.y! > 0.5]).toEqual([true, true, true, true]);
    // Scrolled off screen, hidden by the app, under the privacy curtain, in a hidden document: nothing.
    let count = readings(f.tilts());
    await sight(false);
    await turn();
    expect(readings(f.tilts())).toBe(count);
    await sight(true);
    await turn();
    await waitFor(() => expect(readings(f.tilts())).toBe(count + 1));
    count += 1;
    f.rerender({ hidden: true });
    await turn();
    expect(readings(f.tilts())).toBe(count);
    f.rerender({ hidden: false });
    document.documentElement.classList.add("privacy-curtain");
    await turn();
    expect(readings(f.tilts())).toBe(count);
    document.documentElement.classList.remove("privacy-curtain");
    await turn();
    await waitFor(() => expect(readings(f.tilts())).toBe(count + 1));
    count += 1;
    Object.defineProperty(document, "visibilityState", { value: "hidden", configurable: true });
    await act(async () => { document.dispatchEvent(new Event("visibilitychange")); });
    await turn();
    expect(readings(f.tilts())).toBe(count);
    f.view.unmount();
    await turn();
    expect(readings(f.tilts())).toBe(count);
  });

  it("keeps the person's switch per dashboard on this device: off, nothing is read, and the next visit opens off", async () => {
    const f = await frame();
    await sight(true);
    await f.say({ type: "tilt", ask: true });
    await f.say({ type: "tilt", on: false });
    expect(localStorage.getItem("rhythm-of-life.tilt.abcdabcd-0000-4000-8000-000000000001")).toBe("off");
    await waitFor(() => expect(f.tilts().at(-1)).toEqual({ available: true, on: false }));
    await turn();
    expect(readings(f.tilts())).toBe(0);
    f.view.unmount();
    const again = await frame();
    await sight(true);
    await again.say({ type: "tilt", ask: true });
    await waitFor(() => expect(again.tilts()).toEqual([{ available: true, on: false }]));
    again.view.unmount();
    // Another dashboard keeps its own: on.
    const other = await frame({ dashboard: board("abcdabcd-0000-4000-8000-000000000002") });
    await sight(true);
    await other.say({ type: "tilt", ask: true });
    await waitFor(() => expect(other.tilts()[0]).toEqual({ available: true, on: true }));
    await other.say({ type: "tilt", on: true });
    expect(localStorage.getItem("rhythm-of-life.tilt.abcdabcd-0000-4000-8000-000000000002")).toBeNull();
  });

  it("sends no reading on an iPhone or a computer, with less motion asked for, or where the host is not an open dashboard (Studio)", async () => {
    for (const ua of [iphone, windows]) {
      agent = ua;
      const f = await frame();
      await sight(true);
      await f.say({ type: "tilt", ask: true });
      await waitFor(() => expect(f.tilts()).toEqual([{ available: false, on: true }]));
      await turn();
      expect(f.tilts()).toEqual([{ available: false, on: true }]);
      f.view.unmount();
    }
    agent = android;
    vi.mocked(window.matchMedia).mockImplementation((q: string) => ({ matches: q.includes("reduce"), addEventListener() {}, removeEventListener() {} }) as unknown as MediaQueryList);
    try {
      const still = await frame();
      await sight(true);
      await still.say({ type: "tilt", ask: true });
      await waitFor(() => expect(still.tilts()).toEqual([{ available: true, on: true }]));
      await turn();
      expect(readings(still.tilts())).toBe(0);
      still.view.unmount();
    } finally {
      vi.mocked(window.matchMedia).mockImplementation(() => ({ matches: false, addListener() {}, removeListener() {}, addEventListener() {}, removeEventListener() {} }) as unknown as MediaQueryList);
    }
    const studio = await frame({ tilt: false });
    await sight(true);
    await studio.say({ type: "tilt", ask: true });
    await turn();
    expect(studio.tilts()).toEqual([]);
  });

  // The phone, held the same way each time: its right edge lowered.
  const hold = () => act(async () => {
    window.dispatchEvent(Object.assign(new Event("devicemotion"), { accelerationIncludingGravity: { x: -7, y: 6, z: 0 } }));
    await new Promise((r) => setTimeout(r, 120));
  });
  const wait = (ms: number) => act(async () => { await new Promise((r) => setTimeout(r, ms)); });

  it("tells the page when the app can't read the phone now ({available, on} alone), so it is never left on an old reading; the next reading is sent whatever it is", async () => {
    const f = await frame();
    await sight(true);
    await f.say({ type: "tilt", ask: true });
    await waitFor(() => expect(f.tilts()).toEqual([{ available: true, on: true }]));
    await hold();
    await waitFor(() => expect(readings(f.tilts())).toBe(1));
    const reading = f.tilts()[1];
    // Nothing more heard for a second and a half: no reading.
    await wait(1700);
    expect(f.tilts().slice(1)).toEqual([reading, { available: true, on: true }]);
    // Held as before: that same reading is sent again.
    await hold();
    await waitFor(() => expect(f.tilts().slice(1)).toEqual([reading, { available: true, on: true }, reading]));
    f.view.unmount();
  });

  it("holds a reading back under the privacy curtain and hands it over once the curtain lifts, with no new reading", async () => {
    const f = await frame();
    await sight(true);
    await f.say({ type: "tilt", ask: true });
    await waitFor(() => expect(f.tilts()).toEqual([{ available: true, on: true }]));
    document.documentElement.classList.add("privacy-curtain");
    await hold();
    await wait(300);
    expect(readings(f.tilts())).toBe(0);
    document.documentElement.classList.remove("privacy-curtain");
    await wait(200);
    expect(readings(f.tilts())).toBe(1);
    f.view.unmount();
  });

  it("takes the focus back from the page after a tap there that leaves no field taking typing focused, only while tilt is read; a field the person types in keeps it, and the page rests level meanwhile", async () => {
    const f = await frame();
    await sight(true);
    const el = f.view.container.querySelector("iframe")!;
    // A browser's blur() on the frame holding the focus gives it to the app's document (checked in Chrome); jsdom keeps
    // it on the frame, so here it goes to an element of the app's.
    const elsewhere = f.view.container.appendChild(document.createElement("button"));
    el.blur = () => { if (document.activeElement === el) elsewhere.focus(); };
    // Before the page asked, tilt isn't read: a tap in the page leaves the focus there.
    el.focus();
    expect(document.activeElement).toBe(el);
    await f.say({ type: "tilt", typing: false });
    expect(document.activeElement).toBe(el);
    // The page asks and tilt is read: the focus a tap left in it comes back to the app's document.
    await f.say({ type: "tilt", ask: true });
    await waitFor(() => expect(document.activeElement).not.toBe(el));
    await hold();
    await waitFor(() => expect(readings(f.tilts())).toBe(1));
    // A tap on a robot: the focus is in the frame until the tap settles, then back.
    el.focus();
    await f.say({ type: "tilt", typing: false });
    expect(document.activeElement).not.toBe(el);
    // A field the person types in keeps it, and the browser reads nothing for the app meanwhile: no reading, so the page
    // rests level, and nothing it hears is taken.
    el.focus();
    await f.say({ type: "tilt", typing: true });
    expect(document.activeElement).toBe(el);
    await hold();
    await wait(400);
    expect(f.tilts().slice(1)).toEqual([f.tilts()[1], { available: true, on: true }]);
    // Out of the field (a tap on the page's tab): the focus comes back, and the next reading is sent.
    await f.say({ type: "tilt", typing: false });
    expect(document.activeElement).not.toBe(el);
    await hold();
    await waitFor(() => expect(readings(f.tilts())).toBe(2));
    // With the switch off, tilt isn't read: the focus stays in the page.
    await f.say({ type: "tilt", on: false });
    el.focus();
    await f.say({ type: "tilt", typing: false });
    expect(document.activeElement).toBe(el);
    f.view.unmount();
  });

  it("takes the focus back after leaving the app with it in the page and coming back with no tap, and asks the browser again: at once where the window has the focus when the page is shown (Android's WebView), else once the page says its frame has it (Chrome)", async () => {
    let windowFocus = true;
    const hasFocus = vi.spyOn(document, "hasFocus").mockImplementation(() => windowFocus);
    const asked: Element[] = [];
    const note = (e: Event) => { if ((e.target as Element).getAttribute?.("aria-hidden") === "true") asked.push(e.target as Element); };
    document.addEventListener("focusin", note);
    const shown = (on: boolean) => act(async () => {
      Object.defineProperty(document, "visibilityState", { value: on ? "visible" : "hidden", configurable: true });
      document.dispatchEvent(new Event("visibilitychange"));
    });
    try {
      const f = await frame();
      await sight(true);
      const el = f.view.container.querySelector("iframe")!;
      // As a browser does: the frame's blur() gives the focus to the app's document, its body.
      const via = f.view.container.appendChild(document.createElement("button"));
      el.blur = () => { if (document.activeElement === el) { via.focus(); via.blur(); } };
      await f.say({ type: "tilt", ask: true });
      await hold();
      await waitFor(() => expect(readings(f.tilts())).toBe(1));
      // A tap in the page (Open in T3, say) and the app is left at once, before the tap settles: the window has lost the
      // focus, so the frame keeps it.
      el.focus();
      windowFocus = false;
      await f.say({ type: "tilt", typing: false });
      expect(document.activeElement).toBe(el);
      await shown(false);
      // Back in Android's WebView: shown with the window's focus as it was, the focus still in the frame, and no focus
      // event at all. Reading starts with the focus back in the app's document, and the browser asked again.
      windowFocus = true;
      await shown(true);
      await waitFor(() => expect(document.activeElement).toBe(document.body));
      expect([asked.length, asked[0].isConnected]).toEqual([1, false]);
      await hold();
      await waitFor(() => expect(readings(f.tilts())).toBe(2));
      // The same in Chrome: the page is shown a moment before the window has the focus, which the browser puts back into
      // the frame; its focus event makes the page's bridge say it keeps no field focused, and the app takes it back then.
      el.focus();
      windowFocus = false;
      await shown(false);
      await shown(true);
      expect([document.activeElement, asked.length]).toEqual([el, 1]);
      windowFocus = true;
      await f.say({ type: "tilt", typing: false });
      expect([document.activeElement, asked.length]).toEqual([document.body, 2]);
      await hold();
      await waitFor(() => expect(readings(f.tilts())).toBe(3));
      // One more pass: nothing else moved. No "can't read now" was sent on the way, the switch stays on, and a field the
      // person types in still keeps the focus, with the browser not asked.
      expect(f.tilts().filter((t) => typeof t?.x !== "number")).toEqual([{ available: true, on: true }]);
      expect(localStorage.getItem("rhythm-of-life.tilt.abcdabcd-0000-4000-8000-000000000001")).toBeNull();
      el.focus();
      await f.say({ type: "tilt", typing: true });
      expect([document.activeElement, asked.length]).toEqual([el, 2]);
      f.view.unmount();
    } finally {
      document.removeEventListener("focusin", note);
      hasFocus.mockRestore();
    }
  });
});
