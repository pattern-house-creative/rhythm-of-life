import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { GuestApp } from "../share/page/GuestApp";
import { calmMs, manualGapMs, noAnswerAtAll, notPressed, oneAtATime, paceFor, viewMs, watchedMs } from "../share/page/useShare";
import { cleanFeeds, cleanList, cleanView } from "../share/page/reads";
import { refreshMs, watchedRefreshMs } from "../src/useDashboardVersion";

// The share container's guest page (docs/dev/sharing.md): one share at /s/<share id>, the guest's shares at the root.
// Its reads are made up here (a mocked fetch); every person, email, title and id is made up.

const shareId = "abcdabcd-0000-4000-8000-0000000000e1";
const otherId = "abcdabcd-0000-4000-8000-0000000000e2";
const at = "2026-11-30T12:00:00Z";
const viewOf = (version = 4, page: Record<string, unknown> = {}, share: Record<string, unknown> = {}) => ({
  share: { id: shareId, title: "Race Week", from: "Alex", endsAt: "2026-12-30T12:00:00Z", firstVisit: true, ...share },
  page: { version, title: "Race Week", html: `<p>DEMO version ${version}</p>`, controls: [], layout: null, ...page },
});
const feedsOf = (version = 4, kind = "data", asOf = at) => ({
  version,
  asOf,
  feeds: { week: { kind, status: "ok", asOf, rows: [] } },
});
const refusal = (code: string, message: string) => ({
  jsonrpc: "2.0",
  id: null,
  result: { isError: true, structuredContent: { error: { code, message } }, content: [{ type: "text", text: message }] },
});

type Reply = { status: number; body: unknown } | "redirect" | "offline";
let replies: Record<string, () => Reply | Promise<Reply>> = {};
// The guest's own press, as the browser counts it (navigator.userActivation): pressed now, not, or a
// browser that can't say (null).
let pressed: boolean | null = true;
let calls: { op: string; body: unknown; init: RequestInit }[] = [];
const count = (op: string) => calls.filter((c) => c.op === op).length;
beforeEach(() => {
  calls = [];
  pressed = true;
  Object.defineProperty(navigator, "userActivation", {
    configurable: true,
    get: () => (pressed === null ? undefined : { isActive: pressed, hasBeenActive: pressed }),
  });
  localStorage.clear();
  replies = { view: () => ({ status: 200, body: viewOf() }), feeds: () => ({ status: 200, body: feedsOf() }) };
  vi.stubGlobal(
    "fetch",
    vi.fn(async (url: string, init: RequestInit) => {
      const op = String(url).replace(/^\/api\//, "");
      calls.push({ op, body: JSON.parse(String(init.body)), init });
      const reply = await (replies[op] ?? (() => ({ status: 500, body: null })))();
      if (reply === "offline") throw new TypeError("Failed to fetch");
      // Cloudflare Access's answer once a sign-in ended: a redirect to its login, not followed.
      if (reply === "redirect")
        return { type: "opaqueredirect", status: 0, ok: false, json: async () => Promise.reject(new Error("no body")) } as unknown as Response;
      return { type: "basic", status: reply.status, ok: reply.status >= 200 && reply.status < 300, json: async () => reply.body } as unknown as Response;
    }),
  );
});
afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  Object.defineProperty(document, "visibilityState", { value: "visible", configurable: true });
  Reflect.deleteProperty(navigator, "userActivation");
});
const status = () => document.querySelector(".guest-status")?.textContent ?? "";
const frame = () => document.querySelector<HTMLIFrameElement>("iframe.dashboard-frame");

describe("a share's page", () => {
  it("opens with its view and its feeds, and shows the page read-only with when it was read", async () => {
    vi.useFakeTimers({ toFake: ["Date"] });
    vi.setSystemTime(new Date("2026-11-30T12:00:40Z"));
    render(<GuestApp path={`/s/${shareId}`} />);
    expect(screen.getByText("Opening the shared dashboard…")).toBeInTheDocument();
    expect(await screen.findByTitle("Race Week dashboard")).toBeInTheDocument();
    expect(screen.getByRole("heading", { level: 1, name: "Race Week" })).toBeInTheDocument();
    await waitFor(() => expect(status()).toBe("Shared by Alex · read-only · updated just now"));
    expect(frame()!.hidden).toBe(false);
    expect(frame()!.getAttribute("sandbox")).toBe("allow-scripts allow-forms");
    expect(calls.map((c) => [c.op, c.body])).toEqual([
      ["view", { share: shareId }],
      ["feeds", { share: shareId }],
    ]);
    for (const c of calls) expect([c.init.method, c.init.redirect, c.init.credentials]).toEqual(["POST", "manual", "same-origin"]);
  });

  it("says once who shared it and when it ends; dismissed, it stays dismissed in this browser, and works without storage", async () => {
    const first = render(<GuestApp path={`/s/${shareId}`} />);
    const line = await screen.findByText("Alex shared this with you. It updates live and ends 30 Dec.");
    fireEvent.click(within(line.closest("p")!).getByRole("button", { name: "Dismiss" }));
    expect(screen.queryByText(/shared this with you/)).toBeNull();
    expect(localStorage.getItem(`rhythm-share.welcome.${shareId}`)).toBe("dismissed");
    first.unmount();
    render(<GuestApp path={`/s/${shareId}`} />);
    await screen.findByTitle("Race Week dashboard");
    expect(screen.queryByText(/shared this with you/)).toBeNull();
  });

  it("shows the first visit's line and dismisses it for the visit when the browser keeps nothing", async () => {
    vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => {
      throw new Error("no storage");
    });
    vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
      throw new Error("no storage");
    });
    render(<GuestApp path={`/s/${shareId}`} />);
    fireEvent.click(await screen.findByRole("button", { name: "Dismiss" }));
    expect(screen.queryByText(/shared this with you/)).toBeNull();
    expect(screen.getByTitle("Race Week dashboard")).toBeInTheDocument();
  });

  it("shows no first-visit line after the first visit", async () => {
    replies.view = () => ({ status: 200, body: viewOf(4, {}, { firstVisit: false }) });
    render(<GuestApp path={`/s/${shareId}`} />);
    await screen.findByTitle("Race Week dashboard");
    expect(screen.queryByText(/shared this with you/)).toBeNull();
  });

  it("says a share has ended in the engine's words, and reads no more", async () => {
    replies.view = () => ({ status: 410, body: refusal("ended", "This share has ended. Ask Alex if you need it again.") });
    render(<GuestApp path={`/s/${shareId}`} />);
    expect(await screen.findByText("This share has ended. Ask Alex if you need it again.")).toBeInTheDocument();
    expect(frame()).toBeNull();
    expect(screen.queryByRole("button", { name: "Refresh" })).toBeNull();
    expect(count("feeds")).toBe(0);
  });

  it("says nothing is shared with this email at this link, with a way to sign out", async () => {
    replies.view = () => ({ status: 404, body: refusal("not_shared", "Not shared.") });
    render(<GuestApp path={`/s/${shareId}`} />);
    expect(await screen.findByText("Nothing is shared with this email at this link.")).toBeInTheDocument();
    expect(within(screen.getByRole("main")).getByRole("link", { name: "Sign out" })).toHaveAttribute("href", "/cdn-cgi/access/logout");
  });

  it("says the sign-in has ended, from the engine or from Access's redirect, with a way to sign in again", async () => {
    for (const reply of [{ status: 401, body: refusal("not_signed_in", "Signed out.") }, "redirect"] as Reply[]) {
      replies.view = () => reply;
      const view = render(<GuestApp path={`/s/${shareId}`} />);
      expect(await screen.findByText("Your sign-in has ended.")).toBeInTheDocument();
      expect(screen.getByRole("button", { name: "Sign in again" })).toBeInTheDocument();
      view.unmount();
    }
  });

  it("keeps the last good data when a refresh fails, and says when it was read", async () => {
    render(<GuestApp path={`/s/${shareId}`} />);
    await screen.findByTitle("Race Week dashboard");
    await waitFor(() => expect(status()).toMatch(/^Shared by Alex · read-only · updated/));
    // A misconfigured door is the share's trouble, not the guest's sign-in.
    replies.feeds = () => ({ status: 401, body: refusal("unknown_token", "Unknown token.") });
    fireEvent.click(screen.getByRole("button", { name: "Refresh" }));
    await waitFor(() => expect(status()).toBe("Couldn't refresh, showing 12:00"));
    expect(frame()!.hidden).toBe(false);
    expect(screen.queryByText("Your sign-in has ended.")).toBeNull();
  });

  it("names a page that couldn't be reached at all, and tries again", async () => {
    replies.view = () => "offline";
    render(<GuestApp path={`/s/${shareId}`} />);
    expect(await screen.findByText(/Couldn't open this share just now/)).toBeInTheDocument();
    replies.view = () => ({ status: 200, body: viewOf() });
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByTitle("Race Week dashboard")).toBeInTheDocument();
  });

  it("shows the layout's other parts as not shared here, and names them in one line for a phone", async () => {
    const parts = [
      { id: "main", kind: "page", x: 0, y: 0, w: 8, h: 12 },
      { id: "sky", kind: "map", x: 8, y: 0, w: 4, h: 6 },
      { id: "sugar", kind: "glucose", x: 8, y: 6, w: 4, h: 6 },
    ];
    replies.view = () => ({ status: 200, body: viewOf(4, { layout: { parts } }) });
    render(<GuestApp path={`/s/${shareId}`} />);
    const page = await screen.findByTitle("Race Week dashboard");
    expect(page.closest(".guest-part-page")).toHaveStyle({ gridColumn: "1 / span 8" });
    expect(screen.getByRole("group", { name: "Map: not shared here" })).toHaveStyle({ gridColumn: "9 / span 4", gridRow: "1 / span 6" });
    expect(screen.getByRole("group", { name: "Glucose: not shared here" })).toBeInTheDocument();
    expect(screen.getByText("Not shared here: Map, Glucose.")).toBeInTheDocument();
  });

  it("has About this share and Sign out in its menu, which the keyboard can reach and close", async () => {
    render(<GuestApp path={`/s/${shareId}`} />);
    await screen.findByTitle("Race Week dashboard");
    const more = screen.getByRole("button", { name: "More" });
    fireEvent.click(more);
    const menu = screen.getByRole("menu", { name: "More" });
    const about = within(menu).getByRole("menuitem", { name: "About this share" });
    await waitFor(() => expect(about).toHaveFocus());
    fireEvent.keyDown(about, { key: "ArrowDown" });
    expect(within(menu).getByRole("menuitem", { name: "Sign out" })).toHaveFocus();
    expect(within(menu).getByRole("menuitem", { name: "Sign out" })).toHaveAttribute("href", "/cdn-cgi/access/logout");
    fireEvent.keyDown(menu, { key: "Escape" });
    expect(screen.queryByRole("menu")).toBeNull();
    expect(more).toHaveFocus();
    fireEvent.click(more);
    fireEvent.click(screen.getByRole("menuitem", { name: "About this share" }));
    const panel = screen.getByRole("region", { name: "About this share" });
    expect(panel).toHaveTextContent("Alex shared “Race Week” with you to read.");
    expect(panel).toHaveTextContent("until 30 Dec 2026");
    fireEvent.click(within(panel).getByRole("button", { name: "Close" }));
    expect(screen.queryByRole("region", { name: "About this share" })).toBeNull();
  });
});

describe("how often a share is read", () => {
  // Fake clocks for the intervals; the reads themselves answer at once.
  const flush = () =>
    act(async () => {
      for (let i = 0; i < 60; i++) await Promise.resolve();
    });
  const pass = async (ms: number) => {
    await act(async () => {
      await vi.advanceTimersByTimeAsync(ms);
    });
    await flush();
  };
  beforeEach(() => {
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout", "setInterval", "clearInterval", "Date"] });
    vi.setSystemTime(new Date("2026-11-30T12:00:30Z"));
  });

  it("keeps the app's pace", () => {
    expect([watchedMs, calmMs, viewMs, manualGapMs]).toEqual([watchedRefreshMs, refreshMs, refreshMs, 10_000]);
    expect(paceFor({ a: { kind: "data" }, b: { kind: "links" } })).toBe(calmMs);
    expect(paceFor({ a: { kind: "data" }, b: { kind: "team" } })).toBe(watchedMs);
    expect(paceFor({ a: { kind: "sessions" } })).toBe(watchedMs);
  });

  it("reads the feeds every two minutes, and looks for a newer version as often", async () => {
    render(<GuestApp path={`/s/${shareId}`} />);
    await flush();
    expect([count("view"), count("feeds")]).toEqual([1, 1]);
    await pass(calmMs - 1_000);
    expect([count("view"), count("feeds")]).toEqual([1, 1]);
    await pass(1_000);
    expect([count("view"), count("feeds")]).toEqual([2, 2]);
    await pass(calmMs);
    expect([count("view"), count("feeds")]).toEqual([3, 3]);
  });

  it("reads every 15 seconds while a feed reads Agent Team, the version still every two minutes", async () => {
    replies.feeds = () => ({ status: 200, body: feedsOf(4, "team") });
    render(<GuestApp path={`/s/${shareId}`} />);
    await flush();
    expect(count("feeds")).toBe(1);
    await pass(watchedMs);
    expect(count("feeds")).toBe(2);
    await pass(viewMs - watchedMs);
    expect([count("view"), count("feeds")]).toEqual([2, 1 + viewMs / watchedMs]);
  });

  it("reads nothing while the page is hidden, and at once when it is shown again", async () => {
    replies.feeds = () => ({ status: 200, body: feedsOf(4, "sessions") });
    render(<GuestApp path={`/s/${shareId}`} />);
    await flush();
    Object.defineProperty(document, "visibilityState", { value: "hidden", configurable: true });
    await act(async () => void document.dispatchEvent(new Event("visibilitychange")));
    await pass(5 * 60_000);
    expect([count("view"), count("feeds")]).toEqual([1, 1]);
    Object.defineProperty(document, "visibilityState", { value: "visible", configurable: true });
    await act(async () => void document.dispatchEvent(new Event("visibilitychange")));
    await flush();
    expect(count("feeds")).toBe(2);
  });

  it("refreshes by hand at most once in ten seconds", async () => {
    render(<GuestApp path={`/s/${shareId}`} />);
    await flush();
    fireEvent.click(screen.getByRole("button", { name: "Refresh" }));
    await flush();
    expect(count("feeds")).toBe(2);
    const cooling = screen.getByRole("button", { name: "Refresh (just refreshed)" });
    expect(cooling).toHaveAttribute("aria-disabled", "true");
    fireEvent.click(cooling);
    await pass(5_000);
    fireEvent.click(cooling);
    await flush();
    expect(count("feeds")).toBe(2);
    await pass(5_000);
    fireEvent.click(screen.getByRole("button", { name: "Refresh" }));
    await flush();
    expect(count("feeds")).toBe(3);
  });

  it("reads the view again when the feeds answer for another version, and draws that version in place", async () => {
    render(<GuestApp path={`/s/${shareId}`} />);
    await flush();
    expect(frame()!.getAttribute("srcdoc")).toContain("DEMO version 4");
    // A newer version confirmed for guests: the feeds answer for it first.
    replies.view = () => ({ status: 200, body: viewOf(5) });
    replies.feeds = () => ({ status: 200, body: feedsOf(5) });
    fireEvent.click(screen.getByRole("button", { name: "Refresh" }));
    await flush();
    expect([count("view"), count("feeds")]).toEqual([2, 2]);
    expect(frame()!.getAttribute("srcdoc")).toContain("DEMO version 5");
    // A narrower version found by the two-minute look: drawn, and its feeds read for it.
    replies.view = () => ({ status: 200, body: viewOf(6) });
    replies.feeds = () => ({ status: 200, body: feedsOf(6) });
    await pass(viewMs);
    expect(frame()!.getAttribute("srcdoc")).toContain("DEMO version 6");
  });

  it("stops reading once the share has ended", async () => {
    replies.feeds = () => ({ status: 200, body: feedsOf(4, "team") });
    render(<GuestApp path={`/s/${shareId}`} />);
    await flush();
    replies.feeds = () => ({ status: 410, body: refusal("ended", "This share has ended.") });
    await pass(watchedMs);
    expect(screen.getByText("This share has ended.")).toBeInTheDocument();
    const after = calls.length;
    await pass(10 * 60_000);
    expect(calls.length).toBe(after);
  });
});

describe("the page's controls and bridge, for a guest", () => {
  const channels: MessageChannel[] = [];
  const Channel = globalThis.MessageChannel;
  beforeEach(() => {
    vi.stubGlobal("MessageChannel", class extends Channel { constructor() { super(); channels.push(this); } });
    vi.stubGlobal("IntersectionObserver", class { observe() {} disconnect() {} });
  });
  async function connected() {
    await waitFor(() => expect(channels.length).toBeGreaterThan(0));
    const port = channels.at(-1)!.port2;
    const heard: { type: string; payload?: { selection?: unknown; edits?: unknown }; answer?: unknown }[] = [];
    port.onmessage = (e) => heard.push(e.data);
    await waitFor(() => expect(heard.some((m) => m.type === "data")).toBe(true));
    const say = (m: unknown) => act(async () => { port.postMessage(m); await new Promise((r) => setTimeout(r, 20)); });
    return { heard, say };
  }

  it("lets the guest pick a tab or a week in this browser only: the page hears it, nothing is sent anywhere", async () => {
    replies.view = () => ({
      status: 200,
      body: viewOf(4, {
        controls: [
          { id: "week", label: "Week", kind: "week", initial: 0 },
          { id: "sport", label: "Sport", kind: "tab", options: ["Swim", "Bike"], initial: "Swim" },
        ],
      }),
    });
    channels.length = 0;
    render(<GuestApp path={`/s/${shareId}`} />);
    await screen.findByTitle("Race Week dashboard");
    const page = await connected();
    const selections = () => page.heard.filter((m) => m.type === "data").map((m) => m.payload!.selection);
    expect(selections()[0]).toEqual({ revision: 0, values: { week: 0, sport: "Swim" } });
    fireEvent.click(screen.getByRole("button", { name: "Next Week" }));
    await waitFor(() => expect(selections().at(-1)).toEqual({ revision: 1, values: { week: 1, sport: "Swim" } }));
    fireEvent.change(screen.getByRole("combobox"), { target: { value: "Bike" } });
    await waitFor(() => expect(selections().at(-1)).toEqual({ revision: 2, values: { week: 1, sport: "Bike" } }));
    expect(page.heard.every((m) => m.type !== "data" || m.payload!.edits === false)).toBe(true);
    expect(new Set(calls.map((c) => c.op))).toEqual(new Set(["view", "feeds"]));
  });

  it("says Not available here when the page opens something, and refuses its writes", async () => {
    channels.length = 0;
    render(<GuestApp path={`/s/${shareId}`} />);
    await screen.findByTitle("Race Week dashboard");
    const page = await connected();
    await page.say({ type: "open", star: "rhythm:dashboard:abcdabcd-0000-4000-8000-0000000000b0" });
    expect(status()).toBe("Not available here");
    await page.say({ type: "write", id: 3, name: "log", change: { note: "made up" } });
    expect(page.heard.find((m) => m.type === "written")).toEqual({
      type: "written",
      id: 3,
      answer: { ok: false, reason: "Changes are off for guests." },
    });
    expect(new Set(calls.map((c) => c.op))).toEqual(new Set(["view", "feeds"]));
  });

  // Guest changes (docs/dev/sharing.md): only while the view says this guest's changes are on.
  const changesOn = () => ({ status: 200, body: viewOf(4, {}, { changes: true }) });
  const written = (heard: { type: string; answer?: unknown }[]) => heard.filter((m) => m.type === "written").map((m) => m.answer);
  const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

  it("with changes on, the page hears edits on, and a change goes to the engine with an id of its own; made, the feeds are read again", async () => {
    replies.view = changesOn;
    replies.write = () => ({ status: 200, body: { ok: true, write: { name: "runs", kind: "log", summary: "Logged 5 km", writtenAt: at } } });
    channels.length = 0;
    render(<GuestApp path={`/s/${shareId}`} />);
    await screen.findByTitle("Race Week dashboard");
    await waitFor(() => expect(status()).toMatch(/^Shared by Alex · you can change it · updated/));
    const page = await connected();
    expect(page.heard.find((m) => m.type === "data")!.payload!.edits).toBe(true);
    const feedsBefore = count("feeds");
    await page.say({ type: "write", id: 5, name: "runs", change: { metric: "distance", value: 5, unit: "km" } });
    await waitFor(() => expect(written(page.heard)).toEqual([{ ok: true, summary: "Logged 5 km" }]));
    const sent = calls.filter((c) => c.op === "write");
    expect(sent).toHaveLength(1);
    const body = sent[0].body as Record<string, unknown>;
    expect(Object.keys(body).sort()).toEqual(["change", "name", "request", "share"]);
    expect([body.share, body.name, body.change]).toEqual([shareId, "runs", { metric: "distance", value: 5, unit: "km" }]);
    expect(body.request).toMatch(uuid);
    expect([sent[0].init.method, sent[0].init.redirect, sent[0].init.credentials]).toEqual(["POST", "manual", "same-origin"]);
    await waitFor(() => expect(count("feeds")).toBeGreaterThan(feedsBefore));
    // A second change is another request.
    await page.say({ type: "write", id: 6, name: "runs", change: { check: "stretching" } });
    await waitFor(() => expect(written(page.heard)).toHaveLength(2));
    const requests = calls.filter((c) => c.op === "write").map((c) => (c.body as { request: string }).request);
    expect(new Set(requests).size).toBe(2);
  });

  it("says in About that changes are on and who sees them", async () => {
    replies.view = changesOn;
    render(<GuestApp path={`/s/${shareId}`} />);
    await screen.findByTitle("Race Week dashboard");
    fireEvent.click(screen.getByRole("button", { name: "More" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "About this share" }));
    const panel = screen.getByRole("region", { name: "About this share" });
    expect(within(panel).getByText(/lets you make the changes its page offers/)).toBeInTheDocument();
    expect(within(panel).getByText(/Alex sees who made it and can undo it/)).toBeInTheDocument();
    expect(within(panel).queryByText(/Nothing you do here changes it/)).toBeNull();
  });

  it("asks again with the same id when no answer came, so the engine makes it once", async () => {
    replies.view = changesOn;
    let tries = 0;
    replies.write = () => (++tries === 1 ? "offline" : { status: 200, body: { ok: true, write: { name: "runs", kind: "log", summary: "Logged", writtenAt: at } } });
    channels.length = 0;
    render(<GuestApp path={`/s/${shareId}`} />);
    await screen.findByTitle("Race Week dashboard");
    const page = await connected();
    await page.say({ type: "write", id: 8, name: "runs", change: { note: "DEMO" } });
    await waitFor(() => expect(written(page.heard)).toEqual([{ ok: true, summary: "Logged" }]), { timeout: 4000 });
    const requests = calls.filter((c) => c.op === "write").map((c) => (c.body as { request: string }).request);
    expect(requests).toHaveLength(2);
    expect(requests[0]).toBe(requests[1]);
  });

  it("hears the engine's refusal in its words; when changes went off, reads the view again and edits turn off", async () => {
    let on = true;
    replies.view = () => ({ status: 200, body: viewOf(4, {}, { changes: on }) });
    replies.write = () => ({ status: 200, body: { ok: false, code: "changes_off", reason: "Changes are off for guests on this share." } });
    channels.length = 0;
    render(<GuestApp path={`/s/${shareId}`} />);
    await screen.findByTitle("Race Week dashboard");
    const page = await connected();
    on = false;
    const views = count("view");
    await page.say({ type: "write", id: 9, name: "cells", change: { revision: "7", cells: "B2", values: [[1]] } });
    await waitFor(() => expect(written(page.heard)).toEqual([{ ok: false, reason: "Changes are off for guests on this share." }]));
    await waitFor(() => expect(count("view")).toBe(views + 1));
    await waitFor(() => expect(page.heard.filter((m) => m.type === "data").at(-1)!.payload!.edits).toBe(false));
    await waitFor(() => expect(status()).toMatch(/· read-only ·/));
    // Off now, the next change is refused here without asking.
    await page.say({ type: "write", id: 10, name: "cells", change: {} });
    expect(written(page.heard).at(-1)).toEqual({ ok: false, reason: "Changes are off for guests." });
    expect(count("write")).toBe(1);
  });

  it("sends a change only on the guest's own press, and none where the browser can't say", async () => {
    replies.view = changesOn;
    replies.write = () => ({ status: 200, body: { ok: true, write: { name: "runs", kind: "log", summary: "Logged", writtenAt: at } } });
    channels.length = 0;
    render(<GuestApp path={`/s/${shareId}`} />);
    await screen.findByTitle("Race Week dashboard");
    const page = await connected();
    pressed = false;
    await page.say({ type: "write", id: 20, name: "runs", change: { note: "DEMO" } });
    pressed = null;
    await page.say({ type: "write", id: 21, name: "runs", change: { note: "DEMO" } });
    expect(written(page.heard)).toEqual([
      { ok: false, reason: notPressed },
      { ok: false, reason: notPressed },
    ]);
    expect(count("write")).toBe(0);
    expect(screen.queryByRole("region", { name: "Changes made in your name" })).toBeNull();
    pressed = true;
    await page.say({ type: "write", id: 22, name: "runs", change: { note: "DEMO" } });
    await waitFor(() => expect(written(page.heard).at(-1)).toEqual({ ok: true, summary: "Logged" }));
    expect(count("write")).toBe(1);
  });

  it("sends one change at a time: another asked while one is under way is refused, unsent", async () => {
    replies.view = changesOn;
    let answer: (r: Reply) => void = () => undefined;
    replies.write = () => new Promise<Reply>((done) => (answer = done));
    channels.length = 0;
    render(<GuestApp path={`/s/${shareId}`} />);
    await screen.findByTitle("Race Week dashboard");
    const page = await connected();
    await page.say({ type: "write", id: 23, name: "cells", change: { revision: "7", cells: "B2", values: [[1]] } });
    await waitFor(() => expect(count("write")).toBe(1));
    await page.say({ type: "write", id: 24, name: "cells", change: { revision: "7", cells: "B3", values: [[2]] } });
    expect(written(page.heard)).toEqual([{ ok: false, reason: oneAtATime }]);
    expect(count("write")).toBe(1);
    answer({ status: 200, body: { ok: true, write: { name: "cells", kind: "sheet", summary: "Set B2", writtenAt: at } } });
    await waitFor(() => expect(written(page.heard).at(-1)).toEqual({ ok: true, summary: "Set B2" }));
    // Answered, the next is sent.
    await page.say({ type: "write", id: 25, name: "cells", change: { revision: "8", cells: "B3", values: [[2]] } });
    await waitFor(() => expect(count("write")).toBe(2));
  });

  it("lists each change made in the guest's name outside the page, and each that may have been made", async () => {
    replies.view = changesOn;
    const said: Reply[] = [
      { status: 200, body: { ok: true, write: { name: "cells", kind: "sheet", summary: "Set B2", writtenAt: at } } },
      {
        status: 200,
        body: {
          ok: false,
          code: "unknown",
          reason: "It isn't known whether that change reached the file. It's listed for the person who shared this; read the page again before trying again.",
        },
      },
      "offline",
      "offline",
    ];
    replies.write = () => said.shift()!;
    channels.length = 0;
    render(<GuestApp path={`/s/${shareId}`} />);
    await screen.findByTitle("Race Week dashboard");
    const page = await connected();
    await page.say({ type: "write", id: 26, name: "cells", change: { revision: "7", cells: "B2", values: [[1]] } });
    await waitFor(() => expect(written(page.heard)).toHaveLength(1));
    const feeds = count("feeds");
    await page.say({ type: "write", id: 27, name: "cells", change: { revision: "8", cells: "B3", values: [[2]] } });
    await waitFor(() => expect(written(page.heard)).toHaveLength(2));
    expect(written(page.heard)[1]).toEqual({ ok: false, reason: expect.stringMatching(/^It isn't known whether that change reached the file/) });
    // Perhaps made: the page is read again.
    await waitFor(() => expect(count("feeds")).toBeGreaterThan(feeds));
    await page.say({ type: "write", id: 28, name: "runs", change: { note: "DEMO" } });
    await waitFor(() => expect(written(page.heard)).toHaveLength(3), { timeout: 4000 });
    expect(written(page.heard)[2]).toEqual({ ok: false, reason: noAnswerAtAll });
    const list = screen.getByRole("region", { name: "Changes made in your name" });
    expect(frame()!.contains(list)).toBe(false);
    const lines = within(list).getAllByRole("listitem").map((li) => li.textContent);
    expect(lines).toHaveLength(3);
    expect(lines[0]).toMatch(/^\d\d:\d\d“runs” may have been made: no answer came\. Alex sees it listed\.$/);
    expect(lines[1]).toMatch(/^\d\d:\d\d“cells” may have been made: no answer came\. Alex sees it listed\.$/);
    expect(lines[2]).toMatch(/^\d\d:\d\dSet B2$/);
  });

  it("stops when the share ended or the person was removed, as a read does", async () => {
    replies.view = changesOn;
    replies.write = () => ({ status: 410, body: refusal("ended", "This share has ended. Ask Alex if you need it again.") });
    channels.length = 0;
    render(<GuestApp path={`/s/${shareId}`} />);
    await screen.findByTitle("Race Week dashboard");
    const page = await connected();
    await page.say({ type: "write", id: 11, name: "runs", change: { note: "DEMO" } });
    expect(await screen.findByText("This share has ended. Ask Alex if you need it again.")).toBeInTheDocument();
    expect(written(page.heard)).toEqual([{ ok: false, reason: "This share is no longer open to you." }]);
  });
});

describe("the guest's shares, at the share address's root", () => {
  it("lists each share that names the guest's email, linking to it", async () => {
    replies.list = () => ({
      status: 200,
      body: {
        email: "sam@example.invalid",
        shares: [
          { id: shareId, title: "Race Week", from: "Alex", endsAt: "2026-12-30T12:00:00Z" },
          { id: otherId, title: "Garden Plan", from: "Alex", endsAt: "2027-01-05T12:00:00Z" },
          { id: "not-a-share", title: "Broken", from: "Alex", endsAt: "2027-01-05T12:00:00Z" },
        ],
      },
    });
    render(<GuestApp path="/" />);
    expect(await screen.findByText("Signed in as sam@example.invalid")).toBeInTheDocument();
    const links = screen.getAllByRole("link").filter((a) => a.getAttribute("href")?.startsWith("/s/"));
    expect(links.map((a) => [a.getAttribute("href"), a.textContent])).toEqual([
      [`/s/${shareId}`, "Race WeekFrom Alex · ends 30 Dec"],
      [`/s/${otherId}`, "Garden PlanFrom Alex · ends 5 Jan"],
    ]);
    expect(calls.map((c) => [c.op, c.body])).toEqual([["list", {}]]);
  });

  it("says when nothing is shared with the email, and when the sign-in has ended", async () => {
    replies.list = () => ({ status: 200, body: { email: "sam@example.invalid", shares: [] } });
    const empty = render(<GuestApp path="/" />);
    expect(await screen.findByText("Nothing is shared with this email right now.")).toBeInTheDocument();
    empty.unmount();
    replies.list = () => ({ status: 401, body: refusal("not_signed_in", "Signed out.") });
    render(<GuestApp path="/" />);
    expect(await screen.findByText("Your sign-in has ended.")).toBeInTheDocument();
  });

  it("has nothing at any other address", () => {
    render(<GuestApp path="/settings" />);
    expect(screen.getByText("There is nothing at this address.")).toBeInTheDocument();
    expect(calls).toEqual([]);
  });
});

describe("what the guest page accepts from its reads", () => {
  it("checks every answer before drawing from it", () => {
    expect(cleanView(viewOf(), shareId)?.page.version).toBe(4);
    // Another share's view, a page over the limit, a version that isn't one: nothing.
    expect(cleanView(viewOf(), otherId)).toBeNull();
    expect(cleanView(viewOf(4, { html: "x".repeat(2_000_001) }), shareId)).toBeNull();
    expect(cleanView(viewOf(0), shareId)).toBeNull();
    // Controls that aren't a manifest, and parts off the grid, are left out.
    const odd = cleanView(
      viewOf(4, {
        controls: [{ id: "Bad Id", label: "x", kind: "tab", options: [], initial: "a" }],
        layout: { parts: [{ id: "p", kind: "page", x: 10, y: 0, w: 4, h: 4 }, { id: "q", kind: "other", x: 0, y: 0, w: 1, h: 1 }] },
      }),
      shareId,
    );
    expect([odd?.page.controls, odd?.page.layout]).toEqual([[], null]);
    // A feed named __proto__ is a feed like any other, never the object's prototype.
    const feeds = cleanFeeds(JSON.parse(`{"version":2,"asOf":"${at}","feeds":{"a":{"kind":"data"},"b":"text","__proto__":{"kind":"data"}}}`))!.feeds;
    expect(Object.keys(feeds)).toEqual(["a", "__proto__"]);
    expect(Object.getPrototypeOf(feeds)).toBe(Object.prototype);
    expect(cleanFeeds({ version: 2, asOf: "not a time", feeds: {} })).toBeNull();
    expect(cleanList({ email: "", shares: [] })).toBeNull();
  });
});
