// @vitest-environment jsdom
import { describe, expect, it } from "vitest";
import { cleanAnswer, cleanConnection, connectionRequest, fullAccessNeeded, levelLine, runtimeLines } from "../src/connections";
import { cleanDashboardData, cleanWriteAnswer, sessionLink } from "../src/dashboards";

// T3 sessions (docs/dev/agent-sessions.md): the Connections contract for a T3 environment, the frame's session links, and
// a session write's answer. The Agent Team page itself is drawn in agent-team.test.ts.

const connection = "11111111-1111-4111-8111-111111111111";
const work = "22222222-2222-4222-8222-222222222222";

function feed() {
  const controls = (steer: string | null, interrupt: string | null) => ({
    steer: { ok: steer === null, reason: steer, delivery: "steer" },
    interrupt: { ok: interrupt === null, reason: interrupt, run: interrupt === null ? "run-demo-2" : null },
    resume: { ok: false, reason: "T3 has no resume operation." },
    link: { ok: true, reason: null },
    unlink: { ok: false, reason: "This session is not linked to work." },
  });
  return {
    kind: "sessions",
    status: "ok",
    asOf: "2026-11-23T12:00:00Z",
    connections: [{
      id: connection, label: "DEMO T3", environment: { id: "env-demo", label: "DEMO environment", version: "0.1.11" },
      mode: "operate", access: "operate", stale: false, observedAt: "2026-11-23T11:59:00Z",
      capabilities: { resume: { supported: false, reason: "T3 has no resume operation." }, launch: { supported: true, reason: null } },
      projects: [{ id: "proj-demo", collection: "agent-demo" }],
    }],
    sessions: [
      { connection, thread: "thread-demo-lead", title: "DEMO lead", project: { id: "proj-demo", collection: "agent-demo" }, status: "waiting",
        provider: "acct-a", model: "model-demo", observedModel: null, effort: null, link: "https://app.t3.codes/threads/env-demo/thread-demo-lead",
        parent: null, relationship: null, children: ["thread-demo-child"], runs: [], work: [], unlinked: true, actions: [],
        dispatch: { role: "lead", project: "agent-demo", state: "running", requestedMode: "full-access", runtimeMode: "auto",
          capped: "lower than requested: its mode was changed in T3 after Rhythm launched it" },
        controls: controls(null, "Nothing is running in this session.") },
      { connection, thread: "thread-demo-child", title: "DEMO worker", project: { id: "proj-demo", collection: "agent-demo" }, status: "running",
        provider: "acct-a", model: "model-demo", observedModel: "model-demo", effort: null, link: "https://app.t3.codes/threads/env-demo/thread-demo-child",
        parent: "thread-demo-lead", relationship: "subagent", children: [], runs: [{ run: "run-demo-2", status: "running" }],
        work: [{ id: work, graphId: `memory:memory:${work}`, state: "active", claim: { label: "DEMO worker - demo-helper" }, source: "person" }],
        unlinked: false, actions: [{ request: "33333333-3333-4333-8333-333333333333", verb: "steer", state: "confirmed", reason: null, at: "2026-11-23T11:58:00Z" }],
        dispatch: { role: "worker", work, lane: "t3/demo-lane", ticket: { state: "working", hold: null, reason: null, grant: work, grantActive: true, worker: "thread-demo-child",
          lead: "thread-demo-lead", next: "worker", since: "2026-11-23T11:00:00Z" } },
        controls: controls("DEMO worker - demo-helper holds the work this session is linked to, so its controls stay with that owner.", "T3 stops a delegated session through the session that started it.") },
    ],
    launches: [],
    dispatch: { connection, mode: "on", leads: 1, held: 0, waiting: 0, notices: 1, resuming: 0, resumesGivenUp: 0, modesCapped: 0 },
  };
}

describe("a T3 environment in Connections", () => {
  const runtime = {
    address: "https://t3.example.invalid/mcp", server: { name: "t3-code", version: "0.1.11" }, access: "read-only", signIn: 2,
    signedInAt: "2026-11-23T10:00:00Z", expiresAt: "2026-12-23T10:00:00Z",
    capabilities: { observe: { supported: true, reason: null }, steer: { supported: false, reason: "Rhythm's T3 sign-in is read only." },
      resume: { supported: false, reason: "T3 has no resume operation." }, link: { supported: true, reason: null } },
    projects: [{ id: "proj-demo", collection: "agent-demo" }],
  };
  const row = {
    id: connection, connector: "t3", origin: "runtime", label: "DEMO T3", subject: "household", account: "env-demo",
    accountLabel: "DEMO environment", managedBy: "rhythm", mode: "observe", credential: "present",
    health: { state: "ok", reason: null, checkedAt: "2026-11-23T10:00:00Z" },
    data: { syncedAt: "2026-11-23T10:01:00Z", records: 5, newestAt: null, failedAt: null, reason: null },
    actions: { open: 0, recent: [] }, createdAt: "2026-11-23T10:00:00Z", updatedAt: "2026-11-23T10:00:00Z", runtime,
  };

  it("reads its runtime member and says what its sign-in and server allow", () => {
    const c = cleanConnection(row)!;
    expect(c.runtime?.access).toBe("read-only");
    const lines = runtimeLines(c.runtime!, (iso) => iso.slice(0, 10));
    expect(lines.signIn).toBe("T3 0.1.11 · sign-in is read only · signed in 2026-11-23 · sign-in ends 2026-12-23.");
    // An engine from before the level was recorded sends none: not known.
    expect(lines.level).toBe("Sign-in level: not known until it signs in again.");
    expect(lines.controls).toContain("steer unavailable (Rhythm's T3 sign-in is read only.)");
    expect(lines.projects).toBe("Mapped: proj-demo → agent-demo.");
    // A runtime connection without its runtime member isn't shown.
    expect(cleanConnection({ ...row, runtime: null })).toBeNull();
  });

  it("keeps where its session links start only as a link can start, and an older engine's none", () => {
    const prefix = (linkPrefix: unknown) => cleanConnection({ ...row, runtime: { ...runtime, linkPrefix } })?.runtime?.linkPrefix;
    expect(cleanConnection(row)?.runtime?.linkPrefix).toBeNull();
    expect(prefix("https://app.t3.example.invalid/threads/env-demo/")).toBe("https://app.t3.example.invalid/threads/env-demo/");
    expect(prefix("https://t3.example.invalid:8443/web/threads/env%3Ademo/")).toBe("https://t3.example.invalid:8443/web/threads/env%3Ademo/");
    for (const refused of ["http://app.t3.example.invalid/threads/env-demo/", "https://app.t3.example.invalid/threads/env-demo",
      "https://app.t3.example.invalid/threads/env-demo/t1", "https://user@app.t3.example.invalid/threads/env-demo/",
      "https://app.t3.example.invalid/threads/env-demo/?x=1", "https://app.t3.example.invalid/elsewhere/env-demo/"])
      expect(prefix(refused), refused).toBeNull();
    // One of the wrong kind hides the connection, as any other member does.
    expect(prefix(42)).toBeUndefined();
  });

  it("shows the sign-in's level in T3's words, and what below Full access holds", () => {
    const read = (level: unknown) => cleanConnection({ ...row, runtime: { ...runtime, access: level === "read-only" ? "read-only" : "operate", level } })?.runtime;
    expect(read("full")?.level).toBe("full");
    expect(runtimeLines(read("full")!, (iso) => iso).level).toBe("Sign-in level: Full access.");
    expect(runtimeLines(read("read-only")!, (iso) => iso).level).toBe("Sign-in level: Read only.");
    expect(runtimeLines(read("below-full")!, (iso) => iso).level)
      .toBe("Sign-in level: below Full access. Dispatch, Grill it and hand-offs need Full access. Sign in again and choose Full access.");
    expect(levelLine("below-full")).toContain(fullAccessNeeded);
    expect(read(null)?.level).toBeNull();
    // A level outside the contract isn't shown.
    expect(read("supervised")).toBeUndefined();
  });

  it("takes exactly each sign-in and mapping op's members", () => {
    expect(connectionRequest({ op: "signin", connector: "t3", label: "DEMO T3", subject: "household", address: "https://t3.example.invalid" })).not.toBeNull();
    expect(connectionRequest({ op: "signin", connector: "board", label: "x", subject: "household", address: "https://t3.example.invalid" })).toBeNull();
    expect(connectionRequest({ op: "finish", signIn: connection, returned: "http://localhost/rhythm/t3-signed-in?code=x&state=y" })).not.toBeNull();
    expect(connectionRequest({ op: "finish", signIn: "not-a-uuid", returned: "x" })).toBeNull();
    expect(connectionRequest({ op: "map", connection, project: "proj-demo", collection: "" })).not.toBeNull();
    expect(connectionRequest({ op: "map", connection, project: "proj-demo", collection: "x".repeat(81) })).toBeNull();
    expect(connectionRequest({ op: "reauth", connection, extra: "x" })).toBeNull();
  });

  it("reads a sign-in's approval page and an environment's projects", () => {
    const answer = cleanAnswer({ ok: true, op: "signin", signIn: { id: connection, url: "https://t3.example.invalid/oauth/mcp/authorize?x=1",
      expiresAt: "2026-11-23T10:10:00Z", redirect: "http://localhost/rhythm/t3-signed-in" } });
    expect(answer).toMatchObject({ ok: true, op: "signin", signIn: { id: connection } });
    expect(cleanAnswer({ ok: true, op: "signin", signIn: { id: connection, url: "javascript:alert(1)", expiresAt: null, redirect: "x" } })).toBeNull();
    expect(cleanAnswer({ ok: true, op: "projects", projects: [{ id: "proj-demo", title: "DEMO project", collection: null }] }))
      .toEqual({ ok: true, op: "projects", projects: [{ id: "proj-demo", title: "DEMO project", collection: null }] });
  });
});

describe("a sessions feed on a dashboard", () => {
  it("is read without a star, and only its own links open", () => {
    const data = cleanDashboardData({ asOf: "2026-11-23T12:00:00Z", dashboard: { id: connection, version: 1 }, feeds: { sessions: feed() } })!;
    expect(data.feeds.sessions.kind).toBe("sessions");
    expect(sessionLink(data, "https://app.t3.codes/threads/env-demo/thread-demo-lead")).toBe(true);
    expect(sessionLink(data, "https://elsewhere.example.invalid/")).toBe(false);
    expect(sessionLink(data, "javascript:alert(1)")).toBe(false);
  });

  it("passes a session action's outcome to the page", () => {
    const answer = cleanWriteAnswer({ ok: true, write: { id: connection, dashboard: connection, version: 1, name: "steer", kind: "session",
      summary: "Message: DEMO lead", writtenAt: "2026-11-23T12:00:00Z", undoneAt: null,
      action: { id: connection, verb: "steer", state: "queued", code: null, reason: null } } });
    expect(answer).toMatchObject({ ok: true, write: { kind: "session" }, action: { state: "queued" } });
  });
});
