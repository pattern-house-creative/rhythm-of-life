import Toybox.Application;
import Toybox.Graphics;
import Toybox.Lang;
import Toybox.System;
import Toybox.Time;
import Toybox.WatchUi;

// The face. The system redraws it once a minute in low power and every second for a few seconds after a wrist
// gesture; it draws the whole face each time and looks the same either way. It uses no partial updates, asks for
// nothing from the network while drawing and reloads storage when a background record arrives.
class RhythmSkyView extends WatchUi.WatchFace {
    // The settings' choices (resources/settings/settings.xml).
    const SKY_TURNING = 0;
    const SKY_STILL = 1;
    const SKY_OFF = 2;
    const BOTTOM_STEPS = 1;
    const ROOM_MARGIN = 2; // a part's room is this much wider each side than the widest it measured

    private var _showGlucose as Boolean = true;
    private var _staleSeconds as Number = Glucose.STALE_AFTER_S;
    private var _showDate as Boolean = true;
    private var _bottomSteps as Boolean = false;
    private var _showPhone as Boolean = true;
    private var _skyMode as Number = SKY_TURNING;

    private var _time as Typeface?;
    private var _value as Typeface?;
    private var _data as Typeface?;
    private var _label as Typeface?;
    private var _sky as Sky;
    private var _stored as Dictionary? = null;

    // The most room each changing part can take, so the sky need not be placed again when only its text changes.
    private var _timeRoom as Array<Number> = [0, 0, 0, 0];
    private var _valueRoom as Array<Number> = [0, 0, 0, 0];
    private var _ageRoom as Array<Number> = [0, 0, 0, 0];
    private var _hrRoom as Array<Number> = [0, 0, 0, 0];
    private var _battRoom as Array<Number> = [0, 0, 0, 0];
    private var _fieldRoom as Array<Number> = [0, 0, 0, 0];

    function initialize() {
        WatchFace.initialize();
        _sky = new Sky();
        loadSettings();
        loadGlucose();
    }

    function onLayout(dc as Dc) as Void {
        _time = new Typeface(WatchUi.loadResource($.Rez.Fonts.time) as FontResource,
            FontMetrics.TIME_CHARS, FontMetrics.TIME, FontMetrics.TIME_BASE);
        _value = new Typeface(WatchUi.loadResource($.Rez.Fonts.glucose) as FontResource,
            FontMetrics.GLUCOSE_CHARS, FontMetrics.GLUCOSE, FontMetrics.GLUCOSE_BASE);
        _data = new Typeface(WatchUi.loadResource($.Rez.Fonts.data) as FontResource,
            FontMetrics.DATA_CHARS, FontMetrics.DATA, FontMetrics.DATA_BASE);
        _label = new Typeface(WatchUi.loadResource($.Rez.Fonts.label) as FontResource,
            FontMetrics.LABEL_CHARS, FontMetrics.LABEL, FontMetrics.LABEL_BASE);
        measureRooms();
    }

    // Reads the settings again (the app calls this when they change in Garmin Connect).
    function loadSettings() as Void {
        _showGlucose = setting("glucose", true) == true;
        var minutes = setting("staleMinutes", 20);
        _staleSeconds = minutes instanceof Number && minutes >= 5 && minutes <= 30 ? minutes * 60 : Glucose.STALE_AFTER_S;
        _showDate = setting("date", true) == true;
        _showPhone = setting("phoneStatus", true) == true;
        _bottomSteps = setting("bottomLine", 0) == BOTTOM_STEPS;
        var sky = setting("sky", SKY_TURNING);
        _skyMode = sky instanceof Number && sky >= SKY_TURNING && sky <= SKY_OFF ? sky : SKY_TURNING;
    }

    // Reads the stored glucose record again (the app calls this when the data path stored a new one).
    function loadGlucose() as Void {
        var record = Application.Storage.getValue(Glucose.STORAGE_KEY);
        _stored = record instanceof Dictionary ? record : null;
    }

    function onUpdate(dc as Dc) as Void {
        var time = _time as Typeface;
        var data = _data as Typeface;
        var label = _label as Typeface;
        var now = Time.now();
        var clock = System.getClockTime();
        var device = System.getDeviceSettings();

        var timeText = Format.time(clock.hour, clock.min, device.is24Hour);
        var dateText = displayDate(_showDate ? Format.date(now, label) : null);
        var phoneOff = _showPhone && !device.phoneConnected;
        var glucose = _showGlucose ? Glucose.frame(glucoseRecord(now.value(), clock.min), now.value(), _staleSeconds, device.phoneConnected) : null;
        var hr = Native.heartRate();
        var battery = Native.battery();
        var field = _bottomSteps ? Format.steps(Native.steps()) : null;

        dc.setColor(Layout.BLACK, Layout.BLACK);
        dc.clear();

        var turn = _skyMode == SKY_TURNING ? -Layout.SKY_TURN_PER_HOUR * clock.hour : 0;
        if (_skyMode != SKY_OFF) {
            var key = skyKey(turn, dateText, phoneOff, glucose);
            if (!_sky.isFor(key)) {
                _sky.place(key, turn, rooms(dateText, phoneOff, glucose));
            }
            _sky.draw(dc);
        }

        if (phoneOff) {
            Glyphs.phone(dc);
        }
        if (dateText != null) {
            label.draw(dc, dateText, Layout.DATE_X, Layout.DATE_BASE, Layout.ALIGN_CENTRE, Layout.SOFT);
        }
        time.draw(dc, timeText, Layout.TIME_X, Layout.TIME_BASE, Layout.ALIGN_CENTRE, Layout.INK);
        if (glucose != null) {
            drawGlucose(dc, glucose);
        }

        var hrBox = null;
        if (hr != null) {
            hrBox = data.draw(dc, hr.format("%d"), Layout.HR_RIGHT, Layout.DATA_BASE, Layout.ALIGN_RIGHT, Layout.INK);
        }
        if (hrBox == null) {
            hrBox = Glyphs.bars(dc, Layout.DATA_BARS, Layout.DATA_DIGITS_H, Layout.HR_RIGHT, Layout.DATA_BASE,
                Layout.SOFT);
        }
        Glyphs.heart(dc, hrBox[0]);

        Glyphs.battery(dc, battery);
        var number = data.draw(dc, battery.format("%d"), Layout.BATT_X + Layout.BATT_W + Layout.ICON_GAP,
            Layout.DATA_BASE, Layout.ALIGN_LEFT, Layout.INK) as Array<Number>;
        label.draw(dc, "%", number[2] + Layout.PCT_GAP, Layout.DATA_BASE, Layout.ALIGN_LEFT, Layout.SOFT);

        if (field != null) {
            label.draw(dc, field, Layout.FIELD_X, Layout.FIELD_BASE, Layout.ALIGN_CENTRE, Layout.SOFT);
        }
    }

    private function drawGlucose(dc as Dc, g as GlucoseView) as Void {
        var value = g.value;
        if (value != null) {
            (_value as Typeface).draw(dc, value, Layout.VALUE_RIGHT, Layout.GLUCOSE_BASE, Layout.ALIGN_RIGHT, g.colour);
        } else {
            Glyphs.bars(dc, Layout.GLUCOSE_BARS, Layout.GLUCOSE_DIGITS_H, Layout.VALUE_RIGHT, Layout.GLUCOSE_BASE,
                Layout.SOFT);
        }
        if (g.arrows > 0) {
            Glyphs.chevrons(dc, g.arrows, g.up, g.colour);
        }
        var label = _label as Typeface;
        label.draw(dc, g.meta1, Layout.META_X, Layout.META1_BASE, Layout.ALIGN_LEFT, g.meta1Colour);
        var age = g.meta2;
        if (age != null) {
            label.draw(dc, age, Layout.META_X, Layout.META2_BASE, Layout.ALIGN_LEFT, g.meta2Colour);
        }
    }

    // What the sky must stay clear of, as a string: when it changes, the sky is placed again.
    private function skyKey(turn as Number, dateText as String?, phoneOff as Boolean, g as GlucoseView?) as String {
        var glucose = "off";
        if (g != null) {
            glucose = (g.value != null ? "n" : "b") + (g.arrows > 0 ? "a" : "") + g.meta1 + (g.meta2 != null ? "+" : "");
        }
        var dateKey = dateText == null ? "" : dateText;
        return _skyMode.toString() + "|" + turn.toString() + "|" + dateKey
            + (phoneOff ? "|p|" : "||") + glucose + (_bottomSteps ? "|s" : "|");
    }

    // The boxes the sky stays clear of: the room of each changing part, the real box of each part that changes
    // only with a setting or a state.
    private function rooms(dateText as String?, phoneOff as Boolean, g as GlucoseView?) as Array<Array<Number>> {
        var label = _label as Typeface;
        var list = [_timeRoom, _hrRoom, _battRoom] as Array<Array<Number>>;
        if (phoneOff) {
            list.add(Glyphs.phoneBox());
        }
        if (dateText != null) {
            var date = label.box(dateText, Layout.DATE_X, Layout.DATE_BASE, Layout.ALIGN_CENTRE);
            if (date != null) {
                list.add(date);
            }
        }
        if (g != null) {
            list.add(g.value != null ? _valueRoom
                : Glyphs.barsBox(Layout.GLUCOSE_BARS, Layout.GLUCOSE_DIGITS_H, Layout.VALUE_RIGHT, Layout.GLUCOSE_BASE));
            if (g.arrows > 0) {
                list.add(Glyphs.arrowBox());
            }
            var words = label.box(g.meta1, Layout.META_X, Layout.META1_BASE, Layout.ALIGN_LEFT);
            if (words != null) {
                list.add(words);
            }
            if (g.meta2 != null) {
                list.add(_ageRoom);
            }
        }
        if (_bottomSteps) {
            list.add(_fieldRoom);
        }
        return list;
    }

    // Works out each changing part's room from its widest string, with the font's widest digit in every digit's
    // place.
    private function measureRooms() as Void {
        var time = _time as Typeface;
        var value = _value as Typeface;
        var data = _data as Typeface;
        var label = _label as Typeface;
        var t = time.widestDigit();
        _timeRoom = widen(time.reserve(t + t + ":" + t + t, Layout.TIME_X, Layout.TIME_BASE, Layout.ALIGN_CENTRE));
        var v = value.widestDigit();
        _valueRoom = widen(value.reserve(">" + v + v + v, Layout.VALUE_RIGHT, Layout.GLUCOSE_BASE, Layout.ALIGN_RIGHT));
        var l = label.widestDigit();
        _ageRoom = widen(widest(label, ["now", l + l + " min", l + l + " hr", "999+ day"] as Array<String>,
            Layout.META_X, Layout.META2_BASE, Layout.ALIGN_LEFT));
        var three = l + l + l;
        _fieldRoom = widen(widest(label, [l + l + "," + three + " STEPS", three + three + l + "K STEPS"]
            as Array<String>, Layout.FIELD_X, Layout.FIELD_BASE, Layout.ALIGN_CENTRE));
        var d = data.widestDigit();
        var hr = data.reserve(d + d + d, Layout.HR_RIGHT, Layout.DATA_BASE, Layout.ALIGN_RIGHT);
        var heartLeft = hr[0] - Layout.ICON_GAP - Layout.HEART_W;
        _hrRoom = widen(union(hr, [heartLeft, Layout.HEART_TOP, heartLeft + Layout.HEART_W,
            Layout.HEART_TOP + Layout.HEART_H]));
        var battery = data.reserve(d + d + d, Layout.BATT_X + Layout.BATT_W + Layout.ICON_GAP, Layout.DATA_BASE,
            Layout.ALIGN_LEFT);
        var pct = label.reserve("%", battery[2] + Layout.PCT_GAP, Layout.DATA_BASE, Layout.ALIGN_LEFT);
        _battRoom = widen(union(union([Layout.BATT_X, Layout.BATT_TOP, Layout.BATT_X + Layout.BATT_W,
            Layout.BATT_TOP + 12], battery), pct));
    }

    private function widest(face as Typeface, texts as Array<String>, x as Number, baseline as Number,
            align as Number) as Array<Number> {
        var best = face.reserve(texts[0], x, baseline, align);
        for (var i = 1; i < texts.size(); i += 1) {
            var b = face.reserve(texts[i], x, baseline, align);
            if (b[2] - b[0] > best[2] - best[0]) {
                best = b;
            }
        }
        return best;
    }

    private function union(a as Array<Number>, b as Array<Number>) as Array<Number> {
        return [
            a[0] < b[0] ? a[0] : b[0],
            a[1] < b[1] ? a[1] : b[1],
            a[2] > b[2] ? a[2] : b[2],
            a[3] > b[3] ? a[3] : b[3]
        ];
    }

    private function widen(b as Array<Number>) as Array<Number> {
        return [b[0] - ROOM_MARGIN, b[1], b[2] + ROOM_MARGIN, b[3]];
    }

    private function setting(key as String, fallback as PropertyValueType) as PropertyValueType {
        try {
            var value = Application.Properties.getValue(key);
            return value != null ? value : fallback;
        } catch (e) {
            return fallback;
        }
    }

    (:live)
    private function displayDate(dateText as String?) as String? {
        return dateText;
    }

    (:sample)
    private function displayDate(dateText as String?) as String {
        return dateText == null ? "DEMO" : "DEMO " + dateText;
    }

    // The glucose record to show: the stored one.
    (:live)
    private function glucoseRecord(now as Number, minute as Number) as Dictionary? {
        return _stored;
    }

    // In a sample build: an invented record, a different state each minute (source/Sample.mc).
    (:sample)
    private function glucoseRecord(now as Number, minute as Number) as Dictionary? {
        return Sample.record(now, minute);
    }
}
