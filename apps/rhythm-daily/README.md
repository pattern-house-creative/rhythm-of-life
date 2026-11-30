# Rhythm Daily

A read-only Fenix 6X Pro widget. Its glance shows the current day's Rhythm insight. Open it for the short summary and source time. Daily respects the install's time zone and the household's existing insight visibility. Its cache expires at the next local midnight, including clock changes.

Follow the [relay setup](../connect-iq/README.md) using `RHYTHM_WATCH_DAILY_SHA256` and a dedicated Daily key. Build and sideload using the [Sky SDK instructions](../rhythm-sky/README.md) from this directory, substituting `RhythmDaily.prg`. Use `tests.jungle` for the simulator suite. Add Rhythm Daily to the watch's widget loop and open it once. Opening refreshes immediately. A background event requests an update about every 30 minutes. Failed reads label the cache offline and reopening retries. Test paired, disconnected, and reconnected on the Fenix before release.
