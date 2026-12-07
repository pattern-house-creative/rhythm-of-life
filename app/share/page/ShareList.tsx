import { useEffect, useState } from "react";
import { cleanList, guestRead } from "./reads";
import type { ShareList as List } from "./reads";
import { signOutHref, TopBar } from "./TopBar";
import { endDay } from "./words";

type Listed =
  | { kind: "loading" }
  | { kind: "listed"; list: List }
  | { kind: "signed_out" }
  | { kind: "failed" };

// The share address's root: the shares that name the signed-in guest's email, each a link to it.
export function ShareList() {
  const [listed, setListed] = useState<Listed>({ kind: "loading" });
  // Each Try again reads the list once more.
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    const controller = new AbortController();
    void guestRead("list", {}, controller.signal).then((answer) => {
      if (controller.signal.aborted) return;
      const list = answer.ok ? cleanList(answer.value) : null;
      setListed(
        list
          ? { kind: "listed", list }
          : !answer.ok && answer.kind === "signed_out"
            ? { kind: "signed_out" }
            : { kind: "failed" },
      );
    });
    return () => controller.abort();
  }, [attempt]);

  return (
    <div className="guest">
      <TopBar title="Shared with you" />
      <main className="guest-main guest-listing">
        {listed.kind === "loading" && (
          <p className="guest-note" role="status">
            Looking for your shares…
          </p>
        )}
        {listed.kind === "signed_out" && (
          <div className="guest-note" role="status">
            <p>Your sign-in has ended.</p>
            <button type="button" onClick={() => location.reload()}>
              Sign in again
            </button>
          </div>
        )}
        {listed.kind === "failed" && (
          <div className="guest-note" role="status">
            <p>Couldn't look for your shares just now.</p>
            <button
              type="button"
              onClick={() => {
                setListed({ kind: "loading" });
                setAttempt((a) => a + 1);
              }}
            >
              Try again
            </button>
          </div>
        )}
        {listed.kind === "listed" && (
          <>
            <p className="guest-who">Signed in as {listed.list.email}</p>
            {listed.list.shares.length ? (
              <ul className="guest-shares">
                {listed.list.shares.map((s) => (
                  <li key={s.id}>
                    <a href={`/s/${s.id}`}>
                      <span className="guest-share-title">{s.title}</span>
                      <span className="guest-share-meta">
                        From {s.from} · ends {endDay(s.endsAt)}
                      </span>
                    </a>
                  </li>
                ))}
              </ul>
            ) : (
              <div className="guest-note">
                <p>Nothing is shared with this email right now.</p>
                <p>
                  <a href={signOutHref}>Sign out</a>
                </p>
              </div>
            )}
          </>
        )}
      </main>
    </div>
  );
}
