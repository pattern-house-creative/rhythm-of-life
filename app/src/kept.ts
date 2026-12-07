// What a dashboard's page keeps on this device (docs/dev/screens.md 10.9, "Kept"). A page's frame has no origin of its
// own, so it has no storage: the app keeps one small plain value for it here, per dashboard in this browser's local
// storage (the launcher's web view keeps its own), as it keeps a page's tilt switch (tilt.ts). A page hands it over with
// rhythm.keep(value) and gets it back as `kept` with each delivery to its open full page (PageFrame): the Projects board's
// filters and sort. It never leaves this browser: nothing of it is sent to the engine. It is one person's: signing out,
// or someone else signing in here, forgets every one (signInState.ts).
const prefix = "rhythm-of-life.kept.";
// At most 4 KB as JSON text, in UTF-8.
export const keptBytes = 4096;

// The value a page's JSON text holds, as plain JSON; undefined for anything else (no text, too long, not JSON).
export function keptValue(text: unknown): unknown {
  if (typeof text !== "string" || text.length > keptBytes) return undefined;
  if (new TextEncoder().encode(text).length > keptBytes) return undefined;
  try {
    return JSON.parse(text) as unknown;
  } catch {
    return undefined;
  }
}

// What is kept for this dashboard, or null: nothing kept, storage out of reach, or a value that no longer reads.
export function savedKept(id: string): unknown {
  try {
    return keptValue(localStorage.getItem(prefix + id)) ?? null;
  } catch {
    return null;
  }
}

// Keeps what a page handed over (its JSON text), in place of what was kept; null forgets it; anything else is ignored.
export function saveKept(id: string, text: unknown) {
  const value = keptValue(text);
  if (value === undefined) return;
  try {
    if (value === null) localStorage.removeItem(prefix + id);
    else localStorage.setItem(prefix + id, text as string);
  } catch {
    // Not kept: the page has it for as long as it is open.
  }
}

// Forgets what every page kept here.
export function forgetKept() {
  try {
    const keys = Array.from({ length: localStorage.length }, (_, i) =>
      localStorage.key(i),
    );
    for (const key of keys)
      if (key?.startsWith(prefix)) localStorage.removeItem(key);
  } catch {
    // Storage this browser doesn't let the app change holds nothing to forget.
  }
}
