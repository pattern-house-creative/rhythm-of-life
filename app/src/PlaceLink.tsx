import type { MouseEvent, ReactNode } from "react";
import { placeHash } from "./places";
import type { Place } from "./places";

// A link to a place: its own address, so it opens in a new tab or is copied as one, and a plain click moves here.
export function PlaceLink({
  to,
  go,
  current,
  className,
  children,
}: {
  to: Place | null;
  go: (place: Place | null) => void;
  current?: boolean;
  className?: string;
  children: ReactNode;
}) {
  const follow = (e: MouseEvent<HTMLAnchorElement>) => {
    if (e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
    e.preventDefault();
    go(to);
  };
  return (
    <a
      href={placeHash(to) || "#"}
      className={className}
      aria-current={current ? "page" : undefined}
      onClick={follow}
    >
      {children}
    </a>
  );
}
