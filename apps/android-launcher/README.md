# Android launcher

A Home screen for an Android phone that puts your household's dashboards beside your apps. It is a
native Kotlin and Compose app that talks to a Rhythm of Life install you already run: live dashboard
previews sit in the app grid, the sky of stars is behind the screen, and today's insight is at the
bottom.

> The development build (`0.1.30-dev`) and the owner-signed release (`0.1.30`) can be installed
> together. See [Prepare a daily-use release](#prepare-a-daily-use-release) for signing and setup.

> **Not a medical device.** The launcher can show a glucose reading from your install. It is for your
> information only. Never make treatment decisions from it: use your device's own display and your
> care team for those.

## What you get

- **Your apps, as a launcher.** A four-column Home grid, a dock with six places and a drawer of every
  app Android exposes to the launcher, including available work-profile apps with their Android badges.
  Personal and work copies keep distinct pins. Apps remain available if your install or Android System WebView is unavailable.
- **App icons that belong to the sky.** **Settings → Appearance**, under **App icons**, offers three styles for Home, the dock and the
  drawer. **Sky**, the default, draws each app as a glyph on a dark glass tile, inked in the launcher colour
  nearest the app's own: the app's themed (monochrome) icon when it has one, otherwise a glyph traced from its
  artwork. **Glass** keeps each app's colours and swaps its white or coloured backdrop for the same tile.
  **Original** shows icons as Android draws them. An icon with no clear glyph, such as a photo, is set whole in
  the tile and dimmed a little. Work apps keep their badge.
- **Dashboard previews on Home.** A preview takes the room of four icons and redraws from fresh data.
  Touch it and the whole dashboard opens in a reader. On a dashboard that supports changes, a small **Edit** button sits at the top of the reader, mint with a dot while edits are on. Tap it for the **Allow edits** switch, a sentence saying what the dashboard can change and, folded under **View permissions**, every range or section it may write. Tap Edit again to fold them away. Visible Home cards stay in memory during drawer and reader navigation, pause when covered, and refresh when due.
- **The reader waits for you.** The reader is a card of its own in Android's Recents. Home, the Home gesture or switching
  to another app leaves it on the page you were reading; Recents or a quick switch brings you back to it. Turning the
  phone keeps the page. Android's Back, or **Return to Home**, closes the reader and takes it out of Recents. There is
  one reader: opening another dashboard replaces its page. If Android ends the app while the reader waits, Recents
  reopens the same dashboard, which checks access again first.
- **App drawer.** Swipe up from Home or the dock, or tap the search icon beside Settings. Choose **Grid**, **A–Z**, or **Categories**.
  Search the household catalog by title. **More Rhythm results** loads one more page. A result opens directly in
  the reader, including a record outside the current sky. **Retry** repeats a failed page and keeps earlier matches.
  In A–Z, slide your finger along the letters to jump through the list. The launcher remembers your choice.
  Swipe the top handle down to close, or use Android Back.
- **The sky.** "More sky" moves the grid down and shows the stars your install gives the launcher, with
  their links. Pinch, pan, touch a star to see what it is linked to, and open it.
- **Today's insight.** A strip at the bottom opens the day's insight with its points, sources and
  limitations. Choose a response, add a note if you like, and tap **Save feedback** to send it to
  your household. **Remind me later** offers tomorrow morning or next week. **Already handled**
  asks what happened.
- **A built-in glucose card,** offered only when your install says it has one.

- **Home pages.** Home never scrolls up and down. It holds as many rows as fit above the insight bar
  and the dock; apps and previews that do not fit go on another page. Swipe left for the next page and
  right to go back; the dots under the grid show where you are. Pressing Home while Home is showing
  returns to the first page. Returning from another app or restarting Home reopens the last page for
  that profile. A temporarily shorter screen can show more pages without changing saved slots.
  Rows occupied by Android widgets retain their height. Home fits an extra row when the remaining
  icons and labels have room. Resizing or restarting Home keeps the widget connected to its provider.
  The three most recently visited pages with previews stay in memory.
  Swiping back resumes those cards and lets them refresh when due.

Hold a tile to move it, to switch a dashboard between an icon and a preview, or to take it off Home.
Hold a lifted tile at the left or right edge of the screen to carry it to the previous or next page;
past the last page is a new, empty one. With a screen reader, each tile also offers **Move to previous
page** and **Move to next page**, and Home offers **Next Home page** and **Previous Home page**.
A new pin goes on the first page with room for it. Your Home layout, pages included, stays on the phone.

## Launcher features

Settings groups options under **Personalize**, **Home layout**, and **Household & activity**. Back returns to the previous list at the same scroll position.

- **Widgets and previews.** Hold empty Home space and choose **Dashboard previews** or **Android widgets**. Search by widget or app name, select a size, then complete any Android binding or configuration screen. Home tries the current page first. Hold a placed widget to resize, move or remove it.
- **App Library.** Swipe past the last Home page. A large icon launches its app. Tap the smaller icons, the category name or the card background to browse every member. Back, a right swipe or a tap outside returns to the same place in the library.
- **Folders and categories.** Drop an app onto the centre of another Home app, or use **Create or add to folder** in its actions. A mint outline names the app or folder before you release. A vertical line marks a reorder. Tap a folder to open its icons on Home. Hold a member and drag outside the folder to place it on Home, or choose **Edit**, select the app, then **Move to Home**. The last app takes the folder’s place. In the drawer, **Categories → Manage categories** lets you assign apps, rename groups and return apps to automatic grouping. Swipe left past the last Home page to browse category tiles. Tap a featured icon to launch it, or tap the category name to see every app. Categories with more than three apps also have a miniature group that opens the full list. Back or a right swipe returns to that page. Swipe up still opens search using your preferred drawer view. Suggestions require Android usage access.
- **Stacks.** Hold a preview and choose **Create dashboard stack**. Tap the position dots on the right edge to manage it. Choose one dashboard and **Move to Home**, or **Unstack all to Home** to keep every dashboard as an individual preview. Swipe vertically on the preview to switch dashboards. Swipe horizontally to page Home. Hold the stack for named navigation buttons or use its Next and Previous dashboard accessibility actions. **Smart Rotate** is optional. It learns only from your choices in that stack and profile, on this device. A clear preference over at least three recent days at the same time of day can switch the dashboard. A manual choice holds through that six-hour period. **Lock this dashboard** holds it until unlocked. Turning Smart Rotate off clears its history, and layout exports omit that history. **Rotate by hour** uses local time. A manual selection stays until the next hour when rotation is on, or until you change it when rotation is off.
- **Search and shortcuts.** Swipe up, then type an app, Android setting, published shortcut or household search term. A direct app match comes first. Android exposes app shortcuts to its default Home app. Hold an app to see its available shortcuts. The optional double-tap action works on empty Home space.
- **Profiles and backup.** Name a profile and choose the pages to copy into it. Each profile remembers its own pins and dock. Optional time-based suggestions offer a manual switch. Export saves the profiles, pins, drawer groups and appearance choices to a file you pick. **Preview a restore** shows the profiles, missing apps and widgets to reconnect. Choose **Restore layout** to apply it. Android grants and widget bindings are local to the device.
- **Quick capture.** Assign **Quick capture** to the empty-Home double tap in Settings, or open it from Settings. The floating composer keeps an unsent note, task or idea on this phone. Review the destination, then choose **Capture**. Notes and ideas go to memories as drafts for confirmation. Tasks can go to personal tasks or a visible project's backlog on a compatible install. Dictation and selected text files enter the draft for review. The device camera keeps photos on the phone. A retry with the same draft uses the same request.
- **Quick capture from another app.** In Rhythm Home settings, tap **Add Quick capture to Quick Settings** and confirm **Add** on Android 13 or newer. You can also swipe down twice, tap the pencil or **Edit**, and add **Quick capture** to your active tiles. From another app, open Quick Settings and tap the tile. Unlock if prompted. Type your draft, check its destination, then tap **Capture** to save and return. **Close** or Android **Back** keeps the draft and returns to the same app. If the keyboard handles Back first, press Back again. The tile and the Home gesture share the draft.
- **Notifications and playback.** Turn on indicators and grant Android notification access to see counts. TalkBack reads the full count, such as “1 notification” or “2 notifications.” A tile with no notifications has no badge. Notification titles in app actions have a separate switch. While a media app is playing, its actions offer **Pause playback**. Android settings lets you revoke access. Notification contents and media sessions stay on the device.

### Declared actions in a preview

Hold a dashboard preview and choose **Show declared quick actions**. A dashboard with an authored launcher preview can use its existing typed selection controls. The preview receives the selection through its usual data callback and acknowledges the revision when it renders. The arrow opens the full reader.

A dashboard author can also declare a check-off using a marker at the start of the version's HTML, immediately after the optional preview marker. For example, this declaration offers a **Check off watered** button for the dashboard's existing `garden` log write.

```html
<meta name="rhythm-launcher-check" content="garden:watered">
```

The saved dashboard version must declare the named log write, and its **Allow edits** switch must be on. The check-off uses the same versioned write and Undo as the reader. The preview shows the server's receipt or an unconfirmed result. Authored preview code continues to receive a read-only channel.

## What you need

- An Android phone on Android 9 or later.
- A Rhythm of Life install, `0.1.0-alpha.1` or later. Its app serves the launcher's pages
  (`launcher.html`, `launcher-card.html` and `launcher-companion.json`).
- **An HTTPS address for that install that the phone can reach.** The launcher refuses plain `http`.
  The [Tailscale recipe](../../deploy/exposure/tailscale/README.md) gives one inside your tailnet.
- To build it: Java 17 or later and the Android SDK with API 36.

## Build and install

From this folder, with `JAVA_HOME` and `ANDROID_HOME` set (or an ignored `local.properties` with
`sdk.dir`):

```sh
./gradlew :launcher:assembleDebug
```

On Windows PowerShell use `.\gradlew.bat`. The first build needs the internet: it downloads Gradle, the
packages the launcher builds with and the two fonts ([Fonts and licences](#fonts-and-licences)).

The APK is `launcher/build/outputs/apk/debug/launcher-debug.apk`, signed with your machine's debug key.
For development, install it with `adb install`, or copy it to the phone and open it. Android asks before it lets a new
app be the Home app; the launcher never changes that by itself.

### Prepare a daily-use release

Build the non-debuggable release locally with `./gradlew :launcher:assembleRelease`. The unsigned
artifact is `launcher/build/outputs/apk/release/launcher-release-unsigned.apk`. Android requires a
signature before installation. The release owner can sign this APK with their chosen, backed-up
release key using Android SDK Build Tools `apksigner sign --ks <keystore> --out launcher-release.apk
launcher-release-unsigned.apk`, then inspect the result with
`apksigner verify --verbose --print-certs launcher-release.apk`. Keep the keystore and credentials
outside the repository. Future updates use the same signing identity and a higher version code.

The signed app appears as **Rhythm OS (Release)** and uses the application ID
`io.github.pattern_house_creative.rhythm.launcher.release`. Install it alongside **Rhythm OS**.
Each launcher has its own settings and layout. You can open the release from the app drawer and
set it up while your existing launcher remains your default Home app.
Check Home/Back, reader backgrounding, work-profile launching, loss of access and battery use on the
device before selecting it as the daily Home app.

## Connect it to your install

Open the launcher's settings and choose **Household connection** and enter your install's address under **Household address**, such as
`https://rhythm.<tailnet>.ts.net`, then **Save address**. It must be `https`, with no user name, path,
query or fragment. Nothing about your install is built into the APK: no address, no token and no
pairing secret.

Saving an address that differs from the saved one clears the launcher's web session and removes the
stars, dashboards and previews pinned to Home; your apps stay on Home and in the dock. Settings says
so under the field before you save. **Save** on the address already saved only refreshes Home.

On the first connection Home gets up to two dashboard previews. After that you choose: "Add preview"
in the drawer, or hold an empty place on Home. A preview you remove stays removed.

"Disconnect and clear web session" in settings forgets the address and clears the launcher's cookies,
web storage and the web views' cache.

## What a dashboard preview shows

Every saved dashboard gets a preview with nothing extra to save. The launcher's card page reads the
dashboard's data at preview size (each feed's newest 200 rows, 20 memories and the first 4,000 characters of a
text, with `previewOf` saying how many there are; an older install sends all of it) and shows,
from the first feed it understands:

- for readings: the latest value or a labelled daily mean, with its unit and date, and a small chart;
- for a log: how many entries came back and the most recent one;
- for links: how many stars are linked, and their names;
- for a document: its title and a short excerpt.

A feed it does not understand shows "Open for details", and one that cannot be read is shown as
unavailable. A value that came back cut short is labelled partial; an old value is never shown as
current.

A dashboard can draw its own preview instead. Begin its saved HTML with exactly this element:

```html
<meta name="rhythm-launcher-preview" content="1">
```

Its `rhythm.onData` handler is then called with `mode: "card"`, `shape: "launcher"` and `edits: false`,
in the same sandboxed frame as every dashboard, with the same preview-sized data: count from a memories feed's
`count`, which stays the full number, rather than from the memories it lists. Draw for about 177 by 156 CSS pixels: one useful
value, a short line of context and, if it helps, a small chart. If the page fails, or does not report
that it has drawn within eight seconds, the generated preview is shown instead, with a label saying so.

## How it is kept safe

- **Only your install's address.** The web views load that one HTTPS origin and nothing else. A
  request to anywhere else is answered empty. In a Google Drive source reader, tap **Open original**
  to open the file in your Android browser. Google checks access using your browser's sign-in.
  The reader also shows a selectable file link you can copy.
- **Certificate errors are refused.** There is no "continue anyway".
- **No bridge into Android.** Pages get no JavaScript interface, no file or content access, no
  downloads, no permission grants and no third-party cookies.
- **Two permissions:** internet access, and seeing the network's state. It lists the apps that have a
  launcher icon, to show them.
- **Little is kept.** The address, your layout and a few preferences, in the app's private storage.
  Android's backup and device transfer are turned off for it. Dashboards, stars and insights are held
  in memory only. The web views cache the install's scripts and styles, which carry no household data (the install
  sends its pages `no-cache` and its answers `no-store`), so a preview or the reader opens without downloading
  them again; disconnecting clears that cache.
- **Screenshots are allowed.** Health data on a dashboard can therefore appear in a screenshot and in
  Android's recent-apps view. The reader's card there is named after the dashboard it shows.
- **Losing access closes it.** If your install answers 401 or 403, the launcher stops showing its
  data and points you to the sign-in in settings.

It uses the session your install gives its web app, through the web view's cookies. It holds no engine
token.

## What it does not do yet

- **Release signing is owner-managed.** The project builds an unsigned release APK. See [Prepare a daily-use release](#prepare-a-daily-use-release).
- **No sign-in that leaves your install's address.** A front door that sends you to another site to
  sign in, as Cloudflare Access does, is refused. An address you can reach without that, such as a
  tailnet one, works.
- **Tested mostly on an emulator.** The automated tests run on an emulator against a local stand-in
  for an install. On a real phone it has been used on one device, by hand.
- **No per-person sign-in.** It sees what your install's web app shows any browser at that address.
- **Reader and refresh behavior.** The reader keeps one web view while it waits in Recents, paused and hidden. On
  return it verifies household access before revealing that document. The installed web app manages scroll, filters
  and selection inside the dashboard. Rotation keeps the same page. After Android ends the process, Recents
  reopens the same dashboard at its start. The launcher gives Android the original destination and title for task
  restoration. It saves no dashboard HTML, browsing history, form values or credentials in that state. Signing out, saving another household address
  or losing access closes a waiting reader (the household sign-in page stays open when access is lost). Offline, the
  reader says so and reloads its page when the network comes back. While Home is visible, the launcher checks the
  household and dashboard list every minute. It can reuse successful graph metadata for five minutes. Going to an app
  and back keeps the household, its sky and the previews on screen while Home checks again behind them. Access denial
  or loss of the network clears them.
- **The sky is an overview.** It shows the stars the install returns for discovery, up to 2,000, not
  every record. Search finds the rest.

## Tests

```sh
./gradlew :launcher:testDebugUnitTest :launcher:lintDebug
```

runs the unit tests (layout, addresses the launcher must refuse, the sky's geometry) and Android lint.
CI runs these and builds the debug APK.

The emulator tests need an emulator you do not mind wiping, chosen by name:

```powershell
$env:ANDROID_SERIAL = 'emulator-5554'
.\gradlew.bat :launcher:connectedDebugAndroidTest
```

The tests of previews, the reader and the sky use a `fixture` build and a local server that stands in
for an install with made-up data. Build the web app first (`npm ci` and `npm run build` in `app/`), then:

```powershell
.\tests\prepare-fixture.ps1        # makes a seven-day certificate for the emulator, in build/
node tests/fixture-server.mjs      # serves https://127.0.0.1:9443 only
# in another terminal, with the emulator chosen as above:
.\gradlew.bat -PfixtureTests :launcher:connectedFixtureAndroidTest
```

Only the `fixture` build trusts that certificate, and only for the emulator's address of your
computer (`10.0.2.2`) or the emulator's own loopback for an isolated ADB reverse. It is a separate app
(`io.github.pattern_house_creative.rhythm.launcher.fixture`). For a second emulator, set `FIXTURE_PORT=9444`,
run `adb -s <serial> reverse tcp:9444 tcp:9444` and give the instrumentation runner
`-e fixturePort 9444 -e fixtureLoopback true`.

To measure the launcher (cold start, previews, the reader, resume, memory, idle CPU and drawer frames) against the
household it is connected to, the fixture server included, run `tests/perf-launcher.py` on the emulator; what it reads
and how is in `docs/dev/performance.md`.
Never install it on a phone you use.

## Fonts and licences

Everything the launcher draws itself takes its colours, type sizes, spacing and corners from one Kotlin
object, `Ui` in `UiTokens.kt`, under the web app's token names (`--ui-edge-strong` is `Ui.edgeStrong`).
Change a value there and in `app/src/index.css` together. Installed apps keep their own artwork.

The launcher uses Manrope and DM Sans, both under the SIL Open Font License 1.1. They are not kept in
this repository. Each build fetches them from the commit of
[google/fonts](https://github.com/google/fonts) that `licenses/font-sources.json` pins, and refuses a
file whose SHA-256 differs from the one written there. Their licences are in `licenses/` and go into
the APK with the fonts.

The launcher's own code is under the repository's [Apache License 2.0](../../LICENSE). The packages it
builds with are listed in [docs/licenses/gradle.json](../../docs/licenses/gradle.json).
