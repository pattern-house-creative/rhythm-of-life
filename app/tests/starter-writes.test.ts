import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { describe, expect, it } from "vitest";
import { cleanDashboard, type DashboardWrite } from "../src/dashboards";

// Each starter page's declared writes (engine/src/Cli/Starter/*.json), read by the app's own parser on a dashboard as the
// engine lists it: the parser drops a whole dashboard over one write it does not know, so a verb the engine takes and the
// app's lists miss fails here. Tests run from app/, beside engine/ and contracts/.
const read = (path: string) => JSON.parse(readFileSync(resolve(process.cwd(), "..", path), "utf8"));
const starters = ["agents.json", "tower.json", "projects.json", "groceries.json"];

describe("the starter pages' declared writes", () => {
  it.each(starters)("%s: the app reads every one of them", (name) => {
    const declared: DashboardWrite[] = read(`engine/src/Cli/Starter/${name}`).writes;
    expect(declared.length).toBeGreaterThan(0);
    const board = read("contracts/fixtures/app_dashboards.dashboard.example.json");
    board.dashboard.writes = declared;
    const dashboard = cleanDashboard(board);
    expect(dashboard, "the dashboard is read with these writes").not.toBeNull();
    const kept = (w: Pick<DashboardWrite, "name" | "kind" | "verb" | "log">) => `${w.name} ${w.kind} ${w.verb ?? w.log ?? ""}`;
    expect(dashboard!.writes.map(kept)).toEqual(declared.map(kept));
  });
});
