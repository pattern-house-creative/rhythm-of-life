// Tilt for a dashboard page that asks for it (docs/dev/screens.md 10.9, "Tilt"). A page's frame has every device
// permission off and stays that way, so the page never reads the phone's motion: the app reads it here, outside the
// frame, and hands the page one small number pair through the bridge, only while the page asked, its dashboard is open,
// shown and on screen (PageFrame), and only on Android in this release. The person's switch for it is kept here too, per
// dashboard on this device, since a sandboxed page has no storage of its own.

// What the page hears (rhythm.onTilt): whether the app reads tilt on this device, the person's switch for this dashboard,
// and, only while it is read, gravity in the screen's plane: x to the right, y down the screen as it is drawn now, in g,
// each from -1 to 1. Lying flat reads {0, 0}; held upright, about {0, 1}.
export interface TiltState {
  available: boolean;
  on: boolean;
  x?: number;
  y?: number;
}

type UserAgentData = { platform?: unknown } | undefined;

// Tilt input is enabled on Android. Other platforms keep the ordinary touch controls.
// A browser that names its platform (Chrome, Edge, Samsung Internet and Android's WebView, through
// navigator.userAgentData) is taken at its word; any other (Firefox) by "Android" in its user agent. An iPad or iPhone
// never says Android, so it gets nothing and is never asked for motion.
export function tiltAvailable(
  agent = typeof navigator === "undefined" ? "" : navigator.userAgent,
  data: UserAgentData = typeof navigator === "undefined"
    ? undefined
    : (navigator as Navigator & { userAgentData?: UserAgentData }).userAgentData,
) {
  if (typeof data?.platform === "string" && data.platform) return data.platform === "Android";
  return /\bAndroid\b/.test(agent);
}

// The person's switch, per dashboard on this browser (the launcher's web view keeps its own): on unless turned off,
// kept as "off" only. Without storage (a private window) the choice lasts as long as the page.
const chosen = new Map<string, boolean>();
const tiltKey = (id: string) => `rhythm-of-life.tilt.${id}`;
export function savedTilt(id: string): boolean {
  try {
    return localStorage.getItem(tiltKey(id)) !== "off";
  } catch {
    return chosen.get(id) ?? true;
  }
}
export function saveTilt(id: string, on: boolean) {
  try {
    if (on) localStorage.removeItem(tiltKey(id));
    else localStorage.setItem(tiltKey(id), "off");
  } catch {
    // The choice still applies for this visit.
    chosen.set(id, on);
  }
}

const g = 9.80665;
const clamp = (v: number) => Math.max(-1, Math.min(1, v));
// Gravity in the plane of the device's screen as it sits in its natural orientation (x to its right edge, y to its
// bottom edge), in g. devicemotion's accelerationIncludingGravity is what the device feels, the opposite of gravity:
// {0, 9.8, 0} held upright, so gravity points down the screen.
export function fromMotion(a: { x: number; y: number }) {
  return { x: clamp(-a.x / g), y: clamp(a.y / g) };
}
// The same from deviceorientation's angles (beta about the device's x axis, gamma about its y axis, in degrees), for a
// device whose motion events carry no gravity.
export function fromOrientation(beta: number, gamma: number) {
  const b = (beta * Math.PI) / 180,
    c = (gamma * Math.PI) / 180;
  return { x: clamp(Math.sin(c) * Math.cos(b)), y: clamp(Math.sin(b)) };
}
// Turned to the screen as it is drawn now: angle is screen.orientation.angle, how far the drawing is turned from the
// device's natural orientation (90 when the device was turned anticlockwise into landscape). With auto-rotate on, a
// phone turned on its side draws upright again and reads level; with it off, the same turn reads as a tilt.
export function onScreen(v: { x: number; y: number }, angle: number) {
  const a = (angle * Math.PI) / 180,
    cos = Math.round(Math.cos(a) * 1e6) / 1e6,
    sin = Math.round(Math.sin(a) * 1e6) / 1e6;
  return { x: v.x * cos + v.y * sin, y: -v.x * sin + v.y * cos };
}
function screenAngle() {
  const o = (screen as Screen & { orientation?: { angle?: number } }).orientation;
  if (typeof o?.angle === "number") return o.angle;
  const legacy = (window as Window & { orientation?: number }).orientation;
  return typeof legacy === "number" ? (legacy + 360) % 360 : 0;
}

// A Generic Sensor (GravitySensor, Accelerometer), as far as the app uses one.
type Sensor = EventTarget & { x?: number | null; y?: number | null; start(): void; stop(): void };
type SensorClass = new (options: { frequency: number; referenceFrame: "screen" }) => Sensor;
const sensorClasses = () =>
  ["GravitySensor", "Accelerometer"]
    .map((name) => (window as unknown as Record<string, SensorClass | undefined>)[name])
    .filter((c): c is SensorClass => typeof c === "function");

// Whether the app's own document holds the focus. A browser reads the phone for a document only while it holds the
// focus, or one of its origin does (Generic Sensor API, "focused area"; Chromium suspends every sensor session of the
// document otherwise, the ones behind motion events too): a tap in a page's frame, which has no origin of its own, or
// another app taking the focus, leaves a sensor silent, with no error, and motion events coming with the reading held
// when it stopped, until the focus comes back and the browser decides again (wakeSensors). Older browsers kept motion
// events going.
function focusedHere() {
  if (typeof document === "undefined") return false;
  if (typeof document.hasFocus === "function" && !document.hasFocus()) return false;
  return !frameFocused();
}
// The focus in a frame of the app's: a dashboard's page, which has no origin of its own.
const frameFocused = () => typeof document !== "undefined" && document.activeElement?.tagName === "IFRAME";

// Asks the browser again to read the phone for the app's document. Current Chromium (Chrome and Android's WebView)
// decides whether to read for a document again only when the window gains or loses the focus, when the tab is shown or
// hidden, and when an element of the document that holds the focus gains or loses it: never when the focus merely moves
// from a frame back to the app's document with no element of the app's taking it (a frame's blur(), a tap on a bare part
// of the app). After that, the app's document holds the focus and reads nothing, devicemotion included, with no error
// (shown on Chrome and WebView 161: after a tap in a page, and after leaving the app with the focus in a page's frame and
// coming back, where the browser puts the focus back into the frame). So a hidden element of the app's takes the focus
// and gives it up again at once: the browser decides again, and reads the phone. Only while no element of the app's
// holds the focus, which it never takes from one. The element is out of the layout, hidden from screen readers, never in
// the tab order and gone at once, and the focus ends where it was (the document's body). `near` is where it goes for that
// moment (the frame's parent, so a host that notes focus within it sees its own pane). Answers whether it took the focus.
let wakes = 0;
export function wakeSensors(near?: Element | null) {
  if (typeof document === "undefined") return false;
  const a = document.activeElement;
  if (a && a !== document.body && a !== document.documentElement) return false;
  const host = near ?? document.body;
  if (!host) return false;
  const n = document.createElement("span");
  n.tabIndex = -1;
  n.setAttribute("aria-hidden", "true");
  n.style.cssText = "position:fixed;top:0;left:0;width:1px;height:1px;opacity:0;pointer-events:none;outline:none";
  host.appendChild(n);
  try {
    n.focus({ preventScroll: true });
    const took = document.activeElement === n;
    if (took) {
      wakes++;
      n.blur();
    }
    return took;
  } finally {
    n.remove();
  }
}

// The app's document takes the focus back from a page's frame that holds it, so the browser reads the phone for the app
// again (PageFrame: after a tap in a page that reads tilt and has no field taking typing focused, and when reading starts
// with the focus left in the page, as after coming back to the app). Only while the app's window has the focus (never
// from another app) and only from this frame; then the browser is asked again (wakeSensors). Answers whether it moved
// the focus.
export function takeFocusBack(frame: HTMLIFrameElement | null) {
  if (!frame || typeof document === "undefined" || document.activeElement !== frame) return false;
  if (typeof document.hasFocus === "function" && !document.hasFocus()) return false;
  frame.blur();
  if (document.activeElement === frame) window.focus();
  if (document.activeElement === frame) return false;
  wakeSensors(frame.parentElement);
  return true;
}

type Timer = ReturnType<typeof setTimeout>;

// Reads the device's tilt until stopped, and calls `send` with gravity in the screen's plane: smoothed, to two places,
// only when it moved by `step` or more, and at most once every `interval` ms (the last move is sent when the interval
// ends, so the page always ends within a step of where the phone is). A value `send` could not deliver (it answers
// false: no channel yet, or the app's privacy curtain is up) is offered again with the next reading, or after
// `interval` ms when none comes (a still phone's sensor sends none), until it is delivered. It listens to devicemotion
// from the start (and to deviceorientation only on a device whose motion events carry no gravity), and at once tries a
// sensor against the screen as drawn (GravitySensor, else Accelerometer, each given a second to read while the app's
// document holds the focus): once one reads with the focus here, it reads that ten times a second and the motion events,
// which come sixty a second, stop. They come back the moment the focus leaves the app's document (a tap in a page's
// frame, another app), and stop again once the sensor reads with the focus back; they come back too if it fails.
// Focus: while the focus is away (the window lost it and hasn't had it back, or a frame of the app's holds it) the
// browser reads nothing for the app (focusedHere), so a reading heard then is the one held when it stopped, not news,
// and is not taken: once the focus has been away for `grace` ms, the app can't read the phone now: `send(null)`, once.
// PageFrame takes the focus back after a tap in a page that reads tilt, well within that; whenever the window's focus
// comes back with no element of the app's focused, the browser is asked again to read the phone a task later
// (wakeSensors). While the motion events carry it, nothing heard for `silence` ms means the same. Either way the next
// reading taken is sent whatever it is. It never asks for permission: on a device that would need it, nothing is heard
// and nothing but that null is sent. Answers how to stop.
export function watchTilt(
  send: (v: { x: number; y: number } | null) => boolean | void,
  { interval = 100, step = 0.02, silence = 1500, grace = 300 } = {},
) {
  let sx = 0,
    sy = 0,
    fresh = true,
    sentX = NaN,
    sentY = NaN,
    at = -Infinity,
    // When anything was last heard, whether the app said it can't read now, and whether that null waits to be delivered.
    heardAt = 0,
    lost = false,
    owed = false,
    trailing: Timer | null = null,
    waiting: Timer | null = null,
    watchdog: Timer | null = null,
    stopped = false,
    sensor: Sensor | null = null,
    // Whether the sensor of now has read, and whether it carries the tilt alone (it read with the focus here).
    read = false,
    trusted = false,
    // Whether the window lost the focus and hasn't had it back, and the wait before that counts as no reading.
    blurred = false,
    awayTimer: Timer | null = null,
    // The browser asked again to read the phone, a task after the window's focus came back (back).
    waking: Timer | null = null,
    cos = 1,
    sin = 0;
  const now = () => (typeof performance !== "undefined" ? performance.now() : Date.now());
  // The focus away from the app's document: in a frame of the app's, or out of the window since it blurred. A document
  // that has had no focus since reading started is not counted away (the launcher's web view may hold none until touched,
  // and reads all the same where the browser lets it).
  const away = () => {
    if (frameFocused()) return true;
    if (blurred && typeof document.hasFocus === "function" && document.hasFocus()) blurred = false;
    return blurred;
  };
  // Away for `grace` ms: the app can't read the phone now. The next reading taken starts afresh.
  const goneAway = () => {
    if (awayTimer || lost || stopped) return;
    awayTimer = setTimeout(() => {
      awayTimer = null;
      if (stopped || lost || !away()) return;
      lost = owed = fresh = true;
      sentX = sentY = NaN;
      flush();
    }, grace);
  };
  const again = () => {
    if (!trailing) trailing = setTimeout(flush, interval);
  };
  function flush() {
    if (trailing) clearTimeout(trailing);
    trailing = null;
    if (stopped) return;
    if (lost) {
      if (owed && send(null) === false) return again();
      owed = false;
      return;
    }
    if (fresh) return;
    // To two places, and never -0.
    const x = Math.round(sx * 100) / 100 + 0,
      y = Math.round(sy * 100) / 100 + 0;
    if (Math.abs(x - sentX) < step && Math.abs(y - sentY) < step) return;
    if (send({ x, y }) === false) return again();
    sentX = x;
    sentY = y;
    at = now();
  }
  // While the motion events carry it: nothing heard for `silence` ms, and the app says it can't read the phone now. The
  // next reading starts afresh and is sent whatever it is.
  const watch = () => {
    if (watchdog) clearTimeout(watchdog);
    watchdog = null;
    if (stopped || trusted || lost) return;
    const left = heardAt + silence - now();
    if (left > 0) {
      watchdog = setTimeout(watch, left);
      return;
    }
    lost = owed = fresh = true;
    sentX = sentY = NaN;
    flush();
  };
  // A reading in the screen's plane, smoothed by k: motion events come sixty a second whether or not the phone moves, so
  // their smoothing settles; a sensor's reading comes only when it changes (a still phone sends none), so it is taken as
  // it is (k 1) and the page always ends on the last. One heard with the focus away is the reading held when the browser
  // stopped reading for the app, not news: not taken.
  const heard = (x: number, y: number, k: number) => {
    if (away()) return goneAway();
    heardAt = now();
    if (lost) {
      lost = owed = false;
      watch();
    }
    if (fresh) {
      sx = x;
      sy = y;
      fresh = false;
    } else {
      sx += (x - sx) * k;
      sy += (y - sy) * k;
    }
    const wait = at + interval - now();
    if (wait <= 0) flush();
    else if (!trailing) trailing = setTimeout(flush, wait);
  };
  // Motion events are in the device's own axes: turned to the screen as drawn, read when the screen turns.
  const turned = () => {
    const t = onScreen({ x: 1, y: 0 }, screenAngle());
    cos = t.x;
    sin = -t.y;
  };
  const motion = (e: DeviceMotionEvent) => {
    const a = e.accelerationIncludingGravity;
    if (a && typeof a.x === "number" && typeof a.y === "number") {
      const nx = clamp(-a.x / g),
        ny = clamp(a.y / g);
      heard(nx * cos + ny * sin, -nx * sin + ny * cos, 0.3);
    } else if (a === null || (a && a.x === null)) {
      // No gravity in this device's motion events: its orientation's angles instead.
      window.removeEventListener("devicemotion", motion);
      window.addEventListener("deviceorientation", orientation);
    }
  };
  const orientation = (e: DeviceOrientationEvent) => {
    if (typeof e.beta !== "number" || typeof e.gamma !== "number") return;
    const v = fromOrientation(e.beta, e.gamma);
    heard(v.x * cos + v.y * sin, -v.x * sin + v.y * cos, 0.3);
  };
  const screenTurns = () =>
    (screen as Screen & { orientation?: EventTarget }).orientation;
  const quiet = () => {
    screenTurns()?.removeEventListener?.("change", turned);
    window.removeEventListener("orientationchange", turned);
    window.removeEventListener("devicemotion", motion);
    window.removeEventListener("deviceorientation", orientation);
    if (watchdog) clearTimeout(watchdog);
    watchdog = null;
  };
  // The motion events, given `silence` ms from now before nothing heard counts.
  const listen = () => {
    turned();
    screenTurns()?.addEventListener?.("change", turned);
    window.addEventListener("orientationchange", turned);
    window.addEventListener("devicemotion", motion);
    heardAt = now();
    watch();
  };
  // Motion events from the start, so tilt never waits on a sensor; they stop once a sensor reads with the focus here, and
  // come back when the focus leaves or the sensor fails.
  listen();
  const classes = sensorClasses();
  // A sensor that starts but never reads within a second gives way to the next, counted only while the focus is here
  // (without it, none reads): the focus coming back gives it its second again.
  const arm = (s: Sensor) => {
    if (waiting) clearTimeout(waiting);
    waiting = setTimeout(() => {
      waiting = null;
      if (sensor === s && !read && focusedHere()) next();
    }, 1000);
  };
  function next() {
    if (waiting) clearTimeout(waiting);
    waiting = null;
    sensor?.stop();
    sensor = null;
    read = false;
    if (stopped) return;
    const Next = classes.shift();
    if (!Next) return;
    try {
      const s = new Next({ frequency: 10, referenceFrame: "screen" });
      sensor = s;
      s.addEventListener("reading", () => {
        if (sensor !== s || typeof s.x !== "number" || typeof s.y !== "number") return;
        read = true;
        if (!trusted && focusedHere()) {
          trusted = true;
          quiet();
        }
        heard(clamp(-s.x / g), clamp(s.y / g), 1);
      });
      s.addEventListener("error", () => {
        if (sensor !== s) return;
        if (trusted) {
          trusted = false;
          listen();
        }
        next();
      });
      s.start();
      arm(s);
    } catch {
      next();
    }
  }
  // The focus left the app's document: nothing heard from now is taken (away), and `grace` ms on, the page hears that the
  // app can't read the phone now. A sensor that reads falls silent with no error, so the motion events come back, taken
  // once the focus is back until the sensor reads again. (An older browser that kept motion events going while the focus
  // was away gave real readings then; they are not taken either, so every browser rests level alike.) Back here, readings
  // are taken again, and a sensor that never read gets its second again.
  const left = () => {
    if (stopped) return;
    blurred = true;
    goneAway();
    if (!trusted) return;
    trusted = false;
    listen();
  };
  // The window's focus back with no element of the app's focused (from a page's frame, however it left it): a task later,
  // once the focus settled, the browser is asked again to read the phone (wakeSensors), unless it was asked since.
  const back = () => {
    blurred = false;
    if (awayTimer) clearTimeout(awayTimer);
    awayTimer = null;
    if (stopped) return;
    if (sensor && !read && !waiting) arm(sensor);
    const asked = wakes;
    if (waking) clearTimeout(waking);
    waking = setTimeout(() => {
      waking = null;
      if (!stopped && wakes === asked && focusedHere()) wakeSensors();
    }, 0);
  };
  window.addEventListener("blur", left);
  window.addEventListener("focus", back);
  next();
  return () => {
    stopped = true;
    for (const t of [trailing, waiting, watchdog, awayTimer, waking]) if (t) clearTimeout(t);
    trailing = waiting = awayTimer = waking = null;
    sensor?.stop();
    sensor = null;
    quiet();
    window.removeEventListener("blur", left);
    window.removeEventListener("focus", back);
  };
}
