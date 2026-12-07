import { afterEach, describe, expect, it } from "vitest";
import {
  activeAfter,
  canOpenBeside,
  carryWidths,
  closePane,
  fitWidths,
  leastShare,
  maxPanes,
  normalize,
  openBeside,
  paneMin,
  paneMode,
  panesFit,
  replacePane,
  resizePanes,
  savedWidths,
  saveWidths,
} from "../src/panes";
import { dashboardsAt, outOf, panesOf, placeHash, placeLayers, placeOf } from "../src/places";

// Dashboards side by side (docs/dev/screens.md): the pane rules as pure functions. Every id is made up.
const a = "abcdabcd-0000-4000-8000-00000000000a",
  b = "abcdabcd-0000-4000-8000-00000000000b",
  c = "abcdabcd-0000-4000-8000-00000000000c",
  d = "abcdabcd-0000-4000-8000-00000000000d";
const near = (values: number[]) => values.map((v) => Math.round(v * 1000) / 1000);

afterEach(() => localStorage.clear());

describe("how many panes fit", () => {
  it("fits two from about 900 px of reader and three from about 1400, none under 360 px", () => {
    expect([0, Number.NaN, 390, 899, 900, 1399, 1400, 2560].map(panesFit)).toEqual([1, 1, 1, 1, 2, 2, 3, 3]);
    expect(paneMin).toBe(360);
  });

  it("draws one as always, more side by side while they fit, else as tabs", () => {
    expect([paneMode(1, 1), paneMode(1, 3), paneMode(2, 2), paneMode(3, 3), paneMode(2, 1), paneMode(3, 2)]).toEqual([
      "one",
      "one",
      "side",
      "side",
      "tabs",
      "tabs",
    ]);
  });

  it("offers Open beside while one more fits, and on a phone up to three tabs", () => {
    expect([canOpenBeside(1, 2), canOpenBeside(2, 2), canOpenBeside(2, 3), canOpenBeside(3, 3)]).toEqual([
      true,
      false,
      true,
      false,
    ]);
    expect([canOpenBeside(1, 1), canOpenBeside(2, 1), canOpenBeside(3, 1), canOpenBeside(0, 3)]).toEqual([
      true,
      true,
      false,
      false,
    ]);
    // Three open on a reader where two fit show as tabs, and offer no fourth.
    expect(canOpenBeside(3, 2)).toBe(false);
  });
});

describe("opening and closing panes", () => {
  it("opens one just to the right of the pane it was asked from, never twice, never past three", () => {
    expect(openBeside([a], a, b)).toEqual([a, b]);
    expect(openBeside([a, b], a, c)).toEqual([a, c, b]);
    expect(openBeside([a, b], "gone", c)).toEqual([a, b, c]);
    const two = [a, b];
    expect(openBeside(two, a, b)).toBe(two);
    const three = [a, b, c];
    expect(openBeside(three, a, d)).toBe(three);
    expect(maxPanes).toBe(3);
  });

  it("replaces a pane's dashboard in its place, unless it is open in another pane", () => {
    expect(replacePane([a, b], a, c)).toEqual([c, b]);
    expect(replacePane([a, b, c], b, d)).toEqual([a, d, c]);
    const open = [a, b];
    expect(replacePane(open, a, b)).toBe(open);
    expect(closePane([a, b, c], b)).toEqual([a, c]);
  });

  it("keeps the pane last used, else the one that took its place", () => {
    expect(activeAfter([a, b], b, [a, b, c])).toBe(b);
    expect(activeAfter([a, c, b], c, [a, b])).toBe(b);
    expect(activeAfter([a, b], b, [a])).toBe(a);
    expect(activeAfter([a, b], a, [c, b])).toBe(c);
    expect(activeAfter([a, b], null, [a, b])).toBe(a);
    expect(activeAfter([a], a, [])).toBeNull();
  });
});

describe("widths", () => {
  it("are shares that add up to one, even when they can't be read", () => {
    expect(normalize([2, 1, 1])).toEqual([0.5, 0.25, 0.25]);
    expect(near(normalize([1, Number.NaN]))).toEqual([0.5, 0.5]);
    expect(near(normalize([1, -1, 1]))).toEqual([0.333, 0.333, 0.333]);
  });

  it("carry over: a new pane takes an even share, a closed one gives its room back, a replaced one keeps its own", () => {
    expect(near(carryWidths([a, b], [0.7, 0.3], [a, c, b]))).toEqual([0.467, 0.333, 0.2]);
    expect(near(carryWidths([a, c, b], [0.467, 0.333, 0.2], [a, b]))).toEqual([0.7, 0.3]);
    expect(near(carryWidths([a, b], [0.7, 0.3], [c, b]))).toEqual([0.7, 0.3]);
    expect(near(carryWidths([a], [1], [a, b]))).toEqual([0.5, 0.5]);
    expect(near(carryWidths([a, b], [0.7], [a, b]))).toEqual([0.5, 0.5]);
    expect(carryWidths([a], [1], [])).toEqual([]);
  });

  it("never draw a pane under 360 px, taking the room from the wider ones", () => {
    const room = 1200;
    const drawn = fitWidths([0.1, 0.6, 0.3], room);
    expect(drawn[0] * room).toBeCloseTo(360);
    expect(drawn.reduce((s, w) => s + w, 0)).toBeCloseTo(1);
    expect(drawn[1]).toBeGreaterThan(drawn[2]);
    expect(fitWidths([0.5, 0.5], room)).toEqual([0.5, 0.5]);
    // Too little room for 360 px each: even shares.
    expect(near(fitWidths([0.9, 0.1], 500))).toEqual([0.5, 0.5]);
    expect(leastShare(2, 500)).toBe(0.5);
  });

  it("resize two panes at the bar between them, within the least share, the others as they were", () => {
    const least = leastShare(3, 2000);
    expect(least).toBe(0.18);
    expect(near(resizePanes([0.4, 0.3, 0.3], 0, 0.05, least))).toEqual([0.45, 0.25, 0.3]);
    expect(near(resizePanes([0.4, 0.3, 0.3], 1, -1, least))).toEqual([0.4, 0.18, 0.42]);
    expect(near(resizePanes([0.4, 0.3, 0.3], 1, 1, least))).toEqual([0.4, 0.42, 0.18]);
    // At 1200 px the middle pane is at its least already: the bar can't take more from it.
    expect(near(resizePanes([0.4, 0.3, 0.3], 0, 0.05, leastShare(3, 1200)))).toEqual([0.4, 0.3, 0.3]);
    expect(near(resizePanes([0.5, 0.5], 0, 1, leastShare(2, 1000)))).toEqual([0.64, 0.36]);
    expect(resizePanes([0.5, 0.5], 1, 0.1, 0.3)).toEqual([0.5, 0.5]);
  });

  it("are kept on this device for each set of dashboards, in order", () => {
    expect(savedWidths([a, b])).toBeNull();
    saveWidths([a, b], [0.62, 0.38]);
    saveWidths([b, a], [0.2, 0.8]);
    expect(savedWidths([a, b])).toEqual([0.62, 0.38]);
    expect(savedWidths([b, a])).toEqual([0.2, 0.8]);
    expect(JSON.parse(localStorage.getItem("rhythm-of-life.pane-widths")!)[0].panes).toBe(`${b}+${a}`);
    // A single pane, or widths that don't match, are not kept.
    saveWidths([c], [1]);
    saveWidths([a, c], [1]);
    expect([savedWidths([c]), savedWidths([a, c])]).toEqual([null, null]);
    localStorage.setItem("rhythm-of-life.pane-widths", "{not json");
    expect(savedWidths([a, b])).toBeNull();
  });
});

describe("the address", () => {
  it("names the panes left to right, each once, at most three", () => {
    expect(placeOf(`#/dashboards/${a}+${b}`)).toEqual({ kind: "dashboards", dashboard: a, beside: [b] });
    expect(placeOf(`#/dashboards/${a.toUpperCase()}+${b}+${a}+${c}+${d}`)).toEqual({
      kind: "dashboards",
      dashboard: a,
      beside: [b, c],
    });
    expect(placeOf(`#/dashboards/${a}`)).toEqual({ kind: "dashboards", dashboard: a });
    expect(placeOf(`#/dashboards/${a}+not-an-id`)).toBeNull();
    expect(placeOf(`#/dashboards/${a}+`)).toBeNull();
    expect(placeOf("#/settings/home+display")).toBeNull();
    expect(placeHash(dashboardsAt([a, b, c]))).toBe(`#/dashboards/${a}+${b}+${c}`);
    expect(placeHash(dashboardsAt([]))).toBe("#/dashboards");
    expect(panesOf(placeOf(`#/dashboards/${c}+${a}`))).toEqual([c, a]);
    expect(panesOf({ kind: "settings", section: null })).toEqual([]);
  });

  it("steps back by closing the last pane, then to the list", () => {
    const three = dashboardsAt([a, b, c]);
    expect(outOf(three)).toEqual(dashboardsAt([a, b]));
    expect(placeLayers(three).map(placeHash)).toEqual([
      "#/dashboards",
      `#/dashboards/${a}`,
      `#/dashboards/${a}+${b}`,
      `#/dashboards/${a}+${b}+${c}`,
    ]);
  });
});
