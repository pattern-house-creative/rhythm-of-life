import type { DashboardLevel, DashboardSummary, LevelStep } from "./dashboards";
import { personName } from "./instance";

// A dashboard's level in words (docs/dev/family-accounts.md section 7), for its badge, its settings and the notice
// after a step (DashboardLevel.tsx).
type Levelled = Pick<
  DashboardSummary,
  "version" | "level" | "owner" | "household" | "moved" | "readAs"
>;

export const levelWord = (level: DashboardLevel) =>
  level === "private"
    ? "Private"
    : level === "household"
      ? "Household"
      : "Shared with guests";

// Who reads it, in one sentence.
export function levelSentence(d: Levelled): string {
  const owner = d.owner ? personName(d.owner) : null;
  if (d.readAs === "owner" && owner)
    return `${owner} shares version ${d.version} with the Household. Only ${owner} changes it; it shows what ${owner} reads for it and nothing else of theirs.`;
  const guests = d.level === "guests" ? " A guest link reads it too." : "";
  if (d.household)
    return `Shared with the Household: everyone at home reads version ${d.household.version}.${guests}`;
  if (owner) return `Private: only ${owner} reads it.${guests}`;
  return `Household: everyone at home reads it.${guests}`;
}

// What a step came to, in a sentence for the notice below the page.
export function levelDone(step: LevelStep): string {
  if (!step.ok) return step.reason;
  switch (step.level.how) {
    case "shared":
      return `Shared version ${step.level.householdVersion} with the Household.`;
    case "confirmed":
      return `The Household reads version ${step.level.householdVersion} now.`;
    case "unshared":
      return "Private again: the Household no longer reads it.";
    case "taken_back":
    case "mine":
      return "Moved into your Private: the others no longer read it.";
    default:
      return "Nothing changed: it was already so.";
  }
}
