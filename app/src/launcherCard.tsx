import { createRoot } from "react-dom/client";
import { useEffect, useState } from "react";
import LauncherPreview from "./LauncherPreview";
import BuiltinGlucosePreview from "./BuiltinGlucosePreview";
import { createApiSession } from "./apiClient";
import { instance, loadInstance } from "./instance";
import { dashboardCache } from "./dashboardCache";
import { earlyDashboardReads } from "./earlyDashboardReads";
import { loginChanged, loginWatch } from "./loginStorage";
import "./index.css";
import "./launcherCard.css";

const id = new URLSearchParams(location.hash.slice(1)).get("dashboard");
const builtin = new URLSearchParams(location.hash.slice(1)).get("builtin");
// The card's version and preview data are asked for now, beside the household's settings below, instead of after
// them and one after the other (earlyDashboardReads.ts).
const live = createApiSession(false);
const first =
  id && builtin !== "glucose"
    ? earlyDashboardReads(live, id, true).session
    : live;
let verified = await loadInstance();
const loginMoved = loginWatch();
async function acceptsScope(scope?: string) {
  if (!verified || instance().readScope !== scope)
    verified = await loadInstance();
  return (
    verified && instance().mode === "live" && instance().readScope === scope
  );
}
// eslint-disable-next-line react/only-export-components -- This standalone entry mounts its own React root.
function Card() {
  const [active, setActive] = useState(navigator.onLine);
  const [reason, setReason] = useState("Connection unavailable.");
  const [epoch, setEpoch] = useState(0);
  useEffect(() => {
    const clear = (event: Event) => {
      verified = false;
      dashboardCache.clear();
      setActive(false);
      setEpoch((n) => n + 1);
      setReason(
        event.type === "observatory-access-lost"
          ? "Household access denied. Sign in to continue."
          : "Connection unavailable.",
      );
    };
    const resume = () => setActive(navigator.onLine);
    const another = () => {
      verified = false;
      dashboardCache.clear();
      setEpoch((n) => n + 1);
      resume();
    };
    const changed = (event: StorageEvent) => {
      if (!loginChanged(event)) return;
      loginMoved();
      another();
    };
    // The card keeps its reading while the launcher has it off screen (LauncherPreview.tsx). The storage event may not
    // reach a paused page, so the login is compared again as the card is shown: another login starts the card over
    // before anything it kept is drawn.
    const shown = () => {
      if (!document.hidden && loginMoved()) another();
    };
    document.addEventListener("visibilitychange", shown);
    window.addEventListener("offline", clear);
    window.addEventListener("pagehide", clear);
    window.addEventListener("observatory-access-lost", clear);
    window.addEventListener("online", resume);
    window.addEventListener("storage", changed);
    window.addEventListener("pageshow", resume);
    return () => {
      dashboardCache.clear();
      document.removeEventListener("visibilitychange", shown);
      window.removeEventListener("offline", clear);
      window.removeEventListener("pagehide", clear);
      window.removeEventListener("observatory-access-lost", clear);
      window.removeEventListener("online", resume);
      window.removeEventListener("storage", changed);
      window.removeEventListener("pageshow", resume);
    };
  }, []);
  return active && builtin === "glucose" ? (
    <BuiltinGlucosePreview />
  ) : active && id ? (
    <LauncherPreview
      key={epoch}
      id={id}
      session={epoch ? live : first}
      acceptsScope={acceptsScope}
      interactive={
        new URLSearchParams(location.hash.slice(1)).get("actions") === "1"
      }
    />
  ) : (
    <p role="status">{reason}</p>
  );
}
createRoot(document.getElementById("root")!).render(<Card />);
