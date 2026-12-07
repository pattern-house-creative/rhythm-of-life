import { useEffect, useRef, useState } from "react";
import type {
  Memory,
  MemoryWork,
  ReleaseCall,
  TicketControls,
  TicketWritten,
  WorkState,
} from "./memories";
import {
  ticketLineMax,
  ticketNoteMax,
  workStateNames,
  workTypeNames,
} from "./memories";
import { requestId } from "./studioProtocol";

// A ticket's own view in Memories (docs/dev/agent-team.md, A ticket in Memories): the Projects card's controls on the ticket the
// view has open, each offered and refused where the card offers and refuses it, in the card's words (app_memories op ticket gives
// them, read from the same functions as the projects feed's card), and each sending the card's own write (ticket_status,
// ticket_delete, ticket_close, ticket_note, ticket_grill). The status menu is the state on the "Work item:" line itself, and
// asks before it sends, saying what the change ends and what it leaves; Close and Grill it show under it where the card shows
// them. The view places the note's box where Add an update's was, and Forget… on a ticket asks as the menu's Delete does and
// sends the same write. No Good to go here: approvals stay on the Projects board. One continuous page: nothing pops up, every
// step opens in place and closes back to the line. Done and Close of a code ticket whose project makes public release calls
// (status.releaseCall, close.releaseCall; migration 149) wait for its call, Ready, Keep private or Pending, picked with a tap
// beside the line and sent as the write's call.

export type TicketSend = (
  request: Record<string, unknown>,
) => Promise<TicketWritten | null>;

type Choice = WorkState | "not-needed" | "delete";
const choices: readonly [Choice, string][] = [
  ["backlog", "Backlog"],
  ["ready", "Ready"],
  ["active", "Active"],
  ["review", "In review"],
  ["done", "Done…"],
  ["cancelled", "Cancelled…"],
  ["not-needed", "Not needed…"],
  ["delete", "Delete…"],
];
const lines: Partial<Record<Choice, string>> = {
  done: "What did it deliver? One line, kept as its summary.",
  cancelled: "Why was it dropped? One line, kept as its summary.",
  "not-needed": "Why isn't it needed? One line, kept as its summary.",
};
const named = (c: Choice) =>
  (choices.find(([k]) => k === c)?.[1] ?? c).replace("…", "");
const finalChoice = (c: Choice) =>
  c === "done" || c === "cancelled" || c === "not-needed" || c === "delete";
// How long a Close waits with Undo before it is sent, as the card's does.
export const closeGrace = 5000;

// The public release call, as the card names each and says what it means once picked.
const callChoices: readonly [ReleaseCall, string, string][] = [
  ["ready", "Ready", "Public-safe: it waits in the Releases queue."],
  ["private", "Keep private", "It stays private and never waits to go out."],
  ["pending", "Pending", "Its project lead settles it at its next batch."],
];
const callNamed = (c: ReleaseCall) =>
  callChoices.find(([k]) => k === c)?.[1] ?? c;

// The call's three presses, one pressed, and what it means; a press picks it, the go button sends it.
function CallPick({
  call,
  onPick,
  disabled,
}: {
  call: ReleaseCall | null;
  onPick: (c: ReleaseCall) => void;
  disabled: boolean;
}) {
  return (
    <fieldset className="memory-ticket-call">
      <legend>Public release call</legend>
      <span className="memory-row">
        {callChoices.map(([key, words]) => (
          <button
            key={key}
            type="button"
            aria-pressed={call === key}
            disabled={disabled}
            onClick={() => onPick(key)}
          >
            {words}
          </button>
        ))}
      </span>
      <span className="memory-hint">
        {call
          ? callChoices.find(([k]) => k === call)![2]
          : "It changed code, so pick one before it is Done."}
      </span>
    </fieldset>
  );
}

// What a change to the trash asks, and what it ends and leaves, as the card's Delete says it: the menu's Delete… and Forget… alike.
function TrashWords({
  work,
  controls,
}: {
  work: MemoryWork;
  controls: TicketControls;
}) {
  const st = controls.status!;
  const finished = work.state === "done" || work.state === "cancelled";
  return (
    <>
      <span>
        {finished
          ? "Move it to the trash? It stays there 14 days, and you can bring it back."
          : "Cancel it and move it to the trash? It stays there 14 days, Cancelled, and you can bring it back."}
      </span>
      <Ends controls={controls} to="delete" />
      {st.pieces && <span className="memory-ticket-said">{st.pieces}</span>}
    </>
  );
}

// What a change ends (the card's warning) and what it leaves: an approval never handed kept or withdrawn, a grill left running.
function Ends({ controls, to }: { controls: TicketControls; to: Choice }) {
  const st = controls.status!;
  return (
    <>
      {st.warning && (
        <span className="memory-ticket-said memory-ticket-warn">
          {st.warning}
        </span>
      )}
      {st.ends.includes("approval") && (
        <span
          className={`memory-ticket-said${finalChoice(to) ? " memory-ticket-warn" : ""}`}
        >
          {finalChoice(to)
            ? "Its Good to go is withdrawn too."
            : "Its Good to go is kept."}
        </span>
      )}
      {controls.grill?.session && to !== "backlog" && to !== "ready" && (
        <span className="memory-ticket-said">
          A grill session on it keeps running in T3.
        </span>
      )}
    </>
  );
}

// The "Work item:" line with its status menu, the step that asks before a change is sent, and Close and Grill it where the card
// shows them. Without its controls (an engine that doesn't give them, or a read that didn't come) the line reads as before.
export function TicketWork({
  memory: m,
  work: w,
  controls,
  who,
  send,
}: {
  memory: Memory;
  work: MemoryWork;
  controls: TicketControls | null;
  // Whose it is, in the view's words ("for Sam"), or "".
  who: string;
  send: TicketSend;
}) {
  const [asking, setAsking] = useState<{
    to: Choice;
    line: string;
    sending: boolean;
    call?: ReleaseCall | null;
  } | null>(null);
  const [closing, setClosing] = useState<{
    line: string;
    waiting: boolean;
    sending: boolean;
    call?: ReleaseCall | null;
  } | null>(null);
  const [grilling, setGrilling] = useState<{
    request: string;
    pending: boolean;
    said?: string;
    unknown?: boolean;
  } | null>(null);
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const lineBox = useRef<HTMLInputElement>(null);
  const closeBox = useRef<HTMLInputElement>(null);
  // Leaving the ticket with a Close still waiting sends nothing.
  useEffect(
    () => () => {
      if (timer.current) clearTimeout(timer.current);
    },
    [],
  );
  useEffect(() => {
    if (asking && !asking.sending) lineBox.current?.focus();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [asking?.to]);
  // Once the read shows the grill's session, its words stand in for the press's answer, as on the card.
  const session = controls?.grill?.session ?? null;
  useEffect(() => {
    if (session) setGrilling((g) => (g && !g.pending ? null : g));
  }, [session]);

  const st = controls?.status ?? null;
  const offered = Boolean(st?.ok);
  const words = [
    workTypeNames[w.type],
    w.priority ? `priority ${w.priority}` : "",
    who,
  ];
  if (!controls || !offered)
    return (
      <>
        <p className="memory-meta">
          Work item:{" "}
          {[
            workTypeNames[w.type],
            workStateNames[w.state].toLowerCase(),
            ...words.slice(1),
          ]
            .filter(Boolean)
            .join(" · ")}
        </p>
        {st && !st.ok && st.reason && (
          <p className="memory-hint">{st.reason}</p>
        )}
        {controls && closeAndGrill()}
      </>
    );

  // Done of a code ticket whose project makes public release calls takes its call.
  const asksCall = asking?.to === "done" && Boolean(st?.releaseCall);
  async function change() {
    if (!asking || asking.sending || !controls) return;
    const line = asking.line.trim().slice(0, ticketLineMax);
    if (lines[asking.to] && !line) return;
    if (asksCall && !asking.call) return;
    const revision = controls.status!.revision;
    const request =
      asking.to === "delete"
        ? { op: "ticket_delete", id: m.id, expected: revision }
        : {
            op: "ticket_status",
            id: m.id,
            expected: revision,
            state: asking.to === "not-needed" ? "cancelled" : asking.to,
            ...(lines[asking.to] ? { summary: line } : {}),
            ...(asksCall && asking.call ? { call: asking.call } : {}),
          };
    setAsking({ ...asking, sending: true });
    const done = await send(request);
    setAsking(done ? null : { ...asking, sending: false });
  }

  // Called as a function, not drawn as a component of its own: a component made anew each render would lose the line's focus.
  function closeAndGrill() {
    if (!controls) return null;
    const c = controls.close,
      g = controls.grill,
      setUp = controls.grillSetUp;
    // A ticket the writes can't see (held, marked wrong, ended) has every control refused in the status line's words:
    // said once, there, and nothing more drawn for Close or Grill it.
    const said = controls.status?.reason;
    const same = (x: { ok: boolean; reason: string | null } | null) =>
      Boolean(x && !x.ok && x.reason && x.reason === said);
    return (
      <>
        {c && !c.ok && c.reason && !same(c) && (
          <p className="memory-hint">{c.reason}</p>
        )}
        {c?.ok && closeControl(c.revision, Boolean(c.releaseCall))}
        {g && !same(g) && grillControl()}
        {!g &&
          (w.state === "backlog" || w.state === "ready") &&
          setUp &&
          !setUp.ok &&
          setUp.reason && <p className="memory-hint">{setUp.reason}</p>}
      </>
    );
  }

  function closeControl(revision: number, needsCall: boolean) {
    if (!closing)
      return (
        <div
          className="memory-actions memory-ticket-row"
          role="group"
          aria-label="Close it"
        >
          <button
            className="memory-ticket-go"
            onClick={() =>
              setClosing({ line: "", waiting: false, sending: false })
            }
          >
            Close
          </button>
          <span className="memory-hint">
            It waits in Review for you to close.
          </span>
        </div>
      );
    if (closing.sending)
      return <p className="memory-hint">Saving the closing summary…</p>;
    if (closing.waiting)
      return (
        <div
          className="memory-actions memory-ticket-row"
          role="group"
          aria-label="Closing"
        >
          <span className="memory-hint">
            Closing in a few seconds: “{closing.line}”
            {closing.call ? ` · ${callNamed(closing.call)}` : ""}
          </span>
          <button
            onClick={() => {
              if (timer.current) clearTimeout(timer.current);
              timer.current = null;
              setClosing({ ...closing, waiting: false });
            }}
          >
            Undo
          </button>
        </div>
      );
    const start = () => {
      const line = closing.line.trim().slice(0, ticketLineMax);
      const call = needsCall ? (closing.call ?? null) : null;
      if (!line || (needsCall && !call)) return;
      setClosing({ line, waiting: true, sending: false, call });
      timer.current = setTimeout(async () => {
        timer.current = null;
        setClosing({ line, waiting: false, sending: true, call });
        const done = await send({
          op: "ticket_close",
          id: m.id,
          expected: revision,
          summary: line,
          ...(call ? { call } : {}),
        });
        setClosing(
          done ? null : { line, waiting: false, sending: false, call },
        );
      }, closeGrace);
    };
    return (
      <form
        className="memory-edit"
        aria-label="Close it"
        onSubmit={(e) => {
          e.preventDefault();
          start();
        }}
      >
        <label htmlFor="ticket-close">
          What did it deliver? One line, kept as its summary.
        </label>
        <input
          id="ticket-close"
          ref={closeBox}
          className="memory-input"
          value={closing.line}
          maxLength={ticketLineMax}
          enterKeyHint="done"
          onChange={(e) => setClosing({ ...closing, line: e.target.value })}
          onKeyDown={(e) => {
            if (e.key === "Escape") {
              e.stopPropagation();
              setClosing(null);
            }
          }}
        />
        {needsCall && (
          <CallPick
            call={closing.call ?? null}
            disabled={false}
            onPick={(call) => setClosing({ ...closing, call })}
          />
        )}
        <div className="memory-row">
          <button type="button" onClick={() => setClosing(null)}>
            Cancel
          </button>
          <button
            type="submit"
            className="primary-action"
            disabled={!closing.line.trim() || (needsCall && !closing.call)}
          >
            Close it
          </button>
        </div>
      </form>
    );
  }

  function grillControl() {
    const g = controls!.grill!,
      s = g.session;
    if (grilling?.pending)
      return <p className="memory-hint">Starting a grill session…</p>;
    const lost =
      s?.state === "unknown"
        ? s.request
        : grilling?.unknown && !s
          ? grilling.request
          : null;
    const press = async (request: string, retry: boolean) => {
      setGrilling({ request, pending: true });
      const done = await send(
        retry
          ? { op: "ticket_grill", id: m.id, request, retry: true }
          : { op: "ticket_grill", id: m.id, request },
      );
      setGrilling(
        done
          ? {
              request: done.request ?? request,
              pending: false,
              said: done.summary,
              unknown: done.state === "unknown",
            }
          : null,
      );
    };
    if (lost)
      return (
        <div
          className="memory-actions memory-ticket-row"
          role="group"
          aria-label="Grill it"
        >
          <span className="memory-ticket-said memory-ticket-warn">
            {s?.state === "unknown" ? g.reason : grilling?.said}
          </span>
          <button onClick={() => void press(lost, true)}>Try again</button>
        </div>
      );
    // Once the read shows the session, its words; until then the press's answer, as on the card.
    if (s || grilling?.said)
      return <p className="memory-hint">{s ? g.reason : grilling!.said}</p>;
    if (!g.ok)
      return g.reason ? <p className="memory-hint">{g.reason}</p> : null;
    return (
      <div
        className="memory-actions memory-ticket-row"
        role="group"
        aria-label="Grill it"
      >
        <button onClick={() => void press(requestId(), false)}>Grill it</button>
        <span className="memory-hint">
          A T3 session asks you about this ticket, one question at a time, under
          Needs you on Agent Team. It runs in a new worktree with your leads'
          permission mode (full access unless you set another).
        </span>
      </div>
    );
  }

  const busy = Boolean(asking?.sending || closing?.waiting || closing?.sending);
  return (
    <>
      <p className="memory-meta memory-ticket-line">
        Work item: {workTypeNames[w.type]} ·{" "}
        <select
          className="memory-ticket-state"
          aria-label="Ticket status"
          value={asking?.to ?? w.state}
          disabled={busy}
          onChange={(e) => {
            const to = e.target.value as Choice;
            setAsking(
              to === w.state
                ? null
                : { to, line: asking?.line ?? "", sending: false },
            );
          }}
        >
          {choices.map(([value, text]) => (
            <option key={value} value={value}>
              {text}
            </option>
          ))}
        </select>
        {words
          .slice(1)
          .filter(Boolean)
          .map((x) => ` · ${x}`)
          .join("")}
      </p>
      {asking && controls && (
        <form
          className="memory-confirm memory-ticket-ask"
          aria-label={
            asking.to === "delete"
              ? "Move it to the trash?"
              : asking.to === "not-needed"
                ? "Mark it not needed?"
                : `Set it to ${named(asking.to)}?`
          }
          onSubmit={(e) => {
            e.preventDefault();
            void change();
          }}
        >
          {asking.to === "delete" ? (
            <TrashWords work={w} controls={controls} />
          ) : (
            <>
              <span>
                {asking.to === "not-needed"
                  ? "Mark it not needed? It is set to Cancelled."
                  : `Set it to ${named(asking.to)}?`}
              </span>
              <Ends controls={controls} to={asking.to} />
              {st!.pieces && (
                <span className="memory-ticket-said">{st!.pieces}</span>
              )}
            </>
          )}
          {lines[asking.to] && (
            <span className="memory-ticket-field">
              <label htmlFor="ticket-line">{lines[asking.to]}</label>
              <input
                id="ticket-line"
                ref={lineBox}
                className="memory-input"
                value={asking.line}
                maxLength={ticketLineMax}
                enterKeyHint="done"
                disabled={asking.sending}
                onChange={(e) => setAsking({ ...asking, line: e.target.value })}
                onKeyDown={(e) => {
                  if (e.key === "Escape") {
                    e.stopPropagation();
                    setAsking(null);
                  }
                }}
              />
            </span>
          )}
          {asksCall && (
            <CallPick
              call={asking.call ?? null}
              disabled={asking.sending}
              onPick={(call) => setAsking({ ...asking, call })}
            />
          )}
          {asking.sending ? (
            <span className="memory-ticket-said">Saving…</span>
          ) : (
            <>
              <button
                type="submit"
                className={
                  asking.to === "delete" ? "memory-danger" : "memory-ticket-go"
                }
                disabled={
                  (Boolean(lines[asking.to]) && !asking.line.trim()) ||
                  (asksCall && !asking.call)
                }
              >
                {asking.to === "delete"
                  ? "Move to the trash"
                  : asking.to === "not-needed"
                    ? "Mark not needed"
                    : `Set to ${named(asking.to)}`}
              </button>
              <button type="button" onClick={() => setAsking(null)}>
                Keep it
              </button>
            </>
          )}
        </form>
      )}
      {closeAndGrill()}
    </>
  );
}

// Forget… on a ticket: the menu's Delete, asked the same way and sent as the same write, so a ticket goes to the trash one way
// only, its lead's work, its claim and its checks ended first. Where the card would refuse it, its words and no button.
export function TicketForget({
  memory: m,
  work: w,
  controls,
  send,
  onKeep,
}: {
  memory: Memory;
  work: MemoryWork;
  controls: TicketControls | null;
  send: TicketSend;
  onKeep: () => void;
}) {
  const [sending, setSending] = useState(false);
  const st = controls?.status;
  if (!controls || !st?.ok)
    return (
      <span className="memory-confirm" role="group" aria-label="Forget it?">
        <span>
          {st?.reason ??
            "This ticket's controls didn't come, so it isn't moved to the trash from here: open it again in a moment."}
        </span>
        <button onClick={onKeep}>Keep it</button>
      </span>
    );
  return (
    <span className="memory-confirm" role="group" aria-label="Forget it?">
      <TrashWords work={w} controls={controls} />
      {sending ? (
        <span className="memory-ticket-said">Saving…</span>
      ) : (
        <>
          <button
            className="memory-danger"
            onClick={async () => {
              setSending(true);
              const done = await send({
                op: "ticket_delete",
                id: m.id,
                expected: st.revision,
              });
              if (!done) setSending(false);
            }}
          >
            Move to the trash
          </button>
          <button onClick={onKeep}>Keep it</button>
        </>
      )}
    </span>
  );
}

// The card's note in place of Add an update: a few lines in the person's own words, added to the ticket, and before it is sent
// whom it tells; words that read like instructions to an AI are refused and nothing is saved.
export function TicketNote({
  memory: m,
  controls,
  send,
  onCancel,
}: {
  memory: Memory;
  controls: TicketControls;
  send: TicketSend;
  onCancel: () => void;
}) {
  const [text, setText] = useState("");
  const [sending, setSending] = useState(false);
  const note = controls.note!;
  const said = text.trim().slice(0, ticketNoteMax);
  return (
    <form
      className="memory-edit"
      aria-label="Add a note"
      onSubmit={async (e) => {
        e.preventDefault();
        if (!said || sending) return;
        setSending(true);
        const done = await send({
          op: "ticket_note",
          id: m.id,
          expected: note.revision,
          text: said,
        });
        if (!done) setSending(false);
      }}
    >
      <label htmlFor="ticket-note">
        A note in your own words, added to the ticket.
      </label>
      <textarea
        id="ticket-note"
        value={text}
        rows={3}
        maxLength={ticketNoteMax}
        disabled={sending}
        onChange={(e) => setText(e.target.value)}
        onKeyDown={(e) => {
          if (e.key === "Enter" && (e.ctrlKey || e.metaKey) && said && !sending)
            e.currentTarget.form?.requestSubmit();
        }}
      />
      <p className="memory-hint">{note.tells}</p>
      <p className="memory-hint">
        Words that read like instructions to an AI are refused: nothing is
        saved, and the ticket's work goes on.
      </p>
      <div className="memory-row">
        <button type="button" onClick={onCancel} disabled={sending}>
          Cancel
        </button>
        <button
          type="submit"
          className="primary-action"
          disabled={!said || sending}
        >
          {sending ? "Adding the note…" : "Add note"}
        </button>
      </div>
    </form>
  );
}
