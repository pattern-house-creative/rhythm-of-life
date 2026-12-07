import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, expect, it, vi } from "vitest";
import DashboardView from "../src/DashboardView";
import { dashboardCache } from "../src/dashboardCache";
import type { Dashboard } from "../src/dashboards";
import { createDemoDashboards } from "../src/demoDashboards";
import type { GraphSession } from "../src/liveGraph";

// A dashboard that was deleted or can't be read says so, with a way to ask again that needs no other page.
afterEach(() => dashboardCache.clear());

it("says the dashboard is unavailable and reads it again from Try again, which keeps the keyboard", async () => {
  const user = userEvent.setup();
  const boards = createDemoDashboards();
  const { id, version } = boards.list()[0];
  let answer: (d: Dashboard | null) => void = () => undefined;
  const dashboard = vi.fn(async (): Promise<Dashboard | null> => null);
  const session = {
    dashboard,
    dashboardData: async () => boards.data(id, version),
  } as unknown as GraphSession;
  render(<DashboardView id={id} session={session} onOpenStar={() => undefined} bare />);
  expect(await screen.findByRole("heading", { name: "Dashboard unavailable" })).toBeInTheDocument();
  expect(screen.getByRole("status")).toHaveTextContent("It may have been deleted, or it can’t be read right now.");
  // Asked again and still not there: one read for one tap, however often it is tapped, and the same screen throughout.
  dashboard.mockImplementation(() => new Promise((done) => (answer = done)));
  await user.click(screen.getByRole("button", { name: "Try again" }));
  const trying = screen.getByRole("button", { name: "Trying…" });
  expect(trying).toHaveFocus();
  await user.click(trying);
  expect(dashboard).toHaveBeenCalledTimes(2);
  answer(null);
  expect(await screen.findByRole("button", { name: "Try again" })).toHaveFocus();
  // It is back: its page takes the screen's place.
  await user.keyboard("{Enter}");
  expect(dashboard).toHaveBeenCalledTimes(3);
  answer(boards.get(id, version)!);
  await waitFor(() => expect(screen.queryByText("Dashboard unavailable")).toBeNull());
  expect(document.querySelector("iframe.dashboard-frame")).not.toBeNull();
});
