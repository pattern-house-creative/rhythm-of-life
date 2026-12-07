import {
  useCallback,
  useEffect,
  useLayoutEffect,
  useRef,
  useState,
} from "react";
import { mergePage } from "./knowledge";
import type { GraphPage } from "./knowledge";
import { boundGraph, emptyGraph } from "./liveGraph";
import type { GraphSession } from "./liveGraph";
import { retryDelay } from "./retry";
import { isDashboardId } from "./dashboards";

const noStars: readonly string[] = [];
// The map as it was last read, kept through a refresh that failed: not confirmed since.
const unconfirmed = (page: GraphPage): GraphPage => ({
  ...page,
  nodes: page.nodes.map((n) =>
    n.resource.availability === "stale"
      ? n
      : { ...n, resource: { ...n.resource, availability: "stale" as const } },
  ),
});

// A page shown again reads the map again only once its last good read is older than this, or
// when the last read failed or there is none (offline or lost access cleared it); coming back
// online and the 15-minute refresh read it as they did.
export const returnRefreshMs = 120_000;
export function readAgainOnReturn(
  last: { at: number; failed: boolean },
  now: number,
) {
  return last.failed || !(now - last.at <= returnRefreshMs);
}

// The pinned stars a page lacks (the map's overview left them out, or an older engine keeps no place for them), read
// by id with their links, as a kept star is, so a pin is always on the sky (docs/dev/sky-selection.md, P3): one page
// of what was read, or null when none is missing. A pinned dashboard is no map star (the app draws every dashboard
// itself: dashboards.ts withDashboards), so none is read. A pin that can't be read now stays off until the next refresh.
export async function readPinned(
  session: Pick<GraphSession, "retrieve">,
  page: Pick<GraphPage, "nodes">,
  pins: readonly string[],
  signal?: AbortSignal,
): Promise<GraphPage | null> {
  const held = new Set(page.nodes.map((n) => n.id));
  const missing = [...new Set(pins)]
    .filter((id) => !held.has(id) && !isDashboardId(id))
    .slice(0, 24);
  if (!missing.length) return null;
  const found = await Promise.all(
    missing.map((id) =>
      session.retrieve("neighbors", id, undefined, signal).catch(() => null),
    ),
  );
  const read = found.filter(
    (f): f is NonNullable<typeof f> => !!f && !signal?.aborted,
  );
  return read.length
    ? read.reduce<GraphPage>((a, b) => mergePage(a, b), emptyGraph())
    : null;
}

// `kept` is a star asked for by id (one a screen was told to show) that stays on the map, past
// refreshes that bring back only the overview, until it is let go. `lit` are stars brought onto
// the map together (a focused map part's, through its Explore), kept the same way while they
// are still there. `stays` is the launcher's reader, whose page is shown at once on a return and stays without
// signal (useHealthRefresh.ts): hidden or offline, the reads only stop, and every return reads the map again behind it.
export function useKnowledge(
  session: GraphSession | null,
  kept: string | null = null,
  lit: readonly string[] = noStars,
  stays = false,
) {
  const [page, setPage] = useState<GraphPage>(emptyGraph);
  const [pins, setPins] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [lastRefresh, setLastRefresh] = useState<string | null>(null);
  const [epoch, setEpoch] = useState(0);
  const pageRef = useRef(page),
    pinsRef = useRef(pins),
    flight = useRef<AbortController | null>(null),
    pinsFlight = useRef<AbortController | null>(null),
    lastStart = useRef(-Infinity),
    denied = useRef(false),
    // Refreshes failed in a row, and the next try after them.
    failures = useRef(0),
    retry = useRef<ReturnType<typeof setTimeout> | undefined>(undefined),
    again = useRef(() => {}),
    keptRef = useRef(kept),
    litRef = useRef(lit);
  useLayoutEffect(() => {
    pageRef.current = page;
    pinsRef.current = pins;
    keptRef.current = kept;
    litRef.current = lit;
  }, [page, pins, kept, lit]);
  // When the map was last read well, and whether a read failed since, for a return.
  const settled = useRef({ at: -Infinity, failed: false });
  useEffect(() => {
    settled.current = {
      at: lastRefresh ? Date.parse(lastRefresh) : -Infinity,
      failed: error !== null,
    };
  }, [lastRefresh, error]);
  const refresh = useCallback(async () => {
    if (
      !session ||
      flight.current ||
      document.hidden ||
      !navigator.onLine ||
      denied.current
    )
      return;
    const controller = new AbortController();
    flight.current = controller;
    lastStart.current = Date.now();
    clearTimeout(retry.current);
    setBusy(true);
    setError(null);
    // Optional saved pins are read alongside, in a flight of their own: a slow read
    // holds back neither the map nor Refresh, Discover or a search, and they apply
    // whenever they arrive. Only clearing the map (offline, signed out) drops them.
    if (session.pins && !pinsFlight.current) {
      const pinsRead = new AbortController();
      pinsFlight.current = pinsRead;
      session.pins(pinsRead.signal).then(
        (saved) => {
          if (pinsFlight.current === pinsRead) pinsFlight.current = null;
          if (pinsRead.signal.aborted) return;
          pinsRef.current = saved;
          setPins(saved);
          setPage((current) => boundGraph(current, saved));
          // A refresh still out reads them itself once its map is in; with none, against the map as it stands.
          if (!flight.current && pageRef.current.nodes.length)
            void readPinned(
              session,
              pageRef.current,
              saved,
              pinsRead.signal,
            ).then(
              (found) =>
                found &&
                !pinsRead.signal.aborted &&
                setPage((current) =>
                  boundGraph(mergePage(current, found), saved),
                ),
            );
        },
        () => {
          if (pinsFlight.current === pinsRead) pinsFlight.current = null;
        },
      );
    }
    try {
      let result = await session.refresh(pageRef.current, controller.signal);
      // A refresh that brings back only the overview leaves the kept star out: fetch it again,
      // with its links, as the explorer fetches a star's neighbours.
      const star = keptRef.current;
      if (star && !result.nodes.some((n) => n.id === star)) {
        const found = await session
          .retrieve("neighbors", star, undefined, controller.signal)
          .catch(() => null);
        if (found) result = mergePage(result, found);
      }
      const pinned = await readPinned(
        session,
        result,
        pinsRef.current,
        controller.signal,
      );
      if (pinned) result = mergePage(result, pinned);
      if (!controller.signal.aborted) {
        setPage(
          boundGraph(result, [
            ...pinsRef.current,
            ...(star ? [star] : []),
            ...litRef.current,
          ]),
        );
        setLastRefresh(new Date().toISOString());
        setEpoch((e) => e + 1);
        failures.current = 0;
      }
    } catch {
      // A refresh that failed (the app's server or the engine restarting, say) leaves the map as
      // it was last read, marked stale, and is tried again soon (retry.ts). Lost access clears it
      // (accessLost below), as going offline does; hiding the page only pauses it.
      if (!controller.signal.aborted) {
        pageRef.current = unconfirmed(pageRef.current);
        setPage(pageRef.current);
        setError(
          "Refresh could not finish. Your last retrieved graph is still available.",
        );
        retry.current = setTimeout(
          () => again.current(),
          retryDelay(failures.current++),
        );
      }
    } finally {
      if (flight.current === controller) {
        flight.current = null;
        setBusy(false);
      }
    }
  }, [session]);
  useEffect(() => {
    // Synchronize the working set when the external source session changes.
    // eslint-disable-next-line react/set-state-in-effect
    setPage(session?.initial ?? emptyGraph());
    pageRef.current = session?.initial ?? emptyGraph();
    denied.current = false;
    again.current = () => void refresh().catch(() => {});
    void refresh().catch(() => {});
    // Hidden, the reads stop and the map stays, behind the privacy curtain; it is read again when the
    // page is shown, once it is two minutes old (readAgainOnReturn). Offline and lost access clear it.
    const pause = () => {
      flight.current?.abort();
      flight.current = null;
      pinsFlight.current?.abort();
      pinsFlight.current = null;
      clearTimeout(retry.current);
      failures.current = 0;
      setBusy(false);
      lastStart.current = -Infinity;
    };
    const clear = () => {
      pause();
      settled.current = { at: -Infinity, failed: false };
      pageRef.current = emptyGraph();
      setPage(pageRef.current);
      setPins([]);
      pinsRef.current = [];
      setLastRefresh(null);
      setError(null);
    };
    // Back online: read again, at most once a second.
    const reconnect = () => {
      if (
        !document.hidden &&
        navigator.onLine &&
        Date.now() - lastStart.current > 1000
      )
        void refresh().catch(() => {});
    };
    // Shown again: read only once the map is old (readAgainOnReturn).
    const resume = () => {
      if (readAgainOnReturn(settled.current, Date.now())) reconnect();
    };
    const visibility = () => {
      if (!document.hidden) return resume();
      // A collection can move without changing dashboards or account access. References,
      // group labels and edges in this snapshot must be read with its native stars.
      if (stays) {
        pause();
        settled.current = { at: -Infinity, failed: false };
      } else if (pageRef.current.nodes.some((n) => n.resource.identity.provider === "memory")) clear();
      else pause();
    };
    const accessLost = () => {
      denied.current = true;
      clear();
    };
    const interval = setInterval(() => void refresh().catch(() => {}), 900_000);
    document.addEventListener("visibilitychange", visibility);
    const events = {
      pagehide: pause,
      pageshow: resume,
      offline: stays ? pause : clear,
      online: reconnect,
      "observatory-access-lost": accessLost,
    };
    for (const [event, handler] of Object.entries(events))
      window.addEventListener(event, handler);
    return () => {
      flight.current?.abort();
      flight.current = null;
      pinsFlight.current?.abort();
      pinsFlight.current = null;
      clearTimeout(retry.current);
      failures.current = 0;
      clearInterval(interval);
      document.removeEventListener("visibilitychange", visibility);
      for (const [event, handler] of Object.entries(events))
        window.removeEventListener(event, handler);
    };
  }, [session, refresh, stays]);
  // `keep` ranks like pins while the merged map is bounded, for a star asked for by id.
  const accept = (next: GraphPage, keep: string[] = []) => {
    if (document.hidden || !navigator.onLine || denied.current) return;
    flight.current?.abort();
    flight.current = null;
    setBusy(false);
    setPage((p) =>
      boundGraph(mergePage(p, next), [...pinsRef.current, ...keep]),
    );
  };
  // Pinning shows at once and is saved on the engine, which answers every pin;
  // if saving fails, the pins go back to what they were.
  const togglePin = (id: string) => {
    const before = pinsRef.current;
    const pinned = !before.includes(id);
    const next = pinned
      ? [...before, id].slice(-24)
      : before.filter((n) => n !== id);
    pinsRef.current = next;
    setPins(next);
    if (!session?.setPin) return;
    session.setPin(id, pinned).then(
      (saved) => {
        pinsRef.current = saved;
        setPins(saved);
      },
      () => {
        pinsRef.current = before;
        setPins(before);
      },
    );
  };
  const discoverMore = async () => {
    if (
      !session ||
      flight.current ||
      document.hidden ||
      !navigator.onLine ||
      denied.current
    )
      return;
    const controller = new AbortController();
    flight.current = controller;
    setBusy(true);
    setError(null);
    try {
      const result = await session.retrieve(
        "discover",
        "",
        pageRef.current.discoveryCursors,
        controller.signal,
        pageRef.current.discoveryStates,
      );
      if (!controller.signal.aborted)
        setPage((p) =>
          boundGraph(
            {
              ...mergePage(p, result),
              discoveryCursors: result.cursors,
              discoveryStates: result.sourceStates,
              completeness: result.completeness,
            },
            pinsRef.current,
          ),
        );
    } catch {
      if (!controller.signal.aborted)
        setError(
          "Discovery could not finish. Try again when the source is available.",
        );
    } finally {
      if (flight.current === controller) {
        flight.current = null;
        setBusy(false);
      }
    }
  };
  return {
    page,
    accept,
    pins,
    togglePin,
    busy,
    error,
    refresh,
    discoverMore,
    lastRefresh,
    epoch,
    session,
  };
}
export type KnowledgeController = ReturnType<typeof useKnowledge>;
