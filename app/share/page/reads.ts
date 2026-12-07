import { maxPage } from "../../src/dashboards";
import type { FeedPayload } from "../../src/dashboards";
import { controlManifest } from "../../src/studioProtocol";
import type { Control } from "../../src/studioProtocol";

// The guest page's three reads (docs/dev/sharing.md): list, view and feeds, each a POST to the share
// container's own server, which adds the share door's token and passes the guest's Cloudflare Access
// sign-in to the engine; and its one write (Guest changes), a change the page asks for while the
// share's guest changes are on. The browser sends that sign-in itself (Access's cookie, on the same
// origin); this page never sees it. Every answer is checked here before anything is drawn from it.

export type Refusal = {
  ok: false;
  // signed_out: the sign-in ended; not_shared: nothing for this email at this link; ended: the share
  // is over (with its message); failed: anything else, which keeps what was read last.
  kind: "signed_out" | "not_shared" | "ended" | "failed";
  message: string | null;
};
export type Answer = { ok: true; value: unknown } | Refusal;

const failed: Refusal = { ok: false, kind: "failed", message: null };
const object = (v: unknown): v is Record<string, unknown> =>
  typeof v === "object" && v !== null && !Array.isArray(v);

// The engine's refusal (and the share server's own, in the same shape): its code and message.
function errorOf(value: unknown): { code: unknown; message: unknown } | null {
  if (!object(value) || !object(value.result)) return null;
  const content = value.result.structuredContent;
  if (!object(content) || !object(content.error)) return null;
  return { code: content.error.code, message: content.error.message };
}

export async function guestRead(
  op: "list" | "view" | "feeds",
  body: Record<string, string>,
  signal?: AbortSignal,
): Promise<Answer> {
  let response: Response;
  try {
    response = await fetch(`/api/${op}`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
      credentials: "same-origin",
      cache: "no-store",
      // Access answers a request whose sign-in has ended with a redirect to its login page, which
      // a read must not follow: it means signed out.
      redirect: "manual",
      signal,
    });
  } catch {
    return failed;
  }
  if (response.type === "opaqueredirect" || response.status === 0)
    return { ok: false, kind: "signed_out", message: null };
  let value: unknown = null;
  try {
    value = await response.json();
  } catch {
    value = null;
  }
  if (response.ok) return value === null ? failed : { ok: true, value };
  const error = errorOf(value);
  if (response.status === 401 && error?.code === "not_signed_in")
    return { ok: false, kind: "signed_out", message: null };
  if (response.status === 404 && error?.code === "not_shared")
    return { ok: false, kind: "not_shared", message: null };
  if (response.status === 410)
    return {
      ok: false,
      kind: "ended",
      message:
        typeof error?.message === "string" && error.message.trim()
          ? error.message.trim().slice(0, 300)
          : null,
    };
  return failed;
}

// A change the page asked for, as the engine answered it: made (with its summary), or refused with the
// engine's code and words (changes_off, edits_off, not_allowed, not_declared, pending, reused,
// unknown, unrecorded, refused); or the share is gone for this guest (a read's refusal); or no answer at all
// (offline, too slow, too many, the engine away), which may be asked again with the same request.
export type WriteResult =
  | { kind: "made"; summary: string }
  | { kind: "refused"; code: string; reason: string }
  | { kind: "gone"; refusal: Refusal }
  | { kind: "unanswered"; reason: string };

const unanswered = (reason: string): WriteResult => ({
  kind: "unanswered",
  reason,
});
const noAnswer = "Couldn't reach the dashboard to make that change. Try again.";

export async function guestWrite(
  body: { share: string; request: string; name: string; change: unknown },
  signal?: AbortSignal,
): Promise<WriteResult> {
  let response: Response;
  try {
    response = await fetch("/api/write", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
      credentials: "same-origin",
      cache: "no-store",
      redirect: "manual",
      signal,
    });
  } catch {
    return unanswered(noAnswer);
  }
  if (response.type === "opaqueredirect" || response.status === 0)
    return { kind: "gone", refusal: { ok: false, kind: "signed_out", message: null } };
  let value: unknown = null;
  try {
    value = await response.json();
  } catch {
    value = null;
  }
  if (response.ok) {
    if (object(value) && value.ok === true && object(value.write)) {
      const summary = text(value.write.summary, 300) ?? "Changed.";
      return { kind: "made", summary };
    }
    if (object(value) && value.ok === false)
      return {
        kind: "refused",
        code: typeof value.code === "string" ? value.code.slice(0, 40) : "refused",
        reason: text(value.reason, 400) ?? "Nothing was changed.",
      };
    return unanswered(noAnswer);
  }
  const error = errorOf(value);
  if (response.status === 401 && error?.code === "not_signed_in")
    return { kind: "gone", refusal: { ok: false, kind: "signed_out", message: null } };
  if (response.status === 404 && error?.code === "not_shared")
    return { kind: "gone", refusal: { ok: false, kind: "not_shared", message: null } };
  if (response.status === 410)
    return {
      kind: "gone",
      refusal: {
        ok: false,
        kind: "ended",
        message:
          typeof error?.message === "string" && error.message.trim()
            ? error.message.trim().slice(0, 300)
            : null,
      },
    };
  if (response.status === 429)
    return {
      kind: "refused",
      code: typeof error?.code === "string" ? error.code.slice(0, 40) : "too_many",
      reason: "Too many changes for now. Try again in a few minutes.",
    };
  return unanswered(noAnswer);
}

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const text = (v: unknown, most: number): string | null =>
  typeof v === "string" && v.trim() && v.length <= most ? v.trim() : null;
const time = (v: unknown): string | null =>
  typeof v === "string" && v.length <= 40 && Number.isFinite(Date.parse(v))
    ? v
    : null;

export interface ShareSummary {
  id: string;
  title: string;
  from: string;
  endsAt: string;
}
export interface ShareList {
  email: string;
  shares: ShareSummary[];
}
// One part of the dashboard's layout as a guest is told it: where it sits on the 12 by 12 grid and
// its kind, with no focus and no dashboard. Only the page is shared.
export interface SharedPart {
  id: string;
  kind: string;
  x: number;
  y: number;
  w: number;
  h: number;
}
export interface SharedView {
  // changes: whether the page may offer its own writes to this guest now (the share's guest changes
  // on, and everything they need); the engine checks each write whatever this says.
  share: ShareSummary & { firstVisit: boolean; changes: boolean };
  page: {
    version: number;
    title: string;
    html: string;
    controls: Control[];
    layout: { parts: SharedPart[] } | null;
  };
}
export interface SharedFeeds {
  version: number;
  asOf: string;
  feeds: Record<string, FeedPayload>;
}

function summary(v: unknown): ShareSummary | null {
  if (!object(v)) return null;
  const id = typeof v.id === "string" && uuid.test(v.id) ? v.id : null;
  const title = text(v.title, 200),
    from = text(v.from, 60),
    endsAt = time(v.endsAt);
  return id && title && from && endsAt ? { id, title, from, endsAt } : null;
}

export function cleanList(v: unknown): ShareList | null {
  if (!object(v) || !Array.isArray(v.shares)) return null;
  const email = text(v.email, 320);
  if (!email) return null;
  return {
    email,
    shares: v.shares
      .slice(0, 100)
      .map(summary)
      .filter((s): s is ShareSummary => s !== null),
  };
}

const partKinds = [
  "page",
  "map",
  "glucose",
  "recovery",
  "training",
  "changed",
  "insights",
  "card",
];
const cell = (v: unknown, least: number) =>
  Number.isInteger(v) && (v as number) >= least && (v as number) <= 12;
function part(v: unknown): SharedPart | null {
  if (
    !object(v) ||
    typeof v.id !== "string" ||
    !v.id ||
    v.id.length > 40 ||
    typeof v.kind !== "string" ||
    !partKinds.includes(v.kind) ||
    !cell(v.x, 0) ||
    !cell(v.y, 0) ||
    !cell(v.w, 1) ||
    !cell(v.h, 1) ||
    (v.x as number) + (v.w as number) > 12 ||
    (v.y as number) + (v.h as number) > 12
  )
    return null;
  return {
    id: v.id,
    kind: v.kind,
    x: v.x as number,
    y: v.y as number,
    w: v.w as number,
    h: v.h as number,
  };
}

// A view of this share (its id must be the one asked for).
export function cleanView(v: unknown, id: string): SharedView | null {
  if (!object(v) || !object(v.share) || !object(v.page)) return null;
  const share = summary(v.share);
  if (!share || share.id !== id) return null;
  const page = v.page;
  const title = text(page.title, 200);
  if (
    !title ||
    !Number.isInteger(page.version) ||
    (page.version as number) < 1 ||
    typeof page.html !== "string" ||
    page.html.length > maxPage
  )
    return null;
  const parts =
    object(page.layout) && Array.isArray(page.layout.parts)
      ? page.layout.parts
          .slice(0, 24)
          .map(part)
          .filter((p): p is SharedPart => p !== null)
      : [];
  return {
    share: {
      ...share,
      firstVisit: v.share.firstVisit === true,
      changes: v.share.changes === true,
    },
    page: {
      version: page.version as number,
      title,
      html: page.html,
      controls: controlManifest(page.controls) ? page.controls : [],
      layout: parts.length ? { parts } : null,
    },
  };
}

export function cleanFeeds(v: unknown): SharedFeeds | null {
  if (
    !object(v) ||
    !Number.isInteger(v.version) ||
    (v.version as number) < 1 ||
    !object(v.feeds)
  )
    return null;
  const asOf = time(v.asOf);
  if (!asOf) return null;
  // Own properties only, whatever a feed is named.
  const feeds = Object.fromEntries(
    Object.entries(v.feeds).filter(
      ([, payload]) => object(payload) && typeof payload.kind === "string",
    ),
  ) as Record<string, FeedPayload>;
  return { version: v.version as number, asOf, feeds };
}
