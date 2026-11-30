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
