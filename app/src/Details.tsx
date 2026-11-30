import { Suspense, lazy, useEffect, useRef, useState } from "react";
import { motion, useIsPresent } from "motion/react";
import { X } from "lucide-react";
import { isDemo, notConnected } from "./health";
import { ConnectHint } from "./ConnectHint";
import { glucoseSlot } from "../server/healthState";
import type { DemoState, KnowledgeEdge, ObservatoryData } from "./model";
import type { GraphNode } from "./knowledge";
import type { View } from "./App";
import { markLeadsTo } from "./dashboards";
import type { Corner } from "./dashboards";
import { GlucosePanel } from "./panels/GlucosePanel";
import { RecoveryPanel } from "./panels/RecoveryPanel";
import { TrainingPanel } from "./panels/TrainingPanel";
import { ChangedPanel } from "./panels/ChangedPanel";
import { InsightPanel } from "./panels/InsightPanel";
import type { ReadData } from "./panels/readings";
import type { DailyInsight, FeedbackValue, InsightRun } from "./insights";
import type { GraphSession } from "./liveGraph";
import { DashboardSizeButton } from "./DashboardActions";
import type { DashboardScreen } from "./DashboardActions";
import type { DashboardParts } from "./DashboardView";

const DashboardView = lazy(() => import("./DashboardView"));
export { Origin } from "./panels/Origin";
export function Details({
  view,
  behind = false,
  data,
  state,
  setState,
  close,
  selectNode,
  readData,
  changes,
  onSources,
  dashboard,
  insight,
  from,
}: {
  view: View;
  // A full screen covers the panel, which waits under it.
  behind?: boolean;
  data: ObservatoryData;
  state: DemoState;
  setState: (s: DemoState) => void;
  close: () => void;
  selectNode: (id: string) => void;
  // Reads a data star's recent days, for panels that show more than the summary.
  readData?: ReadData;
  // What changed lately in the knowledge sky, for its panel.
  changes?: { nodes: GraphNode[]; edges: KnowledgeEdge[] };
  onSources?: () => void;
  // A corner's dashboard, grown out of its card: it opens in the explorer's
  // reader beside its stars, fills the display, or becomes this screen's Home.
  dashboard?: {
    id: string;
    corner?: Corner;
    title: string;
    session: GraphSession;
    onReader?: () => void;
    screen?: DashboardScreen;
    // Its native parts: the map, the tiles and the cards (App.tsx).
    parts?: DashboardParts;
  };
  // The insight open in its panel, every insight for its history, and where
  // the panel grew from (the ambient corner, or the card on phones).
  insight?: {
    openId: string | null;
    insights: DailyInsight[];
    nodes: GraphNode[];
    from: string;
    pending: Record<string, FeedbackValue>;
    failed: Record<string, FeedbackValue>;
    runs: InsightRun[];
    onFeedback: (
      id: string,
      value: FeedbackValue,
      until?: string,
      note?: string,
    ) => void;
    onTrail: (insight: DailyInsight) => void;
    onOpen: (id: string) => void;
  };
  // Where a tile's panel grows from when it isn't Home's tile: a dashboard's part.
  from?: string | null;
}) {
  const present = useIsPresent();
  const ref = useRef<HTMLElement>(null);
  // DashboardView mounts the gear beside the host navigation.
  const [actionSlot, setActionSlot] = useState<HTMLElement | null>(null);
  useEffect(() => {
    const before = document.activeElement as HTMLElement | null;
    return () => {
      if (before?.isConnected) before.focus({ preventScroll: true });
    };
  }, []);
  useEffect(() => {
    if (ref.current) ref.current.scrollTop = 0;
    ref.current?.focus({ preventScroll: true });
  }, [view]);
  const demo = isDemo(data);
  const blocked =
    demo && (state === "empty" || state === "loading" || state === "error");
  // A health panel whose source's adapter is off says so instead of showing empty readings.
  const slot =
    view === "glucose"
      ? glucoseSlot
      : view === "recovery" || view === "training"
        ? "garmin"
        : null;
  const offSlot = slot && notConnected(data, slot) ? slot : null;
  const name =
    view === "dashboard"
        ? (dashboard?.title ?? "Dashboard")
        : view === "changed"
          ? "Changed lately"
          : view === "insight"
            ? "Insight"
            : view;
  const label =
    view === "changed"
      ? "changed lately"
      : view === "insight"
        ? "insight"
        : view;
  const opened =
    view === "insight"
      ? (insight?.insights.find((i) => i.id === insight.openId) ?? null)
      : null;
  return (
    <motion.div
      className={`detail-backdrop detail-${view}`}
      aria-hidden={!present || behind || undefined}
      inert={behind || !present}
      initial={{ opacity: 0 }}
      animate={{ opacity: 1 }}
      exit={{ opacity: 0 }}
      transition={{ duration: 0.35 }}
      // The sky stays in view beside the panel; tapping it returns there.
      onClick={(e) => {
        if (e.target === e.currentTarget) close();
      }}
    >
      <motion.section
        ref={ref}
        tabIndex={-1}
        role="dialog"
        aria-modal="true"
        aria-label={name}
        className="detail-panel"
        // A health tile grows into its panel and shrinks back into place.
        layoutId={
          view === "insight"
            ? (insight?.from ?? "tile-changed")
            : view === "dashboard"
              ? dashboard?.corner
                ? `tile-${dashboard.corner}`
                : undefined
              : (from ?? `tile-${view}`)
        }
        transition={{ type: "spring", stiffness: 260, damping: 32 }}
        onKeyDown={(e) => {
          // A dashboard's part held in the panel: Escape puts it back instead.
          if (
            e.key === "Escape" &&
            !document.documentElement.hasAttribute("data-arranging")
          ) {
            e.preventDefault();
            e.stopPropagation();
            close();
          }
          if (e.key === "Tab") {
            const f = Array.from(
              ref.current?.querySelectorAll<HTMLElement>(
                'button, a[href], input, select, summary, [tabindex="0"]',
              ) ?? [],
            ).filter((el) => !el.hasAttribute("disabled"));
            const first = f[0],
              last = f[f.length - 1];
            if (
              e.shiftKey &&
              (document.activeElement === first ||
                document.activeElement === ref.current)
            ) {
              e.preventDefault();
              last?.focus();
            } else if (!e.shiftKey && document.activeElement === last) {
              e.preventDefault();
              first?.focus();
            }
          }
        }}
      >
        <div className="detail-top">
          <span className="eyebrow">
            {view === "dashboard" ? "Dashboard" : "RHYTHM OF LIFE / " + label}
          </span>
          {view === "dashboard" && dashboard && (
            <div className="dashboard-panel-actions">
              {dashboard.screen && (
                <DashboardSizeButton
                  onClick={() => dashboard.screen?.fullScreen(dashboard.id)}
                />
              )}
              <div ref={setActionSlot} />
            </div>
          )}
          <button
            className="icon-button"
            aria-label={`Close ${label}`}
            title={`Close ${label}`}
            onClick={close}
          >
            <X size={19} />
          </button>
        </div>
        {/* Contents settle in once the panel has grown out of its tile. */}
        <motion.div
          initial={{ opacity: 0 }}
          animate={{ opacity: 1 }}
          transition={{ delay: 0.16, duration: 0.25 }}
        >
          {view === "dashboard" && dashboard ? (
            <div className="dashboard-panel">
              <h2 className="dashboard-panel-title">{dashboard.title}</h2>
              <Suspense
                fallback={
                  <p className="dashboard-status" aria-busy="true">
                    Opening this dashboard…
                  </p>
                }
              >
                <DashboardView
                  id={dashboard.id}
                  session={dashboard.session}
                  // A mark that names a saved dashboard opens that dashboard
                  // full screen; any other is a star to select, as before.
                  onOpenStar={(id) => {
                    const to = markLeadsTo(
                      id,
                      (d) => dashboard.screen?.saved?.(d) ?? false,
                      () => true,
                    );
                    if (!to) return;
                    if ("dashboard" in to)
                      dashboard.screen?.fullScreen(to.dashboard);
                    else selectNode(to.star);
                  }}
                  {...dashboard.parts}
                  toolbar={{
                    slot: actionSlot,
                    onReader: dashboard.onReader,
                    screen: dashboard.screen,
                  }}
                />
              </Suspense>
            </div>
          ) : view === "changed" ? (
            <ChangedPanel
              nodes={changes?.nodes ?? []}
              edges={changes?.edges ?? []}
              sources={data.sources}
              onOpen={selectNode}
              onSources={onSources ?? close}
            />
          ) : view === "insight" ? (
            <InsightPanel
              insight={opened}
              insights={insight?.insights ?? []}
              nodes={insight?.nodes ?? []}
              demo={demo}
              pending={opened ? insight?.pending[opened.id] : undefined}
              failed={opened ? insight?.failed[opened.id] : undefined}
              runs={insight?.runs ?? []}
              onFeedback={(value, until, note) =>
                opened && insight?.onFeedback(opened.id, value, until, note)
              }
              onTrail={(i) => insight?.onTrail(i)}
              onStar={selectNode}
              onOpenInsight={(id) => insight?.onOpen(id)}
            />
          ) : offSlot ? (
            <div className="empty-detail">
              <h3>Not connected</h3>
              <p>
                <ConnectHint slot={offSlot} /> Its readings show here once it
                has synced.
              </p>
              {onSources && <button onClick={onSources}>Sources</button>}
            </div>
          ) : blocked ? (
            <div className="empty-detail">
              <h3>
                {state === "loading"
                  ? "Loading preview…"
                  : state === "error"
                    ? "Sample could not load"
                    : "No health records"}
              </h3>
              <button onClick={() => setState("ready")}>Load demo data</button>
            </div>
          ) : (
            <>
              {view === "glucose" && (
                <GlucosePanel
                  data={data}
                  state={state}
                  selectNode={selectNode}
                  readData={readData}
                />
              )}
              {view === "recovery" && (
                <RecoveryPanel
                  data={data}
                  selectNode={selectNode}
                  readData={readData}
                />
              )}
              {view === "training" && (
                <TrainingPanel
                  data={data}
                  selectNode={selectNode}
                  readData={readData}
                />
              )}
            </>
          )}
        </motion.div>
      </motion.section>
    </motion.div>
  );
}
