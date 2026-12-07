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
activities, and the frames of the opening and of Back), returning once to a page that is still open (tap to the same
document in sight, and whether anything loaded again) and mobile data off and on. Then the CPU of the launcher and its
WebView renderers over a minute idle on Home, and drawer frame times. Emulator numbers say where time goes; they are not
a handset's.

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
- **Each opening is a first one.** A page stays open after Back, so the script closes its card before the next tap. A
  launcher from before open pages has none to close, so the same script times both. `return-to-reader` rows exist only
  where a page stayed.
- **The reader's frames** are what Android counted for the launcher's windows (`dumpsys gfxinfo`) from the tap until two
  seconds after the dashboard had drawn, and for three seconds from Back. The pane that Home draws a growing card in has
  a surface and a thread of its own. Read its smoothness from a screen recording as well.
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
- **A cold start opens the previews with the last check's answer** (`LauncherStore.previewsLive`). The answer kept is
  only whether previews were live at that household address, and with quick actions; it is forgotten on sign-out, a
  household switch and lost access. Each preview makes its WebView once Home has drawn its first frame, asks for its
  reads then, and checks the companion beside its page's start instead of before it: a page the check refuses is
  taken down and the reason shown. A card's reads ahead include its page (`launcher-card.html`), answered once with the
  household's own headers, so the card needs no connection of its own before its scripts run from the HTTP cache. Home's
  first-frame read-ahead then reads nothing: the cards have asked already. With no answer kept (a first start, after
  a sign-out) the previews wait for the check, and Home's first frame reads ahead for them as before.
- **A page asks for its first reads as its script starts** (`earlyDashboardReads.ts`): a preview its dashboard's latest
  version and then that version's data at preview size, the reader the version and then its whole data, beside the
  install's settings instead of after them. Preview size is a bound on what a card is sent, not on what is read: a
  contents feed's document is read whole either way and cut to 4,000 characters after. A feed saved with `fullText:
  true` skips only the cut, handing on the text as read with no copy, so it costs the card its text's bytes and no
  extra read (`DashboardPreviewTests`); it still counts toward the dashboard's 3 MB.
- **The reader draws the dashboard first** (`LauncherReader.tsx`). It draws a dashboard whose version is its page
  alone as the app's full screen does, with none of Home's reads (sky, insights, health). Home's app loads only when the
  person goes where it is needed: a mark on the page that leads to a readable star, a version arranged with Home's own
  parts, or a dashboard that cannot open. A mark naming a saved dashboard opens it in the reader.

`perf-launcher.py` reads each page's own requests. A read the launcher answered for the page still shows in the page's
list, with the WebView's own size for it; the same reads, made by the launcher, are what the page used to make.

### Family sign-in, dashboard previews and reader latency

Two delays were reproducible. In 0.1.33, a card that met a temporary read failure could wait five minutes for
another attempt. A WebView that requested its native version read before the response arrived could also remove
the in-flight entry too soon for the version to start the feed read. Version and data handoffs are now single-use,
and both belong to the cookie state that made the request. The signed-in facade batches simultaneous required
session checks within four milliseconds per login. It closes the batch before sending the identity check.
The engine still evaluates each dashboard and feed request using that request's credential.

Run these from the repository root with the app's dependencies installed. The browser pass needs Python
Playwright and Edge. Both servers listen on loopback. The fixture uses two fictional logins, a fictional feed,
and 25 ms of simulated engine time per RPC. Output contains counts, sizes, timings and status classes.

```sh
npm --prefix app run build
node app/tests/perf-viewer-dashboards.mjs
node app/tests/perf-viewer-dashboards.mjs --browser
node app/tests/perf-viewer-dashboards.mjs --browser --functional-only
node app/tests/perf-viewer-dashboards.mjs --browser --web-readers
```

The API pass opens three cards together or one full reader, nine times, with fresh and reused sessions. The web
pass opens two cards together, then a reader, measuring the first useful value or drawn frame. It uses the
percentiles from `perf-baseline.py`, five fresh mobile browser contexts per condition, each with a second visit
reusing its HTTP cache. The throttled condition adds 80 ms latency with 12 Mbit/s down and 4 Mbit/s up.
For a before run, build the earlier app in its own checkout and pass `--app PATH/TO/app` to the same harness
(`--baseline` permits the old recovery deadline to be missed). To measure the pre-family facade, pass `--legacy-app PATH/TO/app`
to the API pass after building that revision's server.

| HTTP scenario, nine rounds | Before p50 / p95 (ms) | After p50 / p95 (ms) | Identity checks before → after | Tool listings before → after |
| --- | ---: | ---: | ---: | ---: |
| Three cards, fresh login | 205 / 249 | 252 / 315 | 81 → 20 | 54 → 9 |
| Three cards, reused login | 154 / 187 | 202 / 1198 | 81 → 19 | 6 → 1 |
| Reader, fresh login | 156 / 185 | 215 / 295 | 27 → 18 | 18 → 9 |
| Reader, reused login | 141 / 205 | 169 / 247 | 27 → 18 | 0 → 0 |

All 72 page request groups succeeded on each revision. Each three-card case made 54 dashboard tool calls, and
each reader case made 18. The responses grew by 141 uncompressed bytes per page across its three reads. The
facade before family sign-in, with the same data and no individual sessions, took 99 / 270 ms for three cards
and 81 / 217 ms for one reader. Fewer identity and tool-list calls improved request counts. The loopback HTTP
timings under this host load did not improve. This fixture does not measure SQL execution or per-row authorization cost.

| Mobile browser | Card 1 before → after, p50 / p95 (ms) | Card 2 before → after | Full reader before → after |
| --- | --- | --- | --- |
| Loopback, cold | 344 / 1997 → 922 / 1700 | 344 / 1956 → 922 / 1653 | 875 / 922 → 937 / 2716 |
| Loopback, warm | 250 / 275 → 391 / 419 | 250 / 266 → 406 / 463 | 906 / 938 → 937 / 1193 |
| Throttled, cold | 1469 / 1609 → 1469 / 1497 | 1110 / 1603 → 1063 / 1075 | 1500 / 3891 → 1015 / 1091 |
| Throttled, warm | 453 / 482 → 469 / 481 | 547 / 572 → 563 / 575 | 1016 / 1041 → 1015 / 1016 |

All 60 launcher-page browser measurements per build reached useful content. Both cards showed generated summaries.
The ordinary `/#/dashboards/<id>` web reader also drew in all 20 visits per build, using the same fixture login:

| Ordinary web reader, five per condition | Cold before → after, p50 / p95 (ms) | Warm before → after, p50 / p95 (ms) |
| --- | --- | --- |
| Desktop, 1280 px | 1390 / 1416 → 1391 / 1819 | 922 / 938 → 922 / 950 |
| Mobile, 390 px | 1390 / 1403 → 1375 / 1388 | 922 / 922 → 938 / 1403 |

When one card received 503 and its sibling remained
readable, the old card missed the 8.5-second recovery window. The patched card recovered without interaction in
6.4 seconds and in about seven seconds in subsequent functional passes. A partial response replaces the previous feed snapshot, so readable feeds still draw while unavailable
ones retry. A version alone cannot establish access to the previous feed rows.

On Android, use the fixture server in its normal mode with the fixture and instrumentation packages installed.
For a disposable emulator, reverse its fixture port to the host server, then seed the two cards:

```sh
adb -s emulator-5554 reverse tcp:9474 tcp:9444
adb -s emulator-5554 shell am instrument -w -e preparePerformanceFixture true -e fixturePort 9474 \
  -e class io.github.pattern_house_creative.rhythm.launcher.PerformanceFixtureTest \
  io.github.pattern_house_creative.rhythm.launcher.fixture.test/androidx.test.runner.AndroidJUnitRunner
python apps/android-launcher/tests/perf-launcher.py --serial emulator-5554 \
  --package io.github.pattern_house_creative.rhythm.launcher.fixture --tap 280,476 --tap 795,476 \
  --rounds 3 --clear-fixture-cache --out launcher.json
```

The comparison used the same Pixel 6 API 34 emulator, Android 14, WebView 113, local HTTPS fixture and two fixed
tap positions. Round one cleared its WebView HTTP cache. Rounds two and three restarted the process with the
HTTP cache retained. The fixture used the shared view and its normal response timings. Separate browser trials
above exercised required sign-in. In the table, A is the generated summary and B is the authored card.

| Emulator metric (p50 / nearest-rank p95, ms) | 0.1.33-dev | 0.1.34-dev | Historical median target |
| --- | ---: | ---: | ---: |
| Native activity cold start (3 runs) | 2726 / 2762 | 6668 / 9086 | — |
| Slot 1, authored useful content (3/3 each) | 5481 / 5601 | 12533 / 19587 | B ≤ 2200 |
| Slot 2, summary useful content (3/3 each) | 5401 / 5474 | 12472 / 19522 | A ≤ 1400 |
| Tap to drawn reader (12/12 each) | 1307.5 / 4430 | 1346.5 / 2149 | ≤ 2000 |

The reader met its median target. Both cold preview medians exceeded their historical targets in this comparison. The median time before Android even created
the first slot's WebView rose from 3858 to 10180 ms. The host had about 770 MiB available at handoff. Repeat the
preview comparison under comparable load before attributing that difference to the launcher. Both fixture versions
retained all six card documents across the Clock round trip, with zero new card requests in this shared-view run.
The mobile-data toggle left Wi-Fi active, yielding zero new preview observations in all three reconnect rows.
The browser fixture forces offline and online and checks that the old value disappears and a fresh value draws.

A separate native-only comparison held the synthetic web build constant and alternated APKs. In candidate, base,
base, candidate order, the authored / summary cold times were 9.82 / 9.38, 6.15 / 5.76, 5.06 / 4.94, and
5.56 / 5.46 seconds. All eight values drew. Activity startup took 2.99, 2.37, 2.15 and 2.21 seconds.
Host CPU was 43.5–56.5% with 660–1450 MiB available across the trials. Both APKs missed both absolute preview
targets. This comparison holds the web content constant but still varies in host load.

To measure the HTTP front end, record status and timing for the launcher HTML and the required instance and
dashboard reads separately. Use an enrolled synthetic profile for the signed-in flow. The browser fixture
does not measure physical handset or mobile network latency.

### What a dashboard read asks the map

With `memory.scopes` on, a dashboard is served only to a reader of every star it cites now, so each read of one
first asks the map which stars its reader is served (`DerivedScopes.Stars`), and a read of its feeds that names a
star asks again for those stars' records. Each of those was a read of the reader's whole map, links included, so
a card's time on Home was that read, whatever the card showed: a version read made one and a data read two.

The query reads each star's record without its embedding vectors. Migration 147 keeps this projection in
a stored generated column, so PostgreSQL updates it with the source row. The query derives the memory id
once and checks project visibility against one list of eligible projects. A dashboard that needs only stars
can skip links. Its permission and feed reads share the result inside the same request. A later request
checks visibility again, including after a hold or a share is taken back.

`StarRecordTests` compares the old and new statements on a synthetic database. It checks rows and values
for each reader across holds, shares, moves, replacements and trash. To measure the change locally,
run both statements in the same read-only, repeatable-read transaction after analyzing the fixture tables.
Compare hashes of the ordered results and collect timings with `EXPLAIN (ANALYZE, BUFFERS, COSTS OFF)`.
Record row counts, sample counts and cache conditions with the measurements.

### The sessions feed reads its routes once

Agent Team shows the accounts and models allowed for each dispatched session and its latest model move.
The feed batches these lookups through `ModelStore.ForThreads` and `ModelStore.LatestMoves`.
The single-thread lookup uses the same implementation. To compare the two paths, run both over the same
synthetic sessions in one snapshot and compare the ordered results before comparing durations.

### Cold start of Home's previews (0.1.35)

Launcher 0.1.35 was measured against 0.1.34 on the throwaway Pixel 6 API 34 emulator, the local HTTPS fixture and its
two synthetic cards: slot 1 authored (B), slot 2 a generated summary (A). Both arms used local non-debuggable fixture builds for this comparison.
Blocks alternated base and candidate (ABBAABBA, then ABBA), five cold starts each after a discarded launch, with one
reader open per card per block; host CPU and free memory were logged per block. One candidate block, taken while the
host had 64 MiB free at 100% CPU, was dropped. Phase 1 runs from the activity's first draw to the card's navigation
start, phase 2 from navigation start to the first frame with content (`useful`, as `perf-launcher.py` times it).

| Emulator metric (median / nearest-rank p95, ms) | 0.1.34 (30 starts) | 0.1.35 (25 starts) | Target |
| --- | ---: | ---: | ---: |
| Activity first draw | 1017 / 1143 | 1005 / 1138 | — |
| A, summary, from launch | 2794 / 3383 | 2368 / 2884 | ≤ 1400 |
| A, phase 1 / phase 2 | 628 / 799, 1142 / 1868 | 369 / 484, 910 / 1321 | — |
| B, authored, from launch | 2963 / 3446 | 2658 / 3335 | ≤ 2200 |
| B, phase 1 / phase 2 | 613 / 786, 1373 / 1945 | 344 / 450, 1254 / 1430 | — |
| Reader, tap to drawn (28 / 26 opens) | 1004 / 1228 | 1041 / 1350 | ≤ 2000 |

The reader's difference is noise (permutation test p = 0.47); a separate reader-only run of 16 opens per arm gave
974 and 1002 ms. Of 0.1.35's remaining time, about 260 ms of phase 1 is the first WebView's construction (Chromium
starting on the main thread, after Home's first frame). In phase 2 the page arrives in about 0.1 s; the card's
scripts (about 600 KB in 31 files, from the HTTP cache, both cards on one renderer thread) run until about 0.65 s;
the data, read ahead, is in by about 0.77 s; a summary draws at about 0.9 s and an authored dashboard's frame at
about 1.25 s. The cold preview thresholds in the table are historical reference points.
The reader retains its two-second median target. A subsequent change removed duplicate page reads during
Home's first frame. Three fixture cold starts showed two page reads instead of four. Those runs measured
request counts only.

### A page that grows out of its card

Opening a dashboard from Home used to slide in a dark screen. Now the tapped card grows into it
([Opening a page](../../apps/android-launcher/README.md#opening-a-page)). Both were measured with the same script on one
Pixel 6 API 34 emulator (WebView 113), with debug fixture builds, the two synthetic cards above and each build's own web
app behind it: three rounds, twelve first openings. "Before" is main without the pages that stay open, their bar and the
motion.

| Emulator metric | Before | With the motion |
| --- | ---: | ---: |
| Tap to drawn dashboard, median (range), ms | 1143 (958 to 1264) | 1141 (881 to 2150) |
| Late frames in an opening, median of 12 (sum) | 20.5 (246) | 15 (186) |
| Late frames in going back, median of 12 (sum) | 11.5 (145) | 12 (183) |
| Late frames there and back, median of 12 (sum) | 32.5 (391) | 26.5 (369) |
| Tap to a page that is still open, median, ms | loaded again | 230 |
| Idle Home: CPU ms per second, PSS | 791, 164 MB | 942, 162 MB |

- **The emulator was slower in the second column's session:** its app drawer, which did not change, had 70 late frames
  against 13. Main measured again right after it, with four openings only, took 1236 ms at the median, had 21.5 late frames
  going in and 10.5 going back, and used 914 ms per second on an idle Home. A run of the same motion hours earlier took
  1008 ms, with 13.5 and 9.5 late frames and 872 ms per second.
- **Going back alone** has about as many late frames as before at the median and a higher sum. The sum comes from two to four
  of the twelve, with 28 to 40 late frames each. Main had one like that (25).
- **The ripple on the tapped card cost the most.** Android draws it on the app's one render thread, for up to 0.7 seconds
  after the tap and behind the page that opens. With it an opening had 23.5 late frames at the median, and without it 13.5 to 15.
  So what grows has a still light (`StillLight`).
- **The growing card is drawn by the processor,** at half the screen's pixels each way and from a thread of its own.
  Through the render thread a first opening had 4 steps in its 320 ms, because the reader's first frames and WebView use the
  same thread. Drawn by the processor it had 19.
- **The pane it is drawn in** holds no picture while nothing moves. Behind an open page Android keeps its last one, 540 by
  1200 pixels and about 2.5 MB, until Home is back.
- **Let the emulator settle first.** In the first minutes after it starts, the same build took 1294 ms at the median and
  2733 ms for its first opening.
