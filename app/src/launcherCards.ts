import { useEffect, useState } from "react";
import { forgetHandedFocus, handFocus, receiveFocus } from "./dashboardFocus";

// The launcher gives each open dashboard a card of its own in Android's Recents (docs/dev/screens.md, the launcher's
// reader). A page of the app there that leads to another dashboard, or to a star, asks the launcher for that card, and
// stays as it is itself. It asks with an address: the launcher takes it when a tap asked for it, and never loads it
// (RestrictedWeb.kt). A launcher from before this doesn't say `cards=1` in its address, and everything opens in the same
// card there, as it always did.
export const opensCards = () =>
  new URLSearchParams(window.location.search).get("cards") === "1";

const handed = "rhythm-focus-handed";

export function askCard(kind: "dashboard" | "star", id: string) {
  // What the page named to open at goes with it: another card is another document.
  if (kind === "dashboard") handFocus(id);
  else forgetHandedFocus();
  // The dashboard shown here takes it itself.
  window.dispatchEvent(new Event(handed));
  window.open(
    `/launcher.html?open=1#rhythm-launcher=${kind}:${encodeURIComponent(id)}`,
    "_self",
  );
}

// Whether the tap still counts, so that the launcher opens a card for it: not after a read that took seconds.
export const stillTapped = () => navigator.userActivation?.isActive ?? true;

// The focus another card handed this dashboard (dashboardFocus.ts), taken as it opens and each time it comes to the front:
// a count for its frame's `focusAsk`, which goes up with each one.
export function useHandedFocus(dashboard: string | null): number {
  const [asked, setAsked] = useState(0);
  useEffect(() => {
    if (dashboard === null) return;
    const take = () => {
      if (!document.hidden && receiveFocus(dashboard)) setAsked((n) => n + 1);
    };
    take();
    document.addEventListener("visibilitychange", take);
    window.addEventListener("storage", take);
    window.addEventListener(handed, take);
    return () => {
      document.removeEventListener("visibilitychange", take);
      window.removeEventListener("storage", take);
      window.removeEventListener(handed, take);
    };
  }, [dashboard]);
  return asked;
}
