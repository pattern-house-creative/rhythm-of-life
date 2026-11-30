import type { SignIn } from "./connections";

// Only an opaque attempt id, the connection row and the deadline survive navigation.
// T3's state, authorization code, approval URL and callback stay out of storage.
const key = "rhythm.t3.attempt";
const uuid = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;
type Attempt = { id: string; row: string; expires: number };
type Return = { attempt: Attempt; url: string } | { message: string };
let callback: Return | null = null;
let expiry: ReturnType<typeof setTimeout> | undefined;

export function releaseReturn() {
  clearTimeout(expiry);
  document.documentElement.removeAttribute("data-t3-return");
}

export function automaticReturn() {
  try {
    if (location.protocol !== "https:" && !["localhost", "127.0.0.1", "[::1]"].includes(location.hostname)) return false;
    sessionStorage.setItem(key + ".probe", "1");
    sessionStorage.removeItem(key + ".probe");
    return true;
  } catch { return false; }
}

export function pendingSignIn(): Attempt | null {
  try {
    const value = JSON.parse(sessionStorage.getItem(key) ?? "null");
    if (value && uuid.test(value.id) && (value.row === "provider:t3" || uuid.test(value.row))
      && Number.isFinite(value.expires) && value.expires > Date.now()) return value;
    sessionStorage.removeItem(key);
  } catch { /* Storage may be unavailable. */ }
  return null;
}

export function forgetSignIn() {
  callback = null;
  releaseReturn();
  try { sessionStorage.removeItem(key); } catch { /* Storage may be unavailable. */ }
}

export function rememberSignIn(signIn: SignIn, row: string) {
  if (signIn.redirect !== location.origin + "/?rhythm-t3-sign-in=" + signIn.id) return false;
  const expires = Math.min(Date.parse(signIn.expiresAt ?? ""), Date.now() + 600_000);
  if (!Number.isFinite(expires) || expires <= Date.now()) return false;
  try {
    sessionStorage.setItem(key, JSON.stringify({ id: signIn.id, row, expires }));
    return true;
  } catch { return false; }
}

// Scrub even a malformed or unsolicited return before bootstrap or worker registration.
// Only the tab that started the attempt can submit it.
export function captureReturn() {
  const url = new URL(location.href);
  if (!url.searchParams.has("rhythm-t3-sign-in")) return;
  history.replaceState(null, "", "/#/settings/connections");
  const attempt = pendingSignIn();
  if (!attempt || url.pathname !== "/" || url.href.length > 4000 ||
      url.searchParams.getAll("rhythm-t3-sign-in").length !== 1 || url.searchParams.get("rhythm-t3-sign-in") !== attempt.id) {
    callback = { message: "This sign-in has ended or belongs to another tab. Start it again in Connections." };
    return;
  }
  forgetSignIn();
  callback = { attempt, url: url.href };
  document.documentElement.setAttribute("data-t3-return", "");
  expiry = setTimeout(() => {
    if (callback) callback = { message: "This sign-in has expired. Start it again." };
    releaseReturn();
  }, Math.min(60000, attempt.expires - Date.now()));
}

export function takeReturn(): Return | null {
  const value = callback;
  callback = null;
  return value;
}
