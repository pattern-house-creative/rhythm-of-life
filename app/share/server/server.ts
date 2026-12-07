import { createServer, request as httpRequest } from "node:http";
import type { IncomingMessage, Server, ServerResponse } from "node:http";
import { request as httpsRequest } from "node:https";
import {
  createReadStream,
  readFileSync,
  realpathSync,
  statSync,
} from "node:fs";
import { extname, resolve, sep } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { guestKey, ReadLimit } from "./limit.js";
import { readShareSettings, ShareSettingsError } from "./settings.js";
import type { ShareSettings } from "./settings.js";

// The share container's server, the "share door" (docs/dev/sharing.md, docs/security.md): the guest
// page's built files, and three reads (list, view, feeds) and one write (a guest's change, when the
// share's guest changes are on) it passes to the engine's POST /share with the share door's token and
// the guest's own Cloudflare Access sign-in. It decides nothing about a write: the engine checks the
// share, the switch, the declaration and the kind every time. It holds that one token and nothing
// else: no app token, no AI token, no household route, no data kept, nothing written to disk. It
// imports nothing from the app's server.
//
//   node build/share/server/server.js
//
// HOST (default 127.0.0.1; the container sets 0.0.0.0), PORT (default 8080), RHYTHM_CONFIG (default
// /etc/rhythm/rhythm.yaml: sharing.enabled and sharing.address only), RHYTHM_SHARE_DOOR_TOKEN_FILE
// (default /run/secrets/share_door_token), RHYTHM_ENGINE_URL (default http://engine:8080),
// RHYTHM_STATIC_DIR (default ../page next to this file). It does not start while sharing is off.
// It answers only to the share address's host name, and to localhost for its health check.

export interface ShareServerOptions {
  settings: ShareSettings;
  // The engine's base address; reads go to its /share.
  engineUrl: string;
  tokenFile: string;
  staticDir?: string;
  limit?: ReadLimit;
  // How long one read, or one write, may take: from asking the engine to its last byte.
  timeoutMs?: number;
  writeTimeoutMs?: number;
}

// How long a read may take, the most a guest may send (a read's question is a few dozen bytes; a
// write carries its change, a Doc's section or a Sheet's cells, within the engine's 64 KiB with room
// for the rest of the body this server writes), and the most an answer may hold (a page is at most
// 2 MB; its feeds are read as the app reads them).
export const readTimeoutMs = 15_000;
// A guest's Sheet or Doc change is the engine's own once begun: it gives Google 30 seconds, then its
// record 10 more, whatever this server does (ShareEndpoint.ChangeDeadline and RecordDeadline). A write
// waits longer than both, so the guest hears how it went rather than nothing.
export const writeTimeoutMs = 60_000;
const bodyLimit = 1024;
export const writeBodyLimit = 60 * 1024;
const answerLimit = 32 * 1024 * 1024;

// Every answer: never kept by a browser or a cache in between, never sniffed, never framed, no
// referrer, and none of the device's sensors.
const always: Record<string, string> = {
  "Cache-Control": "no-store",
  "X-Content-Type-Options": "nosniff",
  "X-Frame-Options": "DENY",
  "Referrer-Policy": "no-referrer",
  "Permissions-Policy":
    "camera=(), microphone=(), geolocation=(), accelerometer=(), gyroscope=(), magnetometer=(), payment=(), usb=()",
  "Cross-Origin-Opener-Policy": "same-origin",
  "Cross-Origin-Resource-Policy": "same-origin",
};
// The guest page's content policy: its own scripts, styles and fonts, and reads from its own server
// only. A dashboard's page runs in the app's sealed frames (src/dashboardFrame.ts), srcdoc documents
// that take this policy on top of their own, so it allows what they draw with (their inline scripts
// and styles, data: and blob: images and media, data: fonts); their own policies are what shut them
// (no request, no frame, no form, no navigation). A srcdoc frame is no request, so frame-src 'none'
// leaves them be, as it does inside the wrapper.
export const pagePolicy = [
  "default-src 'none'",
  "script-src 'self' 'unsafe-inline'",
  "style-src 'self' 'unsafe-inline'",
  "img-src 'self' data: blob:",
  "font-src 'self' data:",
  "media-src data: blob:",
  "connect-src 'self'",
  "frame-src 'none'",
  "child-src 'none'",
  "worker-src 'none'",
  "object-src 'none'",
  "manifest-src 'none'",
  "base-uri 'none'",
  "form-action 'none'",
  "frame-ancestors 'none'",
].join("; ");
const otherPolicy = "default-src 'none'; frame-ancestors 'none'; sandbox";

const types: Record<string, string> = {
  ".html": "text/html; charset=utf-8",
  ".js": "text/javascript; charset=utf-8",
  ".css": "text/css; charset=utf-8",
  ".json": "application/json; charset=utf-8",
  ".svg": "image/svg+xml",
  ".png": "image/png",
  ".woff2": "font/woff2",
  ".txt": "text/plain; charset=utf-8",
};

const shareId =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
// The guest page's own addresses: the list of a guest's shares, and one share.
const pagePath =
  /^\/(?:s\/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\/?)?$/;
// A Cloudflare Access token: a JWT, three base64url parts. Anything else is no sign-in.
const accessToken =
  /^[A-Za-z0-9_-]{1,4096}\.[A-Za-z0-9_-]{1,4096}\.[A-Za-z0-9_-]{1,4096}$/;
const reads = {
  "/api/list": "list",
  "/api/view": "view",
  "/api/feeds": "feeds",
  "/api/write": "write",
} as const;
type Op = (typeof reads)[keyof typeof reads];
// A declared write's name, as the engine takes one.
const writeName = /^[a-z][A-Za-z0-9_]{0,39}$/;

// The body this server sends the engine for what the guest page asked, or null when it isn't one of
// the four questions: only the members each takes, never anything else the guest sent.
export function engineBody(op: Op, sent: unknown): string | null {
  if (typeof sent !== "object" || sent === null || Array.isArray(sent))
    return null;
  const { share, request, name, change } = sent as Record<string, unknown>;
  if (op === "list") return JSON.stringify({ op });
  if (typeof share !== "string" || !shareId.test(share)) return null;
  if (op !== "write") return JSON.stringify({ op, share });
  if (
    typeof request !== "string" ||
    !shareId.test(request) ||
    typeof name !== "string" ||
    !writeName.test(name) ||
    typeof change !== "object" ||
    change === null ||
    Array.isArray(change)
  )
    return null;
  return JSON.stringify({ op, share, request, name, change });
}

// A Host header's host name, lower case, without its port or a final dot.
export function hostName(value: unknown): string | null {
  if (typeof value !== "string" || !value || value.length > 300) return null;
  if (!/^[A-Za-z0-9.:[\]-]+$/.test(value)) return null;
  try {
    return new URL(`http://${value}`).hostname.replace(/\.$/, "") || null;
  } catch {
    return null;
  }
}

// The share door's token, read again for each read so a replaced file counts at once: one line,
// trimmed, printable, or null.
export function doorToken(file: string): string | null {
  try {
    const token = readFileSync(file, "utf8").trim();
    return /^[\x21-\x7e]{16,4096}$/.test(token) ? token : null;
  } catch {
    return null;
  }
}

// One line per kind of refusal, at most once a minute each, with how many more there were since:
// the status and a fixed reason only, never a token, an email, an address or a body.
const quiet = 60_000;
const noted = new Map<string, { at: number; repeats: number }>();
function note(status: number, reason: string, now = Date.now()) {
  const key = `${status} ${reason}`;
  const last = noted.get(key);
  if (last && now - last.at < quiet) {
    last.repeats++;
    return;
  }
  if (noted.size >= 200) noted.clear();
  noted.set(key, { at: now, repeats: 0 });
  console.warn(
    "rhythm-share-refused",
    last?.repeats
      ? { status, reason, repeats: last.repeats }
      : { status, reason },
  );
}
// For tests: forget what was logged.
export function resetNotes() {
  noted.clear();
}

// A refusal in the engine's own error shape (docs/dev/sharing.md, Refusals), so the guest page reads
// one shape whoever refused.
export function refusalBody(code: string, message: string) {
  return JSON.stringify({
    jsonrpc: "2.0",
    id: null,
    result: {
      isError: true,
      structuredContent: { error: { code, message } },
      content: [{ type: "text", text: message }],
    },
  });
}
function refuse(
  res: ServerResponse,
  status: number,
  code: string,
  message: string,
  headers: Record<string, string> = {},
) {
  note(status, code);
  res.writeHead(status, {
    ...always,
    "Content-Type": "application/json; charset=utf-8",
    "Content-Security-Policy": otherPolicy,
    ...headers,
  });
  res.end(refusalBody(code, message));
}

// The body's bytes, or 413 as soon as it passes the limit (the rest is read and dropped, up to
// 64 KiB more, then the connection is closed).
function readBody(req: IncomingMessage, limit: number): Promise<Buffer | 413> {
  return new Promise((done, fail) => {
    const chunks: Buffer[] = [];
    let size = 0;
    const take = (chunk: Buffer) => {
      size += chunk.length;
      if (size <= limit) return void chunks.push(Buffer.from(chunk));
      req.off("data", take);
      chunks.length = 0;
      let dropped = 0;
      req.on("data", (rest: Buffer) => {
        dropped += rest.length;
        if (dropped > 65_536) req.destroy();
      });
      done(413);
    };
    req.on("data", take);
    req.once("end", () => done(Buffer.concat(chunks)));
    req.once("error", fail);
    req.once("close", () => fail(new Error("Request closed")));
  });
}

// One read at the engine's door: the share door's token, the guest's Access token copied as it
// came, JSON, and no Origin (the engine refuses any request that has one). The engine's status and
// body, or null when it can't be reached, is too slow, or answers too much.
function askEngine(
  engineUrl: string,
  door: string,
  token: string,
  body: string,
  timeoutMs: number,
): Promise<{ status: number; body: Buffer } | null> {
  return new Promise((done) => {
    let url: URL;
    try {
      url = new URL(
        "share",
        engineUrl.endsWith("/") ? engineUrl : `${engineUrl}/`,
      );
    } catch {
      return done(null);
    }
    const bytes = Buffer.from(body, "utf8");
    const send = url.protocol === "https:" ? httpsRequest : httpRequest;
    let settled = false;
    const finish = (value: { status: number; body: Buffer } | null) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      done(value);
    };
    const ask = send(url, {
      method: "POST",
      headers: {
        Authorization: `Bearer ${door}`,
        "Cf-Access-Jwt-Assertion": token,
        "Content-Type": "application/json",
        "Content-Length": String(bytes.length),
        Accept: "application/json",
      },
    });
    const timer = setTimeout(() => {
      ask.destroy();
      finish(null);
    }, timeoutMs);
    ask.on("error", () => finish(null));
    ask.on("response", (answer) => {
      const chunks: Buffer[] = [];
      let size = 0;
      answer.on("data", (chunk: Buffer) => {
        size += chunk.length;
        if (size > answerLimit) {
          ask.destroy();
          return finish(null);
        }
        chunks.push(chunk);
      });
      answer.on("end", () =>
        finish({
          status: answer.statusCode ?? 502,
          body: Buffer.concat(chunks),
        }),
      );
      answer.on("error", () => finish(null));
    });
    ask.end(bytes);
  });
}

// A fixed word for the log from the engine's refusal (not_signed_in, not_shared, ended, ...).
function engineReason(body: Buffer): string {
  try {
    const code = (
      JSON.parse(body.toString("utf8")) as {
        result?: { structuredContent?: { error?: { code?: unknown } } };
      }
    ).result?.structuredContent?.error?.code;
    return typeof code === "string" && /^[a-z_]{1,40}$/.test(code)
      ? `engine_${code}`
      : "engine_refused";
  } catch {
    return "engine_refused";
  }
}

export function createShareServer(options: ShareServerOptions): Server {
  const { settings, engineUrl, tokenFile } = options;
  const limit = options.limit ?? new ReadLimit();
  const timeoutMs = options.timeoutMs ?? readTimeoutMs;
  const writeTimeout = options.writeTimeoutMs ?? writeTimeoutMs;
  const staticDir =
    options.staticDir ??
    process.env.RHYTHM_STATIC_DIR ??
    fileURLToPath(new URL("../page", import.meta.url));
  let root: string;
  try {
    root = realpathSync(resolve(staticDir));
  } catch {
    root = resolve(staticDir);
  }

  // A read for the guest page (list, view or feeds), or its write, passed on as it is: the engine
  // decides whether the guest may make it.
  async function read(req: IncomingMessage, res: ServerResponse, op: Op) {
    if (req.method !== "POST") {
      req.resume();
      return refuse(res, 405, "method_not_allowed", "Use POST.", {
        Allow: "POST",
      });
    }
    // Only the guest page itself, from the share address: a browser always names its origin on a
    // POST, and another site's page can't name this one.
    const site = req.headers["sec-fetch-site"];
    if (
      req.headers.origin !== settings.origin ||
      (site !== undefined && site !== "same-origin")
    ) {
      req.resume();
      return refuse(res, 403, "cross_origin", "Cross-origin request refused.");
    }
    // Cloudflare adds the guest's sign-in to every request it forwards; without one, no read.
    const token = req.headers["cf-access-jwt-assertion"];
    if (typeof token !== "string" || !accessToken.test(token)) {
      req.resume();
      return refuse(res, 401, "not_signed_in", "Your sign-in has ended.");
    }
    if (
      !String(req.headers["content-type"] ?? "")
        .toLowerCase()
        .startsWith("application/json")
    ) {
      req.resume();
      return refuse(res, 415, "invalid_arguments", "JSON required.");
    }
    const bytes = await readBody(
      req,
      op === "write" ? writeBodyLimit : bodyLimit,
    );
    if (bytes === 413)
      return refuse(res, 413, "invalid_arguments", "Request too large.");
    let sent: unknown = {};
    try {
      if (bytes.length) sent = JSON.parse(bytes.toString("utf8"));
    } catch {
      sent = null;
    }
    const body = engineBody(op, sent);
    if (body === null)
      return refuse(
        res,
        400,
        "invalid_arguments",
        op === "write" ? "That isn't a change." : "That isn't a share's link.",
      );
    const wait = limit.take(guestKey(token));
    if (wait !== null)
      return refuse(
        res,
        429,
        "too_many_reads",
        "Too many reads for now. Try again in a few minutes.",
        { "Retry-After": String(wait) },
      );
    const door = doorToken(tokenFile);
    if (!door)
      return refuse(
        res,
        503,
        "unavailable",
        "This share can't be read right now.",
      );
    // Only the body this server writes reaches the engine, never what the guest sent.
    const answer = await askEngine(
      engineUrl,
      door,
      token,
      body,
      op === "write" ? writeTimeout : timeoutMs,
    );
    if (!answer || answer.status < 200 || answer.status > 599)
      return refuse(
        res,
        503,
        "unavailable",
        "This share can't be read right now.",
      );
    if (answer.status >= 300) note(answer.status, engineReason(answer.body));
    res.writeHead(answer.status, {
      ...always,
      "Content-Type": "application/json; charset=utf-8",
      "Content-Security-Policy": otherPolicy,
      "Content-Length": String(answer.body.length),
    });
    res.end(answer.body);
  }

  // The guest page: index.html at its own addresses, its built files under /assets; nothing else.
  function page(req: IncomingMessage, res: ServerResponse, path: string) {
    if (req.method !== "GET" && req.method !== "HEAD") {
      req.resume();
      return refuse(res, 405, "method_not_allowed", "Use GET.", {
        Allow: "GET, HEAD",
      });
    }
    let file: string | null = null;
    if (pagePath.test(path)) file = resolve(root, "index.html");
    else if (/^\/assets\/[A-Za-z0-9._-]{1,200}$/.test(path)) {
      const candidate = resolve(root, `.${path}`);
      try {
        const real = realpathSync(candidate);
        if (real.startsWith(root + sep) && statSync(real).isFile()) file = real;
      } catch {
        file = null;
      }
    }
    let size = 0;
    try {
      if (file) size = statSync(file).size;
    } catch {
      file = null;
    }
    if (!file) return refuse(res, 404, "not_found", "Not found.");
    const type = types[extname(file)] ?? "application/octet-stream";
    res.writeHead(200, {
      ...always,
      "Content-Type": type,
      "Content-Length": String(size),
      "Content-Security-Policy": type.startsWith("text/html")
        ? pagePolicy
        : otherPolicy,
    });
    if (req.method === "HEAD") return res.end();
    createReadStream(file)
      .on("error", () => res.destroy())
      .pipe(res);
  }

  const server = createServer((req, res) => {
    const path = (req.url ?? "/").split("?")[0] || "/";
    const host = hostName(req.headers.host);
    // The share address's own name; localhost only for the container's health check. Any other name
    // is a site whose DNS was turned to point here, refused before anything else.
    const health = path === "/api/health";
    if (
      host !== settings.host &&
      !(health && (host === "localhost" || host === "127.0.0.1"))
    ) {
      req.resume();
      return refuse(
        res,
        421,
        "wrong_host",
        "This share address doesn't answer to that host name.",
      );
    }
    if (health) {
      req.resume();
      if (req.method !== "GET" && req.method !== "HEAD")
        return refuse(res, 405, "method_not_allowed", "Use GET.", {
          Allow: "GET, HEAD",
        });
      res.writeHead(200, {
        ...always,
        "Content-Type": "application/json; charset=utf-8",
        "Content-Security-Policy": otherPolicy,
      });
      return res.end(req.method === "HEAD" ? undefined : '{"ok":true}');
    }
    const op = Object.hasOwn(reads, path)
      ? reads[path as keyof typeof reads]
      : undefined;
    if (!op && (path === "/api" || path.startsWith("/api/"))) {
      req.resume();
      return refuse(res, 404, "not_found", "Not found.");
    }
    const work = op ? read(req, res, op) : (async () => page(req, res, path))();
    work.catch(() => {
      // Never log a request's body, headers or the engine's answer.
      note(500, "server_error");
      if (!res.headersSent)
        refuse(res, 500, "server_error", "Something went wrong.");
      else res.destroy();
    });
  });
  // A slow client is cut off rather than held.
  server.requestTimeout = 30_000;
  server.headersTimeout = 20_000;
  return server;
}

// Starts the server as the container does, or says why it doesn't: sharing off, no share address, no
// door token, an engine address that isn't one.
export function start(
  env: NodeJS.ProcessEnv = process.env,
): { server: Server } | { refused: string } {
  let settings: ShareSettings;
  try {
    settings = readShareSettings(
      env.RHYTHM_CONFIG || "/etc/rhythm/rhythm.yaml",
    );
  } catch (error) {
    return {
      refused:
        error instanceof ShareSettingsError
          ? `${error.message}. See docs/dev/sharing.md.`
          : "rhythm.yaml could not be read.",
    };
  }
  const tokenFile =
    env.RHYTHM_SHARE_DOOR_TOKEN_FILE || "/run/secrets/share_door_token";
  if (!doorToken(tokenFile))
    return {
      refused:
        "The share door's token file (RHYTHM_SHARE_DOOR_TOKEN_FILE) is missing or empty. Create it and start again.",
    };
  const engineUrl = env.RHYTHM_ENGINE_URL || "http://engine:8080";
  if (!/^https?:\/\/[^\s/?#@]+(?:\/[^\s?#]*)?$/.test(engineUrl))
    return { refused: "RHYTHM_ENGINE_URL is not an http or https address." };
  const host = env.HOST || "127.0.0.1";
  const port = Number(env.PORT || 8080);
  const server = createShareServer({
    settings,
    engineUrl,
    tokenFile,
    staticDir: env.RHYTHM_STATIC_DIR || undefined,
  });
  server.listen(port, host, () =>
    console.log(
      `Rhythm of Life share container on http://${host.includes(":") ? `[${host}]` : host}:${port}`,
    ),
  );
  return { server };
}

function main() {
  const started = start();
  if ("refused" in started) {
    console.error(started.refused);
    process.exit(1);
  }
  const { server } = started;
  const stop = () => {
    server.close(() => process.exit(0));
    setTimeout(() => process.exit(0), 5000).unref();
  };
  process.on("SIGTERM", stop);
  process.on("SIGINT", stop);
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href)
  main();
