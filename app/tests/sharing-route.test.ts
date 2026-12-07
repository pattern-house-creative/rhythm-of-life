import { afterEach, expect, it, vi } from "vitest";
import { rmSync } from "node:fs";
import { allAppTools, called, closedEngines, rpc, withEngine } from "./engine";
import { handleSharing } from "../server/sharing";
import { routes } from "../server/routes";
import { resetWarnings } from "../server/log";

// Dashboard sharing's route (docs/dev/sharing.md): off unless the engine lists app_sharing, every op checked strictly
// before it is sent, answers rebuilt from the contract. Fictional people, addresses and hosts only.
const folders: string[] = [];
afterEach(() => {
  for (const folder of folders.splice(0)) rmSync(folder, { recursive: true, force: true });
  vi.restoreAllMocks();
  resetWarnings();
});
const live = (tools: string[] = [...allAppTools, "app_sharing"]) =>
  folders.push(withEngine({ tools }));

const board = "aaaaaaaa-0000-4000-8000-000000000001",
  shareId = "bbbbbbbb-0000-4000-8000-000000000002",
  alex = "cccccccc-0000-4000-8000-000000000003";
const share = {
  id: shareId,
  dashboard: board,
  title: "Race Week",
  from: "Alex",
  link: `https://share.example.invalid/s/${shareId}`,
  createdAt: "2026-11-30T09:00:00.000Z",
  endsAt: "2026-12-30T09:00:00.000Z",
  endedAt: null,
  state: "live",
  approvedVersion: 2,
  servedVersion: 2,
  newestVersion: 2,
  waiting: null,
  people: [
    {
      id: alex,
      email: "alex@example.invalid",
      addedAt: "2026-11-30T09:00:00.000Z",
      removedAt: null,
      firstOpenedAt: null,
      lastOpenedAt: null,
    },
  ],
  // Guest changes (migration 125): off, for a page that lets whoever uses it add to its runs log.
  changes: {
    on: false,
    forVersion: null,
    writes: [{ name: "logRun", kind: "log", log: "runs", star: null, title: null }],
    problem: null,
    editsAllowed: true,
    unsettled: [],
    unsettledCount: 0,
  },
};
const status = {
  ok: true,
  address: "https://share.example.invalid",
  days: 30,
  maxDays: 90,
  allowList: { state: "off", checkedAt: null, reason: null },
};

const get = () => new Request("http://localhost/api/sharing");
const post = (body: unknown, headers: Record<string, string> = {}) =>
  new Request("http://localhost/api/sharing", {
    method: "POST",
    headers: { "Content-Type": "application/json", ...headers },
    body: typeof body === "string" ? body : JSON.stringify(body),
  });
const read = async (response: Response) => ({
  status: response.status,
  body: await response.json(),
});

it("is off in demo mode, and with a closed engine, without calling anything", async () => {
  vi.spyOn(console, "warn").mockImplementation(() => {});
  const fetcher = vi.fn<typeof fetch>();
  expect(await read(await handleSharing(get(), fetcher))).toEqual({
    status: 200,
    body: { enabled: false },
  });
  expect(
    await read(await handleSharing(post({ op: "end", share: shareId }), fetcher)),
  ).toEqual({ status: 200, body: { enabled: false } });
  for (const [, close] of closedEngines) {
    close();
    expect((await read(await handleSharing(get(), fetcher))).body).toEqual({ enabled: false });
  }
  expect(fetcher).not.toHaveBeenCalled();
});

it("is off while the engine doesn't list app_sharing, or refuses it as it does a tool the app lacks", async () => {
  live([...allAppTools]);
  const fetcher = vi.fn<typeof fetch>();
  expect((await read(await handleSharing(get(), fetcher))).body).toEqual({ enabled: false });
  expect(
    (await read(await handleSharing(post({ op: "end", share: shareId }), fetcher))).body,
  ).toEqual({ enabled: false });
  expect(fetcher).not.toHaveBeenCalled();
  // Listed a moment ago, off since: the engine answers 403 forbidden, which is off too, never a failure.
  live();
  vi.spyOn(console, "warn").mockImplementation(() => {});
  const refused = vi.fn<typeof fetch>(
    async () => new Response(null, { status: 403 }),
  );
  expect(await read(await handleSharing(get(), refused))).toEqual({
    status: 200,
    body: { enabled: false },
  });
  const said = vi.fn<typeof fetch>(async () =>
    rpc({ error: { code: "forbidden", message: "Not available to this caller." } }, true),
  );
  expect((await read(await handleSharing(post({ op: "end", share: shareId }), said))).body).toEqual({
    enabled: false,
  });
});

it("answers on with the engine's settings for sharing and every share, rebuilt from the contract's fields", async () => {
  live();
  const fetcher = vi.fn<typeof fetch>(async (_url, init) => {
    const { arguments: args } = called(init);
    return args.op === "status"
      ? rpc({ ...status, secret: "dropped" })
      : rpc({ ok: true, shares: [{ ...share, extra: "dropped" }] });
  });
  expect(await read(await handleSharing(get(), fetcher))).toEqual({
    status: 200,
    body: {
      enabled: true,
      status: {
        address: "https://share.example.invalid",
        days: 30,
        maxDays: 90,
        allowList: { state: "off", checkedAt: null, reason: null },
      },
      shares: [share],
      unreadable: 0,
    },
  });
  expect(fetcher.mock.calls.map(([, init]) => called(init))).toEqual([
    { name: "app_sharing", arguments: { op: "status" } },
    { name: "app_sharing", arguments: { op: "list" } },
  ]);
});

it("rebuilds a share's guest changes and a guest's change in its history from the contract alone", async () => {
  live();
  const write = "eeeeeeee-0000-4000-8000-000000000001";
  const changes = {
    on: true,
    forVersion: 2,
    writes: [
      { name: "logRun", kind: "log", log: "runs", star: null, title: null, extra: "dropped" },
      { name: "setCell", kind: "sheet", log: null, star: "gdrive:sheet-1", title: "Race plan" },
    ],
    problem: null,
    editsAllowed: true,
    unsettled: [
      {
        email: "sam@example.invalid",
        name: "setCell",
        kind: "sheet",
        file: "Race plan",
        askedAt: "2026-11-30T10:00:00.000Z",
        outcome: "unknown",
        request: "dropped",
      },
    ],
    unsettledCount: 3,
    secret: "dropped",
  };
  const answered = async (body: unknown, answer: unknown) =>
    (await read(await handleSharing(post(body), vi.fn<typeof fetch>(async () => rpc(answer))))).body;
  expect(
    await answered({ op: "changes", share: shareId, version: 2, on: true }, { ok: true, share: { ...share, changes } }),
  ).toEqual({
    enabled: true,
    ok: true,
    share: {
      ...share,
      changes: {
        on: true,
        forVersion: 2,
        writes: [
          { name: "logRun", kind: "log", log: "runs", star: null, title: null },
          { name: "setCell", kind: "sheet", log: null, star: "gdrive:sheet-1", title: "Race plan" },
        ],
        problem: null,
        editsAllowed: true,
        unsettled: [
          {
            email: "sam@example.invalid",
            name: "setCell",
            kind: "sheet",
            file: "Race plan",
            askedAt: "2026-11-30T10:00:00.000Z",
            outcome: "unknown",
          },
        ],
        unsettledCount: 3,
      },
    },
  });
  // An engine before guest changes says nothing of them: none.
  const { unsettled: _u, unsettledCount: _n, ...earlier } = changes;
  expect(
    (await answered({ op: "list" }, { ok: true, shares: [{ ...share, changes: earlier }] })) as { shares: { changes: unknown }[] },
  ).toMatchObject({ shares: [{ changes: { unsettled: [], unsettledCount: 0 } }] });
  const { changes: _none, ...older } = share;
  expect(await answered({ op: "list" }, { ok: true, shares: [older] })).toEqual({
    enabled: true,
    ok: true,
    shares: [{ ...older, changes: null }],
    unreadable: 0,
  });
  // Changes outside the contract make that share one the app can't read: left out of the list and counted, never
  // failing the list (the owner can still end and change every other share).
  vi.spyOn(console, "warn").mockImplementation(() => {});
  for (const bad of [
    { ...changes, on: "yes" },
    { ...changes, forVersion: 0 },
    { ...changes, writes: "logRun" },
    { ...changes, writes: [{ name: "log run", kind: "log", log: null, star: null, title: null }] },
    { ...changes, editsAllowed: null },
    { ...changes, unsettled: [{ ...changes.unsettled[0], outcome: "made" }] },
    { ...changes, unsettled: [{ ...changes.unsettled[0], email: "" }] },
    { ...changes, unsettledCount: -1 },
  ])
    expect(
      (await read(await handleSharing(post({ op: "list" }), vi.fn<typeof fetch>(async () => rpc({ ok: true, shares: [{ ...share, changes: bad }, older] })))))
        .body,
    ).toEqual({ enabled: true, ok: true, shares: [{ ...older, changes: null }], unreadable: 1 });
  // A guest's change and its undo name the guest, the write and its summary; anything else in them is dropped.
  const history = [
    {
      at: "2026-11-30T10:05:00.000Z",
      event: "change_undone",
      detail: { email: "sam@example.invalid", name: "setCell", kind: "sheet", summary: "Set B4 to 42", write },
    },
    {
      at: "2026-11-30T10:00:00.000Z",
      event: "changed",
      detail: { email: "sam@example.invalid", name: "setCell", kind: "sheet", summary: "Set B4 to 42", write, ask: "dropped" },
    },
    { at: "2026-11-30T09:30:00.000Z", event: "changes_on", detail: { version: 2 } },
    { at: "2026-11-30T09:40:00.000Z", event: "changes_off", detail: { version: 2 } },
    { at: "2026-11-30T10:06:00.000Z", event: "ended", detail: { why: "made private", by: "alex" } },
  ];
  const { ask: _ask, ...changed } = history[1].detail;
  expect(await answered({ op: "history", share: shareId }, { ok: true, history })).toEqual({
    enabled: true,
    ok: true,
    history: [history[0], { ...history[1], detail: changed }, history[2], history[3], history[4]],
    next: null,
  });
  // A change begun names the guest, the write and its file, and where it stands; a change says whether it was undone
  // since; the next page's cursor comes back as it is.
  const begun = {
    at: "2026-11-30T09:59:00.000Z",
    event: "change_begun",
    detail: { email: "sam@example.invalid", name: "setCell", kind: "sheet", file: "Race plan", request: "dropped" },
    outcome: "unknown",
  };
  const paged = await answered(
    { op: "history", share: shareId, before: 250, email: "sam@example.invalid" },
    { ok: true, history: [{ ...history[1], undone: true }, begun, { ...history[2], outcome: "made" }], next: 150 },
  );
  expect(paged).toEqual({
    enabled: true,
    ok: true,
    history: [
      { ...history[1], detail: changed, undone: true },
      { ...begun, detail: { email: "sam@example.invalid", name: "setCell", kind: "sheet", file: "Race plan" } },
      history[2],
    ],
    next: 150,
  });
  for (const bad of [{ next: 0 }, { next: "150" }, { next: 1.5 }])
    expect(
      (await handleSharing(post({ op: "history", share: shareId }), vi.fn<typeof fetch>(async () => rpc({ ok: true, history: [], ...bad }))))
        .status,
    ).toBe(502);
});

it("cuts a long file title to fit and leaves out a share it can't read, never failing the list", async () => {
  live();
  // A Drive file's name as long as Drive lets it be, one of emoji (two UTF-16 units each), and a share in no shape.
  const long = "Race plan " + "x".repeat(300);
  const sprouts = "\u{1F331}".repeat(150);
  const titled = {
    ...share,
    changes: {
      ...share.changes,
      writes: [
        { name: "setCell", kind: "sheet", log: null, star: "gdrive:sheet-1", title: long },
        { name: "addNote", kind: "doc", log: null, star: "gdrive:doc-1", title: sprouts },
      ],
      unsettled: [
        { email: "sam@example.invalid", name: "setCell", kind: "sheet", file: long, askedAt: "2026-11-30T10:00:00.000Z", outcome: "unknown" },
      ],
      unsettledCount: 1,
    },
  };
  const broken = { ...share, id: "bbbbbbbb-0000-4000-8000-000000000009", state: "sideways" };
  const fetcher = vi.fn<typeof fetch>(async (_url, init) =>
    called(init).arguments.op === "status" ? rpc(status) : rpc({ ok: true, shares: [titled, broken] }),
  );
  const { status: code, body } = await read(await handleSharing(get(), fetcher));
  expect(code).toBe(200);
  expect(body.unreadable).toBe(1);
  expect(body.shares.map((s: { id: string }) => s.id)).toEqual([shareId]);
  const [sheet, doc] = body.shares[0].changes.writes;
  expect(sheet.title).toHaveLength(200);
  expect(sheet.title).toBe(long.slice(0, 199) + "…");
  expect(body.shares[0].changes.unsettled[0].file).toBe(sheet.title);
  // Never half of a character: 99 whole emoji and the mark.
  expect(doc.title).toBe("\u{1F331}".repeat(99) + "…");
});

it("says it can't read sharing when the engine answers outside the contract, and logs it by kind", async () => {
  live();
  const warn = vi.spyOn(console, "warn").mockImplementation(() => {});
  const fetcher = vi.fn<typeof fetch>(async () => rpc({ ok: true, address: "http://plain.example.invalid" }));
  expect((await handleSharing(get(), fetcher)).status).toBe(502);
  expect(warn).toHaveBeenCalled();
  expect(JSON.stringify(warn.mock.calls)).not.toContain("plain.example.invalid");
});

it("sends each op with exactly its members and answers the engine's own words for a refusal", async () => {
  live();
  const valid: Record<string, unknown>[] = [
    { op: "make", dashboard: board, version: 2, emails: ["alex@example.invalid", "sam@example.invalid"], from: "Alex", days: 30 },
    { op: "make", dashboard: board, version: 2, emails: ["alex@example.invalid"], from: "Alex", ends: "2026-12-24T23:59:59.000Z" },
    { op: "add", share: shareId, emails: ["sam@example.invalid"] },
    { op: "remove", share: shareId, person: alex },
    { op: "end", share: shareId },
    { op: "change_end", share: shareId, days: 7 },
    { op: "change_end", share: shareId, ends: "2026-12-24T23:59:59.000Z" },
    { op: "confirm", share: shareId, version: 3 },
    { op: "keep", share: shareId, version: 3 },
    { op: "changes", share: shareId, version: 2, on: true },
    { op: "changes", share: shareId, version: 2, on: false },
  ];
  for (const body of valid) {
    const fetcher = vi.fn<typeof fetch>(async () => rpc({ ok: true, share }));
    expect(await read(await handleSharing(post(body), fetcher))).toEqual({
      status: 200,
      body: { enabled: true, ok: true, share },
    });
    expect(called(fetcher.mock.calls[0][1])).toEqual({ name: "app_sharing", arguments: body });
  }
  const reads: [Record<string, unknown>, Record<string, unknown>][] = [
    [{ op: "list" }, { ok: true, shares: [share], unreadable: 0 }],
    [{ op: "list", dashboard: board }, { ok: true, shares: [], unreadable: 0 }],
    [
      { op: "history", share: shareId },
      { ok: true, history: [{ at: "2026-11-30T09:00:00.000Z", event: "made", detail: {} }], next: null },
    ],
    [
      { op: "history", share: shareId, before: 250, email: "sam@example.invalid" },
      { ok: true, history: [{ at: "2026-11-30T09:00:00.000Z", event: "made", detail: {} }], next: 150 },
    ],
    [
      { op: "notes", since: "2026-11-30T08:00:00.000Z" },
      {
        ok: true,
        notes: [
          { at: "2026-11-30T09:30:00.000Z", share: shareId, title: "Race Week", email: "alex@example.invalid" },
        ],
      },
    ],
    [{ op: "notes" }, { ok: true, notes: [] }],
  ];
  for (const [body, answer] of reads) {
    const fetcher = vi.fn<typeof fetch>(async () => rpc(answer));
    expect((await read(await handleSharing(post(body), fetcher))).body).toEqual({
      enabled: true,
      ...answer,
    });
    expect(called(fetcher.mock.calls[0][1]).arguments).toEqual(body);
  }
  // A rule refusal comes back as the engine said it, fit to show as it is.
  const refusal = vi.fn<typeof fetch>(async () =>
    rpc({ ok: false, reason: "Race Week already has a live share." }),
  );
  expect((await read(await handleSharing(post(valid[0]), refusal))).body).toEqual({
    enabled: true,
    ok: false,
    reason: "Race Week already has a live share.",
  });
});

it("refuses any other shape before it reaches the engine", async () => {
  live();
  const fetcher = vi.fn<typeof fetch>();
  const twentyOne = Array.from({ length: 21 }, (_, i) => `guest${i}@example.invalid`);
  const make = { op: "make", dashboard: board, version: 2, emails: ["alex@example.invalid"], from: "Alex", days: 30 };
  const invalid: unknown[] = [
    null,
    [],
    { op: "status" },
    { op: "delete", share: shareId },
    { op: "end" },
    { op: "end", share: shareId, extra: true },
    { op: "end", share: "not-a-uuid" },
    { op: "end", share: shareId.toUpperCase() },
    { ...make, dashboard: "rhythm:dashboard" },
    { ...make, emails: [] },
    { ...make, emails: twentyOne },
    { ...make, emails: ["alex"] },
    { ...make, emails: ["alex@example"] },
    { ...make, emails: ["alex example@example.invalid"] },
    { ...make, emails: "alex@example.invalid" },
    { ...make, emails: [42] },
    { ...make, from: "" },
    { ...make, from: "   " },
    { ...make, from: "A".repeat(61) },
    { ...make, from: "Alex\nSam" },
    { ...make, days: 0 },
    { ...make, days: 366 },
    { ...make, days: 1.5 },
    { ...make, days: "30" },
    { ...make, ends: "2026-12-24T23:59:59.000Z" },
    { op: "make", dashboard: board, version: 2, emails: ["alex@example.invalid"], from: "Alex" },
    // Share names the version the sheet showed: none, or not a version, is refused.
    { op: "make", dashboard: board, emails: ["alex@example.invalid"], from: "Alex", days: 30 },
    { ...make, version: 0 },
    { ...make, version: "2" },
    { op: "make", dashboard: board, version: 2, emails: ["alex@example.invalid"], from: "Alex", ends: "next week" },
    { op: "change_end", share: shareId },
    { op: "change_end", share: shareId, days: 7, ends: "2026-12-24T23:59:59.000Z" },
    { op: "remove", share: shareId, person: "alex" },
    { op: "confirm", share: shareId, version: 0 },
    { op: "keep", share: shareId },
    { op: "notes", since: "yesterday" },
    { op: "list", dashboard: "everything" },
    { op: "history", share: shareId, since: "2026-11-30T08:00:00.000Z" },
    // A page of history: before is an entry's cursor (a whole number from 1), email one person's.
    { op: "history", share: shareId, before: 0 },
    { op: "history", share: shareId, before: 1.5 },
    { op: "history", share: shareId, before: "250" },
    { op: "history", share: shareId, email: "sam" },
    { op: "history", share: shareId, email: null },
    // Guest changes: on or off for a version, nothing else (no guest, no write of its own).
    { op: "changes", share: shareId, version: 2 },
    { op: "changes", share: shareId, on: true },
    { op: "changes", share: shareId, version: 2, on: "yes" },
    { op: "changes", share: shareId, version: 2, on: 1 },
    { op: "changes", share: shareId, version: 2, on: true, guest: alex },
    { op: "changes", share: shareId, version: 2, on: true, writes: ["logRun"] },
    { op: "end", share: shareId, on: false },
  ];
  for (const body of invalid)
    expect((await handleSharing(post(body), fetcher)).status, JSON.stringify(body)).toBe(400);
  // Not JSON, or larger than an op can be.
  expect((await handleSharing(post("{"), fetcher)).status).toBe(400);
  expect(
    (
      await handleSharing(
        post({ ...make, from: "Alex", note: "x".repeat(20_000) }),
        fetcher,
      )
    ).status,
  ).toBe(400);
  expect(fetcher).not.toHaveBeenCalled();
});

it("takes a change from this app's own pages only, and only GET and POST", async () => {
  live();
  const fetcher = vi.fn<typeof fetch>();
  const crossSite = await handleSharing(
    post({ op: "end", share: shareId }, { origin: "https://elsewhere.example.invalid" }),
    fetcher,
  );
  expect(crossSite.status).toBe(403);
  const fetched = await handleSharing(
    post({ op: "end", share: shareId }, { "sec-fetch-site": "cross-site" }),
    fetcher,
  );
  expect(fetched.status).toBe(403);
  const put = await handleSharing(
    new Request("http://localhost/api/sharing", { method: "PUT" }),
    fetcher,
  );
  expect(put.status).toBe(405);
  expect(fetcher).not.toHaveBeenCalled();
});

it("never sends a change twice, and reads once more after a gateway's failure", async () => {
  live();
  vi.spyOn(console, "warn").mockImplementation(() => {});
  const gateway = () => new Response("", { status: 503 });
  const make = vi.fn<typeof fetch>(async () => gateway());
  const answer = await handleSharing(
    post({ op: "make", dashboard: board, version: 2, emails: ["alex@example.invalid"], from: "Alex", days: 30 }),
    make,
  );
  expect(answer.status).toBe(502);
  expect(make).toHaveBeenCalledTimes(1);
  const history = vi
    .fn<typeof fetch>()
    .mockResolvedValueOnce(gateway())
    .mockResolvedValueOnce(rpc({ ok: true, history: [] }));
  expect((await read(await handleSharing(post({ op: "history", share: shareId }), history))).body).toEqual({
    enabled: true,
    ok: true,
    history: [],
    next: null,
  });
  expect(history).toHaveBeenCalledTimes(2);
});

it("says plainly when the engine finds no such share, never in its own words", async () => {
  live();
  vi.spyOn(console, "warn").mockImplementation(() => {});
  const fetcher = vi.fn<typeof fetch>(async () =>
    rpc({ error: { code: "not_found", message: "share bbbbbbbb missing in table" } }, true),
  );
  const body = (await read(await handleSharing(post({ op: "end", share: shareId }), fetcher))).body;
  expect(body).toEqual({ enabled: true, ok: false, reason: "That share isn't there any more." });
  expect(JSON.stringify(body)).not.toContain("table");
});

it("is one of the Node server's routes", () => {
  expect(Object.hasOwn(routes, "/api/sharing")).toBe(true);
});
