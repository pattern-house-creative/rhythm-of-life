import { useEffect, useRef, useState } from "react";
import type { FormEvent, KeyboardEvent } from "react";
import { automaticReturn, rememberSignIn, forgetSignIn, pendingSignIn } from "./t3Return";
import { instance } from "./instance";
import { addressMax, labelMax, openTab, returnedMax } from "./connections";
import type {
  Collection,
  Connection,
  ConnectionReply,
  RuntimeProject,
  SignIn,
} from "./connections";

// The approval page belongs to T3. On supported app origins its answer comes back in the same tab.
// An engine using a loopback redirect still offers its original paste flow.
const escapes = (close: () => void) => (e: KeyboardEvent) => {
  if (e.key !== "Escape") return;
  e.stopPropagation();
  close();
};
const lost = "No answer came back, so this may or may not have been done. The list is read again to show where it stands.";


// Start a sign-in (a new environment, or this connection again), then finish it with the address T3 sent the browser to.
export function SignInForm({
  connection,
  busy,
  onStart,
  onFinish,
  onCancel,
}: {
  connection: Connection | null;
  busy: boolean;
  onStart: (label: string, subject: string, address: string) => Promise<ConnectionReply | null>;
  onFinish: (signIn: string, returned: string) => Promise<ConnectionReply | null>;
  onCancel: () => void;
}) {
  const people = instance().people;
  const [label, setLabel] = useState(connection?.label ?? "T3 Code");
  const [subject, setSubject] = useState(connection?.subject ?? "household");
  const [address, setAddress] = useState(connection?.runtime?.address?.replace(/\/mcp$/, "") ?? "");
  const [started, setStarted] = useState<SignIn | null>(null);
  // Whether T3's approval page opened in a new tab from the button, or the browser blocked it.
  const [tab, setTab] = useState<"opened" | "blocked" | null>(null);
  const [returned, setReturned] = useState("");
  const [note, setNote] = useState("");
  const first = useRef<HTMLInputElement>(null);
  useEffect(() => first.current?.focus({ preventScroll: true }), [started]);
  const start = async (e: FormEvent) => {
    e.preventDefault();
    if (!connection) {
      if (!label.trim() || label.trim().length > labelMax) return setNote(`A name takes 1 to ${labelMax} characters.`);
      if (!/^https:\/\/|^http:\/\/(localhost|127\.0\.0\.1)(:|\/|$)/.test(address.trim()))
        return setNote("The T3 address starts with https://, or http://localhost on this computer.");
    }
    forgetSignIn();
    setNote("");
    // The tab opens now, in the click: one opened once the engine answers is what a popup blocker stops. It goes to
    // T3's approval page when the engine gives its address, and closes again when there is none.
    const opened = automaticReturn() ? null : openTab();
    const answer = await onStart(label.trim(), subject, address.trim());
    const signIn = answer?.available && answer.ok && "signIn" in answer ? answer.signIn : null;
    if (!signIn) {
      opened?.close();
      if (!answer) return;
      if (!answer.available) return setNote(lost);
      if (!answer.ok) return setNote(answer.reason);
      return;
    }
    if (signIn.redirect === location.origin + "/?rhythm-t3-sign-in=" + signIn.id) {
      if (!rememberSignIn(signIn, connection?.id ?? "provider:t3")) {
        setNote("This browser could not keep the sign-in attempt. Start it again.");
        return;
      }
      location.assign(signIn.url);
      return;
    }
    let shown = false;
    if (opened && !opened.closed && /^https?:\/\//.test(signIn.url)) {
      try {
        opened.location.href = signIn.url;
        shown = true;
      } catch {
        opened.close();
      }
    } else opened?.close();
    setTab(shown ? "opened" : "blocked");
    setStarted(signIn);
  };
  const finish = async (e: FormEvent) => {
    e.preventDefault();
    if (!started) return;
    const back = returned.trim();
    if (!back.startsWith(started.redirect)) return setNote(`Paste the whole address your browser ended on; it starts ${started.redirect}.`);
    setNote("");
    const answer = await onFinish(started.id, back);
    if (!answer) return;
    if (!answer.available) setNote(lost);
    else if (!answer.ok) setNote(answer.reason);
  };
  const named = connection ? `Sign in to ${connection.label} again` : "Connect a T3 environment";
  if (started)
    return (
      <form className="connection-form" aria-label={named} onSubmit={(e) => void finish(e)} onKeyDown={escapes(onCancel)}>
        <p>
          1.{" "}
          {tab === "opened"
            ? "T3’s approval page opened in a new tab. "
            : "Your browser didn’t open a new tab, so open T3’s approval page with the link below. "}
          Approve Rhythm there. Choose <b>Read only</b> to watch sessions, or <b>Full access</b> for everything Rhythm
          does: dispatch, Grill it, hand-offs, model moves, and messaging, stopping or answering its sessions.
        </p>
        <a className="connection-link-button" href={started.url} target="_blank" rel="noopener noreferrer">
          {tab === "opened" ? "Open T3’s approval page again" : "Open T3’s approval page"}
        </a>
        <p>
          2. T3 then sends your browser to an address starting <code>{started.redirect}</code>, which shows nothing.
          Copy that whole address and paste it here{started.expiresAt ? " within ten minutes" : ""}.
        </p>
        <label>
          <span>Address after approving</span>
          <input
            ref={first}
            value={returned}
            maxLength={returnedMax}
            autoComplete="off"
            spellCheck={false}
            onChange={(e) => setReturned(e.target.value)}
          />
        </label>
        <div className="connection-buttons">
          <button type="submit" disabled={busy}>
            {busy ? "Finishing…" : "Finish sign-in"}
          </button>
          <button type="button" disabled={busy} onClick={onCancel}>
            Cancel
          </button>
        </div>
        <small role="status">{note}</small>
      </form>
    );
  return (
    <form className="connection-form" aria-label={named} onSubmit={(e) => void start(e)} onKeyDown={escapes(onCancel)}>
      {pendingSignIn() && <p role="status">Approval hasn’t finished. Open T3 again to start a new sign-in, or cancel.</p>}
      {connection ? (
        <p>Rhythm asks T3 for a new sign-in for {connection.runtime?.address ?? "this environment"}. It must open the same environment.</p>
      ) : (
        <>
          <label>
            <span>Name</span>
            <input ref={first} value={label} maxLength={labelMax} autoComplete="off" onChange={(e) => setLabel(e.target.value)} />
          </label>
          <label>
            <span>Whose</span>
            <select value={subject} onChange={(e) => setSubject(e.target.value)}>
              <option value="household">Household</option>
              {people.map((p) => (
                <option key={p.id} value={p.id}>
                  {p.name}
                </option>
              ))}
            </select>
          </label>
          <label>
            <span>T3 address</span>
            <input
              value={address}
              maxLength={addressMax}
              placeholder="https://t3.example.invalid"
              autoComplete="off"
              spellCheck={false}
              onChange={(e) => setAddress(e.target.value)}
            />
          </label>
          <small>
            The environment’s https address from T3’s Settings → Environments (Copy MCP URL), such as its T3 Connect or
            Tailscale HTTPS address. Rhythm never signs in over plain http to another machine.
          </small>
        </>
      )}
      <ol className="signin-steps">
        <li>Choose <b>Open T3’s approval page</b>. If T3 first asks you to sign in to T3 Connect, sign in with the account this T3 is linked to. That page needs no code, so go to step 3.</li>
        <li>Paste a code in T3’s <b>Sign-in code</b> field. The line under that field says where to get one. On T3 0.1.13 it names <b>Use T3 Code in another app (MCP)</b>, <b>Settings → Sharing & access</b> and <code>t3 auth pairing create</code>. If one of them shows no code, use another. The command needs T3’s <code>t3</code> command on the machine running T3. Run it in PowerShell or cmd on Windows, or in a terminal elsewhere, for example <code>t3 auth pairing create --label Rhythm --ttl 10m</code>, and paste the value after <b>Token:</b>.</li>
        <li>Under <b>What it may do</b>, choose <b>Full access</b> for everything Rhythm does: dispatch, Grill it, hand-offs, model moves, and messaging, stopping or answering its sessions. Choose <b>Read only</b> only to watch sessions. <b>Supervised</b>, <b>Auto-accept edits</b> and <b>Auto</b> steer only sessions running at or below that level, and Rhythm’s own sessions run at Full access. A code made for one level sets that level, and T3 shows it as <b>Access</b>.</li>
        <li>Check <b>Access goes to</b>, then select <b>Approve</b>. The button names the level. On HTTPS or localhost, T3 can return you to Connections automatically.</li>
      </ol>
      <div className="connection-buttons">
        <button type="submit" disabled={busy}>
          {busy ? "Asking T3…" : "Open T3’s approval page"}
        </button>
        <button type="button" disabled={busy} onClick={onCancel}>
          Cancel
        </button>
      </div>
      <small role="status">{note}</small>
    </form>
  );
}

// The environment's T3 projects, read live, each mapped to a collection or not: only a mapped project's sessions are
// listed, kept, shown or controlled.
export function MapForm({
  connection,
  busy,
  onLoad,
  onCollections,
  onMap,
  onCancel,
}: {
  connection: Connection;
  busy: boolean;
  onLoad: () => Promise<ConnectionReply | null>;
  // The collections a project may be mapped to, or null when they can't be read.
  onCollections: () => Promise<Collection[] | null>;
  onMap: (project: string, collection: string) => Promise<ConnectionReply | null>;
  onCancel: () => void;
}) {
  const [projects, setProjects] = useState<RuntimeProject[] | null>(null);
  const [collections, setCollections] = useState<Collection[] | null | "failed">(null);
  const [drafts, setDrafts] = useState<Record<string, string>>({});
  const [note, setNote] = useState("");
  const done = useRef(false);
  useEffect(() => {
    if (done.current) return;
    done.current = true;
    void onCollections().then(
      (list) => setCollections(list ?? "failed"),
      () => setCollections("failed"),
    );
    void onLoad().then((answer) => {
      if (!answer) return;
      if (!answer.available) return setNote(lost);
      if (!answer.ok) return setNote(answer.reason);
      if ("projects" in answer) {
        setProjects(answer.projects);
        setDrafts(Object.fromEntries(answer.projects.map((p) => [p.id, p.collection ?? ""])));
      }
    });
  }, [onLoad, onCollections]);
  const save = async (e: FormEvent, project: RuntimeProject) => {
    e.preventDefault();
    const collection = drafts[project.id] ?? "";
    const answer = await onMap(project.id, collection);
    if (!answer) return;
    if (!answer.available) setNote(lost);
    else if (!answer.ok) setNote(answer.reason);
    else {
      const named = known.find((c) => c.slug === collection)?.name ?? collection;
      setNote(collection ? `${project.title} now shows its sessions in ${named}.` : `${project.title} is no longer mapped; its sessions left.`);
      setProjects((list) => list?.map((p) => (p.id === project.id ? { ...p, collection: collection || null } : p)) ?? null);
    }
  };
  const known = Array.isArray(collections) ? collections : [];
  // A project's choices: not mapped, each collection, and the collection it is mapped to now when that one isn't listed.
  const choices = (current: string | null) =>
    current && !known.some((c) => c.slug === current) ? [...known, { slug: current, name: current, unlisted: true }] : known;
  return (
    <div className="connection-form" role="group" aria-label={`T3 projects of ${connection.label}`} onKeyDown={escapes(onCancel)}>
      {collections === "failed" && (
        <small role="alert">Your collections can’t be read right now, so a project can only be unmapped. Try again later.</small>
      )}
      {projects === null ? (
        <p>{note || "Reading T3’s projects…"}</p>
      ) : (
        projects.map((p) => (
          <form key={p.id} onSubmit={(e) => void save(e, p)}>
            <label>
              <span>{p.title}</span>
              <select
                value={drafts[p.id] ?? ""}
                disabled={busy || collections === null}
                onChange={(e) => setDrafts((d) => ({ ...d, [p.id]: e.target.value }))}
              >
                <option value="">Not mapped</option>
                {choices(p.collection).map((c: Collection & { unlisted?: boolean }) => (
                  <option key={c.slug} value={c.slug}>
                    {c.unlisted ? `${c.slug} (not in your collections)` : c.name === c.slug ? c.slug : `${c.name} (${c.slug})`}
                  </option>
                ))}
              </select>
            </label>
            {p.launchReason && <small>Launch unavailable. {p.launchReason}</small>}
            <button type="submit" disabled={busy || (drafts[p.id] ?? "") === (p.collection ?? "")}>
              {p.collection && !drafts[p.id] ? "Unmap" : "Map"}
            </button>
          </form>
        ))
      )}
      <div className="connection-buttons">
        <button type="button" disabled={busy} onClick={onCancel}>
          Done
        </button>
      </div>
      {projects !== null && <small role="status">{note}</small>}
    </div>
  );
}
