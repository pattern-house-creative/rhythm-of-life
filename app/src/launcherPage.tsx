import { createRoot } from "react-dom/client";
import { Suspense, lazy, useEffect, useState } from "react";
import LauncherReader from "./LauncherReader";
import { launcherTarget } from "./launcherNavigation";
import { instance, loadInstance } from "./instance";
import { createApiSession } from "./apiClient";
import { dashboardCache } from "./dashboardCache";
import { earlyDashboardReads } from "./earlyDashboardReads";
import "./index.css";
import "./App.css";
import "./launcherPage.css";

// Home's whole app: for a star, the built-in glucose reader, and wherever a dashboard leads into Home (LauncherReader).
// eslint-disable-next-line react/only-export-components -- This standalone entry mounts its own React root.
const App = lazy(() => import("./App"));

// An isolated entry using the existing readers. No service worker registration,
// demo bootstrap or native bridge. The PWA navigation fallback excludes this page.
// A dashboard is read first: its version and data are asked for as this script starts, beside the household check
// below, and it draws without Home's reads (LauncherReader.tsx). Nothing is shown before the check passes.
const opened = launcherTarget(location.hash);
const live = createApiSession(false);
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
  const [ready, setReady] = useState(false);
  const [mounted, setMounted] = useState(false);
  const [failed, setFailed] = useState(false);
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let generation = 0;
    let closed = false;
    const clear = () => {
      closed = true;
      generation++;
      dashboardCache.clear();
      setReady(false);
      setMounted(false);
      setFailed(true);
    };
    // The first check opens the reader. Once it is open, the reader stays mounted while hidden (the native side keeps
    // its WebView alive in the background): the app covers it with its privacy curtain, and each return
    // checks the household again behind that curtain, closing the reader only when the check fails. No boot screen and
    // no new dashboard frame on a plain return, so its scroll, filters and selection stay.
    const verify = async () => {
      const request = ++generation;
      setReady(false);
      if (closed || document.hidden) return;
      const ok = await loadInstance();
      if (request !== generation || closed) return;
      if (!ok || instance().mode !== "live" || !navigator.onLine) {
        clear();
        return;
      }
      setMounted(true);
      setReady(true);
    };
    const shown = () => {
      if (!document.hidden) void verify();
      else { generation++; setReady(false); }
    };
    window.addEventListener("offline", clear);
    window.addEventListener("pageshow", shown);
    window.addEventListener("observatory-access-lost", clear);
    document.addEventListener("visibilitychange", shown);
    void verify();
    return () => {
      closed = true;
      dashboardCache.clear();
      window.removeEventListener("offline", clear);
      window.removeEventListener("pageshow", shown);
      window.removeEventListener("observatory-access-lost", clear);
      document.removeEventListener("visibilitychange", shown);
    };
  }, [attempt]);
  return (
    <>
      {mounted && (
        <div style={{ display: ready ? "contents" : "none" }}>
          {entry?.kind === "dashboard" ? (
            <LauncherReader
              entry={entry as typeof entry & { kind: "dashboard" }}
              // The first opening uses the reads already in flight; a retry after a refusal reads again.
              session={attempt === 0 ? (first?.session ?? live) : live}
              first={attempt === 0 ? first?.version : undefined}
              ready={ready}
            />
          ) : (
            <Suspense fallback={null}>
              <App launcher entry={entry} />
            </Suspense>
          )}
        </div>
      )}
      {!mounted && (
        <main className="boot" role="status">
          <h1>{failed ? "Household unavailable" : "Opening household"}</h1>
          <p>
            {failed
              ? "Check your connection and household access."
              : "Verifying access to this household."}
          </p>
          {failed && (
            <button
              onClick={() => {
                setFailed(false);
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
createRoot(document.getElementById("root")!).render(<LauncherPage />);
