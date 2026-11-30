# Rhythm Glucose Now

Add the widget to the Fenix 6X Pro glance loop and open it once. The glance shows the latest reading in mg/dL, its age and the sync state. Select it with START for details and a one-hour chart ending at the sample. The watch also supports opening the full widget directly. This display is informational. Use the CGM or pump for alerts and treatment decisions.

Age comes from the original observation, including after a cache replay. An observation over 20 minutes old is stale. At one hour the number and chart disappear. A lost phone connection, failed read or 15 minutes without a successful read marks sync lost. Direction chevrons require a fresh, connected reading and Rhythm's existing 20-minute trend calculation. A steady rate has no chevron. Sensor limits keep their inequality sign. Missing or invalid latest data, revoked access and changed settings clear the cached display.

The widget uses the same authorized live source as Sky. Its separate endpoint adds at most 13 exact, same-provider observations in five-minute slots to the existing latest-reading projection. The horizontal axis uses the original timestamps. Dots more than 7½ minutes apart stay separate. With unavailable history, the current reading can still appear by itself.

## Installation

Make a key for this widget alone and set its `RHYTHM_WATCH_GLUCOSE_NOW_SHA256` digest on the app service. It uses the same `RHYTHM_WATCH_SUBJECT`, HTTPS hostname and port as Sky. Each installed app has its own application ID, credential and storage. Follow the [relay setup and sideload settings procedure](../connect-iq/README.md).

Use Garmin's SDK with the `fenix6xpro` profile, Java 11 or newer and your own developer key kept outside the checkout. Run these commands from this directory with the SDK on PATH.

```powershell
New-Item -ItemType Directory -Force build
monkeyc.bat -f monkey.jungle -d fenix6xpro -r -w -y "$env:CIQ_DEVELOPER_KEY" -o build/RhythmGlucoseNow.prg
monkeyc.bat -f tests.jungle -d fenix6xpro -t -w -y "$env:CIQ_DEVELOPER_KEY" -o build/GlucoseChecks.prg
connectiq.bat
monkeydo.bat build/GlucoseChecks.prg fenix6xpro /t
```

`tests.jungle` uses a separate simulator application ID and an in-memory synthetic relay. For a visual check, compile it without `-t` and run without `/t`. In the simulator use **Settings → Glance Launch Mode** to switch between the 191 × 63 glance and the 280 × 280 detail. Toggle **Settings → Connection Type → BLE** to check loss and recovery. The relay integration tests run with `npm --prefix app test -- tests/watch-glucose.test.ts` from the repository root.

## Refresh and checks on the watch

Opening the widget requests a read when due. Garmin schedules a five-minute background event and may defer it. While details are visible a one-minute timer updates the age and checks whether a read is due. Glance redraws use local storage. The foreground and background share a five-minute request interval after success. After a transport failure they may retry after 30 seconds. Each read is one HTTPS GET with an empty body. The relay makes one latest-reading call and at most one history call.

The 13-point integration fixture serializes to 307 response-body bytes. At 288 successful reads over 24 hours that fixture would use about 86 KiB of response bodies. This estimate excludes headers, TLS, retries and Garmin Connect traffic. Watch battery drain and phone data use require a paired device.

After installing, check that the app service accepts this widget's key and denies a missing or sibling key. Then, on the paired watch:

1. Find the widget alongside Sky, Daily and Training. Use UP/DOWN, START and BACK to enter and leave its detail. Check text, chevrons and chart gaps in daylight and with the backlight.
2. Compare sample time, age, unit and direction with the source. Open twice, wait for a new observation, disconnect and reconnect the phone. Check that age advances offline, the stale number clears at one hour and a successful sync restores it. Check the unavailable-history and revoked-widget cases, keeping Sky usable.
3. Compare battery percentage change over comparable 24-hour periods with and without the widget, keeping the same face, activities and phone use. Compare aggregate request counts, response bytes, retry bursts and phone data usage over those periods. Record only verification outcomes and aggregate usage. Keep readings, credentials and settings files private.
