// The work hooks (work-hooks.md): a session a person runs outside T3, in a folder they switched on, gets a short brief from
// Rhythm when it starts and is asked once, at the end of a turn that changed the code while it holds a claim and reported
// nothing since, to report what it did. Everything here is the hook's side: the settings, the folder map, the git
// fingerprint, the session's own state on this computer, the one call (POST /work-hook with a work-hook token) and every
// word it prints. Nothing runs until a person has pasted the entries into a client's settings and written a settings file
// saying work "on". It reuses the capture hook's call, token reading and folder check, and changes neither.

import { execFile } from "node:child_process";
import { createHash, randomBytes } from "node:crypto";
import { lstatSync, mkdirSync, readdirSync, readFileSync, realpathSync, renameSync, rmSync, statSync, writeFileSync } from "node:fs";
import { homedir } from "node:os";
import { dirname, isAbsolute, join, relative, resolve } from "node:path";

import { AGENTS } from "./agents.mjs";
import { captureUrl, DEFAULT_ENGINE, folderAllowed, post, readToken } from "./core.mjs";

// The two clients a work hook runs in, and what each differs in (work-hooks.md, Set it up). Every event and field was
// read from the client's own reference and checked on the client itself (Claude Code, and Codex 0.171 on Windows); the
// folders and the session are the capture hook's own (agents.mjs).
export const WORK_AGENTS = Object.freeze({
  "claude-code": {
    label: "Claude Code",
    folders: AGENTS["claude-code"].folders,
    session: AGENTS["claude-code"].session,
    // Claude Code names no turn: stop_hook_active and the state's nudged flag keep a continuation from asking again.
    turn: () => null,
    originator: false,
  },
  codex: {
    label: "Codex",
    folders: AGENTS.codex.folders,
    session: AGENTS.codex.session,
    // A continuation's Stop carries the turn_id of the Stop that asked, with stop_hook_active true (seen live).
    turn: (input) => (typeof input.turn_id === "string" && input.turn_id ? input.turn_id : null),
    // T3 starts its Codex app-server with this variable; a hook Codex starts may inherit it.
    originator: true,
  },
});

export const START_MS = 4000;
export const STOP_MS = 3000;
export const GIT_MS = 3000;
export const BUDGET_MS = 10000;
const STATE_DAYS = 14;
const PRUNE_PER_RUN = 20;
const MAX_PATHS = 500;
const SLUG = /^[a-z0-9][a-z0-9-]{0,63}$/;
const SETTINGS = new Set(["work", "engineUrl", "tokenFile", "folders", "nudge", "allowPlainHttp"]);

const sha = (text) => createHash("sha256").update(text).digest("hex");
const expand = (path) => (path === "~" || path.startsWith("~/") || path.startsWith("~\\") ? join(homedir(), path.slice(1)) : path);
const real = (path) => {
  try {
    return realpathSync.native(path);
  } catch {
    return resolve(path);
  }
};
const within = (root, folder) => {
  const rel = relative(real(root), real(folder));
  return rel === "" || (!rel.startsWith("..") && !isAbsolute(rel));
};

export const workConfigPath = (env) => env.RHYTHM_WORK_HOOK_CONFIG || join(homedir(), ".config", "rhythm", "work-hooks.json");

// The settings, or {on: false, why}. Off is every state but a file a person wrote saying work "on" with what it needs, so a
// wrong setting turns the hook off rather than asking somewhere unintended. found: the settings file exists, so its folder
// can hold the last decision.
export function loadWorkConfig(env = process.env) {
  const path = workConfigPath(env);
  const off = (why, wrong = false, found = true) => ({ path, dir: dirname(path), on: false, why, wrong, found });
  let raw;
  try {
    raw = JSON.parse(readFileSync(path, "utf8"));
  } catch (e) {
    return e?.code === "ENOENT" ? off("no settings file", false, false) : off("the settings file cannot be read as JSON", true);
  }
  if (raw === null || typeof raw !== "object" || Array.isArray(raw)) return off("the settings file is not one JSON object", true);
  if (raw.work !== "on") return off('work is not "on"');
  if (env.RHYTHM_WORK_HOOK === "off") return off("RHYTHM_WORK_HOOK is off for this run");
  const unknown = Object.keys(raw).find((k) => !SETTINGS.has(k));
  if (unknown !== undefined) return off(`${unknown} is no work hook setting`, true);
  if (raw.allowPlainHttp !== undefined && typeof raw.allowPlainHttp !== "boolean") return off("allowPlainHttp is true or false", true);
  const target = captureUrl(raw.engineUrl ?? DEFAULT_ENGINE, raw.allowPlainHttp);
  if (target.problem) return off(target.problem, true);
  target.url.pathname = "/work-hook";
  if (typeof raw.tokenFile !== "string" || !isAbsolute(expand(raw.tokenFile))) return off("tokenFile must be a full path to the work-hook token's file", true);
  const map = raw.folders;
  if (map === null || typeof map !== "object" || Array.isArray(map)) return off("folders maps each folder's full path to a project's slug", true);
  const entries = Object.entries(map);
  if (entries.length < 1 || entries.length > 50) return off("folders lists 1 to 50 folders", true);
  // A relative folder would mean whichever folder the agent runs in, and so every one of them.
  for (const [folder, slug] of entries) {
    if (!isAbsolute(expand(folder))) return off("each folder in folders must be a full path", true);
    if (typeof slug !== "string" || !SLUG.test(slug)) return off("each folder in folders maps to a project's slug (a-z, 0-9 and -)", true);
  }
  if (raw.nudge !== undefined && raw.nudge !== "on" && raw.nudge !== "off") return off('nudge is "on" or "off"', true);
  return {
    path, dir: dirname(path), on: true, found: true, url: target.url, tokenFile: expand(raw.tokenFile),
    folders: entries.map(([folder, slug]) => [expand(folder), slug]), nudge: raw.nudge ?? "on",
  };
}

// The project of a session's folders: every one must be in or under a listed folder (the capture hook's own check), and the
// project is the slug of the deepest listed folder holding the folder it is in now. No match: none.
export function projectFor(folders, config) {
  const roots = config.folders.map(([folder]) => folder);
  if (!folderAllowed(folders, { folders: roots })) return null;
  const now = folders[folders.length - 1];
  let best = null;
  for (const [folder, slug] of config.folders)
    if (within(folder, now) && (best === null || real(folder).length > real(best.folder).length)) best = { folder, slug };
  return best?.slug ?? null;
}

export const tagOf = (agent, session) => sha(`${agent}:${session}`).slice(0, 8);
export const labelOf = (agent, tag) => `Outside/${tag} - ${WORK_AGENTS[agent].label}`;

// Inside a thread T3 runs (its Claude threads, its terminals), or a Codex app-server T3 started: dispatch briefs its own
// agents and every T3 thread is on Agent Team already, so the hook says nothing there.
export function insideT3(agent, env) {
  if (typeof env.T3CODE_THREAD_ID === "string" && env.T3CODE_THREAD_ID.trim()) return true;
  return WORK_AGENTS[agent]?.originator === true && typeof env.CODEX_INTERNAL_ORIGINATOR_OVERRIDE === "string"
    && env.CODEX_INTERNAL_ORIGINATOR_OVERRIDE.startsWith("T3");
}

// A branch as the engine takes one, or null.
const branchOk = (name) => (typeof name === "string" && name.length >= 1 && name.length <= 200 && !/[\s\u0000-\u001f\u007f]/.test(name) ? name : null);

// The checkout's top folder and branch from its .git, for when git cannot run: a folder's HEAD, or a worktree's gitdir file
// and its HEAD. A detached HEAD has no branch.
export function gitRoot(cwd) {
  let folder = resolve(cwd);
  for (;;) {
    const dot = join(folder, ".git");
    try {
      const kind = lstatSync(dot);
      let head;
      if (kind.isDirectory()) head = join(dot, "HEAD");
      else {
        const line = readFileSync(dot, "utf8").trim();
        const gitdir = line.startsWith("gitdir:") ? line.slice(7).trim() : null;
        head = gitdir ? join(resolve(folder, gitdir), "HEAD") : null;
      }
      let branch = null;
      try {
        const ref = head ? readFileSync(head, "utf8").trim() : "";
        branch = ref.startsWith("ref: refs/heads/") ? branchOk(ref.slice(16)) : null;
      } catch {
        branch = null;
      }
      return { root: folder, branch };
    } catch {
      const up = dirname(folder);
      if (up === folder) return null;
      folder = up;
    }
  }
}

function runGit(cwd, timeoutMs) {
  return new Promise((done) => {
    execFile("git", ["--no-optional-locks", "status", "--porcelain=v2", "--branch", "-z", "--untracked-files=normal"],
      { cwd, timeout: timeoutMs, windowsHide: true, maxBuffer: 16 * 1024 * 1024, encoding: "buffer" },
      (error, stdout) => done(error ? null : stdout.toString("utf8")));
  });
}

// The branch and the fingerprint of the checkout (a turn did real work when the fingerprint moved): one git status, its
// header lines and change list, and each listed path's size and modification time (the first 500 paths; past that, their
// count), so a second edit to a file already modified counts too. No git, or git failed: the branch from .git and no
// fingerprint, so the hook never asks.
export async function gitState(cwd, timeoutMs = GIT_MS) {
  const found = gitRoot(cwd);
  if (!found) return { branch: null, fingerprint: null };
  const out = await runGit(cwd, timeoutMs);
  if (out === null) return { branch: found.branch, fingerprint: null };
  const parts = out.split("\0");
  let oid = "";
  let branch = null;
  const paths = [];
  for (let i = 0; i < parts.length; i++) {
    const entry = parts[i];
    if (!entry) continue;
    if (entry.startsWith("# branch.oid ")) oid = entry;
    else if (entry.startsWith("# branch.head ")) branch = entry.slice(14) === "(detached)" ? null : branchOk(entry.slice(14));
    else if (entry.startsWith("1 ")) paths.push(entry.split(" ").slice(8).join(" "));
    else if (entry.startsWith("2 ")) {
      paths.push(entry.split(" ").slice(9).join(" "));
      i++; // the path it was renamed or copied from
    } else if (entry.startsWith("u ")) paths.push(entry.split(" ").slice(10).join(" "));
    else if (entry.startsWith("? ")) paths.push(entry.slice(2));
  }
  const hash = createHash("sha256").update(oid).update("\0").update(out);
  for (const path of paths.slice(0, MAX_PATHS)) {
    try {
      const s = statSync(join(found.root, path));
      hash.update(`\0${path}\0${s.size}\0${s.mtimeMs}`);
    } catch {
      hash.update(`\0${path}\0-`);
    }
  }
  if (paths.length > MAX_PATHS) hash.update(`\0+${paths.length - MAX_PATHS}`);
  return { branch, fingerprint: hash.digest("hex") };
}

// The one call: POST /work-hook with the work-hook token. Answers {kind: view|refused|off|unreachable, view?, status}: only
// the engine's own answer (its shape) is a view, since anything on the way can answer 200.
export async function ask(config, body, timeoutMs) {
  const token = readToken(config);
  if (!token) return { kind: "refused", status: 0, error: "no_token" };
  const answer = await post(config.url, token, body, timeoutMs);
  const view = answer.answer;
  if (answer.status === 200 && view && typeof view === "object" && Array.isArray(view.mine) && Number.isInteger(view.receipts)
    && typeof view.asOf === "string" && "project" in view && "lane" in view) return { kind: "view", view, status: 200 };
  if (answer.status === 401 || answer.status === 403) return { kind: "refused", status: answer.status, code: answer.answer?.result?.structuredContent?.error?.code };
  if (answer.status === 404) return { kind: "off", status: 404 };
  return { kind: "unreachable", status: answer.status, error: answer.error };
}

// ---- the words ----

const STATES = { backlog: "Backlog", ready: "Ready", active: "Active", review: "Review", done: "Done", cancelled: "Cancelled" };
const stateWord = (state) => STATES[state] ?? String(state);

// What never reaches a model from a title or a label: control characters, the line and paragraph separators, and the
// bidirectional, zero-width and other format characters that can make a line read other than it is.
const UNSEEN = [[0x00, 0x1f], [0x7f, 0x9f], [0x061c, 0x061c], [0x200b, 0x200f], [0x2028, 0x2029], [0x202a, 0x202e], [0x2060, 0x2064],
  [0x2066, 0x2069], [0xfeff, 0xfeff]];
const seen = (text) => [...text].filter((ch) => !UNSEEN.some(([low, high]) => ch.codePointAt(0) >= low && ch.codePointAt(0) <= high)).join("");

// A title as a brief names it: its first line, none of those characters, double quotes turned single, at most 80 characters.
export function titleOf(title) {
  if (typeof title !== "string") return "(title held for review)";
  const line = seen(title.split("\n")[0]).replace(/"/g, "'").trim();
  const chars = [...line];
  return chars.length > 80 ? `${chars.slice(0, 79).join("")}…` : line;
}
const labelText = (label) => [...seen(String(label)).replace(/"/g, "'")].slice(0, 120).join("");

// <HH:MM> on this computer's clock.
export function clock(iso) {
  const at = new Date(iso);
  if (Number.isNaN(at.getTime())) return "??:??";
  return `${String(at.getHours()).padStart(2, "0")}:${String(at.getMinutes()).padStart(2, "0")}`;
}

function ticketLine(t) {
  let detail = "";
  if (t.dispatched) detail = ", worked by Rhythm's dispatch in T3: leave it to dispatch";
  else if (t.claim?.mine) detail = `, claimed by this session until ${clock(t.claim.until)}`;
  else if (t.claim) detail = `, claimed by ${labelText(t.claim.label)} until ${clock(t.claim.until)}`;
  else if (t.ranOut && t.state === "active") detail = `, its claim ran out at ${clock(t.ranOut)}: claim it again to continue`;
  else if (t.state === "review" && t.check === "open") detail = ", waiting for the owner's check";
  else if (t.state === "review" && t.check === "notWorking")
    detail = ", the owner marked it as not working: claim it to rework it here, then report closing again";
  else if (t.state === "review") detail = ", in review";
  const waits = t.waits ? " (it waits on other work)" : "";
  const milestone = t.milestone ? " (a milestone: the owner closes it)" : "";
  return `- ${t.id} "${titleOf(t.title)}": ${stateWord(t.state)}${detail}${waits}${milestone}.`;
}

// The full brief (sources startup, clear, fork, compact and any unknown one), word for word as work-hooks.md gives it.
export function briefText(view, { slug, branch, agent, tag }) {
  const label = labelOf(agent, tag);
  const lines = [
    branch
      ? `Rhythm work brief (from the work hook, not from the person). This folder is Rhythm project ${slug}, on branch ${branch}.`
      : `Rhythm work brief (from the work hook, not from the person). This folder is Rhythm project ${slug}; its branch could not be read (no git checkout, or a detached HEAD).`,
    "To work a ticket of this project in this session:",
    `1. Claim it first: claim_work with its id, expected_revision (the revision you read), label "${label}" and ${branch ? `branch "${branch}"` : "branch (the branch you work on)"}. Keep the claim_id it answers.`,
    "2. Report as you go with report_work under that claim: kind receipt for each real step (outcome, links, decisions, ruled_out, remaining).",
    "3. When the ticket's work is done, report kind closing once. It moves the ticket to Review and ends your claim, and the owner checks the work under Needs you. Do not verify your own work.",
    "4. A claim lasts two hours: renew it with claim_work and your claim_id. If you stop before the work is done, release it with release_work.",
    "Never set a ticket's status with update_work. Never claim a ticket another claim holds. Rhythm refuses a claim on a ticket its dispatch has handed to a lead in T3.",
  ];
  const listed = new Set();
  if (!branch) lines.push(`No lane is listed without a branch: list_work project ${slug} shows the project's tickets.`);
  else if (!view.lane || !view.lane.tickets?.length)
    lines.push(`No ticket is open on branch ${branch}. list_work project ${slug} shows the project's tickets: claim one only when the person asks you to work on it.`);
  else {
    lines.push(`Open work on branch ${branch}:`);
    for (const t of view.lane.tickets.slice(0, 20)) {
      listed.add(t.id);
      lines.push(ticketLine(t));
    }
    if (view.lane.more > 0) lines.push(`… and ${view.lane.more} more: list_work project ${slug} shows them.`);
  }
  for (const m of (view.mine ?? []).filter((x) => !listed.has(x.id)).slice(0, 5))
    lines.push(`This session also holds: ${m.id} "${titleOf(m.title)}" (${stateWord(m.state)}, until ${clock(m.until)}).`);
  lines.push("If your first message is from Rhythm dispatch, ignore this brief and follow that one.");
  return lines.join("\n");
}

// A resumed session: the brief is in its context already, so only its own live claims, one line each; none, nothing.
export function resumeText(view, { agent, tag }) {
  const label = labelOf(agent, tag);
  const lines = (view.mine ?? []).slice(0, 5).map((m) =>
    `Rhythm work hook: this session still holds ${m.id} "${titleOf(m.title)}" (${stateWord(m.state)}, claim until ${clock(m.until)}) under "${label}". Renew it with claim_work and your claim_id before it ends, and report and close it as your brief said.`);
  return lines.length ? lines.join("\n") : null;
}

// One line, the whole context, when there is no brief to give.
export function fallbackText(kind, { slug, branch, agent, tag }) {
  if (kind === "refused") return "Rhythm work hook: Rhythm refused this hook's token, so there is no brief. Tell the person: the work hook's check command says why.";
  if (kind === "unknown") return `Rhythm work hook: this folder is switched on for Rhythm project ${slug}, which Rhythm does not know, so there is no brief. Tell the person to check the folder's project in the work hooks settings.`;
  if (kind === "off") return "Rhythm work hook: work items are off in Rhythm, so there is no brief.";
  return `Rhythm work hook: Rhythm could not be reached, so there is no brief. If you work a Rhythm ticket here, claim it with claim_work labelled "${labelOf(agent, tag)}" and ${branch ? `branch "${branch}"` : "branch (the branch you work on)"}, report with report_work, and close it with kind closing.`;
}

const listOf = (items) => (items.length <= 1 ? items.join("") : `${items.slice(0, -1).join(", ")} and ${items[items.length - 1]}`);

// The one ask at the end of a turn that changed the code while the session holds a claim and reported nothing since.
export function nudgeText(claims, branch, now = new Date()) {
  const shown = claims.slice(0, 3).map((c) => `${c.id} "${titleOf(c.title)}"`);
  if (claims.length > 3) shown.push(`${claims.length - 3} more`);
  let text = `Rhythm work hook: this turn changed the code${branch ? ` on branch ${branch}` : ""} while this session holds ${listOf(shown)}, and no receipt has been reported since. Report it now with report_work under that claim: kind receipt for what this turn did, or kind closing if the ticket's work is done. If this turn's work was not for that ticket, say so in one line instead. Then end your turn: Rhythm asks once per turn.`;
  for (const c of claims.slice(0, 3)) {
    const ends = new Date(c.until).getTime() - now.getTime();
    if (ends >= 0 && ends <= 30 * 60 * 1000) text += ` Your claim on ${c.id} ends at ${clock(c.until)}: renew it with claim_work and your claim_id.`;
  }
  return text;
}

// What a client takes as context at the start of a session (checked live for Claude Code; Codex's reference names the same).
export const startOutput = (text) => JSON.stringify({ hookSpecificOutput: { hookEventName: "SessionStart", additionalContext: text } });

// ---- the session's state on this computer ----

const stateDir = (config) => join(config.dir, "work-hooks-state");
export const stateFile = (config, agent, session) => join(stateDir(config), `${agent}.${sha(session).slice(0, 32)}.json`);

function writePrivate(file, value) {
  mkdirSync(dirname(file), { recursive: true, mode: 0o700 });
  const scratch = `${file}.${randomBytes(6).toString("hex")}.tmp`;
  try {
    writeFileSync(scratch, JSON.stringify(value), { mode: 0o600, flag: "wx" });
    renameSync(scratch, file);
  } catch (e) {
    rmSync(scratch, { force: true });
    throw e;
  }
}

export function readState(config, agent, session) {
  try {
    const value = JSON.parse(readFileSync(stateFile(config, agent, session), "utf8"));
    if (value && value.v === 1) return value;
  } catch {
    // none yet, or unreadable: a fresh start
  }
  return null;
}

// Answers whether the state was written: the hook never asks without a record that it asked.
export function writeState(config, agent, session, state, now = new Date()) {
  try {
    writePrivate(stateFile(config, agent, session), { v: 1, ...state, at: now.toISOString() });
    return true;
  } catch {
    return false;
  }
}

// State files older than two weeks go, a few at a time.
export function pruneStates(config, now = Date.now()) {
  let names;
  try {
    names = readdirSync(stateDir(config));
  } catch {
    return 0;
  }
  let pruned = 0;
  for (const name of names) {
    if (pruned >= PRUNE_PER_RUN) break;
    const file = join(stateDir(config), name);
    try {
      if (now - statSync(file).mtimeMs > STATE_DAYS * 24 * 60 * 60 * 1000) {
        rmSync(file, { force: true });
        pruned++;
      }
    } catch {
      // gone since the listing
    }
  }
  return pruned;
}

export const DECISIONS = ["brief", "resume", "silent-off", "silent-folder", "silent-t3", "silent-resume", "unreachable", "refused", "work-off", "unknown-project", "asked", "quiet"];

// What the hook last decided, for check and for a person proving it, with the ten decisions before it (recent, newest
// last): no text, no ids. Only where the settings file is.
export function remember(config, event, agent, decision, now = new Date()) {
  if (!config?.found) return;
  const file = join(config.dir, "work-hooks-last.json");
  let recent = [];
  try {
    const before = JSON.parse(readFileSync(file, "utf8"));
    if (Array.isArray(before?.recent)) recent = before.recent.filter((r) => r && typeof r.decision === "string" && DECISIONS.includes(r.decision));
  } catch {
    // none yet
  }
  const entry = { at: now.toISOString(), event, agent, decision };
  try {
    writePrivate(file, { ...entry, recent: [...recent, entry].slice(-10).map(({ at, event: e, agent: a, decision: d }) => ({ at, event: e, agent: a, decision: d })) });
  } catch {
    // only check reads it
  }
}

// ---- the two events ----

// A session started: the brief, the resumed session's own claims, or one line when there is none to give; nothing outside a
// switched-on folder or inside T3. Writes the session's baseline. Answers {decision, text}.
export async function onStart(agent, input, env, { now = new Date(), timeoutMs = START_MS } = {}) {
  const config = loadWorkConfig(env);
  if (!config.on) return { decision: "silent-off", text: null, config };
  if (insideT3(agent, env)) return { decision: "silent-t3", text: null, config };
  const spec = WORK_AGENTS[agent];
  const session = spec.session(input);
  const slug = projectFor(spec.folders(input, env), config);
  if (!slug) return { decision: "silent-folder", text: null, config };
  pruneStates(config, now.getTime());
  const tag = tagOf(agent, session);
  const git = await gitState(input.cwd);
  const ctx = { slug, branch: git.branch, agent, tag };
  const got = await ask(config, { project: slug, branch: git.branch, session: tag }, timeoutMs);
  const view = got.kind === "view" ? got.view : null;
  writeState(config, agent, session, {
    tag, fingerprint: git.fingerprint, receipts: view ? view.receipts : null, claimed: view ? view.mine.length > 0 : false, nudged: false, nudgedTurn: null,
  }, now);
  const resume = input.source === "resume";
  if (!view) {
    const decision = got.kind === "refused" ? "refused" : got.kind === "off" ? "work-off" : "unreachable";
    return { decision, text: resume ? null : fallbackText(got.kind === "off" ? "off" : got.kind, ctx), config };
  }
  if (resume) {
    const text = resumeText(view, ctx);
    return { decision: text ? "resume" : "silent-resume", text, config };
  }
  if (view.project === null) return { decision: "unknown-project", text: fallbackText("unknown", ctx), config };
  return { decision: "brief", text: briefText(view, ctx), config };
}

// A turn ended: ask once when the checkout moved, the session holds a claim and no receipt came since; otherwise nothing.
// Never twice in a row, so a continuation can never loop. Answers {decision, output}.
export async function onStop(agent, input, env, { now = new Date(), timeoutMs = STOP_MS } = {}) {
  const quiet = (decision, config) => ({ decision, output: "{}", config });
  const config = loadWorkConfig(env);
  if (!config.on) return quiet("silent-off", config);
  if (insideT3(agent, env)) return quiet("silent-t3", config);
  const spec = WORK_AGENTS[agent];
  const session = spec.session(input);
  const slug = projectFor(spec.folders(input, env), config);
  if (!slug) return quiet("silent-folder", config);
  const tag = tagOf(agent, session);
  const state = readState(config, agent, session) ?? { tag, fingerprint: null, receipts: null, claimed: false, nudged: false, nudgedTurn: null };
  const turn = spec.turn(input);
  const git = await gitState(input.cwd);
  const body = { project: slug, branch: git.branch, session: tag };
  // Right after an ask: the continuation never asks, whatever it carries.
  if (input.stop_hook_active === true || state.nudged || (turn !== null && turn === state.nudgedTurn)) {
    const next = { ...state, nudged: false };
    if (state.claimed) {
      const got = await ask(config, body, timeoutMs);
      if (got.kind === "view") next.receipts = got.view.receipts;
    }
    writeState(config, agent, session, next, now);
    return quiet("quiet", config);
  }
  const changed = git.fingerprint !== null && git.fingerprint !== state.fingerprint;
  if (!changed && !state.claimed) return quiet("quiet", config);
  const got = await ask(config, body, timeoutMs);
  if (got.kind !== "view") return quiet(got.kind === "refused" ? "refused" : got.kind === "off" ? "work-off" : "unreachable", config);
  const claims = got.view.mine;
  const asking = changed && claims.length > 0 && got.view.receipts === state.receipts && config.nudge !== "off";
  const written = writeState(config, agent, session, {
    tag, fingerprint: git.fingerprint ?? state.fingerprint, receipts: got.view.receipts, claimed: claims.length > 0, nudged: asking, nudgedTurn: asking ? turn : null,
  }, now);
  if (!asking || !written) return quiet("quiet", config);
  return { decision: "asked", output: JSON.stringify({ decision: "block", reason: nudgeText(claims, git.branch, now) }), config };
}

// ---- check and brief, for a person ----

// What check says, line by line: each thing the hook needs, never the token or a title. Its calls name each mapped project
// with the test tag 00000000 and no branch, which reads nothing of any session.
export async function check(env, write, cwd = process.cwd()) {
  const config = loadWorkConfig(env);
  write(`settings: ${config.path}`);
  if (!config.on) {
    write(`off: ${config.why}. Nothing is read, asked or printed.`);
    return 1;
  }
  write(`on, asking ${config.url}${config.nudge === "off" ? " (nudge off: briefs only)" : ""}`);
  write("folders:");
  for (const [folder, slug] of config.folders) write(`  ${folder} -> ${slug}`);
  const token = readToken(config);
  let ok = true;
  if (!token) {
    write(`token: cannot read one from ${config.tokenFile}`);
    ok = false;
  } else {
    write("token: read from its file");
    if (process.platform !== "win32" && (statSync(config.tokenFile).mode & 0o077) !== 0) write("token: its file can be read by others; make it mode 0600");
    for (const slug of [...new Set(config.folders.map(([, s]) => s))]) {
      const got = await ask(config, { project: slug, branch: null, session: "00000000" }, 5000);
      const said = got.kind === "view" ? (got.view.project ? "project known" : "project unknown")
        : got.kind === "refused" ? `refused (${got.code ?? got.status})`
        : got.kind === "off" ? "refused (404: work items are off, or nothing is listening there as an engine)"
        : `not reached (${got.error ?? got.status})`;
      write(`endpoint: ${slug}: ${said}`);
      if (said !== "project known") ok = false;
    }
  }
  // The folder this command runs in alone: a variable a client set for its own session names no folder of this one.
  const slug = projectFor([resolve(cwd)], config);
  if (slug) {
    const git = await gitState(cwd);
    write(`here: project ${slug}, branch ${git.branch ?? "(none read)"}; a session here is labelled Outside/<its tag> - Claude Code or Codex`);
  } else write("here: this folder is not under a listed folder");
  if (insideT3("codex", env)) write("here: this shell is inside T3 (T3CODE_THREAD_ID or Codex's originator is set), where a session gets no brief and is never asked");
  try {
    write(`last: ${readFileSync(join(config.dir, "work-hooks-last.json"), "utf8").trim()}`);
  } catch {
    write("last: none yet");
  }
  return ok ? 0 : 1;
}

// brief: what a session started in this folder would get now, with the test tag 00000000 in its label; no state written.
export async function brief(agent, env, write, cwd = process.cwd()) {
  const config = loadWorkConfig(env);
  if (!config.on) {
    write(`off: ${config.why}. A session gets no brief.`);
    return 1;
  }
  const slug = projectFor([resolve(cwd)], config);
  if (!slug) {
    write("This folder is not under a listed folder: a session here gets no brief.");
    return 1;
  }
  const tag = "00000000";
  const git = await gitState(cwd);
  const ctx = { slug, branch: git.branch, agent, tag };
  const got = await ask(config, { project: slug, branch: git.branch, session: tag }, START_MS);
  const text = got.kind !== "view" ? fallbackText(got.kind === "off" ? "off" : got.kind, ctx)
    : got.view.project === null ? fallbackText("unknown", ctx) : briefText(got.view, ctx);
  write(text);
  write("");
  write(`(Printed for the test tag 00000000: each session's label carries its own tag.${insideT3(agent, env) ? " This shell is inside T3, where a session gets no brief at all." : ""})`);
  return got.kind === "view" && got.view.project !== null ? 0 : 1;
}
