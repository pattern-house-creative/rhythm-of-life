import { useSyncExternalStore } from "react";
import { loginOf, onSignInChange, signedIn } from "../signInState";

// An open vault (docs/security.md, Locked things): the person's vault key as a CryptoKey that can't be exported, held in
// this page's memory and nowhere else (no storage, no cookie, no service worker). It closes by itself after a few
// minutes without a vault step, when this browser's login changes or signs out, and when the page goes. Closing drops
// the only reference; the next open asks for the passphrase again.

export const idleMinutes = 5;

interface Open {
  person: string;
  login: string;
  key: CryptoKey;
  timer: ReturnType<typeof setTimeout>;
}
let current: Open | null = null;
let generation = 0;
const listeners = new Set<() => void>();
const changed = () => {
  generation++;
  for (const listener of listeners) listener();
};

export function closeVault() {
  if (!current) return;
  clearTimeout(current.timer);
  current = null;
  changed();
}

const idle = () => setTimeout(closeVault, idleMinutes * 60_000);

// Holds the key for the signed-in person; nothing is held for anyone else.
export function holdKey(person: string, key: CryptoKey) {
  const who = signedIn();
  if (who.person?.id !== person) return false;
  if (current) clearTimeout(current.timer);
  current = { person, login: loginOf(who), key, timer: idle() };
  changed();
  return true;
}

// The open key for this person, and the idle clock starts again; null when the vault is closed.
export function vaultKey(person: string): CryptoKey | null {
  if (!current || current.person !== person || current.login !== loginOf(signedIn())) {
    closeVault();
    return null;
  }
  clearTimeout(current.timer);
  current.timer = idle();
  return current.key;
}

export const vaultOpenFor = () => current?.person ?? null;

// Whether the vault is open now, for a view to redraw when it opens or closes.
export function useVaultOpen(): string | null {
  useSyncExternalStore(
    (listener) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    () => generation,
  );
  return current?.person ?? null;
}

// Signing out, or someone else signing in, closes it at once.
onSignInChange((who) => {
  if (current && loginOf(who) !== current.login) closeVault();
});
if (typeof window !== "undefined") window.addEventListener("pagehide", closeVault);
