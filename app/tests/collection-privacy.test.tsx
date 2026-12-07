import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { expect, it, vi } from "vitest";
import { CollectionPrivacy } from "../src/CollectionPrivacy";
import type { MemoryTools } from "../src/memoryScreen";
import { project, uuid } from "./memoryFake";

function open(taking = false) {
  const p = project(1, "DEMO shelf", { scope: taking ? "shared" : "private" });
  const plan = {
    id: p.id,
    name: p.name,
    scope: taking ? "private" : "shared",
    basis: "a".repeat(64),
    blockers: [],
    items: [2, 3].map((n) => ({
      id: uuid(n),
      title: `DEMO item ${n}`,
      kind: "memory",
      direct: true,
      claim: taking,
      revision: 1,
      reason: null,
    })),
  };
  const call = vi.fn(async (args: Record<string, unknown>) =>
    args.op === "project_privacy_preview" ? plan : null,
  );
  const tools: MemoryTools = {
    call: call as MemoryTools["call"],
    quiet: vi.fn(),
    say: vi.fn(),
    open: vi.fn(),
    saved: vi.fn(),
    waiting: vi.fn(),
    sharing: true,
    settings: null,
    layer: { current: null },
  };
  const refresh = vi.fn(async () => {});
  render(<CollectionPrivacy project={p} tools={tools} refresh={refresh} />);
  return { call, plan, refresh };
}

it("shares the name alone by default and resets the selection on cancel or a refused confirmation", async () => {
  const { call, plan, refresh } = open();
  const preview = () =>
    userEvent.click(
      screen.getByRole("button", { name: "Preview sharing with Household" }),
    );
  await preview();
  const [first, second] = screen.getAllByRole("checkbox");
  expect(first).not.toBeChecked();
  expect(second).not.toBeChecked();
  await userEvent.click(first);
  await userEvent.click(screen.getByRole("button", { name: "Cancel" }));
  await preview();
  await userEvent.click(
    screen.getByRole("button", { name: "Share collection name only" }),
  );
  expect(call).toHaveBeenLastCalledWith({
    op: "project_privacy_confirm",
    id: plan.id,
    scope: "shared",
    basis: plan.basis,
    selected: [],
  });
  expect(refresh).toHaveBeenCalledOnce();
  await preview();
  await userEvent.click(
    screen.getByRole("checkbox", { name: "Share DEMO item 3" }),
  );
  await userEvent.click(
    screen.getByRole("button", { name: "Share collection and 1 selected" }),
  );
  expect(call.mock.lastCall?.[0].selected).toEqual([uuid(3)]);
});

it("requires a separate explicit claim for every named authorless item", async () => {
  const { call } = open(true);
  await userEvent.click(
    screen.getByRole("button", { name: "Preview move to Private" }),
  );
  const confirm = screen.getByRole("button", {
    name: "Confirm move to Private",
  });
  expect(confirm).toBeDisabled();
  await userEvent.click(
    screen.getByRole("checkbox", { name: "Claim DEMO item 2" }),
  );
  expect(confirm).toBeDisabled();
  await userEvent.click(
    screen.getByRole("checkbox", { name: "Claim DEMO item 3" }),
  );
  await userEvent.click(confirm);
  expect(call.mock.lastCall?.[0].selected).toEqual([uuid(2), uuid(3)]);
});
