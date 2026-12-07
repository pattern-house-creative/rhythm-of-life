import { useEffect, useState, useSyncExternalStore } from "react";
import { onSignInChange, useSignIn } from "../signInState";
import type { Memory } from "../memories";
import { listLocked, loadStatus, lockableNotes } from "./api";
import type { LockedItem, StatusRead, VaultStatus } from "./api";

// What the vault's views share (Vault.tsx; docs/security.md, Locked things): the signed-in person's vault status, read
// once for every view that shows it, and the list of their locked things. Only kinds, sizes and dates are here.

export const changedEvent = "rhythm-vault-changed";
export const vaultChanged = () => window.dispatchEvent(new Event(changedEvent));
export const ownerNote =
  "The household’s owner, who holds the recovery kit, can open any vault here, yours included. Locking keeps a thing from the other adults, the household view and screens, AI clients and the NAS’s own copies, not from the kit’s holder.";

// The vault's status for the signed-in person: read once for every view that shows it, and again whenever something
// locks, unlocks or changes a key.
let statusRead: { person: string; read: StatusRead } | null = null;
let reading: string | null = null;
const statusListeners = new Set<() => void>();
function readStatus(person: string) {
  reading = person;
  loadStatus().then(
    (read) => {
      if (reading !== person) return;
      reading = null;
      statusRead = { person, read };
      for (const listener of statusListeners) listener();
    },
    () => {
      if (reading === person) reading = null;
    },
  );
}
if (typeof window !== "undefined")
  window.addEventListener(changedEvent, () => {
    if (statusRead) readStatus(statusRead.person);
  });
// What was read for one login goes when another signs in or the person signs out.
onSignInChange((who) => {
  const person = who.person?.id ?? null;
  if ((!statusRead || statusRead.person === person) && (!reading || reading === person)) return;
  statusRead = null;
  reading = null;
  for (const listener of statusListeners) listener();
});

export function useVaultStatus(): [StatusRead | null, () => void] {
  const who = useSignIn();
  const person = who.person?.id ?? null;
  const current = useSyncExternalStore(
    (listener) => {
      statusListeners.add(listener);
      return () => statusListeners.delete(listener);
    },
    () => statusRead,
  );
  useEffect(() => {
    if (person && current?.person !== person && reading !== person) readStatus(person);
  }, [person, current]);
  if (!person) return [{ state: "off" }, () => {}];
  return [current?.person === person ? current.read : null, () => readStatus(person)];
}

// The locked items, kind and dates only; null while unread or when the vault isn't open to this login.
export function useLockedItems(): LockedItem[] | null {
  const [read] = useVaultStatus();
  const [listed, setListed] = useState<{ for: VaultStatus; items: LockedItem[] | null } | null>(null);
  const shown = read?.state === "shown" && read.status.vault ? read.status : null;
  const asked = shown && shown.items > 0 ? shown : null;
  useEffect(() => {
    if (!asked) return;
    const controller = new AbortController();
    listLocked(controller.signal).then(
      (step) => !controller.signal.aborted && setListed({ for: asked, items: step.ok ? step.value : null }),
      () => {},
    );
    return () => controller.abort();
  }, [asked]);
  if (!shown) return null;
  if (!asked) return [];
  return listed?.for === asked ? listed.items : null;
}

// Whether a memory may be locked: the person's own Private note, not held, not a work item, in no capsule.
// What the engine says of one note before Lock is drawn: reading meanwhile, then lockable, refused with its words, or
// unknown when the answer didn't come (no Lock then: never a button that would fail).
export type LockCheck = { state: "reading" } | { state: "lockable" } | { state: "refused"; reason: string } | { state: "unknown" };
export function useLockCheck(id: string, revision: number): LockCheck {
  const key = `${id}@${revision}`;
  const [check, setCheck] = useState<{ key: string; value: LockCheck } | null>(null);
  useEffect(() => {
    const ask = new AbortController();
    void lockableNotes([id], ask.signal).then((step) => {
      if (ask.signal.aborted) return;
      const note = step.ok ? step.value.find((n) => n.id === id) : undefined;
      const value: LockCheck = !note
        ? { state: "unknown" }
        : note.lockable
          ? { state: "lockable" }
          : { state: "refused", reason: note.reason ?? "It can’t be locked." };
      setCheck({ key, value });
    });
    return () => ask.abort();
  }, [id, key]);
  return check?.key === key ? check.value : { state: "reading" };
}

export const lockableNote = (m: Memory, person: string | null) =>
  !!person && m.scope === "private" && m.owner === person && !m.held && !m.work && !m.capsule && m.content !== null;
