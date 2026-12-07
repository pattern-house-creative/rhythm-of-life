import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { ArrowUpRight } from "lucide-react";
import bodyFont from "@fontsource-variable/dm-sans/files/dm-sans-latin-wght-normal.woff2?inline";
import displayFont from "@fontsource-variable/manrope/files/manrope-latin-wght-normal.woff2?inline";
import { LauncherCheck } from "./LauncherCheck";
import { accessRefused } from "./readDeadline";
import { useDashboardSelection } from "./dashboardControls";
import { sandboxDocument } from "./dashboardFrame";
import type { Dashboard, DashboardData } from "./dashboards";
import type { GraphSession } from "./liveGraph";
import {
  hasAuthoredLauncherPreview,
  launcherSummary,
} from "./launcherPreviewModel";
import { usePreviewFit } from "./usePreviewFit";

export const previewRefreshMs = 300_000;
export const previewDrawMs = 8_000;

// Rhythm's own header on a preview it draws, as the native frame's: the title on one line and
// the mint opening arrow at the end (the whole tile opens it); the mark goes first when the
// tile is narrow or its text enlarged (launcherCard.css).
function PreviewHead({ title }: { title: string }) {
  return (
    <header className="preview-head">
      <span className="preview-mark" aria-hidden="true">
        ◈
      </span>
      <h1>{title}</h1>
      <ArrowUpRight className="preview-open" size={14} aria-hidden="true" />
    </header>
  );
}
// When the dashboard's data was read, as short as a tile needs: the time today, else the day too.
function readAt(iso: string) {
  const at = new Date(iso);
  const time = at.toLocaleTimeString(undefined, {
    hour: "numeric",
    minute: "2-digit",
  });
  return at.toDateString() === new Date().toDateString()
    ? time
    : `${at.toLocaleDateString(undefined, { month: "short", day: "numeric" })}, ${time}`;
}

function Authored({
  dashboard,
  data,
  onFailure,
  controls,
}: {
  dashboard: Dashboard;
  data: DashboardData;
  onFailure: () => void;
  controls?: ReturnType<typeof useDashboardSelection>;
}) {
  const port = useRef<MessagePort | null>(null);
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const [drawn, setDrawn] = useState(false);
  const latest = useRef(data);
  const currentControls = useRef(controls);
  useEffect(() => { currentControls.current = controls; }, [controls]);
  useEffect(() => {
    latest.current = data;
  }, [data]);
  const doc = useMemo(
    () =>
      sandboxDocument(
        dashboard.html,
        `${dashboard.title} launcher preview`,
        { body: bodyFont, display: displayFont },
        "card",
        "launcher",
      ),
    [dashboard.html, dashboard.title],
  );
  useEffect(() => {
    timer.current = setTimeout(onFailure, previewDrawMs);
    return () => {
      port.current?.close();
      port.current = null;
      if (timer.current) clearTimeout(timer.current);
    };
  }, [onFailure]);
  const payload = useCallback(
    (read: DashboardData) => ({
      type: "data",
      payload: {
        feeds: read.feeds,
        asOf: read.asOf,
        dashboard: {
          id: dashboard.id,
          version: dashboard.version,
          title: dashboard.title,
        },
        mode: "card",
        shape: "launcher",
        edits: false,
        selection: currentControls.current?.selection,
        // What the open page kept on this device is the open page's alone (kept.ts).
        kept: null,
        returning: false,
        place: null,
      },
    }),
    [dashboard.id, dashboard.version, dashboard.title],
  );
  useEffect(() => {
    port.current?.postMessage(payload(data));
  }, [data, payload, controls?.selection]);
  return (
    <>
      {!drawn && <p className="preview-wait">Drawing preview…</p>}
      <iframe
        className={`launcher-authored${drawn ? " drawn" : ""}`}
        title={`${dashboard.title} launcher preview`}
        tabIndex={-1}
        sandbox="allow-scripts"
        referrerPolicy="no-referrer"
        allow=""
        srcDoc={doc}
        onLoad={(e) => {
          if (port.current) {
            onFailure();
            return;
          }
          const channel = new MessageChannel();
          port.current = channel.port1;
          channel.port1.onmessage = (event) => {
            const m = event.data;
            if (m?.type === "ready") {
              if (timer.current) clearTimeout(timer.current);
              if (typeof m.selectionRevision === "number") currentControls.current?.acknowledge(m.selectionRevision, true);
              setDrawn(true);
            } else if (m?.type === "error" || m?.type === "idle") onFailure();
            else if (m?.type === "write" && Number.isInteger(m.id))
              channel.port1.postMessage({
                type: "written",
                id: m.id,
                answer: {
                  ok: false,
                  reason: "Open the dashboard to make changes.",
                },
              });
            // open/navigation requests intentionally have no handler in previews.
          };
          e.currentTarget.contentWindow?.postMessage(
            { type: "rhythm:init" },
            "*",
            [channel.port2],
          );
          channel.port1.postMessage(payload(latest.current));
        }}
      />
    </>
  );
}

function Content({
  dashboard,
  data,
}: {
  dashboard: Dashboard;
  data: DashboardData;
}) {
  const [failed, setFailed] = useState(false);
  const fail = useMemo(() => () => setFailed(true), []);
  const fitted = usePreviewFit<HTMLElement>(["chart", "kind", "footer", "words"]);
  const authored = hasAuthoredLauncherPreview(dashboard.html);
  if (authored && !failed)
    return <Authored dashboard={dashboard} data={data} onFailure={fail} />;
  const summary = launcherSummary(dashboard, data);
  // A detail that ends in a day: the day stays whole, and stays when a short tile drops its kind.
  const dated = summary.detail.match(/^(.*) · (\d{4}-\d{2}-\d{2})$/);
  const points = summary.points;
  const low = points ? Math.min(...points) : 0,
    high = points ? Math.max(...points) : 0;
  const line = points
    ?.map(
      (value, i) =>
        `${(i / Math.max(1, points.length - 1)) * 140},${high === low ? 12 : 24 - ((value - low) / (high - low)) * 24}`,
    )
    .join(" ");
  return (
    <article
      ref={fitted}
      className="launcher-summary"
      data-preview-kind={summary.kind}
      data-preview-ready="true"
    >
      <PreviewHead title={dashboard.title} />
      <span className="preview-label">{summary.label}</span>
      <strong className="preview-value">{summary.value}</strong>
      <p className={`preview-detail${dated ? "" : " preview-detail-words"}`}>
        {dated ? (
          <>
            <span className="preview-detail-kind">{dated[1]} · </span>
            <span className="preview-detail-date">{dated[2]}</span>
          </>
        ) : (
          summary.detail
        )}
      </p>
      {points && points.length > 1 && (
        <svg
          className="preview-chart"
          viewBox="0 0 140 26"
          role="img"
          aria-label={`Last ${points.length} values; ${summary.detail}`}
          preserveAspectRatio="none"
        >
          <polyline points={line} />
        </svg>
      )}
      {/* Where it came from, wrapping rather than cut, with "partial" whole. */}
      <footer>
        {failed ? (
          "Summary · authored preview failed"
        ) : summary.kind === "fallback" ? (
          "Basic preview"
        ) : (
          <>
            Data read <time dateTime={data.asOf}>{readAt(data.asOf)}</time>
          </>
        )}
        {summary.partial && <span className="preview-partial"> · partial</span>}
      </footer>
    </article>
  );
}

function Interactive({ dashboard, data, session, refresh }: {
  dashboard: Dashboard;
  data: DashboardData;
  session: Pick<GraphSession, "dashboardWrite" | "dashboardUndo">;
  refresh: () => void;
}) {
  const authored = hasAuthoredLauncherPreview(dashboard.html);
  const [failed, setFailed] = useState(false);
  const fail = useCallback(() => setFailed(true), []);
  const controls = useDashboardSelection(authored && !failed ? dashboard : null, authored && !failed);
  return <section className="launcher-interactive">
    <PreviewHead title={dashboard.title} />
    {authored && !failed && <div className="launcher-control-view"><Authored dashboard={dashboard} data={data} onFailure={fail} controls={controls} /></div>}
    {controls.ui}
    <LauncherCheck dashboard={dashboard} session={session} refresh={refresh} />
    {!controls.ui && !authored && <p>{launcherSummary(dashboard, data).value}</p>}
  </section>;
}

function PreviewRead({
  id,
  session,
  acceptsScope,
  interactive = false,
}: {
  id: string;
  session: Pick<
    GraphSession,
    "dashboard" | "dashboardData" | "dashboardWrite" | "dashboardUndo"
  >;
  acceptsScope?: (scope?: string) => Promise<boolean>;
  interactive?: boolean;
}) {
  const [read, setRead] = useState<{
    dashboard: Dashboard;
    data: DashboardData;
  } | null>(null);
  const [status, setStatus] = useState("Loading preview…");
  const [stale, setStale] = useState(false);
  const [revision, setRevision] = useState(0);
  useEffect(() => {
    let gone = false;
    let request: AbortController | undefined;
    let timer: ReturnType<typeof setTimeout>;
    let failures = 0;
    let lastRead = 0;
    const retryAfter = () => {
      const retry = failures++;
      return retry < 3
        ? 2000 * 2 ** retry + Math.floor(Math.random() * 400)
        : previewRefreshMs;
    };
    const refresh = async () => {
      if (request || gone || document.hidden || !navigator.onLine) return;
      clearTimeout(timer);
      const current = new AbortController();
      request = current;
      const timeout = setTimeout(() => current.abort(), 30_000);
      let delay = previewRefreshMs;
      try {
        const dashboard = await session.dashboard?.(
          id,
          undefined,
          current.signal,
        );
        if (request !== current || gone) return;
        if (!dashboard || dashboard.id !== id) throw new Error("unavailable");
        setRead((old) =>
          old?.dashboard.version === dashboard.version &&
          old.dashboard.readScope === dashboard.readScope
            ? old
            : null,
        );
        if (acceptsScope && !(await acceptsScope(dashboard.readScope)))
          throw new Error("unavailable");
        if (request !== current || gone) return;
        if (current.signal.aborted) throw new Error("unavailable");
        setStale(true);
        const data = await session.dashboardData?.(
          id,
          dashboard.version,
          current.signal,
          true,
        );
        if (request !== current || gone) return;
        if (
          current.signal.aborted ||
          !data ||
          data.dashboard.id !== id ||
          data.dashboard.version !== dashboard.version ||
          data.readScope !== dashboard.readScope
        )
          throw new Error("unavailable");
        if (
          dashboard.feeds.some((feed) => data.feeds[feed.name]?.status !== "ok")
        )
          delay = retryAfter();
        else failures = 0;
        lastRead = Date.now();
        setStale(false);
        setRead({ dashboard, data });
      } catch (error) {
        if (request !== current || gone) return;
        const denied = accessRefused(error);
        // Version access alone cannot confirm that every row in the last feed result is
        // still readable. Drop that result when a fresh feed read cannot confirm it.
        setRead(null);
        setStale(false);
        setStatus(
          denied
            ? "Dashboard access unavailable."
            : "Preview unavailable. Reconnecting…",
        );
        if (!denied) delay = retryAfter();
        else failures = 0;
      } finally {
        clearTimeout(timeout);
        if (!gone && request === current) {
          request = undefined;
          timer = setTimeout(refresh, delay);
        }
      }
    };
    const resume = () => {
      // The launcher pauses a card's page whenever the card is off screen (another Home page, the app library,
      // another app), so hidden is the ordinary state of a card nobody is looking at. It keeps its reading and
      // lets a read already on its way finish, so coming back shows the card at once; it only starts no new read.
      // A login that changed meanwhile is the card's to notice when it is shown again (launcherCard.tsx).
      if (document.hidden) clearTimeout(timer);
      else if (failures || Date.now() - lastRead >= previewRefreshMs)
        void refresh();
      else {
        clearTimeout(timer);
        timer = setTimeout(refresh, previewRefreshMs - (Date.now() - lastRead));
      }
    };
    document.addEventListener("visibilitychange", resume);
    void refresh();
    return () => {
      gone = true;
      request?.abort();
      clearTimeout(timer);
      document.removeEventListener("visibilitychange", resume);
    };
  }, [id, session, revision, acceptsScope]);
  const partial =
    read &&
    read.dashboard.feeds.some(
      (feed) => read.data.feeds[feed.name]?.status !== "ok",
    );
  const contentKey =
    read &&
    `${id}:${read.dashboard.version}:${read.dashboard.readScope ?? ""}:${partial}`;
  if (read && interactive && !stale)
    return (
      <Interactive
        key={contentKey}
        {...read}
        session={session}
        refresh={() => setRevision((v) => v + 1)}
      />
    );
  return read ? (
    <>
      <Content key={contentKey} {...read} />
      {stale && (
        <span className="preview-stale" role="status">
          Last reading · refreshing
        </span>
      )}
    </>
  ) : (
    <div className="preview-state" role="status">
      <PreviewHead title="Dashboard" />
      <p>{status}</p>
    </div>
  );
}

export default function LauncherPreview(props: {
  id: string;
  session: Pick<
    GraphSession,
    "dashboard" | "dashboardData" | "dashboardWrite" | "dashboardUndo"
  >;
  acceptsScope?: (scope?: string) => Promise<boolean>;
  interactive?: boolean;
}) {
  return <PreviewRead key={props.id} {...props} />;
}
