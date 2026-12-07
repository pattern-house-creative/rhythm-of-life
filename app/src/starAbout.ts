import { dayIn, dayWord, viewerZone } from "./timeLabel";

// One sentence about a star, for a phone's sheet: what it is, how many it is connected to and when
// its source last changed. `kind` is the word the lists use ("Project", "Readings").
export function starAbout(
  kind: string,
  connections: number,
  changedAt: string | null | undefined,
  now = Date.now(),
) {
  const what =
    kind === "Readings"
      ? kind
      : `${/^[aeiou]/i.test(kind) ? "An" : "A"} ${kind.toLowerCase()}`;
  const links =
    connections === 0
      ? "no connections yet"
      : connections === 1
        ? "1 connection"
        : `${connections} connections`;
  const changed = changedDay(changedAt);
  if (!changed) return `${what} with ${links}.`;
  const day = dayWord(changed, dayIn(now, viewerZone()));
  return `${what} with ${links}. Last changed ${
    day === "Today" || day === "Yesterday" ? day.toLowerCase() : day
  }.`;
}

// The day on this person's clock, or the source's own day when it gave no time.
function changedDay(at: string | null | undefined) {
  const time = Date.parse(at ?? "");
  if (!at || !Number.isFinite(time)) return null;
  return at.includes("T") ? dayIn(time, viewerZone()) : at.slice(0, 10);
}
