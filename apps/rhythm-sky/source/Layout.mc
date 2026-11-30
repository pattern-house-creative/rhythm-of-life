// Rhythm Sky's layout: every place, size and colour in docs/dev/rhythm-sky-watch-face.md, in the watch's own
// pixels (origin top left, centre (140, 140)). tools/layout.test.mjs checks these numbers against the spec's
// mockup, and the fit of every string the face can show with the fonts in resources/fonts.
import Toybox.Lang;

module Layout {
    const CX = 140;
    const CY = 140;
    const SAFE_R = 136;     // everything inside this radius; the glass's edge takes the last 4 px
    const STAR_CLEAR = 6;   // no star or sky line within this of any part

    // Placing a string by its ink: its left edge, its centre or its right edge at x.
    enum {
        ALIGN_LEFT,
        ALIGN_CENTRE,
        ALIGN_RIGHT
    }

    // The phone glyph, only while the phone is not connected.
    const STATUS_X = 140;
    const STATUS_TOP = 20;
    const STATUS_W = 10;
    const STATUS_H = 16;

    const DATE_X = 140;
    const DATE_BASE = 60;

    const TIME_X = 140;
    const TIME_BASE = 138;

    // Glucose: the number grows left from VALUE_RIGHT, the words right from META_X, the arrows sit between.
    const VALUE_RIGHT = 146;
    const GLUCOSE_BASE = 190;
    const ARROW_X = 152;
    const ARROW_W = 20;
    const ARROW_BOX = 36;
    const META_X = 180;
    const META1_BASE = 166;
    const META2_BASE = 190;

    // Trend chevrons: each 18 wide and 8 tall, 11 apart, centred together in the 20 × 36 box.
    const CHEVRON_W = 18;
    const CHEVRON_H = 8;
    const CHEVRON_STEP = 11;

    // Heart rate and battery.
    const DATA_BASE = 222;
    const HR_RIGHT = 124;
    const ICON_GAP = 6;
    const HEART_W = 18;
    const HEART_H = 16;
    const HEART_TOP = 204;
    const BATT_X = 150;
    const BATT_TOP = 206;
    const BATT_W = 26;      // the body's 23 and the nub's 3
    const BATT_FILL_W = 17;
    const BATT_LOW_AT = 15; // the fill turns very-low red at this level or under
    const PCT_GAP = 2;

    const FIELD_X = 140;
    const FIELD_BASE = 248;

    // A missing number is bars: count, width, height, gap; ending where the number would end, centred on the
    // digits' middle.
    const GLUCOSE_BARS = [3, 14, 4, 6] as Array<Number>;
    const GLUCOSE_DIGITS_H = 36;
    const DATA_BARS = [2, 8, 3, 4] as Array<Number>;
    const DATA_DIGITS_H = 20;

    // The panel's 64 colours (each channel 00, 55, AA or FF).
    const BLACK = 0x000000;
    const INK = Glucose.INK;
    const SOFT = Glucose.SOFT;
    const AMBER = Glucose.AMBER;
    const HIGH = Glucose.HIGH;
    const VERY_HIGH = Glucose.VERY_HIGH;
    const LOW = Glucose.LOW;
    const VERY_LOW = Glucose.VERY_LOW;
    const BATT_LOW = 0xFF5555;
    const STAR = 0x555555;
    const STAR_BRIGHT = 0x5555AA;
    const SKY_LINE = 0x005555;

    // The sky: each star's angle clockwise from 12 o'clock, its radius, and 1 for bright or 0 for dim. The figure
    // joins the pairs of stars listed. The mockup's STARS and FIGURE.
    const STARS = [
        8, 128, 1,   19, 121, 0,  31, 131, 0,  44, 124, 0,  52, 133, 1,  63, 119, 0,  77, 129, 0,  89, 122, 0,
        101, 132, 0, 114, 125, 1, 126, 118, 0, 139, 130, 0, 151, 123, 0, 166, 133, 0, 178, 120, 0, 193, 128, 1,
        207, 121, 0, 219, 132, 0, 232, 125, 0, 246, 117, 0, 259, 130, 1, 271, 123, 0, 284, 133, 0, 297, 119, 0,
        309, 127, 0, 322, 134, 0, 336, 122, 1, 348, 130, 0
    ] as Array<Number>;
    const FIGURE = [23, 24, 24, 26, 26, 27, 27, 0, 24, 25] as Array<Number>;
    const SKY_TURN_PER_HOUR = 15; // degrees, counter-clockwise

    // The small glyphs as runs of pixels: row, first column, length, against the glyph's top left. Worked out
    // from the spec's shapes by tools/glyphs.mjs; a downward chevron is CHEVRON_RUNS with row r drawn at 7 - r.
    const HEART_RUNS = [0, 2, 5, 0, 11, 5, 1, 1, 7, 1, 10, 7, 2, 0, 18, 3, 0, 18, 4, 0, 18, 5, 0, 18, 6, 0, 18, 7, 1, 16, 8, 2, 14, 9, 3, 12, 10, 4, 10, 11, 5, 8, 12, 6, 6, 13, 7, 4, 14, 8, 2] as Array<Number>;
    const CHEVRON_RUNS = [-2, 8, 2, -1, 7, 4, 0, 6, 6, 1, 5, 8, 2, 4, 4, 2, 10, 4, 3, 3, 4, 3, 11, 4, 4, 2, 4, 4, 12, 4, 5, 1, 4, 5, 13, 4, 6, -1, 5, 6, 14, 5, 7, -2, 5, 7, 15, 5, 8, -2, 4, 8, 16, 4, 9, -1, 2, 9, 17, 2] as Array<Number>;
    const PHONE_RUNS = [0, 1, 8, 1, 0, 9, 2, 0, 2, 3, 0, 2, 4, 0, 2, 4, 9, 1, 5, 0, 2, 5, 8, 2, 6, 0, 2, 6, 8, 2, 7, 0, 2, 7, 8, 2, 8, 0, 2, 8, 8, 2, 9, 0, 2, 9, 8, 2, 10, 0, 2, 10, 8, 2, 11, 0, 1, 11, 4, 3, 11, 8, 2, 12, 3, 4, 12, 8, 2, 13, 8, 2, 14, 1, 9, 15, 1, 8] as Array<Number>;
    const PHONE_SLASH_RUNS = [0, 9, 3, 1, 9, 2, 2, 8, 2, 3, 7, 3, 4, 6, 3, 5, 6, 2, 6, 5, 2, 7, 4, 3, 8, 3, 3, 9, 3, 2, 10, 2, 2, 11, 1, 3, 12, 0, 3, 13, 0, 2, 14, -1, 2, 15, -2, 3] as Array<Number>;
}
