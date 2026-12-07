import { useEffect, useRef, useState } from "react";
import type { KeyboardEvent } from "react";

// Cloudflare Access's own sign-out, on the share address (docs/dev/sharing.md, Sign out).
export const signOutHref = "/cdn-cgi/access/logout";

// The guest page's slim top bar: the title, a refresh (only where there is something to refresh) and
// a ⋯ menu with About this share (where there is one) and Sign out. The menu closes on Escape, on a
// choice, and on a click or tap outside it; arrow keys move through it.
export function TopBar({
  title,
  onRefresh,
  cooling = false,
  onAbout,
}: {
  title: string;
  onRefresh?: () => void;
  // A refresh by hand was made under ten seconds ago: the button says so and does nothing.
  cooling?: boolean;
  onAbout?: () => void;
}) {
  const [open, setOpen] = useState(false);
  const menu = useRef<HTMLUListElement | null>(null),
    button = useRef<HTMLButtonElement | null>(null),
    box = useRef<HTMLDivElement | null>(null);
  const items = () =>
    Array.from(
      menu.current?.querySelectorAll<HTMLElement>('[role="menuitem"]') ?? [],
    );
  useEffect(() => {
    if (!open) return;
    items()[0]?.focus();
    const outside = (e: PointerEvent) => {
      if (!box.current?.contains(e.target as Node)) setOpen(false);
    };
    document.addEventListener("pointerdown", outside);
    return () => document.removeEventListener("pointerdown", outside);
  }, [open]);
  const keys = (e: KeyboardEvent) => {
    const all = items(),
      at = all.indexOf(document.activeElement as HTMLElement);
    if (e.key === "Escape") {
      e.preventDefault();
      setOpen(false);
      button.current?.focus();
    } else if (e.key === "ArrowDown" || e.key === "ArrowUp") {
      e.preventDefault();
      const step = e.key === "ArrowDown" ? 1 : -1;
      all[(at + step + all.length) % all.length]?.focus();
    } else if (e.key === "Tab") setOpen(false);
  };
  return (
    <header className="guest-bar">
      <h1 className="guest-title">{title}</h1>
      {onRefresh && (
        <button
          type="button"
          className="guest-icon"
          aria-label={cooling ? "Refresh (just refreshed)" : "Refresh"}
          aria-disabled={cooling}
          title={cooling ? "Just refreshed" : "Refresh"}
          onClick={() => {
            if (!cooling) onRefresh();
          }}
        >
          <span aria-hidden="true">↻</span>
        </button>
      )}
      <div className="guest-menu" ref={box} onKeyDown={keys}>
        <button
          ref={button}
          type="button"
          className="guest-icon"
          aria-label="More"
          aria-haspopup="menu"
          aria-expanded={open}
          aria-controls="guest-menu"
          onClick={() => setOpen((o) => !o)}
        >
          <span aria-hidden="true">⋯</span>
        </button>
        {open && (
          <ul id="guest-menu" role="menu" aria-label="More" ref={menu}>
            {onAbout && (
              <li role="none">
                <button
                  type="button"
                  role="menuitem"
                  onClick={() => {
                    setOpen(false);
                    onAbout();
                  }}
                >
                  About this share
                </button>
              </li>
            )}
            <li role="none">
              <a role="menuitem" href={signOutHref}>
                Sign out
              </a>
            </li>
          </ul>
        )}
      </div>
    </header>
  );
}
