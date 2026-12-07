import type { Dashboard, DashboardData } from "./dashboards";
import type { GraphSession } from "./liveGraph";

type Reads = Pick<GraphSession, "dashboard" | "dashboardData">;

// A launcher page's first reads, asked for as its script starts, before React draws and beside the household's
// settings (launcherCard.tsx, launcherPage.tsx), instead of after them: the dashboard's latest version, and as soon as
// it answers, what that version's feeds hold now (`preview`: a card's size). These are the very reads the page makes
// anyway, at the same addresses, so the launcher can have made them already and hand them to the page
// (apps/android-launcher EarlyReads.kt, docs/dev/performance.md, the launcher's order of reads).
//
// The session it answers hands each read once to the first caller that asks for exactly it: the latest version of
// that dashboard, then that version's data at that size. A read for another version or size, a read after the first
// and a read of another dashboard go to the household as they always did, so a refresh or Try again is never answered
// from these. Nothing is kept: a caller that does not ask leaves them unused. `version` lets the page look at the
// version as it arrives without taking it.
export function earlyDashboardReads<S extends Reads>(
  session: S,
  id: string,
  preview: boolean,
): { session: S; version: Promise<Dashboard | null> | undefined } {
  const version = session.dashboard?.(id, undefined);
  const data: Promise<DashboardData | null> | undefined =
    version &&
    session.dashboardData &&
    version.then((d) =>
      d?.id === id ? session.dashboardData!(id, d.version, undefined, preview) : null,
    );
  // Each is awaited later or never; a failure here is the caller's to see on its own read.
  void version?.catch(() => undefined);
  void data?.catch(() => undefined);
  let versionTaken = !version,
    dataTaken = !data;
  const own = <T>(read: Promise<T>, signal?: AbortSignal) =>
    !signal
      ? read
      : new Promise<T>((resolve, reject) => {
          const abort = () =>
            reject(new DOMException("The read was cancelled.", "AbortError"));
          if (signal.aborted) return abort();
          signal.addEventListener("abort", abort, { once: true });
          read
            .then(resolve, reject)
            .finally(() => signal.removeEventListener("abort", abort));
        });
  const answered: S = {
    ...session,
    dashboard:
      session.dashboard &&
      ((asked: string, at?: number, signal?: AbortSignal) => {
        if (!versionTaken && asked === id && at === undefined) {
          versionTaken = true;
          return own(version!, signal);
        }
        return session.dashboard!(asked, at, signal);
      }),
    dashboardData:
      session.dashboardData &&
      (async (
        asked: string,
        at?: number,
        signal?: AbortSignal,
        small?: boolean,
      ) => {
        if (
          !dataTaken &&
          asked === id &&
          !!small === preview &&
          at !== undefined
        ) {
          dataTaken = true;
          const opened = await own(version!, signal);
          // Preserve the failure from this exact read. A denied or transient response must
          // reach the page, not trigger a second immediate request behind its retry policy.
          if (opened?.id === id && opened.version === at) {
            const read = await own(data!, signal);
            return read?.dashboard.id === id && read.dashboard.version === at ? read : null;
          }
        }
        return session.dashboardData!(asked, at, signal, small);
      }),
  };
  return { session: answered, version };
}
