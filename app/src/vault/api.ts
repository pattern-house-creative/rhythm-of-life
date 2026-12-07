import type { Kind, PublicKey } from "./crypto.js";

// What /api/vault answers (app/server/vault.ts, the engine's app_vault), read field by field so nothing outside its
// shape reaches a view. Only ciphertext, wrapped keys, kinds, sizes and dates ever arrive here.

// Steps that only read, which the app's server sends again after a lost answer (server/engine.ts); a lock, a removal or
// any change of a key is never sent twice.
export const vaultReads = ["status", "list", "get", "lockable", "recover_people", "recover_start", "recover_take"];

export interface VaultSettings {
  iterations: number;
  salt: string;
  wrapped: string;
  recoveryKey: string;
  revision: number;
  since: string;
  changed: string;
}
export interface VaultStatus {
  person: string;
  vault: VaultSettings | null;
  recovery: { id: string; publicKey: PublicKey; since: string } | null;
  mayMakeKit: boolean;
  mayRecover: boolean;
  waiting: { expires: string } | null;
  items: number;
}
export interface LockedItem {
  id: string;
  kind: Kind;
  size: number;
  created: string;
  updated: string;
  locked: string;
}
// Whether a note could be locked now, and the engine's words for why not (a capture connection keeps it in step, it is
// held, in the trash, a ticket or in a capsule slot).
export interface LockableNote {
  id: string;
  lockable: boolean;
  reason: string | null;
}

export type Step<T> = { ok: true; value: T } | { ok: false; reason: string; code?: string };

const object = (v: unknown): v is Record<string, unknown> => !!v && typeof v === "object" && !Array.isArray(v);
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const b64 = (v: unknown, length?: number): v is string =>
  typeof v === "string" && /^[A-Za-z0-9+/]+={0,2}$/.test(v) && (length === undefined || v.length === length);
const instant = (v: unknown): v is string => typeof v === "string" && v.length <= 40 && Number.isFinite(Date.parse(v));
const count = (v: unknown, min: number, max: number): v is number => Number.isInteger(v) && (v as number) >= min && (v as number) <= max;
const person = (v: unknown): v is string => typeof v === "string" && /^[a-z][a-z0-9-]{0,31}$/.test(v);
const key43 = (v: unknown) => typeof v === "string" && /^[A-Za-z0-9_-]{43}$/.test(v);
const publicKey = (v: unknown): v is PublicKey => object(v) && v.kty === "EC" && v.crv === "P-256" && key43(v.x) && key43(v.y);

export function cleanItem(v: unknown): LockedItem | null {
  if (!object(v) || typeof v.id !== "string" || !uuid.test(v.id) || (v.kind !== "note" && v.kind !== "file")) return null;
  if (!count(v.size, 1, 5_251_072) || !instant(v.created) || !instant(v.updated) || !instant(v.locked)) return null;
  return { id: v.id, kind: v.kind, size: v.size, created: v.created, updated: v.updated, locked: v.locked };
}

export function cleanStatus(v: unknown): VaultStatus | null {
  if (!object(v) || !person(v.person)) return null;
  const s = v.vault;
  const vault =
    object(s) && count(s.iterations, 600_000, 10_000_000) && b64(s.salt, 24) && b64(s.wrapped, 84) &&
    typeof s.recoveryKey === "string" && uuid.test(s.recoveryKey) && count(s.revision, 1, 2 ** 31) && instant(s.since) && instant(s.changed)
      ? { iterations: s.iterations, salt: s.salt, wrapped: s.wrapped, recoveryKey: s.recoveryKey, revision: s.revision, since: s.since, changed: s.changed }
      : null;
  if (s !== null && !vault) return null;
  const r = v.recovery;
  const recovery =
    object(r) && typeof r.id === "string" && uuid.test(r.id) && publicKey(r.publicKey) && instant(r.since)
      ? { id: r.id, publicKey: { kty: "EC" as const, crv: "P-256" as const, x: r.publicKey.x, y: r.publicKey.y }, since: r.since }
      : null;
  if (r !== null && !recovery) return null;
  const w = v.waiting;
  return {
    person: v.person,
    vault,
    recovery,
    mayMakeKit: v.mayMakeKit === true,
    mayRecover: v.mayRecover === true,
    waiting: object(w) && instant(w.expires) ? { expires: w.expires } : null,
    items: count(v.items, 0, 1_000_000) ? v.items : 0,
  };
}

// "off": the vault isn't offered here (not a person's own session, viewers or memory scopes off, an older engine).
export type Answer = { state: "off" } | { state: "failed"; reason: string } | { state: "answered"; body: Record<string, unknown> };

const lost = "No answer came back. Nothing was shown or kept; try again in a moment.";
export async function vaultCall(body: Record<string, unknown> | null, signal?: AbortSignal): Promise<Answer> {
  try {
    const response = await fetch(
      "/api/vault",
      body
        ? { method: "POST", headers: { "Content-Type": "application/json", Accept: "application/json" }, body: JSON.stringify(body), signal }
        : { headers: { Accept: "application/json" }, signal },
    );
    if (response.status === 404) return { state: "off" };
    const answer = (await response.json().catch(() => null)) as unknown;
    if (!response.ok || !object(answer)) return { state: "failed", reason: response.status === 400 ? "The app couldn't send that as it is. Nothing was changed." : lost };
    if (answer.available !== true) return { state: "off" };
    return { state: "answered", body: answer };
  } catch (error) {
    if (signal?.aborted) throw error;
    return { state: "failed", reason: lost };
  }
}

// One step: its answer cleaned by read, or the engine's own words for a refusal.
export async function vaultStep<T>(body: Record<string, unknown>, read: (answer: Record<string, unknown>) => T | null, signal?: AbortSignal): Promise<Step<T>> {
  const answer = await vaultCall(body, signal);
  if (answer.state === "off") return { ok: false, reason: "Locked things aren't open to this login here." };
  if (answer.state === "failed") return { ok: false, reason: answer.reason };
  if (answer.body.ok === false)
    return {
      ok: false,
      reason: typeof answer.body.reason === "string" ? answer.body.reason.slice(0, 400) : "That wasn't done.",
      code: typeof answer.body.code === "string" ? answer.body.code : undefined,
    };
  const value = read(answer.body);
  return value === null ? { ok: false, reason: "The answer couldn't be read. Nothing was shown." } : { ok: true, value };
}

export type StatusRead = { state: "off" } | { state: "failed"; reason: string } | { state: "shown"; status: VaultStatus };
export async function loadStatus(signal?: AbortSignal): Promise<StatusRead> {
  const answer = await vaultCall(null, signal);
  if (answer.state !== "answered") return answer;
  if (answer.body.ok === false)
    return { state: "failed", reason: typeof answer.body.reason === "string" ? answer.body.reason.slice(0, 400) : "Locked things can't be read here." };
  const status = cleanStatus(answer.body);
  return status ? { state: "shown", status } : { state: "failed", reason: "The answer couldn't be read." };
}

export const listLocked = (signal?: AbortSignal) =>
  vaultStep({ op: "list" }, (a) => (Array.isArray(a.items) ? a.items.map(cleanItem).filter((i): i is LockedItem => i !== null) : null), signal);

export const lockableNotes = (ids: string[], signal?: AbortSignal) =>
  vaultStep({ op: "lockable", ids }, (a) => {
    if (!Array.isArray(a.notes)) return null;
    const notes = a.notes.filter(
      (n): n is LockableNote =>
        object(n) && typeof n.id === "string" && uuid.test(n.id) && typeof n.lockable === "boolean" &&
        (n.reason === null || (typeof n.reason === "string" && n.reason.length >= 1 && n.reason.length <= 400)),
    );
    return notes.map((n) => ({ id: n.id, lockable: n.lockable, reason: n.reason }));
  }, signal);

export const getLocked = (id: string, signal?: AbortSignal) =>
  vaultStep({ op: "get", id }, (a) => {
    const item = object(a.item) ? cleanItem(a.item) : null;
    const cipher = object(a.item) ? a.item.ciphertext : null;
    return item && b64(cipher) ? { ...item, ciphertext: cipher } : null;
  }, signal);

export const status = (a: Record<string, unknown>) => cleanStatus(a);
export const lockedItem = (a: Record<string, unknown>) => cleanItem(a.item);
export const removed = (a: Record<string, unknown>) => (a.removed === true ? true : null);
export const people = (a: Record<string, unknown>) =>
  Array.isArray(a.people)
    ? a.people.flatMap((p) =>
        object(p) && person(p.person) && instant(p.since) ? [{ person: p.person, since: p.since, waiting: instant(p.waiting) ? p.waiting : null }] : [],
      )
    : null;
export const started = (a: Record<string, unknown>) =>
  person(a.person) && publicKey(a.publicKey) && b64(a.wrapped, 168) ? { person: a.person, wrapped: a.wrapped } : null;
export const issued = (a: Record<string, unknown>) => (person(a.person) && instant(a.expires) ? { person: a.person, expires: a.expires } : null);
export const taken = (a: Record<string, unknown>) => {
  if (a.recovery === null) return { recovery: null };
  const r = a.recovery;
  return object(r) && count(r.iterations, 600_000, 10_000_000) && b64(r.package, 104) && instant(r.expires)
    ? { recovery: { iterations: r.iterations, package: r.package, expires: r.expires } }
    : null;
};
