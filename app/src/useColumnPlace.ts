import { useEffect, useRef, useState } from "react";
import { columnToReturnTo, placesKept, savePlace } from "./pagePlace";

// How long a scroll has rested before it is kept, and how long a return waits for the parts to be tall enough; the same
// as the page's own bridge (dashboardFrame.ts).
const restMs = 200;
const returnMs = 2_000;
const touches = ["pointerdown", "touchstart", "wheel", "keydown"] as const;

// A dashboard arranged with Home's parts folds into one column on a phone, and the app scrolls it (PartsGrid), not the
// page. In the launcher's reader that column's scroll is part of the dashboard's place (pagePlace.ts): kept once a scroll
// comes to rest, and put back on a return once the page has drawn, at the column's end when it grew shorter, and no
// longer than until the person touches it. Anywhere else this does nothing. The ref is for the element around the grid.
export function useColumnPlace(id: string, drawn: boolean) {
  const around = useRef<HTMLDivElement>(null);
  const [left] = useState(() => ({
    top: placesKept() ? columnToReturnTo(id) : 0,
  }));
  useEffect(() => {
    const column = around.current?.querySelector<HTMLElement>(".parts");
    if (!drawn || !column || !placesKept()) return;
    let going = left.top > 0,
      now = 0,
      rest = 0,
      frame = 0;
    const until = performance.now() + returnMs;
    const keep = () => {
      clearTimeout(rest);
      rest = 0;
      savePlace(id, { column: now });
    };
    const scrolled = () => {
      // Read as it moves: a reader hidden a moment later covers the page, and a covered one has no scroll.
      if (going || !column.clientHeight) return;
      now = column.scrollTop;
      clearTimeout(rest);
      rest = window.setTimeout(keep, restMs);
    };
    const hidden = () => {
      if (document.hidden && rest) keep();
    };
    const stay = () => {
      going = false;
      for (const name of touches) column.removeEventListener(name, stay);
    };
    const step = () => {
      if (!going) return;
      const end = column.scrollHeight - column.clientHeight;
      column.scrollTop = Math.min(left.top, end);
      if (end >= left.top || performance.now() > until) {
        left.top = 0;
        stay();
      } else frame = requestAnimationFrame(step);
    };
    column.addEventListener("scroll", scrolled, { passive: true });
    document.addEventListener("visibilitychange", hidden);
    if (going) {
      for (const name of touches)
        column.addEventListener(name, stay, { passive: true });
      step();
    }
    return () => {
      stay();
      clearTimeout(rest);
      cancelAnimationFrame(frame);
      column.removeEventListener("scroll", scrolled);
      document.removeEventListener("visibilitychange", hidden);
    };
  }, [id, drawn, left]);
  return around;
}
