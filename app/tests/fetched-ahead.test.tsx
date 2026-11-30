import { Suspense, lazy } from "react";
import { act, render, screen } from "@testing-library/react";
import { expect, it, vi } from "vitest";
import { fetchedAhead } from "../src/fetchedAhead";

// A view whose code was fetched ahead renders on its first render, with no fallback in between (the explorer's first
// tap, App.tsx); one not fetched yet loads as lazy always did, through its fallback. Fictional views only.
const View = () => <p>DEMO view</p>;

it("renders a view fetched ahead at once, and one not fetched through its fallback", async () => {
  const ahead = fetchedAhead(async () => ({ default: View }));
  await ahead.fetch();
  const Ready = lazy(ahead.now);
  render(
    <Suspense fallback={<p>Opening…</p>}>
      <Ready />
    </Suspense>,
  );
  expect(screen.getByText("DEMO view")).toBeInTheDocument();
  expect(screen.queryByText("Opening…")).not.toBeInTheDocument();
});

it("loads a view not fetched yet as lazy does, once, and keeps it", async () => {
  const load = vi.fn(async () => ({ default: View }));
  const later = fetchedAhead(load);
  const Later = lazy(later.now);
  render(
    <Suspense fallback={<p>Opening…</p>}>
      <Later />
    </Suspense>,
  );
  expect(screen.getByText("Opening…")).toBeInTheDocument();
  await act(async () => {});
  expect(await screen.findByText("DEMO view")).toBeInTheDocument();
  // Kept: asking again calls back at once, and the code was loaded once.
  let got: unknown;
  void later.now().then((m) => (got = m));
  expect(got).toEqual({ default: View });
  expect(load).toHaveBeenCalledTimes(1);
});

it("lets a failed fetch load again later", async () => {
  const load = vi
    .fn<() => Promise<{ default: typeof View }>>()
    .mockRejectedValueOnce(new Error("offline"))
    .mockResolvedValue({ default: View });
  const flaky = fetchedAhead(load);
  await expect(flaky.fetch()).rejects.toThrow("offline");
  await expect(flaky.now()).resolves.toEqual({ default: View });
  expect(load).toHaveBeenCalledTimes(2);
});
