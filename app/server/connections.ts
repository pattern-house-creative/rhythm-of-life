import {
  cleanAnswer,
  cleanOverview,
  connectionRequest,
} from "../src/connections.js";
import { json, readJson, requestGuard } from "./http.js";
import { answerRejected, callTool, EngineError, engineMode } from "./engine.js";

// The largest body POST /api/connections reads: a key of 4,096 characters is at most 24 KiB as JSON (each character
// written as \uXXXX at worst), with the rest of a connect's members around it.
export const maxConnectionBody = 32 * 1024;

// Connections, in Settings (app_connectors; contracts/mcp/app_connectors.output.schema.json,
// docs/dev/connectors.md). GET /api/connections: every connector and live connection, with health apart from data age,
// {available: true, engine, protocols, connectors, connections} (app_connectors with no arguments, a read, so tried once
// more after a lost answer). POST /api/connections {op, ...}: one change to one connection, with exactly that op's
// members (src/connections.ts, connectionRequest, as the engine's own check takes them): connect, check, mode, rename,
// rotate or disconnect, answered {available: true, ok: true, op, connection, disconnected} or {available: true, ok:
// false, op, reason}, and never sent twice. Anything else is 400 and never reaches the engine. In demo mode there is no
// engine, so no call: {available: false}. An engine that doesn't list app_connectors (its connector host off, or older
// than it), a call that failed or answered outside the contract are {available: false} too; a failure is logged by its
// kind only (engine.ts). A key goes in and never comes back out: an answer is rebuilt from the contract's fields alone,
// and nothing here logs or keeps a request.
export async function handleConnections(
  request: Request,
  fetcher: typeof fetch = fetch,
) {
  if (request.method === "POST") return change(request, fetcher);
  const rejected = requestGuard(request, "GET");
  if (rejected) return rejected;
  if (engineMode() === "demo") return json({ available: false });
  try {
    const overview = cleanOverview(
      await callTool("app_connectors", {}, request.signal, fetcher),
    );
    if (!overview) throw new Error("Invalid connections list");
    return json({ available: true, ...overview });
  } catch (error) {
    if (!(error instanceof EngineError && error.reason === "not_connected"))
      answerRejected("app_connectors", error, request.signal);
    return json({ available: false });
  }
}

async function change(request: Request, fetcher: typeof fetch) {
  const rejected = requestGuard(request, "POST");
  if (rejected) return rejected;
  let body: unknown;
  try {
    body = await readJson(request, maxConnectionBody);
  } catch {
    return json({ error: "Invalid or oversized request" }, 400);
  }
  const args = connectionRequest(body);
  if (!args) return json({ error: "Invalid request" }, 400);
  if (engineMode() === "demo") return json({ available: false });
  try {
    const url = new URL(request.url);
    const automatic = (args.op === "signin" || args.op === "reauth") && url.searchParams.get("return") === "app"
      && url.origin.length <= 300 && (url.protocol === "https:" || ["localhost", "127.0.0.1", "[::1]"].includes(url.hostname));
    const answer = cleanAnswer(
      await callTool("app_connectors", automatic ? { ...args, back: url.origin } : args, request.signal, fetcher),
    );
    if (!answer) throw new Error("Invalid connections answer");
    return json({ available: true, ...answer });
  } catch (error) {
    if (!(error instanceof EngineError && error.reason === "not_connected"))
      answerRejected("app_connectors", error, request.signal);
    return json({ available: false });
  }
}
