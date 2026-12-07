import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { registerSW } from "virtual:pwa-register";
import "./index.css";
import { captureReturn, forgetSignIn } from "./t3Return";
import Start from "./Start.tsx";
import { startPage } from "./startPage.ts";
import { instance, keepReading, loadInstance } from "./instance.ts";
import { readSignIn, signInAsked, signedIn } from "./signInState.ts";
import { loginChanged } from "./loginStorage";
import { SignInPage } from "./SignIn.tsx";

window.addEventListener("beforeinstallprompt", (event) => {
  event.preventDefault();
  Object.assign(window, { observatoryInstall: event });
});

// A page the Memories view's bookmark sent (bookmarklet.ts): read from the address and taken out of it first. Its tab
// shows the page for saving instead of the sky, and is not reloaded into a new build, which would lose what came; when
// the engine doesn't serve the Memories view (memory.tools off) it draws the app as any tab does, kept up to date again.
captureReturn();
window.addEventListener("observatory-access-lost", forgetSignIn);
const { captured, plain } = startPage(registerSW);
let saving = Boolean(captured);

const root = createRoot(document.getElementById("root")!);
// Another tab signed out or changed the login. Cover its old frames immediately and bootstrap
// this tab with the session now held by the browser.
window.addEventListener("storage", event => {
  if (!loginChanged(event)) return;
  document.documentElement.classList.add("privacy-curtain");
  window.location.reload();
});
// Who this browser is signed in as (docs/security.md, Signing in), before anything is read: with sign-in required and
// nobody signed in, the sign-in page is all there is, and every data route would answer 401 anyway. Signed in, a fresh
// start draws that login's own things.
// While the sign-in page shows, settings read late wait for it to close rather than draw the app over it.
let signingIn = false;
const signIn = (required: boolean) => {
  signingIn = true;
  root.render(
    <StrictMode>
      <SignInPage required={required} onDone={() => (required || signedIn().person || signedIn().screen ? window.location.reload() : draw())} />
    </StrictMode>,
  );
};
const who = await readSignIn();
const blocked = !!who?.required && !who.person && !who.screen;
// The launcher's Open household sign-in (apps/android-launcher, HouseholdSignIn.kt) asks for the sign-in page by
// address: shown when nobody is signed in here, and taken out of the address either way.
const asked = window.location.hash === "#sign-in";
if (asked) history.replaceState(history.state, "", window.location.pathname + window.location.search);
const askedSignIn = asked && !blocked && !!who?.available && !who.person && !who.screen;
if (blocked) signIn(true);
else if (askedSignIn) signIn(false);
window.addEventListener(signInAsked, () => signIn(false));
// The engine refused this browser's session (signed out elsewhere, removed, suspended): read again who it is, and with
// sign-in required go back to the sign-in page.
window.addEventListener("observatory-access-lost", () => {
  void readSignIn().then((now) => {
    if (now?.required && !now.person && !now.screen) window.location.reload();
  });
});

// The install's name, people and time zone come first: charts and "today" depend on them.
const read = blocked ? true : await loadInstance();
let drawn = 0;
const draw = () => {
  signingIn = false;
  const title = saving ? `Save to ${instance().name}` : instance().name;
  if (title !== document.title) document.title = title;
  root.render(
    <StrictMode>
      <Start captured={captured} drawn={drawn} plain={unserved} />
    </StrictMode>,
  );
};
// The engine's first answer said it doesn't serve the Memories view: the app, named and kept up to date as any tab.
function unserved() {
  saving = false;
  plain();
  draw();
}
if (!blocked && !askedSignIn) draw();
// Settings read late draw the app afresh, so nothing keeps the stand-in's zone or person. The page for saving keeps
// what is typed in it: it is drawn again with its new name, not afresh.
if (!read)
  keepReading(() => {
    drawn += 1;
    if (!signingIn) draw();
  });
