import {
  cleanSharingAnswer,
  cleanStatus,
  sharingRequest,
} from "../src/sharing.js";
import { json, readJson, requestGuard } from "./http.js";
import { answerRejected, callTool, EngineError, engineMode } from "./engine.js";

// The largest body POST /api/sharing reads: twenty addresses of at most 254 characters each, with the rest of an op
// around them, fit in 8 KiB as JSON at worst; 16 KiB leaves room and refuses anything larger before it is read.
export const maxSharingBody = 16 * 1024;

// Sharing is off for the app when the engine doesn't list app_sharing (sharing.enabled off, or an engine older than
// it) or refuses it as a tool this login doesn't have (403 forbidden, docs/dev/sharing.md), and when there is no engine
// to share through (no settings, or a credential past app.credentialExpiry): each reads as "off", never as a failure,
// and a refusal of that kind is not passed on.
const off = (error: unknown) =>
  error instanceof EngineError &&
  (error.reason === "not_connected" ||
    error.reason === "forbidden" ||
    error.reason === "not_configured" ||
    error.reason === "credential_expired");

// Dashboard sharing (app_sharing; docs/dev/sharing.md). GET /api/sharing: {enabled: false} in demo mode and while the
// engine has sharing off, else {enabled: true, status, shares} (its ops status and list, both reads, so each tried
// once more after a lost answer). POST /api/sharing {op, ...}: one op with exactly its members (src/sharing.ts,
// sharingRequest: make, add, remove, end, change_end, confirm, keep, history, notes, list; uuids, 1-20 addresses, a
// name of 1-60 characters, days 1-365 or an end that is a time), answered {enabled: true, ok: true, ...} or
// {enabled: true, ok: false, reason} in the engine's own words; a change is never sent twice. Anything else is 400 and
// never reaches the engine. A call that failed or answered outside the contract is 502 {error}, logged by its kind only
// (engine.ts). Answers are rebuilt from the contract's fields alone.
//
// Not served by a hosted front end (api/, deploy/vercel/): a share is opened at the household's own share container
// behind Cloudflare Access, which a hosted front end doesn't have, so sharing is not offered there. Only the Node
// server and Vite's dev server route /api/sharing (routes.ts).
export async function handleSharing(
  request: Request,
  fetcher: typeof fetch = fetch,
) {
  if (request.method === "POST") return change(request, fetcher);
  const rejected = requestGuard(request, "GET");
  if (rejected) return rejected;
  if (engineMode() === "demo") return json({ enabled: false });
  try {
    const status = cleanStatus(
      await callTool("app_sharing", { op: "status" }, request.signal, fetcher),
    );
    if (!status) throw new Error("Invalid sharing status");
    const listed = cleanSharingAnswer(
      "list",
      await callTool("app_sharing", { op: "list" }, request.signal, fetcher),
    );
    if (!listed?.ok || !("shares" in listed))
      throw new Error("Invalid sharing list");
    // A share it couldn't read is left out and counted, never failing the list (cleanShares).
    return json({ enabled: true, status, shares: listed.shares, unreadable: listed.unreadable });
  } catch (error) {
    if (off(error)) return json({ enabled: false });
    answerRejected("app_sharing", error, request.signal);
    return json({ error: "Sharing can't be read right now." }, 502);
  }
}

async function change(request: Request, fetcher: typeof fetch) {
  const rejected = requestGuard(request, "POST");
  if (rejected) return rejected;
  let body: unknown;
  try {
    body = await readJson(request, maxSharingBody);
  } catch {
    return json({ error: "Invalid or oversized request" }, 400);
  }
  const args = sharingRequest(body);
  if (!args) return json({ error: "Invalid request" }, 400);
  if (engineMode() === "demo") return json({ enabled: false });
  try {
    const answer = cleanSharingAnswer(
      args.op,
      await callTool("app_sharing", args, request.signal, fetcher),
    );
    if (!answer) throw new Error("Invalid sharing answer");
    return json({ enabled: true, ...answer });
  } catch (error) {
    if (off(error)) return json({ enabled: false });
    // The engine refused the arguments or found no such share: said plainly, never in the engine's own words (which
    // are not passed on, engine.ts).
    if (error instanceof EngineError && error.reason === "not_found")
      return json({
        enabled: true,
        ok: false,
        reason: "That share isn't there any more.",
      });
    if (error instanceof EngineError && error.reason === "invalid_arguments")
      return json({
        enabled: true,
        ok: false,
        reason: "Sharing didn't accept that. Nothing was changed.",
      });
    answerRejected("app_sharing", error, request.signal);
    return json({ error: "No answer came back from sharing." }, 502);
  }
}
