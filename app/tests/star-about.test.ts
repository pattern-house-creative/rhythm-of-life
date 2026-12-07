import { afterEach, expect, it, vi } from "vitest";
import { starAbout } from "../src/starAbout";
import * as timeLabel from "../src/timeLabel";

// The one sentence a phone's sheet says about a star.
const now = Date.parse("2026-12-06T15:00:00Z");
afterEach(() => vi.restoreAllMocks());

it("says the kind, how many it is connected to and when it last changed", () => {
  expect(starAbout("Project", 6, "2026-11-29", now)).toBe(
    "A project with 6 connections. Last changed Nov 29.",
  );
  expect(starAbout("Memory", 1, "2026-11-29", now)).toContain(
    "with 1 connection.",
  );
  expect(starAbout("Note", 0, "2026-11-29", now)).toContain(
    "A note with no connections yet.",
  );
  expect(starAbout("Readings", 2, null, now)).toBe(
    "Readings with 2 connections.",
  );
  expect(starAbout("insight", 2, null, now)).toBe(
    "An insight with 2 connections.",
  );
});

it("says today and yesterday, and no day it does not know", () => {
  vi.spyOn(timeLabel, "viewerZone").mockReturnValue("UTC");
  expect(starAbout("File", 2, "2026-12-06T08:00:00Z", now)).toMatch(
    /Last changed today\.$/,
  );
  expect(starAbout("File", 2, "2026-12-05T08:00:00Z", now)).toMatch(
    /Last changed yesterday\.$/,
  );
  for (const at of [null, undefined, "", "not a day"])
    expect(starAbout("File", 2, at, now)).toBe("A file with 2 connections.");
});
