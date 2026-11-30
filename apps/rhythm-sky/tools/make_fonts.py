#!/usr/bin/env python3
"""Make Rhythm Sky's four bitmap fonts from the app's own Manrope and DM Sans.

The watch draws only bitmap fonts at exact pixel heights (docs/dev/rhythm-sky-watch-face.md#type). This script
renders each style from the variable fonts the app ships (pinned with their SHA-256 in tools/font-sources.json),
sized so that its reference glyphs are exactly the spec's height, and thresholds every pixel to on or off: a
64-colour memory-in-pixel panel shows no grey edge well, and an on/off glyph is drawn exactly as it is measured.

It writes, for each style, an AngelCode BMFont text file and its PNG page into resources/fonts/, the font list
resources/fonts/fonts.xml, and source/FontMetrics.mc, the measurements the face's code places text with. Nothing
else reads the source fonts: they are not copied into the face.

Needs Python 3.10 or later with Pillow 10.1 or later, and the app's dependencies installed (npm --prefix app ci).

    python apps/rhythm-sky/tools/make_fonts.py [--fonts <the app's node_modules>]

The outputs are committed. Run it again only to change a style; tools/layout.test.mjs then checks the layout with
the new fonts.
"""

import argparse
import hashlib
import json
import pathlib
import sys

from PIL import Image, ImageDraw, ImageFont

HERE = pathlib.Path(__file__).resolve().parent
FACE = HERE.parent
REPO = FACE.parent.parent

LATIN1_UPPER = "ÀÁÂÃÄÅÆÇÈÉÊËÌÍÎÏÐÑÒÓÔÕÖØÙÚÛÜÝÞ"
LABEL_CHARS = (
    "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789 /,%+." + LATIN1_UPPER
)

# name: family, weight, reference glyphs, their height in px, the glyphs, tracking in px, Monkey C prefix.
STYLES = {
    "time": ("manrope", 700, "0123456789", 62, "0123456789:", 0, "TIME"),
    "glucose": ("manrope", 700, "0123456789", 36, "0123456789<>", 0, "GLUCOSE"),
    "data": ("manrope", 700, "0123456789", 20, "0123456789", 0, "DATA"),
    "label": ("dmsans", 600, "HTEMN", 12, LABEL_CHARS, 1, "LABEL"),
}
THRESHOLD = 128  # a pixel at least half covered is on
SUPER = 8  # drawn this many times larger and averaged down, so FreeType's hinting does not snap the outlines


def source_fonts(node_modules: pathlib.Path) -> dict:
    fonts = {}
    for row in json.loads((HERE / "font-sources.json").read_text(encoding="utf-8")):
        path = node_modules / row["package"] / row["file"]
        if not path.is_file():
            sys.exit(f"{path} is missing: install the app's dependencies (npm --prefix app ci) or pass --fonts")
        digest = hashlib.sha256(path.read_bytes()).hexdigest()
        if digest != row["sha256"]:
            sys.exit(f"{path} is not the font tools/font-sources.json pins ({digest})")
        fonts[row["family"]] = path
    return fonts


def load(path: pathlib.Path, weight: int, size: float) -> ImageFont.FreeTypeFont:
    """The font at SUPER times the size: raster() averages it back down."""
    font = ImageFont.truetype(str(path), size * SUPER)
    font.set_variation_by_axes([weight])
    return font


def raster(font: ImageFont.FreeTypeFont, ch: str, size: float):
    """The glyph on or off, cropped to its ink, with its place against the pen's origin on the baseline.

    The pen's origin sits on a pixel corner, as an SVG or canvas baseline at a whole y does: the ink above the
    baseline fills the rows above that corner. Each pixel is on when at least half of it is covered."""
    pad = int(size * 2) + 8
    img = Image.new("L", (pad * 3 * SUPER, pad * 3 * SUPER), 0)
    ImageDraw.Draw(img).text((pad * SUPER, pad * 2 * SUPER), ch, font=font, fill=255, anchor="ls")
    img = img.reduce(SUPER).point(lambda v: 255 if v >= THRESHOLD else 0)
    box = img.getbbox()
    advance = round(font.getlength(ch) / SUPER)
    if box is None:
        return {"img": None, "adv": advance, "lsb": 0, "w": 0, "top": 0, "bottom": 0}
    x0, y0, x1, y1 = box
    return {
        "img": img.crop(box),
        "adv": advance,
        "lsb": x0 - pad,
        "w": x1 - x0,
        "top": pad * 2 - y0,  # rows above the baseline
        "bottom": y1 - pad * 2,  # rows below it
    }


def fit(path: pathlib.Path, weight: int, ref: str, height: int):
    """The smallest size, to 0.01 px, whose reference glyphs reach exactly the height wanted."""
    def tallest(size: float) -> int:
        font = load(path, weight, size)
        return max(raster(font, ch, size)["top"] for ch in ref)

    lo, hi = 400, 20000  # hundredths of a pixel
    while hi - lo > 1:
        mid = (lo + hi) // 2
        if tallest(mid / 100) >= height:
            hi = mid
        else:
            lo = mid
    size = hi / 100
    if tallest(size) != height:
        sys.exit(f"no size draws {ref!r} exactly {height} px tall")
    return size


def pack(glyphs: dict, width: int):
    """Shelf-pack the glyphs into one page, a power of two high, 1 px apart."""
    x = y = shelf = 0
    places = {}
    for ch, g in glyphs.items():
        if g["img"] is None:
            places[ch] = (0, 0)
            continue
        w, h = g["img"].size
        if x + w > width:
            x, y, shelf = 0, y + shelf + 1, 0
        places[ch] = (x, y)
        x += w + 1
        shelf = max(shelf, h)
    height = 16
    while height < y + shelf:
        height *= 2
    page = Image.new("L", (width, height), 0)
    for ch, g in glyphs.items():
        if g["img"] is not None:
            page.paste(g["img"], places[ch])
    return page, places


def xml_attr(text: str) -> str:
    return text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace('"', "&quot;")


def mc_string(text: str) -> str:
    return '"' + text.replace("\\", "\\\\").replace('"', '\\"') + '"'


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--fonts", type=pathlib.Path, default=REPO / "app" / "node_modules",
                    help="the app's node_modules folder (default: app/node_modules)")
    args = ap.parse_args()
    fonts = source_fonts(args.fonts)
    out = FACE / "resources" / "fonts"
    out.mkdir(parents=True, exist_ok=True)
    rez = []
    mc = [
        "// Generated by tools/make_fonts.py from the fonts tools/font-sources.json pins. Do not edit: run the script.",
        "// Each glyph is five numbers: its advance, its left bearing (from the pen to the ink), its ink's width, and",
        "// the rows of ink above and below the baseline. BASE is the baseline's row in the font's line.",
        "import Toybox.Lang;",
        "",
        "module FontMetrics {",
    ]
    for name, (family, weight, ref, height, chars, track, prefix) in STYLES.items():
        size = fit(fonts[family], weight, ref, height)
        font = load(fonts[family], weight, size)
        glyphs = {}
        for ch in chars:
            g = raster(font, ch, size)
            # The watch draws a glyph no further left than its pen: a negative bearing starts at the pen.
            g["lsb"] = max(g["lsb"], 0)
            g["adv"] += track
            glyphs[ch] = g
        base = max(g["top"] for g in glyphs.values())
        line = base + max(g["bottom"] for g in glyphs.values())
        page, places = pack(glyphs, 512 if height > 40 else 256)
        page.save(out / f"{name}_0.png", optimize=True)
        lines = [
            f'info face="Rhythm Sky {family} {weight} {height}" size={round(size)} bold=1 italic=0 charset="" '
            f'unicode=1 stretchH=100 smooth=0 aa=1 padding=0,0,0,0 spacing=1,1 outline=0',
            f"common lineHeight={line} base={base} scaleW={page.width} scaleH={page.height} pages=1 packed=0 "
            f"alphaChnl=1 redChnl=0 greenChnl=0 blueChnl=0",
            f'page id=0 file="{name}_0.png"',
            f"chars count={len(glyphs)}",
        ]
        flat = []
        for ch, g in glyphs.items():
            x, y = places[ch]
            w, h = (g["img"].size if g["img"] is not None else (0, 0))
            lines.append(
                f"char id={ord(ch)} x={x} y={y} width={w} height={h} xoffset={g['lsb']} "
                f"yoffset={base - g['top'] if h else 0} xadvance={g['adv']} page=0 chnl=15"
            )
            flat += [g["adv"], g["lsb"], g["w"], g["top"], g["bottom"]]
        (out / f"{name}.fnt").write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")
        rez.append(f'    <font id="{name}" filename="{name}.fnt" filter="{xml_attr(chars)}" antialias="false" />')
        mc += [
            f"    // {family} {weight}: {ref} {height} px tall, drawn at {size} px{', 1 px tracking' if track else ''}.",
            f"    const {prefix}_CHARS = {mc_string(chars)};",
            f"    const {prefix}_BASE = {base};",
            f"    const {prefix} = [" + ", ".join(str(v) for v in flat) + "] as Array<Number>;",
            "",
        ]
        print(f"{name}: {family} {weight} at {size} px, {len(glyphs)} glyphs, line {line}, base {base}, "
              f"page {page.width}x{page.height}")
    (out / "fonts.xml").write_text(
        "<!-- Generated by tools/make_fonts.py. Do not edit: run the script. -->\n<fonts>\n"
        + "\n".join(rez) + "\n</fonts>\n", encoding="utf-8", newline="\n")
    mc[-1:] = ["}", ""]
    (FACE / "source" / "FontMetrics.mc").write_text("\n".join(mc), encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
