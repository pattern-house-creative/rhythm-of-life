import Toybox.Graphics;
import Toybox.Lang;
import Toybox.Math;

// The sky: 28 dim and bright stars on a ring near the edge and one small figure, turning 15 degrees
// counter-clockwise each hour. A star within STAR_CLEAR of any part is not drawn, nor a line that passes within
// STAR_CLEAR of one or whose star is not drawn. The places and the skipping are worked out again only when the
// view's key changes (the hour, a setting, a part's room), never at every update.
class Sky {
    private var _key as String = "";
    private var _x as Array<Number>;
    private var _y as Array<Number>;
    private var _on as Array<Boolean>;
    private var _lineOn as Array<Boolean>;

    function initialize() {
        var n = Layout.STARS.size() / 3;
        _x = new Array<Number>[n];
        _y = new Array<Number>[n];
        _on = new Array<Boolean>[n];
        _lineOn = new Array<Boolean>[Layout.FIGURE.size() / 2];
        for (var i = 0; i < n; i += 1) {
            _x[i] = 0;
            _y[i] = 0;
            _on[i] = false;
        }
        for (var k = 0; k < _lineOn.size(); k += 1) {
            _lineOn[k] = false;
        }
    }

    // Whether the places worked out last are for key.
    function isFor(key as String) as Boolean {
        return key.equals(_key);
    }

    // Works out the stars' places, the sky turned by turn degrees clockwise (negative: counter-clockwise), and
    // which stars and lines are skipped near the parts' boxes ([x0, y0, x1, y1] each, x1 and y1 exclusive).
    function place(key as String, turn as Number, boxes as Array<Array<Number>>) as Void {
        _key = key;
        for (var i = 0; i < _on.size(); i += 1) {
            var angle = (Layout.STARS[i * 3] + turn) * Math.PI / 180.0;
            var r = Layout.STARS[i * 3 + 1];
            _x[i] = Math.round(Layout.CX + r * Math.sin(angle)).toNumber();
            _y[i] = Math.round(Layout.CY - r * Math.cos(angle)).toNumber();
            // A star's own pixels reach 1 px from its place: whole-pixel places make 6 px of clearance 7 here.
            _on[i] = !near(_x[i], _y[i], Layout.STAR_CLEAR + 1, boxes);
        }
        for (var k = 0; k < _lineOn.size(); k += 1) {
            var a = Layout.FIGURE[k * 2];
            var b = Layout.FIGURE[k * 2 + 1];
            var clear = _on[a] && _on[b];
            for (var s = 0; clear && s <= 50; s += 1) {
                var t = s / 50.0;
                // Allow one pixel for line rasterization and the distance between these sample points.
                clear = !near(_x[a] + (_x[b] - _x[a]) * t, _y[a] + (_y[b] - _y[a]) * t, Layout.STAR_CLEAR + 1, boxes);
            }
            _lineOn[k] = clear;
        }
    }

    private function near(x as Numeric, y as Numeric, pad as Numeric, boxes as Array<Array<Number>>) as Boolean {
        for (var i = 0; i < boxes.size(); i += 1) {
            var b = boxes[i];
            if (x >= b[0] - pad && x <= b[2] + pad && y >= b[1] - pad && y <= b[3] + pad) {
                return true;
            }
        }
        return false;
    }

    function draw(dc as Graphics.Dc) as Void {
        dc.setColor(Layout.SKY_LINE, Graphics.COLOR_TRANSPARENT);
        dc.setPenWidth(1);
        for (var k = 0; k < _lineOn.size(); k += 1) {
            if (_lineOn[k]) {
                var a = Layout.FIGURE[k * 2];
                var b = Layout.FIGURE[k * 2 + 1];
                dc.drawLine(_x[a], _y[a], _x[b], _y[b]);
            }
        }
        for (var bright = 0; bright < 2; bright += 1) {
            dc.setColor(bright == 1 ? Layout.STAR_BRIGHT : Layout.STAR, Graphics.COLOR_TRANSPARENT);
            for (var s = 0; s < _on.size(); s += 1) {
                if (!_on[s] || Layout.STARS[s * 3 + 2] != bright) {
                    continue;
                }
                if (bright == 1) {
                    // a 3 × 3 plus
                    dc.fillRectangle(_x[s] - 1, _y[s], 3, 1);
                    dc.fillRectangle(_x[s], _y[s] - 1, 1, 3);
                } else {
                    // a 2 × 2 square
                    dc.fillRectangle(_x[s] - 1, _y[s] - 1, 2, 2);
                }
            }
        }
    }
}
