import { useEffect, useRef } from "react";
import MemoryView from "./MemoryView";
import type { MemoryClient } from "./memories";
// The view stands in the explorer's reader (.explorer-reader): its rules come after the view's, as they do there.
import "./Explorer.css";
import "./MemoriesPlace.css";

// Memories as a place of its own (docs/dev/screens.md, "One place per thing on a phone"): the same view the explorer
// draws over the sky on a desktop, standing alone. A phone keeps it open as it was left while another place shows, and
// the launcher's reader opens it (#rhythm-launcher=place:memories).
export default function MemoriesPlace({
  client,
  start = null,
  project = null,
  behind = false,
  onClose,
  onSaved,
}: {
  // None in the demo, which has no memories of its own.
  client: MemoryClient | undefined;
  // A memory or a project to open at, for the explorer's "Open in Memories".
  start?: string | null;
  project?: string | null;
  // Out of sight, or under the bar's list: Escape is not for this view.
  behind?: boolean;
  onClose: () => void;
  onSaved?: () => void;
}) {
  const back = useRef<(() => boolean) | null>(null);
  const rests = useRef(behind);
  useEffect(() => {
    rests.current = behind;
  });
  // Escape steps back a layer in the view first, as it does in the explorer; what is left is the app's (App.tsx).
  useEffect(() => {
    const key = (e: KeyboardEvent) => {
      if (
        e.key === "Escape" &&
        !rests.current &&
        !document.documentElement.hasAttribute("data-arranging") &&
        back.current?.()
      )
        e.stopPropagation();
    };
    window.addEventListener("keydown", key, true);
    return () => window.removeEventListener("keydown", key, true);
  }, []);
  return (
    <div className="explorer memories-place">
      {client ? (
        <MemoryView
          client={client}
          start={start}
          startProject={project}
          back={back}
          onClose={onClose}
          onSaved={onSaved}
        />
      ) : (
        <section className="explorer-reader memory-view" aria-label="Memories">
          <h2 tabIndex={-1}>Memories</h2>
          <p className="memory-empty">Memories are not part of the demo.</p>
        </section>
      )}
    </div>
  );
}
