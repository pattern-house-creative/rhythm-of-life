import { useEffect, useId, useMemo, useState } from "react";
import { Lock } from "lucide-react";
import { encode } from "uqr";
import { Markdown } from "./markdown";
import { useSignIn } from "./signInState";
import { memoryClient } from "./apiClient";
import { cleanUploadAnswer, originalTypes, uploadable } from "./documents";
import type { DocumentFormat } from "./documents";
import type { Memory } from "./memories";
import {
  fileMax,
  fromBase64,
  keyOf,
  kitFits,
  kitText,
  lockItem,
  newKit,
  newRawKey,
  openItem,
  rawKey,
  recoverWith,
  recoveryPackage,
  recoveryWrap,
  toBase64,
  VaultCryptoError,
  wipe,
  wrapUnder,
} from "./vault/crypto";
import type { FileHeader, Header, Kit, NoteHeader } from "./vault/crypto";
import {
  getLocked,
  issued,
  lockedItem,
  people,
  removed,
  started,
  status as cleanStatusAnswer,
  taken,
  vaultStep,
} from "./vault/api";
import type { LockedItem, VaultStatus } from "./vault/api";
import { closeVault, holdKey, idleMinutes, useVaultOpen, vaultKey } from "./vault/session";
import { ownerNote, useLockCheck, useVaultStatus, vaultChanged } from "./vault/state";
import "./Vault.css";

// Locked things (docs/security.md, Locked things): a person's Private note or small Private file, encrypted in this
// browser with their vault passphrase and kept by the NAS only as ciphertext. Settings > Locked things sets a vault
// up, changes its passphrase, opens and closes it, and (a Family admin's) recovers someone's with the household's kit.
// A locked thing stays listed in Memories where it was, as a lock mark, its kind and its dates, and opens there in
// place. Nothing here is a popup: every step is inline, and nothing is added to Home.

const minPassphrase = 10;
const when = (iso: string) => {
  const at = new Date(iso);
  return Number.isNaN(at.getTime()) ? "" : at.toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" });
};
const day = (iso: string) => {
  const at = new Date(iso);
  return Number.isNaN(at.getTime()) ? "" : at.toLocaleDateString(undefined, { dateStyle: "medium" });
};
const failure = (error: unknown) =>
  error instanceof VaultCryptoError ? error.message : "This browser couldn't do that. Nothing was sent.";

// The passphrase, asked for in place, opening the vault for this page until it closes again.
function OpenVault({ status, label = "Open" }: { status: VaultStatus; label?: string }) {
  const [typed, setTyped] = useState("");
  const [busy, setBusy] = useState(false);
  const [said, setSaid] = useState<string | null>(null);
  const field = useId();
  const vault = status.vault!;
  const open = async () => {
    setBusy(true);
    setSaid(null);
    try {
      const raw = await rawKey(typed, fromBase64(vault.salt), vault.iterations, fromBase64(vault.wrapped), status.person);
      const key = await keyOf(raw);
      wipe(raw);
      setTyped("");
      if (!holdKey(status.person, key)) setSaid("You signed out meanwhile. Nothing was opened.");
    } catch (error) {
      setSaid(error instanceof VaultCryptoError ? "That passphrase didn’t open your vault." : failure(error));
    } finally {
      setBusy(false);
    }
  };
  return (
    <form
      className="vault-open"
      onSubmit={(e) => {
        e.preventDefault();
        if (typed && !busy) void open();
      }}
    >
      <label htmlFor={field}>Vault passphrase</label>
      <input id={field} type="password" autoComplete="off" value={typed} onChange={(e) => setTyped(e.target.value)} disabled={busy} />
      <button type="submit" disabled={!typed || busy}>
        {busy ? "Opening…" : label}
      </button>
      {said && (
        <p className="household-signin-error" role="alert">
          {said}
        </p>
      )}
    </form>
  );
}

// ---------------------------------------------------------------------------------------------------------------------
// Settings > Locked things.

function KitShown({ kit }: { kit: string }) {
  const qr = useMemo(() => encode(kit, { ecc: "M", border: 2 }), [kit]);
  const path = useMemo(
    () => qr.data.flatMap((row, y) => row.flatMap((dark, x) => (dark ? [`M${x} ${y}h1v1h-1z`] : []))).join(""),
    [qr],
  );
  return (
    <div className="vault-kit">
      <svg className="vault-qr" viewBox={`0 0 ${qr.size} ${qr.size}`} role="img" aria-label="The recovery kit as a QR code" shapeRendering="crispEdges">
        <rect width={qr.size} height={qr.size} fill="#fff" />
        <path d={path} fill="#000" />
      </svg>
      <p className="vault-kit-text">
        <code>{kit}</code>
      </p>
    </div>
  );
}

function Passphrases({ onDone, busy, label, ask }: { onDone: (passphrase: string, current: string) => void; busy: boolean; label: string; ask?: string }) {
  const [current, setCurrent] = useState("");
  const [first, setFirst] = useState("");
  const [second, setSecond] = useState("");
  const ids = [useId(), useId(), useId()];
  const short = first.length > 0 && first.length < minPassphrase;
  const differ = second.length > 0 && first !== second;
  const ready = first.length >= minPassphrase && first === second && (!ask || current.length > 0);
  return (
    <form
      className="vault-open"
      onSubmit={(e) => {
        e.preventDefault();
        if (ready && !busy) onDone(first, current);
      }}
    >
      {ask && (
        <>
          <label htmlFor={ids[0]}>{ask}</label>
          <input id={ids[0]} type="password" autoComplete="off" value={current} onChange={(e) => setCurrent(e.target.value)} disabled={busy} />
        </>
      )}
      <label htmlFor={ids[1]}>New vault passphrase, at least {minPassphrase} characters</label>
      <input id={ids[1]} type="password" autoComplete="new-password" value={first} onChange={(e) => setFirst(e.target.value)} disabled={busy} />
      <label htmlFor={ids[2]}>The same again</label>
      <input id={ids[2]} type="password" autoComplete="new-password" value={second} onChange={(e) => setSecond(e.target.value)} disabled={busy} />
      {(short || differ) && <p className="settings-lead">{short ? `At least ${minPassphrase} characters.` : "The two don’t match yet."}</p>}
      <button type="submit" disabled={!ready || busy}>
        {busy ? "Working…" : label}
      </button>
    </form>
  );
}

type Shown = { kind: "kit"; kit: Kit; passphrase: string } | { kind: "code"; person: string; code: string; expires: string } | null;

export function VaultSection() {
  const who = useSignIn();
  const [read, reread] = useVaultStatus();
  const open = useVaultOpen();
  const [busy, setBusy] = useState(false);
  const [said, setSaid] = useState<string | null>(null);
  const [shown, setShown] = useState<Shown>(null);
  const [mode, setMode] = useState<"change" | "recover" | "code" | null>(null);

  if (!who.person || read?.state === "off")
    return <p className="settings-lead">Locked things open only in a person’s own signed-in session, with memory scopes on.</p>;
  if (!read) return <p className="settings-lead">Reading your vault…</p>;
  if (read.state === "failed")
    return (
      <p className="settings-lead">
        {read.reason} <button onClick={reread}>Try again</button>
      </p>
    );
  const status = read.status;
  const person = status.person;
  const done = (message: string | null) => {
    setBusy(false);
    setSaid(message);
    vaultChanged();
  };

  // Setting up: a new key, wrapped under the passphrase and to the household's recovery key.
  const setUp = async (passphrase: string, kit: Kit | null) => {
    setBusy(true);
    setSaid(null);
    const raw = newRawKey();
    try {
      const publicKey = kit?.publicKey ?? status.recovery!.publicKey;
      const wrapping = await wrapUnder(passphrase, raw, person);
      const recoveryWrapped = await recoveryWrap(publicKey, raw, person);
      const key = await keyOf(raw);
      const step = await vaultStep(
        {
          op: "setup",
          iterations: wrapping.iterations,
          salt: toBase64(wrapping.salt),
          wrapped: toBase64(wrapping.wrapped),
          check: toBase64(wrapping.check),
          recoveryKey: kit ? crypto.randomUUID() : status.recovery!.id,
          recoveryWrapped: toBase64(recoveryWrapped),
          ...(kit ? { publicKey: kit.publicKey } : {}),
        },
        cleanStatusAnswer,
      );
      if (!step.ok) return done(step.reason);
      holdKey(person, key);
      setShown(null);
      done("Your vault is set up and open. Lock a Private note or file from Memories.");
    } catch (error) {
      done(failure(error));
    } finally {
      wipe(raw);
    }
  };

  const change = async (passphrase: string, current: string) => {
    const vault = status.vault!;
    setBusy(true);
    setSaid(null);
    let raw: Uint8Array | null = null;
    try {
      raw = await rawKey(current, fromBase64(vault.salt), vault.iterations, fromBase64(vault.wrapped), person);
      const w = await wrapUnder(passphrase, raw, person);
      const step = await vaultStep(
        { op: "passphrase", revision: vault.revision, iterations: w.iterations, salt: toBase64(w.salt), wrapped: toBase64(w.wrapped), check: toBase64(w.check) },
        cleanStatusAnswer,
      );
      setMode(null);
      done(step.ok ? "Your vault has its new passphrase." : step.reason);
    } catch (error) {
      done(error instanceof VaultCryptoError ? "Your current passphrase didn’t open the vault. Nothing changed." : failure(error));
    } finally {
      wipe(raw);
    }
  };

  const recoverMine = async (passphrase: string, code: string) => {
    setBusy(true);
    setSaid(null);
    try {
      const step = await vaultStep({ op: "recover_take" }, taken);
      if (!step.ok) return done(step.reason);
      if (!step.value.recovery) return done("No recovery is waiting for you now. Ask a Family admin for a new code.");
      const { wrapping, key } = await recoverWith(code, step.value.recovery.iterations, fromBase64(step.value.recovery.package), person, passphrase);
      const finish = await vaultStep(
        {
          op: "recover_finish",
          iterations: wrapping.iterations,
          salt: toBase64(wrapping.salt),
          wrapped: toBase64(wrapping.wrapped),
          check: toBase64(wrapping.check),
        },
        cleanStatusAnswer,
      );
      if (!finish.ok) return done(finish.reason);
      holdKey(person, key);
      setMode(null);
      done("Your vault is open again, with your new passphrase.");
    } catch (error) {
      done(failure(error));
    }
  };

  return (
    <div className="vault">
      <p className="settings-lead">
        Lock a Private note or a Private file up to {fileMax / 1024 / 1024} MiB. This browser encrypts it with your vault
        passphrase; the NAS keeps only the encrypted copy, and the plain one goes with its versions, passages, stars and
        links. It stays in Memories as a locked note or file, and opens with your passphrase here or in your launcher’s
        reader. Your passphrase stays in this page while it is open and closes after {idleMinutes} idle minutes and when
        you sign out.
      </p>
      <p className="vault-owner-note">{ownerNote}</p>
      {said && (
        <p className="settings-lead" role="status">
          {said}
        </p>
      )}
      {shown?.kind === "kit" && (
        <div className="members-code" role="group" aria-label="The household’s recovery kit">
          <p>
            <strong>The household’s recovery kit.</strong> It is shown this once. Keep it on paper or in a password
            manager, away from this NAS. With it, a Family admin can recover anyone’s vault here: whoever holds it can
            open every vault.
          </p>
          <KitShown kit={shown.kit.text} />
          <button disabled={busy} onClick={() => void setUp(shown.passphrase, shown.kit)}>
            I’ve kept it: set up my vault
          </button>
          <button disabled={busy} onClick={() => setShown(null)}>
            Not now
          </button>
        </div>
      )}
      {shown?.kind === "code" && (
        <div className="members-code" role="status">
          <p>
            One-time recovery code for {shown.person}: <strong className="members-code-value">{shown.code}</strong>
          </p>
          <p className="members-code-warning">Give it to them alone. With it they set a new passphrase for their vault.</p>
          <p className="settings-lead">Works until {when(shown.expires)}. It isn’t shown again.</p>
          <button onClick={() => setShown(null)}>Done</button>
        </div>
      )}
      {!status.vault && !shown && (
        <>
          <h3>Set up your vault</h3>
          {status.recovery || status.mayMakeKit ? (
            <>
              {!status.recovery && (
                <p className="settings-lead">
                  This is the household’s first vault: this browser makes the household’s recovery kit too and shows it
                  to you once. The NAS keeps only its public half.
                </p>
              )}
              <Passphrases
                busy={busy}
                label="Set up"
                onDone={(passphrase) => {
                  if (status.recovery) void setUp(passphrase, null);
                  else void newKit().then((kit) => setShown({ kind: "kit", kit, passphrase }), (error) => setSaid(failure(error)));
                }}
              />
            </>
          ) : (
            <p className="settings-lead">A Family admin sets up the household’s first vault and its recovery kit; then you can set up yours.</p>
          )}
        </>
      )}
      {status.vault && (
        <>
          <h3>Your vault</h3>
          <p className="settings-lead">
            Set up {day(status.vault.since)}
            {status.vault.changed !== status.vault.since ? `, passphrase changed ${day(status.vault.changed)}` : ""} ·{" "}
            {status.items === 1 ? "1 locked thing" : `${status.items} locked things`}
          </p>
          {open === person ? (
            <div className="members-actions">
              <span className="settings-lead">Open in this page.</span>
              <button onClick={closeVault}>Close it now</button>
            </div>
          ) : (
            <OpenVault status={status} />
          )}
          <div className="members-actions">
            <button aria-expanded={mode === "change"} onClick={() => setMode(mode === "change" ? null : "change")}>
              Change passphrase…
            </button>
          </div>
          {mode === "change" && <Passphrases busy={busy} label="Change passphrase" ask="Current vault passphrase" onDone={(p, c) => void change(p, c)} />}
        </>
      )}
      {status.vault && status.waiting && (
        <>
          <h3>Recovery waiting</h3>
          <p className="settings-lead">A Family admin gave you a one-time code, until {when(status.waiting.expires)}.</p>
          <div className="members-actions">
            <button aria-expanded={mode === "code"} onClick={() => setMode(mode === "code" ? null : "code")}>
              I have a recovery code…
            </button>
          </div>
          {mode === "code" && <RecoveryCode busy={busy} onDone={(p, c) => void recoverMine(p, c)} />}
        </>
      )}
      {status.mayRecover && (
        <>
          <h3>Recover a vault</h3>
          <div className="members-actions">
            <button aria-expanded={mode === "recover"} onClick={() => setMode(mode === "recover" ? null : "recover")}>
              Recover vault…
            </button>
          </div>
          {mode === "recover" && (
            <RecoverVault
              onIssued={(person, code, expires) => {
                setMode(null);
                setShown({ kind: "code", person, code, expires });
                vaultChanged();
              }}
            />
          )}
        </>
      )}
    </div>
  );
}

function RecoveryCode({ busy, onDone }: { busy: boolean; onDone: (passphrase: string, code: string) => void }) {
  const [code, setCode] = useState("");
  const field = useId();
  return (
    <>
      <label htmlFor={field} className="vault-label">
        The one-time code
      </label>
      <input id={field} autoComplete="off" spellCheck={false} value={code} onChange={(e) => setCode(e.target.value)} disabled={busy} />
      <Passphrases busy={busy} label="Set my new passphrase" onDone={(p) => code.trim() && onDone(p, code)} />
    </>
  );
}

// A Family admin's recovery: the kit is pasted here and stays in this page; the NAS gets the key wrapped to a one-time
// code this browser makes, and the code is shown once to give to the person.
function RecoverVault({ onIssued }: { onIssued: (person: string, code: string, expires: string) => void }) {
  const [list, setList] = useState<{ person: string; since: string; waiting: string | null }[] | null>(null);
  const [chosen, setChosen] = useState("");
  const [kit, setKit] = useState("");
  const [busy, setBusy] = useState(false);
  const [said, setSaid] = useState<string | null>(null);
  const ids = [useId(), useId()];
  useEffect(() => {
    const controller = new AbortController();
    vaultStep({ op: "recover_people" }, people, controller.signal).then(
      (step) => {
        if (controller.signal.aborted) return;
        if (step.ok) setList(step.value);
        else setSaid(step.reason);
      },
      () => {},
    );
    return () => controller.abort();
  }, []);
  const recover = async () => {
    setBusy(true);
    setSaid(null);
    try {
      const text = kitText(kit);
      if (!text) return setSaid("That isn’t a recovery kit: it starts RHYTHM-KIT1-.");
      const start = await vaultStep({ op: "recover_start", person: chosen }, (a) => {
        const s = started(a);
        return s && typeof a.publicKey === "object" ? { ...s, publicKey: a.publicKey as Kit["publicKey"] } : null;
      });
      if (!start.ok) return setSaid(start.reason);
      if (!(await kitFits(text, start.value.publicKey))) return setSaid("That isn’t this household’s recovery kit.");
      const made = await recoveryPackage(text, start.value.publicKey, fromBase64(start.value.wrapped), chosen);
      const issue = await vaultStep(
        { op: "recover_issue", person: chosen, iterations: made.iterations, package: toBase64(made.package), minutes: 60 },
        issued,
      );
      if (!issue.ok) return setSaid(issue.reason);
      setKit("");
      onIssued(chosen, made.code, issue.value.expires);
    } catch (error) {
      setSaid(failure(error));
    } finally {
      setBusy(false);
    }
  };
  if (!list) return <p className="settings-lead">{said ?? "Reading whose vaults can be recovered…"}</p>;
  if (!list.length) return <p className="settings-lead">Nobody here has a vault yet.</p>;
  return (
    <form
      className="vault-open"
      onSubmit={(e) => {
        e.preventDefault();
        if (chosen && kit && !busy) void recover();
      }}
    >
      <label htmlFor={ids[0]}>Whose vault</label>
      <select id={ids[0]} value={chosen} onChange={(e) => setChosen(e.target.value)} disabled={busy}>
        <option value="">Choose…</option>
        {list.map((p) => (
          <option key={p.person} value={p.person}>
            {p.person}
            {p.waiting ? " (a code is waiting)" : ""}
          </option>
        ))}
      </select>
      <label htmlFor={ids[1]}>The household’s recovery kit (it stays in this page)</label>
      <textarea id={ids[1]} rows={3} autoComplete="off" spellCheck={false} value={kit} onChange={(e) => setKit(e.target.value)} disabled={busy} />
      <p className="settings-lead">Each recovery is written in the setup audit. The code works once, for an hour.</p>
      <button type="submit" disabled={!chosen || !kit || busy}>
        {busy ? "Working…" : "Make a one-time code"}
      </button>
      {said && (
        <p className="household-signin-error" role="alert">
          {said}
        </p>
      )}
    </form>
  );
}

// ---------------------------------------------------------------------------------------------------------------------
// Locking a note (MemoryView) or a file (the reader), in place.

function useOpenStatus(): VaultStatus | null | "reading" {
  const [read] = useVaultStatus();
  return read === null ? "reading" : read.state === "shown" ? read.status : null;
}

// Why Lock can't be done here, or null when it can.
function lockRefusal(status: VaultStatus | null | "reading") {
  if (status === "reading") return "Reading your vault…";
  if (!status) return "Locked things aren’t open to this login here.";
  if (!status.vault) return "Set up your vault first, in Settings > Locked things.";
  return null;
}

export function LockNoteStep({ memory, onLocked, onCancel }: { memory: Memory; onLocked: () => void; onCancel: () => void }) {
  const status = useOpenStatus();
  const open = useVaultOpen();
  const [busy, setBusy] = useState(false);
  const [said, setSaid] = useState<string | null>(null);
  const refused = lockRefusal(status);
  const lock = async () => {
    const key = vaultKey((status as VaultStatus).person);
    if (!key) return setSaid("Your vault closed. Open it again.");
    setBusy(true);
    setSaid(null);
    try {
      const header: NoteHeader = {
        v: 1,
        kind: "note",
        created: memory.createdAt,
        updated: memory.updatedAt,
        tags: memory.tags,
        memoryKind: memory.kind,
        importance: memory.importance,
      };
      const body = new TextEncoder().encode(memory.content ?? "");
      const ciphertext = await lockItem(key, memory.id, header, body);
      wipe(body);
      const step = await vaultStep({ op: "lock_note", id: memory.id, expected: memory.revision, ciphertext: toBase64(ciphertext) }, lockedItem);
      if (!step.ok) return setSaid(step.reason);
      vaultChanged();
      onLocked();
    } catch (error) {
      setSaid(failure(error));
    } finally {
      setBusy(false);
    }
  };
  return (
    <span className="memory-confirm" role="group" aria-label="Lock this note?">
      <span>
        Lock this note? Your browser encrypts it with your vault passphrase. The plain copy goes, with its versions,
        passages, stars and links; it stays in your list as a locked note, and nothing else here can read it. {ownerNote}
      </span>
      {refused ? (
        <span className="memory-hint">{refused}</span>
      ) : open === (status as VaultStatus).person ? (
        <button className="memory-danger" disabled={busy} onClick={() => void lock()}>
          {busy ? "Locking…" : "Lock it"}
        </button>
      ) : (
        <OpenVault status={status as VaultStatus} label="Open the vault" />
      )}
      <button onClick={onCancel}>Keep it as it is</button>
      {said && <span role="alert">{said}</span>}
    </span>
  );
}

// Lock… on a note's page, drawn only once the engine says it would lock this note; a note it would refuse (one a
// connected source keeps in step, for one) shows its words instead, with no button.
export function LockControl({ memory, onLock }: { memory: Memory; onLock: () => void }) {
  const check = useLockCheck(memory.id, memory.revision);
  if (check.state === "lockable")
    return (
      <button onClick={onLock}>
        <Lock size={13} aria-hidden="true" /> Lock…
      </button>
    );
  if (check.state === "refused")
    return (
      <span className="memory-hint">
        <Lock size={13} aria-hidden="true" /> Can’t be locked: {check.reason}
      </span>
    );
  return null;
}

// Lock for a file in the reader: the person's own Private upload of at most 5 MiB.
export function LockFile({ id, name, format, bytes, read }: { id: string; name: string; format: DocumentFormat; bytes: number; read: (id: string, signal?: AbortSignal) => Promise<{ ok: true; bytes: Uint8Array } | { ok: false }> }) {
  const status = useOpenStatus();
  const open = useVaultOpen();
  const [asked, setAsked] = useState(false);
  const [busy, setBusy] = useState(false);
  const [said, setSaid] = useState<string | null>(null);
  const [done, setDone] = useState(false);
  if (!status || status === "reading") return null;
  if (done) return <p className="settings-lead" role="status">Locked. It is in Memories as a locked file.</p>;
  if (!asked) return <button className="secondary-action" onClick={() => setAsked(true)}><Lock size={13} aria-hidden="true" /> Lock…</button>;
  const refused = bytes > fileMax ? `Only files up to ${fileMax / 1024 / 1024} MiB can be locked.` : lockRefusal(status);
  const lock = async () => {
    const key = vaultKey(status.person);
    if (!key) return setSaid("Your vault closed. Open it again.");
    setBusy(true);
    setSaid(null);
    try {
      const file = await read(id);
      if (!file.ok) return setSaid("The original file couldn’t be read, so nothing was locked.");
      const header: FileHeader = { v: 1, kind: "file", name, type: originalTypes[format], bytes: file.bytes.length };
      const ciphertext = await lockItem(key, id, header, file.bytes);
      const step = await vaultStep({ op: "lock_file", id, ciphertext: toBase64(ciphertext) }, lockedItem);
      if (!step.ok) return setSaid(step.reason);
      vaultChanged();
      setDone(true);
    } catch (error) {
      setSaid(failure(error));
    } finally {
      setBusy(false);
    }
  };
  return (
    <span className="memory-confirm" role="group" aria-label="Lock this file?">
      <span>
        Lock this file? Your browser encrypts it, name and all, with your vault passphrase. The plain copy goes from the
        NAS with its text, stars and links; it is listed in Memories as a locked file. {ownerNote}
      </span>
      {refused ? (
        <span className="memory-hint">{refused}</span>
      ) : open === status.person ? (
        <button className="memory-danger" disabled={busy} onClick={() => void lock()}>
          {busy ? "Locking…" : "Lock it"}
        </button>
      ) : (
        <OpenVault status={status} label="Open the vault" />
      )}
      <button onClick={() => setAsked(false)}>Keep it as it is</button>
      {said && <span role="alert">{said}</span>}
    </span>
  );
}

// ---------------------------------------------------------------------------------------------------------------------
// A locked row in Memories: a lock mark, its kind and its dates; opened in place with the passphrase.

type Opened = { header: Header; text: string | null; url: string | null; bytes: Uint8Array | null };

export function LockedRow({ item }: { item: LockedItem }) {
  const read = useOpenStatus();
  const status = read === "reading" ? null : read;
  const open = useVaultOpen();
  const [expanded, setExpanded] = useState(false);
  const [opened, setOpened] = useState<Opened | null>(null);
  const [said, setSaid] = useState<string | null>(null);
  const [asked, setAsked] = useState<"unlock" | "delete" | null>(null);
  const [busy, setBusy] = useState(false);
  const person = status?.person ?? null;
  const isOpen = !!person && open === person;
  const label = item.kind === "note" ? "Locked note" : "Locked file";

  // Read and opened only while the vault is open and the row unfolded; what was shown goes when either ends.
  const showing = isOpen && expanded;
  useEffect(() => {
    if (!showing || !person) return;
    const controller = new AbortController();
    let url: string | null = null;
    void (async () => {
      const step = await getLocked(item.id, controller.signal);
      if (controller.signal.aborted) return;
      if (!step.ok) return setSaid(step.reason);
      const key = vaultKey(person);
      if (!key) return;
      try {
        const { header, body } = await openItem(key, item.id, item.kind, fromBase64(step.value.ciphertext));
        if (controller.signal.aborted) return;
        if (header.kind === "note") setOpened({ header, text: new TextDecoder().decode(body), url: null, bytes: null });
        else {
          url = URL.createObjectURL(new Blob([body as Uint8Array<ArrayBuffer>], { type: header.type }));
          setOpened({ header, text: header.type.startsWith("text/") ? new TextDecoder().decode(body) : null, url, bytes: body });
        }
      } catch (error) {
        setSaid(failure(error));
      }
    })();
    return () => {
      controller.abort();
      if (url) URL.revokeObjectURL(url);
      setOpened(null);
    };
  }, [showing, person, item.id, item.kind]);
  const shown = showing ? opened : null;

  const unlock = async () => {
    const opened = shown;
    if (!opened || !person) return;
    setBusy(true);
    setSaid(null);
    try {
      if (opened.header.kind === "note") {
        const h = opened.header;
        const reply = await memoryClient.call({
          op: "capture",
          content: opened.text ?? "",
          scope: "private",
          ...(h.tags.length ? { tags: h.tags } : {}),
          ...(h.memoryKind === "episodic" || h.memoryKind === "semantic" ? { kind: h.memoryKind } : {}),
          ...(h.importance && h.importance >= 1 && h.importance <= 5 ? { importance: h.importance } : {}),
          key: `unlock-${item.id}`,
        });
        if (!reply.available || !reply.ok) return setSaid(reply.available ? reply.reason : "Memories can’t be reached. It is still locked.");
      } else {
        const h = opened.header;
        if (!uploadable(h.name)) return setSaid("This file’s kind can’t be added here again. It is still locked.");
        const answer = await fetch("/api/documents", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ name: h.name, content: toBase64(opened.bytes!), family: false }),
        }).then((r) => r.json().then(cleanUploadAnswer, () => cleanUploadAnswer(null)));
        if (!answer.ok) return setSaid(`${answer.reason} It is still locked.`);
      }
      const gone = await vaultStep({ op: "remove", id: item.id, confirm: item.id }, removed);
      if (!gone.ok) return setSaid(`Saved as a Private ${item.kind} again, but the locked copy stayed: ${gone.reason}`);
      vaultChanged();
    } finally {
      setBusy(false);
    }
  };
  const remove = async () => {
    setBusy(true);
    const gone = await vaultStep({ op: "remove", id: item.id, confirm: item.id }, removed);
    setBusy(false);
    if (!gone.ok) return setSaid(gone.reason);
    vaultChanged();
  };

  return (
    <li className="memory-listed memory-locked">
      <span className="memory-pick-space" aria-hidden="true" />
      <button aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>
        <span className="memory-preview">
          <Lock size={13} aria-hidden="true" /> {label}
        </span>
        <time className="memory-when" dateTime={item.updated}>
          {when(item.updated)}
        </time>
        <span className="memory-meta">
          Private · locked {day(item.locked)} · made {day(item.created)}
        </span>
      </button>
      {expanded && (
        <div className="memory-locked-open">
          {!status?.vault ? (
            <p className="memory-hint">Your vault can’t be read right now.</p>
          ) : !isOpen ? (
            <OpenVault status={status} />
          ) : !shown ? (
            <p className="memory-hint">{said ?? "Opening…"}</p>
          ) : (
            <>
              {shown.header.kind === "note" ? (
                <Markdown className="source-content" text={shown.text ?? ""} />
              ) : (
                <>
                  <p>
                    <strong>{shown.header.name}</strong> · {Math.max(1, Math.round(shown.header.bytes / 1024))} KiB ·{" "}
                    <a href={shown.url!} download={shown.header.name}>
                      Save a copy
                    </a>
                  </p>
                  {shown.text !== null && <pre className="memory-locked-text">{shown.text}</pre>}
                </>
              )}
              {asked === "unlock" ? (
                <span className="memory-confirm" role="group" aria-label="Unlock it?">
                  <span>Unlock it? It is saved as a new Private {item.kind} again, readable as before, and the locked copy goes.</span>
                  <button className="memory-danger" disabled={busy} onClick={() => void unlock()}>
                    Unlock
                  </button>
                  <button onClick={() => setAsked(null)}>Keep it locked</button>
                </span>
              ) : asked === "delete" ? (
                <span className="memory-confirm" role="group" aria-label="Delete it for good?">
                  <span>Delete it for good? A locked thing has no trash: it can’t be brought back.</span>
                  <button className="memory-danger" disabled={busy} onClick={() => void remove()}>
                    Delete for good
                  </button>
                  <button onClick={() => setAsked(null)}>Keep it</button>
                </span>
              ) : (
                <div className="memory-actions" role="group" aria-label="This locked thing">
                  <button onClick={() => setAsked("unlock")}>Unlock…</button>
                  <button onClick={() => setAsked("delete")}>Delete…</button>
                  <button onClick={() => setExpanded(false)}>Close</button>
                </div>
              )}
              {said && <p role="alert">{said}</p>}
            </>
          )}
        </div>
      )}
    </li>
  );
}
