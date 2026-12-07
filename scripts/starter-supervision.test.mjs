// Agent Team's supervision switches (docs/dev/agent-team.md, The orchestrator's view), on the packaged Sky run on the
// engine's own team feed (engine/tests/fixtures/team-feed-v16.json, both off as a new dispatch has them): the Orchestrator
// panel always shows Reviews and Automatic archive with their switches, the review interval and the archive grace; each
// control sends exactly the dispatch write's change SupervisionSwitchesTests sends through the engine; the live settings
// (reviews on every 30 minutes, archive on after a day) read On; one exact session's archive reads as on for one session;
// edits off draws the controls unused; page settings off draws the state, why and the command; a refusal shows its words.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";

import { buttons, load } from "./starter-dom.mjs";

const fixture = () => JSON.parse(readFileSync(new URL("../engine/tests/fixtures/team-feed-v16.json", import.meta.url), "utf8")).feeds;
const PAGE_OFF = "Changing these from a page is off for this T3. On the engine's host: rhythm dispatch configure --page-settings on";

// The Sky on the fixture's feeds, the supervision row changed by `patch`, opened on the Orchestrator panel.
async function orchestrator(patch = {}, options = {}) {
  const feeds = fixture();
  const k = feeds.team.dispatch;
  Object.assign(k.supervision, patch);
  const page = load("agents", options);
  await page.data(feeds, options);
  page.$(".sun").dispatch("click");
  const crumb = buttons(page.$("#crumbs"), "Orchestrator")[0];
  assert.ok(crumb, "the crumb back to the Orchestrator panel");
  crumb.click();
  return { page, k, detail: page.$("#detail") };
}
const control = (detail, tag, label) => [...detail.querySelectorAll(tag)].find((x) => x.getAttribute("aria-label") === label);

test("both off: the panel shows Reviews off and Automatic archive off with their switches, and each control sends the dispatch write's change", async () => {
  const { page, k, detail } = await orchestrator();
  const words = page.words(detail);
  assert.match(words, /Supervision settings/);
  assert.match(words, /Reviews\s*Off · the orchestrator isn't asked to review active work/);
  assert.match(words, /Automatic archive\s*Off · finished managed sessions stay until you archive them/);
  assert.match(words, /Next review\s*Off/);
  const reviews = control(detail, "button", "Reviews"), archive = control(detail, "button", "Automatic archive");
  for (const sw of [reviews, archive]) {
    assert.equal(sw.getAttribute("role"), "switch");
    assert.equal(sw.getAttribute("aria-checked"), "false");
    assert.equal(sw.textContent, "Off");
    assert.equal(sw.disabled, false);
  }
  // The interval and the grace, each the one saved, among whole minutes the command takes.
  const every = control(detail, "select", "Review every"), after = control(detail, "select", "Archive after");
  assert.deepEqual([...every.options].map((o) => o.textContent),
    ["10 minutes", "15 minutes", "30 minutes", "1 hour", "2 hours", "4 hours", "12 hours", "1 day", "7 days"]);
  assert.deepEqual([...after.options].map((o) => o.textContent), ["1 day", "2 days", "3 days", "7 days", "14 days", "30 days"]);
  assert.equal(every.value, "30");
  assert.equal(after.value, "10080");
  reviews.click();
  await page.settle();
  control(page.$("#detail"), "button", "Automatic archive").click();
  await page.settle();
  const e = control(page.$("#detail"), "select", "Review every");
  e.value = "60";
  e.dispatch("change");
  await page.settle();
  const a = control(page.$("#detail"), "select", "Archive after");
  a.value = "1440";
  a.dispatch("change");
  await page.settle();
  assert.deepEqual(page.writes, [
    { name: "dispatch", change: { connection: k.connection, review: true } },
    { name: "dispatch", change: { connection: k.connection, archive: true } },
    { name: "dispatch", change: { connection: k.connection, minutes: 60 } },
    { name: "dispatch", change: { connection: k.connection, graceMinutes: 1440 } },
  ]);
});

test("the live settings: reviews on every 30 minutes and archive on after a day read On, and each switch turns its own off", async () => {
  const { page, k, detail } = await orchestrator({ enabled: true, minutes: 30, archive: true, grace: 1440, next: new Date(Date.now() + 1800000).toISOString() });
  const words = page.words(detail);
  assert.match(words, /Reviews\s*On · the orchestrator is asked to review active work every 30 minutes/);
  assert.match(words, /Automatic archive\s*On · finished managed sessions are archived after 1 day/);
  assert.doesNotMatch(words, /Next review\s*Off/);
  const reviews = control(detail, "button", "Reviews"), archive = control(detail, "button", "Automatic archive");
  assert.deepEqual([reviews, archive].map((b) => [b.textContent, b.getAttribute("aria-checked")]), [["On", "true"], ["On", "true"]]);
  assert.equal(control(detail, "select", "Archive after").value, "1440");
  reviews.click();
  await page.settle();
  control(page.$("#detail"), "button", "Automatic archive").click();
  await page.settle();
  assert.deepEqual(page.writes, [
    { name: "dispatch", change: { connection: k.connection, review: false } },
    { name: "dispatch", change: { connection: k.connection, archive: false } },
  ]);
});

test("one exact session's archive reads as on for one session, a grace the choices lack shows as itself, and its switch turns it off", async () => {
  const { page, k, detail } = await orchestrator({ archive: true, archiveOne: true, grace: 30 });
  assert.match(page.words(detail), /Automatic archive\s*On for one session, set on the engine's host · after 30 minutes/);
  const after = control(detail, "select", "Archive after");
  assert.equal(after.value, "30");
  assert.equal([...after.options].find((o) => o.value === "30").textContent, "30 minutes");
  const archive = control(detail, "button", "Automatic archive");
  assert.equal(archive.getAttribute("aria-checked"), "true");
  archive.click();
  await page.settle();
  assert.deepEqual(page.writes, [{ name: "dispatch", change: { connection: k.connection, archive: false } }]);
});

test("edits off draws the switches and choices unused", async () => {
  const { page, detail } = await orchestrator({}, { edits: false });
  for (const [tag, label] of [["button", "Reviews"], ["button", "Automatic archive"], ["select", "Review every"], ["select", "Archive after"]])
    assert.equal(control(detail, tag, label).disabled, true, label);
  control(detail, "button", "Reviews").click();
  await page.settle();
  assert.equal(page.writes.length, 0);
});

test("page settings off: each setting's state, why, and the command for the engine's host; no control", async () => {
  const { page, detail } = await orchestrator({ enabled: true, editable: { ok: false, reason: PAGE_OFF } });
  for (const [tag, label] of [["button", "Reviews"], ["button", "Automatic archive"], ["select", "Review every"], ["select", "Archive after"]])
    assert.equal(control(detail, tag, label), undefined, label);
  const words = page.words(detail);
  assert.match(words, /Reviews\s*On · the orchestrator is asked to review active work every 30 minutes\s*on/);
  assert.match(words, /Automatic archive\s*Off · finished managed sessions stay until you archive them\s*off/);
  assert.match(words, /Changing these from a page is off for this T3\. On the engine's host: rhythm dispatch configure --page-settings on/);
  assert.match(words, /rhythm dispatch supervision --review on\|off --minutes N --archive all\|off --grace-minutes N/);
});

test("a refusal shows its plain reason on the page: an agent's login, and a grace under a day for all sessions", async () => {
  for (const reason of ["Changing dispatch settings is not available to this login",
    "Automatic archive across sessions needs at least one day of grace. A shorter grace requires one exact session."]) {
    const { page, detail } = await orchestrator({}, { reply: async () => ({ ok: false, reason }) });
    control(detail, "button", "Automatic archive").click();
    await page.settle();
    const toast = page.$("#toast");
    assert.equal(page.words(toast), reason);
    assert.ok(toast.classList.contains("refused"));
  }
});
