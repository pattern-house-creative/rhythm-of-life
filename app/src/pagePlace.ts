import { forgetHandedFocus } from "./dashboardFocus";
import { instance } from "./instance";
import { keptValue } from "./kept";

// Where the person was in an open dashboard (docs/dev/screens.md 10.9, "Place"), for the launcher's reader alone: when
// Android threw an open page away, the launcher opens it again with a mark (launcherNavigation.ts, launcherReturns), and
// only then is the place put back. Kept on this device per dashboard, beside what the page keeps (kept.ts) and apart from
// it, so neither overwrites the other: how far the page's document was scrolled (PageFrame and its bridge), how far the
// column of a dashboard arranged with Home's parts was (useColumnPlace.ts), and the small value the page itself gave for
// its place (rhythm.place). None of the page's words but what is in that value, and nothing of it is sent to the engine.
// It is one login's: signing out, someone else signing in, another login's read scope and lost access forget every one.
const prefix = "rhythm-of-life.place.";
// Whose places these are: the app server's tag for this login (instance.ts, readScope), which a new login changes.
const ownerKey = "rhythm-of-life.place-of";
const furthest = 10_000_000;

export interface Place {
  top: number;
  column: number;
  page: unknown;
}

// Whether this document is the launcher's reader; the dashboard it was brought back to, until its page has drawn; and
// whether access was lost since a page last opened here, after which nothing more is kept (a page on its way out may
// still say where it was).
let reader = false;
let back: string | null = null;
let lost = false;

// The launcher's reader as its document starts (launcherPage.tsx): the dashboard it opens, and whether the address has
// the launcher's return mark. From then on this document keeps places, and forgets them when access is lost.
export function keepPlaces(id: string, returning: boolean) {
  if (!reader)
    for (const event of ["observatory-access-lost", "rhythm:reader-denied"])
      window.addEventListener(event, losePlaces);
  reader = true;
  back = returning ? id : null;
}
export const placesKept = () => reader;
// How far the arranged column of the dashboard this document was brought back to was scrolled; 0 for any other.
export function columnToReturnTo(id: string) {
  const { column } = savedPlace(id);
  return reader && back === id ? column : 0;
}
// A dashboard's frame is about to hand its page the first data: where to go back to, on a marked return that no focus
// asked for now overrides (dashboardFocus.ts), or null when it opens afresh, which forgets where it was left before.
export function openPlace(id: string, focused: boolean): Place | null {
  if (!reader) return null;
  lost = false;
  const place = savedPlace(id);
  if (back === id && !focused) return place;
  forgetPlace(id);
  return null;
}
// Its page has drawn: whatever is opened here next, this dashboard again included, is opened afresh.
export function arrived(id: string) {
  if (back === id) back = null;
}

const distance = (n: unknown) =>
  typeof n === "number" && Number.isFinite(n)
    ? Math.min(furthest, Math.max(0, Math.round(n)))
    : 0;

// Another login's places go before anything is read or kept for this one.
function ours() {
  // The household isn't read yet: whose login this is, is not known.
  if (instance().mode !== "live") return;
  const now = instance().readScope ?? "";
  if ((localStorage.getItem(ownerKey) ?? "") === now) return;
  forgetPlaces();
  if (now) localStorage.setItem(ownerKey, now);
}

// Where this dashboard was left; the start, with nothing of the page's, when nothing is kept or it no longer reads.
export function savedPlace(id: string): Place {
  const start = { top: 0, column: 0, page: null };
  try {
    ours();
    const read = JSON.parse(localStorage.getItem(prefix + id) ?? "null") as Partial<Place> | null;
    if (!read || typeof read !== "object") return start;
    return {
      top: distance(read.top),
      column: distance(read.column),
      page: keptValue(JSON.stringify(read.page ?? null)) ?? null,
    };
  } catch {
    return start;
  }
}

// Keeps one part of the place, the others as they were. The page's own comes as its JSON text, of at most 4 KB (null
// forgets it); anything else it sends is ignored.
export function savePlace(
  id: string,
  now: { top: unknown } | { column: unknown } | { page: unknown },
) {
  if (!reader || lost) return;
  const page = "page" in now ? keptValue(now.page) : undefined;
  if ("page" in now && page === undefined) return;
  if ("top" in now && typeof now.top !== "number") return;
  try {
    const was = savedPlace(id);
    const next: Place = {
      top: "top" in now ? distance(now.top) : was.top,
      column: "column" in now ? distance(now.column) : was.column,
      page: "page" in now ? page : was.page,
    };
    if (!next.top && !next.column && next.page === null)
      localStorage.removeItem(prefix + id);
    else localStorage.setItem(prefix + id, JSON.stringify(next));
  } catch {
    // Not kept: coming back starts at the top, as without storage.
  }
}

export function forgetPlace(id: string) {
  try {
    localStorage.removeItem(prefix + id);
  } catch {
    // Storage this browser doesn't let the app change holds nothing to forget.
  }
}

// Access is gone, or the login is another one: every place is forgotten, and a page on its way out leaves none after it.
export function losePlaces() {
  lost = true;
  forgetPlaces();
}

// Forgets every dashboard's place, a focus on its way to one, and the return this document was opened for.
export function forgetPlaces() {
  back = null;
  forgetHandedFocus();
  try {
    const keys = Array.from({ length: localStorage.length }, (_, i) =>
      localStorage.key(i),
    );
    for (const key of keys)
      if (key?.startsWith(prefix) || key === ownerKey)
        localStorage.removeItem(key);
  } catch {
    // As above.
  }
}
