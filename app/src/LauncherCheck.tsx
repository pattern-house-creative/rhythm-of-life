import { useRef, useState } from "react";
import type { Dashboard, DashboardWriteRecord } from "./dashboards";
import type { GraphSession } from "./liveGraph";

type WriteSession = Pick<GraphSession, "dashboardWrite" | "dashboardUndo">;

// Only a marker at the head of this saved version can offer a check-off. Its name must resolve
// to a log declaration. The sandbox itself never receives a write-capable channel on Home.
export function LauncherCheck({ dashboard, session, refresh }: {
  dashboard: Dashboard;
  session: WriteSession;
  refresh: () => void;
}) {
  const marker = /^\s*(?:<meta name="rhythm-launcher-preview" content="1"\s*\/?\s*>\s*)?<meta name="rhythm-launcher-check" content="([a-z][a-z0-9_]{0,62}):([a-z][a-z0-9_-]{0,62})"\s*\/?\s*>/.exec(dashboard.html);
  const declaration = marker && dashboard.writes.find(w => w.name === marker[1] && w.kind === "log");
  const [last, setLast] = useState<DashboardWriteRecord | null>(null);
  const [notice, setNotice] = useState("");
  const [pending, setPending] = useState(false);
  const lock = useRef(false);
  if (!declaration || !marker || !session.dashboardUndo || !session.dashboardWrite) return null;
  const check = marker[2];
  async function apply(undo: boolean) {
    if (lock.current || document.hidden || (!undo && !dashboard.editsAllowed)) return;
    lock.current = true;
    setPending(true);
    try {
      const result = undo && last
        ? await session.dashboardUndo!(last.id)
        : await session.dashboardWrite!(dashboard.id, dashboard.version, declaration!.name, { check });
      if (!result.ok) { setNotice(result.reason); return; }
      setLast(undo ? null : result.write);
      setNotice((undo ? "Undone · " : "") + result.write.summary);
    } catch {
      setNotice("Result unconfirmed. Check the dashboard before retrying.");
    } finally {
      setPending(false);
      lock.current = false;
      refresh();
    }
  }
  return <div className="launcher-check">
    {last ? <button disabled={pending} onClick={() => void apply(true)}>Undo</button> :
      <button disabled={pending || !dashboard.editsAllowed} onClick={() => void apply(false)}>Check off {check.replace(/[-_]/g, " ")}</button>}
    <span role="status">{notice || (!dashboard.editsAllowed ? "Edits are off" : "")}</span>
  </div>;
}
