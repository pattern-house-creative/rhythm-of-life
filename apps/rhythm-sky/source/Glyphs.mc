import Toybox.Graphics;
import Toybox.Lang;
import Toybox.Math;

// The face's small glyphs, drawn pixel for pixel from the runs in Layout (worked out from the spec's shapes), so
// a glyph is the same at every update and on every firmware: no anti-aliasing, pen widths or curve drawing.
module Glyphs {
    // Draws runs (row, first column, length) at (x, y). With flip, row r is drawn at row flipAt - r.
    function runs(dc as Graphics.Dc, list as Array<Number>, x as Number, y as Number, flip as Boolean,
            flipAt as Number) as Void {
        for (var i = 0; i < list.size(); i += 3) {
            var row = flip ? flipAt - list[i] : list[i];
            dc.fillRectangle(x + list[i + 1], y + row, list[i + 2], 1);
        }
    }

    // Bars for a missing number: [count, width, height, gap], ending at right, centred on the digits' middle.
    // Returns their box.
    function bars(dc as Graphics.Dc, spec as Array<Number>, digitsH as Number, right as Number, baseline as Number,
            colour as Number) as Array<Number> {
        var b = barsBox(spec, digitsH, right, baseline);
        dc.setColor(colour, Graphics.COLOR_TRANSPARENT);
        for (var i = 0; i < spec[0]; i += 1) {
            dc.fillRectangle(b[0] + i * (spec[1] + spec[3]), b[1], spec[1], spec[2]);
        }
        return b;
    }

    function barsBox(spec as Array<Number>, digitsH as Number, right as Number, baseline as Number) as Array<Number> {
        var width = spec[0] * spec[1] + (spec[0] - 1) * spec[3];
        var y = baseline - (digitsH + spec[2]) / 2;
        return [right - width, y, right, y + spec[2]];
    }

    // The heart, its right edge ICON_GAP left of the heart rate's ink.
    function heart(dc as Graphics.Dc, numberLeft as Number) as Void {
        var x = numberLeft - Layout.ICON_GAP - Layout.HEART_W;
        dc.setColor(Layout.SOFT, Graphics.COLOR_TRANSPARENT);
        runs(dc, Layout.HEART_RUNS, x, Layout.HEART_TOP, false, 0);
    }

    // The battery: a 23 × 12 body with a 2 px outline, a 3 × 6 nub, and a fill 6 px high, 17 px at 100%.
    function battery(dc as Graphics.Dc, level as Number) as Void {
        var x = Layout.BATT_X;
        var y = Layout.BATT_TOP;
        dc.setColor(Layout.SOFT, Graphics.COLOR_TRANSPARENT);
        dc.fillRectangle(x, y, 23, 2);
        dc.fillRectangle(x, y + 10, 23, 2);
        dc.fillRectangle(x, y + 2, 2, 8);
        dc.fillRectangle(x + 21, y + 2, 2, 8);
        dc.fillRectangle(x + 23, y + 3, 3, 6);
        var fill = Math.round(Layout.BATT_FILL_W * level / 100.0).toNumber();
        if (fill > 0) {
            dc.setColor(level <= Layout.BATT_LOW_AT ? Layout.BATT_LOW : Layout.SOFT, Graphics.COLOR_TRANSPARENT);
            dc.fillRectangle(x + 3, y + 3, fill, 6);
        }
    }

    // The phone glyph with its amber slash: the phone is not connected.
    function phone(dc as Graphics.Dc) as Void {
        var x = Layout.STATUS_X - Layout.STATUS_W / 2;
        dc.setColor(Layout.SOFT, Graphics.COLOR_TRANSPARENT);
        runs(dc, Layout.PHONE_RUNS, x, Layout.STATUS_TOP, false, 0);
        dc.setColor(Layout.AMBER, Graphics.COLOR_TRANSPARENT);
        runs(dc, Layout.PHONE_SLASH_RUNS, x, Layout.STATUS_TOP, false, 0);
    }

    function phoneBox() as Array<Number> {
        var x = Layout.STATUS_X - Layout.STATUS_W / 2;
        return [x - 2, Layout.STATUS_TOP - 1, x + Layout.STATUS_W + 2, Layout.STATUS_TOP + Layout.STATUS_H + 1];
    }

    // One to three trend chevrons, centred together in the arrow box, pointing up or down.
    function chevrons(dc as Graphics.Dc, count as Number, up as Boolean, colour as Number) as Void {
        var top = chevronTop(count);
        var x = Layout.ARROW_X + (Layout.ARROW_W - Layout.CHEVRON_W) / 2;
        dc.setColor(colour, Graphics.COLOR_TRANSPARENT);
        for (var i = 0; i < count; i += 1) {
            runs(dc, Layout.CHEVRON_RUNS, x, top + i * Layout.CHEVRON_STEP, !up, Layout.CHEVRON_H - 1);
        }
    }

    function chevronTop(count as Number) as Number {
        var span = Layout.CHEVRON_H + Layout.CHEVRON_STEP * (count - 1);
        return Layout.GLUCOSE_BASE - Layout.ARROW_BOX + (Layout.ARROW_BOX - span) / 2;
    }

    // The room the chevrons take: the arrow box, and the 3 px pen's ends 1 px past it at either side.
    function arrowBox() as Array<Number> {
        var x = Layout.ARROW_X + (Layout.ARROW_W - Layout.CHEVRON_W) / 2;
        return [x - 2, Layout.GLUCOSE_BASE - Layout.ARROW_BOX, x + Layout.CHEVRON_W + 2, Layout.GLUCOSE_BASE];
    }
}
