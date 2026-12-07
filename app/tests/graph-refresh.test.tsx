import { act, renderHook } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import {
  readAgainOnReturn,
  returnRefreshMs,
  useKnowledge,
} from "../src/useKnowledge";
import { emptyGraph, type GraphSession } from "../src/liveGraph";
import { record } from "./synthetic";

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
});
const fixture = () => ({
  ...emptyGraph(),
  nodes: [record("fictional-memory")],
});
function source(): GraphSession {
  return {
    initial: emptyGraph(),
    refresh: vi.fn(async () => fixture()),
    retrieve: vi.fn(async () => ({ ...fixture(), cursors: {} })),
  };
}

it("rechecks a native collection sky on a quick return and drops the old graph while hidden", async () => {
  const session = source();
  const node = record("DEMO-native-memory");
  node.resource.identity.provider = "memory";
  vi.mocked(session.refresh).mockResolvedValueOnce({ ...emptyGraph(), nodes: [node] }).mockResolvedValue(emptyGraph());
  const hidden = vi.spyOn(document, "hidden", "get").mockReturnValue(false);
  const { result } = renderHook(() => useKnowledge(session));
  await act(async () => {});
  expect(result.current.page.nodes).toHaveLength(1);
  hidden.mockReturnValue(true);
  act(() => { document.dispatchEvent(new Event("visibilitychange")); });
  expect(result.current.page.nodes).toEqual([]);
  hidden.mockReturnValue(false);
  await act(async () => { document.dispatchEvent(new Event("visibilitychange")); });
  expect(session.refresh).toHaveBeenCalledTimes(2);
  expect(result.current.page.nodes).toEqual([]);
});

it("shows a valid graph before optional pins finish and ignores pins after access loss", async () => {
  let finish!: (pins: string[]) => void;
  const session = {
    ...source(),
    pins: vi.fn(
      () =>
        new Promise<string[]>((resolve) => {
          finish = resolve;
        }),
    ),
  };
  const { result } = renderHook(() => useKnowledge(session));
  await act(async () => {});
  expect(result.current.page.nodes).toHaveLength(1);
  expect(result.current.busy).toBe(false);
  act(() => window.dispatchEvent(new Event("observatory-access-lost")));
  await act(async () => finish(["fictional-memory"]));
  expect(result.current.page.nodes).toHaveLength(0);
  expect(result.current.pins).toEqual([]);
});

it("keeps Refresh, Discover and a search working while saved pins load, and applies them after", async () => {
  let finish!: (pins: string[]) => void;
  const session = {
    ...source(),
    pins: vi.fn(
      () =>
        new Promise<string[]>((resolve) => {
          finish = resolve;
        }),
    ),
  };
  const { result } = renderHook(() => useKnowledge(session));
  await act(async () => {});
  expect(result.current.busy).toBe(false);
  // The pins read is still out: the map's own reads go ahead.
  await act(async () => result.current.discoverMore());
  expect(session.retrieve).toHaveBeenCalledTimes(1);
  await act(async () => result.current.refresh());
  expect(session.refresh).toHaveBeenCalledTimes(2);
  // One pins read at a time.
  expect(session.pins).toHaveBeenCalledTimes(1);
  // A search result merges in; the saved pins still apply when they arrive.
  const found = record("fictional-found");
  act(() => result.current.accept({ ...emptyGraph(), nodes: [found] }));
  await act(async () => finish([found.id]));
  expect(result.current.pins).toEqual([found.id]);
  expect(result.current.page.nodes.map((n) => n.id)).toContain(found.id);
});

it("reads a pinned star the map's overview left out by id, at every refresh, and none it already holds", async () => {
  // docs/dev/sky-selection.md P3: a pin is always on the sky. The overview holds one star; the
  // pinned one comes from a neighbours read of its own, as a kept star does.
  const pinned = record("fictional-pinned");
  const held = record("fictional-memory").id;
  const session = {
    ...source(),
    pins: vi.fn(async () => [pinned.id, held]),
    retrieve: vi.fn(async (_operation: string, id: string) => ({
      ...emptyGraph(),
      nodes: id === pinned.id ? [pinned] : [],
      cursors: {},
    })),
  };
  const { result } = renderHook(() => useKnowledge(session));
  await act(async () => {});
  await act(async () => {});
  expect(result.current.page.nodes.map((n) => n.id).sort()).toEqual(
    [pinned.id, held].sort(),
  );
  // Only the pin the page lacked was read; the one on the overview was not.
  const reads = () => session.retrieve.mock.calls.map(([op, id]) => [op, id]);
  expect(reads()).toContainEqual(["neighbors", pinned.id]);
  expect(reads()).not.toContainEqual(["neighbors", held]);
  // A refresh brings back only the overview: the pin is read again and stays, and nothing else moves.
  const before = session.retrieve.mock.calls.length;
  await act(async () => result.current.refresh());
  expect(session.retrieve.mock.calls.length).toBe(before + 1);
  expect(result.current.page.nodes.map((n) => n.id).sort()).toEqual(
    [pinned.id, held].sort(),
  );
});

it("reads a pinned star the map lacks when the saved pins arrive after the map", async () => {
  let finish!: (pins: string[]) => void;
  const pinned = record("fictional-pinned-late");
  const session = {
    ...source(),
    pins: vi.fn(
      () =>
        new Promise<string[]>((resolve) => {
          finish = resolve;
        }),
    ),
    retrieve: vi.fn(async (_operation: string, id: string) => ({
      ...emptyGraph(),
      nodes: id === pinned.id ? [pinned] : [],
      cursors: {},
    })),
  };
  const { result } = renderHook(() => useKnowledge(session));
  await act(async () => {});
  expect(session.retrieve).not.toHaveBeenCalled();
  await act(async () => finish([pinned.id]));
  await act(async () => {});
  expect(session.retrieve).toHaveBeenCalledTimes(1);
  expect(result.current.page.nodes.map((n) => n.id)).toContain(pinned.id);
});

it("refreshes the authorized graph every 15 minutes, pauses hidden pages and coalesces restoration", async () => {
  vi.useFakeTimers();
  const hidden = vi.spyOn(document, "hidden", "get").mockReturnValue(false);
  const session = source();
  const { result } = renderHook(() => useKnowledge(session));
  await act(async () => {});
  expect(session.refresh).toHaveBeenCalledTimes(1);
  expect(result.current.page.nodes).toHaveLength(1);
  await act(async () => {
    await vi.advanceTimersByTimeAsync(899_999);
  });
  expect(session.refresh).toHaveBeenCalledTimes(1);
  await act(async () => {
    await vi.advanceTimersByTimeAsync(1);
  });
  expect(session.refresh).toHaveBeenCalledTimes(2);
  await act(async () => window.dispatchEvent(new Event("focus")));
  expect(session.refresh).toHaveBeenCalledTimes(2);
  hidden.mockReturnValue(true);
  const read = result.current.lastRefresh;
  act(() => document.dispatchEvent(new Event("visibilitychange")));
  // Paused, and the map kept as it was (the privacy curtain covers it), so the sky comes back where it was.
  expect(result.current.page.nodes).toHaveLength(1);
  expect(result.current.lastRefresh).toBe(read);
  await act(async () => {
    await vi.advanceTimersByTimeAsync(1_800_000);
  });
  expect(session.refresh).toHaveBeenCalledTimes(2);
  expect(result.current.page.nodes).toHaveLength(1);
  hidden.mockReturnValue(false);
  await act(async () => {
    document.dispatchEvent(new Event("visibilitychange"));
    window.dispatchEvent(new Event("pageshow"));
    window.dispatchEvent(new Event("focus"));
  });
  expect(session.refresh).toHaveBeenCalledTimes(3);
});

it("reads the map again on return only once it is two minutes old or after a failed read, and on coming back online", async () => {
  vi.useFakeTimers();
  const hidden = vi.spyOn(document, "hidden", "get").mockReturnValue(false);
  const online = vi.spyOn(navigator, "onLine", "get").mockReturnValue(true);
  const session = source();
  const { result } = renderHook(() => useKnowledge(session));
  await act(() => vi.advanceTimersByTimeAsync(0));
  expect(session.refresh).toHaveBeenCalledTimes(1);
  const away = async (ms: number) => {
    hidden.mockReturnValue(true);
    act(() => document.dispatchEvent(new Event("visibilitychange")));
    await act(() => vi.advanceTimersByTimeAsync(ms));
    hidden.mockReturnValue(false);
    await act(async () => {
      document.dispatchEvent(new Event("visibilitychange"));
      window.dispatchEvent(new Event("pageshow"));
    });
  };
  // Back within two minutes of the last good read: the map is shown as it was, and not read.
  await away(60_000);
  await away(59_000);
  expect(session.refresh).toHaveBeenCalledTimes(1);
  expect(result.current.page.nodes).toHaveLength(1);
  expect(readAgainOnReturn({ at: 0, failed: false }, returnRefreshMs)).toBe(false);
  expect(readAgainOnReturn({ at: 0, failed: false }, returnRefreshMs + 1)).toBe(true);
  // Older than that: read once on return.
  await away(1_001);
  expect(session.refresh).toHaveBeenCalledTimes(2);
  await away(1_000);
  expect(session.refresh).toHaveBeenCalledTimes(2);
  // A read that failed is read again on return, however recent the last good one.
  vi.mocked(session.refresh).mockRejectedValueOnce(new Error("502"));
  await act(async () => result.current.refresh());
  expect(session.refresh).toHaveBeenCalledTimes(3);
  await away(1_000);
  expect(session.refresh).toHaveBeenCalledTimes(4);
  expect(result.current.error).toBeNull();
  // Coming back online reads the map again, a second after the last read at most, whatever its age.
  await act(() => vi.advanceTimersByTimeAsync(1_001));
  await act(async () => window.dispatchEvent(new Event("online")));
  expect(session.refresh).toHaveBeenCalledTimes(5);
  // Offline clears the map, and coming back online reads it again at once.
  online.mockReturnValue(false);
  act(() => window.dispatchEvent(new Event("offline")));
  expect(result.current.page.nodes).toHaveLength(0);
  online.mockReturnValue(true);
  await act(async () => window.dispatchEvent(new Event("online")));
  expect(session.refresh).toHaveBeenCalledTimes(6);
  expect(result.current.page.nodes).toHaveLength(1);
  // Nothing else moved: a quick return after it reads nothing, and the 15-minute refresh still comes.
  await away(1_000);
  expect(session.refresh).toHaveBeenCalledTimes(6);
  await act(() => vi.advanceTimersByTimeAsync(900_000));
  expect(session.refresh).toHaveBeenCalledTimes(7);
  // Lost access clears it, and no return reads it again.
  act(() => window.dispatchEvent(new Event("observatory-access-lost")));
  await away(200_000);
  expect(session.refresh).toHaveBeenCalledTimes(7);
  expect(result.current.page.nodes).toHaveLength(0);
});

it("keeps the map it read last through a failed refresh, clears it on access loss, and rejects late private responses", async () => {
  const session = source();
  const { result } = renderHook(() => useKnowledge(session));
  await act(async () => {});
  vi.mocked(session.refresh).mockRejectedValueOnce(
    new Error("source unavailable"),
  );
  await act(async () => result.current.refresh());
  // Kept, and marked as not confirmed since.
  expect(result.current.page.nodes).toHaveLength(1);
  expect(result.current.page.nodes[0].resource.availability).toBe("stale");
  expect(result.current.error).toContain("still available");
  let finish!: (value: ReturnType<typeof fixture>) => void;
  vi.mocked(session.refresh).mockImplementationOnce(
    () =>
      new Promise((resolve) => {
        finish = resolve;
      }),
  );
  act(() => {
    void result.current.refresh();
    void result.current.refresh();
  });
  expect(session.refresh).toHaveBeenCalledTimes(3);
  act(() => window.dispatchEvent(new Event("observatory-access-lost")));
  await act(async () => finish(fixture()));
  expect(result.current.page.nodes).toHaveLength(0);
  await act(async () => result.current.refresh());
  expect(session.refresh).toHaveBeenCalledTimes(3);
});

it("tries a failed refresh again after 15 s, then 30 s, and is back on the regular 15 minutes once one works", async () => {
  vi.useFakeTimers();
  const session = source();
  const { result } = renderHook(() => useKnowledge(session));
  await act(() => vi.advanceTimersByTimeAsync(0));
  expect(session.refresh).toHaveBeenCalledTimes(1);
  // The app's server restarts for a deploy.
  vi.mocked(session.refresh).mockRejectedValue(new Error("502"));
  await act(() => vi.advanceTimersByTimeAsync(900_000));
  expect(session.refresh).toHaveBeenCalledTimes(2);
  expect(result.current.page.nodes).toHaveLength(1);
  await act(() => vi.advanceTimersByTimeAsync(14_999));
  expect(session.refresh).toHaveBeenCalledTimes(2);
  await act(() => vi.advanceTimersByTimeAsync(1));
  expect(session.refresh).toHaveBeenCalledTimes(3);
  await act(() => vi.advanceTimersByTimeAsync(29_999));
  expect(session.refresh).toHaveBeenCalledTimes(3);
  // Back: the map is confirmed again, and no more tries come between the regular reads.
  vi.mocked(session.refresh).mockImplementation(async () => fixture());
  await act(() => vi.advanceTimersByTimeAsync(1));
  expect(session.refresh).toHaveBeenCalledTimes(4);
  expect(result.current.error).toBeNull();
  expect(result.current.page.nodes[0].resource.availability).toBe("available");
  // The next regular read comes 15 minutes after the one before it.
  await act(() => vi.advanceTimersByTimeAsync(854_999));
  expect(session.refresh).toHaveBeenCalledTimes(4);
  // A try waiting when access is lost never runs.
  vi.mocked(session.refresh).mockRejectedValue(new Error("502"));
  await act(() => vi.advanceTimersByTimeAsync(1));
  expect(session.refresh).toHaveBeenCalledTimes(5);
  act(() => window.dispatchEvent(new Event("observatory-access-lost")));
  expect(result.current.page.nodes).toHaveLength(0);
  await act(() => vi.advanceTimersByTimeAsync(300_000));
  expect(session.refresh).toHaveBeenCalledTimes(5);
});
