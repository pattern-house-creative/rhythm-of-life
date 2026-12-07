import { readFile } from "node:fs/promises";
import { describe, expect, it } from "vitest";
import { launcherPlaces, launcherTarget } from "../src/launcherNavigation";

describe("native launcher navigation", () => {
  it("reserves the built-in glucose view without accepting arbitrary built-ins", () => {
    expect(launcherTarget("#rhythm-launcher=builtin:glucose")).toEqual({
      kind: "builtin",
      id: "glucose",
    });
    expect(launcherTarget("#rhythm-launcher=builtin:other")).toBeNull();
    expect(launcherTarget("#rhythm-launcher=dashboard:glucose")).toEqual({
      kind: "dashboard",
      id: "glucose",
    });
  });
  it("decodes a star exactly once without treating its ID as a URL", () => {
    expect(launcherTarget("#rhythm-launcher=star:drive%3Aa%2Fb%23c")).toEqual({
      kind: "star",
      id: "drive:a/b#c",
    });
  });
  it("opens dashboards without a layout mutation instruction", () => {
    expect(launcherTarget("#rhythm-launcher=dashboard:abc")).toEqual({
      kind: "dashboard",
      id: "abc",
    });
    expect(launcherTarget("#rhythm-launcher=layout:abc")).toBeNull();
  });
  it("opens the app's own places by name, and only those the companion file says", async () => {
    for (const id of ["memories", "sky", "search"])
      expect(launcherTarget(`#rhythm-launcher=place:${id}`)).toEqual({ kind: "place", id });
    // A mark after the id leaves the place it names.
    expect(launcherTarget("#rhythm-launcher=place:memories&return=1")).toEqual({ kind: "place", id: "memories" });
    expect(launcherTarget("#rhythm-launcher=builtin:glucose&return=1")).toEqual({ kind: "builtin", id: "glucose" });
    for (const id of ["settings", "", "memories/x", "Memories", "sky%20"])
      expect(launcherTarget(`#rhythm-launcher=place:${id}`)).toBeNull();
    const said = JSON.parse(await readFile("public/launcher-companion.json", "utf8"));
    expect(said.places).toEqual([...launcherPlaces]);
  });
  it("rejects malformed, oversized, empty and control-character targets", () => {
    for (const hash of [
      "",
      "#rhythm-launcher=star:",
      "#rhythm-launcher=star:%ZZ",
      "#rhythm-launcher=star:%00x",
      "#rhythm-launcher=star:" + "a".repeat(1001),
    ]) {
      expect(launcherTarget(hash)).toBeNull();
    }
  });
});
