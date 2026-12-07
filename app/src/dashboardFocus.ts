// A page that opens another dashboard can name one thing on it to open at (docs/dev/screens.md 10.9,
// Focus): rhythm.openStar(that dashboard's star, focus), the focus a star's id, such as a ticket's. Agent
// Team's Approve, and a crate dropped on a planet's house, open the Projects board at the ticket this way.
// The app keeps the focus here, for that dashboard, for a minute; the next frame of that dashboard to
// connect takes it, and hands it to its page with each delivery as `focus`. Nothing else reads it, it
// never leaves the app, and a page reads it only as data: the id of something it may show.
const held = new Map<string, { star: string; at: number }>();

// How long a focus waits for its dashboard to open.
export const focusMs = 60_000;

// A star's id: its provider, its kind and its own id ("memory:memory:<uuid>"), at most 200 characters.
const STAR = /^[a-z0-9][a-z0-9-]{0,40}:[a-z0-9_-]{1,40}:[A-Za-z0-9._~-]{1,160}$/;
export const isFocus = (focus: unknown): focus is string =>
  typeof focus === "string" && focus.length <= 200 && STAR.test(focus);

export function holdFocus(dashboard: string, focus: string, now = Date.now()) {
  if (isFocus(focus)) held.set(dashboard, { star: focus, at: now });
}

// In the launcher the dashboard opens in another card, which is another document (launcherCards.ts): the focus held for it
// goes there through this device's storage, and is taken out of it as it arrives. One waits at a time, as long as here.
const handedKey = "rhythm-of-life.focus";

export function handFocus(dashboard: string) {
  const f = held.get(dashboard);
  held.delete(dashboard);
  forgetHandedFocus();
  if (!f) return;
  try {
    localStorage.setItem(handedKey, JSON.stringify({ dashboard, ...f }));
  } catch {
    // Not handed: the dashboard opens where it was.
  }
}

// Holds the focus another card handed this dashboard, if there is one; says whether there was.
export function receiveFocus(dashboard: string, now = Date.now()): boolean {
  try {
    const f = JSON.parse(localStorage.getItem(handedKey) ?? "null") as {
      dashboard?: unknown;
      star?: unknown;
      at?: unknown;
    } | null;
    if (!f) return false;
    const fresh = typeof f.at === "number" && now >= f.at && now - f.at <= focusMs;
    if (fresh && f.dashboard !== dashboard) return false;
    forgetHandedFocus();
    if (!fresh || !isFocus(f.star)) return false;
    held.set(dashboard, { star: f.star, at: f.at as number });
    return true;
  } catch {
    return false;
  }
}

export function forgetHandedFocus() {
  try {
    localStorage.removeItem(handedKey);
  } catch {
    // Storage this browser doesn't let the app change holds nothing to forget.
  }
}

// The focus held for a dashboard, once: taken, it is gone.
export function takeFocus(dashboard: string, now = Date.now()): string | null {
  const f = held.get(dashboard);
  held.delete(dashboard);
  return f && now - f.at <= focusMs ? f.star : null;
}
