import { useEffect, useState } from "react";
import { X } from "lucide-react";
import type { ShareNote } from "./sharing";
import { useSharing, watchNotes } from "./sharingStore";
import "./Sharing.css";

// A note shows for 10 seconds, as a screen's own does (LiveScreen.tsx).
const noteMs = 10_000;

// The first time someone opens a share, every open screen says so in a short note in the screen-note style (design
// 6.8): "alex@example.invalid opened Race Week for the first time". Not a popup and not a Home card: it fades by itself
// or is dismissed, and several show one after another. Asked every two minutes while the page is shown, only while
// sharing is on (sharingStore.ts, watchNotes); Settings → Sharing marks the same first opens on each person.
export function ShareNotes() {
  const sharing = useSharing(true);
  const on = sharing.phase === "on";
  const [queue, setQueue] = useState<ShareNote[]>([]);
  useEffect(() => {
    if (!on) return;
    return watchNotes((notes) => setQueue((q) => [...q, ...notes]));
  }, [on]);
  const note = queue[0];
  useEffect(() => {
    if (!note) return;
    const timer = setTimeout(() => setQueue((q) => q.slice(1)), noteMs);
    return () => clearTimeout(timer);
  }, [note]);
  if (!note) return null;
  return (
    <p
      className="screen-note share-note"
      role="status"
      key={`${note.share}:${note.email}:${note.at}`}
    >
      <span>
        {note.email} opened {note.title || "a shared dashboard"} for the first
        time
      </span>
      <button aria-label="Dismiss" onClick={() => setQueue((q) => q.slice(1))}>
        <X size={16} aria-hidden="true" />
      </button>
    </p>
  );
}
