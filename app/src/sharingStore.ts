import { useEffect, useSyncExternalStore } from "react";
import { askSharing, loadSharing } from "./apiClient";
import { instance } from "./instance";
import type {
  Share,
  ShareNote,
  SharingReply,
  SharingRequest,
  SharingStatus,
} from "./sharing";

// What this browser knows of dashboard sharing (docs/dev/sharing.md), shared by the reader's Share item, Settings →
// Sharing and the first-open note: off (demo mode, the engine has it off, or it couldn't be read the first time), or on
// with the engine's settings and every share (unreadable: how many it couldn't read, left out). Read from the app's
// server once something here needs it, again after five minutes (one minute after a failure), and after every change.
// Nothing here is kept beyond this page, except the time this browser last checked for first opens (below).
export type SharingState =
  | { phase: "unknown" }
  | { phase: "off" }
  | { phase: "on"; status: SharingStatus; shares: Share[]; unreadable: number; stale: boolean };

const off: SharingState = Object.freeze({ phase: "off" });
let state: SharingState = { phase: "unknown" };
let readAt = 0;
let failed = false;
let reading: Promise<void> | null = null;
const listeners = new Set<() => void>();
const set = (next: SharingState) => {
  state = next;
  for (const listen of listeners) listen();
};
const subscribe = (listen: () => void) => {
  listeners.add(listen);
  return () => void listeners.delete(listen);
};
const fresh = 5 * 60_000,
  retry = 60_000;

// Reads whether sharing is on, with every share. A read that fails keeps what was known, marked stale; before anything
// was known it is off until the next read.
export function refreshSharing(): Promise<void> {
  if (instance().mode !== "live") {
    if (state.phase !== "off") set(off);
    return Promise.resolve();
  }
  reading ??= loadSharing()
    .then(
      (overview) => {
        failed = false;
        set(
          overview.enabled
            ? {
                phase: "on",
                status: overview.status,
                shares: overview.shares,
                unreadable: overview.unreadable,
                stale: false,
              }
            : off,
        );
      },
      () => {
        failed = true;
        set(state.phase === "on" ? { ...state, stale: true } : off);
      },
    )
    .finally(() => {
      readAt = Date.now();
      reading = null;
    });
  return reading;
}

// Sharing as this page knows it, read when `active` (a host that offers Share, Settings → Sharing, the note) and it
// hasn't been read lately. Inactive, or anywhere but a live install, it is off.
export function useSharing(active = true): SharingState {
  const current = useSyncExternalStore(subscribe, () => state, () => state);
  const live = instance().mode === "live";
  useEffect(() => {
    if (!active || !live || reading) return;
    if (state.phase === "unknown" || Date.now() - readAt > (failed ? retry : fresh))
      void refreshSharing();
  }, [active, live]);
  return active && live ? current : off;
}

// One op. A reply that says sharing is off turns it off here too; a share it answers takes its place in the list at
// once, before the list is read again.
export async function shareOp(request: SharingRequest): Promise<SharingReply | null> {
  const reply = await askSharing(request);
  if (reply && !reply.enabled) set(off);
  else if (reply?.ok && "share" in reply && state.phase === "on") {
    const share = reply.share;
    const others = state.shares.filter((s) => s.id !== share.id);
    set({ ...state, shares: [share, ...others] });
  }
  return reply;
}

// The share Settings → Sharing opens first, named by the reader's "Shared with N".
let focused: string | null = null;
export const focusShare = (id: string | null) => {
  focused = id;
};
export const takeFocusedShare = () => {
  const id = focused;
  focused = null;
  return id;
};

// The Share sheet as it was left on a dashboard, kept in memory only: what was typed, and the share just made with its
// invite. The settings menu closes when the window loses focus (a share sheet of the phone's own, a copy, another app
// to find an address), so opening it again finds the sheet as it was. Gone after Done, a reload, or 15 minutes.
export interface ShareDraft {
  open: boolean;
  who: string;
  from: string;
  ends: string;
  date: string;
  made: { share: Share; from: string; emails: string[] } | null;
  at: number;
}
const drafts = new Map<string, ShareDraft>();
const draftMs = 15 * 60_000;
export function shareDraft(dashboard: string): ShareDraft | null {
  const draft = drafts.get(dashboard);
  if (draft && Date.now() - draft.at > draftMs) drafts.delete(dashboard);
  return drafts.get(dashboard) ?? null;
}
export function keepShareDraft(dashboard: string, draft: Omit<ShareDraft, "at"> | null) {
  if (draft) drafts.set(dashboard, { ...draft, at: Date.now() });
  else drafts.delete(dashboard);
}

// First opens (design 6.8): every open screen asks the engine for the shares opened for the first time since this
// browser last checked, every two minutes while the page is shown, and only while sharing is on. The time it last
// checked is kept per browser (never more than a day back); storage that can't be read just starts from now.
const sinceKey = "rhythm-share-notes-since";
const dayMs = 24 * 60 * 60_000;
function notesSince(): string | null {
  try {
    const kept = localStorage.getItem(sinceKey);
    const at = kept ? Date.parse(kept) : NaN;
    return Number.isFinite(at) ? new Date(Math.max(at, Date.now() - dayMs)).toISOString() : null;
  } catch {
    return null;
  }
}
// Forgets when this browser last read share notes, which were one login's (signIn.ts).
export function forgetNotesSince() {
  try {
    localStorage.removeItem(sinceKey);
  } catch {
    // Nothing kept to forget.
  }
}
function keepNotesSince(iso: string) {
  try {
    localStorage.setItem(sinceKey, iso);
  } catch {
    // Not kept: the next check starts from the time this page has.
  }
}

export function watchNotes(show: (notes: ShareNote[]) => void, every = 120_000) {
  let stopped = false,
    checking = false,
    timer: ReturnType<typeof setTimeout> | undefined;
  let since = notesSince();
  let last = 0;
  const schedule = (wait: number) => {
    clearTimeout(timer);
    timer = setTimeout(() => void check(), Math.max(0, wait));
  };
  async function check() {
    if (stopped || checking || document.hidden) return;
    checking = true;
    const started = new Date().toISOString();
    const reply = await shareOp({ op: "notes", since: since ?? started });
    checking = false;
    last = Date.now();
    if (stopped) return;
    if (reply?.enabled && reply.ok && "notes" in reply) {
      since = started;
      keepNotesSince(started);
      if (reply.notes.length) {
        show(reply.notes);
        void refreshSharing();
      }
    }
    if (!document.hidden) schedule(every);
  }
  // Shown again: checked now if a check is due, else at its time. Hidden, nothing is asked.
  const shown = () => {
    if (document.hidden) return clearTimeout(timer);
    schedule(every - (Date.now() - last));
  };
  document.addEventListener("visibilitychange", shown);
  if (since) void check();
  else {
    // Never checked here: from now on.
    since = new Date().toISOString();
    keepNotesSince(since);
    last = Date.now();
    schedule(every);
  }
  return () => {
    stopped = true;
    clearTimeout(timer);
    document.removeEventListener("visibilitychange", shown);
  };
}

// For tests: forget everything known.
export function resetSharing() {
  state = { phase: "unknown" };
  readAt = 0;
  failed = false;
  reading = null;
  focused = null;
  drafts.clear();
  for (const listen of listeners) listen();
}
