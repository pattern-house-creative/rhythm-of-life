import Toybox.Lang;

// What the face shows for the latest glucose reading Rhythm holds: the rules in
// docs/dev/rhythm-sky-watch-face.md#glucose, the same thresholds and zones as the app.
//
// The reading comes from the watch's own storage, under STORAGE_KEY, as a dictionary the data path writes:
//   "mgdl"      the reading in mg/dL, a whole number, or null
//   "limit"     "<" or ">" when the reading is at the sensor's limit, else null
//   "observed"  when the CGM took the reading, seconds since 1970 (UTC); never when it was fetched
//   "trend"     "up", "down" or "steady", or null when unknown
//   "arrows"    0 to 3
//   "source"    "available" or "unavailable", as Rhythm reports it
//   "fetched"   when the watch last received a record from Rhythm, seconds since 1970 (UTC)
//   "sample"    true for invented data
// An invalid value or observation time, or an unavailable source, leaves the row in NO DATA.
(:glance)
module Glucose {
    const INK = 0xFFFFFF;
    const SOFT = 0xAAAAAA;
    const AMBER = 0xFFAA55;
    const HIGH = 0xFFFF55;
    const VERY_HIGH = 0xFFAA00;
    const LOW = 0xFFAAAA;
    const VERY_LOW = 0xFF5555;

    const STORAGE_KEY = "rhythmGlucose";

    const STALE_AFTER_S = 1200;   // over 20 minutes old: stale (staleAfterMinutes in app/server/healthState.ts)
    const BLANK_AT_S = 3600;      // 60 minutes old or more: the number goes
    const NO_SYNC_AFTER_S = 900;  // no record from Rhythm for 15 minutes: NO SYNC
    const FUTURE_LIMIT_S = 60;    // timed more than this in the future: no data

    enum {
        KIND_FRESH,
        KIND_NO_SYNC,
        KIND_STALE,
        KIND_TOO_OLD,
        KIND_NO_DATA
    }

    // The consensus bands of app/src/glucoseView.ts. In range is not coloured: it is ink, like the time.
    function zoneColour(mgdl as Number) as Number {
        if (mgdl <= 53) {
            return Glucose.VERY_LOW;
        }
        if (mgdl <= 69) {
            return Glucose.LOW;
        }
        if (mgdl <= 180) {
            return Glucose.INK;
        }
        if (mgdl <= 250) {
            return Glucose.HIGH;
        }
        return Glucose.VERY_HIGH;
    }

    // The reading's age: now under a minute, then 1 min to 59 min, 1 hr to 23 hr, then 1 day and on.
    function ageText(ageSeconds as Number) as String {
        var minutes = ageSeconds > 0 ? ageSeconds / 60 : 0;
        if (minutes < 1) {
            return "now";
        }
        if (minutes < 60) {
            return minutes.format("%d") + " min";
        }
        if (minutes < 1440) {
            return (minutes / 60).format("%d") + " hr";
        }
        var days = minutes / 1440;
        return days > 999 ? "999+ day" : days.format("%d") + " day";
    }

    // What to draw for record at now (seconds since 1970).
    function view(record as Dictionary?, now as Number) as GlucoseView {
        return frame(record, now, STALE_AFTER_S, true);
    }

    function frame(record as Dictionary?, now as Number, staleSeconds as Number, connected as Boolean) as GlucoseView {
        var v = new GlucoseView();
        var offline = !connected || (record != null && record["offline"] == true);
        if (offline) { v.meta1 = "NO SYNC"; v.meta1Colour = Glucose.AMBER; v.kind = KIND_NO_SYNC; }
        if (record == null) {
            return v;
        }
        var mgdl = record["mgdl"];
        var observed = record["observed"];
        if (!(mgdl instanceof Number) || mgdl < 40 || mgdl > 400 || !(observed instanceof Number)
                || observed <= 0 || !"available".equals(record["source"])) {
            return v;
        }
        var age = now - observed;
        if (age < 0) {
            return v;
        }
        var limit = record["limit"];
        var atLimit = (mgdl == 40 && "<".equals(limit)) || (mgdl == 400 && ">".equals(limit));
        if (limit != null && !atLimit) {
            return v;
        }
        var text = atLimit ? (limit as String) + mgdl.format("%d") : mgdl.format("%d");
        v.meta2 = ageText(age);
        if (age >= BLANK_AT_S) {
            v.kind = KIND_TOO_OLD;
            v.meta1 = "STALE";
            v.meta1Colour = Glucose.AMBER;
            v.meta2Colour = Glucose.AMBER;
            return v;
        }
        v.value = text;
        if (age > staleSeconds) {
            v.kind = KIND_STALE;
            v.meta1 = "STALE";
            v.meta1Colour = Glucose.AMBER;
            v.meta2Colour = Glucose.AMBER;
            return v;
        }
        v.colour = zoneColour(mgdl);
        var trend = record["trend"];
        var arrows = record["arrows"];
        if (!atLimit && arrows instanceof Number && arrows >= 1 && arrows <= 3
                && ("up".equals(trend) || "down".equals(trend))) {
            v.arrows = arrows;
            v.up = "up".equals(trend);
        }
        var fetched = record["fetched"];
        if (!offline && fetched instanceof Number && fetched > 0 && fetched <= now + FUTURE_LIMIT_S && now - fetched < NO_SYNC_AFTER_S) {
            v.kind = KIND_FRESH;
            v.meta1 = record["sample"] == true ? "DEMO" : "mg/dL";
        } else {
            v.kind = KIND_NO_SYNC;
            v.meta1 = "NO SYNC";
            v.meta1Colour = Glucose.AMBER;
        }
        return v;
    }
}

// One frame's glucose row. A new one is the no-data row: bars, NO DATA, no age.
(:glance)
class GlucoseView {
    var kind as Number = Glucose.KIND_NO_DATA;
    var value as String? = null;   // the number, or null for the bars
    var colour as Number = Glucose.SOFT;
    var arrows as Number = 0;
    var up as Boolean = true;
    var meta1 as String = "NO DATA";
    var meta1Colour as Number = Glucose.SOFT;
    var meta2 as String? = null;
    var meta2Colour as Number = Glucose.SOFT;

    function initialize() {
    }
}
