# Rhythm watch apps for the Fenix 6X Pro

Rhythm Sky is the watch face. Daily, Training and Glucose Now are separate widgets that can share the watch's glance loop. Each app has its own application ID, cache and read-only relay key.

| App | Production file | HTTPS path | Digest on the Rhythm app service |
| --- | --- | --- | --- |
| [Rhythm Sky](../rhythm-sky/README.md) | `RhythmSky.prg` | `/api/watch/glucose` | `RHYTHM_WATCH_GLUCOSE_SHA256` |
| [Rhythm Daily](../rhythm-daily/README.md) | `RhythmDaily.prg` | `/api/watch/daily` | `RHYTHM_WATCH_DAILY_SHA256` |
| [Rhythm Training](../rhythm-training/README.md) | `RhythmTraining.prg` | `/api/watch/training` | `RHYTHM_WATCH_TRAINING_SHA256` |
| [Glucose Now](../rhythm-glucose-now/README.md) | `RhythmGlucoseNow.prg` | `/api/watch/glucose-now` | `RHYTHM_WATCH_GLUCOSE_NOW_SHA256` |

## Install or update

1. Build the `fenix6xpro` PRGs, signed with your own developer key ([Rhythm Sky's build steps](../rhythm-sky/README.md)), and make each app's settings file ([below](#configure-the-relay)). Note each PRG's source revision, filename, size and SHA-256. On Windows, `Get-FileHash -Algorithm SHA256 -LiteralPath .\RhythmSky.prg` checks a file before copying it. Each app can come from a different revision.
2. Connect the watch with a USB data cable and open its internal storage. Copy the files into the watch's `GARMIN/APPS`. Programs go directly in `APPS`. Each `.SET` goes in `APPS/SETTINGS` with the same basename as its program. On update, replace the matching PRG in place. If an earlier install used a custom basename, keep it for that PRG and its settings. Keep existing settings unless you made a replacement for that app. Leave other apps and their files in place.
3. Eject if offered, then unplug. Hold **MENU → Watch Face**, find **Rhythm Sky**, and select **START → Apply**. Hold **MENU → Widgets → Edit → Add** to add any missing widgets. Enable **Widget Glances** for the summary view. From the face, use **UP/DOWN** through the loop, **START** to open details, and **BACK** to return. Open each new widget once with Garmin Connect connected on the paired phone. [Fenix widget loop controls](https://www8.garmin.com/manuals/webhelp/fenix66s6xpro/EN-US/GUID-61C825F5-5D80-413F-BA3F-CD8C51BB63F2.html)
4. Allow a scheduled interval for Sky. After an update, check the active face, all three widget entries and the first successful refresh. If an app shows a setup or sync message, check its program/settings filenames, its own key and the phone's access to the relay.

## Configure the relay

The paired phone must reach the Rhythm Node app at its canonical HTTPS hostname and port, including through any required VPN. Use a route without redirects and keep your proxy and access rules. The four fixed reads use the live engine and Household visibility. With sign-in off the configured digest enables a projection. Required sign-in also needs the screen enrollment below. Optional sign-in (`app.viewers: on`) keeps watch reads disabled.

Generate a separate random 32-byte base64url key (43 characters without padding) for each app. Configure only the lowercase SHA-256 hex digest of those 43 UTF-8 characters in the corresponding service variable above. Set `RHYTHM_WATCH_SUBJECT` to the person whose glucose and training the watch may show. Training also requires `RHYTHM_WATCH_TRAINING_DASHBOARD`, the ID of the dashboard that holds the plan. Daily uses the current household insight and the install's time zone. Restart the app service to apply changes. Verify that each configured read accepts its own key and denies missing or sibling keys. Record outcomes only.

For a sideload, open the exact PRG you will install in the SDK simulator and use **File → Edit Persistent Storage → Edit Application.Properties data**. Enter the hostname with optional port (for example, `watch.example:8443`) and that app's original watch key. Pair the generated `.SET` with the installed PRG as described above. A settings file contains the watch key: keep it out of the repository. A settings change invalidates the app's cache. To revoke one app, remove its digest and restart the service. The next denied read clears its cached value. A disconnected watch can age out cached data before it receives the denial. [Garmin app settings](https://developer.garmin.com/connect-iq/core-topics/properties-and-app-settings/) and [sideloaded settings procedure](https://forums.garmin.com/developer/connect-iq/f/discussion/5382/user-settings-on-development-app-on-actual-device/36203)

### Enroll an installed watch for required sign-in

Keep the installed key and the app service's existing digest, subject and training dashboard settings. Each projection uses its own shared screen named `watch-glucose`, `watch-glucose-now`, `watch-daily` or `watch-training`. The engine must have sign-in enabled to issue an invite. The app image must contain the enrollment command. From the install root, for example, enroll Daily with:

```sh
./rhythm viewer invite --screen watch-daily |
  (cd deploy/compose && docker compose exec -T app node build/server/enrolWatch.js daily)
```

The pipe keeps the single-use invite out of command arguments. The command prints one non-secret `RHYTHM_WATCH_DAILY_ENROLLMENT=…` assignment. Set it in the **app service environment**, alongside the existing digest. Repeat for each configured projection, changing both names in the command. Recreate the app service with those assignments. The next ordinary HTTPS read uses the existing watch key. The app checks the exact screen at the engine on every request and uses that credential to read the projection. Personal sources must already be visible to the Household.

Screen sessions last 30 days. To renew, repeat enrollment and apply the new assignment before expiry. Changing a key digest, the app token, or a projection's selected subject or dashboard also requires a new enrollment. To revoke immediately, run `./rhythm viewer revoke --screen watch-daily` (use the corresponding screen name). This ends that projection's sessions and unused invites. Its next request receives an access denial, which clears the watch cache.

## Refresh, offline use and battery

| App | When it requests data | What happens between requests |
| --- | --- | --- |
| Sky | Every five minutes when configured and glucose is enabled | The watch redraws local time, native heart rate, battery and sample age. Phone loss or a failed read marks sync lost. |
| Glucose Now | Five-minute background interval. Opening or a visible detail tick requests only when due. A failed read can retry after 30 seconds. | Glance redraws read the cache. Detail checks age once a minute. A lost connection hides direction chevrons. |
| Daily and Training | Opening details requests a refresh. Each registers a 30-minute background interval. | Cached summaries show source time and offline status and expire at the next household midnight. |

Garmin controls background timing and may defer a request. Face redraws do not poll the phone. On the MIP display Sky keeps its layout through low power and wrist wake. The watch supplies heart rate and battery locally while the phone supplies Rhythm data. [Garmin background scheduling](https://developer.garmin.com/connect-iq/api-docs/Toybox/Background.html#registerForTemporalEvent-instance_function)

Both glucose apps use the CGM observation time for age and Rhythm's 20-minute trend. Refreshing the same observation preserves its original time. Stale begins after 20 minutes by default (Sky permits 5–30), and at one hour the number disappears. Missing or future observations clear the reading. Glucose Now shows up to 13 same-source points in the preceding hour and leaves gaps in the chart. Use the CGM or pump for alerts and treatment decisions.

The Glucose Now synthetic 13-point fixture is 307 response-body bytes. At 288 successful reads per day that is about 86 KiB for this widget alone, excluding headers, TLS, retries and other traffic. Battery and phone-data impact require comparable paired-watch periods with the same face, activities and phone use. Record only aggregate usage or a pass/fail outcome.

## Reproduce the combined checks

On Windows use Git, PowerShell 7.2+, a JDK and Garmin's SDK with the official `fenix6xpro` device profile. The four-app validation used JDK 21, SDK 9.3.0 and simulator API 3.4.5. Put Java and the SDK's `bin` on PATH and start the Connect IQ simulator. From the repository root run:

```powershell
pwsh -File apps/connect-iq/test-suite.ps1
node --test apps/rhythm-sky/tools/layout.test.mjs
npm --prefix app ci
npm --prefix app test -- tests/watch-glucose.test.ts tests/watch-daily.test.ts tests/watch-training.test.ts tests/watch-signin.test.ts
```

The suite builds the four production manifests from the committed revision with a disposable signing identity. It runs the four Monkey C test suites under fresh simulator IDs, using synthetic data. The layout checks measure the actual bitmap assets. The relay tests compare invented source values, observation times and trends through the authenticated HTTP path. Use the physical Fenix for reflective daylight and backlight legibility, wrist wake, native metrics, button navigation and battery measurements. Note the device, source revision and signed PRG hashes with each build you install. Keep PRGs and settings files out of the repository. These apps are sideloaded; none is in the Connect IQ Store.
