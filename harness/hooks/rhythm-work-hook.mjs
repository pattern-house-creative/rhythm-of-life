#!/usr/bin/env node
// A work hook for a coding agent outside T3 (work-hooks.md in this folder is the how). A file a person installs on purpose.
//
//   node rhythm-work-hook.mjs --agent <claude-code|codex>    as the client runs it at SessionStart and Stop, the event on stdin
//   node rhythm-work-hook.mjs check                          what it would do here, and whether the engine agrees
//   node rhythm-work-hook.mjs brief [--agent <name>]         what a session started in this folder would be told; no state
//
// As a hook it writes nothing on stdout but what the client takes (a brief at SessionStart, {} or one ask at Stop), at most
// one line on stderr, and exits 0 whatever happens: it never blocks a session by its exit code and never ends one. Past
// its own budget it stops and the session carries on.

import { BUDGET_MS, brief, check, onStart, onStop, remember, startOutput, WORK_AGENTS } from "./work.mjs";

const STDIN_CAP = 1024 * 1024;
const say = (line) => process.stderr.write(`rhythm work hook: ${line}\n`);

async function stdin() {
  const chunks = [];
  let size = 0;
  for await (const chunk of process.stdin) {
    size += chunk.length;
    if (size <= STDIN_CAP) chunks.push(chunk);
  }
  return size <= STDIN_CAP ? Buffer.concat(chunks).toString("utf8") : null;
}

async function hook(agent) {
  // Nothing a client waits for may hang: past this the process ends, and the session goes on without a word from it.
  setTimeout(() => process.exit(0), BUDGET_MS).unref();
  if (!Object.hasOwn(WORK_AGENTS, agent ?? "")) return say("--agent names claude-code or codex.");
  const text = await stdin();
  let input;
  try {
    input = text === null ? null : JSON.parse(text);
  } catch {
    input = null;
  }
  // Not one JSON object, or no session: nothing to say, at either event.
  if (input === null || typeof input !== "object" || Array.isArray(input) || typeof WORK_AGENTS[agent].session(input) !== "string"
    || !WORK_AGENTS[agent].session(input)) return;
  const event = input.hook_event_name;
  if (event === "SessionStart") {
    const { decision, text: brief, config } = await onStart(agent, input, process.env);
    if (config.wrong && decision === "silent-off") say(`off: ${config.why}.`);
    remember(config, event, agent, decision);
    if (brief) process.stdout.write(`${startOutput(brief)}\n`);
    return;
  }
  if (event === "Stop") {
    const { decision, output, config } = await onStop(agent, input, process.env);
    if (config.wrong && decision === "silent-off") say(`off: ${config.why}.`);
    remember(config, event, agent, decision);
    process.stdout.write(`${output}\n`);
    return;
  }
  // An event nobody registered this for: the one output every event takes as nothing to say.
  process.stdout.write("{}\n");
}

const [command, value, ...rest] = process.argv.slice(2);
const asHook = command === "--agent" || command?.startsWith("--agent=");
try {
  if (command === "check") process.exitCode = await check(process.env, (line) => process.stdout.write(`${line}\n`));
  else if (command === "brief") {
    const named = value === "--agent" ? rest[0] : value?.startsWith("--agent=") ? value.slice(8) : "claude-code";
    if (!Object.hasOwn(WORK_AGENTS, named ?? "")) {
      process.stderr.write("Usage: rhythm-work-hook.mjs brief [--agent claude-code|codex]\n");
      process.exitCode = 1;
    } else process.exitCode = await brief(named, process.env, (line) => process.stdout.write(`${line}\n`));
  } else if (asHook) {
    process.exitCode = 0;
    await hook(command === "--agent" ? value : command.slice("--agent=".length));
  } else {
    process.stderr.write(`Usage: rhythm-work-hook.mjs --agent <${Object.keys(WORK_AGENTS).join("|")}> | check | brief [--agent <name>]\n`);
    process.exitCode = 1;
  }
} catch (e) {
  // A hook's failure is never the session's: the code alone, with no words of any answer in it.
  say(`failed: ${e?.code ?? e?.name ?? "error"}`);
  process.exitCode = asHook ? 0 : 1;
}
