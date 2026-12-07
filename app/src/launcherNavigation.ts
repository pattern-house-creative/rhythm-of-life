// What the launcher asks its page to open, as the address says it (launcher.html#rhythm-launcher=<kind>:<id>): a saved
// dashboard, a star, a built-in reader, or one of the app's own places (docs/dev/screens.md, "One place per thing on a
// phone"): Memories, the sky, or Search, which is the sky with its search field ready to type. launcher-companion.json's
// `places` names the places this install opens, so a launcher asks only for those.
export const launcherPlaces = ["memories", "sky", "search"] as const;
export type LauncherPlace = (typeof launcherPlaces)[number];
export type LauncherTarget =
  | { kind: "dashboard" | "star" | "builtin"; id: string }
  | { kind: "place"; id: LauncherPlace };

export function launcherTarget(hash: string): LauncherTarget | null {
  // A mark of the launcher's after the id ("&return=1") leaves which built-in reader or place it is.
  if (/^#rhythm-launcher=builtin:glucose(?:&[^#]*)?$/.test(hash))
    return { kind: "builtin", id: "glucose" };
  const at = /^#rhythm-launcher=place:([a-z]+)(?:&[^#]*)?$/.exec(hash)?.[1];
  const place = launcherPlaces.find((p) => p === at);
  if (place) return { kind: "place", id: place };
  const match = /^#rhythm-launcher=(dashboard|star):(.{1,3000})$/.exec(hash);
  if (!match) return null;
  try {
    const id = decodeURIComponent(match[2].replace(returnMark, ""));
    // eslint-disable-next-line no-control-regex -- Reject control characters in decoded navigation targets.
    return id.length > 0 && id.length <= 1000 && !/[\u0000-\u001f]/.test(id)
      ? { kind: match[1] as "dashboard" | "star", id }
      : null;
  } catch {
    return null;
  }
}

// The launcher's mark after the percent-encoded id, `&return=1`: this address brings back a page that was open and had
// to load again (Android ended it), so its place is put back (pagePlace.ts). An address without it opens afresh. An id's
// own "&" is percent-encoded, so the mark is never part of one. launcher-companion.json's `returns` says this install
// reads it; an install before it would take the mark for part of the id, so a launcher sends it only then.
const returnMark = /&return=1$/;
export const launcherReturns = (hash: string) =>
  hash.startsWith("#rhythm-launcher=") && returnMark.test(hash);
