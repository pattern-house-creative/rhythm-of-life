import { act, waitFor } from "@testing-library/react";
import { expect, vi } from "vitest";
import type { Dashboard, DashboardData } from "../src/dashboards";
import { createDemoDashboards } from "../src/demoDashboards";

export const boards = createDemoDashboards();
// The demo's dashboard drawn as its page alone.
export const page = boards.list()[0];

// A household that answers by hand: each read waits until the test says, and every read is listed.
export function household(extra: Dashboard[] = []) {
  const asked: string[] = [];
  const answers = new Map<string, (value: unknown) => void>();
  const wait = <T>(key: string, value: () => T) =>
    new Promise<T>((resolve) => {
      asked.push(key);
      answers.set(key, () => resolve(value()));
    });
  const find = (id: string, version?: number) =>
    [...extra].find(
      (d) => d.id === id && (!version || d.version === version),
    ) ?? boards.get(id, version);
  const session = {
    dashboard: vi.fn((id: string, version?: number) =>
      wait(`version ${id} ${version ?? "latest"}`, () => find(id, version)),
    ),
    dashboardData: vi.fn(
      (
        id: string,
        version?: number,
        _signal?: AbortSignal,
        preview?: boolean,
      ) =>
        wait(
          `data ${id} ${version ?? "latest"}${preview ? " preview" : ""}`,
          () => {
            const d = find(id, version)!;
            return (
              boards.data(d.id, d.version) ??
              ({
                asOf: new Date().toISOString(),
                dashboard: { id: d.id, version: d.version },
                feeds: {},
              } satisfies DashboardData)
            );
          },
        ),
    ),
    dashboards: vi.fn(async () => [...boards.list(), ...extra]),
    retrieve: vi.fn(async (_operation: string, value: string) => ({
      nodes: value === "fixture:star" ? [{ id: value }] : [],
      edges: [],
    })) as never,
  };
  const answer = async (key: string) => {
    await waitFor(() => expect(answers.has(key)).toBe(true));
    await act(async () => answers.get(key)!(undefined));
  };
  return { session, asked, answer };
}
