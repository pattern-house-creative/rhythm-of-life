// @vitest-environment jsdom
import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { JSDOM, VirtualConsole } from "jsdom";
import { afterEach, describe, expect, it, vi } from "vitest";
import { frameDocument, framePolicy } from "../src/dashboardFrame";
import { cleanDashboardData, cleanWriteAnswer } from "../src/dashboards";
import { hasAuthoredLauncherPreview } from "../src/launcherPreviewModel";
import { starterPage } from "../../scripts/starter-page.mjs";

// Agent Team (docs/dev/agent-team.md): the starter's drill-down pages, the Sky, the Tower and the Planets, each a view of one shared core,
// drawn against a team feed and a sessions feed, each control asking through its declared write with the revision,
// connection or request id it needs.

const starter = (name: string) => readFileSync(resolve(process.cwd(), "../engine/src/Cli/Starter", name), "utf8");
// Each page as the starter saves it (StarterWorkspace.Draft): its view put into the shared core, its launcher marker first,
// then the shared style, then the page.
const page = starterPage("agents") as string;
const towerPage = starterPage("tower") as string;
const planetsPage = starterPage("planets") as string;
const scripts = (html: string) => [...html.matchAll(/<script>([\s\S]*?)<\/script>/g)].map((m) => m[1]);
const connection = "11111111-1111-4111-8111-111111111111";
const work = "22222222-2222-4222-8222-222222222222";
const ready = "33333333-3333-4333-8333-333333333333";
const note = "44444444-4444-4444-8444-444444444444";
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

function team() {
  return {
    kind: "team", status: "ok", asOf: "2026-11-23T12:00:00Z",
    dispatch: { connection, mode: "on", leads: 1, held: 0, waiting: 0, notices: 0, resuming: 0, resumesGivenUp: 0, modesCapped: 0, pause: { ok: true, reason: null } },
    board: { id: "55555555-5555-4555-8555-555555555555", graphId: "rhythm:dashboard:55555555-5555-4555-8555-555555555555" },
    // A request carried from before the work layer, with its own options: it stays answerable with its labels until answered.
    decisions: [{ work, graphId: `memory:${work}`, revision: 7, state: "review", project: "agent-demo", title: "DEMO: notify the host",
      key: "99999999-9999-4999-8999-999999999999", question: "Notify the host before joining?", owner: "household", canAnswer: true, action: false,
      options: [{ letter: "A", text: "Notify first" }, { letter: "B", text: "Join silently" }], lead: true }],
    ready: [{ work: ready, graphId: `memory:${ready}`, revision: 1, title: "DEMO: record an observation", project: "agent-demo" }],
    handoffs: [
      { id: note, graphId: `memory:${note}`, revision: 3, private: false, title: "DEMO brainstorm the widgets", from: "DEMO desk - demo-agent",
        kind: "brainstorm", state: "open", by: null, how: null, until: null, thread: null, connection: null, pickedAt: null,
        updatedAt: "2026-11-22T12:00:00Z", text: "OPEN hand-off from DEMO desk - demo-agent: DEMO brainstorm the widgets" },
      { id: "66666666-6666-4666-8666-666666666666", graphId: "memory:6", revision: 1, private: true, title: "DEMO private reflection", from: null,
        kind: null, state: "picked_up", by: "alex", how: "copy", until: "2026-11-24T12:00:00Z", thread: null, connection: null,
        pickedAt: "2026-11-23T11:00:00Z", updatedAt: "2026-11-23T11:00:00Z", text: "OPEN hand-off" },
    ],
    personal: { ok: true, reason: null, connection, project: "proj-demo-personal" },
    outside: [{ work: "77777777-7777-4777-8777-777777777777", graphId: "memory:7", title: "DEMO: hide a list", project: "agent-demo", state: "active",
      label: "DEMO desk - demo-helper", session: "DEMO desk", agent: "demo-helper", claimedAt: "2026-11-23T11:30:00Z", expiresAt: "2026-11-23T13:30:00Z" }],
    activity: [{ at: "2026-11-23T11:40:00Z", agent: "demo-helper", session: "DEMO desk", repo: "demo-repo", text: "Moved a list behind a toggle", work: "77777777" }],
    projects: [{ slug: "agent-demo", name: "DEMO project", pipeline: { ready: { count: 1, newest: "DEMO: record an observation" },
      active: { count: 1, newest: "DEMO: write the notes" } }, delivery: { checks: ["private-main", "nas"], evidence: "DEMO commit abc1234", at: "2026-11-22T10:00:00Z" } }],
    doneThisWeek: 4,
    timeline: [
      { at: "2026-11-23T11:58:00Z", kind: "dispatch", project: "agent-demo", thread: "thread-demo-child", work, who: "Rhythm", tone: "run", text: "Worker claimed its ticket", link: "https://app.t3.codes/threads/env/thread-demo-child" },
      { at: "2026-11-23T11:40:00Z", kind: "activity", project: null, thread: null, work: "77777777", who: "demo-helper", tone: "idle", text: "demo-repo · Moved a list behind a toggle" },
      ...[1, 2, 3, 4].map((i) => ({ at: `2026-11-23T10:0${i}:00Z`, kind: "dispatch", project: "agent-demo", thread: null, work: null, who: "Rhythm", tone: "idle", text: `DEMO older event ${i}` })),
    ],
  };
}

function sessions(more: Record<string, unknown>[] = []) {
  const controls = (steer: string | null) => ({
    steer: { ok: steer === null, reason: steer, delivery: "steer" }, interrupt: { ok: true, reason: null, run: "run-demo-1" },
    resume: { ok: false, reason: "No resume." }, link: { ok: true, reason: null }, unlink: { ok: false, reason: "Not linked." },
    model: { ok: true, reason: null, current: "model-demo" },
  });
  const base = { connection, project: { id: "proj-demo", collection: "agent-demo" }, provider: "acct-a", model: "model-demo", observedModel: "model-demo",
    runtimeMode: "full-access", createdAt: "2026-11-23T11:00:00Z", updatedAt: new Date().toISOString(), runs: [], actions: [], children: [],
    pendingRequests: 0, backgroundTasks: 0, blockedOnThreadWait: false, controls: controls(null) };
  return {
    kind: "sessions", status: "ok", asOf: "2026-11-23T12:00:00Z", connections: [], launches: [],
    models: [
      { target: "alpha", label: "alpha · Model One · high", model: "alpha · Model One · high", modelId: "model-one", provider: "acct-a", effort: "high", reserve: false, limitedUntil: null },
      { target: "beta", label: "beta · model-two", model: "beta · model-two", modelId: "model-two", provider: "acct-b", effort: "default", reserve: false, limitedUntil: null },
    ],
    sessions: [
      { ...base, thread: "thread-demo-lead", title: "DEMO lead", status: "running", createdBy: "agent", creationSource: "mcp", link: "https://app.t3.codes/threads/env/thread-demo-lead",
        parent: null, work: [], unlinked: true, dispatch: { role: "lead", project: "agent-demo", state: "running" } },
      { ...base, thread: "thread-demo-child", title: "Rhythm-work-22222222-2222-4222-8222-222222222222-b3ac", status: "running", createdBy: "agent", creationSource: "mcp",
        link: null, parent: "thread-demo-lead",
        work: [{ id: work, graphId: `memory:${work}`, state: "active", claim: { label: "DEMO worker - demo-agent", expiresAt: "2026-11-23T13:00:00Z" }, source: "launch" }],
        unlinked: false, dispatch: { role: "worker", work, lane: "t3/demo-lane", ticket: { state: "working", next: "worker" } } },
      { ...base, thread: "thread-demo-manual", title: "DEMO by hand", status: "running", createdBy: "user", creationSource: "app", link: null, parent: null,
        work: [], unlinked: true, dispatch: null },
      ...more.map((m) => ({ ...base, createdBy: "agent", creationSource: "mcp", link: "https://app.t3.codes/threads/env/x", parent: null, work: [], unlinked: true, dispatch: null, ...m })),
    ],
  };
}

function draw(edits: boolean, write = vi.fn().mockResolvedValue({ ok: true, summary: "DEMO done", action: { id: "x", verb: "answer", state: "confirmed" } }), mode?: string,
  more: Record<string, unknown>[] = [], shape?: string, questions?: Record<string, unknown>[]) {
  const openLink = vi.fn(), openStar = vi.fn();
  let deliver: (data: unknown) => void = () => {};
  Object.defineProperty(window, "rhythm", { value: { write, openLink, openStar, onData: (fn: (d: unknown) => void) => (deliver = fn) }, configurable: true });
  if (mode) document.documentElement.dataset.mode = mode;
  else delete document.documentElement.dataset.mode;
  if (shape) document.documentElement.dataset.shape = shape;
  else delete document.documentElement.dataset.shape;
  document.body.innerHTML = page.replace(/<script>[\s\S]*?<\/script>/g, "");
  const run = new Function("rhythm", scripts(page).join("\n;\n"));
  run((window as unknown as { rhythm: unknown }).rhythm);
  const feedTeam = team();
  // A hand-off whose title still carries its prefix: the page shows the subject alone.
  feedTeam.handoffs.push({ ...feedTeam.handoffs[0], id: "88888888-8888-4888-8888-888888888888", title: "OPEN hand-off: DEMO shed list", from: null });
  const memories = [{ id: ready, preview: "DEMO: record an observation" }, { id: work, preview: "DEMO: notify the host" }];
  const data = { feeds: { team: questions ? { ...feedTeam, questions } : feedTeam, sessions: sessions(more), work: { status: "ok", memories } }, edits };
  deliver(data);
  const buttons = () => [...document.querySelectorAll("button")];
  const find = (label: string) => buttons().find((b) => b.textContent === label)!;
  const press = (label: string) => find(label).click();
  const tab = (id: "tabPic" | "tabNeeds" | "tabPick") => (document.querySelector(`#${id}`) as HTMLButtonElement).click();
  // A row's quiet text link.
  const linkIn = (inside: string, label: string) =>
    [...document.querySelectorAll("li.team-row")].find((r) => r.textContent?.includes(inside))!.querySelectorAll<HTMLButtonElement>("button.team-link")
      .values().find((b) => b.textContent === label)!;
  // A question's option cards by their place, A first.
  const option = (letter: string) => [...document.querySelectorAll<HTMLButtonElement>(".team-option")][letter.charCodeAt(0) - 65];
  // What the sky says of an agent: its moon's label ends with its state.
  const star = (ticket: string) => [...document.querySelectorAll("#map .moon")].map((g) => g.getAttribute("aria-label")!).find((l) => l.includes(ticket))!;
  const planet = (name: string) => [...document.querySelectorAll("#map .pnode")].find((g) => g.getAttribute("aria-label")?.startsWith(name))!;
  return { write, openLink, openStar, buttons, find, press, tab, linkIn, option, star, planet, data, redraw: () => deliver(data),
    showDecision: (changes: Record<string, unknown>) => { Object.assign(feedTeam.decisions[0], changes); deliver(data); } };
}
const shown = (id: string) => !(document.querySelector(`#${id}`) as HTMLElement).hidden;
const click = (n: Element) => n.dispatchEvent(new MouseEvent("click", { bubbles: true }));

describe("the Agent Team page", () => {
  it("shows the personal action, reason and resumption, and confirms it once as the named viewer", async () => {
    vi.useFakeTimers();
    const { tab, find, write, showDecision } = draw(true);
    const request = "88888888-8888-4888-8888-888888888888";
    showDecision({ key: request, action: true, question: "Run a live call", owner: "alex", reason: "Requires your signed-in account.",
      resumes: "The lead checks the result.", canAnswer: false, options: [{ letter: "A", text: "Completed" }] });
    tab("tabNeeds");
    expect(document.querySelector("#needs")?.textContent).toContain("Requires your signed-in account.");
    expect(document.querySelector("#needs")?.textContent).toContain("The lead checks the result.");
    expect(find("Mark completed")).toBeUndefined();
    expect(find("Didn't work")).toBeUndefined();
    expect(document.querySelector("#needs")?.textContent).toContain("Sign in as alex");
    showDecision({ canAnswer: true });
    find("Mark completed").click();
    await vi.advanceTimersByTimeAsync(6000);
    expect(write).toHaveBeenCalledExactlyOnceWith("answer", { work, decision: request, choice: "A", revision: 7 });
  });
  // The person's check of work a session outside T3 closed (migration 108), as the team feed gives it: an action no lead
  // follows. Mark completed sends answer {work, decision, choice A, revision}, the write the engine's
  // AgentTeamDatabaseTests.Decisions_ListOwnerCheck_WithMarkCompleted sends to see the closing report's tickets Done.
  it("draws the check of outside work as an action no lead follows and Mark completed sends the answer that makes it Done", async () => {
    vi.useFakeTimers();
    const { tab, find, write, showDecision } = draw(true);
    const check = "abababab-abab-4bab-8bab-abababababab";
    showDecision({ key: check, action: true, state: "review", owner: "household", canAnswer: true, lead: false, commitment: null, source: "outside",
      question: "Check the work on branch feat-x, merge it if that is still to do, then mark this completed.",
      reason: "A session outside T3 (Outside/3f9a12c0 - Claude Code) finished it. Outside work has no lead, so you check it.",
      resumes: "The tickets its closing report names become Done.",
      options: [{ letter: "A", text: "Completed" }, { letter: "B", text: "Didn't work" }] });
    tab("tabNeeds");
    const needs = document.querySelector("#needs")!.textContent!;
    expect(needs).toContain("Check the work on branch feat-x, merge it if that is still to do, then mark this completed.");
    // The check of outside work looks like any other; it names the session, not the owner.
    expect(needs).toContain("DEMO: notify the host · A session outside T3 (Outside/3f9a12c0 - Claude Code) finished it.");
    expect(needs).not.toContain("household · A session");
    expect(needs).toContain("Afterward · The tickets its closing report names become Done.");
    expect(find("Didn't work").disabled).toBe(false);
    expect(find("Mark completed").disabled).toBe(false);
    find("Mark completed").click();
    await vi.advanceTimersByTimeAsync(6000);
    expect(write).toHaveBeenCalledExactlyOnceWith("answer", { work, decision: check, choice: "A", revision: 7 });
  });
  it("opens the acknowledged destination from its routing entry", () => {
    const { openLink } = draw(false);
    document.querySelector<HTMLButtonElement>("#tl button.team-link")!.click();
    expect(openLink).toHaveBeenCalledWith("https://app.t3.codes/threads/env/thread-demo-child");
  });
  afterEach(() => {
    vi.useRealTimers();
    delete (window as unknown as Record<string, unknown>).__rhythmTeam;
    delete (window as unknown as Record<string, unknown>).rhythm;
    delete document.documentElement.dataset.mode;
    delete document.documentElement.dataset.shape;
  });

  it("opens on the sky, with Needs you and Pick up where you left off as tabs of their own", () => {
    const { tab, buttons, find, press } = draw(true);
    expect(document.body.textContent).toContain("Agent Team");
    expect(document.querySelector("#summary")!.textContent).toBe("2 running · 2 need you · 0 at a limit · 2 to pick up");
    // The sky is the default tab: a solar system edge to edge, the projects and the timeline, and no needs or hand-off rows.
    expect(document.querySelector("#tabPic")!.getAttribute("aria-selected")).toBe("true");
    expect(document.querySelector("#tabPic")!.textContent).toBe("Sky");
    expect([shown("panePic"), shown("paneNeeds"), shown("panePick")]).toEqual([true, false, false]);
    expect(document.querySelector(".team-sky")!.closest("section")).toBeNull();
    const labels = [...document.querySelectorAll("#map text")].map((t) => t.textContent);
    expect(labels).toEqual(expect.arrayContaining(["Orchestrator", "DEMO project", "🔒 Personal", "Outside T3", "1 claim"]));
    // Projects on rings at their own distances, Personal and Outside T3 on the outer ring, agents as moons.
    expect(document.querySelectorAll("#map ellipse.orbit").length).toBe(3);
    expect(document.querySelectorAll("#map ellipse.orbit.outer").length).toBe(2);
    expect(document.querySelectorAll("#map .moon").length).toBe(4);
    expect(document.querySelectorAll("#map .dust circle").length).toBeGreaterThan(40);
    // The sun's name sits above every orbit, so no planet or moon passes over it.
    const sun = [...document.querySelectorAll("#map text")].filter((n) => ["Orchestrator", "no orchestrator set · dispatch · 1 lead"].includes(n.textContent ?? ""));
    const highest = Math.min(...[...document.querySelectorAll("#map ellipse.orbit")].map((e) => Number(e.getAttribute("cy")) - Number(e.getAttribute("ry"))));
    expect(sun.length).toBe(2);
    for (const n of sun) expect(Number(n.getAttribute("y")) + 4).toBeLessThan(highest - 20);
    expect(document.querySelector("#panePic")!.textContent).toContain("Done this week: 4 tickets.");
    // Calm below the sky: the legend behind a "?" key, a short timeline with "Show more".
    expect(shown("key")).toBe(false);
    click(document.querySelector("#keyButton")!);
    expect(shown("key")).toBe(true);
    expect(document.querySelector("#key")!.textContent).toContain("waiting on worker");
    expect(document.querySelectorAll("#tl li").length).toBe(4);
    press("Show more (2)");
    expect(document.querySelectorAll("#tl li").length).toBe(6);
    expect(document.querySelector("#tl")!.textContent).toContain("Worker claimed its ticket");
    // Each tab keeps its count; the header with the summary and Pause stays on every tab.
    expect([document.querySelector("#needCount")!.textContent, document.querySelector("#pickCount")!.textContent]).toEqual(["2", "2"]);
    tab("tabNeeds");
    expect([shown("panePic"), shown("paneNeeds"), shown("panePick")]).toEqual([false, true, false]);
    expect(find("⏸ Pause dispatch")).toBeTruthy();
    expect(document.querySelector("#paneNeeds")!.textContent).toContain("agent-demo: Notify the host before joining?");
    expect(find("Approve").className).toBe("primary");
    expect(buttons().some((b) => /Good to go/.test(b.textContent ?? ""))).toBe(false);
    tab("tabPick");
    const picks = document.querySelector("#panePick")!.textContent!;
    // Hand-offs by their subject, never their "OPEN hand-off ...:" prefix.
    expect(picks).toContain("DEMO brainstorm the widgets");
    expect(picks).toContain("DEMO shed list");
    expect(picks).not.toMatch(/OPEN hand-off/);
    expect(picks).toContain("Picked up by alex · copied");
    // No "⋯" menus: one main action per row, the rest quiet text links.
    expect(document.querySelectorAll("details, .team-more").length).toBe(0);
    expect(buttons().some((b) => b.textContent === "⋯")).toBe(false);
    for (const r of document.querySelectorAll("li.team-row"))
      expect(r.querySelectorAll(":scope > .team-acts > button:not(.team-link)").length).toBeLessThanOrEqual(1);
    // Flat: headings and rows, never boxes inside boxes, and no nav of old.
    expect(document.querySelectorAll("section section, .team-card, .team-acard, nav").length).toBe(0);
  });

  it("says needs you only for a decision, an approval or a request T3 holds, and waiting on worker when work still runs", () => {
    const { star, tab } = draw(true, undefined, undefined, [
      { thread: "t-idle", title: "DEMO waiting alone", status: "waiting" },
      { thread: "t-bg", title: "DEMO waiting on a task", status: "waiting", backgroundTasks: 1 },
      { thread: "t-blocked", title: "DEMO waiting on a thread", status: "waiting", blockedOnThreadWait: true },
      { thread: "t-parent", title: "DEMO waiting on its child", status: "waiting", children: ["thread-demo-manual"] },
      { thread: "t-asks", title: "DEMO asks to run a command", status: "waiting", pendingRequests: 1 },
      { thread: "t-done", title: "DEMO finished", status: "completed", project: { id: "proj-other", collection: "agent-other" },
        dispatch: { role: "lead", project: "agent-other", state: "running" } },
    ]);
    expect(star("DEMO waiting alone")).toMatch(/, idle$/);
    expect(star("DEMO waiting on a task")).toMatch(/, waiting on worker$/);
    expect(star("DEMO waiting on a thread")).toMatch(/, waiting on worker$/);
    expect(star("DEMO waiting on its child")).toMatch(/, waiting on worker$/);
    expect(star("DEMO asks to run a command")).toMatch(/, needs you$/);
    expect(star("DEMO finished")).toMatch(/, idle$/);
    // The worker whose ticket has an open decision needs you; the running lead does not.
    expect(star("DEMO: notify the host")).toMatch(/, needs you$/);
    expect(star("DEMO lead")).toMatch(/, running$/);
    // T3's request for approval is listed in Needs you, opened in T3.
    expect(document.querySelector("#needCount")!.textContent).toBe("3");
    tab("tabNeeds");
    expect(document.querySelector("#paneNeeds")!.textContent).toContain("T3 holds a request Rhythm can't answer here (1)");
  });

  it("names a dispatched worker by its ticket and shows its T3 thread title only on its own page", () => {
    const { buttons, star } = draw(true);
    expect(star("DEMO: notify the host")).toContain("Worker: DEMO: notify the host");
    expect(document.querySelector("#map")!.innerHTML).not.toContain("Rhythm-work-");
    buttons().find((b) => b.className === "team-go" && b.textContent?.includes("DEMO project"))!.click();
    expect(document.querySelector("#detail")!.textContent).not.toContain("Rhythm-work-");
    buttons().find((b) => b.className === "team-go" && b.textContent?.includes(" · Worker · "))!.click();
    const detail = document.querySelector("#detail")!.textContent!;
    expect(detail).toContain("DEMO: notify the host");
    expect(detail).toContain("T3 threadRhythm-work-22222222");
  });

  it("drills into a project from any star, one that needs you too; its page links to its needs", () => {
    const { planet, press } = draw(true);
    const node = planet("DEMO project");
    expect(node.getAttribute("aria-label")).toBe("DEMO project, needs you");
    expect(node.querySelector(".beacon")).not.toBeNull();
    click(node);
    expect(shown("panePic")).toBe(true);
    expect(document.querySelector("#crumbs")!.textContent).toContain("Everything›DEMO project");
    // A moon drills further, into its agent there.
    click([...document.querySelectorAll("#map .moon")].find((g) => g.getAttribute("aria-label")?.startsWith("Lead"))!);
    // Its crumb names it as every view does: its name, then its ticket.
    expect(document.querySelector("#crumbs")!.textContent).toMatch(/›[A-Z][a-z]+( \d+)?: DEMO lead$/);
    press("DEMO project");
    // Only the project's own link opens Needs you, filtered to it.
    press("2 need you");
    expect(shown("paneNeeds")).toBe(true);
    expect(document.querySelector("#needFilter")!.textContent).toContain("Only DEMO project");
    press("Show all");
    expect((document.querySelector("#needFilter") as HTMLElement).hidden).toBe(true);
  });

  // A question an agent asked in its own thread (team feed questions): drawn first, its options as cards, one Confirm,
  // and Open in T3 on every question.
  const question = (more: Record<string, unknown> = {}) => ({
    connection, thread: "t-asks", request: "req-demo-colour", role: "lead", title: "DEMO lead asks", project: "agent-demo", work: null, graphId: null,
    since: new Date(Date.now() - 5 * 60000).toISOString(), link: "https://app.t3.codes/threads/env/t-asks", answerable: true, reason: null,
    items: [{ header: "Check", question: "Which colour should this test record?", multiSelect: false, allowsText: true,
      options: [{ label: "Teal (Recommended)", description: "A cool colour" }, { label: "Amber", description: null }] }],
    ...more,
  });

  it("draws an agent's question first with its options as cards, and sends the chosen one to its thread once after a few seconds, unless Undo takes it back", async () => {
    vi.useFakeTimers();
    const write = vi.fn()
      .mockResolvedValueOnce({ ok: true, summary: "Answer: DEMO lead asks", action: { id: "x", verb: "answer", state: "unknown", reason: "Rhythm checks within a few minutes and never sends it again." } })
      .mockResolvedValue({ ok: true, summary: "Answer sent · DEMO lead asks carries on", action: { id: "x", verb: "answer", state: "confirmed" } });
    const { write: sent, openLink, tab } = draw(true, write, undefined, [{ thread: "t-asks", title: "DEMO lead asks", status: "waiting", pendingRequests: 1 }],
      undefined, [question()]);
    tab("tabNeeds");
    const block = () => document.querySelector("#needs .team-decision")!;
    const inside = (label: string) => [...block().querySelectorAll("button")].find((b) => b.textContent === label)!;
    const card = (letter: string) => [...block().querySelectorAll<HTMLButtonElement>(".team-option")][letter.charCodeAt(0) - 65];
    // First under Needs you: its project and words, then the session, who asks and since when.
    expect(block().textContent).toContain("agent-demo: Which colour should this test record?");
    expect(block().textContent).toContain("DEMO lead asks · Lead · waiting 5 min");
    // Each option with its label, and T3's description under it when it has one.
    expect(card("A").textContent).toBe("Teal (Recommended)A cool colour");
    expect(card("B").querySelector(".why")).toBeNull();
    expect(block().querySelectorAll('.team-options[role="radiogroup"] [role="radio"]').length).toBe(2);
    // Its one pending request is the question: no row for a request T3 holds besides.
    expect(document.querySelector("#paneNeeds")!.textContent).not.toContain("T3 holds a request");
    inside("Open in T3 ↗").click();
    expect(openLink).toHaveBeenCalledWith("https://app.t3.codes/threads/env/t-asks");
    expect(inside("Confirm").disabled).toBe(true);
    card("B").click();
    expect(card("B").getAttribute("aria-checked")).toBe("true");
    inside("Confirm").click();
    const toast = document.querySelector("#toast")!;
    expect(toast.textContent).toBe("Answering “Amber”Undo");
    expect(block().textContent).toContain("Answering · Undo in the toast");
    await vi.advanceTimersByTimeAsync(4000);
    expect(sent).not.toHaveBeenCalled();
    [...toast.querySelectorAll("button")].find((b) => b.textContent === "Undo")!.click();
    await vi.advanceTimersByTimeAsync(6000);
    expect(sent).not.toHaveBeenCalled();
    expect(toast.textContent).toBe("Not answered");
    // Chosen again and left alone: sent once, with the question's T3 request id, one answer for its one part (the
    // option's place) and a request id.
    card("A").click();
    inside("Confirm").click();
    await vi.advanceTimersByTimeAsync(5000);
    expect(sent).toHaveBeenCalledTimes(1);
    const [name, change] = sent.mock.calls[0];
    expect(name).toBe("answer");
    expect(change).toMatchObject({ connection, thread: "t-asks", question: "req-demo-colour", answers: [{ choice: 0 }] });
    expect(Object.keys(change).sort()).toEqual(["answers", "connection", "question", "request", "thread"]);
    expect(change.request).toMatch(uuid);
    // Its outcome unknown: the question stays, and Confirm again is the same action, under the same request id.
    expect(toast.textContent).toContain("outcome unknown");
    expect(block().textContent).toContain("Which colour should this test record?");
    inside("Confirm").click();
    await vi.advanceTimersByTimeAsync(5000);
    expect(sent).toHaveBeenCalledTimes(2);
    expect(sent.mock.calls[1][1]).toEqual(change);
    // Confirmed: the answer went back to the thread, and the question leaves Needs you.
    expect(toast.textContent).toBe("Answer sent · DEMO lead asks carries on");
    expect(document.querySelector("#needs")!.textContent).not.toContain("Which colour should this test record?");
    delete (window as unknown as Record<string, unknown>).__rhythmTeam;
  });

  it("answers again under a new request id once the read-back refused a lost answer", async () => {
    vi.useFakeTimers();
    const write = vi.fn()
      .mockResolvedValueOnce({ ok: true, summary: "Answer: DEMO lead asks", action: { id: "x", verb: "answer", state: "unknown", reason: "Rhythm checks within a few minutes and never sends it again." } })
      .mockResolvedValue({ ok: true, summary: "Answer sent · DEMO lead asks carries on", action: { id: "y", verb: "answer", state: "confirmed" } });
    const { data, redraw, tab } = draw(true, write, undefined, [{ thread: "t-asks", title: "DEMO lead asks", status: "waiting", pendingRequests: 1 }],
      undefined, [question()]);
    tab("tabNeeds");
    const block = () => document.querySelector("#needs .team-decision")!;
    const inside = (label: string) => [...block().querySelectorAll("button")].find((b) => b.textContent === label)!;
    const card = (letter: string) => [...block().querySelectorAll<HTMLButtonElement>(".team-option")][letter.charCodeAt(0) - 65];
    card("A").click();
    inside("Confirm").click();
    await vi.advanceTimersByTimeAsync(5000);
    const first = write.mock.calls[0][1].request;
    // The read-back found T3 still waiting: the sessions feed says that attempt was refused.
    const session = (data.feeds.sessions.sessions as Record<string, unknown>[]).find((x) => x.thread === "t-asks")!;
    session.actions = [{ request: first, verb: "answer", state: "refused", code: "not_delivered" }];
    redraw();
    inside("Confirm").click();
    await vi.advanceTimersByTimeAsync(5000);
    expect(write).toHaveBeenCalledTimes(2);
    expect(write.mock.calls[1][1].request).toMatch(uuid);
    expect(write.mock.calls[1][1].request).not.toBe(first);
    expect(document.querySelector("#needs")!.textContent).not.toContain("Which colour should this test record?");
    delete (window as unknown as Record<string, unknown>).__rhythmTeam;
  });

  it("shows a question it can't answer with its reason and Open in T3, and keeps a row for a request T3 holds besides the questions", () => {
    const { tab } = draw(true, undefined, undefined, [{ thread: "t-asks", title: "DEMO lead asks", status: "waiting", pendingRequests: 2 },
      { thread: "t-plain", title: "DEMO asks in words", status: "waiting", pendingRequests: 1 }], undefined, [
      question({ answerable: false, reason: "It asks 2 questions at once: answer them in T3.",
        items: [question().items[0], { ...question().items[0], question: "And which size?" }] }),
      question({ thread: "t-plain", request: "req-demo-words", role: "worker", title: "DEMO worker asks", link: null, answerable: false,
        reason: "It asks for an answer in your own words: answer it in T3.", items: [{ ...question().items[0], question: "What should it say?", options: [] }] }),
    ]);
    tab("tabNeeds");
    const [several, words] = [...document.querySelectorAll("#needs .team-decision")].slice(0, 2);
    // A request this page can't answer: each part's words, the reason and Open in T3, and no controls.
    expect(several.textContent).toContain("two questions");
    expect(several.textContent).toContain("And which size?");
    expect(several.textContent).toContain("It asks 2 questions at once: answer them in T3.");
    expect(several.querySelectorAll(".team-option").length).toBe(0);
    expect([...several.querySelectorAll("button")].map((b) => b.textContent)).toEqual(["Open in T3 ↗"]);
    // A worker's: its lead may answer it first; with no link, it says where to answer it.
    expect(words.textContent).toContain("Its lead may answer it first.");
    expect(words.textContent).toContain("Answer it in T3.");
    expect(words.querySelectorAll("button").length).toBe(0);
    // The session with an approval besides its question keeps a row for the one request T3 holds that isn't listed.
    const needs = document.querySelector("#paneNeeds")!.textContent!;
    expect(needs).toContain("DEMO lead asks");
    expect(needs).toContain("T3 holds a request Rhythm can't answer here (1)");
    expect(needs.split("T3 holds a request").length - 1).toBe(1);
  });

  it("pauses dispatch on its T3, and Approve opens the Projects board at its ticket, Ticket names the board beside", async () => {
    const { press, write, openStar, linkIn, tab } = draw(true);
    press("⏸ Pause dispatch");
    await vi.waitFor(() => expect(write).toHaveBeenCalledWith("dispatch", { mode: "paused", connection }));
    tab("tabNeeds");
    press("Approve");
    expect(openStar).toHaveBeenCalledWith("rhythm:dashboard:55555555-5555-4555-8555-555555555555", `memory:${ready}`);
    // Starter version 22: the ticket's star and the board that shows it, so a board open beside shows it there.
    linkIn("record an observation", "Ticket").click();
    expect(openStar).toHaveBeenLastCalledWith(`memory:${ready}`, { beside: "rhythm:dashboard:55555555-5555-4555-8555-555555555555" });
  });

  it("continues a hand-off in T3 under one request id however often it is pressed", async () => {
    const { press, write, linkIn, tab } = draw(true);
    tab("tabPick");
    press("Continue in T3");
    await vi.waitFor(() => expect(write).toHaveBeenCalledTimes(1));
    const first = write.mock.calls[0][1];
    expect(first).toMatchObject({ note, revision: 3, how: "t3" });
    expect(first.request).toMatch(uuid);
    write.mockResolvedValueOnce({ ok: true, summary: "DEMO", action: { id: "x", verb: "handoff", state: "unknown" } });
    press("Continue in T3");
    await vi.waitFor(() => expect(write).toHaveBeenCalledTimes(2));
    linkIn("DEMO brainstorm the widgets", "Copy").click();
    await vi.waitFor(() => expect(write).toHaveBeenCalledWith("handoff", { note, revision: 3, how: "copy" }));
    // A page that may not copy shows the words to copy by hand, under the row.
    expect(document.querySelector("textarea.team-copy")!.value).toContain("DEMO brainstorm the widgets");
  });

  it("drills down to a project and to an agent, whose controls ask with their own request ids", async () => {
    const { buttons, write, press } = draw(true);
    buttons().find((b) => b.className === "team-go" && b.textContent?.includes("DEMO project"))!.click();
    expect(document.querySelector("#crumbs")!.textContent).toContain("Everything›DEMO project");
    expect(document.querySelector("#detail")!.textContent).toContain("Dispatch pipeline");
    expect(document.querySelector("#detail")!.textContent).toContain("private-main ✓");
    expect(document.querySelector("#tlTitle")!.textContent).toBe("Timeline · DEMO project");
    buttons().find((b) => b.className === "team-go" && b.textContent?.includes(" · Worker · "))!.click();
    const detail = document.querySelector("#detail")!;
    expect(detail.textContent).toContain("DEMO worker - demo-agent");
    const input = detail.querySelector("input")!;
    input.value = "DEMO: run the tests too";
    input.dispatchEvent(new Event("input"));
    detail.querySelector("form")!.dispatchEvent(new Event("submit", { cancelable: true }));
    await vi.waitFor(() => expect(write).toHaveBeenCalledTimes(1));
    expect(write.mock.calls[0]).toEqual(["steer", expect.objectContaining({ connection, thread: "thread-demo-child", message: "DEMO: run the tests too" })]);
    expect(write.mock.calls[0][1].request).toMatch(uuid);
    const model = detail.querySelector<HTMLSelectElement>('select[aria-label="Switch model"]')!;
    model.value = "beta";
    model.dispatchEvent(new Event("change"));
    await vi.waitFor(() => expect(write).toHaveBeenCalledWith("model", expect.objectContaining({ connection, thread: "thread-demo-child", target: "beta" })));
    press("Interrupt");
    await vi.waitFor(() => expect(write).toHaveBeenCalledWith("interrupt", expect.objectContaining({ thread: "thread-demo-child", run: "run-demo-1" })));
  });

  it("gives a session started by hand no Link to ticket, and an agent outside T3 no controls", () => {
    const { buttons } = draw(true);
    buttons().find((b) => b.className === "team-go" && b.textContent?.includes("DEMO project"))!.click();
    buttons().find((b) => b.className === "team-go" && b.textContent?.includes("started by you"))!.click();
    expect(document.querySelector('#detail select[aria-label="Link to ticket"]')).toBeNull();
    expect(document.querySelector('#detail select[aria-label="Switch model"]')).not.toBeNull();
    buttons().find((b) => b.textContent === "Everything")!.click();
    buttons().find((b) => b.className === "team-go" && b.textContent?.includes("Outside T3"))!.click();
    buttons().find((b) => b.className === "team-go" && b.textContent?.includes(" · demo-helper · "))!.click();
    expect(document.querySelector("#detail")!.textContent).toContain("None. Rhythm can't reach a session outside T3.");
    expect(document.querySelector("#detail input")).toBeNull();
  });

  it("keeps every control off while edits are off", () => {
    const { find, linkIn } = draw(false);
    expect(document.body.textContent).toContain("Edits are off for this page, so its controls are shown but not used. Turn on Allow edits to answer, pause, steer, change models or pick up.");
    for (const label of ["Mark completed", "Didn't work", "⏸ Pause dispatch", "Continue in T3"]) expect(find(label).disabled).toBe(true);
    for (const label of ["Copy", "Done"]) expect(linkIn("DEMO brainstorm the widgets", label).disabled).toBe(true);
  });

  it("draws its card for Home and the launcher: the counts first, over a tiny sky, with no controls", () => {
    for (const shape of ["compact", "tall", "launcher"]) {
      draw(true, undefined, "card", [], shape);
      const card = document.querySelector(".team-card")!;
      expect(card.querySelector(".mark")!.textContent).toBe("2 running · 2 need you · 2 to pick up");
      expect(card.querySelector("svg")).not.toBeNull();
      expect(document.querySelectorAll("button, input, select, a").length).toBe(0);
      delete (window as unknown as Record<string, unknown>).__rhythmTeam;
    }
  });

  it("is Agent Team's three views, Agents · Sky, Agents · Tower and Agents · Planets, each with its launcher marker first, its feeds and the same declared writes", () => {
    expect(hasAuthoredLauncherPreview(page)).toBe(true);
    expect(hasAuthoredLauncherPreview(towerPage)).toBe(true);
    expect(hasAuthoredLauncherPreview(planetsPage)).toBe(true);
    // Projects draws its own card too (starter version 20); Groceries leaves the launcher's summary to the app.
    expect(hasAuthoredLauncherPreview(starterPage("projects") as string)).toBe(true);
    expect(hasAuthoredLauncherPreview(starter("style.html") + starter("groceries.html"))).toBe(false);
    const sky = JSON.parse(starter("agents.json")), tower = JSON.parse(starter("tower.json")), planets = JSON.parse(starter("planets.json"));
    expect([sky.title, tower.title, planets.title]).toEqual(["Agents · Sky", "Agents · Tower", "Agents · Planets"]);
    for (const read of [sky, planets])
      expect(read.feeds.map((f: { name: string; kind: string }) => `${f.name}:${f.kind}`)).toEqual(["team:team", "sessions:sessions", "work:memories"]);
    expect(tower.feeds.map((f: { name: string; kind: string }) => `${f.name}:${f.kind}`)).toEqual(["team:team", "sessions:sessions", "work:memories", "milestones:memories"]);
    // The tower's milestones: open features, as the Projects page counts their pieces.
    expect(tower.feeds[3]).toEqual({ name: "milestones", kind: "memories", where: { work: true, workType: "feature", state: { not: ["done", "cancelled"] },
      status: { not: ["deprecated"] } }, limit: 60 });
    for (const declared of [sky, tower, planets])
      expect(declared.writes.map((w: { kind: string; verb: string }) => `${w.kind}:${w.verb}`))
        .toEqual(["session:steer", "session:interrupt", "session:model", "session:archive", "session:fresh", "team:answer", "team:dispatch", "team:handoff", "team:pool",
          "team:limit", "team:rules", "team:close"]);
  });
});

describe("the Agent Team pages in the app's frame", () => {
  // Agent Team's two views as the team feed lists them, each a dashboard of its own.
  const views = [
    { view: "sky", label: "Sky", id: "abababab-0000-4000-8000-000000000001", graphId: "rhythm:dashboard:abababab-0000-4000-8000-000000000001", title: "Agents · Sky" },
    { view: "tower", label: "Tower", id: "abababab-0000-4000-8000-000000000002", graphId: "rhythm:dashboard:abababab-0000-4000-8000-000000000002", title: "Agents · Tower" },
    { view: "planets", label: "Planets", id: "abababab-0000-4000-8000-000000000003", graphId: "rhythm:dashboard:abababab-0000-4000-8000-000000000003", title: "Agents · Planets" },
  ];
  const milestones = { status: "ok", memories: [{ id: "abababab-abab-4bab-8bab-abababababab", preview: "Milestone: DEMO tidy the shed", updatedAt: "2026-11-23T11:00:00Z",
    work: { type: "feature", state: "active", dependencies: { total: 3, done: 1, cancelled: 0 }, blockedBy: [] } }] };
  const feeds = { team: { ...team(), views }, sessions: sessions(), work: { status: "ok", memories: [{ id: work, preview: "DEMO: notify the host" }] }, milestones };
  // A page in the app's own frame document (policy, tokens, bridge), the bridge handed its channel as the app hands it, and
  // the feeds delivered as the app delivers them to the dashboard `self`.
  // A page that asks for tilt does so as it first draws, before it says it is ready.
  async function framed(html: string, self: string, first = ["ready"]) {
    const errors: string[] = [], sent: { type: string; message?: string; url?: string; star?: string; focus?: string; ask?: boolean; on?: boolean }[] = [];
    const virtualConsole = new VirtualConsole();
    // jsdom has no canvas: the tower draws without one, as it must in a frame that gives no context.
    virtualConsole.on("jsdomError", (e) => { if (!/HTMLCanvasElement/.test(String(e.message))) errors.push(String(e.message)); });
    const { window } = new JSDOM(frameDocument(html), { runScripts: "dangerously", pretendToBeVisual: true, virtualConsole,
      beforeParse(w) { w.Element.prototype.scrollIntoView = function () {}; } });
    const port: { postMessage: (m: (typeof sent)[number]) => void; onmessage: null | ((m: { data: unknown }) => void) } =
      { postMessage: (m) => sent.push(m), onmessage: null };
    window.dispatchEvent(Object.assign(new window.Event("message"), { data: { type: "rhythm:init" }, source: window, ports: [port] }));
    expect(port.onmessage).not.toBeNull();
    const deliver = async (f: unknown, asOf: string) => {
      port.onmessage!({ data: { type: "data", payload: { feeds: f, edits: true, mode: "full", asOf, dashboard: { id: self, version: 3, title: "DEMO" } } } });
      await new Promise((r) => window.setTimeout(r, 20));
    };
    await deliver(feeds, "2026-11-23T12:00:00Z");
    expect(sent.map((m) => m.type)).toEqual(first);
    const $ = (s: string) => window.document.querySelector(s) as HTMLElement;
    return { window, $, sent, errors, deliver, port };
  }

  it("runs the Sky and the Tower under the frame's content policy: nothing they use is blocked, nothing they do throws, and the View row opens the other in place", async () => {
    // Nothing the policy blocks: no request to anywhere, no code made from text, and no storage (the frame has no origin).
    expect(framePolicy).toContain("default-src 'none'");
    expect(framePolicy).not.toContain("unsafe-eval");
    const forbidden = /\b(?:src|href|action)\s*=\s*["'\w]|@import|url\((?!#)|\bfetch\(|XMLHttpRequest|WebSocket|EventSource|localStorage|sessionStorage|indexedDB|\beval\(|new Function|\bimport\(/;
    for (const html of [page, towerPage, planetsPage]) expect(html.match(forbidden)?.[0] ?? null).toBeNull();
    // The Sky: its picture, and the View row with the Sky marked and the Tower a tap away, opened through the bridge.
    const sky = await framed(page, views[0].id);
    const moons = sky.window.document.querySelectorAll("#map .moon").length;
    expect(sky.$("#tabPic").textContent).toBe("Sky");
    expect(sky.$("#twRoot")).toBeNull();
    expect([sky.$("#views").hidden, sky.$("#views .cur").textContent, sky.$("#views .cur").getAttribute("aria-current")]).toEqual([false, "Sky", "page"]);
    const toTower = [...sky.window.document.querySelectorAll("#views button")].find((b) => b.textContent === "Tower") as HTMLButtonElement;
    toTower.click();
    expect(sky.sent.filter((m) => m.type === "open")).toEqual([{ type: "open", star: views[1].graphId }]);
    expect([sky.sent.filter((m) => m.type === "error"), sky.errors]).toEqual([[], []]);
    sky.window.close();
    // The Tower: a robot's card and each of its actions, a floor's sign, a tap elsewhere, and the View row back to the Sky.
    const tower = await framed(towerPage, views[1].id, ["tilt", "ready"]);
    const { window, $, sent, errors } = tower;
    const tap = (n: Element) => n.dispatchEvent(new window.MouseEvent("click", { bubbles: true }));
    expect([$("#tabPic").textContent, $("#twRoot").hidden, $(".team-sky")]).toEqual(["Tower", false, null]);
    const robots = () => [...window.document.querySelectorAll("#twFloors [data-key]")];
    // One robot for each of the sky's moons (no orchestrator session here, so no sun's robot either).
    expect(robots().length).toBe(moons);
    expect(robots().length).toBeGreaterThan(2);
    expect($("#twSky").textContent).toContain("DEMO tidy the shed");
    tap(robots().find((b) => b.getAttribute("data-role") === "Lead")!);
    expect($("#twCard").hidden).toBe(false);
    for (const act of ["link", "controls"]) ($(`#twCard [data-act="${act}"]`) as HTMLButtonElement).click();
    // Open in T3: the bridge asks the app to open the lead's session link.
    expect(sent.filter((m) => m.type === "link")).toEqual([{ type: "link", url: "https://app.t3.codes/threads/env/thread-demo-lead" }]);
    expect($("#detail").textContent).toContain("DEMO lead");
    tap(robots()[1]);
    tap($("#twScene"));
    expect($("#twCard").hidden).toBe(true);
    ($("#twFloors [data-sign]:nth-of-type(1)") as HTMLButtonElement).click();
    (window.document.querySelectorAll("#twFloors [data-sign]")[1] as HTMLButtonElement).click();
    expect($("#detail").textContent).toContain("Dispatch pipeline");
    await tower.deliver({ ...feeds, team: { ...feeds.team, doneThisWeek: 5 } }, "2026-11-23T12:01:00Z");
    expect($("#views .cur").textContent).toBe("Tower");
    ([...window.document.querySelectorAll("#views button")].find((b) => b.textContent === "Sky") as HTMLButtonElement).click();
    expect(sent.filter((m) => m.type === "open")).toEqual([{ type: "open", star: views[0].graphId }]);
    expect(sent.filter((m) => m.type === "error")).toEqual([]);
    expect(errors).toEqual([]);
    window.close();
  });

  it("runs the Planets under the frame's content policy: your system, a planet flown to, a crate on the house opening the board at its ticket, nothing it does throws", async () => {
    const { window, $, sent, errors } = await framed(planetsPage, views[2].id);
    // A tap: a press and its release on the same place, heard by the scene.
    const press = (target: Element) => { for (const type of ["pointerdown", "pointerup"]) target.dispatchEvent(new window.MouseEvent(type, { bubbles: true, clientX: 100, clientY: 100 })); };
    expect([$("#tabPic").textContent, $("#views .cur").textContent]).toEqual(["Planets", "Planets"]);
    // Your system: the project as a planet, amber (something there needs you), and Sol on its station.
    const planet = $('[data-k="planet:agent-demo"]');
    expect(planet.getAttribute("aria-label")).toMatch(/^DEMO project: .*needs you$/);
    press(planet);
    expect($("#plHud").textContent).toContain("All planets");
    expect($("#detail").textContent).toContain("DEMO project");
    // The crate on the pad: its card opens the board at the ticket, through the bridge.
    press($('[data-k="crate:0"]'));
    expect($("#plCard").textContent).toContain("DEMO: record an observation");
    ([...window.document.querySelectorAll("#plCard button")].find((b) => b.textContent === "Open it on the board") as HTMLButtonElement).click();
    await new Promise((r) => window.setTimeout(r, 700));
    expect(sent.filter((m) => m.type === "open")).toEqual([{ type: "open", star: "rhythm:dashboard:55555555-5555-4555-8555-555555555555", focus: `memory:${ready}` }]);
    // Needs you's Approve opens it the same way.
    ($("#tabNeeds") as HTMLButtonElement).click();
    ([...window.document.querySelectorAll("#paneNeeds button")].find((b) => b.textContent === "Approve") as HTMLButtonElement).click();
    expect(sent.filter((m) => m.type === "open").at(-1)).toEqual({ type: "open", star: "rhythm:dashboard:55555555-5555-4555-8555-555555555555", focus: `memory:${ready}` });
    expect(sent.filter((m) => m.type === "write")).toEqual([]);
    expect(sent.filter((m) => m.type === "error")).toEqual([]);
    expect(errors).toEqual([]);
    window.close();
  });

  it("the Tower asks for tilt through the bridge and slides its robots on the app's reading; its switch tells the app; the Sky asks for none", async () => {
    const sky = await framed(page, views[0].id);
    expect(sky.sent.filter((m) => m.type === "tilt")).toEqual([]);
    sky.window.close();
    const { window, $, sent, errors, port } = await framed(towerPage, views[1].id, ["tilt", "ready"]);
    expect(sent[0]).toEqual({ type: "tilt", ask: true });
    // Until the app says it reads tilt here, there is nothing to switch.
    expect($("#viewSettings").hidden).toBe(true);
    port.onmessage!({ data: { type: "tilt", tilt: { available: true, on: true } } });
    expect($("#viewSettings").hidden).toBe(false);
    port.onmessage!({ data: { type: "tilt", tilt: { available: true, on: true, x: 0.8, y: 0.6 } } });
    await new Promise((r) => window.setTimeout(r, 300));
    type Place = { x: number; home: number; to: number | null };
    const team = (window as unknown as { __rhythmTeam: { tower: { at: () => Record<string, Place> } } }).__rhythmTeam;
    expect(Object.values(team.tower.at()).some((p) => p.x > p.home + 1)).toBe(true);
    ($("#viewSettings .team-switch") as HTMLButtonElement).click();
    expect(sent.filter((m) => m.type === "tilt")).toEqual([{ type: "tilt", ask: true }, { type: "tilt", on: false }]);
    // Tilting sends nothing else.
    expect(sent.filter((m) => !["tilt", "ready"].includes(m.type))).toEqual([]);
    expect(errors).toEqual([]);
    window.close();
  });

  it("a robot of the Tower follows a finger and goes home when let go, and the app is told nothing of it; a press that does not move opens its card", async () => {
    const { window, $, sent, errors, deliver } = await framed(towerPage, views[1].id, ["tilt", "ready"]);
    // jsdom lays nothing out: the tower's box is wide, every other one lies inside it.
    window.Element.prototype.getBoundingClientRect = function (this: Element) {
      const [at, size] = this.id === "twTower" ? [-4000, 9000] : [0, 800];
      return { x: at, y: at, left: at, top: at, right: at + size, bottom: at + size, width: size, height: size, toJSON: () => null };
    };
    type Place = { x: number; y: number; home: number; to: number | null };
    const team = (window as unknown as { __rhythmTeam: { tower: { at: () => Record<string, Place> } } }).__rhythmTeam;
    const robot = () => $("#twFloors g[data-key]");
    const key = robot().dataset.key!, place = () => team.tower.at()[key];
    const pointer = (type: string, x: number, y: number) => robot().dispatchEvent(Object.assign(new window.Event(type, { bubbles: true }),
      { pointerId: 7, pointerType: "touch", isPrimary: true, button: 0, buttons: type === "pointerup" ? 0 : 1, clientX: x, clientY: y }));
    const wait = (ms: number) => new Promise((r) => window.setTimeout(r, ms));
    const before = sent.length;
    pointer("pointerdown", 400, 300);
    pointer("pointermove", 460, 360);
    await wait(60);
    expect(robot().classList.contains("tw-held")).toBe(true);
    const held = place();
    expect(held.x).toBeGreaterThan(held.home);
    expect(held.y).toBeGreaterThan(0);
    // Fresh feeds under the hand.
    await deliver(feeds, "2026-11-23T12:01:00Z");
    expect(place()).toMatchObject({ x: held.x, y: held.y });
    pointer("pointerup", 460, 360);
    robot().dispatchEvent(new window.MouseEvent("click", { bubbles: true }));
    expect($("#twCard").hidden).toBe(true);
    await vi.waitFor(() => expect(place()).toMatchObject({ x: held.home, y: 0, to: null }), { timeout: 4000 });
    expect(robot().classList.contains("tw-held")).toBe(false);
    // The frame's own words only: the delivery is drawn, and nobody types (said after any press).
    expect(sent.slice(before).filter((m) => m.type !== "ready" && !("typing" in m))).toEqual([]);
    pointer("pointerdown", 400, 300);
    pointer("pointerup", 400, 300);
    robot().dispatchEvent(new window.MouseEvent("click", { bubbles: true }));
    expect($("#twCard").hidden).toBe(false);
    expect(errors).toEqual([]);
    window.close();
  });
});

describe("a team feed on a dashboard", () => {
  it("is read without a star, and a team write's outcome reaches the page", () => {
    const data = cleanDashboardData({ asOf: "2026-11-23T12:00:00Z", dashboard: { id: connection, version: 1 }, feeds: { team: team() } })!;
    expect(data.feeds.team.kind).toBe("team");
    const answer = cleanWriteAnswer({ ok: true, write: { id: connection, dashboard: connection, version: 1, name: "answer", kind: "team",
      summary: "Answered", writtenAt: "2026-11-23T12:00:00Z", undoneAt: null, action: { id: connection, verb: "answer", state: "confirmed", code: null, reason: null } } });
    expect(answer).toMatchObject({ ok: true, write: { kind: "team" }, action: { verb: "answer", state: "confirmed" } });
    const model = cleanWriteAnswer({ ok: true, write: { id: connection, dashboard: connection, version: 1, name: "model", kind: "session",
      summary: "Switch model", writtenAt: "2026-11-23T12:00:00Z", undoneAt: null, action: { id: connection, verb: "model", state: "confirmed", code: null, reason: null } } });
    expect(model).toMatchObject({ action: { verb: "model" } });
  });
});
