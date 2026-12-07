import {
  useCallback,
  useEffect,
  useLayoutEffect,
  useRef,
  useState,
} from "react";
import { afterArranging, arrangingNow } from "./arranging";
import { dashboardCache } from "./dashboardCache";
import { accessRefused } from "./readDeadline";
import { instance } from "./instance";
import type { Dashboard, DashboardData } from "./dashboards";
import type { GraphSession } from "./liveGraph";
import type { Layout } from "./parts";
import { takeVersion } from "./versionAsk";

// While a dashboard is open its feeds are read again every two minutes (and
// after Sync now has had time to land), with no AI call.
export const refreshMs = 120_000;
// One that reads Agent Team (a team or sessions feed) is read every 15 seconds:
// the engine observes T3 as often while such a feed is read
// (docs/dev/agent-team.md), so a change shows within about half a minute.
export const watchedRefreshMs = 15_000;
export function refreshFor(dashboard: Pick<Dashboard, "feeds"> | null | undefined) {
  return dashboard?.feeds.some((f) => f.kind === "team" || f.kind === "sessions")
    ? watchedRefreshMs
    : refreshMs;
}

// A version saved here (Studio's Save): every open view of that dashboard looks for it at once.
const savedEvent = "rhythm:dashboard-saved";
export const dashboardSaved = (id: string) =>
  window.dispatchEvent(new CustomEvent(savedEvent, { detail: { id } }));

type Loaded = { key: string; dashboard: Dashboard | null };
// How the drawn version is arranged now: its layout (null: the page alone),
// whether it was read whole, and its layout revision.
export interface Arrangement {
  layout: Layout | null;
  whole: boolean;
  revision: number;
}

// One dashboard's version as the reader, a panel or full screen shows it
// (DashboardView.tsx): the version asked for (null: the latest), read from the
// cache at once and again from the engine; the fallback to the version before
// when the newest doesn't draw; what its feeds hold now, read on open, every
// two minutes while visible (every 15 seconds for Agent Team, refreshFor) and
// on request; and how it is arranged, which the
// feed read brings when another screen changed it (docs/dev/screens.md 10.7),
// without any frame loading again. A newer version, saved meanwhile by an AI or
// in Studio, is looked for as often, from the saved dashboards' list (which has
// no pages), and drawn in place of the one open.
// Signed in as a person, a read that fails takes the page away, since its feeds' visibility can no longer be confirmed.
// `stays` is the launcher's reader, where a read nobody answered (no signal) leaves the page with what was read last,
// marked as a refresh that failed, with its time; a refusal takes it away there too.
export function useDashboardVersion(
  id: string,
  session: Pick<GraphSession, "dashboard" | "dashboardData" | "dashboards">,
  stays = false,
  // Open but out of sight (a phone's open ones): nothing is read until it shows again, and then at once if a read was
  // due meanwhile.
  resting = false,
) {
  // The version asked for (null: the latest) and a version that didn't draw. A reader opened from Settings › Sharing's
  // "View version N" starts at that version (versionAsk.ts).
  const [asked, setAsked] = useState<number | null>(() => takeVersion(id));
  const [failed, setFailed] = useState<{
    version: number;
    reason: string;
    fellBack: boolean;
  } | null>(null);
  const [loaded, setLoaded] = useState<Loaded | null>(null);
  // One that could not be read, asked for again by hand.
  const [tries, setTries] = useState(0);
  const [trying, setTrying] = useState(false);
  const retry = useCallback(() => {
    setTrying(true);
    setTries((n) => n + 1);
  }, []);
  const [data, setData] = useState<{
    id: string;
    version: number;
    read: DashboardData | null;
    readScope?: string;
    at: number;
    refreshFailed: boolean;
  } | null>(null);
  const readSequence = useRef(0);
  const [busy, setBusy] = useState(false);
  const [now, setNow] = useState(() => Date.now());
  const [arranged, setArranged] = useState<
    (Arrangement & { frame: string }) | null
  >(null);
  const key = `${id}:${asked ?? "latest"}`;
  const dashboard = loaded?.key === key ? loaded.dashboard : undefined;
  const frame = dashboard ? `${dashboard.id}:${dashboard.version}` : null;
  // The version's own arrangement, until a read or a change brings a newer one.
  const arrangement: Arrangement | null = !dashboard
    ? null
    : arranged?.frame === frame
      ? arranged
      : {
          layout: dashboard.layout,
          whole: dashboard.layoutWhole,
          revision: dashboard.layoutRevision,
        };
  // A newer arrangement of the drawn version, from a read; one no newer than
  // what is drawn changes nothing.
  const newer = useCallback(
    (d: Dashboard, read: Partial<Dashboard> | DashboardData["dashboard"]) => {
      if (read.layoutRevision === undefined || read.layout === undefined)
        return;
      const at = `${d.id}:${d.version}`;
      setArranged((a) => {
        const drawn = a?.frame === at ? a.revision : d.layoutRevision;
        return read.layoutRevision! > drawn
          ? {
              frame: at,
              layout: read.layout ?? null,
              whole: read.layoutWhole ?? false,
              revision: read.layoutRevision!,
            }
          : a;
      });
    },
    [],
  );

  // The version itself, with its page: the one read last opens at once, and
  // is replaced only if the engine now has a different one.
  useEffect(() => {
    if (!session.dashboard) return;
    const controller = new AbortController();
    // Feed visibility can change while the same login and dashboard version survive.
    const kept = instance().readScope ? undefined : dashboardCache.version(id, asked ?? undefined);
    // eslint-disable-next-line react/set-state-in-effect
    if (kept) setLoaded({ key, dashboard: kept });
    session.dashboard(id, asked ?? undefined, controller.signal).then(
      (d) => {
        if (controller.signal.aborted) return;
        setTrying(false);
        if (d && (d.id !== id || d.readScope !== instance().readScope)) d = null;
        if (d) dashboardCache.keepVersion(d, asked ?? undefined);
        else dashboardCache.forget(id);
        if (
          !kept ||
          !d ||
          d.version !== kept.version ||
          d.html !== kept.html ||
          d.test !== kept.test ||
          d.editsAllowed !== kept.editsAllowed
        )
          setLoaded({ key, dashboard: d });
        // Arranged since it was kept: drawn so, with the same frame.
        else newer(kept, d);
      },
      (error) => {
        if (controller.signal.aborted) return;
        setTrying(false);
        if (instance().readScope || accessRefused(error))
          dashboardCache.forget(id);
        if (!kept || !dashboardCache.version(id, asked ?? undefined))
          setLoaded({ key, dashboard: null });
      },
    );
    return () => controller.abort();
  }, [id, asked, key, session, newer, tries]);

  // A new version that breaks falls back to the one before it, once.
  const fail = useCallback(
    (reason: string) => {
      if (!dashboard) return;
      const back = asked === null && dashboard.version > 1;
      setFailed({ version: dashboard.version, reason, fellBack: back });
      if (back) setAsked(dashboard.version - 1);
    },
    [dashboard, asked],
  );

  // A newer version than the one open: the latest, when that is what is open, or a fix for the
  // newest when it didn't draw and the one before it is open instead. A version chosen by hand
  // stays. An arrangement being saved is answered first, and the look made again after it, so
  // the change is never drawn over another version and its outcome is always said.
  const recheckNow = useRef<(signal?: AbortSignal) => Promise<void>>(
    async () => {},
  );
  const recheck = useCallback(
    async (signal?: AbortSignal) => {
      if (!dashboard || !session.dashboards || !session.dashboard) return;
      const fix =
        asked !== null &&
        failed?.fellBack === true &&
        asked === failed.version - 1;
      if (asked !== null && !fix) return;
      let latest: number | undefined;
      try {
        latest = (await session.dashboards(signal)).find(
          (d) => d.id === dashboard.id,
        )?.latest;
      } catch {
        return;
      }
      const again = () =>
        afterArranging(dashboard.id, () => void recheckNow.current(signal));
      if (
        signal?.aborted ||
        latest === undefined ||
        (fix ? latest <= failed!.version : latest === dashboard.version)
      )
        return;
      if (arrangingNow(dashboard.id)) return again();
      const d = await session
        .dashboard(dashboard.id, undefined, signal)
        .catch(() => null);
      if (signal?.aborted || !d) return;
      if (d.id !== dashboard.id || d.readScope !== instance().readScope || d.readScope !== dashboard.readScope) {
        dashboardCache.forget(dashboard.id);
        setLoaded({ key, dashboard: null });
        return;
      }
      if (arrangingNow(dashboard.id)) return again();
      // Kept first, so the latest opens as this one at once, never the version before it.
      dashboardCache.keepVersion(d);
      if (fix) {
        if (d.version > failed!.version) {
          setFailed(null);
          setAsked(null);
        }
      } else
        setLoaded((l) =>
          l?.key === key && l.dashboard?.version !== d.version
            ? { key, dashboard: d }
            : l,
        );
    },
    [dashboard, session, asked, failed, key],
  );

  // Looked for with the feeds, by the version as it is then.
  useLayoutEffect(() => {
    recheckNow.current = recheck;
  });

  // What its feeds hold now: on open, every two minutes (or 15 seconds) while visible, and on request.
  const read = useCallback(
    async (signal?: AbortSignal) => {
      if (!dashboard || !session.dashboardData) return;
      const sequence = ++readSequence.current;
      setBusy(true);
      let result: DashboardData | null = null;
      let discard = false;
      try {
        result = await session.dashboardData(
          dashboard.id,
          dashboard.version,
          signal,
        );
      } catch (error) {
        discard = accessRefused(error);
      }
      if (signal?.aborted || sequence !== readSequence.current) return;
      const { id, version } = dashboard;
      if (discard || dashboard.readScope !== instance().readScope ||
          (result && (result.readScope !== dashboard.readScope || result.dashboard.id !== id || result.dashboard.version !== version))) {
        dashboardCache.forget(id);
        setLoaded({ key, dashboard: null });
        setData(null);
        setBusy(false);
        return;
      }
      if (result) {
        dashboardCache.keepData(result);
        newer(dashboard, result.dashboard);
      } else if (dashboard.readScope && !stays) dashboardCache.forget(id);
      const readAt = Date.now();
      setData((previous) => {
        const kept =
          (stays || !dashboard.readScope) && previous?.id === id && previous.version === version &&
          previous.readScope === dashboard.readScope
            ? previous
            : null;
        return {
          id,
          version,
          readScope: dashboard.readScope,
          read: result ?? kept?.read ?? null,
          at: result ? Date.parse(result.asOf) : (kept?.at ?? 0),
          refreshFailed: !result,
        };
      });
      setNow(readAt);
      setBusy(false);
    },
    [dashboard, session, newer, key, stays],
  );
  const rests = useRef(resting);
  const due = useRef(false);
  useEffect(() => {
    rests.current = resting;
    if (resting || !due.current) return;
    due.current = false;
    void read();
    void recheckNow.current();
  }, [resting, read]);
  useEffect(() => {
    if (!dashboard) return;
    const controller = new AbortController();
    // What was read last draws at once; the feeds are read again as it opens.
    const kept = dashboard.readScope ? undefined : dashboardCache.data(dashboard.id, dashboard.version);
    if (kept)
      // eslint-disable-next-line react/set-state-in-effect
      setData({
        id: dashboard.id,
        version: dashboard.version,
        read: kept,
        at: Date.parse(kept.asOf),
        refreshFailed: false,
      });
    void read(controller.signal);
    // The feeds every beat; a newer version, which reads the dashboards' list,
    // every two minutes still. A beat while the last beat's read is under way
    // is skipped, so a slow engine never has reads pile up.
    const every = refreshFor(dashboard);
    const recheckEvery = Math.max(1, Math.round(refreshMs / every));
    let beats = 0;
    let reading = false;
    const interval = setInterval(() => {
      const recheck = ++beats % recheckEvery === 0;
      if (rests.current) {
        due.current = true;
        return;
      }
      if (document.hidden) return setNow(Date.now());
      if (!reading) {
        reading = true;
        void read(controller.signal).finally(() => (reading = false));
      }
      if (recheck) void recheckNow.current(controller.signal);
    }, every);
    const visible = () => {
      if (document.hidden) return;
      if (rests.current) {
        due.current = true;
        return;
      }
      void read(controller.signal);
      void recheckNow.current(controller.signal);
    };
    const saved = (event: Event) => {
      if ((event as CustomEvent).detail?.id === dashboard.id)
        void recheckNow.current(controller.signal);
    };
    document.addEventListener("visibilitychange", visible);
    // The signal is back: a page that stayed without it reads at once, not at its next beat.
    if (stays) window.addEventListener("online", visible);
    window.addEventListener(savedEvent, saved);
    return () => {
      controller.abort();
      clearInterval(interval);
      document.removeEventListener("visibilitychange", visible);
      window.removeEventListener("online", visible);
      window.removeEventListener(savedEvent, saved);
    };
  }, [dashboard, read, stays]);

  // Draws an arrangement of this version in place (a change saved here, or put
  // back), and keeps a saved one with the version, so it opens so next time.
  const show = useCallback(
    (layout: Layout | null, revision: number, whole = true) => {
      if (!dashboard) return;
      setArranged({
        frame: `${dashboard.id}:${dashboard.version}`,
        layout,
        whole,
        revision,
      });
      if (whole && revision > dashboard.layoutRevision)
        dashboardCache.keepVersion(
          { ...dashboard, layout, layoutWhole: true, layoutRevision: revision },
          dashboard.version === dashboard.latest
            ? undefined
            : dashboard.version,
        );
    },
    [dashboard],
  );

  const current =
    dashboard && data?.id === dashboard.id && data.version === dashboard.version && data.readScope === dashboard.readScope
      ? data
      : null;
  return {
    dashboard,
    key,
    asked,
    setAsked,
    failed,
    setFailed,
    fail,
    current,
    read,
    recheck,
    busy,
    now,
    arrangement,
    show,
    retry,
    trying,
  };
}
