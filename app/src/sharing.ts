import { object } from "./validation.js";

// Dashboard sharing (docs/dev/sharing.md): a household shares one dashboard, read only unless a person turns on its
// guests' changes, with people outside it, who open it at the share address after Cloudflare Access signs them in. The app's own part is the engine tool
// app_sharing, reached only through the app's server (server/sharing.ts): its ops' arguments, checked here strictly
// before anything is sent, and its answers, rebuilt here from the contract's fields alone. Both the server and the
// browser use this file. The words for a share (its row in Settings, its people, its history, what it shows, the
// invite) are here too, so the reader's Share sheet and Settings say the same things.

export const maxEmails = 20;
export const fromMax = 60;
// The longest end any install allows (sharing.maxDays is 1-365); the engine holds a share to its own maxDays.
export const longestDays = 365;
const emailMax = 254;
const reasonMax = 500;
const titleMax = 200;

const uuidPattern =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const uuid = (v: unknown): v is string =>
  typeof v === "string" && uuidPattern.test(v);
const text = (v: unknown, max: number, min = 0): v is string =>
  typeof v === "string" && v.length >= min && v.length <= max;
// A file's or tab's title from the map, as long as Drive lets it be: cut to fit `max` UTF-16 units with "…", never
// splitting a character, never refused (one long title must never cost a share or the whole list). Null when it isn't
// text at all.
export const fit = (v: unknown, max = titleMax): string | null => {
  if (typeof v !== "string") return null;
  if (v.length <= max) return v;
  let end = max - 1;
  const last = v.charCodeAt(end - 1);
  if (last >= 0xd800 && last <= 0xdbff) end--;
  return v.slice(0, end) + "…";
};
const titleOrNull = (v: unknown) => v === null || typeof v === "string";
const time = (v: unknown): v is string =>
  text(v, 40, 1) && Number.isFinite(Date.parse(v));
const whole = (v: unknown, min: number, max: number): v is number =>
  Number.isInteger(v) && (v as number) >= min && (v as number) <= max;
// An email address as a person types one: something, an @, a domain with a dot, no spaces. The engine decides the
// rest and says so in its own words.
const emailPattern = /^[^\s@<>()",;:\\]+@[^\s@<>()",;:\\]+\.[^\s@<>()",;:\\]+$/;
export const emailValid = (v: unknown): v is string =>
  text(v, emailMax, 3) && emailPattern.test(v);
// A name for "From": 1-60 characters with no control characters or line breaks.
const nameValid = (v: unknown): v is string =>
  text(v, fromMax, 1) &&
  v.trim().length > 0 &&
  ![...v].some((c) => c.charCodeAt(0) < 32 || c.charCodeAt(0) === 127);

// ── What the browser may ask for ─────────────────────────────────────────────────────────────────────────────────

export type ShareEnd = { days: number } | { ends: string };
export type SharingRequest =
  | ({ op: "make"; dashboard: string; version: number; emails: string[]; from: string } & ShareEnd)
  | { op: "add"; share: string; emails: string[] }
  | { op: "remove"; share: string; person: string }
  | { op: "end"; share: string }
  | ({ op: "change_end"; share: string } & ShareEnd)
  | { op: "confirm" | "keep"; share: string; version: number }
  | { op: "changes"; share: string; version: number; on: boolean }
  // A page of a share's history, newest first: before the entry a cursor names (the last page's next), and one
  // person's entries alone (email).
  | { op: "history"; share: string; before?: number; email?: string }
  | { op: "notes"; since?: string }
  | { op: "list"; dashboard?: string }
  | {
      op: "snapshot";
      dashboard: string;
      version: number;
      format: SnapshotFileFormat;
      width: SnapshotFileWidth;
    };
export type SharingOp = SharingRequest["op"];
// A still snapshot saved (SnapshotSheet.tsx): its share's history notes its format and width, never the image.
export type SnapshotFileFormat = "png" | "pdf";
export type SnapshotFileWidth = "phone" | "desktop";
const snapshotFormats: readonly unknown[] = ["png", "pdf"];
const snapshotWidths: readonly unknown[] = ["phone", "desktop"];

// Each op's members, required then optional. make and change_end take exactly one of days and ends; make names the
// version the Share sheet showed, which is exactly what guests will read (every newer one waits for Confirm).
const members: Record<SharingOp, [string[], string[]]> = {
  make: [["op", "dashboard", "version", "emails", "from"], ["days", "ends"]],
  add: [["op", "share", "emails"], []],
  remove: [["op", "share", "person"], []],
  end: [["op", "share"], []],
  change_end: [["op", "share"], ["days", "ends"]],
  confirm: [["op", "share", "version"], []],
  keep: [["op", "share", "version"], []],
  // Guest changes on or off, for the version guests read (the one Settings shows).
  changes: [["op", "share", "version", "on"], []],
  history: [["op", "share"], ["before", "email"]],
  notes: [["op"], ["since"]],
  list: [["op"], ["dashboard"]],
  snapshot: [["op", "dashboard", "version", "format", "width"], []],
};
export const sharingOps = Object.keys(members) as SharingOp[];
// The ops that only read, so a second try after a lost answer changes nothing (server/engine.ts).
export const sharingReads: readonly string[] = ["status", "list", "history", "notes"];

const emailsValid = (v: unknown): v is string[] =>
  Array.isArray(v) &&
  v.length >= 1 &&
  v.length <= maxEmails &&
  v.every(emailValid);

// One request from the browser, exactly as the contract takes it, or null: an unknown op or member, a missing one, a
// uuid that isn't one, 0 or over 20 emails, a name out of 1-60 characters, days out of 1-365, an end that isn't a time.
// Anything null is refused before it reaches the engine.
export function sharingRequest(value: unknown): SharingRequest | null {
  if (!object(value) || typeof value.op !== "string" || !Object.hasOwn(members, value.op))
    return null;
  const op = value.op as SharingOp;
  const [required, optional] = members[op];
  const keys = Object.keys(value);
  if (
    !required.every((m) => Object.hasOwn(value, m)) ||
    keys.some((k) => !required.includes(k) && !optional.includes(k))
  )
    return null;
  const v = value;
  if (
    ("dashboard" in v && !uuid(v.dashboard)) ||
    ("share" in v && !uuid(v.share)) ||
    ("person" in v && !uuid(v.person)) ||
    ("emails" in v && !emailsValid(v.emails)) ||
    ("from" in v && !nameValid(v.from)) ||
    ("days" in v && !whole(v.days, 1, longestDays)) ||
    ("ends" in v && !time(v.ends)) ||
    ("since" in v && !time(v.since)) ||
    ("version" in v && !whole(v.version, 1, 1_000_000)) ||
    ("format" in v && !snapshotFormats.includes(v.format)) ||
    ("width" in v && !snapshotWidths.includes(v.width)) ||
    ("on" in v && typeof v.on !== "boolean") ||
    ("before" in v && !whole(v.before, 1, Number.MAX_SAFE_INTEGER)) ||
    ("email" in v && !emailValid(v.email))
  )
    return null;
  // An end is days or a date, never both and never neither.
  if ((op === "make" || op === "change_end") && ("days" in v) === ("ends" in v))
    return null;
  return Object.fromEntries(keys.map((k) => [k, v[k]])) as SharingRequest;
}

// ── What the engine answers ──────────────────────────────────────────────────────────────────────────────────────

export interface SharePerson {
  id: string;
  email: string;
  addedAt: string;
  removedAt: string | null;
  firstOpenedAt: string | null;
  lastOpenedAt: string | null;
}
export interface ShareAddedFeed {
  name: string;
  kind: string;
  star: string | null;
  title: string | null;
}
// The newest version, held from guests until a person confirms it, and what it changes from the approved one.
export interface ShareWaiting {
  version: number;
  changes: {
    page: boolean;
    title: boolean;
    controls: boolean;
    feeds: ShareAddedFeed[];
    stars: { graphId: string; title: string }[];
  };
}
export type ShareState = "live" | "waiting" | "ended";
// Guest changes (docs/dev/sharing.md): whether the share's guests may make the declared writes of the version they
// read (on), the version a person turned that on for, those writes, why guests can never make them (problem: a page
// with agent work's or a connected account's writes, or dispatch's board), and whether the dashboard's Allow edits
// covers them, which they need too.
export interface ShareWrite {
  name: string;
  kind: string;
  log: string | null;
  star: string | null;
  title: string | null;
}
// A guest's Sheet or Doc change of the last 30 days that isn't settled: still being made (pending), or sent to its file
// with no answer, or still pending past the engine's own deadline (unknown). Who asked, the write, its file and when.
export interface ShareUnsettled {
  email: string;
  name: string;
  kind: string;
  file: string | null;
  askedAt: string;
  outcome: "pending" | "unknown";
}
export interface ShareChanges {
  on: boolean;
  forVersion: number | null;
  writes: ShareWrite[];
  problem: string | null;
  editsAllowed: boolean;
  // The newest 20, and how many in all.
  unsettled: ShareUnsettled[];
  unsettledCount: number;
}
export interface Share {
  id: string;
  dashboard: string | null;
  title: string;
  from: string;
  link: string;
  createdAt: string;
  endsAt: string;
  endedAt: string | null;
  state: ShareState;
  approvedVersion: number;
  servedVersion: number;
  newestVersion: number | null;
  waiting: ShareWaiting | null;
  people: SharePerson[];
  // Null from an engine that doesn't say (one before guest changes).
  changes: ShareChanges | null;
}
export interface SharingStatus {
  address: string;
  days: number;
  maxDays: number;
  allowList: {
    state: "off" | "ok" | "failing";
    checkedAt: string | null;
    reason: string | null;
  };
}
export const historyEvents = [
  "made",
  "person_added",
  "person_removed",
  "first_opened",
  "opened",
  "end_changed",
  "version_held",
  "version_confirmed",
  "version_kept",
  "snapshot_made",
  "ended",
  "changes_on",
  "changes_off",
  "change_begun",
  "changed",
  "change_undone",
] as const;
export type HistoryEvent = (typeof historyEvents)[number];
export interface ShareHistoryEntry {
  at: string;
  event: HistoryEvent;
  detail: {
    email?: string;
    version?: number;
    endsAt?: string;
    why?: "dashboard deleted" | "ended" | "expired" | "restore" | "made private";
    by?: string;
    // A snapshot saved: the title it showed, its format and its width.
    title?: string;
    format?: SnapshotFileFormat;
    width?: SnapshotFileWidth;
    // A guest's change (changed, change_undone): the write's name, kind and summary, and its id, for Undo; one begun
    // (change_begun, a Sheet or Doc change named before Google is asked): the write's name and kind, and its file.
    name?: string;
    kind?: string;
    summary?: string;
    write?: string;
    file?: string;
  };
  // As it stands now: a begun change's outcome, and whether a guest's change was undone since.
  outcome?: "made" | "refused" | "pending" | "unknown";
  undone?: boolean;
}
export interface ShareNote {
  at: string;
  share: string;
  title: string;
  email: string;
}

const httpsLink = (v: unknown): v is string => {
  if (!text(v, 2000, 1)) return false;
  try {
    return new URL(v).protocol === "https:";
  } catch {
    return false;
  }
};
const orNull = <T>(v: unknown, check: (v: unknown) => v is T): v is T | null =>
  v === null || check(v);
const word = (v: unknown, max: number): v is string => text(v, max, 1);

function cleanPerson(v: unknown): SharePerson | null {
  if (
    !object(v) ||
    !uuid(v.id) ||
    !text(v.email, emailMax, 1) ||
    !time(v.addedAt) ||
    !orNull(v.removedAt, time) ||
    !orNull(v.firstOpenedAt, time) ||
    !orNull(v.lastOpenedAt, time)
  )
    return null;
  return {
    id: v.id,
    email: v.email,
    addedAt: v.addedAt,
    removedAt: v.removedAt,
    firstOpenedAt: v.firstOpenedAt,
    lastOpenedAt: v.lastOpenedAt,
  };
}

// A declared write's name, as a page declares it, and its kind (one a guest may make or not: the engine says which).
const writeName = (v: unknown): v is string => typeof v === "string" && /^[a-z][A-Za-z0-9_]{0,39}$/.test(v);
const writeKind = (v: unknown): v is string => typeof v === "string" && /^[a-z]{1,20}$/.test(v);

function cleanChanges(v: unknown): ShareChanges | null | undefined {
  // An engine before guest changes says nothing (null once the app's server has rebuilt it): none.
  if (v === undefined || v === null) return null;
  if (
    !object(v) ||
    typeof v.on !== "boolean" ||
    !orNull(v.forVersion, (n): n is number => whole(n, 1, 1_000_000)) ||
    !Array.isArray(v.writes) ||
    v.writes.length > 50 ||
    !orNull(v.problem, (p): p is string => text(p, reasonMax, 1)) ||
    typeof v.editsAllowed !== "boolean"
  )
    return undefined;
  const writes: ShareWrite[] = [];
  for (const w of v.writes) {
    if (
      !object(w) ||
      !writeName(w.name) ||
      !writeKind(w.kind) ||
      !orNull(w.log, (s): s is string => word(s, 40)) ||
      !orNull(w.star, (s): s is string => word(s, 2000)) ||
      !titleOrNull(w.title)
    )
      return undefined;
    writes.push({ name: w.name, kind: w.kind, log: w.log, star: w.star, title: fit(w.title) });
  }
  // An engine before unsettled changes were named says nothing of them: none.
  const unsettledIn = v.unsettled ?? [];
  const count = v.unsettledCount ?? 0;
  if (!Array.isArray(unsettledIn) || unsettledIn.length > 20 || !whole(count, 0, 1_000_000)) return undefined;
  const unsettled: ShareUnsettled[] = [];
  for (const u of unsettledIn) {
    if (
      !object(u) ||
      !text(u.email, emailMax, 1) ||
      !writeName(u.name) ||
      !writeKind(u.kind) ||
      !titleOrNull(u.file) ||
      !time(u.askedAt) ||
      (u.outcome !== "pending" && u.outcome !== "unknown")
    )
      return undefined;
    unsettled.push({ email: u.email, name: u.name, kind: u.kind, file: fit(u.file), askedAt: u.askedAt, outcome: u.outcome });
  }
  return {
    on: v.on,
    forVersion: v.forVersion,
    writes,
    problem: v.problem,
    editsAllowed: v.editsAllowed,
    unsettled,
    unsettledCount: Math.max(count, unsettled.length),
  };
}

function cleanWaiting(v: unknown): ShareWaiting | null | undefined {
  // None held: null (an answer that leaves it out holds none either).
  if (v === null || v === undefined) return null;
  if (!object(v) || !whole(v.version, 1, 1_000_000) || !object(v.changes)) return undefined;
  const { page, title, controls, feeds, stars } = v.changes;
  if (typeof page !== "boolean" || typeof title !== "boolean" || typeof controls !== "boolean") return undefined;
  if (!Array.isArray(feeds) || feeds.length > 100 || !Array.isArray(stars) || stars.length > 100)
    return undefined;
  const cleanFeeds: ShareAddedFeed[] = [];
  for (const f of feeds) {
    if (
      !object(f) ||
      !word(f.name, 40) ||
      !word(f.kind, 40) ||
      !orNull(f.star, (s): s is string => word(s, 2000)) ||
      !titleOrNull(f.title)
    )
      return undefined;
    cleanFeeds.push({ name: f.name, kind: f.kind, star: f.star, title: fit(f.title) });
  }
  const cleanStars: ShareWaiting["changes"]["stars"] = [];
  for (const s of stars) {
    if (!object(s) || !word(s.graphId, 2000) || typeof s.title !== "string") return undefined;
    cleanStars.push({ graphId: s.graphId, title: fit(s.title) ?? "" });
  }
  return { version: v.version, changes: { page, title, controls, feeds: cleanFeeds, stars: cleanStars } };
}

// One share as the contract gives it, or null.
export function cleanShare(v: unknown): Share | null {
  if (
    !object(v) ||
    !uuid(v.id) ||
    !orNull(v.dashboard, uuid) ||
    !text(v.title, titleMax) ||
    !text(v.from, fromMax) ||
    !httpsLink(v.link) ||
    !time(v.createdAt) ||
    !time(v.endsAt) ||
    !orNull(v.endedAt, time) ||
    (v.state !== "live" && v.state !== "waiting" && v.state !== "ended") ||
    !whole(v.approvedVersion, 1, 1_000_000) ||
    !whole(v.servedVersion, 1, 1_000_000) ||
    !orNull(v.newestVersion, (n): n is number => whole(n, 1, 1_000_000)) ||
    !Array.isArray(v.people) ||
    v.people.length > 200
  )
    return null;
  const waiting = cleanWaiting(v.waiting);
  if (waiting === undefined) return null;
  const changes = cleanChanges(v.changes);
  if (changes === undefined) return null;
  const people: SharePerson[] = [];
  for (const p of v.people) {
    const person = cleanPerson(p);
    if (!person) return null;
    people.push(person);
  }
  return {
    id: v.id,
    dashboard: v.dashboard,
    title: v.title,
    from: v.from,
    link: v.link,
    createdAt: v.createdAt,
    endsAt: v.endsAt,
    endedAt: v.endedAt,
    state: v.state,
    approvedVersion: v.approvedVersion,
    servedVersion: v.servedVersion,
    newestVersion: v.newestVersion,
    waiting,
    people,
    changes,
  };
}

// Every share the list holds, each cleaned on its own: one that isn't in the contract's shape is left out and counted
// (unreadable), never failing the list, so the owner can still end, change and remove people on every other share.
// Null only when the list itself isn't one.
export function cleanShares(v: unknown): { shares: Share[]; unreadable: number } | null {
  if (!Array.isArray(v) || v.length > 500) return null;
  const shares: Share[] = [];
  let unreadable = 0;
  for (const s of v) {
    const share = cleanShare(s);
    if (share) shares.push(share);
    else unreadable++;
  }
  return { shares, unreadable };
}

export function cleanStatus(v: unknown): SharingStatus | null {
  if (
    !object(v) ||
    v.ok !== true ||
    !httpsLink(v.address) ||
    !whole(v.days, 1, longestDays) ||
    !whole(v.maxDays, 1, longestDays) ||
    !object(v.allowList)
  )
    return null;
  const a = v.allowList;
  if (
    (a.state !== "off" && a.state !== "ok" && a.state !== "failing") ||
    !orNull(a.checkedAt, time) ||
    !orNull(a.reason, (r): r is string => text(r, reasonMax))
  )
    return null;
  return {
    address: v.address,
    days: v.days,
    maxDays: v.maxDays,
    allowList: { state: a.state, checkedAt: a.checkedAt, reason: a.reason },
  };
}

const outcomes = new Set(["made", "refused", "pending", "unknown"]);
function cleanHistory(v: unknown): ShareHistoryEntry[] | null {
  if (!Array.isArray(v) || v.length > 1000) return null;
  const entries: ShareHistoryEntry[] = [];
  for (const e of v) {
    if (!object(e) || !time(e.at) || !historyEvents.includes(e.event as HistoryEvent))
      return null;
    const d = object(e.detail) ? e.detail : {};
    const detail: ShareHistoryEntry["detail"] = {};
    if (text(d.email, emailMax, 1)) detail.email = d.email;
    if (whole(d.version, 1, 1_000_000)) detail.version = d.version;
    if (time(d.endsAt)) detail.endsAt = d.endsAt;
    if (d.why === "dashboard deleted" || d.why === "ended" || d.why === "expired" || d.why === "restore")
      detail.why = d.why;
    if (d.why === "made private" && typeof d.by === "string" && /^[a-z][a-z0-9-]{0,31}$/.test(d.by)) {
      detail.why = d.why;
      detail.by = d.by;
    }
    if (text(d.title, Infinity, 1)) detail.title = fit(d.title) ?? undefined;
    if (snapshotFormats.includes(d.format)) detail.format = d.format as SnapshotFileFormat;
    if (snapshotWidths.includes(d.width)) detail.width = d.width as SnapshotFileWidth;
    if (writeName(d.name)) detail.name = d.name;
    if (writeKind(d.kind)) detail.kind = d.kind;
    if (text(d.summary, 300, 1)) detail.summary = d.summary;
    if (uuid(d.write)) detail.write = d.write;
    if (text(d.file, Infinity, 1)) detail.file = fit(d.file) ?? undefined;
    const entry: ShareHistoryEntry = { at: e.at, event: e.event as HistoryEvent, detail };
    if (e.event === "change_begun" && typeof e.outcome === "string" && outcomes.has(e.outcome))
      entry.outcome = e.outcome as NonNullable<ShareHistoryEntry["outcome"]>;
    if (e.event === "changed" && typeof e.undone === "boolean") entry.undone = e.undone;
    entries.push(entry);
  }
  return entries;
}

function cleanNotes(v: unknown): ShareNote[] | null {
  if (!Array.isArray(v) || v.length > 20) return null;
  const notes: ShareNote[] = [];
  for (const n of v) {
    if (!object(n) || !time(n.at) || !uuid(n.share) || !text(n.title, titleMax) || !text(n.email, emailMax, 1))
      return null;
    notes.push({ at: n.at, share: n.share, title: n.title, email: n.email });
  }
  return notes;
}

// What one op answered: its own member, or a refusal in the engine's words, which are fit to show as they are.
export type SharingAnswer =
  | { ok: true; share: Share }
  // unreadable: how many shares the list held that weren't in the contract's shape, left out (cleanShares).
  | { ok: true; shares: Share[]; unreadable: number }
  // next: the cursor for the page after this one (before), or null at the oldest.
  | { ok: true; history: ShareHistoryEntry[]; next: number | null }
  | { ok: true; notes: ShareNote[] }
  | { ok: true; recorded: boolean }
  | { ok: false; reason: string };

// An op's answer rebuilt from the contract's fields alone, or null when it isn't one.
export function cleanSharingAnswer(op: SharingOp, v: unknown): SharingAnswer | null {
  if (!object(v)) return null;
  if (v.ok === false)
    return text(v.reason, reasonMax, 1) ? { ok: false, reason: v.reason } : null;
  if (v.ok !== true) return null;
  if (op === "list") {
    const listed = cleanShares(v.shares);
    return listed && { ok: true, ...listed };
  }
  if (op === "history") {
    const history = cleanHistory(v.history);
    const next = v.next ?? null;
    if (next !== null && !whole(next, 1, Number.MAX_SAFE_INTEGER)) return null;
    return history && { ok: true, history, next };
  }
  if (op === "notes") {
    const notes = cleanNotes(v.notes);
    return notes && { ok: true, notes };
  }
  // Whether a share's history noted the snapshot: false when the dashboard has no share now.
  if (op === "snapshot")
    return typeof v.recorded === "boolean" ? { ok: true, recorded: v.recorded } : null;
  const share = cleanShare(v.share);
  return share && { ok: true, share };
}

// What GET /api/sharing answers: off (the engine doesn't list app_sharing, refuses it, or there is no engine), or on
// with the engine's settings for sharing and every share it keeps, but those it couldn't read (unreadable, a count).
export type SharingOverview =
  | { enabled: false }
  | { enabled: true; status: SharingStatus; shares: Share[]; unreadable: number };
// What POST /api/sharing answers.
export type SharingReply = { enabled: false } | ({ enabled: true } & SharingAnswer);

export function cleanOverview(v: unknown): SharingOverview | null {
  if (!object(v)) return null;
  if (v.enabled === false) return { enabled: false };
  if (v.enabled !== true) return null;
  const status = cleanStatus({ ok: true, ...(object(v.status) ? v.status : {}) });
  const listed = cleanShares(v.shares);
  // The app's server counts those it left out; a server before that says nothing: none.
  const skipped = v.unreadable ?? 0;
  if (!whole(skipped, 0, 500)) return null;
  return status && listed
    ? { enabled: true, status, shares: listed.shares, unreadable: skipped + listed.unreadable }
    : null;
}

export function cleanReply(op: SharingOp, v: unknown): SharingReply | null {
  if (!object(v)) return null;
  if (v.enabled === false) return { enabled: false };
  if (v.enabled !== true) return null;
  const answer = cleanSharingAnswer(op, v);
  return answer && { enabled: true, ...answer };
}

// ── In words ─────────────────────────────────────────────────────────────────────────────────────────────────────

// The people a share still names, in the order they were added.
export const currentPeople = (s: Share) => s.people.filter((p) => p.removedAt === null);
export const peopleWords = (n: number) => `${n} ${n === 1 ? "person" : "people"}`;

// A day as "7 Dec", and as "7 December 2026" for an invite, in the install's time zone.
export function dayMonth(iso: string, timeZone?: string) {
  return new Intl.DateTimeFormat("en-GB", { day: "numeric", month: "short", timeZone }).format(
    new Date(iso),
  );
}
export function longDay(iso: string, timeZone?: string) {
  return new Intl.DateTimeFormat("en-GB", {
    day: "numeric",
    month: "long",
    year: "numeric",
    timeZone,
  }).format(new Date(iso));
}

// How long ago, short: "just now", "5 min ago", "2 h ago", "3 days ago", then the day.
export function agoWords(iso: string, now: number, timeZone?: string) {
  const minutes = Math.floor((now - Date.parse(iso)) / 60_000);
  if (minutes < 1) return "just now";
  if (minutes < 60) return `${minutes} min ago`;
  const hours = Math.floor(minutes / 60);
  if (hours < 24) return `${hours} h ago`;
  const days = Math.floor(hours / 24);
  if (days < 7) return `${days} ${days === 1 ? "day" : "days"} ago`;
  return `on ${dayMonth(iso, timeZone)}`;
}

export const stateWords: Record<ShareState, string> = {
  live: "Live",
  waiting: "Waiting: a new version to confirm",
  ended: "Ended",
};

// A share's row in Settings → Sharing: "Race Week · 2 people · ends 7 Dec · Live".
export function shareLine(s: Share, timeZone?: string) {
  const end =
    s.state === "ended"
      ? `ended ${dayMonth(s.endedAt ?? s.endsAt, timeZone)}`
      : `ends ${dayMonth(s.endsAt, timeZone)}`;
  const unsettled = s.changes?.unsettledCount ?? 0;
  return [
    s.title,
    peopleWords(currentPeople(s).length),
    end,
    stateWords[s.state],
    ...(unsettled ? [`${unsettled} ${unsettled === 1 ? "change" : "changes"} not settled`] : []),
  ].join(" · ");
}

// A person on a share: whether and when they opened it, with their first open marked.
export function personLine(p: SharePerson, now: number, timeZone?: string) {
  if (p.removedAt) return `removed ${dayMonth(p.removedAt, timeZone)}`;
  if (!p.lastOpenedAt || !p.firstOpenedAt) return "not opened yet";
  if (p.firstOpenedAt === p.lastOpenedAt)
    return `opened for the first time ${agoWords(p.firstOpenedAt, now, timeZone)}`;
  return `opened ${agoWords(p.lastOpenedAt, now, timeZone)} · first opened ${dayMonth(p.firstOpenedAt, timeZone)}`;
}

// Where a guest's Sheet or Doc change stands, in words.
export const outcomeWords: Record<NonNullable<ShareHistoryEntry["outcome"]>, string> = {
  made: "made",
  refused: "not made",
  pending: "still being made",
  unknown: "not known whether it was made",
};

// One entry of a share's history, in plain words.
export function historyWords(e: ShareHistoryEntry, timeZone?: string) {
  const who = e.detail.email ?? "someone";
  const version = e.detail.version ? `version ${e.detail.version}` : "a newer version";
  switch (e.event) {
    case "made":
      return "Shared";
    case "person_added":
      return `Added ${who}`;
    case "person_removed":
      return `Removed ${who}`;
    case "first_opened":
      return `${who} opened it for the first time`;
    case "opened":
      return `${who} opened it`;
    case "end_changed":
      return e.detail.endsAt ? `End changed to ${dayMonth(e.detail.endsAt, timeZone)}` : "End changed";
    case "version_held":
      return `Held ${version} from guests until it's confirmed`;
    case "version_confirmed":
      return `Confirmed ${version}: guests see it now`;
    case "version_kept":
      return `Kept the approved version over ${version}`;
    case "snapshot_made":
      return [
        "Saved a snapshot",
        e.detail.format?.toUpperCase(),
        e.detail.width && `${e.detail.width} width`,
        e.detail.version && `version ${e.detail.version}`,
      ]
        .filter(Boolean)
        .join(" · ");
    case "changes_on":
      return `Let guests make the page's changes (${version})`;
    case "changes_off":
      return "Stopped guests' changes";
    case "change_begun": {
      const file = e.detail.file ? `“${e.detail.file}”` : "a file";
      return `${who} began a change to ${file}${e.outcome ? `: ${outcomeWords[e.outcome]}` : ""}`;
    }
    case "changed":
      return e.detail.summary ? `${who} changed it: ${e.detail.summary}` : `${who} changed it`;
    case "change_undone":
      return e.detail.summary ? `Undid ${who}'s change: ${e.detail.summary}` : `Undid ${who}'s change`;
    case "ended":
      if (e.detail.why === "made private") return `Ended when ${e.detail.by} made the dashboard private`;
      return e.detail.why === "dashboard deleted"
        ? "Ended: its dashboard was deleted"
        : e.detail.why === "expired"
          ? "Ended: it reached its end date"
          : e.detail.why === "restore"
            ? "Ended: a backup was restored"
            : "Ended";
  }
}

// Where a star comes from, for "What they'll see": the provider its graph id starts with.
const providerWords: Record<string, string> = {
  drive: "Google Drive",
  "second-brain": "Second Brain",
};
const sourceOf = (star: string | null | undefined) => {
  if (!star) return null;
  const provider = star.slice(0, star.indexOf(":"));
  return providerWords[provider] ?? null;
};

// One feed as a guest would understand it: "Training data", "Race plan (Google Drive)", "the training log".
export function feedWords(feed: {
  kind: string;
  star?: string | null;
  title?: string | null;
  log?: string;
  name: string;
}) {
  const title = feed.title?.trim() || null;
  const source = sourceOf(feed.star);
  const from = source ? ` (${source})` : "";
  switch (feed.kind) {
    case "data":
      return title ? (/\bdata$/i.test(title) ? title : `${title} data`) : "Measurements";
    case "contents":
      return `${title ?? "A document"}${from}`;
    case "links":
      return title ? `What ${title} links to` : "Links between stars";
    case "log":
      return feed.log ? `The ${feed.log} log` : "A log";
    case "memories":
      return "Memories that match the page's filter";
    case "projects":
      return "Project collections";
    case "sessions":
      return "Agent sessions";
    case "team":
      return "Agent Team";
    default:
      return title ? `${title}${from}` : feed.name;
  }
}

// A list of feeds in words, each once, joined with commas.
export function feedsWords(
  feeds: { kind: string; star?: string | null; title?: string | null; log?: string; name: string }[],
) {
  return [...new Set(feeds.map(feedWords))].join(", ");
}

// The invite (design section 7): its subject and body, ready to copy, email or send.
export function invite({
  from,
  title,
  link,
  endsAt,
  timeZone,
}: {
  from: string;
  title: string;
  link: string;
  endsAt: string;
  timeZone?: string;
}) {
  return {
    subject: `${from} shared a dashboard with you: ${title}`,
    body:
      `I've shared my ${title} dashboard with you. You can only read it, and it updates live.\n\n` +
      `Open: ${link}\n\n` +
      `Enter this email address and Cloudflare will email you a one-time code. You stay signed in for a day; ` +
      `the link works until ${longDay(endsAt, timeZone)}.\n\n` +
      `— ${from}`,
  };
}

// The invite as a mailto: link to the people it names.
export function inviteMail(emails: string[], subject: string, body: string) {
  return `mailto:${emails.map(encodeURIComponent).join(",")}?subject=${encodeURIComponent(subject)}&body=${encodeURIComponent(body)}`;
}

// The ends a share offers: 7, 30 or 90 days and the install's default, each within its longest, or a day.
export function endChoices(days: number, maxDays: number) {
  return [...new Set([7, 30, 90, days])]
    .filter((d) => d >= 1 && d <= maxDays)
    .sort((a, b) => a - b);
}
const pad = (n: number) => String(n).padStart(2, "0");
// A day on this device's calendar, as a date field takes it.
export const localDay = (t: number) => {
  const d = new Date(t);
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
};
const dayMs = 24 * 60 * 60_000;
// The end a person chose: a number of days, or the end of a day on this device's calendar (held a minute inside the
// longest a share may run), or what is wrong with it.
export function chosenEnd(
  choice: string,
  date: string,
  maxDays: number,
  now = Date.now(),
): ShareEnd | { error: string } {
  if (choice !== "date") {
    const days = Number(choice);
    return whole(days, 1, maxDays)
      ? { days }
      : { error: `A share can run 1 to ${maxDays} days.` };
  }
  if (!/^\d{4}-\d{2}-\d{2}$/.test(date)) return { error: "Choose the day it ends." };
  const end = new Date(`${date}T23:59:59`).getTime();
  if (!Number.isFinite(end) || date < localDay(now))
    return { error: "Choose today or a later day." };
  if (date > localDay(now + maxDays * dayMs))
    return { error: `A share can run at most ${maxDays} days.` };
  return { ends: new Date(Math.min(end, now + maxDays * dayMs - 60_000)).toISOString() };
}

// The addresses a person typed in one field: split on commas, semicolons, spaces and lines, lower case, each once.
export function typedEmails(value: string) {
  return [
    ...new Set(
      value
        .split(/[\s,;]+/)
        .map((e) => e.trim().toLowerCase())
        .filter(Boolean),
    ),
  ];
}
// What is wrong with the addresses typed, said before anything is sent, or null.
export function emailsProblem(emails: string[]): string | null {
  if (!emails.length) return "Add at least one email address.";
  if (emails.length > maxEmails) return `At most ${maxEmails} people at a time.`;
  const bad = emails.find((e) => !emailValid(e));
  return bad ? `${bad} isn't an email address.` : null;
}
// What is wrong with the name a share says it is from, or null.
export const fromProblem = (from: string) =>
  nameValid(from.trim()) ? null : `"From" takes 1 to ${fromMax} characters.`;

// The writes guests would make, in plain words: "the runs log, cells of Budget 2026, the end of Training plan".
export function guestWritesWords(writes: ShareWrite[]) {
  const one = (w: ShareWrite) => {
    const file = w.title?.trim() || "a file";
    switch (w.kind) {
      case "log":
        return w.log ? `the ${w.log} log` : "a log";
      case "sheet":
        return `cells of ${file}`;
      case "doc":
        return `text of ${file}`;
      // Kinds no guest may make, said for what they touch.
      case "session":
      case "team":
        return "agent work";
      case "action":
        return "a connected account";
      default:
        return "something else";
    }
  };
  return [...new Set(writes.map(one))].join(", ");
}

// Why the switch for guests' changes can't be turned on now, in words, or null when it can (it may be on already): the
// engine's own refusals (share_changes), said before it is asked.
export function guestChangesBlocked(s: Share, c: ShareChanges): string | null {
  if (s.state === "ended") return "This share has ended.";
  if (c.problem) return `${c.problem}.`;
  if (!c.editsAllowed)
    return `Turn on Allow edits for version ${s.approvedVersion} of the dashboard first: guests' changes need it too.`;
  return null;
}

// What a waiting version changes from the approved one, in plain words: "its page, its title; it adds Race plan (Google
// Drive); links to Recovery". Empty when nothing a person reads changed (a layout or a note alone).
export function changesWords(c: ShareWaiting["changes"]) {
  const parts: string[] = [];
  const own = [c.page && "its page", c.title && "its title", c.controls && "its controls"].filter(Boolean);
  if (own.length) parts.push(`it changes ${own.join(", ")}`);
  if (c.feeds.length) parts.push(`it adds ${feedsWords(c.feeds)}`);
  if (c.stars.length) parts.push(`it links to ${c.stars.map((t) => t.title || "a star").join(", ")}`);
  return parts.join("; ");
}
