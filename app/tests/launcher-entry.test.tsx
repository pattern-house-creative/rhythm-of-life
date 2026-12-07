import { afterEach, beforeAll, expect, it, vi } from "vitest";
import { act, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { StrictMode } from "react";
import App from "../src/App";
import { withSampleHealth } from "./sampleHealth";
import { LiveScreen } from "../src/LiveScreen";
import { Studio } from "../src/Studio";
vi.mock("../src/LiveScreen", () => ({ LiveScreen: vi.fn(() => null) }));
vi.mock("../src/Studio", () => ({ Studio: vi.fn(() => null) }));
import type { GraphPage } from "../src/knowledge";

beforeAll(async () => {
  await import("../src/Explorer");
  await import("../src/DashboardView");
}, 30000);
afterEach(() => history.replaceState(null, "", "/"));

it("opens the actual built-in glucose panel without a saved-dashboard lookup", async () => {
  withSampleHealth();
  history.replaceState(null, "", "/#rhythm-launcher=builtin:glucose");
  const { container } = render(
    <StrictMode>
      <App launcher />
    </StrictMode>,
  );
  // The panel's code comes on demand, which takes more than a second on a busy computer.
  await waitFor(
    () => expect(container.querySelector(".glucose-panel")).not.toBeNull(),
    { timeout: 20000 },
  );
  expect(container.querySelector(".dashboard-frame")).toBeNull();
}, 30000);

it("opens an initial star in its reader under StrictMode instead of losing the entry during boot", async () => {
  const response = await fetch("/api/graph", {
    method: "POST",
    body: JSON.stringify({ operation: "discover" }),
    headers: { "content-type": "application/json" },
  });
  const graph = (await response.json()) as GraphPage;
  const star = graph.nodes.find((n) => n.resource.access.canRead)!;
  history.replaceState(
    null,
    "",
    `/#rhythm-launcher=star:${encodeURIComponent(star.id)}`,
  );
  render(
    <StrictMode>
      <App launcher />
    </StrictMode>,
  );
  expect(
    await screen.findByRole("region", { name: "Source reader" }),
  ).toBeInTheDocument();
  await waitFor(() => expect(location.hash).toBe(""));
  expect(LiveScreen).not.toHaveBeenCalled();
  expect(Studio).not.toHaveBeenCalled();
}, 30000);

it.each([
  ["sky", false],
  ["search", true],
])("opens place:%s as the sky, its search field ready to type: %s", async (id, typing) => {
  history.replaceState(null, "", `/#rhythm-launcher=place:${id}`);
  render(
    <StrictMode>
      <App launcher />
    </StrictMode>,
  );
  expect(await screen.findByRole("region", { name: "Knowledge explorer" })).toBeInTheDocument();
  await waitFor(() => expect(location.hash).toBe(""));
  const field = screen.getByRole("textbox", { name: "Search the sky" });
  if (typing) await waitFor(() => expect(field).toHaveFocus());
  else expect(field).not.toHaveFocus();
  // The launcher's bar is its own, outside the page: the web app's takes no room here.
  expect(document.documentElement).not.toHaveAttribute("data-phone-bar");
  expect(LiveScreen).not.toHaveBeenCalled();
}, 30000);

// The launcher gives each dashboard a card of its own when its address says so; an older one shows it in the sky's card.
it.each([
  ["a launcher with cards", "?openOriginal=1&cards=1", true],
  ["an older launcher", "?openOriginal=1", false],
])("opens a dashboard of the sky in %s", async (_name, search, card) => {
  history.replaceState(null, "", `/launcher.html${search}#rhythm-launcher=place:sky`);
  const asks = vi.spyOn(window, "open").mockReturnValue(null);
  try {
    const user = userEvent.setup();
    render(<App launcher />);
    const sky = await screen.findByRole("region", { name: "Knowledge explorer" });
    (await within(sky).findAllByRole("button", { name: "Explore Sample training week" }, { timeout: 10000 }))[0].focus();
    await user.keyboard("{Enter}");
    await user.click(within(sky).getByRole("button", { name: /Open dashboard/ }));
    if (!card) {
      expect(await screen.findByTitle("Sample training week dashboard", undefined, { timeout: 10000 })).toBeInTheDocument();
      expect(asks).not.toHaveBeenCalled();
      return;
    }
    expect(asks.mock.calls).toEqual([["/launcher.html?open=1#rhythm-launcher=dashboard:00000000-0000-4000-8000-00000000d0a5", "_self"]]);
    expect(screen.queryByTitle("Sample training week dashboard")).toBeNull();
    expect(within(sky).getByRole("heading", { name: "Sample training week" })).toBeInTheDocument();
  } finally {
    asks.mockRestore();
  }
}, 30000);

it("opens place:memories on its own, with no sky or explorer panel behind it", async () => {
  history.replaceState(null, "", "/#rhythm-launcher=place:memories");
  render(
    <StrictMode>
      <App launcher />
    </StrictMode>,
  );
  expect(await screen.findByRole("region", { name: "Memories" })).toBeInTheDocument();
  expect(screen.queryByRole("region", { name: "Knowledge explorer" })).toBeNull();
  expect(document.querySelector(".app")).toHaveClass("view-explore");
}, 30000);

it("shows a retryable missing-star error and cancels an interrupted entry", async () => {
  history.replaceState(null, "", "/#rhythm-launcher=star:missing-fixture");
  const original = globalThis.fetch;
  const user = userEvent.setup();
  const mounted = render(<App launcher />);
  expect(await screen.findByText("Star unavailable")).toBeInTheDocument();
  let release: ((r: Response) => void) | undefined;
  vi.stubGlobal(
    "fetch",
    vi.fn((url: string, init?: RequestInit) => {
      if (url === "/api/graph" && String(init?.body).includes('"neighbors"'))
        return new Promise<Response>((r) => {
          release = r;
        });
      return original(url, init);
    }),
  );
  await user.click(screen.getByRole("button", { name: "Try again" }));
  await waitFor(() => expect(release).toBeDefined());
  mounted.unmount();
  release!(
    new Response(
      JSON.stringify({
        nodes: [],
        edges: [],
        cursors: {},
        nextCursor: null,
        completeness: "complete",
        issues: [],
      }),
    ),
  );
  expect(location.hash).toContain("missing-fixture");
}, 30000);

it("opens a dashboard entry through the existing full-screen sandbox", async () => {
  history.replaceState(
    null,
    "",
    "/#rhythm-launcher=dashboard:00000000-0000-4000-8000-00000000d0a5",
  );
  render(<App launcher />);
  const frame = await screen.findByTitle("Sample training week dashboard");
  expect(frame.getAttribute("sandbox")).toBe("allow-scripts allow-forms");
  expect(frame.closest(".full-screen")).toHaveClass("native-reader");
  // Reading, nothing but the page and its freshness line: the gear sits at the top, above the page,
  // and unfolds the switch in place.
  expect(screen.queryByRole("switch", { name: "Allow edits" })).toBeNull();
  const edit = screen.getByRole("button", { name: "Dashboard settings" });
  expect(edit.closest(".dashboard-top")).not.toBeNull();
  expect(
    edit.compareDocumentPosition(frame) & Node.DOCUMENT_POSITION_FOLLOWING,
  ).toBeTruthy();
  const user = userEvent.setup();
  await user.click(edit);
  const allow = screen.getByRole("switch", { name: "Allow edits" });
  expect(allow).toHaveAccessibleDescription(/training log/i);
  expect(allow).toHaveAttribute("aria-checked", "false");
  await user.click(allow);
  await waitFor(() => expect(allow).toHaveAttribute("aria-checked", "true"));
  const hidden = vi.spyOn(document, "hidden", "get");
  try {
    for (let pass = 0; pass < 2; pass++) {
      hidden.mockReturnValue(true);
      act(() => document.dispatchEvent(new Event("visibilitychange")));
      // The launcher's reader is never covered (launcherPage.tsx): it comes back as it was left, checked behind.
      expect(document.documentElement).not.toHaveClass("privacy-curtain");
      expect(frame.isConnected).toBe(true);
      expect(document.querySelector("main.boot")).toBeNull();
      hidden.mockReturnValue(false);
      await act(async () => document.dispatchEvent(new Event("visibilitychange")));
      expect(screen.getByTitle("Sample training week dashboard")).toBe(frame);
      expect(allow).toHaveAttribute("aria-checked", "true");
    }
    // Without signal it stays too, and comes back by itself.
    for (const signal of ["offline", "online"]) {
      await act(async () => window.dispatchEvent(new Event(signal)));
      expect(screen.getByTitle("Sample training week dashboard")).toBe(frame);
      expect(allow).toHaveAttribute("aria-checked", "true");
    }
  } finally { hidden.mockRestore(); }
  // Folded away again, the button still says edits are on.
  await user.click(edit);
  expect(
    screen.getByRole("button", { name: "Dashboard settings, edits on" }),
  ).toHaveClass("edits-on");
  await user.click(edit);
  const reopened = screen.getByRole("switch", { name: "Allow edits" });
  await user.click(reopened);
  await waitFor(() => expect(reopened).toHaveAttribute("aria-checked", "false"));
  expect(
    screen.queryByRole("button", { name: "Exit full screen" }),
  ).not.toBeInTheDocument();
  expect(document.querySelector(".full-screen-wake")).toBeNull();
  // Touch/focus must not bring back a control that covers the dashboard.
  window.dispatchEvent(new Event("pointerdown"));
  window.dispatchEvent(new Event("blur"));
  expect(document.querySelector(".full-screen-bar")).toBeNull();
}, 30000);

it("keeps ordinary web screen behavior outside the native entry", async () => {
  render(<App />);
  await waitFor(() => expect(LiveScreen).toHaveBeenCalled());
  expect(Studio).toHaveBeenCalled();
}, 30000);
