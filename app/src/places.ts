import { maxPanes } from "./panes";
import { isOwn, maxOpen, openAll } from "./openPlaces";
import type { OpenPlaces } from "./openPlaces";

// Where a person is in the app beyond Home, as the address says it (docs/dev/screens.md, "Settings and Dashboards"):
// Settings, with one of its sections open or its overview, and Dashboards, with the list or the dashboards open in its
// panes, left to right (`#/dashboards/<id>+<id>`, "Dashboards side by side"). Each is a path of its own after `#/`, so
// a link, a reload or a tab the browser discarded and opened again lands in the same place, and Back steps out of it.
// The address holds only these names and dashboards' ids, never a star, a search or anything typed, so it says nothing
// private (a dashboard's id is an opaque uuid, as the launcher's is).
// On a phone Memories (`#/memories`) and the sky (`#/sky`) are places too, and Dashboards names every dashboard open
// there, up to six ("One place per thing on a phone"). There each of them stands on Home itself: Back goes Home.

export const sections = [
  "sources",
  "connections",
  "sharing",
  "members",
  "vault",
  "home",
  "display",
  "models",
  "device",
] as const;
export type Section = (typeof sections)[number];

// Dashboards with one open names it as `dashboard`; with more, the first is `dashboard` and the rest, left to right,
// `beside`.
export type Place =
  | { kind: "settings"; section: Section | null }
  | { kind: "memories" }
  | { kind: "sky" }
  | { kind: "dashboards"; dashboard: string | null; beside?: string[] };

const uuid =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

// The dashboards open in a place's panes, left to right: none for the list or anywhere else.
export function panesOf(place: Place | null): string[] {
  if (place?.kind !== "dashboards" || !place.dashboard) return [];
  return [place.dashboard, ...(place.beside ?? [])];
}

// Dashboards with these open, left to right: each once, at most maxPanes (or `most`, a phone's), the list when there are
// none.
export function dashboardsAt(panes: string[], most = maxPanes): Place {
  const open = [...new Set(panes)].slice(0, most);
  if (!open.length) return { kind: "dashboards", dashboard: null };
  return open.length === 1
    ? { kind: "dashboards", dashboard: open[0] }
    : { kind: "dashboards", dashboard: open[0], beside: open.slice(1) };
}

// Whether a place is one of the open ones on a phone: dashboards open, Memories or the sky.
export const isOpenPlace = (place: Place) =>
  place.kind === "memories" || place.kind === "sky" || panesOf(place).length > 0;

// What is open on a phone once it is at these places: what was open already, and every open place they name.
export function openedAt(open: OpenPlaces, places: Place[]): OpenPlaces {
  const own = places.map((p) => p.kind).filter((k) => isOwn(k) && !open.order.includes(k));
  const all = own.length ? { ...open, order: [...open.order, ...new Set(own)] } : open;
  return openAll(all, places.flatMap(panesOf));
}

// The place an address names, or null for Home (and for anything else, the launcher's own entry included). One naming
// more dashboards than open at once is the first of them: three, or on a phone six.
export function placeOf(hash: string, phone = false): Place | null {
  const path = /^#\/([a-z]+)(?:\/([0-9a-z+-]+))?\/?$/i.exec(hash);
  if (!path) return null;
  const [, kind, part] = path;
  if (kind === "settings") {
    if (part === undefined) return { kind: "settings", section: null };
    const section = sections.find((s) => s === part);
    return section ? { kind: "settings", section } : null;
  }
  if (kind === "memories" || kind === "sky") return part === undefined ? { kind } : null;
  if (kind === "dashboards") {
    if (part === undefined) return { kind: "dashboards", dashboard: null };
    const ids = part.split("+");
    return ids.every((id) => uuid.test(id))
      ? dashboardsAt(ids.map((id) => id.toLowerCase()), phone ? maxOpen : maxPanes)
      : null;
  }
  return null;
}

// The address of a place: its hash, or "" for Home.
export function placeHash(place: Place | null): string {
  if (!place) return "";
  if (place.kind === "settings")
    return place.section ? `#/settings/${place.section}` : "#/settings";
  if (place.kind !== "dashboards") return `#/${place.kind}`;
  const panes = panesOf(place);
  return panes.length ? `#/dashboards/${panes.join("+")}` : "#/dashboards";
}

// The place one step out: the last pane closed, one dashboard back to the list, a section back to Settings' overview,
// either list to Home.
export function outOf(place: Place): Place | null {
  if (place.kind === "settings")
    return place.section ? { kind: "settings", section: null } : null;
  const panes = panesOf(place);
  return panes.length ? dashboardsAt(panes.slice(0, -1)) : null;
}

// The places a place stands on, outermost first, itself last: each is one entry in the browser's history. On a phone an
// open one stands on Home.
export function placeLayers(place: Place | null, phone = false): Place[] {
  if (place && phone && isOpenPlace(place)) return [place];
  const layers: Place[] = [];
  for (let p: Place | null = place; p; p = outOf(p)) layers.unshift(p);
  return layers;
}

// Each entry remembers its chain of application routes so Back and Forward also work
// after reloading a section, and an outside link still has a route back to Home.
export function placesAtAddress(phone = false): Place[] {
  const current = placeOf(location.hash, phone);
  if (!current) return [];
  const saved: unknown = history.state?.rhythmTrail;
  if (Array.isArray(saved) && saved.at(-1) === location.hash && saved.length <= 100) {
    const places = saved.map(value => typeof value === "string" ? placeOf(value, phone) : null);
    if (places.every((p): p is Place => p !== null)) return places;
  }
  return placeLayers(current, phone);
}

// Save only the scroll offset on this browser history entry. The URL supplies the route.
export function rememberScroll(element: HTMLElement) {
  if (history.state?.rhythmPlace !== location.hash) return;
  if (history.state.scroll !== element.scrollTop)
    history.replaceState({ ...history.state, scroll: element.scrollTop }, "");
}

export function restoreScroll() {
  const view = document.querySelector<HTMLElement>(".place-view");
  if (view) view.scrollTop = history.state?.rhythmPlace === location.hash ? Number(history.state.scroll) || 0 : 0;
}

// A genuine reload can restore named views and opaque dashboard ids. Free text, document
// identifiers and the contents of frames or forms never enter the history entry.
export type RestoredView = "ambient" | "explore" | "glucose" | "recovery" | "training" | "changed" | "dashboard" | "insight";
export function screenAtEntry() {
  const state = history.state;
  const screen = state?.rhythmPlace === location.hash && state.rhythmLayer ? state.rhythmScreen : null;
  const id = (value: unknown) => typeof value === "string" && uuid.test(value) ? value : null;
  const card = id(screen?.card);
  const insight = id(screen?.insight);
  const view: RestoredView = screen && (["explore", "glucose", "recovery", "training", "changed"].includes(screen.view)
    || (screen.view === "dashboard" && card) || (screen.view === "insight" && insight)) ? screen.view : "ambient";
  // The pane used last in Dashboards (on a phone, the one that was showing), and whether a phone's list was unfolded.
  return { view, card, insight, full: id(screen?.full), pane: id(screen?.pane), list: screen?.list === true };
}
