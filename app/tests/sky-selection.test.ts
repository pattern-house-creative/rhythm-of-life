import { describe, expect, it } from "vitest";
import { record, relation } from "./synthetic";
import {
  ambientWindow,
  graphWindow,
  rankNodes,
  skyLimit,
  viewLimit,
  withoutWork,
} from "../src/graphView";
import {
  containGraph,
  createGraph,
  graphLabelPriorities,
  insideSky,
  namedAtRest,
  namedInShortSky,
} from "../src/graph";
import { dashboardStarId, withDashboards } from "../src/dashboards";
import { readPinned } from "../src/useKnowledge";
import { mergePage } from "../src/knowledge";
import { emptyGraph } from "../src/liveGraph";
import { createDemoDashboards } from "../src/demoDashboards";
import type { DashboardSummary } from "../src/dashboards";
import type { GraphEdge, GraphNode, GraphPage } from "../src/knowledge";

// Which stars the web sky draws and names, from the page the engine serves (docs/dev/sky-selection.md). The engine's
// overview is already bounded (engine/tests/Knowledge.Tests/SkySelectionTests.cs); these facts follow one fictional
// household's page through the app's own steps, as useKnowledge.ts, App.tsx and Constellation.tsx take them: a pinned
// star the page lacks is read by id (readPinned), dashboards join beside their stars or on their own (withDashboards),
// the ambient window takes at most `viewLimit` served stars and gives dashboards places of their own (ambientWindow),
// work items may be left out (withoutWork), every drawn star is kept inside the sky (containGraph), and only some are
// named at rest (namedAtRest; collisions decide the rest). The facts under "the app keeps its promises" are rule P3.

const at = (daysAgo: number) =>
  new Date(Date.UTC(2026, 10, 20) - daysAgo * 86_400_000).toISOString();
function star(
  id: string,
  type: GraphNode["type"],
  daysAgo = 10,
  provider: Parameters<typeof record>[1] = "rhythm",
): GraphNode {
  const n = record(id, provider);
  n.type = type;
  n.title = `Fictional ${type} ${id}`;
  n.resource.sourceModifiedAt = at(daysAgo);
  n.groups = [
    {
      id: `cluster-${Number(id.replace(/\D/g, "")) % 6}`,
      label: "Fictional cluster",
    },
  ];
  return n;
}
const workItem = (n: GraphNode) =>
  ({
    ...n,
    work: { type: "task", state: "active", priority: null },
  }) as GraphNode;

// The page as the engine serves it: 300 stars (its own bound), linked in chains, with two projects, a pinned memory,
// an active work item and a document a memory cites. Off the page, as on a dense install: Alex's glucose data star,
// a second pinned star and a project with no members on the map.
function household() {
  const memories = Array.from({ length: 292 }, (_, i) =>
    star(`m${i}`, "memory", (i * 7) % 60),
  );
  const projects = [star("p1", "project", 3), star("p2", "project", 40)];
  const cited = star("d1", "document", 20, "drive");
  const work = workItem(star("w1", "memory", 1));
  const loose = Array.from({ length: 4 }, (_, i) => star(`r${i}`, "record", 2));
  const nodes = [...memories, ...projects, cited, work, ...loose];
  const edges: GraphEdge[] = [];
  for (let i = 1; i < memories.length; i++)
    edges.push(relation(memories[i], memories[Math.floor(i / 3)]));
  edges.push(
    relation(memories[5], projects[0]),
    relation(memories[6], projects[1]),
  );
  edges.push(relation(memories[7], cited), relation(work, projects[0]));
  const page: GraphPage = {
    nodes,
    edges,
    nextCursor: null,
    completeness: "partial",
    issues: [],
  };
  const offMap = {
    glucose: star("g1", "record", 0),
    pinnedElsewhere: star("m999", "memory", 90),
    emptyProject: star("p9", "project", 1),
  };
  return { page, memories, projects, cited, work, loose, offMap };
}

// A dashboard as the engine lists it, reading the stars named (graph ids).
const template = createDemoDashboards().list()[0];
function board(id: string, title: string, stars: string[]): DashboardSummary {
  return {
    ...template,
    id,
    title,
    stars: stars.map((graphId) => ({ graphId, title: "Fictional star" })),
    projects: undefined,
  };
}
const glucoseBoard = (glucose: string) =>
  board("00000000-0000-4000-8000-000000000001", "Glucose today", [glucose]);
const projectBoard = (project: string) =>
  board("00000000-0000-4000-8000-000000000002", "Garden plan board", [project]);

// What the household's engine answers for a star read by id (a neighbours read): the off-map star asked for, alone.
const byId = new Map(
  Object.values(household().offMap).map((n) => [n.id, n] as const),
);
const engine = {
  retrieve: async (_operation: string, id: string) => ({
    ...emptyGraph(),
    nodes: byId.has(id) ? [byId.get(id)!] : [],
    cursors: {},
  }),
};

// The app's own steps, in its order (useKnowledge.ts readPinned; App.tsx skyPage and overview; Constellation.tsx
// withoutWork).
async function drawn(
  served: GraphPage,
  dashboards: DashboardSummary[],
  pins: string[] = [],
  work = true,
) {
  const pinned = await readPinned(engine, served, pins);
  const page = pinned ? mergePage(served, pinned) : served;
  const sky = withDashboards(page, dashboards, false);
  const window = ambientWindow(sky, pins);
  return {
    sky,
    ...withoutWork(window.nodes, window.edges, work, new Set(pins)),
  };
}
const ids = (nodes: { id: string }[]) => new Set(nodes.map((n) => n.id));

describe("today's rules", () => {
  it("draws every star the engine served while no dashboard joins", async () => {
    const { page } = household();
    const { nodes } = await drawn(page, []);
    expect(nodes).toHaveLength(viewLimit);
    expect(ids(nodes)).toEqual(ids(page.nodes));
  });

  it("ranks projects, then memories, then what a memory cites, then other records, Drive files last; a pin goes first", () => {
    // Five stars with one link each, all of one age, so only their role orders them (graphView.ts rankNodes).
    const hub = star("h0", "theme", 5);
    const five = [
      star("x1", "record", 5, "drive"),
      star("x2", "record", 5),
      star("x3", "document", 5),
      star("x4", "memory", 5),
      star("x5", "project", 5),
    ];
    const edges = five.map((n) => ({
      ...relation(n, hub),
      verification: "suggested" as const,
    }));
    // One verified citation from a memory: the document it cites ranks above plain records.
    edges.push(relation(five[3], five[2]));
    const order = rankNodes(five, edges).map((n) => n.title);
    expect(order).toEqual([
      "Fictional project x5",
      "Fictional memory x4",
      "Fictional document x3",
      "Fictional record x2",
      "Fictional record x1",
    ]);
    expect(rankNodes(five, edges, [five[0].id])[0].id).toBe(five[0].id);
  });

  it("draws a dashboard beside a star it reads on the map, linked to it", async () => {
    const { page, projects } = household();
    const garden = projectBoard(projects[0].id);
    const { nodes, edges } = await drawn(page, [garden]);
    expect(ids(nodes).has(dashboardStarId(garden.id))).toBe(true);
    expect(
      edges.some(
        (e) =>
          e.source === dashboardStarId(garden.id) &&
          e.target === projects[0].id,
      ),
    ).toBe(true);
  });

  it("draws a pinned star the engine served first, and reads none by id", async () => {
    const { page, memories } = household();
    let asked = 0;
    const counting = {
      retrieve: async () => {
        asked++;
        return engine.retrieve("neighbors", "");
      },
    };
    const pins = [memories[250].id];
    expect(await readPinned(counting, page, pins)).toBeNull();
    expect(asked).toBe(0);
    const { nodes } = await drawn(page, [], pins);
    expect(nodes[0].id).toBe(memories[250].id);
  });

  it("with work items off, leaves work off the sky unless it is pinned or selected", async () => {
    const { page, work } = household();
    expect(ids((await drawn(page, [], [], false)).nodes).has(work.id)).toBe(
      false,
    );
    expect(
      ids((await drawn(page, [], [work.id], false)).nodes).has(work.id),
    ).toBe(true);
    expect(ids((await drawn(page, [], [], true)).nodes).has(work.id)).toBe(
      true,
    );
  });

  it("keeps every drawn star inside the sky at rest, so a drawn star is never off-screen before a pan or zoom", async () => {
    const { page } = household();
    const { nodes, edges } = await drawn(page, []);
    const graph = createGraph(nodes, edges, 820);
    graph.simulation.tick(80);
    graph.simulation.stop();
    containGraph(graph.points, 820);
    for (const p of graph.points) {
      const inside = insideSky(p.x, p.y, 820);
      expect(Math.abs(inside.x - p.x) + Math.abs(inside.y - p.y)).toBeLessThan(
        1e-6,
      );
    }
  });

  it("names landmarks, dashboards, pinned stars and memory hubs at rest; a plain record or memory waits for a tap", () => {
    const { page, loose } = household();
    const priorities = graphLabelPriorities(page.nodes, page.edges);
    const plain = { memory: false, loose: true };
    // A phone's sky is quiet: cluster hubs are not named at rest there.
    expect(namedAtRest(plain, true)).toBe(false);
    expect(
      namedAtRest({ ...plain, priority: priorities.get(loose[0].id) }, false),
    ).toBe(false);
    expect(namedAtRest({ memory: true, priority: "primary" }, true)).toBe(
      false,
    );
    expect(namedAtRest({ memory: true, priority: "primary" }, false)).toBe(
      true,
    );
    for (const landmark of [
      { theme: true },
      { folder: true },
      { dashboard: true },
      { pinned: true },
      { memoryHub: true },
    ])
      expect(namedAtRest(landmark, true)).toBe(true);
    // A short sky (a card or a strip) names only landmarks, pins, the selection and the star under the pointer.
    expect(namedInShortSky({ dashboard: true })).toBe(false);
    expect(namedInShortSky({ folder: true })).toBe(true);
  });
});

describe("the app keeps its promises (P3)", () => {
  it("P3: a pinned star is always drawn, read by id when the overview left it out", async () => {
    const { page, offMap } = household();
    const { nodes } = await drawn(page, [], [offMap.pinnedElsewhere.id]);
    expect(ids(nodes).has(offMap.pinnedElsewhere.id)).toBe(true);
    // Drawn first, as a pin is.
    expect(nodes[0].id).toBe(offMap.pinnedElsewhere.id);
    // A pin the engine doesn't serve (no such star) is asked for, found to be nothing, and draws nothing.
    const none = await drawn(page, [], ["rhythm:fictional:no-such-star"]);
    expect(ids(none.nodes)).toEqual(ids(page.nodes));
  });

  it("P3: a pinned dashboard is drawn as every dashboard is, and never read from the map", async () => {
    const { page, offMap } = household();
    const glucose = glucoseBoard(offMap.glucose.id);
    let asked = 0;
    const counting = {
      retrieve: async () => {
        asked++;
        return engine.retrieve("neighbors", "");
      },
    };
    const pin = dashboardStarId(glucose.id);
    expect(await readPinned(counting, page, [pin])).toBeNull();
    expect(asked).toBe(0);
    const { nodes } = await drawn(page, [glucose], [pin]);
    expect(nodes[0].id).toBe(pin);
  });

  it("P3: a dashboard is drawn though its stars are off the map", async () => {
    const { page, offMap } = household();
    const glucose = glucoseBoard(offMap.glucose.id);
    const { nodes, edges } = await drawn(page, [glucose]);
    expect(ids(nodes).has(dashboardStarId(glucose.id))).toBe(true);
    // On its own: no star it reads is drawn, so no link is made up for it.
    expect(ids(nodes).has(offMap.glucose.id)).toBe(false);
    expect(edges.some((e) => e.source === dashboardStarId(glucose.id))).toBe(
      false,
    );
    // It still waits for the map, so it never shows alone while the sky loads.
    expect(
      withDashboards({ ...page, nodes: [], edges: [] }, [glucose], false).nodes,
    ).toHaveLength(0);
  });

  it("P3: a dashboard star never pushes a served star off", async () => {
    const { page, projects } = household();
    const boards = [0, 1, 2].map((i) =>
      board(`00000000-0000-4000-8000-00000000002${i}`, `Board ${i}`, [
        projects[0].id,
      ]),
    );
    const { nodes, sky } = await drawn(page, boards);
    expect(page.nodes.every((n) => ids(nodes).has(n.id))).toBe(true);
    expect(nodes).toHaveLength(viewLimit + 3);
    // The explorer's own window (Explorer.tsx) holds the same: every served star and the three dashboards.
    const explorer = graphWindow(sky, skyLimit(sky));
    expect(page.nodes.every((n) => ids(explorer.nodes).has(n.id))).toBe(true);
    expect(explorer.nodes).toHaveLength(viewLimit + 3);
  });
});
