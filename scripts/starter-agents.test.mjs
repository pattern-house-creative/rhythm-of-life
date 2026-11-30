// The packaged Agent Team page (starter version 16), run on the feeds the engine gives for one install with every part it
// draws (engine/tests/fixtures/team-feed-v16.json, written by FinishPageTests from the real feed code): each control sends
// exactly the change its declared write takes (the engine test sends these same changes through the writes), an answer or
// a check waits five seconds with Undo, edits off shows the controls unused, and the theme follows the app unless
// ALWAYS_DARK. The Tower tab draws the sky's own model: the same sessions, states and leads, the same levels under it, and
// it plays an event only for a delivery that differs, resting while unseen.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";

import { buttons, load } from "./starter-dom.mjs";

const fixture = (name) => JSON.parse(readFileSync(new URL(`../engine/tests/fixtures/${name}`, import.meta.url), "utf8"));
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

// The team feeds with each usage limit still ahead, however long ago the fixture was written.
function teamFeeds() {
  const feeds = fixture("team-feed-v16.json").feeds;
  const later = new Date(Date.now() + 2 * 3600000).toISOString();
  for (const t of feeds.team.models.targets) if (t.limit) t.limit.until = later;
  for (const l of feeds.team.models.limits) l.until = later;
  for (const m of feeds.sessions.models || []) if (m.limitedUntil) m.limitedUntil = later;
  return feeds;
}

async function agents(options = {}) {
  const page = load("agents", options);
  const feeds = teamFeeds();
  await page.data(feeds, options);
  return { page, feeds, team: feeds.team };
}

const tab = (page, id) => page.$(id).click();
const click = (root, label, i = 0) => {
  const found = buttons(root, label);
  assert.ok(found[i], `a button "${label}" (${found.length} found)`);
  assert.equal(found[i].disabled, false, `"${label}" is enabled`);
  found[i].click();
  return found[i];
};
// The checks under Needs you, in the feed's order (the blocks with Mark completed).
const checks = (page) => page.$$(".team-decision").filter((b) => buttons(b, "Mark completed").length + buttons(b, "Recording…").length > 0);

test("a check: Mark completed sends A after five seconds; Didn't work sends B; Undo sends nothing", async () => {
  const { page, team } = await agents();
  tab(page, "#tabNeeds");
  const [first, second] = team.decisions;
  click(checks(page)[0], "Mark completed");
  await page.tick(4900);
  assert.equal(page.writes.length, 0, "nothing before the five seconds");
  await page.tick(100);
  assert.deepEqual(page.writes, [{ name: "answer", change: { work: first.work, decision: first.key, choice: "A", revision: first.revision } }]);
  // Didn't work, taken back with Undo: nothing is sent.
  const again = await agents();
  tab(again.page, "#tabNeeds");
  click(checks(again.page)[1], "Didn't work");
  click(again.page.$("#toast"), "Undo");
  await again.page.tick(6000);
  assert.equal(again.page.writes.length, 0);
  click(checks(again.page)[1], "Didn't work");
  await again.page.tick(5000);
  assert.deepEqual(again.page.writes, [{ name: "answer", change: { work: second.work, decision: second.key, choice: "B", revision: second.revision } }]);
});

test("a check that names a person: with scopes off the household's login marks it; with scopes on the page says who can", async () => {
  // Scopes off, as the engine gives it (the fixture): alex's check has its buttons, and Didn't work sends B.
  const { page, team } = await agents();
  tab(page, "#tabNeeds");
  const i = team.decisions.findIndex((d) => d.owner === "alex");
  assert.ok(i >= 0 && team.decisions[i].canAnswer && team.decisions[i].whoAnswers === null, "the fixture's check for alex, answerable");
  const box = checks(page)[i];
  assert.match(page.words(box), /alex/);
  assert.doesNotMatch(page.words(box), /Sign in as|can mark this check/);
  click(box, "Didn't work");
  await page.tick(5000);
  const d = team.decisions[i];
  assert.deepEqual(page.writes, [{ name: "answer", change: { work: d.work, decision: d.key, choice: "B", revision: d.revision } }]);
  // Scopes on, on the household's shared login: the engine gives canAnswer false and who can (SharedLoginCheckTests).
  const feeds = teamFeeds();
  Object.assign(feeds.team.decisions[i], { canAnswer: false, whoAnswers: "Only Alex can mark this check, signed in as themselves." });
  const on = load("agents");
  await on.data(feeds);
  tab(on, "#tabNeeds");
  const block = on.$$(".team-decision").find((b) => on.words(b).includes("Only Alex can mark"));
  assert.match(on.words(block), /Only Alex can mark this check, signed in as themselves\./);
  assert.equal(buttons(block, "Mark completed").length + buttons(block, "Didn't work").length, 0);
  // The household's own check beside it stays answerable.
  const other = on.$$(".team-decision").find((b) => buttons(b, "Mark completed").length);
  assert.equal(buttons(other, "Mark completed")[0].disabled, false);
  assert.doesNotMatch(on.words(other), /can mark this check/);
});

test("the sun: the orchestrator's own session, never a moon of a project; tapping it opens that session's view", async () => {
  const { page, feeds } = await agents();
  const orchestrator = feeds.sessions.sessions.find((x) => x.dispatch?.role === "orchestrator");
  assert.ok(orchestrator, "the fixture's orchestrator session");
  const project = orchestrator.project.collection;
  // Not among its T3 project's moons, nor in that project's rows.
  const moons = page.$$(".moon").map((g) => g.getAttribute("aria-label"));
  assert.ok(!moons.some((l) => l.includes(orchestrator.title)), moons.join("; "));
  // A view chosen, then drawn (a delivery with the words drawn draws nothing, so a tab press draws it).
  page.window.__rhythmTeam.view = { level: 1, p: project, a: null };
  tab(page, "#tabSky");
  assert.match(page.words(page.$("#detail")), /./);
  assert.doesNotMatch(page.words(page.$("#detail")), new RegExp(orchestrator.title));
  // The sun says its state and opens its view, with the controls any session has.
  page.window.__rhythmTeam.view = { level: 0, p: null, a: null };
  tab(page, "#tabSky");
  const sun = page.$(".sun");
  assert.equal(sun.getAttribute("role"), "button");
  assert.match(sun.getAttribute("aria-label"), /^Orchestrator, running$/);
  assert.match(page.words(page.$("#map")), /Orchestrator\s*running · dispatch · 3 leads/);
  assert.ok(sun.querySelector(".sunstate"), "a ring in its colour of state");
  sun.dispatch("click");
  const detail = page.$("#detail");
  assert.match(page.words(detail), /^Orchestrator · running/);
  assert.match(page.words(detail), new RegExp(orchestrator.title));
  for (const label of ["Send", "Open in T3 ↗"]) assert.ok(buttons(detail, label).length, label);
  assert.ok(buttons(detail, "Interrupt").length);
  assert.ok([...detail.querySelectorAll("select")].some((s) => s.getAttribute("aria-label") === "Switch model"));
  assert.match(page.words(page.$("#crumbs")), /^Everything\s*›\s*Orchestrator\s*›\s*Orchestrator: DEMO /);
  const input = detail.querySelector("input");
  input.value = "DEMO plan the week";
  input.dispatch("input");
  detail.querySelector("form").dispatch("submit");
  await page.settle();
  const { name, change } = page.writes[0];
  assert.equal(name, "steer");
  assert.deepEqual({ connection: change.connection, thread: change.thread, message: change.message },
    { connection: orchestrator.connection, thread: orchestrator.thread, message: "DEMO plan the week" });
  // Its crumb's own view: dispatch's state and its session as a row.
  click(page.$("#crumbs"), "Orchestrator");
  assert.match(page.words(page.$("#detail")), /Orchestrator · running/);
  assert.match(page.words(page.$("#detail")), /Waiting for a lead/);
  assert.ok([...page.$("#detail").querySelectorAll("button.team-go")].some((b) => b.textContent.includes(orchestrator.title)));
});

test("the sun with no orchestrator set says so, and one set but not seen here says that", async () => {
  // None set: the engine's feeds then mark no session and say so in dispatch (OrchestratorSunTests).
  const feeds = teamFeeds();
  const orchestrator = feeds.sessions.sessions.find((x) => x.dispatch?.role === "orchestrator");
  orchestrator.dispatch = null;
  feeds.team.dispatch.orchestratorSet = false;
  feeds.sessions.dispatch.orchestratorSet = false;
  const page = load("agents");
  await page.data(feeds);
  const sun = page.$(".sun");
  assert.equal(sun.getAttribute("aria-label"), "Orchestrator, no orchestrator set");
  assert.equal(sun.querySelector(".sunstate"), null);
  assert.match(page.words(page.$("#map")), /no orchestrator set · dispatch · 3 leads/);
  assert.doesNotMatch(page.words(page.$("#map")), /3 leads · on /);
  sun.dispatch("click");
  assert.match(page.words(page.$("#detail")), /No orchestrator is set: approvals no lead can take wait\. On the engine's host: rhythm dispatch orchestrator <thread>\./);
  // The session that was the orchestrator is a plain session of its project again.
  const moons = page.$$(".moon").map((g) => g.getAttribute("aria-label"));
  assert.ok(moons.some((l) => l.includes(orchestrator.title)), moons.join("; "));
  // Set, but its session isn't one this page sees.
  const unseen = teamFeeds();
  // An orchestrator visible on another T3 must not take the place of the connection shown in dispatch's summary.
  unseen.sessions.sessions.find((x) => x.dispatch?.role === "orchestrator").connection = "other-connection";
  const other = load("agents");
  await other.data(unseen);
  assert.equal(other.$(".sun").getAttribute("aria-label"), "Orchestrator, its session isn't seen here");
  other.$(".sun").dispatch("click");
  assert.match(other.words(other.$("#detail")), /The orchestrator's session isn't seen here: map its T3 project to a collection in Sources & settings, Connections\./);
});

test("a question of three parts: Confirm waits for every part, then sends one answer for each, in order", async () => {
  const { page, team } = await agents();
  tab(page, "#tabNeeds");
  const q = team.questions.find((x) => x.items.length === 3);
  const box = page.$$(".team-decision").find((b) => b.querySelectorAll(".team-part").length === 3);
  assert.ok(box, "the question's three parts");
  assert.match(page.words(box), /tickets? waits? behind this question|waiting/);
  const confirm = () => buttons(box, "Confirm all three")[0];
  assert.equal(confirm().disabled, true);
  const parts = box.querySelectorAll(".team-part");
  // One choice: the second option. Several: the first and the third. Words of one's own for the last.
  parts[0].querySelectorAll(".team-option")[1].click();
  const now = () => page.$$(".team-decision").find((b) => b.querySelectorAll(".team-part").length === 3);
  now().querySelectorAll(".team-part")[1].querySelectorAll(".team-option")[0].click();
  now().querySelectorAll(".team-part")[1].querySelectorAll(".team-option")[2].click();
  assert.equal(buttons(now(), "Confirm all three")[0].disabled, true, "the words are still missing");
  const words = now().querySelectorAll(".team-part")[2].querySelector("textarea");
  words.value = "Check the receipt e-mail on a phone too.";
  words.dispatch("input");
  const send = buttons(now(), "Confirm all three")[0];
  assert.equal(send.disabled, false);
  send.click();
  await page.tick(5000);
  assert.equal(page.writes.length, 1);
  const { name, change } = page.writes[0];
  assert.equal(name, "answer");
  assert.match(change.request, UUID);
  delete change.request;
  assert.deepEqual(change, { connection: q.connection, thread: q.thread, question: q.request,
    answers: [{ choice: 1 }, { choices: [0, 2] }, { text: "Check the receipt e-mail on a phone too." }] });
});

test("Models: Save the pool sends the pool as pool set reads it, its first two targets the other way round", async () => {
  const { page, team } = await agents();
  tab(page, "#tabModels");
  const m = team.models;
  assert.match(page.words(page.$("#models")), /out until/);
  const row = [...page.$(".team-pool").querySelectorAll("li")].find((r) => page.words(r).includes("Passed over"));
  assert.match(page.words(row), /spare.*Passed over.*effort high.*save the pool/i);
  assert.doesNotMatch(page.words(row), /has usage/);
  click(page.$("#models"), "↓");
  click(page.$("#models"), "Save the pool");
  await page.settle();
  // Expected: the pool as pool set saved it (not the page's own reading of the feed), every member pool set reads, with
  // its first two targets the other way round: so a member the page dropped would fail here.
  const saved = fixture("team-feed-v16.json").poolAsSaved;
  const read = ["name", "instance", "model", "effort", "option", "reserve", "pinOnly"];
  const targets = saved.targets.map((t) => Object.fromEntries(read.filter((k) => t[k] !== undefined && t[k] !== null && t[k] !== false).map((k) => [k, t[k]])));
  [targets[0], targets[1]] = [targets[1], targets[0]];
  assert.ok(targets.some((t) => t.option), "the saved pool names an option");
  assert.ok(targets.some((t) => t.reserve) && (saved.reserveInstances || []).length, "a target reserved of its own and an account kept for last");
  assert.deepEqual(page.writes, [{ name: "pool", change: { connection: m.connection, revision: m.revision,
    pool: { targets, reserveInstances: saved.reserveInstances || [], orchestrator: saved.orchestrator || null } } }]);
});

test("refused here: the pool, the ship switch and the pin are drawn without their controls, with the reason and the command", async () => {
  const reason = "Changing these from a page is off for this T3. On the engine's host: rhythm dispatch configure --page-settings on";
  const feeds = teamFeeds();
  feeds.team.models.editable = { ok: false, reason };
  for (const p of feeds.team.projects) if (p.rules) p.rules.editable = { ok: false, reason };
  const page = load("agents");
  await page.data(feeds);
  tab(page, "#tabModels");
  const models = page.$("#models");
  for (const label of ["Save the pool", "↑", "↓", "Reserve", "Not reserve", "Remove"]) assert.equal(buttons(models, label).length, 0, label);
  assert.ok(![...models.querySelectorAll("select")].some((s) => /effort|Add a target|orchestrator runs on/i.test(s.getAttribute("aria-label") || "")));
  for (const t of feeds.team.models.targets) assert.ok(page.words(models).includes(t.name), t.name);
  assert.match(page.words(models), /off for this T3\. On the engine's host: rhythm dispatch configure --page-settings on\. Or on the engine's host: rhythm dispatch pool set < pool\.json/);
  // A project's view: the values, the reason and the command, and no switch or pin select.
  const project = feeds.team.projects.find((p) => p.rules);
  page.window.__rhythmTeam.view = { level: 1, p: project.slug, a: null };
  tab(page, "#tabSky");
  const detail = page.$("#detail");
  assert.equal(detail.querySelectorAll("[role=\"switch\"]").length, 0);
  assert.ok(![...detail.querySelectorAll("select")].some((s) => s.getAttribute("aria-label") === "Its leads run on"));
  assert.match(page.words(detail), /Lead may merge and deploy without asking/);
  assert.match(page.words(detail), new RegExp(`--page-settings on\\. On the engine's host: rhythm dispatch rules ${project.slug} --ship (on|off)`));
});

test("a project's view keeps a saved pin that is no option of its select, as itself", async () => {
  const feeds = teamFeeds();
  const project = feeds.team.projects.find((p) => p.rules?.editable?.ok);
  project.rules.lead = "model-require:driverb";
  const page = load("agents");
  page.window.__rhythmTeam.view = { level: 1, p: project.slug, a: null };
  await page.data(feeds);
  const pin = [...page.$("#detail").querySelectorAll("select")].find((x) => x.getAttribute("aria-label") === "Its leads run on");
  assert.equal(pin.value, "model-require:driverb");
  assert.ok([...pin.options].some((o) => o.value === "model-require:driverb" && o.textContent === "driverb only (waits)"));
  assert.equal(page.writes.length, 0);
});

test("Models: Clear sends the limit's clear; Mark sends a time with its offset", async () => {
  const { page, team } = await agents();
  tab(page, "#tabModels");
  const limit = team.models.limits[0];
  click(page.$("#models"), "Clear");
  await page.settle();
  assert.deepEqual(page.writes[0], { name: "limit", change: { connection: team.models.connection, target: limit.target, clear: true } });
  click(page.$("#models"), "Mark");
  await page.settle();
  const { change } = page.writes[1];
  assert.equal(change.target, team.models.targets[0].name);
  assert.match(change.until, /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}[+-]\d{2}:\d{2}$/);
  assert.ok(new Date(change.until) > new Date());
});

test("Models: Recent moves lists the newest moves in the timeline's words, each after its agent, or says there are none", async () => {
  const { page, team } = await agents();
  tab(page, "#tabModels");
  const box = page.$("#models");
  const list = box.querySelectorAll("ul.team-tl")[0];
  assert.ok(page.words(box).includes("Recent moves"));
  const lines = list.querySelectorAll("li");
  assert.equal(lines.length, team.models.moves.length);
  // Each its time, its tone's dot and the words the timeline gives, after the name its agent has on the sky.
  team.models.moves.forEach((m, i) => {
    assert.equal(lines[i].querySelector("time").getAttribute("datetime"), m.at);
    assert.ok(lines[i].querySelector("i").classList.contains(m.tone));
    const words = page.words(lines[i]);
    assert.match(words, /^.+: [a-z]/, words);
    assert.ok(words.toLowerCase().includes(m.text.toLowerCase()), words);
  });
  assert.match(page.words(lines[0]), /: switched by hand to spare · stays until it next runs out/);
  // Its thread opens in T3.
  click(lines[0], "Open in T3 ↗");
  assert.deepEqual(page.opened.at(-1), ["link", team.models.moves[0].link]);
  // None yet: it says so.
  const none = load("agents");
  const feeds = teamFeeds();
  feeds.team.models.moves = [];
  await none.data(feeds);
  tab(none, "#tabModels");
  assert.match(none.words(none.$("#models")), /Recent moves\s*No thread has moved to another model yet\./);
});

test("a project's view: the ship switch and the lead pin send rules", async () => {
  const { page, team } = await agents();
  const project = team.projects.find((p) => p.rules?.editable?.ok);
  const row = page.$$("button.team-go").find((b) => b.textContent.startsWith(project.name));
  row.click();
  const detail = page.$("#detail");
  assert.match(page.words(detail), /Project lead/);
  assert.match(page.words(detail), /answers to the project lead/);
  assert.match(page.words(detail), /End or appoint a lead on the engine's host: rhythm dispatch end, rhythm dispatch appoint\./);
  const sw = detail.querySelector("[role=\"switch\"]");
  sw.click();
  await page.settle();
  assert.deepEqual(page.writes[0], { name: "rules", change: { project: project.slug, ship: !project.rules.ship } });
  const pin = [...page.$("#detail").querySelectorAll("select")].find((x) => x.getAttribute("aria-label") === "Its leads run on");
  pin.value = `model:${project.rules.targets[1]}`;
  pin.dispatch("change");
  await page.settle();
  assert.deepEqual(page.writes[1], { name: "rules", change: { project: project.slug, lead: `model:${project.rules.targets[1]}` } });
});

test("an agent's view: Switch model draws each target by its label, marked reserve or out, and sends the target", async () => {
  const { page, feeds } = await agents();
  const session = feeds.sessions.sessions.find((x) => x.dispatch?.role === "lead" && !x.dispatch?.projectLead && x.controls?.model?.ok);
  assert.ok(session, "a lead that answers to the project lead, its model switchable");
  page.window.__rhythmTeam.view = { level: 2, p: session.project.collection, a: session.thread };
  tab(page, "#tabSky");
  const select = [...page.$("#detail").querySelectorAll("select")].find((x) => x.getAttribute("aria-label") === "Switch model");
  const drawn = [...select.options].map((o) => o.textContent);
  for (const m of feeds.sessions.models) assert.ok(drawn.some((d) => d.startsWith(m.label)), m.label);
  assert.ok(drawn.some((d) => d.endsWith(" · reserve")));
  assert.ok(drawn.some((d) => d.includes(" · out until ")));
  assert.match(page.words(page.$("#detail")), /Answers to /);
  const target = feeds.sessions.models.find((m) => m.reserve).target;
  select.value = target;
  select.dispatch("change");
  await page.settle();
  const { name, change } = page.writes[0];
  assert.equal(name, "model");
  assert.match(change.request, UUID);
  assert.deepEqual({ ...change, request: undefined }, { connection: session.connection, thread: session.thread, target, request: undefined });
});

test("Outside T3: each branch with its tickets, the one whose claim ran out in red, and no controls", async () => {
  const { page, team } = await agents();
  page.window.__rhythmTeam.view = { level: 1, p: "outside", a: null };
  tab(page, "#tabSky");
  const words = page.words(page.$("#detail"));
  for (const l of team.outsideLanes) assert.ok(words.includes(l.branch), l.branch);
  assert.match(words, /its claim ran out at .+ with the ticket Active/);
  assert.match(words, /Rhythm sees sessions outside T3 through the claims they hold and the receipts they leave, and can't message or stop them\./);
  assert.equal(page.$("#detail").querySelectorAll("input").length, 0);
});

test("a branch a session in T3 works says so and names it; one no T3 session works has no controls", async () => {
  const feeds = teamFeeds();
  const [worked, other] = feeds.team.outsideLanes;
  // A session a person started in T3 lists one of the first branch's tickets as its work (its lane took the thread in).
  const session = feeds.sessions.sessions.find((x) => !x.dispatch && x.createdBy !== "agent") || feeds.sessions.sessions.find((x) => !x.dispatch);
  session.work = [{ id: worked.tickets[0].work, state: "active", claim: null, source: "lane", evidence: `Works on branch ${worked.branch}` }];
  session.unlinked = false;
  const page = load("agents");
  page.window.__rhythmTeam.view = { level: 1, p: "outside", a: null };
  await page.data(feeds);
  assert.match(page.words(page.$("#detail")), /a session in T3 works it/);
  // The branch's own view names the session in place of the words for a session outside T3.
  page.window.__rhythmTeam.view = { level: 2, p: "outside", a: `lane:${worked.project}:${worked.branch}` };
  tab(page, "#tabSky");
  let words = page.words(page.$("#detail"));
  assert.match(words, /A session in T3 works this branch: .+\. Its controls are on its own view\./);
  assert.doesNotMatch(words, /can't reach a session outside T3/);
  assert.ok([...page.$("#detail").querySelectorAll("button")].some((b) => b.textContent.startsWith("Show ")));
  // The other branch: no session in T3 lists its tickets, so it has no controls, in those words.
  page.window.__rhythmTeam.view = { level: 2, p: "outside", a: `lane:${other.project}:${other.branch}` };
  tab(page, "#tabSky");
  words = page.words(page.$("#detail"));
  assert.match(words, /None\. Rhythm can't reach a session outside T3\./);
  assert.doesNotMatch(words, /A session in T3 works this branch/);
});

test("edits off: every control drawn but not used, and the note says so", async () => {
  const { page } = await agents({ edits: false });
  assert.equal(page.$("#edits").textContent,
    "Edits are off for this page, so its controls are shown but not used. Turn on Allow edits to answer, pause, steer, change models or pick up.");
  tab(page, "#tabNeeds");
  assert.ok(buttons(page.$("#needs"), "Mark completed").every((b) => b.disabled));
  tab(page, "#tabModels");
  assert.ok(buttons(page.$("#models"), "Clear").every((b) => b.disabled));
});

test("the card: the counts, and how many targets are out of usage", async () => {
  const page = load("agents", { card: true });
  await page.data(teamFeeds(), { mode: "card" });
  assert.match(page.words(page.document.body), /running · \d+ need you · \d+ to pick up · 1 out of usage/);
});

test("the theme: by default the page follows the app; ALWAYS_DARK keeps the night sky", () => {
  const page = load("agents");
  assert.equal(page.document.documentElement.dataset.teamTheme, "auto");
  // The pale dawn applies only where the app shows the page light and the page is not held dark.
  assert.match(page.styles, /@media \(prefers-color-scheme: light\) \{\s*html:not\(\[data-team-theme="dark"\]\) \{ color-scheme: light;/);
  const dark = load("agents", { patch: (html) => html.replace("const ALWAYS_DARK = false;", "const ALWAYS_DARK = true;") });
  assert.equal(dark.document.documentElement.dataset.teamTheme, "dark");
});

// ---- the Tower tab ----

const floors = (page) => page.$("#twFloors");
// The robots drawn on the tower (a lead's empty stage is no robot), and the floors' signs.
const robots = (page) => [...floors(page).querySelectorAll("[data-key]")].filter((b) => !b.classList.contains("tw-empty"));
const signs = (page) => [...floors(page).querySelectorAll("[data-sign]")];
const team = (page) => page.window.__rhythmTeam;
const WORDS = { run: "running", wait: "needs you", stuck: "stuck", idle: "idle", limit: "usage limit", worker: "waiting on worker" };
// What a body says on the sky (a moon's label: role, ticket and state words), and the same of a robot on the tower, read
// from its role, its state and the ticket its label names.
const SKY = /^(.+?): (.*?), (a claim ran out, read-only|read-only|running|needs you|stuck|idle|usage limit|waiting on worker)$/;
const moonSays = (g) => { const [, role, ticket, words] = g.getAttribute("aria-label").match(SKY); return `${role} | ${ticket} | ${words}`; };
const moonsSay = (page) => page.$$(".moon").map(moonSays).sort();
function robotSays(b) {
  const outline = b.classList.contains("tw-outline"), state = b.dataset.state;
  const label = b.getAttribute("aria-label"), rest = label.slice(label.indexOf(": ") + 2);
  const own = outline ? (state === "stuck" ? "a claim ran out" : "working") : WORDS[state];
  return `${b.dataset.role} | ${rest.slice(0, rest.lastIndexOf(`, ${own}`))} | ${outline ? (state === "stuck" ? "a claim ran out, read-only" : "read-only") : own}`;
}
const robotsSay = (page) => robots(page).filter((b) => b.dataset.role !== "Orchestrator").map(robotSays).sort();
// A robot's card, opened by a tap, and its actions by their words.
const tapRobot = (page, b) => { b.dispatch("click"); assert.equal(page.$("#twCard").hidden, false, "the card is open"); };
const acts = (page) => [...page.$("#twCard").querySelectorAll("button")].map((b) => b.textContent);
// Everything the view under the picture draws: its words and each control, used or not. Its clock words (since(): "1h 13m",
// "5 min"; clock(): "12:04", "02:04 PM") read as one placeholder, so two pages loaded a minute apart draw the same view.
const CLOCK = /\d+h \d{2}m|\d+ min|\d{1,2}:\d{2}(?:\s?[AP]M)?/gi;
const timeless = (s) => s.replace(CLOCK, "‹t›");
const view = (page) => {
  const d = page.$("#detail");
  return { words: timeless(page.words(d)), buttons: [...d.querySelectorAll("button")].map((b) => `${b.textContent}${b.disabled ? " (unused)" : ""}`),
    selects: [...d.querySelectorAll("select")].map((x) => `${x.getAttribute("aria-label")}${x.disabled ? " (unused)" : ""}`), inputs: d.querySelectorAll("input").length };
};

test("the Tower tab: the fifth tab, right after Sky; the page still opens on Sky, and the tower sits over the same levels", async () => {
  const { page } = await agents();
  assert.deepEqual(page.$$('[role="tab"]').map((b) => b.id), ["tabSky", "tabTower", "tabNeeds", "tabPick", "tabModels"]);
  assert.deepEqual([page.$("#tabSky").getAttribute("aria-selected"), page.$("#tabTower").getAttribute("aria-selected")], ["true", "false"]);
  assert.deepEqual([page.$(".team-sky").hidden, page.$("#twRoot").hidden], [false, true]);
  assert.equal(floors(page).children.length, 0, "nothing of the tower is drawn while its tab is not shown");
  assert.equal(page.$("#twKey").children.length, 0, "nor its key");
  tab(page, "#tabTower");
  assert.deepEqual([page.$("#tabSky").getAttribute("aria-selected"), page.$("#tabTower").getAttribute("aria-selected")], ["false", "true"]);
  assert.deepEqual([page.$("#paneSky").hidden, page.$(".team-sky").hidden, page.$("#twRoot").hidden], [false, true, false]);
  assert.equal(page.$("#paneSky").getAttribute("aria-labelledby"), "tabTower");
  // Under it, the sky's own levels and timeline, the breadcrumb above.
  assert.match(page.words(page.$("#detail")), /^Projects.*Done this week: 0 tickets\.$/);
  assert.equal(page.$("#tl").querySelectorAll("li").length, 4);
  assert.equal(page.$("#crumbs").hidden, false);
  assert.ok(robots(page).length > 0);
  assert.ok(page.$("#twKey").children.length > 0, "its key, drawn when the tab is first shown");
  tab(page, "#tabSky");
  assert.deepEqual([page.$(".team-sky").hidden, page.$("#twRoot").hidden, page.$("#paneSky").getAttribute("aria-labelledby")], [false, true, "tabSky"]);
});

test("the tower's robots are the sky's sessions, state for state and lead for lead, on every feed set", async () => {
  const sets = { scenario: teamFeeds() };
  // No orchestrator set: its session is a plain session of its project, on both.
  sets.unset = teamFeeds();
  sets.unset.sessions.sessions.find((x) => x.dispatch?.role === "orchestrator").dispatch = null;
  sets.unset.team.dispatch.orchestratorSet = sets.unset.sessions.dispatch.orchestratorSet = false;
  // The sessions unreadable: only Outside T3, on both.
  sets.unread = teamFeeds();
  sets.unread.sessions = { kind: "sessions", status: "unavailable", reason: "DEMO T3 is not connected", asOf: sets.unread.sessions.asOf };
  // A stuck lead and one that stopped.
  sets.states = teamFeeds();
  const [first, , third] = sets.states.sessions.sessions.filter((x) => x.dispatch?.role === "lead");
  first.status = "failed"; first.pendingRequests = 0; third.status = "stopped";
  for (const [name, feeds] of Object.entries(sets)) {
    const page = load("agents");
    await page.data(feeds);
    tab(page, "#tabTower");
    const sky = moonsSay(page), tower = robotsSay(page);
    assert.ok(name === "unread" || sky.some((x) => /^(Project lead|Lead) \|/.test(x)), `${name}: the sky has leads`);
    assert.deepEqual(tower, sky, name);
    // The sun and the orchestrator's robot: the same state, or neither.
    const sun = page.$(".sun").getAttribute("aria-label").replace(/^Orchestrator, /, ""), sol = robots(page).filter((b) => b.dataset.role === "Orchestrator");
    assert.deepEqual(sol.map((b) => WORDS[b.dataset.state]), Object.values(WORDS).includes(sun) ? [sun] : [], name);
    // A lead stands on its stage; everyone else at a bench or on a floor.
    for (const b of robots(page)) if (b.dataset.role !== "Orchestrator" && b.dataset.state !== "stuck")
      assert.equal(b.dataset.y === "60", /lead$/i.test(b.dataset.role), `${name}: ${robotSays(b)}`);
  }
});

test("a session in T3 that claims a ticket under its own title is one agent: its moon and its robot hold the ticket, Outside T3 nothing of it", async () => {
  const { page, feeds, team } = await agents();
  // The scenario's session whose claim's label names its thread: the ticket is its work (source claim), as the engine gave it.
  const session = feeds.sessions.sessions.find((x) => (x.work || []).some((w) => w.source === "claim"));
  assert.ok(session, "a session that claimed a ticket under its own title");
  const claimed = session.work.find((w) => w.source === "claim");
  assert.equal(claimed.evidence, `Claimed as ${session.title} - claude-code`);
  assert.ok(!team.outside.some((o) => o.work === claimed.id), "not a claim outside T3");
  assert.ok(!team.outsideLanes.some((l) => l.tickets.some((x) => x.work === claimed.id)), "on no branch outside T3");
  const title = feeds.work.memories.find((m) => m.id === claimed.id).preview.split("\n")[0];
  // One moon on the sky, the session's own, not a dashed one under Outside T3.
  const moons = moonsSay(page).filter((x) => x.split(" | ")[1] === title);
  assert.equal(moons.length, 1, moons.join("; "));
  assert.match(moons[0], /^Session \| .+ \| (running|needs you|stuck|idle|usage limit|waiting on worker)$/);
  // One robot on the tower, keyed by the session's thread and drawn in full, saying what its moon says.
  tab(page, "#tabTower");
  const own = robots(page).filter((b) => robotSays(b).split(" | ")[1] === title);
  assert.deepEqual(own.map((b) => b.dataset.key), [session.thread]);
  assert.equal(own[0].classList.contains("tw-outline"), false);
  assert.deepEqual(own.map(robotSays), moons);
});

test("the orchestrator is on top, in its own room, and never on a floor", async () => {
  const { page, feeds } = await agents();
  tab(page, "#tabTower");
  const orchestrator = feeds.sessions.sessions.find((x) => x.dispatch?.role === "orchestrator");
  const [top, ...rest] = floors(page).children;
  assert.equal(top.querySelector("[data-sign]").dataset.sign, "@orchestrator");
  const sol = robots(page).filter((b) => b.dataset.key === orchestrator.thread);
  assert.equal(sol.length, 1);
  assert.equal(sol[0].dataset.role, "Orchestrator");
  assert.ok(top.contains(sol[0]));
  assert.match(sol[0].getAttribute("aria-label"), /^Sol, orchestrator: /);
  for (const f of rest) assert.ok(![...f.querySelectorAll("[data-key]")].some((b) => b.dataset.key === orchestrator.thread));
  // The floors below in the sky's order of projects, then Personal and Outside T3.
  assert.deepEqual(signs(page).map((x) => x.dataset.sign), ["@orchestrator", ...feeds.team.projects.map((p) => p.slug), "agent-handoffs", "outside"]);
});

test("Controls on a robot's card reaches that agent's view with the controls the Sky tab gives it, edits on or off", async () => {
  for (const edits of [true, false]) {
    const { page: probe } = await agents({ edits });
    tab(probe, "#tabTower");
    const all = robots(probe).map((b) => ({ key: b.dataset.key, says: b.dataset.role === "Orchestrator" ? null : robotSays(b) }));
    assert.ok(all.length >= 5);
    for (const { key, says } of all) {
      const who = says || "the orchestrator";
      // On the Sky tab: its moon (or the sun) opens its view.
      const { page: sky } = await agents({ edits });
      (says ? sky.$$(".moon").find((g) => moonSays(g) === says) : sky.$(".sun")).dispatch("click");
      const wanted = view(sky);
      // On the Tower tab: the robot's card, then Controls, a minute later on the page's clock (its durations have moved on).
      const real = Date.now;
      Date.now = () => real() + 61000;
      let page;
      try {
        ({ page } = await agents({ edits }));
        tab(page, "#tabTower");
        tapRobot(page, robots(page).find((b) => b.dataset.key === key));
        assert.equal(acts(page)[0], "Controls", who);
        click(page.$("#twCard"), "Controls");
      } finally {
        Date.now = real;
      }
      assert.equal(page.$("#twCard").hidden, true, "the card closes");
      assert.deepEqual(team(page).view, team(sky).view, who);
      assert.equal(team(page).tab, "tower", "the person stays on the Tower tab");
      assert.deepEqual(view(page), wanted, who);
      assert.equal(page.document.scrolledTo, page.$("#detail"), "its view is brought into sight");
      // The level chosen is marked on the tower: its robot wears a ring.
      const ringed = robots(page).filter((b) => b.getAttribute("aria-current") === "true");
      assert.deepEqual(ringed.map((b) => b.dataset.key), [key], who);
      assert.ok(ringed[0].querySelector(".tw-ring"), who);
      if (says?.endsWith("read-only")) continue;
      // Message, Interrupt and Switch model are there; with edits off, drawn as the page draws them today, unused.
      for (const control of ["Send", "Interrupt"]) assert.ok(wanted.buttons.includes(control) || wanted.buttons.includes(`${control} (unused)`), `${who}: ${control}`);
      assert.ok(wanted.selects.some((x) => x.startsWith("Switch model")), who);
      if (!edits) assert.ok(["Send (unused)", "Interrupt (unused)", "Switch model (unused)"].every((l) => [...wanted.buttons, ...wanted.selects].includes(l)), who);
    }
  }
});

test("a floor's sign chooses its level and brings its view into sight; the level is the same on Sky and Tower, both ways", async () => {
  const { page, feeds } = await agents();
  const project = feeds.team.projects[0];
  tab(page, "#tabTower");
  signs(page).find((x) => x.dataset.sign === project.slug).click();
  assert.deepEqual(team(page).view, { level: 1, p: project.slug, a: null });
  assert.equal(team(page).tab, "tower");
  assert.equal(page.document.scrolledTo, page.$("#detail"));
  assert.match(page.words(page.$("#detail")), /Dispatch pipeline/);
  assert.equal(signs(page).find((x) => x.dataset.sign === project.slug).getAttribute("aria-current"), "true");
  const there = view(page), crumbs = page.words(page.$("#crumbs"));
  // On the Sky tab: the same level, its planet marked chosen.
  tab(page, "#tabSky");
  assert.deepEqual(view(page), there);
  assert.equal(page.words(page.$("#crumbs")), crumbs);
  assert.ok(page.$$(".pnode").find((g) => g.getAttribute("aria-label").startsWith(project.name)).classList.contains("sel"));
  // An agent chosen on the Sky tab is the one ringed on the Tower tab.
  page.$$(".moon").find((g) => g.getAttribute("aria-label").startsWith("Lead: ")).dispatch("click");
  const chosen = team(page).view.a;
  tab(page, "#tabTower");
  assert.deepEqual(robots(page).filter((b) => b.getAttribute("aria-current") === "true").map((b) => b.dataset.key), [chosen]);
  assert.match(page.words(page.$("#detail")), /Interrupt/);
  // The breadcrumb goes back up and stays on the Tower tab; Outside T3 and the orchestrator have signs of their own.
  click(page.$("#crumbs"), "Everything");
  assert.deepEqual([team(page).view.level, team(page).tab], [0, "tower"]);
  signs(page).find((x) => x.dataset.sign === "outside").click();
  assert.match(page.words(page.$("#detail")), /^Outside T3 · read-only/);
  signs(page).find((x) => x.dataset.sign === "@orchestrator").click();
  assert.match(page.words(page.$("#detail")), /^Orchestrator · running/);
});

test("Answer it, on the card of a robot that needs you only, opens Needs you for its project; Open in T3 and Open the ticket open them", async () => {
  const { page, feeds } = await agents();
  tab(page, "#tabTower");
  const waiting = robots(page).filter((b) => b.dataset.state === "wait").map((b) => b.dataset.key);
  assert.ok(waiting.length, "the fixture's project lead asks a question");
  for (const b of robots(page).filter((x) => x.dataset.state !== "wait")) {
    tapRobot(page, b);
    assert.ok(!acts(page).includes("Answer it"), robotSays(b));
  }
  tapRobot(page, robots(page).find((b) => b.dataset.key === waiting[0]));
  assert.deepEqual(acts(page).slice(0, 2), ["Controls", "Answer it"]);
  click(page.$("#twCard"), "Answer it");
  const project = feeds.team.projects[0];
  assert.deepEqual([team(page).tab, team(page).needProject], ["needs", project.slug]);
  assert.deepEqual([page.$("#paneNeeds").hidden, page.$("#paneSky").hidden], [false, true]);
  assert.equal(page.words(page.$("#needFilter")), `Only ${project.name} · Show all`);
  // Open in T3 opens the session's link; a branch outside T3 has no controls of its own, and Open the ticket opens its ticket.
  tab(page, "#tabTower");
  const lead = feeds.sessions.sessions.find((x) => x.thread === waiting[0]);
  tapRobot(page, robots(page).find((b) => b.dataset.key === lead.thread));
  click(page.$("#twCard"), "Open in T3 ↗");
  assert.deepEqual(page.opened.at(-1), ["link", lead.link]);
  const lane = feeds.team.outsideLanes.find((l) => l.tickets.length === 1);
  tapRobot(page, robots(page).find((b) => b.dataset.key === `lane:${lane.project}:${lane.branch}`));
  assert.deepEqual(acts(page), ["Controls", "Open the ticket"]);
  click(page.$("#twCard"), "Open the ticket");
  assert.deepEqual(page.opened.at(-1), ["star", lane.tickets[0].graphId]);
});

test("a card is no dialog over the page: a tap elsewhere closes it, and so does Escape; robots work from the keyboard", async () => {
  const { page } = await agents();
  tab(page, "#tabTower");
  const b = robots(page)[1];
  assert.deepEqual([b.getAttribute("role"), b.getAttribute("tabindex")], ["button", "0"]);
  tapRobot(page, b);
  assert.notEqual(page.$("#twCard").getAttribute("role"), "dialog");
  page.$("#twScene").dispatch("click");
  assert.equal(page.$("#twCard").hidden, true);
  robots(page)[1].dispatch("keydown", { key: "Enter" });
  assert.equal(page.$("#twCard").hidden, false);
  assert.equal(page.document.activeElement.textContent, "Controls", "the card's first action takes the focus");
  // Escape, heard anywhere on the page.
  page.document.dispatch("keydown", { key: "Escape" });
  assert.equal(page.$("#twCard").hidden, true);
  assert.equal(page.document.activeElement.dataset.key, b.dataset.key, "the robot has its focus back");
  // Opened by a person, the card is brought into view; no live region speaks the counts or the card on every refresh.
  tapRobot(page, robots(page)[1]);
  assert.equal(page.document.scrolledTo, page.$("#twCard"));
  assert.deepEqual([page.$("#twCounts").hasAttribute("aria-live"), page.$("#twCard").hasAttribute("aria-live")], [false, false]);
});

test("the milestones as constellations; with that feed unreadable the tower is drawn without them and says so quietly", async () => {
  const { page, feeds } = await agents();
  tab(page, "#tabTower");
  const milestone = feeds.milestones.memories[0], total = milestone.work.dependencies.total;
  assert.ok(total > 0);
  const name = milestone.preview.split("\n")[0].replace(/^Milestone:\s*/, "");
  assert.ok(page.words(page.$("#twSky")).includes(name), page.words(page.$("#twSky")));
  assert.match(page.words(page.$("#twSky")), new RegExp(`${milestone.work.dependencies.done} of ${total}`));
  assert.equal(page.$("#twSky").querySelectorAll(".tw-hole").length, total - milestone.work.dependencies.done);
  assert.equal(page.$("#twNotes").children.length, 0);
  // For a screen reader the sky is one picture, summed up.
  assert.deepEqual([page.$("#twSky").getAttribute("role"), page.$("#twSky").getAttribute("aria-label")],
    ["img", `1 milestone: ${name} ${milestone.work.dependencies.done} of ${total}; 0 stars this week`]);
  const off = teamFeeds();
  off.milestones = { kind: "memories", status: "unavailable", reason: "DEMO the feed is off.", asOf: off.milestones.asOf };
  const without = load("agents");
  await without.data(off);
  tab(without, "#tabTower");
  assert.deepEqual(robotsSay(without), robotsSay(page));
  assert.equal(without.$("#twSky").querySelectorAll(".tw-hole").length + without.$("#twSky").querySelectorAll(".tw-dstar").length, 0);
  assert.deepEqual([...without.$("#twNotes").children].map((n) => [n.className, n.textContent]),
    [["tw-quiet", "The milestones cannot be read right now: DEMO the feed is off, so the sky has no constellations."]]);
  assert.equal(without.$("#twSky").getAttribute("aria-label"), "The milestones cannot be read right now; 0 stars this week");
});

test("events: none on the first delivery, the same words again or a redraw; a ticket done plays one star, a session leaving and coming one each", async () => {
  // The worker holds a ticket, Active, then Done (and one more is done this week).
  const base = teamFeeds();
  const worker = base.sessions.sessions.find((x) => x.thread === "thread-demo-child");
  worker.work = [{ id: "99999999-9999-4999-8999-999999999991", graphId: "memory:99999999-9999-4999-8999-999999999991", state: "active", claim: null, source: "launch" }];
  const copy = () => structuredClone(base);
  const page = load("agents", { motion: true });
  const played = () => [...team(page).tower.played];
  await page.data(copy());
  tab(page, "#tabTower");
  assert.deepEqual(played(), [], "the first delivery");
  await page.data(copy());
  assert.deepEqual(played(), [], "the same words again");
  // Redraws with no delivery: tab presses, a level chosen, a robot's card, a write's answer.
  tab(page, "#tabNeeds");
  tab(page, "#tabTower");
  signs(page)[1].click();
  tapRobot(page, robots(page)[1]);
  click(page.$("#pause"), "⏸ Pause dispatch");
  await page.settle();
  assert.equal(page.writes.length, 1);
  assert.deepEqual(played(), [], "redraws");
  const done = copy();
  done.team.doneThisWeek += 1;
  done.sessions.sessions.find((x) => x.thread === worker.thread).work[0].state = "done";
  await page.data(done);
  assert.deepEqual(played(), ["star"]);
  await page.data(structuredClone(done));
  assert.deepEqual(played(), ["star"], "that delivery again");
  // A session leaves, then comes back.
  const gone = structuredClone(done);
  gone.sessions.sessions = gone.sessions.sessions.filter((x) => x.thread !== worker.thread);
  await page.data(gone);
  assert.deepEqual(played(), ["star", "leave"]);
  await page.data(structuredClone(done));
  assert.deepEqual(played(), ["star", "leave", "arrive"]);
  // A change while another tab is shown plays nothing, then or when the tab is seen again.
  tab(page, "#tabNeeds");
  await page.data(structuredClone(gone));
  tab(page, "#tabTower");
  assert.deepEqual(played(), ["star", "leave", "arrive"]);
  // Across an unreadable feed nothing plays: T3 not read is no session leaving.
  const unread = structuredClone(done);
  unread.sessions = { kind: "sessions", status: "unavailable", reason: "DEMO not connected", asOf: unread.sessions.asOf };
  await page.data(unread);
  await page.data(structuredClone(done));
  assert.deepEqual(played(), ["star", "leave", "arrive"]);
  // With less motion asked for, nothing plays at all.
  const still = load("agents");
  await still.data(copy());
  tab(still, "#tabTower");
  await still.data(structuredClone(done));
  assert.deepEqual([...team(still).tower.played], []);
});

test("the tower rests while unseen: nothing scheduled on another tab, in a hidden document or in the card, and still with less motion", async () => {
  const page = load("agents", { motion: true });
  await page.data(teamFeeds());
  const busy = () => team(page).tower.busy();
  assert.equal(busy(), 0, "on the Sky tab");
  tab(page, "#tabTower");
  assert.ok(busy() > 0, "its frame runs while it is shown");
  tapRobot(page, robots(page)[1]);
  assert.ok(busy() > 1, "a robot says hi");
  for (const other of ["#tabSky", "#tabNeeds", "#tabPick", "#tabModels"]) {
    tab(page, other);
    assert.equal(busy(), 0, other);
    await page.data(teamFeeds());
    assert.equal(busy(), 0, `${other}, a delivery`);
    tab(page, "#tabTower");
  }
  // A hidden document, then seen again.
  const visibility = (hidden) => { page.document.hidden = hidden; for (const fn of page.document.listeners.visibilitychange) fn(); };
  visibility(true);
  assert.equal(busy(), 0, "hidden");
  await page.data(teamFeeds());
  assert.equal(busy(), 0, "hidden, a delivery");
  visibility(false);
  assert.ok(busy() > 0, "seen again");
  // Less motion asked for: the tower holds still.
  const still = load("agents");
  await still.data(teamFeeds());
  tab(still, "#tabTower");
  assert.equal(team(still).tower.busy(), 0);
  // The card on Home: the tiny sky, and no tower at all.
  const card = load("agents", { card: true, motion: true });
  await card.data(teamFeeds(), { mode: "card" });
  assert.equal(team(card).tower.busy(), 0);
  assert.equal(card.$("#twRoot"), null);
});

test("the tab bar from the keyboard: ArrowLeft, ArrowRight, Home and End move between the five tabs, only the one shown in the tab order", async () => {
  const { page } = await agents();
  const ids = ["tabSky", "tabTower", "tabNeeds", "tabPick", "tabModels"];
  const key = (k) => page.document.activeElement.dispatch("keydown", { key: k });
  page.$("#tabSky").focus();
  for (const [k, want] of [["ArrowRight", "tabTower"], ["ArrowRight", "tabNeeds"], ["End", "tabModels"], ["ArrowRight", "tabSky"], ["ArrowLeft", "tabModels"], ["Home", "tabSky"]]) {
    key(k);
    assert.equal(page.document.activeElement.id, want, k);
    assert.deepEqual(ids.map((id) => page.$("#" + id).getAttribute("aria-selected")), ids.map((id) => String(id === want)), k);
    assert.deepEqual(ids.map((id) => page.$("#" + id).tabIndex), ids.map((id) => (id === want ? 0 : -1)), k);
  }
  key("a");
  assert.equal(page.document.activeElement.id, "tabSky", "another key does nothing");
});

test("the five tabs and their counts fit a phone down to 360 pixels: narrower under 420 and 380, as before above 420", () => {
  // The stand-in lays nothing out, so this holds the rules; the widths were measured in Chromium at 360, 375 and 390.
  const { styles } = load("agents");
  assert.match(styles, /\.team \.team-seg button \{[^}]*padding: 3px 12px;/, "above 420 pixels as before");
  assert.match(styles, /@media \(max-width: 420px\) \{ \.team \.team-seg\[role="tablist"\] button \{ padding: 3px 6px; gap: 4px; \} \}/);
  assert.match(styles, /@media \(max-width: 380px\) \{ \.team \.team-seg\[role="tablist"\] \{ gap: 0; padding: 2px; \} \.team \.team-seg\[role="tablist"\] button \{ padding: 3px 5px; gap: 3px; \} \}/);
});

test("the tower is drawn again only when something changed: a level, a tab or the same words keep its robots, the clock's words move on in place, new floors draw it afresh", async () => {
  const { page, feeds } = await agents();
  tab(page, "#tabTower");
  const first = robots(page), same = (why) => assert.ok(robots(page).length === first.length && robots(page).every((b, i) => b === first[i]), why);
  // A level chosen: only its mark moves.
  signs(page)[1].click();
  same("a sign");
  assert.equal(signs(page)[1].getAttribute("aria-current"), "true");
  assert.ok(signs(page)[1].parentElement.classList.contains("tw-sel"));
  const b = first[2];
  tapRobot(page, b);
  click(page.$("#twCard"), "Controls");
  same("Controls");
  assert.deepEqual(robots(page).filter((x) => x.getAttribute("aria-current") === "true").map((x) => x.dataset.key), [b.dataset.key]);
  assert.deepEqual([signs(page).filter((x) => x.hasAttribute("aria-current")).length, floors(page).querySelectorAll(".tw-sel").length], [0, 0]);
  // Another tab and back, and the same words again.
  tab(page, "#tabNeeds");
  tab(page, "#tabTower");
  await page.data(structuredClone(feeds));
  same("a tab, and the same words");
  // Two minutes later on the clock, the same feeds: the robots stay; the words that tell the time move on.
  const times = () => [...floors(page).querySelectorAll("time")].map((t) => t.textContent);
  const was = times(), real = Date.now;
  assert.ok(was.length > 0);
  Date.now = () => real() + 120000;
  try { await page.data(structuredClone(feeds)); } finally { Date.now = real; }
  same("two minutes later");
  assert.notDeepEqual(times(), was);
  // New floors (a session stopped): drawn afresh.
  const changed = structuredClone(feeds);
  changed.sessions.sessions.find((x) => x.thread === "thread-demo-child").status = "failed";
  await page.data(changed);
  assert.ok(robots(page).some((x, i) => x !== first[i]));
});

test("a delivery with the words drawn builds nothing, Tower or Sky, and moves only its time; a changed one still plays its move; a minute on, the same words draw in full", async () => {
  // The worker holds a ticket, Active, then Done.
  const base = teamFeeds();
  const worker = base.sessions.sessions.find((x) => x.thread === "thread-demo-child");
  worker.work = [{ id: "99999999-9999-4999-8999-999999999993", graphId: "memory:99999999-9999-4999-8999-999999999993", state: "active", claim: null, source: "launch" }];
  // The same words as the engine sends them every 15 seconds: new times of reading and of T3's observation.
  const again = (feeds, at) => {
    const f = structuredClone(feeds);
    for (const feed of Object.values(f)) feed.asOf = at;
    for (const c of f.sessions.connections) { c.observedAt = at; if (c.health) c.health.checkedAt = at; }
    for (const x of f.sessions.sessions) { x.observedAt = at; for (const r of x.runs || []) r.observedAt = at; }
    return f;
  };
  const page = load("agents", { motion: true });
  await page.data(structuredClone(base));
  tab(page, "#tabTower");
  const built = () => team(page).tower.built, sky = () => page.$("#map").children[0], asOf = page.$("#twAsOf");
  const was = { built: built(), sky: sky(), robots: robots(page) };
  assert.ok(base.sessions.sessions.some((x) => x.observedAt) && base.sessions.connections.length > 0, "the fixture has times of observation");
  for (let i = 1; i <= 3; i++) {
    asOf.textContent = "";
    await page.data(again(base, new Date(Date.now() + i * 15000).toISOString()));
    assert.match(asOf.textContent, /^as of /, "its time of reading");
  }
  assert.equal(built(), was.built, "no model built for the tower");
  assert.equal(sky(), was.sky, "the sky not drawn again");
  assert.ok(robots(page).every((b, i) => b === was.robots[i]));
  assert.deepEqual([...team(page).tower.played], []);
  // A change of words: drawn, and its move plays.
  const done = again(base, new Date().toISOString());
  done.team.doneThisWeek += 1;
  done.sessions.sessions.find((x) => x.thread === worker.thread).work[0].state = "done";
  await page.data(done);
  assert.equal(built(), was.built + 1);
  assert.notEqual(sky(), was.sky);
  assert.deepEqual([...team(page).tower.played], ["star"]);
  // Edits turned off with the same words: drawn in full, the controls with them.
  await page.data(structuredClone(done), { edits: false });
  assert.equal(built(), was.built + 2);
  // A minute on, the same words are drawn in full once, so the clock's words move on; and then rest again.
  const real = Date.now;
  Date.now = () => real() + 61000;
  try {
    await page.data(structuredClone(done), { edits: false });
    assert.equal(built(), was.built + 3);
    await page.data(structuredClone(done), { edits: false });
    assert.equal(built(), was.built + 3);
  } finally { Date.now = real; }
  assert.deepEqual([...team(page).tower.played], ["star"], "none of those plays anything");
});

test("the focus survives a refresh, on a card's action, a robot or a sign; Escape still closes the card; Controls gives its view the focus", async () => {
  const { page, feeds } = await agents();
  tab(page, "#tabTower");
  const k = robots(page)[1].dataset.key;
  robots(page)[1].dispatch("keydown", { key: "Enter" });
  assert.equal(page.document.activeElement.dataset.act, "controls");
  // A delivery with new floors (everything drawn again).
  const changed = structuredClone(feeds);
  changed.sessions.sessions.find((x) => x.thread !== k && x.status === "running" && x.dispatch?.role !== "orchestrator").status = "failed";
  await page.data(changed);
  assert.equal(page.$("#twCard").hidden, false, "the card is drawn again");
  assert.ok(page.$("#twCard").contains(page.document.activeElement), "the focus is still in the card");
  assert.equal(page.document.activeElement.dataset.act, "controls");
  page.document.dispatch("keydown", { key: "Escape" });
  assert.equal(page.$("#twCard").hidden, true);
  assert.equal(page.document.activeElement.dataset.key, k);
  // A robot with the focus, then a sign, across deliveries that draw the floors again.
  await page.data(structuredClone(feeds));
  assert.ok(floors(page).contains(page.document.activeElement) && page.document.activeElement.dataset.key === k);
  const sign = signs(page)[2].dataset.sign;
  signs(page)[2].focus();
  await page.data(changed);
  assert.ok(floors(page).contains(page.document.activeElement) && page.document.activeElement.dataset.sign === sign);
  // Controls: the view it brings into sight takes the focus.
  tapRobot(page, robots(page).find((b) => b.dataset.key === k));
  click(page.$("#twCard"), "Controls");
  assert.equal(page.document.activeElement, page.$("#detail"));
});

test("the first change after the Tower tab is first shown plays", async () => {
  const page = load("agents", { motion: true });
  const base = teamFeeds();
  await page.data(structuredClone(base));
  tab(page, "#tabTower");
  const done = structuredClone(base);
  done.team.doneThisWeek += 1;
  await page.data(done);
  assert.deepEqual([...team(page).tower.played], ["star"]);
});

test("no tower work on another tab once it was seen: no model, and only the page's one comparison of words a delivery; shown again it draws what it missed and plays none of it", async () => {
  const page = load("agents", { motion: true });
  const base = teamFeeds();
  await page.data(structuredClone(base));
  tab(page, "#tabTower");
  tab(page, "#tabNeeds");
  const missed = structuredClone(base);
  missed.team.doneThisWeek += 3;
  let signed = 0;
  const real = JSON.stringify;
  JSON.stringify = function (...a) { if (Array.isArray(a[0]) && a[0].length === 4) signed++; return real.apply(this, a); };
  const built = team(page).tower.built;
  try { for (let i = 0; i < 3; i++) await page.data(structuredClone(missed)); } finally { JSON.stringify = real; }
  // Each delivery's words, compared once by the page (a delivery with the words drawn draws nothing at all); the tower
  // builds nothing of them.
  assert.equal(signed, 3);
  assert.equal(team(page).tower.built, built);
  assert.equal(team(page).tower.busy(), 0);
  tab(page, "#tabTower");
  assert.match(page.words(page.$("#twSky")), /★ 3 stars this week/);
  assert.deepEqual([...team(page).tower.played], []);
});

// The scenario with crews: six workers under the project lead (two floors on any width), one under the second lead, a
// worker held by the third lead's ticket rather than by its thread, and a second project whose every session is idle.
function crews() {
  const feeds = teamFeeds(), s = feeds.sessions.sessions, base = s.find((x) => x.thread === "thread-demo-child");
  const worker = (thread, parent, status, extra = {}) => ({ ...structuredClone(base), thread, title: `DEMO ${thread}`, parent, status, children: [], pendingRequests: 0,
    dispatch: { role: "worker", project: "agent-demo", state: "running", projectLead: false, reportsTo: null }, link: `https://example.invalid/t/${thread}`, work: [], ...extra });
  const statuses = ["running", "running", "failed", "running", "waiting", "running"];
  for (let i = 0; i < 6; i++) s.push(worker(`demo-crew-${i}`, "thread-demo-launched-1", statuses[i]));
  s.push(worker("demo-crew-two", "thread-demo-launched-2", "running"));
  s.push(worker("demo-crew-three", null, "running", { dispatch: { role: "worker", project: "agent-demo", state: "running", projectLead: false, reportsTo: null,
    ticket: { lead: "thread-demo-hand-three" } } }));
  for (const t of ["demo-idle-a", "demo-idle-b"]) s.push({ ...structuredClone(base), thread: t, title: `DEMO ${t}`, parent: null, children: [], status: "completed",
    project: { ...base.project, collection: "demo-idle" }, dispatch: null, work: [], updatedAt: new Date().toISOString() });
  feeds.team.projects.push({ ...structuredClone(feeds.team.projects[0]), slug: "demo-idle", name: "demo-idle" });
  return feeds;
}
const crewOf = (page, lead) => [...floors(page).querySelectorAll(".tw-crew")].find((c) => [...c.querySelector(".tw-office").querySelectorAll("[data-key]")].some((b) => b.dataset.key === lead));
const keysIn = (el) => [...el.querySelectorAll("[data-key]")].map((b) => b.dataset.key);

test("a lead's office: each worker sits in its lead's office, on the floor below too, and two leads of one project each have their own", async () => {
  const feeds = crews();
  for (const width of [900, 320]) {
    const page = load("agents", { width });
    await page.data(structuredClone(feeds));
    tab(page, "#tabTower");
    const cols = width < 560 ? 3 : 4, project = signs(page).find((x) => x.dataset.sign === "agent-demo").parentElement;
    // The three leads of agent-demo: three offices on its floors, the project lead's first.
    const offices = [...project.querySelectorAll(".tw-crew")];
    assert.deepEqual(offices.map((c) => keysIn(c.querySelector(".tw-office"))), [["thread-demo-launched-1"], ["thread-demo-launched-2"], ["thread-demo-hand-three"]], `${width}`);
    // The project lead's crew: its six workers beside its office, in rows of three or four; the rest on the floor below.
    const first = crewOf(page, "thread-demo-launched-1"), rows = [...first.querySelector(".tw-crewrows").querySelectorAll(".tw-room")];
    assert.deepEqual(keysIn(first.querySelector(".tw-crewrows")).sort(), [0, 1, 2, 3, 4, 5].map((i) => `demo-crew-${i}`), `${width}`);
    assert.deepEqual(rows.map((r) => keysIn(r).length), [cols, 6 - cols], `${width}: the floor below holds the rest`);
    assert.equal(first.getAttribute("role"), "group");
    assert.match(first.getAttribute("aria-label"), /^[A-Z][\w ]*'s team: 6 workers$/);
    // Its banner counts its crew, with a star for the project lead; a one-row crew has none.
    assert.equal(first.querySelector(".tw-banner").querySelector("b").textContent, "6");
    assert.ok(first.querySelector(".tw-banner").querySelector("polygon"), "the project lead's star");
    const second = crewOf(page, "thread-demo-launched-2");
    assert.deepEqual(keysIn(second.querySelector(".tw-crewrows")), ["demo-crew-two"]);
    assert.equal(second.querySelector(".tw-banner"), null);
    // A worker its lead holds by ticket, not by thread, is in that lead's office too.
    assert.deepEqual(keysIn(crewOf(page, "thread-demo-hand-three").querySelector(".tw-crewrows")), ["demo-crew-three"]);
    // Nobody outside an office is anybody's worker.
    for (const b of robots(page)) if (/^demo-crew/.test(b.dataset.key)) assert.ok(b.closest(".tw-crewrows"), b.dataset.key);
  }
});

test("rows: three benches beside the office under 560 pixels of floor, four from 560, and the floors drawn again when the width crosses it", async () => {
  const widths = async (width) => {
    const page = load("agents", { width });
    await page.data(crews());
    tab(page, "#tabTower");
    const crew = crewOf(page, "thread-demo-launched-1");
    return { page, office: crew.querySelector(".tw-office").querySelector("svg").getAttribute("viewBox"), rows: [...crew.querySelector(".tw-crewrows").querySelectorAll(".tw-room")].map((r) => r.getAttribute("viewBox")) };
  };
  const narrow = await widths(559), wide = await widths(560);
  assert.deepEqual([narrow.office, narrow.rows], ["0 0 74 72", ["0 0 276 72", "0 0 276 72"]]);
  assert.deepEqual([wide.office, wide.rows], ["0 0 92 72", ["0 0 528 72", "0 0 528 72"]]);
  // A wide page turned narrow (a phone turned, a window resized): shown again, its floors are narrow, with the same robots.
  const { page } = wide, before = robots(page).map((b) => b.dataset.key).sort();
  page.document.width = 400;
  tab(page, "#tabNeeds");
  tab(page, "#tabTower");
  assert.equal(crewOf(page, "thread-demo-launched-1").querySelector(".tw-office").querySelector("svg").getAttribute("viewBox"), "0 0 74 72");
  assert.deepEqual(robots(page).map((b) => b.dataset.key).sort(), before);
});

test("the \"?\": the Sky's and the Tower's open and close one key, on both tabs; the Tower's is a 44-pixel target", async () => {
  const { page } = await agents();
  const state = () => [page.$("#key").hidden, page.$("#twKey").hidden, page.$("#keyButton").getAttribute("aria-expanded"), page.$("#twKeyButton").getAttribute("aria-expanded")];
  assert.deepEqual(state(), [true, true, "false", "false"]);
  page.$("#keyButton").click();
  assert.deepEqual(state(), [false, false, "true", "true"], "opened on Sky");
  tab(page, "#tabTower");
  assert.deepEqual(state(), [false, false, "true", "true"], "still open on Tower");
  assert.ok(page.$("#twKey").children.length > 9, "the poses and the office, drawn when the tab is first shown");
  assert.match(page.words(page.$("#twKey")), /an office and its banner: a lead and its crew/);
  page.$("#twKeyButton").click();
  assert.deepEqual(state(), [true, true, "false", "false"], "closed on Tower");
  tab(page, "#tabSky");
  assert.deepEqual(state(), [true, true, "false", "false"], "still closed on Sky");
  page.$("#twKeyButton").click();
  assert.deepEqual(state(), [false, false, "true", "true"], "the Tower's opens the Sky's too");
  assert.match(page.styles, /\.team \.tw-root \.tw-keyb button \{ width: 44px; height: 44px;/);
});

test("tap targets: every robot and empty stage at least 44 CSS pixels each way down to a screen 320 pixels wide", async () => {
  const page = load("agents", { width: 320 });
  await page.data(crews());
  tab(page, "#tabTower");
  // At 320 pixels the scene runs edge to edge: less its 6 pixels a side and the tower's 10, the floors are 288 pixels for
  // a narrow row's 350 units (an office's 74 and its rows' 276 share that scale).
  assert.match(page.styles, /@media \(max-width: 560px\) \{ \.tw-scene \{ width: 100vw; margin-left: calc\(50% - 50vw\); border-radius: 0; padding: 10px 6px 12px; \} \}/);
  assert.match(page.styles, /@media \(max-width: 560px\) \{ \.tw-tower \{ padding: 4px 10px 6px; \} \}/);
  const px = (320 - 2 * 6 - 2 * 10) / 350;
  const targets = [...floors(page).querySelectorAll("[data-key]")];
  assert.ok(targets.length > 15);
  assert.ok(floors(page).querySelector(".tw-catch"), "a break room is among them");
  for (const b of targets) {
    const box = b.classList.contains("tw-empty") ? b : [...b.querySelectorAll("rect")].find((r) => r.getAttribute("fill") === "transparent");
    assert.ok(+box.getAttribute("width") * px >= 44 && +box.getAttribute("height") * px >= 44, `${b.dataset.key}: ${box.getAttribute("width")} x ${box.getAttribute("height")}`);
  }
});

test("Needs you: a session asking in T3 says Show its view, which opens its view under the picture shown last", async () => {
  const feeds = teamFeeds();
  // A session T3 holds a request of that Rhythm cannot list here.
  const asking = feeds.sessions.sessions.find((x) => x.thread === "thread-demo-manual");
  asking.pendingRequests = 1;
  const page = load("agents");
  await page.data(feeds);
  tab(page, "#tabNeeds");
  assert.equal(buttons(page.$("#paneNeeds"), "Show on the sky").length, 0);
  click(page.$("#paneNeeds"), "Show its view");
  assert.deepEqual([team(page).tab, team(page).view.a], ["sky", asking.thread]);
  tab(page, "#tabTower");
  tab(page, "#tabNeeds");
  click(page.$("#paneNeeds"), "Show its view");
  assert.deepEqual([team(page).tab, team(page).view.a], ["tower", asking.thread]);
});

test("a finished ticket plays to its end: the frame loop carries its star up the lift into its milestone, then rests with no canvas", async () => {
  const base = teamFeeds();
  const worker = base.sessions.sessions.find((x) => x.thread === "thread-demo-child"), piece = "99999999-9999-4999-8999-999999999992";
  worker.work = [{ id: piece, graphId: `memory:${piece}`, state: "active", claim: null, source: "launch" }];
  const m = base.milestones.memories[0];
  m.work.dependencies = { total: 3, done: 1, cancelled: 0 };
  m.work.blockedBy = [{ id: piece, graphId: `memory:${piece}`, type: "task", state: "active", priority: null }, ...m.work.blockedBy];
  const page = load("agents", { motion: true });
  await page.data(structuredClone(base));
  tab(page, "#tabTower");
  const holes = () => page.$("#twSky").querySelectorAll(".tw-hole").length, canvas = page.$("#twFront"), ctx = canvas.getContext("2d");
  assert.equal(holes(), 2);
  await page.tick(500);
  assert.deepEqual([canvas.width, canvas.height], [0, 0], "nothing flies: the canvas has no size");
  const done = structuredClone(base);
  done.sessions.sessions.find((x) => x.thread === worker.thread).work[0].state = "done";
  const dm = done.milestones.memories[0];
  dm.work.dependencies.done = 2;
  dm.work.blockedBy = dm.work.blockedBy.filter((b) => b.id !== piece);
  done.team.doneThisWeek += 1;
  await page.data(done);
  assert.deepEqual([...team(page).tower.played], ["star"]);
  assert.equal(holes(), 2, "its place waits for the star");
  const fills = ctx.counts.fill || 0;
  // Carried to the lift, up it, out of the cannon and into its place, well before the fallback at 9.4 seconds.
  await page.tick(8500);
  assert.equal(holes(), 1, "the star has landed in its place");
  assert.ok((ctx.counts.fill || 0) > fills + 20, "the frame loop drew the star in flight");
  assert.ok(page.document.animated > 0, "the robot rolled to the lift with Element.animate");
  await page.tick(5000);
  assert.equal(team(page).tower.busy(), 1, "at rest: only the next shooting star's timer");
  assert.deepEqual([canvas.width, canvas.height], [0, 0], "at rest the canvas has no size");
});

test("the Sky's orbit rests while its picture is hidden, and shown again draws the same places at the same time", async () => {
  // The orbit's places come from the clock: held still here, so a round trip through other tabs must change nothing.
  const real = Date.now, at = real();
  Date.now = () => at;
  try {
    const count = "const paint = (t) => {\n        place(L, t);";
    const page = load("agents", { motion: true, patch: (html) => {
      assert.ok(html.includes(count), "the Sky's own paint, to count its frames");
      return html.replace(count, "const paint = (t) => {\n        window.__skyPaints = (window.__skyPaints || 0) + 1;\n        place(L, t);");
    } });
    await page.data(teamFeeds());
    const paints = () => page.window.__skyPaints || 0;
    const places = () => [...page.$$(".pnode").map((g) => g.children[0].getAttribute("transform")), ...page.$$(".moon").map((g) => g.getAttribute("transform"))];
    const before = places();
    assert.ok(before.length > 3 && before.every(Boolean));
    let n = paints();
    await page.tick(500);
    assert.ok(paints() > n + 3, "its orbit runs while the Sky is shown");
    for (const other of ["#tabTower", "#tabNeeds", "#tabPick", "#tabModels"]) {
      tab(page, other);
      n = paints();
      await page.tick(2000);
      assert.equal(paints(), n, `${other}: no frame of the orbit`);
    }
    tab(page, "#tabSky");
    assert.deepEqual(places(), before, "the same places at the same time");
    n = paints();
    await page.tick(500);
    assert.ok(paints() > n + 3, "its orbit runs again");
    // A hidden document stops it too, and seen again it runs.
    const visibility = (hidden) => { page.document.hidden = hidden; for (const fn of page.document.listeners.visibilitychange) fn(); };
    visibility(true);
    n = paints();
    await page.tick(1000);
    assert.equal(paints(), n, "hidden: no frame");
    visibility(false);
    assert.deepEqual(places(), before);
  } finally {
    Date.now = real;
  }
});

// A ticket the orchestrator or a lead filed (migration 117): an agent's view says so in its Filed row, from dispatch's
// ticket (filed: auto, approved on its own) or from the work feed (work.filed); a ticket nobody filed has no such row.
test("an agent's view: a ticket an agent filed says so, and whether it was approved on its own", async () => {
  const feeds = teamFeeds(), s = feeds.sessions.sessions, base = s.find((x) => x.thread === "thread-demo-child");
  const memory = feeds.work.memories[0];
  memory.work.filed = { by: "lead", approved: true, auto: false, waiting: false, projectWaiting: 0, at: memory.createdAt };
  const worker = (thread, ticket, work) => ({ ...structuredClone(base), thread, title: `DEMO ${thread}`, parent: "thread-demo-launched-1", status: "running",
    children: [], pendingRequests: 0, link: `https://example.invalid/t/${thread}`, work,
    dispatch: { role: "worker", project: "agent-demo", state: "running", projectLead: false, reportsTo: null, ticket } });
  s.push(worker("demo-filed-auto", { lead: "thread-demo-launched-1", filed: "auto" }, []));
  s.push(worker("demo-filed-feed", { lead: "thread-demo-launched-1" }, [{ id: memory.id, source: "claim", evidence: "Claimed as DEMO worker" }]));
  s.push(worker("demo-filed-none", { lead: "thread-demo-launched-1" }, []));
  const page = load("agents");
  await page.data(feeds);
  // A view chosen, then drawn (a delivery with the words drawn draws nothing, so a tab press draws it).
  const view = async (thread) => {
    page.window.__rhythmTeam.view = { level: 2, p: base.project.collection, a: thread };
    tab(page, "#tabSky");
    return page.words(page.$("#detail"));
  };
  assert.match(await view("demo-filed-auto"), /Filed\s*By an agent · approved on its own/);
  const fromFeed = await view("demo-filed-feed");
  assert.match(fromFeed, /Filed\s*By an agent/);
  assert.doesNotMatch(fromFeed, /approved on its own/);
  assert.doesNotMatch(await view("demo-filed-none"), /By an agent/);
});

// ---- Archive, its Undo, Archive all finished and Start fresh (docs/dev/agent-team.md, The agent's controls) ----
// In the agent's view, which the Sky and the Tower both open: each sends exactly the change its write takes (ArchiveTests
// sends the same changes through the engine's writes); a session that holds work is asked about first; a control the engine
// refuses is drawn without its button, with its reason.

const AGO = (minutes) => new Date(Date.now() - minutes * 60000).toISOString();
// A session of the fixture's, cloned under its own thread, with its own controls and members.
function another(feeds, thread, patch = {}, controls = {}) {
  const base = feeds.sessions.sessions.find((x) => x.thread === "thread-demo-child");
  const x = { ...structuredClone(base), thread, title: `DEMO ${thread}`, parent: null, children: [], pendingRequests: 0, backgroundTasks: 0,
    blockedOnThreadWait: false, dispatch: null, work: [], status: "completed", updatedAt: AGO(5), createdAt: AGO(3 * 24 * 60), runStartedAt: null, limit: null,
    link: `https://example.invalid/t/${thread}`, ...patch };
  x.controls = { ...base.controls, archive: { ok: true, reason: null, ends: [], warning: null },
    fresh: { ok: false, reason: "Start fresh is for the orchestrator and a lead: it sends the brief dispatch gives them." }, ...controls };
  feeds.sessions.sessions.push(x);
  return x;
}
async function viewOf(page, x) {
  page.window.__rhythmTeam.view = { level: 2, p: x.project.collection, a: x.thread };
  tab(page, "#tabSky");
  return page.$("#detail");
}
const without = (change) => ({ ...change, request: undefined });

test("an agent's view: Archive is one tap for a session that holds nothing, and its toast's Undo unarchives it", async () => {
  const feeds = teamFeeds();
  const x = another(feeds, "demo-done");
  const page = load("agents");
  await page.data(feeds);
  const detail = await viewOf(page, x);
  // Start fresh is only for the orchestrator and a lead: not drawn, nor its reason, on any other session.
  assert.equal(buttons(detail, "Start fresh").length, 0);
  assert.doesNotMatch(page.words(detail), /Start fresh:/);
  click(detail, "Archive");
  await page.settle();
  assert.equal(page.writes.length, 1);
  const [{ name, change }] = page.writes;
  assert.equal(name, "archive");
  assert.match(change.request, UUID);
  assert.deepEqual(without(change), { connection: x.connection, thread: x.thread, request: undefined });
  assert.match(page.words(page.$("#toast")), /^Archived: Session · DEMO demo-done/);
  click(page.$("#toast"), "Undo");
  await page.settle();
  const undo = page.writes[1];
  assert.equal(undo.name, "archive");
  assert.match(undo.change.request, UUID);
  assert.notEqual(undo.change.request, change.request);
  assert.deepEqual(without(undo.change), { connection: x.connection, thread: x.thread, request: undefined, undo: true });
});

test("an agent's view: archiving a session that holds work says what it ends, asks, and sends what it asked about, with no Undo", async () => {
  const feeds = teamFeeds();
  const warning = "It is in the middle of a turn: archiving stops it first. It holds the claim on a ticket (T3 dispatch/demo/demo-worker - alpha): archiving ends it, and the ticket goes back to Ready.";
  const x = another(feeds, "demo-holding", { status: "running", runStartedAt: AGO(4) }, { archive: { ok: true, reason: null, ends: ["turn", "claim"], warning } });
  const page = load("agents");
  await page.data(feeds);
  let detail = await viewOf(page, x);
  assert.equal(buttons(detail, "Archive").length, 0, "no one-tap Archive for a session that holds work");
  click(detail, "Archive…");
  detail = page.$("#detail");
  assert.ok(page.words(detail).includes(`Archive this session? ${warning}`), page.words(detail));
  assert.equal(page.writes.length, 0, "nothing is sent before the person confirms");
  click(detail, "Keep it");
  assert.equal(buttons(page.$("#detail"), "Archive and end its work").length, 0);
  assert.equal(page.writes.length, 0);
  click(page.$("#detail"), "Archive…");
  click(page.$("#detail"), "Archive and end its work");
  await page.settle();
  const [{ name, change }] = page.writes;
  assert.equal(name, "archive");
  assert.deepEqual(without(change), { connection: x.connection, thread: x.thread, request: undefined, ends: ["turn", "claim"] });
  assert.equal(buttons(page.$("#toast"), "Undo").length, 0, "its work ended: no Undo");
});

test("an agent's view: a lead archived in one tap says its Undo brings the session back and it no longer leads", async () => {
  const feeds = teamFeeds();
  const lead = feeds.sessions.sessions.find((x) => x.dispatch?.role === "lead");
  Object.assign(lead, { status: "completed", runStartedAt: null });
  lead.controls = { ...lead.controls, archive: { ok: true, reason: null, ends: [], warning: null } };
  const page = load("agents");
  await page.data(feeds);
  click(await viewOf(page, lead), "Archive");
  await page.settle();
  assert.match(page.words(page.$("#toast")), /Undo brings its session back; it no longer leads\./);
  assert.equal(buttons(page.$("#toast"), "Undo").length, 1);
});

test("an agent's view: a refused Archive or Start fresh is drawn without its button, with the reason", async () => {
  const feeds = teamFeeds();
  const sun = "This is dispatch's orchestrator: set another on the engine's host first (rhythm dispatch orchestrator <thread>), then archive it.";
  const lead = feeds.sessions.sessions.find((x) => x.dispatch?.role === "lead");
  lead.controls = { ...lead.controls, archive: { ok: false, reason: sun, ends: [], warning: null },
    fresh: { ok: false, reason: "It is in the middle of a turn: Start fresh waits until the turn ends, never mid-turn. Interrupt it first if it must stop now." } };
  const ai = another(feeds, "demo-ai-reader", {}, { archive: { ok: false, reason: "A person archives a session from the app.", ends: [], warning: null } });
  const page = load("agents");
  await page.data(feeds);
  let detail = await viewOf(page, lead);
  for (const label of ["Archive", "Archive…", "Start fresh"]) assert.equal(buttons(detail, label).length, 0, label);
  assert.ok(page.words(detail).includes(`Archive: ${sun}`));
  assert.ok(page.words(detail).includes("Start fresh: It is in the middle of a turn: Start fresh waits until the turn ends, never mid-turn."));
  detail = await viewOf(page, ai);
  assert.equal(buttons(detail, "Archive").length, 0);
  assert.ok(page.words(detail).includes("Archive: A person archives a session from the app."));
});

test("an agent's view: Start fresh on a lead between turns sends its thread and a request id", async () => {
  const feeds = teamFeeds();
  const lead = feeds.sessions.sessions.find((x) => x.dispatch?.role === "lead");
  Object.assign(lead, { status: "completed", runStartedAt: null });
  lead.controls = { ...lead.controls, fresh: { ok: true, reason: null } };
  const page = load("agents");
  await page.data(feeds);
  const detail = await viewOf(page, lead);
  click(detail, "Start fresh");
  await page.settle();
  const [{ name, change }] = page.writes;
  assert.equal(name, "fresh");
  assert.match(change.request, UUID);
  assert.deepEqual(without(change), { connection: lead.connection, thread: lead.thread, request: undefined });
  // With edits off it is drawn but not used.
  const off = load("agents");
  await off.data(feeds, { edits: false });
  assert.equal(buttons(await viewOf(off, lead), "Start fresh")[0].disabled, true);
});

test("Archive all finished: the Everything level counts the finished sessions it lists, asks, and sends them in one write", async () => {
  const feeds = teamFeeds();
  for (const x of feeds.sessions.sessions) x.controls = { ...x.controls, archive: { ok: false, reason: "DEMO not finished", ends: [], warning: null } };
  const a = another(feeds, "demo-finished-a"), b = another(feeds, "demo-finished-b");
  // Not finished: one holding work, and one whose last run failed (stuck, for a person to look at).
  another(feeds, "demo-holds", {}, { archive: { ok: true, reason: null, ends: ["claim"], warning: "DEMO holds a claim." } });
  another(feeds, "demo-failed", { status: "failed" });
  // Started by hand: left out of the press, and the ask says so; it is archived from its own card.
  another(feeds, "demo-by-hand", { createdBy: "user" });
  const page = load("agents");
  await page.data(feeds);
  page.window.__rhythmTeam.view = { level: 0, p: null, a: null };
  tab(page, "#tabSky");
  click(page.$("#detail"), "Archive all finished (2)");
  assert.equal(page.writes.length, 0);
  assert.match(page.words(page.$("#detail")), /Archive these 2 finished sessions\? They leave Agent Team and T3's list; T3 keeps each in its archive\./);
  assert.match(page.words(page.$("#detail")), /One you started by hand or in Personal is left: archive it from its own card\./);
  click(page.$("#detail"), "Archive 2");
  await page.settle();
  const [{ name, change }] = page.writes;
  assert.equal(name, "archive");
  assert.match(change.request, UUID);
  assert.deepEqual(without(change), { connection: a.connection, threads: [a.thread, b.thread], request: undefined });
});

// ---- a usage limit, and the current turn's time ----

test("a session whose last run failed on a usage limit is drawn at the limit on both tabs, and its card says when it is back; any other failure is stuck", async () => {
  const feeds = teamFeeds();
  const later = new Date(Date.now() + 90 * 60000).toISOString();
  const limited = another(feeds, "demo-limited", { status: "failed", limit: { until: later, untilText: "15:20 UTC", from: "notice" } });
  const broken = another(feeds, "demo-broken", { status: "failed" });
  const page = load("agents");
  await page.data(feeds);
  // The sky: its view in the limit's words, and when usage is back.
  const detail = await viewOf(page, limited);
  assert.match(page.words(detail), /· usage limit/);
  assert.match(page.words(detail), /Usage limit\s*its account or model is out of usage: back 15:20 UTC/);
  assert.match(page.words(await viewOf(page, broken)), /· stuck/);
  // The tower: plugged in, never on its back; the other one stuck.
  tab(page, "#tabTower");
  await page.tick(50);
  const robot = (thread) => robots(page).find((r) => r.dataset.key === thread);
  assert.equal(robot(limited.thread).dataset.state, "limit");
  assert.ok(!robot(limited.thread).classList.contains("tw-spin"), "not lying on its back");
  assert.match(robot(limited.thread).getAttribute("aria-label"), /, usage limit, back /);
  assert.equal(robot(broken.thread).dataset.state, "stuck");
});

test("a working robot shows how long its current turn has run, never its thread's age, and its card keeps the thread's start apart", async () => {
  const feeds = teamFeeds();
  const x = another(feeds, "demo-long-thread", { status: "running", createdAt: AGO(82 * 60 + 31), runStartedAt: AGO(4) });
  const resting = another(feeds, "demo-resting");
  const page = load("agents");
  await page.data(feeds);
  const detail = await viewOf(page, x);
  assert.match(page.words(detail), /This turn\s*working 4 min/);
  assert.match(page.words(detail), /Started\s*\S+/);
  assert.doesNotMatch(page.words(detail), /82h/);
  assert.match(page.words(await viewOf(page, resting)), /This turn\s*between turns/);
  tab(page, "#tabTower");
  await page.tick(50);
  const robot = robots(page).find((r) => r.dataset.key === x.thread);
  assert.match(robot.getAttribute("aria-label"), /, running, working 4 min$/);
  assert.doesNotMatch(page.words(floors(page)), /82h/);
  tapRobot(page, robot);
  assert.match(page.words(page.$("#twCard")), /running · working 4 min/);
  assert.match(page.words(page.$("#twCard")), /Started /);
});

// The feed's limit is the word: null means its last run hit no usage limit, whatever the timeline's newest move of the
// thread says (a move off a limited target, then a provider error or a clean finish).
for (const [why, text, status, drawn] of [
  ["a move off a limited target, then a provider error", "Moved off alpha (out of usage) to beta", "failed", "stuck"],
  ["continued after a limit, then a provider error", "Stopped on a usage limit on alpha · continued on beta", "failed", "stuck"],
  ["a move off a limited target, then a clean finish", "Moved off alpha (out of usage) to beta", "completed", "idle"],
]) {
  test(`a session the feed says hit no usage limit is not drawn at one, whatever the timeline's last move: ${why}`, async () => {
    const feeds = teamFeeds();
    const x = another(feeds, "demo-stale-limit", { status });
    feeds.team.timeline = [{ at: AGO(1), kind: "dispatch", thread: x.thread, project: x.project.collection, who: "Rhythm", tone: "limit", text },
      ...(feeds.team.timeline || [])];
    const page = load("agents");
    await page.data(feeds);
    const words = page.words(await viewOf(page, x));
    assert.match(words, new RegExp(`· ${drawn}`), words.slice(0, 120));
    assert.doesNotMatch(words, /· usage limit/);
  });
}

test("an older feed without limit still reads the timeline's word for a usage limit", async () => {
  const feeds = teamFeeds();
  const x = another(feeds, "demo-older-feed", { status: "failed" });
  delete x.limit;
  feeds.team.timeline = [{ at: AGO(1), kind: "dispatch", thread: x.thread, project: x.project.collection, who: "Rhythm", tone: "limit",
    text: "Stopped on a usage limit on alpha · moves to another model" }, ...(feeds.team.timeline || [])];
  const page = load("agents");
  await page.data(feeds);
  assert.match(page.words(await viewOf(page, x)), /· usage limit/);
});

// ---- Yours to close (version 16): a ticket in Review that is the owner's to close shows under Needs you ----

// The fixture's ticket in Review that waits only for you (work.close.ok, as the engine gave it), and the feeds with it.
const REVIEW = "DEMO: Tidy the shed.";
function shedFeeds() {
  const feeds = teamFeeds();
  const shed = feeds.work.memories.find((m) => m.work.state === "review" && m.work.close?.ok);
  assert.ok(shed, "the fixture's ticket in Review that is yours to close");
  assert.equal(shed.preview.split("\n")[0], REVIEW);
  return { feeds, shed };
}
// The same feeds with the ticket not yours to close (a live claim): what the counts are without it.
function withoutShed() {
  const { feeds, shed } = shedFeeds();
  Object.assign(shed.work.close, { ok: false, reason: "DEMO holds this ticket now: Close waits until it releases it or closes its work." });
  return feeds;
}
const closeBlocks = (page) =>
  page.$$(".team-decision").filter((b) => buttons(b, "Close").length + buttons(b, "Close it").length + buttons(b, "Closing…").length > 0);
const needCount = (page) => Number(page.$("#needCount").textContent);
const chipNeeds = (page) => Number(page.words(page.$("#summary")).match(/(\d+) need you/)[1]);

test("Yours to close: a ticket in Review that is yours to close shows under its own heading after the checks, with how long it waited and the card's words", async () => {
  const { feeds, shed } = shedFeeds();
  const page = load("agents");
  await page.data(feeds);
  tab(page, "#tabNeeds");
  const kids = [...page.$("#needs").children];
  const heading = kids.findIndex((n) => n.localName === "h2");
  assert.ok(heading > 0, "a heading of its own");
  assert.equal(kids[heading].textContent, "Yours to close (1)");
  assert.ok(kids.findLastIndex((n) => buttons(n, "Mark completed").length) < heading, "after the checks");
  const [block] = closeBlocks(page);
  assert.equal(kids.indexOf(block), heading + 1);
  assert.ok(page.words(block).startsWith("agent-demo: DEMO: Tidy the shed."), page.words(block));
  assert.match(block.querySelector("small").textContent, /^waiting \d+(?: min|h \d{2}m| days?) · It waits in Review for you to close\.$/);
  assert.ok(shed.work.close.since, "the feed gives when it entered Review");
  // Open the ticket opens its star.
  click(block, "Open the ticket");
  assert.deepEqual(page.opened.at(-1), ["star", shed.graphId]);
});

test("Yours to close: the counts include it (Needs you, the summary, the card, the project's need you and its row), and Needs you for its project lists it", async () => {
  const { feeds } = shedFeeds();
  const page = load("agents"), without = load("agents");
  await page.data(feeds);
  await without.data(withoutShed());
  for (const p of [page, without]) tab(p, "#tabNeeds");
  assert.equal(needCount(page), needCount(without) + 1);
  assert.equal(chipNeeds(page), chipNeeds(without) + 1);
  // The project's own view: its "N need you" link, and Needs you opened from it.
  for (const p of [page, without]) {
    team(p).view = { level: 1, p: "agent-demo", a: null };
    tab(p, "#tabSky");
  }
  const said = (p) => Number((p.words(p.$("#detail")).match(/(\d+) needs? you/) || [0, 0])[1]);
  assert.equal(said(page), said(without) + 1);
  const n = said(page);
  click(page.$("#detail"), n + (n === 1 ? " needs you" : " need you"));
  assert.equal(team(page).needProject, "agent-demo");
  assert.match(page.words(page.$("#needFilter")), /^Only agent-demo · Show all$/);
  assert.equal(closeBlocks(page).length, 1);
  // Opened for another project, it is not there.
  team(page).needProject = "another-demo";
  tab(page, "#tabNeeds");
  assert.equal(closeBlocks(page).length, 0);
  // Everything, with nothing else of the project waiting on you: its row and its planet say it needs you for this ticket
  // alone, and without it they don't.
  const quiet = (f) => {
    Object.assign(f.team, { decisions: [], ready: [], questions: [] });
    for (const x of f.sessions.sessions) x.pendingRequests = 0;
    return f;
  };
  const alone = load("agents"), neither = load("agents");
  await alone.data(quiet(shedFeeds().feeds));
  await neither.data(quiet(withoutShed()));
  const row = (p) => [...p.$("#detail").querySelectorAll(".team-row")].find((r) => p.words(r).startsWith("agent-demo"));
  assert.match(alone.words(row(alone)), /needs you$/);
  assert.doesNotMatch(neither.words(row(neither)), /needs you$/);
  assert.ok(row(alone).querySelector(".dot.wait") && !row(neither).querySelector(".dot.wait"));
  assert.equal(needCount(alone), 1);
  // The card counts it too.
  const card = load("agents", { card: true }), cardWithout = load("agents", { card: true });
  await card.data(shedFeeds().feeds, { mode: "card" });
  await cardWithout.data(withoutShed(), { mode: "card" });
  const onCard = (p) => Number(p.words(p.document.body).match(/(\d+) need you/)[1]);
  assert.equal(onCard(card), onCard(cardWithout) + 1);
});

test("Yours to close: a milestone whose every piece is done says so in the card's words", async () => {
  const { feeds, shed } = shedFeeds();
  Object.assign(shed.work, { type: "feature", dependencies: { total: 2, done: 1, cancelled: 1 } });
  shed.preview = "Milestone: the autumn tidy (DEMO)";
  // A day or more is said in days.
  shed.work.close.since = new Date(Date.now() - 26 * 3600000).toISOString();
  const page = load("agents");
  await page.data(feeds);
  tab(page, "#tabNeeds");
  const [block] = closeBlocks(page);
  assert.ok(page.words(block).startsWith("agent-demo: Milestone: the autumn tidy (DEMO)"), page.words(block));
  assert.equal(block.querySelector("small").textContent, "waiting 1 day · Every piece is done: close it with one line on what it delivered.");
  assert.doesNotMatch(page.words(block), /It waits in Review/);
  shed.work.close.since = new Date(Date.now() - 74 * 3600000).toISOString();
  const later = load("agents");
  await later.data(feeds);
  tab(later, "#tabNeeds");
  assert.match(closeBlocks(later)[0].querySelector("small").textContent, /^waiting 3 days · /);
});

test("Yours to close: a ticket in Review that is not yours to close stays out, and one with an open check shows once, as its check", async () => {
  // Not yours (a live claim, its lead still to verify, a piece still open): nothing of it under Needs you, nor in the counts.
  const page = load("agents"), base = load("agents");
  await page.data(withoutShed());
  const none = teamFeeds();
  none.work.memories = none.work.memories.filter((m) => m.work.state !== "review");
  await base.data(none);
  for (const p of [page, base]) tab(p, "#tabNeeds");
  assert.equal(closeBlocks(page).length, 0);
  assert.equal(page.$("#needs").querySelectorAll("h2").length, 0);
  assert.doesNotMatch(page.words(page.$("#needs")), /Tidy the shed/);
  assert.equal(needCount(page), needCount(base));
  // A check on a ticket in Review: shown once, as its check, even were its close offered.
  const { feeds } = shedFeeds();
  const d = feeds.team.decisions[0];
  const ticket = feeds.work.memories.find((m) => m.id === d.work);
  ticket.work.state = "review";
  ticket.work.close = { ok: true, reason: null, revision: d.revision, since: new Date().toISOString() };
  const checked = load("agents"), plain = load("agents");
  await checked.data(feeds);
  await plain.data(shedFeeds().feeds);
  for (const p of [checked, plain]) tab(p, "#tabNeeds");
  assert.deepEqual(closeBlocks(checked).map((b) => checked.words(b).split("waiting")[0]), [`agent-demo: ${REVIEW}`]);
  assert.equal(checks(checked).filter((b) => checked.words(b).includes(d.title)).length, 1);
  assert.equal(needCount(checked), needCount(plain));
});

test("Close: one line on what it delivered, five seconds with Undo, then close with the revision the page read; it leaves at once and stays out", async () => {
  const { feeds, shed } = shedFeeds();
  const page = load("agents");
  await page.data(structuredClone(feeds));
  tab(page, "#tabNeeds");
  const before = needCount(page);
  click(closeBlocks(page)[0], "Close");
  const block = closeBlocks(page)[0];
  const input = block.querySelector("input");
  assert.match(page.words(block), /What did it deliver\? One line, kept as its summary\./);
  assert.equal(page.document.activeElement, input, "the line has the focus");
  assert.equal(buttons(block, "Close it")[0].disabled, true, "nothing to send yet");
  input.value = "DEMO the shed is tidy.";
  input.dispatch("input");
  click(block, "Close it");
  assert.match(page.words(page.$("#toast")), /^Closing “DEMO: Tidy the shed\.”\s?Undo$/);
  assert.match(page.words(closeBlocks(page)[0]), /Closing: “DEMO the shed is tidy\.” · Undo in the toast/);
  await page.tick(4900);
  assert.equal(page.writes.length, 0, "nothing before the five seconds");
  await page.tick(100);
  assert.deepEqual(page.writes, [{ name: "close", change: { work: shed.id, revision: shed.work.close.revision, summary: "DEMO the shed is tidy." } }]);
  // Gone at once, and the counts with it.
  assert.equal(closeBlocks(page).length, 0);
  assert.equal(needCount(page), before - 1);
  // The next delivery, read before the close: still out. The one after, the ticket Done (out of the feed): still out.
  await page.data(structuredClone(feeds));
  tab(page, "#tabNeeds");
  assert.equal(closeBlocks(page).length, 0);
  assert.equal(needCount(page), before - 1);
  const done = structuredClone(feeds);
  done.work.memories = done.work.memories.filter((m) => m.id !== shed.id);
  await page.data(done);
  tab(page, "#tabNeeds");
  assert.equal(closeBlocks(page).length, 0);
  assert.deepEqual(team(page).closed, {});
  assert.equal(needCount(page), before - 1);
  assert.equal(page.writes.length, 1);
});

test("Close: Undo sends nothing and gives the line back; Escape and Cancel put it away; Enter sends", async () => {
  const { feeds, shed } = shedFeeds();
  const page = load("agents");
  await page.data(feeds);
  tab(page, "#tabNeeds");
  click(closeBlocks(page)[0], "Close");
  let input = closeBlocks(page)[0].querySelector("input");
  input.value = "DEMO swept.";
  input.dispatch("input");
  click(closeBlocks(page)[0], "Close it");
  click(page.$("#toast"), "Undo");
  await page.tick(6000);
  assert.equal(page.writes.length, 0);
  input = closeBlocks(page)[0].querySelector("input");
  assert.equal(input.value, "DEMO swept.");
  // Escape puts the line away; so does Cancel.
  input.dispatch("keydown", { key: "Escape" });
  assert.equal(closeBlocks(page)[0].querySelector("input"), null);
  click(closeBlocks(page)[0], "Close");
  click(closeBlocks(page)[0], "Cancel");
  assert.equal(closeBlocks(page)[0].querySelector("input"), null);
  // Enter sends, after the same five seconds.
  click(closeBlocks(page)[0], "Close");
  input = closeBlocks(page)[0].querySelector("input");
  input.value = "DEMO swept and tidy.";
  input.dispatch("input");
  input.dispatch("keydown", { key: "Enter" });
  await page.tick(5000);
  assert.deepEqual(page.writes, [{ name: "close", change: { work: shed.id, revision: shed.work.close.revision, summary: "DEMO swept and tidy." } }]);
});

test("Close: refused, the reason shows and the line comes back; with edits off Close is drawn but not used", async () => {
  const why = "The ticket changed since this page read it (revision 3 now). Reload, then close it again";
  const page = load("agents", { reply: (name) => (name === "close" ? { ok: false, reason: why } : null) });
  await page.data(shedFeeds().feeds);
  tab(page, "#tabNeeds");
  click(closeBlocks(page)[0], "Close");
  const input = closeBlocks(page)[0].querySelector("input");
  input.value = "DEMO tidy.";
  input.dispatch("input");
  click(closeBlocks(page)[0], "Close it");
  await page.tick(5000);
  assert.equal(page.words(page.$("#toast")), why);
  assert.equal(closeBlocks(page).length, 1);
  assert.equal(closeBlocks(page)[0].querySelector("input").value, "DEMO tidy.");
  const off = load("agents");
  await off.data(shedFeeds().feeds, { edits: false });
  tab(off, "#tabNeeds");
  assert.equal(buttons(closeBlocks(off)[0], "Close")[0].disabled, true);
});
