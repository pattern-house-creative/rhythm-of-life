import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import { asMonkeyC } from "./glyphs.mjs";

const read = (path) => readFileSync(new URL(`../${path}`, import.meta.url), "utf8");
const layout = read("source/Layout.mc");
const metrics = read("source/FontMetrics.mc");
const constant = (name) => Number(layout.match(new RegExp(`const ${name} = (\\d+);`))[1]);
const values = (source, name) => JSON.parse(source.match(new RegExp(`const ${name} = (\\[[^\\]]+\\])`))[1]);
const range = (first, last) => Array.from({ length: last - first + 1 }, (_, index) => first + index);

function loadFont(name) {
  const file = read(`resources/fonts/${name}.fnt`);
  const base = Number(file.match(/\bbase=(\d+)/)[1]);
  const glyphs = new Map();
  for (const line of file.split(/\r?\n/).filter((line) => line.startsWith("char "))) {
    const fields = Object.fromEntries(Array.from(line.matchAll(/(\w+)=(-?\d+)/g), ([, key, value]) => [key, Number(value)]));
    glyphs.set(String.fromCodePoint(fields.id), fields);
  }
  return { base, glyphs };
}

const fonts = Object.fromEntries(["time", "glucose", "data", "label"].map((name) => [name, loadFont(name)]));

function inkBox(font, text, anchor, baseline, alignment) {
  const { glyphs, base } = fonts[font];
  let [left, top, right, bottom] = [Infinity, Infinity, -Infinity, -Infinity];
  let pen = 0;
  for (const char of text) {
    const glyph = glyphs.get(char);
    assert.ok(glyph, `${font} cannot draw ${char} in ${text}`);
    if (glyph.width > 0) {
      const x = pen + glyph.xoffset;
      const y = baseline - base + glyph.yoffset;
      left = Math.min(left, x);
      top = Math.min(top, y);
      right = Math.max(right, x + glyph.width);
      bottom = Math.max(bottom, y + glyph.height);
    }
    pen += glyph.xadvance;
  }
  const x = anchor - (alignment === "right" ? right : alignment === "center" ? Math.trunc((left + right) / 2) : left);
  return [x + left, top, x + right, bottom];
}

function inside([x0, y0, x1, y1], text) {
  for (const x of [x0, x1]) {
    for (const y of [y0, y1]) {
      assert.ok(Math.hypot(x - constant("CX"), y - constant("CY")) <= constant("SAFE_R"), `${text} at ${x},${y}`);
    }
  }
}

function checked(font, text, anchor, baseline, alignment) {
  const box = inkBox(font, text, anchor, baseline, alignment);
  inside(box, text);
  return box;
}

test("the face's bearings and advances agree with the Garmin bitmap resources", () => {
  for (const [name, { base, glyphs }] of Object.entries(fonts)) {
    const prefix = name.toUpperCase();
    assert.equal(base, Number(metrics.match(new RegExp(`const ${prefix}_BASE = (\\d+);`))[1]));
    assert.equal([...glyphs.keys()].join(""), metrics.match(new RegExp(`const ${prefix}_CHARS = "([^"]+)";`))[1]);
    const expected = [...glyphs.values()].flatMap(({ width, height, xoffset, yoffset, xadvance }) => [
      xadvance, xoffset, width, width ? base - yoffset : 0, width ? yoffset + height - base : 0,
    ]);
    assert.deepEqual(values(metrics, prefix), expected);
  }
});

test("time, date and glucose ink fit the designated rows", () => {
  for (const hour of range(0, 23)) {
    for (const minute of range(0, 59)) {
      const mm = String(minute).padStart(2, "0");
      for (const text of [`${String(hour).padStart(2, "0")}:${mm}`, `${hour % 12 || 12}:${mm}`]) {
        const box = checked("time", text, constant("TIME_X"), constant("TIME_BASE"), "center");
        assert.ok(box[1] >= constant("DATE_BASE") + 8 && box[3] <= 146, text);
      }
    }
  }
  for (const sample of ["SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT", "MÅN", "SÁB"]) {
    for (const day of range(1, 31)) {
      for (const text of [`${sample} ${day}`, `DEMO ${sample} ${day}`]) {
        const box = checked("label", text, constant("DATE_X"), constant("DATE_BASE"), "center");
        assert.ok(box[1] >= constant("STATUS_TOP") + constant("STATUS_H") + 8, text);
      }
    }
  }
  for (const text of [...range(40, 400).map(String), "<40", ">400"]) {
    const box = checked("glucose", text, constant("VALUE_RIGHT"), constant("GLUCOSE_BASE"), "right");
    assert.ok(box[1] >= 154 && box[3] <= 192, text);
  }
  for (const text of ["mg/dL", "DEMO", "NO SYNC", "STALE", "NO DATA"]) {
    checked("label", text, constant("META_X"), constant("META1_BASE"), "left");
  }
  for (const text of ["now", ...range(1, 59).map((n) => `${n} min`), ...range(1, 23).map((n) => `${n} hr`),
    ...range(1, 999).map((n) => `${n} day`), "999+ day"]) {
    checked("label", text, constant("META_X"), constant("META2_BASE"), "left");
  }
});

test("native metric glyphs, percentage and optional steps fit together", () => {
  const baseline = constant("DATA_BASE");
  for (const bpm of range(1, 254)) {
    const [left] = checked("data", String(bpm), constant("HR_RIGHT"), baseline, "right");
    const right = left - constant("ICON_GAP");
    const top = constant("HEART_TOP");
    inside([right - constant("HEART_W"), top, right, top + constant("HEART_H")], `heart at ${bpm} bpm`);
  }
  const batteryRight = constant("BATT_X") + constant("BATT_W");
  for (const percent of range(0, 100)) {
    const box = checked("data", String(percent), batteryRight + constant("ICON_GAP"), baseline, "left");
    checked("label", "%", box[2] + constant("PCT_GAP"), baseline, "left");
  }
  for (const text of ["0 STEPS", "8,214 STEPS", "99,999 STEPS", "100K STEPS", "999K STEPS", "0000000K STEPS"]) {
    checked("label", text, constant("FIELD_X"), constant("FIELD_BASE"), "center");
  }
});

test("all sky positions and line endpoints stay on the watch through a full turn", () => {
  const stars = values(layout, "STARS");
  const figure = values(layout, "FIGURE");
  const [cx, cy, radius] = [constant("CX"), constant("CY"), constant("SAFE_R")];
  assert.equal(stars.length, 28 * 3);
  assert.equal(figure.length, 5 * 2);
  assert.ok(figure.every((index) => index >= 0 && index < 28));
  for (const hour of range(0, 23)) {
    for (let i = 0; i < stars.length; i += 3) {
      const [clockwise, distance, bright] = stars.slice(i, i + 3);
      const angle = (clockwise - hour * constant("SKY_TURN_PER_HOUR")) * Math.PI / 180;
      const x = Math.round(cx + distance * Math.sin(angle));
      const y = Math.round(cy - distance * Math.cos(angle));
      const pixels = bright ? [[0, -1], [-1, 0], [0, 0], [1, 0], [0, 1]] : [[-1, -1], [-1, 0], [0, -1], [0, 0]];
      for (const [dx, dy] of pixels) {
        assert.ok(Math.hypot(x + dx - cx, y + dy - cy) <= radius, `star ${i / 3} at hour ${hour}`);
      }
    }
  }
});

test("the stored pixel runs match the shapes and the trend ink fits its gap", () => {
  for (const definition of asMonkeyC().split("\n")) {
    assert.ok(layout.includes(definition));
  }
  const runs = values(layout, "CHEVRON_RUNS");
  const x = constant("ARROW_X") + Math.trunc((constant("ARROW_W") - constant("CHEVRON_W")) / 2);
  const height = constant("CHEVRON_H");
  const step = constant("CHEVRON_STEP");
  const boxHeight = constant("ARROW_BOX");
  const baseline = constant("GLUCOSE_BASE");
  for (const count of [1, 2, 3]) {
    const top = baseline - boxHeight + Math.trunc((boxHeight - height - step * (count - 1)) / 2);
    for (const flip of [false, true]) {
      for (const arrow of range(0, count - 1)) {
        for (let i = 0; i < runs.length; i += 3) {
          const y = top + arrow * step + (flip ? height - 1 - runs[i] : runs[i]);
          const left = x + runs[i + 1];
          const right = left + runs[i + 2];
          assert.ok(left - constant("VALUE_RIGHT") >= 4 && constant("META_X") - right >= 4);
          assert.ok(y >= baseline - boxHeight && y < baseline);
          inside([left, y, right, y + 1], `trend with ${count} chevrons`);
        }
      }
    }
  }
});
