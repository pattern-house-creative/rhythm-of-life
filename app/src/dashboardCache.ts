import type { Dashboard, DashboardData } from "./dashboards";
import { instance } from "./instance";

// The last version and feed data read for each dashboard, in memory only, so
// reopening one (or opening it from its corner card) draws at once while it is
// read again. Kept, like the rest of the app's private state, behind the
// privacy curtain while the tab is hidden, and cleared when it
// goes offline or loses access.
const versions = new Map<string, Dashboard>();
const reads = new Map<string, DashboardData>();
const key = (id: string, version?: number) => `${id}:${version ?? "latest"}`;
const current = <T extends { readScope?: string }>(value: T | undefined) =>
  value?.readScope === instance().readScope ? value : undefined;

export const dashboardCache = {
  version: (id: string, version?: number) => current(versions.get(key(id, version))),
  data: (id: string, version: number) => current(reads.get(key(id, version))),
  keepVersion(d: Dashboard, asked?: number) {
    versions.set(key(d.id, asked), d);
    versions.set(key(d.id, d.version), d);
  },
  keepData(read: DashboardData) {
    reads.set(key(read.dashboard.id, read.dashboard.version), read);
  },
  forget(id: string) {
    for (const cache of [versions, reads]) {
      for (const k of cache.keys()) if (k.startsWith(id + ":")) cache.delete(k);
    }
  },
  clear() {
    versions.clear();
    reads.clear();
  },
};

if (typeof window !== "undefined") {
  const clear = () => dashboardCache.clear();
  for (const event of ["offline", "observatory-access-lost"])
    window.addEventListener(event, clear);
}
