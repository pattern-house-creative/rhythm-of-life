import {
  Suspense,
  lazy,
  useCallback,
  useEffect,
  useLayoutEffect,
  useRef,
  useState,
} from "react";
import { FeatureBoundary } from "./FeatureBoundary";
import { FullScreen } from "./FullScreen";
import { dashboardCache } from "./dashboardCache";
import { dashboardIdOf } from "./dashboards";
import type { Dashboard } from "./dashboards";
import type { launcherTarget } from "./launcherNavigation";
import type { GraphSession } from "./liveGraph";
import { pageAlone } from "./parts";

// Home's whole app, read only when the person goes where it is needed (below).
const App = lazy(() => import("./App"));

type Entry = NonNullable<ReturnType<typeof launcherTarget>>;
type Session = GraphSession;

// The launcher's dashboard reader (launcher.html): the dashboard first. Its version and data are read as the page
// starts (earlyDashboardReads.ts) and it draws as the app's full screen does, with none of Home's reads: no sky, no
// insights, no health sources. Home's app loads only when the person goes there: a mark on the page that leads to a
// star, a version arranged with Home's parts, or a dashboard that cannot open (which the app's full screen gives way
// to Home for, as it always has). A mark naming another saved dashboard opens it here. Access checks, the privacy
// curtain and what a return does stay with the page around it (launcherPage.tsx) and the native reader.
export default function LauncherReader({
  entry,
  session,
  first,
  ready,
}: {
  entry: Entry & { kind: "dashboard" };
  session: Session;
  // The household check around it passed for this showing (launcherPage.tsx).
  ready: boolean;
  // The entry's version, already asked for with its data; without it, the reader asks.
  first?: Promise<Dashboard | null>;
}) {
  const [open, setOpen] = useState<{ id: string; title: string } | null>(null);
  const [app, setApp] = useState<{ entry: Entry | null } | null>(null);
  const flight = useRef(0);
  // Opens a dashboard here once its version says it draws alone; anything else goes to the app.
  const show = useCallback(
    (id: string, version: Promise<Dashboard | null> | undefined) => {
      const request = ++flight.current;
      void (version ?? Promise.resolve(null))
        .catch(() => null)
        .then((d) => {
          if (request !== flight.current) return;
          // A version arranged with Home's own parts (a map, tiles, insights, a card) needs the app's sky and health
          // reads, so it opens in the app as before.
          if (d && !pageAlone(d.layout))
            return setApp({ entry: { kind: "dashboard", id } });
          // Kept, so the reader draws it at once; one that could not be read says so in its own frame.
          if (d) dashboardCache.keepVersion(d);
          setOpen({ id, title: d?.title ?? "Dashboard" });
        });
    },
    [],
  );
  useEffect(() => {
    show(entry.id, first ?? session.dashboard?.(entry.id));
  }, [entry.id, first, session, show]);
  // Where a mark on the page leads (dashboards.ts markLeadsTo): a saved dashboard opens here; a star that can be
  // read opens in the app's explorer, as the app's full screen does; anything else leads nowhere.
  const openStar = useCallback(
    async (graphId: string) => {
      const board = dashboardIdOf(graphId);
      if (board !== null) {
        const saved = await session.dashboards?.().catch(() => null);
        if (saved?.some((d) => d.id === board))
          show(board, session.dashboard?.(board));
        return;
      }
      const page = await session
        .retrieve("neighbors", graphId, {})
        .catch(() => null);
      if (page?.nodes.some((n) => n.id === graphId))
        setApp({ entry: { kind: "star", id: graphId } });
    },
    [session, show],
  );
  // The privacy curtain, as the app's (useHealthRefresh.ts): hidden, the page is covered at once, before React draws
  // again; shown, it stays covered until the household check passes again. The app keeps its own once it is open.
  const own = !app;
  useEffect(() => {
    if (!own) return;
    const cover = () => {
      if (document.hidden)
        document.documentElement.classList.add("privacy-curtain");
    };
    const hide = () =>
      document.documentElement.classList.add("privacy-curtain");
    document.addEventListener("visibilitychange", cover);
    window.addEventListener("pagehide", hide);
    return () => {
      document.removeEventListener("visibilitychange", cover);
      window.removeEventListener("pagehide", hide);
      document.documentElement.classList.remove("privacy-curtain");
    };
  }, [own]);
  useLayoutEffect(() => {
    if (own && ready && !document.hidden)
      document.documentElement.classList.remove("privacy-curtain");
  }, [own, ready]);
  if (app)
    return (
      <Suspense
        fallback={
          <main className="boot" role="status">
            <h1>Opening household</h1>
            <p>Loading Home.</p>
          </main>
        }
      >
        <App launcher entry={app.entry} />
      </Suspense>
    );
  if (!open)
    return (
      <section className="full-screen native-reader" aria-busy="true">
        <p className="dashboard-status">Opening this dashboard…</p>
      </section>
    );
  return (
    <FeatureBoundary
      key={open.id}
      close={() => setApp({ entry: null })}
      failed={() => setApp({ entry: null })}
    >
      <FullScreen
        id={open.id}
        title={open.title}
        session={session}
        exit={() => undefined}
        nativeReader
        onOpenStar={(id) => void openStar(id)}
      />
    </FeatureBoundary>
  );
}
