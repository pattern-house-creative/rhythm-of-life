// The launcher entries also watch for a login change without loading the sign-in page.
export const loginKey = "rhythm-of-life.login";
export const loginChanged = (event: StorageEvent) => event.key === null || event.key === loginKey;

const kept = () => {
  try {
    return localStorage.getItem(loginKey);
  } catch {
    // No storage: no login was kept for anyone.
    return null;
  }
};
// Whether the login kept in this browser is another one than at the last ask (or at the start). A page the launcher
// paused can miss the storage event, so a card asks again when it is shown, before it draws what it kept.
export function loginWatch() {
  let last = kept();
  return () => {
    const now = kept();
    if (now === last) return false;
    last = now;
    return true;
  };
}
