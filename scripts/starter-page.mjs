// A packaged starter page as the starter saves it (engine/src/Cli/StarterWorkspace.cs, Draft), for the page tests: the
// launcher's marker first when the page has one, then the shared style (style.html), then the page. A view of Agent Team
// (agents.html, the Sky; tower.html, the Tower; planets.html, the Planets) is first put into the shared core (team-core.html)
// by the same rule as StarterWorkspace.Compose: each of the core's three slot lines ("/* view style */", "<!-- view
// picture -->", "/* view script */") becomes the view's part (the inside of its one <style>, the markup between its style
// and its script, the inside of its one <script>). It reads only the starter's own files.
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

// By path, not URL: the app's tests run it in a document whose URL is not Node's.
const folder = join(dirname(fileURLToPath(import.meta.url)), "..", "engine", "src", "Cli", "Starter");
const read = (name) => readFileSync(join(folder, name), "utf8");

// The views of Agent Team, each a page of its own built from the shared core.
export const VIEWS = ["agents", "tower", "planets"];
export const SLOTS = { style: "/* view style */", picture: "<!-- view picture -->", script: "/* view script */" };
const MARKER = /^\s*<meta\s+name="rhythm-launcher-preview"\s+content="1"\s*\/?>\s*/i;

// A view's three parts: its style, its picture's markup and its script; nothing outside them.
export function parts(view) {
  const m = /^\s*<style>\n?([\s\S]*?)\n?<\/style>\n?([\s\S]*?)\n?<script>\n?([\s\S]*?)\n?<\/script>\s*$/.exec(view);
  if (!m || /<\/?(style|script)>/.test(m[2]) || /<\/?style>/.test(m[1]) || /<\/?script>/.test(m[3]))
    throw new Error("A view is one <style>, its picture's markup, then one <script>, and nothing else.");
  return { style: m[1], picture: m[2], script: m[3] };
}

// The core with each slot line replaced by the view's part.
export function compose(core, view) {
  const p = parts(view), lines = core.split("\n");
  for (const [name, slot] of Object.entries(SLOTS)) {
    const at = lines.flatMap((l, i) => (l.trim() === slot ? [i] : []));
    if (at.length !== 1) throw new Error(`The core holds the slot ${slot} once, not ${at.length} times.`);
    lines[at[0]] = p[name];
  }
  return lines.join("\n");
}

// Match StarterWorkspace.PackCore. Only explicitly marked documentation paragraphs are omitted.
export const packCore = (core) => core.replace(/^[ \t]*\/\/ @source [^\r\n]*(?:\r?\n[ \t]*\/\/ [^\r\n]*)*/gm, "");

// The page's own text before the shared style: a view composed into the core, any other page as it is.
export const own = (name) => (VIEWS.includes(name) ? compose(packCore(read("team-core.html")), read(`${name}.html`)) : read(`${name}.html`)).replace("/* account role controls */", () => read("account-roles.js"));

// The page as saved: its marker (when it has one) first, then style.html, then the rest; `patch` changes its own text first.
export function starterPage(name, patch) {
  const page = patch ? patch(own(name)) : own(name), style = read("style.html"), marker = MARKER.exec(page);
  return marker ? marker[0].trimStart() + style + page.slice(marker[0].length) : style + page;
}

export const starterFile = read;
