// Dashboards side by side (docs/dev/screens.md, "Dashboards side by side"): the rules for the panes of the Dashboards
// reader, as pure functions. Which dashboards are open and in what order is the address's (places.ts); how many fit,
// how wide each is, which one was used last and what opening or closing one does are here. Nothing here reaches the
// engine or a dashboard's saved layout: the panes are this device's own arrangement.

// At most three dashboards are open at once, side by side where they fit and as tabs where they don't.
export const maxPanes = 3;
// Two panes fit from this much reader width, three from this much, and a pane is never narrower than paneMin. Starting
// values, to tune.
export const twoPanesFrom = 900;
export const threePanesFrom = 1400;
export const paneMin = 360;
// The bar between two panes, which resizes them.
export const barWidth = 16;

// How many panes fit side by side in a reader this wide (1 when its width isn't known).
export function panesFit(width: number): number {
  if (!Number.isFinite(width) || width <= 0) return 1;
  let fit = width >= threePanesFrom ? 3 : width >= twoPanesFrom ? 2 : 1;
  while (fit > 1 && fit * paneMin + (fit - 1) * barWidth > width) fit--;
  return Math.min(fit, maxPanes);
}

// One dashboard draws as the reader always has; more draw side by side while they all fit, else as tabs.
export type PaneMode = "one" | "side" | "tabs";
export const paneMode = (count: number, fit: number): PaneMode =>
  count <= 1 ? "one" : count <= fit ? "side" : "tabs";

// Whether another dashboard can open beside: while one more still fits side by side, or, where only one fits (a
// phone), while there are fewer tabs than the most open at once.
export const canOpenBeside = (count: number, fit: number) =>
  count >= 1 && count < (fit > 1 ? Math.min(fit, maxPanes) : maxPanes);

// The panes with `id` opened just to the right of `from` (at the end when `from` isn't open). A dashboard is open in at
// most one pane, so one open already leaves them as they are, as does one more than the most.
export function openBeside(panes: string[], from: string | null, id: string): string[] {
  if (panes.includes(id) || panes.length >= maxPanes) return panes;
  const at = from === null ? -1 : panes.indexOf(from);
  return at < 0 ? [...panes, id] : [...panes.slice(0, at + 1), id, ...panes.slice(at + 1)];
}

// The panes with `from`'s dashboard replaced by `id` in its place, as a mark on its page opens another dashboard. One
// open already, in another pane, leaves them as they are: that pane shows it instead.
export function replacePane(panes: string[], from: string, id: string): string[] {
  if (panes.includes(id)) return panes;
  const at = panes.indexOf(from);
  return at < 0 ? panes : panes.map((p, i) => (i === at ? id : p));
}

export const closePane = (panes: string[], id: string) => panes.filter((p) => p !== id);

// The pane used last once the panes changed: the same one while it is still open, else the one that took its place
// (the next to its right, or the last), else the first.
export function activeAfter(before: string[], active: string | null, after: string[]): string | null {
  if (!after.length) return null;
  if (active !== null && after.includes(active)) return active;
  const at = active === null ? -1 : before.indexOf(active);
  return after[Math.min(Math.max(at, 0), after.length - 1)];
}

const valid = (widths: unknown, n: number): widths is number[] =>
  Array.isArray(widths) &&
  widths.length === n &&
  widths.every((w) => typeof w === "number" && Number.isFinite(w) && w > 0);

// Widths as shares of the reader that add up to 1; anything else is even.
export function normalize(widths: number[]): number[] {
  const n = widths.length;
  if (!n) return [];
  if (!valid(widths, n)) return Array.from({ length: n }, () => 1 / n);
  const total = widths.reduce((s, w) => s + w, 0);
  return widths.map((w) => w / total);
}

// The widths of the panes after they changed, from the widths before: a pane still open keeps its share against the
// others, a pane whose dashboard was replaced in place keeps its own, and a new pane takes an even share (1/n) with the
// rest sharing what is left as they did. Closing one gives its room to the others as they were.
export function carryWidths(before: string[], widths: number[], after: string[]): number[] {
  const n = after.length;
  if (!n) return [];
  const was = valid(widths, before.length) ? widths : before.map(() => 1 / Math.max(before.length, 1));
  const share = new Map(before.map((id, i) => [id, was[i]]));
  const raw = after.map((id, i) => {
    const kept = share.get(id);
    if (kept !== undefined) return kept;
    if (before.length === n && !after.includes(before[i])) return was[i];
    return undefined;
  });
  const fresh = raw.filter((w) => w === undefined).length;
  const kept = raw.reduce<number>((s, w) => s + (w ?? 0), 0);
  const rest = 1 - fresh / n;
  return normalize(raw.map((w) => (w === undefined ? 1 / n : kept > 0 ? (w / kept) * rest : 1 / n)));
}

// The least share a pane may have in a reader with `room` pixels for panes: paneMin of it, or an even share when there
// isn't room for paneMin each.
export const leastShare = (count: number, room: number) =>
  count < 1 ? 0 : room > 0 ? Math.min(paneMin / room, 1 / count) : 1 / count;

// The widths drawn in `room` pixels: none narrower than the least share, the room it takes coming from the wider panes
// in proportion to what they have above it.
export function fitWidths(widths: number[], room: number): number[] {
  const w = normalize(widths);
  if (w.length < 2) return w;
  const least = leastShare(w.length, room);
  const short = w.reduce((s, x) => s + Math.max(0, least - x), 0);
  if (short <= 1e-9) return w;
  const spare = w.reduce((s, x) => s + Math.max(0, x - least), 0);
  return w.map((x) => (x <= least ? least : x - ((x - least) / spare) * short));
}

// The bar after pane `bar` moved by `delta` (a share of the room, positive to the right): the two panes beside it
// trade width, neither below the least share, and the others stay as they are.
export function resizePanes(widths: number[], bar: number, delta: number, least: number): number[] {
  const w = normalize(widths);
  if (bar < 0 || bar >= w.length - 1 || !Number.isFinite(delta)) return w;
  const pair = w[bar] + w[bar + 1];
  const lo = Math.min(least, pair / 2);
  const left = Math.min(Math.max(w[bar] + delta, lo), pair - lo);
  return w.map((x, i) => (i === bar ? left : i === bar + 1 ? pair - left : x));
}

// The widths a set of panes had on this device, kept in local storage by the dashboards' ids in order (opaque uuids,
// nothing else), the twelve sets used last. Without storage they last the visit.
const widthsKey = "rhythm-of-life.pane-widths";
const keptSets = 12;
type Kept = { panes: string; widths: number[] }[];
// Once storage refused a write, the sets kept this visit.
const visit: Kept = [];
function readKept(): Kept {
  if (visit.length) return visit;
  try {
    const raw: unknown = JSON.parse(localStorage.getItem(widthsKey) ?? "[]");
    if (!Array.isArray(raw)) return [];
    return raw.filter(
      (k): k is Kept[number] =>
        !!k &&
        typeof k === "object" &&
        typeof (k as Kept[number]).panes === "string" &&
        valid((k as Kept[number]).widths, (k as Kept[number]).panes.split("+").length),
    );
  } catch {
    return [];
  }
}
export function savedWidths(panes: string[]): number[] | null {
  const key = panes.join("+");
  const kept = readKept().find((k) => k.panes === key);
  return kept ? normalize(kept.widths) : null;
}
export function saveWidths(panes: string[], widths: number[]) {
  if (panes.length < 2 || !valid(widths, panes.length)) return;
  const key = panes.join("+");
  const next = [
    { panes: key, widths: widths.map((w) => Math.round(w * 10_000) / 10_000) },
    ...readKept().filter((k) => k.panes !== key),
  ].slice(0, keptSets);
  try {
    localStorage.setItem(widthsKey, JSON.stringify(next));
  } catch {
    visit.splice(0, visit.length, ...next);
  }
}
