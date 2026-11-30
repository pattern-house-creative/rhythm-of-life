import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import type { Connection, ConnectionReply } from "../src/connections";
import { MapForm, SignInForm } from "../src/RuntimeConnections";
import { demoInstance, setInstance } from "../src/instance";

// The T3 parts of Connections (docs/dev/agent-sessions.md) as a person uses them: the approval page opens in a new tab
// from the button itself, with a link drawn as a button when the browser blocks the tab; and a T3 project is mapped by
// choosing one of the household's collections, or Not mapped, never by typing a slug. Stand-ins only: nothing is reached.
const approval = "https://t3.example.invalid/oauth/approve?client=rhythm";
const signedIn: ConnectionReply = {
  available: true,
  ok: true,
  op: "signin",
  signIn: { id: "00000000-0000-4000-8000-0000000000d1", url: approval, expiresAt: "2026-11-23T22:00:00Z", redirect: "http://localhost/rhythm/t3-signed-in" },
};
const t3: Connection = {
  id: "00000000-0000-4000-8000-0000000000d2",
  label: "T3 Code",
  subject: "household",
} as Connection;

afterEach(() => {
  vi.restoreAllMocks();
  setInstance(demoInstance);
});

function fakeTab() {
  return { opener: {} as unknown, closed: false, close: vi.fn(), location: { href: "about:blank" } };
}

function signIn(onStart: () => Promise<ConnectionReply | null>) {
  // This fixture uses the loopback/paste fallback on a private HTTP address.
  vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new Error("Storage unavailable"); });
  render(
    <SignInForm connection={null} busy={false} onStart={onStart} onFinish={async () => null} onCancel={() => undefined} />,
  );
  fireEvent.change(screen.getByLabelText("T3 address"), { target: { value: "https://t3.example.invalid" } });
}

it("opens T3's approval page in a new tab from the button, cut off from this page", async () => {
  const tab = fakeTab();
  let answer!: (reply: ConnectionReply) => void;
  const onStart = vi.fn(() => new Promise<ConnectionReply>((r) => (answer = r)));
  const open = vi.spyOn(window, "open").mockReturnValue(tab as unknown as Window);
  signIn(onStart);
  fireEvent.click(screen.getByRole("button", { name: "Open T3’s approval page" }));
  // In the click itself, before the engine answers: what a popup blocker lets through.
  expect(open).toHaveBeenCalledTimes(1);
  expect(open).toHaveBeenCalledWith("about:blank", "_blank");
  expect(tab.opener).toBeNull();
  await act(async () => answer(signedIn));
  expect(tab.location.href).toBe(approval);
  expect(tab.close).not.toHaveBeenCalled();
  expect(screen.getByText(/opened in a new tab/)).toBeTruthy();
  const again = screen.getByRole("link", { name: "Open T3’s approval page again" });
  expect(again.getAttribute("href")).toBe(approval);
  expect(again.getAttribute("target")).toBe("_blank");
  expect(again.getAttribute("rel")).toContain("noopener");
  expect(again.className).toBe("connection-link-button");
});

it("shows a link drawn as a button when the browser blocks the tab", async () => {
  vi.spyOn(window, "open").mockReturnValue(null);
  signIn(async () => signedIn);
  fireEvent.click(screen.getByRole("button", { name: "Open T3’s approval page" }));
  const link = await screen.findByRole("link", { name: "Open T3’s approval page" });
  expect(link.getAttribute("href")).toBe(approval);
  expect(link.className).toBe("connection-link-button");
  expect(screen.getByText(/didn’t open a new tab/)).toBeTruthy();
});

it("closes the tab again when the sign-in doesn't start", async () => {
  const tab = fakeTab();
  vi.spyOn(window, "open").mockReturnValue(tab as unknown as Window);
  signIn(async () => ({ available: true, ok: false, op: "signin", reason: "T3 can't be reached at that address." }));
  fireEvent.click(screen.getByRole("button", { name: "Open T3’s approval page" }));
  await screen.findByText("T3 can't be reached at that address.");
  expect(tab.close).toHaveBeenCalledTimes(1);
  expect(tab.location.href).toBe("about:blank");
  expect(screen.queryByRole("link")).toBeNull();
});

const projects: ConnectionReply = {
  available: true,
  ok: true,
  op: "projects",
  projects: [
    { id: "p-live", title: "Rhythm live check", collection: null },
    { id: "p-old", title: "Old work", collection: "retired-slug", launchReason: "Set a default model for this project in T3." },
  ],
};

function mapForm(onMap = vi.fn(async (): Promise<ConnectionReply | null> => ({ available: true, ok: true, op: "map", connection: null, disconnected: null })),
  collections: () => Promise<{ slug: string; name: string }[] | null> = async () => [
    { slug: "home-repairs", name: "Home repairs" },
    { slug: "garden", name: "garden" },
  ]) {
  render(<MapForm connection={t3} busy={false} onLoad={async () => projects} onCollections={collections} onMap={onMap} onCancel={() => undefined} />);
  return onMap;
}

it("maps a T3 project by choosing one of the household's collections, or Not mapped", async () => {
  const onMap = mapForm();
  const live = (await screen.findByLabelText("Rhythm live check")) as HTMLSelectElement;
  await waitFor(() => expect(live.disabled).toBe(false));
  expect(live.tagName).toBe("SELECT");
  expect(within(live).getAllByRole("option").map((o) => [o.getAttribute("value"), o.textContent])).toEqual([
    ["", "Not mapped"],
    ["home-repairs", "Home repairs (home-repairs)"],
    ["garden", "garden"],
  ]);
  const row = live.closest("form")!;
  const map = within(row).getByRole("button", { name: "Map" }) as HTMLButtonElement;
  expect(map.disabled).toBe(true);
  fireEvent.change(live, { target: { value: "home-repairs" } });
  expect(map.disabled).toBe(false);
  fireEvent.click(map);
  await waitFor(() => expect(onMap).toHaveBeenCalledWith("p-live", "home-repairs"));
  expect(await screen.findByText("Rhythm live check now shows its sessions in Home repairs.")).toBeTruthy();
});

it("keeps a mapping to a collection that isn't listed, and unmaps it with Not mapped", async () => {
  const onMap = mapForm();
  const old = (await screen.findByLabelText("Old work")) as HTMLSelectElement;
  await waitFor(() => expect(old.disabled).toBe(false));
  expect(old.value).toBe("retired-slug");
  expect(within(old.closest("form")!).getByText(/Launch unavailable.*Set a default model/)).toBeTruthy();
  expect(within(old).getByRole("option", { name: "retired-slug (not in your collections)" })).toBeTruthy();
  fireEvent.change(old, { target: { value: "" } });
  fireEvent.click(within(old.closest("form")!).getByRole("button", { name: "Unmap" }));
  await waitFor(() => expect(onMap).toHaveBeenCalledWith("p-old", ""));
});

it("offers only unmapping when the collections can't be read", async () => {
  mapForm(undefined, async () => null);
  expect(await screen.findByRole("alert")).toHaveProperty("textContent", expect.stringMatching(/can only be unmapped/));
  const live = (await screen.findByLabelText("Rhythm live check")) as HTMLSelectElement;
  await waitFor(() => expect(live.disabled).toBe(false));
  expect(within(live).getAllByRole("option").map((o) => o.getAttribute("value"))).toEqual([""]);
});

it("names the levels Rhythm needs in T3's words: Read only to watch, Full access for everything else", () => {
  render(<SignInForm connection={null} busy={false} onStart={async () => null} onFinish={async () => null} onCancel={() => undefined} />);
  const steps = screen.getByRole("list").textContent ?? "";
  expect(steps).toContain("Under What it may do, choose Full access for everything Rhythm does: dispatch, Grill it, hand-offs, model moves, and messaging, stopping or answering its sessions. Choose Read only only to watch sessions.");
  expect(steps).toContain("Supervised, Auto-accept edits and Auto steer only sessions running at or below that level, and Rhythm’s own sessions run at Full access.");
  expect(steps).not.toMatch(/Supervised to launch|Supervised or higher/);
});

// T3 0.1.13 as checked on a real install: the approval page always asks for a Sign-in code (a browser has no T3 session
// to approve with) and its hint names where codes come from; the MCP dialog's "Something else… → Get code" path does not
// exist where T3 Connect approves, and the t3 command runs from PowerShell or cmd, not every shell.
it("sends a person to a code the way T3's approval page does, in the order the page asks", () => {
  render(<SignInForm connection={null} busy={false} onStart={async () => null} onFinish={async () => null} onCancel={() => undefined} />);
  const items = within(screen.getByRole("list")).getAllByRole("listitem").map((li) => li.textContent ?? "");
  expect(items).toHaveLength(4);
  expect(items[0]).toBe(
    "Choose Open T3’s approval page. If T3 first asks you to sign in to T3 Connect, sign in with the account this T3 is linked to. That page needs no code, so go to step 3.",
  );
  expect(items[1]).toContain("Paste a code in T3’s Sign-in code field. The line under that field says where to get one.");
  expect(items[1]).toContain("On T3 0.1.13 it names Use T3 Code in another app (MCP), Settings → Sharing & access and t3 auth pairing create. If one of them shows no code, use another.");
  expect(items[1]).toContain("Run it in PowerShell or cmd on Windows, or in a terminal elsewhere, for example t3 auth pairing create --label Rhythm --ttl 10m, and paste the value after Token:.");
  expect(items[2]).toMatch(/^Under What it may do, choose Full access/);
  expect(items[2]).toContain("A code made for one level sets that level, and T3 shows it as Access.");
  expect(items[3]).toBe("Check Access goes to, then select Approve. The button names the level. On HTTPS or localhost, T3 can return you to Connections automatically.");
  const steps = items.join(" ");
  expect(steps).not.toMatch(/Something else|Get code|Copy Code|command palette|leave Sign-in code empty|its T3 session/);
});
