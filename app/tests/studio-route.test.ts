import { afterEach, expect, it, vi } from "vitest";
import { rmSync } from "node:fs";
import { withEngine, rpc, called } from "./engine";
import { handleScreens } from "../server/screens";
import { studioSession } from "../src/studioProtocol";
const folders: string[] = [];
afterEach(() => {
  for (const folder of folders.splice(0))
    rmSync(folder, { recursive: true, force: true });
});
const id = "aaaaaaaa-0000-4000-8000-000000000001",
  screen = "studio-screen-1234567890";
const request = (args: unknown) =>
  new Request("http://localhost/api/screens?studio=1", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(args),
  });
it("preserves forbidden responses so the browser purges revoked draft data", async () => {
  folders.push(withEngine({ tools: ["app_studio"] }));
  const fetcher = vi.fn(async () =>
    rpc({ error: "Studio sources are no longer readable", code: "forbidden" }),
  );
  expect(
    (
      await handleScreens(
        request({ op: "read", screen, sessionId: id }),
        fetcher,
      )
    ).status,
  ).toBe(403);
});
it("carries a candidate and a preview of 2,000,000 characters each, however heavily the engine writes them, and not one more", async () => {
  folders.push(withEngine({ tools: ["app_studio"] }));
  const page = (length: number, fill: string) =>
    "<p>DEMO</p><!--" + fill.repeat(length).slice(0, length - 18) + "-->";
  const draft = (html: string) => ({
    html,
    title: "DEMO",
    feeds: [],
    writes: [],
    stars: [],
  });
  const session = (html: string) => ({
    id,
    screen,
    dashboard: null,
    revision: 1,
    valid_revision: 1,
    status: "active",
    events: [],
    feedback: [],
    controls: [],
    preview_controls: [],
    candidate: draft(html),
    preview: draft(html),
  });
  for (const fill of ["<>&'", String.fromCharCode(1)]) {
    const html = page(2_000_000, fill);
    const answer = JSON.stringify({
      jsonrpc: "2.0",
      id: "rhythm-app",
      result: { structuredContent: { value: session(html) } },
    }).replace(
      /[<>&']/g,
      (c) => "\\u00" + c.charCodeAt(0).toString(16).toUpperCase(),
    );
    // Two pages at about six bytes a character: over the old cap of 6,400,000.
    expect(new TextEncoder().encode(answer).length).toBeGreaterThan(23_999_000);
    const fetcher = vi.fn(
      async () =>
        new Response(answer, {
          headers: { "content-type": "application/json" },
        }),
    );
    const response = await handleScreens(
      request({ op: "read", screen, sessionId: id }),
      fetcher,
    );
    expect(response.status).toBe(200);
    const { value } = await response.json();
    expect(studioSession(value)).toEqual(session(html));
  }
  expect(() => studioSession(session(page(2_000_001, "<>&'")))).toThrow(
    "Invalid Studio state",
  );
  expect(() =>
    studioSession({
      ...session("<p>DEMO</p>"),
      preview: draft(page(2_000_001, "x")),
    }),
  ).toThrow("Invalid Studio state");
});
it("uses the existing screen facade and authenticated Studio tool", async () => {
  folders.push(withEngine({ tools: ["app_studio"] }));
  const fetcher = vi.fn(async (_url, init) => {
    expect(called(init)).toEqual({
      name: "app_studio",
      arguments: { op: "active", screen },
    });
    return rpc({ value: { id, revision: 2 } });
  });
  const response = await handleScreens(
    request({ op: "active", screen }),
    fetcher,
  );
  expect(response.status).toBe(200);
  expect(await response.json()).toEqual({ value: { id, revision: 2 } });
});
it("returns a concrete save conflict and never retries publication", async () => {
  folders.push(withEngine({ tools: ["app_studio"] }));
  const fetcher = vi.fn(async () =>
    rpc({
      error:
        "Saved dashboard changed; start a new draft from its current version",
    }),
  );
  const response = await handleScreens(
    request({
      op: "save",
      screen,
      sessionId: id,
      requestId: id,
      revision: 2,
      payload: {},
    }),
    fetcher,
  );
  expect(response.status).toBe(409);
  expect((await response.json()).error).toContain("changed");
  expect(fetcher).toHaveBeenCalledTimes(1);
});
it("fails closed on an older engine and refuses app-authored draft payloads", async () => {
  folders.push(withEngine({ tools: ["app_screens"] }));
  const fetcher = vi.fn();
  expect(
    (await handleScreens(request({ op: "active", screen }), fetcher)).status,
  ).toBe(503);
  expect(fetcher).not.toHaveBeenCalled();
  expect(
    (
      await handleScreens(
        request({
          op: "validate",
          screen,
          sessionId: id,
          requestId: id,
          revision: 1,
          payload: { ok: true },
          html: "not allowed",
        }),
        fetcher,
      )
    ).status,
  ).toBe(400);
});
