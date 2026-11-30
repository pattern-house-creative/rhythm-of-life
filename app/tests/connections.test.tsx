import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import {
  act,
  fireEvent,
  render,
  screen,
  waitFor,
  within,
} from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import { handleConnections } from "../server/connections";
import { routes } from "../server/routes";
import {
  cleanAnswer,
  cleanConnectionReply,
  cleanConnectionsList,
  cleanOverview,
  connectionRequest,
  dataLine,
  healthLine,
} from "../src/connections";
import type {
  ConnectionReply,
  ConnectionRequest,
  ConnectionsList,
  ConnectionsOverview,
} from "../src/connections";
import { Connections } from "../src/ConnectionsSection";
import { Settings } from "../src/Settings";
import { settingsProps } from "./settings";
import { demoAdapter } from "../src/demo";
import { setInstance, demoInstance } from "../src/instance";
import { called, rpc, withEngine } from "./engine";

// Connections in Sources & settings (docs/dev/connectors.md): GET and POST /api/connections through app_connectors
// (contracts/mcp/app_connectors.output.schema.json), and the panel's section. Stand-ins only: no engine, provider or
// account is reached.
const fixture = (name = "app_connectors.example.json") =>
  JSON.parse(
    readFileSync(
      resolve(process.cwd(), `../contracts/fixtures/${name}`),
      "utf8",
    ),
  );
const url = "http://rhythm.example.invalid/api/connections";
const get = () => new Request(url, { method: "GET" });
const post = (body: unknown, type = "application/json") =>
  new Request(url, {
    method: "POST",
    headers: { "content-type": type },
    body: typeof body === "string" ? body : JSON.stringify(body),
  });
const alexBoard = "00000000-0000-4000-8000-0000000000c1";
const drive = "00000000-0000-4000-8000-0000000000c2";
// Built at runtime, so no file holds a key-shaped value.
const key = ["fictional", "board", "key", "7c41"].join("-");
const connect = {
  op: "connect",
  connector: "reference",
  label: "Sam's board",
  subject: "sam",
  credential: key,
};

afterEach(() => {
  vi.unstubAllEnvs();
  vi.restoreAllMocks();
  vi.useRealTimers();
  setInstance(demoInstance);
});

it("reads the contract's examples and leaves out what it cannot read", () => {
  const overview = cleanOverview(fixture())!;
  expect(overview.engine).toEqual({ version: "0.1.0", build: "0123456789ab" });
  expect(overview.connectors.map((c) => [c.id, c.origin, c.configured])).toEqual([
    ["reference", "installed", true],
    ["drive", "adapter", true],
    ["garmin", "adapter", false],
    ["carelink", "plugin", true],
  ]);
  expect(overview.connectors[0]).toMatchObject({
    version: "1.1.0",
    previousVersion: "1.0.0",
    protocol: 1,
    credential: { label: "Board key" },
    actions: [{ name: "card.rename", undoable: true }],
  });
  expect(overview.connections.map((c) => [c.label, c.managedBy, c.health.state])).toEqual([
    ["Alex's board", "rhythm", "ok"],
    ["Google Drive", "settings", "unauthorized"],
    ["carelink", "settings", "ingest-only"],
  ]);
  expect(cleanAnswer(fixture("app_connectors.connect.example.json"))).toMatchObject({
    ok: true,
    op: "connect",
    connection: { label: "Sam's board", mode: "paused" },
    disconnected: null,
  });
  expect(cleanAnswer(fixture("app_connectors.refused.example.json"))).toEqual({
    ok: false,
    op: "rotate",
    reason: "That key opens a different account. Connect it as a connection of its own; this one keeps its key.",
  });
  // A state, a mode, an origin, a capability or an action's outcome the contract doesn't name: that one is left out.
  const odd = fixture();
  odd.connections[0].health.state = "melting";
  odd.connections[1].mode = "sometimes";
  odd.connections[2].actions.recent = [{ ...fixture().connections[0].actions.recent[0], state: "maybe" }];
  odd.connectors[0].capabilities = ["health", "telepathy"];
  odd.connectors[1].origin = "cloud";
  const read = cleanOverview(odd)!;
  expect(read.connections).toEqual([]);
  expect(read.connectors.map((c) => c.id)).toEqual(["garmin", "carelink"]);
  // A member outside the contract never comes through.
  const extra = fixture();
  extra.connections[0].secret = key;
  expect(JSON.stringify(cleanOverview(extra))).not.toContain(key);
  // Not a list, an engine that isn't one, or no protocol: no list at all.
  expect(cleanOverview({ connectors: [] })).toBeNull();
  expect(cleanOverview({ ...fixture(), engine: { version: "latest", build: "x" } })).toBeNull();
  expect(cleanOverview({ ...fixture(), protocols: [] })).toBeNull();
  // An answer to an op the contract doesn't name, a refusal with no reason, a connection that doesn't read.
  expect(cleanAnswer({ ok: true, op: "list", connection: null })).toBeNull();
  expect(cleanAnswer({ ok: false, op: "check" })).toBeNull();
  expect(cleanAnswer({ ok: true, op: "check", connection: { id: alexBoard } })).toBeNull();
  expect(cleanAnswer({ ok: true, op: "disconnect", connection: null, disconnected: true })).toEqual({
    ok: true,
    op: "disconnect",
    connection: null,
    disconnected: true,
  });
  expect(cleanConnectionsList("nonsense")).toEqual({ available: false });
  expect(cleanConnectionsList({ available: true, ...fixture() }).available).toBe(true);
  expect(cleanConnectionReply({ available: true, ...fixture("app_connectors.refused.example.json") })).toMatchObject({
    available: true,
    ok: false,
  });
});

it("takes exactly each op's members, as the engine's own check does", () => {
  const ok: Record<string, unknown>[] = [
    connect,
    { op: "check", connection: alexBoard },
    { op: "disconnect", connection: alexBoard.toUpperCase() },
    { op: "mode", connection: alexBoard, mode: "operate" },
    { op: "rename", connection: alexBoard, label: "x".repeat(60) },
    { op: "rotate", connection: alexBoard, credential: "k".repeat(4096) },
  ];
  for (const body of ok) expect(connectionRequest(body), JSON.stringify(body).slice(0, 80)).toEqual(body);
  const bad: unknown[] = [
    {},
    { op: "list" },
    { op: "sync", connection: alexBoard },
    { ...connect, extra: "x" },
    { op: "check" },
    { op: "check", connection: alexBoard, label: "x" },
    { op: "check", connection: "not-a-uuid" },
    { op: "check", connection: 7 },
    { op: "mode", connection: alexBoard, mode: "on" },
    { op: "rename", connection: alexBoard, label: "" },
    { op: "rename", connection: alexBoard, label: "x".repeat(61) },
    { op: "rotate", connection: alexBoard, credential: "k".repeat(4097) },
    { ...connect, connector: "Reference" },
    { ...connect, subject: "s".repeat(33) },
    { ...connect, credential: "" },
    [connect],
    "connect",
    null,
  ];
  for (const body of bad) expect(connectionRequest(body), JSON.stringify(body)?.slice(0, 80)).toBeNull();
});

it("derives the T3 return origin from the guarded request for first and repeat sign-ins", async () => {
  withEngine();
  const fetcher = vi.fn(async (_url: unknown, init: RequestInit) => rpc({ ...fixture("app_connectors.signin-return.example.json"), op: called(init).arguments.op }));
  const origin = "https://rhythm.example.invalid";
  const send = (body: unknown, from = origin) => handleConnections(new Request(origin + "/api/connections?return=app", {
    method: "POST", headers: { origin: from, "content-type": "application/json" }, body: JSON.stringify(body),
  }), fetcher);
  for (const body of [{ op: "signin", connector: "t3", subject: "household", label: "Example", address: "https://t3.example.invalid" },
    { op: "reauth", connection: alexBoard }]) {
    expect((await (await send(body)).json()).available).toBe(true);
    expect(called(fetcher.mock.lastCall![1]).arguments).toEqual({ ...body, back: origin });
    expect((await send({ ...body, back: "https://elsewhere.example.invalid" })).status).toBe(400);
    expect((await send(body, "https://elsewhere.example.invalid")).status).toBe(403);
  }
  expect(fetcher).toHaveBeenCalledTimes(2);
});

it("serves the list at GET /api/connections, and nothing in demo mode or from an engine without the tool", async () => {
  expect(Object.keys(routes)).toContain("/api/connections");
  // Demo mode: no engine, no connections, and no call.
  const none = vi.fn();
  expect(await (await handleConnections(get(), none)).json()).toEqual({ available: false });
  expect(none).not.toHaveBeenCalled();
  // A live install asks app_connectors with no arguments.
  withEngine();
  const fetcher = vi.fn().mockResolvedValue(rpc(fixture()));
  const answer = await (await handleConnections(get(), fetcher)).json();
  expect(answer).toMatchObject({ available: true, protocols: [1] });
  expect(answer.connections).toHaveLength(3);
  expect(called(fetcher.mock.calls[0][1])).toEqual({ name: "app_connectors", arguments: {} });
  // An engine whose connector host is off (or older than it) doesn't list the tool: no call, nothing offered.
  withEngine({ tools: ["app_graph", "app_status", "app_sync"] });
  const older = vi.fn();
  expect(await (await handleConnections(get(), older)).json()).toEqual({ available: false });
  expect(older).not.toHaveBeenCalled();
  // An answer outside the contract is no answer; the list is a read, so it is tried once more.
  withEngine();
  vi.spyOn(console, "warn").mockImplementation(() => {});
  const wrong = vi.fn().mockResolvedValue(rpc({ connections: "all" }));
  expect((await (await handleConnections(get(), wrong)).json()).available).toBe(false);
  const flaky = vi.fn().mockRejectedValueOnce(new TypeError("network")).mockResolvedValueOnce(rpc(fixture()));
  expect((await (await handleConnections(get(), flaky)).json()).available).toBe(true);
  expect(flaky).toHaveBeenCalledTimes(2);
  expect((await handleConnections(new Request(url, { method: "PUT" }))).status).toBe(405);
  expect(
    (await handleConnections(new Request(url, { method: "GET", headers: { origin: "https://elsewhere.example.invalid" } }))).status,
  ).toBe(403);
});

it("makes one change with POST /api/connections, never twice, and only with exactly its members", async () => {
  withEngine();
  vi.spyOn(console, "warn").mockImplementation(() => {});
  const made = fixture("app_connectors.connect.example.json");
  const fetcher = vi.fn().mockResolvedValue(rpc(made));
  const answer = await (await handleConnections(post(connect), fetcher)).json();
  expect(answer).toMatchObject({ available: true, ok: true, op: "connect", connection: { label: "Sam's board" } });
  expect(called(fetcher.mock.calls[0][1])).toEqual({ name: "app_connectors", arguments: connect });
  // A refusal is the engine's reason, to show.
  const refused = vi.fn().mockResolvedValue(rpc(fixture("app_connectors.refused.example.json")));
  expect(
    await (await handleConnections(post({ op: "rotate", connection: alexBoard, credential: key }), refused)).json(),
  ).toEqual({ available: true, ...fixture("app_connectors.refused.example.json") });
  // A lost answer is not asked again: the connection may have been made.
  const lost = vi.fn().mockRejectedValueOnce(new TypeError("network")).mockResolvedValueOnce(rpc(made));
  expect(await (await handleConnections(post(connect), lost)).json()).toEqual({ available: false });
  expect(lost).toHaveBeenCalledTimes(1);
  // Only exactly an op's members, as JSON, and within the body's bound.
  const never = vi.fn();
  for (const body of [
    { op: "list" },
    { ...connect, extra: true },
    { op: "check", connection: "c1" },
    { op: "mode", connection: alexBoard, mode: "loud" },
    {},
    "[]",
    "not json",
  ])
    expect((await handleConnections(post(body), never)).status).toBe(400);
  expect((await handleConnections(post(connect, "text/plain"), never)).status).toBe(400);
  expect((await handleConnections(post({ ...connect, label: "x".repeat(40_000) }), never)).status).toBe(400);
  expect(never).not.toHaveBeenCalled();
  // Demo mode: nothing to change.
  vi.unstubAllEnvs();
  withEngine({ token: "" });
  expect(await (await handleConnections(post(connect), never)).json()).toEqual({ available: false });
  expect(never).not.toHaveBeenCalled();
});

it("never answers or logs a key, whatever the engine does with it", async () => {
  withEngine();
  const logged = [
    vi.spyOn(console, "warn").mockImplementation(() => {}),
    vi.spyOn(console, "error").mockImplementation(() => {}),
    vi.spyOn(console, "info").mockImplementation(() => {}),
    vi.spyOn(console, "log").mockImplementation(() => {}),
  ];
  const made = fixture("app_connectors.connect.example.json");
  const engines: (() => Promise<Response>)[] = [
    async () => rpc(made),
    async () => rpc({ ok: false, op: "connect", reason: "The provider did not accept that key." }),
    // An engine that echoes the key where the contract has no place for it.
    async () => rpc({ ...made, connection: { ...made.connection, credential: key } }),
    async () => rpc({ ...made, key }),
    async () =>
      new Response(JSON.stringify({ jsonrpc: "2.0", id: "rhythm-app", error: { code: -32602, message: key } }), {
        status: 400,
        headers: { "content-type": "application/json" },
      }),
    async () => rpc({ error: { code: "invalid_arguments", message: `bad ${key}` } }, true),
    async () => {
      throw new TypeError(`connection failed: ${key}`);
    },
  ];
  for (const engine of engines) {
    const response = await handleConnections(post(connect), vi.fn(engine));
    expect(await response.text()).not.toContain(key);
  }
  for (const spy of logged) expect(JSON.stringify(spy.mock.calls)).not.toContain(key);
  // The longest key, every character escaped in JSON (24 KiB), still reaches the engine: within the 32 KiB it reads.
  const longest = "\u0001".repeat(4096);
  const fetcher = vi.fn().mockResolvedValue(rpc(fixture("app_connectors.refused.example.json")));
  const answer = await handleConnections(post({ op: "rotate", connection: alexBoard, credential: longest }), fetcher);
  expect(answer.status).toBe(200);
  expect(fetcher).toHaveBeenCalledTimes(1);
  expect(called(fetcher.mock.calls[0][1]).arguments.credential).toBe(longest);
});

const overview = (): ConnectionsOverview => cleanOverview(fixture())!;
const listed = (o = overview()): ConnectionsList => ({ available: true, ...o });
const row = (name: string) => screen.getByRole("group", { name });

it("shows each connection's health and its data's age on lines of their own", async () => {
  render(<Connections load={async () => listed()} />);
  const section = await screen.findByRole("region", { name: "Connections" });
  await within(section).findByText("Alex's board");
  const board = row("Alex's board").parentElement!;
  const health = within(board).getByText(/^Health: OK, checked /);
  const data = within(board).getByText(/^Data: Last synced .* · 2 records\.$/);
  expect(health).not.toBe(data);
  expect(health).not.toHaveTextContent(/synced|records/);
  expect(data).not.toHaveTextContent(/Health|checked/);
  expect(within(board).getByText("1 change awaiting confirmation.")).toBeInTheDocument();
  expect(within(board).getByText("ON, ACTIONS ALLOWED")).toBeInTheDocument();
  expect(within(board).getByText("Alex · Reference board · Alex's board (DEMO)")).toBeInTheDocument();
  // Drive: refused, with its reason, and a listing that failed after its last sync.
  const driveRow = row("Google Drive").parentElement!;
  expect(within(driveRow).getByText(/^Health: Not authorized, checked .* run \.\/rhythm connect drive again\.$/)).toBeInTheDocument();
  expect(within(driveRow).getByText(/^Data: Last synced .* · 42 records · last listing failed .*\.$/)).toBeInTheDocument();
  expect(within(driveRow).getByText(/^Household/)).toBeInTheDocument();
  // A plugin only writes in: no check, and its newest reading.
  const plugin = row("carelink").parentElement!;
  expect(within(plugin).getByText("Health: Writes in only: Rhythm can’t check it.")).toBeInTheDocument();
  expect(within(plugin).getByText(/^Data: Last synced .* · newest reading .*\.$/)).toBeInTheDocument();
  // An installed provider, its version and protocol; a built-in adapter the settings don't turn on, and how to.
  expect(within(section).getByText("Reference board")).toBeInTheDocument();
  expect(within(section).getByText("Version 1.1.0, upgraded from 1.0.0 · protocol 1")).toBeInTheDocument();
  expect(within(section).getByText("Garmin Connect").closest("li")).toHaveTextContent(
    "Garmin Connect: turn it on with ./rhythm connect garmin.",
  );
  const empty = { syncedAt: null, records: null, newestAt: null, failedAt: null, reason: null };
  expect(dataLine(empty, String)).toBe("Data: No data yet.");
  expect(dataLine({ ...empty, failedAt: "2026-10-28T11:30:00Z" }, String)).toBe(
    "Data: No data yet · last listing failed 2026-10-28T11:30:00Z.",
  );
  expect(healthLine({ state: "not-configured", reason: "It is off in rhythm.yaml.", checkedAt: "2026-10-28T11:30:00Z" }, String)).toBe(
    "Health: Not configured. It is off in rhythm.yaml.",
  );
});

it("gives rows rhythm.yaml manages no edit controls, only a check where Rhythm can check", async () => {
  const ask = vi.fn(async (): Promise<ConnectionReply> => ({
    available: true,
    ok: true,
    op: "check",
    connection: overview().connections[1],
    disconnected: null,
  }));
  render(<Connections load={async () => listed()} ask={ask} />);
  await screen.findByText("Google Drive");
  const driveActions = row("Google Drive");
  expect(within(driveActions).getAllByRole("button").map((b) => b.textContent)).toEqual(["Check now"]);
  expect(within(row("carelink")).queryAllByRole("button")).toEqual([]);
  for (const name of ["Google Drive", "carelink"])
    expect(within(row(name).parentElement!).getByText("Managed in rhythm.yaml.")).toBeInTheDocument();
  // The installed provider's connection has every control.
  expect(within(row("Alex's board")).getAllByRole("button").map((b) => b.textContent)).toEqual([
    "Check now",
    "Pause",
    "Stop actions",
    "Rename",
    "New key",
    "Disconnect",
  ]);
  fireEvent.click(within(driveActions).getByRole("button", { name: "Check now" }));
  expect(await within(row("Google Drive").parentElement!).findByText("Checked just now.")).toBeInTheDocument();
  expect(ask).toHaveBeenCalledWith({ op: "check", connection: drive }, expect.anything());
});

it("turns a connection on, allows its actions and stops them, reading the list again after each", async () => {
  const paused = overview();
  paused.connections[0] = { ...paused.connections[0], mode: "paused" };
  const lists = [paused, { ...paused, connections: [{ ...paused.connections[0], mode: "observe" as const }] }];
  const load = vi.fn(async () => listed(lists.shift() ?? overview()));
  const ask = vi.fn(async (request: ConnectionRequest): Promise<ConnectionReply> => ({
    available: true,
    ok: true,
    op: request.op,
    connection: null,
    disconnected: null,
  }));
  render(<Connections load={load} ask={ask} />);
  await screen.findByText("Alex's board");
  // Paused: turn it on first; actions come after.
  expect(within(row("Alex's board")).queryByRole("button", { name: "Allow actions" })).toBeNull();
  fireEvent.click(within(row("Alex's board")).getByRole("button", { name: "Turn on" }));
  expect(await screen.findByText("Turned on.")).toBeInTheDocument();
  expect(ask).toHaveBeenLastCalledWith({ op: "mode", connection: alexBoard, mode: "observe" }, expect.anything());
  expect(load).toHaveBeenCalledTimes(2);
  fireEvent.click(within(row("Alex's board")).getByRole("button", { name: "Allow actions" }));
  expect(await screen.findByText("Actions allowed.")).toBeInTheDocument();
  expect(ask).toHaveBeenLastCalledWith({ op: "mode", connection: alexBoard, mode: "operate" }, expect.anything());
  expect(load).toHaveBeenCalledTimes(3);
  // A lost answer says it may or may not have happened, and is never sent again.
  ask.mockResolvedValueOnce({ available: false });
  fireEvent.click(within(row("Alex's board")).getByRole("button", { name: "Stop actions" }));
  expect(await screen.findByText(/No answer came back, so this may or may not have been done/)).toBeInTheDocument();
  expect(ask).toHaveBeenCalledTimes(3);
});

it("confirms a disconnect in place, never in a popup, and puts focus back when kept", async () => {
  const confirm = vi.spyOn(window, "confirm");
  const gone = overview();
  gone.connections = gone.connections.slice(1);
  const lists = [overview(), gone];
  const load = vi.fn(async () => listed(lists.shift() ?? gone));
  const ask = vi.fn(async (): Promise<ConnectionReply> => ({
    available: true,
    ok: true,
    op: "disconnect",
    connection: null,
    disconnected: true,
  }));
  render(<Connections load={load} ask={ask} />);
  await screen.findByText("Alex's board");
  fireEvent.click(within(row("Alex's board")).getByRole("button", { name: "Disconnect" }));
  const asking = screen.getByRole("group", { name: "Disconnect Alex's board?" });
  expect(asking).toHaveTextContent(/forgets its key/);
  expect(within(asking).getByRole("button", { name: "Keep it" })).toHaveFocus();
  expect(screen.queryByRole("dialog")).toBeNull();
  expect(screen.queryByRole("alertdialog")).toBeNull();
  // Kept: nothing sent, and focus back where it was.
  fireEvent.click(within(asking).getByRole("button", { name: "Keep it" }));
  expect(screen.queryByRole("group", { name: "Disconnect Alex's board?" })).toBeNull();
  await waitFor(() => expect(within(row("Alex's board")).getByRole("button", { name: "Disconnect" })).toHaveFocus());
  expect(ask).not.toHaveBeenCalled();
  // Confirmed: sent once, the list read again, the row gone and what happened said.
  fireEvent.click(within(row("Alex's board")).getByRole("button", { name: "Disconnect" }));
  fireEvent.click(within(screen.getByRole("group", { name: "Disconnect Alex's board?" })).getByRole("button", { name: "Disconnect" }));
  expect(await screen.findByText(/^Disconnected Alex's board\./)).toBeInTheDocument();
  expect(ask).toHaveBeenCalledWith({ op: "disconnect", connection: alexBoard }, expect.anything());
  expect(load).toHaveBeenCalledTimes(2);
  expect(screen.queryByRole("group", { name: "Alex's board" })).toBeNull();
  expect(confirm).not.toHaveBeenCalled();
});

it("connects an account with a name, whose it is and the provider's key, then clears the key", async () => {
  const added = cleanAnswer(fixture("app_connectors.connect.example.json"))!;
  const answers: ConnectionReply[] = [
    { available: true, ok: false, op: "connect", reason: "The provider did not accept that key." },
    { available: true, ...added },
  ];
  const ask = vi.fn(async (): Promise<ConnectionReply> => answers.shift()!);
  const load = vi.fn(async () => listed());
  render(<Connections load={load} ask={ask} />);
  fireEvent.click(await screen.findByRole("button", { name: "Connect an account" }));
  const form = screen.getByRole("form", { name: "Connect an account to Reference board" });
  const name = within(form).getByLabelText("Name");
  expect(name).toHaveFocus();
  const whose = within(form).getByLabelText("Whose");
  expect(within(whose).getAllByRole("option").map((o) => o.textContent)).toEqual(["Alex", "Sam", "Household"]);
  const field = within(form).getByLabelText("Board key") as HTMLInputElement;
  expect(field).toHaveAttribute("type", "password");
  expect(field).toHaveAttribute("autocomplete", "off");
  expect(field).toHaveAccessibleDescription("The key the board's operator gave you for one board.");
  fireEvent.change(name, { target: { value: "  Sam's board " } });
  fireEvent.change(whose, { target: { value: "sam" } });
  fireEvent.change(field, { target: { value: key } });
  // Refused: the reason in the form, the key kept to correct.
  fireEvent.click(within(form).getByRole("button", { name: "Connect" }));
  expect(await within(form).findByText("The provider did not accept that key.")).toBeInTheDocument();
  expect(field.value).toBe(key);
  expect(ask).toHaveBeenLastCalledWith(connect, expect.anything());
  // Made: the key is cleared and the form closes; what happened is said, and the key is nowhere on the page.
  fireEvent.click(within(form).getByRole("button", { name: "Connect" }));
  expect(await screen.findByText("Connected Sam's board. It stays paused until you turn it on.")).toBeInTheDocument();
  expect(field.value).toBe("");
  expect(screen.queryByRole("form", { name: "Connect an account to Reference board" })).toBeNull();
  expect(document.body.innerHTML).not.toContain(key);
  for (const input of document.querySelectorAll("input")) expect(input.value).not.toContain(key);
  expect(ask).toHaveBeenCalledTimes(2);
  expect(load).toHaveBeenCalledTimes(3);
  await waitFor(() => expect(screen.getByRole("button", { name: "Connect an account" })).toHaveFocus());
  // A form with nothing to send says what is missing, and sends nothing.
  fireEvent.click(screen.getByRole("button", { name: "Connect an account" }));
  fireEvent.click(within(screen.getByRole("form")).getByRole("button", { name: "Connect" }));
  expect(await screen.findByText("A name takes 1 to 60 characters.")).toBeInTheDocument();
  expect(ask).toHaveBeenCalledTimes(2);
});

it("renames a connection and takes a new key in place, saying why one was refused", async () => {
  const answers: ConnectionReply[] = [
    { available: true, ok: true, op: "rename", connection: null, disconnected: null },
    { available: true, ...cleanAnswer(fixture("app_connectors.refused.example.json"))! },
  ];
  const ask = vi.fn(async (): Promise<ConnectionReply> => answers.shift()!);
  render(<Connections load={async () => listed()} ask={ask} />);
  await screen.findByText("Alex's board");
  fireEvent.click(within(row("Alex's board")).getByRole("button", { name: "Rename" }));
  const rename = screen.getByRole("form", { name: "Rename Alex's board" });
  fireEvent.change(within(rename).getByLabelText("Name"), { target: { value: "Alex's work board" } });
  fireEvent.click(within(rename).getByRole("button", { name: "Save name" }));
  expect(await screen.findByText("Renamed.")).toBeInTheDocument();
  expect(ask).toHaveBeenLastCalledWith({ op: "rename", connection: alexBoard, label: "Alex's work board" }, expect.anything());
  fireEvent.click(within(row("Alex's board")).getByRole("button", { name: "New key" }));
  const keyForm = screen.getByRole("form", { name: "New key for Alex's board" });
  const field = within(keyForm).getByLabelText("Board key");
  expect(field).toHaveAttribute("type", "password");
  expect(field).toHaveAttribute("autocomplete", "off");
  expect(field).toHaveFocus();
  fireEvent.change(field, { target: { value: key } });
  fireEvent.click(within(keyForm).getByRole("button", { name: "Save key" }));
  // Refused: the form stays, and the row says why.
  expect(await screen.findByText(/That key opens a different account/)).toBeInTheDocument();
  expect(ask).toHaveBeenLastCalledWith({ op: "rotate", connection: alexBoard, credential: key }, expect.anything());
  expect(screen.getByRole("form", { name: "New key for Alex's board" })).toBeInTheDocument();
});

it("says when connections can't be read, and when nothing is connected or installed", async () => {
  const off = render(<Connections load={async () => ({ available: false })} />);
  expect(await screen.findByText(/Connections can’t be read right now/)).toBeInTheDocument();
  off.unmount();
  render(
    <Connections
      load={async () => listed({ ...overview(), connectors: [], connections: [] })}
    />,
  );
  expect(await screen.findByText("No account is connected yet.")).toBeInTheDocument();
  expect(screen.getByText(/None yet\. An operator installs one/)).toBeInTheDocument();
});

it("shows Connections only in a live install's Sources & settings, with nothing opened over the panel", async () => {
  const data = await demoAdapter.load();
  const props = settingsProps(data, "connections");
  const { unmount } = render(<Settings {...props} />);
  expect(screen.queryByRole("region", { name: "Connections" })).toBeNull();
  unmount();
  // Live: the panel reads /api/connections when it opens; a check posts the op.
  setInstance({ ...demoInstance, mode: "live" });
  const answer = (value: unknown) =>
    new Response(JSON.stringify(value), { headers: { "Content-Type": "application/json" } });
  vi.mocked(fetch).mockImplementation(async (path, init) => {
    if (String(path) === "/api/connections" && !init?.body) return answer({ available: true, ...fixture() });
    if (String(path) === "/api/connections")
      return answer({ available: true, ok: true, op: "check", connection: fixture().connections[1], disconnected: null });
    throw new Error("Unexpected request");
  });
  render(<Settings {...props} />);
  const section = await screen.findByRole("region", { name: "Connections" });
  await within(section).findByText("Google Drive");
  fireEvent.click(within(within(section).getByRole("group", { name: "Google Drive" })).getByRole("button", { name: "Check now" }));
  expect(await within(section).findByText("Checked just now.")).toBeInTheDocument();
  const posted = vi.mocked(fetch).mock.calls.find(([, init]) => init?.method === "POST")!;
  expect(JSON.parse(String(posted[1]!.body))).toEqual({ op: "check", connection: drive });
  // The disconnect confirmation is in the row: the panel stays the only dialog.
  await act(async () => {
    fireEvent.click(within(within(section).getByRole("group", { name: "Alex's board" })).getByRole("button", { name: "Disconnect" }));
  });
  expect(within(section).getByRole("group", { name: "Disconnect Alex's board?" })).toBeInTheDocument();
  expect(screen.queryByRole("dialog")).toBeNull();
  // Escape closes what is open in the row, not the panel around it.
  fireEvent.keyDown(within(section).getByRole("button", { name: "Keep it" }), { key: "Escape" });
  expect(within(section).queryByRole("group", { name: "Disconnect Alex's board?" })).toBeNull();
  fireEvent.click(within(section).getByRole("button", { name: "Connect an account" }));
  fireEvent.keyDown(within(section).getByLabelText("Name"), { key: "Escape" });
  expect(within(section).queryByRole("form")).toBeNull();
  expect(props.go).not.toHaveBeenCalled();
  expect(screen.getByRole("region", { name: "Connections settings" })).toBeInTheDocument();
});

it("shows a T3 connection's sign-in level on a line of its own", async () => {
  const raw = fixture();
  raw.connections.push(fixture("app_connectors.runtime.example.json").connection);
  const below = structuredClone(fixture("app_connectors.runtime.example.json").connection);
  below.id = "00000000-0000-4000-8000-0000000000d3";
  below.label = "DEMO T3 below";
  below.runtime.level = "below-full";
  raw.connections.push(below);
  render(<Connections load={async () => listed(cleanOverview(raw)!)} />);
  const section = await screen.findByRole("region", { name: "Connections" });
  await within(section).findByText("DEMO T3");
  expect(within(row("DEMO T3").parentElement!).getByText("Sign-in level: Full access.")).toBeInTheDocument();
  expect(within(row("DEMO T3 below").parentElement!).getByText(
    "Sign-in level: below Full access. Dispatch, Grill it and hand-offs need Full access. Sign in again and choose Full access.",
  )).toBeInTheDocument();
});
