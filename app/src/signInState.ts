import { useSyncExternalStore } from "react";
import { forgetKept } from "./kept";
import { loginKey } from "./loginStorage";
import { forgetPlaces } from "./pagePlace";
import { forgetPersonSettings } from "./screens";
import { forgetNotesSince } from "./sharingStore";

// Signing in to the app (docs/security.md, Signing in; docs/dev/family-accounts.md section 4): who this browser's
// session speaks for, as the app's server says (GET /api/viewer, which asks the engine). A person ({id, name}), a shared
// screen (its name, reading the Household only), or nobody: the household view, or with sign-in required the sign-in
// page alone. The cookie that holds the session is HttpOnly: this page never sees it, and nothing here keeps a code.
//
// One browser serves one person at a time. When the login that answers here changes (someone else signs in, or the
// person signs out), what the browser kept of the last one goes: Home's layout, tiles, Home and grid, when Settings
// > Sharing last read notes, what dashboards' pages kept, such as the Projects board's filters, and where they were left
// in the launcher's reader (forgetPersonSettings, forgetNotesSince, forgetKept, forgetPlaces). Only which login that was is kept, as a key that names no one beyond the person's id
// (rhythm-of-life.login).

export interface SignIn {
  available: boolean;
  required: boolean;
  person: { id: string; name: string } | null;
  screen: string | null;
  admin: boolean;
}

const nobody: SignIn = {
  available: false,
  required: false,
  person: null,
  screen: null,
  admin: false,
};
let current: SignIn = nobody;
const listeners = new Set<() => void>();
const publish = (next: SignIn) => {
  current = next;
  keepLogin(next);
  for (const watcher of watchers) watcher(next);
  for (const listener of listeners) listener();
};

export const signedIn = () => current;
// Told of every answer about who is signed in (an open vault closes when the login changes: vault/session.ts).
const watchers = new Set<(who: SignIn) => void>();
export function onSignInChange(watcher: (who: SignIn) => void) {
  watchers.add(watcher);
  return () => watchers.delete(watcher);
}
export function useSignIn(): SignIn {
  return useSyncExternalStore(
    (listener) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    () => current,
  );
}

const personId = /^[a-z][a-z0-9-]{0,31}$/;
const screenName = /^[a-z0-9][a-z0-9-]{0,23}$/;

// The server's answer, read field by field; anything else is nobody.
export function cleanSignIn(value: unknown): SignIn {
  if (!value || typeof value !== "object") return nobody;
  const v = value as Record<string, unknown>;
  if (v.available !== true) return nobody;
  const p = v.person as Record<string, unknown> | null | undefined;
  const person =
    p &&
    typeof p === "object" &&
    typeof p.id === "string" &&
    personId.test(p.id)
      ? {
          id: p.id,
          name:
            typeof p.name === "string" && p.name ? p.name.slice(0, 60) : p.id,
        }
      : null;
  const screen =
    !person && typeof v.screen === "string" && screenName.test(v.screen)
      ? v.screen
      : null;
  return {
    available: true,
    required: v.required === true,
    person,
    screen,
    admin: !!person && v.admin === true,
  };
}

// Which login answers here, as a key: a person's id, a screen's, or the household view.
export const loginOf = (who: SignIn) =>
  who.person
    ? `person:${who.person.id}`
    : who.screen
      ? `screen:${who.screen}`
      : "household";

// When the login is not the one this browser last kept things for, those things go first.
export function keepLogin(who: SignIn) {
  if (!who.available) return;
  const now = loginOf(who);
  let before: string | null = null;
  try {
    before = localStorage.getItem(loginKey);
  } catch {
    // No storage: nothing was kept for anyone.
    return;
  }
  if (before === now) return;
  // A browser that kept nothing yet (before sign-in existed) keeps what it has for the household view.
  if (before !== null || now !== "household") {
    forgetPersonSettings();
    forgetNotesSince();
    forgetKept();
    forgetPlaces();
  }
  try {
    localStorage.setItem(loginKey, now);
  } catch {
    // Not kept: the next start compares again.
  }
}

const post = (body: unknown) =>
  fetch("/api/viewer", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body),
  });

// Asks the server who this browser's session is. null when it couldn't be asked (the engine is restarting): what was
// known stays.
export async function readSignIn(): Promise<SignIn | null> {
  try {
    const response = await fetch("/api/viewer", {
      headers: { Accept: "application/json" },
    });
    if (response.status === 404) {
      publish(nobody);
      return nobody;
    }
    if (!response.ok) return null;
    const who = cleanSignIn(await response.json());
    publish(who);
    return who;
  } catch {
    return null;
  }
}

// The header's Sign in: the entry (main.tsx) draws the sign-in page in place of the app until it is done.
export const signInAsked = "rhythm-sign-in";
export const askSignIn = () => window.dispatchEvent(new Event(signInAsked));

// Signs in with a one-time code; the answer says who, or why not in words for the person.
export async function signInWith(
  code: string,
): Promise<{ ok: true; who: SignIn } | { ok: false; error: string }> {
  const typed = code.trim();
  if (!typed || typed.length > 40)
    return { ok: false, error: "Type the code you were given." };
  try {
    const response = await post({ op: "enrol", code: typed });
    const body = (await response.json().catch(() => null)) as Record<
      string,
      unknown
    > | null;
    if (!response.ok)
      return {
        ok: false,
        error:
          response.status === 400
            ? "That code did not work. Ask for a new one."
            : response.status === 404
              ? "Signing in is off here."
              : "Rhythm can't be reached right now. Try again in a moment.",
      };
    // Admin is read afresh: enrol doesn't say it.
    const who = (await readSignIn()) ?? cleanSignIn(body);
    return { ok: true, who };
  } catch {
    return {
      ok: false,
      error: "Rhythm can't be reached right now. Try again in a moment.",
    };
  }
}

// Signs this browser out: the engine ends the session, the cookie goes, and what was kept for the person with it. The
// answer says whether the household ended the session too (the server's ended); when it couldn't, this browser is signed
// out all the same, and the session stays open there until its 30 days end or an admin signs it out.
export async function signOut(): Promise<{ ended: boolean }> {
  try {
    const response = await post({ op: "end" });
    if (response.ok) {
      const answer = (await response.json()) as unknown;
      publish(cleanSignIn(answer));
      return {
        ended:
          !!answer &&
          typeof answer === "object" &&
          (answer as Record<string, unknown>).ended === true,
      };
    }
  } catch {
    // Signed out here all the same: the next answer from the server says who is left.
  }
  publish({ ...current, person: null, screen: null, admin: false });
  return { ended: false };
}
