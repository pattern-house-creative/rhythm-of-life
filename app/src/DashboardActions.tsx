import { useEffect, useId, useRef } from "react";
import type { ReactNode, Ref } from "react";
import {
  Check,
  House,
  Maximize2,
  Minimize2,
  PanelRight,
  Settings,
} from "lucide-react";
import "./DashboardActions.css";

export interface DashboardScreen {
  fullScreen: (dashboard: string) => void;
  // Whether this session lists a saved dashboard of that id: a page's mark that
  // names one opens it full screen (markLeadsTo, dashboards.ts).
  saved?: (dashboard: string) => boolean;
  home: string | null;
  setHome: (dashboard: string) => void;
  // Opens Settings → Sharing at a share (the reader's "Shared with N"). Only a host that offers Share gives it: never
  // the launcher's reader or Studio, so a dashboard there has no Share item at all (ShareSheet.tsx).
  openShare?: (share: string) => void;
}

export function DashboardSizeButton({
  exit = false,
  onClick,
  ref,
}: {
  exit?: boolean;
  onClick: () => void;
  // A pane of Dashboards moves keyboard focus here as it goes full screen and back (DashboardBrowser.tsx).
  ref?: Ref<HTMLButtonElement>;
}) {
  const label = exit ? "Exit full screen" : "Full screen";
  const Icon = exit ? Minimize2 : Maximize2;
  return (
    <button
      ref={ref}
      type="button"
      className="dashboard-icon"
      title={label}
      aria-label={label}
      onClick={onClick}
    >
      <Icon size={18} aria-hidden="true" />
    </button>
  );
}

// A disclosure with ordinary tab stops: its contents include a switch and permission details.
export function DashboardActions({
  id,
  screen,
  onReader,
  children,
  editsOn,
  open,
  setOpen,
}: {
  id: string;
  screen?: DashboardScreen;
  onReader?: () => void;
  children: ReactNode;
  editsOn: boolean;
  open: boolean;
  setOpen: (open: boolean) => void;
}) {
  const menuId = useId();
  const root = useRef<HTMLDivElement>(null);
  const trigger = useRef<HTMLButtonElement>(null);
  const menu = useRef<HTMLDivElement>(null);
  const label = editsOn ? "Dashboard settings, edits on" : "Dashboard settings";
  useEffect(() => {
    if (!open) return;
    const outside = (event: Event) => {
      if (event.target instanceof Node && !root.current?.contains(event.target))
        setOpen(false);
    };
    // A sandboxed page receives its own pointer events. Entering its frame blurs the window.
    const blur = () => setOpen(false);
    document.addEventListener("pointerdown", outside, true);
    document.addEventListener("focusin", outside, true);
    window.addEventListener("blur", blur);
    const first = menu.current?.querySelector<HTMLElement>(
      "button:not(:disabled), summary",
    );
    (first ?? menu.current)?.focus({ preventScroll: true });
    return () => {
      document.removeEventListener("pointerdown", outside, true);
      document.removeEventListener("focusin", outside, true);
      window.removeEventListener("blur", blur);
    };
  }, [open, setOpen]);
  const close = () => {
    setOpen(false);
    trigger.current?.focus({ preventScroll: true });
  };
  return (
    <div
      className="dashboard-settings"
      data-settings-open={open || undefined}
      ref={root}
      onKeyDown={(event) => {
        if (open && event.key === "Escape") {
          event.preventDefault();
          event.stopPropagation();
          close();
        }
      }}
    >
      <button
        ref={trigger}
        className={`dashboard-icon${editsOn ? " edits-on" : ""}`}
        type="button"
        title={label}
        aria-label={label}
        aria-expanded={open}
        aria-controls={open ? menuId : undefined}
        onClick={() => setOpen(!open)}
      >
        <Settings size={18} aria-hidden="true" />
      </button>
      {open && (
        <div
          ref={menu}
          id={menuId}
          className="dashboard-settings-menu"
          role="group"
          aria-label="Dashboard settings"
          tabIndex={-1}
        >
          {children}
          {onReader && (
            <button
              type="button"
              onClick={() => {
                close();
                onReader();
              }}
            >
              <PanelRight size={16} aria-hidden="true" />
              Open in the explorer
            </button>
          )}
          {screen &&
            (screen.home === id ? (
              <span className="dashboard-home">
                <Check size={16} aria-hidden="true" />
                This screen's Home
              </span>
            ) : (
              <button
                type="button"
                onClick={() => {
                  close();
                  screen.setHome(id);
                }}
              >
                <House size={16} aria-hidden="true" />
                Set as Home here
              </button>
            ))}
        </div>
      )}
    </div>
  );
}
