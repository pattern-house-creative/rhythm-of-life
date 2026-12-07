import { useEffect, useId, useState } from "react";
import type { FormEvent } from "react";
import { LogIn, LogOut, UserRound } from "lucide-react";
import { instance } from "./instance";
import { loadMembersPage } from "./membersPage";
import type { MembersPage } from "./membersPage";
import { signInWith, signOut, useSignIn } from "./signInState";
import "./SignIn.css";

// Signing in to the app (docs/security.md, Signing in): the sign-in page, the header's line saying who is signed in,
// and the Members section of Settings for a Family admin's own session. A code is typed, sent once and kept nowhere.

// The sign-in page: one field for a one-time code. With sign-in required it is all the app shows until a code works;
// otherwise it opens from the header and Back returns to the household view.
export function SignInPage({
  required,
  onDone,
}: {
  required: boolean;
  onDone: () => void;
}) {
  const [code, setCode] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const field = useId();
  const said = useId();
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    setBusy(true);
    setError(null);
    const answer = await signInWith(code);
    setBusy(false);
    if (answer.ok) {
      setCode("");
      onDone();
    } else setError(answer.error);
  };
  let name = "Rhythm of Life";
  try {
    name = instance().name;
  } catch {
    // Before the install's name is known (sign-in required): the app's own.
  }
  return (
    <main className="household-signin" aria-labelledby={`${field}-title`}>
      <form className="household-signin-card" onSubmit={submit}>
        <h1 id={`${field}-title`}>Sign in to {name}</h1>
        <p className="household-signin-lead">
          Type the one-time code you were given. It works once, for a short
          while, and signs in this browser alone. A screen code signs in a
          shared screen, which shows the household’s things only.
        </p>
        <label htmlFor={field}>Code</label>
        <input
          id={field}
          value={code}
          onChange={(e) => setCode(e.target.value)}
          autoComplete="one-time-code"
          autoCapitalize="characters"
          spellCheck={false}
          maxLength={40}
          placeholder="ABCD-EFGH-JKMN"
          aria-describedby={error ? said : undefined}
          aria-invalid={error ? true : undefined}
          required
        />
        {error && (
          <p id={said} className="household-signin-error" role="alert">
            {error}
          </p>
        )}
        <div className="household-signin-actions">
          <button
            type="submit"
            className="household-signin-primary"
            disabled={busy || !code.trim()}
          >
            <LogIn size={16} aria-hidden="true" />{" "}
            {busy ? "Signing in…" : "Sign in"}
          </button>
          {!required && (
            <button type="button" onClick={onDone}>
              Back
            </button>
          )}
        </div>
        <p className="household-signin-note">
          No code? Ask whoever runs Rhythm at home: they make one on the Members
          page or on the host.
        </p>
      </form>
    </main>
  );
}

// The header's line: who this browser is signed in as, with Sign out; or Sign in while nobody is and signing in is
// offered here. Nothing while signing in is off, so the header is as it was.
export function SignedIn({
  onSignIn,
  onMembers,
}: {
  onSignIn: () => void;
  onMembers: () => void;
}) {
  const who = useSignIn();
  const [busy, setBusy] = useState(false);
  const [notEnded, setNotEnded] = useState(false);
  // A fresh start draws the new login's own things (or the sign-in page, when it is required).
  const restart = () => window.location.reload();
  if (notEnded)
    return (
      <span className="signed-in signed-in-notice" role="alert">
        <span>
          Signed out on this browser, but the household couldn’t be reached to
          end the session there: a Family admin can sign it out on the Members
          page.
        </span>
        <button className="signed-in-link" onClick={restart}>
          OK
        </button>
      </span>
    );
  if (!who.available) return null;
  const out = async () => {
    setBusy(true);
    const { ended } = await signOut();
    setBusy(false);
    if (ended) restart();
    else setNotEnded(true);
  };
  if (!who.person && !who.screen)
    return (
      <button
        className="signed-in signed-in-out"
        onClick={onSignIn}
        title="Sign in"
      >
        <LogIn size={15} aria-hidden="true" />
        <span>Sign in</span>
      </button>
    );
  const label = who.person ? who.person.name : `${who.screen} screen`;
  return (
    <span className="signed-in" aria-label={`Signed in as ${label}`}>
      <UserRound size={15} aria-hidden="true" />
      <span className="signed-in-name">{label}</span>
      {who.admin && (
        <button className="signed-in-link" onClick={onMembers}>
          Members
        </button>
      )}
      <button
        className="signed-in-link"
        onClick={() => void out()}
        disabled={busy}
        aria-label="Sign out"
      >
        <LogOut size={14} aria-hidden="true" />
        <span>Sign out</span>
      </button>
    </span>
  );
}

const when = (iso: string) => {
  const at = new Date(iso);
  return Number.isNaN(at.getTime())
    ? ""
    : at.toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" });
};

async function membersStep(
  body: Record<string, unknown>,
): Promise<Record<string, unknown>> {
  try {
    const response = await fetch("/api/members", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    });
    const answer = (await response.json().catch(() => null)) as Record<
      string,
      unknown
    > | null;
    if (!response.ok || !answer)
      return {
        ok: false,
        reason:
          "No answer came back. The list is read again to show where it stands.",
      };
    if (answer.available !== true)
      return {
        ok: false,
        reason: "Members opens only for a Family admin’s own session.",
      };
    return answer;
  } catch {
    return {
      ok: false,
      reason:
        "No answer came back. The list is read again to show where it stands.",
    };
  }
}

// Settings > Members, for a Family admin's own session alone: who can sign in, their sign-in codes and sessions, and
// the shared screens'. It shows people and sessions, never a record. A code made here is shown once, here, and gone
// when the section is left. A code made for someone else signs its holder in as that person, Private and all, so the
// admin can sign in as anyone (docs/security.md, Signing in): it says so beside the code, and the setup audit records it.
type CodeFor = "other" | "self" | "screen";
export function MembersSection() {
  const who = useSignIn();
  const [page, setPage] = useState<MembersPage>({ state: "reading" });
  const [shown, setShown] = useState<{
    label: string;
    code: string;
    expires: string;
    for: CodeFor;
  } | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [screen, setScreen] = useState("");
  const [busy, setBusy] = useState(false);
  const screenField = useId();
  const people = (() => {
    try {
      return instance().people;
    } catch {
      return [];
    }
  })();
  const nameOf = (id: string) => people.find((p) => p.id === id)?.name ?? id;

  const read = () => loadMembersPage().then(setPage);
  // Asked for only by an admin's own session: anyone else's would be refused, so it isn't asked at all.
  const admin = who.admin;
  useEffect(() => {
    if (!admin) return;
    let live = true;
    void loadMembersPage().then((next) => live && setPage(next));
    return () => {
      live = false;
    };
  }, [admin]);

  const step = async (
    body: Record<string, unknown>,
    label?: string,
    codeFor: CodeFor = "other",
  ) => {
    if (busy) return;
    setBusy(true);
    setMessage(null);
    const answer = await membersStep(body);
    setBusy(false);
    if (
      answer.ok === true &&
      typeof answer.code === "string" &&
      typeof answer.expires === "string"
    )
      setShown({
        label: label ?? "",
        code: answer.code,
        expires: answer.expires,
        for: codeFor,
      });
    else if (answer.ok !== true)
      setMessage(
        typeof answer.reason === "string" ? answer.reason : "That wasn’t done.",
      );
    await read();
  };

  if (!who.admin)
    return (
      <p className="settings-lead">
        Members opens only for a Family admin’s own session.
      </p>
    );
  if (page.state === "reading")
    return <p className="settings-lead">Reading who can sign in…</p>;
  if (page.state === "off")
    return (
      <p className="settings-lead">
        Members opens only for a Family admin’s own session.
      </p>
    );
  if (page.state === "failed")
    return (
      <p className="settings-lead">
        Members can’t be read right now.{" "}
        <button onClick={() => void read()}>Try again</button>
      </p>
    );
  return (
    <div className="members">
      <p className="settings-lead">
        Each person signs in with a one-time code, on this app or on their
        phone’s launcher. A code works once, for at most an hour. A screen code
        signs in a shared screen, which shows the household’s things only.
        Nothing anyone keeps private is shown here.
      </p>
      {shown && (
        <div className="members-code" role="status">
          <p>
            Code for {shown.label}:{" "}
            <strong className="members-code-value">{shown.code}</strong>
          </p>
          {shown.for === "other" && (
            <p className="members-code-warning">
              Whoever holds it signs in as {shown.label}, and reads what they
              keep private; give it to them alone.
            </p>
          )}
          <p className="settings-lead">
            Works once, until {when(shown.expires)}.
            {shown.for === "screen"
              ? " It signs in that screen alone, which shows the household’s things only."
              : ""}{" "}
            It isn’t shown again.
          </p>
          <button onClick={() => setShown(null)}>Done</button>
        </div>
      )}
      {message && (
        <p className="household-signin-error" role="alert">
          {message}
        </p>
      )}
      <h3>People</h3>
      <ul className="members-list">
        {page.people.map((p) => (
          <li key={p.id} className="members-row">
            <div className="members-who">
              <strong>{nameOf(p.id)}</strong>
              <small>
                {p.family === "admin"
                  ? "Family admin"
                  : p.family === "member"
                    ? "In Family"
                    : "Not in Family"}
                {p.status !== "current" ? ` · ${p.status}` : ""}
                {p.codes.length
                  ? ` · ${p.codes.length} code${p.codes.length === 1 ? "" : "s"} waiting`
                  : ""}
              </small>
            </div>
            {p.sessions.length > 0 && (
              <ul className="members-sessions">
                {p.sessions.map((s) => (
                  <li key={s.name}>
                    <span>
                      Signed in {when(s.created)}
                      {s.lastUsed ? ` · last used ${when(s.lastUsed)}` : ""}
                    </span>
                    <button
                      disabled={busy}
                      onClick={() =>
                        void step({ op: "sign_out", session: s.name })
                      }
                    >
                      Sign out
                    </button>
                  </li>
                ))}
              </ul>
            )}
            {p.status === "current" && (
              <div className="members-actions">
                <button
                  disabled={busy}
                  onClick={() =>
                    void step(
                      { op: p.family ? "code" : "invite", person: p.id },
                      nameOf(p.id),
                      p.id === who.person?.id ? "self" : "other",
                    )
                  }
                >
                  {p.family ? "Make a sign-in code" : "Invite to Family"}
                </button>
                {p.codes.length > 0 && (
                  <button
                    disabled={busy}
                    onClick={() =>
                      void step({ op: "revoke_codes", person: p.id })
                    }
                  >
                    Cancel waiting codes
                  </button>
                )}
                {p.sessions.length > 1 && (
                  <button
                    disabled={busy}
                    onClick={() => void step({ op: "sign_out", person: p.id })}
                  >
                    Sign out everywhere
                  </button>
                )}
                {p.family && p.id !== who.person?.id && (
                  <button
                    disabled={busy}
                    onClick={() => void step({ op: "remove", person: p.id })}
                  >
                    Remove from Family
                  </button>
                )}
              </div>
            )}
          </li>
        ))}
      </ul>
      <h3>Shared screens</h3>
      {page.screens.length === 0 && (
        <p className="settings-lead">No shared screen is signed in.</p>
      )}
      <ul className="members-list">
        {page.screens.map((x) => (
          <li key={x.name} className="members-row">
            <div className="members-who">
              <strong>{x.name}</strong>
              <small>
                {x.sessions.length} signed in
                {x.codes.length
                  ? ` · ${x.codes.length} code${x.codes.length === 1 ? "" : "s"} waiting`
                  : ""}
              </small>
            </div>
            <div className="members-actions">
              <button
                disabled={busy}
                onClick={() => void step({ op: "end_screen", screen: x.name })}
              >
                Sign out this screen
              </button>
            </div>
          </li>
        ))}
      </ul>
      <form
        className="members-screen-form"
        onSubmit={(e) => {
          e.preventDefault();
          const name = screen.trim().toLowerCase();
          if (/^[a-z0-9][a-z0-9-]{0,23}$/.test(name)) {
            void step(
              { op: "screen_code", screen: name },
              `the ${name} screen`,
              "screen",
            );
            setScreen("");
          } else
            setMessage(
              "A screen’s name is up to 24 lower-case letters, digits and dashes, such as kitchen.",
            );
        }}
      >
        <label htmlFor={screenField}>Make a code for a shared screen</label>
        <input
          id={screenField}
          value={screen}
          onChange={(e) => setScreen(e.target.value)}
          placeholder="kitchen"
          maxLength={24}
        />
        <button type="submit" disabled={busy || !screen.trim()}>
          Make a screen code
        </button>
      </form>
    </div>
  );
}
