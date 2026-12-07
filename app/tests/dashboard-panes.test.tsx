import { useState } from "react";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { DashboardBrowser } from "../src/DashboardBrowser";
import type { DashboardBrowserProps } from "../src/DashboardBrowser";
import { dashboardStarId } from "../src/dashboards";
import type { DashboardSummary } from "../src/dashboards";
import { takeFocus } from "../src/dashboardFocus";
import { dashboardsAt, panesOf } from "../src/places";
import type { Place } from "../src/places";

// Dashboards side by side (docs/dev/screens.md): the reader's panes, each dashboard drawn by a stand-in for its view
// that counts how often it was mounted (a frame mounted again would load its page again) and lets a test speak as its
// page: a mark naming another dashboard, or one naming a board at a ticket, as the frame passes on Approve and Open the
// ticket (the ticket held for the board, the board's star named). Every dashboard and ticket is made up.
const mounts = vi.hoisted(() => new Map<string, number>());
vi.mock("../src/DashboardView", async () => {
  const { useState: state } = await import("react");
  const { dashboardStarId: starOf } = await import("../src/dashboards");
  const { holdFocus: hold } = await import("../src/dashboardFocus");
  const ids = ["abcdabcd-0000-4000-8000-0000000000a1", "abcdabcd-0000-4000-8000-0000000000a2", "abcdabcd-0000-4000-8000-0000000000a3"];
  return {
    default: function Stand({ id, onOpenStar, focusAsk, away }: { id: string; onOpenStar: (s: string) => void; focusAsk?: number; away?: boolean }) {
      const [mount] = state(() => {
        const n = (mounts.get(id) ?? 0) + 1;
        mounts.set(id, n);
        return n;
      });
      return (
        <div data-testid={`view-${id}`} data-mount={mount} data-focus-ask={focusAsk ?? 0} data-away={away ? "yes" : "no"}>
          {ids.filter((other) => other !== id).map((other) => (
            <button key={other} type="button" onClick={() => onOpenStar(starOf(other))}>
              {`page opens ${other.slice(-2)}`}
            </button>
          ))}
          {ids.map((other) => (
            <button
              key={`t-${other}`}
              type="button"
              onClick={() => {
                hold(other, "memory:memory:abcdabcd-0000-4000-8000-00000000c0de");
                onOpenStar(starOf(other));
              }}
            >
              {`page opens the ticket on ${other.slice(-2)}`}
            </button>
          ))}
        </div>
      );
    },
  };
});

const [team, board, plan] = [
  "abcdabcd-0000-4000-8000-0000000000a1",
  "abcdabcd-0000-4000-8000-0000000000a2",
  "abcdabcd-0000-4000-8000-0000000000a3",
];
const summary = (id: string, title: string): DashboardSummary =>
  ({ id, title, description: "", stars: [], note: "", updatedAt: "2026-11-30T12:00:00Z" }) as unknown as DashboardSummary;
const list = [summary(team, "DEMO Team"), summary(board, "DEMO Board"), summary(plan, "DEMO Plan")];
const ticket = "memory:memory:abcdabcd-0000-4000-8000-00000000c0de";

// The reader as App hosts it: the place, the pane last used and the full screen are the host's.
function Host({
  start,
  fullScreen = vi.fn(),
  openStar = vi.fn(),
}: {
  start: string[];
  fullScreen?: (id: string) => void;
  openStar?: (star: string) => void;
}) {
  const [place, setPlace] = useState<Place>(dashboardsAt(start));
  const [used, setUsed] = useState<string | null>(null);
  const [full, setFull] = useState<string | null>(null);
  const props: DashboardBrowserProps = {
    panes: panesOf(place),
    used,
    onUse: setUsed,
    go: (p) => setPlace(p ?? dashboardsAt([])),
    list,
    complete: true,
    session: {} as DashboardBrowserProps["session"],
    nodes: [],
    cards: {},
    screen: {
      fullScreen: (id) => {
        fullScreen(id);
        setFull(id);
      },
      saved: (d) => list.some((x) => x.id === d),
      home: null,
      setHome: vi.fn(),
    },
    parts: { renderPart: () => null },
    onOpenStar: openStar,
    full,
    onExitFull: () => setFull(null),
  };
  return (
    <>
      <output data-testid="address">{panesOf(place).join("+")}</output>
      <output data-testid="used">{used}</output>
      <output data-testid="full">{full}</output>
      <DashboardBrowser {...props} />
    </>
  );
}
const address = () => screen.getByTestId("address").textContent;
const fullNow = () => screen.getByTestId("full").textContent;
const used = () => screen.getByTestId("used").textContent;
const view = (id: string) => screen.getByTestId(`view-${id}`);

const width = window.innerWidth;
const wide = (px: number) => Object.defineProperty(window, "innerWidth", { value: px, configurable: true });
beforeEach(() => mounts.clear());
afterEach(() => {
  wide(width);
  localStorage.clear();
});

it("opens another dashboard beside, from a list in place, and closes it again", async () => {
  wide(1440);
  const user = userEvent.setup();
  render(<Host start={[team]} />);
  await screen.findByTestId(`view-${team}`);
  // One dashboard: as the reader always drew it, with no close and no bar.
  expect(screen.queryByRole("button", { name: /^Close/ })).toBeNull();
  expect(screen.queryByRole("separator")).toBeNull();
  const beside = screen.getByRole("button", { name: "Open beside" });
  await user.click(beside);
  expect(beside).toHaveAttribute("aria-expanded", "true");
  const choices = screen.getByRole("group", { name: "Open beside" });
  expect(within(choices).getAllByRole("button").map((b) => b.textContent)).toEqual(["DEMO Board", "DEMO Plan"]);
  expect(screen.queryByRole("dialog")).toBeNull();
  await user.click(within(choices).getByRole("button", { name: "DEMO Plan" }));
  expect(address()).toBe(`${team}+${plan}`);
  await screen.findByTestId(`view-${plan}`);
  expect(used()).toBe(plan);
  // Side by side: each pane its title's region, a bar between them, the first frame never drawn again.
  expect(screen.getByRole("region", { name: "DEMO Team" })).toContainElement(view(team));
  expect(screen.getByRole("region", { name: "DEMO Plan" })).toContainElement(view(plan));
  expect(screen.getByRole("separator", { name: "Resize DEMO Team and DEMO Plan" })).toBeInTheDocument();
  expect(view(team).dataset.mount).toBe("1");
  // Open beside again from the first pane: the third opens just to its right.
  await user.click(within(screen.getByRole("region", { name: "DEMO Team" })).getByRole("button", { name: "Open beside" }));
  await user.click(within(screen.getByRole("group", { name: "Open beside" })).getByRole("button", { name: "DEMO Board" }));
  expect(address()).toBe(`${team}+${board}+${plan}`);
  // Three open: nothing more to open beside.
  expect(screen.queryByRole("button", { name: "Open beside" })).toBeNull();
  await user.click(screen.getByRole("button", { name: "Close DEMO Board" }));
  expect(address()).toBe(`${team}+${plan}`);
  expect([view(team).dataset.mount, view(plan).dataset.mount]).toEqual(["1", "1"]);
  await user.click(screen.getByRole("button", { name: "Close DEMO Team" }));
  expect(address()).toBe(plan);
  expect(screen.queryByRole("button", { name: /^Close/ })).toBeNull();
  expect(view(plan).dataset.mount).toBe("1");
});

it("folds the list of dashboards away on Escape, back to its button", async () => {
  wide(1440);
  const user = userEvent.setup();
  const outside = vi.fn();
  window.addEventListener("keydown", outside);
  render(<Host start={[team]} />);
  const beside = await screen.findByRole("button", { name: "Open beside" });
  await user.click(beside);
  expect(screen.getByRole("group", { name: "Open beside" })).toContainElement(document.activeElement as HTMLElement);
  await user.keyboard("{Escape}");
  expect(screen.queryByRole("group", { name: "Open beside" })).toBeNull();
  expect(beside).toHaveFocus();
  // The reader's own Escape (out of Dashboards) never heard it.
  expect(outside).not.toHaveBeenCalled();
  window.removeEventListener("keydown", outside);
});

it("resizes two panes from the keyboard, kept for these dashboards, without drawing either again", async () => {
  wide(1440);
  const user = userEvent.setup();
  const first = render(<Host start={[team, board]} />);
  const bar = await screen.findByRole("separator", { name: "Resize DEMO Team and DEMO Board" });
  expect(bar).toHaveAttribute("aria-valuenow", "50");
  bar.focus();
  await user.keyboard("{ArrowRight}{ArrowRight}");
  const after = Number(bar.getAttribute("aria-valuenow"));
  expect(after).toBeGreaterThan(50);
  expect(bar.getAttribute("aria-valuetext")).toBe(`DEMO Team ${after}%, DEMO Board ${100 - after}%`);
  expect([view(team).dataset.mount, view(board).dataset.mount]).toEqual(["1", "1"]);
  const team1 = screen.getByRole("region", { name: "DEMO Team" }).style.flexGrow;
  expect(Number(team1)).toBeGreaterThan(0.5);
  await user.keyboard("{Home}");
  expect(Number(bar.getAttribute("aria-valuenow"))).toBeLessThan(50);
  await user.keyboard("{End}");
  expect(Number(bar.getAttribute("aria-valuenow"))).toBeGreaterThan(50);
  const kept = bar.getAttribute("aria-valuenow");
  first.unmount();
  // Opened again on this device, the same two come back as wide as they were left.
  render(<Host start={[team, board]} />);
  expect(await screen.findByRole("separator")).toHaveAttribute("aria-valuenow", kept);
});

it("drags the bar with a pointer, the frames out of the pointer's way while it moves", async () => {
  wide(1440);
  render(<Host start={[team, board]} />);
  const bar = await screen.findByRole("separator");
  const row = bar.parentElement!;
  fireEvent.pointerDown(bar, { pointerId: 1, clientX: 700, button: 0, pointerType: "mouse" });
  expect(row).toHaveAttribute("data-resizing");
  fireEvent.pointerMove(bar, { pointerId: 1, clientX: 820, pointerType: "mouse" });
  fireEvent.pointerUp(bar, { pointerId: 1, clientX: 820, pointerType: "mouse" });
  expect(row).not.toHaveAttribute("data-resizing");
  expect(Number(bar.getAttribute("aria-valuenow"))).toBeGreaterThan(50);
  expect(JSON.parse(localStorage.getItem("rhythm-of-life.pane-widths")!)[0].panes).toBe(`${team}+${board}`);
  expect([view(team).dataset.mount, view(board).dataset.mount]).toEqual(["1", "1"]);
});

it("shows the panes as tabs on a phone, each kept as it was while another shows", async () => {
  wide(390);
  const user = userEvent.setup();
  render(<Host start={[team, board]} />);
  const tabs = await screen.findByRole("tablist", { name: "Open dashboards" });
  const [one, two] = within(tabs).getAllByRole("tab");
  expect([one.textContent, two.textContent]).toEqual(["DEMO Team", "DEMO Board"]);
  expect(screen.queryByRole("separator")).toBeNull();
  await waitFor(() => expect(one).toHaveAttribute("aria-selected", "true"));
  expect(view(team).dataset.away).toBe("no");
  expect(view(board).dataset.away).toBe("yes");
  expect(screen.getByRole("tabpanel", { name: "DEMO Team" })).toContainElement(view(team));
  await user.click(two);
  expect(two).toHaveAttribute("aria-selected", "true");
  expect(used()).toBe(board);
  expect([view(team).dataset.away, view(board).dataset.away]).toEqual(["yes", "no"]);
  // The arrow keys move between the tabs.
  two.focus();
  await user.keyboard("{ArrowLeft}");
  expect(one).toHaveAttribute("aria-selected", "true");
  expect(one).toHaveFocus();
  // Nothing was drawn again.
  expect([view(team).dataset.mount, view(board).dataset.mount]).toEqual(["1", "1"]);
  // On a phone the third opens as a tab of its own.
  await user.click(within(screen.getByRole("tabpanel", { name: "DEMO Team" })).getByRole("button", { name: "Open beside" }));
  await user.click(within(screen.getByRole("group", { name: "Open beside" })).getByRole("button", { name: "DEMO Plan" }));
  expect(within(tabs).getAllByRole("tab").map((t) => t.textContent)).toEqual(["DEMO Team", "DEMO Plan", "DEMO Board"]);
  expect(within(tabs).getByRole("tab", { name: "DEMO Plan" })).toHaveAttribute("aria-selected", "true");
});

it("shows a dashboard a page opens in the pane that has it, which takes the page's focus, and leaves the other as it was", async () => {
  wide(1440);
  const user = userEvent.setup();
  render(<Host start={[team, board]} />);
  await screen.findByTestId(`view-${board}`);
  expect(view(board).dataset.focusAsk).toBe("0");
  await user.click(within(view(team)).getByRole("button", { name: "page opens a2" }));
  expect(address()).toBe(`${team}+${board}`);
  expect(used()).toBe(board);
  expect(view(board).dataset.focusAsk).toBe("1");
  expect(view(team).dataset.focusAsk).toBe("0");
  expect(screen.getByRole("heading", { name: "DEMO Board" })).toHaveFocus();
  expect([view(team).dataset.mount, view(board).dataset.mount]).toEqual(["1", "1"]);
  // One open in no pane opens in the pane the press came from, in its place, as a single dashboard always did.
  await user.click(within(view(team)).getByRole("button", { name: "page opens a3" }));
  expect(address()).toBe(`${plan}+${board}`);
  expect(used()).toBe(plan);
});

it("counts a press in a pane's page as using that pane, even when the app takes the focus back from its frame at once (a page that reads tilt)", async () => {
  wide(1440);
  render(<Host start={[team, board]} />);
  await screen.findByTestId(`view-${board}`);
  await waitFor(() => expect(used()).toBe(team));
  // A press in the second pane's page: the focus goes into its frame and the window blurs. The page reads tilt, so the
  // app's document takes the focus back before the next task.
  const frame = view(board).appendChild(document.createElement("iframe"));
  frame.focus();
  act(() => void window.dispatchEvent(new Event("blur")));
  screen.getByRole("heading", { name: "DEMO Team" }).focus();
  await waitFor(() => expect(used()).toBe(board));
});

it("opens a page's dashboard in place of its own with one pane, as always", async () => {
  wide(1440);
  const user = userEvent.setup();
  render(<Host start={[team]} />);
  await user.click(within(await screen.findByTestId(`view-${team}`)).getByRole("button", { name: "page opens a2" }));
  expect(address()).toBe(board);
  await screen.findByTestId(`view-${board}`);
  expect(dashboardStarId(board)).toContain(board);
});

it("says which dashboard in a pane can't be read, and still closes it", async () => {
  wide(1440);
  const user = userEvent.setup();
  const gone = "abcdabcd-0000-4000-8000-0000000000ff";
  render(<Host start={[team, gone]} />);
  expect(await screen.findByText("This dashboard isn’t saved any more, or this login can’t read it.")).toBeInTheDocument();
  await act(async () => {});
  await user.click(screen.getByRole("button", { name: "Close Dashboard" }));
  expect(address()).toBe(team);
});

// Open the ticket and Approve on Agent Team open the board at a ticket. With that board open in another pane, the
// ticket is the board's focus there (held for it, its page asked again, each press one more ask), and the pressing pane
// stays as it was; with the board in no pane, the board opens at the ticket in the pressing pane's place.
it("shows a ticket a page names on the board open beside in the board's pane, again on each press, and leaves the pressing pane as it was", async () => {
  wide(1440);
  const user = userEvent.setup();
  const openStar = vi.fn();
  render(<Host start={[team, board]} openStar={openStar} />);
  await screen.findByTestId(`view-${board}`);
  for (const n of [1, 2, 3]) {
    await user.click(within(view(team)).getByRole("button", { name: "page opens the ticket on a2" }));
    expect(view(board).dataset.focusAsk).toBe(String(n));
    expect(takeFocus(board)).toBe(ticket);
    expect(used()).toBe(board);
    expect(screen.getByRole("heading", { name: "DEMO Board" })).toHaveFocus();
  }
  expect(view(team).dataset.focusAsk).toBe("0");
  expect(openStar).not.toHaveBeenCalled();
  expect(address()).toBe(`${team}+${board}`);
  expect([view(team).dataset.mount, view(board).dataset.mount]).toEqual(["1", "1"]);
});

it("opens the board at a ticket in the pressing pane's place where the board is in no pane: one pane, or another beside", async () => {
  wide(1440);
  const user = userEvent.setup();
  const openStar = vi.fn();
  const { unmount } = render(<Host start={[team]} openStar={openStar} />);
  await user.click(within(await screen.findByTestId(`view-${team}`)).getByRole("button", { name: "page opens the ticket on a2" }));
  // One pane: the board in its place, its next frame to take the ticket (held for it).
  expect(address()).toBe(board);
  await screen.findByTestId(`view-${board}`);
  expect(takeFocus(board)).toBe(ticket);
  unmount();
  render(<Host start={[team, plan]} openStar={openStar} />);
  await screen.findByTestId(`view-${plan}`);
  await user.click(within(view(team)).getByRole("button", { name: "page opens the ticket on a2" }));
  // Another dashboard beside: the board takes the pressing pane's place; the other stays as it was.
  expect(address()).toBe(`${board}+${plan}`);
  await screen.findByTestId(`view-${board}`);
  expect(takeFocus(board)).toBe(ticket);
  expect(used()).toBe(board);
  expect([view(plan).dataset.mount, view(plan).dataset.focusAsk]).toEqual(["1", "0"]);
  expect(openStar).not.toHaveBeenCalled();
});

// Full screen with dashboards open: the whole view fills the screen, every pane in it at its share, the same frames
// (never mounted again); leaving puts it back where it was, at the same widths.
it("fills the screen with the whole view on Full screen, every pane at its share, and puts it back as it was on leaving", async () => {
  wide(1440);
  const user = userEvent.setup();
  const asked = vi.fn();
  render(<Host start={[team, board]} fullScreen={asked} />);
  await screen.findByTestId(`view-${board}`);
  const widths = () => ["DEMO Team", "DEMO Board"].map((t) => screen.getByRole("region", { name: t }).style.flex);
  const before = widths();
  const [one, two] = [view(team).closest("section")!, view(board).closest("section")!];
  const top = document.querySelector(".dashboards-open-top")!;
  for (const [press, leave] of [
    [two, two],
    [one, two],
  ] as const) {
    await user.click(within(press).getByRole("button", { name: "Full screen" }));
    expect(fullNow()).not.toBe("");
    expect(asked).toHaveBeenCalledTimes(press === two ? 1 : 2);
    // The whole view: both panes in it, side by side at the shares they had, each in reach, the bar too.
    const whole = screen.getByRole("region", { name: "Open dashboards, full screen" });
    expect(whole).toHaveAttribute("data-full");
    expect(whole).toContainElement(one);
    expect(whole).toContainElement(two);
    expect(widths()).toEqual(before);
    expect(one).not.toHaveAttribute("inert");
    expect(two).not.toHaveAttribute("inert");
    expect([view(team).dataset.away, view(board).dataset.away]).toEqual(["no", "no"]);
    expect(screen.getByRole("separator")).not.toHaveAttribute("inert");
    expect(top).toHaveAttribute("inert");
    // Its place is held, so the place under it keeps its length and its scroll.
    expect(whole.previousElementSibling).toHaveClass("pane-hold");
    // Each pane's control leaves it; none opens beside or closes meanwhile; the pressed one has the keyboard focus.
    expect(within(one).getByRole("button", { name: "Exit full screen" })).toBeInTheDocument();
    expect(within(two).getByRole("button", { name: "Exit full screen" })).toBeInTheDocument();
    expect(within(press).getByRole("button", { name: "Exit full screen" })).toHaveFocus();
    expect(screen.queryByRole("button", { name: "Open beside" })).toBeNull();
    expect(screen.queryByRole("button", { name: /^Close/ })).toBeNull();
    expect(screen.getAllByTestId(`view-${board}`)).toHaveLength(1);
    await user.click(within(leave).getByRole("button", { name: "Exit full screen" }));
    expect(fullNow()).toBe("");
    expect(document.querySelector(".dashboards-open")).not.toHaveAttribute("data-full");
    expect(document.querySelector(".pane-hold")).toBeNull();
    expect(widths()).toEqual(before);
    expect(top).not.toHaveAttribute("inert");
    expect(within(leave).getByRole("button", { name: "Full screen" })).toHaveFocus();
    // Nothing was mounted again, on either side, in either round.
    expect([view(team).dataset.mount, view(board).dataset.mount]).toEqual(["1", "1"]);
    expect(address()).toBe(`${team}+${board}`);
  }
});

it("keeps the tabs in full screen on a phone, each tab as it was, and gives them back as they were", async () => {
  wide(390);
  const user = userEvent.setup();
  render(<Host start={[team, board]} />);
  const tabs = await screen.findByRole("tablist", { name: "Open dashboards" });
  await waitFor(() => expect(within(tabs).getByRole("tab", { name: "DEMO Team" })).toHaveAttribute("aria-selected", "true"));
  const pane = view(team).closest("section")!;
  await user.click(within(pane).getByRole("button", { name: "Full screen" }));
  const whole = screen.getByRole("region", { name: "Open dashboards, full screen" });
  expect(whole).toContainElement(tabs);
  expect(tabs).not.toHaveAttribute("inert");
  // The tabs still choose: the other shows, the first is kept as it was.
  await user.click(within(tabs).getByRole("tab", { name: "DEMO Board" }));
  expect([view(team).dataset.away, view(board).dataset.away]).toEqual(["yes", "no"]);
  await user.click(within(tabs).getByRole("tab", { name: "DEMO Team" }));
  await user.click(within(pane).getByRole("button", { name: "Exit full screen" }));
  expect(document.querySelector(".dashboards-open")).not.toHaveAttribute("data-full");
  expect(within(tabs).getByRole("tab", { name: "DEMO Team" })).toHaveAttribute("aria-selected", "true");
  expect([view(team).dataset.away, view(board).dataset.away]).toEqual(["no", "yes"]);
  expect([view(team).dataset.mount, view(board).dataset.mount]).toEqual(["1", "1"]);
});

it("stays full screen when a page's mark shows another pane, or opens a dashboard in a pane's place", async () => {
  wide(1440);
  const user = userEvent.setup();
  const asked = vi.fn();
  render(<Host start={[team, board]} fullScreen={asked} />);
  await screen.findByTestId(`view-${board}`);
  await user.click(within(view(team).closest("section")!).getByRole("button", { name: "Full screen" }));
  expect(fullNow()).toBe(team);
  // A ticket on the board beside, and a dashboard open beside: shown in that pane, the view full screen still.
  await user.click(within(view(team)).getByRole("button", { name: "page opens the ticket on a2" }));
  expect(view(board).dataset.focusAsk).toBe("1");
  takeFocus(board);
  await user.click(within(view(team)).getByRole("button", { name: "page opens a2" }));
  expect(view(board).dataset.focusAsk).toBe("2");
  expect(fullNow()).toBe(team);
  expect(asked).toHaveBeenCalledTimes(1);
  // Open in no pane from the pane App's full screen names: it takes that pane's place, and is named instead.
  await user.click(within(view(team)).getByRole("button", { name: "page opens a3" }));
  expect(address()).toBe(`${plan}+${board}`);
  expect(fullNow()).toBe(plan);
  await screen.findByTestId(`view-${plan}`);
  expect(document.querySelector(".dashboards-open")).toHaveAttribute("data-full");
  expect(view(board).dataset.mount).toBe("1");
});
