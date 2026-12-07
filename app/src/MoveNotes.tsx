import { useEffect, useState } from "react";
import { X } from "lucide-react";
import type { PrivateMove } from "./dashboards";
import type { GraphSession } from "./liveGraph";
import { personName } from "./instance";
import "./Sharing.css";

// A note shows for 10 seconds, as a share's first open does (ShareNotes.tsx).
const noteMs = 10_000;
// Asked again every two minutes while the page is shown.
const askMs = 120_000;
const seenKey = "rhythm.privateMoves.seen";

function seen(): Set<string> {
  try {
    const kept: unknown = JSON.parse(localStorage.getItem(seenKey) ?? "[]");
    return new Set(Array.isArray(kept) ? kept.filter((k) => typeof k === "string") : []);
  } catch {
    return new Set();
  }
}
function remember(keys: Set<string>) {
  try {
    localStorage.setItem(seenKey, JSON.stringify([...keys].slice(-200)));
  } catch {
    // Not kept: the same note may show once more on this screen.
  }
}
const keyOf = (m: PrivateMove) => `${m.kind}:${m.by}:${m.at}`;

// When another member makes something of the Household's their own Private (Make private, Make it mine), every open
// screen of the household says so once, in a short note in the screen-note style, for 14 days after
// (docs/dev/family-accounts.md section 4 (f)): "Alex made Garden private: the household no longer reads it". Only with
// memory scopes on: the first answer says whether the levels are on, and with them off nothing is asked again.
export function MoveNotes({
  session,
}: {
  session: Pick<GraphSession, "dashboardMoves"> | null;
}) {
  const [queue, setQueue] = useState<PrivateMove[]>([]);
  const ask = session?.dashboardMoves;
  useEffect(() => {
    if (!ask) return;
    const controller = new AbortController();
    let timer: ReturnType<typeof setTimeout> | undefined;
    const look = async () => {
      let moves: PrivateMove[] | null;
      try {
        moves = await ask(controller.signal);
      } catch {
        moves = [];
      }
      if (controller.signal.aborted || moves === null) return;
      const known = seen();
      const fresh = moves.filter((m) => !known.has(keyOf(m))).reverse();
      if (fresh.length) {
        fresh.forEach((m) => known.add(keyOf(m)));
        remember(known);
        setQueue((q) => [...q, ...fresh]);
      }
      timer = setTimeout(() => {
        if (document.visibilityState === "visible") void look();
        else timer = setTimeout(() => void look(), askMs);
      }, askMs);
    };
    void look();
    return () => {
      controller.abort();
      clearTimeout(timer);
    };
  }, [ask]);
  const note = queue[0];
  useEffect(() => {
    if (!note) return;
    const timer = setTimeout(() => setQueue((q) => q.slice(1)), noteMs);
    return () => clearTimeout(timer);
  }, [note]);
  if (!note) return null;
  return (
    <p className="screen-note share-note" role="status" key={keyOf(note)}>
      <span>
        {personName(note.by)} made {note.title} private: the household no
        longer reads {note.kind === "dashboard" ? "that dashboard" : "it"}
      </span>
      <button aria-label="Dismiss" onClick={() => setQueue((q) => q.slice(1))}>
        <X size={16} aria-hidden="true" />
      </button>
    </p>
  );
}
