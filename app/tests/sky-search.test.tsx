import { act, render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { expect, it, vi } from "vitest";
import Explorer from "../src/Explorer";
import { dashboardStar, dashboardStarId, withDashboards } from "../src/dashboards";
import type { DashboardSummary } from "../src/dashboards";
import { createDemoDashboards } from "../src/demoDashboards";
import { viewLimit } from "../src/graphView";
import { emptyGraph } from "../src/liveGraph";
import type { GraphSession } from "../src/liveGraph";
import { mergePage } from "../src/knowledge";
import type { GraphNode, GraphPage } from "../src/knowledge";
import type { KnowledgeController } from "../src/useKnowledge";
import { record, relation } from "./synthetic";

// The sky's search finds every star a person can read, not only the ones the sky holds:
// the sky holds the engine's bounded overview and what was opened since, so a search
// also asks the engine's own a moment after the words stop changing, and lists what the sky does
// not hold apart, with every saved dashboard the sky does not show. Nothing is drawn until one is
// opened; opening one brings it onto the sky (a dashboard into the reader) and keeps it there
// until Home, and the sky's own filters stay as they were. Fictional data only.
const real = (n: GraphNode, title: string) => {
  n.provenance.demo = false;
  n.title = title;
  n.overview = "";
  n.groups = [];
  return n;
};
const memory = (id: string, title: string) =>
  real(record(`6d3c2a10-0000-4000-8000-${id}`, "memory", "memory"), title);
const work = (id: string, title: string, type: "task" | "bug") => {
  const n = memory(id, title);
  n.work = { type, state: "ready", priority: null };
  return n;
};
// On the sky: a memory, a work item ("Work items on the sky" off hides it) and one that
// matches nothing.
const hedge = memory("0000000a0001", "DEMO Wren hedge plan");
const fence = work("0000000a0002", "DEMO Wren fence repair", "task");
const kettle = memory("0000000a0003", "DEMO Kettle descaling");
// Off the sky (past the overview): a memory, a project, a work item, and one the reader may not
// read, which the engine's answer must never carry onto the screen.
const pond = memory("0000000b0001", "DEMO Wren pond");
const orchard = real(
  record("6d3c2a10-0000-4000-8000-0000000b0002", "memory", "project"),
  "DEMO Wren orchard",
);
orchard.type = "project";
const gate = work("0000000b0003", "DEMO Wren gate latch", "bug");
const restricted = memory("0000000b0004", "DEMO Wren locked note");
restricted.resource.access = { ...restricted.resource.access, canRead: false };
const sky: GraphPage = {
  ...emptyGraph(),
  nodes: [hedge, fence, kettle],
  edges: [relation(hedge, fence)],
};
const [demoBoard] = createDemoDashboards().list();
const board = (
  id: string,
  title: string,
  more: Partial<DashboardSummary>,
): DashboardSummary => ({
  ...demoBoard,
  id,
  title,
  description: "",
  note: "",
  corners: [],
  ...more,
});
// Names a star that isn't on the sky: the sky draws it on its own all the same (withDashboards,
// docs/dev/sky-selection.md P3), and shows it nowhere only while the sky has no stars yet.
const watering = board(
  "6d3c2a10-0000-4000-8000-0000000d0021",
  "DEMO Wren watering",
  {
    stars: [{ graphId: pond.id, title: pond.title }],
  },
);
const kettleBoard = board(
  "6d3c2a10-0000-4000-8000-0000000d0022",
  "DEMO Kettle board",
  {
    stars: [{ graphId: pond.id, title: pond.title }],
  },
);
const boards = [watering, kettleBoard];
// What the engine's search answers (app_graph search over every star the reader is served):
// the sky's own match too, and the one the reader may not read, which the app leaves out.
const answer = (
  nodes: GraphNode[],
  cursors: Record<string, string | null> = { rhythm: null },
) => ({ ...emptyGraph(), nodes, completeness: "complete" as const, cursors });
const engineSearch = (words: string) =>
  answer(
    [hedge, pond, orchard, gate, restricted].filter((n) =>
      n.title.toLowerCase().includes(words.toLowerCase()),
    ),
  );
type Retrieve = GraphSession["retrieve"];
// The engine's search the explorer shown now asks.
let asked: ReturnType<typeof vi.fn<Retrieve>>;

// The explorer as the app holds it (App.tsx): its sky the engine's page with the dashboards beside
// it, a star or a dashboard a search opened kept on it until Home, and the "Work items on the
// sky" switch as Sources & settings sets it.
function show({
  retrieve = vi.fn<Retrieve>(async (_operation, words) => engineSearch(words)),
  dashboards = boards,
  workItems = true,
  keepBoards = true,
  page = sky,
}: {
  retrieve?: ReturnType<typeof vi.fn<Retrieve>>;
  dashboards?: DashboardSummary[];
  workItems?: boolean;
  keepBoards?: boolean;
  page?: GraphPage;
} = {}) {
  const accept = vi.fn();
  const keepStar = vi.fn();
  const keepDashboard = vi.fn();
  const session: GraphSession = {
    initial: page,
    refresh: vi.fn(async () => page),
    retrieve,
  };
  function App({ epoch }: { epoch: number }) {
    const [map, setMap] = useState(page);
    const [selected, setSelected] = useState<string | null>(null);
    const [kept, setKept] = useState<string | null>(null);
    const knowledge: KnowledgeController = {
      page: withDashboards(map, dashboards, false, kept),
      accept: (next, keep) => {
        accept(next, keep);
        setMap((m) => mergePage(m, next));
      },
      pins: [],
      togglePin: vi.fn(),
      busy: false,
      error: null,
      refresh: vi.fn(async () => {}),
      discoverMore: vi.fn(async () => {}),
      lastRefresh: null,
      epoch,
      session,
    };
    return (
      <Explorer
        knowledge={knowledge}
        selected={selected}
        onSelect={setSelected}
        close={vi.fn()}
        paused
        state="ready"
        workItems={workItems}
        dashboards={dashboards}
        keepStar={keepStar}
        keepDashboard={
          keepBoards
            ? (id) => {
                keepDashboard(id);
                setKept(id);
              }
            : undefined
        }
      />
    );
  }
  asked = retrieve;
  const view = render(<App epoch={0} />);
  return {
    ...view,
    retrieve,
    accept,
    keepStar,
    keepDashboard,
    refresh: (epoch: number) => view.rerender(<App epoch={epoch} />),
  };
}
const panel = () =>
  screen.getByRole("complementary", { name: "Selected knowledge details" });
const titles = (name: string) =>
  within(within(panel()).getByRole("list", { name }))
    .getAllByRole("listitem")
    .map((li) => li.querySelector(".row-title")!.textContent);
// What is listed off the sky once the engine has answered the words shown.
const beyond = async () => {
  await vi.waitFor(() => {
    expect(searches(asked).length).toBeGreaterThan(0);
    const section = within(panel()).getByRole("region", {
      name: "Not on the sky now",
    });
    expect(section).not.toHaveAttribute("aria-busy");
    expect(section).not.toHaveTextContent("Looking through");
  });
  await act(async () => {});
  return within(
    within(panel()).getByRole("list", { name: "Not on the sky now" }),
  )
    .getAllByRole("listitem")
    .map((li) => [
      li.querySelector(".row-title")!.textContent,
      li.querySelector(".row-relation")!.textContent,
    ]);
};
const drawn = (container: HTMLElement) =>
  [...container.querySelectorAll("g.graph-node")]
    .map((g) => g.getAttribute("data-id")!)
    .sort();
const searches = (retrieve: ReturnType<typeof vi.fn<Retrieve>>) =>
  retrieve.mock.calls.filter(([operation]) => operation === "search");
async function type(text: string, paste = false) {
  const user = userEvent.setup();
  const box = screen.getByRole("textbox", { name: "Search knowledge" });
  if (paste) {
    await user.click(box);
    await user.paste(text);
  } else await user.type(box, text);
  return user;
}

it("finds what the sky doesn't hold, apart from its own matches", async () => {
  const { retrieve, container, accept } = show();
  const before = drawn(container);
  await type("wren");
  // The sky's own matches at once, as before: a dashboard whose star is off the map among them,
  // since the sky draws it on its own (P3).
  expect(titles("Matching items")).toEqual([
    "DEMO Wren hedge plan",
    "DEMO Wren fence repair",
    "DEMO Wren watering",
  ]);
  // Then everything else the reader can read that matches: the engine's, one search for the
  // words once they stopped changing. Never the sky's own match twice, the one the reader may
  // not read, or a dashboard that doesn't match.
  expect(await beyond()).toEqual([
    ["DEMO Wren pond", "Memory"],
    ["DEMO Wren orchard", "Project"],
    ["DEMO Wren gate latch", "Work item"],
  ]);
  expect(searches(retrieve)).toEqual([
    ["search", "wren", undefined, expect.any(AbortSignal)],
  ]);
  expect(panel()).not.toHaveTextContent("DEMO Wren locked note");
  expect(panel()).not.toHaveTextContent("DEMO Kettle board");
  expect(
    screen.getByText(/3 matches lit · 3 more not on the sky/),
  ).toBeInTheDocument();
  // Listed, never drawn: the sky holds what it held, and nothing joined it.
  expect(drawn(container)).toEqual(before);
  expect(accept).not.toHaveBeenCalled();
  // Cleared, the list goes and the sky is as it was.
  await userEvent
    .setup()
    .click(within(panel()).getByRole("button", { name: "Reset filters" }));
  expect(
    within(panel()).queryByRole("list", { name: "Not on the sky now" }),
  ).not.toBeInTheDocument();
  expect(drawn(container)).toEqual(before);
  expect(accept).not.toHaveBeenCalled();
});

it("says where the engine's overview left a star it found off the sky", async () => {
  // The engine's answer gives a star its overview leaves out its place in the overview's order
  // (docs/dev/sky-selection.md, P4); one with no place says only what it is.
  const ranked = { ...pond, place: { rank: 412, of: 699, holds: 300 } };
  const retrieve = vi.fn<Retrieve>(async () => answer([ranked, orchard]));
  show({ retrieve, dashboards: [] });
  await type("wren");
  expect(await beyond()).toEqual([
    ["DEMO Wren pond", "Memory · ranked 412 of 699"],
    ["DEMO Wren orchard", "Project"],
  ]);
  const row = within(panel()).getByRole("button", { name: /DEMO Wren pond/ });
  expect(row.querySelector(".row-relation")).toHaveAttribute(
    "title",
    "Ranked 412 of 699 readable stars; the sky shows 300.",
  );
});

it("lists a name it was given first, as the engine's search does", async () => {
  const notes = memory("0000000c0001", "DEMO notes on the latch");
  notes.overview = "What the DEMO Wren gate needs before winter.";
  const exact = memory("0000000c0002", "DEMO Wren gate");
  const retrieve = vi.fn<Retrieve>(async () => answer([notes, gate, exact]));
  show({ retrieve, dashboards: [] });
  await type("DEMO Wren gate");
  expect((await beyond()).map(([title]) => title)).toEqual([
    "DEMO Wren gate",
    "DEMO Wren gate latch",
    "DEMO notes on the latch",
  ]);
});

it("keeps the search's own source and type filters on what it finds off the sky", async () => {
  const file = real(record("fictional-wren-plan", "drive"), "DEMO Wren scan");
  const retrieve = vi.fn<Retrieve>(async () => answer([file, orchard]));
  show({ retrieve });
  const user = await type("wren");
  await beyond();
  const sources = screen.getByRole("combobox", { name: "Filter by source" });
  await user.selectOptions(sources, "drive");
  expect((await beyond()).map(([title]) => title)).toEqual([file.title]);
  await user.selectOptions(sources, "all");
  await user.selectOptions(
    screen.getByRole("combobox", { name: "Filter by type" }),
    "project",
  );
  expect(await beyond()).toEqual([["DEMO Wren orchard", "Project"]]);
});

it("lists each dashboard once, on the sky, beside its stars or on its own", async () => {
  const visible = board(
    "6d3c2a10-0000-4000-8000-0000000d0023",
    "DEMO Wren nest",
    {
      stars: [{ graphId: hedge.id, title: hedge.title }],
    },
  );
  show({ dashboards: [visible, watering] });
  await type("wren");
  expect(titles("Matching items")).toContain(visible.title);
  expect(titles("Matching items")).toContain(watering.title);
  const hidden = (await beyond()).map(([title]) => title);
  expect(hidden).not.toContain(watering.title);
  expect(hidden).not.toContain(visible.title);
});

it("opens a star it found off the sky with its links, kept until Home, the sky's switches as they were", async () => {
  // Work items off the sky, as Sources & settings can set it: the sky's own work item stays
  // hidden, and the one a search found shows once it is chosen.
  const neighbours = answer([gate, orchard], {});
  neighbours.edges = [relation(gate, orchard)];
  const retrieve = vi.fn<Retrieve>(async (operation, words) =>
    operation === "neighbors" ? neighbours : engineSearch(words),
  );
  const { container, accept, keepStar } = show({ retrieve, workItems: false });
  const before = drawn(container);
  expect(before).not.toContain(fence.id);
  const user = await type("wren");
  await beyond();
  await user.click(
    within(panel()).getByRole("button", { name: /DEMO Wren gate latch/ }),
  );
  expect(retrieve).toHaveBeenCalledWith(
    "neighbors",
    gate.id,
    undefined,
    expect.any(AbortSignal),
  );
  expect(accept).toHaveBeenCalledWith(neighbours, [gate.id]);
  expect(keepStar).toHaveBeenCalledWith(gate.id);
  // Chosen, as a tap on the sky chooses one: its panel, with the search put away.
  expect(
    await within(panel()).findByRole("heading", {
      name: "DEMO Wren gate latch",
    }),
  ).toBeInTheDocument();
  expect(panel()).toHaveTextContent("Work item: bug, ready");
  // One more pass: what changed is the chosen star and the neighbour it brought, nothing else;
  // the sky's own work item is still hidden and the search left nothing behind.
  await act(async () => {});
  expect(drawn(container)).toEqual([...before, gate.id, orchard.id].sort());
  expect(drawn(container)).not.toContain(fence.id);
  expect(screen.getByRole("textbox", { name: "Search knowledge" })).toHaveValue(
    "",
  );
  expect(
    within(panel()).queryByRole("list", { name: "Not on the sky now" }),
  ).not.toBeInTheDocument();
  expect(searches(retrieve)).toHaveLength(1);
});

it("opens a catalog record before its first refresh and explains when it can be pinned", async () => {
  const catalogRecord = { ...pond, catalogOnly: true };
  show({ retrieve: vi.fn<Retrieve>(async () => answer([catalogRecord])) });
  const user = await type("pond");
  await beyond();
  await user.click(within(panel()).getByRole("button", { name: /DEMO Wren pond/ }));
  expect(await within(panel()).findByRole("heading", { name: pond.title })).toBeVisible();
  expect(within(panel()).queryByRole("button", { name: "Pin to overview" })).toBeNull();
  expect(panel()).toHaveTextContent("Pinning and screen placement need a mapped star");
});

it("keeps the search available to retry when opening a star fails", async () => {
  const retrieve = vi.fn<Retrieve>(async (operation, words) => {
    if (operation === "neighbors") throw new Error("DEMO: unreachable");
    return engineSearch(words);
  });
  const { accept, keepStar } = show({ retrieve });
  const user = await type("wren");
  await beyond();
  await user.click(
    within(panel()).getByRole("button", { name: /DEMO Wren pond/ }),
  );
  expect(
    await within(panel()).findByText(/couldn’t open this item/i),
  ).toBeVisible();
  expect(accept).not.toHaveBeenCalled();
  expect(keepStar).not.toHaveBeenCalled();
  expect(
    within(panel()).getByRole("button", { name: /DEMO Wren pond/ }),
  ).toBeEnabled();
});

it("drops a result when the engine no longer serves it on open", async () => {
  const retrieve = vi.fn<Retrieve>(async (operation, words) =>
    operation === "neighbors" ? answer([]) : engineSearch(words),
  );
  const { accept, keepStar } = show({ retrieve });
  const user = await type("wren");
  await beyond();
  await user.click(
    within(panel()).getByRole("button", { name: /DEMO Wren pond/ }),
  );
  expect(
    await within(panel()).findByText("This item is no longer available."),
  ).toBeVisible();
  expect(await beyond()).not.toContainEqual([pond.title, "Memory"]);
  expect(accept).not.toHaveBeenCalled();
  expect(keepStar).not.toHaveBeenCalled();
});

it("keeps results visible during refresh and replaces them with the new authorized page", async () => {
  const retrieve = vi.fn<Retrieve>(async () => answer([pond, orchard]));
  const { refresh } = show({ retrieve, dashboards: [] });
  await type("wren");
  expect(await beyond()).toHaveLength(2);
  let finish!: (page: ReturnType<typeof answer>) => void;
  retrieve.mockImplementationOnce(
    () =>
      new Promise((resolve) => {
        finish = resolve;
      }),
  );
  refresh(1);
  await vi.waitFor(() => expect(searches(retrieve)).toHaveLength(2));
  expect(
    within(panel()).getByRole("button", { name: /DEMO Wren pond/ }),
  ).toBeVisible();
  await act(async () => finish(answer([orchard])));
  expect(await beyond()).toEqual([[orchard.title, "Project"]]);
  retrieve.mockResolvedValue(answer([orchard]));
  refresh(2);
  await vi.waitFor(() => expect(searches(retrieve)).toHaveLength(3));
  expect(await beyond()).toEqual([[orchard.title, "Project"]]);
});

it("opens a dashboard the sky doesn't show yet in the reader, kept on the sky until Home", async () => {
  // A sky with no stars yet shows no dashboard (it never shows one alone while it loads).
  const { container, keepDashboard } = show({ page: { ...sky, nodes: [], edges: [] } });
  const user = await type("watering");
  expect(await beyond()).toEqual([["DEMO Wren watering", "Dashboard"]]);
  await user.click(
    within(panel()).getByRole("button", { name: /DEMO Wren watering/ }),
  );
  expect(keepDashboard).toHaveBeenCalledWith(watering.id);
  // On the sky now, chosen, and open in the reader beside its star.
  const star = dashboardStarId(watering.id);
  expect(drawn(container)).toContain(star);
  expect(
    screen.getByRole("region", { name: "Knowledge explorer" }),
  ).toHaveClass("dashboard-open");
});

it("lists no dashboard off the sky where it couldn't be opened", async () => {
  show({ keepBoards: false });
  await type("wren");
  expect((await beyond()).map(([title]) => title)).not.toContain(
    "DEMO Wren watering",
  );
});

it("opens a dashboard outside the recent list with a fresh catalog read", async () => {
  const old = { ...dashboardStar(watering), catalogOnly: true };
  const retrieve = vi.fn<Retrieve>(async () => answer([old]));
  const { container, keepDashboard } = show({ retrieve, dashboards: [] });
  const user = await type("watering");
  expect(await beyond()).toEqual([[watering.title, "Dashboard"]]);
  await user.click(within(panel()).getByRole("button", { name: /DEMO Wren watering/ }));
  expect(retrieve).toHaveBeenCalledWith("neighbors", old.id, undefined, expect.any(AbortSignal));
  expect(keepDashboard).toHaveBeenCalledWith(watering.id);
  expect(drawn(container)).toContain(old.id);
  expect(screen.getByRole("region", { name: "Knowledge explorer" })).toHaveClass("dashboard-open");
});

it("says when it couldn't search beyond the sky, and keeps the sky's matches", async () => {
  // What the app's server answers for a search the engine couldn't read: an empty page with its
  // issue (server/relationshipGraph.ts), never "nothing found".
  const retrieve = vi.fn<Retrieve>(async () => ({
    ...emptyGraph(),
    issues: [
      {
        provider: "rhythm",
        reason:
          "Knowledge map unavailable. Health sources refresh independently.",
      },
    ],
    cursors: {},
  }));
  show({ retrieve, dashboards: [] });
  await type("wren");
  expect(
    await within(panel()).findByText(
      "Rhythm couldn’t search beyond the sky right now. Loaded stars and saved dashboards are still searchable.",
    ),
  ).toBeInTheDocument();
  expect(titles("Matching items")).toEqual([
    "DEMO Wren hedge plan",
    "DEMO Wren fence repair",
  ]);
  expect(panel()).not.toHaveTextContent("Try another word");
});

it("says nothing matched only once the engine has answered", async () => {
  const retrieve = vi.fn<Retrieve>(async () => answer([]));
  show({ retrieve, dashboards: [] });
  await type("zz");
  await vi.waitFor(() => expect(searches(retrieve)).toHaveLength(1));
  expect(
    await within(panel()).findByRole("heading", {
      name: "No stars match your search",
    }),
  ).toBeInTheDocument();
  expect(panel()).toHaveTextContent("Try another word");
  expect(
    within(panel()).queryByRole("region", { name: "Not on the sky now" }),
  ).not.toBeInTheDocument();
});

it("reads the engine's next page only when asked", async () => {
  const retrieve = vi.fn<Retrieve>(async (_operation, _value, cursors) =>
    cursors?.rhythm === "o:300"
      ? answer([orchard])
      : answer([pond], { rhythm: "o:300" }),
  );
  show({ retrieve, dashboards: [] });
  const user = await type("wren");
  expect(await beyond()).toEqual([["DEMO Wren pond", "Memory"]]);
  await user.click(
    within(panel()).getByRole("button", { name: "Look for more" }),
  );
  await vi.waitFor(async () =>
    expect(await beyond()).toEqual([
      ["DEMO Wren pond", "Memory"],
      ["DEMO Wren orchard", "Project"],
    ]),
  );
  expect(searches(retrieve)).toEqual([
    ["search", "wren", undefined, expect.any(AbortSignal)],
    ["search", "wren", { rhythm: "o:300" }, expect.any(AbortSignal)],
  ]);
  expect(
    within(panel()).queryByRole("button", { name: "Look for more" }),
  ).not.toBeInTheDocument();
});

it("finds a one-character exact title after typing settles", async () => {
  const exact = memory("0000000c0003", "W");
  const retrieve = vi.fn<Retrieve>(async () => answer([exact]));
  show({ retrieve, dashboards: [] });
  await type("W");
  expect(await beyond()).toEqual([["W", "Memory"]]);
  expect(searches(retrieve)).toHaveLength(1);
});

it("offers the next page when every result on the first is already on the sky", async () => {
  const retrieve = vi.fn<Retrieve>(async (_operation, _value, cursors) =>
    cursors?.rhythm ? answer([orchard]) : answer([hedge], { rhythm: "o:1" }),
  );
  show({ retrieve, dashboards: [] });
  const user = await type("wren");
  await user.click(
    await within(panel()).findByRole("button", { name: "Look for more" }),
  );
  expect(await beyond()).toEqual([[orchard.title, "Project"]]);
  expect(searches(retrieve)).toHaveLength(2);
});

it("lights a loaded star past the sky's density limit, as it always did", async () => {
  // More stars than the sky draws, every one ranked above the one searched for (a file from
  // Drive, the oldest), so it is loaded but not drawn until a search lights it.
  const many = Array.from({ length: viewLimit + 10 }, (_, i) =>
    memory(`0000000e${String(i).padStart(4, "0")}`, `DEMO crowd note ${i}`),
  );
  const buried = real(
    record("fictional-buried-file", "drive"),
    "DEMO Wren map scan",
  );
  buried.type = "record";
  buried.resource.sourceModifiedAt = "2020-01-01T00:00:00Z";
  const page = { ...emptyGraph(), nodes: [...many, buried], edges: [] };
  const { container } = show({
    page,
    dashboards: [],
    retrieve: vi.fn<Retrieve>(async () => answer([buried])),
  });
  expect(drawn(container)).not.toContain(buried.id);
  await type("map scan", true);
  expect(titles("Matching items")).toEqual(["DEMO Wren map scan"]);
  expect(drawn(container)).toContain(buried.id);
  expect(
    container.querySelector(`g.graph-node[data-id="${CSS.escape(buried.id)}"]`),
  ).toHaveClass("related-node");
  // Held by the sky, so not listed again as off it.
  await vi.waitFor(() =>
    expect(
      within(panel()).queryByRole("region", { name: "Not on the sky now" }),
    ).not.toBeInTheDocument(),
  );
}, 30_000);
