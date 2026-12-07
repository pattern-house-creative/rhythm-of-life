import { json, readJson, requestGuard } from "./http.js";
import { answerRejected, callTool, EngineError } from "./engine.js";
import { inViewerSession } from "./viewerScope.js";

// Locked things (app_vault; docs/security.md, Locked things), for a person's own signed-in session alone: the engine
// refuses every other login (403), and this server asks nothing at all for a request that is not a session's (the
// household view, a screen's page, a hosted front end). GET /api/vault: {available: false} when it can't be opened
// here, else {available: true, ok: true, ...the vault's status}. POST /api/vault {op, ...}: one step, answered
// {available: true, ok: true, ...} or {available: true, ok: false, code, reason} in the engine's own words. Every
// request and answer carries only ciphertext and wrapped keys made by the person's browser (src/vault/crypto.ts):
// never a passphrase, a plain key, the recovery kit or a one-time code. Nothing of a body or an answer is logged or kept
// here; a failure is logged by the tool's name alone (answerRejected). Anything outside the ops' shapes is 400 and never
// reaches the engine.

// The largest body: one file's ciphertext (5 MiB and its header, base64) and the step's few other members.
export const fileCipherMax = 5_251_072;
export const noteCipherMax = 147_456;
export const maxVaultBody = Math.ceil(fileCipherMax / 3) * 4 + 1024;

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const personId = /^[a-z][a-z0-9-]{0,31}$/;
// One character class, never a repeated group: a 7 MB string is tested without recursion.
const base64 = /^[A-Za-z0-9+/]*={0,2}$/;
const key43 = /^[A-Za-z0-9_-]{43}$/;
// Exact byte lengths of each wrapped value (migration 139's formats).
const sizes: Record<string, number> = { salt: 16, wrapped: 61, check: 32, recoveryWrapped: 126, package: 77 };
const ops: Record<string, readonly string[]> = {
  status: [],
  list: [],
  recover_people: [],
  recover_take: [],
  setup: ["iterations", "salt", "wrapped", "check", "recoveryKey", "recoveryWrapped", "publicKey?"],
  passphrase: ["revision", "iterations", "salt", "wrapped", "check"],
  get: ["id"],
  lockable: ["ids"],
  lock_note: ["id", "expected", "ciphertext"],
  lock_file: ["id", "ciphertext"],
  remove: ["id", "confirm"],
  recover_start: ["person"],
  recover_issue: ["person", "iterations", "package", "minutes"],
  recover_finish: ["iterations", "salt", "wrapped", "check"],
};

const decoded = (text: string) => (text.length / 4) * 3 - (text.endsWith("==") ? 2 : text.endsWith("=") ? 1 : 0);
const b64 = (v: unknown, min: number, max: number) =>
  typeof v === "string" && v.length > 0 && v.length % 4 === 0 && base64.test(v) && decoded(v) >= min && decoded(v) <= max;
const int = (v: unknown, min: number, max: number) => Number.isInteger(v) && (v as number) >= min && (v as number) <= max;

// One step with exactly its members, each of its type and size (as the engine's AppVault.Allowed takes them), or null.
export function vaultRequest(body: unknown): Record<string, unknown> | null {
  if (!body || typeof body !== "object" || Array.isArray(body)) return null;
  const fields = body as Record<string, unknown>;
  const op = fields.op;
  if (typeof op !== "string" || !Object.hasOwn(ops, op)) return null;
  const members = ops[op];
  const required = members.filter((m) => !m.endsWith("?"));
  const optional = members.filter((m) => m.endsWith("?")).map((m) => m.slice(0, -1));
  const names = Object.keys(fields).filter((n) => n !== "op");
  if (!required.every((n) => names.includes(n)) || !names.every((n) => required.includes(n) || optional.includes(n))) return null;
  for (const name of names) {
    const v = fields[name];
    const ok =
      name === "id" || name === "recoveryKey"
        ? typeof v === "string" && uuid.test(v)
        : name === "ids"
          ? Array.isArray(v) && v.length >= 1 && v.length <= 100 && v.every((x) => typeof x === "string" && uuid.test(x))
          : name === "confirm"
          ? typeof v === "string" && v.length >= 1 && v.length <= 36
          : name === "person"
            ? typeof v === "string" && personId.test(v)
            : name === "expected" || name === "revision"
              ? int(v, 1, 2 ** 31 - 1)
              : name === "iterations"
                ? int(v, 600_000, 10_000_000)
                : name === "minutes"
                  ? int(v, 5, 1440)
                  : name === "ciphertext"
                    ? b64(v, 1, op === "lock_note" ? noteCipherMax : fileCipherMax)
                    : name === "publicKey"
                      ? !!v && typeof v === "object" && !Array.isArray(v) &&
                        Object.keys(v).length === 4 && (v as Record<string, unknown>).kty === "EC" &&
                        (v as Record<string, unknown>).crv === "P-256" &&
                        key43.test(String((v as Record<string, unknown>).x)) && key43.test(String((v as Record<string, unknown>).y))
                      : Object.hasOwn(sizes, name) && b64(v, sizes[name], sizes[name]);
    if (!ok) return null;
  }
  return { ...fields };
}

const off = (error: unknown) =>
  error instanceof EngineError &&
  (error.reason === "not_connected" ||
    error.reason === "forbidden" ||
    error.reason === "not_configured" ||
    error.reason === "credential_expired" ||
    error.reason === "engine_auth");

const unavailable = () => json({ available: false });

export async function handleVault(request: Request, fetcher: typeof fetch = fetch): Promise<Response> {
  if (request.method !== "GET" && request.method !== "POST") return json({ error: "Method not allowed" }, 405, { Allow: "GET, POST" });
  const rejected = requestGuard(request, request.method);
  if (rejected) return rejected;
  let args: Record<string, unknown> = { op: "status" };
  if (request.method === "POST") {
    let body: unknown;
    try {
      body = await readJson(request, maxVaultBody);
    } catch {
      return json({ error: "Invalid or oversized request" }, 400);
    }
    const step = vaultRequest(body);
    if (!step) return json({ error: "Invalid request" }, 400);
    args = step;
  }
  // The household view, a screen and a hosted front end never ask: a vault is a person's own session's.
  if (!inViewerSession()) return unavailable();
  try {
    const answer = await callTool("app_vault", args, request.signal, fetcher);
    if (answer.ok === false)
      return json({
        available: true,
        ok: false,
        code: typeof answer.code === "string" ? answer.code.slice(0, 20) : "invalid",
        reason: typeof answer.reason === "string" ? answer.reason.slice(0, 400) : "That wasn't done.",
      });
    return json({ available: true, ...answer, ok: true });
  } catch (error) {
    if (off(error)) return unavailable();
    if (error instanceof EngineError && error.reason === "invalid_arguments")
      return json({ available: true, ok: false, code: "invalid", reason: "The vault didn't accept that. Nothing was changed." });
    answerRejected("app_vault", error, request.signal);
    return json({ error: "No answer came back from the vault." }, 502);
  }
}
