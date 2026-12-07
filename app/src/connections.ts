import { object } from "./validation.js";

// Connections, in Sources & settings (app_connectors; contracts/mcp/app_connectors.output.schema.json,
// docs/dev/connectors.md). Every connector this install knows (installed providers, built-in account adapters and
// ingest plugins) and every live connection, with its health apart from its data's age; and one change to a
// connection of an installed provider: connect, check, mode, rename, rotate (a new key) or disconnect. States, times,
// counts and names a person chose: a key goes in and never comes back out. The facade serves the list as GET
// /api/connections and one op as POST /api/connections {op, ...}: available false in demo mode, with an engine that
// doesn't list app_connectors (its connector host off, or older than it), and when the call failed. Both the server and
// the browser read the answers here.
// runtime: an agent runtime the engine reaches directly with its own sign-in (T3 Code; docs/dev/agent-sessions.md).
export type ConnectorOrigin = "installed" | "adapter" | "plugin" | "runtime";
export type ConnectionMode = "paused" | "observe" | "operate";
export type ConnectionHealthState =
  | "unchecked"
  | "ok"
  | "unauthorized"
  | "unreachable"
  | "incompatible"
  | "error"
  | "ingest-only"
  | "not-configured";
export type ActionState =
  "pending" | "applied" | "rejected" | "unknown" | "not_applied";
export type ConnectorCapability =
  | "health"
  | "resources.list"
  | "resources.read"
  | "actions"
  | "observe"
  | "steer"
  | "interrupt"
  | "launch";
export type ConnectionOp =
  | "connect"
  | "check"
  | "mode"
  | "rename"
  | "rotate"
  | "disconnect"
  | "signin"
  | "reauth"
  | "finish"
  | "projects"
  | "map";

export interface ConnectorAction {
  name: string;
  label: string;
  target: string;
  undoable: boolean;
}
export interface ConnectorResource {
  type: string;
  label: string;
  kind: "note" | "document";
}
// One connector: an installed provider carries its version, protocol, what it asks for as a key, and what it lists
// and does; a built-in adapter or a plugin carries only its name and whether rhythm.yaml turns it on. A member the
// contract lets the engine leave out stays out, so the facade's answer keeps the contract's shape.
export interface Connector {
  id: string;
  name: string;
  origin: ConnectorOrigin;
  configured: boolean;
  managedBy?: "settings";
  version?: string;
  previousVersion?: string | null;
  protocol?: number;
  protocols?: number[];
  compatible?: boolean;
  installedAt?: string | null;
  upgradedAt?: string | null;
  capabilities?: ConnectorCapability[];
  credential?: { label: string; help?: string | null };
  resources?: ConnectorResource[];
  actions?: ConnectorAction[];
}
export interface ActionOutcome {
  id: string;
  action: string;
  state: ActionState;
  code: string | null;
  at: string | null;
  settledAt: string | null;
  checkedAt: string | null;
}
// What a T3 environment's connection adds (origin runtime): its address, the server's version, the access its sign-in
// granted, the sign-in's serial and times, the installed capability matrix (each control supported or not, with the
// reason), and its T3 projects mapped to collections.
export interface RuntimeCapability {
  supported: boolean;
  reason: string | null;
}
// The sign-in's level as T3's token answer names it: read-only, full (Full access) or below-full (Supervised, Auto-accept
// edits or Auto, which the answer does not tell apart); null when it signed in before the engine recorded it.
export type RuntimeLevel = "read-only" | "below-full" | "full";
export interface RuntimeInfo {
  address: string | null;
  // Where every link to one of its sessions starts (T3's web app, /threads/, the environment, a slash), or null: an older
  // engine sends none. The Android launcher opens only those links outside itself (apps/android-launcher/README.md).
  linkPrefix: string | null;
  server: { name: string | null; version: string | null } | null;
  access: "operate" | "read-only";
  level: RuntimeLevel | null;
  signIn: number;
  revocationWarning?: string | null;
  signedInAt: string | null;
  expiresAt: string | null;
  capabilities: Record<string, RuntimeCapability>;
  projects: { id: string; collection: string | null }[];
}
// One T3 project of an environment, live, and the collection it is mapped to.
// A collection a T3 project can be mapped to: the household's collections this login reads.
export interface Collection {
  slug: string;
  name: string;
}

// A new tab, opened blank from the click itself so a popup blocker lets it through, and cut off from this page (no
// opener). Null when the browser blocked it.
export function openTab(): Window | null {
  try {
    const tab = window.open("about:blank", "_blank");
    if (tab) tab.opener = null;
    return tab;
  } catch {
    return null;
  }
}

export interface RuntimeProject {
  launchReason?: string | null;
  id: string;
  title: string;
  collection: string | null;
}
// A sign-in begun: T3's approval page, how long it lasts, and the address it sends the browser to.
export interface SignIn {
  id: string;
  url: string;
  expiresAt: string | null;
  redirect: string;
}

// One live connection: one account of one connector, whose it is, its mode, whether it has a key (never the key), its
// health (checked how and when) apart from its data (synced when, how many records, the newest reading, a failed
// listing), and its actions waiting on the provider.
export interface Connection {
  id: string;
  connector: string;
  origin: ConnectorOrigin;
  label: string;
  subject: string;
  account: string | null;
  accountLabel: string | null;
  managedBy: "rhythm" | "settings";
  mode: ConnectionMode;
  credential: "present" | "missing" | "settings";
  health: {
    state: ConnectionHealthState;
    reason: string | null;
    checkedAt: string | null;
  };
  data: {
    syncedAt: string | null;
    records: number | null;
    newestAt: string | null;
    failedAt: string | null;
    reason: string | null;
  };
  actions: { open: number; recent: ActionOutcome[] };
  createdAt: string | null;
  updatedAt: string | null;
  // A T3 connection's runtime member; null (or left out) for every other connection.
  runtime?: RuntimeInfo | null;
}
export interface ConnectionsOverview {
  engine: { version: string; build: string };
  protocols: number[];
  connectors: Connector[];
  connections: Connection[];
}
export type ConnectionAnswer =
  | {
      ok: true;
      op: Exclude<ConnectionOp, "signin" | "reauth" | "projects">;
      connection: Connection | null;
      disconnected: boolean | null;
    }
  | { ok: true; op: "signin" | "reauth"; signIn: SignIn }
  | { ok: true; op: "projects"; projects: RuntimeProject[] }
  | { ok: false; op: ConnectionOp; reason: string };
export type ConnectionsList =
  ({ available: true } & ConnectionsOverview) | { available: false };
export type ConnectionReply =
  ({ available: true } & ConnectionAnswer) | { available: false };
// One op as the browser sends it and the engine takes it: exactly that op's members, each a string.
export type ConnectionRequest =
  | {
      op: "connect";
      connector: string;
      label: string;
      subject: string;
      credential: string;
    }
  | { op: "check" | "disconnect"; connection: string }
  | { op: "mode"; connection: string; mode: ConnectionMode }
  | { op: "rename"; connection: string; label: string }
  | { op: "rotate"; connection: string; credential: string }
  | {
      op: "signin";
      connector: "t3";
      label: string;
      subject: string;
      address: string;
    }
  | { op: "reauth" | "projects"; connection: string }
  | { op: "finish"; signIn: string; returned: string }
  | { op: "map"; connection: string; project: string; collection: string };

export const origins: readonly ConnectorOrigin[] = [
  "installed",
  "adapter",
  "plugin",
  "runtime",
];
export const modes: readonly ConnectionMode[] = [
  "paused",
  "observe",
  "operate",
];
const healthStates: readonly ConnectionHealthState[] = [
  "unchecked",
  "ok",
  "unauthorized",
  "unreachable",
  "incompatible",
  "error",
  "ingest-only",
  "not-configured",
];
const actionStates: readonly ActionState[] = [
  "pending",
  "applied",
  "rejected",
  "unknown",
  "not_applied",
];
const capabilityNames: readonly ConnectorCapability[] = [
  "health",
  "resources.list",
  "resources.read",
  "actions",
  "observe",
  "steer",
  "interrupt",
  "launch",
];
export const connectionOps: readonly ConnectionOp[] = [
  "connect",
  "check",
  "mode",
  "rename",
  "rotate",
  "disconnect",
  "signin",
  "reauth",
  "finish",
  "projects",
  "map",
];
// The bounds app_connectors takes (engine/src/Core/Connectors/AppConnectors.cs, Allowed): a name 1-60 characters,
// whose it is 1-32, a key 1-4096, counted in UTF-16 units as the engine counts them.
export const labelMax = 60;
export const subjectMax = 32;
export const credentialMax = 4096;
// A T3 address, the address T3 sent the browser to, a T3 project id and a collection's slug.
export const addressMax = 500;
// The longest start of a session's link the runtime member may carry (contracts/mcp/app_connectors.output.schema.json).
const linkPrefixMax = 1000;
export const returnedMax = 4000;
export const projectMax = 200;
export const collectionMax = 80;
export const connectorPattern = /^[a-z][a-z0-9-]{1,30}$/;
const uuidPattern =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
// A person id from rhythm.yaml, or household.
const subjectPattern = /^[a-z][a-z0-9-]{0,31}$/;
const instantPattern =
  /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d{1,9})?(Z|[+-]\d\d:\d\d)$/;

const text = (v: unknown, max: number, min = 0): v is string =>
  typeof v === "string" && v.length >= min && v.length <= max;
const maybeText = (v: unknown, max: number): v is string | null =>
  v === null || text(v, max);
const instant = (v: unknown): v is string | null =>
  v === null ||
  (typeof v === "string" &&
    v.length <= 40 &&
    instantPattern.test(v) &&
    Number.isFinite(Date.parse(v)));
// A member the schema lets an answer leave out reads as null.
const maybeInstant = (v: unknown): v is string | null | undefined =>
  v === undefined || instant(v);
const whole = (v: unknown, least = 0): v is number =>
  Number.isSafeInteger(v) && (v as number) >= least;
const uuid = (v: unknown): v is string =>
  typeof v === "string" && uuidPattern.test(v);
const oneOf = <T extends string>(list: readonly T[], v: unknown): v is T =>
  typeof v === "string" && (list as readonly string[]).includes(v);
// A list whose every item reads, rebuilt; null when it isn't a list or one item doesn't read.
function every<T>(
  v: unknown,
  max: number,
  read: (item: unknown) => T | null,
): T[] | null {
  if (!Array.isArray(v) || v.length > max) return null;
  const out = v.map(read);
  return out.every((item) => item !== null) ? (out as T[]) : null;
}

function cleanAction(v: unknown): ConnectorAction | null {
  return object(v) &&
    text(v.name, 64, 1) &&
    text(v.label, 200, 1) &&
    text(v.target, 40, 1) &&
    typeof v.undoable === "boolean"
    ? { name: v.name, label: v.label, target: v.target, undoable: v.undoable }
    : null;
}
function cleanResource(v: unknown): ConnectorResource | null {
  return object(v) &&
    text(v.type, 40, 1) &&
    text(v.label, 200, 1) &&
    (v.kind === "note" || v.kind === "document")
    ? { type: v.type, label: v.label, kind: v.kind }
    : null;
}

// One connector rebuilt from the contract's fields alone, or null: an origin, a capability or a kind the contract
// doesn't name, or a field of the wrong kind, and it isn't shown.
export function cleanConnector(v: unknown): Connector | null {
  if (
    !object(v) ||
    typeof v.id !== "string" ||
    !connectorPattern.test(v.id) ||
    !text(v.name, 60, 1) ||
    !oneOf(origins, v.origin) ||
    typeof v.configured !== "boolean" ||
    !(v.managedBy === undefined || v.managedBy === "settings") ||
    !(v.version === undefined || text(v.version, 64, 1)) ||
    !(v.previousVersion === undefined || maybeText(v.previousVersion, 64)) ||
    !(v.protocol === undefined || whole(v.protocol, 1)) ||
    !(v.compatible === undefined || typeof v.compatible === "boolean") ||
    !maybeInstant(v.installedAt) ||
    !maybeInstant(v.upgradedAt)
  )
    return null;
  const protocols =
    v.protocols === undefined
      ? undefined
      : every(v.protocols, 20, (p) => (whole(p, 1) ? p : null));
  const capabilities =
    v.capabilities === undefined
      ? undefined
      : every(v.capabilities, 8, (c) => (oneOf(capabilityNames, c) ? c : null));
  const resources =
    v.resources === undefined ? undefined : every(v.resources, 50, cleanResource);
  const actions =
    v.actions === undefined ? undefined : every(v.actions, 50, cleanAction);
  let credential: Connector["credential"];
  if (v.credential !== undefined) {
    const c = v.credential;
    if (!object(c) || !text(c.label, 60) || !(c.help === undefined || maybeText(c.help, 300)))
      return null;
    credential = {
      label: c.label,
      ...(c.help === undefined ? {} : { help: c.help as string | null }),
    };
  }
  if (protocols === null || capabilities === null || resources === null || actions === null)
    return null;
  // Each member the engine sent, and none it left out.
  const given = <T,>(name: string, value: T) =>
    value === undefined ? {} : { [name]: value };
  return {
    id: v.id,
    name: v.name,
    origin: v.origin,
    configured: v.configured,
    ...given("managedBy", v.managedBy),
    ...given("version", v.version),
    ...given("previousVersion", v.previousVersion),
    ...given("protocol", v.protocol),
    ...given("protocols", protocols),
    ...given("compatible", v.compatible),
    ...given("installedAt", v.installedAt),
    ...given("upgradedAt", v.upgradedAt),
    ...given("capabilities", capabilities),
    ...given("credential", credential),
    ...given("resources", resources),
    ...given("actions", actions),
  } as Connector;
}

function cleanOutcome(v: unknown): ActionOutcome | null {
  return object(v) &&
    uuid(v.id) &&
    text(v.action, 64, 1) &&
    oneOf(actionStates, v.state) &&
    maybeText(v.code, 100) &&
    instant(v.at) &&
    instant(v.settledAt) &&
    instant(v.checkedAt)
    ? {
        id: v.id.toLowerCase(),
        action: v.action,
        state: v.state,
        code: v.code,
        at: v.at,
        settledAt: v.settledAt,
        checkedAt: v.checkedAt,
      }
    : null;
}

// A T3 connection's runtime member rebuilt, or null when it doesn't read.
function cleanRuntime(v: unknown): RuntimeInfo | null {
  if (
    !object(v) ||
    !maybeText(v.address, addressMax) ||
    !maybeText(v.linkPrefix ?? null, linkPrefixMax) ||
    (v.access !== "operate" && v.access !== "read-only") ||
    // An older engine sends no level: not known.
    !(v.level === undefined || v.level === null || v.level === "read-only" || v.level === "below-full" || v.level === "full") ||
    !whole(v.signIn, 1) ||
    !maybeText(v.revocationWarning ?? null, 300) ||
    !maybeInstant(v.signedInAt) ||
    !maybeInstant(v.expiresAt) ||
    !object(v.capabilities)
  )
    return null;
  const server = v.server;
  if (
    !(server === null || server === undefined ||
      (object(server) && maybeText(server.name ?? null, 80) && maybeText(server.version ?? null, 40)))
  )
    return null;
  const capabilities: Record<string, RuntimeCapability> = {};
  for (const [name, c] of Object.entries(v.capabilities).slice(0, 12)) {
    if (!/^[a-z]{1,20}$/.test(name) || !object(c) || typeof c.supported !== "boolean" || !maybeText(c.reason ?? null, 300))
      return null;
    capabilities[name] = { supported: c.supported, reason: (c.reason as string | null | undefined) ?? null };
  }
  const projects = every(v.projects, 20, (p) =>
    object(p) && text(p.id, projectMax, 1) && maybeText(p.collection ?? null, collectionMax)
      ? { id: p.id, collection: (p.collection as string | null | undefined) ?? null }
      : null,
  );
  if (!projects) return null;
  return {
    address: v.address,
    // Kept only as a link can start: https, its path ending at the environment's slash.
    linkPrefix: typeof v.linkPrefix === "string" && /^https:\/\/[^/?#@\\\s]+(?:\/[^/?#\s]+)*\/threads\/[^/?#\s]+\/$/.test(v.linkPrefix)
      ? v.linkPrefix
      : null,
    server: object(server)
      ? { name: (server.name as string | null | undefined) ?? null, version: (server.version as string | null | undefined) ?? null }
      : null,
    access: v.access,
    level: (v.level as RuntimeLevel | null | undefined) ?? null,
    signIn: v.signIn,
    ...(typeof v.revocationWarning === "string" ? { revocationWarning: v.revocationWarning } : {}),
    signedInAt: (v.signedInAt as string | null | undefined) ?? null,
    expiresAt: (v.expiresAt as string | null | undefined) ?? null,
    capabilities,
    projects,
  };
}

// One connection rebuilt from the contract's fields alone, or null: a state, a mode or an origin the contract
// doesn't name, a missing member, or a field of the wrong kind, and it isn't shown.
export function cleanConnection(v: unknown): Connection | null {
  if (
    !object(v) ||
    !uuid(v.id) ||
    typeof v.connector !== "string" ||
    !connectorPattern.test(v.connector) ||
    !oneOf(origins, v.origin) ||
    !text(v.label, 60, 1) ||
    typeof v.subject !== "string" ||
    !subjectPattern.test(v.subject) ||
    !maybeText(v.account, 500) ||
    !maybeText(v.accountLabel, 200) ||
    (v.managedBy !== "rhythm" && v.managedBy !== "settings") ||
    !oneOf(modes, v.mode) ||
    (v.credential !== "present" &&
      v.credential !== "missing" &&
      v.credential !== "settings") ||
    !instant(v.createdAt) ||
    !instant(v.updatedAt)
  )
    return null;
  const h = v.health,
    d = v.data,
    a = v.actions;
  if (
    !object(h) ||
    !oneOf(healthStates, h.state) ||
    !maybeText(h.reason, 300) ||
    !instant(h.checkedAt) ||
    !object(d) ||
    !instant(d.syncedAt) ||
    !(d.records === null || whole(d.records)) ||
    !instant(d.newestAt) ||
    !instant(d.failedAt) ||
    !maybeText(d.reason, 300) ||
    !object(a) ||
    !whole(a.open)
  )
    return null;
  const recent = every(a.recent, 5, cleanOutcome);
  if (!recent) return null;
  const runtime =
    v.runtime === undefined || v.runtime === null ? null : cleanRuntime(v.runtime);
  if (v.origin === "runtime" && runtime === null) return null;
  return {
    id: v.id.toLowerCase(),
    connector: v.connector,
    origin: v.origin,
    label: v.label,
    subject: v.subject,
    account: v.account,
    accountLabel: v.accountLabel,
    managedBy: v.managedBy,
    mode: v.mode,
    credential: v.credential,
    health: { state: h.state, reason: h.reason, checkedAt: h.checkedAt },
    data: {
      syncedAt: d.syncedAt,
      records: d.records as number | null,
      newestAt: d.newestAt,
      failedAt: d.failedAt,
      reason: d.reason,
    },
    actions: { open: a.open, recent },
    createdAt: v.createdAt,
    updatedAt: v.updatedAt,
    ...(v.runtime === undefined ? {} : { runtime }),
  };
}

// The engine's list: the engine's version and build, the protocols it speaks, and every connector and connection it
// can be read; a connector or connection the app can't read is left out (at most 200 and 500 are kept). Null when the
// answer is not a list at all.
export function cleanOverview(value: unknown): ConnectionsOverview | null {
  if (
    !object(value) ||
    !object(value.engine) ||
    typeof value.engine.version !== "string" ||
    !/^\d+\.\d+\.\d+$/.test(value.engine.version) ||
    typeof value.engine.build !== "string" ||
    !/^[0-9a-f]{12}$/.test(value.engine.build) ||
    !Array.isArray(value.connectors) ||
    !Array.isArray(value.connections)
  )
    return null;
  const protocols = every(value.protocols, 20, (p) => (whole(p, 1) ? p : null));
  if (!protocols?.length) return null;
  return {
    engine: { version: value.engine.version, build: value.engine.build },
    protocols,
    connectors: value.connectors
      .slice(0, 200)
      .map(cleanConnector)
      .filter((c): c is Connector => c !== null),
    connections: value.connections
      .slice(0, 500)
      .map(cleanConnection)
      .filter((c): c is Connection => c !== null),
  };
}

// The engine's answer to one op, or null: {ok: true, op, connection, disconnected}, a sign-in's approval page
// ({ok: true, op, signIn}), a T3 environment's projects ({ok: true, op, projects}) or {ok: false, op, reason}.
export function cleanAnswer(value: unknown): ConnectionAnswer | null {
  if (!object(value) || !oneOf(connectionOps, value.op)) return null;
  if (value.ok === false)
    return text(value.reason, 300, 1)
      ? { ok: false, op: value.op, reason: value.reason }
      : null;
  if (value.ok === true && (value.op === "signin" || value.op === "reauth")) {
    const si = value.signIn;
    if (
      !object(si) ||
      !uuid(si.id) ||
      !text(si.url, 12000, 1) ||
      !/^https:\/\/|^http:\/\/(localhost|127\.0\.0\.1)(:|\/)/.test(si.url) ||
      !maybeInstant(si.expiresAt) ||
      !text(si.redirect, 400, 1)
    )
      return null;
    return {
      ok: true,
      op: value.op,
      signIn: { id: si.id.toLowerCase(), url: si.url, expiresAt: (si.expiresAt as string | null | undefined) ?? null, redirect: si.redirect },
    };
  }
  if (value.ok === true && value.op === "projects") {
    const projects = every(value.projects, 200, (p) =>
      object(p) && text(p.id, projectMax, 1) && text(p.title, 120, 1) && maybeText(p.collection ?? null, collectionMax) && maybeText(p.launchReason ?? null, 300)
        ? { id: p.id, title: p.title, collection: (p.collection as string | null | undefined) ?? null, ...(typeof p.launchReason === "string" ? { launchReason: p.launchReason } : {}) }
        : null,
    );
    return projects ? { ok: true, op: "projects", projects } : null;
  }
  if (
    value.ok !== true ||
    !(
      value.disconnected === undefined ||
      value.disconnected === null ||
      typeof value.disconnected === "boolean"
    )
  )
    return null;
  const connection =
    value.connection === null ? null : cleanConnection(value.connection);
  if (connection === null && value.connection !== null) return null;
  return {
    ok: true,
    op: value.op as Exclude<ConnectionOp, "signin" | "reauth" | "projects">,
    connection,
    disconnected: (value.disconnected as boolean | null | undefined) ?? null,
  };
}

// The facade's answers as the browser reads them; anything else is "unavailable".
export function cleanConnectionsList(value: unknown): ConnectionsList {
  const overview =
    object(value) && value.available === true ? cleanOverview(value) : null;
  return overview ? { available: true, ...overview } : { available: false };
}
export function cleanConnectionReply(value: unknown): ConnectionReply {
  const answer =
    object(value) && value.available === true ? cleanAnswer(value) : null;
  return answer ? { available: true, ...answer } : { available: false };
}

// Exactly the members each op takes, as app_connectors' own check does (AppConnectors.Allowed): every member a
// string, a connection a UUID, a connector an id, a mode one of the three, a name, whose it is and a key within their
// bounds. The list is GET's, so no op here lists. Null for anything else, which never reaches the engine.
const members: Record<ConnectionOp, readonly string[]> = {
  connect: ["op", "connector", "label", "subject", "credential"],
  check: ["op", "connection"],
  disconnect: ["op", "connection"],
  mode: ["op", "connection", "mode"],
  rename: ["op", "connection", "label"],
  rotate: ["op", "connection", "credential"],
  signin: ["op", "connector", "label", "subject", "address"],
  reauth: ["op", "connection"],
  projects: ["op", "connection"],
  finish: ["op", "signIn", "returned"],
  map: ["op", "connection", "project", "collection"],
};
export function connectionRequest(value: unknown): ConnectionRequest | null {
  if (!object(value) || !oneOf(connectionOps, value.op)) return null;
  const wanted = members[value.op];
  const keys = Object.keys(value);
  if (
    keys.length !== wanted.length ||
    !wanted.every((m) => Object.hasOwn(value, m) && typeof value[m] === "string")
  )
    return null;
  const v = value as Record<string, string>;
  const fits = (name: string, max: number) =>
    !(name in v) || (v[name].length > 0 && v[name].length <= max);
  if (
    ("connection" in v && !uuidPattern.test(v.connection)) ||
    ("signIn" in v && !uuidPattern.test(v.signIn)) ||
    ("connector" in v && !connectorPattern.test(v.connector)) ||
    (v.op === "signin" && v.connector !== "t3") ||
    ("mode" in v && !oneOf(modes, v.mode)) ||
    !fits("label", labelMax) ||
    !fits("subject", subjectMax) ||
    !fits("credential", credentialMax) ||
    !fits("address", addressMax) ||
    !fits("returned", returnedMax) ||
    !fits("project", projectMax) ||
    ("collection" in v && v.collection.length > collectionMax)
  )
    return null;
  return Object.fromEntries(
    wanted.map((m) => [m, v[m]]),
  ) as ConnectionRequest;
}

// A connection's mode in words: off, on (health, listing and reading), or on with the provider's actions allowed.
export const modeWords: Record<ConnectionMode, string> = {
  paused: "Paused",
  observe: "On",
  operate: "On, actions allowed",
};
// A connection's health in words. One that only writes in can't be checked from here at all.
export const healthWords: Record<ConnectionHealthState, string> = {
  unchecked: "Not checked yet",
  ok: "OK",
  unauthorized: "Not authorized",
  unreachable: "Unreachable",
  incompatible: "Incompatible",
  error: "Error",
  "ingest-only": "Writes in only: Rhythm can’t check it",
  "not-configured": "Not configured",
};

// The health line: its state, when it was checked and why, apart from the data's age.
export function healthLine(
  health: Connection["health"],
  stamp: (iso: string) => string,
) {
  const words = healthWords[health.state];
  if (health.state === "ingest-only") return `Health: ${words}.`;
  const checked =
    health.checkedAt && health.state !== "not-configured"
      ? `, checked ${stamp(health.checkedAt)}`
      : "";
  return `Health: ${words}${checked}.${health.reason ? ` ${health.reason}` : ""}`;
}

const count = (n: number, one: string, many: string) =>
  `${n.toLocaleString("en-US")} ${n === 1 ? one : many}`;

// The data line: when it last synced and how many records it holds, the newest reading, and a failed listing, apart
// from its health. "No data yet" before anything came in.
export function dataLine(
  data: Connection["data"],
  stamp: (iso: string) => string,
) {
  const parts: string[] = [];
  if (data.syncedAt)
    parts.push(
      `Last synced ${stamp(data.syncedAt)}${data.records === null ? "" : ` · ${count(data.records, "record", "records")}`}`,
    );
  else if (data.records !== null && data.records > 0)
    parts.push(count(data.records, "record", "records"));
  else parts.push("No data yet");
  if (data.newestAt) parts.push(`newest reading ${stamp(data.newestAt)}`);
  if (data.failedAt) parts.push(`last listing failed ${stamp(data.failedAt)}`);
  return `Data: ${parts.join(" · ")}.`;
}

// Changes a dashboard asked the provider for whose outcome isn't settled yet.
export const awaitingLine = (open: number) =>
  open > 0
    ? `${count(open, "change", "changes")} awaiting confirmation.`
    : null;

// Whose a connection is, as people know it.
export const whoseName = (
  subject: string,
  personName: (id: string) => string,
) => (subject === "household" ? "Household" : personName(subject));

// How to turn on a connector rhythm.yaml doesn't turn on yet: a built-in adapter with its connect command
// (cli/README.md), a plugin with its own entry in rhythm.yaml (docs/configuration.md, plugins.<name>), since connect
// takes adapters only.
export const turnOn = (c: Pick<Connector, "id" | "origin">) =>
  c.origin === "plugin"
    ? { command: `plugins.${c.id}.enabled: true`, where: "in rhythm.yaml" }
    : { command: `./rhythm connect ${c.id}`, where: null };

// The connectors to show apart: installed providers (each with its version and a way to connect an account), and the
// built-in adapters and plugins rhythm.yaml doesn't turn on that have no connection yet.
export function arranged(overview: ConnectionsOverview) {
  const connected = new Set(overview.connections.map((c) => c.connector));
  return {
    providers: overview.connectors.filter((c) => c.origin === "installed"),
    off: overview.connectors.filter(
      (c) => c.origin !== "installed" && !c.configured && !connected.has(c.id),
    ),
  };
}
// The connector a connection belongs to, when the list names it.
export const connectorOf = (overview: ConnectionsOverview, c: Connection) =>
  overview.connectors.find((k) => k.id === c.connector) ?? null;
// Whether a connection's provider lists actions a dashboard may ask for.
export const hasActions = (k: Connector | null) =>
  !!k && !!k.actions?.length && !!k.capabilities?.includes("actions");
// Whether a connection may be allowed to act: an installed provider's with actions, or a T3 environment's whose
// sign-in granted more than reading.
export const canOperate = (c: Connection, k: Connector | null) =>
  c.origin === "runtime" ? c.runtime?.access === "operate" : hasActions(k);
// A T3 connection's lines: its server and access, its sign-in's times, and the controls this install supports.
// The sign-in's level in T3's own words, and what a level below Full access holds.
export const fullAccessNeeded = "Dispatch, Grill it and hand-offs need Full access. Sign in again and choose Full access.";
export function levelLine(level: RuntimeLevel | null): string {
  if (level === "full") return "Sign-in level: Full access.";
  if (level === "read-only") return "Sign-in level: Read only.";
  if (level === "below-full") return `Sign-in level: below Full access. ${fullAccessNeeded}`;
  return "Sign-in level: not known until it signs in again.";
}

export function runtimeLines(r: RuntimeInfo, stamp: (iso: string) => string) {
  const signed = [
    r.server?.version ? `T3 ${r.server.version}` : "T3 version unknown",
    r.access === "operate" ? "sign-in may act" : "sign-in is read only",
    r.signedInAt ? `signed in ${stamp(r.signedInAt)}` : null,
    r.expiresAt ? `sign-in ends ${stamp(r.expiresAt)}` : null,
  ].filter(Boolean);
  const controls = Object.entries(r.capabilities)
    .map(([name, c]) => (c.supported ? name : `${name} unavailable (${c.reason ?? "unknown"})`));
  const mapped = r.projects.filter((p) => p.collection);
  return {
    signIn: `${signed.join(" · ")}.`,
    level: levelLine(r.level),
    controls: `Controls: ${controls.join("; ")}.`,
    projects: mapped.length
      ? `Mapped: ${mapped.map((p) => `${p.id} → ${p.collection}`).join(", ")}.`
      : "No T3 project is mapped yet, so no session is shown.",
  };
}
