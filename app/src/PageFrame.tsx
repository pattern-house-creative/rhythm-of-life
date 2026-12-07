import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import bodyFont from "@fontsource-variable/dm-sans/files/dm-sans-latin-wght-normal.woff2?inline";
import displayFont from "@fontsource-variable/manrope/files/manrope-latin-wght-normal.woff2?inline";
import { holdFocus, isFocus, takeFocus } from "./dashboardFocus";
import { sandboxDocument } from "./dashboardFrame";
import { dashboardIdOf, sessionLink } from "./dashboards";
import { savedKept, saveKept } from "./kept";
import { arrived, openPlace, placesKept, savePlace } from "./pagePlace";
import type { Place } from "./pagePlace";
import {
  savedTilt,
  saveTilt,
  takeFocusBack,
  tiltAvailable,
  watchTilt,
} from "./tilt";
import type { Dashboard, DashboardData, SessionActionOutcome } from "./dashboards";
import "./PageFrame.css";

// A page that hasn't drawn eight seconds after its data arrived is treated as broken.
const drawMs = 8_000;

export type WriteAnswer =
  | { ok: true; summary: string; action?: SessionActionOutcome }
  | { ok: false; reason: string };

const reduceQuery = "(prefers-reduced-motion: reduce)";
// Whether the person asked for less motion, as it changes.
function useReducedMotion() {
  const [reduced, setReduced] = useState(
    () => typeof matchMedia === "function" && matchMedia(reduceQuery).matches,
  );
  useEffect(() => {
    if (typeof matchMedia !== "function") return;
    const query = matchMedia(reduceQuery);
    const changed = () => setReduced(query.matches);
    query.addEventListener?.("change", changed);
    return () => query.removeEventListener?.("change", changed);
  }, []);
  return reduced;
}
// Whether a frame is on screen now: in a document that is shown (not another tab, not a phone's
// locked or switched-away screen) and in sight (not scrolled away, not under a display: none).
// Without an IntersectionObserver it counts as in sight.
function useOnScreen(frame: HTMLIFrameElement | null) {
  const [visible, setVisible] = useState(
    () => typeof document === "undefined" || document.visibilityState !== "hidden",
  );
  const [seen, setSeen] = useState(
    () => typeof IntersectionObserver === "undefined",
  );
  useEffect(() => {
    const changed = () => setVisible(document.visibilityState !== "hidden");
    document.addEventListener("visibilitychange", changed);
    return () => document.removeEventListener("visibilitychange", changed);
  }, []);
  useEffect(() => {
    if (!frame || typeof IntersectionObserver === "undefined") return;
    const watch = new IntersectionObserver((es) =>
      setSeen(es[es.length - 1].isIntersecting),
    );
    watch.observe(frame);
    return () => {
      watch.disconnect();
      setSeen(false);
    };
  }, [frame]);
  return visible && seen;
}

// A dashboard's page part (docs/dev/screens.md 10.3 and 10.9): its page in the same sealed
// frame as ever, with the same policies and the same bridge. Data goes in (and the device's tilt,
// for a page that asks, once a focus another page named when it opened this dashboard: Focus, below,
// what the page kept on this device: Kept, below, and where it was left: Place, below); `ready`, `idle`, `error`, `open`, `link`, the
// tilt ask and its switch, what it keeps and its place, and
// declared writes come out, and nothing else: no message reaches the
// layout, the parts or the screen, so a page can never arrange anything. The frame's first load
// hands it the channel, which its wrapper passes to the page; a second load would mean something
// navigated the wrapper, and it gets nothing more. A new version's frame starts afresh: its own
// channel, timer and count of loads, and only data read for its version.
// Tilt (10.9): where the host is an open dashboard (`tilt`), a page that asks (rhythm.onTilt) hears
// whether the app reads tilt here and the person's switch for this dashboard, and, while it is
// read, gravity in the screen's plane: only on Android, only with the switch on and less motion
// not asked for, and only while this frame is shown and on screen. The frame stays as closed.
// The browser reads the phone for the app only while the app's document holds the focus (tilt.ts),
// so while it is read, after each tap in the page that leaves no field taking typing focused (the
// bridge says which), the app's document takes the focus back and the browser is asked again to read
// (tilt.ts, wakeSensors); a field the person types in keeps it, and so does a keyboard or a screen
// reader moving through the page (the bridge says so too). Reading that starts with the focus left in
// the page takes it back the same way: a tap on the page's own switch, or coming back to the app after
// leaving it with the focus in the page, which the browser puts back into the frame.
// Focus (10.9): a page's openStar may name one thing on the dashboard it opens (dashboardFocus.ts); the
// app holds it for that dashboard, and the next frame of it to connect takes it and hands it to its page
// with each delivery as `focus` (a star's id, or null). A frame that has already handed its page data takes
// a focus held since when its host asks (`focusAsk`, a count that goes up): the Dashboards reader, when the
// dashboard a page opened is open in another of its panes ("Dashboards side by side"); its page gets its data
// again at once, with that focus. A page may instead name a star and a dashboard that shows it
// (`rhythm.openStar(star, {beside: that dashboard's star})`, as Agent Team's Open the ticket names the Projects
// board): the same as opening that dashboard with the star as its focus, so its host shows it where that
// dashboard is open, or opens it there. Each delivery also says how many focuses this frame has handed its page
// (`focusAsked`, 0 for none): it goes up with each one taken, the same star again included, and never on a
// refresh, so a page tells a new ask (a second Approve on the same ticket) from the data read again.
// Kept (10.9): where the host is an open dashboard (`keep`), a page may keep one small plain value on this
// device (rhythm.keep; kept.ts) and gets it back with each delivery as `kept` (null for none): the Projects
// board's filters. Any other frame (a guest's, a still one, a draft in Studio) gets null and keeps nothing.
// Place (10.9): in the launcher's reader alone (pagePlace.ts), an open dashboard's page also has its place kept on this
// device: how far its document is scrolled, which the bridge says once a scroll comes to rest, and the small value the page
// gives for where the person is in it (rhythm.place). When the launcher brought this page back (its mark in the address),
// each delivery until the page has drawn says `returning: true` with that value as `place`, and the bridge scrolls the
// document back once it has drawn. Every other delivery says `returning: false, place: null`: a page opened afresh, whose
// older place is forgotten as it opens, one opened at a focus, and every other frame.
// Away (`away`): a host that keeps the frame drawn but out of sight (a tab not chosen in the Dashboards
// reader) counts it off screen, so it reads no tilt there.
// A guest (the share container's guest page, docs/dev/sharing.md, Guest bridge): the same sealed frame
// and bridge, with nothing that reaches past the page. Nothing opens (openStar goes to onOpenStar, which
// only says so, and no focus is held; openLink opens nothing), a page that asks for tilt hears it is not
// read here and never gets gravity, its switch is kept nowhere, nothing else it would keep is, and its focus is null
// (focusAsked 0). Edits are
// what the guest page says: on only while the share's guest changes are on for this guest (Guest changes). Its writes
// go to onWrite, which the guest page sends to the engine, which checks each one, or refuses.
// Still (a frame the app makes only to draw a snapshot, SnapshotSheet.tsx; docs/dev/screens.md 10.13): reaches nothing
// past the page either, as a guest's (nothing opens, no link, no tilt, no focus, nothing kept; its writes go to onWrite, which the
// sheet refuses), with edits as the reader has them, so the page draws as it does there. Only a still frame is asked
// for a snapshot (`snapshotAsk`, a new id each time) and only its answer to that id reaches `onSnapshot`, as it came:
// the host takes it as pixels alone (snapshot.ts).
export function PageFrame({
  dashboard,
  data,
  edits,
  drawn,
  hidden,
  onDrawn,
  onFail,
  onStopped,
  onOpenStar,
  onWrite,
  selection,
  onSelectionDrawn,
  tilt = false,
  keep = false,
  guest = false,
  focusAsk,
  away = false,
  still = false,
  snapshotAsk,
  onSnapshot,
}: {
  // Only these are read; a guest's page has no other fields (its id is the share's).
  dashboard: Pick<Dashboard, "id" | "version" | "title" | "html">;
  // What its feeds hold now, read for this version, and whether edits are on.
  data: DashboardData | null;
  edits: boolean;
  drawn: boolean;
  hidden: boolean;
  onDrawn: () => void;
  // The page didn't draw (before it ever did), or a later refresh threw.
  onFail: (reason: string) => void;
  onStopped: (reason: string) => void;
  onOpenStar: (graphId: string) => void;
  onWrite: (
    name: string,
    change: unknown,
    reply: (answer: WriteAnswer) => void,
  ) => void;
  selection?: { revision: number; values: Record<string, unknown> };
  onSelectionDrawn?: (revision: number, ok: boolean) => void;
  // An open dashboard (the reader, a panel, full screen), whose page may ask for tilt; never a
  // draft in Studio.
  tilt?: boolean;
  // An open dashboard, as above, whose page may keep a small value on this device.
  keep?: boolean;
  // A guest reading a share (above): never true in the household's app.
  guest?: boolean;
  // Raised by the host to have this frame take a focus held for its dashboard since it first sent data (above).
  focusAsk?: number;
  // Drawn but out of sight (above).
  away?: boolean;
  // Made only for a snapshot (above), the ask it answers and where its answer goes.
  still?: boolean;
  snapshotAsk?: { id: number; scale: number };
  onSnapshot?: (answer: unknown) => void;
}) {
  const port = useRef<MessagePort | null>(null),
    loads = useRef(0),
    timer = useRef<ReturnType<typeof setTimeout> | null>(null),
    drewOnce = useRef(false),
    frameEl = useRef<HTMLIFrameElement | null>(null),
    // The focus this frame took when it first sent its page data (undefined until then), and how many it has taken.
    focus = useRef<string | null | undefined>(undefined),
    focuses = useRef(0),
    // Where this frame's page goes back to, until it has drawn; null when it isn't a return (pagePlace.ts).
    back = useRef<Place | null>(null),
    // Tilt and the focus: whether the page last said a field taking typing holds its focus, and whether tilt is read now.
    typing = useRef(false),
    readingNow = useRef(false),
    // The last snapshot ask this frame answered (still frames only).
    answered = useRef<number | null>(null);
  // Tilt: whether this frame's page asked, the person's switch for this dashboard (as flipped on
  // the page during this visit, else as kept), and where the frame is.
  const [asked, setAsked] = useState(false);
  const [switched, setSwitched] = useState<{ id: string; on: boolean } | null>(
    null,
  );
  const [frame, setFrame] = useState<HTMLIFrameElement | null>(null);
  const shown = useOnScreen(frame) && !hidden && !away,
    reduced = useReducedMotion(),
    available = useMemo(
      () => tilt && !guest && !still && tiltAvailable(),
      [tilt, guest, still],
    );
  // What the page hears, as it is now, for the handlers on the channel.
  const latest = useRef({
    data,
    edits,
    onDrawn,
    onFail,
    onStopped,
    onOpenStar,
    onWrite,
    selection,
    onSelectionDrawn,
    guest,
    inert: guest || still,
    keeps: keep && !guest && !still,
    places: keep && !guest && !still && placesKept(),
    still,
    snapshotAsk,
    onSnapshot,
  });
  useEffect(() => {
    latest.current = {
      data,
      edits,
      onDrawn,
      onFail,
      onStopped,
      onOpenStar,
      onWrite,
      selection,
      onSelectionDrawn,
      guest,
      inert: guest || still,
      keeps: keep && !guest && !still,
      places: keep && !guest && !still && placesKept(),
      still,
      snapshotAsk,
      onSnapshot,
    };
  });

  // A page that didn't draw stops its timer, so it fails only once.
  const failNow = (reason: string) => {
    if (timer.current) clearTimeout(timer.current);
    timer.current = null;
    latest.current.onFail(reason);
  };
  const { id, version, title } = dashboard;
  const inert = guest || still;
  const tiltOn = useMemo(
    () => !inert && (switched?.id === id ? switched.on : savedTilt(id)),
    [switched, id, inert],
  );
  const send = useCallback(
    (read: DashboardData) => {
      if (!port.current) return;
      if (focus.current === undefined) {
        focus.current = latest.current.inert ? null : takeFocus(id);
        if (focus.current !== null) focuses.current = 1;
        back.current = latest.current.places
          ? openPlace(id, focus.current !== null)
          : null;
      }
      port.current.postMessage({
        type: "data",
        payload: {
          feeds: read.feeds,
          asOf: read.asOf,
          dashboard: {
            id,
            version,
            title,
          },
          mode: "full",
          edits: latest.current.edits,
          selection: latest.current.selection,
          focus: focus.current,
          focusAsked: focuses.current,
          kept: latest.current.keeps ? savedKept(id) : null,
          returning: back.current !== null,
          place: back.current?.page ?? null,
        },
        // For the bridge, not the page: say where the document is scrolled to, and on a return go there first.
        ...(latest.current.places ? { scroll: back.current?.top ?? null } : {}),
      });
      if (!drewOnce.current && !timer.current)
        timer.current = setTimeout(() => {
          timer.current = null;
          latest.current.onFail("The page didn't draw.");
        }, drawMs);
    },
    [id, version, title],
  );
  // Each new read, and edits turned on or off, reach the page.
  useEffect(() => {
    if (data?.dashboard.id === id && data.dashboard.version === version)
      send(data);
    // send reads the dashboard and the channel as they are now.
  }, [data, edits, selection, id, version, send]);
  // The host asks this frame to take a focus held for its dashboard: once it has handed its page data (before that,
  // its first delivery takes it), the page gets the data it has again with the new focus. Nothing held, nothing sent.
  useEffect(() => {
    if (!focusAsk || inert || focus.current === undefined || !port.current)
      return;
    const now = latest.current.data;
    if (now?.dashboard.id !== id || now.dashboard.version !== version) return;
    const held = takeFocus(id);
    if (held === null) return;
    focus.current = held;
    focuses.current += 1;
    back.current = null;
    send(now);
  }, [focusAsk, inert, id, version, send]);
  // A still frame asked for its snapshot: the page's bridge draws it and answers on the channel (onmessage, below).
  const askId = snapshotAsk?.id,
    askScale = snapshotAsk?.scale;
  useEffect(() => {
    if (still && askId !== undefined && askScale !== undefined)
      port.current?.postMessage({ type: "snapshot", id: askId, scale: askScale });
  }, [still, askId, askScale]);
  // Once the page asked: whether the app reads tilt here and the switch, again whenever either
  // changes. A guest's page hears that it isn't read here, and nothing more.
  useEffect(() => {
    if (asked && (tilt || inert))
      port.current?.postMessage({
        type: "tilt",
        tilt: { available, on: tiltOn },
      });
  }, [asked, tilt, inert, available, tiltOn]);
  // While it is read: gravity in the screen's plane, as it moves, or no reading (`{available, on}`
  // alone, which a page takes as level) when the app can't read the phone now; nothing while the
  // app's privacy curtain covers the page, and what was held back then once it lifts (watchTilt).
  const reading = asked && available && tiltOn && !reduced && shown;
  // Read now, with the focus left in the page by a tap before (or on the page's own switch), or put back there by the
  // browser on coming back to the app: back to the app. Chrome gives the window its focus a moment after the page is
  // shown again, and the page's frame says so (its `typing` message, below), which takes it back then.
  useEffect(() => {
    readingNow.current = reading;
    if (reading && !typing.current) takeFocusBack(frameEl.current);
  }, [reading]);
  useEffect(() => {
    if (!reading) return;
    return watchTilt((v) => {
      if (
        !port.current ||
        document.documentElement.classList.contains("privacy-curtain")
      )
        return false;
      port.current.postMessage({
        type: "tilt",
        tilt: v
          ? { available: true, on: true, x: v.x, y: v.y }
          : { available: true, on: true },
      });
      return true;
    });
  }, [reading]);
  // Leaving, or another version taking the frame's place, closes the channel and the timer.
  useEffect(
    () => () => {
      port.current?.close();
      port.current = null;
      if (timer.current) clearTimeout(timer.current);
      timer.current = null;
    },
    [dashboard.id, dashboard.version],
  );

  const doc = useMemo(
    () =>
      sandboxDocument(dashboard.html, `${dashboard.title} dashboard`, {
        body: bodyFont,
        display: displayFont,
      }),
    [dashboard.html, dashboard.title],
  );
  const connect = (frame: HTMLIFrameElement) => {
    if (frameEl.current !== frame) {
      frameEl.current = frame;
      port.current?.close();
      port.current = null;
      if (timer.current) clearTimeout(timer.current);
      timer.current = null;
      loads.current = 0;
      drewOnce.current = false;
      focus.current = undefined;
      focuses.current = 0;
      back.current = null;
      typing.current = false;
      setAsked(false);
    }
    loads.current += 1;
    if (loads.current > 1) {
      port.current?.close();
      port.current = null;
      failNow("The page tried to leave its frame.");
      return;
    }
    const channel = new MessageChannel();
    port.current = channel.port1;
    channel.port1.onmessage = (event: MessageEvent) => {
      const m = event.data as {
        type?: unknown;
        message?: unknown;
        star?: unknown;
        id?: unknown;
        name?: unknown;
        change?: unknown;
        selectionRevision?: unknown;
        url?: unknown;
        focus?: unknown;
        beside?: unknown;
        ask?: unknown;
        on?: unknown;
        typing?: unknown;
        value?: unknown;
        top?: unknown;
      } | null;
      if (m?.type === "ready") {
        if (typeof m.selectionRevision === "number")
          latest.current.onSelectionDrawn?.(m.selectionRevision, true);
        drewOnce.current = true;
        back.current = null;
        if (latest.current.places) arrived(id);
        if (timer.current) clearTimeout(timer.current);
        timer.current = null;
        latest.current.onDrawn();
      } else if (m?.type === "idle")
        failNow("The page never asked for its data.");
      else if (m?.type === "error") {
        if (latest.current.selection)
          latest.current.onSelectionDrawn?.(
            latest.current.selection.revision,
            false,
          );
        const message = String(m.message ?? "").slice(0, 300);
        // After it has drawn once, a refresh that throws is noted; the page stays.
        if (drewOnce.current)
          latest.current.onStopped(`The last refresh stopped: ${message}`);
        else failNow(`The page stopped: ${message}`);
      } else if (m?.type === "open" && typeof m.star === "string") {
        // A focus for the dashboard it opens waits for that dashboard's frame (never a guest's: it
        // opens nothing).
        const opened = dashboardIdOf(m.star);
        if (!latest.current.inert && opened !== null && isFocus(m.focus))
          holdFocus(opened, m.focus);
        // A star named with the saved dashboard that shows it (beside): that dashboard opened at the star, exactly as a
        // mark naming the dashboard with the star as its focus. Else, and for a guest or a still frame, the star alone.
        const beside =
          !latest.current.inert && opened === null && isFocus(m.star) && typeof m.beside === "string" ? m.beside : null;
        const shows = beside === null ? null : dashboardIdOf(beside);
        if (beside !== null && shows !== null) {
          holdFocus(shows, m.star);
          latest.current.onOpenStar(beside);
        } else latest.current.onOpenStar(m.star);
      }
      // A T3 session's link, opened in a new tab only when this dashboard's sessions feed gave it (the engine resolved
      // it through the connection's mappings): the page can't send the browser anywhere else. A guest's, nowhere.
      else if (m?.type === "link" && typeof m.url === "string") {
        if (!latest.current.inert && sessionLink(latest.current.data, m.url))
          window.open(m.url, "_blank", "noopener,noreferrer");
      }
      // The page asks for tilt (rhythm.onTilt), or the person flipped its switch on the page
      // (rhythm.setTilt), kept here for this dashboard on this device (a guest's switch, nowhere).
      else if (m?.type === "tilt" && m.ask === true) setAsked(true);
      // A tap or a focus change in a page that asked settled: with no field taking typing focused and
      // tilt read now, the app takes the focus back from the frame, so the browser reads the phone again.
      else if (m?.type === "tilt" && typeof m.typing === "boolean") {
        typing.current = m.typing;
        if (!m.typing && readingNow.current) takeFocusBack(frameEl.current);
      } else if (m?.type === "tilt" && typeof m.on === "boolean") {
        if (!latest.current.inert) {
          const on = m.on;
          saveTilt(id, on);
          setSwitched({ id, on });
        }
      }
      // What the page keeps on this device (rhythm.keep), checked in kept.ts.
      else if (m?.type === "keep") {
        if (latest.current.keeps) saveKept(id, m.value);
      }
      // Where the person is in it (rhythm.place, and the bridge's own word of the scroll), checked in pagePlace.ts.
      else if (m?.type === "place" || m?.type === "scroll") {
        if (latest.current.places && focus.current !== undefined)
          savePlace(id, m.type === "place" ? { page: m.value } : { top: m.top });
      } else if (
        m?.type === "snapshot" &&
        latest.current.still &&
        latest.current.snapshotAsk !== undefined &&
        m.id === latest.current.snapshotAsk.id
      ) {
        // Once per ask: a second answer to the same id, from anyone on the channel, is not heard.
        const ask = latest.current.snapshotAsk.id;
        if (answered.current !== ask) {
          answered.current = ask;
          latest.current.onSnapshot?.(m);
        }
      } else if (
        m?.type === "write" &&
        Number.isInteger(m.id) &&
        typeof m.name === "string"
      ) {
        const ask = m.id as number;
        latest.current.onWrite(m.name, m.change, (answer) =>
          port.current?.postMessage({ type: "written", id: ask, answer }),
        );
      }
    };
    // The frame has no origin of its own, so the message can't name one; the
    // channel it carries is the only way back.
    frame.contentWindow?.postMessage({ type: "rhythm:init" }, "*", [
      channel.port2,
    ]);
    const now = latest.current.data;
    if (now?.dashboard.version === dashboard.version) send(now);
  };

  return (
    <iframe
      key={`${dashboard.id}:${dashboard.version}`}
      ref={setFrame}
      className={`dashboard-frame${drawn ? " drawn" : ""}`}
      hidden={hidden}
      title={`${dashboard.title} dashboard`}
      sandbox="allow-scripts allow-forms"
      referrerPolicy="no-referrer"
      allow=""
      srcDoc={doc}
      onLoad={(e) => connect(e.currentTarget)}
    />
  );
}
