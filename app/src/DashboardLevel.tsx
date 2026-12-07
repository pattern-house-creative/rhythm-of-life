import { useId, useState } from "react";
import type { DashboardSummary } from "./dashboards";
import { personName } from "./instance";
import { levelSentence, levelWord } from "./levelWords";

// Where a dashboard lives and who reads it, with memory scopes on only (docs/dev/family-accounts.md section 7):
// Private (its owner's alone), Household (everyone at home), or Shared with guests (a guest link reads it too). An
// engine with scopes off sends no level, and none of this shows.
type Levelled = Pick<
  DashboardSummary,
  "version" | "level" | "owner" | "household" | "moved" | "readAs" | "privateMove"
>;

// The badge beside a dashboard's version: its level in a word.
export function LevelBadge({ dashboard }: { dashboard: Levelled }) {
  if (!dashboard.level) return null;
  return (
    <span
      className={`level-badge ${dashboard.level}`}
      title={levelSentence(dashboard)}
    >
      {levelWord(dashboard.level)}
    </span>
  );
}

// The level steps in the dashboard's settings: Share with Household of the version open (a newer one waits for its
// owner's confirm, which shares it the same way), and Make private, which takes a shared one back or moves a Household
// one into the person's own Private once they confirm it. The engine decides who may (only its owner shares; only the
// one who made a Household dashboard, or anyone when nobody did, makes it private) and says why not, fit to show.
export function LevelSheet({
  dashboard,
  step,
  disabled,
}: {
  dashboard: Levelled;
  // Absent: the host takes no steps (the demo).
  step?: (to: "household" | "private", version?: number) => Promise<void>;
  disabled: boolean;
}) {
  const sentenceId = useId();
  const [confirming, setConfirming] = useState(false);
  if (!dashboard.level) return null;
  const through = dashboard.readAs === "owner";
  const owner = dashboard.owner ? personName(dashboard.owner) : null;
  const shared = dashboard.household;
  const waiting = shared?.waiting ?? null;
  // Share with Household: a person's Private dashboard not shared yet, or the newest once it waits.
  const canShare = !through && !!owner && !shared;
  const canConfirm = !through && waiting !== null;
  // Make private: one shared with the Household is taken back; a Household one is moved, once confirmed.
  const canTakeBack = !through && !!shared;
  const move = dashboard.privateMove;
  const busy = disabled || !step;
  return (
    <section className="dashboard-edit-sheet level-sheet" aria-label="Who reads it">
      <p className="level-line">
        <LevelBadge dashboard={dashboard} />
      </p>
      <p id={sentenceId} className="edit-scope">
        {levelSentence(dashboard)}
        {dashboard.moved &&
          ` Made ${personName(dashboard.moved.by)}'s from the Household's ${new Date(dashboard.moved.at).toLocaleDateString()}.`}
      </p>
      {canShare && (
        <>
          <button
            type="button"
            className="dashboard-level-step"
            aria-describedby={sentenceId}
            disabled={busy}
            onClick={() => void step?.("household", dashboard.version)}
          >
            Share version {dashboard.version} with Household
          </button>
          <p className="edit-scope">
            Everyone at home reads this version, as {owner} reads it. A newer
            version waits for {owner}’s confirm before they see it.
          </p>
        </>
      )}
      {canConfirm &&
        (dashboard.version === waiting ? (
          <>
            <button
              type="button"
              className="dashboard-level-step"
              disabled={busy}
              onClick={() => void step?.("household", waiting)}
            >
              Share version {waiting} with Household
            </button>
            <p className="edit-scope">
              The Household still reads version {shared!.version} until you
              share this one.
            </p>
          </>
        ) : (
          <p className="edit-scope">
            Version {waiting} waits for your confirm: open it to share it with
            the Household.
          </p>
        ))}
      {canTakeBack && (
        <button
          type="button"
          className="dashboard-level-step"
          disabled={busy}
          onClick={() => void step?.("private")}
        >
          Make private
        </button>
      )}
      {move &&
        (confirming ? (
          <div className="level-confirm" role="group" aria-label="Make private">
            <p className="edit-scope">
              Move it into your Private? Other household members stop seeing it at their next read.
              {move.notice && " They are told for 14 days who moved it and what it was called."}
              {" "}{move.endingGuestShares === 0 ? "No guest shares will end." :
                move.endingGuestShares === 1 ? "1 guest share will end." : `${move.endingGuestShares} guest shares will end.`}
            </p>
            <button
              type="button"
              className="dashboard-level-step"
              disabled={busy}
              onClick={() => {
                setConfirming(false);
                void step?.("private");
              }}
            >
              Make private
            </button>
            <button
              type="button"
              className="dashboard-level-cancel"
              onClick={() => setConfirming(false)}
            >
              Cancel
            </button>
          </div>
        ) : (
          <button
            type="button"
            className="dashboard-level-step"
            disabled={busy}
            onClick={() => setConfirming(true)}
          >
            Make private…
          </button>
        ))}
    </section>
  );
}
