import { useEffect, useRef, useState, useSyncExternalStore } from "react";
import type { RefObject } from "react";
import { focusQuestion } from "./memoryFocus";
import { phoneRule } from "./openPlaces";

// Memories on a phone (docs/dev/design-system.md, Memories on a phone): the memories come first, and saving, the filters and
// everything an open memory offers beyond Edit and Add a note unfold in place from one line each. The view is one tree at
// both sizes; this is what it asks about the phone: whether it is on one, what its keyboard covers, and a fold's focus.

// On a phone by the app's one rule, upright or sideways, which MemoryView.css has too.
const isPhone = () => window.matchMedia?.(phoneRule).matches ?? false;
const follow = (changed: () => void) => {
  const rule = window.matchMedia?.(phoneRule);
  rule?.addEventListener?.("change", changed);
  return () => rule?.removeEventListener?.("change", changed);
};
export const usePhone = () => useSyncExternalStore(follow, isPhone);

// How much of the view the phone's keyboard covers, said on the view itself (--memory-keyboard), so its bottom line and the
// form in it stand above the keys. A browser that makes the page shorter for its keyboard covers nothing; a page pinched
// larger has no keyboard to make room for.
export function useKeyboardRoom(
  view: RefObject<HTMLElement | null>,
  phone: boolean,
) {
  useEffect(() => {
    const el = view.current;
    const seen = window.visualViewport;
    if (!phone || !el || !seen) return;
    const mark = () => {
      const covered =
        seen.scale > 1.01
          ? 0
          : el.getBoundingClientRect().bottom - seen.offsetTop - seen.height;
      el.style.setProperty(
        "--memory-keyboard",
        `${Math.max(0, Math.round(covered))}px`,
      );
    };
    mark();
    seen.addEventListener("resize", mark);
    seen.addEventListener("scroll", mark);
    return () => {
      seen.removeEventListener("resize", mark);
      seen.removeEventListener("scroll", mark);
      el.style.removeProperty("--memory-keyboard");
    };
  }, [view, phone]);
}

// Something that unfolds in place from its trigger. Focus goes into it when it unfolds (into: a field of it, else itself) and
// back to its trigger when it folds, unless a person has gone on somewhere else. What is typed in it is the view's own state,
// and it is folded with `hidden`, never taken away, so nothing in it is lost.
export function useFold(into?: RefObject<HTMLElement | null>) {
  const [open, set] = useState(false);
  const trigger = useRef<HTMLButtonElement>(null);
  const inside = useRef<HTMLDivElement>(null);
  const was = useRef(open);
  useEffect(() => {
    if (was.current === open) return;
    was.current = open;
    const active = document.activeElement;
    if (open) {
      if (into?.current) into.current.focus();
      else if (inside.current) focusQuestion(inside.current);
    } else if (
      !active ||
      active === document.body ||
      inside.current?.contains(active)
    )
      trigger.current?.focus({ preventScroll: true });
  }, [open, into]);
  return { open, set, trigger, inside };
}
export type Fold = ReturnType<typeof useFold>;
