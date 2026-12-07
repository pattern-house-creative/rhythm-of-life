import {
  Suspense,
  lazy,
  useCallback,
  useEffect,
  useId,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
} from "react";
import type { KeyboardEvent, PointerEvent } from "react";
import { PlaceLink } from "./PlaceLink";
import { ChevronLeft, Columns2, Search, X } from "lucide-react";
import { When } from "./When";
import { cornerNames, markLeadsTo } from "./dashboards";
import type { Corner, DashboardCards, DashboardSummary } from "./dashboards";
import { isProjectStar } from "./graphView";
import { displayTitle } from "./graph";
import type { GraphNode } from "./knowledge";
import type { GraphSession } from "./liveGraph";
import { DashboardSizeButton } from "./DashboardActions";
import type { DashboardScreen } from "./DashboardActions";
import type { DashboardParts } from "./DashboardView";
import { FeatureBoundary } from "./FeatureBoundary";
import { dashboardsAt, restoreScroll } from "./places";
import type { Place } from "./places";
import {
  activeAfter,
  barWidth,
  canOpenBeside,
  carryWidths,
  closePane,
  fitWidths,
  leastShare,
  normalize,
  openBeside,
  paneMode,
  panesFit,
  replacePane,
  resizePanes,
  savedWidths,
  saveWidths,
} from "./panes";
import type { PaneMode } from "./panes";
import "./DashboardBrowser.css";

const DashboardView = lazy(() => import("./DashboardView"));

// Dashboards (docs/dev/screens.md, "Settings and Dashboards"): every saved dashboard in one place to find and open,
// with a search of its own (titles, descriptions and the projects they belong to; the sky's search is the sky's), the
// dashboards of a project under that project and the rest after them. A dashboard opens here at its own address
// (#/dashboards/<id>), with the same controls as in its panel, and Back or the link above it returns to the list as it
// was left. Nothing here changes a dashboard, a corner or Home: those stay where they are (the dashboard's own actions,
// Settings → Home & this screen).
// Side by side ("Dashboards side by side"): Open beside opens another dashboard in a pane to the right of one open
// (#/dashboards/<id>+<id>), up to three. Panes sit side by side while they fit (panes.ts) with a bar between two that
// resizes them, and show as tabs where they don't (a phone); each keeps its own sealed frame, loaded once, whatever is
// resized, chosen or opened beside it. The pane last used is the one a screen command acts on and reports (App.tsx).
// Full screen with dashboards open is the whole view filling the screen (every pane, its bars, the tabs on a phone),
// each frame as it was; leaving it puts the view back in its place.
export interface DashboardBrowserProps {
  // The dashboards open, left to right; none for the list.
  panes: string[];
  // The pane last used (App's), and telling App another pane was used.
  used: string | null;
  onUse: (dashboard: string) => void;
  go: (place: Place | null) => void;
  list: DashboardSummary[];
  // Whether the list is the engine's whole answer (so one missing from it is gone).
  complete: boolean;
  session: GraphSession;
  // The sky's stars, to tell which of a dashboard's stars are projects.
  nodes: GraphNode[];
  cards: DashboardCards;
  screen: DashboardScreen;
  parts: DashboardParts;
  onOpenStar: (graphId: string) => void;
  // Opens a dashboard in the explorer's reader beside its star, when its star is on the sky.
  onReader?: (dashboard: string) => void;
  // The pane that fills the screen now (App's full screen of a dashboard open here), or none, and leaving it.
  full?: string | null;
  onExitFull?: () => void;
}

const projectsOf = (d: DashboardSummary, nodes: Map<string, GraphNode>) => {
  const named = d.stars
    .filter((s) => {
      const n = nodes.get(s.graphId);
      return n ? isProjectStar(n) || n.type === "project" : false;
    })
    .map((s) => displayTitle(s.title));
  const fed = (d.projects ?? []).map((s) => displayTitle(s.title));
  return [...new Set([...named, ...fed])].sort((a, b) => a.localeCompare(b));
};

const words = (q: string) =>
  q
    .toLocaleLowerCase()
    .split(/\s+/)
    .filter(Boolean);

export function DashboardBrowser(props: DashboardBrowserProps) {
  const { panes, complete } = props;
  const open = panes.length > 0;
  useEffect(restoreScroll, [open, panes[0], complete]);
  return <>
    <div hidden={open}><DashboardList {...props} open={open} /></div>
    {open && <OpenDashboards {...props} />}
  </>;
}

function DashboardList({ open, go, list, complete, nodes, cards, screen }: DashboardBrowserProps & { open: boolean }) {
  const [query, setQuery] = useState("");
  const searchId = useId();
  const countId = useId();
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => { if (!open) heading.current?.focus({ preventScroll: true }); }, [open]);
  const byId = useMemo(() => new Map(nodes.map((n) => [n.id, n])), [nodes]);
  const rows = useMemo(
    () =>
      [...list]
        .sort((a, b) => a.title.localeCompare(b.title))
        .map((d) => ({ d, projects: projectsOf(d, byId) })),
    [list, byId],
  );
  const asked = words(query);
  const shown = asked.length
    ? rows.filter(({ d, projects }) => {
        const text = [d.title, d.description, d.note, ...projects].join(" ").toLocaleLowerCase();
        return asked.every((w) => text.includes(w));
      })
    : rows;
  // A project's dashboards under its name, each project once and in order; the rest after them.
  const groups = new Map<string, typeof shown>();
  for (const row of shown)
    for (const p of row.projects) groups.set(p, [...(groups.get(p) ?? []), row]);
  const others = shown.filter((r) => r.projects.length === 0);
  const cornersOf = (id: string) =>
    (Object.entries(cards) as [Corner, string | null | undefined][])
      .filter(([, d]) => d === id)
      .map(([c]) => cornerNames[c]);
  const row = ({ d }: (typeof rows)[number]) => {
    const where = cornersOf(d.id);
    return (
      <li key={d.id}>
        <PlaceLink to={{ kind: "dashboards", dashboard: d.id }} go={go} className="dashboard-row">
          <span>
            <b>{displayTitle(d.title)}</b>
            {d.description && <small>{d.description}</small>}
            <small className="dashboard-row-meta">
              Updated <When verb="updated" at={d.updatedAt} />
              {screen.home === d.id && " · Home on this screen"}
              {where.length > 0 && ` · On Home: ${where.join(", ")}`}
            </small>
          </span>
        </PlaceLink>
      </li>
    );
  };
  return (
    <div className="dashboards-place">
      <h2 ref={heading} tabIndex={-1}>
        Dashboards
      </h2>
      <div className="search-field dashboards-search">
        <Search size={16} aria-hidden="true" />
        <label htmlFor={searchId} className="sr-only">
          Find a dashboard
        </label>
        <input
          id={searchId}
          type="search"
          placeholder="Find a dashboard"
          value={query}
          autoComplete="off"
          spellCheck={false}
          aria-describedby={countId}
          onChange={(e) => setQuery(e.target.value.slice(0, 200))}
        />
      </div>
      <p id={countId} className="dashboards-count" role="status">
        {!list.length
          ? complete
            ? "No dashboard is saved yet. Ask your AI to build one; it shows here once it is saved."
            : "Reading your dashboards…"
          : asked.length
            ? `${shown.length} of ${list.length} ${list.length === 1 ? "dashboard" : "dashboards"} match`
            : `${list.length} ${list.length === 1 ? "dashboard" : "dashboards"}`}
      </p>
      {[...groups.entries()]
        .sort(([a], [b]) => a.localeCompare(b))
        .map(([project, items]) => (
          <section key={project} className="dashboards-group" aria-label={`${project} dashboards`}>
            <h3>{project}</h3>
            <ul>{items.map(row)}</ul>
          </section>
        ))}
      {others.length > 0 && (
        <section className="dashboards-group" aria-label={groups.size ? "Other dashboards" : "All dashboards"}>
          {groups.size > 0 && <h3>Other dashboards</h3>}
          <ul>{others.map(row)}</ul>
        </section>
      )}
      {list.length > 0 && asked.length > 0 && shown.length === 0 && (
        <p className="chart-note">No dashboard’s title, description or project has those words.</p>
      )}
    </div>
  );
}

// An element's width as it changes, or the width of the box `around` finds for it (the window's until it has one: a
// test's document has no layout).
function useWidth(around: (el: HTMLElement) => HTMLElement = (el) => el) {
  const [found, setEl] = useState<HTMLElement | null>(null);
  const [width, setWidth] = useState(() => (typeof window === "undefined" ? 0 : window.innerWidth));
  const pick = useRef(around);
  useLayoutEffect(() => {
    if (!found) return;
    const el = pick.current(found);
    const measure = () => setWidth(el.getBoundingClientRect().width || window.innerWidth);
    measure();
    if (typeof ResizeObserver === "undefined") {
      window.addEventListener("resize", measure);
      return () => window.removeEventListener("resize", measure);
    }
    const watch = new ResizeObserver(measure);
    watch.observe(el);
    window.addEventListener("resize", measure);
    return () => {
      watch.disconnect();
      window.removeEventListener("resize", measure);
    };
  }, [found]);
  return [setEl, width] as const;
}
// The reader: the whole of the app below its top bar, its gutters included.
const readerOf = (el: HTMLElement) => el.closest<HTMLElement>("main") ?? el;

// What one pane's page asks of the reader: a focus to take, and whether its pane is a tab out of sight.
type PaneAsk = Record<string, number>;

function OpenDashboards(props: DashboardBrowserProps) {
  const { panes, used, onUse, go, list, complete, screen, onExitFull } = props;
  // Full screen: the dashboard App's full screen names, when it is open here. Then the whole view fills the screen in
  // place (fixed over everything, every pane in it), so no frame loads again, and a placeholder keeps its room.
  const full = props.full && panes.includes(props.full) ? props.full : null;
  const [measureReader, readerWidth] = useWidth(readerOf);
  const [measureRow, rowWidth] = useWidth();
  const fit = panesFit(readerWidth);
  const mode: PaneMode = paneMode(panes.length, fit);
  const key = panes.join("+");
  // The pane last used, kept to App: one Back or Forward closed gives way to the pane that took its place.
  const [seen, setSeen] = useState(() => ({ key, panes, active: used ?? panes[0] }));
  const active =
    used !== null && panes.includes(used) ? used : (activeAfter(seen.panes, seen.active, panes) ?? panes[0]);
  if (seen.key !== key || seen.active !== active) setSeen({ key, panes, active });
  useEffect(() => {
    if (active !== used) onUse(active);
  }, [active, used, onUse]);
  const use = useRef(onUse);
  useEffect(() => {
    use.current = (id: string) => {
      if (id !== active) onUse(id);
    };
  });
  // A press in a page's sealed frame moves the focus into it, which blurs the window: that pane was used. The frame
  // is read at the blur, as well as a moment later: a page that reads tilt has the focus taken back soon after a tap.
  useEffect(() => {
    const blurred = () => {
      const then = document.activeElement;
      setTimeout(() => {
        const at = then instanceof HTMLIFrameElement ? then : document.activeElement;
        const pane = at instanceof HTMLIFrameElement ? at.closest<HTMLElement>("[data-pane]") : null;
        if (pane?.dataset.pane) use.current(pane.dataset.pane);
      }, 0);
    };
    window.addEventListener("blur", blurred);
    return () => window.removeEventListener("blur", blurred);
  }, []);

  // The panes' widths: as this device last had them for these dashboards, else carried over from the panes before.
  const [sizes, setSizes] = useState(() => ({
    key,
    panes,
    widths: savedWidths(panes) ?? normalize(panes.map(() => 1)),
  }));
  let widths = sizes.widths;
  if (sizes.key !== key) {
    widths = savedWidths(panes) ?? carryWidths(sizes.panes, sizes.widths, panes);
    setSizes({ key, panes, widths });
  }
  const room = Math.max(0, rowWidth - (panes.length - 1) * barWidth);
  const shown = mode === "side" ? fitWidths(widths, room) : widths;
  const least = leastShare(panes.length, room);
  const resizing = useRef<{ bar: number; x: number; widths: number[] } | null>(null);
  const [dragging, setDragging] = useState<number | null>(null);
  // Kept once a drag ends and whenever the panes change, never on each move.
  useEffect(() => {
    if (dragging === null && sizes.panes.length > 1) saveWidths(sizes.panes, sizes.widths);
  }, [dragging, sizes]);

  // What keeps the view's place while it fills the screen: its height as it was just before (read once as it goes full
  // screen), so the place under it keeps its length and its scroll; side by side or as tabs it fills the place anyway.
  const [hold, setHold] = useState<{ full: boolean; height: number }>({ full: false, height: 0 });
  if (hold.full !== (full !== null))
    setHold({ full: full !== null, height: full !== null ? (document.getElementById(openDomId)?.getBoundingClientRect().height ?? 0) : 0 });

  // Asks for a pane's page to take a focus held for its dashboard, and for keyboard focus on a pane's title.
  const [asks, setAsks] = useState<PaneAsk>({});
  const [focusTo, setFocusTo] = useState<{ id: string; n: number } | null>(null);
  const focusPane = (id: string) => setFocusTo((f) => ({ id, n: (f?.n ?? 0) + 1 }));

  const titleOf = (id: string) => {
    const d = list.find((x) => x.id === id);
    return d ? displayTitle(d.title) : "Dashboard";
  };
  const open = (next: string[], now: string) => {
    onUse(now);
    go(dashboardsAt(next));
  };
  const beside = (from: string, id: string) => {
    const next = openBeside(panes, from, id);
    if (next !== panes) open(next, id);
  };
  const close = (id: string) => {
    const next = closePane(panes, id);
    const now = activeAfter(panes, active, next) ?? next[0];
    open(next, now);
    focusPane(now);
  };
  // A mark on a pane's page that names a saved dashboard: shown in the pane that has it open, which takes the focus the
  // page named, while the pane the press came from stays as it is; else opened in that pane, in place of its own. In full
  // screen the view stays full screen: one opened in place of the dashboard App's full screen names is named instead.
  const openFrom = (from: string, id: string) => {
    if (panes.includes(id)) {
      onUse(id);
      setAsks((a) => ({ ...a, [id]: (a[id] ?? 0) + 1 }));
      if (id !== from) focusPane(id);
      return;
    }
    open(replacePane(panes, from, id), id);
    if (full === from) screen.fullScreen(id);
  };
  const choose = (id: string) => {
    if (id !== active) onUse(id);
  };

  const bar = (i: number) => {
    const a = panes[i],
      b = panes[i + 1];
    const pair = shown[i] + shown[i + 1];
    const left = pair > 0 ? Math.round((shown[i] / pair) * 100) : 50;
    const set = (next: number[]) => setSizes((s) => ({ ...s, widths: next }));
    const down = (e: PointerEvent<HTMLDivElement>) => {
      if (e.pointerType === "mouse" && e.button !== 0) return;
      e.preventDefault();
      e.currentTarget.setPointerCapture?.(e.pointerId);
      resizing.current = { bar: i, x: e.clientX, widths: shown };
      setDragging(i);
    };
    const move = (e: PointerEvent<HTMLDivElement>) => {
      const r = resizing.current;
      if (!r || room <= 0) return;
      set(resizePanes(r.widths, r.bar, (e.clientX - r.x) / room, least));
    };
    const up = () => {
      if (!resizing.current) return;
      resizing.current = null;
      setDragging(null);
    };
    const onKey = (e: KeyboardEvent<HTMLDivElement>) => {
      const step = (e.shiftKey ? 96 : 24) / Math.max(room, 1);
      const delta =
        e.key === "ArrowLeft" ? -step : e.key === "ArrowRight" ? step : e.key === "Home" ? -1 : e.key === "End" ? 1 : null;
      if (delta === null) return;
      e.preventDefault();
      const next = resizePanes(shown, i, delta, least);
      set(next);
      saveWidths(panes, next);
    };
    return (
      <div
        key={`bar-${a}`}
        className="pane-bar"
        role="separator"
        aria-orientation="vertical"
        aria-label={`Resize ${titleOf(a)} and ${titleOf(b)}`}
        aria-controls={paneDomId(a)}
        aria-valuemin={0}
        aria-valuemax={100}
        aria-valuenow={left}
        aria-valuetext={`${titleOf(a)} ${left}%, ${titleOf(b)} ${100 - left}%`}
        tabIndex={0}
        data-dragging={dragging === i || undefined}
        onPointerDown={down}
        onPointerMove={move}
        onPointerUp={up}
        onPointerCancel={up}
        onLostPointerCapture={up}
        onKeyDown={onKey}
      />
    );
  };

  // Tabs: a tab chosen with the arrow keys is shown at once, as a click shows it.
  const tabs = useRef<HTMLDivElement>(null);
  const tabKey = (e: KeyboardEvent<HTMLDivElement>) => {
    const at = panes.indexOf(active);
    const to =
      e.key === "ArrowLeft"
        ? (at - 1 + panes.length) % panes.length
        : e.key === "ArrowRight"
          ? (at + 1) % panes.length
          : e.key === "Home"
            ? 0
            : e.key === "End"
              ? panes.length - 1
              : null;
    if (to === null) return;
    e.preventDefault();
    choose(panes[to]);
    tabs.current?.querySelectorAll<HTMLElement>('[role="tab"]')[to]?.focus();
  };

  return (
    <div ref={measureReader} className="dashboards-reader" data-panes={mode}>
      {full !== null && (
        <div
          className="pane-hold"
          aria-hidden="true"
          style={{ height: mode === "one" ? hold.height : "100%" }}
        />
      )}
      <div
        id={openDomId}
        className="dashboards-place dashboards-open"
        data-panes={mode}
        data-full={full !== null || undefined}
        role={full !== null ? "region" : undefined}
        aria-label={full !== null ? "Open dashboards, full screen" : undefined}
      >
        <div className="dashboards-open-top" inert={full !== null}>
          <PlaceLink to={{ kind: "dashboards", dashboard: null }} go={go} className="settings-back">
            <ChevronLeft size={16} aria-hidden="true" /> Dashboards
          </PlaceLink>
        </div>
        {mode === "tabs" && (
          <div
            ref={tabs}
            className="pane-tabs"
            role="tablist"
            aria-label="Open dashboards"
            onKeyDown={tabKey}
          >
            {panes.map((id) => (
              <button
                key={id}
                type="button"
                role="tab"
                id={tabDomId(id)}
                aria-selected={id === active}
                aria-controls={paneDomId(id)}
                tabIndex={id === active ? 0 : -1}
                onClick={() => choose(id)}
              >
                <span>{titleOf(id)}</span>
              </button>
            ))}
          </div>
        )}
        <div
          ref={measureRow}
          className="dashboard-panes"
          data-panes={mode}
          data-resizing={dragging !== null || undefined}
        >
          {panes.flatMap((id, i) => {
            // Out of sight: a tab not chosen.
            const away = mode === "tabs" && id !== active;
            const pane = (
              <section
                key={id}
                id={paneDomId(id)}
                className="dashboard-pane"
                data-pane={id}
                data-active={(mode === "side" && id === active) || undefined}
                data-away={away || undefined}
                role={mode === "tabs" ? "tabpanel" : undefined}
                aria-labelledby={mode === "tabs" ? tabDomId(id) : undefined}
                aria-label={mode === "side" ? titleOf(id) : undefined}
                aria-hidden={away || undefined}
                inert={away}
                style={mode === "side" ? { flex: `${shown[i]} 1 0px` } : undefined}
                onPointerDownCapture={() => use.current(id)}
                onFocusCapture={() => use.current(id)}
              >
                <Pane
                  {...props}
                  id={id}
                  dashboard={list.find((d) => d.id === id)}
                  complete={complete}
                  active={id === active}
                  away={away}
                  canBeside={full === null && canOpenBeside(panes.length, fit)}
                  closable={full === null && panes.length > 1}
                  full={full !== null}
                  onExitFull={onExitFull}
                  focusAsk={asks[id]}
                  focusTo={focusTo?.id === id ? focusTo.n : 0}
                  onBeside={(other) => beside(id, other)}
                  onClose={() => close(id)}
                  onOpenDashboard={(other) => openFrom(id, other)}
                />
              </section>
            );
            return mode === "side" && i < panes.length - 1 ? [pane, bar(i)] : [pane];
          })}
        </div>
      </div>
    </div>
  );
}

// A phone's open dashboards (docs/dev/screens.md, "One place per thing on a phone"): the same panes, one shown at a time,
// with no tabs, Open beside or close of their own (PhoneBar.tsx has those). It stays mounted while Home, Settings, Memories
// or the sky shows, each pane as it was left: its frame, scroll and typed words kept, out of sight, at rest and out of
// reach of touch, keyboard and screen reader. A pane's box depends on nothing but its own full screen, so none is laid out
// again behind another place.
export function PhoneDashboards({
  boards,
  shown,
  fulls,
  asks,
  parts,
  resting,
  onFailed,
  onHome,
  onOpenDashboard,
  ...props
}: Omit<DashboardBrowserProps, "panes" | "used" | "onUse" | "go" | "full" | "parts"> & {
  // The open ones shown this visit, and the one in sight now.
  boards: string[];
  shown: string | null;
  // Those that fill the screen when they show (App's full screen, this phone's Home dashboard).
  fulls: (id: string) => boolean;
  // Raised for one whose page should take a focus held for it, as it is shown again.
  asks: Record<string, number>;
  parts: DashboardParts;
  // The app's own parts for one out of sight.
  resting: DashboardParts;
  // One filling the screen that could not open gives way by itself.
  onFailed: (id: string) => void;
  onHome: () => void;
  onOpenDashboard: (id: string) => void;
}) {
  // By id, never by when one was used or opened: a frame moved in the document would load again.
  const fixed = [...boards].sort();
  return (
    <div className="phone-boards">
      {fixed.map((id) => {
        const away = id !== shown;
        const full = fulls(id);
        const dashboard = props.list.find((d) => d.id === id);
        const title = dashboard ? displayTitle(dashboard.title) : "Dashboard";
        return (
          <section
            key={id}
            className="dashboard-pane"
            data-pane={id}
            data-open-place={id}
            data-away={away || undefined}
            data-full={full || undefined}
            aria-label={full ? `${title}, full screen` : title}
            aria-hidden={away || undefined}
            inert={away}
          >
            <FeatureBoundary close={onHome} failed={full ? () => onFailed(id) : undefined}>
              <Pane
                {...props}
                parts={away ? resting : parts}
                panes={boards}
                used={shown}
                onUse={() => {}}
                go={() => {}}
                id={id}
                dashboard={dashboard}
                active={!away}
                away={away}
                phone
                canBeside={false}
                closable={false}
                full={full}
                focusAsk={asks[id]}
                focusTo={0}
                onBeside={() => {}}
                onClose={() => {}}
                onOpenDashboard={onOpenDashboard}
              />
            </FeatureBoundary>
          </section>
        );
      })}
    </div>
  );
}

// Ids for the open dashboards' view, a pane and its tab (from its dashboard's id, an opaque uuid).
const openDomId = "dashboards-open";
const paneDomId = (id: string) => `pane-${id}`;
const tabDomId = (id: string) => `pane-tab-${id}`;
// A pane moved to along the phone's bar leaves the keyboard there (PhoneBar.tsx).
const onPhoneBar = () => Boolean(document.activeElement?.closest(".phone-bar"));

function Pane({
  id,
  dashboard,
  complete,
  panes,
  list,
  session,
  screen,
  parts,
  onOpenStar,
  onReader,
  active,
  away,
  phone = false,
  canBeside,
  closable,
  full,
  onExitFull,
  focusAsk,
  focusTo,
  onBeside,
  onClose,
  onOpenDashboard,
}: Omit<DashboardBrowserProps, "full"> & {
  id: string;
  dashboard: DashboardSummary | undefined;
  active: boolean;
  away: boolean;
  // One of a phone's open ones: it rests out of sight, and draws before the saved dashboards' list names it, as a full
  // screen does (this phone's Home dashboard opens with the app).
  phone?: boolean;
  canBeside: boolean;
  closable: boolean;
  // The view fills the screen now.
  full: boolean;
  focusAsk: number | undefined;
  focusTo: number;
  onBeside: (dashboard: string) => void;
  onClose: () => void;
  onOpenDashboard: (dashboard: string) => void;
}) {
  const [actionSlot, setActionSlot] = useState<HTMLElement | null>(null);
  const [choosing, setChoosing] = useState(false);
  const listId = useId();
  const heading = useRef<HTMLHeadingElement>(null);
  const besideButton = useRef<HTMLButtonElement>(null);
  const sizeButton = useRef<HTMLButtonElement>(null);
  const title = dashboard ? displayTitle(dashboard.title) : "Dashboard";
  // Going full screen or leaving it, keyboard focus is on the control that does the other in the pane last used (the
  // one pressed: one button, its words changed), so Escape and Enter work at once.
  const wasFull = useRef(full);
  useEffect(() => {
    if (wasFull.current === full) return;
    wasFull.current = full;
    if (active && !onPhoneBar()) sizeButton.current?.focus({ preventScroll: true });
  }, [full, active]);
  // The pane a person opens (or that was in use at a reload) has keyboard focus on its title, as one dashboard always
  // had; a pane shown for a page's mark, or left when another closed, takes it when asked.
  const opened = useRef(active);
  const draws = Boolean(dashboard) || (phone && !complete);
  useEffect(() => {
    if (opened.current && draws && !onPhoneBar()) heading.current?.focus({ preventScroll: true });
  }, [draws]);
  useEffect(() => {
    if (focusTo) heading.current?.focus({ preventScroll: true });
  }, [focusTo]);
  const others = list.filter((d) => !panes.includes(d.id));
  const closeList = useCallback(() => {
    setChoosing(false);
    besideButton.current?.focus({ preventScroll: true });
  }, []);
  const besideControl = canBeside && others.length > 0 && (
        <button
          ref={besideButton}
          type="button"
          className="dashboard-icon"
          title="Open beside"
          aria-label="Open beside"
          aria-expanded={choosing}
          aria-controls={choosing ? listId : undefined}
          onClick={() => setChoosing((c) => !c)}
        >
          <Columns2 size={18} aria-hidden="true" />
        </button>
      );
  const closeControl = closable && (
        <button
          type="button"
          className="dashboard-icon pane-close"
          title={`Close ${title}`}
          aria-label={`Close ${title}`}
          onClick={onClose}
        >
          <X size={18} aria-hidden="true" />
        </button>
      );
  if (!draws)
    return (
      <>
        {closable && <div className="pane-top"><div className="dashboard-panel-actions">{closeControl}</div></div>}
        <p className="dashboard-status" role="status">
          {complete
            ? "This dashboard isn’t saved any more, or this login can’t read it."
            : "Opening this dashboard…"}
        </p>
      </>
    );
  return (
    <>
      <div className="pane-top">
        <h2 ref={heading} tabIndex={-1} className="dashboard-panel-title">
          {title}
        </h2>
        <div className="dashboard-panel-actions">
          {besideControl}
          <DashboardSizeButton
            ref={sizeButton}
            exit={full}
            onClick={full ? () => onExitFull?.() : () => screen.fullScreen(id)}
          />
          <div ref={setActionSlot} />
          {closeControl}
        </div>
      </div>
      {choosing && canBeside && !full && (
        <OpenBeside
          id={listId}
          dashboards={others}
          onChoose={(other) => {
            setChoosing(false);
            onBeside(other);
          }}
          onClose={closeList}
        />
      )}
      <div className="dashboard-panel">
        <Suspense
          fallback={
            <p className="dashboard-status" aria-busy="true">
              Opening this dashboard…
            </p>
          }
        >
          <DashboardView
            key={id}
            id={id}
            session={session}
            // A mark that names a saved dashboard opens it here; any other is a star to show, as elsewhere.
            onOpenStar={(star) => {
              const to = markLeadsTo(star, (d) => screen.saved?.(d) ?? false, () => true);
              if (!to) return;
              if ("dashboard" in to) onOpenDashboard(to.dashboard);
              else onOpenStar(to.star);
            }}
            {...parts}
            toolbar={{
              slot: actionSlot,
              onReader: onReader ? () => onReader(id) : undefined,
              screen,
            }}
            focusAsk={focusAsk}
            away={away}
            resting={phone && away}
          />
        </Suspense>
      </div>
    </>
  );
}

// The saved dashboards not open yet, listed in place under the pane's controls (no popup), with a search when there
// are many; choosing one opens it in a pane to the right. Escape folds it away again.
function OpenBeside({
  id,
  dashboards,
  onChoose,
  onClose,
}: {
  id: string;
  dashboards: DashboardSummary[];
  onChoose: (dashboard: string) => void;
  onClose: () => void;
}) {
  const [query, setQuery] = useState("");
  const searchId = useId();
  const box = useRef<HTMLDivElement>(null);
  const many = dashboards.length > 6;
  useEffect(() => {
    box.current?.querySelector<HTMLElement>(many ? "input" : "button")?.focus({ preventScroll: true });
  }, [many]);
  const asked = words(query);
  const shown = [...dashboards]
    .sort((a, b) => a.title.localeCompare(b.title))
    .filter((d) => {
      const text = [d.title, d.description, d.note].join(" ").toLocaleLowerCase();
      return asked.every((w) => text.includes(w));
    });
  return (
    <div
      ref={box}
      id={id}
      className="open-beside"
      role="group"
      aria-label="Open beside"
      onKeyDown={(e) => {
        if (e.key !== "Escape") return;
        e.preventDefault();
        e.stopPropagation();
        onClose();
      }}
    >
      {many && (
        <div className="search-field dashboards-search">
          <Search size={16} aria-hidden="true" />
          <label htmlFor={searchId} className="sr-only">
            Find a dashboard to open beside
          </label>
          <input
            id={searchId}
            type="search"
            placeholder="Find a dashboard"
            value={query}
            autoComplete="off"
            spellCheck={false}
            onChange={(e) => setQuery(e.target.value.slice(0, 200))}
          />
        </div>
      )}
      {shown.length ? (
        <ul>
          {shown.map((d) => (
            <li key={d.id}>
              <button type="button" className="dashboard-row" onClick={() => onChoose(d.id)}>
                <span>
                  <b>{displayTitle(d.title)}</b>
                  {d.description && <small>{d.description}</small>}
                </span>
              </button>
            </li>
          ))}
        </ul>
      ) : (
        <p className="dashboards-count">No dashboard’s title or description has those words.</p>
      )}
    </div>
  );
}
