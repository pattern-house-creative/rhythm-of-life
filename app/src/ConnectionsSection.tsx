import { useCallback, useEffect, useId, useRef, useState } from "react";
import type { FormEvent, KeyboardEvent } from "react";
import { changeConnection, loadCollections, loadConnections } from "./apiClient";
import { forgetSignIn, pendingSignIn, releaseReturn, takeReturn } from "./t3Return";
import { MapForm, SignInForm } from "./RuntimeConnections";
import { stamp } from "./health";
import { instance, personName } from "./instance";
import {
  arranged,
  awaitingLine,
  canOperate,
  connectorOf,
  credentialMax,
  dataLine,
  healthLine,
  labelMax,
  modeWords,
  runtimeLines,
  turnOn,
  whoseName,
} from "./connections";
import type {
  Collection,
  Connection,
  ConnectionMode,
  ConnectionReply,
  ConnectionRequest,
  ConnectionsList,
  ConnectionsOverview,
  Connector,
} from "./connections";

// What is open in place of a row's buttons: the connect form under a provider, or a connection's rename form, new-key
// form or disconnect confirmation. One at a time.
type Opened = { kind: "connect" | "rename" | "rotate" | "disconnect" | "signin" | "map"; row: string };
// The change under way, for its button's words; every button waits while one runs.
type Busy = {
  row: string;
  op: ConnectionRequest["op"];
  mode: ConnectionMode | null;
} | null;

const lost =
  "No answer came back, so this may or may not have been done. The list is read again to show where it stands.";
const outcome = (answer: ConnectionReply, done: string) =>
  !answer.available ? lost : answer.ok ? done : answer.reason;
const keyLabel = (k: Connector | null) => k?.credential?.label.trim() || "Key";
const providerRow = (id: string) => `provider:${id}`;
// Escape closes what is open in a row, not the whole panel.
const escapes = (close: () => void) => (e: KeyboardEvent) => {
  if (e.key !== "Escape") return;
  e.stopPropagation();
  close();
};

// Settings, live mode: Connections (docs/dev/connectors.md). Each live connection with whose it is, its mode,
// its health (how it was checked, when and why) on one line and its data's age (when it last synced, how many records,
// the newest reading, a failed listing) on another; each installed provider with its version and protocol and a way
// to connect an account to it; and the built-in adapters and plugins rhythm.yaml doesn't turn on. A connection of an
// installed provider can be checked, turned on or paused, allowed to act or stopped, renamed, given a new key or
// disconnected, all here in the panel: forms and the disconnect confirmation open in place, and nothing opens over it.
// One rhythm.yaml manages is shown and checked, never changed here. After every change the list is read again. A key
// goes in and never comes back out: the page shows states, times, counts and the names people chose.
export function Connections({
  load = loadConnections,
  ask = changeConnection,
  collections = loadCollections,
}: {
  load?: (signal?: AbortSignal) => Promise<ConnectionsList>;
  collections?: () => Promise<Collection[] | null>;
  ask?: (
    request: ConnectionRequest,
    signal?: AbortSignal,
  ) => Promise<ConnectionReply>;
}) {
  const [list, setList] = useState<ConnectionsList | null>(null);
  const [opened, setOpened] = useState<Opened | null>(() => {
    const attempt = pendingSignIn();
    return attempt ? { kind: "signin", row: attempt.row } : null;
  });
  const [busy, setBusy] = useState<Busy>(null);
  const [said, setSaid] = useState<Record<string, string>>({});
  const [notice, setNotice] = useState("");
  const [stale, setStale] = useState(false);
  // Where focus goes back to once what was open in a row closes: the button that opened it.
  const focusBack = useRef<Opened | null>(null);
  const section = useRef<HTMLElement>(null);
  const live = useRef(new AbortController());
  useEffect(() => {
    const abort = new AbortController();
    live.current = abort;
    load(abort.signal).then(
      (answer) => {
        if (!abort.signal.aborted) setList(answer);
      },
      () => {
        if (!abort.signal.aborted) setList({ available: false });
      },
    );
    return () => abort.abort();
  }, [load]);
  // Once what was open closes, focus goes back to the button that opened it, or to the section when its row is gone (a
  // connection disconnected), so it never falls out of the panel. Checked after every render, once the row is drawn
  // without what was open.
  useEffect(() => {
    const back = focusBack.current;
    if (!back) return;
    focusBack.current = null;
    const row = [
      ...(section.current?.querySelectorAll<HTMLElement>("[data-row]") ?? []),
    ].find((r) => r.dataset.row === back.row);
    (
      row?.querySelector<HTMLElement>(`[data-opens="${back.kind}"]`) ??
      row?.querySelector<HTMLElement>("button:not(:disabled)") ??
      section.current
    )?.focus({ preventScroll: true });
  });

  const close = () => {
    if (opened) focusBack.current = opened;
    setOpened(null);
  };
  // Cancelled: what was open closes, and what the row said before goes with it.
  const cancel = () => {
    if (opened?.kind === "signin") forgetSignIn();
    if (opened) setSaid((s) => ({ ...s, [opened.row]: "" }));
    close();
  };

  // One change, then the list read again, whatever the answer: what it did shows in the rows. A lost answer is never
  // sent again.
  const change = useCallback(
    async (row: string, request: ConnectionRequest) => {
      const signal = live.current.signal;
      setBusy({
        row,
        op: request.op,
        mode: request.op === "mode" ? request.mode : null,
      });
      setSaid((s) => ({ ...s, [row]: "" }));
      setNotice("");
      const answer = await ask(request, signal).catch(
        () => ({ available: false }) as const,
      );
      if (signal.aborted) return null;
      const next = await load(signal).catch(
        () => ({ available: false }) as const,
      );
      if (signal.aborted) return null;
      if (next.available) setList(next);
      setStale(!next.available);
      setBusy(null);
      return answer;
    },
    [ask, load],
  );
  const say = (row: string, words: string) =>
    setSaid((s) => ({ ...s, [row]: words }));

  const check = async (c: Connection) => {
    const answer = await change(c.id, { op: "check", connection: c.id });
    if (answer) say(c.id, outcome(answer, "Checked just now."));
  };
  const setMode = async (c: Connection, mode: ConnectionMode, done: string) => {
    const answer = await change(c.id, { op: "mode", connection: c.id, mode });
    if (answer) say(c.id, outcome(answer, done));
  };
  const rename = async (c: Connection, label: string) => {
    const answer = await change(c.id, {
      op: "rename",
      connection: c.id,
      label,
    });
    if (!answer) return false;
    const ok = answer.available && answer.ok;
    if (ok) close();
    say(c.id, outcome(answer, "Renamed."));
    return ok;
  };
  const rotate = async (c: Connection, credential: string) => {
    const answer = await change(c.id, {
      op: "rotate",
      connection: c.id,
      credential,
    });
    if (!answer) return false;
    const ok = answer.available && answer.ok;
    if (ok) close();
    say(c.id, outcome(answer, "New key saved: it opens the same account."));
    return ok;
  };
  const disconnect = async (c: Connection) => {
    const answer = await change(c.id, { op: "disconnect", connection: c.id });
    if (!answer) return;
    close();
    if (answer.available && answer.ok)
      setNotice(
        `Disconnected ${c.label}. Its key is forgotten, and its records leave the map at the next pass.`,
      );
    else if (!answer.available) setNotice(lost);
    else say(c.id, answer.reason);
  };
  // A T3 environment: its sign-in begun (new, or again for a connection) and finished, its projects read and mapped.
  const signIn = (row: string, label: string, subject: string, address: string, again: Connection | null) =>
    change(row, again ? { op: "reauth", connection: again.id } : { op: "signin", connector: "t3", label, subject, address });
  const finish = async (row: string, id: string, returned: string) => {
    const answer = await change(row, { op: "finish", signIn: id, returned });
    if (answer?.available && answer.ok) {
      close();
      setNotice(
        "connection" in answer && answer.connection
          ? `Signed in to ${answer.connection.label}. Map its T3 projects, then turn it on.`
          : "Signed in.",
      );
    }
    return answer;
  };
  useEffect(() => {
    if (!list?.available) return;
    const back = takeReturn();
    if (!back) return;
    // A single-use navigation callback from outside React replaces the pending form.
    // eslint-disable-next-line react/set-state-in-effect
    setOpened(null);
    if ("message" in back) { setNotice(back.message); return; }
    if (back.attempt.expires <= Date.now()) {
      releaseReturn();
      setNotice("This sign-in has expired. Start it again.");
      return;
    }
    void change(back.attempt.row, { op: "finish", signIn: back.attempt.id, returned: back.url }).then(answer => {
      if (!answer) return;
      const name = answer.available && answer.ok && "connection" in answer ? answer.connection?.label : null;
      setNotice(outcome(answer, name ? "Signed in to " + name + "." : "Signed in."));
    }).finally(releaseReturn);
  }, [list, change]);
  const projects = (c: Connection) => change(c.id, { op: "projects", connection: c.id });
  const map = (c: Connection, project: string, collection: string) =>
    change(c.id, { op: "map", connection: c.id, project, collection });
  const connect = async (
    k: Connector,
    label: string,
    subject: string,
    credential: string,
  ) => {
    const row = providerRow(k.id);
    const answer = await change(row, {
      op: "connect",
      connector: k.id,
      label,
      subject,
      credential,
    });
    if (!answer) return false;
    if (answer.available && answer.ok) {
      close();
      setNotice(
        `Connected ${("connection" in answer ? answer.connection?.label : null) ?? label}. It stays paused until you turn it on.`,
      );
      return true;
    }
    say(row, outcome(answer, ""));
    return false;
  };

  return (
    <section
      ref={section}
      tabIndex={-1}
      className="capability-note connections"
      aria-label="Connections"
    >
      {list === null ? (
        <p>Reading the connections…</p>
      ) : !list.available ? (
        <p>
          Connections can’t be read right now. An engine older than this app,
          or one with its connector host turned off, doesn’t have them;{" "}
          <code>./rhythm connector list</code> shows them too.
        </p>
      ) : (
        <Overview
          overview={list}
          opened={opened}
          busy={busy}
          said={said}
          notice={notice}
          stale={stale}
          onOpen={(o) => {
            setSaid((s) => ({ ...s, [o.row]: "" }));
            setOpened(o);
          }}
          onClose={cancel}
          actions={{ check, setMode, rename, rotate, disconnect, connect, signIn, finish, projects, map, collections }}
        />
      )}
    </section>
  );
}

interface Actions {
  check: (c: Connection) => Promise<void>;
  setMode: (c: Connection, mode: ConnectionMode, done: string) => Promise<void>;
  rename: (c: Connection, label: string) => Promise<boolean>;
  rotate: (c: Connection, credential: string) => Promise<boolean>;
  disconnect: (c: Connection) => Promise<void>;
  connect: (
    k: Connector,
    label: string,
    subject: string,
    credential: string,
  ) => Promise<boolean>;
  signIn: (row: string, label: string, subject: string, address: string, again: Connection | null) => Promise<ConnectionReply | null>;
  finish: (row: string, signIn: string, returned: string) => Promise<ConnectionReply | null>;
  projects: (c: Connection) => Promise<ConnectionReply | null>;
  map: (c: Connection, project: string, collection: string) => Promise<ConnectionReply | null>;
  collections: () => Promise<Collection[] | null>;
}
interface RowState {
  opened: Opened | null;
  busy: Busy;
  said: Record<string, string>;
  onOpen: (o: Opened) => void;
  onClose: () => void;
  actions: Actions;
}

function Overview({
  overview,
  notice,
  stale,
  ...row
}: RowState & {
  overview: ConnectionsOverview;
  notice: string;
  stale: boolean;
}) {
  const { providers, off } = arranged(overview);
  const t3 = overview.connectors.find((k) => k.origin === "runtime" && k.id === "t3");
  return (
    <>
      <p>
        Each account Rhythm reads, with its health apart from how fresh its
        data is. A key entered here goes to the engine and is never shown
        again.
      </p>
      <p className="connections-notice" role="status">
        {notice}
      </p>
      {stale && (
        <p>
          The list couldn’t be read again, so what shows here may be out of
          date.
        </p>
      )}
      <h4>Connected accounts</h4>
      {overview.connections.length ? (
        <div className="sources-list">
          {overview.connections.map((c) => (
            <ConnectionRow
              key={c.id}
              c={c}
              connector={connectorOf(overview, c)}
              {...row}
            />
          ))}
        </div>
      ) : (
        <p>
          No account is connected yet.
          {providers.length
            ? " Connect one to an installed provider below."
            : ""}
        </p>
      )}
      <h4>Installed providers</h4>
      {providers.length ? (
        <div className="sources-list">
          {providers.map((k) => (
            <ProviderRow key={k.id} k={k} {...row} />
          ))}
        </div>
      ) : (
        <p>
          None yet. An operator installs one on the server with{" "}
          <code>./rhythm connector install &lt;folder&gt;</code>.
        </p>
      )}
      {t3 && <RuntimeRow k={t3} {...row} />}
      {off.length > 0 && (
        <>
          <h4>Not turned on</h4>
          <ul className="connections-off">
            {off.map((k) => {
              const how = turnOn(k);
              return (
                <li key={k.id}>
                  <b>{k.name}</b>: turn it on with <code>{how.command}</code>
                  {how.where ? ` ${how.where}` : ""}.
                </li>
              );
            })}
          </ul>
        </>
      )}
    </>
  );
}

// Agent runtimes: a T3 Code environment connects with T3's own sign-in (docs/dev/agent-sessions.md).
function RuntimeRow({ k, opened, busy, onOpen, onClose, actions }: RowState & { k: Connector }) {
  const row = providerRow(k.id);
  const open = opened?.row === row && opened.kind === "signin";
  return (
    <>
      <h4>Agent runtimes</h4>
      <div className="sources-list">
        <div data-row={row}>
          <span>
            <b>{k.name}</b>
            <small>
              Watch the sessions of a T3 environment on Agent Team, and steer, interrupt or launch them where its
              sign-in allows.
            </small>
          </span>
          <span className="source-status">BUILT IN</span>
          <div className="connection-actions">
            {open ? (
              <SignInForm
                connection={null}
                busy={busy !== null}
                onStart={(label, subject, address) => actions.signIn(row, label, subject, address, null)}
                onFinish={(id, returned) => actions.finish(row, id, returned)}
                onCancel={onClose}
              />
            ) : (
              <button data-opens="signin" disabled={busy !== null || opened !== null} onClick={() => onOpen({ kind: "signin", row })}>
                Connect a T3 environment
              </button>
            )}
          </div>
        </div>
      </div>
    </>
  );
}

function ProviderRow({
  k,
  opened,
  busy,
  said,
  onOpen,
  onClose,
  actions,
}: RowState & { k: Connector }) {
  const row = providerRow(k.id);
  const open = opened?.row === row && opened.kind === "connect";
  const usable = k.compatible !== false;
  return (
    <div data-row={row}>
      <span>
        <b>{k.name}</b>
        <small>
          {[
            k.version &&
              `Version ${k.version}${k.previousVersion ? `, upgraded from ${k.previousVersion}` : ""}`,
            k.protocol !== undefined && `protocol ${k.protocol}`,
          ]
            .filter(Boolean)
            .join(" · ")}
        </small>
        {!usable && (
          <small>
            This engine doesn’t speak its protocol, so no account can be
            connected to it until it is upgraded.
          </small>
        )}
        {!open && <small role="status">{said[row] ?? ""}</small>}
      </span>
      <span className="source-status">
        {usable ? "INSTALLED" : "INCOMPATIBLE"}
      </span>
      {usable && (
        <div className="connection-actions">
          {open ? (
            <ConnectForm
              k={k}
              busy={busy !== null}
              said={said[row] ?? ""}
              onConnect={(label, subject, credential) =>
                actions.connect(k, label, subject, credential)
              }
              onCancel={onClose}
            />
          ) : (
            <button
              data-opens="connect"
              disabled={busy !== null || opened !== null}
              onClick={() => onOpen({ kind: "connect", row })}
            >
              Connect an account
            </button>
          )}
        </div>
      )}
    </div>
  );
}

// A key's field is never React state: what is typed stays in the field alone (never in a value attribute), is read
// once when sent, and is cleared from the field as soon as it was taken. The field is kept with what it holds, so it
// can be cleared even once its form has closed.
const taken = (field: HTMLInputElement | null) => ({
  field,
  key: field?.value ?? "",
});

// Connect an account to an installed provider: a name, whose it is (a person of this install or the household) and
// the provider's key, which is sent once and cleared here as soon as the connection is made.
function ConnectForm({
  k,
  busy,
  said,
  onConnect,
  onCancel,
}: {
  k: Connector;
  busy: boolean;
  said: string;
  onConnect: (
    label: string,
    subject: string,
    credential: string,
  ) => Promise<boolean>;
  onCancel: () => void;
}) {
  const people = instance().people;
  const [label, setLabel] = useState("");
  const [subject, setSubject] = useState(people[0]?.id ?? "household");
  const [note, setNote] = useState("");
  const first = useRef<HTMLInputElement>(null);
  const secret = useRef<HTMLInputElement>(null);
  const help = useId();
  useEffect(() => first.current?.focus({ preventScroll: true }), []);
  const asked = keyLabel(k);
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const name = label.trim();
    const { field, key } = taken(secret.current);
    if (!name || name.length > labelMax) {
      setNote(`A name takes 1 to ${labelMax} characters.`);
      return;
    }
    if (!key.trim() || key.length > credentialMax) {
      setNote(`${asked} takes 1 to 4,096 characters.`);
      return;
    }
    setNote("");
    if ((await onConnect(name, subject, key)) && field) field.value = "";
  };
  return (
    <form
      className="connection-form"
      aria-label={`Connect an account to ${k.name}`}
      onSubmit={(e) => void submit(e)}
      onKeyDown={escapes(onCancel)}
    >
      <label>
        <span>Name</span>
        <input
          ref={first}
          value={label}
          maxLength={labelMax}
          autoComplete="off"
          onChange={(e) => setLabel(e.target.value)}
        />
      </label>
      <label>
        <span>Whose</span>
        <select value={subject} onChange={(e) => setSubject(e.target.value)}>
          {people.map((p) => (
            <option key={p.id} value={p.id}>
              {p.name}
            </option>
          ))}
          <option value="household">Household</option>
        </select>
      </label>
      <label>
        <span>{asked}</span>
        <input
          ref={secret}
          type="password"
          maxLength={credentialMax}
          autoComplete="off"
          spellCheck={false}
          aria-describedby={k.credential?.help ? help : undefined}
        />
      </label>
      {k.credential?.help && <small id={help}>{k.credential.help}</small>}
      <div className="connection-buttons">
        <button type="submit" disabled={busy}>
          {busy ? "Connecting…" : "Connect"}
        </button>
        <button type="button" disabled={busy} onClick={onCancel}>
          Cancel
        </button>
      </div>
      <small role="status">{note || said}</small>
    </form>
  );
}

function ConnectionRow({
  c,
  connector,
  opened,
  busy,
  said,
  onOpen,
  onClose,
  actions,
}: RowState & { c: Connection; connector: Connector | null }) {
  const open = opened?.row === c.id ? opened.kind : null;
  const waiting = busy !== null;
  const doing = busy?.row === c.id ? busy : null;
  const awaiting = awaitingLine(c.actions.open);
  const settings = c.managedBy === "settings";
  const runtime = c.origin === "runtime" && c.runtime ? runtimeLines(c.runtime, stamp) : null;
  const who = [
    whoseName(c.subject, personName),
    connector && connector.name !== c.label ? connector.name : null,
    c.accountLabel,
  ]
    .filter(Boolean)
    .join(" · ");
  const button = (kind: Opened["kind"], words: string) => (
    <button
      data-opens={kind}
      disabled={waiting || opened !== null}
      onClick={() => onOpen({ kind, row: c.id })}
    >
      {words}
    </button>
  );
  const mode = (to: ConnectionMode, words: string, done: string) => (
    <button
      disabled={waiting || opened !== null}
      onClick={() => void actions.setMode(c, to, done)}
    >
      {doing?.op === "mode" && doing.mode === to ? "Changing…" : words}
    </button>
  );
  return (
    <div data-row={c.id}>
      <span>
        <b>{c.label}</b>
        <small>{who}</small>
        <small className="connection-health">
          {healthLine(c.health, stamp)}
        </small>
        <small className="connection-data">{dataLine(c.data, stamp)}</small>
        {awaiting && <small>{awaiting}</small>}
        {runtime && (
          <>
            <small>{runtime.signIn}</small>
            <small>{runtime.level}</small>
            {c.runtime?.revocationWarning && <small role="status">{c.runtime.revocationWarning}</small>}
            <small>{runtime.controls}</small>
            <small>{runtime.projects}</small>
          </>
        )}
        {settings && <small>Managed in rhythm.yaml.</small>}
        <small role="status">{said[c.id] ?? ""}</small>
      </span>
      <span className="source-status">{modeWords[c.mode].toUpperCase()}</span>
      <div className="connection-actions" role="group" aria-label={c.label}>
        {open === "rename" ? (
          <RenameForm
            c={c}
            busy={waiting}
            onSave={(label) => actions.rename(c, label)}
            onCancel={onClose}
          />
        ) : open === "rotate" ? (
          <KeyForm
            c={c}
            k={connector}
            busy={waiting}
            onSave={(credential) => actions.rotate(c, credential)}
            onCancel={onClose}
          />
        ) : open === "signin" ? (
          <SignInForm
            connection={c}
            busy={waiting}
            onStart={() => actions.signIn(c.id, c.label, c.subject, "", c)}
            onFinish={(id, returned) => actions.finish(c.id, id, returned)}
            onCancel={onClose}
          />
        ) : open === "map" ? (
          <MapForm
            connection={c}
            busy={waiting}
            onLoad={() => actions.projects(c)}
            onCollections={actions.collections}
            onMap={(project, collection) => actions.map(c, project, collection)}
            onCancel={onClose}
          />
        ) : open === "disconnect" ? (
          <DisconnectConfirm
            c={c}
            busy={waiting}
            onConfirm={() => void actions.disconnect(c)}
            onCancel={onClose}
          />
        ) : (
          <>
            {/* A plugin only writes in: Rhythm can't check it from here. */}
            {c.origin !== "plugin" && (
              <button
                disabled={waiting || opened !== null}
                onClick={() => void actions.check(c)}
              >
                {doing?.op === "check" ? "Checking…" : "Check now"}
              </button>
            )}
            {!settings && (
              <>
                {c.mode === "paused"
                  ? mode("observe", "Turn on", "Turned on.")
                  : mode("paused", "Pause", "Paused.")}
                {canOperate(c, connector) &&
                  c.mode !== "paused" &&
                  (c.mode === "operate"
                    ? mode("observe", "Stop actions", "Actions stopped.")
                    : mode("operate", "Allow actions", "Actions allowed."))}
                {button("rename", "Rename")}
                {c.origin === "runtime" ? (
                  <>
                    {button("signin", "Sign in again")}
                    {button("map", "T3 projects")}
                  </>
                ) : (
                  button("rotate", "New key")
                )}
                {button("disconnect", "Disconnect")}
              </>
            )}
          </>
        )}
      </div>
    </div>
  );
}

function RenameForm({
  c,
  busy,
  onSave,
  onCancel,
}: {
  c: Connection;
  busy: boolean;
  onSave: (label: string) => Promise<boolean>;
  onCancel: () => void;
}) {
  const [value, setValue] = useState(c.label);
  const [note, setNote] = useState("");
  const first = useRef<HTMLInputElement>(null);
  useEffect(() => {
    first.current?.focus({ preventScroll: true });
    first.current?.select();
  }, []);
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const name = value.trim();
    if (!name || name.length > labelMax) {
      setNote(`A name takes 1 to ${labelMax} characters.`);
      return;
    }
    if (name === c.label) {
      onCancel();
      return;
    }
    setNote("");
    await onSave(name);
  };
  return (
    <form
      className="connection-form"
      aria-label={`Rename ${c.label}`}
      onSubmit={(e) => void submit(e)}
      onKeyDown={escapes(onCancel)}
    >
      <label>
        <span>Name</span>
        <input
          ref={first}
          value={value}
          maxLength={labelMax}
          autoComplete="off"
          onChange={(e) => setValue(e.target.value)}
        />
      </label>
      <div className="connection-buttons">
        <button type="submit" disabled={busy}>
          {busy ? "Saving…" : "Save name"}
        </button>
        <button type="button" disabled={busy} onClick={onCancel}>
          Cancel
        </button>
      </div>
      <small role="status">{note}</small>
    </form>
  );
}

// A new key for a connection: the provider must accept it for the same account, or the connection keeps its old one.
function KeyForm({
  c,
  k,
  busy,
  onSave,
  onCancel,
}: {
  c: Connection;
  k: Connector | null;
  busy: boolean;
  onSave: (credential: string) => Promise<boolean>;
  onCancel: () => void;
}) {
  const [note, setNote] = useState("");
  const secret = useRef<HTMLInputElement>(null);
  const help = useId();
  useEffect(() => secret.current?.focus({ preventScroll: true }), []);
  const asked = keyLabel(k);
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const { field, key } = taken(secret.current);
    if (!key.trim() || key.length > credentialMax) {
      setNote(`${asked} takes 1 to 4,096 characters.`);
      return;
    }
    setNote("");
    if ((await onSave(key)) && field) field.value = "";
  };
  return (
    <form
      className="connection-form"
      aria-label={`New key for ${c.label}`}
      onSubmit={(e) => void submit(e)}
      onKeyDown={escapes(onCancel)}
    >
      <label>
        <span>{asked}</span>
        <input
          ref={secret}
          type="password"
          maxLength={credentialMax}
          autoComplete="off"
          spellCheck={false}
          aria-describedby={help}
        />
      </label>
      <small id={help}>
        {k?.credential?.help ? `${k.credential.help} ` : ""}It must open the
        same account; until the provider accepts it, the connection keeps its
        key.
      </small>
      <div className="connection-buttons">
        <button type="submit" disabled={busy}>
          {busy ? "Checking the key…" : "Save key"}
        </button>
        <button type="button" disabled={busy} onClick={onCancel}>
          Cancel
        </button>
      </div>
      <small role="status">{note}</small>
    </form>
  );
}

// Disconnecting, confirmed in place: never a popup.
function DisconnectConfirm({
  c,
  busy,
  onConfirm,
  onCancel,
}: {
  c: Connection;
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
      aria-label={`Disconnect ${c.label}?`}
      aria-describedby={text}
      onKeyDown={escapes(onCancel)}
    >
      <p id={text}>
        Disconnect {c.label}? Rhythm stops reading it and forgets its key; its
        records leave the map at the next pass. Connecting the same account
        again brings it back.
      </p>
      <div className="connection-buttons">
        <button disabled={busy} onClick={onConfirm}>
          {busy ? "Disconnecting…" : "Disconnect"}
        </button>
        <button ref={keep} disabled={busy} onClick={onCancel}>
          Keep it
        </button>
      </div>
    </div>
  );
}
