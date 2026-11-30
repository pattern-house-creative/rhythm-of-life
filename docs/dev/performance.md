# Measuring performance

Two scripts take the same baseline every time, so a change can be measured against it. Both only read: they open
pages, wait, pan, zoom, tap a star or a preview and go back. They record timings, counts and sizes, never content.
Which stars the sky shows is a separate question, with its own fixtures: [sky-selection.md](sky-selection.md).

## The web app and its API

`app/tests/perf-baseline.py` (Python Playwright and a Chromium-based browser: Edge or Chrome):

```sh
npm --prefix app run build && npm --prefix app start      # the built demo on http://127.0.0.1:8080
python app/tests/perf-baseline.py http://127.0.0.1:8080 --rounds 3 --out baseline.json
```

Point it at the built demo, served by the app's own server so the sizes and headers are a real build's (Vite's dev
and preview servers are not), or at an install's address. In the browser every POST other than the map's read (`/api/graph`) is aborted
before it leaves, so it registers no screen and writes nothing. It reports:

- **API:** p50 and p95 of the instance, dashboard list, insights, map and the first dashboard and its data, each over
  one kept-alive connection; each answer's size, its gzip size, whether the server compressed it when asked and its
  size on the wire then, and its `Cache-Control`.
- **Pages:** time to the first star on Home (desktop and phone), and to a dashboard reader's frame and its drawn page;
  request counts and bytes, long tasks and heap. On an install whose mode is live it also opens the launcher's own
  pages, `launcher.html` (the full reader) and `launcher-card.html` (one Home preview at 170 by 170 CSS pixels), each
  in a fresh browser context, as a launcher's first preview or reader loads them (after that its WebViews take the
  app's scripts from their cache; `perf-launcher.py` measures that on the emulator).
- **The sky:** stars and DOM nodes drawn, main-thread time per second while the ambient sky is idle, frame times while
  panning and zooming, and the time from tapping a star to the explorer. The demo has a few dozen stars; on the demo,
  `--sky-stars 300` answers the browser's map read with 300 fictional stars made from the demo's own (linked in chains
  with cross-links around the hubs, the last six with no link and no cluster), so the sky is measured on what an
  install's overview holds. `--late-dashboards 14` also lists 14 fictional dashboards once the first star is drawn, as
  an install's list arrives after its map: the sky then lays out again with them, the shape the live sky has.

### The sky at rest

The idle budget is 50 ms of main-thread time per second on 300 stars, dashboard stars beside them included; the
baseline samples seconds 6 to 11 after the first star appears. `createGraph` lays the sky out whole before it is
drawn, and the layout is final from there: no force runs afterwards. When the stars must move (the dashboard list
arriving after the map and the sky laying out again, a selection pushing its neighbours out, a dragged star let go),
`Constellation.tsx` glides each displaced star from where it is drawn to its place in 650 ms, places the names on the
last frame and asks for no further frame; a held star follows the pointer. A sky at rest asks for no frame at all; the
camera, a resize, the webfonts and a pointer still place names. (Before, the force layout eased the stars back after
such a second layout for up to ten seconds, redrawing every star each frame: about 0.7 s of every second on a desktop
sky through the whole baseline window.) The slow drift is one composited transform on the whole sky (`sky-drift` in
`App.css`) and the lines breathe together as one group (`edges-breathe`), so neither repaints a star or a line. The explorer opening on the
ambient sky's own stars takes their places from it and skips the settling passes (`createGraph`'s seed), and its code,
fetched ahead after the sky appears, is handed to React at once (`fetchedAhead.ts`), so a first tap does not wait for
React's 300 ms reveal of a suspended view (target: tap to explorer under 0.5 s on 300 stars). Reduced motion
and a paused sky draw no frame at all, as before. `app/tests/sky-rest.test.tsx` pins the loop stopping and waking.

## The Android launcher

`apps/android-launcher/tests/perf-launcher.py` drives a connected emulator with `adb` and reads each WebView's own
timing over DevTools (raw CDP; needs the `websockets` package):

```sh
python apps/android-launcher/tests/perf-launcher.py --serial emulator-5554 \
  --package io.github.pattern_house_creative.rhythm.launcher --tap 285,732 --tap 795,732 --out launcher.json
```

The image must expose WebView DevTools (the Google APIs images do, or use a debug build), and the launcher must be
connected to a household (the instrumented tests' fixture server will do) with the Home previews in place. Each `--tap`
is the centre of a preview that is not interactive, whose whole card opens its reader. Per round it measures a cold
start (activity launch, when each preview's WebView is made, its first useful content, its static and API bytes),
going to Clock and back (when each preview shows again, beside when Home's window was drawn again, and whether it
read anything), opening each preview's reader twice (tap to WebView, tap to drawn dashboard, bytes, memory, live
activities) and mobile data off and on. Then the CPU of the launcher and its WebView renderers over a minute idle on
Home, and drawer frame times. Emulator numbers say where time goes; they are not a handset's.

How it times a preview, so two runs compare:

- **First useful content** is the first frame in which the preview shows its value on screen: a generated summary's
  value, an authored dashboard drawn, or a glucose reading with its unit. A loading, error or fallback message is not
  content, and neither is a summary's fallback value. Each row says which it saw (`kind`).
- **All previews are watched at once**, each from the moment its WebView appears, with an observer inside the page
  that waits for that frame. Rows are numbered by the `--tap` whose preview they are (`slot`), not by the order the
  WebViews appeared. (Until this, the script watched one preview, waited two seconds, then looked at the next, so
  every preview after the first was reported about two seconds late.)
- **Time zero** is the device clock read in the same shell just before the command it times (the launch, the tap,
  mobile data on), so adb's own round trip is not counted.
- Each request is listed by endpoint and kind only (`path`, `data`, `preview`), with when it was asked, its first byte,
  its end and its bytes: what the server and the network took, with no ids or dashboard content.
- **The HTTP cache** is recorded on every cold start (`http_cache`): round one as you say it was (`--initial-cache
  empty` or `primed`), later rounds `retained`. `--clear-fixture-cache` empties the WebViews' HTTP cache before round
  one and is refused for anything but the fixture package on an emulator. Compare cold with cold and warm with warm.
- `--startup-only` runs just the cold starts. A cold start that misses a tapped preview, or whose preview never shows
  content, fails the run after the report is written.

Its own tests need no emulator: `python -m unittest discover -s apps/android-launcher/tests -p "test_*.py"`.

### The launcher's order of reads

A Home preview and the dashboard reader wait on reads, not bytes, so the launcher asks for each read as early as it
can and never one after another when they do not depend on each other:

- **Home's household check** asks for the install's settings, its dashboards and the launcher companion together
  (`HouseholdClient.load`), and uses the last two only once the settings say the install is live. A preview and the
  reader reuse that companion answer for a minute (`companionReady`) instead of asking again before their WebView is
  made.
- **The launcher reads ahead of its pages** (`EarlyReads.kt`). As Home first starts in a process, each preview on its
  page asks for the install's settings and its dashboard's latest version, and once the version answers, that
  version's preview data; a tap on a dashboard asks for the settings, the version and then its whole data before the
  reader's activity and WebView exist. These are the very GETs the pages make, at the same addresses, with the
  household's cookie, so they serve this launcher's pages and an older app's alike. Each read belongs to the one page
  it was made for (a dashboard's card, or its reader). When that page then asks, its WebView is answered with that
  read, once, if it came back 200 with JSON within 15 s; anything else, another page's ask and every later read (the
  page checking the household again on a return, a refresh, Try again) go to the household from the page as before.
  Lost access, a sign-out, going offline and another household address forget them. A return to Home reads nothing
  ahead: its previews keep their pages.
- **A page asks for its first reads as its script starts** (`earlyDashboardReads.ts`): a preview its dashboard's latest
  version and then that version's data at preview size, the reader the version and then its whole data, beside the
  install's settings instead of after them.
- **The reader draws the dashboard first** (`LauncherReader.tsx`). It draws a dashboard whose version is its page
  alone as the app's full screen does, with none of Home's reads (sky, insights, health). Home's app loads only when the
  person goes where it is needed: a mark on the page that leads to a readable star, a version arranged with Home's own
  parts, or a dashboard that cannot open. A mark naming a saved dashboard opens it in the reader.

`perf-launcher.py` reads each page's own requests. A read the launcher answered for the page still shows in the page's
list, with the WebView's own size for it; the same reads, made by the launcher, are what the page used to make.
