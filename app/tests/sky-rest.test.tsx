import { act, fireEvent, render } from "@testing-library/react";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { Constellation } from "../src/Constellation";
import { population, record, relation } from "./synthetic";
import { createDemoDashboards } from "../src/demoDashboards";
import { withDashboards } from "../src/dashboards";
import { createGraph, insideSky } from "../src/graph";

// The ambient sky rests (docs/dev/performance.md): its layout moves only until it settles, then its frame loop stops,
// so an idle sky asks the page for no work. Its slow drift is one composited transform on the whole sky (App.css,
// sky-drift), and its lines breathe as one group (edges-breathe). A new selection wakes the layout, which moves the
// chosen star's neighbours and nothing else, and rests again. Fictional data only.

let frames: Map<number, FrameRequestCallback>;
let clock: number;
let next: number;
beforeEach(() => {
  frames = new Map();
  clock = 1000;
  next = 1;
  vi.stubGlobal("requestAnimationFrame", (cb: FrameRequestCallback) => {
    const id = next++;
    frames.set(id, cb);
    return id;
  });
  vi.stubGlobal("cancelAnimationFrame", (id: number) => frames.delete(id));
  vi.spyOn(performance, "now").mockImplementation(() => clock);
});
afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});
// Runs the frames the sky asks for, 40 ms apart, until it asks for none or `most` have run; answers how many ran.
function run(most = 1000) {
  let ran = 0;
  while (frames.size && ran < most) {
    const [[id, cb]] = frames;
    frames.delete(id);
    clock += 40;
    act(() => cb(clock));
    ran++;
  }
  return ran;
}
const at = (transform: string | null | undefined) => {
  const [, x, y] =
    /translate\(([-\d.e]+),([-\d.e]+)\)/.exec(transform ?? "") ?? [];
  return { x: Number(x), y: Number(y) };
};
const moved = (a: string | null | undefined, b: string | null | undefined) =>
  Math.hypot(at(a).x - at(b).x, at(a).y - at(b).y);
const places = (container: HTMLElement) =>
  new Map(
    [...container.querySelectorAll<SVGGElement>("g.graph-node")].map((g) => [
      g.dataset.id!,
      g.getAttribute("transform"),
    ]),
  );

// Twelve linked stars and two with no link (the quiet outer ring an install's sky always has: createGraph).
const stars = Array.from({ length: 12 }, (_, i) =>
  record(`fictional-rest-${i}`),
);
const links = stars
  .slice(1)
  .map((s, i) => relation(s, stars[Math.floor(i / 2)]));
const loose = ["a", "b"].map((k) => ({
  ...record(`fictional-rest-alone-${k}`),
  groups: [],
}));
const sky = {
  nodes: [...stars, ...loose],
  edges: links,
  onSelect: vi.fn(),
  interactive: false,
  healthFocus: false,
};

it("stops its frame loop once the layout has settled, and the stars stay where they came to rest", () => {
  const { container } = render(<Constellation {...sky} selected={null} />);
  const ran = run();
  // The initial layout already placed every star. Only the stylesheet moves it.
  expect(ran).toBe(0);
  expect(frames.size).toBe(0);
  const rest = places(container);
  clock += 60_000;
  expect(frames.size).toBe(0);
  expect(places(container)).toEqual(rest);
  // The drift is the stylesheet's, on the whole sky: an ambient sky moving, neither the explorer's nor a still one.
  const frame = container.querySelector(".constellation")!;
  expect(frame).not.toHaveClass("is-interactive");
  expect(frame).not.toHaveClass("is-still");
  expect(container.querySelectorAll(".graph-edges .graph-edge")).toHaveLength(
    links.length,
  );
});

it("wakes for a new selection, moves its neighbours and nothing else, and rests again", () => {
  const { container, rerender } = render(
    <Constellation {...sky} selected={null} />,
  );
  run();
  const rest = places(container);
  const chosen = stars[0].id;
  const neighbours = new Set(
    links.flatMap((e) =>
      e.source === chosen ? [e.target] : e.target === chosen ? [e.source] : [],
    ),
  );
  rerender(<Constellation {...sky} selected={chosen} />);
  expect(frames.size).toBeGreaterThan(0);
  // At 40 ms per frame, the neighbours reach their targets within one second.
  expect(run()).toBeLessThan(25);
  expect(frames.size).toBe(0);
  const after = places(container);
  // The neighbours move out from the chosen star (24 graph units; at rest within about one of it); every
  // other star stays where it was, within half a unit (under a pixel at 1440 CSS pixels).
  for (const [id, was] of rest)
    if (neighbours.has(id))
      expect(moved(after.get(id), was)).toBeGreaterThan(18);
    else expect(moved(after.get(id), was)).toBeLessThan(0.5);
  // One more pass changes nothing: it stays at rest.
  clock += 60_000;
  expect(frames.size).toBe(0);
  expect(places(container)).toEqual(after);
});

it("rests as soon on a sky with no star apart from the others", () => {
  // Every star linked: the layout's other branch (no quiet ring) is final once laid out, as the ring's is.
  const { container } = render(
    <Constellation {...sky} nodes={stars} selected={null} />,
  );
  expect(run()).toBe(0);
  expect(frames.size).toBe(0);
  const rest = places(container);
  clock += 60_000;
  expect(places(container)).toEqual(rest);
});

it("keeps a dragged star under the pointer until release, then returns it to its place", () => {
  const { container } = render(<Constellation {...sky} selected={null} />);
  const node = container.querySelector("g.graph-node")!;
  const position = () => node.getAttribute("transform");
  const home = position();
  const mouse = (target: Element | Window, type: string, x: number) => {
    const e = new MouseEvent(type, { bubbles: true, clientX: x, clientY: 300 });
    Object.defineProperty(e, "view", { value: window });
    fireEvent(target, e);
  };
  mouse(node, "mousedown", 300);
  mouse(window, "mousemove", 340);
  const held = position();
  expect(moved(held, home)).toBeGreaterThan(5);
  clock += 2000;
  expect(run()).toBe(0);
  expect(position()).toBe(held);
  mouse(window, "mouseup", 340);
  run(1);
  expect(moved(position(), home)).toBeLessThan(moved(held, home));
  expect(moved(position(), home)).toBeGreaterThan(0);
  run();
  expect(moved(position(), home)).toBeLessThan(0.001);
  expect(run()).toBe(0);
});

it("finishes the dense desktop layout when dashboards arrive after the map", () => {
  let resize!: ResizeObserverCallback;
  vi.stubGlobal(
    "ResizeObserver",
    class {
      constructor(callback: ResizeObserverCallback) {
        resize = callback;
      }
      observe() {}
      disconnect() {}
    },
  );
  const size = (height: number) =>
    act(() =>
      resize(
        [{ contentRect: { width: 1440, height } } as ResizeObserverEntry],
        {} as ResizeObserver,
      ),
    );
  const page = population(300);
  const template = createDemoDashboards().list()[0];
  const boards = Array.from({ length: 14 }, (_, i) => ({
    ...template,
    id: `00000000-0000-4000-8000-${String(i + 1).padStart(12, "0")}`,
    stars:
      i < 12
        ? [{ graphId: page.nodes[i * 17].id, title: "Fictional hub" }]
        : [],
  }));
  const full = withDashboards(page, boards);
  const element = (data: typeof page) => (
    <Constellation
      {...sky}
      nodes={data.nodes}
      edges={data.edges}
      selected={null}
    />
  );
  const { container, rerender } = render(element(page));
  size(600);
  size(550); // A tile takes a little more room. The sky retains its 600 px layout.
  const before = places(container);
  rerender(element(full));
  const initial = places(container);
  expect(initial.size).toBe(314);
  for (const [id, position] of before)
    expect(moved(initial.get(id), position)).toBeLessThan(0.001);

  run(1);
  const mid = places(container);
  expect([...before].some(([id, pos]) => moved(mid.get(id), pos) > 1)).toBe(
    true,
  );
  // A busy frame can arrive late. Finish at the computed layout on that frame.
  clock += 1000;
  run(1);
  expect(frames.size).toBe(0);
  const final = places(container);
  const layout = createGraph(full.nodes, full.edges, (820 * 600) / 1440);
  for (const p of layout.points) {
    const target = insideSky(p.anchorX, p.anchorY, (820 * 550) / 1440);
    const drawn = at(final.get(p.id));
    expect(Math.hypot(drawn.x - target.x, drawn.y - target.y)).toBeLessThan(
      0.001,
    );
  }
  clock += 11_000;
  expect(run()).toBe(0);
  expect(places(container)).toEqual(final);
});

it("asks for no frame at all while paused", () => {
  const { container } = render(
    <Constellation {...sky} selected={null} paused />,
  );
  expect(frames.size).toBe(0);
  expect(container.querySelector(".constellation")).toHaveClass("is-still");
});
