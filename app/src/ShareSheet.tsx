import { useEffect, useId, useRef, useState } from "react";
import type { FormEvent, KeyboardEvent } from "react";
import { Copy, Mail, Send, Share2, Users } from "lucide-react";
import type { Dashboard } from "./dashboards";
import { instance, instanceTimeZone } from "./instance";
import {
  chosenEnd,
  currentPeople,
  emailsProblem,
  endChoices,
  feedsWords,
  fromProblem,
  invite,
  inviteMail,
  localDay,
  longDay,
  peopleWords,
  typedEmails,
} from "./sharing";
import {
  keepShareDraft,
  refreshSharing,
  shareDraft,
  shareOp,
} from "./sharingStore";
import type { ShareDraft, SharingState } from "./sharingStore";
import "./Sharing.css";

const dayMs = 24 * 60 * 60_000;
const lost =
  "No answer came back, so this may or may not have been shared. Settings → Sharing shows where it stands.";

// Share, in a dashboard's settings menu beside Allow edits (design section 7), only while sharing is on and only where
// the host offers it (never the launcher's reader, never Studio). It opens in place in the menu, as Allow edits does:
// what a guest will see, who, until when and from whom, then the link and the invite to copy, email or send. A
// dashboard already shared reads "Shared with N" and opens that share in Settings → Sharing instead.
export function ShareItem({
  dashboard,
  sharing,
  openShare,
}: {
  dashboard: Dashboard;
  sharing: Extract<SharingState, { phase: "on" }>;
  openShare: (share: string) => void;
}) {
  const kept = shareDraft(dashboard.id);
  const [open, setOpen] = useState(kept?.open ?? false);
  const [who, setWho] = useState(kept?.who ?? "");
  const [from, setFrom] = useState(
    kept?.from ?? instance().people[0]?.name ?? "",
  );
  const [ends, setEnds] = useState(kept?.ends ?? String(sharing.status.days));
  const [date, setDate] = useState(kept?.date ?? "");
  const [made, setMade] = useState<ShareDraft["made"]>(kept?.made ?? null);
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState("");
  // Today, for the date field's range.
  const [now] = useState(() => Date.now());
  const sheetId = useId();
  const whoHelp = useId();
  const trigger = useRef<HTMLButtonElement>(null);
  const first = useRef<HTMLInputElement>(null);
  const shared = useRef<HTMLParagraphElement>(null);
  // Kept as it is now, for the menu opened again (sharingStore.ts).
  useEffect(() => {
    keepShareDraft(
      dashboard.id,
      open || made ? { open, who, from, ends, date, made } : null,
    );
  }, [dashboard.id, open, who, from, ends, date, made]);
  const opened = open && !made;
  useEffect(() => {
    if (opened) first.current?.focus({ preventScroll: true });
  }, [opened]);
  const madeId = made?.share.id;
  useEffect(() => {
    if (madeId) shared.current?.focus({ preventScroll: true });
  }, [madeId]);

  const existing = sharing.shares.find(
    (s) => s.dashboard === dashboard.id && s.state !== "ended",
  );
  const timeZone = instanceTimeZone();

  if (made) {
    const { subject, body } = invite({
      from: made.from,
      title: made.share.title,
      link: made.share.link,
      endsAt: made.share.endsAt,
      timeZone,
    });
    const copy = async () => {
      try {
        await navigator.clipboard.writeText(body);
        setNote("Invite copied.");
      } catch {
        setNote("Couldn’t copy here: select the invite below and copy it.");
      }
    };
    const send = async () => {
      try {
        await navigator.share({ title: subject, text: body });
      } catch {
        // Dismissed, or the device couldn't: the invite is still here to copy.
      }
    };
    return (
      <section
        className="dashboard-edit-sheet share-sheet"
        aria-label={`Shared ${made.share.title}`}
      >
        <p ref={shared} tabIndex={-1}>
          <b>
            Shared with {peopleWords(currentPeople(made.share).length)}
          </b>{" "}
          until {longDay(made.share.endsAt, timeZone)}.
        </p>
        <p className="share-link">
          <a href={made.share.link} target="_blank" rel="noreferrer noopener">
            {made.share.link}
          </a>
        </p>
        <div className="share-buttons">
          <button type="button" onClick={() => void copy()}>
            <Copy size={15} aria-hidden="true" /> Copy invite
          </button>
          <a href={inviteMail(made.emails, subject, body)}>
            <Mail size={15} aria-hidden="true" /> Email it
          </a>
          {typeof navigator.share === "function" && (
            <button type="button" onClick={() => void send()}>
              <Send size={15} aria-hidden="true" /> Send…
            </button>
          )}
        </div>
        <textarea
          className="share-invite"
          aria-label="Invite"
          readOnly
          rows={7}
          value={body}
        />
        <small role="status">{note}</small>
        <button
          type="button"
          onClick={() => {
            setMade(null);
            setNote("");
          }}
        >
          Done
        </button>
      </section>
    );
  }

  if (existing)
    return (
      <button type="button" onClick={() => openShare(existing.id)}>
        <Users size={16} aria-hidden="true" />
        Shared with {currentPeople(existing).length}
      </button>
    );

  const titleOf = (star?: string) =>
    dashboard.stars.find((s) => s.graphId === star)?.title ?? null;
  const seen = dashboard.feeds.length
    ? feedsWords(
        dashboard.feeds.map((f) => ({
          name: f.name,
          kind: f.kind,
          star: f.star ?? null,
          title: titleOf(f.star),
          log: f.log,
        })),
      )
    : "The page alone: it reads no feeds.";
  const { days, maxDays } = sharing.status;
  // Escape closes the sheet, not the whole menu, and focus goes back to Share.
  const escape = (e: KeyboardEvent) => {
    if (e.key !== "Escape") return;
    e.preventDefault();
    e.stopPropagation();
    setOpen(false);
    setNote("");
    trigger.current?.focus({ preventScroll: true });
  };
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const emails = typedEmails(who);
    const problem = emailsProblem(emails) ?? fromProblem(from);
    if (problem) return setNote(problem);
    const end = chosenEnd(ends, date, maxDays);
    if ("error" in end) return setNote(end.error);
    setBusy(true);
    setNote("");
    // Exactly the version this sheet describes: guests read it, and every newer one waits for Confirm.
    const reply = await shareOp({
      op: "make",
      dashboard: dashboard.id,
      version: dashboard.version,
      emails,
      from: from.trim(),
      ...end,
    });
    setBusy(false);
    void refreshSharing();
    if (!reply) return setNote(lost);
    if (!reply.enabled) return setNote("Sharing is off now.");
    if (!reply.ok) return setNote(reply.reason);
    if ("share" in reply) {
      setMade({ share: reply.share, from: from.trim(), emails });
      setOpen(false);
    }
  };
  return (
    <>
      <button
        ref={trigger}
        type="button"
        aria-expanded={open}
        aria-controls={open ? sheetId : undefined}
        onClick={() => {
          setOpen(!open);
          setNote("");
        }}
      >
        <Share2 size={16} aria-hidden="true" />
        Share
      </button>
      {open && (
        <section
          id={sheetId}
          className="dashboard-edit-sheet share-sheet"
          aria-label="Share this dashboard"
          onKeyDown={escape}
        >
          <h3 className="share-heading">What they’ll see</h3>
          <p className="share-seen">{seen}</p>
          <p className="edit-scope">
            Everything version {dashboard.version}’s page shows, live. Its map,
            tiles and cards aren’t shared. They can’t change anything.
          </p>
          <p className="edit-scope">
            {dashboard.version !== dashboard.latest
              ? `This isn’t the newest version: guests see version ${dashboard.version}, and versions after it, ${dashboard.latest} included, wait for your Confirm in Settings › Sharing.`
              : "A later version waits for your Confirm in Settings › Sharing before guests see it."}
          </p>
          <form
            className="share-form"
            noValidate
            onSubmit={(e) => void submit(e)}
          >
            <label>
              <span>Who</span>
              <input
                ref={first}
                value={who}
                inputMode="email"
                autoComplete="off"
                autoCapitalize="none"
                spellCheck={false}
                aria-describedby={whoHelp}
                onChange={(e) => setWho(e.target.value)}
              />
            </label>
            <small id={whoHelp}>
              One or more email addresses, with commas between them.
            </small>
            <label>
              <span>Ends</span>
              <select value={ends} onChange={(e) => setEnds(e.target.value)}>
                {endChoices(days, maxDays).map((d) => (
                  <option key={d} value={String(d)}>
                    In {d} days
                  </option>
                ))}
                <option value="date">On a day…</option>
              </select>
            </label>
            {ends === "date" && (
              <label>
                <span>Last day</span>
                <input
                  type="date"
                  value={date}
                  min={localDay(now)}
                  max={localDay(now + maxDays * dayMs)}
                  onChange={(e) => setDate(e.target.value)}
                />
              </label>
            )}
            <label>
              <span>From</span>
              <input
                value={from}
                maxLength={60}
                autoComplete="off"
                onChange={(e) => setFrom(e.target.value)}
              />
            </label>
            <button type="submit" disabled={busy}>
              {busy ? "Sharing…" : "Share"}
            </button>
            <small role="status">{note}</small>
          </form>
        </section>
      )}
    </>
  );
}
