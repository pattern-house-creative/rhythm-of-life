import { useEffect, useRef, useState } from "react";
import type { ReactNode, Ref } from "react";
import { ArrowLeft, Brain, ExternalLink, FilePlus } from "lucide-react";

// What an upright phone's sky shows in its sheet that a wider screen shows elsewhere (Explorer.tsx,
// docs/dev/design-system.md "The sky on a phone"): what unfolds behind View, and a chosen star in
// short, with its connections and its other actions folded under it. Nothing here opens a popup:
// each part unfolds in the sheet, takes focus as it does, and gives it back to its button.

// View: how to look (the three modes, the sky's own controls) and, folded, what is needed less often.
export function ViewSheet({
  id,
  modes,
  controls,
  filters,
  matches,
  memoriesButton,
  onMemories,
  upload,
  onHome,
}: {
  id: string;
  modes: ReactNode;
  // The sky draws its controls in here (Constellation's controlsIn).
  controls: (slot: HTMLElement | null) => void;
  filters: ReactNode;
  // What the filters light now, with the way to its list.
  matches: { text: string; list: () => void } | null;
  // Memories and Home, where no bar under the sky has them (PhoneBar.tsx).
  memoriesButton: Ref<HTMLButtonElement>;
  onMemories?: () => void;
  upload: { busy: boolean; pick: () => void } | null;
  onHome?: () => void;
}) {
  const group = useRef<HTMLDivElement>(null);
  useEffect(() => group.current?.focus({ preventScroll: true }), []);
  // Open from the start while something is filtered, so a filter is never a hidden reason.
  const [more, setMore] = useState(matches !== null);
  return (
    <div
      id={id}
      ref={group}
      tabIndex={-1}
      className="view-sheet"
      role="group"
      aria-label="How to look"
    >
      <div
        className="sheet-choices"
        role="group"
        aria-label="Graph exploration mode"
      >
        {modes}
      </div>
      <div
        ref={controls}
        className="sheet-choices"
        role="group"
        aria-label="Zoom and names"
      />
      <details
        className="view-more"
        open={more}
        onToggle={(e) => setMore(e.currentTarget.open)}
      >
        <summary>Filters and more</summary>
        <div className="view-filters">{filters}</div>
        <div role="status">
          {matches && (
            <button className="sheet-row" onClick={matches.list}>
              {matches.text}
            </button>
          )}
        </div>
        {upload && (
          <button
            className="sheet-row"
            disabled={upload.busy}
            onClick={upload.pick}
            title="PDF, text or Markdown"
          >
            <FilePlus size={16} aria-hidden="true" /> Add a document
          </button>
        )}
        {onMemories && (
          <button
            ref={memoriesButton}
            className="sheet-row"
            onClick={onMemories}
          >
            <Brain size={16} aria-hidden="true" /> Memories
          </button>
        )}
        {onHome && (
          <button className="sheet-row" onClick={onHome}>
            <ArrowLeft size={16} aria-hidden="true" /> Back to Home
          </button>
        )}
      </details>
    </div>
  );
}

// The part of a star's sheet that is unfolded, if any.
export type StarPart = "links" | "more";

// A chosen star: one sentence about it, whatever must be said before anything else (a replaced
// fact, a work item), and three buttons. Its name is the sheet's own heading.
export function StarSheet({
  about,
  notes,
  open,
  part,
  onPart,
  links,
  more,
}: {
  about: string;
  notes: ReactNode;
  // Its reader, its dashboard or its place at the source, and what a wider screen's button says.
  // A star with nothing to open has none.
  open: { words: string; run?: () => void; href?: string } | null;
  part: StarPart | null;
  onPart: (part: StarPart | null) => void;
  links: ReactNode;
  more: ReactNode;
}) {
  const linksButton = useRef<HTMLButtonElement>(null),
    moreButton = useRef<HTMLButtonElement>(null),
    region = useRef<HTMLElement>(null),
    was = useRef(part);
  useEffect(() => {
    const before = was.current;
    was.current = part;
    if (before === part) return;
    if (part) region.current?.focus({ preventScroll: true });
    // Folded by its button, focus is there already; folded by a pull or Escape it was inside.
    else if (document.activeElement === document.body)
      (before === "links" ? linksButton : moreButton).current?.focus({
        preventScroll: true,
      });
  }, [part]);
  const toggle = (
    name: StarPart,
    words: string,
    button: Ref<HTMLButtonElement>,
  ) => (
    <button
      ref={button}
      aria-expanded={part === name}
      aria-controls={part === name ? `star-${name}` : undefined}
      onClick={() => onPart(part === name ? null : name)}
    >
      {words}
    </button>
  );
  return (
    <>
      <p className="star-about">{about}</p>
      {notes}
      <div className="sheet-choices star-choices">
        {open &&
          (open.href ? (
            <a
              className="star-open"
              href={open.href}
              target="_blank"
              rel="noopener noreferrer"
              title={open.words}
            >
              Open <ExternalLink size={14} aria-hidden="true" />
            </a>
          ) : (
            <button className="star-open" title={open.words} onClick={open.run}>
              Open
            </button>
          ))}
        {toggle("links", "Connections", linksButton)}
        {toggle("more", "More", moreButton)}
      </div>
      {part && (
        <section
          key={part}
          id={`star-${part}`}
          ref={region}
          tabIndex={-1}
          className={`star-part star-${part}`}
          aria-label={part === "links" ? "Connections" : "More"}
        >
          {part === "links" ? links : more}
        </section>
      )}
    </>
  );
}
