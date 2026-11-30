// The work hooks (harness/hooks/work-hooks.md): the brief at a session's start, the one ask at the end of a turn that changed
// the code, silence outside a switched-on folder and inside T3, and never a hang, a block by exit code or a leaked token.
// The engine is a fake local server and each checkout a real temp git repository; the hook runs as a client runs it, in its
// own Node process, with each event's input carrying only the fields the client's reference names (and, for Claude Code,
// what its hooks were seen to get on the client itself). The engine's own door is tested against the real hook in the
// engine's SessionHookTests (WorkHook_BriefsThenAsksOnce_AgainstTheRealEngine). Every name here is made up.
import assert from "node:assert/strict";
import { execFileSync, spawn } from "node:child_process";
import { chmodSync, existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, realpathSync, rmSync, writeFileSync } from "node:fs";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { after, describe, test } from "node:test";
import { fileURLToPath } from "node:url";

import { clock, labelOf, loadWorkConfig, nudgeText, projectFor, tagOf, titleOf, WORK_AGENTS } from "../harness/hooks/work.mjs";

const here = (path) => fileURLToPath(new URL(path, import.meta.url));
const HOOK = here("../harness/hooks/rhythm-work-hook.mjs");
const CAPTURE_HOOK = here("../harness/hooks/rhythm-hook.mjs");
const TOKEN = "work-hook-fixture-token-" + "Zq7Kp2Lm9Xw4Rt6Vb1Nc3Hd5";
const roots = [];
after(() => roots.forEach((r) => rmSync(r, { recursive: true, force: true })));
const temp = (name) => {
  const dir = realpathSync.native(mkdtempSync(join(tmpdir(), `rhythm-work-${name}-`)));
  roots.push(dir);
  return dir;
};

const git = (cwd, ...args) => execFileSync("git", args, { cwd, stdio: ["ignore", "pipe", "pipe"], windowsHide: true }).toString().trim();
function repo(name = "demo-app", branch = "feat-x") {
  const dir = join(temp(name), name);
  mkdirSync(dir);
  git(dir, "init", "-q", "-b", branch);
  git(dir, "config", "user.email", "demo@example.invalid");
  git(dir, "config", "user.name", "DEMO");
  git(dir, "config", "commit.gpgsign", "false");
  writeFileSync(join(dir, "README.md"), "DEMO\n");
  git(dir, "add", ".");
  git(dir, "commit", "-q", "-m", "DEMO first");
  return dir;
}

// A fake engine: answers each POST /work-hook with what `answer` returns for its body, and records the bodies and tokens.
async function engine(answer = () => ({ status: 200, body: view() })) {
  const requests = [];
  const server = createServer((req, res) => {
    let raw = "";
    req.on("data", (c) => (raw += c));
    req.on("end", () => {
      let body;
      try { body = JSON.parse(raw); } catch { body = raw; }
      requests.push({ path: req.url, method: req.method, auth: req.headers.authorization, body });
      const a = answer(body, requests.length);
      if (a === "hang") return;
      res.writeHead(a.status, { "content-type": "application/json" });
      res.end(typeof a.body === "string" ? a.body : JSON.stringify(a.body));
    });
  });
  await new Promise((done) => server.listen(0, "127.0.0.1", done));
  const url = `http://127.0.0.1:${server.address().port}`;
  after(() => new Promise((done) => { server.closeAllConnections?.(); server.close(done); }));
  return { url, requests };
}

const at = (minutes) => new Date(Date.now() + minutes * 60000).toISOString().replace(/\.\d{3}Z$/, "Z");
const T1 = "5b1c2d3e-4f50-4a61-8b72-93a4b5c6d7e8";
const T2 = "6c2d3e4f-5061-4b72-9c83-a4b5c6d7e8f9";
function view({ project = { slug: "demo-app", name: "Demo app" }, lane = null, mine = [], receipts = 0 } = {}) {
  return { project, lane, mine, receipts, asOf: at(0) };
}
const ticket = (id, more = {}) => ({ id, title: "DEMO: add the export button", state: "ready", waits: false, milestone: false, dispatched: false, claim: null, ranOut: null, check: null, ...more });

// A person's settings: the file, the token's file, and the folders mapped.
function settings(folders, engineUrl, more = {}) {
  const dir = temp("settings");
  const tokenFile = join(dir, "work-hook_laptop_token");
  writeFileSync(tokenFile, TOKEN, { mode: 0o600 });
  const path = join(dir, "work-hooks.json");
  writeFileSync(path, JSON.stringify({ work: "on", engineUrl, tokenFile, folders, ...more }));
  return { dir, path, tokenFile };
}
const last = (s) => JSON.parse(readFileSync(join(s.dir, "work-hooks-last.json"), "utf8"));
const states = (s) => (existsSync(join(s.dir, "work-hooks-state")) ? readdirSync(join(s.dir, "work-hooks-state")).map((n) => readFileSync(join(s.dir, "work-hooks-state", n), "utf8")) : []);

// The environment of a client outside T3: this test may itself run inside a T3 thread or a Claude Code session, so those
// variables are taken out for the child, as a person's own terminal has them.
function cleanEnv(extra = {}) {
  const env = { ...process.env };
  for (const k of ["T3CODE_THREAD_ID", "CODEX_INTERNAL_ORIGINATOR_OVERRIDE", "CLAUDE_PROJECT_DIR", "RHYTHM_WORK_HOOK", "RHYTHM_WORK_HOOK_CONFIG", "RHYTHM_HOOK_CONFIG", "CLAUDECODE"]) delete env[k];
  return { ...env, ...extra };
}

function run(args, { stdin = "", env = {} } = {}) {
  return new Promise((done) => {
    const started = Date.now();
    const child = spawn(process.execPath, [HOOK, ...args], { env: cleanEnv(env), windowsHide: true });
    let out = "", err = "";
    child.stdout.on("data", (c) => (out += c));
    child.stderr.on("data", (c) => (err += c));
    child.on("close", (code) => done({ code, out, err, ms: Date.now() - started }));
    child.stdin.end(stdin);
  });
}

// Each event's input as the client gives it. Claude Code: the fields its reference names and its hooks were seen to get.
const claudeStart = (cwd, session, source = "startup") => JSON.stringify({
  session_id: session, transcript_path: join(cwd, "..", "transcript.jsonl"), cwd, hook_event_name: "SessionStart", source, scratchpad_dir: join(cwd, "..", "scratch"),
});
const claudeStop = (cwd, session, active = false) => JSON.stringify({
  session_id: session, transcript_path: join(cwd, "..", "transcript.jsonl"), cwd, hook_event_name: "Stop", stop_hook_active: active,
  last_assistant_message: "DEMO done.", permission_mode: "default", prompt_id: "0f0e0d0c-0b0a-4908-8706-050403020100", effort: { level: "high" },
  background_tasks: [], session_crons: [], scratchpad_dir: join(cwd, "..", "scratch"),
});
// Codex: the fields its reference names (developers.openai.com/codex/hooks, Common input fields, SessionStart, Stop), the
// same keys a live run of Codex 0.171 on Windows gave: no turn_id at SessionStart; at Stop, turn_id, stop_hook_active and
// last_assistant_message.
const codexStart = (cwd, session, source = "startup") => JSON.stringify({
  session_id: session, transcript_path: null, cwd, hook_event_name: "SessionStart", model: "demo-model", permission_mode: "default", source,
});
const codexStop = (cwd, session, turn, active = false) => JSON.stringify({
  session_id: session, transcript_path: null, cwd, hook_event_name: "Stop", model: "demo-model", permission_mode: "default", turn_id: turn,
  stop_hook_active: active, last_assistant_message: "DEMO done.",
});
const context = (out) => JSON.parse(out).hookSpecificOutput.additionalContext;
const hook = (agent) => ["--agent", agent];

describe("the work hook", () => {
  test("unreachable: start prints one context line, stop prints {}; a server that never answers costs at most the budget", async () => {
    const folder = repo();
    const s = settings({ [folder]: "demo-app" }, "http://127.0.0.1:9");
    const start = await run(hook("claude-code"), { stdin: claudeStart(folder, "sess-unreach"), env: { RHYTHM_WORK_HOOK_CONFIG: s.path } });
    assert.equal(start.code, 0);
    const tag = tagOf("claude-code", "sess-unreach");
    assert.equal(context(start.out), `Rhythm work hook: Rhythm could not be reached, so there is no brief. If you work a Rhythm ticket here, claim it with claim_work labelled "Outside/${tag} - Claude Code" and branch "feat-x", report with report_work, and close it with kind closing.`);
    assert.equal(last(s).decision, "unreachable");
    writeFileSync(join(folder, "a.txt"), "DEMO change\n");
    const stop = await run(hook("claude-code"), { stdin: claudeStop(folder, "sess-unreach"), env: { RHYTHM_WORK_HOOK_CONFIG: s.path } });
    assert.deepEqual([stop.code, stop.out], [0, "{}\n"]);

    const silent = await engine(() => "hang");
    const h = settings({ [folder]: "demo-app" }, silent.url);
    const hung = await run(hook("codex"), { stdin: codexStart(folder, "sess-hang"), env: { RHYTHM_WORK_HOOK_CONFIG: h.path } });
    assert.equal(hung.code, 0);
    assert.ok(hung.ms < 11000, `took ${hung.ms} ms`);
    assert.match(context(hung.out), /^Rhythm work hook: Rhythm could not be reached/);
    writeFileSync(join(folder, "b.txt"), "DEMO change\n");
    const hungStop = await run(hook("codex"), { stdin: codexStop(folder, "sess-hang", "turn-1"), env: { RHYTHM_WORK_HOOK_CONFIG: h.path } });
    assert.deepEqual([hungStop.code, hungStop.out], [0, "{}\n"]);
    assert.ok(hungStop.ms < 11000);
  });

  test("outside a switched-on folder: prints nothing at start, {} at stop, no network", async () => {
    const mapped = repo("demo-app"), other = repo("demo-other");
    const e = await engine();
    const s = settings({ [mapped]: "demo-app" }, e.url);
    for (const agent of ["claude-code", "codex"]) {
      const start = await run(hook(agent), { stdin: agent === "codex" ? codexStart(other, "s-out") : claudeStart(other, "s-out"), env: { RHYTHM_WORK_HOOK_CONFIG: s.path } });
      assert.deepEqual([start.code, start.out, start.err], [0, "", ""]);
      writeFileSync(join(other, `${agent}.txt`), "DEMO\n");
      const stop = await run(hook(agent), { stdin: agent === "codex" ? codexStop(other, "s-out", "t1") : claudeStop(other, "s-out"), env: { RHYTHM_WORK_HOOK_CONFIG: s.path } });
      assert.deepEqual([stop.code, stop.out], [0, "{}\n"]);
    }
    // A Claude session that started in the mapped folder and moved out of it, or the other way round, is not looked at.
    const moved = await run(hook("claude-code"), { stdin: claudeStart(mapped, "s-moved"), env: { RHYTHM_WORK_HOOK_CONFIG: s.path, CLAUDE_PROJECT_DIR: other } });
    assert.equal(moved.out, "");
    assert.equal(e.requests.length, 0);
    assert.equal(last(s).decision, "silent-folder");
  });

  test("inside a T3 thread: T3CODE_THREAD_ID (both agents) and Codex's originator variable print nothing", async () => {
    const folder = repo();
    const e = await engine();
    const s = settings({ [folder]: "demo-app" }, e.url);
    const cases = [["claude-code", { T3CODE_THREAD_ID: "thread-demo" }], ["codex", { T3CODE_THREAD_ID: "thread-demo" }], ["codex", { CODEX_INTERNAL_ORIGINATOR_OVERRIDE: "T3 Code" }]];
    for (const [agent, env] of cases) {
      const start = await run(hook(agent), { stdin: agent === "codex" ? codexStart(folder, "s-t3") : claudeStart(folder, "s-t3"), env: { RHYTHM_WORK_HOOK_CONFIG: s.path, ...env } });
      assert.deepEqual([start.code, start.out], [0, ""]);
      assert.equal(last(s).decision, "silent-t3");
      writeFileSync(join(folder, "t3.txt"), `DEMO ${agent}\n`);
      const stop = await run(hook(agent), { stdin: agent === "codex" ? codexStop(folder, "s-t3", "t1") : claudeStop(folder, "s-t3"), env: { RHYTHM_WORK_HOOK_CONFIG: s.path, ...env } });
      assert.deepEqual([stop.code, stop.out], [0, "{}\n"]);
      assert.equal(last(s).decision, "silent-t3");
    }
    // Claude Code's own originator is not T3's: the variable only counts for Codex.
    const claude = await run(hook("claude-code"), { stdin: claudeStart(folder, "s-t3b"), env: { RHYTHM_WORK_HOOK_CONFIG: s.path, CODEX_INTERNAL_ORIGINATOR_OVERRIDE: "T3 Code" } });
    assert.notEqual(claude.out, "");
    assert.equal(e.requests.length, 1);
  });

  test("resume: only this session's live claims, else nothing", async () => {
    const folder = repo();
    let mine = [];
    const e = await engine(() => ({ status: 200, body: view({ mine }) }));
    const s = settings({ [folder]: "demo-app" }, e.url);
    const env = { RHYTHM_WORK_HOOK_CONFIG: s.path };
    const none = await run(hook("claude-code"), { stdin: claudeStart(folder, "s-res", "resume"), env });
    assert.deepEqual([none.code, none.out], [0, ""]);
    assert.equal(last(s).decision, "silent-resume");
    const until = at(50);
    mine = [{ id: T1, title: "DEMO: add the export button", state: "active", branch: "feat-x", until }];
    const held = await run(hook("claude-code"), { stdin: claudeStart(folder, "s-res", "resume"), env });
    const tag = tagOf("claude-code", "s-res");
    assert.equal(context(held.out), `Rhythm work hook: this session still holds ${T1} "DEMO: add the export button" (Active, claim until ${clock(until)}) under "Outside/${tag} - Claude Code". Renew it with claim_work and your claim_id before it ends, and report and close it as your brief said.`);
    assert.equal(last(s).decision, "resume");
    assert.deepEqual(e.requests.at(-1).body, { project: "demo-app", branch: "feat-x", session: tag });
  });

  test("brief wording: full, no lane, no branch, unknown project, refused token, held title, more than 20 tickets", async () => {
    const folder = repo();
    let answer = { status: 200, body: view() };
    const e = await engine(() => answer);
    const s = settings({ [folder]: "demo-app" }, e.url);
    const env = { RHYTHM_WORK_HOOK_CONFIG: s.path };
    const tag = tagOf("claude-code", "s-brief");
    const head = (branchLine, step1) => [
      `Rhythm work brief (from the work hook, not from the person). ${branchLine}`,
      "To work a ticket of this project in this session:",
      `1. Claim it first: claim_work with its id, expected_revision (the revision you read), label "Outside/${tag} - Claude Code" and ${step1}. Keep the claim_id it answers.`,
      "2. Report as you go with report_work under that claim: kind receipt for each real step (outcome, links, decisions, ruled_out, remaining).",
      "3. When the ticket's work is done, report kind closing once. It moves the ticket to Review and ends your claim, and the owner checks the work under Needs you. Do not verify your own work.",
      "4. A claim lasts two hours: renew it with claim_work and your claim_id. If you stop before the work is done, release it with release_work.",
      "Never set a ticket's status with update_work. Never claim a ticket another claim holds. Rhythm refuses a claim on a ticket its dispatch has handed to a lead in T3.",
    ];
    const tail = "If your first message is from Rhythm dispatch, ignore this brief and follow that one.";
    const brief = async () => context((await run(hook("claude-code"), { stdin: claudeStart(folder, "s-brief"), env })).out);

    // No open lane on the branch.
    assert.equal(await brief(), [...head("This folder is Rhythm project demo-app, on branch feat-x.", 'branch "feat-x"'),
      "No ticket is open on branch feat-x. list_work project demo-app shows the project's tickets: claim one only when the person asks you to work on it.", tail].join("\n"));
    assert.equal(last(s).decision, "brief");

    // An open lane with each kind of ticket, and a claim of this session outside it.
    const [u1, u2, u3, r1] = [at(45), at(70), at(-30), at(90)];
    const X = (n) => `${n}0000000-0000-4000-8000-000000000000`;
    answer = { status: 200, body: view({
      lane: { branch: "feat-x", more: 0, tickets: [
        ticket(X(1), { state: "active", claim: { label: `Outside/${tag} - Claude Code`, mine: true, until: u1 } }),
        ticket(X(2), { state: "active", title: 'DEMO: the "quoted" one', claim: { label: "Outside/0badcafe - Codex", mine: false, until: u2 } }),
        ticket(X(3), { state: "active", ranOut: u3 }),
        ticket(X(4), { state: "review", check: "open" }),
        ticket(X(5), { state: "review", check: "notWorking" }),
        ticket(X(6), { state: "review" }),
        ticket(X(7), { state: "ready", dispatched: true }),
        ticket(X(8), { state: "backlog", waits: true }),
        ticket(X(9), { state: "ready", milestone: true, title: null }),
      ] },
      mine: [{ id: X(1), title: "DEMO: add the export button", state: "active", branch: "feat-x", until: u1 },
        { id: T2, title: "DEMO: elsewhere", state: "review", branch: "feat-y", until: r1 }],
    }) };
    assert.equal(await brief(), [...head("This folder is Rhythm project demo-app, on branch feat-x.", 'branch "feat-x"'),
      "Open work on branch feat-x:",
      `- ${X(1)} "DEMO: add the export button": Active, claimed by this session until ${clock(u1)}.`,
      `- ${X(2)} "DEMO: the 'quoted' one": Active, claimed by Outside/0badcafe - Codex until ${clock(u2)}.`,
      `- ${X(3)} "DEMO: add the export button": Active, its claim ran out at ${clock(u3)}: claim it again to continue.`,
      `- ${X(4)} "DEMO: add the export button": Review, waiting for the owner's check.`,
      `- ${X(5)} "DEMO: add the export button": Review, the owner marked it as not working: claim it to rework it here, then report closing again.`,
      `- ${X(6)} "DEMO: add the export button": Review, in review.`,
      `- ${X(7)} "DEMO: add the export button": Ready, worked by Rhythm's dispatch in T3: leave it to dispatch.`,
      `- ${X(8)} "DEMO: add the export button": Backlog (it waits on other work).`,
      `- ${X(9)} "(title held for review)": Ready (a milestone: the owner closes it).`,
      `This session also holds: ${T2} "DEMO: elsewhere" (Review, until ${clock(r1)}).`, tail].join("\n"));

    // More than 20: the first 20, then how many more and where to see them; a long title is cut to 80 characters.
    const long = "DEMO: " + "x".repeat(100);
    answer = { status: 200, body: view({ lane: { branch: "feat-x", more: 3, tickets: Array.from({ length: 20 }, (_, i) => ticket(`${String(i).padStart(8, "0")}-0000-4000-8000-000000000000`, { title: long })) } }) };
    const many = (await brief()).split("\n");
    assert.equal(many.filter((l) => l.startsWith("- ")).length, 20);
    assert.equal(many.at(-2), "… and 3 more: list_work project demo-app shows them.");
    assert.ok(many.some((l) => l.includes(`"${"DEMO: " + "x".repeat(73)}…"`)));

    // Unknown project, a refused token, work items off.
    answer = { status: 200, body: view({ project: null }) };
    assert.equal(await brief(), "Rhythm work hook: this folder is switched on for Rhythm project demo-app, which Rhythm does not know, so there is no brief. Tell the person to check the folder's project in the work hooks settings.");
    assert.equal(last(s).decision, "unknown-project");
    answer = { status: 401, body: { jsonrpc: "2.0", id: null, result: { isError: true, structuredContent: { error: { code: "unauthorized" } } } } };
    assert.equal(await brief(), "Rhythm work hook: Rhythm refused this hook's token, so there is no brief. Tell the person: the work hook's check command says why.");
    assert.equal(last(s).decision, "refused");
    answer = { status: 404, body: { jsonrpc: "2.0", id: null, result: { isError: true } } };
    assert.equal(await brief(), "Rhythm work hook: work items are off in Rhythm, so there is no brief.");
    // A stranger's 200 (a proxy, a sign-in page) is no answer.
    answer = { status: 200, body: "<html>sign in</html>" };
    assert.match(await brief(), /^Rhythm work hook: Rhythm could not be reached/);

    // No branch read: a detached HEAD.
    answer = { status: 200, body: view() };
    git(folder, "checkout", "-q", "--detach");
    assert.equal(await brief(), [...head("This folder is Rhythm project demo-app; its branch could not be read (no git checkout, or a detached HEAD).", "branch (the branch you work on)"),
      "No lane is listed without a branch: list_work project demo-app shows the project's tickets.", tail].join("\n"));
    assert.equal(e.requests.at(-1).body.branch, null);
    git(folder, "checkout", "-q", "feat-x");
    // The token went to the engine and nowhere else; each body was the engine's three members.
    assert.ok(e.requests.every((r) => r.auth === `Bearer ${TOKEN}` && r.path === "/work-hook" && r.method === "POST"));
    assert.ok(e.requests.every((r) => Object.keys(r.body).sort().join() === "branch,project,session"));
  });

  test("nudge once: asks after a changed turn with a claim and no receipt, then never twice; a receipt counts; an unwritable state never asks", async () => {
    const folder = repo();
    let mine = [], receipts = 0;
    const e = await engine(() => ({ status: 200, body: view({ mine, receipts }) }));
    const s = settings({ [folder]: "demo-app" }, e.url);
    const env = { RHYTHM_WORK_HOOK_CONFIG: s.path };
    const until = at(110);
    const claimed = [{ id: T1, title: "DEMO: add the export button", state: "active", branch: "feat-x", until }];
    const stop = async (active = false) => run(hook("claude-code"), { stdin: claudeStop(folder, "s-nudge", active), env });
    await run(hook("claude-code"), { stdin: claudeStart(folder, "s-nudge"), env });
    // The session claims a ticket and changes a file: asked once, with the words.
    mine = claimed;
    writeFileSync(join(folder, "work.txt"), "DEMO 1\n");
    const asked = await stop();
    assert.equal(asked.code, 0);
    assert.deepEqual(JSON.parse(asked.out), { decision: "block", reason: nudgeText(claimed, "feat-x") });
    assert.equal(JSON.parse(asked.out).reason, `Rhythm work hook: this turn changed the code on branch feat-x while this session holds ${T1} "DEMO: add the export button", and no receipt has been reported since. Report it now with report_work under that claim: kind receipt for what this turn did, or kind closing if the ticket's work is done. If this turn's work was not for that ticket, say so in one line instead. Then end your turn: Rhythm asks once per turn.`);
    assert.equal(last(s).decision, "asked");
    // The continuation stops again: never asked, with stop_hook_active and without it (a client that dropped it).
    writeFileSync(join(folder, "work.txt"), "DEMO 2\n");
    assert.equal((await stop(true)).out, "{}\n");
    // The last decision keeps the ones before it: the brief, then the ask, then the quiet continuation.
    assert.deepEqual(last(s).recent.map((r) => r.decision), ["brief", "asked", "quiet"]);
    assert.ok(last(s).recent.every((r) => Object.keys(r).sort().join() === "agent,at,decision,event"));
    await run(hook("claude-code"), { stdin: claudeStart(folder, "s-nudge2"), env });
    writeFileSync(join(folder, "work2.txt"), "DEMO\n");
    mine = claimed;
    const first = await run(hook("claude-code"), { stdin: claudeStop(folder, "s-nudge2"), env });
    assert.equal(JSON.parse(first.out).decision, "block");
    writeFileSync(join(folder, "work2.txt"), "DEMO again\n");
    assert.equal((await run(hook("claude-code"), { stdin: claudeStop(folder, "s-nudge2", false), env })).out, "{}\n");
    // A receipt reported since: a changed turn is not asked about.
    receipts = 1;
    writeFileSync(join(folder, "work.txt"), "DEMO 3\n");
    assert.equal((await stop()).out, "{}\n");
    // A new turn that changed the code with no receipt since asks again.
    writeFileSync(join(folder, "work.txt"), "DEMO 4\n");
    assert.equal(JSON.parse((await stop()).out).decision, "block");
    // A turn that changed nothing is not asked about.
    assert.equal((await stop(true)).out, "{}\n");
    assert.equal((await stop()).out, "{}\n");
    // nudge off: briefs only.
    const quietSettings = settings({ [folder]: "demo-app" }, e.url, { nudge: "off" });
    await run(hook("claude-code"), { stdin: claudeStart(folder, "s-off"), env: { RHYTHM_WORK_HOOK_CONFIG: quietSettings.path } });
    writeFileSync(join(folder, "off.txt"), "DEMO\n");
    assert.equal((await run(hook("claude-code"), { stdin: claudeStop(folder, "s-off"), env: { RHYTHM_WORK_HOOK_CONFIG: quietSettings.path } })).out, "{}\n");
  });

  test("Codex: the same turn_id never asks twice", async () => {
    const folder = repo();
    const claimed = [{ id: T1, title: "DEMO: add the export button", state: "active", branch: "feat-x", until: at(100) }];
    const e = await engine(() => ({ status: 200, body: view({ mine: claimed }) }));
    const s = settings({ [folder]: "demo-app" }, e.url);
    const env = { RHYTHM_WORK_HOOK_CONFIG: s.path };
    await run(hook("codex"), { stdin: codexStart(folder, "s-codex"), env });
    writeFileSync(join(folder, "c.txt"), "DEMO 1\n");
    assert.equal(JSON.parse((await run(hook("codex"), { stdin: codexStop(folder, "s-codex", "turn-7"), env })).out).decision, "block");
    // The continuation's stop, as live Codex sends it: the same turn id with stop_hook_active true. It clears the ask.
    writeFileSync(join(folder, "c.txt"), "DEMO 2\n");
    assert.equal((await run(hook("codex"), { stdin: codexStop(folder, "s-codex", "turn-7", true), env })).out, "{}\n");
    writeFileSync(join(folder, "c.txt"), "DEMO 3\n");
    assert.equal((await run(hook("codex"), { stdin: codexStop(folder, "s-codex", "turn-7"), env })).out, "{}\n");
    writeFileSync(join(folder, "c.txt"), "DEMO 4\n");
    assert.equal(JSON.parse((await run(hook("codex"), { stdin: codexStop(folder, "s-codex", "turn-8"), env })).out).decision, "block");
  });

  test("an unwritable state never asks", { skip: process.getuid?.() === 0 && "root writes anywhere" }, async () => {
    const folder = repo();
    let mine = [];
    const claimed = [{ id: T1, title: "DEMO: add the export button", state: "active", branch: "feat-x", until: at(100) }];
    const e = await engine(() => ({ status: 200, body: view({ mine }) }));
    const s = settings({ [folder]: "demo-app" }, e.url);
    const env = { RHYTHM_WORK_HOOK_CONFIG: s.path };
    await run(hook("claude-code"), { stdin: claudeStart(folder, "s-ro"), env });
    const folderOfStates = join(s.dir, "work-hooks-state");
    const [file] = readdirSync(folderOfStates).map((n) => join(folderOfStates, n));
    // The state can be read but not written: a read-only file (Windows refuses to rename over it), a folder that takes no
    // new file (elsewhere).
    const lock = (on) => (process.platform === "win32" ? chmodSync(file, on ? 0o444 : 0o644) : chmodSync(folderOfStates, on ? 0o500 : 0o700));
    lock(true);
    try {
      mine = claimed;
      writeFileSync(join(folder, "ro.txt"), "DEMO\n");
      const stop = await run(hook("claude-code"), { stdin: claudeStop(folder, "s-ro"), env });
      assert.deepEqual([stop.code, stop.out], [0, "{}\n"]);
      assert.equal(last(s).decision, "quiet");
    } finally { lock(false); }
    // Writable again, the same turn's change is asked about: only the failed write kept it quiet.
    assert.equal(JSON.parse((await run(hook("claude-code"), { stdin: claudeStop(folder, "s-ro"), env })).out).decision, "block");
  });

  test("no claim: silent; no change: silent and no network while no claim is held; not a git repo: silent at stop", async () => {
    const folder = repo();
    const e = await engine(() => ({ status: 200, body: view() }));
    const s = settings({ [folder]: "demo-app" }, e.url);
    const env = { RHYTHM_WORK_HOOK_CONFIG: s.path };
    await run(hook("claude-code"), { stdin: claudeStart(folder, "s-none"), env });
    const asked = e.requests.length;
    assert.equal((await run(hook("claude-code"), { stdin: claudeStop(folder, "s-none"), env })).out, "{}\n");
    assert.equal(e.requests.length, asked, "no change and no claim: no call");
    writeFileSync(join(folder, "n.txt"), "DEMO\n");
    assert.equal((await run(hook("claude-code"), { stdin: claudeStop(folder, "s-none"), env })).out, "{}\n");
    assert.equal(e.requests.length, asked + 1, "a changed turn looks once for a claim");
    // A folder with no checkout: the brief says so, and the end of a turn never asks.
    const plain = temp("plain");
    const p = settings({ [plain]: "demo-app" }, e.url);
    const start = await run(hook("claude-code"), { stdin: claudeStart(plain, "s-plain"), env: { RHYTHM_WORK_HOOK_CONFIG: p.path } });
    assert.match(context(start.out), /its branch could not be read \(no git checkout, or a detached HEAD\)/);
    writeFileSync(join(plain, "x.txt"), "DEMO\n");
    assert.equal((await run(hook("claude-code"), { stdin: claudeStop(plain, "s-plain"), env: { RHYTHM_WORK_HOOK_CONFIG: p.path } })).out, "{}\n");
  });

  test("renewal clause when a claim ends within 30 minutes", async () => {
    const soon = at(20), later = at(90);
    const claims = [{ id: T1, title: "DEMO: add the export button", state: "active", branch: "feat-x", until: soon },
      { id: T2, title: "DEMO: fix the empty state", state: "active", branch: "feat-x", until: later }];
    const text = nudgeText(claims, "feat-x");
    assert.ok(text.includes(`holds ${T1} "DEMO: add the export button" and ${T2} "DEMO: fix the empty state", and no receipt`));
    assert.ok(text.endsWith(`Then end your turn: Rhythm asks once per turn. Your claim on ${T1} ends at ${clock(soon)}: renew it with claim_work and your claim_id.`));
    assert.ok(!text.includes(`Your claim on ${T2}`));
    const four = [1, 2, 3, 4].map((i) => ({ ...claims[1], id: `${i}${T2.slice(1)}` }));
    assert.ok(nudgeText(four, null).includes(`this turn changed the code while this session holds ${four[0].id} "DEMO: fix the empty state", ${four[1].id} "DEMO: fix the empty state", ${four[2].id} "DEMO: fix the empty state" and 1 more, and no receipt`));
  });

  test("settings: off, wrong values, RHYTHM_WORK_HOOK=off, relative folders refused, plain http past loopback refused", async () => {
    const folder = repo();
    const e = await engine();
    const off = (more, env = {}) => {
      const s = settings({ [folder]: "demo-app" }, e.url, more);
      return loadWorkConfig({ RHYTHM_WORK_HOOK_CONFIG: s.path, ...env });
    };
    assert.equal(loadWorkConfig({ RHYTHM_WORK_HOOK_CONFIG: join(temp("none"), "work-hooks.json") }).why, "no settings file");
    assert.equal(off({ work: "off" }).why, 'work is not "on"');
    assert.equal(off({ work: true }).on, false);
    assert.equal(off({}, { RHYTHM_WORK_HOOK: "off" }).why, "RHYTHM_WORK_HOOK is off for this run");
    assert.match(off({ engineUrl: "http://192.0.2.10:8181" }).why, /unencrypted past this computer/);
    assert.equal(off({ engineUrl: "http://192.0.2.10:8181", allowPlainHttp: true }).on, true);
    assert.match(off({ engineUrl: "https://user:pw@rhythm.example.invalid" }).why, /credentials/);
    assert.match(off({ tokenFile: "relative/token" }).why, /tokenFile/);
    assert.match(off({ folders: { "relative/demo-app": "demo-app" } }).why, /full path/);
    assert.match(off({ folders: ["*"] }).why, /folders maps/);
    assert.match(off({ folders: {} }).why, /1 to 50/);
    assert.match(off({ folders: { [folder]: "Demo App" } }).why, /slug/);
    assert.match(off({ nudge: "sometimes" }).why, /nudge/);
    assert.match(off({ nudges: "off" }).why, /nudges is no work hook setting/);
    const on = off({});
    assert.equal(on.on, true);
    assert.equal(on.url.pathname, "/work-hook");
    // A wrong setting turns the hook off with one stderr line, and it still exits 0 and says nothing to the client.
    const s = settings({ [folder]: "demo-app" }, e.url, { folders: { "relative/demo-app": "demo-app" } });
    const wrong = await run(hook("claude-code"), { stdin: claudeStart(folder, "s-wrong"), env: { RHYTHM_WORK_HOOK_CONFIG: s.path } });
    assert.deepEqual([wrong.code, wrong.out], [0, ""]);
    assert.equal(wrong.err.trim().split("\n").length, 1);
    assert.match(wrong.err, /^rhythm work hook: off: each folder in folders must be a full path\./);
    const variable = settings({ [folder]: "demo-app" }, e.url);
    const offRun = await run(hook("claude-code"), { stdin: claudeStart(folder, "s-var"), env: { RHYTHM_WORK_HOOK_CONFIG: variable.path, RHYTHM_WORK_HOOK: "off" } });
    assert.deepEqual([offRun.code, offRun.out, offRun.err], [0, "", ""]);
    assert.equal(last(variable).decision, "silent-off");
    assert.equal(e.requests.length, 0);
  });

  test("windows paths: drive letters and backslashes in the folder map; case-insensitive match on win32", { skip: process.platform !== "win32" && "needs win32 path semantics" }, async () => {
    const folder = repo("Demo-App");
    const e = await engine(() => ({ status: 200, body: view() }));
    const backslashes = folder.replace(/\//g, "\\");
    const config = { folders: [[backslashes.toUpperCase(), "demo-app"], [`${backslashes}\\sub`, "demo-sub"]] };
    assert.equal(projectFor([folder.toLowerCase()], config), "demo-app");
    mkdirSync(join(folder, "sub"));
    assert.equal(projectFor([join(folder, "sub", ".")], config), "demo-sub");
    // Claude Code hands a shell hook its start folder with forward slashes and cwd with backslashes (seen on the client).
    const s = settings({ [backslashes.toLowerCase()]: "demo-app" }, e.url);
    const start = await run(hook("claude-code"), { stdin: claudeStart(folder, "s-win"), env: { RHYTHM_WORK_HOOK_CONFIG: s.path, CLAUDE_PROJECT_DIR: folder.replace(/\\/g, "/") } });
    assert.match(context(start.out), /This folder is Rhythm project demo-app, on branch feat-x\./);
  });

  test("tag and label: deterministic per agent and session; 8 hex; label under 120", () => {
    const a = tagOf("claude-code", "0b5c7a7e-2d36-4b8e-9d1c-3e1f00aa0001");
    assert.equal(a, tagOf("claude-code", "0b5c7a7e-2d36-4b8e-9d1c-3e1f00aa0001"));
    assert.notEqual(a, tagOf("codex", "0b5c7a7e-2d36-4b8e-9d1c-3e1f00aa0001"));
    assert.notEqual(a, tagOf("claude-code", "0b5c7a7e-2d36-4b8e-9d1c-3e1f00aa0002"));
    assert.match(a, /^[0-9a-f]{8}$/);
    assert.equal(labelOf("claude-code", a), `Outside/${a} - Claude Code`);
    assert.equal(labelOf("codex", a), `Outside/${a} - Codex`);
    for (const agent of Object.keys(WORK_AGENTS)) assert.ok(labelOf(agent, a).length <= 120);
    assert.equal(titleOf("DEMO: a\u0007 \"b\"\nsecond line"), "DEMO: a 'b'");
    assert.equal(titleOf(null), "(title held for review)");
  });

  test("titles reach a model without separators or bidirectional, zero-width and format characters", () => {
    const unseen = [0x2028, 0x2029, 0x200e, 0x200f, 0x202a, 0x202b, 0x202c, 0x202d, 0x202e, 0x2066, 0x2067, 0x2068, 0x2069, 0xfeff, 0x85, 0x1b,
      0x061c, 0x200b, 0x200c, 0x200d, 0x2060, 0x2061, 0x2062, 0x2063, 0x2064]
      .map((c) => String.fromCodePoint(c));
    assert.equal(titleOf(`DEMO: ${unseen.join("a")}b`), `DEMO: ${"a".repeat(unseen.length - 1)}b`);
    const [bom, rlo, ls] = [0xfeff, 0x202e, 0x2028].map((c) => String.fromCodePoint(c));
    assert.equal(titleOf(`${bom}DEMO: tidy${rlo} the footer${ls}and more`), "DEMO: tidy the footerand more");
  });

  test("never exits non-zero, never writes 2, never prints the token", async () => {
    const folder = repo();
    const claimed = [{ id: T1, title: "DEMO: add the export button", state: "active", branch: "feat-x", until: at(100) }];
    const e = await engine((_, n) => (n % 3 === 0 ? { status: 503, body: {} } : { status: 200, body: view({ mine: claimed }) }));
    const s = settings({ [folder]: "demo-app" }, e.url);
    const env = { RHYTHM_WORK_HOOK_CONFIG: s.path };
    const inputs = [claudeStart(folder, "s-tok"), claudeStop(folder, "s-tok"), "not json", "[]", JSON.stringify({ hook_event_name: "Stop" }),
      JSON.stringify({ session_id: "s-tok", cwd: folder, hook_event_name: "UserPromptSubmit" }), codexStart(folder, "s-tok"), codexStop(folder, "s-tok", "t1", true)];
    for (const stdin of inputs) {
      writeFileSync(join(folder, "tok.txt"), stdin);
      for (const agent of ["claude-code", "codex", "gemini"]) {
        const r = await run(hook(agent), { stdin, env });
        assert.equal(r.code, 0, `${agent} ${stdin}`);
        assert.ok(!r.out.includes(TOKEN) && !r.err.includes(TOKEN));
      }
    }
    const checked = await run(["check"], { env });
    assert.ok(!checked.out.includes(TOKEN) && !checked.err.includes(TOKEN));
    for (const state of states(s)) assert.ok(!state.includes(TOKEN));
    assert.ok(!readFileSync(join(s.dir, "work-hooks-last.json"), "utf8").includes(TOKEN));
    // The usage line of a wrong command is the only non-zero exit, and it is no hook.
    assert.equal((await run(["nonsense"])).code, 1);
  });

  test("check and brief say what a session here would get, never the token or a title", async () => {
    const folder = repo();
    const e = await engine((body) => ({ status: 200, body: body.project === "demo-app" ? view({ lane: { branch: "feat-x", more: 0, tickets: [ticket(T1)] } }) : view({ project: null }) }));
    const s = settings({ [folder]: "demo-app", [join(temp("x"), "demo-gone")]: "demo-gone" }, e.url);
    const env = { RHYTHM_WORK_HOOK_CONFIG: s.path };
    const checked = await new Promise((done) => {
      const child = spawn(process.execPath, [HOOK, "check"], { env: cleanEnv(env), cwd: folder, windowsHide: true });
      let out = "";
      child.stdout.on("data", (c) => (out += c));
      child.on("close", (code) => done({ code, out }));
    });
    assert.equal(checked.code, 1);
    assert.match(checked.out, /^settings: /);
    assert.match(checked.out, /token: read from its file/);
    assert.match(checked.out, /endpoint: demo-app: project known/);
    assert.match(checked.out, /endpoint: demo-gone: project unknown/);
    assert.match(checked.out, /here: project demo-app, branch feat-x/);
    assert.ok(!checked.out.includes("DEMO: add the export button"));
    assert.ok(e.requests.every((r) => r.body.session === "00000000" && r.body.branch === null));
    const briefed = await new Promise((done) => {
      const child = spawn(process.execPath, [HOOK, "brief", "--agent", "codex"], { env: cleanEnv({ ...env, T3CODE_THREAD_ID: "thread-demo" }), cwd: folder, windowsHide: true });
      let out = "";
      child.stdout.on("data", (c) => (out += c));
      child.on("close", (code) => done({ code, out }));
    });
    assert.equal(briefed.code, 0);
    assert.match(briefed.out, /label "Outside\/00000000 - Codex" and branch "feat-x"/);
    assert.match(briefed.out, /This shell is inside T3, where a session gets no brief at all\./);
    assert.equal(states(s).length, 0, "brief writes no state");
  });

  test("the examples register SessionStart and Stop for each client, under its own agent, with no matcher and no secret", () => {
    const examples = here("../harness/hooks/examples/");
    for (const [agent, name] of [["claude-code", "claude-code.work.settings.example.json"], ["codex", "codex.work.hooks.example.json"]]) {
      const { hooks } = JSON.parse(readFileSync(join(examples, name), "utf8"));
      assert.deepEqual(Object.keys(hooks), ["SessionStart", "Stop"], name);
      for (const event of Object.keys(hooks)) {
        const [group] = hooks[event];
        assert.equal(group.matcher, undefined, `${name} ${event}: the hook decides by source itself`);
        const [entry] = group.hooks;
        const line = [entry.command, ...(entry.args ?? [])].join(" ");
        assert.ok(line.startsWith("node ") && line.endsWith(`rhythm-work-hook.mjs --agent ${agent}`), line);
        // The entry's own timeout outlasts the hook's own budget, so the client never cuts it off first.
        assert.ok(entry.timeout * 1000 > 10000, name);
      }
      assert.ok(!/bearer|authorization|tokenFile/i.test(JSON.stringify(hooks)), name);
    }
    const config = JSON.parse(readFileSync(join(examples, "work-hooks.config.example.json"), "utf8"));
    assert.equal(config.work, "on");
    assert.ok(Object.values(config.folders).every((slug) => /^[a-z0-9][a-z0-9-]{0,63}$/.test(slug)));
  });

  test("capture hook unaffected: rhythm-hook.mjs output and files unchanged with work-hooks.json present", async () => {
    const folder = repo();
    const dir = temp("capture");
    const capture = join(dir, "hooks.json");
    writeFileSync(capture, JSON.stringify({ capture: "on", engineUrl: "http://127.0.0.1:9", tokenFile: join(dir, "capture_token"), folders: [folder] }));
    const workSettings = join(dir, "work-hooks.json");
    writeFileSync(workSettings, JSON.stringify({ work: "on", engineUrl: "http://127.0.0.1:9", tokenFile: join(dir, "t"), folders: { [folder]: "demo-app" } }));
    const before = readdirSync(dir).sort();
    const r = await new Promise((done) => {
      const child = spawn(process.execPath, [CAPTURE_HOOK, "--agent", "claude-code"], { env: cleanEnv({ RHYTHM_HOOK_CONFIG: capture }), windowsHide: true });
      let out = "";
      child.stdout.on("data", (c) => (out += c));
      child.on("close", (code) => done({ code, out }));
      child.stdin.end(JSON.stringify({ session_id: "s-cap", cwd: folder, hook_event_name: "Stop", stop_hook_active: false, last_assistant_message: "DEMO short." }));
    });
    assert.deepEqual([r.code, r.out], [0, "{}\n"]);
    assert.ok(!readdirSync(dir).some((n) => n.startsWith("work-hooks-")), "the capture hook writes no work hook file");
    assert.deepEqual(readdirSync(dir).filter((n) => !n.startsWith("hooks-")).sort(), before);
    assert.equal(readFileSync(workSettings, "utf8").includes('"work":"on"'), true);
  });
});
