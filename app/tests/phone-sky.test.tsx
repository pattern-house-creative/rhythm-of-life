import { useState } from "react";
import {
  act,
  fireEvent,
  render,
  screen,
  waitFor,
  within,
} from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import Explorer from "../src/Explorer";
import { createDemoDashboards } from "../src/demoDashboards";
import { maxUploadBytes } from "../src/documents";
import { catalogProvider, healthSubject } from "../src/instance";
import type { GraphEdge, GraphNode, GraphPage } from "../src/knowledge";
import { emptyGraph } from "../src/liveGraph";
import type { GraphSession } from "../src/liveGraph";
import type { ShowOnScreens } from "../src/ShowOn";
import type { KnowledgeController } from "../src/useKnowledge";
import { fakeEngine } from "./memoryFake";
import { fromView, openPart, openView } from "./phoneSky";
import { record, relation } from "./synthetic";

// The sky on an upright phone (phone navigation; docs/dev/design-system.md, "The sky on a phone"): search
// and View over the stars, one line under them, and everything else a tap away in the sheet that line
// belongs to. Every control the phone's sky had before is reached here by name. Fictional stars only.

// The two sizes usePhone asks about, changed as a keyboard or a turn of the phone would.
const size = { upright: true, narrow: true };
const asked = new Set<() => void>();
let standard: ((query: string) => MediaQueryList) | undefined;
function resize(next: Partial<typeof size>) {
  act(() => {
    Object.assign(size, next);
    asked.forEach((run) => run());
  });
}
beforeEach(() => {
  Object.assign(size, { upright: true, narrow: true });
  standard = vi.mocked(window.matchMedia).getMockImplementation();
  vi.mocked(window.matchMedia).mockImplementation(
    (query) =>
      ({
        get matches() {
          if (query.includes("min-height: 501px")) return size.upright;
          return query === "(max-width: 760px)" && size.narrow;
        },
        media: query,
        addEventListener: (_: string, run: () => void) => asked.add(run),
        removeEventListener: (_: string, run: () => void) => asked.delete(run),
      }) as unknown as MediaQueryList,
  );
});
afterEach(() => {
  asked.clear();
  vi.useRealTimers();
  if (standard) vi.mocked(window.matchMedia).mockImplementation(standard);
});

const real = (n: GraphNode, title: string, type = n.type) => {
  n.provenance.demo = false;
  return Object.assign(n, { title, type });
};
// A plan in Drive that a saved memory cites, what they hang from, a dashboard that reads the plan, a
// star apart from the others, and one suggestion.
function sky() {
  const plan = real(record("plan", "drive"), "Fictional plan", "document");
  plan.resource.canonicalUrl = "https://docs.google.com/document/d/plan/edit";
  plan.resource.access.canOpen = true;
  const memory = real(
    record("11111111-1111-4111-8111-111111111111", "memory", "memory"),
    "Fictional memory",
    "memory",
  );
  const topic = record("topic");
  Object.assign(topic, { title: "Fictional topic", type: "theme" });
  const walk = record("walk", "drive");
  walk.title = "Fictional walk";
  const apart = record("apart");
  apart.title = "Fictional star apart";
  const board = real(
    record(createDemoDashboards().list()[0].id, "rhythm", "dashboard"),
    "Fictional board",
    "dashboard",
  );
  const suggestion: GraphEdge = {
    ...relation(walk, memory),
    id: "suggested",
    type: "similar_to",
    verification: "suggested",
    relationship: "Both fictional records name a garden.",
  };
  const page: GraphPage = {
    ...emptyGraph(),
    nodes: [plan, memory, topic, walk, apart, board],
    edges: [
      relation(memory, plan),
      relation(memory, topic),
      relation(walk, topic),
      { ...relation(board, plan), type: "draws_on" },
      suggestion,
    ],
    discoveryCursors: { drive: "more" },
  };
  return { page, plan, memory, topic, walk, apart, board, suggestion };
}
const screens: ShowOnScreens = {
  list: vi.fn(async () => []),
  send: vi.fn<ShowOnScreens["send"]>(),
};
function show(
  page: GraphPage,
  {
    selected = null as string | null,
    session = {} as Partial<GraphSession>,
    ...more
  } = {} as Partial<Parameters<typeof Explorer>[0]> & {
    session?: Partial<GraphSession>;
  },
) {
  const close = vi.fn(),
    chosen = vi.fn();
  const knowledge: KnowledgeController = {
    page,
    accept: vi.fn(),
    pins: [],
    togglePin: vi.fn(),
    busy: false,
    error: null,
    refresh: vi.fn(async () => {}),
    discoverMore: vi.fn(async () => {}),
    lastRefresh: null,
    epoch: 0,
    session: {
      initial: page,
      refresh: vi.fn(async () => page),
      retrieve: vi.fn(async () => ({
        ...page,
        cursors: {},
        issues: [],
        completeness: "complete" as const,
      })),
      ...session,
    },
  };
  // App keeps the chosen star; a request is App's too.
  function Sky({ request }: Pick<Parameters<typeof Explorer>[0], "request">) {
    const [star, setStar] = useState(selected);
    return (
      <Explorer
        knowledge={knowledge}
        selected={star}
        onSelect={(id) => {
          chosen(id);
          setStar(id);
        }}
        close={close}
        paused
        state="ready"
        request={request}
        {...more}
      />
    );
  }
  const view = render(<Sky request={more.request} />);
  return { ...view, Sky, close, chosen, knowledge };
}
const explorer = () =>
  screen.getByRole("region", { name: "Knowledge explorer" });
const sheet = () =>
  screen.getByRole("complementary", { name: "Selected knowledge details" });
const at = () => explorer().dataset.sheet;
const line = () => document.querySelector(".sheet-title")!.textContent;
const button = (name: string | RegExp) => screen.getByRole("button", { name });
const press = async (name: string | RegExp) => userEvent.click(button(name));
const star = (n: GraphNode) =>
  document.querySelector(`.graph-node[data-id="${n.id}"]`)!;
const emptySky = () => fireEvent.click(document.querySelector(".graph-svg")!);

describe("at rest", () => {
  it("has search and View over the stars, one line under them, and nothing else on the sky", () => {
    const s = sky();
    show(s.page);
    expect(explorer()).toHaveClass("phone");
    const row = document.querySelector("header.explorer-dock")!;
    expect(
      [...row.querySelectorAll("button, input, select, a")].map(
        (e) => e.getAttribute("aria-label") ?? e.textContent,
      ),
    ).toEqual(["Search the sky", "View"]);
    expect(
      document.querySelector(".explorer-sky")!.querySelectorAll("button, a"),
    ).toHaveLength(0);
    expect(at()).toBe("low");
    expect(line()).toBe("Tap a star");
  });

  it("raises the line to the places to start, and empty sky folds them", async () => {
    const s = sky();
    const { close, knowledge } = show(s.page);
    await press("Raise details");
    expect(at()).toBe("peek");
    expect(line()).toBe("Start exploring");
    // Focus goes into what the handle raised.
    expect(
      screen.getByRole("heading", { name: "Find the thread" }),
    ).toHaveFocus();
    for (const [name, asks] of [
      ["Refresh sources", knowledge.refresh],
      ["Discover more", knowledge.discoverMore],
    ] as const) {
      await press(name);
      expect(asks).toHaveBeenCalledOnce();
    }
    expect(
      within(sheet()).getAllByRole("button", { name: "Fictional plan" })[0],
    ).toBeInTheDocument();
    await userEvent.click(screen.getByText("Browse all 6 items"));
    expect(
      within(screen.getByLabelText("Accessible knowledge list")).getByRole(
        "button",
        { name: /Fictional star apart/ },
      ),
    ).toBeInTheDocument();
    emptySky();
    expect(at()).toBe("low");
    expect(line()).toBe("Tap a star");
    expect(close).not.toHaveBeenCalled();
  });
});

describe("a star", () => {
  it("says what it is in one sentence, with Open, Connections and More", async () => {
    const s = sky();
    const { chosen } = show(s.page);
    fireEvent.click(star(s.memory));
    expect(chosen).toHaveBeenCalledWith(s.memory.id);
    expect(at()).toBe("peek");
    expect(
      screen.getByRole("heading", { name: "Fictional memory" }),
    ).toHaveFocus();
    expect(sheet()).toHaveTextContent(
      /A memory with \d+ connections\. Last changed Oct 18/,
    );
    expect(
      within(sheet())
        .getAllByRole("button")
        .map((b) => b.getAttribute("aria-label") ?? b.textContent),
    ).toEqual(["Raise details", "Open", "Connections", "More"]);
    emptySky();
    expect(chosen).toHaveBeenLastCalledWith(null);
    expect(at()).toBe("low");
    expect(line()).toBe("Tap a star");
  });

  it("unfolds its connections in place, with why each is there, and folds them again", async () => {
    const s = sky();
    show(s.page, { selected: s.memory.id });
    await press("Connections");
    expect(at()).toBe("half");
    const links = screen.getByRole("region", { name: "Connections" });
    expect(links).toHaveFocus();
    expect(
      within(links).getByRole("list", { name: "Connected items" }),
    ).toHaveTextContent("Fictional plan");
    await press(/^Include one step further/);
    expect(
      within(links).getByRole("list", { name: "One step further" }),
    ).toHaveTextContent("Fictional board");
    await press("Explore more connections");
    // A link explained, and back to where it was asked.
    await press(/^Why connected: Fictional plan/);
    expect(line()).toBe("Why connected");
    expect(at()).toBe("half");
    expect(
      screen.getByRole("heading", {
        name: /Fictional memory → Fictional plan/,
      }),
    ).toHaveFocus();
    expect(button(/View source record/)).toBeInTheDocument();
    await press("Back to connections");
    expect(button("Connections")).toHaveAttribute("aria-expanded", "true");
    expect(at()).toBe("half");
    await press("Connections");
    expect(at()).toBe("peek");
    expect(button("Connections")).toHaveFocus();
    expect(screen.queryByRole("region", { name: "Connections" })).toBeNull();
    // Another star starts folded.
    await press("Connections");
    await press("Fictional topic");
    expect(line()).toBe("Fictional topic");
    expect(at()).toBe("peek");
  });

  it("explains a line tapped on the sky in the sheet, also from under its one line", async () => {
    const s = sky();
    show(s.page, { selected: s.memory.id });
    const link = () =>
      fireEvent.click(
        button("Explain connection: Fictional memory to Fictional plan"),
      );
    act(() => void link());
    expect(line()).toBe("Why connected");
    expect(sheet()).toHaveTextContent("Direct source citation");
    await press("Back to connections");
    expect(line()).toBe("Fictional memory");
    act(() => void link());
    expect(at()).toBe("peek");
    for (const step of ["Raise details", "Raise details", "Lower details"])
      await press(step);
    expect(at()).toBe("low");
    act(() => void link());
    expect(at()).toBe("peek");
    expect(line()).toBe("Why connected");
  });

  it("holds its other actions behind More", async () => {
    const s = sky();
    const { knowledge, chosen } = show(s.page, {
      selected: s.plan.id,
      showOn: screens,
      session: { memories: fakeEngine({ memories: [] }).client },
    });
    await press("More");
    const more = screen.getByRole("region", { name: "More" });
    expect(more).toHaveFocus();
    expect(more).toHaveTextContent("Document · Google Drive");
    expect(more).toHaveTextContent("Synthetic source record");
    expect(
      within(more).getByRole("link", { name: /Open in Google Drive/ }),
    ).toHaveAttribute("href", s.plan.resource.canonicalUrl);
    expect(within(more).getByText("Source details")).toBeInTheDocument();
    expect(
      within(more).getByRole("button", { name: "Fictional board" }),
    ).toBeInTheDocument();
    await press("Show on…");
    expect(
      screen.getByRole("group", { name: "Show on another screen" }),
    ).toBeInTheDocument();
    await press("Pin to overview");
    expect(knowledge.togglePin).toHaveBeenCalledWith(s.plan.id);
    // A saved memory's own place in Memories.
    act(() => fireEvent.click(star(s.memory)));
    await openPart("More");
    expect(
      await screen.findByRole("button", { name: "Open in Memories" }),
    ).toBeInTheDocument();
    await press("Trace from here");
    expect(line()).toBe("Trace a connection");
    expect(screen.getByRole("combobox", { name: "Trace from" })).toHaveValue(
      s.memory.id,
    );
    await openView();
    await press("Focus");
    await openPart("More");
    await press("Clear focus");
    expect(chosen).toHaveBeenLastCalledWith(null);
    expect(line()).toBe("Tap a star");
  });

  it("opens its reader or its dashboard, and comes back to the star", async () => {
    const s = sky();
    show(s.page, { selected: s.walk.id });
    expect(button("Open")).toHaveAttribute("title", "Read sample source");
    await press("Open");
    const reader = screen.getByRole("region", { name: "Source reader" });
    expect(reader).toHaveTextContent("Fictional content");
    expect(sheet()).toHaveAttribute("inert");
    await userEvent.click(
      within(reader).getByRole("button", { name: "Close the reader" }),
    );
    expect(sheet()).not.toHaveAttribute("inert");
    expect(
      screen.getByRole("heading", { name: "Fictional walk" }),
    ).toHaveFocus();
    act(() => fireEvent.click(star(s.board)));
    expect(button("Open")).toHaveAttribute("title", "Open dashboard");
  });
});

describe("View", () => {
  it("holds the modes, the sky's own controls and, folded, the rest of the old dock", async () => {
    const s = sky();
    const { close } = show(s.page, {
      session: {
        memories: fakeEngine({ memories: [] }).client,
        uploads: vi.fn(async () => ({
          available: true,
          maxBytes: maxUploadBytes,
        })),
      },
    });
    await press("View");
    expect(line()).toBe("How to look");
    const view = screen.getByRole("group", { name: "How to look" });
    expect(view).toHaveFocus();
    expect(button("View")).toHaveAttribute("aria-expanded", "true");
    expect(
      within(screen.getByRole("group", { name: "Graph exploration mode" }))
        .getAllByRole("button")
        .map((b) => [b.textContent, b.getAttribute("aria-pressed")]),
    ).toEqual([
      ["Focus", "true"],
      ["Trace", "false"],
      ["Discover", "false"],
    ]);
    const controls = screen.getByRole("group", { name: "Zoom and names" });
    expect(
      within(controls)
        .getAllByRole("button")
        .map((b) => b.getAttribute("aria-label") ?? b.textContent),
    ).toEqual(["Zoom out", "Zoom in", "Fit the whole sky", "Names: show every star’s name"]);
    await press("Names: show every star’s name");
    expect(button("Names: show every star’s name")).toHaveAttribute("aria-pressed", "true");
    expect(
      screen.getByText("Filters and more").closest("details"),
    ).not.toHaveAttribute("open");
    await openView();
    for (const name of ["Add a document", "Memories"])
      expect(await within(view).findByRole("button", { name })).toBeEnabled();
    // A filter lights its stars under View, says how many, and leads to their list.
    await userEvent.selectOptions(
      screen.getByRole("combobox", { name: "Filter by type" }),
      "theme",
    );
    expect(
      screen.getByRole("combobox", { name: "Filter by source" }),
    ).toBeInTheDocument();
    expect(line()).toBe("How to look");
    await press("Show the list: 1 match");
    expect(screen.getByRole("heading", { name: "1 match" })).toHaveFocus();
    await press("Reset filters");
    expect(line()).toBe("Tap a star");
    expect(screen.getByRole("heading", { name: "Tap a star" })).toHaveFocus();
    // View again folds it and keeps the focus on its button; so do empty sky, Escape and the handle.
    for (const fold of [
      () => press("View"),
      async () => emptySky(),
      () => userEvent.keyboard("{Escape}"),
      () => press("Lower details"),
    ]) {
      await press("View");
      await fold();
      expect(screen.queryByRole("group", { name: "How to look" })).toBeNull();
      expect(button("View")).toHaveFocus();
      expect(close).not.toHaveBeenCalled();
    }
    await openView();
    await press("Back to Home");
    expect(close).toHaveBeenCalledOnce();
  });

  it("adds a document from there and says how it went over the sky", async () => {
    const s = sky();
    const upload = vi.fn(async () => ({
      ok: false as const,
      reason: "It could not be added: it is empty.",
    }));
    show(s.page, {
      session: {
        uploads: vi.fn(async () => ({
          available: true,
          maxBytes: maxUploadBytes,
          family: true,
        })),
        upload,
      } as Partial<GraphSession>,
    });
    await openView();
    const pick = vi.spyOn(HTMLInputElement.prototype, "click");
    await userEvent.click(
      await screen.findByRole("button", { name: "Add a document" }),
    );
    expect(pick).toHaveBeenCalledOnce();
    const file = new File(["DEMO rota"], "Rota.txt", { type: "text/plain" });
    fireEvent.change(
      document.querySelector<HTMLInputElement>('input[type="file"]')!,
      { target: { files: [file] } },
    );
    expect(screen.queryByRole("group", { name: "How to look" })).toBeNull();
    expect(
      await screen.findByText(/to your Private, or to the Household/),
    ).toBeInTheDocument();
    expect(button("Private")).toBeInTheDocument();
    await press("Household");
    expect(upload).toHaveBeenCalledWith(file, undefined, true);
    await press("Dismiss");
    pick.mockRestore();
  });
});

describe("search", () => {
  it("lists its matches in the sheet and lights them, and Enter goes to the list", async () => {
    const s = sky();
    const { container } = show(s.page);
    const field = screen.getByRole("textbox", { name: "Search the sky" });
    await userEvent.type(field, "walk");
    expect(line()).toBe("Search");
    expect(at()).toBe("peek");
    expect(field).toHaveFocus();
    expect(
      screen.getByRole("list", { name: "Matching items" }),
    ).toHaveTextContent("Fictional walk");
    expect(
      [...container.querySelectorAll(".graph-node.related-node")].map((g) =>
        g.getAttribute("data-id"),
      ),
    ).toEqual([s.walk.id]);
    expect(button("Search connected sources")).toBeInTheDocument();
    await userEvent.keyboard("{Enter}");
    expect(screen.getByRole("heading", { name: "1 match" })).toHaveFocus();
    await press("Clear search");
    expect(field).toHaveFocus();
    expect(line()).toBe("Tap a star");
    // Empty sky clears a search and leaves the sky open.
    await userEvent.type(field, "walk");
    emptySky();
    expect(field).toHaveValue("");
    expect(at()).toBe("low");
  });

  it("is the only search field, and is ready to type in when a search without words is asked for", () => {
    const s = sky();
    const { rerender, Sky } = show(s.page);
    expect(screen.getAllByRole("textbox")).toHaveLength(1);
    const field = screen.getByRole("textbox", { name: "Search the sky" });
    expect(field).not.toHaveFocus();
    rerender(<Sky request={{ nonce: 1, search: "" }} />);
    expect(field).toHaveFocus();
    (document.activeElement as HTMLElement).blur();
    rerender(<Sky request={{ nonce: 2, search: "" }} />);
    expect(field).toHaveFocus();
  });

  it("cancels the keyboard check when the sky closes after focus leaves", () => {
    vi.useFakeTimers();
    const { unmount } = show(sky().page);
    act(() => void vi.advanceTimersByTime(1000));
    fireEvent.focusOut(screen.getByRole("textbox", { name: "Search the sky" }));
    expect(vi.getTimerCount()).toBeGreaterThan(0);
    unmount();
    expect(vi.getTimerCount()).toBe(0);
  });

  it("stays a phone's while the keyboard makes the page too short for one", () => {
    vi.useFakeTimers();
    const s = sky();
    show(s.page);
    const field = screen.getByRole("textbox", { name: "Search the sky" });
    act(() => field.focus());
    resize({ upright: false });
    expect(explorer()).toHaveClass("phone");
    expect(field).toBeInTheDocument();
    expect(field).toHaveFocus();
    // The keyboard folds a moment after the field loses focus.
    act(() => field.blur());
    act(() => void vi.advanceTimersByTime(200));
    expect(explorer()).toHaveClass("phone");
    resize({ upright: true });
    act(() => void vi.advanceTimersByTime(1000));
    expect(explorer()).toHaveClass("phone");
    // A phone turned on its side has the wider layout.
    resize({ upright: false, narrow: false });
    expect(explorer()).not.toHaveClass("phone");
  });
});

describe("Trace", () => {
  it("goes from one star to another in the sheet, with its route, its links and its own messages", async () => {
    const s = sky();
    const { close } = show(s.page);
    await press("View");
    await press("Trace");
    expect(line()).toBe("Trace a connection");
    expect(
      screen.getByRole("heading", { name: "From one idea to another" }),
    ).toHaveFocus();
    const to = screen.getByRole("combobox", { name: "Trace to" });
    // A tapped star is where it starts.
    act(() => fireEvent.click(star(s.plan)));
    expect(screen.getByRole("combobox", { name: "Trace from" })).toHaveValue(
      s.plan.id,
    );
    expect(at()).toBe("peek");
    await userEvent.selectOptions(to, s.walk.id);
    // Both ends known, the sheet opens as far as the route.
    expect(at()).toBe("half");
    const route = screen.getByLabelText("Connection path");
    expect(route).toHaveTextContent("3 links · shortest loaded path");
    await userEvent.click(
      within(route).getAllByRole("button", { name: /Explain this link/ })[0],
    );
    expect(line()).toBe("Why connected");
    await press("Back to connections");
    expect(line()).toBe("Trace a connection");
    expect(at()).toBe("half");
    // Empty sky puts the sheet away and keeps the trace.
    emptySky();
    expect(at()).toBe("low");
    expect(line()).toBe("Trace a connection");
    await press("Raise details");
    expect(screen.getByRole("combobox", { name: "Trace to" })).toHaveValue(
      s.walk.id,
    );
    await userEvent.selectOptions(
      screen.getByRole("combobox", { name: "Trace to" }),
      s.apart.id,
    );
    expect(sheet()).toHaveTextContent("No verified path in the loaded graph.");
    // Choosing the mode it is in already only folds View.
    await press("View");
    expect(button("Trace")).toHaveAttribute("aria-pressed", "true");
    await press("Trace");
    expect(button("View")).toHaveFocus();
    expect(line()).toBe("Trace a connection");
    expect(close).not.toHaveBeenCalled();
  });
});

describe("Discover", () => {
  it("shows a suggestion's evidence, dismisses it and says when none is left", async () => {
    const s = sky();
    show(s.page);
    await press("View");
    await press("Discover");
    expect(line()).toBe("Discover");
    expect(
      screen.getByRole("heading", { name: "Worth a closer look" }),
    ).toHaveFocus();
    const card = screen.getByRole("article");
    expect(card).toHaveTextContent("Both fictional records name a garden.");
    await userEvent.click(
      within(card).getByRole("button", { name: /Inspect evidence/ }),
    );
    expect(line()).toBe("Why connected");
    expect(sheet()).toHaveTextContent("Direct source citation");
    await press("Back to connections");
    await press("Dismiss");
    expect(screen.queryByRole("article")).toBeNull();
    expect(sheet()).toHaveTextContent(
      "No suggestions left in the loaded graph.",
    );
    await press("View");
    await press("Focus");
    expect(line()).toBe("Tap a star");
  });
});

describe("the line's handle", () => {
  it("steps through the heights, unfolds a star's connections and folds them", async () => {
    const s = sky();
    const { close } = show(s.page, { selected: s.memory.id });
    const steps: (string | undefined)[] = [at()];
    for (const name of ["Raise details", "Raise details", "Lower details"]) {
      await press(name);
      steps.push(at());
    }
    expect(steps).toEqual(["peek", "half", "full", "low"]);
    // Down, the star is still chosen and still named.
    expect(line()).toBe("Fictional memory");
    await press("Raise details");
    expect(at()).toBe("peek");
    expect(button("Connections")).toHaveAttribute("aria-expanded", "false");
    await press("Raise details");
    expect(button("Connections")).toHaveAttribute("aria-expanded", "true");
    expect(close).not.toHaveBeenCalled();
  });

  it("never leaves the sky, however far it is pulled down", async () => {
    const s = sky();
    const { close } = show(s.page);
    const grip = document.querySelector(".sheet-grip")!;
    for (let i = 0; i < 2; i++) {
      fireEvent.pointerDown(grip, { pointerId: 1, clientY: 700 });
      fireEvent.pointerMove(window, { pointerId: 1, clientY: 1400 });
      fireEvent.pointerUp(window, { pointerId: 1, clientY: 1400 });
      await waitFor(() => expect(at()).toBe("low"));
    }
    expect(close).not.toHaveBeenCalled();
  });

  it("steps back one layer at a time by Escape, and only then is done", async () => {
    const s = sky();
    const { chosen } = show(s.page, { selected: s.memory.id });
    const user = userEvent.setup();
    await press("Connections");
    await user.keyboard("{Escape}");
    expect(button("Connections")).toHaveAttribute("aria-expanded", "false");
    expect(button("Connections")).toHaveFocus();
    await press("Connections");
    await press(/^Why connected: Fictional plan/);
    await user.keyboard("{Escape}");
    expect(line()).toBe("Fictional memory");
    await user.keyboard("{Escape}");
    expect(button("Connections")).toHaveAttribute("aria-expanded", "false");
    await user.keyboard("{Escape}");
    expect(chosen).toHaveBeenLastCalledWith(null);
    expect(at()).toBe("low");
    // Nothing is left to step back from: the key is App's, which goes Home.
    const left = vi.fn();
    window.addEventListener("keydown", left);
    await user.keyboard("{Escape}");
    window.removeEventListener("keydown", left);
    expect(left).toHaveBeenCalled();
  });
});

// The controls only some skies, stars or searches have.
describe("what some add", () => {
  // A hub with 60 stars round it and 60 round those, a chain of 60, and 60 suggestions.
  function longSky() {
    const ring = (name: string) =>
      Array.from({ length: 60 }, (_, i) => {
        const n = record(`${name}-${i}`);
        n.title = `Fictional ${name} ${i}`;
        return n;
      });
    const hub = record("hub");
    hub.title = "Fictional hub";
    const [near, far, chain] = ["near", "far", "chain"].map(ring);
    const page: GraphPage = {
      ...emptyGraph(),
      nodes: [hub, ...near, ...far, ...chain],
      edges: [
        ...near.map((n) => relation(n, hub)),
        ...far.map((n, i) => relation(n, near[i])),
        ...chain.slice(1).map((n, i) => relation(n, chain[i])),
        ...far.map((n, i) => ({
          ...relation(n, chain[i]),
          id: `maybe-${i}`,
          type: "similar_to",
          verification: "suggested" as const,
        })),
      ],
    };
    return { page, hub, chain };
  }
  type Long = ReturnType<typeof longSky>;
  const rows = (name: string) => () =>
    within(screen.getByRole("list", { name })).getAllByRole("listitem").length;
  const choose = (name: string, value: string) =>
    userEvent.selectOptions(screen.getByRole("combobox", { name }), value);
  it.each<[string, (s: Long) => Promise<unknown>, () => number, number]>([
    [
      "Show 50 more items",
      async () => {
        await press("Raise details");
        await userEvent.click(screen.getByText("Browse all 181 items"));
      },
      () =>
        screen
          .getByLabelText("Accessible knowledge list")
          .querySelectorAll("button").length,
      100,
    ],
    [
      "Show more connected items",
      async (s) => {
        act(() => void fireEvent.click(star(s.hub)));
        await openPart("Connections");
      },
      rows("Connected items"),
      60,
    ],
    [
      "Show more second-degree items",
      async (s) => {
        act(() => void fireEvent.click(star(s.hub)));
        await openPart("Connections");
        await press("Include one step further (60)");
      },
      rows("One step further"),
      60,
    ],
    [
      "Show 50 more matches",
      () =>
        userEvent.type(
          screen.getByRole("textbox", { name: "Search the sky" }),
          "near",
        ),
      rows("Matching items"),
      60,
    ],
    [
      "Show next path steps",
      async (s) => {
        await userEvent.click(await fromView("Trace"));
        await choose("Trace from", s.chain[0].id);
        await choose("Trace to", s.chain[59].id);
      },
      () =>
        within(screen.getByLabelText("Connection path")).getAllByRole(
          "button",
          { name: /^Fictional chain/ },
        ).length,
      60,
    ],
    [
      "Show more suggestions",
      async () => userEvent.click(await fromView("Discover")),
      () => screen.getAllByRole("article").length,
      60,
    ],
  ])(
    "%s",
    async (name, reach, count, after) => {
      const s = longSky();
      show(s.page);
      await reach(s);
      expect(count()).toBe(50);
      await press(name);
      expect(count()).toBe(after);
    },
    30_000,
  );

  it("Look for more and Show 50 more, for matches that are not on the sky", async () => {
    const s = sky();
    const found = Array.from({ length: 60 }, (_, i) =>
      real(record(`elsewhere-${i}`), `Fictional pond ${i}`),
    );
    const retrieve = vi.fn(async (_: string, __: string, at?: object) => ({
      ...emptyGraph(),
      nodes: at ? found : found.slice(0, 2),
      issues: [],
      completeness: "complete" as const,
      cursors: { rhythm: at ? null : "o:2" },
    }));
    show(s.page, { session: { retrieve } as Partial<GraphSession> });
    await userEvent.type(
      screen.getByRole("textbox", { name: "Search the sky" }),
      "pond",
    );
    const beyond = () =>
      within(screen.getByRole("list", { name: "Not on the sky now" }));
    await userEvent.click(
      await screen.findByRole("button", { name: "Look for more" }),
    );
    await userEvent.click(
      await screen.findByRole("button", { name: "Show 50 more" }),
    );
    expect(beyond().getAllByRole("listitem")).toHaveLength(60);
  });

  it("what a source left out, said where it was asked", async () => {
    const s = sky();
    s.page.completeness = "partial";
    const retrieve = vi.fn(async () => ({
      ...s.page,
      cursors: {},
      issues: [],
      completeness: "partial" as const,
    }));
    const { knowledge, rerender, Sky } = show(s.page, {
      session: { retrieve } as Partial<GraphSession>,
    });
    knowledge.lastRefresh = "2026-11-02T09:30:00.000Z";
    rerender(<Sky request={undefined} />);
    await press("Raise details");
    expect(sheet()).toHaveTextContent(/Checked .* · partial source coverage/);
    act(() => void fireEvent.click(star(s.memory)));
    await openPart("Connections");
    await press("Explore more connections");
    expect(
      await within(sheet()).findByText(/^Partial neighborhood;/),
    ).toBeInTheDocument();
    await userEvent.type(
      screen.getByRole("textbox", { name: "Search the sky" }),
      "walk",
    );
    await press("Search connected sources");
    expect(
      await within(sheet()).findByText(/^These are the first matches;/),
    ).toBeInTheDocument();
  });

  it("the sample's own buttons", async () => {
    const s = sky();
    const demo = { advance: vi.fn(), setUnavailable: vi.fn() };
    show(s.page, { session: { demo } as unknown as Partial<GraphSession> });
    await press("Raise details");
    await press("Add sample records");
    expect(demo.advance).toHaveBeenCalledOnce();
    act(() => void fireEvent.click(star(s.memory)));
    await openPart("Connections");
    await userEvent.click(
      screen.getByRole("checkbox", { name: "Simulate Drive unavailable" }),
    );
    expect(demo.setUnavailable).toHaveBeenCalledWith(true);
    await userEvent.type(
      screen.getByRole("textbox", { name: "Search the sky" }),
      "walk",
    );
    expect(button("Search sample sources")).toBeEnabled();
  });

  it("a folder's place at its source, a health star's panel and readings, and a document's saved copy", async () => {
    const s = sky();
    const folder = real(record("folder", "drive"), "Fictional folder", "theme");
    folder.resource.canonicalUrl =
      "https://drive.google.com/drive/folders/folder";
    folder.resource.access.canOpen = true;
    const glucose = real(record("glucose"), "Fictional glucose", "record");
    glucose.resource.identity = {
      provider: catalogProvider(),
      account: "data:csv",
      externalId: `${healthSubject()}:glucose`,
    };
    const copy = real(record("copy"), "Fictional saved copy", "document");
    copy.resource.representation = "archive";
    copy.resource.canonicalIdentity = s.plan.resource.identity;
    s.page.nodes.push(folder, glucose, copy);
    const onOpenPanel = vi.fn();
    show(s.page, { selected: folder.id, onOpenPanel });
    const open = screen.getByRole("link", { name: "Open" });
    expect(open).toHaveAttribute("href", folder.resource.canonicalUrl);
    expect(open).toHaveAttribute("title", "Open folder in Google Drive");
    act(() => void fireEvent.click(star(glucose)));
    expect(button("Open")).toHaveAttribute("title", "Open Glucose panel");
    await press("Open");
    expect(onOpenPanel).toHaveBeenCalledWith("glucose");
    await openPart("More");
    expect(button("Show readings")).toBeInTheDocument();
    act(() => void fireEvent.click(star(s.plan)));
    await openPart("More");
    await press(/^Saved copy ·/);
    expect(line()).toBe("Fictional saved copy");
    await openPart("More");
    expect(sheet()).toHaveTextContent("Archived copy");
  });

  it("a document that joined the sky after it was added, and Open for it", async () => {
    const s = sky();
    const added = real(
      record("household:upload:rota", "rhythm", "documents"),
      "Fictional rota",
      "document",
    );
    const { knowledge, rerender, Sky } = show(s.page, {
      session: {
        uploads: vi.fn(async () => ({
          available: true,
          maxBytes: maxUploadBytes,
        })),
        upload: vi.fn(async () => ({
          ok: true as const,
          document: {
            graphId: added.id,
            title: added.title,
            status: "created" as const,
            format: "text" as const,
            pages: 1,
            characters: 9,
          },
        })),
        text: vi.fn(async () => ({ text: "DEMO rota", modifiedAt: null })),
      } as Partial<GraphSession>,
    });
    await fromView("Add a document");
    fireEvent.change(
      document.querySelector<HTMLInputElement>('input[type="file"]')!,
      { target: { files: [new File(["DEMO rota"], "Rota.txt")] } },
    );
    await screen.findByText(/^Added Fictional rota\./);
    knowledge.page = { ...s.page, nodes: [...s.page.nodes, added] };
    rerender(<Sky request={{ nonce: 1 }} />);
    await userEvent.click(
      await screen.findByRole("button", { name: "Close the reader" }),
    );
    expect(line()).toBe("Fictional rota");
    const said = screen.getByText("Fictional rota is on the map.");
    await userEvent.click(
      within(said.closest("p")!).getByRole("button", { name: "Open" }),
    );
    expect(
      screen.getByRole("region", { name: "Source reader" }),
    ).toHaveTextContent("Fictional rota");
  });

  it("a project saved here opens, also in Memories, and one from a notes source has nothing to open", async () => {
    const s = sky();
    const saved = real(
      record("22222222-2222-4222-8222-222222222222", "memory", "project"),
      "Fictional project",
      "project",
    );
    const notes = real(
      record("notes-project", "notes", "notes"),
      "Fictional notes project",
      "project",
    );
    s.page.nodes.push(saved, notes);
    show(s.page, {
      selected: saved.id,
      session: { memories: fakeEngine({ memories: [] }).client },
    });
    const choices = () =>
      [...document.querySelectorAll(".star-choices > *")].map(
        (b) => b.textContent,
      );
    expect(choices()).toEqual(["Open", "Connections", "More"]);
    await openPart("More");
    expect(
      await screen.findByRole("button", { name: "Open in Memories" }),
    ).toBeInTheDocument();
    act(() => void fireEvent.click(star(notes)));
    expect(line()).toBe("Fictional notes project");
    expect(choices()).toEqual(["Connections", "More"]);
  });

  it("a star that is only in the catalogue says so, and one whose text cannot be read says that in its reader", async () => {
    const s = sky();
    Object.assign(s.apart, { catalogOnly: true });
    const lost = real(record("lost.md", "notes", "notes"), "Lost note", "note");
    lost.resource.content = null;
    s.page.nodes.push(lost);
    show(s.page, {
      selected: s.apart.id,
      showOn: screens,
      session: { text: vi.fn(async () => Promise.reject(new Error("gone"))) },
    });
    expect(sheet()).toHaveTextContent(
      "Pinning and screen placement need a mapped star.",
    );
    expect(sheet()).toHaveTextContent("with no connections yet");
    await openPart("Connections");
    expect(sheet()).toHaveTextContent("No linked records yet.");
    await openPart("More");
    expect(
      screen.queryByRole("button", { name: "Pin to overview" }),
    ).toBeNull();
    expect(screen.queryByRole("button", { name: "Show on…" })).toBeNull();
    act(() => void fireEvent.click(star(lost)));
    expect(button("Open")).toHaveAttribute("title", "Read note");
    await press("Open");
    expect(
      await within(
        screen.getByRole("region", { name: "Source reader" }),
      ).findByText(/can.t be read|could not be read|unavailable/i),
    ).toBeInTheDocument();
  });

  it("an insight's stars, lit together until the whole sky is asked for", async () => {
    const s = sky();
    show(s.page, {
      trail: {
        title: "Fictional insight",
        stars: [{ id: s.walk.id, title: s.walk.title }],
      },
    });
    expect(line()).toBe("Insight trail");
    expect(at()).toBe("peek");
    await userEvent.click(
      within(screen.getByRole("list", { name: "Insight trail" })).getByRole(
        "button",
        { name: /Fictional walk/ },
      ),
    );
    expect(line()).toBe("Fictional walk");
    emptySky();
    expect([line(), at()]).toEqual(["Insight trail", "low"]);
    await press("Raise details");
    await press("See the whole sky");
    expect(line()).toBe("Tap a star");
  });
});

describe("over the web app's bar", () => {
  // A dashboard and Memories are places of their own there (App.tsx), and the bar's list has Memories and Home.
  const places = () => ({ onDashboard: vi.fn(), onMemories: vi.fn() });
  it("leaves Memories and Home to the bar's list, and keeps the rest of View", async () => {
    show(sky().page, {
      ...places(),
      session: {
        memories: fakeEngine({ memories: [] }).client,
        uploads: vi.fn(async () => ({
          available: true,
          maxBytes: maxUploadBytes,
        })),
      },
    });
    await openView();
    const view = within(screen.getByRole("group", { name: "How to look" }));
    expect(
      await view.findByRole("button", { name: "Add a document" }),
    ).toBeEnabled();
    expect(
      view.getByRole("combobox", { name: "Filter by type" }),
    ).toBeEnabled();
    for (const name of ["Memories", "Back to Home"])
      expect(screen.queryByRole("button", { name })).toBeNull();
  });

  it("opens a dashboard and a memory in their own places, with the star still chosen", async () => {
    const s = sky();
    const to = places();
    show(s.page, {
      ...to,
      selected: s.board.id,
      session: { memories: fakeEngine({ memories: [] }).client },
    });
    await press("Open");
    const board = s.board.resource.identity.externalId;
    expect(to.onDashboard).toHaveBeenLastCalledWith(board);
    expect(line()).toBe("Fictional board");
    // The same from a star it reads.
    act(() => void fireEvent.click(star(s.plan)));
    await openPart("More");
    await press("Fictional board");
    expect(to.onDashboard).toHaveBeenCalledTimes(2);
    act(() => void fireEvent.click(star(s.memory)));
    await openPart("More");
    await userEvent.click(
      await screen.findByRole("button", { name: "Open in Memories" }),
    );
    expect(to.onMemories).toHaveBeenCalledWith({
      start: s.memory.resource.identity.externalId,
      project: null,
    });
    expect(screen.queryByRole("region", { name: "Source reader" })).toBeNull();
    expect(line()).toBe("Fictional memory");
  });

  it("has the field ready when Search is chosen in the list, its words kept", () => {
    const { rerender, Sky } = show(sky().page, places());
    rerender(<Sky request={{ nonce: 1, search: "walk", typing: true }} />);
    const field = screen.getByRole("textbox", { name: "Search the sky" });
    expect(field).toHaveFocus();
    expect(field).toHaveValue("walk");
  });
});

it("turned on its side, it has the wider screen's dock and panel again", () => {
  size.upright = false;
  const s = sky();
  show(s.page, { selected: s.memory.id });
  expect(explorer()).not.toHaveClass("phone");
  for (const name of ["Back to Home", "Focus", "Trace", "Discover", "Zoom in"])
    expect(button(name)).toBeInTheDocument();
  expect(screen.queryByRole("button", { name: "View" })).toBeNull();
  expect(button("Pin to overview")).toBeInTheDocument();
});
