// Where a person is in the app beyond Home, as the address says it (docs/dev/screens.md, "Settings and Dashboards"):
// Settings, with one of its sections open or its overview, and Dashboards, with one dashboard open or the list. Each
// is a path of its own after `#/`, so a link, a reload or a tab the browser discarded and opened again lands in the
// same place, and Back steps out of it. The address holds only these names and a dashboard's id, never a star, a
// search or anything typed, so it says nothing private (a dashboard's id is an opaque uuid, as the launcher's is).

export const sections = [
  "sources",
  "connections",
  "home",
  "display",
  "models",
  "device",
] as const;
export type Section = (typeof sections)[number];

export type Place =
  | { kind: "settings"; section: Section | null }
  | { kind: "dashboards"; dashboard: string | null };

const uuid =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

// The place an address names, or null for Home (and for anything else, the launcher's own entry included).
export function placeOf(hash: string): Place | null {
  const path = /^#\/([a-z]+)(?:\/([0-9a-z-]+))?\/?$/i.exec(hash);
  if (!path) return null;
  const [, kind, part] = path;
  if (kind === "settings") {
    if (part === undefined) return { kind: "settings", section: null };
    const section = sections.find((s) => s === part);
    return section ? { kind: "settings", section } : null;
  }
  if (kind === "dashboards") {
    if (part === undefined) return { kind: "dashboards", dashboard: null };
    return uuid.test(part)
      ? { kind: "dashboards", dashboard: part.toLowerCase() }
      : null;
  }
  return null;
}

// The address of a place: its hash, or "" for Home.
export function placeHash(place: Place | null): string {
  if (!place) return "";
  if (place.kind === "settings")
    return place.section ? `#/settings/${place.section}` : "#/settings";
  return place.dashboard ? `#/dashboards/${place.dashboard}` : "#/dashboards";
}

// The place one step out: a dashboard back to the list, a section back to Settings' overview, either list to Home.
export function outOf(place: Place): Place | null {
  if (place.kind === "settings")
    return place.section ? { kind: "settings", section: null } : null;
  return place.dashboard ? { kind: "dashboards", dashboard: null } : null;
}

// The places a place stands on, outermost first, itself last: each is one entry in the browser's history.
export function placeLayers(place: Place | null): Place[] {
  const layers: Place[] = [];
  for (let p: Place | null = place; p; p = outOf(p)) layers.unshift(p);
  return layers;
}

// Each entry remembers its chain of application routes so Back and Forward also work
// after reloading a section, and an outside link still has a route back to Home.
export function placesAtAddress(): Place[] {
  const current = placeOf(location.hash);
  if (!current) return [];
  const saved: unknown = history.state?.rhythmTrail;
  if (Array.isArray(saved) && saved.at(-1) === location.hash && saved.length <= 100) {
    const places = saved.map(value => typeof value === "string" ? placeOf(value) : null);
    if (places.every((p): p is Place => p !== null)) return places;
  }
  return placeLayers(current);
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
  return { view, card, insight, full: id(screen?.full) };
}
