import { useEffect, useRef, useState } from "react";
import type { ReactNode } from "react";
import { PageFrame } from "../../src/PageFrame";
import { SelectionFields } from "../../src/dashboardControls";
import { notHereMs } from "./bridge";
import type { SharedPart, SharedView } from "./reads";
import { signOutHref, TopBar } from "./TopBar";
import { useGuestSelection } from "./useGuestSelection";
import { useShare } from "./useShare";
import { ago, clock, endDate, endDay } from "./words";

// The layout's parts other than the page, by the names the app gives them.
const partNames: Record<string, string> = {
  map: "Map",
  glucose: "Glucose",
  recovery: "Recovery",
  training: "Training",
  changed: "Changed lately",
  insights: "Insights",
  card: "Card",
};
const partName = (p: SharedPart) => partNames[p.kind] ?? "Part";

// The first visit's one line, once dismissed, stays dismissed in this browser (when it has storage).
const welcomeKey = (id: string) => `rhythm-share.welcome.${id}`;
function dismissedHere(id: string) {
  try {
    return localStorage.getItem(welcomeKey(id)) === "dismissed";
  } catch {
    return false;
  }
}
function dismissHere(id: string) {
  try {
    localStorage.setItem(welcomeKey(id), "dismissed");
  } catch {
    // Without storage it is dismissed for this visit only.
  }
}

// The page where the layout puts it, with every other part a "Not shared here" placeholder on a
// computer; on a phone the page alone, edge to edge, and the other parts named in one line
// (guest.css). Without a layout, the page alone.
function Arranged({ view, frame }: { view: SharedView; frame: ReactNode }) {
  const parts = view.page.layout?.parts ?? [];
  const page = parts.find((p) => p.kind === "page");
  const others = parts.filter((p) => p !== page);
  if (!page) return <div className="guest-alone">{frame}</div>;
  const place = (p: SharedPart) => ({
    gridColumn: `${p.x + 1} / span ${p.w}`,
    gridRow: `${p.y + 1} / span ${p.h}`,
  });
  return (
    <>
      <div className="guest-grid">
        {parts.map((p) =>
          p === page ? (
            <div
              key={p.id}
              className="guest-part guest-part-page"
              style={place(p)}
            >
              {frame}
            </div>
          ) : (
            <div
              key={p.id}
              className="guest-part guest-part-other"
              style={place(p)}
              role="group"
              aria-label={`${partName(p)}: not shared here`}
            >
              <span className="guest-part-name">{partName(p)}</span>
              <span className="guest-part-note">Not shared here</span>
            </div>
          ),
        )}
      </div>
      {others.length > 0 && (
        <p className="guest-also">
          Not shared here: {others.map(partName).join(", ")}.
        </p>
      )}
    </>
  );
}

export function ShareView({ id }: { id: string }) {
  const share = useShare(id);
  const { state, view, data } = share;
  const controls = useGuestSelection(view);
  const [now, setNow] = useState(() => Date.now());
  const [about, setAbout] = useState(false);
  const [dismissed, setDismissed] = useState(() => dismissedHere(id));
  const [notHere, setNotHere] = useState(false);
  const [drawnFrame, setDrawnFrame] = useState<string | null>(null);
  const [broken, setBroken] = useState<{
    frame: string;
    reason: string;
  } | null>(null);
  const [stopped, setStopped] = useState<string | null>(null);
  const notHereTimer = useRef<ReturnType<typeof setTimeout> | null>(null),
    aboutHeading = useRef<HTMLHeadingElement | null>(null);

  // "updated 1 min ago" keeps up with the clock.
  useEffect(() => {
    const every = setInterval(() => setNow(Date.now()), 30_000);
    return () => clearInterval(every);
  }, []);
  useEffect(
    () => () => {
      if (notHereTimer.current) clearTimeout(notHereTimer.current);
    },
    [],
  );
  useEffect(() => {
    if (about) aboutHeading.current?.focus();
  }, [about]);
  // The tab says which share it is.
  useEffect(() => {
    document.title = view
      ? `${view.page.title} · Shared dashboard`
      : "Shared dashboard · Rhythm of Life";
  }, [view]);

  const frameKey = view ? `${id}:${view.page.version}` : null;
  const title = view?.page.title ?? "Shared dashboard";
  const from = view?.share.from ?? "";

  // Nothing opens for a guest: a page's openStar only says so, briefly.
  const openStar = () => {
    setNotHere(true);
    if (notHereTimer.current) clearTimeout(notHereTimer.current);
    notHereTimer.current = setTimeout(() => setNotHere(false), notHereMs);
  };

  let body: ReactNode;
  if (state.kind === "loading")
    body = (
      <p className="guest-note" role="status">
        Opening the shared dashboard…
      </p>
    );
  else if (state.kind === "unreachable")
    body = (
      <div className="guest-note" role="status">
        <p>Couldn't open this share just now. It will try again.</p>
        <button type="button" onClick={() => share.refresh()}>
          Try again
        </button>
      </div>
    );
  else if (state.kind === "ended")
    body = (
      <div className="guest-note" role="status">
        <p>{state.message}</p>
        <p>
          <a href="/">Your shares</a>
        </p>
      </div>
    );
  else if (state.kind === "not_shared")
    body = (
      <div className="guest-note" role="status">
        <p>Nothing is shared with this email at this link.</p>
        <p>
          <a href={signOutHref}>Sign out</a>
        </p>
      </div>
    );
  else if (state.kind === "signed_out")
    body = (
      <div className="guest-note" role="status">
        <p>Your sign-in has ended.</p>
        <button type="button" onClick={() => location.reload()}>
          Sign in again
        </button>
      </div>
    );
  else if (view && frameKey) {
    const failed = broken?.frame === frameKey ? broken.reason : null;
    const frame = (
      <PageFrame
        guest
        dashboard={{
          id,
          version: view.page.version,
          title: view.page.title,
          html: view.page.html,
        }}
        data={data}
        edits={view.share.changes}
        drawn={drawnFrame === frameKey}
        hidden={!data || failed !== null}
        onDrawn={() => {
          setDrawnFrame(frameKey);
          setStopped(null);
        }}
        onFail={(reason) => setBroken({ frame: frameKey, reason })}
        onStopped={setStopped}
        onOpenStar={openStar}
        onWrite={share.write}
        selection={controls.selection}
        onSelectionDrawn={controls.drawn}
      />
    );
    body = (
      <>
        {controls.controls.length > 0 && (
          <div
            className="dashboard-controls guest-controls"
            aria-label="Dashboard controls"
          >
            <SelectionFields
              controls={controls.controls}
              values={controls.selection.values}
              choose={controls.choose}
            />
            <span role="status">{controls.notice}</span>
          </div>
        )}
        {failed && (
          <p className="guest-note" role="alert">
            This page couldn't be shown. {failed}
          </p>
        )}
        <Arranged view={view} frame={frame} />
      </>
    );
  }

  // Read-only, or "you can change it" while the share's guest changes are on for this guest.
  const mode = view?.share.changes ? "you can change it" : "read-only";
  const status = notHere
    ? "Not available here"
    : state.kind !== "shown"
      ? null
      : share.refreshFailed
        ? data
          ? `Couldn't refresh, showing ${clock(Date.parse(data.asOf))}`
          : "Couldn't read this dashboard's data yet. It will try again."
        : data
          ? `Shared by ${from} · ${mode} · updated ${ago(Date.parse(data.asOf), now)}`
          : `Shared by ${from} · ${mode}`;

  return (
    <div className="guest">
      <TopBar
        title={title}
        onRefresh={state.kind === "shown" ? () => share.refresh() : undefined}
        cooling={share.cooling}
        onAbout={view ? () => setAbout(true) : undefined}
      />
      {about && view && (
        <section className="guest-about" aria-labelledby="guest-about-title">
          <h2 id="guest-about-title" tabIndex={-1} ref={aboutHeading}>
            About this share
          </h2>
          {view.share.changes ? (
            <>
              <p>
                {view.share.from} shared “{view.share.title}” with you, and lets
                you make the changes its page offers. It shows the dashboard as
                it is now and updates live until {endDate(view.share.endsAt)}.
              </p>
              <p>
                Each change you make is saved under your email: {view.share.from}{" "}
                sees who made it and can undo it. Tabs and weeks you pick stay in
                this browser.
              </p>
            </>
          ) : (
            <>
              <p>
                {view.share.from} shared “{view.share.title}” with you to read.
                It shows the dashboard as it is now and updates live until{" "}
                {endDate(view.share.endsAt)}.
              </p>
              <p>
                Nothing you do here changes it. Tabs and weeks you pick stay in
                this browser.
              </p>
            </>
          )}
          <button type="button" onClick={() => setAbout(false)}>
            Close
          </button>
        </section>
      )}
      {state.kind === "shown" && view && share.firstVisit && !dismissed && (
        <p className="guest-welcome">
          <span>
            {view.share.from} shared this with you. It updates live and ends{" "}
            {endDay(view.share.endsAt)}.
          </span>
          <button
            type="button"
            className="guest-icon"
            aria-label="Dismiss"
            onClick={() => {
              dismissHere(id);
              setDismissed(true);
            }}
          >
            <span aria-hidden="true">✕</span>
          </button>
        </p>
      )}
      <main className="guest-main">{body}</main>
      {share.changes.length > 0 && (
        <section className="guest-changes" aria-labelledby="guest-changes-title">
          <h2 id="guest-changes-title">Changes made in your name</h2>
          <ol role="log">
            {share.changes.map((c) => (
              <li key={c.request} className={c.made ? undefined : "guest-change-unsure"}>
                <span className="guest-change-at">{clock(c.at)}</span>
                <span>
                  {c.made
                    ? c.summary
                    : `“${c.summary}” may have been made: no answer came. ${from || "The person who shared this"} sees it listed.`}
                </span>
              </li>
            ))}
          </ol>
        </section>
      )}
      <p className="guest-status" role="status" aria-live="polite">
        {status ?? ""}
        {status && stopped && state.kind === "shown" ? ` · ${stopped}` : ""}
      </p>
    </div>
  );
}
