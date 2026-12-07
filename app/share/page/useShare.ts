import { useCallback, useEffect, useRef, useState } from "react";
import type { DashboardData, FeedPayload } from "../../src/dashboards";
import type { WriteAnswer } from "../../src/PageFrame";
import { guestWriteRefusal } from "./bridge";
import { cleanFeeds, cleanView, guestRead, guestWrite } from "./reads";
import type { Refusal, SharedView, WriteResult } from "./reads";

// A change asked for with no answer at all (offline, the engine away) is asked once more after this
// long, with the same request id, so the engine makes it at most once either way.
export const writeRetryMs = 1_500;
// The engine's words that say the share's changes are no longer this guest's to make: the view is read
// again, so the page stops offering them.
const changesGone = new Set(["changes_off", "edits_off", "not_allowed", "not_declared"]);
// The engine's words for a change that may have been made: sent to the file with no answer back
// (unknown), made but not recorded (unrecorded), or the same request still under way (pending). Each
// is listed for the person who shared this, and for the guest here.
const mayBeMade = new Set(["unknown", "unrecorded", "pending"]);
// A change is sent only on the guest's own action: a press or a key in the page or around it, which
// the browser counts for a few seconds (navigator.userActivation, which a frame shares with the page
// that holds it). A browser that can't say refuses every change.
const pressedNow = () =>
  typeof navigator !== "undefined" &&
  (navigator as { userActivation?: { isActive?: boolean } }).userActivation?.isActive === true;
export const notPressed =
  "A change is made only when you press or type in the page, so nothing was written.";
export const oneAtATime = "Another change is still being made, so nothing was written.";
export const noAnswerAtAll =
  "No answer came, so that change may or may not have been made. Read the page again before trying again.";
// The changes made in this guest's name on this visit, newest first: made, with the engine's summary,
// or perhaps made (no answer, or not recorded), with the name the page gave it.
export type GuestChange = { request: string; at: number; made: boolean; summary: string };
export const changesKept = 20;
const requestId = () =>
  typeof crypto !== "undefined" && typeof crypto.randomUUID === "function"
    ? crypto.randomUUID()
    : null;

// The pace the app reads an open dashboard at (src/useDashboardVersion.ts): every 15 seconds while a
// feed reads Agent Team (a team or sessions feed), else every two minutes; the version looked for
// every two minutes, and again whenever the feeds answer for another one. Nothing is read while the
// page is hidden, and it reads at once when shown again. A refresh by hand counts at most once in
// ten seconds.
export const watchedMs = 15_000;
export const calmMs = 120_000;
export const viewMs = 120_000;
export const manualGapMs = 10_000;

export function paceFor(feeds: Record<string, Pick<FeedPayload, "kind">>) {
  return Object.values(feeds).some(
    (f) => f.kind === "team" || f.kind === "sessions",
  )
    ? watchedMs
    : calmMs;
}

export type ShareState =
  | { kind: "loading" }
  | { kind: "shown" }
  // No view was ever read: nothing to show yet, and it keeps trying.
  | { kind: "unreachable" }
  | { kind: "ended"; message: string }
  | { kind: "not_shared" }
  | { kind: "signed_out" };

const hiddenNow = () =>
  typeof document !== "undefined" && document.visibilityState === "hidden";

// Same page, same arrangement, same share: kept as it is, so nothing is drawn again.
const same = (a: SharedView, b: SharedView) =>
  JSON.stringify(a) === JSON.stringify(b);

// One share as a guest reads it: its view (the page, its controls and layout parts), what its feeds
// hold now, and how the last read went. Ended, not shared and signed out stop every read.
export function useShare(id: string) {
  const [state, setState] = useState<ShareState>({ kind: "loading" });
  const [view, setView] = useState<SharedView | null>(null);
  const [data, setData] = useState<DashboardData | null>(null);
  const [refreshFailed, setRefreshFailed] = useState(false);
  const [pace, setPace] = useState(calmMs);
  const [firstVisit, setFirstVisit] = useState<boolean | null>(null);
  const [cooling, setCooling] = useState(false);
  const [changes, setChanges] = useState<GuestChange[]>([]);
  const viewRef = useRef<SharedView | null>(null),
    reading = useRef(false),
    writing = useRef(false),
    stopped = useRef(false),
    signal = useRef<AbortSignal | null>(null),
    lastManual = useRef(Number.NEGATIVE_INFINITY),
    coolTimer = useRef<ReturnType<typeof setTimeout> | null>(null);

  const refused = useCallback((r: Refusal) => {
    if (r.kind === "failed") {
      if (viewRef.current) setRefreshFailed(true);
      else setState({ kind: "unreachable" });
      return;
    }
    stopped.current = true;
    setState(
      r.kind === "ended"
        ? { kind: "ended", message: r.message ?? "This share has ended." }
        : { kind: r.kind },
    );
  }, []);

  const readView = useCallback(
    async (s: AbortSignal): Promise<SharedView | null> => {
      const answer = await guestRead("view", { share: id }, s);
      if (s.aborted || stopped.current) return null;
      if (!answer.ok) {
        refused(answer);
        return null;
      }
      const fresh = cleanView(answer.value, id);
      if (!fresh) {
        refused({ ok: false, kind: "failed", message: null });
        return null;
      }
      const before = viewRef.current;
      const next = before && same(before, fresh) ? before : fresh;
      viewRef.current = next;
      setView(next);
      setFirstVisit((f) => f ?? fresh.share.firstVisit);
      setState((st) => (st.kind === "shown" ? st : { kind: "shown" }));
      return next;
    },
    [id, refused],
  );

  // What the feeds hold now, for the version shown; an answer for another version reads the view
  // again first (once), so the data always matches the page it goes to.
  const readFeeds = useCallback(
    async (s: AbortSignal): Promise<void> => {
      const once = async (again: boolean): Promise<void> => {
        const answer = await guestRead("feeds", { share: id }, s);
        if (s.aborted || stopped.current) return;
        if (!answer.ok) return refused(answer);
        const feeds = cleanFeeds(answer.value);
        if (!feeds)
          return refused({ ok: false, kind: "failed", message: null });
        if (feeds.version !== viewRef.current?.page.version) {
          const fresh = await readView(s);
          if (!fresh || s.aborted) return;
          if (feeds.version !== fresh.page.version)
            return again
              ? once(false)
              : refused({ ok: false, kind: "failed", message: null });
        }
        setData({
          asOf: feeds.asOf,
          feeds: feeds.feeds,
          dashboard: { id, version: feeds.version },
        });
        setRefreshFailed(false);
        setPace(paceFor(feeds.feeds));
      };
      return once(true);
    },
    [id, refused, readView],
  );

  // One beat: the feeds, or the view and then the feeds while none was read yet. A beat while the
  // last is under way is skipped, so a slow engine never has reads pile up.
  const beat = useCallback(async () => {
    const s = signal.current;
    if (!s || s.aborted || stopped.current || reading.current) return;
    reading.current = true;
    try {
      if (viewRef.current) await readFeeds(s);
      else if (await readView(s)) await readFeeds(s);
    } finally {
      if (signal.current === s) reading.current = false;
    }
  }, [readFeeds, readView]);

  // Opening: the view, then its feeds.
  useEffect(() => {
    const controller = new AbortController();
    signal.current = controller.signal;
    reading.current = false;
    void beat();
    return () => {
      controller.abort();
      signal.current = null;
      reading.current = false;
    };
  }, [beat]);

  const live = state.kind === "shown" || state.kind === "unreachable";
  // The feeds at their pace, while shown; at once when the page is shown again.
  useEffect(() => {
    if (!live) return;
    const every = setInterval(() => {
      if (!hiddenNow()) void beat();
    }, pace);
    const shown = () => {
      if (!hiddenNow()) void beat();
    };
    document.addEventListener("visibilitychange", shown);
    return () => {
      clearInterval(every);
      document.removeEventListener("visibilitychange", shown);
    };
  }, [live, pace, beat]);
  // The version, every two minutes: a newer one confirmed for guests, or a narrower one served.
  useEffect(() => {
    if (!live) return;
    const every = setInterval(() => {
      const s = signal.current;
      if (!s || hiddenNow() || !viewRef.current) return;
      const shown = viewRef.current.page.version;
      void readView(s).then((fresh) => {
        if (fresh && fresh.page.version !== shown) void beat();
      });
    }, viewMs);
    return () => clearInterval(every);
  }, [live, readView, beat]);
  useEffect(
    () => () => {
      if (coolTimer.current) clearTimeout(coolTimer.current);
    },
    [],
  );

  // A change the page asks for (Guest changes, docs/dev/sharing.md): while the view says this guest's
  // changes are on, on the guest's own press, one at a time, sent with an id of its own, made at most
  // once by the engine, which decides everything; the page hears what was made or why not, and each
  // change made in the guest's name, or perhaps made, is listed outside the page. Made or perhaps
  // made, the feeds are read again; refused because the share's changes no longer hold, the view is
  // read again; the share gone, it stops.
  const write = useCallback(
    (name: string, change: unknown, reply: (answer: WriteAnswer) => void) => {
      const shown = viewRef.current;
      const s = signal.current;
      if (!shown?.share.changes || !s || stopped.current)
        return reply(guestWriteRefusal);
      if (!pressedNow()) return reply({ ok: false, reason: notPressed });
      if (writing.current) return reply({ ok: false, reason: oneAtATime });
      const request = requestId();
      if (!request) return reply(guestWriteRefusal);
      writing.current = true;
      const listed = (made: boolean, summary: string) =>
        setChanges((list) =>
          [{ request, at: Date.now(), made, summary }, ...list].slice(0, changesKept),
        );
      const body = { share: id, request, name, change };
      void (async () => {
        try {
          let result: WriteResult = await guestWrite(body, s);
          if (result.kind === "unanswered" && !s.aborted) {
            await new Promise((done) => setTimeout(done, writeRetryMs));
            if (!s.aborted) result = await guestWrite(body, s);
          }
          if (s.aborted) return;
          switch (result.kind) {
            case "made":
              listed(true, result.summary);
              reply({ ok: true, summary: result.summary });
              void beat();
              return;
            case "refused":
              if (mayBeMade.has(result.code)) {
                listed(false, name);
                void beat();
              }
              reply({ ok: false, reason: result.reason });
              if (changesGone.has(result.code)) void readView(s);
              return;
            case "gone":
              reply({ ok: false, reason: "This share is no longer open to you." });
              refused(result.refusal);
              return;
            default:
              // Asked twice with no answer: it may have reached the engine, so it's listed.
              listed(false, name);
              reply({ ok: false, reason: noAnswerAtAll });
              void beat();
          }
        } finally {
          writing.current = false;
        }
      })();
    },
    [id, beat, readView, refused],
  );

  // A refresh by hand: at most once in ten seconds (false: too soon, nothing read).
  const refresh = useCallback(() => {
    const now = Date.now();
    if (now - lastManual.current < manualGapMs) return false;
    lastManual.current = now;
    setCooling(true);
    if (coolTimer.current) clearTimeout(coolTimer.current);
    coolTimer.current = setTimeout(() => setCooling(false), manualGapMs);
    void beat();
    return true;
  }, [beat]);

  return {
    state,
    view,
    // Only data read for the version shown.
    data:
      data && view && data.dashboard.version === view.page.version
        ? data
        : null,
    refreshFailed,
    firstVisit: firstVisit === true,
    cooling,
    refresh,
    write,
    changes,
  };
}
