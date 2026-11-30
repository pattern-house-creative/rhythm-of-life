import { Suspense, lazy, useEffect, useId, useMemo, useRef, useState } from "react";
import { PlaceLink } from "./PlaceLink";
import { ChevronLeft, Search } from "lucide-react";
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
import { restoreScroll } from "./places";
import type { Place } from "./places";

const DashboardView = lazy(() => import("./DashboardView"));

// Dashboards (docs/dev/screens.md, "Settings and Dashboards"): every saved dashboard in one place to find and open,
// with a search of its own (titles, descriptions and the projects they belong to; the sky's search is the sky's), the
// dashboards of a project under that project and the rest after them. A dashboard opens here at its own address
// (#/dashboards/<id>), with the same controls as in its panel, and Back or the link above it returns to the list as it
// was left. Nothing here changes a dashboard, a corner or Home: those stay where they are (the dashboard's own actions,
// Settings → Home & this screen).
export interface DashboardBrowserProps {
  open: string | null;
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
  const { open, list, complete } = props;
  useEffect(restoreScroll, [open, complete]);
  const chosen = open ? list.find((d) => d.id === open) : undefined;
  return <>
    <div hidden={open !== null}><DashboardList {...props} /></div>
    {open && (chosen ? (
      <OpenDashboard {...props} dashboard={chosen} />
    ) : (
      <div className="dashboards-place">
        <PlaceLink to={{ kind: "dashboards", dashboard: null }} go={props.go} className="settings-back">
          <ChevronLeft size={16} aria-hidden="true" /> Dashboards
        </PlaceLink>
        <p className="dashboard-status" role="status">
          {complete
            ? "This dashboard isn’t saved any more, or this login can’t read it."
            : "Opening this dashboard…"}
        </p>
      </div>
    ))}
  </>;
}

function DashboardList({ open, go, list, complete, nodes, cards, screen }: DashboardBrowserProps) {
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

function OpenDashboard({
  dashboard,
  go,
  session,
  screen,
  parts,
  onOpenStar,
  onReader,
}: DashboardBrowserProps & { dashboard: DashboardSummary }) {
  const [actionSlot, setActionSlot] = useState<HTMLElement | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => heading.current?.focus({ preventScroll: true }), [dashboard.id]);
  return (
    <div className="dashboards-place dashboards-open">
      <div className="dashboards-open-top">
        <PlaceLink to={{ kind: "dashboards", dashboard: null }} go={go} className="settings-back">
          <ChevronLeft size={16} aria-hidden="true" /> Dashboards
        </PlaceLink>
        <div className="dashboard-panel-actions">
          <DashboardSizeButton onClick={() => screen.fullScreen(dashboard.id)} />
          <div ref={setActionSlot} />
        </div>
      </div>
      <h2 ref={heading} tabIndex={-1} className="dashboard-panel-title">
        {displayTitle(dashboard.title)}
      </h2>
      <div className="dashboard-panel">
        <Suspense
          fallback={
            <p className="dashboard-status" aria-busy="true">
              Opening this dashboard…
            </p>
          }
        >
          <DashboardView
            key={dashboard.id}
            id={dashboard.id}
            session={session}
            // A mark that names a saved dashboard opens it here; any other is a star to show, as elsewhere.
            onOpenStar={(id) => {
              const to = markLeadsTo(id, (d) => screen.saved?.(d) ?? false, () => true);
              if (!to) return;
              if ("dashboard" in to) go({ kind: "dashboards", dashboard: to.dashboard });
              else onOpenStar(to.star);
            }}
            {...parts}
            toolbar={{
              slot: actionSlot,
              onReader: onReader ? () => onReader(dashboard.id) : undefined,
              screen,
            }}
          />
        </Suspense>
      </div>
    </div>
  );
}
