import { useCallback, useEffect, useId, useLayoutEffect, useRef, useState } from "react";
import type { PointerEvent, RefObject } from "react";
import { flushSync } from "react-dom";
import { ChevronLeft, ChevronRight, House, Search, X } from "lucide-react";
import { beside, give, settleSlide, slideSlop } from "./openPlaces";
import "./PhoneBar.css";

// The phone's bar (docs/dev/screens.md, "One place per thing on a phone"): under every dashboard, Memories and the sky, the
// open one before the one shown, the one shown and the one after it, in the order they were opened. Sliding along it
// follows the finger and moves one place, and a tap on a side name does the same. The middle unfolds the list in place
// over the page: the open ones, then what else there is, with Home at its foot. App keeps what is open and shows it; this
// draws the bar, moves the pages as a finger does, and says what was asked. It takes only gestures that start on it.

export interface OpenRow {
  id: string;
  title: string;
}
const ease = "cubic-bezier(0.2, 0.8, 0.2, 1)";
const slideMs = 240;

// An open place as it is drawn: App and the Dashboards reader mark each one.
const surfaceOf = (id: string | null) =>
  id === null ? null : document.querySelector<HTMLElement>(`[data-open-place="${id}"]`);
const still = () => window.matchMedia?.("(prefers-reduced-motion: reduce)").matches ?? false;
const shift = (x: number) => `translate3d(${x}px, 0, 0)`;

export function PhoneBar({
  order,
  shown,
  home,
  more,
  memories,
  unfolded,
  onFold,
  onShow,
  onSearch,
  onClose,
  onHome,
}: {
  // The open ones along the bar, and the one shown.
  order: OpenRow[];
  shown: string;
  // This phone's Home dashboard, which is always open: it has no close control.
  home: string | null;
  // The saved dashboards not open, by name, and whether Memories is offered beside them.
  more: OpenRow[];
  memories: boolean;
  unfolded: boolean;
  onFold: (unfolded: boolean) => void;
  // Shows an open place or opens one: along the bar (the bar keeps the keyboard's place), or chosen from the list.
  onShow: (id: string, how: "along" | "chosen") => void;
  onSearch: () => void;
  onClose: (id: string) => void;
  onHome: () => void;
}) {
  const listId = useId();
  const names = useRef<HTMLDivElement>(null);
  const middle = useRef<HTMLButtonElement>(null);
  const list = useRef<HTMLDivElement>(null);
  const rows = useRef<HTMLDivElement>(null);
  const ids = order.map((o) => o.id);
  const { previous, next } = beside(ids, shown);
  const titleOf = (id: string | null) => order.find((o) => o.id === id)?.title ?? "";
  const at = ids.indexOf(shown);
  // What a move along the bar is said as, while that place shows.
  const [said, setSaid] = useState({ id: "", text: "" });

  // One place along the bar, from where the finger left it (`moved`, 0 for a tap): what shows changes first, so the page
  // answers at once, and both pages then finish the way the finger was going. With reduced motion it simply appears.
  const moving = useRef<Animation[]>([]);
  const settleNow = () => {
    for (const a of moving.current.splice(0)) a.cancel();
  };
  useEffect(() => settleNow, []);
  const play = (el: HTMLElement | null, from: number, to: number) => {
    if (!el?.animate) return;
    moving.current.push(
      el.animate(
        // A page on its way out is hidden already: it stays in sight until it has gone.
        [
          { transform: shift(from), visibility: "visible" },
          { transform: shift(to), visibility: "visible" },
        ],
        { duration: slideMs, easing: ease },
      ),
    );
  };
  const along = (to: string, side: "previous" | "next", moved = 0) => {
    settleNow();
    const width = window.innerWidth;
    const from = side === "next" ? width : -width;
    const leaving = surfaceOf(shown);
    // The side name pressed goes once the last one that way shows: the keyboard is then on the middle name.
    if (to === (side === "next" ? ids.at(-1) : ids[0]) && document.activeElement?.closest(".phone-bar-side"))
      middle.current?.focus({ preventScroll: true });
    flushSync(() => {
      setSaid({ id: to, text: `${titleOf(to)}, ${ids.indexOf(to) + 1} of ${ids.length} open` });
      onShow(to, "along");
    });
    if (still()) return;
    play(leaving, moved, -from);
    play(surfaceOf(to), moved + from, 0);
    play(names.current, (moved + from) / 3, 0);
  };

  const drag = useSlide(names, unfolded, {
    start: settleNow,
    follow: (dx) => {
      const to = dx < 0 ? next : previous;
      const moved = to ? dx : give(dx);
      if (still()) return moved;
      const width = window.innerWidth;
      const here = surfaceOf(shown);
      if (here) here.style.transform = shift(moved);
      for (const id of [previous, next]) {
        const el = surfaceOf(id);
        if (!el) continue;
        el.style.visibility = id === to ? "visible" : "";
        el.style.transform = id === to ? shift(moved + (id === next ? width : -width)) : "";
      }
      if (names.current) names.current.style.transform = shift(moved / 3);
      return moved;
    },
    end: (dx, speed, moved) => {
      for (const id of [shown, previous, next]) {
        const el = surfaceOf(id);
        if (el) el.style.transform = el.style.visibility = "";
      }
      if (names.current) names.current.style.transform = "";
      const width = window.innerWidth;
      const side = settleSlide(dx, speed, width);
      const to = side === "next" ? next : side === "previous" ? previous : null;
      if (side && to) return along(to, side, moved);
      if (still() || !moved) return;
      const toward = dx < 0 ? next : previous;
      const from = dx < 0 ? width : -width;
      play(surfaceOf(shown), moved, 0);
      play(surfaceOf(toward), moved + from, from);
      play(names.current, moved / 3, 0);
    },
  });

  // Escape folds the list first, whatever has the focus; the keyboard is then where it was unfolded from.
  const fold = useCallback(
    (focus: boolean) => {
      onFold(false);
      if (focus) middle.current?.focus({ preventScroll: true });
    },
    [onFold],
  );
  useEffect(() => {
    if (!unfolded) return;
    const key = (e: KeyboardEvent) => {
      if (e.key !== "Escape") return;
      e.preventDefault();
      e.stopPropagation();
      fold(true);
    };
    window.addEventListener("keydown", key, true);
    return () => window.removeEventListener("keydown", key, true);
  }, [unfolded, fold]);
  // Folded by the phone's Back with the focus in the list: it goes to the middle name, not to the top of the page. A row
  // chosen hands it to what it opened.
  const wasUnfolded = useRef(unfolded);
  const chose = useRef(false);
  useLayoutEffect(() => {
    if (wasUnfolded.current && !unfolded && !chose.current && document.activeElement === document.body)
      middle.current?.focus({ preventScroll: true });
    wasUnfolded.current = unfolded;
    chose.current = false;
    // Unfolded, the one shown is in sight.
    if (unfolded)
      list.current?.querySelector('[aria-current="page"]')?.scrollIntoView?.({ block: "nearest" });
  }, [unfolded]);

  // Rows below the list's edge: they fade above Home until the last one is in view (PhoneBar.css).
  useLayoutEffect(() => {
    const el = rows.current;
    if (!unfolded || !el) return;
    const mark = () => {
      el.toggleAttribute("data-more", el.scrollHeight - el.clientHeight - el.scrollTop > 1);
    };
    mark();
    el.addEventListener("scroll", mark, { passive: true });
    window.addEventListener("resize", mark);
    return () => {
      el.removeEventListener("scroll", mark);
      window.removeEventListener("resize", mark);
    };
  }, [unfolded, order.length, more.length]);

  const choose = (id: string) => {
    if (id === shown) return fold(true);
    chose.current = true;
    onShow(id, "chosen");
  };
  const close = (id: string) => {
    const closable = ids.filter((o) => o !== home);
    const i = closable.indexOf(id);
    const then = closable[i + 1] ?? closable[i - 1];
    flushSync(() => onClose(id));
    // The keyboard goes on to the row that took its place.
    const row = then && list.current?.querySelector<HTMLElement>(`[data-close="${then}"]`);
    (row || middle.current)?.focus({ preventScroll: true });
  };

  return (
    <>
      {unfolded && <div className="phone-bar-shade" aria-hidden="true" onClick={() => fold(false)} />}
      <nav className="phone-bar" aria-label="Open pages" data-unfolded={unfolded || undefined}>
        <div className="phone-bar-strip" {...drag}>
          <div ref={names} className="phone-bar-names">
            {previous !== null && (
              <button
                key="previous"
                type="button"
                className="phone-bar-side"
                data-side="previous"
                aria-label={`Previous: ${titleOf(previous)}`}
                onClick={() => along(previous, "previous")}
              >
                <ChevronLeft size={16} aria-hidden="true" />
                <span className="phone-bar-name">{titleOf(previous)}</span>
              </button>
            )}
            <button
              key="middle"
              ref={middle}
              type="button"
              className="phone-bar-middle"
              aria-label={`${titleOf(shown)}, ${at + 1} of ${ids.length} open. List of pages`}
              aria-expanded={unfolded}
              aria-controls={unfolded ? listId : undefined}
              onClick={() => onFold(!unfolded)}
            >
              <span className="phone-bar-name">{titleOf(shown)}</span>
            </button>
            {next !== null && (
              <button
                key="next"
                type="button"
                className="phone-bar-side"
                data-side="next"
                aria-label={`Next: ${titleOf(next)}`}
                onClick={() => along(next, "next")}
              >
                <span className="phone-bar-name">{titleOf(next)}</span>
                <ChevronRight size={16} aria-hidden="true" />
              </button>
            )}
          </div>
        </div>
        {unfolded && (
          <div ref={list} id={listId} className="phone-bar-list">
            <div ref={rows} className="phone-bar-scroll">
              <ul aria-label="Open">
                {order.map(({ id, title }) => (
                  <li key={id} data-shown={id === shown || undefined}>
                    <button
                      type="button"
                      className="phone-bar-row"
                      aria-current={id === shown ? "page" : undefined}
                      onClick={() => choose(id)}
                    >
                      <span className="phone-bar-name">{title}</span>
                    </button>
                    {id !== home && (
                      <button
                        type="button"
                        className="phone-bar-close"
                        data-close={id}
                        aria-label={`Close ${title}`}
                        onClick={() => close(id)}
                      >
                        <X size={18} aria-hidden="true" />
                      </button>
                    )}
                  </li>
                ))}
              </ul>
              <ul aria-label="Open another">
                {memories && (
                  <li>
                    <button type="button" className="phone-bar-row" onClick={() => choose("memories")}>
                      <span className="phone-bar-name">Memories</span>
                    </button>
                  </li>
                )}
                <li>
                  <button
                    type="button"
                    className="phone-bar-row"
                    onClick={() => {
                      chose.current = true;
                      onSearch();
                    }}
                  >
                    <Search size={17} aria-hidden="true" />
                    <span className="phone-bar-name">Search</span>
                  </button>
                </li>
                {more.map(({ id, title }) => (
                  <li key={id}>
                    <button type="button" className="phone-bar-row" onClick={() => choose(id)}>
                      <span className="phone-bar-name">{title}</span>
                    </button>
                  </li>
                ))}
              </ul>
            </div>
            <button type="button" className="phone-bar-row phone-bar-home" onClick={onHome}>
              <House size={17} aria-hidden="true" />
              <span className="phone-bar-name">Home</span>
            </button>
          </div>
        )}
        <span className="sr-only" role="status">
          {said.id === shown ? said.text : ""}
        </span>
      </nav>
    </>
  );
}

// One finger (or the mouse's main button) sliding along the bar. Up and down stays the browser's (touch-action: pan-y),
// which takes the pointer back when it scrolls; a second finger, or a list unfolded, ends it where it began.
function useSlide(
  names: RefObject<HTMLDivElement | null>,
  off: boolean,
  on: {
    start: () => void;
    // Follows the finger, and says how far what it drew has moved.
    follow: (dx: number) => number;
    end: (dx: number, speed: number, moved: number) => void;
  },
) {
  const slide = useRef<{
    id: number;
    x: number;
    y: number;
    moved: number;
    sliding: boolean;
    // The last moments, for how fast the finger was going as it lifted.
    trail: { x: number; t: number }[];
  } | null>(null);
  // A slide that started on a name must not press it as the finger lifts.
  const slid = useRef(false);
  const finish = (e: PointerEvent<HTMLDivElement>, kept: boolean) => {
    const s = slide.current;
    if (!s || s.id !== e.pointerId) return;
    slide.current = null;
    if (!s.sliding) return;
    slid.current = true;
    setTimeout(() => (slid.current = false));
    const dx = e.clientX - s.x;
    const recent = s.trail.filter((p) => e.timeStamp - p.t <= 100);
    const first = recent[0];
    const speed = first && e.timeStamp > first.t ? (e.clientX - first.x) / (e.timeStamp - first.t) : 0;
    on.end(kept ? dx : 0, kept ? speed : 0, s.moved);
  };
  return {
    onPointerDown: (e: PointerEvent<HTMLDivElement>) => {
      if (slide.current) {
        // A second finger: back to where it was.
        const s = slide.current;
        slide.current = null;
        if (s.sliding) on.end(0, 0, s.moved);
        return;
      }
      if (off || !e.isPrimary || (e.pointerType === "mouse" && e.button !== 0)) return;
      slide.current = { id: e.pointerId, x: e.clientX, y: e.clientY, moved: 0, sliding: false, trail: [] };
    },
    onPointerMove: (e: PointerEvent<HTMLDivElement>) => {
      const s = slide.current;
      if (!s || s.id !== e.pointerId) return;
      const dx = e.clientX - s.x;
      if (!s.sliding) {
        if (Math.abs(dx) < slideSlop || Math.abs(dx) < Math.abs(e.clientY - s.y)) return;
        s.sliding = true;
        names.current?.parentElement?.setPointerCapture?.(e.pointerId);
        on.start();
      }
      s.trail.push({ x: e.clientX, t: e.timeStamp });
      if (s.trail.length > 12) s.trail.shift();
      s.moved = on.follow(dx);
    },
    onPointerUp: (e: PointerEvent<HTMLDivElement>) => finish(e, true),
    onPointerCancel: (e: PointerEvent<HTMLDivElement>) => finish(e, false),
    onClickCapture: (e: React.MouseEvent) => {
      if (!slid.current) return;
      slid.current = false;
      e.preventDefault();
      e.stopPropagation();
    },
  };
}
