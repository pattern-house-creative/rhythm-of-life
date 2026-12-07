import { useEffect, useId, useRef, useState } from "react";
import type { FormEvent, KeyboardEvent } from "react";
import { ChevronDown } from "lucide-react";
import { undoGuestChange } from "./apiClient";
import { instanceTimeZone } from "./instance";
import {
  chosenEnd,
  dayMonth,
  emailsProblem,
  endChoices,
  changesWords,
  guestChangesBlocked,
  guestWritesWords,
  historyWords,
  localDay,
  outcomeWords,
  personLine,
  shareLine,
  typedEmails,
} from "./sharing";
import type {
  Share,
  ShareChanges,
  ShareHistoryEntry,
  SharePerson,
  SharingRequest,
  SharingStatus,
} from "./sharing";
import {
  refreshSharing,
  shareOp,
  takeFocusedShare,
  useSharing,
} from "./sharingStore";
import type { Place } from "./places";
import { askVersion } from "./versionAsk";
import "./Sharing.css";

// What is open in place of a share's buttons: the add form, the change-end form or the end confirmation. One at a time.
type Opened = { kind: "add" | "end" | "stop"; share: string };
// A share's history as read so far: whose entries (an email, or "" for everyone), its pages newest first, the cursor
// for the next (null at the oldest), and how reading the first page and the next went.
type History = {
  email: string;
  state: "reading" | "failed" | "shown";
  entries: ShareHistoryEntry[];
  next: number | null;
  more: "idle" | "reading" | "failed";
};

const lost =
  "No answer came back, so this may or may not have been done. The list is read again to show where it stands.";
const dayMs = 24 * 60 * 60_000;
// Escape closes what is open, not the whole section.
const escapes = (close: () => void) => (e: KeyboardEvent) => {
  if (e.key !== "Escape") return;
  e.preventDefault();
  e.stopPropagation();
  close();
};
const when = (iso: string, timeZone: string) =>
  new Intl.DateTimeFormat("en-GB", {
    day: "numeric",
    month: "short",
    hour: "2-digit",
    minute: "2-digit",
    timeZone,
  }).format(new Date(iso));

// Cloudflare's guest list: kept by hand, kept in step by the engine, or failing to be (design section 5).
function allowListLine(a: SharingStatus["allowList"], timeZone: string) {
  if (a.state === "off")
    return "Cloudflare’s guest list is kept by hand: add and remove each person in the Access application too.";
  if (a.state === "ok")
    return `Cloudflare’s guest list is kept in step with these shares${a.checkedAt ? `, checked ${when(a.checkedAt, timeZone)}` : ""}.`;
  return `Cloudflare’s guest list couldn’t be updated${a.reason ? `: ${a.reason.replace(/\.$/, "")}` : ""}. Until it can, add and remove people in the Access application by hand.`;
}

// Settings, live mode: Sharing (docs/dev/sharing.md). While sharing is off, what turning it on needs. On, one row per
// share ("Race Week · 2 people · ends 7 Dec · Live", or Waiting, or Ended, greyed), each opening in place: its people,
// each with when they opened it (a first open marked) and Remove; Add person, Change end, Copy link, End share and its
// history, newest first; and on a share with a newer version (every new version waits for a person), what it changes
// from the approved one (page, title, controls, feeds and stars added), View version N (that version in the app's own
// reader, as its version list opens one: nothing written) and Confirm or Keep approved version. On a share whose page
// declares writes, its guests' changes: the switch that lets them make those writes, or the reason it can't be turned on
// in its place, and in its history Undo on each change a guest made that is still there; and each of its guests' Sheet
// or Doc changes not settled (still being made, or its outcome unknown), named. Its history reads a page at a time
// (Older entries), everyone's or one person's. Every action reads the list again; a refusal shows as the engine gave
// it. Nothing opens over the section.
export function SharingSection({ go }: { go?: (place: Place | null) => void } = {}) {
  const sharing = useSharing(true);
  const [opened, setOpened] = useState<string | null>(() => takeFocusedShare());
  const [form, setForm] = useState<Opened | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [said, setSaid] = useState<Record<string, string>>({});
  const [historyOf, setHistoryOf] = useState<string | null>(null);
  const [histories, setHistories] = useState<Record<string, History>>({});
  // "opened 2 h ago" follows the clock while the section is open.
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 60_000);
    return () => clearInterval(timer);
  }, []);
  const section = useRef<HTMLElement>(null);
  // Where focus goes back to once what was open closes: the button that opened it.
  const focusBack = useRef<{ share: string; opens: string } | null>(null);
  // Read again whenever the section opens: a share may have been opened, or made on another screen, since.
  useEffect(() => {
    void refreshSharing();
  }, []);
  // A share named by the reader's "Shared with N" takes focus once the section has drawn (its heading takes it first).
  const first = useRef(opened);
  useEffect(() => {
    const id = first.current;
    if (!id) return;
    const timer = setTimeout(() => {
      const row = section.current?.querySelector<HTMLElement>(
        `[data-row="${id}"] .share-toggle`,
      );
      row?.focus({ preventScroll: true });
      row?.scrollIntoView?.({ block: "nearest" });
    }, 0);
    return () => clearTimeout(timer);
  }, []);
  useEffect(() => {
    const back = focusBack.current;
    if (!back) return;
    focusBack.current = null;
    const row = section.current?.querySelector<HTMLElement>(
      `[data-row="${back.share}"]`,
    );
    (
      row?.querySelector<HTMLElement>(`[data-opens="${back.opens}"]`) ??
      row?.querySelector<HTMLElement>(".share-toggle") ??
      section.current
    )?.focus({ preventScroll: true });
  });

  const say = (share: string, words: string) =>
    setSaid((s) => ({ ...s, [share]: words }));
  const closeForm = () => {
    if (form) focusBack.current = { share: form.share, opens: form.kind };
    setForm(null);
  };
  // A share's history from its newest entry, everyone's or one person's (the last asked for, unless named), and its
  // next page on More. Only the newest read of a share's history shows: an answer to an older one is dropped.
  const whose = useRef<Record<string, string>>({});
  const reads = useRef<Record<string, number>>({});
  const readHistory = async (share: string, email?: string) => {
    if (email !== undefined) whose.current[share] = email;
    const who = whose.current[share] ?? "";
    const n = (reads.current[share] = (reads.current[share] ?? 0) + 1);
    setHistories((h) => ({
      ...h,
      [share]: { email: who, state: "reading", entries: [], next: null, more: "idle" },
    }));
    const reply = await shareOp({ op: "history", share, ...(who ? { email: who } : {}) });
    if (reads.current[share] !== n) return;
    setHistories((h) => ({
      ...h,
      [share]:
        reply?.enabled && reply.ok && "history" in reply
          ? { email: who, state: "shown", entries: reply.history, next: reply.next, more: "idle" }
          : { email: who, state: "failed", entries: [], next: null, more: "idle" },
    }));
  };
  const readMore = async (share: string) => {
    const h = histories[share];
    if (h?.state !== "shown" || h.next === null || h.more === "reading") return;
    const n = reads.current[share];
    setHistories((all) => ({ ...all, [share]: { ...h, more: "reading" } }));
    const reply = await shareOp({
      op: "history",
      share,
      before: h.next,
      ...(h.email ? { email: h.email } : {}),
    });
    if (reads.current[share] !== n) return;
    setHistories((all) => {
      const now = all[share];
      if (now?.state !== "shown") return all;
      return {
        ...all,
        [share]:
          reply?.enabled && reply.ok && "history" in reply
            ? { ...now, entries: [...now.entries, ...reply.history], next: reply.next, more: "idle" }
            : { ...now, more: "failed" },
      };
    });
  };
  // One op, then the list read again whatever the answer; what it did shows in the row. A lost answer is never sent
  // again. True when it was done.
  const act = async (share: Share, request: SharingRequest, done: string) => {
    setBusy(share.id);
    say(share.id, "");
    const reply = await shareOp(request);
    await refreshSharing();
    setBusy(null);
    if (historyOf === share.id) void readHistory(share.id);
    if (!reply) {
      say(share.id, lost);
      return false;
    }
    if (!reply.enabled) return false;
    if (!reply.ok) {
      say(share.id, reply.reason);
      return false;
    }
    say(share.id, done);
    return true;
  };
  const actions: RowActions = {
    remove: (s, p) =>
      void act(s, { op: "remove", share: s.id, person: p.id }, `Removed ${p.email}.`),
    add: async (s, emails) => {
      const ok = await act(
        s,
        { op: "add", share: s.id, emails },
        `Added ${emails.join(", ")}. Copy the link and send it to them.`,
      );
      if (ok) closeForm();
      return ok;
    },
    changeEnd: async (s, end) => {
      const ok = await act(s, { op: "change_end", share: s.id, ...end }, "End changed.");
      if (ok) closeForm();
      return ok;
    },
    end: async (s) => {
      focusBack.current = { share: s.id, opens: "history" };
      setForm(null);
      await act(s, { op: "end", share: s.id }, "Ended. The link no longer opens it.");
    },
    confirm: (s, version) =>
      void act(
        s,
        { op: "confirm", share: s.id, version },
        `Confirmed version ${version}: guests see it now.`,
      ),
    keep: (s, version) =>
      void act(
        s,
        { op: "keep", share: s.id, version },
        `Kept version ${s.approvedVersion}: guests won’t see version ${version}.`,
      ),
    // For the version guests read, the one this row shows: a newer one confirmed since is refused, and the list read
    // again shows it.
    changes: (s, on) =>
      void act(
        s,
        { op: "changes", share: s.id, version: s.approvedVersion, on },
        on
          ? "Guests can make the page’s changes now."
          : "Guests’ changes are off. They can still read it.",
      ),
    // The dashboards route's own undo, then the history read again: a change undone shows as such there.
    undo: async (s, e) => {
      if (!e.detail.write) return;
      setBusy(s.id);
      say(s.id, "");
      const answer = await undoGuestChange(e.detail.write);
      setBusy(null);
      void readHistory(s.id);
      say(
        s.id,
        !answer
          ? "No answer came back, so the undo may or may not have been made. Its history is read again to show where it stands."
          : answer.ok
            ? `Undid ${e.detail.email ?? "the guest"}’s change.`
            : answer.reason,
      );
    },
    copyLink: async (s) => {
      try {
        await navigator.clipboard.writeText(s.link);
        say(s.id, "Link copied.");
      } catch {
        say(s.id, "Couldn’t copy here: the link is above to select.");
      }
    },
    history: (s) => {
      if (historyOf === s.id) return setHistoryOf(null);
      setHistoryOf(s.id);
      void readHistory(s.id);
    },
    historyFor: (s, email) => void readHistory(s.id, email),
    moreHistory: (s) => void readMore(s.id),
  };

  const timeZone = instanceTimeZone();
  return (
    <section
      ref={section}
      tabIndex={-1}
      className="capability-note connections sharing"
      aria-label="Sharing"
    >
      {sharing.phase === "unknown" ? (
        <p>Reading the shares…</p>
      ) : sharing.phase === "off" ? (
        <>
          <p>
            Sharing is off. When enabled, invited guests sign in with an emailed code and can read the shared dashboard.
            On eligible pages, guest changes require both Allow edits and the share’s Guests’ changes switch.
          </p>
          <p>
            Turning it on needs three things: <code>sharing.enabled: on</code>{" "}
            in <code>rhythm.yaml</code>, the share container running, and a
            Cloudflare Access application for the share address.{" "}
            <code>docs/operations.md</code> walks through each.
          </p>
        </>
      ) : (
        <>
          <p>
            Each dashboard shared with people outside the household, read only
            unless you let a share’s guests make its page’s changes. Guests
            open it at <code>{sharing.status.address}</code> and sign in
            with a one-time code Cloudflare emails them.
          </p>
          <p
            className={`allow-list ${sharing.status.allowList.state}`}
            role={sharing.status.allowList.state === "failing" ? "alert" : undefined}
          >
            {allowListLine(sharing.status.allowList, timeZone)}
          </p>
          {sharing.stale && (
            <p>
              The list couldn’t be read again, so what shows here may be out of
              date.
            </p>
          )}
          {/* A share the engine sent in a shape this page can't read is left out, never the whole list: every other
              share can still be ended, changed and have people removed. */}
          {sharing.unreadable > 0 && (
            <p className="share-unreadable" role="status">
              {sharing.unreadable === 1
                ? "1 share couldn’t be shown here, because"
                : `${sharing.unreadable} shares couldn’t be shown here, because`}{" "}
              what came back for {sharing.unreadable === 1 ? "it" : "them"} isn’t
              in a form this page reads. The others below work as usual.
            </p>
          )}
          {sharing.shares.length ? (
            <div className="share-rows">
              {sharing.shares.map((s) => (
                <ShareRow
                  key={s.id}
                  share={s}
                  status={sharing.status}
                  open={opened === s.id}
                  onToggle={() => {
                    setForm(null);
                    setOpened(opened === s.id ? null : s.id);
                  }}
                  form={form?.share === s.id ? form.kind : null}
                  onForm={(kind) => {
                    say(s.id, "");
                    setForm({ kind, share: s.id });
                  }}
                  onCloseForm={closeForm}
                  busy={busy !== null}
                  said={said[s.id] ?? ""}
                  history={
                    historyOf === s.id
                      ? (histories[s.id] ?? {
                          email: "",
                          state: "reading",
                          entries: [],
                          next: null,
                          more: "idle",
                        })
                      : null
                  }
                  timeZone={timeZone}
                  now={now}
                  actions={actions}
                  go={go}
                />
              ))}
            </div>
          ) : (
            <p>
              Nothing is shared yet. Open a dashboard and choose Share in its
              settings.
            </p>
          )}
        </>
      )}
    </section>
  );
}

interface RowActions {
  remove: (s: Share, p: SharePerson) => void;
  add: (s: Share, emails: string[]) => Promise<boolean>;
  changeEnd: (s: Share, end: { days: number } | { ends: string }) => Promise<boolean>;
  end: (s: Share) => Promise<void>;
  confirm: (s: Share, version: number) => void;
  keep: (s: Share, version: number) => void;
  copyLink: (s: Share) => Promise<void>;
  history: (s: Share) => void;
  historyFor: (s: Share, email: string) => void;
  moreHistory: (s: Share) => void;
  changes: (s: Share, on: boolean) => void;
  undo: (s: Share, e: ShareHistoryEntry) => Promise<void>;
}

// A share's guests' Sheet and Doc changes that aren't settled: each still being made, or sent to its file with no
// answer (its outcome unknown), named with who asked, the file and when, newest first. Drawn whatever the switch says
// and on an ended share too, while any is left.
function Unsettled({ changes: c, timeZone }: { changes: ShareChanges; timeZone: string }) {
  const older = c.unsettledCount - c.unsettled.length;
  return (
    <div className="share-unsettled" role="group" aria-label="Changes not settled">
      <h4>Changes not settled</h4>
      <p>
        A guest asked for each of these and it was sent to its file, but whether it was made isn’t known yet. Look at
        the file before you undo anything there or ask them to try again.
      </p>
      <ul aria-label="Changes not settled">
        {c.unsettled.map((u, i) => (
          <li key={`${u.askedAt}:${i}`}>
            <b>{u.email}</b>
            <small>
              {u.file ? `“${u.file}”` : "a file"} · {when(u.askedAt, timeZone)} · {outcomeWords[u.outcome]}
            </small>
          </li>
        ))}
      </ul>
      {older > 0 && <p>And {older} older, each in its history.</p>}
    </div>
  );
}

// A share's guest changes, below its people: what the page lets guests change, the switch, and in its place the reason
// the engine would refuse it (an ended share, a page with writes no guest may make, Allow edits off). A switch turned on
// for an older version shows as paused: guests read a newer one now, and their changes wait for the switch again. Not
// drawn for an ended share or a page with nothing to change while the switch is off.
function GuestChanges({
  share: s,
  changes: c,
  busy,
  onChanges,
}: {
  share: Share;
  changes: ShareChanges;
  busy: boolean;
  onChanges: (on: boolean) => void;
}) {
  const words = useId();
  const blocked = guestChangesBlocked(s, c);
  const paused =
    !c.on && c.forVersion !== null && c.forVersion !== s.approvedVersion;
  return (
    <div className="share-changes" role="group" aria-label="Guests’ changes">
      <h4>Guests’ changes</h4>
      <p id={words}>
        {c.writes.length
          ? `The page lets whoever uses it change ${guestWritesWords(c.writes)}. `
          : "This version’s page changes nothing. "}
        {c.on
          ? "Guests can make those changes. Each is saved under their email and shows in its history, where you can undo it."
          : paused
            ? `Paused: you let guests make version ${c.forVersion}’s changes, and they read version ${s.approvedVersion} now. They can’t change anything until you turn it on for this version.`
            : "Guests can’t make them: they only read it."}
      </p>
      {(c.on || !blocked) && (
        <button
          type="button"
          className="share-switch"
          role="switch"
          aria-checked={c.on}
          aria-describedby={words}
          disabled={busy}
          onClick={() => onChanges(!c.on)}
        >
          <span className="share-switch-track" aria-hidden="true">
            <span className="share-switch-thumb" />
          </span>
          Let guests make these changes
        </button>
      )}
      {/* While on, a reason is why the engine refuses their changes now (Allow edits turned off since). */}
      {blocked && <p className="share-changes-blocked">{blocked}</p>}
    </div>
  );
}

// Which of a history's guest changes are still there to undo: each "changed" the engine doesn't say was undone, and
// whose write has no "change_undone" among the entries read.
function undoable(history: ShareHistoryEntry[]) {
  const undone = new Set(
    history.filter((e) => e.event === "change_undone").map((e) => e.detail.write),
  );
  return (e: ShareHistoryEntry) =>
    e.event === "changed" && !!e.detail.write && e.undone !== true && !undone.has(e.detail.write);
}

function ShareRow({
  share: s,
  status,
  open,
  onToggle,
  form,
  onForm,
  onCloseForm,
  busy,
  said,
  history,
  timeZone,
  now,
  actions,
  go,
}: {
  share: Share;
  status: SharingStatus;
  open: boolean;
  onToggle: () => void;
  form: Opened["kind"] | null;
  onForm: (kind: Opened["kind"]) => void;
  onCloseForm: () => void;
  busy: boolean;
  said: string;
  history: History | null;
  timeZone: string;
  now: number;
  actions: RowActions;
  // Settings' way to another place: View version N opens the dashboard's reader at that version.
  go?: (place: Place | null) => void;
}) {
  const detail = useId();
  const whoseField = useId();
  const toggle = useRef<HTMLButtonElement>(null);
  const ended = s.state === "ended";
  const waiting = ended ? null : s.waiting;
  const canUndo: (e: ShareHistoryEntry) => boolean =
    history?.state === "shown" ? undoable(history.entries) : () => false;
  // Whose entries the history shows: everyone, or one person on the share (removed ones too).
  const emails = [...new Set(s.people.map((p) => p.email))];
  const button = (kind: Opened["kind"], words: string) => (
    <button data-opens={kind} disabled={busy} onClick={() => onForm(kind)}>
      {words}
    </button>
  );
  return (
    <div className={`share-row${ended ? " ended" : ""}`} data-row={s.id}>
      <button
        ref={toggle}
        className="share-toggle"
        aria-expanded={open}
        aria-controls={open ? detail : undefined}
        onClick={onToggle}
      >
        <span>{shareLine(s, timeZone)}</span>
        <ChevronDown size={16} aria-hidden="true" />
      </button>
      {open && (
        <div
          id={detail}
          className="share-detail"
          role="group"
          aria-label={s.title}
          onKeyDown={(e) => {
            if (e.key !== "Escape") return;
            e.preventDefault();
            e.stopPropagation();
            onToggle();
            toggle.current?.focus({ preventScroll: true });
          }}
        >
          <p>
            From {s.from}, shared {dayMonth(s.createdAt, timeZone)}. Link:{" "}
            <code>{s.link}</code>
          </p>
          {waiting && (
            <div className="share-waiting" role="group" aria-label="New version waiting">
              <p>
                <b>Version {waiting.version} waits for you.</b> Guests keep seeing version{" "}
                {s.approvedVersion} until you confirm a new one, whatever it changes.
              </p>
              <p>
                Since version {s.approvedVersion}:{" "}
                {changesWords(waiting.changes) || "nothing guests would see changed"}.
              </p>
              <div className="connection-buttons">
                {go && s.dashboard && (
                  <button
                    onClick={() => {
                      // The reader opens at this version, as its own version list opens one; nothing is written.
                      askVersion(s.dashboard!, waiting.version);
                      go({ kind: "dashboards", dashboard: s.dashboard });
                    }}
                  >
                    View version {waiting.version}
                  </button>
                )}
                <button
                  disabled={busy}
                  onClick={() => actions.confirm(s, waiting.version)}
                >
                  Confirm version {waiting.version}
                </button>
                <button
                  disabled={busy}
                  onClick={() => actions.keep(s, waiting.version)}
                >
                  Keep approved version
                </button>
              </div>
            </div>
          )}
          <h4>People</h4>
          <ul className="share-people" aria-label="People">
            {s.people.map((p) => {
              const firstJust =
                !!p.firstOpenedAt &&
                !p.removedAt &&
                now - Date.parse(p.firstOpenedAt) < dayMs;
              return (
                <li key={p.id}>
                  <span>
                    <b>{p.email}</b>
                    <small className={firstJust ? "first-open" : undefined}>
                      {personLine(p, now, timeZone)}
                    </small>
                  </span>
                  {!ended && !p.removedAt && (
                    <button
                      disabled={busy}
                      aria-label={`Remove ${p.email}`}
                      onClick={() => actions.remove(s, p)}
                    >
                      Remove
                    </button>
                  )}
                </li>
              );
            })}
          </ul>
          {!ended &&
            s.changes &&
            (s.changes.writes.length > 0 || s.changes.on) && (
              <GuestChanges
                share={s}
                changes={s.changes}
                busy={busy}
                onChanges={(on) => actions.changes(s, on)}
              />
            )}
          {s.changes && s.changes.unsettled.length > 0 && (
            <Unsettled changes={s.changes} timeZone={timeZone} />
          )}
          {form === "add" ? (
            <AddForm
              share={s}
              busy={busy}
              onAdd={(emails) => actions.add(s, emails)}
              onCancel={onCloseForm}
            />
          ) : form === "end" ? (
            <EndForm
              share={s}
              status={status}
              busy={busy}
              onSave={(end) => actions.changeEnd(s, end)}
              onCancel={onCloseForm}
            />
          ) : form === "stop" ? (
            <StopConfirm
              share={s}
              busy={busy}
              onConfirm={() => void actions.end(s)}
              onCancel={onCloseForm}
            />
          ) : (
            <div className="connection-actions" role="group" aria-label={`${s.title} actions`}>
              {!ended && button("add", "Add person")}
              {!ended && button("end", "Change end")}
              {!ended && (
                <button disabled={busy} onClick={() => void actions.copyLink(s)}>
                  Copy link
                </button>
              )}
              {!ended && button("stop", "End share")}
              <button
                data-opens="history"
                aria-expanded={history !== null}
                onClick={() => actions.history(s)}
              >
                History
              </button>
            </div>
          )}
          <small role="status">{said}</small>
          {history !== null && emails.length > 0 && (
            <div className="share-history-whose">
              <label htmlFor={whoseField}>Show</label>
              <select
                id={whoseField}
                value={history.email}
                onChange={(e) => actions.historyFor(s, e.target.value)}
              >
                <option value="">Everyone’s entries</option>
                {emails.map((m) => (
                  <option key={m} value={m}>
                    {m}
                  </option>
                ))}
              </select>
            </div>
          )}
          {history !== null &&
            (history.state === "reading" ? (
              <p>Reading its history…</p>
            ) : history.state === "failed" ? (
              <p>Its history couldn’t be read right now.</p>
            ) : history.entries.length ? (
              <ol className="share-history" aria-label="History">
                {history.entries.map((e, i) => (
                  <li key={`${e.at}:${i}`}>
                    <small>
                      <time dateTime={e.at}>{when(e.at, timeZone)}</time>
                    </small>
                    <span>{historyWords(e, timeZone)}</span>
                    {canUndo(e) && (
                      <button
                        disabled={busy}
                        aria-label={`Undo ${e.detail.email ?? "the guest"}’s change${e.detail.summary ? `: ${e.detail.summary}` : ""}`}
                        onClick={() => void actions.undo(s, e)}
                      >
                        Undo
                      </button>
                    )}
                  </li>
                ))}
              </ol>
            ) : history.email ? (
              <p>Nothing in its history for {history.email}.</p>
            ) : (
              <p>Nothing in its history yet.</p>
            ))}
          {history?.state === "shown" && history.next !== null && (
            <div className="share-history-more">
              <button
                disabled={history.more === "reading"}
                onClick={() => actions.moreHistory(s)}
              >
                {history.more === "reading" ? "Reading older entries…" : "Older entries"}
              </button>
              {history.more === "failed" && (
                <small role="status">Older entries couldn’t be read right now.</small>
              )}
            </div>
          )}
        </div>
      )}
    </div>
  );
}

function AddForm({
  share,
  busy,
  onAdd,
  onCancel,
}: {
  share: Share;
  busy: boolean;
  onAdd: (emails: string[]) => Promise<boolean>;
  onCancel: () => void;
}) {
  const [value, setValue] = useState("");
  const [note, setNote] = useState("");
  const help = useId();
  const field = useRef<HTMLInputElement>(null);
  useEffect(() => field.current?.focus({ preventScroll: true }), []);
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const emails = typedEmails(value);
    const problem = emailsProblem(emails);
    if (problem) return setNote(problem);
    setNote("");
    await onAdd(emails);
  };
  return (
    <form
      className="connection-form"
      aria-label={`Add people to ${share.title}`}
      noValidate
      onSubmit={(e) => void submit(e)}
      onKeyDown={escapes(onCancel)}
    >
      <label>
        <span>Email addresses</span>
        <input
          ref={field}
          value={value}
          inputMode="email"
          autoComplete="off"
          autoCapitalize="none"
          spellCheck={false}
          aria-describedby={help}
          onChange={(e) => setValue(e.target.value)}
        />
      </label>
      <small id={help}>One or more, with commas between them.</small>
      <div className="connection-buttons">
        <button type="submit" disabled={busy}>
          {busy ? "Adding…" : "Add"}
        </button>
        <button type="button" disabled={busy} onClick={onCancel}>
          Cancel
        </button>
      </div>
      <small role="status">{note}</small>
    </form>
  );
}

function EndForm({
  share,
  status,
  busy,
  onSave,
  onCancel,
}: {
  share: Share;
  status: SharingStatus;
  busy: boolean;
  onSave: (end: { days: number } | { ends: string }) => Promise<boolean>;
  onCancel: () => void;
}) {
  const [choice, setChoice] = useState(String(status.days));
  const [date, setDate] = useState("");
  const [note, setNote] = useState("");
  const field = useRef<HTMLSelectElement>(null);
  useEffect(() => field.current?.focus({ preventScroll: true }), []);
  const [now] = useState(() => Date.now());
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const end = chosenEnd(choice, date, status.maxDays);
    if ("error" in end) return setNote(end.error);
    setNote("");
    await onSave(end);
  };
  return (
    <form
      className="connection-form"
      aria-label={`Change when ${share.title} ends`}
      noValidate
      onSubmit={(e) => void submit(e)}
      onKeyDown={escapes(onCancel)}
    >
      <label>
        <span>Ends</span>
        <select ref={field} value={choice} onChange={(e) => setChoice(e.target.value)}>
          {endChoices(status.days, status.maxDays).map((d) => (
            <option key={d} value={String(d)}>
              In {d} days from now
            </option>
          ))}
          <option value="date">On a day…</option>
        </select>
      </label>
      {choice === "date" && (
        <label>
          <span>Last day</span>
          <input
            type="date"
            value={date}
            min={localDay(now)}
            max={localDay(now + status.maxDays * dayMs)}
            onChange={(e) => setDate(e.target.value)}
          />
        </label>
      )}
      <small>It ends {dayMonth(share.endsAt, instanceTimeZone())} now.</small>
      <div className="connection-buttons">
        <button type="submit" disabled={busy}>
          {busy ? "Saving…" : "Save end"}
        </button>
        <button type="button" disabled={busy} onClick={onCancel}>
          Cancel
        </button>
      </div>
      <small role="status">{note}</small>
    </form>
  );
}

// Ending a share, confirmed in place: never a popup.
function StopConfirm({
  share,
  busy,
  onConfirm,
  onCancel,
}: {
  share: Share;
  busy: boolean;
  onConfirm: () => void;
  onCancel: () => void;
}) {
  const keep = useRef<HTMLButtonElement>(null);
  const text = useId();
  useEffect(() => keep.current?.focus({ preventScroll: true }), []);
  return (
    <div
      className="connection-confirm"
      role="group"
      aria-label={`End ${share.title}?`}
      aria-describedby={text}
      onKeyDown={escapes(onCancel)}
    >
      <p id={text}>
        End this share? Its link stops working for everyone at once. It stays
        listed here, ended, for 30 days. Sharing the dashboard again makes a new
        link.
      </p>
      <div className="connection-buttons">
        <button disabled={busy} onClick={onConfirm}>
          {busy ? "Ending…" : "End share"}
        </button>
        <button ref={keep} disabled={busy} onClick={onCancel}>
          Keep it
        </button>
      </div>
    </div>
  );
}
