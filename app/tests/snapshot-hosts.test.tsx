import { fireEvent, render, screen, within } from "@testing-library/react";
import { afterEach, beforeAll, beforeEach, expect, it, vi } from "vitest";
import { createDemoDashboards } from "../src/demoDashboards";
import { dashboardCache } from "../src/dashboardCache";
import DashboardView from "../src/DashboardView";
import { FullScreen } from "../src/FullScreen";
import { demoInstance, setInstance } from "../src/instance";
import { resetSharing } from "../src/sharingStore";

// Where Snapshot is offered (design 6.7): in a dashboard's settings menu wherever the host offers Share, whether or not
// sharing is on (the demo has it off), and never where the host gives none (Studio, the launcher's native reader).
// Opening it asks nothing of any server (the lane's browser sweep counts a whole snapshot's requests). Everything is
// made up.

vi.mock("../src/App", () => ({ default: () => <p>Home app</p> }));
beforeAll(async () => {
  await import("../src/DashboardView");
}, 30000);
beforeEach(() => {
  setInstance({ ...demoInstance });
  resetSharing();
});
afterEach(() => {
  resetSharing();
  dashboardCache.clear();
  vi.unstubAllGlobals();
});

const boards = createDemoDashboards();
const [demo] = boards.list();
const id = demo.id;
const session = () => ({
  dashboard: vi.fn(async () => boards.get(id)!),
  dashboardData: vi.fn(async () => boards.data(id)!),
});
async function openMenu() {
  fireEvent.click(await screen.findByRole("button", { name: /^Dashboard settings/ }));
  return screen.findByRole("group", { name: "Dashboard settings" });
}

it("offers Snapshot where the host offers Share, with sharing off, and opening it asks no server anything", async () => {
  const requests = vi.fn(async (..._args: unknown[]) => {
    throw new Error("Not answered here");
  });
  vi.stubGlobal("fetch", requests);
  render(<DashboardView id={id} session={session() as never} onOpenStar={() => {}} openShare={vi.fn()} />);
  const menu = await openMenu();
  expect(within(menu).queryByRole("button", { name: /Share/ })).toBeNull();
  // The reader's own reads (its controls) are done; opening Snapshot adds none.
  await new Promise((r) => setTimeout(r, 50));
  const before = requests.mock.calls.length;
  fireEvent.click(within(menu).getByRole("button", { name: "Snapshot" }));
  const sheet = within(menu).getByRole("region", { name: "Snapshot of this dashboard" });
  expect(within(sheet).getByRole("radio", { name: /Phone/ })).toBeChecked();
  expect(within(sheet).queryByText(/history will note/)).toBeNull();
  await new Promise((r) => setTimeout(r, 50));
  expect(requests.mock.calls.length).toBe(before);
  expect(requests.mock.calls.map((c) => String((c as unknown[])[0]))).not.toContain("/api/sharing");
});

it("offers no Snapshot where the host gives no Share: Studio's host, or the launcher's native reader", async () => {
  const { unmount } = render(<DashboardView id={id} session={session() as never} onOpenStar={() => {}} />);
  expect(screen.queryByRole("button", { name: /^Dashboard settings/ })).toBeNull();
  unmount();
  render(
    <FullScreen id={id} title="Race Week" session={session() as never} exit={() => {}} onOpenStar={() => {}}
      nativeReader openShare={vi.fn()} />,
  );
  await screen.findByTitle(/dashboard$/);
  const gear = screen.queryByRole("button", { name: /^Dashboard settings/ });
  if (gear) fireEvent.click(gear);
  expect(screen.queryByRole("button", { name: "Snapshot" })).toBeNull();
});
