// Settings > Members (SignIn.tsx; docs/security.md, Signing in): what GET /api/members answers, read field by field, so
// nothing outside its shape reaches the page.

export interface MemberSession {
  name: string;
  created: string;
  lastUsed: string | null;
}
export interface Member {
  id: string;
  status: string;
  family: string | null;
  sessions: MemberSession[];
  codes: string[];
}
export interface ScreenRow {
  name: string;
  sessions: MemberSession[];
  codes: string[];
}
export type MembersPage = { state: "reading" } | { state: "off" } | { state: "failed" } | { state: "shown"; people: Member[]; screens: ScreenRow[] };

const sessionsOf = (v: unknown): MemberSession[] =>
  Array.isArray(v)
    ? v.flatMap((s) =>
        s && typeof s === "object" && typeof (s as MemberSession).name === "string" && typeof (s as MemberSession).created === "string"
          ? [{ name: (s as MemberSession).name, created: (s as MemberSession).created, lastUsed: typeof (s as MemberSession).lastUsed === "string" ? (s as MemberSession).lastUsed : null }]
          : [],
      )
    : [];
const codesOf = (v: unknown): string[] => (Array.isArray(v) ? v.filter((c): c is string => typeof c === "string") : []);

export function readMembersPage(body: unknown): MembersPage {
  if (!body || typeof body !== "object") return { state: "failed" };
  const b = body as Record<string, unknown>;
  if (b.available !== true) return { state: "off" };
  if (!Array.isArray(b.people) || !Array.isArray(b.screens)) return { state: "failed" };
  return {
    state: "shown",
    people: b.people.flatMap((p) => {
      const r = p as Record<string, unknown>;
      return r && typeof r.id === "string" && typeof r.status === "string"
        ? [{ id: r.id, status: r.status, family: typeof r.family === "string" ? r.family : null, sessions: sessionsOf(r.sessions), codes: codesOf(r.codes) }]
        : [];
    }),
    screens: b.screens.flatMap((x) => {
      const r = x as Record<string, unknown>;
      return r && typeof r.name === "string" ? [{ name: r.name, sessions: sessionsOf(r.sessions), codes: codesOf(r.codes) }] : [];
    }),
  };
}


// Reads the page: the server's answer, or failed when none came.
export async function loadMembersPage(): Promise<MembersPage> {
  try {
    const response = await fetch("/api/members", { headers: { Accept: "application/json" } });
    return response.ok ? readMembersPage(await response.json()) : { state: "failed" };
  } catch {
    return { state: "failed" };
  }
}
