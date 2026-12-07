import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import App from "../src/App";
import { createDemoScreens } from "../src/demoScreens";
import type { DashboardSummary } from "../src/dashboards";
import type { GraphSession } from "../src/liveGraph";
import { phoneRule } from "../src/openPlaces";
import { openSettings } from "./settings";

// One place per thing on a phone (docs/dev/screens.md): the whole app with the phone rule matching, every dashboard drawn
// by a stand-in that counts how often it was mounted (a frame mounted again would load its page again) and can speak as
// its page. Memories is a stand-in with words half typed. Every dashboard is made up.
const mounts = vi.hoisted(() => new Map<string, number>());
vi.mock("../src/DashboardView", async () => {
  const { useState } = await import("react");
  const { dashboardStarId } = await import("../src/dashboards");
  return {
    default: function Stand({ id, onOpenStar, resting }: { id: string; onOpenStar: (s: string) => void; resting?: boolean }) {
      useState(() => mounts.set(id, (mounts.get(id) ?? 0) + 1));
      return (
        <div data-testid={`view-${id}`} data-resting={resting ? "yes" : "no"}>
          <input aria-label={`note ${id.slice(-2)}`} />
          <button type="button" onClick={() => onOpenStar(dashboardStarId("abcdabcd-0000-4000-8000-0000000000a2"))}>
            page opens Budget
          </button>
        </div>
      );
    },
  };
});
vi.mock("../src/MemoryView", async (original) => ({
  ...(await original<typeof import("../src/MemoryView")>()),
  default: function Stand() {
    return (
      <section aria-label="Memories">
        <h2 tabIndex={-1}>Memories</h2>
        <input aria-label="note memories" />
      </section>
    );
  },
}));
const extra = ["Alpine trip", "Budget", "Chores", "Garden", "Reading"].map((title, i) => ({
  title,
  id: `abcdabcd-0000-4000-8000-0000000000a${i + 1}`,
}));
const listed = vi.hoisted(() => ({ gone: [] as string[] }));
vi.mock("../src/apiClient", async (original) => {
  const real = await original<typeof import("../src/apiClient")>();
  return {
    ...real,
    createApiSession: (demo?: boolean): GraphSession => {
      const session = real.createApiSession(demo);
      const dashboards = session.dashboards!;
      return {
        ...session,
        dashboards: async (signal): Promise<DashboardSummary[]> => {
          const own = await dashboards(signal);
          return [...own, ...extra.map((e) => ({ ...own[0], ...e, corners: [] }))].filter((d) => !listed.gone.includes(d.id));
        },
        memories: { available: async () => true } as unknown as GraphSession["memories"],
      };
    },
  };
});
const [trip, budget, chores, garden, reading] = extra.map((e) => e.id);
const glance = "00000000-0000-4000-8000-00000000d0a6",
  training = "00000000-0000-4000-8000-00000000d0a5";

// The window is a phone, or not, and can be made the other while the app is open.
let small = true;
const watching = new Set<() => void>();
const plain = vi.mocked(window.matchMedia).getMockImplementation()!;
const resize = (phone: boolean) =>
  act(() => {
    small = phone;
    for (const changed of [...watching]) changed();
  });
const RealChannel = globalThis.BroadcastChannel;
const hubs: NonNullable<ReturnType<typeof createDemoScreens>>[] = [];
beforeEach(() => {
  small = true;
  mounts.clear();
  listed.gone = [];
  vi.mocked(window.matchMedia).mockImplementation(
    (query: string) =>
      ({
        get matches() {
          return small && query === phoneRule;
        },
        media: query,
        addEventListener: (_: string, changed: () => void) => watching.add(changed),
        removeEventListener: (_: string, changed: () => void) => watching.delete(changed),
      }) as unknown as MediaQueryList,
  );
});
afterEach(() => {
  vi.mocked(window.matchMedia).mockImplementation(plain);
  watching.clear();
  for (const h of hubs.splice(0)) h.screenStop();
  localStorage.clear();
  sessionStorage.clear();
});

const bar = () => screen.queryByRole("navigation", { name: "Open pages" });
const middle = () => bar()!.querySelector<HTMLButtonElement>(".phone-bar-middle")!;
const shown = () => middle()?.textContent;
const side = (which: "previous" | "next") =>
  bar()!.querySelector<HTMLButtonElement>(`[data-side="${which}"]`)?.textContent ?? null;
const rows = (name: string) =>
  within(within(bar()!).getByRole("list", { name }))
    .getAllByRole("listitem")
    .map((r) => r.textContent);
const choose = async (name: string) => {
  if (middle().getAttribute("aria-expanded") === "false") fireEvent.click(middle());
  fireEvent.click(within(bar()!).getByRole("button", { name, exact: true }));
  await waitFor(() => expect(shown()).toBe(name));
};
const boxOf = (id: string) => document.querySelector<HTMLElement>(`[data-open-place="${id}"]`)!;
const inSight = () =>
  [...document.querySelectorAll<HTMLElement>("[data-open-place]")]
    .filter((el) => !el.hasAttribute("data-away"))
    .map((el) => el.dataset.openPlace);
// Opened at an address with these open and in sight, as a reload or a link brings them.
const at = async (hash: string, name: string) => {
  history.replaceState(null, "", hash);
  const view = render(<App />);
  await waitFor(() => expect(shown()).toBe(name));
  return view;
};

it("opens a Home card's dashboard as one of the open ones, with the bar, and Home has none", async () => {
  const { container } = render(<App />);
  await screen.findByTitle("Week at a glance card");
  expect(bar()).toBeNull();
  // The room the bar takes is said to every place by one property on the root.
  expect(document.documentElement).toHaveAttribute("data-phone-bar");
  const card = container.querySelector<HTMLElement>(".main-zone button, .main-zone a")!;
  fireEvent.click(card);
  await waitFor(() => expect(shown()).toBe("Week at a glance"));
  await waitFor(() => expect(location.hash).toBe(`#/dashboards/${glance}`));
  await waitFor(() => expect(inSight()).toEqual([glance]));
  // No tabs, Open beside or close control of its own: the bar has those.
  expect(screen.queryByRole("tablist")).toBeNull();
  expect(screen.queryByRole("button", { name: "Open beside" })).toBeNull();
  expect(side("previous")).toBeNull();
  expect(side("next")).toBeNull();
  // Back goes Home, and opening it again finds it as it was left.
  fireEvent.change(await screen.findByLabelText("note a6"), { target: { value: "half typed" } });
  act(() => history.back());
  await waitFor(() => expect(bar()).toBeNull());
  expect(screen.getByLabelText("note a6")).toHaveValue("half typed");
  expect(boxOf(glance)).toHaveAttribute("inert");
  fireEvent.click(container.querySelector<HTMLElement>(".main-zone button, .main-zone a")!);
  await waitFor(() => expect(shown()).toBe("Week at a glance"));
  expect(mounts.get(glance)).toBe(1);
});

it("moves along the open ones in the order they were opened, and nothing loads again", async () => {
  await at(`#/dashboards/${trip}`, "Alpine trip");
  await choose("Chores");
  await choose("Memories");
  await choose("Budget");
  expect([side("previous"), side("next")]).toEqual(["Memories", null]);
  fireEvent.click(bar()!.querySelector('[data-side="previous"]')!);
  expect(shown()).toBe("Memories");
  expect(inSight()).toEqual(["memories"]);
  expect([side("previous"), side("next")]).toEqual(["Chores", "Budget"]);
  fireEvent.click(bar()!.querySelector('[data-side="previous"]')!);
  fireEvent.click(bar()!.querySelector('[data-side="previous"]')!);
  expect(shown()).toBe("Alpine trip");
  // Said aloud, since the keyboard stays on the bar.
  expect(within(bar()!).getByRole("status")).toHaveTextContent("Alpine trip, 1 of 4 open");
  expect(Object.fromEntries(mounts)).toEqual({ [trip]: 1, [chores]: 1, [budget]: 1 });
  // One out of sight rests, out of reach of touch, keyboard and screen reader.
  expect(screen.getByTestId(`view-${trip}`)).toHaveAttribute("data-resting", "no");
  expect(screen.getByTestId(`view-${chores}`)).toHaveAttribute("data-resting", "yes");
  expect(boxOf(chores)).toHaveAttribute("inert");
  // One place in the browser's history, whatever was moved to: Back from here is Home.
  act(() => history.back());
  await waitFor(() => expect(bar()).toBeNull());
  expect(location.hash).toBe("");
});

it("slides one place with the finger, and takes a short one back", async () => {
  await at(`#/dashboards/${trip}`, "Alpine trip");
  await choose("Chores");
  const strip = bar()!.querySelector(".phone-bar-strip")!;
  const slide = (from: number, to: number, end: "pointerUp" | "pointerCancel" = "pointerUp") => {
    const on = { pointerId: 1, isPrimary: true, pointerType: "touch", clientY: 10 };
    fireEvent.pointerDown(strip, { ...on, clientX: from });
    for (const part of [0.3, 0.7, 1]) fireEvent.pointerMove(strip, { ...on, clientX: from + (to - from) * part });
    fireEvent[end](strip, { ...on, clientX: to });
  };
  slide(500, 480, "pointerCancel");
  expect(shown()).toBe("Chores");
  slide(200, 900);
  expect(shown()).toBe("Alpine trip");
  // Nothing is before the first: it stays.
  slide(200, 900);
  expect(shown()).toBe("Alpine trip");
  slide(900, 100);
  expect(shown()).toBe("Chores");
  // What followed the finger is where it was: the page's box keeps no shift of its own.
  for (const id of [trip, chores]) expect(boxOf(id).style.transform).toBe("");
  expect(Object.fromEntries(mounts)).toEqual({ [trip]: 1, [chores]: 1 });
});

it("fades the list's last row in sight until the end of the list is", async () => {
  const user = userEvent.setup();
  await at(`#/dashboards/${trip}`, "Alpine trip");
  const tall = vi.spyOn(Element.prototype, "scrollHeight", "get").mockReturnValue(600);
  const room = vi.spyOn(Element.prototype, "clientHeight", "get").mockReturnValue(400);
  try {
    await user.click(middle());
    const list = document.querySelector(".phone-bar-scroll")!;
    expect(list).toHaveAttribute("data-more");
    list.scrollTop = 200;
    fireEvent.scroll(list);
    expect(list).not.toHaveAttribute("data-more");
    list.scrollTop = 0;
    fireEvent.scroll(list);
    expect(list).toHaveAttribute("data-more");
  } finally {
    tall.mockRestore();
    room.mockRestore();
  }
});

it("unfolds the list in place, opens each kind of row, closes one, and folds with Back and Escape", async () => {
  const user = userEvent.setup();
  await at(`#/dashboards/${trip}`, "Alpine trip");
  await choose("Chores");
  await user.click(middle());
  expect(middle()).toHaveAttribute("aria-expanded", "true");
  expect(rows("Open")).toEqual(["Alpine trip", "Chores"]);
  // Memories and Search first, then every other dashboard by name.
  expect(rows("Open another")).toEqual([
    "Memories",
    "Search",
    "Budget",
    "Garden",
    "Reading",
    "Sample training week",
    "Training map",
    "Week at a glance",
  ]);
  expect(within(bar()!).getByRole("button", { name: "Chores" })).toHaveAttribute("aria-current", "page");
  expect(within(bar()!).getByRole("button", { name: "Home" })).toBeInTheDocument();
  // Nothing under it can be reached.
  expect(document.querySelector(".main-content")).toHaveAttribute("inert");
  await user.keyboard("{Escape}");
  expect(middle()).toHaveAttribute("aria-expanded", "false");
  expect(middle()).toHaveFocus();
  expect(shown()).toBe("Chores");
  await user.click(middle());
  act(() => history.back());
  await waitFor(() => expect(middle()).toHaveAttribute("aria-expanded", "false"));
  expect(shown()).toBe("Chores");
  // Search is the sky, with its field ready to type.
  await user.click(middle());
  await user.click(within(bar()!).getByRole("button", { name: "Search" }));
  await waitFor(() => expect(shown()).toBe("Sky"));
  await waitFor(() => expect(screen.getByLabelText("Search the sky")).toHaveFocus());
  expect(inSight()).toEqual(["sky"]);
  // Again with the sky open already: the field has the keyboard, not the sky's heading.
  await user.click(middle());
  await user.click(within(bar()!).getByRole("button", { name: "Search" }));
  await waitFor(() => expect(middle()).toHaveAttribute("aria-expanded", "false"));
  expect(screen.getByLabelText("Search the sky")).toHaveFocus();
  await choose("Memories");
  expect(inSight()).toEqual(["memories"]);
  // Closed from the list, which stays unfolded: the one after it shows, else the one before it.
  await user.click(middle());
  expect(rows("Open")).toEqual(["Alpine trip", "Chores", "Sky", "Memories"]);
  await user.click(within(bar()!).getByRole("button", { name: "Close Memories" }));
  expect(rows("Open")).toEqual(["Alpine trip", "Chores", "Sky"]);
  expect(shown()).toBe("Sky");
  // One not in sight closes without moving.
  await user.click(within(bar()!).getByRole("button", { name: "Close Alpine trip" }));
  expect(rows("Open")).toEqual(["Chores", "Sky"]);
  expect(shown()).toBe("Sky");
  expect(screen.queryByTestId(`view-${trip}`)).toBeNull();
  // The keyboard went on to the row that took its place.
  expect(within(bar()!).getByRole("button", { name: "Close Chores" })).toHaveFocus();
  await user.click(within(bar()!).getByRole("button", { name: "Home" }));
  await waitFor(() => expect(bar()).toBeNull());
  // Closed ones are gone and the rest is open still.
  await waitFor(() => expect(history.state.rhythmOpen).toEqual([chores, "sky"]));
});

it("goes Home once the last one is closed", async () => {
  await at(`#/dashboards/${trip}`, "Alpine trip");
  fireEvent.click(middle());
  fireEvent.click(within(bar()!).getByRole("button", { name: "Close Alpine trip" }));
  await waitFor(() => expect(bar()).toBeNull());
  expect(screen.queryByTestId(`view-${trip}`)).toBeNull();
  await waitFor(() => expect(location.hash).toBe(""));
});

it("keeps six dashboards at most, and one more closes the one used longest ago", async () => {
  await at(`#/dashboards/${trip}+${budget}+${chores}+${garden}+${reading}+${glance}`, "Alpine trip");
  fireEvent.click(middle());
  expect(rows("Open")).toEqual(["Alpine trip", "Budget", "Chores", "Garden", "Reading", "Week at a glance"]);
  // Memories is no dashboard: six and it.
  await choose("Memories");
  await choose("Budget");
  await choose("Training map");
  fireEvent.click(middle());
  expect(rows("Open")).toHaveLength(7);
  expect(rows("Open")).toEqual(expect.arrayContaining(["Budget", "Alpine trip", "Memories", "Training map"]));
  expect(location.hash.split("+")).toHaveLength(6);
});

it("opens what a page names where it is open already, else after the others", async () => {
  await at(`#/dashboards/${trip}+${budget}+${chores}`, "Alpine trip");
  await choose("Chores");
  fireEvent.click(within(await screen.findByTestId(`view-${chores}`)).getByRole("button", { name: "page opens Budget" }));
  expect(shown()).toBe("Budget");
  expect([side("previous"), side("next")]).toEqual(["Alpine trip", "Chores"]);
});

it("comes back from a reload with the same ones open, and Memories and the sky have addresses", async () => {
  const first = await at(`#/dashboards/${trip}`, "Alpine trip");
  await choose("Memories");
  await waitFor(() => expect(location.hash).toBe("#/memories"));
  await choose("Chores");
  await choose("Memories");
  await waitFor(() => expect(history.state.rhythmOpen).toEqual([trip, "memories", chores]));
  first.unmount();
  render(<App />);
  await waitFor(() => expect(shown()).toBe("Memories"));
  await waitFor(() => expect([side("previous"), side("next")]).toEqual(["Alpine trip", "Chores"]));
  // Only the one in sight is drawn until another shows.
  expect(inSight()).toEqual(["memories"]);
  expect(boxOf(chores)).toBeNull();
});

it("has this phone's Home dashboard first along the bar, filling the screen, with no close control", async () => {
  localStorage.setItem("rhythm-of-life.home", JSON.stringify({ dashboard: glance }));
  render(<App />);
  await waitFor(() => expect(shown()).toBe("Week at a glance"));
  expect(screen.getByRole("region", { name: "Week at a glance, full screen" })).toBeInTheDocument();
  await choose("Chores");
  expect(side("previous")).toBe("Week at a glance");
  fireEvent.click(middle());
  expect(rows("Open")).toEqual(["Week at a glance", "Chores"]);
  expect(within(bar()!).queryByRole("button", { name: "Close Week at a glance" })).toBeNull();
  // Back folds the list, then goes Home: the dashboard.
  act(() => history.back());
  await waitFor(() => expect(middle()).toHaveAttribute("aria-expanded", "false"));
  act(() => history.back());
  await waitFor(() => expect(shown()).toBe("Week at a glance"));
  // Its exit shows Home's own sky, which has no bar.
  fireEvent.click(screen.getByRole("button", { name: "Exit full screen" }));
  await waitFor(() => expect(bar()).toBeNull());
  expect(mounts.get(glance)).toBe(1);
});

it("has no bar in Settings, and finds the open ones as they were after it", async () => {
  const user = userEvent.setup();
  render(<App />);
  await screen.findByTitle("Week at a glance card");
  fireEvent.click(document.querySelector<HTMLElement>(".main-zone button, .main-zone a")!);
  await waitFor(() => expect(shown()).toBe("Week at a glance"));
  act(() => history.back());
  await waitFor(() => expect(bar()).toBeNull());
  await openSettings(user, "Home & this screen");
  expect(bar()).toBeNull();
  expect(mounts.get(glance)).toBe(1);
  expect(screen.getByTestId(`view-${glance}`)).toHaveAttribute("data-resting", "yes");
});

it("no longer has one open that was deleted since", async () => {
  await at(`#/dashboards/${trip}+${budget}+${chores}`, "Alpine trip");
  listed.gone = [budget];
  act(() => void document.dispatchEvent(new Event("visibilitychange")));
  await waitFor(() => expect(side("next")).toBe("Chores"));
});

// A command from another screen: the app is one demo tab, the test another.
async function beside() {
  vi.stubGlobal("BroadcastChannel", RealChannel);
  render(<App />);
  await waitFor(() => expect(bar()).not.toBeNull());
  const kitchen = createDemoScreens()!;
  hubs.push(kitchen);
  const me = "kitchenScreen0000000001";
  void kitchen.screenListen({ screen: me, name: "Kitchen iPad", hold: 25 }, new AbortController().signal).catch(() => null);
  const app = await waitFor(async () => {
    const other = (await kitchen.screenList(me)).find((s) => !s.self);
    expect(other).toBeDefined();
    return other!;
  });
  return {
    send: async (action: string, args: Record<string, unknown> = {}) => {
      const answer = await kitchen.screenSend({ screen: me, to: app.id, action, args });
      if (!answer.ok) throw new Error(answer.reason);
      return answer.command;
    },
    showing: async () => (await kitchen.screenList(me)).find((s) => s.id === app.id)!.showing,
  };
}

it("shows what a command asks among the open ones, says the one in sight, and undoes it with six open", async () => {
  history.replaceState(null, "", `#/dashboards/${trip}+${budget}+${chores}+${garden}+${reading}+${glance}`);
  const { send, showing } = await beside();
  await waitFor(() => expect(shown()).toBe("Alpine trip"));
  // The screen says one dashboard, as it always has: what an engine that knows three panes reads.
  await waitFor(async () => expect(await showing()).toMatchObject({ view: "dashboard", dashboard: { id: trip } }));
  expect(JSON.stringify(await showing())).not.toContain(budget);
  expect(await send("open_dashboard", { dashboard: training })).toMatchObject({ result: "shown" });
  await waitFor(() => expect(shown()).toBe("Sample training week"));
  await waitFor(async () =>
    expect(await showing()).toMatchObject({ dashboard: { id: training, title: "Sample training week" } }),
  );
  fireEvent.click(middle());
  const now = rows("Open");
  expect(now).toHaveLength(6);
  fireEvent.click(middle());
  // Undo opens the one it closed for room again, where it was, and shows what was in sight.
  expect(await send("undo")).toMatchObject({ result: "shown" });
  await waitFor(() => expect(shown()).toBe("Alpine trip"));
  fireEvent.click(middle());
  expect(rows("Open")).toEqual(["Alpine trip", "Budget", "Chores", "Garden", "Reading", "Week at a glance"]);
  fireEvent.click(middle());
  // Full screen with none named is the one in sight, with the bar under it, and moving along keeps it full.
  expect(await send("full_screen")).toMatchObject({ result: "shown" });
  await screen.findByRole("region", { name: "Alpine trip, full screen" });
  fireEvent.click(bar()!.querySelector('[data-side="next"]')!);
  expect(screen.getByRole("region", { name: "Budget, full screen" })).toBeInTheDocument();
  fireEvent.keyDown(window, { key: "Escape" });
  await waitFor(() => expect(screen.queryByRole("region", { name: /, full screen$/ })).toBeNull());
  expect(shown()).toBe("Budget");
  // A search is the sky, one of the open ones.
  expect(await send("search", { query: "run" })).toMatchObject({ result: "shown" });
  await waitFor(() => expect(shown()).toBe("Sky"));
  expect(await send("undo")).toMatchObject({ result: "shown" });
  await waitFor(() => expect(shown()).toBe("Budget"));
  expect(await send("home")).toMatchObject({ result: "shown" });
  await waitFor(() => expect(bar()).toBeNull());
});

it("opens the first three of an address that names more on a desktop, and Memories and the sky in the explorer", async () => {
  small = false;
  history.replaceState(null, "", `#/dashboards/${trip}+${budget}+${chores}+${garden}`);
  const first = render(<App />);
  await waitFor(() => expect(document.querySelectorAll("[data-pane]")).toHaveLength(3));
  expect([...document.querySelectorAll<HTMLElement>("[data-pane]")].map((p) => p.dataset.pane).sort()).toEqual([
    trip,
    budget,
    chores,
  ]);
  expect(bar()).toBeNull();
  await waitFor(() => expect(location.hash).toBe(`#/dashboards/${trip}+${budget}+${chores}`));
  first.unmount();
  history.replaceState(null, "", "#/sky");
  const second = render(<App />);
  await screen.findByRole("region", { name: "Knowledge explorer" });
  expect(bar()).toBeNull();
  second.unmount();
  history.replaceState(null, "", "#/memories");
  render(<App />);
  const explorer = await screen.findByRole("region", { name: "Knowledge explorer" });
  expect(await within(explorer).findByRole("region", { name: "Memories" })).toBeInTheDocument();
});

it("keeps what is shown when the window crosses the phone rule", async () => {
  await at(`#/dashboards/${trip}+${budget}+${chores}+${garden}`, "Alpine trip");
  await choose("Garden");
  resize(false);
  await waitFor(() => expect(bar()).toBeNull());
  // Three at most side by side, the one in sight among them.
  await waitFor(() =>
    expect([...document.querySelectorAll<HTMLElement>("[data-pane]")].map((p) => p.dataset.pane)).toContain(garden),
  );
  expect(document.querySelectorAll("[data-pane]")).toHaveLength(3);
  resize(true);
  await waitFor(() => expect(shown()).toBe("Garden"));
  await choose("Memories");
  resize(false);
  const explorer = await screen.findByRole("region", { name: "Knowledge explorer" });
  expect(await within(explorer).findByRole("region", { name: "Memories" })).toBeInTheDocument();
  expect(bar()).toBeNull();
});
