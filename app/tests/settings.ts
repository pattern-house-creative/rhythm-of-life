import { screen, within } from "@testing-library/react";
import type userEvent from "@testing-library/user-event";
import type { SettingsProps } from "../src/Settings";
import { vi } from "vitest";

export async function openSettings(user: ReturnType<typeof userEvent.setup>, section?: string) {
  await user.click(await screen.findByRole("button", { name: "Settings" }));
  if (section)
    await user.click(within(await screen.findByRole("region", { name: "Settings" })).getByRole("link", { name: new RegExp("^" + section) }));
}

export function settingsProps(data: SettingsProps["data"], section: SettingsProps["section"]): SettingsProps {
  return { section, data, state: "ready", go: vi.fn(), setState: vi.fn(), paused: false, setPaused: vi.fn(),
    idleReturn: true, setIdleReturn: vi.fn(), automaticLinks: true, setAutomaticLinks: vi.fn(), workItems: true,
    layout: "corners", setLayout: vi.fn(), arranged: false, home: { dashboard: null, onRestore: vi.fn() }, dashboardCount: 0 };
}
