// Agent Team's Planets (docs/dev/agent-team.md, the Planets), a view of the shared core, run in the small test document on
// made-up feed sets: your system first, every project with agents a little ball planet (amber where one needs you) and
// Sol on its station; a planet flown to, shown whole, each robot in the place its state gives it; a crowded planet's +N;
// play that sends nothing; the real actions, the core's own with their Undo, and a crate on the house opening the Projects
// board at its ticket; a real change playing its own move; and the view resting while unseen. Every project, session and
// ticket is made up.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";

import { buttons, load } from "./starter-dom.mjs";
import { own, starterFile } from "./starter-page.mjs";

const fixture = (name) => JSON.parse(readFileSync(new URL(`../engine/tests/fixtures/${name}`, import.meta.url), "utf8"));
const NOW = Date.now(), iso = (ms) => new Date(ms).toISOString(), LATER = iso(NOW + 2 * 3600000);
const PLANETS = { view: "planets", label: "Planets", id: "abababab-0000-4000-8000-000000000003", graphId: "rhythm:dashboard:abababab-0000-4000-8000-000000000003", title: "Agents · Planets" };

// The engine's own team feeds (the fixture), each usage limit still ahead, the Planets installed too.
function teamFeeds() {
  const feeds = fixture("team-feed-v16.json").feeds;
  for (const t of feeds.team.models.targets) if (t.limit) t.limit.until = LATER;
  for (const l of feeds.team.models.limits) l.until = LATER;
  for (const m of feeds.sessions.models || []) if (m.limitedUntil) m.limitedUntil = LATER;
  feeds.team.views.push(structuredClone(PLANETS));
  return feeds;
}

// When the sleeper wakes: ahead of the moment its feeds are made, and on that same local day, since the page shows a wake
// time on another day as its weekday. Two hours on, or near local midnight halfway to it, so the test passes at any hour.
function wakeToday() {
  const now = Date.now(), midnight = new Date(now).setHours(24, 0, 0, 0);
  return iso(now + Math.min(2 * 3600000, (midnight - now) / 2));
}

// A made-up planet, demo-shop, with a robot in every state: working by ticket type (a feature, a bug, a task, research),
// asking, at a usage limit, stopped, stuck, free and outside T3; its project lead; a crate waiting; the orchestrator.
const ID = (n) => `00000000-0000-4000-8000-${String(n).padStart(12, "0")}`;
function planetFeeds({ crowd = 0 } = {}) {
  const feeds = teamFeeds(), t = feeds.team, connection = feeds.sessions.sessions[0].connection;
  const sol = feeds.sessions.sessions.find((x) => x.dispatch?.role === "orchestrator");
  const ctl = (o = {}) => ({ steer: { ok: true, reason: null, delivery: "steer" }, interrupt: { ok: true, reason: null, run: "run-1" }, model: { ok: true, reason: null },
    archive: { ok: true, reason: null, ends: [] }, fresh: { ok: true, reason: null }, ...o });
  const work = [], sessions = [sol];
  const ticket = (n, type, title, tags = []) => { work.push({ id: ID(n), graphId: `memory:memory:${ID(n)}`, preview: title, project: { slug: "demo-shop" }, tags, work: { type, state: "active" } }); return { id: ID(n), graphId: `memory:memory:${ID(n)}`, state: "active" }; };
  let i = 0;
  const session = (thread, o) => sessions.push({ connection, thread, title: `DEMO ${thread}`, project: { id: "p", collection: "demo-shop" }, status: "running", provider: "claudeAgent", model: "model-demo",
    createdAt: iso(NOW - 3600000 + ++i * 1000), updatedAt: iso(NOW), runStartedAt: iso(NOW - 600000), limit: null, pendingRequests: 0, backgroundTasks: 0, children: [], createdBy: "agent",
    dispatch: { role: "worker" }, work: [], controls: ctl(), link: `https://app.t3.codes/threads/env/${thread}`, ...o });
  session("t-lead", { dispatch: { role: "lead", projectLead: true }, work: [ticket(1, "feature", "DEMO: lead the shop")], controls: ctl({ archive: { ok: false, reason: "It leads the shop." } }) });
  session("t-build", { work: [ticket(2, "feature", "DEMO: a checkout button")] });
  session("t-fix", { work: [ticket(3, "bug", "DEMO: e-mails bounce")] });
  session("t-grow", { work: [ticket(4, "task", "DEMO: tidy old photos")] });
  session("t-look", { work: [ticket(5, "improvement", "DEMO: which search tool", ["research"])] });
  session("t-ask", { status: "waiting", pendingRequests: 1, work: [ticket(6, "feature", "DEMO: gift cards")] });
  session("t-limit", { status: "failed", limit: { until: wakeToday(), untilText: "later" }, work: [ticket(7, "bug", "DEMO: a slow cart")] });
  session("t-stop", { status: "interrupted", runStartedAt: null, work: [ticket(8, "task", "DEMO: old coupons")], controls: ctl({ interrupt: { ok: false, reason: "Nothing is running in this session." }, archive: { ok: true, ends: ["its claim"], warning: "It holds a ticket." } }) });
  session("t-stuck", { status: "failed", work: [ticket(9, "feature", "DEMO: a wish list")] });
  session("t-free", { status: "completed", runStartedAt: null, controls: ctl({ interrupt: { ok: false, reason: "Nothing is running in this session." } }) });
  for (let n = 0; n < crowd; n++) session(`t-crowd-${n}`, { work: [ticket(100 + n, ["feature", "bug", "task"][n % 3], `DEMO: crowd ticket ${n}`)] });
  feeds.sessions.sessions = sessions;
  feeds.work.memories = work;
  t.projects = [{ ...t.projects[0], slug: "demo-shop", name: "demo-shop" }];
  t.leadership = [{ project: "demo-shop", leads: [{ id: ID(900), thread: "t-lead", title: "DEMO shop lead", projectLead: true, reportsTo: null, state: "running", held: false, heldWhy: null,
    waitingUntil: null, asksOwner: false, asksOwnerSince: null, ticket: { work: ID(1), graphId: `memory:memory:${ID(1)}`, title: "DEMO: lead the shop" }, tickets: 1, target: "alpha" }], escalations: [], waiting: [] }];
  t.decisions = [];
  t.questions = [{ connection, thread: "t-ask", request: "req-ask", role: "worker", title: "DEMO t-ask", project: "demo-shop", work: ID(6), graphId: `memory:memory:${ID(6)}`, since: iso(NOW - 120000), link: null,
    items: [{ header: "Ship", question: "Ship the gift cards today, or wait for one more check?", options: [{ label: "Ship it today", description: "" }, { label: "One more check", description: "" }], multiSelect: false, allowsText: false }],
    answerable: true, reason: null, ticketsBehind: null }];
  t.ready = [{ work: ID(50), graphId: `memory:memory:${ID(50)}`, revision: 1, title: "DEMO: a returns page", project: "demo-shop" }];
  t.outside = [];
  t.outsideLanes = [{ branch: "demo-visit", project: "demo-shop", openedAt: iso(NOW - 600000), tickets: [{ work: ID(60), graphId: `memory:memory:${ID(60)}`, title: "DEMO: a visitor's fix", state: "active", check: null, claimedUntil: LATER }],
    claims: [{ work: ID(60), label: "Outside/demo - demo-agent", session: "DEMO desk", agent: "demo-agent", hooked: true, until: LATER }], receipts: 1, lastReceiptAt: iso(NOW - 300000), ranOut: [] }];
  return feeds;
}

const S = (page) => page.window.__rhythmTeam.planets;
const k = (page, key) => page.$$("[data-k]").find((e) => e.getAttribute("data-k") === key);
const svgOf = (page) => page.$("#plStage");
// The pointer, as a finger gives it: a press, moves, a release, each at a time of its own, heard by the scene.
const point = (page, type, target, x, y, t) => svgOf(page).dispatch(type, { target, clientX: x, clientY: y, pointerId: 1, isPrimary: true, timeStamp: t });
async function tapOn(page, el, x = 100, y = 100) { point(page, "pointerdown", el, x, y, 0); point(page, "pointerup", el, x, y, 10); await page.settle(); }
async function dragTo(page, el, [x0, y0], [x1, y1], { fling = false } = {}) {
  point(page, "pointerdown", el, x0, y0, 0);
  point(page, "pointermove", el, (x0 + x1) / 2, (y0 + y1) / 2, 200);
  point(page, "pointermove", el, x1, y1, 400);
  point(page, "pointerup", el, x1, y1, fling ? 420 : 900);
  await page.settle();
}
// The Planets on its feeds, flown to demo-shop.
async function planet(options = {}, feeds = planetFeeds()) {
  const page = load("planets", { width: 390, ...options });
  await page.data(feeds, { dashboard: { id: PLANETS.id, version: 1, title: PLANETS.title } });
  await tapOn(page, k(page, "planet:demo-shop"));
  return { page, feeds };
}
const click = (root, label) => { const b = buttons(root, label)[0]; assert.ok(b, `a button "${label}"`); assert.equal(b.disabled, false, `"${label}" is enabled`); b.click(); return b; };

test("a robot waiting on a key card: it waits for you, and its card names the card with Open in T3 and nothing to answer it with", async () => {
  const feeds = planetFeeds(), t = feeds.team, build = feeds.sessions.sessions.find((x) => x.thread === "t-build");
  t.cards = [{ connection: build.connection, thread: "t-build", card: "0f1e2d3c4b5a6978", role: "worker", title: "DEMO: a checkout button", project: "demo-shop",
    work: ID(2), graphId: `memory:memory:${ID(2)}`, since: iso(NOW - 60000), link: build.link, label: "DEMO payment key", ticketsBehind: null }];
  const { page } = await planet({}, feeds);
  assert.equal(S(page).at("t-build").st, "wait");
  await tapOn(page, k(page, "bot:t-build"));
  assert.match(page.words(page.$("#plCard")), /A key card waits in T3: DEMO payment key\. Fill it in T3: a key goes nowhere else\./);
  assert.equal(buttons(page.$("#plCard"), "Answer it").length, 0);
  click(page.$("#plCard"), "Open in T3 ↗");
  assert.deepEqual(page.opened.at(-1), ["link", build.link]);
  assert.equal(page.writes.length, 0);
});

test("it opens on your system: every project with agents a planet, amber where one needs you, Sol on its station; one tap flies to a planet, shown whole, its level listing every robot", async () => {
  const page = load("planets", { width: 390 });
  const feeds = planetFeeds();
  await page.data(feeds);
  assert.equal(page.$("#tabPic").textContent, "Planets");
  assert.equal(S(page).view(), "system");
  // demo-shop needs you (a question, a Ready ticket): amber, and said so.
  const shop = k(page, "planet:demo-shop");
  assert.match(shop.getAttribute("aria-label"), /^demo-shop: .*1 asks you.*1 crate waits, needs you$/);
  assert.ok(shop.innerHTML.includes('stroke="#e0b56a"'), "its amber ring");
  assert.match(k(page, "sol").getAttribute("aria-label"), /^Sol, the orchestrator, running$/);
  assert.ok(k(page, "sol").innerHTML.includes("url(#twSun)"), "Sol is the kit's jetpack robot");
  // The fixture's own project, with agents of its own, is a planet too; a project with nothing is none.
  const fix = load("planets", { width: 390 });
  await fix.data(teamFeeds());
  assert.deepEqual(fix.$$("[data-k]").map((e) => e.getAttribute("data-k")).filter((x) => x.startsWith("planet:")), ["planet:agent-demo"]);
  // One tap flies there: the whole ball, its name and counts, and the list under the picture names every robot.
  await tapOn(page, shop);
  assert.deepEqual([S(page).view(), S(page).cur()], ["planet", "demo-shop"]);
  assert.match(page.words(page.$("#plHud")), /‹ All planets.*demo-shop.*working/);
  assert.equal(page.window.__rhythmTeam.view.level, 1);
  const list = page.words(page.$("#detail"));
  // Each by its ticket (a worker is named by its ticket), or its thread's title when it holds none.
  const titles = new Map(feeds.work.memories.map((m) => [m.id, m.preview]));
  for (const x of feeds.sessions.sessions.filter((s) => s.thread.startsWith("t-"))) {
    const words = x.work.length ? titles.get(x.work[0].id) : x.title;
    assert.ok(list.includes(words), `${x.thread}: ${words}`);
  }
  // Back: your system, and Everything below.
  await tapOn(page, k(page, "back"));
  assert.equal(S(page).view(), "system");
  assert.equal(page.window.__rhythmTeam.view.level, 0);
  assert.deepEqual([page.writes, page.opened], [[], []]);
});

test("each robot in its place: working by ticket type, asking, asleep at its limit with its wake time, stopped, stuck, free, outside T3; the lead at home", async () => {
  const { page } = await planet();
  const at = (id) => S(page).at(id);
  assert.deepEqual(["t-build", "t-fix", "t-grow", "t-look"].map((id) => [at(id).act, at(id).k]), [["shop", "build"], ["shop", "fix"], ["shop", "grow"], ["shop", "look"]]);
  assert.deepEqual([at("t-ask").act, at("t-ask").st], ["shop", "wait"]);
  assert.deepEqual([at("t-limit").act, at("t-limit").st], ["bunk", "limit"]);
  assert.deepEqual([at("t-stop").act, at("t-stop").st], ["shop", "stopped"]);
  assert.deepEqual([at("t-stuck").act, at("t-stuck").st], ["shop", "stuck"]);
  assert.equal(at("t-free").st, "free");
  assert.ok(["stand", "fish"].includes(at("t-free").act));
  assert.deepEqual([at("t-lead").act, at("t-lead").st], ["home", "run"]);
  assert.equal(at("lane:demo-shop:demo-visit").act, "visit");
  // How each looks: a hammer at work, a "?" for you, a battery and zZ asleep, a pause plaque stopped, on its back stuck, an
  // outline outside T3, the lead's cap and clipboard.
  const bot = (id) => k(page, `bot:${id}`);
  assert.ok(bot("t-build").innerHTML.includes('data-pose="hammer"'));
  assert.ok(bot("t-ask").innerHTML.includes('data-pose="wave"') && bot("t-ask").innerHTML.includes(">?</text>"));
  assert.ok(bot("t-limit").innerHTML.includes("tw-charge") && bot("t-limit").innerHTML.includes("pl-zz"));
  assert.ok(bot("t-stop").innerHTML.includes('stroke="#e08a97"'), "the pause plaque");
  assert.ok(bot("t-stuck").innerHTML.includes("rotate(-90)"), "on its back");
  assert.ok(bot("lane:demo-shop:demo-visit").innerHTML.includes("tw-outline"));
  assert.ok(bot("t-lead").innerHTML.includes('data-pose="clip"') && bot("t-lead").innerHTML.includes("#f3b768"), "the lead's cap and clipboard");
  // The sleeper's name says when it wakes; the words a screen reader hears say each state.
  const sleeper = bot("t-limit").getAttribute("aria-label").split(",")[0];
  assert.match(page.words(page.$("#plBots")), new RegExp(`${sleeper} · \\d{1,2}:\\d{2}`));
  assert.match(bot("t-limit").getAttribute("aria-label"), /asleep until \d{1,2}:\d{2}(?:\s?[AP]M)?/);
  assert.match(bot("t-stop").getAttribute("aria-label"), /, stopped$/);
  assert.match(bot("t-free").getAttribute("aria-label"), /, free$/);
  assert.match(bot("lane:demo-shop:demo-visit").getAttribute("aria-label"), /outside T3$/);
  // A robot's card says its state and ticket, and offers what the engine allows: the sleeper when it wakes.
  await tapOn(page, bot("t-limit"));
  assert.match(page.words(page.$("#plCard")), /asleep until .* wakes at \d{1,2}:\d{2}(?:\s?[AP]M)?\. Nothing is wrong\./);
  // Its names are the kit's, the same as on the Tower.
  const tower = load("tower", { width: 390 });
  await tower.data(planetFeeds());
  const towerName = (id) => tower.$$("[data-key]").find((b) => b.dataset.key === id)?.getAttribute("aria-label").split(",")[0];
  for (const id of ["t-build", "t-ask", "t-limit", "t-lead"]) assert.equal(bot(id).getAttribute("aria-label").split(",")[0], towerName(id), id);
});

test("a crowded planet keeps every robot readable: past seven workshops the rest wait at a workshop's door under +N, each named in its card and the list", async () => {
  const { page, feeds } = await planet({}, planetFeeds({ crowd: 30 }));
  const drawn = page.$$("[data-k]").filter((e) => e.getAttribute("data-k").startsWith("bot:"));
  // Never more than the places hold, and every robot the same size: the kit's at half its drawing, never smaller.
  assert.ok(drawn.length <= 22, `${drawn.length} drawn`);
  for (const b of drawn) assert.ok(b.innerHTML.includes("scale(0.5) translate(-30,-72)"), b.getAttribute("aria-label"));
  const badges = page.$$("[data-k]").filter((e) => e.getAttribute("data-k").startsWith("badge:door:"));
  assert.ok(badges.length >= 1);
  const hidden = badges.reduce((n, b) => n + +b.textContent.replace("+", ""), 0);
  // Every robot is drawn or counted under a badge: the sessions but Sol, and the visitor outside T3.
  const all = feeds.sessions.sessions.filter((x) => x.dispatch?.role !== "orchestrator").length + feeds.team.outsideLanes.length;
  assert.equal(drawn.length + hidden + (page.$$("[data-k]").filter((e) => /^badge:(home|bunk|free|visit)$/.test(e.getAttribute("data-k"))).reduce((n, b) => n + +b.textContent.replace("+", ""), 0)), all);
  // A badge's card names each robot waiting there, and each name opens that robot's card.
  await tapOn(page, badges[0]);
  const names = buttons(page.$("#plCard"), "").length + page.$("#plCard").querySelectorAll("button").length;
  assert.ok(names >= +badges[0].textContent.replace("+", ""));
  page.$("#plCard").querySelectorAll("button")[0].click();
  assert.match(page.words(page.$("#plCard")), /DEMO: crowd ticket/);
  // The list under the picture names every one of them.
  const list = page.words(page.$("#detail"));
  for (const x of feeds.sessions.sessions.filter((s) => s.thread.startsWith("t-crowd-"))) assert.ok(list.includes(`DEMO: crowd ticket ${x.thread.slice(8)}`), x.thread);
});

test("play sends nothing: the mock's set and the new reactions each play, and nothing is written or opened", async () => {
  const { page } = await planet({ motion: true });
  const at = (id) => S(page).at(id), place = (n) => S(page).place(n);
  const drop = async (id, [x, y]) => { await dragTo(page, k(page, `bot:${id}`), [at(id).x, at(id).y], [x, y]); await page.tick(4000); };
  await drop("t-free", [place("pond")[0], place("pond")[1] + 6]);
  await drop("t-free", [place("fire")[0], place("fire")[1] + 6]);
  await page.tick(6000);
  await drop("t-free", [at("t-build").x, at("t-build").y + 6]);
  await drop("t-free", [12, 486]);
  await page.tick(4000);
  const h = place("house");
  await drop("t-free", [h[0], h[1] - 56 * h[2] + 6]);
  await tapOn(page, k(page, "scn:0"));
  await page.tick(3000);
  await dragTo(page, k(page, "cloud"), [70, 74], [195, 200]);
  await page.tick(800);
  await tapOn(page, k(page, "bell"));
  // Spin it hard: everyone is dizzy.
  point(page, "pointerdown", k(page, "planet"), 120, 252, 0);
  for (let i = 1; i <= 4; i++) point(page, "pointermove", k(page, "planet"), 120 + i * 30, 252, i * 10);
  point(page, "pointerup", k(page, "planet"), 240, 252, 45);
  await page.tick(3000);
  await tapOn(page, k(page, "home"));
  await page.tick(1200);
  // The new reactions: a long press dances, three pokes tickle, a double tap plants a sapling, the chimney, the flag, a
  // workshop's clank, the bunkhouse's snore, a shooting star, the fireflies, the rocket's rumble, and Sol flying back.
  point(page, "pointerdown", k(page, "bot:t-build"), at("t-build").x, at("t-build").y, 0);
  await page.tick(700);
  point(page, "pointerup", k(page, "bot:t-build"), at("t-build").x, at("t-build").y, 700);
  for (let i = 0; i < 3; i++) await tapOn(page, k(page, "bot:t-grow"), at("t-grow").x, at("t-grow").y);
  await tapOn(page, k(page, "planet"), 200, 230);
  await tapOn(page, k(page, "planet"), 202, 231);
  await tapOn(page, k(page, "chimney"));
  await tapOn(page, k(page, "flag"));
  await tapOn(page, k(page, "bot:t-fix"));
  await tapOn(page, k(page, `st:${at("t-fix").spot.i}`));
  await tapOn(page, k(page, "hut"));
  await tapOn(page, page.$$("[data-k]").find((e) => e.getAttribute("data-k") === "sky" && e.parentNode.getAttribute("id") === "plWorld"), 30, 460);
  const hut = place("hut");
  await tapOn(page, k(page, "planet"), hut[0], hut[1] - 30);
  await tapOn(page, k(page, "rocket"));
  await page.tick(3000);
  await tapOn(page, k(page, "back"));
  await dragTo(page, k(page, "sol"), [196, 246], [100, 140]);
  await page.tick(1500);
  const played = new Set(S(page).played);
  for (const what of ["swim", "fire", "five", "space", "roof", "shake", "rain", "bell", "dizzy", "dance", "tickle", "sapling", "chimney", "flag", "clank", "snore", "star", "fireflies", "rocket", "sol"])
    assert.ok(played.has(what), `${what}: ${[...played].join(", ")}`);
  assert.deepEqual([page.writes, page.opened], [[], []], "play writes nothing and opens nothing");
});

test("the real actions: the pocket's Stop and Fresh start wait five seconds with Undo; the rocket archives with the core's Undo; a question's option answers after five seconds", async () => {
  const { page, feeds } = await planet();
  const at = (id) => S(page).at(id);
  const s = (id) => feeds.sessions.sessions.find((x) => x.thread === id);
  // The bolt onto a working robot: Stopping … with Undo, then interrupt with its run and a request id.
  const tok = (id) => { const p = id === "stop" ? [70, 474] : [196, 474]; return p; };
  const onto = (id) => [at(id).x, at(id).y - 16 * at(id).ss + 26];
  await dragTo(page, k(page, "tok:stop"), tok("stop"), onto("t-build"));
  assert.match(page.words(page.$("#toast")), /^Stopping .*'s turn\s*Undo$/);
  await page.tick(4900);
  assert.equal(page.writes.length, 0, "nothing in the five seconds");
  await page.tick(100);
  assert.deepEqual(page.writes.map((w) => [w.name, w.change.thread, w.change.run]), [["interrupt", "t-build", "run-1"]]);
  // Undo takes it back: nothing is sent.
  await dragTo(page, k(page, "tok:stop"), tok("stop"), onto("t-fix"));
  click(page.$("#toast"), "Undo");
  await page.tick(6000);
  assert.equal(page.writes.length, 1);
  // The spark onto the lead: a fresh start after five seconds; on a worker it is put back, with why.
  await dragTo(page, k(page, "tok:fresh"), tok("fresh"), onto("t-lead"));
  await page.tick(5000);
  assert.deepEqual(page.writes.map((w) => w.name), ["interrupt", "fresh"]);
  await dragTo(page, k(page, "tok:fresh"), tok("fresh"), onto("t-grow"));
  await page.tick(400);
  assert.match(page.words(page.$("#plSay")), /A fresh start is for a lead/);
  // A free robot into the rocket: archived at once, and the toast's Undo brings it back.
  const r = S(page).place("rkt");
  await dragTo(page, k(page, "bot:t-free"), [at("t-free").x, at("t-free").y], [r[0], r[1] - 24 * r[2] + 22]);
  await page.settle();
  assert.deepEqual(page.writes.at(-1).name, "archive");
  assert.deepEqual([page.writes.at(-1).change.thread, page.writes.at(-1).change.connection], ["t-free", s("t-free").connection]);
  click(page.$("#toast"), "Undo");
  await page.settle();
  assert.equal(page.writes.at(-1).change.undo, true);
  // One that holds work stays out of the rocket, and says to archive it from its Controls.
  const before = page.writes.length;
  await dragTo(page, k(page, "bot:t-stop"), [at("t-stop").x, at("t-stop").y], [r[0], r[1] - 24 * r[2] + 22]);
  assert.match(page.words(page.$("#plSay")), /holds work: archiving it ends that\. Open its Controls/);
  assert.equal(page.writes.length, before);
  // The asking robot's card: its question's options, answered after five seconds with Undo.
  await tapOn(page, k(page, "bot:t-ask"));
  click(page.$("#plCard"), "Ship it today");
  await page.tick(5000);
  assert.deepEqual(page.writes.at(-1).name, "answer");
  assert.deepEqual([page.writes.at(-1).change.thread, page.writes.at(-1).change.question, page.writes.at(-1).change.answers], ["t-ask", "req-ask", [{ choice: 0 }]]);
  // Controls: its level, under the picture, with every control the Sky gives it.
  await tapOn(page, k(page, "bot:t-build"));
  buttons(page.$("#plCard"), "Controls")[0].click();
  assert.match(page.words(page.$("#detail")), /DEMO t-build|a checkout button/);
  assert.ok(buttons(page.$("#detail"), "Send").length);
});

test("a crate dropped on the house lands, then the Projects board opens at that ticket; no Good to go is ever sent from the planet", async () => {
  const { page, feeds } = await planet();
  const h = S(page).place("house"), pad = S(page).place("pad");
  await dragTo(page, k(page, "crate:0"), [pad[0], pad[1] - 12], [h[0], h[1] - 26 * h[2] + 22]);
  await page.tick(600);
  assert.deepEqual(page.opened, [["star", feeds.team.board.graphId, feeds.team.ready[0].graphId]]);
  assert.deepEqual(page.writes, [], "Good to go is given on the board");
  // From the crate's card the same, and with no board set the card says how to set one, and the house takes no crate.
  await tapOn(page, k(page, "crate:0"));
  click(page.$("#plCard"), "Open it on the board");
  await page.tick(600);
  assert.deepEqual(page.opened.at(-1), ["star", feeds.team.board.graphId, feeds.team.ready[0].graphId]);
  // Open the ticket on the crate's card: the ticket, with the board that shows it (version 22).
  await tapOn(page, k(page, "crate:0"));
  click(page.$("#plCard"), "Open the ticket");
  assert.deepEqual(page.opened.at(-1), ["star", feeds.team.ready[0].graphId, { beside: feeds.team.board.graphId }]);
  const none = planetFeeds();
  none.team.board = null;
  const { page: bare } = await planet({}, none);
  await tapOn(bare, k(bare, "crate:0"));
  assert.match(bare.words(bare.$("#plCard")), /no board is set: rhythm dispatch configure --board <id>/);
  const bh = S(bare).place("house"), bp = S(bare).place("pad");
  await dragTo(bare, k(bare, "crate:0"), [bp[0], bp[1] - 12], [bh[0], bh[1] - 26 * bh[2] + 22]);
  await bare.tick(600);
  assert.deepEqual([bare.opened, bare.writes], [[], []]);
});

test("with edits off the pocket is drawn but takes nothing, the card's controls are drawn unused, and nothing is sent", async () => {
  const page = load("planets", { width: 390 });
  await page.data(planetFeeds(), { edits: false });
  await tapOn(page, k(page, "planet:demo-shop"));
  assert.match(k(page, "tok:stop").getAttribute("aria-label"), /edits are off/);
  const at = (id) => S(page).at(id);
  await dragTo(page, k(page, "tok:stop"), [70, 474], [at("t-build").x, at("t-build").y - 16 * at("t-build").ss + 26]);
  await page.tick(6000);
  await tapOn(page, k(page, "bot:t-build"));
  assert.equal(buttons(page.$("#plCard"), "Stop")[0].disabled, true);
  assert.deepEqual(page.writes, []);
});

test("a real change plays its own move: a new robot flies in, one that left boards the rocket, a new crate floats down, a finished ticket flies up, and Sol flies to the planet it hands work to; nothing on the first delivery or the same words", async () => {
  const { page, feeds } = await planet({ motion: true });
  await page.tick(500);
  assert.deepEqual(S(page).played, [], "the first delivery plays nothing");
  const same = structuredClone(feeds);
  await page.data(same);
  await page.tick(500);
  assert.deepEqual(S(page).played, [], "the same words play nothing");
  const next = structuredClone(feeds);
  next.sessions.sessions.push({ ...structuredClone(next.sessions.sessions.find((x) => x.thread === "t-build")), thread: "t-new", title: "DEMO t-new", createdAt: iso(NOW) });
  next.sessions.sessions = next.sessions.sessions.filter((x) => x.thread !== "t-fix");
  next.team.ready.push({ work: ID(51), graphId: `memory:memory:${ID(51)}`, revision: 1, title: "DEMO: a size guide", project: "demo-shop" });
  next.team.doneThisWeek += 1;
  next.team.timeline.unshift({ at: iso(NOW + 1000), kind: "dispatch", project: "demo-shop", thread: "t-lead", work: ID(51), who: "Rhythm", tone: "wait", text: "Handed to its project lead · DEMO: a size guide" });
  await page.data(next);
  await page.tick(3000);
  const played = S(page).played;
  for (const what of ["arrive:t-new", "leave:t-fix", "crate:1", "star", "handoff:demo-shop"]) assert.ok(played.includes(what), `${what}: ${played.join(", ")}`);
  assert.deepEqual([page.writes, page.opened], [[], []]);
  // With less motion asked for, the same change is drawn at once with no move.
  const { page: still, feeds: f2 } = await planet();
  const n2 = structuredClone(f2);
  n2.team.doneThisWeek += 1;
  await still.data(n2);
  assert.deepEqual(S(still).played, []);
});

test("it rests while unseen: nothing scheduled on another tab, in a hidden document or off the screen, and in the card it draws only the card", async () => {
  const { page } = await planet({ motion: true });
  await page.tick(200);
  assert.ok(S(page).busy() > 0, "free robots wander while it is shown");
  page.$("#tabNeeds").click();
  await page.tick(100);
  assert.equal(S(page).busy(), 0, "another tab: nothing scheduled");
  assert.ok(page.$("#plRoot").classList.contains("pl-off"));
  page.$("#tabPic").click();
  await page.tick(200);
  assert.ok(S(page).busy() > 0);
  page.document.hidden = true;
  page.document.dispatch("visibilitychange");
  await page.tick(100);
  assert.equal(S(page).busy(), 0, "a hidden document: nothing scheduled");
  // The card: the counts over small planets and Sol, and no controls.
  const card = load("planets", { card: true });
  await card.data(planetFeeds(), { mode: "card" });
  assert.match(card.words(card.document.body), /^\d+ running · \d+ need you · \d+ to pick up/);
  const c = card.$(".team-card");
  assert.equal(c.querySelectorAll("button").length + c.querySelectorAll("input").length, 0);
  assert.ok(c.innerHTML.includes("url(#twSun)"), "Sol");
  assert.equal(S(card).busy(), 0);
});

test("a return opens the same planet with what was open on it, with no flight; what is gone leaves the planet, and afresh it opens on your system", async () => {
  const back = async (place, feeds = planetFeeds(), options = { motion: true }) => {
    const page = load("planets", { width: 390, ...options });
    await page.data(feeds, { returning: true, place });
    return page;
  };
  const { page } = await planet();
  assert.deepEqual(page.places.at(-1), { p: "demo-shop" });
  const card = (x) => x.words(x.$("#plCard"));
  const planetWords = card(page), seen = new Set();
  for (const [key, open] of [["bot:t-build", "bot:t-build"], ["crate:0", `crate:${ID(50)}`], ["rocket", "rocket"], ["hut", "hut"]]) {
    await tapOn(page, k(page, key));
    assert.deepEqual(page.places.at(-1), { p: "demo-shop", open }, key);
    const again = await back({ p: "demo-shop", open });
    assert.deepEqual([S(again).view(), S(again).cur(), card(again)], ["planet", "demo-shop", card(page)], key);
    assert.equal(again.$("#plBots").classList.contains("pl-hide"), false, "its robots are there at once");
    assert.deepEqual([S(again).played, again.places], [[], []], "nothing plays, and nothing is said again");
    seen.add(card(again));
  }
  assert.equal(seen.size, 4, "four different cards");
  // The crate's ticket is found by itself, wherever it stands on the pad now; one that left the pad opens the planet.
  const moved = planetFeeds();
  moved.team.ready.unshift({ ...moved.team.ready[0], work: ID(51), graphId: `memory:memory:${ID(51)}`, title: "DEMO: another page" });
  assert.match(card(await back({ p: "demo-shop", open: `crate:${ID(50)}` }, moved)), /DEMO: a returns page/);
  for (const open of [`crate:${ID(99)}`, "bot:t-gone", "badge:door:9", "toString", "bot:", ""]) {
    const gone = await back({ p: "demo-shop", open });
    assert.deepEqual([S(gone).cur(), card(gone)], ["demo-shop", planetWords], open);
  }
  const system = await back({ p: "a-project-that-left", open: "bot:t-build" });
  assert.equal(S(system).view(), "system");
  const fresh = load("planets", { width: 390 });
  await fresh.data(planetFeeds());
  assert.deepEqual([S(fresh).view(), fresh.places], ["system", []]);
  // Sol's own card, on your system.
  await tapOn(fresh, k(fresh, "sol"));
  assert.deepEqual(fresh.places, [{ open: "sol" }]);
  assert.equal(card(await back({ open: "sol" })), card(fresh));
});

test("the View row reaches the Planets from the Sky and the Tower, and from the Planets the others", async () => {
  for (const [view, mine] of [["agents", "Sky"], ["tower", "Tower"], ["planets", "Planets"]]) {
    const page = load(view, { width: 390 });
    const feeds = teamFeeds();
    const self = feeds.team.views.find((v) => v.label === mine);
    await page.data(feeds, { dashboard: { id: self.id, version: 1, title: self.title } });
    const row = [...page.$("#views").children].map((n) => `${n.textContent}${n.getAttribute("aria-current") === "page" ? " (this)" : ""}`);
    assert.deepEqual(row, ["View:", ...["Sky", "Tower", "Planets"].map((x) => (x === mine ? `${x} (this)` : x))], view);
    for (const other of ["Sky", "Tower", "Planets"].filter((x) => x !== mine)) {
      click(page.$("#views"), other);
      assert.deepEqual(page.opened.at(-1), ["star", feeds.team.views.find((v) => v.label === other).graphId]);
    }
    assert.deepEqual(page.writes, []);
  }
});

test("Needs you, Pick up, Models and the levels under the picture are the Tower's own on the Planets, and the Approve on Needs you opens the board at its ticket", async () => {
  const feeds = teamFeeds();
  const tower = load("tower"), planets = load("planets");
  await tower.data(feeds);
  await planets.data(feeds);
  const timeless = (s) => s.replace(/\d+h \d{2}m|\d+ min|\d{1,2}:\d{2}(?:\s?[AP]M)?/gi, "‹t›");
  for (const pane of ["#paneNeeds", "#panePick", "#paneModels", "#summary"]) assert.equal(timeless(planets.words(planets.$(pane))), timeless(tower.words(tower.$(pane))), pane);
  for (const v of [{ level: 0, p: null, a: null }, { level: 1, p: "agent-demo", a: null }, { level: 1, p: "outside", a: null }, { level: 1, p: "@orchestrator", a: null }]) {
    for (const page of [tower, planets]) { page.window.__rhythmTeam.view = { ...v }; page.$("#tabPic").click(); }
    assert.equal(timeless(planets.words(planets.$("#detail"))), timeless(tower.words(tower.$("#detail"))), JSON.stringify(v));
  }
  planets.$("#tabNeeds").click();
  click(planets.$("#paneNeeds"), "Approve");
  assert.deepEqual(planets.opened.at(-1), ["star", feeds.team.board.graphId, feeds.team.ready[0].graphId]);
});

test("the Planets draws every robot with the core's kit and Sol as the kit's jetpack robot; it asks for no tilt", async () => {
  const mine = starterFile("planets.html");
  for (const piece of ["const kit = (() => {", "function robot(o) {", "function sol(o = {}) {"]) assert.ok(!mine.includes(piece), piece);
  assert.ok(own("planets").includes("const kit = (() => {"));
  assert.ok(mine.includes("kit.robot(") && mine.includes("kit.sol("));
  const { page } = await planet();
  for (const b of page.$$("[data-k]").filter((e) => e.getAttribute("data-k").startsWith("bot:"))) assert.ok(b.innerHTML.includes('class="tw-bot'), b.getAttribute("aria-label"));
  assert.equal(page.asked(), 0, "no tilt in this view");
});

test("a resize is measured and laid out in the frame after it, one at a time, never inside the ResizeObserver (so the browser raises no loop notice)", async () => {
  const { page } = await planet();
  await page.tick(100);
  // Where each robot is drawn: its own layer's transform, in CSS pixels at the scene's scale.
  const drawn = () => page.$$(".pl-bot").map((e) => e.style.transform);
  const before = page.document.documentElement.outerHTML, robotsAt = drawn(), pending = page.pending();
  assert.ok(robotsAt.length > 3 && robotsAt.every((t) => /^translate\(/.test(t)), "the robots are drawn");
  page.document.width = 700;
  assert.equal(page.resized(), 1, "one observer, on the scene");
  page.resized();
  page.resized();
  assert.deepEqual([page.document.documentElement.outerHTML === before, drawn()], [true, robotsAt], "nothing measured or laid out inside the observer");
  assert.equal(page.pending(), pending + 1, "one frame asked for, however often the observer runs before it");
  await page.tick(16);
  const wider = drawn();
  assert.notDeepEqual(wider, robotsAt, "laid out at the new scale in that frame");
  // The same size again: measured in its frame, nothing laid out again.
  page.resized();
  await page.tick(16);
  assert.deepEqual(drawn(), wider);
  assert.deepEqual(page.writes, []);
});
