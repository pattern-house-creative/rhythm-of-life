import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, beforeAll, beforeEach, expect, it, vi } from "vitest";
import { rmSync } from "node:fs";
import { allAppTools, called, rpc, withEngine } from "./engine";
import { household, page } from "./handHousehold";
import { handleSharing } from "../server/sharing";
import { createDemoDashboards } from "../src/demoDashboards";
import { dashboardCache } from "../src/dashboardCache";
import { earlyDashboardReads } from "../src/earlyDashboardReads";
import DashboardView from "../src/DashboardView";
import { FullScreen } from "../src/FullScreen";
import LauncherReader from "../src/LauncherReader";
import { SharingSection } from "../src/SharingSection";
import { ShareNotes } from "../src/ShareNotes";
import { demoInstance, setInstance } from "../src/instance";
import { placeOf } from "../src/places";
import { focusShare, resetSharing } from "../src/sharingStore";
import type { Dashboard } from "../src/dashboards";

// Dashboard sharing in the household app (docs/dev/sharing.md): the reader's Share item and its sheet, Settings →
// Sharing, and the first-open note, against the app's own /api/sharing route with a fictional engine behind it.
// People alex and sam, addresses at example.invalid, the share host share.example.invalid.

// Home's app is what the launcher's reader hands over to; here it only says it was asked.
vi.mock("../src/App", () => ({ default: () => <p>Home app</p> }));

beforeAll(async () => {
  await import("../src/DashboardView");
}, 30000);

const folders: string[] = [];
let engine: FakeEngine;
beforeEach(() => {
  setInstance({ ...demoInstance, mode: "live" });
  resetSharing();
  engine = fakeEngine();
});
afterEach(() => {
  for (const folder of folders.splice(0)) rmSync(folder, { recursive: true, force: true });
  resetSharing();
  dashboardCache.clear();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  try {
    localStorage.clear();
  } catch {
    // No storage in this run.
  }
  for (const key of ["clipboard", "share"])
    Reflect.deleteProperty(navigator, key);
});

const boards = createDemoDashboards();
const [demo] = boards.list();
const id = demo.id;
const race: Dashboard = { ...boards.get(id)!, title: "Race Week" };
const session = () => ({
  dashboard: vi.fn(async () => race),
  dashboardData: vi.fn(async () => boards.data(id)!),
});

const ids = {
  race: "bbbbbbbb-0000-4000-8000-000000000001",
  long: "bbbbbbbb-0000-4000-8000-000000000002",
  spring: "bbbbbbbb-0000-4000-8000-000000000003",
  made: "bbbbbbbb-0000-4000-8000-000000000004",
  alex: "cccccccc-0000-4000-8000-000000000001",
  sam: "cccccccc-0000-4000-8000-000000000002",
};
const hoursAgo = (h: number) => new Date(Date.now() - h * 3_600_000).toISOString();
const person = (pid: string, email: string, opened: string | null = null) => ({
  id: pid,
  email,
  addedAt: "2026-11-28T09:00:00.000Z",
  removedAt: null,
  firstOpenedAt: opened,
  lastOpenedAt: opened,
});
const share = (over: Record<string, unknown> = {}) => ({
  id: ids.race,
  dashboard: id,
  title: "Race Week",
  from: "Alex",
  link: `https://share.example.invalid/s/${(over.id as string) ?? ids.race}`,
  createdAt: "2026-11-28T09:00:00.000Z",
  endsAt: "2026-12-07T12:00:00.000Z",
  endedAt: null,
  state: "live",
  approvedVersion: 2,
  servedVersion: 2,
  newestVersion: 2,
  waiting: null,
  people: [person(ids.alex, "alex@example.invalid")],
  ...over,
});

type Args = Record<string, unknown>;
type FakeEngine = {
  on: boolean;
  shares: ReturnType<typeof share>[];
  allowList: Args;
  calls: Args[];
  answer?: (args: Args) => Args | undefined;
};
// A fictional engine's app_sharing: its settings, the shares it keeps, every op it was sent, and a way to answer one
// op differently.
function fakeEngine(): FakeEngine {
  return { on: true, shares: [], allowList: { state: "off", checkedAt: null, reason: null }, calls: [] };
}
function answer(e: FakeEngine, args: Args): Args {
  e.calls.push(args);
  const own = e.answer?.(args);
  if (own) return own;
  const found = e.shares.find((s) => s.id === args.share);
  switch (args.op) {
    case "status":
      return { ok: true, address: "https://share.example.invalid", days: 30, maxDays: 90, allowList: e.allowList };
    case "list":
      return { ok: true, shares: e.shares };
    case "make": {
      const made = share({
        id: ids.made,
        endsAt: "2026-12-30T12:00:00.000Z",
        from: args.from,
        people: (args.emails as string[]).map((email, i) =>
          person(`dddddddd-0000-4000-8000-00000000000${i}`, email),
        ),
      });
      e.shares.unshift(made);
      return { ok: true, share: made };
    }
    case "history":
      return {
        ok: true,
        history: [
          { at: hoursAgo(2), event: "first_opened", detail: { email: "alex@example.invalid" } },
          { at: "2026-11-28T09:05:00.000Z", event: "person_added", detail: { email: "sam@example.invalid" } },
          { at: "2026-11-28T09:00:00.000Z", event: "made", detail: {} },
        ],
      };
    case "notes":
      return { ok: true, notes: [] };
    default:
      return found ? { ok: true, share: found } : { ok: false, reason: "No such share." };
  }
}
// The app's own route in front of it: the browser's /api/sharing reaches handleSharing, which calls the fake engine.
function serve(e: FakeEngine = engine) {
  folders.push(withEngine({ tools: e.on ? [...allAppTools, "app_sharing"] : [...allAppTools] }));
  const route = vi.fn(async (url: string, init?: RequestInit) => {
    if (url !== "/api/sharing") throw new Error(`Unexpected request ${url}`);
    return handleSharing(
      new Request(new URL(url, "http://localhost"), init),
      (async (_u: unknown, i?: RequestInit) => rpc(answer(e, called(i).arguments))) as typeof fetch,
    );
  });
  vi.stubGlobal("fetch", route);
  return route;
}
const ops = () => engine.calls.filter((c) => c.op !== "status" && c.op !== "list");
// The browser's requests to /api/sharing (a dashboard's other reads go elsewhere).
const asked = (route: ReturnType<typeof serve>) =>
  route.mock.calls.filter(([url]) => url === "/api/sharing");

async function openMenu() {
  const gear = await screen.findByRole("button", { name: /^Dashboard settings/ });
  fireEvent.click(gear);
  return screen.findByRole("group", { name: "Dashboard settings" });
}

it("has no Share item at all while sharing is off", async () => {
  engine.on = false;
  serve();
  render(<DashboardView id={id} session={session()} onOpenStar={() => {}} openShare={vi.fn()} />);
  const menu = await openMenu();
  await waitFor(() => expect(engine.calls).toEqual([]));
  expect(within(menu).getByRole("switch", { name: "Allow edits" })).toBeInTheDocument();
  expect(within(menu).queryByRole("button", { name: /Share/ })).toBeNull();
});

it("offers Share only where the host does: never without one, nor in the launcher's reader", async () => {
  const route = serve();
  // A host that offers no Share (Studio, the launcher): no item, and sharing isn't even asked about.
  const { unmount } = render(<DashboardView id={id} session={session()} onOpenStar={() => {}} />);
  let menu = await openMenu();
  expect(within(menu).queryByRole("button", { name: /Share/ })).toBeNull();
  unmount();
  // Full screen as the launcher's native reader draws it: none, though the host passed one.
  const full = render(
    <FullScreen id={id} title="Race Week" session={session() as never} exit={() => {}} onOpenStar={() => {}}
      nativeReader openShare={vi.fn()} />,
  );
  menu = await openMenu();
  expect(within(menu).queryByRole("button", { name: /Share/ })).toBeNull();
  expect(asked(route)).toEqual([]);
  full.unmount();
  // The household's own full screen: Share beside Allow edits.
  render(
    <FullScreen id={id} title="Race Week" session={session() as never} exit={() => {}} onOpenStar={() => {}}
      openShare={vi.fn()} />,
  );
  menu = await openMenu();
  expect(await within(menu).findByRole("button", { name: "Share" })).toBeInTheDocument();
});

it("never asks about sharing in the launcher's reader", async () => {
  const route = serve();
  const { session: own, answer: give } = household();
  const early = earlyDashboardReads(own, page.id, false);
  render(<LauncherReader entry={{ kind: "dashboard", id: page.id }} session={early.session as never} first={early.version} ready />);
  await give(`version ${page.id} latest`);
  await give(`data ${page.id} ${page.version}`);
  await screen.findByTitle(`${page.title} dashboard`);
  const gear = screen.queryByRole("button", { name: /^Dashboard settings/ });
  if (gear) {
    fireEvent.click(gear);
    expect(screen.queryByRole("button", { name: /Share/ })).toBeNull();
  }
  expect(asked(route)).toEqual([]);
});

it("shares in place: what they'll see, who, the end and from whom, then the link and the invite", async () => {
  serve();
  const writeText = vi.fn(async () => {});
  Object.defineProperty(navigator, "clipboard", { value: { writeText }, configurable: true });
  const send = vi.fn(async () => {});
  Object.defineProperty(navigator, "share", { value: send, configurable: true });
  const openShare = vi.fn();
  render(<DashboardView id={id} session={session()} onOpenStar={() => {}} openShare={openShare} />);
  const menu = await openMenu();
  fireEvent.click(await within(menu).findByRole("button", { name: "Share" }));
  const sheet = within(menu).getByRole("region", { name: "Share this dashboard" });
  // The feeds in plain words, from the dashboard's feeds and its stars' titles.
  expect(within(sheet).getByText("What they’ll see")).toBeInTheDocument();
  expect(
    within(sheet).getByText(
      "Training data, Building a base (Google Drive), What Training links to, The training log",
    ),
  ).toBeInTheDocument();
  expect(
    within(sheet).getByText(
      `Everything version ${race.version}’s page shows, live. Its map, tiles and cards aren’t shared. They can’t change anything.`,
    ),
  ).toBeInTheDocument();
  const who = within(sheet).getByRole("textbox", { name: "Who" });
  expect(who).toHaveFocus();
  // Ends defaults to the install's days, From to the install's first person.
  expect(within(sheet).getByRole("combobox", { name: "Ends" })).toHaveValue("30");
  expect(within(sheet).getByRole("textbox", { name: "From" })).toHaveValue("Alex");
  // Something that isn't an address is said before anything is sent.
  fireEvent.change(who, { target: { value: "alex" } });
  fireEvent.click(within(sheet).getByRole("button", { name: "Share" }));
  expect(within(sheet).getByRole("status")).toHaveTextContent("alex isn't an email address.");
  expect(ops()).toEqual([]);
  fireEvent.change(who, { target: { value: "Alex@example.invalid, sam@example.invalid" } });
  fireEvent.click(within(sheet).getByRole("button", { name: "Share" }));
  const done = await within(menu).findByRole("region", { name: "Shared Race Week" });
  expect(ops()).toEqual([
    { op: "make", dashboard: id, version: race.version, emails: ["alex@example.invalid", "sam@example.invalid"], from: "Alex", days: 30 },
  ]);
  expect(within(done).getByText(/Shared with 2 people/).closest("p")).toHaveTextContent(
    "Shared with 2 people until 30 December 2026.",
  );
  const link = `https://share.example.invalid/s/${ids.made}`;
  expect(within(done).getByRole("link", { name: link })).toHaveAttribute("href", link);
  const subject = "Alex shared a dashboard with you: Race Week";
  const body =
    "I've shared my Race Week dashboard with you. You can only read it, and it updates live.\n\n" +
    `Open: ${link}\n\n` +
    "Enter this email address and Cloudflare will email you a one-time code. You stay signed in for a day; " +
    "the link works until 30 December 2026.\n\n— Alex";
  expect(within(done).getByRole("textbox", { name: "Invite" })).toHaveValue(body);
  fireEvent.click(within(done).getByRole("button", { name: "Copy invite" }));
  await waitFor(() => expect(writeText).toHaveBeenCalledWith(body));
  expect(await within(done).findByText("Invite copied.")).toBeInTheDocument();
  expect(within(done).getByRole("link", { name: "Email it" })).toHaveAttribute(
    "href",
    `mailto:alex%40example.invalid,sam%40example.invalid?subject=${encodeURIComponent(subject)}&body=${encodeURIComponent(body)}`,
  );
  fireEvent.click(within(done).getByRole("button", { name: "Send…" }));
  await waitFor(() => expect(send).toHaveBeenCalledWith({ title: subject, text: body }));
  // Done: the item now reads who it is shared with, and opens that share in Settings → Sharing.
  fireEvent.click(within(done).getByRole("button", { name: "Done" }));
  const shared = await within(menu).findByRole("button", { name: "Shared with 2" });
  fireEvent.click(shared);
  expect(openShare).toHaveBeenCalledWith(ids.made);
});

it("keeps the sheet as it was when the menu closes, and Escape closes the sheet before the menu", async () => {
  serve();
  render(<DashboardView id={id} session={session()} onOpenStar={() => {}} openShare={vi.fn()} />);
  let menu = await openMenu();
  const item = await within(menu).findByRole("button", { name: "Share" });
  fireEvent.click(item);
  const who = within(menu).getByRole("textbox", { name: "Who" });
  fireEvent.change(who, { target: { value: "sam@example.invalid" } });
  // Escape in the sheet closes the sheet only; focus goes back to Share.
  fireEvent.keyDown(who, { key: "Escape" });
  expect(within(menu).queryByRole("region", { name: "Share this dashboard" })).toBeNull();
  expect(item).toHaveFocus();
  fireEvent.click(item);
  // The window losing focus (a copy, another app) closes the menu; opened again, the sheet is as it was left.
  act(() => void window.dispatchEvent(new Event("blur")));
  expect(screen.queryByRole("group", { name: "Dashboard settings" })).toBeNull();
  menu = await openMenu();
  expect(within(menu).getByRole("textbox", { name: "Who" })).toHaveValue("sam@example.invalid");
});

it("shows a refusal as the engine gave it, and names an existing share instead of a second one", async () => {
  serve();
  engine.answer = (args) =>
    args.op === "make" ? { ok: false, reason: "Race Week already has a live share." } : undefined;
  const { unmount } = render(<DashboardView id={id} session={session()} onOpenStar={() => {}} openShare={vi.fn()} />);
  let menu = await openMenu();
  fireEvent.click(await within(menu).findByRole("button", { name: "Share" }));
  const sheet = within(menu).getByRole("region", { name: "Share this dashboard" });
  fireEvent.change(within(sheet).getByRole("textbox", { name: "Who" }), { target: { value: "sam@example.invalid" } });
  fireEvent.click(within(sheet).getByRole("button", { name: "Share" }));
  expect(await within(sheet).findByText("Race Week already has a live share.")).toBeInTheDocument();
  unmount();
  resetSharing();
  engine.shares = [share({ people: [person(ids.alex, "alex@example.invalid"), person(ids.sam, "sam@example.invalid")] })];
  const openShare = vi.fn();
  render(<DashboardView id={id} session={session()} onOpenStar={() => {}} openShare={openShare} />);
  menu = await openMenu();
  fireEvent.click(await within(menu).findByRole("button", { name: "Shared with 2" }));
  expect(openShare).toHaveBeenCalledWith(ids.race);
  expect(within(menu).queryByRole("button", { name: "Share" })).toBeNull();
});

it("says in Settings what turning sharing on needs while it is off", async () => {
  engine.on = false;
  serve();
  render(<SharingSection />);
  const section = await screen.findByRole("region", { name: "Sharing" });
  expect(await within(section).findByText(/Sharing is off\./)).toBeInTheDocument();
  expect(within(section).getByText("sharing.enabled: on")).toBeInTheDocument();
  expect(within(section).getByText("docs/operations.md")).toBeInTheDocument();
  expect(placeOf("#/settings/sharing")).toEqual({ kind: "settings", section: "sharing" });
});

it("lists each share in Settings: live, waiting with Confirm or Keep, and ended greyed", async () => {
  engine.shares = [
    share({
      people: [person(ids.alex, "alex@example.invalid", hoursAgo(2)), person(ids.sam, "sam@example.invalid")],
    }),
    share({
      id: ids.long,
      dashboard: "aaaaaaaa-0000-4000-8000-000000000002",
      title: "Long Run",
      state: "waiting",
      newestVersion: 3,
      waiting: {
        version: 3,
        changes: {
          page: true,
          title: false,
          controls: false,
          feeds: [{ name: "plan", kind: "contents", star: "drive:fictional-household:plan", title: "Race plan" }],
          stars: [{ graphId: "demo:fictional-household:recovery", title: "Recovery" }],
        },
      },
    }),
    share({
      id: ids.spring,
      dashboard: null,
      title: "Spring Plan",
      state: "ended",
      endedAt: "2026-11-20T10:00:00.000Z",
    }),
  ];
  engine.allowList = { state: "failing", checkedAt: hoursAgo(1), reason: "The policy wasn't found." };
  serve();
  render(<SharingSection />);
  const section = await screen.findByRole("region", { name: "Sharing" });
  const live = await within(section).findByRole("button", { name: "Race Week · 2 people · ends 7 Dec · Live" });
  const waiting = within(section).getByRole("button", {
    name: "Long Run · 1 person · ends 7 Dec · Waiting: a new version to confirm",
  });
  const ended = within(section).getByRole("button", { name: "Spring Plan · 1 person · ended 20 Nov · Ended" });
  expect(ended.closest(".share-row")).toHaveClass("ended");
  expect(live.closest(".share-row")).not.toHaveClass("ended");
  expect(within(section).getByRole("alert")).toHaveTextContent(
    "Cloudflare’s guest list couldn’t be updated: The policy wasn't found. Until it can, add and remove people in the Access application by hand.",
  );
  // Waiting: what the new version adds, in plain words, with Confirm and Keep approved version.
  fireEvent.click(waiting);
  const held = within(section).getByRole("group", { name: "New version waiting" });
  expect(held).toHaveTextContent("Version 3 waits for you. Guests keep seeing version 2 until you confirm a new one, whatever it changes.");
  expect(held).toHaveTextContent("Since version 2: it changes its page; it adds Race plan (Google Drive); it links to Recovery.");
  engine.answer = (args) =>
    args.op === "confirm" ? { ok: true, share: { ...engine.shares[1], state: "live", waiting: null } } : undefined;
  fireEvent.click(within(held).getByRole("button", { name: "Confirm version 3" }));
  expect(await within(section).findByText("Confirmed version 3: guests see it now.")).toBeInTheDocument();
  engine.answer = undefined;
  // The list read again still holds it (this engine kept it waiting), so Keep is there to choose too.
  const again = await within(section).findByRole("group", { name: "New version waiting" });
  fireEvent.click(within(again).getByRole("button", { name: "Keep approved version" }));
  expect(await within(section).findByText("Kept version 2: guests won’t see version 3.")).toBeInTheDocument();
  expect(ops()).toEqual([
    { op: "confirm", share: ids.long, version: 3 },
    { op: "keep", share: ids.long, version: 3 },
  ]);
  // An ended share keeps only its history.
  fireEvent.click(ended);
  const spring = within(section).getByRole("group", { name: "Spring Plan actions" });
  expect(within(spring).getAllByRole("button").map((b) => b.textContent)).toEqual(["History"]);
});

it("views a waiting version in the app's own reader, before Confirm, writing nothing", async () => {
  engine.shares = [
    share({
      id: ids.long,
      dashboard: id,
      title: "Race Week",
      state: "waiting",
      newestVersion: 3,
      waiting: {
        version: 3,
        changes: { page: true, title: false, controls: false, feeds: [], stars: [] },
      },
    }),
  ];
  serve();
  const go = vi.fn();
  render(<SharingSection go={go} />);
  const section = await screen.findByRole("region", { name: "Sharing" });
  fireEvent.click(
    await within(section).findByRole("button", { name: "Race Week · 1 person · ends 7 Dec · Waiting: a new version to confirm" }),
  );
  const held = within(section).getByRole("group", { name: "New version waiting" });
  // View sits beside Confirm and Keep, which stay where they are.
  expect(within(held).getAllByRole("button").map((b) => b.textContent)).toEqual([
    "View version 3",
    "Confirm version 3",
    "Keep approved version",
  ]);
  fireEvent.click(within(held).getByRole("button", { name: "View version 3" }));
  expect(go).toHaveBeenCalledWith({ kind: "dashboards", dashboard: id });
  expect(ops()).toEqual([]);
  // The reader that opens next takes that version, as its own version list would.
  const reading = session();
  render(<DashboardView id={id} session={reading} onOpenStar={() => {}} />);
  await waitFor(() => expect(reading.dashboard).toHaveBeenCalledWith(id, 3, expect.anything()));
  expect(reading.dashboard).not.toHaveBeenCalledWith(id, undefined, expect.anything());
  expect(ops()).toEqual([]);
});

it("opens a share in place with its people, first opens marked, and every action read again", async () => {
  engine.shares = [
    share({
      people: [person(ids.alex, "alex@example.invalid", hoursAgo(2)), person(ids.sam, "sam@example.invalid")],
    }),
  ];
  serve();
  const writeText = vi.fn(async () => {});
  Object.defineProperty(navigator, "clipboard", { value: { writeText }, configurable: true });
  // Opened from the reader's "Shared with 2": that share is open already.
  focusShare(ids.race);
  render(<SharingSection />);
  const section = await screen.findByRole("region", { name: "Sharing" });
  const row = await within(section).findByRole("group", { name: "Race Week" });
  const people = within(row).getByRole("list", { name: "People" });
  expect(within(people).getByText("opened for the first time 2 h ago")).toHaveClass("first-open");
  expect(within(people).getByText("not opened yet")).toBeInTheDocument();
  const reads = () => engine.calls.filter((c) => c.op === "list").length;
  let before = reads();
  // Remove.
  fireEvent.click(within(row).getByRole("button", { name: "Remove sam@example.invalid" }));
  expect(await within(row).findByText("Removed sam@example.invalid.")).toBeInTheDocument();
  expect(reads()).toBeGreaterThan(before);
  // Add person, refused as the engine says.
  engine.answer = (args) =>
    args.op === "add" ? { ok: false, reason: "sam@example.invalid is already on this share." } : undefined;
  fireEvent.click(within(row).getByRole("button", { name: "Add person" }));
  const add = within(row).getByRole("form", { name: "Add people to Race Week" });
  const field = within(add).getByRole("textbox", { name: "Email addresses" });
  expect(field).toHaveFocus();
  fireEvent.change(field, { target: { value: "sam@example.invalid" } });
  before = reads();
  fireEvent.click(within(add).getByRole("button", { name: "Add" }));
  expect(await within(row).findByText("sam@example.invalid is already on this share.")).toBeInTheDocument();
  expect(reads()).toBeGreaterThan(before);
  fireEvent.keyDown(field, { key: "Escape" });
  expect(within(row).queryByRole("form", { name: "Add people to Race Week" })).toBeNull();
  expect(within(row).getByRole("button", { name: "Add person" })).toHaveFocus();
  engine.answer = undefined;
  // Change end.
  fireEvent.click(within(row).getByRole("button", { name: "Change end" }));
  const end = within(row).getByRole("form", { name: "Change when Race Week ends" });
  fireEvent.change(within(end).getByRole("combobox", { name: "Ends" }), { target: { value: "7" } });
  fireEvent.click(within(end).getByRole("button", { name: "Save end" }));
  expect(await within(row).findByText("End changed.")).toBeInTheDocument();
  // Copy link.
  fireEvent.click(within(row).getByRole("button", { name: "Copy link" }));
  await waitFor(() => expect(writeText).toHaveBeenCalledWith(`https://share.example.invalid/s/${ids.race}`));
  // History, newest first, in plain words.
  fireEvent.click(within(row).getByRole("button", { name: "History" }));
  const history = await within(row).findByRole("list", { name: "History" });
  expect(within(history).getAllByRole("listitem").map((li) => li.textContent?.replace(/^.*?\d\d:\d\d/, ""))).toEqual([
    "alex@example.invalid opened it for the first time",
    "Added sam@example.invalid",
    "Shared",
  ]);
  // End share, confirmed in place.
  fireEvent.click(within(row).getByRole("button", { name: "End share" }));
  const confirm = within(row).getByRole("group", { name: "End Race Week?" });
  expect(within(confirm).getByRole("button", { name: "Keep it" })).toHaveFocus();
  fireEvent.click(within(confirm).getByRole("button", { name: "End share" }));
  expect(await within(row).findByText("Ended. The link no longer opens it.")).toBeInTheDocument();
  expect(ops().map((c) => c.op)).toEqual(["remove", "add", "change_end", "history", "end", "history"]);
  expect(ops()[0]).toEqual({ op: "remove", share: ids.race, person: ids.sam });
  expect(ops()[2]).toEqual({ op: "change_end", share: ids.race, days: 7 });
});

// Guest changes (migration 125): a page that lets whoever uses it add to its runs log and set cells of a sheet.
const pageWrites = [
  { name: "logRun", kind: "log", log: "runs", star: null, title: null },
  { name: "setCell", kind: "sheet", log: null, star: "gdrive:sheet-1", title: "Race plan" },
];
const changes = (over: Record<string, unknown> = {}) => ({
  on: false,
  forVersion: null,
  writes: pageWrites,
  problem: null,
  editsAllowed: true,
  ...over,
});
async function openShare(s: ReturnType<typeof share>) {
  engine.shares = [s];
  resetSharing();
  focusShare(s.id);
  const drawn = render(<SharingSection />);
  const section = await screen.findByRole("region", { name: "Sharing" });
  const row = await within(section).findByRole("group", { name: s.title });
  return { row, unmount: drawn.unmount };
}

it("turns a share's guest changes on and off for the version guests read, each read again", async () => {
  serve();
  engine.answer = (args) => {
    if (args.op !== "changes") return undefined;
    const on = args.on === true;
    engine.shares[0] = {
      ...engine.shares[0],
      changes: changes({ on, forVersion: on ? args.version : null }),
    };
    return { ok: true, share: engine.shares[0] };
  };
  const { row } = await openShare(share({ changes: changes() }));
  const guests = within(row).getByRole("group", { name: "Guests’ changes" });
  expect(guests).toHaveTextContent(
    "The page lets whoever uses it change the runs log, cells of Race plan. Guests can’t make them: they only read it.",
  );
  const toggle = within(guests).getByRole("switch", { name: "Let guests make these changes" });
  expect(toggle).toHaveAttribute("aria-checked", "false");
  const reads = () => engine.calls.filter((c) => c.op === "list").length;
  const before = reads();
  fireEvent.click(toggle);
  expect(await within(row).findByText("Guests can make the page’s changes now.")).toBeInTheDocument();
  expect(reads()).toBeGreaterThan(before);
  const on = within(row).getByRole("switch", { name: "Let guests make these changes" });
  expect(on).toHaveAttribute("aria-checked", "true");
  expect(within(row).getByRole("group", { name: "Guests’ changes" })).toHaveTextContent(
    "Guests can make those changes. Each is saved under their email and shows in its history, where you can undo it.",
  );
  fireEvent.click(on);
  expect(await within(row).findByText("Guests’ changes are off. They can still read it.")).toBeInTheDocument();
  expect(within(row).getByRole("switch", { name: "Let guests make these changes" })).toHaveAttribute(
    "aria-checked",
    "false",
  );
  expect(ops()).toEqual([
    { op: "changes", share: ids.race, version: 2, on: true },
    { op: "changes", share: ids.race, version: 2, on: false },
  ]);
  // A refusal shows as the engine gave it (a newer version confirmed on another screen meanwhile).
  engine.answer = (args) =>
    args.op === "changes"
      ? { ok: false, reason: "Guests read version 3 of this dashboard now; reload Sharing." }
      : undefined;
  fireEvent.click(within(row).getByRole("switch", { name: "Let guests make these changes" }));
  expect(
    await within(row).findByText("Guests read version 3 of this dashboard now; reload Sharing."),
  ).toBeInTheDocument();
});

it("draws the reason in place of the switch wherever the engine would refuse it, and no switch where nothing changes", async () => {
  serve();
  const cases: [Record<string, unknown>, string][] = [
    [
      {
        problem: "This page starts agent work, which guests can never do",
        writes: [{ name: "startRun", kind: "session", log: null, star: null, title: null }, pageWrites[0]],
      },
      "This page starts agent work, which guests can never do.",
    ],
    [
      { editsAllowed: false },
      "Turn on Allow edits for version 2 of the dashboard first: guests' changes need it too.",
    ],
  ];
  for (const [over, reason] of cases) {
    const { row, unmount } = await openShare(share({ changes: changes(over) }));
    const guests = within(row).getByRole("group", { name: "Guests’ changes" });
    expect(within(guests).queryByRole("switch")).toBeNull();
    expect(within(guests).getByText(reason)).toBeInTheDocument();
    // What the page changes, in words: agent work for a session write, never its name.
    expect(guests).toHaveTextContent(
      "problem" in over ? "change agent work, the runs log." : "change the runs log, cells of Race plan.",
    );
    unmount();
  }
  // On, with Allow edits turned off since: the switch stays, to turn it off, and says why guests' changes are refused.
  {
    const { row, unmount } = await openShare(
      share({ changes: changes({ on: true, forVersion: 2, editsAllowed: false }) }),
    );
    const guests = within(row).getByRole("group", { name: "Guests’ changes" });
    expect(within(guests).getByRole("switch")).toHaveAttribute("aria-checked", "true");
    expect(
      within(guests).getByText(
        "Turn on Allow edits for version 2 of the dashboard first: guests' changes need it too.",
      ),
    ).toBeInTheDocument();
    unmount();
  }
  // Turned on for version 1, and guests read version 2 now: paused until it is turned on again.
  {
    const { row, unmount } = await openShare(share({ changes: changes({ forVersion: 1 }) }));
    const guests = within(row).getByRole("group", { name: "Guests’ changes" });
    expect(guests).toHaveTextContent(
      "Paused: you let guests make version 1’s changes, and they read version 2 now. They can’t change anything until you turn it on for this version.",
    );
    expect(within(guests).getByRole("switch")).toHaveAttribute("aria-checked", "false");
    unmount();
  }
  // Nothing to change and off, an ended share, and an engine before guest changes: nothing drawn.
  for (const s of [
    share({ changes: changes({ writes: [] }) }),
    share({ state: "ended", endedAt: "2026-11-30T09:00:00.000Z", changes: changes({ on: true, forVersion: 2 }) }),
    share(),
  ]) {
    const { row, unmount } = await openShare(s);
    expect(within(row).queryByRole("group", { name: "Guests’ changes" })).toBeNull();
    expect(within(row).queryByRole("switch")).toBeNull();
    unmount();
  }
  expect(ops()).toEqual([]);
});

it("undoes a guest's change from its share's history through the dashboards' own undo, never twice", async () => {
  const route = serve();
  const [first, second] = [
    "eeeeeeee-0000-4000-8000-000000000001",
    "eeeeeeee-0000-4000-8000-000000000002",
  ];
  const undone = new Set<string>();
  engine.answer = (args) =>
    args.op === "history"
      ? {
          ok: true,
          history: [
            ...[...undone].map((write) => ({
              at: "2026-11-30T11:00:00.000Z",
              event: "change_undone",
              detail: { email: "sam@example.invalid", name: "setCell", kind: "sheet", summary: "Set B4 of Race plan to 42", write },
            })),
            {
              at: "2026-11-30T10:30:00.000Z",
              event: "change_undone",
              detail: { email: "sam@example.invalid", name: "logRun", kind: "log", summary: "Added a run", write: second },
            },
            {
              at: "2026-11-30T10:20:00.000Z",
              event: "changed",
              detail: { email: "sam@example.invalid", name: "logRun", kind: "log", summary: "Added a run", write: second },
            },
            {
              at: "2026-11-30T10:00:00.000Z",
              event: "changed",
              detail: { email: "sam@example.invalid", name: "setCell", kind: "sheet", summary: "Set B4 of Race plan to 42", write: first },
            },
            { at: "2026-11-30T09:30:00.000Z", event: "changes_on", detail: { version: 2 } },
          ],
        }
      : undefined;
  const sent: unknown[] = [];
  let undo: () => Promise<Response> = async () => {
    undone.add(first);
    return new Response(
      JSON.stringify({
        ok: true,
        write: {
          id: first,
          dashboard: "aaaaaaaa-0000-4000-8000-000000000009",
          version: 2,
          name: "setCell",
          kind: "sheet",
          summary: "Set B4 of Race plan to 42",
          writtenAt: "2026-11-30T10:00:00.000Z",
          undoneAt: "2026-11-30T11:00:00.000Z",
        },
      }),
      { status: 200, headers: { "Content-Type": "application/json" } },
    );
  };
  vi.stubGlobal(
    "fetch",
    vi.fn(async (url: string, init?: RequestInit) => {
      if (url !== "/api/dashboards") return route(url, init);
      sent.push(JSON.parse(String(init?.body)));
      return undo();
    }),
  );
  const { row } = await openShare(share({ changes: changes({ on: true, forVersion: 2 }) }));
  fireEvent.click(within(row).getByRole("button", { name: "History" }));
  const history = await within(row).findByRole("list", { name: "History" });
  expect(within(history).getAllByRole("listitem").map((li) => li.textContent?.replace(/^.*?\d\d:\d\d/, ""))).toEqual([
    "Undid sam@example.invalid's change: Added a run",
    "sam@example.invalid changed it: Added a run",
    "sam@example.invalid changed it: Set B4 of Race plan to 42Undo",
    "Let guests make the page's changes (version 2)",
  ]);
  // Only the change still there has Undo; the one undone already has none.
  const buttons = within(history).getAllByRole("button");
  expect(buttons.map((b) => b.getAttribute("aria-label"))).toEqual([
    "Undo sam@example.invalid’s change: Set B4 of Race plan to 42",
  ]);
  const historyReads = () => engine.calls.filter((c) => c.op === "history").length;
  const before = historyReads();
  fireEvent.click(buttons[0]);
  expect(await within(row).findByText("Undid sam@example.invalid’s change.")).toBeInTheDocument();
  expect(sent).toEqual([{ action: "undo", write: first }]);
  await waitFor(() => expect(historyReads()).toBeGreaterThan(before));
  await waitFor(() => expect(within(row).getByRole("list", { name: "History" })).toHaveTextContent(
    "Undid sam@example.invalid's change: Set B4 of Race plan to 42",
  ));
  expect(within(within(row).getByRole("list", { name: "History" })).queryByRole("button")).toBeNull();
  // Nothing went to app_sharing for it: an undo is the dashboards' own.
  expect(ops().map((c) => c.op)).toEqual(["history", "history"]);
  // A refusal shows as the engine gave it, and a lost answer is said so and never sent again.
  undone.clear();
  fireEvent.click(within(row).getByRole("button", { name: "History" }));
  fireEvent.click(within(row).getByRole("button", { name: "History" }));
  undo = async () =>
    new Response(JSON.stringify({ ok: false, reason: "That cell changed since; nothing was put back." }), {
      status: 200,
      headers: { "Content-Type": "application/json" },
    });
  fireEvent.click(await within(row).findByRole("button", { name: /^Undo sam/ }));
  expect(await within(row).findByText("That cell changed since; nothing was put back.")).toBeInTheDocument();
  undo = async () => {
    throw new TypeError("offline");
  };
  fireEvent.click(await within(row).findByRole("button", { name: /^Undo sam/ }));
  expect(
    await within(row).findByText(
      "No answer came back, so the undo may or may not have been made. Its history is read again to show where it stands.",
    ),
  ).toBeInTheDocument();
  expect(sent).toHaveLength(3);
});

it("lists a guest's change not settled under its people, whatever the switch says, and says so on its row", async () => {
  serve();
  const unsettled = [
    {
      email: "sam@example.invalid",
      name: "setCell",
      kind: "sheet",
      file: "Race plan",
      askedAt: "2026-11-30T10:00:00.000Z",
      outcome: "unknown",
    },
    { email: "alex@example.invalid", name: "setCell", kind: "sheet", file: null, askedAt: "2026-11-30T09:00:00.000Z", outcome: "pending" },
  ];
  for (const s of [
    share({ changes: changes({ unsettled, unsettledCount: 3 }) }),
    share({
      state: "ended",
      endedAt: "2026-11-30T11:00:00.000Z",
      changes: changes({ on: true, forVersion: 2, unsettled, unsettledCount: 3 }),
    }),
  ]) {
    const { row, unmount } = await openShare(s);
    expect(document.querySelector(`[data-row="${s.id}"] .share-toggle`)).toHaveTextContent(/ · 3 changes not settled$/);
    const list = within(row).getByRole("group", { name: "Changes not settled" });
    expect(within(list).getAllByRole("listitem").map((li) => li.textContent)).toEqual([
      expect.stringMatching(/^sam@example\.invalid“Race plan” · 30 Nov, \d\d:\d\d · not known whether it was made$/),
      expect.stringMatching(/^alex@example\.invalida file · 30 Nov, \d\d:\d\d · still being made$/),
    ]);
    expect(list).toHaveTextContent("And 1 older, each in its history.");
    // Named only: nothing in it to press.
    expect(within(list).queryByRole("button")).toBeNull();
    unmount();
  }
  // None left: nothing drawn, and the row says nothing of it.
  const { row } = await openShare(share({ changes: changes() }));
  expect(within(row).queryByRole("group", { name: "Changes not settled" })).toBeNull();
  expect(document.querySelector(`[data-row="${ids.race}"] .share-toggle`)).not.toHaveTextContent(/not settled/);
  expect(ops()).toEqual([]);
});

it("shows every share it can read when one can't be, with a long file title cut to fit", async () => {
  serve();
  const long = "Race plan " + "x".repeat(300);
  engine.shares = [
    share({
      changes: changes({
        writes: [{ name: "setCell", kind: "sheet", log: null, star: "gdrive:sheet-1", title: long }],
        unsettled: [
          { email: "sam@example.invalid", name: "setCell", kind: "sheet", file: long, askedAt: "2026-11-30T10:00:00.000Z", outcome: "unknown" },
        ],
        unsettledCount: 1,
      }),
    }),
    { ...share({ id: ids.long, title: "Long Run" }), state: "sideways" },
  ];
  resetSharing();
  focusShare(ids.race);
  render(<SharingSection />);
  const section = await screen.findByRole("region", { name: "Sharing" });
  // The share it can't read is named as left out; the other is there, whole, with every action.
  expect(
    await within(section).findByText(
      "1 share couldn’t be shown here, because what came back for it isn’t in a form this page reads. The others below work as usual.",
    ),
  ).toHaveAttribute("role", "status");
  const row = await within(section).findByRole("group", { name: "Race Week" });
  expect(within(row).getByRole("button", { name: "End share" })).toBeInTheDocument();
  expect(within(section).queryByText(/Long Run/)).toBeNull();
  const list = within(row).getByRole("group", { name: "Changes not settled" });
  expect(list).toHaveTextContent(`“${long.slice(0, 199)}…”`);
});

it("reads a share's history a page at a time, everyone's or one person's, with where a begun change stands", async () => {
  serve();
  engine.answer = (args) => {
    if (args.op !== "history") return undefined;
    if (args.email === "sam@example.invalid")
      return {
        ok: true,
        history: [{ at: "2026-11-30T10:00:00.000Z", event: "first_opened", detail: { email: "sam@example.invalid" } }],
        next: null,
      };
    if (args.before === 40)
      return {
        ok: true,
        history: [
          {
            at: "2026-11-29T10:05:00.000Z",
            event: "changed",
            detail: { email: "sam@example.invalid", name: "setCell", kind: "sheet", summary: "Set B2", write: "eeeeeeee-0000-4000-8000-000000000003" },
            undone: true,
          },
          {
            at: "2026-11-29T10:00:00.000Z",
            event: "changed",
            detail: { email: "sam@example.invalid", name: "setCell", kind: "sheet", summary: "Set B3", write: "eeeeeeee-0000-4000-8000-000000000004" },
            undone: false,
          },
        ],
        next: null,
      };
    const begun = { email: "sam@example.invalid", name: "setCell", kind: "sheet", file: "Race plan" };
    return {
      ok: true,
      history: [
        { at: "2026-11-30T12:00:00.000Z", event: "change_begun", detail: begun, outcome: "unknown" },
        { at: "2026-11-30T11:30:00.000Z", event: "change_begun", detail: begun, outcome: "pending" },
        { at: "2026-11-30T11:00:00.000Z", event: "change_begun", detail: begun, outcome: "refused" },
        { at: "2026-11-30T10:30:00.000Z", event: "change_begun", detail: begun, outcome: "made" },
      ],
      next: 40,
    };
  };
  const s = share({
    people: [person(ids.alex, "alex@example.invalid"), person(ids.sam, "sam@example.invalid")],
    changes: changes({ on: true, forVersion: 2 }),
  });
  const { row } = await openShare(s);
  fireEvent.click(within(row).getByRole("button", { name: "History" }));
  await within(row).findByRole("list", { name: "History" });
  const items = () =>
    within(within(row).getByRole("list", { name: "History" }))
      .getAllByRole("listitem")
      .map((li) => li.textContent?.replace(/^.*?\d\d:\d\d/, ""));
  expect(items()).toEqual([
    "sam@example.invalid began a change to “Race plan”: not known whether it was made",
    "sam@example.invalid began a change to “Race plan”: still being made",
    "sam@example.invalid began a change to “Race plan”: not made",
    "sam@example.invalid began a change to “Race plan”: made",
  ]);
  // The next page after the last entry read, its changes with Undo while still there.
  fireEvent.click(within(row).getByRole("button", { name: "Older entries" }));
  await waitFor(() => expect(items()).toHaveLength(6));
  expect(items().slice(4)).toEqual(["sam@example.invalid changed it: Set B2", "sam@example.invalid changed it: Set B3Undo"]);
  expect(within(row).queryByRole("button", { name: "Older entries" })).toBeNull();
  // One person's entries alone, then everyone's again from the newest.
  const show = within(row).getByRole("combobox", { name: "Show" });
  expect(within(show).getAllByRole("option").map((o) => o.textContent)).toEqual([
    "Everyone’s entries",
    "alex@example.invalid",
    "sam@example.invalid",
  ]);
  fireEvent.change(show, { target: { value: "sam@example.invalid" } });
  await waitFor(() => expect(items()).toEqual(["sam@example.invalid opened it for the first time"]));
  fireEvent.change(show, { target: { value: "" } });
  await waitFor(() => expect(items()).toHaveLength(4));
  expect(ops()).toEqual([
    { op: "history", share: s.id },
    { op: "history", share: s.id, before: 40 },
    { op: "history", share: s.id, email: "sam@example.invalid" },
    { op: "history", share: s.id },
  ]);
});

it("notes a share's first open on an open screen, asking since this browser last checked", async () => {
  serve();
  const since = hoursAgo(1);
  localStorage.setItem("rhythm-share-notes-since", since);
  engine.answer = (args) =>
    args.op === "notes"
      ? { ok: true, notes: [{ at: hoursAgo(0.5), share: ids.race, title: "Race Week", email: "alex@example.invalid" }] }
      : undefined;
  render(<ShareNotes />);
  const note = await screen.findByText("alex@example.invalid opened Race Week for the first time");
  expect(note.closest("p")).toHaveClass("screen-note");
  expect(ops()).toEqual([{ op: "notes", since }]);
  // Kept per browser: the next check starts from this one.
  expect(Date.parse(localStorage.getItem("rhythm-share-notes-since")!)).toBeGreaterThan(Date.parse(since));
  fireEvent.click(screen.getByRole("button", { name: "Dismiss" }));
  expect(screen.queryByText(/opened Race Week/)).toBeNull();
});

it("asks for no notes while sharing is off", async () => {
  engine.on = false;
  serve();
  localStorage.setItem("rhythm-share-notes-since", hoursAgo(1));
  render(<ShareNotes />);
  await waitFor(() => expect(vi.mocked(fetch)).toHaveBeenCalled());
  await act(async () => {});
  expect(engine.calls).toEqual([]);
  expect(screen.queryByRole("status")).toBeNull();
});
