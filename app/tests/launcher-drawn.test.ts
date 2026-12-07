import { afterEach, beforeEach, expect, it } from "vitest";
import { drawn, sayWhenDrawn } from "../src/launcherDrawn";

// When the launcher may uncover its page (launcherDrawn.ts, read by RestrictedWeb.kt): once the page shows what it was
// opened for, never while a part of it is still opening.
let page: HTMLElement;
const said = () => document.documentElement.hasAttribute("data-rhythm-drawn");
const settled = () =>
  new Promise((done) => requestAnimationFrame(() => setTimeout(done, 0)));
beforeEach(() => {
  document.body.innerHTML = '<div id="root"></div>';
  page = document.getElementById("root")!;
});
afterEach(() => {
  document.documentElement.removeAttribute("data-rhythm-drawn");
  document.body.innerHTML = "";
});

it.each([
  ["nothing yet", "", false],
  ["the household being checked", '<main class="boot"><h1>Opening household</h1></main>', false],
  ["a failure with its button", '<main class="boot"><h1>Household unavailable</h1><button>Try again</button></main>', true],
  ["a dashboard being read", '<section class="full-screen" aria-busy="true"></section>', false],
  ["a dashboard's frame before its page drew", '<section class="full-screen"><iframe class="dashboard-frame"></iframe></section>', false],
  ["a dashboard that drew", '<section class="full-screen"><iframe class="dashboard-frame drawn"></iframe></section>', true],
  ["a dashboard whose data could not be read", '<section class="full-screen"><p>Unavailable</p><iframe class="dashboard-frame" hidden></iframe></section>', true],
  ["the sky before its stars", '<div class="explorer"><div class="graph-empty" aria-busy="true"></div></div>', false],
  ["the sky", '<div class="explorer"><div class="graph-empty"></div></div>', true],
  ["Memories before its list", '<div class="explorer memories-place"><ul aria-busy="true"></ul></div>', false],
  ["Memories", '<div class="explorer memories-place"><ul></ul></div>', true],
  ["Memories' code on its way", '<div role="status" aria-busy="true">Opening Memories…</div>', false],
  ["a place over a Home whose card still draws", '<iframe class="dashboard-frame"></iframe><div class="explorer"></div>', true],
])("%s", (_, html, shown) => {
  page.innerHTML = html;
  expect(drawn(page)).toBe(shown);
});

it("is said once, on the document's root, as soon as the page shows what it was opened for", async () => {
  sayWhenDrawn(page);
  page.innerHTML =
    '<section class="full-screen"><iframe class="dashboard-frame"></iframe></section>';
  await settled();
  expect(said()).toBe(false);
  page.querySelector("iframe")!.classList.add("drawn");
  await settled();
  expect(said()).toBe(true);
  // A later version drawing in its place takes nothing back: the launcher's cover is long gone.
  page.querySelector("iframe")!.classList.remove("drawn");
  await settled();
  expect(said()).toBe(true);
});
