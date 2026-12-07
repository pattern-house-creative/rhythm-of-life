import { settings } from "./config.js";
import { json, readJson, requestGuard } from "./http.js";
import {
  answerRejected,
  callTool,
  EngineError,
  engineTarget,
  listTools,
  sharedToken,
} from "./engine.js";
import {
  cookieValue,
  credentialOf,
  maxAgeSeconds,
  newSession,
  runAs,
  sessionOf,
} from "./viewerScope.js";
import type { ViewerSession } from "./viewerScope.js";

// Signing in (docs/security.md, Signing in; SB-P1-11; docs/dev/family-accounts.md section 4): off
// unless rhythm.yaml says app.viewers: on or required. While off, nothing here reads a cookie or
// changes a call: every route answers exactly as before, with the app token's household view, and
// /api/viewer answers {available: false}.
//
// While on, someone at the app types a one-time code made for one person or one shared screen (on
// the host, rhythm viewer invite, or on the Members page). This server makes a new session
// (viewerScope.ts), registers its credential with the engine using the app token and that code
// (app_viewer enrol), and sets an HttpOnly cookie that holds the session's handle, never a
// credential and never a person: the engine reads the person (or the screen) from the credential
// alone. Each later request with that cookie reaches the engine with the session's own credential.
// With on, a request without one, or with a cookie this server did not make, gets the household
// view, as before. With required, it gets 401 {signIn: true} on every route but /api/viewer and
// /api/health, so nothing on the stack's network reads the household view without a credential
// (A-SEC-1); the static files and the sign-in page they make are served to anyone. A header or a
// cookie is never taken as identity, and no token reaches the browser.
//
// The Node server and the dev server run browser routes through withViewerSessions. The four watch
// routes authenticate their own per-projection keys and screen sessions (watch.ts). A hosted front
// end's api/ functions have no sessions: each runs its handler through hostedRoute, which answers as
// this server does a request with no session (401 with required, the household view otherwise).
//
// Settings that can't be read (a rhythm.yaml that is not valid on this server's first read) fail
// closed: every data route answers 503 and /api/viewer offers nothing, never the household view.

const plainName = "rhythm-viewer";
// Over HTTPS the cookie takes the __Host- prefix: sent only to this exact host, over HTTPS, path /.
const secureName = "__Host-rhythm-viewer";
const secure = (request: Request) => new URL(request.url).protocol === "https:";
const cookieName = (request: Request) =>
  secure(request) ? secureName : plainName;

// The sign-in mode rhythm.yaml sets: off (also with no app.viewers key, or no rhythm.yaml at all),
// on or required; null when the settings can't be read, which fails closed (above).
type Mode = "off" | "on" | "required";
function mode(): Mode | null {
  try {
    const now = settings();
    return now.viewersRequired ? "required" : now.viewers ? "on" : "off";
  } catch {
    return null;
  }
}
const unreadable = () =>
  json(
    { error: "The app's settings can't be read, so nothing is served." },
    503,
  );
// Fails closed: settings that no longer load count as required, so no route reads the household
// view for a request with no session meanwhile.
const required = () => {
  try {
    return settings().viewersRequired;
  } catch {
    return true;
  }
};

// The routes a request with no session reaches while signing in is required: the sign-in itself and
// the health check (which names no record).
const openWhenRequired: ReadonlySet<string> = new Set(["/api/health"]);
// Group a burst of dashboard/instance reads from one session before asking the engine.
// Close the batch before sending whoami: a later request, even during the RPC, must not
// inherit an authorization decision that might already have been made before it arrived.
const checking = new Map<string, ReturnType<typeof sessionIdentity>>();
function dashboardIdentity(session: ViewerSession) {
  const key = engineTarget()?.url + ":" + credentialOf(sharedToken(), session);
  const pending = checking.get(key);
  if (pending) return pending;
  const check = new Promise<void>(resolve => setTimeout(resolve, 4)).then(() => {
    checking.delete(key);
    return sessionIdentity(session, AbortSignal.timeout(20_000));
  });
  checking.set(key, check);
  return check;
}
export const signInFirst = () =>
  json({ error: "Sign in to see this.", signIn: true }, 401);

// The value of this request's session cookie, or null when it sent none.
function cookieOf(request: Request): string | null {
  const wanted = cookieName(request);
  for (const part of (request.headers.get("cookie") ?? "").split(";")) {
    const at = part.indexOf("=");
    if (at > 0 && part.slice(0, at).trim() === wanted)
      return part.slice(at + 1).trim();
  }
  return null;
}

const setCookie = (request: Request, value: string, age: number) =>
  `${cookieName(request)}=${value}; Path=/; HttpOnly; SameSite=Strict; Max-Age=${age}${secure(request) ? "; Secure" : ""}`;

function withCookie(response: Response, cookie: string): Response {
  const headers = new Headers(response.headers);
  headers.append("Set-Cookie", cookie);
  return new Response(response.body, {
    status: response.status,
    statusText: response.statusText,
    headers,
  });
}
const cleared = (request: Request, response: Response) =>
  withCookie(response, setCookie(request, "", 0));

// This request's session: none (no cookie), forged (a cookie this server did not make with this app
// token, or one past its 30 days), or a session.
function readSession(request: Request): {
  sent: boolean;
  session: ViewerSession | null;
} {
  const value = cookieOf(request);
  if (value === null) return { sent: false, session: null };
  return { sent: true, session: sessionOf(value, sharedToken()) };
}

type Handler = (request: Request) => Promise<Response>;

// Every route but /api/viewer itself: with signing in off, the handler as it was. With it on, a
// request with a valid session cookie is answered with the session's credential; one whose cookie
// is not valid gets the household view and the cookie cleared; and when the engine refuses the
// session's credential (signed out, revoked, its person suspended) the cookie is cleared too, so
// the browser's next request is the household view's. With it required, every one of those that
// would have read the household view is 401 {signIn: true} instead (the cookie cleared as above).
export function withViewerSessions(
  routes: Record<string, Handler>,
): Record<string, Handler> {
  const wrapped: Record<string, Handler> = {};
  for (const [path, handler] of Object.entries(routes))
    wrapped[path] = async (request) => {
      const now = mode();
      if (now === "off") return handler(request);
      if (now === null)
        return openWhenRequired.has(path) ? handler(request) : unreadable();
      const must = now === "required" && !openWhenRequired.has(path);
      const { sent, session } = readSession(request);
      if (!session) {
        const answer = must ? signInFirst() : await handler(request);
        return sent ? cleared(request, answer) : answer;
      }
      // A handler may answer from its configuration or cache without asking the engine.
      // In required mode the engine must accept this session before that handler runs.
      if (must) {
        try {
          const sharedRead = request.method === "GET" && (path === "/api/instance" || path === "/api/dashboards");
          const identity = await (sharedRead ? dashboardIdentity(session) : sessionIdentity(session, request.signal));
          if (!identity)
            return cleared(request, signInFirst());
          request.signal.throwIfAborted();
        } catch (error) {
          answerRejected("app_viewer", error, request.signal);
          return json({ error: "The sign-in service is unavailable." }, 503);
        }
      }
      const { value, ended } = await runAs(session, () => handler(request));
      if (!ended) return value;
      return cleared(request, must ? signInFirst() : value);
    };
  wrapped["/api/viewer"] = (request) => handleViewer(request);
  return wrapped;
}

// A hosted front end's function (app/api/*.ts, deploy/vercel/): it has no sessions, so it answers
// as withViewerSessions does a request with none. With app.viewers: required, 401 {signIn: true}
// without calling the engine; with settings it can't read, 503; otherwise the household view, as
// before. /api/health, which names no record, is not run through it.
export function hostedRoute(
  handler: (request: Request) => Promise<Response> | Response,
): (request: Request) => Promise<Response> {
  return async (request) => {
    const now = mode();
    if (now === null) return unreadable();
    if (now === "required") return signInFirst();
    return handler(request);
  };
}

const person = (id: string) => {
  const known = settings().people.find((p) => p.id === id);
  return known ? { id: known.id, name: known.name } : { id, name: id };
};
const personOf = (result: Record<string, unknown>) =>
  typeof result.person === "string" &&
  /^[a-z][a-z0-9-]{0,31}$/.test(result.person)
    ? person(result.person)
    : null;
const screenOf = (result: Record<string, unknown>) =>
  typeof result.screen === "string" &&
  /^[a-z0-9][a-z0-9-]{0,23}$/.test(result.screen)
    ? result.screen
    : null;

// Whether the engine offers signing in now (app_viewer is listed only while its app.viewers is on
// or required): true or false from a listing it gave, null when there is none to go by (the engine
// is down or restarting, the listing failed a moment ago, or the app token's credential expired).
// Asked with the app token, outside any session.
async function offered(
  signal: AbortSignal,
  fetcher: typeof fetch,
): Promise<boolean | null> {
  const tools = await runAs(null, () => listTools(signal, fetcher));
  return tools.value ? tools.value.has("app_viewer") : null;
}

// What GET /api/viewer answers for a browser with no session.
const signedOut = () => ({
  available: true,
  required: required(),
  person: null,
  screen: null,
  admin: false,
});

async function sessionIdentity(
  session: ViewerSession,
  signal: AbortSignal,
  fetcher: typeof fetch = fetch,
) {
  try {
    const { value, ended } = await runAs(session, () =>
      callTool("app_viewer", { op: "whoami" }, signal, fetcher),
    );
    const person = personOf(value);
    const screen = person ? null : screenOf(value);
    if (ended || (!person && !screen)) return null;
    return { person, screen, admin: !!person && value.admin === true };
  } catch (error) {
    if (error instanceof EngineError && error.reason === "engine_auth") return null;
    throw error;
  }
}

// GET /api/viewer: {available, required, person, screen, admin}: whether signing in is offered
// here and whether it is required, and whom this browser's session speaks for: a person ({id,
// name}), or a shared screen (its name), both null for the household view; admin is true for a
// Family admin's own session, which alone opens the Members page. POST {op: "enrol", code} signs
// in with a one-time code; POST {op: "end"} signs this browser's session out.
export async function handleViewer(
  request: Request,
  fetcher: typeof fetch = fetch,
): Promise<Response> {
  if (request.method !== "GET" && request.method !== "POST")
    return json({ error: "Method not allowed" }, 405, { Allow: "GET, POST" });
  const rejected = requestGuard(request, request.method);
  if (rejected) return rejected;
  const now = mode();
  if (now === null) return unreadable();
  if (now === "off" || !sharedToken())
    return request.method === "GET"
      ? json({ available: false })
      : json({ error: "Signing in is off" }, 404);
  const { sent, session } = readSession(request);
  if (request.method === "GET") {
    // The engine no longer offers it (its app.viewers is off): a cookie this browser still sends
    // is cleared, as the engine refuses its credential (401) anyway. When it could not be asked,
    // nothing is known: the cookie stays, so a session outlives an engine restart.
    const offers = await offered(request.signal, fetcher);
    if (offers === null)
      return json({ error: "Source response unavailable or invalid" }, 502);
    if (!offers) {
      const answer = json({ available: false });
      return sent ? cleared(request, answer) : answer;
    }
    if (!session) {
      const answer = json(signedOut());
      return sent ? cleared(request, answer) : answer;
    }
    try {
      const identity = await sessionIdentity(session, request.signal, fetcher);
      return identity
        ? json({ ...signedOut(), ...identity })
        : cleared(request, json(signedOut()));
    } catch (error) {
      answerRejected("app_viewer", error, request.signal);
      return json({ error: "Source response unavailable or invalid" }, 502);
    }
  }
  let body: unknown;
  try {
    body = await readJson(request, 1024);
  } catch {
    return json({ error: "Invalid or oversized request" }, 400);
  }
  const fields =
    body && typeof body === "object" && !Array.isArray(body)
      ? (body as Record<string, unknown>)
      : {};
  const keys = Object.keys(fields).sort().join(",");
  if (fields.op === "end" && keys === "op") {
    // Signed out here whatever the engine answers; the answer's ended says whether the engine ended
    // the session too: true once it did, or when it already refuses the credential (signed out,
    // revoked, its person suspended or gone), or when this browser held no session to end. False
    // when the engine couldn't be reached or answered otherwise: the credential then stays enabled
    // there until its 30 days end (ViewerSessions.Lifetime) or an admin or the operator signs it
    // out, though no browser holds its handle any more.
    let ended = !session;
    if (session)
      try {
        const answer = await runAs(session, () =>
          callTool("app_viewer", { op: "end" }, request.signal, fetcher),
        );
        ended = answer.ended || answer.value.ended === true;
      } catch (error) {
        if (error instanceof EngineError && error.reason === "engine_auth")
          ended = true;
        else answerRejected("app_viewer", error, request.signal);
      }
    return cleared(request, json({ ...signedOut(), ended }));
  }
  if (
    fields.op !== "enrol" ||
    keys !== "code,op" ||
    typeof fields.code !== "string" ||
    fields.code.length < 1 ||
    fields.code.length > 40
  )
    return json({ error: "Invalid or oversized request" }, 400);
  // A new session for this browser; one it had before is signed out first.
  if (session)
    await runAs(session, () =>
      callTool("app_viewer", { op: "end" }, request.signal, fetcher),
    ).catch(() => {});
  const token = sharedToken();
  const fresh = newSession();
  try {
    const { value } = await runAs(null, () =>
      callTool(
        "app_viewer",
        {
          op: "enrol",
          code: fields.code,
          credential: credentialOf(token, fresh),
        },
        request.signal,
        fetcher,
      ),
    );
    const who = personOf(value);
    const screen = who ? null : screenOf(value);
    if (!who && !screen) {
      const refused = json(
        { error: "That code did not work. Ask for a new one." },
        400,
      );
      return session ? cleared(request, refused) : refused;
    }
    // Whether the new session is an admin's is asked on the next GET: enrol does not say.
    return withCookie(
      json({ ...signedOut(), person: who, screen }),
      setCookie(request, cookieValue(token, fresh), maxAgeSeconds),
    );
  } catch (error) {
    if (error instanceof EngineError && error.reason === "not_connected")
      return json({ error: "Signing in is off" }, 404);
    answerRejected("app_viewer", error, request.signal);
    return json({ error: "Source response unavailable or invalid" }, 502);
  }
}
