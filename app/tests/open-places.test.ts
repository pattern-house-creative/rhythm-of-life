import { describe, expect, it } from "vitest";
import {
  afterClosing,
  alongBar,
  beside,
  boardsOf,
  closePlace,
  flickLeast,
  flickSpeed,
  give,
  keptOpen,
  maxOpen,
  nothingOpen,
  openAll,
  openPlace,
  settleSlide,
} from "../src/openPlaces";
import { dashboardsAt, isOpenPlace, panesOf, placeHash, placeLayers, placeOf } from "../src/places";

// One place per thing on a phone (docs/dev/screens.md): what opening, using and closing one does. Every id is made up.
const id = (n: number) => `abcdabcd-0000-4000-8000-00000000000${n}`;
const opened = (...ids: string[]) => ids.reduce((o, i) => openPlace(o, i), nothingOpen);

describe("the open ones", () => {
  it("keeps the order they were opened in, whichever was used last", () => {
    const o = openPlace(opened(id(1), "memories", id(2)), id(1));
    expect(o.order).toEqual([id(1), "memories", id(2)]);
    expect(o.used).toEqual(["memories", id(2), id(1)]);
    expect(openPlace(o, "memories").order).toEqual([id(1), "memories", id(2)]);
  });

  it("keeps six dashboards open: one more closes the one used longest ago, never Memories, the sky or Home's", () => {
    const six = opened("sky", id(1), id(2), "memories", id(3), id(4), id(5), id(6));
    expect(boardsOf(six.order)).toHaveLength(maxOpen);
    const used = openPlace(six, id(1));
    const seven = openPlace(used, id(7));
    expect(seven.order).toEqual(["sky", id(1), "memories", id(3), id(4), id(5), id(6), id(7)]);
    expect(seven.used).not.toContain(id(2));
    // This phone's Home dashboard is always open: it takes none of the six and is never the one closed.
    const withHome = openPlace(openPlace(six, id(7), id(1)), id(8), id(1));
    expect(withHome.order).toContain(id(1));
    expect(boardsOf(withHome.order)).toHaveLength(maxOpen + 1);
  });

  it("closes first one that was never shown this visit", () => {
    const named = openAll(opened(id(1)), [id(2), id(3), id(4), id(5), id(6)]);
    expect(named.order).toEqual([id(1), id(2), id(3), id(4), id(5), id(6)]);
    expect(named.used).toEqual([id(1)]);
    expect(openPlace(named, id(7)).order).toEqual([id(1), id(3), id(4), id(5), id(6), id(7)]);
    // An address naming more than fit opens those there is room for.
    expect(openAll(named, [id(8)]).order).toEqual(named.order);
  });

  it("shows the next one after closing the shown one, else the one before, else Home", () => {
    expect(afterClosing([id(1), id(2), id(3)], id(2))).toBe(id(3));
    expect(afterClosing([id(1), id(2)], id(2))).toBe(id(1));
    expect(afterClosing([id(1)], id(1))).toBeNull();
    const o = opened(id(1), "sky");
    expect(closePlace(o, "sky")).toEqual({ order: [id(1)], used: [id(1)] });
    expect(closePlace(o, id(9))).toBe(o);
  });

  it("moves along the opening order, with Home's dashboard first unless it was opened", () => {
    expect(alongBar([id(1), "sky"], id(2))).toEqual([id(2), id(1), "sky"]);
    expect(alongBar([id(1), id(2)], id(2))).toEqual([id(1), id(2)]);
    expect(beside([id(1), id(2), id(3)], id(2))).toEqual({ previous: id(1), next: id(3) });
    expect(beside([id(1)], id(1))).toEqual({ previous: null, next: null });
    expect(beside([id(1)], null)).toEqual({ previous: null, next: null });
  });

  it("takes back from a history entry only opaque ids and the app's own places", () => {
    expect(keptOpen([id(1), "memories", id(1)])).toEqual([id(1), "memories"]);
    for (const bad of [null, "sky", [1], ["settings"], [`${id(1)}x`], Array(10).fill("sky")])
      expect(keptOpen(bad)).toBeNull();
  });
});

describe("letting go of the bar", () => {
  it("moves one place after a third of the width or a flick, and not when pulled back", () => {
    expect(settleSlide(-131, 0, 390)).toBe("next");
    expect(settleSlide(131, 0, 390)).toBe("previous");
    expect(settleSlide(-120, 0, 390)).toBeNull();
    expect(settleSlide(-flickLeast, -flickSpeed, 390)).toBe("next");
    expect(settleSlide(-flickLeast + 1, -2, 390)).toBeNull();
    expect(settleSlide(-200, 0.6, 390)).toBeNull();
    expect(settleSlide(0, 0, 390)).toBeNull();
  });

  it("gives a little at an end and no more", () => {
    expect(give(40)).toBeGreaterThan(5);
    expect(give(1000)).toBeLessThanOrEqual(28);
    expect(give(-40)).toBe(-give(40));
  });
});

describe("the open ones in the address", () => {
  const six = [1, 2, 3, 4, 5, 6].map(id);
  it("names up to six on a phone, and the first three of them on a desktop", () => {
    const hash = `#/dashboards/${six.join("+")}`;
    expect(panesOf(placeOf(hash, true))).toEqual(six);
    expect(panesOf(placeOf(hash))).toEqual(six.slice(0, 3));
    expect(placeHash(dashboardsAt(six, maxOpen))).toBe(hash);
    expect(panesOf(placeOf(`${hash}+${id(7)}`, true))).toEqual(six);
  });

  it("gives Memories and the sky their own, with nothing after the name", () => {
    expect(placeOf("#/memories")).toEqual({ kind: "memories" });
    expect(placeOf("#/sky/")).toEqual({ kind: "sky" });
    expect(placeOf("#/sky/x")).toBeNull();
    expect(placeHash({ kind: "memories" })).toBe("#/memories");
    expect(placeHash({ kind: "sky" })).toBe("#/sky");
  });

  it("stands each open one on Home itself on a phone, and the rest as anywhere", () => {
    const two = dashboardsAt(six.slice(0, 2));
    expect(placeLayers(two, true)).toEqual([two]);
    expect(placeLayers({ kind: "sky" }, true)).toEqual([{ kind: "sky" }]);
    expect(placeLayers(two)).toHaveLength(3);
    const section = { kind: "settings", section: "home" } as const;
    expect(placeLayers(section, true)).toEqual([{ kind: "settings", section: null }, section]);
    expect([two, { kind: "sky" } as const, section, dashboardsAt([])].map(isOpenPlace)).toEqual([true, true, false, false]);
  });
});
