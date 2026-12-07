import { json, readJson, requestGuard } from "./http.js";
import { answerRejected, callTool, EngineError } from "./engine.js";
import { inViewerSession } from "./viewerScope.js";

// The Members page (app_members; docs/security.md, Signing in; docs/dev/family-accounts.md section 4 (e)). Only a
// Family admin's own session opens it: the engine refuses every other login (403), and this server sends nothing at all
// for a request that is not a session's (the household view, a hosted front end). GET /api/members: {available: false}
// when it can't be opened here, else {available: true, people, screens} (people: id, name, status, family role, open
// sessions with when they were made and last used, and when waiting codes end; screens the same). POST /api/members
// {op, ...}: one step, answered {available: true, ok: true, ...} or {available: true, ok: false, reason} in the
// engine's own words, which are written for a person to read. A code it makes is in that one answer and nowhere else:
// never logged, never kept. Anything outside the ops' shapes is 400 and never reaches the engine.

export const maxMembersBody = 1024;

const personId = /^[a-z][a-z0-9-]{0,31}$/;
const screenName = /^[a-z0-9][a-z0-9-]{0,23}$/;
const ops: Record<string, readonly string[]> = {
  invite: ["person", "minutes"],
  code: ["person", "minutes"],
  screen_code: ["screen", "minutes"],
  sign_out: ["session", "person"],
  end_screen: ["screen"],
  revoke_codes: ["person"],
  remove: ["person"],
};

// One step with exactly its members, each of its type and range, or null.
export function membersRequest(
  body: unknown,
): Record<string, string | number> | null {
  if (!body || typeof body !== "object" || Array.isArray(body)) return null;
  const fields = body as Record<string, unknown>;
  const op = fields.op;
  if (typeof op !== "string" || !Object.hasOwn(ops, op)) return null;
  const names = Object.keys(fields).filter((k) => k !== "op");
  if (!names.every((n) => ops[op].includes(n))) return null;
  const args: Record<string, string | number> = { op };
  for (const name of names) {
    const value = fields[name];
    if (name === "minutes") {
      if (!Number.isInteger(value) || (value as number) < 1 || (value as number) > 60) return null;
      args.minutes = value as number;
    } else if (typeof value !== "string") return null;
    else if (name === "person" && !personId.test(value)) return null;
    else if (name === "screen" && !screenName.test(value)) return null;
    else if (name === "session" && (value.length < 1 || value.length > 80)) return null;
    else args[name] = value;
  }
  const has = (n: string) => Object.hasOwn(args, n);
  const ok =
    op === "sign_out"
      ? has("session") !== has("person")
      : op === "screen_code" || op === "end_screen"
        ? has("screen")
        : has("person");
  return ok ? args : null;
}

const off = (error: unknown) =>
  error instanceof EngineError &&
  (error.reason === "not_connected" ||
    error.reason === "forbidden" ||
    error.reason === "not_configured" ||
    error.reason === "credential_expired" ||
    error.reason === "engine_auth");

const unavailable = () => json({ available: false });

export async function handleMembers(
  request: Request,
  fetcher: typeof fetch = fetch,
): Promise<Response> {
  if (request.method !== "GET" && request.method !== "POST")
    return json({ error: "Method not allowed" }, 405, { Allow: "GET, POST" });
  const rejected = requestGuard(request, request.method);
  if (rejected) return rejected;
  let args: Record<string, string | number> = { op: "list" };
  if (request.method === "POST") {
    let body: unknown;
    try {
      body = await readJson(request, maxMembersBody);
    } catch {
      return json({ error: "Invalid or oversized request" }, 400);
    }
    const step = membersRequest(body);
    if (!step) return json({ error: "Invalid request" }, 400);
    args = step;
  }
  // The household view and a hosted front end never ask: the page is an admin's own session's.
  if (!inViewerSession()) return unavailable();
  try {
    const answer = await callTool("app_members", args, request.signal, fetcher);
    if (answer.ok === false)
      return json({
        available: true,
        ok: false,
        reason:
          typeof answer.reason === "string" ? answer.reason.slice(0, 400) : "That wasn't done.",
      });
    return json({ available: true, ...answer, ok: true });
  } catch (error) {
    if (off(error)) return unavailable();
    if (error instanceof EngineError && error.reason === "invalid_arguments")
      return json({ available: true, ok: false, reason: "Members didn't accept that. Nothing was changed." });
    answerRejected("app_members", error, request.signal);
    return json({ error: "No answer came back from Members." }, 502);
  }
}
