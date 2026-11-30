import { useId } from "react";
import { ChevronDown } from "lucide-react";
import type { Dashboard } from "./dashboards";
import { editSummary, editTargets } from "./dashboardEditScope";

// The settings: the Allow edits switch, a sentence saying what it may change, and the exact
// permissions (each range, heading and verb) folded under View permissions, so they can be read
// before edits are turned on. The surrounding settings menu bounds and scrolls the list.
export function EditSheet({
  dashboard,
  on,
  disabled,
  onAllow,
}: {
  dashboard: Dashboard;
  on: boolean;
  disabled: boolean;
  onAllow: (on: boolean) => void;
}) {
  const summaryId = useId();
  const targets = editTargets(dashboard);
  const count = targets.reduce((n, t) => n + t.exact.length, 0);
  return (
    <section className="dashboard-edit-sheet" aria-label="Edit settings">
      <button
        type="button"
        className="dashboard-allow"
        role="switch"
        aria-checked={on}
        aria-describedby={summaryId}
        disabled={disabled}
        onClick={() => onAllow(!on)}
      >
        <span className="switch-track" aria-hidden="true">
          <span className="switch-thumb" />
        </span>
        Allow edits
      </button>
      <p id={summaryId} className="edit-scope">
        {editSummary(dashboard, on)}
      </p>
      {count > 0 && (
        <details className="edit-permissions">
          <summary>
            View permissions <span className="permission-count">({count})</span>
            <ChevronDown size={13} aria-hidden="true" />
          </summary>
          <ul aria-label="Permissions">
            {targets.map((t, i) => (
              <li key={i}>
                <b>{t.title}</b>
                <ul>
                  {t.exact.map((e) => (
                    <li key={e}>{e}</li>
                  ))}
                </ul>
              </li>
            ))}
          </ul>
        </details>
      )}
    </section>
  );
}
