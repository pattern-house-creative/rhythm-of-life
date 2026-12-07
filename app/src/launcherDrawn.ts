// Says once, on the document's root (`data-rhythm-drawn`), that the launcher's page shows what it was opened for: the
// dashboard's own page has drawn its first delivery, Memories its list, the sky its stars, a star its text, or the page
// has words and a button of its own to show instead. The launcher reads it with a fixed query (RestrictedWeb.kt) and takes
// its cover, or the page's last picture, away then and not before; an install whose page never says it is uncovered after a
// time limit. Read from what is on the page, so no view has to know the launcher: whatever is still opening says so with
// aria-busy, and a dashboard's frame has the class `drawn` once its page drew.
const places = ".full-screen, .explorer, .detail-backdrop";
const opening =
  '[aria-busy="true"], iframe.dashboard-frame:not(.drawn):not([hidden])';

export function drawn(page: Element) {
  if (!page.firstElementChild) return false;
  // Opening says so and nothing else; a failure there comes with Try again.
  const boot = page.querySelector("main.boot");
  if (boot) return boot.querySelector("button") !== null;
  // Home stays under the place that was opened, and its cards may still be drawing.
  const shown = page.querySelector(places) ?? page;
  return !shown.matches(opening) && !shown.querySelector(opening);
}

export function sayWhenDrawn(page: Element) {
  let asked = 0;
  const watch = new MutationObserver(() => {
    asked ||= requestAnimationFrame(() => {
      asked = 0;
      if (!drawn(page)) return;
      watch.disconnect();
      document.documentElement.setAttribute("data-rhythm-drawn", "");
    });
  });
  watch.observe(page, {
    subtree: true,
    childList: true,
    attributeFilter: ["aria-busy", "class", "hidden"],
  });
}
