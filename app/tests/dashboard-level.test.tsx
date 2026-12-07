import { fireEvent, render, screen } from "@testing-library/react";
import { expect, it, vi } from "vitest";
import { LevelBadge, LevelSheet } from "../src/DashboardLevel";
import { levelDone, levelSentence } from "../src/levelWords";

// A dashboard's level (docs/dev/family-accounts.md section 7), as the engine sends it with memory scopes on. Fictional
// people: alex and sam.
const base = { version: 3, owner: null, household: null, moved: null };

it("shows nothing for a dashboard with no level, as every dashboard has with scopes off", () => {
  const { container } = render(
    <>
      <LevelBadge dashboard={{ version: 1 }} />
      <LevelSheet dashboard={{ version: 1 }} step={vi.fn()} disabled={false} />
    </>,
  );
  expect(container.innerHTML).toBe("");
});

it("offers its owner Share with Household of the version open, and a newer one waiting for confirm", () => {
  const step = vi.fn(async () => {});
  const mine = { ...base, level: "private" as const, owner: "alex" };
  const { rerender } = render(<LevelSheet dashboard={mine} step={step} disabled={false} />);
  expect(screen.getByText("Private")).toBeTruthy();
  fireEvent.click(screen.getByRole("button", { name: "Share version 3 with Household" }));
  expect(step).toHaveBeenCalledWith("household", 3);
  // Shared at 2, version 3 waits for the owner's confirm: open, it is shared the same way.
  const waiting = {
    ...mine,
    level: "household" as const,
    household: { version: 2, sharedAt: "2026-12-01T10:00:00Z", waiting: 3 },
  };
  rerender(<LevelSheet dashboard={waiting} step={step} disabled={false} />);
  expect(screen.getByText(/still reads version 2/)).toBeTruthy();
  fireEvent.click(screen.getByRole("button", { name: "Share version 3 with Household" }));
  expect(step).toHaveBeenLastCalledWith("household", 3);
  fireEvent.click(screen.getByRole("button", { name: "Make private" }));
  expect(step).toHaveBeenLastCalledWith("private");
  // Another version open: told to open the waiting one.
  rerender(<LevelSheet dashboard={{ ...waiting, version: 2 }} step={step} disabled={false} />);
  expect(screen.getByText(/open it to share it/)).toBeTruthy();
});

it("asks before moving a Household dashboard into the person's Private", () => {
  const step = vi.fn(async () => {});
  const dashboard = { ...base, level: "guests" as const, privateMove: { notice: true, endingGuestShares: 1 } };
  const { rerender } = render(<LevelSheet dashboard={dashboard} step={step} disabled={false} />);
  fireEvent.click(screen.getByRole("button", { name: "Make private…" }));
  expect(step).not.toHaveBeenCalled();
  expect(screen.getByText(/told for 14 days/)).toBeTruthy();
  expect(screen.getByText(/1 guest share will end/)).toBeTruthy();
  fireEvent.click(screen.getByRole("button", { name: "Make private" }));
  expect(step).toHaveBeenCalledWith("private");
  rerender(<LevelSheet dashboard={{ ...dashboard, privateMove: { notice: false, endingGuestShares: 0 } }} step={step} disabled={false} />);
  fireEvent.click(screen.getByRole("button", { name: "Make private…" }));
  expect(screen.getByText(/No guest shares will end/)).toBeTruthy();
  expect(screen.queryByText(/14 days/)).toBeNull();
});

it("offers nothing to change on a dashboard read through its owner's Household share", () => {
  const through = { ...base, level: "household" as const, owner: "alex", readAs: "owner" as const };
  render(<LevelSheet dashboard={through} step={vi.fn()} disabled={false} />);
  expect(screen.queryAllByRole("button")).toEqual([]);
  expect(levelSentence(through)).toMatch(/Only Alex changes it/);
  expect(levelSentence({ ...base, level: "guests", owner: "alex" })).toMatch(/guest link/);
});

it("says what a step came to", () => {
  const level = { id: "x", level: "household" as const, owner: "alex", householdVersion: 4 };
  expect(levelDone({ ok: true, level: { ...level, how: "confirmed" } })).toBe(
    "The Household reads version 4 now.",
  );
  expect(levelDone({ ok: false, reason: "Only its owner shares it." })).toBe("Only its owner shares it.");
});
