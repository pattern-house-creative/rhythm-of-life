# Rhythm Training

A Fenix 6X Pro glance and widget. The glance shows today's planned session. Opening it shows the latest recorded activity, sync time and today's Garmin-reported resting heart rate when available. A logged activity is a separate fact from the prescription. The widget neither grades completion nor estimates recovery.

Follow the [relay setup](../connect-iq/README.md) with a dedicated Training key and `RHYTHM_WATCH_TRAINING_SHA256`. Set `RHYTHM_WATCH_SUBJECT` to the person whose Garmin data it shows and `RHYTHM_WATCH_TRAINING_DASHBOARD` to your training dashboard's ID. The app reads that dashboard's `plan` Markdown contents feed and the Garmin summary. The date uses the Rhythm install's time zone.

The plan reader recognizes `Date | Session` or `Day | Plan` tables with ISO dates, and a plan with dated weeks, a year span in the document title, weekday workouts, and a dated override for one week. It preserves explicit session distance prescriptions. Weekly volume belongs to the week and is never assigned to a single day. An explicit rest session, an empty date, and an unavailable plan have separate displays.

Build from this directory with the [Sky SDK instructions](../rhythm-sky/README.md) and output `RhythmTraining.prg`. Use `tests.jungle` for simulator tests. Add the sideloaded widget to the watch loop and open it once to start the 30-minute background refresh. Opening refreshes immediately. On the paired watch, compare the plan, recorded activity, sync timestamp and any resting heart rate with their sources, then disconnect and reconnect.
