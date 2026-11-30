// The reference board's HTTP side: protocol 1 of Rhythm's connector contract (contracts/connectors/README.md).
//
//   GET  /healthz                         container health, no token
//   GET  /.well-known/rhythm-connector    the descriptor
//   POST /v1/health                       checks one connection's credential, names its account
//   POST /v1/resources/list               one page of the account's cards
//   POST /v1/resources/read               one card's text
//   POST /v1/actions/invoke               renames a card, at most once per request id
//   POST /v1/actions/get                  reads back a request's outcome
//
// Every call but /healthz carries the host token Rhythm's install made (Authorization: Bearer). A connection's
// credential travels in the body, never in a header or a log line.
import { createHash, timingSafeEqual } from "node:crypto";
import { existsSync, readFileSync, rmSync } from "node:fs";
import { createServer } from "node:http";
import { join } from "node:path";
import { pathToFileURL } from "node:url";
import { Board, CardId, MaxTitle, RequestId, loadAccounts } from "./board.mjs";

const MaxBody = 64 * 1024;
const PageLimit = 200;

export function descriptor(version) {
  return {
    protocol: [1],
    connector: { id: "reference", name: "Reference board", version },
    providers: [{ id: "reference-board", policy: "reference", domain: "household" }],
    capabilities: ["health", "resources.list", "resources.read", "actions"],
    credential: { label: "Board key", help: "The key the board's operator gave you for one board (node accounts.mjs prints them)." },
    resources: [{ type: "card", provider: "reference-board", kind: "note", label: "Card" }],
    actions: [
      {
        name: "card.rename",
        label: "Rename a card",
        target: "card",
        input: { title: { type: "string", minLength: 1, maxLength: MaxTitle } },
        revision: true,
        undo: "card.rename",
      },
    ],
  };
}

class Refusal extends Error {
  constructor(status, code, message) {
    super(message);
    this.status = status;
    this.code = code;
  }
}

const same = (a, b) => {
  const left = createHash("sha256").update(a).digest();
  const right = createHash("sha256").update(b).digest();
  return timingSafeEqual(left, right);
};

export function createBoardServer({ dataDir, hostTokenFile, version = "0.0.0", faultsDir = join(dataDir, "faults") }) {
  const accounts = loadAccounts(join(dataDir, "accounts.json"));
  const board = new Board(join(dataDir, "board.json"), accounts);

  // The token is read on every call, so a replaced file takes effect without a restart. No file: every call refused.
  function authorized(request) {
    if (!existsSync(hostTokenFile)) throw new Refusal(503, "not_configured", "The host token file is missing.");
    const token = readFileSync(hostTokenFile, "utf8").trim();
    const header = request.headers.authorization ?? "";
    if (token.length < 16 || !header.startsWith("Bearer ") || !same(header.slice(7), token))
      throw new Refusal(401, "host_unauthorized", "This caller is not the Rhythm host this provider was installed for.");
  }

  async function body(request) {
    let size = 0;
    const chunks = [];
    for await (const chunk of request) {
      size += chunk.length;
      if (size > MaxBody) throw new Refusal(413, "too_large", "The request is larger than 64 KiB.");
      chunks.push(chunk);
    }
    try {
      const value = JSON.parse(Buffer.concat(chunks).toString("utf8") || "{}");
      if (!value || typeof value !== "object" || Array.isArray(value)) throw new Error();
      return value;
    } catch {
      throw new Refusal(400, "invalid_request", "The body is a JSON object.");
    }
  }

  function account(input) {
    const found = board.account(input.credential);
    if (!found) throw new Refusal(401, "unauthorized", "That key does not open a board.");
    return found;
  }

  function cardId(target) {
    const id = target?.externalId;
    if (typeof id !== "string" || !CardId.test(id)) throw new Refusal(400, "invalid_request", "target.externalId names a card.");
    return id;
  }

  // A test hook for the dropped-reply check: when faults/drop-next-response exists, the next action is applied and kept,
  // the file is removed, and the connection is closed without an answer.
  function dropReply() {
    const flag = join(faultsDir, "drop-next-response");
    if (!existsSync(flag)) return false;
    rmSync(flag, { force: true });
    return true;
  }

  const routes = {
    "POST /v1/health": (input) => {
      const found = account(input);
      return { state: "ok", account: found, checkedAt: new Date().toISOString() };
    },
    "POST /v1/resources/list": (input) => {
      const found = account(input);
      const checkpoint = board.checkpoint(found);
      if (input.checkpoint === checkpoint && input.after == null) return { unchanged: true, complete: true, checkpoint };
      const limit = Number.isInteger(input.limit) && input.limit > 0 ? Math.min(input.limit, PageLimit) : PageLimit;
      if (input.after != null && (typeof input.after !== "string" || !CardId.test(input.after)))
        throw new Refusal(400, "invalid_request", "after is the last card id of the page before.");
      const page = board.list(found, input.after ?? null, limit);
      return { resources: page.resources, next: page.next, complete: page.next === null, checkpoint };
    },
    "POST /v1/resources/read": (input) => {
      const found = account(input);
      const card = board.read(found, cardId(input.target ?? { externalId: input.externalId }));
      if (!card) throw new Refusal(404, "not_found", "That card is not on this board.");
      return card;
    },
    "POST /v1/actions/invoke": (input, response) => {
      const found = account(input);
      if (typeof input.requestId !== "string" || !RequestId.test(input.requestId))
        throw new Refusal(400, "invalid_request", "requestId is 8-200 letters, digits or . _ : -");
      if (input.action !== "card.rename") throw new Refusal(400, "unknown_action", "This board knows one action, card.rename.");
      const id = cardId(input.target);
      const title = input.input?.title;
      if (typeof title !== "string" || title.trim().length === 0 || title.length > MaxTitle || /[\u0000-\u001f\u007f]/.test(title))
        throw new Refusal(400, "invalid_request", `input.title is 1-${MaxTitle} characters without control characters.`);
      if (input.expectedRevision != null && typeof input.expectedRevision !== "string")
        throw new Refusal(400, "invalid_request", "expectedRevision is a revision such as r2.");
      const result = board.invoke(found, {
        requestId: input.requestId,
        action: input.action,
        target: { externalId: id },
        input: { title: title.trim() },
        expectedRevision: input.expectedRevision ?? null,
      });
      if (result.conflict) throw new Refusal(409, "request_conflict", "That request id was used for a different action.");
      if (dropReply()) {
        response.socket?.destroy();
        return undefined;
      }
      return result.outcome;
    },
    "POST /v1/actions/get": (input) => {
      const found = account(input);
      if (typeof input.requestId !== "string" || !RequestId.test(input.requestId))
        throw new Refusal(400, "invalid_request", "requestId is 8-200 letters, digits or . _ : -");
      const outcome = board.outcome(found, input.requestId);
      return outcome ? { found: true, ...outcome } : { found: false, requestId: input.requestId };
    },
  };

  const send = (response, status, value) => {
    const text = JSON.stringify(value);
    response.writeHead(status, { "content-type": "application/json", "content-length": Buffer.byteLength(text), "cache-control": "no-store" });
    response.end(text);
  };

  return createServer(async (request, response) => {
    const path = new URL(request.url ?? "/", "http://board.invalid").pathname;
    try {
      if (request.method === "GET" && path === "/healthz") return send(response, 200, { ok: true, version });
      authorized(request);
      if (request.method === "GET" && path === "/.well-known/rhythm-connector") return send(response, 200, descriptor(version));
      const route = routes[`${request.method} ${path}`];
      if (!route) throw new Refusal(404, "not_found", "No such call.");
      const protocol = request.headers["rhythm-connector-protocol"];
      if (protocol !== undefined && protocol !== "1") throw new Refusal(400, "protocol_unsupported", "This provider speaks protocol 1.");
      const value = route(await body(request), response);
      if (value !== undefined) send(response, 200, value);
    } catch (error) {
      if (error instanceof Refusal) return send(response, error.status, { error: { code: error.code, message: error.message } });
      // Never the error's own words: they could carry a request's contents.
      console.error(`reference board: ${request.method} ${path} failed (${error?.name ?? "Error"})`);
      if (!response.headersSent) send(response, 500, { error: { code: "internal", message: "The board could not answer." } });
    }
  });
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? "").href) {
  const dataDir = process.env.BOARD_DATA ?? "/data";
  const hostTokenFile = process.env.BOARD_HOST_TOKEN_FILE ?? "/run/secrets/host_token";
  const version = process.env.CONNECTOR_VERSION ?? JSON.parse(readFileSync(new URL("./connector.json", import.meta.url), "utf8")).version;
  const port = Number(process.env.PORT ?? 8080);
  const server = createBoardServer({ dataDir, hostTokenFile, version });
  server.listen(port, "0.0.0.0", () => console.log(`reference board ${version} listening on ${port}`));
  const stop = () => server.close(() => process.exit(0));
  process.on("SIGTERM", stop);
  process.on("SIGINT", stop);
}
