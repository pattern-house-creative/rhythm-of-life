import { Suspense, lazy, useEffect, useRef, useState } from "react";
import { DashboardSizeButton } from "./DashboardActions";
import type { GraphSession } from "./liveGraph";
import type { DashboardParts } from "./DashboardView";
import { useHandedFocus } from "./launcherCards";

const DashboardView = lazy(() => import("./DashboardView"));
export function FullScreen({
  id,
  title,
  session,
  exit,
  onOpenStar,
  parts,
  nativeReader = false,
  openShare,
}: {
  id: string;
  title: string;
  session: GraphSession;
  exit: () => void;
  onOpenStar: (graphId: string) => void;
  // Its native parts: the map, the tiles and the cards (App.tsx).
  parts?: DashboardParts;
  // Android provides Back/Home and safe-area sizing for this reader.
  nativeReader?: boolean;
  // Share in its settings menu, where the host offers it (never the launcher's reader, which gives none).
  openShare?: (share: string) => void;
}) {
  const [header, setHeader] = useState<HTMLDivElement | null>(null);
  const ref = useRef<HTMLElement>(null);
  const focusAsk = useHandedFocus(nativeReader ? id : null);
  // Focus comes here, out of the content now covered, and goes back once it is shown again.
  useEffect(() => {
    const before = document.activeElement as HTMLElement | null;
    ref.current?.focus({ preventScroll: true });
    return () => {
      if (before?.isConnected) before.focus({ preventScroll: true });
    };
  }, []);
  return (
    <section
      ref={ref}
      tabIndex={-1}
      className={`full-screen${nativeReader ? " native-reader" : ""}`}
      aria-label={`${title}, full screen`}
    >
      <h1 className="sr-only">{title}</h1>
      {!nativeReader && (
        <div className="dashboard-top dashboard-full-header">
          <DashboardSizeButton exit onClick={exit} />
          <div className="dashboard-full-info" ref={setHeader} />
        </div>
      )}
      <Suspense
        fallback={
          <p className="dashboard-status" aria-busy="true">
            Opening this dashboard…
          </p>
        }
      >
        <DashboardView
          key={id}
          id={id}
          session={session}
          onOpenStar={onOpenStar}
          bare
          stays={nativeReader}
          focusAsk={focusAsk}
          fullHeader={nativeReader ? undefined : header}
          openShare={nativeReader ? undefined : openShare}
          {...parts}
        />
      </Suspense>
    </section>
  );
}
