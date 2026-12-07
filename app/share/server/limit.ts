import { createHash } from "node:crypto";

// Each guest's reads through the share container: at most `most` in each window of `windowMs`
// (600 in 10 minutes, every share of theirs together: an Agent Team page reads about 45 times in ten
// minutes, its feeds every 15 seconds and its view every 2 minutes, so several tabs and devices stay
// well under it). It is a first filter only, as high as the engine's overall cap per verified email
// (600), so it never refuses a guest the engine would let read. Past it, the guest waits for the
// window to end. Kept in memory only, so
// a restart forgets it. At most `keep` guests are counted at once: when that many have a window still
// running, a new guest is refused until one ends, rather than an old one forgotten, so a flood of
// made-up keys can never reset a real guest's count. The engine keeps its own limit behind this one,
// on verified emails (docs/dev/sharing.md).
export class ReadLimit {
  private readonly counts = new Map<string, { start: number; count: number }>();
  constructor(
    readonly most = 600,
    readonly windowMs = 600_000,
    readonly keep = 10_000,
  ) {}

  // null: the read may go ahead; a number: the seconds until this guest may read again.
  take(guest: string, now = Date.now()): number | null {
    let entry = this.counts.get(guest);
    if (!entry || now - entry.start >= this.windowMs) {
      this.counts.delete(guest);
      if (this.counts.size >= this.keep) {
        // Only windows that have ended make room; none ended, and the new guest waits.
        for (const [key, kept] of this.counts)
          if (now - kept.start >= this.windowMs) this.counts.delete(key);
        if (this.counts.size >= this.keep) {
          let soonest = Infinity;
          for (const kept of this.counts.values()) soonest = Math.min(soonest, kept.start + this.windowMs);
          return Math.max(1, Math.ceil((soonest - now) / 1000));
        }
      }
      entry = { start: now, count: 0 };
      this.counts.set(guest, entry);
    }
    if (entry.count >= this.most)
      return Math.max(1, Math.ceil((entry.start + this.windowMs - now) / 1000));
    entry.count += 1;
    return null;
  }
}

// Who a guest is, for counting their reads and nothing else: the email the Access token's payload
// names, read without checking its signature (the engine checks the token; a forged one is refused
// there, and only ever counted here), else the whole token. Only a SHA-256 of either is kept.
export function guestKey(token: string): string {
  let email: unknown = null;
  try {
    const payload = token.split(".")[1] ?? "";
    email = (
      JSON.parse(Buffer.from(payload, "base64url").toString("utf8")) as {
        email?: unknown;
      }
    ).email;
  } catch {
    email = null;
  }
  const who =
    typeof email === "string" && email.length <= 320 && email.includes("@")
      ? `email:${email.trim().toLowerCase()}`
      : `token:${token}`;
  return createHash("sha256").update(who).digest("hex");
}
