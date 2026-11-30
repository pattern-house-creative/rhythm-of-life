# Rhythm Sky for Garmin

Rhythm Sky is a Connect IQ watch face for the round 280 × 280, 64-colour MIP display of the Garmin Fenix 6X Pro.
It follows the [balanced design](../../docs/dev/rhythm-sky-watch-face.md). The watch supplies local time, date,
heart rate, battery, phone connection and optional steps. It redraws on Garmin’s schedule in active and
low-power modes. The sky turns once per hour and caches its positions and clearance between changes.

Garmin Connect relays a small read-only HTTPS request every five minutes when the face is configured and glucose is enabled. Garmin may defer a background event. The display updates age locally from the CGM observation time. The phone's connection and failed requests drive NO SYNC. An old observation becomes STALE (20 minutes by default, configurable from 5 to 30) and loses its number at one hour. Missing, invalid or future observations show NO DATA. See [relay setup](../connect-iq/README.md).
The face is for information only. Use the CGM or pump's own alerts and readings for treatment decisions.

The date uses the system's short weekday where the bitmap font can draw it and the English abbreviation otherwise.
The existing native heart-rate history may remain eligible for up to ten minutes. Once Garmin reports an invalid or
missing sample, the face draws two bars.

## Build for the Fenix 6X Pro

Install Garmin’s Connect IQ SDK and the `fenix6xpro` device profile in SDK Manager. Use Java 11 or newer
and your own Connect IQ developer key kept outside the checkout. Garmin documents [SDK and signing setup](https://developer.garmin.com/connect-iq/connect-iq-basics/getting-started/).

On Windows, with the SDK’s `bin` on `PATH` and `CIQ_DEVELOPER_KEY` set locally to your `.der` key file:

```powershell
Set-Location apps/rhythm-sky
New-Item -ItemType Directory -Force build
monkeyc.bat -f monkey.jungle -d fenix6xpro -r -w -y "$env:CIQ_DEVELOPER_KEY" -o build/RhythmSky.prg
connectiq.bat
monkeydo.bat build/RhythmSky.prg fenix6xpro
```

For the simulator, `sample.jungle` builds a face with a visible `DEMO` label. The minute modulo eight selects
fresh rising, fresh falling, fresh steady, sensor limit, stale, too old, no sync, or no data. The normal build
excludes this sample code. To run the Monkey C checks in the simulator:

```powershell
monkeyc.bat -f sample.jungle -d fenix6xpro -w -y "$env:CIQ_DEVELOPER_KEY" -t -o build/RhythmSkyDemo.prg
monkeydo.bat build/RhythmSkyDemo.prg fenix6xpro /t
```

Run the demo without `/t` for a visual pass. For the target acceptance check:

- Confirm both time formats, the date, the glucose states, settings, and the widest label and number combinations.
- Use the simulator's low-power controls and a wrist gesture on the watch to confirm the full layout stays in
  place and time and reading age advance across minute boundaries.
- On a watch in Garmin's [Fenix 6X Pro device group](https://developer.garmin.com/connect-iq/device-reference/),
  check battery against the system value, heart rate against the native watch face, the missing heart-rate state
  with no usable sample, and legibility in daylight and under the backlight.

From the repository root, the offline geometry check uses the generated Garmin font metrics:

```sh
node --test apps/rhythm-sky/tools/layout.test.mjs
```

## Install the signed face on a Fenix 6X Pro

1. Connect the watch to the PC with a USB data cable. Open its internal storage in File Explorer.
2. Copy the production `RhythmSky.prg` into `GARMIN\APPS` on the watch. Eject the watch if Windows offers Eject, then disconnect it.
3. From the current watch face, hold **MENU**, select **Watch Face**, and use **UP** or **DOWN** to find Rhythm Sky. Press **START** and select **Apply**.
4. Compare heart rate and battery with the watch's own readings. Let a minute pass at rest, then raise your wrist and check that the time advances and the layout stays readable. The glucose row shows `NO DATA` until a Rhythm reading is available.

See [Garmin's sideload instructions](https://developer.garmin.com/connect-iq/connect-iq-basics/your-first-app/)
and [the Fenix 6 Pro series watch-face controls](https://www8.garmin.com/manuals/webhelp/fenix66s6xpro/EN-US/GUID-474BE132-C103-4D3B-B849-8570DF12838E.html).

## Bitmap fonts

The bitmap assets are generated from the web app's Manrope and DM Sans packages. Their version and hashes are
in [`tools/font-sources.json`](tools/font-sources.json), and the generated fonts retain the original SIL Open Font
License texts in [`licenses/`](licenses/). If the font assets change, regenerate them and run the geometry check:

```sh
npm --prefix app ci
python apps/rhythm-sky/tools/make_fonts.py
node --test apps/rhythm-sky/tools/layout.test.mjs
```
