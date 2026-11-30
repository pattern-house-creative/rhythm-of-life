import Toybox.Lang;
import Toybox.Time;
import Toybox.Time.Gregorian;

// The face's words and numbers, as docs/dev/rhythm-sky-watch-face.md writes them.
module Format {
    const WEEKDAYS = ["SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT"] as Array<String>;

    // 24-hour with a leading zero (08:30); 12-hour with none and no AM or PM (7:05).
    function time(hour as Number, minute as Number, is24Hour as Boolean) as String {
        if (is24Hour) {
            return hour.format("%02d") + ":" + minute.format("%02d");
        }
        var h = hour % 12;
        if (h == 0) {
            h = 12;
        }
        return h.format("%d") + ":" + minute.format("%02d");
    }

    // The weekday's short name in the watch's language, upper case, and the day of the month: TUE 24. A name the
    // face's font cannot draw falls back to the English one.
    function date(moment as Time.Moment, label as Typeface) as String {
        var info = Gregorian.info(moment, Time.FORMAT_MEDIUM);
        var day = info.day as Number;
        var name = info.day_of_week;
        if (name instanceof String) {
            var upper = name.toUpper();
            if (label.canShow(upper)) {
                return upper + " " + day.format("%d");
            }
        }
        var numeric = Gregorian.info(moment, Time.FORMAT_SHORT);
        return weekday(numeric.day_of_week as Number) + " " + day.format("%d");
    }

    // English short name of Gregorian's day_of_week (1 is Sunday).
    function weekday(dayOfWeek as Number) as String {
        return WEEKDAYS[(dayOfWeek - 1) % 7];
    }

    // Steps today: 8,214 STEPS; from 100,000 in thousands, 123K STEPS.
    function steps(count as Number) as String {
        if (count < 0) {
            count = 0;
        }
        if (count >= 100000) {
            return (count / 1000).format("%d") + "K STEPS";
        }
        if (count >= 1000) {
            return (count / 1000).format("%d") + "," + (count % 1000).format("%03d") + " STEPS";
        }
        return count.format("%d") + " STEPS";
    }
}
