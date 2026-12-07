import {
  Suspense,
  lazy,
  useCallback,
  useEffect,
  useRef,
  useState,
} from "react";
import { FeatureBoundary } from "./FeatureBoundary";
import { FullScreen } from "./FullScreen";
import { dashboardCache } from "./dashboardCache";
import { dashboardIdOf } from "./dashboards";
import type { Dashboard } from "./dashboards";
import { askCard, opensCards, stillTapped } from "./launcherCards";
import type { launcherTarget } from "./launcherNavigation";
import type { GraphSession } from "./liveGraph";
import { pageAlone } from "./parts";

// Home's whole app, read only when the person goes where it is needed (below).
const App = lazy(() => import("./App"));

type Entry = NonNullable<ReturnType<typeof launcherTarget>>;
type Session = GraphSession;

// The launcher's dashboard reader (launcher.html): the dashboard first. Its version and data are read as the page
// starts (earlyDashboardReads.ts) and it draws as the app's full screen does, with none of Home's reads: no sky, no
// insights, no health sources. A mark on the page that names another saved dashboard opens it in a card of its own, and
// one that leads to a star opens it in the sky's card (launcherCards.ts): this page stays as it is. Home's app loads only
// where it is needed: a version arranged with Home's parts, a dashboard that cannot open (which the app's full screen
// gives way to Home for, as it always has), and a star in a launcher from before those cards. Access checks and what a return
// does stay with the page around it (launcherPage.tsx) and the native reader; the page has no privacy curtain.
export default function LauncherReader({
  entry,
  session,
  first,
  scope,
}: {
  entry: Entry & { kind: "dashboard" };
  session: Session;
  scope?: string;
  // The entry's version, already asked for with its data; without it, the reader asks.
  first?: Promise<Dashboard | null>;
}) {
  const [open, setOpen] = useState<{ id: string; title: string } | null>(null);
  const [app, setApp] = useState<{ entry: Entry | null } | null>(null);
  const flight = useRef<symbol | null>(null);
  // Opens a dashboard here once its version says it draws alone; anything else goes to the app.
  const show = useCallback(
    (id: string, version: Promise<Dashboard | null> | undefined) => {
      const request = Symbol();
      flight.current = request;
      void (version ?? Promise.resolve(null))
        .catch(() => null)
        .then((d) => {
          if (request !== flight.current) return;
          if (d && (d.id !== id || d.readScope !== scope)) {
            window.dispatchEvent(new Event("observatory-access-lost"));
            return;
          }
          // A version arranged with Home's own parts (a map, tiles, insights, a card) needs the app's sky and health
          // reads, so it opens in the app as before.
          if (d && !pageAlone(d.layout))
            return setApp({ entry: { kind: "dashboard", id } });
          // Kept, so the reader draws it at once; one that could not be read says so in its own frame.
          if (d) dashboardCache.keepVersion(d);
          setOpen({ id, title: d?.title ?? "Dashboard" });
        });
    },
    [scope],
  );
  useEffect(() => {
    show(entry.id, first ?? session.dashboard?.(entry.id));
    return () => { flight.current = null; };
  }, [entry.id, first, session, show]);
  // Where a mark on the page leads (dashboards.ts markLeadsTo): a saved dashboard, in its own card; a star that can be
  // read, in the sky's; anything else leads nowhere. A launcher without those cards, and a tap that no longer counts once
  // the star was read, open it here.
  const openStar = useCallback(
    async (graphId: string) => {
      const board = dashboardIdOf(graphId);
      // Asked for at once, while the tap counts. One that is not there any more says so in its card.
      if (board !== null && opensCards()) return askCard("dashboard", board);
      if (board !== null) {
        const saved = await session.dashboards?.().catch(() => null);
        if (saved?.some((d) => d.id === board))
          show(board, session.dashboard?.(board));
        return;
      }
      const page = await session
        .retrieve("neighbors", graphId, {})
        .catch(() => null);
      if (!page?.nodes.some((n) => n.id === graphId)) return;
      if (opensCards() && stillTapped()) askCard("star", graphId);
      else setApp({ entry: { kind: "star", id: graphId } });
    },
    [session, show],
  );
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
