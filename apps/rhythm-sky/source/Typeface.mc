import Toybox.Graphics;
import Toybox.Lang;
import Toybox.WatchUi;

// One of the face's bitmap fonts with its measurements (source/FontMetrics.mc), so that a string is placed by its
// ink, as the spec places it, and not by the font's advance box.
class Typeface {
    private var _font as WatchUi.FontResource;
    private var _chars as Array<Char>;
    private var _metrics as Array<Number>;
    private var _base as Number;
    private var _widest as String; // the digit with the largest advance, for the widest a number can be

    function initialize(font as WatchUi.FontResource, chars as String, metrics as Array<Number>, base as Number) {
        _font = font;
        _chars = chars.toCharArray();
        _metrics = metrics;
        _base = base;
        _widest = "";
        var best = -1;
        var digits = "0123456789".toCharArray();
        for (var d = 0; d < digits.size(); d += 1) {
            var k = _chars.indexOf(digits[d]);
            if (k >= 0 && _metrics[k * 5] > best) {
                best = _metrics[k * 5];
                _widest = digits[d].toString();
            }
        }
    }

    // The widest digit, for working out the most room a number can take.
    function widestDigit() as String {
        return _widest;
    }

    // Whether every character of text is in the font.
    function canShow(text as String) as Boolean {
        var cs = text.toCharArray();
        for (var i = 0; i < cs.size(); i += 1) {
            if (_chars.indexOf(cs[i]) < 0) {
                return false;
            }
        }
        return true;
    }

    // The ink of text drawn with its pen starting at 0 on the baseline: [left, right, rows above the baseline,
    // rows below it]. Null when the text has no ink.
    function measure(text as String) as Array<Number>? {
        var cs = text.toCharArray();
        var pen = 0;
        var result = null as Array<Number>?;
        for (var i = 0; i < cs.size(); i += 1) {
            var k = _chars.indexOf(cs[i]);
            if (k < 0) {
                continue;
            }
            var j = k * 5;
            if (_metrics[j + 2] > 0) {
                var left = pen + _metrics[j + 1];
                var right = left + _metrics[j + 2];
                if (result == null) {
                    result = [left, right, _metrics[j + 3], _metrics[j + 4]];
                } else {
                    if (left < result[0]) { result[0] = left; }
                    if (right > result[1]) { result[1] = right; }
                    if (_metrics[j + 3] > result[2]) { result[2] = _metrics[j + 3]; }
                    if (_metrics[j + 4] > result[3]) { result[3] = _metrics[j + 4]; }
                }
            }
            pen += _metrics[j];
        }
        return result;
    }

    // Where text's ink lands when placed at x by align on the baseline: [x0, y0, x1, y1, the x its pen starts at],
    // or null when it has no ink. x1 and y1 are exclusive.
    function box(text as String, x as Number, baseline as Number, align as Number) as Array<Number>? {
        var m = measure(text);
        if (m == null) {
            return null;
        }
        var pen = penFor(m, x, align);
        return [pen + m[0], baseline - m[2], pen + m[1], baseline + m[3], pen];
    }

    // Draws text in colour with its ink placed at x by align, and returns its box as box() does.
    function draw(dc as Graphics.Dc, text as String, x as Number, baseline as Number, align as Number,
            colour as Number) as Array<Number>? {
        var b = box(text, x, baseline, align);
        if (b == null) {
            return null;
        }
        dc.setColor(colour, Graphics.COLOR_TRANSPARENT);
        dc.drawText(b[4], baseline - _base, _font, text, Graphics.TEXT_JUSTIFY_LEFT);
        return b;
    }

    // The most room text can take: its box placed at x, and at least as tall as the font's digits.
    function reserve(text as String, x as Number, baseline as Number, align as Number) as Array<Number> {
        var b = box(text, x, baseline, align) as Array<Number>;
        var d = measure("0123456789");
        if (d != null) {
            if (baseline - d[2] < b[1]) { b[1] = baseline - d[2]; }
            if (baseline + d[3] > b[3]) { b[3] = baseline + d[3]; }
        }
        return b;
    }

    private function penFor(m as Array<Number>, x as Number, align as Number) as Number {
        if (align == Layout.ALIGN_RIGHT) {
            return x - m[1];
        }
        if (align == Layout.ALIGN_CENTRE) {
            return x - (m[0] + m[1]) / 2;
        }
        return x - m[0];
    }
}
