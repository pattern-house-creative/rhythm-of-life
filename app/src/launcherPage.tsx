import { createRoot } from "react-dom/client";
import { Suspense, lazy, useEffect, useMemo, useState } from "react";
import LauncherReader from "./LauncherReader";
import { sayWhenDrawn } from "./launcherDrawn";
import { launcherReturns, launcherTarget } from "./launcherNavigation";
import { checkInstance, instance } from "./instance";
import { createApiSession } from "./apiClient";
import { dashboardCache } from "./dashboardCache";
import { earlyDashboardReads } from "./earlyDashboardReads";
import { loginChanged, loginWatch } from "./loginStorage";
import { keepPlaces, losePlaces } from "./pagePlace";
import { ReadFailed } from "./readDeadline";
import "./index.css";
import "./App.css";
import "./launcherPage.css";

// Home's whole app: for a star, the built-in glucose reader, and wherever a dashboard leads into Home (LauncherReader).
// eslint-disable-next-line react/only-export-components -- This standalone entry mounts its own React root.
const App = lazy(() => import("./App"));

// An isolated entry using the existing readers. No service worker registration,
// demo bootstrap or native bridge. The PWA navigation fallback excludes this page.
// A dashboard is read first: its version and data are asked for as this script starts, beside the household check
// below, and it draws without Home's reads (LauncherReader.tsx). Nothing is shown before the first check passes.
//
// Once open, a page stays as it was left until its card is swiped away (docs/dev/screens.md, the launcher's reader):
// hidden, offline or on a return it is neither covered nor unmounted, so its scroll, tab and open ticket are there at
// once. Each return, and the signal coming back, checks the household behind the page and reads its data again. The
// page goes as soon as a check says it must: access refused, another login in this web view, or another read scope.
// Nobody answering is none of those: the page stays and keeps saying when its data was read. The native reader
// (ReaderActivity.kt) makes the same check and closes every open page. The browser app keeps its curtain (main.tsx).
const opened = launcherTarget(location.hash);
// Where the person is in it is kept from here on, and put back when the launcher brought this page back (pagePlace.ts).
if (opened?.kind === "dashboard")
  keepPlaces(opened.id, launcherReturns(location.hash));
const live = createApiSession(false);
const deniedEvent = "rhythm:reader-denied";
const first =
  opened?.kind === "dashboard"
    ? earlyDashboardReads(live, opened.id, false)
    : null;
// The dashboard's own code loads beside its reads too, not once the reader first draws.
if (first) void import("./DashboardView").catch(() => undefined);
// eslint-disable-next-line react/only-export-components -- This standalone entry mounts its own React root.
function LauncherPage() {
  // App consumes the entry hash. A successful retry must reopen the original
  // native target after the refused reader and its private state were unmounted.
  const [entry] = useState(() => opened);
  const [mounted, setMounted] = useState(false);
  const [failure, setFailure] = useState("");
  const [attempt, setAttempt] = useState(0);
  const [scope, setScope] = useState<string>();
  const reads = useMemo(() => {
    const source = attempt === 0 ? (first?.session ?? live) : live;
    async function checked<T extends { readScope?: string }>(request: Promise<T | null>, signal?: AbortSignal) {
      try {
        const value = await request;
        if (signal?.aborted) return null;
        if (value && value.readScope !== scope) {
          window.dispatchEvent(new Event("observatory-access-lost"));
          return null;
        }
        return value;
      } catch (error) {
        // Remove the entire old document, including its screen-reader title, when this dashboard becomes unreadable.
        if (!signal?.aborted && error instanceof ReadFailed && error.status === 404)
          window.dispatchEvent(new Event(deniedEvent));
        throw error;
      }
    }
    return {
      ...source,
      dashboard:
        source.dashboard &&
        (async (...args: Parameters<NonNullable<typeof source.dashboard>>) =>
          checked(source.dashboard!(...args), args[2])),
      dashboardData:
        source.dashboardData &&
        (async (
          ...args: Parameters<NonNullable<typeof source.dashboardData>>
        ) => checked(source.dashboardData!(...args), args[2])),
    };
  }, [scope, attempt]);
  useEffect(() => {
    let generation = 0;
    let closed = false;
    let previousScope: string | undefined;
    let checked = false;
    const otherLogin = loginWatch();
    const clear = (event?: Event) => {
      closed = true;
      generation++;
      dashboardCache.clear();
      setMounted(false);
      setFailure(event?.type === deniedEvent ? "Dashboard access unavailable" : "Household unavailable");
    };
    // Cleared by an answer, not for want of one: where the person was is forgotten too.
    const drop = () => {
      losePlaces();
      clear();
    };
    // Opening, it decides whether the page may be shown. After that it runs behind the page.
    const verify = async () => {
      const request = ++generation;
      if (closed || document.hidden) return;
      const answer = await checkInstance();
      if (request !== generation || closed) return;
      // Nobody answered: an open page stays as it is, and the next return or signal asks again. One not open yet waits for
      // Try again or the signal, its place and the launcher's return mark kept.
      if (answer === "unreachable") {
        if (!checked) clear();
        return;
      }
      if (answer !== "read" || instance().mode !== "live") {
        drop();
        return;
      }
      if (checked && previousScope !== instance().readScope) {
        drop();
        setAttempt((n) => n + 1);
        return;
      }
      checked = true;
      previousScope = instance().readScope;
      setScope(previousScope);
      setMounted(true);
    };
    const shown = () => {
      // A check still out when the page was hidden no longer counts: the return makes its own.
      if (document.hidden) {
        generation++;
        return;
      }
      // A paused page can miss the storage event that says someone else signed in here.
      if (otherLogin()) return reopen();
      void verify();
    };
    const reopen = () => {
      drop();
      setAttempt((n) => n + 1);
    };
    const reconnected = () => {
      if (closed) setAttempt((n) => n + 1);
      else void verify();
    };
    window.addEventListener("online", reconnected);
    window.addEventListener("pageshow", shown);
    window.addEventListener("observatory-access-lost", clear);
    window.addEventListener(deniedEvent, clear);
    const changed = (event: StorageEvent) => {
      if (loginChanged(event)) reopen();
    };
    window.addEventListener("storage", changed);
    document.addEventListener("visibilitychange", shown);
    void verify();
    return () => {
      closed = true;
      dashboardCache.clear();
      window.removeEventListener("online", reconnected);
      window.removeEventListener("pageshow", shown);
      window.removeEventListener("observatory-access-lost", clear);
      window.removeEventListener(deniedEvent, clear);
      window.removeEventListener("storage", changed);
      document.removeEventListener("visibilitychange", shown);
    };
  }, [attempt]);
  return (
    <>
      {mounted &&
        (entry?.kind === "dashboard" ? (
          <LauncherReader
            entry={entry as typeof entry & { kind: "dashboard" }}
            // The first opening uses the reads already in flight; a retry after a refusal reads again.
            session={reads}
            first={attempt === 0 ? first?.version : undefined}
            scope={scope}
          />
        ) : (
          <Suspense fallback={null}>
            <App launcher entry={entry} />
          </Suspense>
        ))}
      {!mounted && (
        <main className="boot" role="status">
          <h1>{failure || "Opening household"}</h1>
          <p>
            {failure
              ? "Check your connection and household access."
              : "Verifying access to this household."}
          </p>
          {failure && (
            <button
              onClick={() => {
                setFailure("");
                setAttempt((n) => n + 1);
              }}
            >
              Try again
            </button>
          )}
        </main>
      )}
    </>
  );
}
const page = document.getElementById("root")!;
sayWhenDrawn(page);
createRoot(page).render(<LauncherPage />);
