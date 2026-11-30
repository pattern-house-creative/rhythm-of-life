import Toybox.Activity;
import Toybox.ActivityMonitor;
import Toybox.Lang;
import Toybox.Math;
import Toybox.System;
import Toybox.Time;

// The watch's own numbers, read at each update. Nothing here asks for a sensor or a connection: the face reads
// what the watch already keeps.
module Native {
    const HR_HISTORY_MAX_AGE_S = 600; // a history sample older than 10 minutes is not shown

    // The watch's current heart rate, else its newest heart-rate history sample when that is 10 minutes old or
    // less. Null (the face shows two bars) when the watch reports no valid recent value.
    function heartRate() as Number? {
        var info = Activity.getActivityInfo();
        if (info != null) {
            var current = info.currentHeartRate;
            if (current != null && valid(current)) {
                return current;
            }
        }
        if (ActivityMonitor has :getHeartRateHistory) {
            var history = ActivityMonitor.getHeartRateHistory(1, true);
            if (history != null) {
                var sample = history.next();
                if (sample != null) {
                    var bpm = sample.heartRate;
                    var when = sample.when;
                    if (bpm != null && when != null && valid(bpm)) {
                        var age = Time.now().value() - when.value();
                        if (age >= 0 && age <= HR_HISTORY_MAX_AGE_S) {
                            return bpm;
                        }
                    }
                }
            }
        }
        return null;
    }

    function valid(bpm as Number) as Boolean {
        return bpm > 0 && bpm < ActivityMonitor.INVALID_HR_SAMPLE;
    }

    // The battery level, rounded to a whole percent.
    function battery() as Number {
        var level = Math.round(System.getSystemStats().battery).toNumber();
        if (level < 0) {
            return 0;
        }
        return level > 100 ? 100 : level;
    }

    // Steps today, or 0 when the watch has no count.
    function steps() as Number {
        var info = ActivityMonitor.getInfo();
        if (info != null) {
            var count = info.steps;
            if (count != null) {
                return count;
            }
        }
        return 0;
    }
}
