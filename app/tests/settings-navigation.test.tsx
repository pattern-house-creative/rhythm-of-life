import { act, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { expect, it, vi } from "vitest";
import App from "../src/App";
import { openSettings } from "./settings";

const RealChannel = globalThis.BroadcastChannel;

it("returns to a filtered dashboard list and can reload and traverse its direct address", async () => {
  const user = userEvent.setup();
  let mounted = render(<App />);
  await openSettings(user, "Dashboards");
  await user.type(await screen.findByRole("searchbox"), "training week");
  const row = await screen.findByRole("link", { name: /^Sample training week/ });
  const address = row.getAttribute("href")!;
  await user.click(row);
  await screen.findByRole("heading", { name: "Sample training week" });
  expect(location.hash).toBe(address);
  await act(async () => history.back());
  await waitFor(() => expect(screen.getByRole("searchbox")).toHaveValue("training week"));
  await act(async () => history.forward());
  await screen.findByRole("heading", { name: "Sample training week" });
  const entries = history.length;
  mounted.unmount();
  mounted = render(<App />);
  await screen.findByRole("heading", { name: "Sample training week" });
  expect(history.length).toBe(entries);
  await act(async () => history.back());
  await screen.findByRole("searchbox");
  await act(async () => history.back());
  await screen.findByRole("region", { name: "Settings" });
  mounted.unmount();
}, 30000);

it("closes Changed lately back to Sources with one Escape", async () => {
  const user = userEvent.setup();
  render(<App />);
  await openSettings(user, "Sources");
  const changed = await screen.findByRole("button", { name: "Open Changed lately" });
  await user.click(changed);
  const dialog = await screen.findByRole("dialog");
  await user.click(within(dialog).getByRole("heading", { name: "Changed lately" }));
  await user.keyboard("{Escape}");
  await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
  expect(location.hash).toBe("#/settings/sources");
  expect(changed).toBeVisible();
});

it("reloads a full-screen dashboard and returns to its reader in one Back", async () => {
  const user = userEvent.setup();
  let mounted = render(<App />);
  await openSettings(user, "Dashboards");
  await user.click(await screen.findByRole("link", { name: /^Sample training week/ }));
  await user.click(await screen.findByRole("button", { name: "Full screen", exact: true }));
  await screen.findByRole("region", { name: /full screen$/ });
  const entries = history.length;
  const trail = history.state.rhythmTrail;
  expect(new Set(trail).size).toBe(trail.length);
  mounted.unmount();
  mounted = render(<App />);
  await screen.findByRole("region", { name: /full screen$/ });
  expect(history.length).toBe(entries);
  await act(async () => history.back());
  await screen.findByRole("heading", { name: "Sample training week" });
  expect(screen.queryByRole("region", { name: /full screen$/ })).toBeNull();
  await act(async () => history.back());
  await screen.findByRole("searchbox");
  mounted.unmount();
}, 30000);

it("keeps an unfinished settings form mounted across two visibility cycles", async () => {
  vi.stubGlobal("BroadcastChannel", RealChannel);
  const user = userEvent.setup();
  render(<App />);
  await openSettings(user, "Home & this screen");
  const section = await screen.findByRole("region", { name: "Home & this screen settings" });
  const name = within(section).getByRole("textbox");
  await user.clear(name);
  await user.type(name, "Desk draft");
  const hidden = vi.spyOn(document, "hidden", "get");
  try {
    for (let pass = 0; pass < 2; pass++) {
      hidden.mockReturnValue(true);
      act(() => document.dispatchEvent(new Event("visibilitychange")));
      expect(document.documentElement).toHaveClass("privacy-curtain");
      hidden.mockReturnValue(false);
      await act(async () => document.dispatchEvent(new Event("visibilitychange")));
      await waitFor(() => expect(document.documentElement).not.toHaveClass("privacy-curtain"));
      expect(within(section).getByRole("textbox")).toBe(name);
      expect(name).toHaveValue("Desk draft");
      expect(location.hash).toBe("#/settings/home");
    }
  } finally { hidden.mockRestore(); }
});

// Dashboards side by side (docs/dev/screens.md): two demo dashboards open at one address, Back and Forward close and
// reopen the one opened beside, and a reload brings both back, each frame drawn once while they stay open.
it("opens a dashboard beside another at one address, steps through it with Back and Forward, and reloads it", async () => {
  const width = window.innerWidth;
  Object.defineProperty(window, "innerWidth", { value: 1440, configurable: true });
  try {
    const user = userEvent.setup();
    let mounted = render(<App />);
    await openSettings(user, "Dashboards");
    await user.click(await screen.findByRole("link", { name: /^Week at a glance/ }));
    await screen.findByRole("heading", { name: "Week at a glance" });
    const one = location.hash;
    await user.click(screen.getByRole("button", { name: "Open beside" }));
    await user.click(
      within(screen.getByRole("group", { name: "Open beside" })).getByRole("button", { name: /^Sample training week/ }),
    );
    const week = await screen.findByRole("region", { name: "Sample training week" });
    expect(location.hash).toBe(`${one}+00000000-0000-4000-8000-00000000d0a5`);
    const glance = screen.getByRole("region", { name: "Week at a glance" });
    const frame = glance.querySelector("iframe");
    expect(within(week).getByRole("heading", { name: "Sample training week" })).toHaveFocus();
    await act(async () => history.back());
    await waitFor(() => expect(screen.queryByRole("region", { name: "Sample training week" })).toBeNull());
    expect(location.hash).toBe(one);
    // The dashboard left open kept its frame.
    expect(document.querySelector("iframe")).toBe(frame);
    await act(async () => history.forward());
    await screen.findByRole("region", { name: "Sample training week" });
    expect(screen.getByRole("separator", { name: "Resize Week at a glance and Sample training week" })).toBeInTheDocument();
    const entries = history.length;
    mounted.unmount();
    mounted = render(<App />);
    await screen.findByRole("region", { name: "Sample training week" });
    expect(screen.getByRole("region", { name: "Week at a glance" })).toBeInTheDocument();
    expect(history.length).toBe(entries);
    await act(async () => history.back());
    await waitFor(() => expect(screen.queryByRole("region", { name: "Sample training week" })).toBeNull());
    await screen.findByRole("heading", { name: "Week at a glance" });
    await act(async () => history.back());
    await screen.findByRole("searchbox");
    mounted.unmount();
  } finally {
    Object.defineProperty(window, "innerWidth", { value: width, configurable: true });
  }
}, 30000);
