# Rhythm Sky: the balanced watch face

The design of Rhythm Sky, a Connect IQ watch face for the Garmin Fenix 6X Pro: the time, the latest glucose
reading from Rhythm with its trend and its age, the watch's own heart rate and battery, the date and a quiet sky.
This page is the spec the face's code follows. The exact-size mockup
[rhythm-sky-watch-face-mockup.html](rhythm-sky-watch-face-mockup.html) draws every state from the same numbers and
checks them as it draws.

The Connect IQ implementation and its build and test steps are in [apps/rhythm-sky](../../apps/rhythm-sky/README.md).
The mockup and simulator demo use invented readings. The [Fenix 6X Pro guide](../../apps/connect-iq/README.md)
covers the relay, installing and updating the face alongside the three widgets, and testing them together.

> **Not a medical device.** The face shows readings for information only. It never replaces the CGM's or the pump's
> own alarms and must not be used to make treatment decisions. It never shows an old reading as if it were current.

## The watch

| | Fenix 6X Pro |
|---|---|
| Screen | round, 280 × 280 px, about 35.6 mm across (about 7.9 px per mm) |
| Colours | memory-in-pixel (MIP), 64 colours: each of red, green and blue is `00`, `55`, `AA` or `FF` |
| Always on | yes. A MIP screen needs no dimmed always-on layout and no burn-in protection: the same face is always shown |
| Updates | once a minute in low power; every second for about ten seconds after a wrist gesture |
| Connect IQ device id | `fenix6xpro` (its API level and watch-face memory limit come from the SDK's device file) |

## Hierarchy

The balanced concept, in order of what the eye should find first:

1. **The time**, large, white, centred a little above the middle.
2. **The glucose reading**: its number in mg/dL, the trend arrows beside it, and to their right the unit (or the
   state) over the reading's age.
3. **Heart rate and battery** in one row below.
4. **The date** above the time, and a phone glyph above that only while the phone is not connected.
5. **The sky**: dim stars and a few constellation lines around the edge, never touching any of the above.

```text
                 ┌───────────── 280 px ─────────────┐
                        ·      ⊘ phone       ·          y 20–36   only while the phone is not connected
                 ·            TUE 24              ·     date      baseline 60
                                                         
                         1 0 : 4 2                      time      digits 76–138
                                                         
                        128  ^   mg/dL                  glucose   digits 154–190; unit baseline 166
                                 4 min                            age baseline 190
                    ♥ 62        ▭ 78%                   data      digits 202–222
              ·                                    ·
                       (optional bottom line)           field     baseline 248
                  · ─── ·         ·        ·
```

## Layout

Coordinates are the watch's pixels, origin at the top left; the centre is (140, 140). The mockup's `LAYOUT`
constant holds the same numbers.

| Part | Style | Place | Colour |
|---|---|---|---|
| Phone glyph | 10 × 16 outline, 2 px pen, a 2 px amber slash | centred on x 140, y 20–36 | soft, slash amber |
| Date | L | centred on x 140, baseline 60 | soft |
| Time | T | centred on x 140, baseline 138 | ink |
| Glucose number | G | ink's right edge at x 146, baseline 190 | by zone and state (below) |
| Trend arrows | 1 to 3 chevrons | box x 152–172, y 154–190 | the number's colour |
| Unit or state | L | ink's left edge at x 180, baseline 166 | soft, or amber for a state |
| Reading's age | L | ink's left edge at x 180, baseline 190 | soft, or amber when stale |
| Heart glyph | 18 × 16 | its right edge 6 px left of the number, top y 204 | soft |
| Heart rate | D | ink's right edge at x 124, baseline 222 | ink |
| Battery glyph | 26 × 12 | x 150, y 206–218 | soft outline; fill soft, or very-low red at 15% or less |
| Battery level | D, then `%` in L | number's left edge at x 182, baseline 222; `%` 2 px after it | ink, `%` soft |
| Bottom line | L | centred on x 140, baseline 248 | soft |

Rules the layout keeps (the mockup checks each one):

- Everything stays inside a circle of radius **136 px** about the centre; the last 4 px belong to the glass's edge.
- **8 px** at least between groups (status, date, time, glucose, heart rate, battery, bottom line), **4 px** at
  least between parts of one group.
- Parts do not move to fill a gap. With glucose off, its row is empty and the rest stays where it is, so the face
  never jumps when a setting or a state changes.
- Each part keeps its anchor: the glucose number grows to the left from x 146 and the state words to the right from
  x 180, so a three-digit reading never pushes the arrows.

### Glyphs

- **Heart**: two filled circles of radius 4.5 centred at (4.5, 4.5) and (13.5, 4.5), and a filled triangle (0, 6),
  (18, 6), (9, 16), in an 18 × 16 box.
- **Battery**: a 23 × 12 body drawn with a 2 px pen, a 3 × 6 nub at (23, 3), and inside a fill 6 px high starting at
  (3, 3), `round(17 × level / 100)` px wide.
- **Phone**: a 10 × 16 rounded outline (2 px pen), a 2 px bar 5 px above its foot, and a slash from its lower left to
  its upper right, 1 px beyond the outline each way.
- **Trend chevrons**: each 18 wide and 8 tall, drawn with a 3 px pen with square ends, 11 px apart, centred together
  in the 20 × 36 arrow box. Pointing up for rising, down for falling.
- **A missing number** is bars, not text: three 14 × 4 bars 6 px apart for glucose, two 8 × 3 bars 4 px apart for
  heart rate, centred on the digits' middle and ending where the number would end.

## Type

Bitmap fonts made for the watch, so the heights below are exact pixels. Both families are the app's own
([design-system.md](design-system.md#type)): Manrope for values, DM Sans for words. Both are under the SIL Open
Font License 1.1; the generated fonts and that licence go into the licence inventory with the face's code.

| Style | Family and weight | Height | Glyphs | Used for |
|---|---|---|---|---|
| T | Manrope 700 | 62 px digits | `0`–`9` `:` | the time |
| G | Manrope 700 | 36 px digits | `0`–`9` `<` `>` | the glucose number |
| D | Manrope 700 | 20 px digits | `0`–`9` | heart rate and battery |
| L | DM Sans 600 | 12 px capitals, 1 px tracking | `A`–`Z` `a`–`z` `0`–`9` space `/` `,` `%` `+` `.`, and any letter the watch's language needs for the date | date, unit, age, state words, `%`, bottom line |

- Weight 700 for every number: thin strokes break up on a MIP panel in sunlight.
- Nothing smaller than L. At 12 px a capital is about 1.5 mm tall on the watch, the smallest the face uses.
- Digits keep the font's own widths, with no kerning and no ligatures (a bitmap font has neither); the fit checks
  measured exactly that. If the fonts built for the watch measure differently, run the checks again with them.
- Upper case for the date, the state words and the bottom line; `mg/dL`, `min`, `hr` and `day` as written here.

## Colour

Only the panel's 64 colours. Contrast is the WCAG ratio on black, measured from the sRGB value; the reflective panel
outdoors is checked on the watch.

| Colour | Name | Job | On black |
|---|---|---|---|
| `#FFFFFF` | ink | the time, a fresh in-range reading, heart rate and battery numbers | 21.00 : 1 |
| `#AAAAAA` | soft | date, unit, age, glyphs, a stale reading, missing-number bars, the bottom line | 9.04 : 1 |
| `#FFAA55` | amber | `STALE` and `NO SYNC`, a stale reading's age, the phone glyph's slash | 11.13 : 1 |
| `#FFFF55` | high | a fresh reading from 181 to 250 and its arrows | 19.69 : 1 |
| `#FFAA00` | very high | a fresh reading above 250 and its arrows | 11.00 : 1 |
| `#FFAAAA` | low | a fresh reading from 54 to 69 and its arrows | 11.58 : 1 |
| `#FF5555` | very low | a fresh reading below 54 and its arrows; the battery fill at 15% or less | 6.68 : 1 |
| `#555555` | star | dim stars | 2.82 : 1 |
| `#5555AA` | bright star | bright stars | 3.27 : 1 |
| `#005555` | sky line | constellation lines | 2.43 : 1 |

- Limits: small text at least 7 : 1, the 36 px glucose digits at least 4.5 : 1, the sky at most 3.5 : 1 so it
  stays behind everything.
- The app's tokens on 64 colours: ink and soft stand for `--ui-ink` and `--ui-soft` (the panel has no usable grey
  between `555555` and `AAAAAA`, so `--ui-faint` is soft too); amber keeps its job, stale data, always beside the
  word that says so. The glucose zones keep the app's hues (very low red, low pink, high yellow, very high orange).
- **In range is not coloured.** A fresh in-range reading is ink like the time; colour appears only when a reading
  is out of range. The number always says the value, so colour is never the only sign.

## Glucose

The face shows the latest reading Rhythm holds, timed by when the CGM took it. The thresholds match the app: by default a
reading is stale after 20 minutes (`staleAfterMinutes` in `app/server/healthState.ts`), and the zones are the
consensus bands in `app/src/glucoseView.ts`.

**Age** is the watch's own clock minus the reading's observation time, worked out at every update, so it keeps
counting while nothing new arrives. It reads `now` under a minute, `1 min` to `59 min`, then `1 hr` to `23 hr`, then
`1 day` through `999 day`. Older timestamps show `999+ day` to fit the age slot.

| State | When | Number | Arrows | Unit line | Age line |
|---|---|---|---|---|---|
| Fresh | age within the configured threshold, phone connected, successful fetch less than 15 min ago | zone colour | Rhythm's | `mg/dL`, soft | soft |
| No sync | within the configured freshness window, phone disconnected, fetch failed, or no success for 15 min | zone colour | Rhythm's | `NO SYNC`, amber | soft |
| Stale | age over the configured threshold and under 60 min | soft | none | `STALE`, amber | amber |
| Too old | age 60 min or more | bars | none | `STALE`, amber | amber |
| No data | no reading, Rhythm says the source is unavailable, or the reading is timed in the future | bars | none | `NO DATA`, soft | empty |
| Glucose off | the setting | the row is empty | | | |

- A reading at the sensor's limit shows as `<40` or `>400`, in its zone's colour, and never has arrows.
- **Arrows** follow the app's rule (`app/src/trend.ts`, as Medtronic draws them): the change over the last 20
  minutes in mg/dL per minute; under 1 none, 1 to 2 one, 2 to 3 two, 3 or more three; up or down only. Steady shows
  no arrow, as on the pump and in the app. Rhythm sends the direction and the count with the reading; the face draws
  them only while the reading is fresh.
- In a sample or simulator build the unit line reads `DEMO` instead of `mg/dL`. The face never makes up a reading:
  with nothing to show it shows `NO DATA`.

### What the face reads

The [relay](../../apps/connect-iq/README.md) supplies the record. The face reloads the stored record when a background fetch completes. The stale threshold is configurable from 5 to 30 minutes.

| Fact | Kind |
|---|---|
| the reading | a whole number in mg/dL, or none |
| at the sensor's limit | `<`, `>` or none |
| observation time | when the CGM took the reading (seconds since 1970, UTC), never when it was fetched |
| trend | up, down or none, with 0 to 3 arrows, or unknown |
| source | available or unavailable, as Rhythm reports it |
| last good fetch | when the watch last received a record from Rhythm |
| sample | true for invented data |

## Heart rate, battery and the rest

- **Heart rate**: the watch's current heart rate (`Activity.getActivityInfo().currentHeartRate`), else its newest
  heart-rate history sample (`ActivityMonitor.getHeartRateHistory`) when that is 10 minutes old or less. The two
  bars appear when Garmin reports no valid current or recent sample.
- **Battery**: `System.getSystemStats().battery`, rounded to a whole percent, with the glyph's fill to match.
- **Date**: the weekday's short name in the watch's language, upper case, and the day of the month (`TUE 24`).
  The date falls back to the English abbreviation when the watch's weekday needs glyphs outside the bitmap font.
- **Time**: 24-hour or 12-hour as the watch is set. 24-hour has a leading zero (`08:30`); 12-hour has none and no
  AM or PM (`7:05`).
- **Phone glyph**: shown only while the phone is not connected (`System.getDeviceSettings().phoneConnected`).
- **Bottom line**, when chosen: steps today, `8,214 STEPS`; from 100,000 in thousands, `123K STEPS`.

## The sky

28 stars on a ring between 117 and 134 px from the centre, and one small figure of five lines. The list is the
mockup's `STARS` (each star's angle clockwise from 12 o'clock, its radius, bright or dim) and `FIGURE` (which stars
are joined).

- **Dim star**: a 2 × 2 square in star grey. **Bright star**: a 3 × 3 plus sign in bright-star blue. **Line**: 1 px
  in sky-line teal.
- **Turning** (the default): the whole sky turns 15° counter-clockwise each hour, as the northern sky does, so it is
  back where it began each day. It moves once an hour, on the hour, never between minutes.
- **Clear of content**: a star within 6 px of any part (the phone glyph, the date, the time, the glucose row, heart
  rate, battery, the bottom line) is not drawn, nor a line that passes within 6 px of one or whose star is not drawn.
  Work out the stars' places and which are skipped again only when the hour changes or a part's size changes (a
  setting, a state word), not at every update.

## Settings

Set in the Garmin Connect app's settings for the face.

| Setting | Choices |
|---|---|
| Glucose | **On** or Off |
| Glucose stale threshold | **20 minutes**, configurable from 5 to 30 |
| Date | **On** or Off |
| Bottom line | **None** or Steps |
| Phone status | **On** or Off (the phone glyph while the phone is not connected) |
| Sky | **Turning**, Still or Off |

The face uses mg/dL, hides the number at 60 minutes and uses the app's fixed zone limits and colours.
There is no seconds option and no Body Battery line: seconds cost battery for little, and `100 BODY BATTERY` does
not fit the bottom line inside the circle (recovery belongs on the training glance).

## Power

- The system redraws the face once a minute in low power, and the face draws everything then. It does not use
  partial updates, so it spends nothing every second.
- After a wrist gesture the face looks the same; nothing animates.
- The only images are the fonts. The sky is a few dozen points and lines; their places are cached for the hour.
- The face reloads stored glucose when background data arrives. When configured and enabled, it requests a
  five-minute background interval. Garmin controls when the event runs.

## How the design was checked

The mockup draws ten states (in range rising, low falling quickly, high steady, at the sensor's limit, stale, too
old, no sync, no data, the options, and the widest case) from the one layout, and checks as it draws:

- every part of every frame lies inside the 136 px circle, with the gaps above, and no star or line within 6 px;
- every one of the 4,120 strings the slots can show fits inside the circle: each minute of the day in 24-hour and
  12-hour form, glucose from 40 to 400 with `<40` and `>400`, every state word and every age, heart rate from 30 to
  240, battery from 0 to 100, steps and every date;
- every colour is one of the 64 and within its contrast limit.

It was also looked at drawn in Manrope and DM Sans at exact pixels, at 2× and at about wrist size: the time reads
first, then the glucose number, then heart rate and battery, and the sky stays behind them.

Use the combined suite to check the compiled face and bitmap fonts on the target profile. Daylight and backlight
legibility depend on the physical panel.

Open the mockup in a browser. With the app's dependencies installed (`npm --prefix app ci`) it uses the real fonts;
otherwise a system font stands in, says so, and the checks measure that. `?zoom=2`, `?zoom=wrist`, `?overlay=on`
(each part's box and the 136 px circle) and `?frame=1,10` open it at that view.
