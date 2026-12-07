// The open ones on a phone (docs/dev/screens.md, "One place per thing on a phone"): every dashboard opened, Memories and
// the sky, each one place kept as it was left while another shows. Pure functions, like panes.ts: which are open and in
// what order, which were used last, and what opening or closing one does. Nothing here reaches the engine; the phone's
// browser keeps it for this visit, and its history entry across a reload (opaque ids only).

export const phoneRule = "(max-width: 760px), (max-height: 500px)";

// At most this many dashboards stay open on a phone; Memories and the sky are beside them and never closed for room.
export const maxOpen = 6;

// One open place: a saved dashboard by its id (a uuid), or one of the app's own.
export const ownPlaces = ["memories", "sky"] as const;
export type OwnPlace = (typeof ownPlaces)[number];
export const isOwn = (id: string): id is OwnPlace => (ownPlaces as readonly string[]).includes(id);
export const isBoard = (id: string) => !isOwn(id);

export interface OpenPlaces {
  // In the order they were opened, which using one never changes.
  order: string[];
  // The ones shown this visit, the one used longest ago first. One only named by the address or a reload is open but
  // not here: nothing of it is loaded until it is shown.
  used: string[];
}
export const nothingOpen: OpenPlaces = { order: [], used: [] };

export const boardsOf = (order: string[]) => order.filter(isBoard);

// Opens a place at the end, or shows the one open already, and marks it used last. One dashboard more than the most
// closes the one used longest ago. `home`, this phone's Home dashboard, is always open and counts for nothing.
export function openPlace(open: OpenPlaces, id: string, home: string | null = null): OpenPlaces {
  const used = [...open.used.filter((u) => u !== id), id];
  let order = open.order.includes(id) ? open.order : [...open.order, id];
  let kept = used;
  for (;;) {
    const boards = boardsOf(order).filter((b) => b !== home);
    if (boards.length <= maxOpen) return { order, used: kept };
    const age = (b: string) => kept.indexOf(b);
    // One never shown has no age yet (-1), so it goes before any that was used.
    const oldest = boards.filter((b) => b !== id).reduce((a, b) => (age(b) < age(a) ? b : a));
    order = order.filter((o) => o !== oldest);
    kept = kept.filter((u) => u !== oldest);
  }
}

// Marks one shown without opening it: this phone's Home dashboard, which is always open.
export const markUsed = (open: OpenPlaces, id: string): OpenPlaces => ({
  order: open.order,
  used: [...open.used.filter((u) => u !== id), id],
});

export const closePlace = (open: OpenPlaces, id: string): OpenPlaces =>
  open.order.includes(id) || open.used.includes(id)
    ? { order: open.order.filter((o) => o !== id), used: open.used.filter((u) => u !== id) }
    : open;

// The dashboards an address names, opened in its order beside what is open; the first of them is what it shows.
export function openAll(open: OpenPlaces, ids: string[]): OpenPlaces {
  const more = [...new Set(ids)].filter((id) => !open.order.includes(id));
  const room = Math.max(0, maxOpen - boardsOf(open.order).length);
  return more.length ? { ...open, order: [...open.order, ...more.slice(0, room)] } : open;
}

// The order the bar moves along: this phone's Home dashboard is always one of the open ones, first unless it was opened.
export const alongBar = (order: string[], home: string | null) =>
  home && !order.includes(home) ? [home, ...order] : order;

export const beside = (order: string[], id: string | null) => {
  const at = id === null ? -1 : order.indexOf(id);
  return {
    previous: at > 0 ? order[at - 1] : null,
    next: at >= 0 && at < order.length - 1 ? order[at + 1] : null,
  };
};

// What shows once `id` was closed while it showed: the one after it, else the one before it, else nothing (Home).
export const afterClosing = (order: string[], id: string) => {
  const { previous, next } = beside(order, id);
  return next ?? previous;
};

// What a history entry kept, or null: opaque ids and the app's own places only, each once.
export function keptOpen(value: unknown): string[] | null {
  if (!Array.isArray(value) || value.length > maxOpen + ownPlaces.length + 1) return null;
  const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
  return value.every((v) => typeof v === "string" && (isOwn(v) || uuid.test(v)))
    ? [...new Set(value as string[])]
    : null;
}

// What letting go of the bar does: a flick, or a slide of a third of the width, moves one place; less goes back. A
// finger moving left brings the next one in from the right.
export const slideShare = 1 / 3;
// A finger wandering less than this is still a tap.
export const slideSlop = 8;
// A flick: this fast as it lifted (px/ms), in the direction it slid, over at least this far.
export const flickSpeed = 0.35;
export const flickLeast = 24;
export function settleSlide(dx: number, speed: number, width: number): "previous" | "next" | null {
  const far = width > 0 && Math.abs(dx) >= width * slideShare;
  const flick =
    Math.abs(dx) >= flickLeast && Math.abs(speed) >= flickSpeed && Math.sign(speed) === Math.sign(dx);
  // Pulled back as it lifted: it stays.
  const back = Math.abs(speed) >= flickSpeed && Math.sign(speed) === -Math.sign(dx);
  if (!dx || back || (!far && !flick)) return null;
  return dx < 0 ? "next" : "previous";
}
// At an end the bar gives a little, less and less, and stays.
export const give = (dx: number) => Math.sign(dx) * 28 * (1 - Math.exp(-Math.abs(dx) / 90));
