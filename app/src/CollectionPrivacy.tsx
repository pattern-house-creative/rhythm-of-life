import { useState } from "react";
import type { CollectionPrivacyPreview, MemoryProject } from "./memories";
import type { MemoryTools } from "./memoryScreen";

export function CollectionPrivacy({
  project,
  tools,
  refresh,
}: {
  project: MemoryProject;
  tools: MemoryTools;
  refresh: () => Promise<void>;
}) {
  const [plan, setPlan] = useState<CollectionPrivacyPreview | null>(null);
  const [selected, setSelected] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const taking = project.scope === "shared";
  const scope = taking ? "private" : "shared";

  async function preview() {
    setBusy(true);
    setSelected([]);
    try {
      const reply = await tools.call<CollectionPrivacyPreview>({
        op: "project_privacy_preview",
        id: project.id,
        scope,
      });
      setPlan(reply?.id === project.id && reply.scope === scope ? reply : null);
    } finally {
      setBusy(false);
    }
  }

  async function confirm() {
    if (!plan) return;
    setBusy(true);
    try {
      const reply = await tools.call({
        op: "project_privacy_confirm",
        id: plan.id,
        scope,
        basis: plan.basis,
        selected,
      });
      setPlan(null);
      setSelected([]);
      if (reply) {
        tools.saved();
        tools.say({
          text: taking
            ? "Collection moved to Private."
            : "Collection shared with the Household.",
        });
      }
      await refresh();
    } finally {
      setBusy(false);
    }
  }

  if (!plan)
    return (
      <button disabled={busy} onClick={() => void preview()}>
        {taking ? "Preview move to Private" : "Preview sharing with Household"}
      </button>
    );

  const missingClaim =
    taking &&
    plan.items.some((i) => i.claim && (!i.id || !selected.includes(i.id)));
  return (
    <section className="memory-edit" aria-label="Collection visibility">
      <h3>
        {taking ? "Make private" : "Share with Household"} · {plan.name}
      </h3>
      <p>
        {taking
          ? "All direct items below move together. Claim each ownerless item to record its ownership. Other adults can see its title for 14 days."
          : "The household will see the collection name and the items you check. Its private description and aliases stay private. Unchecked items stay in your private memories."}
      </p>
      <ul className="memory-list">
        {plan.items.map((item, index) => {
          const id = item.id;
          const title = item.title ?? "Unavailable item";
          return (
            <li key={id ?? index}>
              {id && !item.reason && (!taking || item.claim) ? (
                <label>
                  <input
                    type="checkbox"
                    disabled={busy}
                    checked={selected.includes(id)}
                    onChange={(event) =>
                      setSelected(
                        event.target.checked
                          ? [...selected, id]
                          : selected.filter((s) => s !== id),
                      )
                    }
                  />
                  {taking ? "Claim" : "Share"} {title}
                </label>
              ) : (
                title
              )}
              {item.reason && (
                <span className="memory-hint"> {item.reason}</span>
              )}
            </li>
          );
        })}
      </ul>
      {plan.blockers.map((b) => (
        <p key={b}>{b}</p>
      ))}
      <div className="memory-row">
        <button disabled={busy} onClick={() => setPlan(null)}>
          Cancel
        </button>
        <button
          disabled={busy || plan.blockers.length > 0 || missingClaim}
          onClick={() => void confirm()}
        >
          {taking
            ? "Confirm move to Private"
            : selected.length
              ? `Share collection and ${selected.length} selected`
              : "Share collection name only"}
        </button>
      </div>
    </section>
  );
}
