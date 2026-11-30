import { createRoot } from "react-dom/client";
import { useEffect, useState } from "react";
import LauncherPreview from "./LauncherPreview";
import BuiltinGlucosePreview from "./BuiltinGlucosePreview";
import { createApiSession } from "./apiClient";
import { loadInstance } from "./instance";
import { dashboardCache } from "./dashboardCache";
import { earlyDashboardReads } from "./earlyDashboardReads";
import "./index.css";
import "./launcherCard.css";

const id = new URLSearchParams(location.hash.slice(1)).get("dashboard");
const builtin = new URLSearchParams(location.hash.slice(1)).get("builtin");
// The card's version and preview data are asked for now, beside the household's settings below, instead of after
// them and one after the other (earlyDashboardReads.ts).
const session =
  id && builtin !== "glucose"
    ? earlyDashboardReads(createApiSession(false), id, true).session
    : createApiSession(false);
// eslint-disable-next-line react/only-export-components -- This standalone entry mounts its own React root.
function Card() {
  const [active, setActive] = useState(navigator.onLine);
  useEffect(() => {
    const clear = () => {
      dashboardCache.clear();
      setActive(false);
    };
    const resume = () => setActive(navigator.onLine);
    window.addEventListener("offline", clear);
    window.addEventListener("pagehide", clear);
    window.addEventListener("observatory-access-lost", clear);
    window.addEventListener("online", resume);
    return () => {
      clear();
      window.removeEventListener("offline", clear);
      window.removeEventListener("pagehide", clear);
      window.removeEventListener("observatory-access-lost", clear);
      window.removeEventListener("online", resume);
    };
  }, []);
  return active && builtin === "glucose" ? (
    <BuiltinGlucosePreview />
  ) : active && id ? (
    <LauncherPreview id={id} session={session} interactive={new URLSearchParams(location.hash.slice(1)).get("actions") === "1"} />
  ) : (
    <p>Dashboard unavailable</p>
  );
}
await loadInstance();
createRoot(document.getElementById("root")!).render(<Card />);
