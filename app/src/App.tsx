import {
  lazy,
  Suspense,
  useEffect,
  useLayoutEffect,
  useRef,
  useState,
  useMemo,
  useCallback,
  useSyncExternalStore,
} from "react";
import type { ReactNode, RefObject } from "react";
import { AnimatePresence, MotionConfig, motion } from "motion/react";
import { ChevronRight, Settings2, RefreshCw, WifiOff } from "lucide-react";
import {
  isDemo,
  previewHealth,
  sourceDayZone,
  statusLabel,
} from "./health";
import { When } from "./When";
import { createApiSession } from "./apiClient";
import { reloadFromNetwork } from "./appUpdates";
import { catalogProvider, instance } from "./instance";
import { askCard, opensCards } from "./launcherCards";
import { launcherTarget } from "./launcherNavigation";
import { useHealthRefresh } from "./useHealthRefresh";
import { useKnowledge } from "./useKnowledge";
import { useDashboards } from "./useDashboards";
import { dashboardSaved } from "./useDashboardVersion";
import { useMapRebuild } from "./useMapRebuild";
import {
  dashboardOf,
  dashboardStarId,
  isDashboardStar,
  markLeadsTo,
  withDashboards,
} from "./dashboards";
import type { Corner } from "./dashboards";
import type { CardShape } from "./dashboardFrame";
import { ambientWindow, workOf } from "./graphView";
import { displayTitle } from "./graph";
import { filterNodes } from "./model";
import {
  adoptScreenName,
  cleanName,
  cut,
  defaultTiles,
  demoScreenIdentity,
  followHome,
  saveGrid,
  saveHome,
  saveLayout,
  saveScreenName,
  saveAutomaticLinks,
  saveTiles,
  saveWorkItems,
  savedGrid,
  savedHome,
  savedLayout,
  savedAutomaticLinks,
  savedTiles,
  savedWorkItems,
  screenIdentity,
  settingsStored,
  takeNewScreenId,
  watchScreenName,
  watchSettings,
} from "./screens";
import type { FullView, Home, Layout, Showing, Tile, Tiles } from "./screens";
import { LiveScreen } from "./LiveScreen";
import { ShareNotes } from "./ShareNotes";
import { MoveNotes } from "./MoveNotes";
import { focusShare } from "./sharingStore";
import { FullScreen } from "./FullScreen";
import { Studio } from "./Studio";
import type { ScreenActions, ScreenView } from "./LiveScreen";
import type { DemoState } from "./model";
import { FeatureBoundary } from "./FeatureBoundary";
import { RhythmMark } from "./RhythmMark";
import { SignedIn } from "./SignIn";
import { askSignIn } from "./signInState";
import { ResurfaceCard } from "./ResurfaceCard";
import { EarlierInsights, InsightCard } from "./InsightCard";
import { useInsights } from "./useInsights";
import type { DailyInsight } from "./insights";
import { glucoseSlot } from "../server/healthState";
import { canonical, cleanHomeGrid, firstHomeGrid, partLabel } from "./parts";
import type { HomeGrid, HomeId, Part } from "./parts";
import { PartsGrid } from "./PartsGrid";
import type { GridChange, GridOutcome, GridPart } from "./PartsGrid";
import { arrangeInPlace, measureHomeGrid, refuseInPlace } from "./arranging";
import type { DashboardParts } from "./DashboardView";
import type { Dashboard } from "./dashboards";
import type { Trail } from "./Explorer";
import { CardPart } from "./parts/CardPart";
import { ChangedPart } from "./parts/ChangedPart";
import { GlucosePart, MainHint } from "./parts/GlucosePart";
import { MapPart } from "./parts/MapPart";
import { PartBoundary } from "./parts/PartBoundary";
import type { ExploreLit, MapSky } from "./parts/MapPart";
import { nativeParts } from "./parts/nativeParts";
import { garminOn, glucoseOn, insightsShown } from "./parts/partData";
import { RecoveryPart } from "./parts/RecoveryPart";
import { TrainingPart } from "./parts/TrainingPart";
import { dashboardsAt, isOpenPlace, openedAt, rememberScroll, screenAtEntry, outOf, panesOf, placeHash, placeLayers, placesAtAddress, placeOf } from "./places";
import { afterClosing, alongBar, boardsOf, closePlace, isBoard, keptOpen, maxOpen, nothingOpen, openPlace, phoneRule, markUsed } from "./openPlaces";
import type { OpenPlaces } from "./openPlaces";
import { PhoneBar } from "./PhoneBar";
import { maxPanes, replacePane } from "./panes";
import type { Place, Section } from "./places";
import { fetchedAhead } from "./fetchedAhead";

// The explorer's and details' code is fetched ahead (the effect after
// `overview`) and then handed to React.lazy at once (fetchedAhead.ts).
const detailsCode = fetchedAhead(() =>
  import("./Details").then((m) => ({ default: m.Details })),
);
const explorerCode = fetchedAhead(() => import("./Explorer"));
const Details = lazy(detailsCode.now);
const Explorer = lazy(explorerCode.now);
const Settings = lazy(() =>
  import("./Settings").then((m) => ({ default: m.Settings })),
);
const DashboardBrowser = lazy(() =>
  import("./DashboardBrowser").then((m) => ({ default: m.DashboardBrowser })),
);
const MemoriesPlace = lazy(() => import("./MemoriesPlace"));
const PhoneDashboards = lazy(() =>
  import("./DashboardBrowser").then((m) => ({ default: m.PhoneDashboards })),
);
const DashboardCard = lazy(() => import("./DashboardCard"));
import "./App.css";
import "./Settings.css";
export type View =
  | "ambient"
  | "explore"
  | "glucose"
  | "recovery"
  | "training"
  | "changed"
  | "insight"
  | "dashboard";
// With no input for this long, an open view eases back to the ambient sky.
export const idleReturnMs = 120_000;
const noStars: readonly string[] = [];
const noPlaces: string[] = [];
// How the tiles sit around the sky: one in each corner, the main slot as a
// full-height column on the left, or all four in a band along the bottom
// (screens.ts keeps it, and where each tile sits, for this screen).
export type { Layout };
// A tile's place as its grid area (App.css); the changed tile's is "context".
const area = (place: Tile) => (place === "changed" ? "context" : place);
// Whether a media query matches now, following it as the window changes.
function useMedia(query: string) {
  return useSyncExternalStore(
    (change) => {
      const list = window.matchMedia(query);
      list.addEventListener("change", change);
      return () => list.removeEventListener("change", change);
    },
    () => window.matchMedia(query).matches,
  );
}
function Clock() {
  const [time, setTime] = useState(() => new Date());
  useEffect(() => {
    const t = setInterval(() => setTime(new Date()), 30000);
    return () => clearInterval(t);
  }, []);
  return (
    <time dateTime={time.toISOString()}>
      {time.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })}
      <span>LOCAL</span>
    </time>
  );
}
// A Home part's group label: "Map", or the corner's name as Settings says it.
const homeLabel = (part: GridPart) =>
  part.id === "map" ? "Map" : `${partLabel({ parts: [part] }, part.id)} corner`;
// A Home part dropped where it can't go says why in the screen's note.
const refuseHome = (reason: string) => void refuseInPlace(reason);
// The grips over a Home drawn as today (docs/dev/screens.md 10.10): one for each of its five
// parts, where the grid the first move or resize would make puts it, measured from what Home
// draws (10.5). Nothing moves until someone uses one.
function HomeArranging({
  home,
  layout,
  tiles,
  drawn,
  arrange,
}: {
  home: RefObject<HTMLDivElement | null>;
  layout: Layout;
  tiles: Tiles;
  // Home's empty corners, which change the areas it draws.
  drawn: string | undefined;
  arrange: (change: GridChange<GridPart>) => Promise<GridOutcome>;
}) {
  const [first, setFirst] = useState(() => firstHomeGrid(layout, tiles));
  useLayoutEffect(() => {
    const element = home.current;
    if (!element) return;
    const measure = () => {
      const next = firstHomeGrid(
        layout,
        tiles,
        measureHomeGrid(element, tiles),
      );
      setFirst((was) => (canonical(was) === canonical(next) ? was : next));
    };
    measure();
    if (typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver(measure);
    observer.observe(element);
    return () => observer.disconnect();
  }, [home, layout, tiles, drawn]);
  return (
    <PartsGrid
      parts={first.parts}
      homeMode
      overlay
      label={homeLabel}
      arrange={arrange}
      refused={refuseHome}
    />
  );
}
const dashboardCard = (id: string) => askCard("dashboard", id);

export default function App({ launcher = false, entry }: {
  launcher?: boolean;
  entry?: ReturnType<typeof launcherTarget>;
}) {
  const [launcherEntry] = useState(() =>
    entry === undefined ? launcherTarget(location.hash) : entry,
  );
  const [launcherPending, setLauncherPending] = useState(!!launcherEntry);
  const [launcherError, setLauncherError] = useState(false);
  const [launcherRetry, setLauncherRetry] = useState(0);
  const ambientScroll = useRef(0);
  // The room the phone's bar takes (index.css --phone-bar): the web app's alone, since the launcher draws its own bar
  // outside the page.
  useLayoutEffect(() => {
    if (launcher) return;
    const root = document.documentElement;
    root.setAttribute("data-phone-bar", "");
    return () => root.removeAttribute("data-phone-bar");
  }, [launcher]);
  const [restored] = useState(() => launcher || launcherEntry ? null : screenAtEntry());
  // A phone has one place per thing (docs/dev/screens.md, "One place per thing on a phone"): the dashboards open in
  // Dashboards, Memories and the sky, each kept as it was left while another shows, with the bar to move between them
  // (PhoneBar.tsx). The launcher's reader is one page at a time, with a bar of its own outside it.
  const small = useMedia(phoneRule);
  const phone = small && !launcher;
  // In the launcher another dashboard, or a star a dashboard leads to, opens in a card of its own and this page stays.
  const ownCards = launcher && opensCards();
  // Where the address says the person was (places.ts). Memories and the sky are places of their own on a phone alone: a
  // desktop opens their address in the explorer, which holds both.
  const [start] = useState(() => {
    const places = placesAtAddress(phone);
    const last = places.at(-1);
    return !phone && (last?.kind === "memories" || last?.kind === "sky")
      ? { trail: [], explorer: last.kind }
      : { trail: places, explorer: null };
  });
  const [view, setView] = useState<View>(
      start.explorer ? "explore" : (restored?.view ?? "ambient"),
    ),
    [selected, setSelected] = useState<string | null>(null);
  // Settings or Dashboards, when the person went there (places.ts): from the address the app opened at, so a reload or
  // a tab the browser discarded opens the same place.
  const [routeTrail, setRouteTrail] = useState<Place[]>(start.trail);
  const place = routeTrail.at(-1) ?? null;
  // The pane last used in Dashboards ("Dashboards side by side"); on a phone, the dashboard shown there.
  const [paneUsed, setPaneUsed] = useState<string | null>(() => restored?.pane ?? null);
  // What is open on a phone (openPlaces.ts), from the address and what its history entry kept: opaque ids alone.
  const [opened, setOpened] = useState<OpenPlaces>(() =>
    phone
      ? openedAt({ order: keptOpen(history.state?.rhythmOpen) ?? [], used: [] }, start.trail)
      : nothingOpen,
  );
  // The bar's list unfolded, over the entries it unfolded on: their addresses stay as they were until it folds, whatever
  // is closed from it, so folding is one step back.
  const [listed, setListed] = useState<{ over: string[] | null } | null>(() =>
    phone && restored?.list ? { over: null } : null,
  );
  // Where Memories opens at, for the explorer's "Open in Memories".
  const [memoriesAt, setMemoriesAt] = useState<{ start: string | null; project: string | null; nonce: number }>(
    { start: null, project: null, nonce: 0 },
  );
  // The place chosen last and how often, so the keyboard goes to its heading; and the dashboards shown again whose page
  // should take a focus held for it meanwhile.
  const [chosen, setChosen] = useState<{ id: string; n: number } | null>(null);
  const [asks, setAsks] = useState<Record<string, number>>({});
  const [state, setState] = useState<DemoState>("ready"),
    [paused, setPaused] = useState(false);
  const {
    data: rawData,
    refreshing,
    refresh,
  } = useHealthRefresh(
    // Lost access, going offline or a stop clears everything private, and where the person was goes with it. Hiding
    // the page never does: it only covers it, so a tab switch, a minimised window, the launcher's reader
    // in the background or a file opened in the Android browser comes back exactly as it was left.
    useCallback((failed: boolean) => {
      setView("ambient");
      setSelected(null);
      setRouteTrail([]);
      setOpened(nothingOpen);
      setListed(null);
      setFull(null);
      setCardPanel(null);
      setReader(null);
      setInsightId(null);
      setKeptStar(null);
      setKeptDashboard(null);
      setKeptLit(noStars);
      setTrail(null);
      setRequest(null);
      setPanelFrom(null);
      setHeld(false);
      explorerState.current = { selected: null, reader: null, query: "" };
      setState(failed ? "error" : "ready");
    }, []),
    launcher,
  );
  const [online, setOnline] = useState(navigator.onLine);
  const hasData = !!rawData;
  // Access came back by itself (useHealthRefresh tries again): the error it left goes with it.
  useEffect(() => {
    // eslint-disable-next-line react/set-state-in-effect
    if (hasData) setState((s) => (s === "error" ? "ready" : s));
  }, [hasData]);
  const graphDemo = rawData ? isDemo(rawData) : false;
  const data = useMemo(
    () => (rawData ? previewHealth(rawData, state) : null),
    [rawData, state],
  );
  const session = useMemo(
    () => (hasData ? createApiSession(graphDemo) : null),
    [hasData, graphDemo],
  );
  // The star a command opened, which may lie beyond the map's overview (the
  // engine checks its whole map), and a dashboard one opened whatever stars it
  // reads: both kept on the sky until Home.
  const [keptStar, setKeptStar] = useState<string | null>(null),
    [keptDashboard, setKeptDashboard] = useState<string | null>(null);
  // The stars a dashboard's focused map lit in the explorer (its Explore), kept until Home too.
  const [keptLit, setKeptLit] = useState<readonly string[]>(noStars);
  const knowledge = useKnowledge(session, keptStar, keptLit, launcher);
  const insights = useInsights(session, launcher);
  // Saved dashboards join the sky as stars of their own, linked to every star
  // they read.
  const dashboards = useDashboards(session, launcher);
  const skyPage = useMemo(
    () =>
      withDashboards(knowledge.page, dashboards.list, graphDemo, keptDashboard),
    [knowledge.page, dashboards.list, graphDemo, keptDashboard],
  );
  const sky = useMemo(
    () => ({ ...knowledge, page: skyPage }),
    [knowledge, skyPage],
  );
  // Refresh also asks the engine to rebuild the map, so a change at a source,
  // like a deleted Drive file, shows within a couple of minutes.
  const { refresh: rereadMap } = knowledge,
    { reload: rereadDashboards } = dashboards;
  const rebuildMap = useMapRebuild(
    session,
    useCallback(() => {
      void rereadMap().catch(() => {});
      void rereadDashboards();
    }, [rereadMap, rereadDashboards]),
  );
  // A dashboard to open in the explorer's reader as it opens.
  const [reader, setReader] = useState<string | null>(null);
  // What a command asks of the explorer, even while it is open (a star, a
  // dashboard in the reader, a search), and what the explorer shows now.
  const [request, setRequest] = useState<{
    nonce: number;
    star?: string;
    reader?: string;
    search?: string;
    typing?: boolean;
    trail?: Trail;
    memories?: true;
  } | null>(start.explorer === "memories" ? { nonce: 0, memories: true } : null);
  const requests = useRef(0);
  const explorerState = useRef<{
    selected: string | null;
    reader: string | null;
    query: string;
  }>({ selected: null, reader: null, query: "" });
  const onExplorerState = useCallback(
    (s: typeof explorerState.current) => {
      explorerState.current = s;
    },
    [],
  );
  // A view a command opened stays until the next command, Home, or someone
  // using this screen, instead of drifting back to the sky when idle.
  const [held, setHeld] = useState(false);
  // This copy of the app as a live screen (LiveScreen.tsx): its id and name,
  // a tab of its own in the demo, and where its tiles sit. A new id once the
  // engine refused this one as another app login's (a viewer session started
  // or ended in this browser, docs/dev/screens.md 3.2), or the one another tab
  // took then.
  const [taken, setTaken] = useState<ReturnType<typeof screenIdentity> | null>(
    null,
  );
  const identity = useMemo(
    () => (graphDemo ? demoScreenIdentity() : (taken ?? screenIdentity())),
    [graphDemo, taken],
  );
  const [renamed, setRenamed] = useState<string | null>(null);
  const takeScreenId = (refused: string) => {
    if (graphDemo) return false;
    const next = takeNewScreenId(refused);
    if (!next) return false;
    setTaken(next);
    setRenamed(null);
    return true;
  };
  const screen = { id: identity.id, name: renamed ?? identity.name };
  // With an engine, the tabs of one browser share its screen: a rename in
  // another tab shows here too (looked for again when the page is shown), so
  // this tab's next listen keeps it.
  useEffect(
    () => (graphDemo ? undefined : watchScreenName(identity.id, setRenamed)),
    [graphDemo, identity.id],
  );
  const [stored] = useState(settingsStored);
  const [tiles, setTilesState] = useState<Tiles>(
    () => savedTiles() ?? defaultTiles,
  );
  const setTiles = (next: Tiles) => {
    setTilesState(next);
    saveTiles(next);
  };
  // This screen's Home grid (docs/dev/screens.md 10.5): none until someone moves or resizes a
  // part of Home here, kept like the layout and tiles, and dropped when a layout is chosen.
  const [grid, setGridState] = useState<HomeGrid | null>(savedGrid);
  const setGrid = (next: HomeGrid | null) => {
    const kept = next && cleanHomeGrid(next);
    if (next && !kept) return;
    setGridState(kept);
    saveGrid(kept);
  };
  // Home as it is drawn, which the first move or resize measures.
  const homeRef = useRef<HTMLDivElement>(null);
  // A part moved from the grips over an unchanged Home keeps the keyboard's
  // place: once Home is drawn as a grid, that part's grip has focus.
  const regrip = useRef<string | null>(null);
  useEffect(() => {
    const id = regrip.current;
    regrip.current = null;
    if (id && document.activeElement === document.body)
      homeRef.current
        ?.querySelector<HTMLElement>(`[data-part="${id}"] > .parts-grip`)
        ?.focus({ preventScroll: true });
  }, [grid]);
  // This screen's Home: the sky and tiles, or a dashboard shown full screen
  // whenever it goes Home (and when it opens).
  const [home, setHomeState] = useState<Home>(savedHome);
  // A dashboard filling the display over whatever is open: this screen's Home,
  // or one shown until someone exits, Home or the next command (overHome when
  // it replaced the Home dashboard, which exiting it shows again).
  const [full, setFull] = useState<FullView | null>(() =>
    restored?.full ? { id: restored.full, home: false } : home && !place && view === "ambient" ? { id: home.dashboard, home: true } : null,
  );
  // When a person last touched this screen (a pointer, a key or a touch, never
  // a command), so an assistant can tell which screen someone is at. It goes
  // out as how long ago, so the time is the server's clock, not this device's.
  const touchedAt = useRef<number | null>(null);
  useEffect(() => {
    const touched = () => (touchedAt.current = Date.now());
    const events = ["pointerdown", "pointermove", "keydown", "touchstart"];
    const options = { capture: true, passive: true };
    for (const e of events) window.addEventListener(e, touched, options);
    return () => {
      for (const e of events) window.removeEventListener(e, touched, options);
    };
  }, []);
  // The dashboard a corner card grew into, like a stat card into its panel.
  const [cardPanel, setCardPanel] = useState<{
    id: string;
    corner?: Corner;
  } | null>(restored?.card ? { id: restored.card } : null);
  // The insight open in its panel and where the panel grew from, and the
  // trail an insight lit in the explorer.
  const [insightId, setInsightId] = useState<string | null>(restored?.insight ?? null),
    [insightFrom, setInsightFrom] = useState("tile-changed");
  // Where a health panel grows from when a dashboard's part opened it (null: Home's tile).
  const [panelFrom, setPanelFrom] = useState<string | null>(null);
  const [trail, setTrail] = useState<{
    title: string;
    stars: { id: string; title: string }[];
  } | null>(null);
  const overview = useMemo(
    () => ambientWindow(skyPage, knowledge.pins),
    [skyPage, knowledge.pins],
  );
  // Load the explorer and detail views shortly after the sky appears, so the
  // first tap opens them in place instead of waiting on a download.
  useEffect(() => {
    if (!hasData) return;
    const t = setTimeout(() => {
      void detailsCode.fetch().catch(() => {});
      void explorerCode.fetch().catch(() => {});
      void import("./Settings");
    }, 1500);
    return () => clearTimeout(t);
  }, [hasData]);
  useEffect(() => {
    const update = () => setOnline(navigator.onLine);
    window.addEventListener("online", update);
    window.addEventListener("offline", update);
    return () => {
      window.removeEventListener("online", update);
      window.removeEventListener("offline", update);
    };
  }, []);
  // The app keeps a history entry for each layer over Home, so a phone's back gesture (or the browser's Back) steps
  // back through them instead of leaving the app: Settings or Dashboards, a section of Settings or a dashboard open
  // there (each at its own address, places.ts), an open view, and a dashboard full screen over the sky, a view or a
  // place. A Home dashboard full screen is Home itself and keeps none, as the sky does. `pushed` is the address each
  // entry the app pushed carries, the lowest first.
  const pushed = useRef<string[]>([]);
  // The sky and tiles, with nothing open.
  const clearSky = useCallback(() => {
    setSelected(null);
    setTrail(null);
    setRequest(null);
    setKeptStar(null);
    setKeptDashboard(null);
    setKeptLit(noStars);
  }, []);
  const toSky = useCallback(() => {
    setView("ambient");
    setHeld(false);
    setFull(null);
    setRouteTrail([]);
    setListed(null);
    // A phone keeps the sky open as it was left, until the person closes it.
    if (!phone) clearSky();
  }, [phone, clearSky]);
  // A Home dashboard that was deleted gives way to the default Home (and the
  // screen says so): only the engine's whole list can tell, so a failed read,
  // or one at the most it lists, leaves it shown. One not read yet is shown,
  // and says itself if it can't be.
  const homeId = home?.dashboard ?? null;
  const homeMissing =
    homeId !== null &&
    dashboards.complete &&
    !dashboards.list.some((d) => d.id === homeId);
  // The dashboards whose full screen couldn't open here (their code didn't
  // load, or they broke while drawing), until the app reloads: going Home
  // skips such a Home as it does a deleted one.
  const [unopened, setUnopened] = useState<ReadonlySet<string>>(
    () => new Set(),
  );
  const homeFailed = homeId !== null && unopened.has(homeId);
  const homeShown =
    homeId !== null && !homeMissing && !homeFailed ? homeId : null;
  // Home: the closing of any view, the idle return and the home command.
  const close = useCallback(() => {
    toSky();
    if (homeShown) setFull({ id: homeShown, home: true });
  }, [toSky, homeShown]);
  useEffect(() => {
    // eslint-disable-next-line react/set-state-in-effect
    if (homeMissing) setFull((f) => (f?.home ? null : f));
  }, [homeMissing]);
  // Exiting a full screen (its button, Escape, Back) shows what is under it:
  // the Home dashboard it replaced, else the view or sky beneath.
  const leaveFull = useCallback(
    () =>
      setFull((f) =>
        f?.overHome && homeShown ? { id: homeShown, home: true } : null,
      ),
    [homeShown],
  );
  // A full screen that can't open gives way to what is under it by itself, so
  // an unattended screen never stays on an alert.
  const fullFailed = useCallback(
    (id: string) => {
      setUnopened((was) => new Set(was).add(id));
      setFull((f) =>
        f?.id !== id
          ? f
          : f.overHome && homeShown && homeShown !== id
            ? { id: homeShown, home: true }
            : null,
      );
    },
    [homeShown],
  );
  // A dashboard full screen over what is open; over the Home dashboard, it
  // keeps that to go back to (the Home's own is already shown).
  const fullScreen = (id: string) => {
    if (ownCards) return askCard("dashboard", id);
    if (phone) {
      // One of the open ones, filling the screen: leaving it shows it among them again.
      if (at !== id) showPlace(id);
      if (id !== homeShown) setFull({ id, home: false });
      return;
    }
    setFull((f) =>
      f?.home && f.id === id
        ? f
        : {
            id,
            home: false,
            ...(f?.home || f?.overHome ? { overHome: true } : {}),
          },
    );
  };
  // Along a phone's bar: the open ones in order, with this phone's Home dashboard, which is always one of them.
  const along = useMemo(
    () => (phone ? alongBar(opened.order, homeShown) : noPlaces),
    [phone, opened.order, homeShown],
  );
  // The dashboards open in Dashboards' panes, left to right, and the pane last used ("Dashboards side by side"): a
  // screen command acts on it and the screen reports it. A reload brings it back with the address.
  const named = panesOf(place);
  // On a phone they are every dashboard open, and one just chosen, which is opened below.
  const panes = phone && named.length ? [...new Set([...boardsOf(along), ...named])] : named;
  const usedPane =
    paneUsed !== null && panes.includes(paneUsed) ? paneUsed : (named[0] ?? null);
  // Crossing the phone rule (a window made narrow, a folding phone opened) keeps what is shown: a phone's place becomes the
  // desktop's view of it, and back.
  const [wasPhone, setWasPhone] = useState(phone);
  if (wasPhone !== phone) {
    setWasPhone(phone);
    setListed(null);
    if (phone) {
      const card = view === "dashboard" ? cardPanel?.id : undefined;
      const trail: Place[] = card
        ? [{ kind: "dashboards", dashboard: card }]
        : view === "explore"
          ? [{ kind: "sky" }]
          : place && isOpenPlace(place)
            ? [place]
            : routeTrail;
      setRouteTrail(trail);
      setOpened((open) => openedAt(open, trail));
      if (card) setPaneUsed(card);
      if (card || view === "explore") setView("ambient");
    } else if (place?.kind === "memories" || place?.kind === "sky") {
      setRouteTrail([]);
      setRequest(place.kind === "memories" ? { nonce: -1, memories: true } : null);
      setView("explore");
    } else if (named.length) {
      const boards = boardsOf(opened.order);
      const first = boards.slice(0, maxPanes);
      setRouteTrail(
        placeLayers(
          dashboardsAt(
            paneUsed === null || first.includes(paneUsed) || !boards.includes(paneUsed)
              ? first
              : [...first.slice(0, maxPanes - 1), paneUsed],
          ),
        ),
      );
    }
  }
  // The open place a phone shows, under a panel too: a dashboard, Memories or the sky. Null at Home's own sky, in Settings
  // and on the list of dashboards. Shown, it is open and the one used last.
  const at: string | null = !phone
    ? null
    : (full?.id ?? (place?.kind === "memories" || place?.kind === "sky" ? place.kind : usedPane));
  if (at !== null && (opened.used.at(-1) !== at || !along.includes(at)))
    setOpened(at === homeShown ? markUsed(opened, at) : openPlace(opened, at, homeShown));
  // Those shown this visit are drawn, in sight or not; one only named by the address waits until it is shown.
  const drawn = useMemo(
    () => along.filter((id) => opened.used.includes(id)),
    [along, opened.used],
  );
  const returnFocus = useRef<HTMLElement | null>(null);
  const leave = () => {
    ambientScroll.current = window.scrollY;
    returnFocus.current = document.activeElement as HTMLElement | null;
  };
  // On a phone every way to a dashboard, Memories or the sky ends here: a Home card, the bar, its list, a mark on a page,
  // the sky, a command. It is shown where it is open, else opened after the others. Moved to along the bar it leaves the
  // keyboard there and stays full screen; chosen, the keyboard goes to its heading.
  const showPlace = (id: string, how: "along" | "chosen" = "chosen") => {
    if (view === "ambient" && !place) leave();
    setView("ambient");
    setPanelFrom(null);
    setListed(null);
    if (id === homeShown) {
      setRouteTrail([]);
      setFull({ id, home: true });
    } else if (isBoard(id)) {
      setPaneUsed(id);
      setRouteTrail([{ kind: "dashboards", dashboard: id }]);
      setFull(how === "along" && full !== null && !full.home ? { id, home: false } : null);
    } else {
      setRouteTrail([{ kind: id as "memories" | "sky" }]);
      setFull(null);
    }
    if (isBoard(id)) setAsks((was) => ({ ...was, [id]: (was[id] ?? 0) + 1 }));
    if (how === "chosen") setChosen((was) => ({ id, n: (was?.n ?? 0) + 1 }));
  };
  // One that was open already has nothing that opens, so its heading is given the keyboard here; one drawn for the first
  // time takes it itself.
  useEffect(() => {
    if (chosen)
      document
        .querySelector<HTMLElement>(`[data-open-place="${chosen.id}"] :is(h1, h2)[tabindex="-1"]`)
        ?.focus({ preventScroll: true });
  }, [chosen]);
  // Closing one from the list: what shows next is the one after it, else the one before it, else Home.
  const closeOpen = (id: string) => {
    if (id === at) {
      const then = afterClosing(along, id);
      if (then === null) close();
      else {
        showPlace(then, "along");
        setListed(listed);
      }
    }
    setOpened((open) => closePlace(open, id));
    if (id === "sky") clearSky();
  };
  // A dashboard deleted since is no longer open, once the engine's whole list says so; the one in sight says it itself.
  const [pruned, setPruned] = useState(dashboards.list);
  if (phone && dashboards.complete && pruned !== dashboards.list) {
    setPruned(dashboards.list);
    const gone = boardsOf(opened.order).filter(
      (id) => id !== at && !dashboards.list.some((d) => d.id === id),
    );
    if (gone.length) setOpened(gone.reduce(closePlace, opened));
  }
  // Whether Memories is offered in the bar's list: only while the engine serves it, as in the explorer.
  const [memoriesServed, setMemoriesServed] = useState(false);
  const memoryClient = session?.memories;
  useEffect(() => {
    if (!phone || !memoryClient) return;
    const controller = new AbortController();
    memoryClient.available(controller.signal).then(
      (on) => !controller.signal.aborted && setMemoriesServed(on),
      () => {},
    );
    return () => controller.abort();
  }, [phone, memoryClient]);
  const layered = view !== "ambient";
  // Anywhere but Home: a view, Settings or Dashboards.
  const away = layered || place !== null;
  // A full screen with an entry of its own: any but the Home dashboard's.
  const fullOver = full !== null && !full.home;
  // Full screen on a dashboard open in a pane of Dashboards, shown now: that pane itself fills the screen, its frame as
  // it was, and leaving gives it back to its place among the panes ("Dashboards side by side"). Any other full screen
  // draws over what is open (FullScreen).
  // On a phone every full screen, Home's dashboard included, is one of the open ones filling the screen.
  const fullPane =
    full !== null && (phone || (!full.home && view === "ambient" && panes.includes(full.id)))
      ? full.id
      : null;
  // The address of each layer's entry, the lowest first: a place's own path for each of its layers, then a view and a
  // full screen over it at the same address.
  // On a phone Dashboards names every dashboard open there, in their order, and the bar's list is one more layer.
  const openBoards = boardsOf(opened.order);
  const openHash = placeHash(
    dashboardsAt(openBoards.length > maxOpen ? openBoards.filter((id) => id !== homeShown) : openBoards, maxOpen),
  );
  const below = routeTrail.map((p) => (phone && panesOf(p).length ? openHash : placeHash(p)));
  const top = below.at(-1) ?? "";
  if (layered) below.push(top);
  if (fullOver) below.push(top);
  const under = listed?.over ?? below;
  const layers = listed ? [...under, under.at(-1) ?? ""] : below;
  const fullOpen = useRef(false),
    fullEntry = useRef(false),
    viewOpen = useRef(false),
    placeNow = useRef(place),
    wanted = useRef(layers),
    listOpen = useRef(listed !== null),
    homeNow = useRef(homeId);
  useLayoutEffect(() => {
    listOpen.current = listed !== null;
    fullOpen.current = full !== null;
    fullEntry.current = fullOver;
    viewOpen.current = layered;
    placeNow.current = place;
    wanted.current = layers;
    homeNow.current = homeId;
  });
  useEffect(() => {
    if (away) return;
    // Back on the sky, focus returns to what opened the view (a star, a tile
    // or the keyboard entry) instead of the top of the page. A panel still
    // closing holds it until it has gone, so focus there counts as lost too.
    const target = returnFocus.current;
    returnFocus.current = null;
    const focused = document.activeElement;
    if (
      target?.isConnected &&
      (focused === document.body || focused?.closest(".detail-backdrop"))
    )
      target.focus({ preventScroll: true });
  }, [away]);
  // A view over a place closes back to the place; anywhere else, to Home.
  const closeView = useCallback(() => {
    if (!placeNow.current) return close();
    setView("ambient");
    if (phone) return;
    setSelected(null);
    setTrail(null);
    setRequest(null);
  }, [close, phone]);
  // The entries follow what is shown once it is drawn, so a view that gives way
  // to another (a star after a full screen, Undo's full screen after a star)
  // keeps its entry, and what closes takes its own off again: a layer whose
  // address changed in place (another section of Settings) has its entry's
  // address replaced, layers the person left are stepped back over, and new
  // ones pushed once that step back has finished. Each such step back comes
  // back as a popstate, perhaps after the next command opened a view, so it is
  // counted and never taken for the person's Back.
  const backing = useRef(0);
  const exitingFull = useRef(false);
  const settled = useRef(false);
  const reconcile = useCallback(() => {
    const path = location.pathname + location.search;
    // Opened at a place's address: the entry it opened on is Home, and the place's layers go over it.
    if (!settled.current) {
      settled.current = true;
      const initial = placeOf(location.hash, phone);
      if (history.state?.rhythmLayer && history.state.rhythmPlace === location.hash) {
        pushed.current = [...wanted.current];
      } else if (initial) history.replaceState(history.state, "", path);
    }
    if (backing.current > 0) return;
    const want = wanted.current,
      have = pushed.current;
    let same = 0;
    while (
      same < have.length &&
      same < want.length &&
      have[same] === want[same]
    )
      same++;
    if (same < have.length) {
      if (same === have.length - 1 && want.length >= have.length) {
        history.replaceState({ ...history.state, scroll: 0, rhythmPlace: want[same], rhythmTrail: want.slice(0, same + 1).filter((hash, i) => hash && hash !== want[i - 1]) }, "", path + want[same]);
        have[same] = want[same];
        same++;
      } else {
        // On a phone, where only the top entry wanted differs, the one it takes the place of is kept and replaced once
        // stepped back to: Home's own entry is then never stepped onto and pushed over without the person's touch, which
        // Chrome would have Back skip.
        const keep = phone && want.length === same + 1 ? same + 1 : same;
        const steps = have.length - keep;
        have.length = keep;
        backing.current++;
        if (steps === 1) history.back();
        else history.go(-steps);
        return;
      }
    }
    for (; same < want.length; same++) {
      history.pushState(
        { rhythmLayer: true, rhythmPlace: want[same], rhythmTrail: want.slice(0, same + 1).filter((hash, i) => hash && hash !== want[i - 1]) },
        "",
        path + want[same],
      );
      have.push(want[same]);
    }
  }, [phone]);
  // Finish the browser traversal before revealing the previous layer. A new dashboard
  // can then open immediately without cancelling an outstanding Back with pushState.
  const exitFull = useCallback(() => {
    if (!fullEntry.current || !pushed.current.length) {
      leaveFull();
    } else if (!exitingFull.current) {
      exitingFull.current = true;
      history.back();
    }
  }, [leaveFull]);
  useEffect(reconcile);
  // What a reload needs, on the entry the person is at. A phone keeps what is open there too, on Home's own entry as well:
  // a phone's browser drops a tab it needs the memory of, and opens it again.
  const remember = () => {
    if (launcher || !hasData || backing.current) return;
    if (phone && JSON.stringify(history.state?.rhythmOpen ?? []) !== JSON.stringify(opened.order))
      history.replaceState({ ...history.state, rhythmOpen: opened.order }, "");
    if (!history.state?.rhythmLayer) return;
    const screen = { view, card: view === "dashboard" ? cardPanel?.id : undefined,
      insight: view === "insight" ? insightId : undefined, full: fullOver ? full?.id : undefined,
      pane: panes.length > 1 ? (usedPane ?? undefined) : undefined, ...(listed ? { list: true } : {}) };
    if (JSON.stringify(history.state.rhythmScreen) !== JSON.stringify(screen))
      history.replaceState({ ...history.state, rhythmScreen: screen }, "");
  };
  const rememberNow = useRef(remember);
  useLayoutEffect(() => {
    rememberNow.current = remember;
  });
  useEffect(() => rememberNow.current(), [view, cardPanel, insightId, full, fullOver, launcher, hasData, place, usedPane, panes.length, phone, opened.order, listed]);
  useEffect(() => {
    // Back leaves a full screen for what is under it, as Escape does, a view for
    // the place under it or Home, a section of Settings or a dashboard open in
    // Dashboards for its list, and Settings or Dashboards for Home; another step
    // back is not the app's.
    const back = () => {
      exitingFull.current = false;
      if (backing.current > 0) {
        backing.current--;
        reconcile();
        rememberNow.current();
        return;
      }
      // A phone's Back folds the bar's list first.
      if (listOpen.current) {
        setListed(null);
        if (location.hash === (pushed.current.at(-2) ?? "") && pushed.current.length) {
          pushed.current.pop();
          return;
        }
      }
      const address = placeOf(location.hash, phone);
      if (address && !fullEntry.current && !viewOpen.current) {
        const restored = placesAtAddress(phone);
        pushed.current = restored.map(placeHash);
        if (phone) {
          // Forward to an open place, or Back to it from Settings: shown as it was left, or opened again.
          setPaneUsed(screenAtEntry().pane ?? panesOf(address)[0] ?? null);
          setOpened((open) => openedAt(open, restored));
          setRouteTrail(restored);
        } else if (address.kind === "memories" || address.kind === "sky") {
          // A phone's address on a desktop: the explorer holds both.
          setRouteTrail([]);
          setRequest(
            address.kind === "memories" ? { nonce: ++requests.current, memories: true } : null,
          );
          setView("explore");
        } else setRouteTrail(restored);
        return;
      }
      if (pushed.current.length === 0) return;
      pushed.current.pop();
      const at = placeNow.current;
      if (fullEntry.current) leaveFull();
      else if (viewOpen.current) closeView();
      // A phone's open place stands on Home, and Home may be a dashboard.
      else if (at && !(phone && !address)) setRouteTrail(placesAtAddress(phone));
      else close();
    };
    // Escape leaves a full screen for what is under it, a view for the place under it or Home, and Settings or
    // Dashboards for Home; while a part is held it only puts the part back (PartsGrid.tsx).
    const key = (e: KeyboardEvent) => {
      if (
        e.key !== "Escape" ||
        document.documentElement.hasAttribute("data-arranging")
      )
        return;
      if (fullOpen.current) exitFull();
      else if (viewOpen.current) closeView();
      else if (phone && placeNow.current && wanted.current.length < 2) close();
      else if (placeNow.current) setRouteTrail(trail => trail.slice(0, -1));
    };
    window.addEventListener("popstate", back);
    window.addEventListener("keydown", key);
    return () => {
      window.removeEventListener("popstate", back);
      window.removeEventListener("keydown", key);
    };
  }, [close, closeView, exitFull, leaveFull, reconcile, phone]);
  // An open view left alone drifts back to the ambient sky, unless someone is
  // typing, reading a source inside an embedded viewer, or waiting for what
  // they asked for (a document being added marks itself data-keep-open). Anyone who reads
  // slowly or with a screen reader can turn this off in Settings.
  const [idleReturn, setIdleReturn] = useState(true);
  const [layout, setLayoutState] = useState<Layout>(savedLayout);
  // The rhythm band and the tall column apply on wide screens only (App.css).
  const wide = useMedia("(min-width: 1100px) and (min-height: 501px)");
  const setLayout = (next: Layout) => {
    setLayoutState(next);
    saveLayout(next);
  };
  // Whether the skies draw the dashed links (Settings), kept for this screen beside
  // the layout. Display only: off, a chosen star still shows all of its own (Constellation.tsx).
  const [automaticLinks, setAutomaticState] = useState(savedAutomaticLinks);
  const setAutomaticLinks = (on: boolean) => {
    setAutomaticState(on);
    saveAutomaticLinks(on);
  };
  // Whether the skies draw work items' stars (Settings), kept for this screen the same
  // way. Display only: off, a chosen or pinned one still shows, and nothing is deleted.
  const [workItems, setWorkState] = useState(savedWorkItems);
  // The switch is offered while the map has a work item, and for the rest of a visit that began
  // with them hidden, so turning them back on never takes the switch from under a finger.
  const [workOffered] = useState(() => !savedWorkItems());
  const setWorkItems = (on: boolean) => {
    setWorkState(on);
    saveWorkItems(on);
  };
  // With an engine the tabs of one browser are one screen, so a layout, tiles
  // or Home chosen in another tab show here too (at Home, a new Home at once),
  // and whichever tab listens sends them on. Only a new Home touches what is
  // shown: a layout or tiles change leaves the sky someone went to as it is.
  useEffect(() => {
    if (graphDemo) return;
    return watchSettings(() => {
      const next = savedHome();
      setLayoutState(savedLayout());
      setAutomaticState(savedAutomaticLinks());
      setWorkState(savedWorkItems());
      setTilesState(savedTiles() ?? defaultTiles);
      setGridState(savedGrid());
      setHomeState(next);
      if (!viewOpen.current && !placeNow.current)
        setFull((f) => followHome(f, homeNow.current, next));
    });
  }, [graphDemo]);
  // The sky shown in place of a Home dashboard (someone left it) drifts back
  // to it the same way; a full screen stays until someone exits.
  const awayFromHome = !away && homeShown !== null && !full;
  useEffect(() => {
    if ((!away && !awayFromHome) || place || full || !idleReturn) return;
    if (held) {
      // Only someone's own input lets it drift again (not focus or scrolling
      // the app moves itself), and the idle minutes start from there.
      const use = () => setHeld(false);
      const events = ["pointerdown", "keydown", "wheel", "touchstart"];
      const options = { capture: true, passive: true };
      for (const e of events) window.addEventListener(e, use, options);
      return () => {
        for (const e of events) window.removeEventListener(e, use, options);
      };
    }
    let timer = 0;
    const arm = () => {
      clearTimeout(timer);
      timer = window.setTimeout(idle, idleReturnMs);
    };
    const idle = () => {
      const active = document.activeElement;
      if (
        document.hidden ||
        active?.matches("iframe, input, select, textarea") ||
        document.querySelector("[data-keep-open]")
      )
        arm();
      else close();
    };
    // Captured, so zooming the sky (which d3 stops from bubbling), scrolling a
    // panel and moving focus all count as activity.
    const events = [
      "pointerdown",
      "pointermove",
      "keydown",
      "wheel",
      "scroll",
      "focusin",
    ];
    const options = { capture: true, passive: true };
    for (const e of events) window.addEventListener(e, arm, options);
    // Coming back to the page counts as using it: the idle minutes start again from there, so someone who returns
    // from another tab (T3's approval page, say) is not sent to the sky moments later.
    const shown = () => {
      if (!document.hidden) arm();
    };
    document.addEventListener("visibilitychange", shown);
    arm();
    return () => {
      clearTimeout(timer);
      for (const e of events) window.removeEventListener(e, arm, options);
      document.removeEventListener("visibilitychange", shown);
    };
  }, [away, awayFromHome, place, full, idleReturn, close, held]);
  const locked = away || full !== null;
  useLayoutEffect(() => {
    if (!locked) return;
    // A full screen over the sky keeps the sky's scroll as it is now.
    const y = viewOpen.current || placeNow.current ? ambientScroll.current : window.scrollY;
    const previous = {
      position: document.body.style.position,
      top: document.body.style.top,
      width: document.body.style.width,
      overflow: document.body.style.overflow,
    };
    Object.assign(document.body.style, {
      position: "fixed",
      top: `-${y}px`,
      width: "100%",
      overflow: "hidden",
    });
    return () => {
      Object.assign(document.body.style, previous);
      window.scrollTo({ top: y, behavior: "instant" });
    };
  }, [locked]);
  // Native entry waits for an actual readable result, and can be cancelled or retried.
  // It never writes screen/layout commands. A missing star must not silently open Home.
  useEffect(() => {
    if (!session || !launcherEntry || !launcherPending) return;
    const controller = new AbortController();
    setLauncherError(false);
    void (async () => {
      try {
        if (launcherEntry.kind === "builtin") {
          setView("glucose");
        } else if (launcherEntry.kind === "place") {
          // Memories, the sky, or Search: the sky with its search field ready to type.
          if (launcherEntry.id === "memories") setRouteTrail([{ kind: "memories" }]);
          else setView("explore");
          if (launcherEntry.id === "search")
            setRequest({ nonce: ++requests.current, search: "", typing: true });
        } else if (launcherEntry.kind === "star") {
          const page = await session.retrieve(
            "neighbors",
            launcherEntry.id,
            {},
            controller.signal,
          );
          if (controller.signal.aborted) return;
          if (!page.nodes.some((n) => n.id === launcherEntry.id))
            throw new Error("Unavailable star");
          knowledge.accept(page, [launcherEntry.id]);
          setKeptStar(launcherEntry.id);
          setSelected(launcherEntry.id);
          setReader(launcherEntry.id);
          setView("explore");
          setRequest({
            nonce: ++requests.current,
            star: launcherEntry.id,
            reader: launcherEntry.id,
          });
        } else {
          setFull({ id: launcherEntry.id, home: false });
        }
        setHeld(true);
        setLauncherPending(false);
        history.replaceState(null, "", location.pathname + location.search);
      } catch {
        if (!controller.signal.aborted) setLauncherError(true);
      }
    })();
    return () => controller.abort();
    // Knowledge/action callbacks change as the sky refreshes; this flight belongs to the entry.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [session, launcherEntry, launcherPending, launcherRetry]);
  if (data && launcherPending)
    return (
      <main className="boot" role="status">
        <RhythmMark size={40} />
        <h1>{launcherError ? "Star unavailable" : "Opening your star"}</h1>
        <p>
          {launcherError
            ? "It may have moved, or household access is unavailable."
            : "Checking access and reading its connections."}
        </p>
        {launcherError && (
          <button onClick={() => setLauncherRetry((n) => n + 1)}>
            Try again
          </button>
        )}
      </main>
    );
  if (!data)
    return (
      <main className="boot" role="status">
        <RhythmMark size={40} />
        <h1>Opening {instance().name}</h1>
        {state === "error" ? (
          <>
            <p>Access or source unavailable. Reload to verify access.</p>
            <button onClick={() => void reloadFromNetwork()}>Try again</button>
          </>
        ) : (
          <p>Checking access and loading {instance().name}…</p>
        )}
      </main>
    );
  // The sky on a phone, asked for something: the explorer may be open already, so it is asked as a command asks it.
  const skyPlace = (next: Omit<NonNullable<typeof request>, "nonce">) => {
    // A search to type gives the keyboard to its field (Explorer.tsx), not to the sky's heading.
    showPlace("sky", next.typing ? "along" : "chosen");
    ask(next);
  };
  // Memories from the sky: at the memory or project chosen there, else as it was left.
  const openMemories = (from: { start: string | null; project: string | null }) => {
    if (from.start || from.project) setMemoriesAt((was) => ({ ...from, nonce: was.nonce + 1 }));
    showPlace("memories");
  };
  const selectNode = (id: string) => {
    if (phone) {
      skyPlace({ star: id });
      setSelected(id);
      setReader(null);
      return;
    }
    if (!away) leave();
    setFull(null);
    setSelected(id);
    setTrail(null);
    setReader(null);
    setRequest(null);
    setView("explore");
  };
  // A corner's dashboard card grows into the full dashboard, in the reader
  // beside its star.
  const openDashboard = (dashboard: string) => {
    if (phone) return showPlace(dashboard);
    if (ownCards) return askCard("dashboard", dashboard);
    const star = dashboardStarId(dashboard);
    if (!skyPage.nodes.some((n) => n.id === star)) return;
    selectNode(star);
    setReader(star);
  };
  // Where each tile sits: the screen's own map where layouts show, the
  // default elsewhere. The default map changes nothing on screen.
  const placed = wide ? tiles : defaultTiles;
  const tileArea = (tile: Tile) =>
    placed[tile] === tile ? undefined : { gridArea: area(placed[tile]) };
  // A tile's zone: its place's grid area, the place, and the look Home's layout
  // gives that place where layouts show (App.css), the tall column's (the main
  // place in the tall column layout) or the row's (its other places, and every
  // place in the rhythm band). A tile moved to another place takes that place's
  // look, never the one of the place it left.
  const zoneOf = (tile: Tile) => ({
    style: tileArea(tile),
    "data-place": placed[tile],
    "data-look":
      !wide || layout === "corners"
        ? undefined
        : layout === "hero" && placed[tile] === "main"
          ? "tall"
          : "row",
  });
  // The main place asks its dashboard for a tall card, except in the rhythm band
  // on a wide screen, where it sits in the short row; the others ask for compact
  // ones. A new dashboard, a newly saved version or a new shape draws the card afresh.
  const mainShape: CardShape = layout === "band" && wide ? "compact" : "tall";
  const shapeOf = (corner: Corner): CardShape =>
    placed[corner] === "main" ? mainShape : "compact";
  // A card opens its dashboard: in a panel grown from it, or on a phone as one of the open ones.
  const openCard = (id: string, corner: Corner) => {
    if (phone) return showPlace(id);
    setCardPanel({ id, corner });
    open("dashboard");
  };
  const cardIn = (corner: Corner) => {
    const chosen = dashboards.list.find(
      (d) => d.id === dashboards.cards[corner],
    );
    if (!chosen || !session) return null;
    const shape = shapeOf(corner);
    // A card that breaks says so in its own place, and changes nothing saved.
    return (
      <PartBoundary
        label="This card couldn’t load."
        again={dashboards.list}
        retry
      >
        <Suspense fallback={null}>
          <DashboardCard
            key={`${chosen.id}:${chosen.latest}:${shape}`}
            id={chosen.id}
            title={chosen.title}
            session={session}
            shape={shape}
            unavailable={blocked}
            onOpen={() => openCard(chosen.id, corner)}
          />
        </Suspense>
      </PartBoundary>
    );
  };
  const demo = isDemo(data);
  // A source is connected once its records are on the map. The Rhythm engine's row ("rhythm") is
  // the engine's own stars, under its catalog provider id: "rhythm", or the older engine's id an
  // install kept (RHYTHM_CATALOG_PROVIDER). With none of them on the map, a map the engine
  // answered still says it is connected, retrieved when it answered, and stale, as the map's
  // stars are, while a later read fails.
  const sources = data.sources.map((source) => {
    if (demo || source.id === glucoseSlot || source.id === "garmin")
      return source;
    const engine = source.id === "rhythm";
    const provider = engine ? catalogProvider() : source.id;
    const records = knowledge.page.nodes.filter(
      (node) => node.provenance.sourceId === provider,
    );
    if (!records.length)
      return engine && knowledge.lastRefresh
        ? {
            ...source,
            connected: true,
            status: knowledge.error
              ? ("stale" as const)
              : ("available" as const),
            retrievedAt: knowledge.lastRefresh,
          }
        : source;
    return {
      ...source,
      connected: true,
      status: records.some((n) => n.resource.availability === "stale")
        ? ("stale" as const)
        : ("available" as const),
      sampleAt:
        records
          .map((n) => n.resource.sourceModifiedAt)
          .filter((t): t is string => !!t)
          .sort()
          .at(-1) ?? null,
    };
  });
  const blocked =
    demo && (state === "empty" || state === "error" || state === "loading");
  // A source's tiles show only once it is connected (parts/partData.ts). The
  // Sources panel lists them all, with how to connect each one.
  const glucose = glucoseOn(data),
    garmin = garminOn(data);
  const cards = {
    main: cardIn("main"),
    recovery: cardIn("recovery"),
    training: cardIn("training"),
    changed: cardIn("changed"),
  };
  // Corners with neither a dashboard nor their source give their room to the
  // tiles beside them (App.css), named by the place they sit in.
  const empty =
    [
      !cards.recovery && !garmin && placed.recovery,
      !cards.training && !garmin && placed.training,
    ]
      .filter(Boolean)
      .join(" ") || undefined;
  const modal =
    view === "glucose" ||
    view === "recovery" ||
    view === "training" ||
    view === "changed" ||
    view === "insight" ||
    view === "dashboard";
  const open = (next: View) => {
    if (phone && next === "explore") return showPlace("sky");
    if (!away) leave();
    setFull(null);
    setView(next);
    setPanelFrom(null);
    if (phone) return setListed(null);
    setSelected(null);
    setTrail(null);
    setRequest(null);
  };
  // Settings, one of its sections, Dashboards or a dashboard there (places.ts), in place of what was open; null is
  // Home. A view or full screen open over the place gives way to it.
  const go = (next: Place | null) => {
    if (!next) return close();
    if (phone && isOpenPlace(next))
      return showPlace(next.kind === "dashboards" ? next.dashboard! : next.kind);
    if (!away) leave();
    setFull(null);
    setView("ambient");
    setListed(null);
    if (!phone) {
      setSelected(null);
      setTrail(null);
      setRequest(null);
    }
    setPanelFrom(null);
    setRouteTrail(trail => {
      if (!trail.length) return placeLayers(next);
      const existing = trail.findIndex(p => placeHash(p) === placeHash(next));
      if (existing >= 0) return trail.slice(0, existing + 1);
      const parent = outOf(next);
      // Opening, closing or replacing a pane is one step from the dashboards open now, which Back takes back.
      const fromPanes = panesOf(trail.at(-1) ?? null).length > 0 && panesOf(next).length > 0;
      const needsParent = !fromPanes && parent && !trail.some(p => placeHash(p) === placeHash(parent));
      return [...trail, ...(needsParent ? [parent] : []), next];
    });
  };
  const toSettings = (section: Section | null = null) =>
    go({ kind: "settings", section });
  // The day's insight takes the context corner (and a card on phones); with
  // none current, the newest earlier one and the engine's last run.
  const shownInsights = insightsShown(insights, blocked);
  const {
    current: shownInsight,
    latest: latestInsight,
    lastRun,
  } = shownInsights;
  const openInsight = (id: string, from: "corner" | "card") => {
    setInsightId(id);
    setInsightFrom(from === "card" ? "tile-insight-card" : "tile-changed");
    open("insight");
  };
  // Its trail: the explorer opens with the insight's stars lit and framed.
  const showTrail = (insight: DailyInsight) => {
    if (phone) {
      setSelected(null);
      return skyPlace({
        trail: {
          title: insight.title,
          stars: insight.stars.map((s) => ({ id: s.graphId, title: s.title })),
        },
      });
    }
    if (!away) leave();
    setFull(null);
    setSelected(null);
    setRequest(null);
    setTrail({
      title: insight.title,
      stars: insight.stars.map((s) => ({ id: s.graphId, title: s.title })),
    });
    setView("explore");
  };
  // What a command from another screen or an assistant does here, through the
  // same functions a tap uses (LiveScreen.tsx). Each view a command opens is
  // held; the explorer is asked again even when it is already open.
  const ask = (next: Omit<NonNullable<typeof request>, "nonce">) =>
    setRequest({ nonce: ++requests.current, ...next });
  const node = (id: string) => skyPage.nodes.find((n) => n.id === id);
  const showDashboard = (id: string) => {
    if (phone) {
      showPlace(id);
      return setHeld(true);
    }
    const star = dashboardStarId(id);
    if (!node(star)) return;
    openDashboard(id);
    ask({ star, reader: star });
    setHeld(true);
    // What it shows, ahead of the explorer saying so once it has drawn it.
    explorerState.current = { selected: star, reader: star, query: "" };
  };
  const showStar = (id: string) => {
    const star = node(id);
    if (!star) return;
    if (isDashboardStar(star)) return showDashboard(dashboardOf(star)!);
    selectNode(id);
    ask({ star: id });
    setHeld(true);
    // Kept on the map until Home, should it lie beyond the overview.
    setKeptStar(id);
    explorerState.current = { selected: id, reader: null, query: "" };
  };
  const showSearch = (query: string) => {
    if (phone) {
      skyPlace({ search: query });
      setSelected(null);
    } else {
      if (!away) leave();
      setFull(null);
      setSelected(null);
      setTrail(null);
      setReader(null);
      setView("explore");
      ask({ search: query });
    }
    setHeld(true);
    explorerState.current = { selected: null, reader: null, query };
    // The same stars the explorer's search lights.
    const matches = filterNodes(skyPage.nodes, query, "all", "all");
    return {
      matches: matches.length,
      titles: matches.slice(0, 10).map((n) => cut(displayTitle(n.title))),
    };
  };
  // A saved dashboard's title, or its star's on the sky until the dashboards
  // are read, so a screen that just opened still names its Home.
  const titleOf = (id: string) =>
    dashboards.list.find((d) => d.id === id)?.title ??
    node(dashboardStarId(id))?.title;
  // A dashboard full screen, over what is open beneath it.
  const nowShowing = (): { at: ScreenView; title?: string } => {
    const under = openNow();
    return full
      ? {
          at: {
            ...under.at,
            full: {
              dashboard: full.id,
              home: full.home,
              ...(full.overHome ? { overHome: true } : {}),
            },
          },
          title: titleOf(full.id),
        }
      : under;
  };
  // What this screen shows now, and the title of its star or dashboard.
  const openNow = (): { at: ScreenView; title?: string } => {
    // On a phone, the open place in sight, with what else is open there for Undo.
    if (phone) {
      const now = inSight();
      return { ...now, at: { ...now.at, open: opened.order } };
    }
    return inView();
  };
  const inSight = (): { at: ScreenView; title?: string } => {
    if (view !== "ambient") return { at: { view: "other", other: view } };
    if (at === null || (full?.home ?? false)) return { at: { view: "home" } };
    if (at === "memories") return { at: { view: "other", other: "memories" } };
    if (at === "sky") return inExplorer();
    return { at: { view: "dashboard", dashboard: at }, title: titleOf(at) };
  };
  const inView = (): { at: ScreenView; title?: string } => {
    // Dashboards with dashboards open shows the one in the pane last used ("Dashboards side by side").
    if (view === "ambient" && usedPane)
      return {
        at: { view: "dashboard", dashboard: usedPane, panes },
        title: titleOf(usedPane),
      };
    if (view === "ambient") return { at: { view: "home" } };
    if (view === "dashboard" && cardPanel)
      return {
        at: { view: "dashboard", dashboard: cardPanel.id },
        title: dashboards.list.find((d) => d.id === cardPanel.id)?.title,
      };
    if (view !== "explore") return { at: { view: "other", other: view } };
    return inExplorer();
  };
  const inExplorer = (): { at: ScreenView; title?: string } => {
    const s = explorerState.current;
    const reading = s.reader ? node(s.reader) : undefined;
    if (reading && isDashboardStar(reading))
      return {
        at: { view: "dashboard", dashboard: dashboardOf(reading)! },
        title: reading.title,
      };
    if (s.query) return { at: { view: "search", query: s.query } };
    const star = s.selected ? node(s.selected) : undefined;
    return star
      ? { at: { view: "star", star: star.id }, title: star.title }
      : { at: { view: "other", other: "explore" } };
  };
  // A card part opens its dashboard in the reader, as a command does.
  const openBoard = (id: string) => {
    if (phone) return showPlace(id);
    if (ownCards) return askCard("dashboard", id);
    const star = dashboardStarId(id);
    if (!node(star)) return;
    openDashboard(id);
    ask({ star, reader: star });
  };
  // A star on a dashboard's map opens as a command opens one: one beyond this
  // screen's map (a focused part shows the engine's whole readable map) is
  // fetched onto it first, with its neighbours, and kept there until Home.
  const openPartStar = async (id: string) => {
    const known = node(id);
    if (known && isDashboardStar(known)) return openBoard(dashboardOf(known)!);
    if (ownCards) return askCard("star", id);
    if (!known && session)
      try {
        knowledge.accept(await session.retrieve("neighbors", id), [id]);
      } catch {
        return;
      }
    setKeptStar(id);
    selectNode(id);
    ask({ star: id });
  };
  // A map part's Explore: its stars added to this screen's map and lit in the
  // explorer, or for a focus that is only a query, that search; the whole sky
  // for a part with no focus.
  const exploreLit = (lit: ExploreLit | null) => {
    if (phone) showPlace("sky");
    else {
      if (!away) leave();
      setFull(null);
      setTrail(null);
      setReader(null);
      setView("explore");
    }
    setSelected(null);
    if (lit && "page" in lit) {
      const ids = lit.page.nodes.map((n) => n.id);
      knowledge.accept(lit.page, ids);
      setKeptLit(ids);
      ask({
        trail: {
          title: lit.title,
          stars: lit.page.nodes.map((n) => ({ id: n.id, title: n.title })),
          map: true,
        },
      });
    } else ask(lit ? { search: lit.query } : {});
  };
  // A focused map part's own read (10.7), of the version drawn.
  const readMap = async (
    dashboard: Dashboard,
    part: Part,
    cursor: string | null,
    signal: AbortSignal,
  ) => {
    const map = await session?.dashboardMap?.(
      dashboard.id,
      dashboard.version,
      part.id,
      cursor,
      signal,
    );
    if (!map) throw new Error("This map can't be read right now");
    return map;
  };
  // What Home's sky draws, which a dashboard's map parts draw too.
  const homeSky: MapSky = {
    page: skyPage,
    overview,
    pins: knowledge.pins,
    demo: graphDemo,
    loading: !knowledge.lastRefresh && !knowledge.error,
    readAt: knowledge.lastRefresh,
    automaticLinks,
    workItems,
  };
  // A dashboard's native parts (parts/nativeParts.tsx) in each of its hosts:
  // the explorer's reader, the dashboard panel and full screen. They read
  // Home's data and do what Home's tiles do; a tile's panel grows from its
  // part. `covered`: a full screen may lie over the host.
  const partsIn = (covered: boolean): DashboardParts => ({
    starTitle: (id) => {
      const star = node(id);
      return star ? displayTitle(star.title) : undefined;
    },
    renderPart: (part, { dashboard, fold, showEverything }) =>
      nativeParts({
        data,
        sources,
        state,
        blocked,
        demo,
        session,
        sky: homeSky,
        insights: {
          current: insights.current,
          insights: insights.insights,
          runs: insights.runs,
        },
        dashboards: { list: dashboards.list, complete: dashboards.complete },
        paused: paused || covered,
        openPanel: (panel, from) => {
          open(panel);
          setPanelFrom(from);
        },
        openInsight: (id, from) => {
          setInsightId(id);
          setInsightFrom(from);
          open("insight");
        },
        openSources: () => toSettings("sources"),
        openHomeSettings: () => toSettings("home"),
        openStar: (id) => void openPartStar(id),
        openDashboard: openBoard,
        explore: exploreLit,
        readMap: session?.dashboardMap
          ? (p, cursor, signal) => readMap(dashboard, p, cursor, signal)
          : undefined,
        showEverything,
      })(part, fold),
  });
  // A new Home for this screen, kept beside its layout; at Home now, it shows
  // at once.
  const setHome = (dashboard: string | null) => {
    const next = dashboard ? { dashboard } : null;
    setHomeState(next);
    saveHome(next);
    if (view === "ambient" && !place && (!full || full.home))
      setFull(dashboard ? { id: dashboard, home: true } : null);
  };
  const screenActions: ScreenActions = {
    showing: (): Showing => {
      const { at, title = "" } = nowShowing();
      // Full screen, it shows that dashboard whatever is under it.
      const shown: ScreenView = at.full
        ? { view: "dashboard", dashboard: at.full.dashboard }
        : at;
      return {
        view: at.full ? "full_screen" : at.view,
        ...(shown.star ? { star: { id: shown.star, title: cut(title) } } : {}),
        ...(shown.dashboard
          ? { dashboard: { id: shown.dashboard, title: cut(title) } }
          : {}),
        ...(shown.query ? { query: shown.query } : {}),
        layout,
        tiles,
        narrow: !wide,
        home: homeId
          ? {
              dashboard: { id: homeId, title: cut(titleOf(homeId) ?? "") },
              ...(homeMissing ? { missing: true as const } : {}),
            }
          : null,
        ...(touchedAt.current !== null
          ? { activeAgo: Math.max(0, Date.now() - touchedAt.current) }
          : {}),
      };
    },
    view: () => nowShowing().at,
    starTitle: (id) => {
      const star = node(id);
      return star ? displayTitle(star.title) : null;
    },
    dashboardTitle: (id) => {
      const star = node(dashboardStarId(id));
      return star ? displayTitle(star.title) : null;
    },
    savedTitle: (id) => {
      const saved = dashboards.list.find((d) => d.id === id);
      return saved ? displayTitle(saved.title) : null;
    },
    // The engine's neighbours of a star reach every star, so they bring one
    // beyond the overview, with its links, as the explorer's do.
    fetchStar: async (id) => {
      if (!session) return;
      try {
        knowledge.accept(await session.retrieve("neighbors", id), [id]);
      } catch {
        // Not reached: the screen says the star isn't there.
      }
    },
    fetchDashboard: async (id) => {
      setKeptDashboard(id);
      if (!dashboards.list.some((d) => d.id === id)) await rereadDashboards();
    },
    reread: rereadDashboards,
    openStar: showStar,
    // At Dashboards with dashboards open, a saved dashboard opens in the pane last used (shown where it is open
    // already, else in that pane in place of its own); anywhere else, in the explorer's reader as always.
    openDashboard: (id) => {
      if (phone || view !== "ambient" || !usedPane || !dashboards.list.some((d) => d.id === id))
        return showDashboard(id);
      setPaneUsed(id);
      go(dashboardsAt(replacePane(panes, usedPane, id)));
    },
    search: showSearch,
    fullScreen,
    exitFullScreen: () => setFull(null),
    home: close,
    // The view first, then the full screen that was over it, if any.
    restore: (to) => {
      // A phone's open ones as they were first, so one the command closed for room is open again, where it was.
      const were = to.open;
      if (phone && were)
        setOpened((open) => ({ order: were, used: open.used.filter((id) => were.includes(id) || id === homeShown) }));
      if (to.view === "home") toSky();
      else if (phone && to.view === "dashboard" && to.dashboard) showPlace(to.dashboard);
      else if (phone && to.other === "memories") showPlace("memories");
      else if (to.view === "dashboard" && to.dashboard && to.panes?.length) {
        // Dashboards as it was: the same panes, and the same one in use.
        setPaneUsed(to.dashboard);
        go(dashboardsAt(to.panes));
      } else if (to.view === "star" && to.star) showStar(to.star);
      else if (to.view === "dashboard" && to.dashboard)
        showDashboard(to.dashboard);
      else if (to.view === "search" && to.query) showSearch(to.query);
      else open((to.other as View | undefined) ?? "explore");
      setFull(
        to.full
          ? {
              id: to.full.dashboard,
              home: to.full.home,
              ...(to.full.overHome ? { overHome: true } : {}),
            }
          : null,
      );
    },
    homeDashboard: homeId,
    setHome,
    layout,
    setLayout,
    tiles,
    setTiles,
    narrow: !wide,
    cards: session?.setDashboardCard ? dashboards.cards : null,
    setCard: dashboards.setCard,
    grid,
    setGrid,
    // What Home's layouts draw now, where they show and no grid draws Home.
    measureHome: () =>
      wide && !grid ? measureHomeGrid(homeRef.current, tiles) : null,
  };
  // Showing a star on another screen, from its panel in the explorer.
  const showOn =
    session?.screenList && session.screenSend
      ? {
          list: (signal?: AbortSignal) =>
            session.screenList!(screen.id, signal),
          send: (
            to: string,
            action: string,
            args: Record<string, unknown>,
            signal?: AbortSignal,
          ) =>
            session.screenSend!(
              { screen: screen.id, to, action, args },
              signal,
            ),
        }
      : undefined;
  // Settings → Sharing at a share, from a dashboard's "Shared with N" (docs/dev/sharing.md). The launcher's app
  // offers no Share: a phone's Home reader is not where a household shares a dashboard.
  const openShare = launcher
    ? undefined
    : (share: string) => {
        focusShare(share);
        toSettings("sharing");
      };
  // What this screen can do with a dashboard in the reader or a panel.
  const dashboardScreen = {
    fullScreen,
    saved: (id: string) => dashboards.list.some((d) => d.id === id),
    home: homeId,
    setHome: (id: string) => setHome(id),
    openShare,
  };
  // A new name for this screen, kept on this browser (this tab in the demo)
  // and sent on; the next listen carries it too, and while the engine keeps
  // another the listening tab sends it again (useScreenListen).
  const renameScreen = async (name: string) => {
    const clean = cleanName(name);
    if (!clean) return false;
    saveScreenName(clean, graphDemo);
    setRenamed(clean);
    try {
      await session?.screenRename?.(screen.id, clean);
      return true;
    } catch {
      return false;
    }
  };
  // The engine's name for this screen (the default, numbered when another
  // screen already had it), taken while this browser is on its default name;
  // else the name a person chose, as this browser keeps it now. A demo tab's
  // screen is never the browser's, so it keeps its own. Answers the name this
  // screen goes by, so the next listen carries it at once.
  const adoptName = (name: string) => {
    const goesBy = adoptScreenName(screen.id, name);
    if (goesBy !== null) setRenamed(goesBy);
    return goesBy;
  };
  // Choosing a layout puts that layout's designed Home back, dropping a grid
  // (docs/dev/screens.md 10.5). With a grid it goes through the screen's
  // runner, which says so with Undo, as the layout command does; without one it
  // is chosen exactly as before.
  const chooseLayout = (next: Layout) => {
    if (grid && arrangeInPlace({ kind: "layout", layout: next })) return;
    setLayout(next);
    setGrid(null);
  };
  // Home arranged by hand: a change dropped on its grid, or on the grips over a
  // Home drawn as today, goes to the screen's runner (LiveScreen.tsx), which
  // keeps it with a note and Undo, as a command's; a swap of two corners stays
  // the tile swap it is.
  const arrangeHome = async (
    change: GridChange<GridPart>,
  ): Promise<GridOutcome> => {
    const before = { parts: change.before } as HomeGrid,
      after = { parts: change.after } as HomeGrid;
    if (!grid && document.activeElement?.closest(".parts.overlay"))
      regrip.current = change.part;
    const ran = arrangeInPlace({
      kind: "home",
      part: change.part,
      before,
      after,
      summary: change.summary,
    });
    if (ran) return ran;
    setGrid(after);
    return { ok: true };
  };
  // Home with a grid shows where its layouts show (1100 × 501 px or more),
  // always as saved: each part lays itself out for its cell, and a corner with
  // neither its source nor a card keeps its cells, saying so quietly.
  const gridded = wide && grid !== null;
  // Memories standing alone: one of a phone's open ones, or in the launcher's reader.
  const memoriesHere = phone ? drawn.includes("memories") : place?.kind === "memories";
  const skyHere = phone ? drawn.includes("sky") : view === "explore";
  // Memories or the sky in sight covers Home as the explorer does (App.css), whatever is open over it.
  const coversHome = phone ? at === "memories" || at === "sky" : memoriesHere;
  // What the bar says and its list offers: the open ones, and every other saved dashboard by name.
  const rowOf = (id: string) => ({
    id,
    title:
      id === "memories" ? "Memories" : id === "sky" ? "Sky" : displayTitle(titleOf(id) ?? "Dashboard"),
  });
  const openRows = along.map(rowOf);
  const moreRows = dashboards.list
    .filter((d) => !along.includes(d.id))
    .map((d) => ({ id: d.id, title: displayTitle(d.title) }))
    .sort((a, b) => a.title.localeCompare(b.title));
  const homeSkyPart = (
    <MapPart
      sky={homeSky}
      blocked={blocked}
      paused={paused || modal || view === "explore" || place !== null || full !== null}
      own={false}
      // A phone's sky is a place of its own, kept with its star: Home's shows none chosen.
      selected={phone ? null : selected}
      healthFocus={view === "glucose"}
      onStar={selectNode}
      onExplore={() => open("explore")}
    />
  );
  // Home draws no brief (the owner, 2026-11-09: a summary card above the sky goes against the ambient vision). What needs a
  // person now is the Memories view's, list by list; the brief itself is for AI clients (the MCP tool `brief`).
  // The day's old memory, at the head of the sky's column in Home's own flow, only while the engine serves it (ResurfaceCard.tsx).
  const homeResurfaced = (
    <ResurfaceCard
      client={session?.memories}
      resting={paused || modal || view === "explore" || place !== null || full !== null}
    />
  );
  const cornerCard = (corner: Corner) => {
    const chosen = dashboards.list.find(
      (d) => d.id === dashboards.cards[corner],
    );
    if (!chosen || !session) return null;
    return (
      <motion.div layoutId={`tile-${corner}`} className="native-part part-card">
        <PartBoundary
          label="This card couldn’t load."
          again={dashboards.list}
          retry
        >
          <CardPart
            dashboard={chosen.id}
            dashboards={dashboards}
            session={session}
            blocked={blocked}
            folded={false}
            onOpen={() => openCard(chosen.id, corner)}
          />
        </PartBoundary>
      </motion.div>
    );
  };
  const homePart = (part: GridPart): ReactNode => {
    const id = part.id as HomeId;
    if (id === "map")
      return (
        <section className="graph-zone" aria-label="Knowledge constellation">
          {homeResurfaced}
          {homeSkyPart}
        </section>
      );
    const card = cornerCard(id);
    if (card) return card;
    if (id === "main")
      return glucose ? (
        <motion.div
          layoutId="tile-glucose"
          className="native-part part-glucose"
        >
          <GlucosePart
            data={data}
            state={state}
            blocked={blocked}
            readData={session?.data}
            spark={view !== "explore"}
            onOpen={() => open("glucose")}
          />
        </motion.div>
      ) : (
        <div className="native-part part-glucose">
          <div className="main-hint">
            <MainHint
              dashboards={dashboards.list.length > 0}
              onSources={() => toSettings("home")}
            />
          </div>
        </div>
      );
    if (id === "changed")
      return (
        <motion.div
          layoutId="tile-changed"
          className="native-part part-changed"
        >
          <ChangedPart
            nodes={blocked ? [] : overview.nodes}
            edges={overview.edges}
            sources={sources}
            paused={paused}
            shown={shownInsights}
            onStar={selectNode}
            onSources={() => toSettings("sources")}
            onPanel={() => open("changed")}
            onInsight={(insight) => openInsight(insight, "corner")}
          />
        </motion.div>
      );
    const tile =
      id === "recovery" ? (
        <RecoveryPart
          data={data}
          blocked={blocked}
          onOpen={() => open("recovery")}
        />
      ) : (
        <TrainingPart
          data={data}
          blocked={blocked}
          demo={demo}
          onOpen={() => open("training")}
        />
      );
    // Without a training source it says so quietly, and opens nothing.
    return garmin ? (
      <motion.div layoutId={`tile-${id}`} className={`native-part part-${id}`}>
        {tile}
      </motion.div>
    ) : (
      <div className={`native-part part-${id}`}>{tile}</div>
    );
  };
  return (
    <MotionConfig reducedMotion="user">
      <div
        className={`app ${paused ? "motion-paused" : ""} view-${view}${coversHome ? " view-explore" : ""}`}
        data-place={coversHome ? undefined : place?.kind}
        data-layout={layout}
      >
        <div className="atmosphere" aria-hidden="true" />
        <div className="starfield" aria-hidden="true" />
        <div
          className="main-content"
          inert={modal || listed !== null || (full !== null && fullPane === null)}
        >
          <header className="topbar" inert={fullPane !== null}>
            <a
              className="brand"
              href="#"
              onClick={(e) => {
                e.preventDefault();
                close();
              }}
              aria-label={`${instance().name} home`}
            >
              <span className="brand-mark">
                <RhythmMark />
              </span>
              <span className="brand-name">{instance().name}</span>
            </a>
            <div className="top-status">
              {demo && <span className="demo-badge">DEMO</span>}
              <button
                className="icon-button"
                aria-label="Refresh observations"
                title="Refresh observations"
                onClick={() => {
                  refresh();
                  void insights.reload();
                  void rebuildMap();
                }}
                disabled={refreshing}
              >
                <RefreshCw
                  size={15}
                  className={refreshing ? "refresh-spinning" : ""}
                />
              </button>
              <SignedIn onSignIn={askSignIn} onMembers={() => toSettings("members")} />
              <Clock />
              <button
                className="icon-button settings"
                aria-label="Settings"
                title="Settings"
                onClick={() => toSettings()}
              >
                <Settings2 size={17} />
              </button>
            </div>
          </header>
          <div className="source-strip" inert={fullPane !== null}>
            <button onClick={() => toSettings("sources")}>
              {online ? <i /> : <WifiOff size={12} aria-label="Offline" />}
              {!online
                ? "Offline · access needs to be checked again"
                : sources.some((s) => s.connected)
                  ? "Source status"
                  : "Your sources"}
              <ChevronRight size={12} />
            </button>
            <div
              className="source-times"
              aria-label={
                demo
                  ? "Fictional per-source timestamps"
                  : "Source observation timestamps"
              }
            >
              {/* Only sources in use; Settings lists the rest. */}
              {sources
                .filter((s) => s.status !== "disconnected")
                .map((s) => (
                  <span key={s.id}>
                    {s.name}{" "}
                    <When
                      verb="observed"
                      at={s.sampleAt}
                      calendarDate={s.calendarDate}
                      timeZone={sourceDayZone(data, s)}
                    />
                    <span>{statusLabel(s).toUpperCase()}</span>
                  </span>
                ))}
            </div>
            <span className="sample-date">
              {demo ? "Fictional sample day" : "Source observations"}
            </span>
          </div>
          <main>
            {/* Settings or Dashboards: a place of its own over the sky, which stays mounted under a view opened from
                it (the explorer, a panel, a full screen), so closing that comes back to it as it was. */}
            {/* A phone's open ones stay mounted, each as it was left, while another, Home or Settings shows: out of sight,
                never taken out of the document, so no frame loads again. */}
            {phone && session && drawn.some(isBoard) && (
              <FeatureBoundary close={close}>
                <Suspense
                  fallback={
                    <div role="status" className="sr-only" aria-busy="true">
                      Opening this dashboard…
                    </div>
                  }
                >
                  <PhoneDashboards
                    boards={drawn.filter(isBoard)}
                    shown={at !== null && isBoard(at) ? at : null}
                    fulls={(id) => fullOver || full?.id === id || (id === homeShown && id !== at)}
                    asks={asks}
                    list={dashboards.list}
                    complete={dashboards.complete}
                    session={session}
                    nodes={skyPage.nodes}
                    cards={dashboards.cards}
                    screen={dashboardScreen}
                    parts={partsIn(modal)}
                    resting={partsIn(true)}
                    onExitFull={exitFull}
                    onFailed={fullFailed}
                    onHome={close}
                    onOpenDashboard={showPlace}
                    onOpenStar={(id) => {
                      if (node(id)) selectNode(id);
                    }}
                    // "Open in the explorer": its star on the sky, where a phone has the rest about it.
                    onReader={(id) =>
                      node(dashboardStarId(id))
                        ? selectNode(dashboardStarId(id))
                        : undefined
                    }
                  />
                </Suspense>
              </FeatureBoundary>
            )}
            {memoriesHere && (
              <div
                className="open-place"
                data-open-place={phone ? "memories" : undefined}
                data-away={(phone && at !== "memories") || undefined}
                inert={phone && at !== "memories"}
                aria-hidden={(phone && at !== "memories") || undefined}
              >
                <FeatureBoundary close={close}>
                  <Suspense
                    fallback={
                      <div role="status" className="sr-only" aria-busy="true">
                        Opening Memories…
                      </div>
                    }
                  >
                    <MemoriesPlace
                      key={memoriesAt.nonce}
                      client={session?.memories}
                      start={memoriesAt.start}
                      project={memoriesAt.project}
                      behind={layered || full !== null || listed !== null || (phone && at !== "memories")}
                      onClose={close}
                      onSaved={rebuildMap}
                    />
                  </Suspense>
                </FeatureBoundary>
              </div>
            )}
            {place && (place.kind === "settings" || (place.kind === "dashboards" && !(phone && named.length > 0))) && (
              <div
                className="place-view"
                onScroll={(event) => rememberScroll(event.currentTarget)}
                inert={view === "explore"}
                aria-hidden={view === "explore" || undefined}
              >
                <FeatureBoundary close={close}>
                  <Suspense
                    fallback={
                      <div role="status" className="sr-only" aria-busy="true">
                        Opening {place.kind === "settings" ? "Settings" : "Dashboards"}…
                      </div>
                    }
                  >
                    {place.kind === "settings" ? (
                      <Settings
                        section={place.section}
                        go={go}
                        data={{ ...data, sources }}
                        state={state}
                        setState={setState}
                        paused={paused}
                        setPaused={setPaused}
                        idleReturn={idleReturn}
                        setIdleReturn={setIdleReturn}
                        automaticLinks={automaticLinks}
                        setAutomaticLinks={setAutomaticLinks}
                        workItems={workItems}
                        // Offered only while the map has a work item, or while they are hidden on this screen.
                        setWorkItems={
                          workOffered ||
                          !workItems ||
                          skyPage.nodes.some((n) => workOf(n))
                            ? setWorkItems
                            : undefined
                        }
                        layout={layout}
                        setLayout={chooseLayout}
                        arranged={grid !== null}
                        home={{
                          dashboard: homeId
                            ? {
                                title: titleOf(homeId) ?? null,
                                missing: homeMissing,
                                failed: homeFailed,
                              }
                            : null,
                          onRestore: () => setHome(null),
                        }}
                        screenName={
                          session?.screenListen
                            ? { name: screen.name, onRename: renameScreen }
                            : undefined
                        }
                        cards={
                          session?.setDashboardCard
                            ? {
                                dashboards: dashboards.list,
                                chosen: dashboards.cards,
                                onChoose: dashboards.setCard,
                              }
                            : undefined
                        }
                        dashboardCount={dashboards.list.length}
                        onChanged={() => open("changed")}
                      />
                    ) : (
                      session && (
                        <DashboardBrowser
                          panes={panes}
                          used={usedPane}
                          onUse={setPaneUsed}
                          go={go}
                          list={dashboards.list}
                          complete={dashboards.complete}
                          session={session}
                          nodes={skyPage.nodes}
                          cards={dashboards.cards}
                          screen={dashboardScreen}
                          parts={partsIn(full !== null && fullPane === null)}
                          full={fullPane}
                          onExitFull={exitFull}
                          onOpenStar={(id) => {
                            if (node(id)) selectNode(id);
                          }}
                          onReader={(id) =>
                            node(dashboardStarId(id))
                              ? openDashboard(id)
                              : undefined
                          }
                        />
                      )
                    )}
                  </Suspense>
                </FeatureBoundary>
              </div>
            )}
            {skyHere && (
              <div
                className="open-place"
                data-open-place={phone ? "sky" : undefined}
                data-away={(phone && at !== "sky") || undefined}
                inert={phone && at !== "sky"}
                aria-hidden={(phone && at !== "sky") || undefined}
              >
                <FeatureBoundary close={phone ? close : closeView}>
                  <Suspense
                    fallback={
                      <div role="status" className="sr-only" aria-busy="true">
                        Opening Explorer…
                      </div>
                    }
                  >
                    <Explorer
                      nativeReader={launcher}
                      knowledge={sky}
                      selected={selected}
                      onSelect={setSelected}
                      close={phone ? close : closeView}
                      paused={paused || full !== null || (phone && (modal || at !== "sky"))}
                      // On a phone a dashboard and Memories are places of their own, never drawn over the sky.
                      onDashboard={phone ? showPlace : ownCards ? dashboardCard : undefined}
                      onMemories={phone ? openMemories : undefined}
                      state={state}
                      onOpenPanel={open}
                      trail={trail}
                      reader={reader}
                      onRebuild={rebuildMap}
                      request={request}
                      onState={onExplorerState}
                      showOn={showOn}
                      dashboardScreen={dashboardScreen}
                      dashboardParts={partsIn(full !== null)}
                      behind={full !== null || (phone && (modal || listed !== null || at !== "sky"))}
                      automaticLinks={automaticLinks}
                      workItems={workItems}
                      // A search finds every saved dashboard, and what it found
                      // off the sky stays there once opened, until Home.
                      dashboards={dashboards.list}
                      keepStar={setKeptStar}
                      keepDashboard={setKeptDashboard}
                    />
                  </Suspense>
                </FeatureBoundary>
              </div>
            )}
            <div
              ref={homeRef}
              className="observatory"
              data-empty={gridded ? undefined : empty}
              data-grid={gridded ? "" : undefined}
              inert={view === "explore" || place !== null || at !== null}
              aria-hidden={view === "explore" || place !== null || at !== null || undefined}
            >
              {gridded ? (
                <PartsGrid
                  parts={grid.parts}
                  homeMode
                  label={homeLabel}
                  render={homePart}
                  arrange={arrangeHome}
                  refused={refuseHome}
                />
              ) : (
                <>
                  {cards.main ? (
                    <motion.section
                      layoutId="tile-main"
                      className={`health-zone main-zone dashboard-zone ${shapeOf("main")}`}
                      {...zoneOf("main")}
                    >
                      {cards.main}
                    </motion.section>
                  ) : !glucose ? (
                    <section
                      className="health-zone main-zone main-hint"
                      {...zoneOf("main")}
                    >
                      <MainHint
                        dashboards={dashboards.list.length > 0}
                        onSources={() => toSettings("home")}
                      />
                    </section>
                  ) : (
                    <motion.section
                      layoutId="tile-glucose"
                      className="health-zone main-zone glucose-zone"
                      {...zoneOf("main")}
                    >
                      <GlucosePart
                        data={data}
                        state={state}
                        blocked={blocked}
                        readData={session?.data}
                        spark={view !== "explore"}
                        onOpen={() => open("glucose")}
                      />
                    </motion.section>
                  )}
                  {cards.recovery ? (
                    <motion.section
                      layoutId="tile-recovery"
                      className="health-zone recovery-zone dashboard-zone"
                      {...zoneOf("recovery")}
                    >
                      {cards.recovery}
                    </motion.section>
                  ) : (
                    garmin && (
                      <motion.section
                        layoutId="tile-recovery"
                        className="health-zone recovery-zone"
                        {...zoneOf("recovery")}
                      >
                        <RecoveryPart
                          data={data}
                          blocked={blocked}
                          onOpen={() => open("recovery")}
                        />
                      </motion.section>
                    )
                  )}
                  <section
                    className="graph-zone"
                    aria-label="Knowledge constellation"
                  >
                    {homeResurfaced}
                    {homeSkyPart}
                  </section>
                  {cards.training ? (
                    <motion.section
                      layoutId="tile-training"
                      className="health-zone training-zone dashboard-zone"
                      {...zoneOf("training")}
                    >
                      {cards.training}
                    </motion.section>
                  ) : (
                    garmin && (
                      <motion.section
                        layoutId="tile-training"
                        className="health-zone training-zone"
                        {...zoneOf("training")}
                      >
                        <TrainingPart
                          data={data}
                          blocked={blocked}
                          demo={demo}
                          onOpen={() => open("training")}
                        />
                      </motion.section>
                    )
                  )}
                  {cards.changed ? (
                    <motion.section
                      layoutId="tile-changed"
                      className="health-zone context-zone dashboard-zone"
                      {...zoneOf("changed")}
                    >
                      {cards.changed}
                    </motion.section>
                  ) : (
                    <motion.section
                      layoutId="tile-changed"
                      className="health-zone context-zone"
                      {...zoneOf("changed")}
                    >
                      <ChangedPart
                        nodes={blocked ? [] : overview.nodes}
                        edges={overview.edges}
                        sources={sources}
                        paused={paused}
                        shown={shownInsights}
                        onStar={selectNode}
                        onSources={() => toSettings("sources")}
                        onPanel={() => open("changed")}
                        onInsight={(id) => openInsight(id, "corner")}
                      />
                    </motion.section>
                  )}
                  {shownInsight ? (
                    <InsightCard
                      insight={shownInsight}
                      onOpen={() => openInsight(shownInsight.id, "card")}
                    />
                  ) : (
                    (latestInsight || lastRun) && (
                      <EarlierInsights
                        latest={latestInsight}
                        lastRun={lastRun}
                        onOpen={() =>
                          latestInsight && openInsight(latestInsight.id, "card")
                        }
                      />
                    )
                  )}
                  {wide && (
                    <HomeArranging
                      home={homeRef}
                      layout={layout}
                      tiles={tiles}
                      drawn={empty}
                      arrange={arrangeHome}
                    />
                  )}
                </>
              )}
            </div>
            {demo && state !== "ready" && (
              <div className={`state-notice ${state}`} role="status">
                <b>
                  {state === "stale"
                    ? "Stale sample preview"
                    : state === "empty"
                      ? "No records in this preview"
                      : state === "loading"
                        ? "Loading sample records…"
                        : "Sample records couldn’t load"}
                </b>
                <span>
                  {state === "stale"
                    ? "Older readings stay visible with their timestamp."
                    : state === "empty"
                      ? "Choose Restore demo to see the sample records."
                      : state === "loading"
                        ? "This preview stays paused until you choose Restore demo."
                        : "A simulated source error; no data has been lost. Choose Retry demo to restore the sample."}
                </span>
                <button onClick={() => setState("ready")}>
                  {state === "error" ? "Retry demo" : "Restore demo"}
                </button>
              </div>
            )}
          </main>
        </div>
        {/* Outside the inert content, so its Undo stays in reach over any view. */}
        {/* Native readers must not register/sync a household web screen. */}
        {!launcher && (
          <>
            <LiveScreen
              session={session}
              screen={screen}
              stored={stored}
              actions={screenActions}
              named={adoptName}
              taken={takeScreenId}
            />
            {/* A shared dashboard opened for the first time, while sharing is on (design 6.8). */}
            <ShareNotes />
            {/* Another member made something of the Household's private, with memory scopes on (family-accounts.md 4 (f)). */}
            <MoveNotes session={session} />
            <Studio
              requireRunner
              screen={screen.id}
              enabled={Boolean(session) && !graphDemo}
              parts={partsIn(false)}
              saved={(id) => {
                screenActions.fullScreen(id);
                void screenActions.reread();
                // Open already (Home's own, say): the version just saved replaces it at once.
                dashboardSaved(id);
              }}
            />
          </>
        )}
        {phone && at !== null && !modal && (
          <PhoneBar
            order={openRows}
            shown={at}
            home={homeShown}
            more={moreRows}
            memories={memoriesServed && !along.includes("memories")}
            unfolded={listed !== null}
            onFold={(unfolded) => setListed(unfolded ? { over: below } : null)}
            onShow={showPlace}
            onSearch={() => skyPlace({ search: explorerState.current.query, typing: true })}
            onClose={closeOpen}
            onHome={close}
          />
        )}
        {full && session && fullPane === null && (
          // A full screen that can't open gives way to what is under it by
          // itself, not to Home, which may be this same dashboard. A pane of
          // Dashboards fills the screen itself (fullPane, above).
          <FeatureBoundary
            key={full.id}
            close={leaveFull}
            failed={() => fullFailed(full.id)}
          >
            <FullScreen
              id={full.id}
              title={titleOf(full.id) ?? "Dashboard"}
              session={session}
              exit={exitFull}
              nativeReader={launcher}
              openShare={openShare}
              // A mark on the page leads into the sky, to a star on the map;
              // one that names a saved dashboard opens that dashboard here.
              onOpenStar={(id) => {
                const to = markLeadsTo(
                  id,
                  dashboardScreen.saved,
                  (star) => node(star) !== undefined,
                );
                if (!to) return;
                if ("dashboard" in to) fullScreen(to.dashboard);
                else if (ownCards) askCard("star", to.star);
                else selectNode(to.star);
              }}
              parts={partsIn(false)}
            />
          </FeatureBoundary>
        )}
        <AnimatePresence>
          {modal && (
            <FeatureBoundary close={closeView}>
              <Suspense
                fallback={
                  <div className="detail-backdrop" role="status" aria-busy="true">
                    <span className="sr-only">Opening details…</span>
                  </div>
                }
              >
                <Details
                  view={view}
                  behind={full !== null}
                  data={{ ...data, sources }}
                  state={state}
                  setState={setState}
                  from={panelFrom}
                  close={closeView}
                  selectNode={selectNode}
                  readData={session?.data}
                  changes={{
                    nodes: blocked ? [] : overview.nodes,
                    edges: overview.edges,
                  }}
                  onSources={() => toSettings("sources")}
                  dashboard={
                    view === "dashboard" && cardPanel && session
                      ? {
                          id: cardPanel.id,
                          corner: cardPanel.corner,
                          title:
                            dashboards.list.find((d) => d.id === cardPanel.id)
                              ?.title ?? "Dashboard",
                          session,
                          onReader: skyPage.nodes.some(
                            (node) => node.id === dashboardStarId(cardPanel.id),
                          )
                            ? () => openDashboard(cardPanel.id)
                            : undefined,
                          screen: dashboardScreen,
                          parts: partsIn(full !== null),
                        }
                      : undefined
                  }
                  insight={{
                    openId: insightId,
                    insights: insights.insights,
                    nodes: knowledge.page.nodes,
                    from: insightFrom,
                    pending: insights.pending,
                    failed: insights.failed,
                    runs: insights.runs,
                    onFeedback: (id, value, until, note) =>
                      void insights.send(id, value, until, note),
                    onTrail: showTrail,
                    onOpen: setInsightId,
                  }}
                />
              </Suspense>
            </FeatureBoundary>
          )}
        </AnimatePresence>
      </div>
    </MotionConfig>
  );
}
