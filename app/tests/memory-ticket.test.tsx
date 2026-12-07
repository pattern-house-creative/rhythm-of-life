// A ticket's own view in Memories (docs/dev/agent-team.md, A ticket in Memories; src/MemoryTicket.tsx): the Projects card's
// controls on the work item the view has open. The status menu is the state on its "Work item:" line and asks before it sends,
// saying what the change ends and leaves; Done, Cancelled and Not needed take one line; Delete… and Forget… on a ticket send the
// same write; Close shows on a ticket in Review that is the owner's to close, and waits a few seconds with Undo; Add a note takes
// Add an update's place and says whom it tells first; Grill it starts one session, and Try again retries one whose answer was
// lost under its own request id. Each control is drawn only where the engine offers it (op ticket), else its words why not, and
// each sends exactly the change below, which the app's server passes on as it is. An ordinary memory reads as before. At a
// phone's size and at a desktop's. Fictional data only; the engine is a fake client that answers as app_memories does.
import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { afterEach, describe, expect, it, vi } from "vitest";
import {
  cleanup,
  render,
  screen,
  waitFor,
  within,
} from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import MemoryView from "../src/MemoryView";
import {
  cleanMemoryAnswer,
  cleanPassedAnswer,
  memoryRequest,
} from "../src/memories";
import type {
  Memory,
  MemoryClient,
  MemoryReply,
  TicketControls,
  WorkState,
} from "../src/memories";
import { addWords, openMore } from "./memoryReach";

const sizes = {
  phone: (query: string) => query.includes("max-width: 760px"),
  desktop: (query: string) => query.includes("min-width: 1100px"),
} as const;
let standard: ((query: string) => MediaQueryList) | undefined;
function at(size: keyof typeof sizes) {
  standard ??= vi.mocked(window.matchMedia).getMockImplementation() as (
    query: string,
  ) => MediaQueryList;
  vi.mocked(window.matchMedia).mockImplementation(
    (query: string) =>
      ({
        matches: sizes[size](query),
        media: query,
        addListener: vi.fn(),
        removeListener: vi.fn(),
        addEventListener: vi.fn(),
        removeEventListener: vi.fn(),
      }) as unknown as MediaQueryList,
  );
}
afterEach(() => {
  if (standard) vi.mocked(window.matchMedia).mockImplementation(standard);
});

// The contract's own fictional examples; tests run from app/, beside contracts/.
const fixture = (name: string) =>
  JSON.parse(
    readFileSync(resolve(process.cwd(), "../contracts/fixtures", name), "utf8"),
  );

const uuid = (n: number) =>
  `6d3c2a10-0000-4000-8000-${String(n).padStart(12, "0")}`;
const now = "2026-11-29T09:30:00+00:00";
const plot = { id: uuid(50), slug: "wendle", name: "Wendle" };
function memory(n: number, content: string, extra: Partial<Memory> = {}) {
  return {
    id: uuid(n),
    scope: "shared",
    owner: "household",
    author: null,
    source: "mcp",
    kind: null,
    importance: null,
    volatility: null,
    status: "draft",
    tags: [],
    project: plot,
    content,
    truncated: false,
    held: null,
    validFrom: null,
    validUntil: null,
    revision: 3,
    createdAt: now,
    updatedAt: now,
    capsule: null,
    state: "current",
    replacedBy: null,
    retractedSources: [],
    ...extra,
  } as Memory;
}
const ticket = (
  n: number,
  content: string,
  state: WorkState,
  extra: Partial<Memory> = {},
) =>
  memory(n, content, {
    work: { type: "bug", state, priority: 2 },
    ...extra,
  });
const nobody =
  "No agent works this ticket: nobody is told, and the note waits on it.";
const leadWorks =
  "A lead is working on this ticket: changing it ends that work and tells the lead.";
// A ticket's controls as op ticket gives them, everything offered unless a test says otherwise.
function controls(
  m: Memory,
  extra: Partial<TicketControls> = {},
): TicketControls {
  const state = m.work!.state;
  return {
    id: m.id,
    revision: m.revision,
    state,
    status: {
      ok: true,
      reason: null,
      revision: m.revision,
      ends: [],
      warning: null,
      pieces: null,
    },
    close:
      state === "review"
        ? { ok: true, reason: null, revision: m.revision }
        : null,
    note: { ok: true, reason: null, tells: nobody, revision: m.revision },
    grill:
      state === "backlog" || state === "ready"
        ? { ok: true, reason: null, session: null }
        : null,
    grillSetUp: { ok: true, reason: null },
    forget: false,
    ...extra,
  };
}
const ok = <T,>(value: T) =>
  ({ available: true, ok: true, ...value }) as unknown as MemoryReply<never>;
const refusal = (code: string, reason: string) =>
  ({
    available: true,
    ok: false,
    code,
    reason,
    revision: null,
    known: [],
  }) as unknown as MemoryReply<never>;

// The engine's side: the memories, each work item's controls (made from it as it is now, or none: an engine that gives none),
// and the ticket writes, each moving the fake as the engine would and answering in Rhythm's words. Every call is recorded,
// and every ticket write is checked to pass the app's server unchanged.
function engine(
  memories: Memory[],
  {
    made = (m: Memory) => controls(m),
    grill = "confirmed" as "confirmed" | "unknown",
    forgetRefused = null as string | null,
  }: {
    made?: ((m: Memory) => TicketControls) | null;
    grill?: "confirmed" | "unknown";
    // The engine's words for a plain forget of a ticket something works on again (One way to trash a ticket).
    forgetRefused?: string | null;
  } = {},
) {
  const live = new Map(memories.map((m) => [m.id, m]));
  const calls: Record<string, unknown>[] = [];
  const title = (m: Memory) => (m.content ?? "").split("\n")[0];
  // The status write cuts its title's trailing full stop (AgentTeam.Status).
  const bare = (m: Memory) => title(m).replace(/\.$/, "");
  const moved = (m: Memory, state: WorkState) => {
    const next = {
      ...m,
      revision: m.revision + 1,
      work: { ...m.work!, state },
    };
    live.set(m.id, next);
    return next;
  };
  const wrote = (op: string, m: Memory, summary: string, extra = {}) =>
    ok({
      op,
      id: m.id,
      state: "confirmed",
      summary,
      revision: m.revision,
      request: null,
      ...extra,
    });
  const client: MemoryClient = {
    available: vi.fn(async () => true),
    sharing: vi.fn(async () => false),
    call: vi.fn(async (request: Record<string, unknown>) => {
      calls.push(request);
      const op = String(request.op);
      if (op.startsWith("ticket_"))
        expect(memoryRequest(request)).toEqual(request);
      const m = live.get(String(request.id));
      switch (op) {
        case "settings":
        case "queues":
          return refusal("unavailable", "Memories can't be read right now.");
        case "list":
          return ok({ memories: [...live.values()], next: null });
        case "tags":
          return ok({ tags: [], truncated: false, count: live.size });
        case "projects":
          return ok({ projects: [] });
        case "trash":
          return ok({ trash: [], next: null });
        case "get":
          return m
            ? ok({ memory: m, version: null })
            : refusal("unknown", "No memory with that id that you can read.");
        case "ticket":
          if (!made) throw new Error("unexpected op ticket");
          return m?.work
            ? ok({ ticket: made(m) })
            : refusal("invalid", "This memory is no work item.");
        case "ticket_status": {
          const state = request.state as WorkState;
          const was = m!.work!.state;
          const name = {
            backlog: "Backlog",
            ready: "Ready",
            active: "Active",
            review: "In review",
            done: "Done",
            cancelled: "Cancelled",
          }[state];
          if (was === state)
            return wrote(op, m!, `${name} already: ${bare(m!)}.`, {
              state: "unchanged",
            });
          const after = moved(m!, state);
          return wrote(op, after, `Set to ${name}: ${bare(m!)}.`);
        }
        case "ticket_delete":
          live.delete(m!.id);
          return wrote(
            op,
            m!,
            `Cancelled and moved to the trash: ${bare(m!)}. Memories brings it back for 14 days.`,
          );
        case "ticket_close":
          return wrote(op, moved(m!, "done"), `Closed ${title(m!)}: Done.`);
        case "ticket_note": {
          const after = {
            ...m!,
            revision: m!.revision + 1,
            content: `${m!.content}\n\n[Update 2026-11-29]: ${String(request.text)}`,
          };
          live.set(m!.id, after);
          return wrote(op, after, `Note added to ${title(m!)} ${nobody}`);
        }
        case "ticket_grill":
          return ok({
            op,
            id: m!.id,
            state: grill,
            summary:
              grill === "unknown"
                ? "T3's answer was lost: Rhythm checks the session within a few minutes and never starts it twice. Press Grill it again to retry."
                : "Grill started in T3 on alpha: its questions show under Needs you on Agent Team.",
            revision: null,
            request: request.request,
          });
        case "forget":
          if (forgetRefused) return refusal("refused", forgetRefused);
          live.delete(m!.id);
          return ok({
            written: {
              op: "forget",
              id: m!.id,
              revision: m!.revision,
              to: null,
              scope: "shared",
              owner: "household",
              status: "draft",
              scopes: "off",
              project: null,
              unchanged: false,
              replayed: false,
              droppedTags: [],
              held: null,
              trash: { nonce: uuid(900), days: 14 },
              capsule: null,
              projectLeft: false,
              cascade: null,
            },
          });
        default:
          throw new Error(`unexpected op ${op}`);
      }
    }),
  };
  return {
    client,
    live,
    asked: (op: string) => calls.filter((c) => c.op === op),
    writes: () =>
      calls.filter(
        (c) =>
          String(c.op).startsWith("ticket_") ||
          c.op === "forget" ||
          c.op === "append",
      ),
  };
}

// A phone keeps the ticket's controls under More, unfolded here, so what isn't offered is looked for where it would be.
async function view(fake: ReturnType<typeof engine>, start: string) {
  render(<MemoryView client={fake.client} start={start} onClose={() => {}} />);
  await openMore();
  return screen.getByRole("region", { name: "Memories" });
}
const menu = (region: HTMLElement) =>
  within(region).findByRole("combobox", { name: "Ticket status" });

describe("a ticket's controls through the app's server", () => {
  it("takes each ticket op with exactly its members, and nothing else", () => {
    const id = uuid(1);
    const sent = [
      { op: "ticket", id },
      { op: "ticket_status", id, expected: 3, state: "ready" },
      {
        op: "ticket_status",
        id,
        expected: 3,
        state: "done",
        summary: "DEMO it latches.",
      },
      // Done and Close of a code ticket whose project makes public release calls take its call (migration 149).
      {
        op: "ticket_status",
        id,
        expected: 3,
        state: "done",
        summary: "DEMO it latches.",
        call: "private",
      },
      { op: "ticket_delete", id, expected: 3 },
      { op: "ticket_close", id, expected: 3, summary: "DEMO it latches." },
      {
        op: "ticket_close",
        id,
        expected: 3,
        summary: "DEMO it latches.",
        call: "ready",
      },
      {
        op: "ticket_note",
        id,
        expected: 3,
        text: "DEMO use the brass screws.",
      },
      { op: "ticket_grill", id, request: uuid(7) },
      { op: "ticket_grill", id, request: uuid(7), retry: true },
    ];
    for (const r of sent) expect(memoryRequest(r)).toEqual(r);
    for (const r of [
      { op: "ticket" },
      { op: "ticket_status", id, expected: 3 },
      { op: "ticket_status", id, expected: 3, state: "lost" },
      {
        op: "ticket_status",
        id,
        expected: 3,
        state: "done",
        summary: "two\nlines",
      },
      // A C1 control character, which the engine's char.IsControl refuses too.
      {
        op: "ticket_status",
        id,
        expected: 3,
        state: "done",
        summary: "a next\u0085line",
      },
      { op: "ticket_status", id, expected: 3, state: "ready", delete: true },
      { op: "ticket_delete", id },
      { op: "ticket_close", id, expected: 3 },
      {
        op: "ticket_close",
        id,
        expected: 3,
        summary: "DEMO it latches.",
        call: "maybe",
      },
      { op: "ticket_delete", id, expected: 3, call: "ready" },
      { op: "ticket_note", id, expected: 3, text: "x".repeat(1001) },
      { op: "ticket_grill", id },
      { op: "ticket_grill", id, request: uuid(7), retry: false },
      { op: "ticket_grill", id, request: "not-a-uuid" },
    ])
      expect(memoryRequest(r)).toBeNull();
  });

  it("rebuilds the contract's examples as they are, and nothing that doesn't check out", () => {
    for (const [op, name] of [
      ["ticket", "app_memories.ticket.example.json"],
      ["ticket_status", "app_memories.ticket_status.example.json"],
    ] as const) {
      const example = fixture(name);
      expect(cleanMemoryAnswer(op, example)).toEqual(example);
      expect(cleanPassedAnswer(op, cleanMemoryAnswer(op, example))).toEqual(
        example,
      );
    }
    const read = fixture("app_memories.ticket.example.json");
    expect(
      cleanMemoryAnswer("ticket", {
        ...read,
        ticket: { ...read.ticket, state: "lost" },
      }),
    ).toBeNull();
    expect(
      cleanMemoryAnswer("ticket", {
        ...read,
        ticket: {
          ...read.ticket,
          status: { ...read.ticket.status, ends: ["lead", "lead"] },
        },
      }),
    ).toBeNull();
    const written = fixture("app_memories.ticket_status.example.json");
    expect(
      cleanMemoryAnswer("ticket_status", { ...written, op: "ticket_note" }),
    ).toBeNull();
    expect(
      cleanMemoryAnswer("ticket_status", { ...written, summary: "" }),
    ).toBeNull();
  });
});

describe.each(["phone", "desktop"] as const)(
  "a ticket's view at a %s's size",
  (size) => {
    it("puts the status menu on the Work item line, asks what a change ends, and sends the card's change", async () => {
      at(size);
      const gate = ticket(1, "DEMO: the Wendle gate latch sticks.", "active", {
        work: {
          type: "bug",
          state: "active",
          priority: 2,
          assignee: { kind: "agent", name: "Gate lead - claude-code" },
        },
      });
      const fake = engine([gate], {
        made: (m) =>
          controls(m, {
            status: {
              ok: true,
              reason: null,
              revision: m.revision,
              ends: m.work!.state === "active" ? ["lead"] : [],
              warning: m.work!.state === "active" ? leadWorks : null,
              pieces: null,
            },
          }),
      });
      const region = await view(fake, gate.id);
      const pick = (await menu(region)) as HTMLSelectElement;
      expect(pick.value).toBe("active");
      expect([...pick.options].map((o) => o.text)).toEqual([
        "Backlog",
        "Ready",
        "Active",
        "In review",
        "Done…",
        "Cancelled…",
        "Not needed…",
        "Delete…",
      ]);
      // The line reads as one: its type, the menu, its priority and whose it is.
      expect(pick.closest("p")).toHaveTextContent(
        /^Work item: Bug · .* · priority 2 · for Gate lead - claude-code$/,
      );
      // The memory's own status picker is named apart.
      expect(within(region).getByText("Memory status")).toBeInTheDocument();
      expect(within(region).queryByText(/^Status$/)).not.toBeInTheDocument();

      // Ready: it asks first, with what the change ends, and sends nothing until asked.
      await userEvent.selectOptions(pick, "ready");
      const ask = within(region).getByRole("form", {
        name: "Set it to Ready?",
      });
      expect(within(ask).getByText(leadWorks)).toBeInTheDocument();
      expect(fake.writes()).toEqual([]);
      await userEvent.click(
        within(ask).getByRole("button", { name: "Keep it" }),
      );
      expect(
        within(region).queryByRole("form", { name: "Set it to Ready?" }),
      ).not.toBeInTheDocument();
      expect(pick.value).toBe("active");
      await userEvent.selectOptions(pick, "ready");
      await userEvent.click(
        within(region).getByRole("button", { name: "Set to Ready" }),
      );
      expect(fake.writes()).toEqual([
        { op: "ticket_status", id: gate.id, expected: 3, state: "ready" },
      ]);
      expect(
        await within(region).findByText(
          "Set to Ready: DEMO: the Wendle gate latch sticks.",
        ),
      ).toBeInTheDocument();
      // Read again: the menu says Ready, at the new revision, and nothing is asked.
      await waitFor(async () =>
        expect(((await menu(region)) as HTMLSelectElement).value).toBe("ready"),
      );
      expect(within(region).queryByRole("form")).not.toBeInTheDocument();

      // Done takes one line, kept as its summary: Set to Done waits for it.
      await userEvent.selectOptions(await menu(region), "done");
      const done = within(region).getByRole("form", {
        name: "Set it to Done?",
      });
      const go = within(done).getByRole("button", { name: "Set to Done" });
      expect(go).toBeDisabled();
      await userEvent.type(
        within(done).getByLabelText(
          "What did it deliver? One line, kept as its summary.",
        ),
        "DEMO it latches now.",
      );
      await userEvent.click(go);
      expect(fake.writes().at(-1)).toEqual({
        op: "ticket_status",
        id: gate.id,
        expected: 4,
        state: "done",
        summary: "DEMO it latches now.",
      });
      await waitFor(async () =>
        expect(((await menu(region)) as HTMLSelectElement).value).toBe("done"),
      );
    });

    it("marks a ticket not needed with its line, as Cancelled", async () => {
      at(size);
      const tray = ticket(2, "DEMO: label the Wendle seed trays.", "backlog");
      const fake = engine([tray]);
      const region = await view(fake, tray.id);
      await userEvent.selectOptions(await menu(region), "not-needed");
      const ask = within(region).getByRole("form", {
        name: "Mark it not needed?",
      });
      expect(
        within(ask).getByText("Mark it not needed? It is set to Cancelled."),
      ).toBeInTheDocument();
      await userEvent.type(
        within(ask).getByLabelText(
          "Why isn't it needed? One line, kept as its summary.",
        ),
        "DEMO the trays came labelled.",
      );
      await userEvent.click(
        within(ask).getByRole("button", { name: "Mark not needed" }),
      );
      expect(fake.writes()).toEqual([
        {
          op: "ticket_status",
          id: tray.id,
          expected: 3,
          state: "cancelled",
          summary: "DEMO the trays came labelled.",
        },
      ]);
      expect(
        await within(region).findByText(
          "Set to Cancelled: DEMO: label the Wendle seed trays.",
        ),
      ).toBeInTheDocument();
    });

    it("sends Delete… and Forget… on a ticket as one write, saying what it ends and leaves, then shows the way to the trash", async () => {
      at(size);
      const hose = ticket(3, "DEMO: mend the Wendle hose.", "ready");
      const mower = ticket(4, "DEMO: oil the Wendle mower.", "ready");
      const fake = engine([hose, mower], {
        made: (m) =>
          controls(m, {
            status: {
              ok: true,
              reason: null,
              revision: m.revision,
              ends: ["approval"],
              warning: null,
              pieces: null,
            },
            grill: {
              ok: false,
              reason:
                "A grill session is running on this ticket: its questions show under Needs you on Agent Team.",
              session: {
                state: "running",
                request: uuid(70),
                thread: "thread-demo-grill",
                link: null,
              },
            },
          }),
      });
      // From the menu.
      let region = await view(fake, hose.id);
      await userEvent.selectOptions(await menu(region), "delete");
      const ask = within(region).getByRole("form", {
        name: "Move it to the trash?",
      });
      expect(
        within(ask).getByText(
          "Cancel it and move it to the trash? It stays there 14 days, Cancelled, and you can bring it back.",
        ),
      ).toBeInTheDocument();
      expect(
        within(ask).getByText("Its Good to go is withdrawn too."),
      ).toBeInTheDocument();
      expect(
        within(ask).getByText("A grill session on it keeps running in T3."),
      ).toBeInTheDocument();
      await userEvent.click(
        within(ask).getByRole("button", { name: "Move to the trash" }),
      );
      expect(fake.writes()).toEqual([
        { op: "ticket_delete", id: hose.id, expected: 3 },
      ]);
      expect(
        await within(region).findByText(
          "Cancelled and moved to the trash: DEMO: mend the Wendle hose. Memories brings it back for 14 days.",
        ),
      ).toBeInTheDocument();
      await userEvent.click(
        within(region).getByRole("button", { name: "Open the trash" }),
      );
      await waitFor(() => expect(fake.asked("trash")).toHaveLength(1));
      cleanup();

      // Forget… on a ticket asks the same and sends the same write; never the plain forget.
      region = await view(fake, mower.id);
      await menu(region);
      await userEvent.click(
        within(region).getByRole("button", { name: "Forget…" }),
      );
      const forget = within(region).getByRole("group", { name: "Forget it?" });
      expect(
        within(forget).getByText(
          "Cancel it and move it to the trash? It stays there 14 days, Cancelled, and you can bring it back.",
        ),
      ).toBeInTheDocument();
      expect(
        within(forget).getByText("Its Good to go is withdrawn too."),
      ).toBeInTheDocument();
      await userEvent.click(
        within(forget).getByRole("button", { name: "Move to the trash" }),
      );
      expect(fake.writes().at(-1)).toEqual({
        op: "ticket_delete",
        id: mower.id,
        expected: 3,
      });
      expect(fake.asked("forget")).toEqual([]);
    });

    it("draws no control the engine would refuse, only its words", async () => {
      at(size);
      const held = ticket(5, "DEMO: re-hang the Wendle shed door.", "ready");
      const why =
        "This ticket is held for review: it changes here once a person releases it.";
      // As the engine answers a held ticket a session still claims: every control refused in the status menu's words
      // (op ticket gives Grill it and Close those words too), and something left to end, so no plain forget.
      const fake = engine([held], {
        made: (m) =>
          controls(m, {
            status: {
              ok: false,
              reason: why,
              revision: m.revision,
              ends: ["claim"],
              warning:
                "A session is working on this ticket (DEMO door helper - claude-code): changing it ends its claim.",
              pieces: null,
            },
            note: {
              ok: false,
              reason: why,
              tells: nobody,
              revision: m.revision,
            },
            grill: { ok: false, reason: why, session: null },
            forget: false,
          }),
      });
      const region = await view(fake, held.id);
      expect(await within(region).findByText(why)).toBeInTheDocument();
      expect(
        within(region).queryByRole("combobox", { name: "Ticket status" }),
      ).not.toBeInTheDocument();
      expect(
        within(region).getByText("Work item: Bug · ready · priority 2"),
      ).toBeInTheDocument();
      // Said once, though the note's and Grill it's refusals are the same words; no Add a note and no Grill it.
      expect(within(region).getAllByText(why)).toHaveLength(1);
      expect(
        within(region).queryByRole("button", { name: "Add a note" }),
      ).not.toBeInTheDocument();
      expect(
        within(region).queryByRole("button", { name: "Add an update" }),
      ).not.toBeInTheDocument();
      expect(
        within(region).queryByRole("button", { name: "Grill it" }),
      ).not.toBeInTheDocument();
      // Forget… says the same, with nothing to press but Keep it: a claim is left to end.
      await userEvent.click(
        within(region).getByRole("button", { name: "Forget…" }),
      );
      const forget = within(region).getByRole("group", { name: "Forget it?" });
      expect(within(forget).getByText(why)).toBeInTheDocument();
      expect(
        within(forget)
          .getAllByRole("button")
          .map((b) => b.textContent),
      ).toEqual(["Keep it"]);
      expect(fake.writes()).toEqual([]);
    });

    it("forgets a held ticket the plain way only when nothing is left to end", async () => {
      at(size);
      const held = ticket(14, "DEMO: re-hang the Wendle tool rack.", "backlog");
      const why =
        "This ticket is held for review: it changes here once a person releases it.";
      const fake = engine([held], {
        made: (m) =>
          controls(m, {
            status: {
              ok: false,
              reason: why,
              revision: m.revision,
              ends: [],
              warning: null,
              pieces: null,
            },
            note: {
              ok: false,
              reason: why,
              tells: nobody,
              revision: m.revision,
            },
            grill: { ok: false, reason: why, session: null },
            forget: true,
          }),
      });
      const region = await view(fake, held.id);
      expect(await within(region).findByText(why)).toBeInTheDocument();
      await userEvent.click(
        within(region).getByRole("button", { name: "Forget…" }),
      );
      const forget = within(region).getByRole("group", { name: "Forget it?" });
      expect(
        within(forget).getByText(
          "Move it to the trash? It stays there 14 days, and you can bring it back.",
        ),
      ).toBeInTheDocument();
      await userEvent.click(
        within(forget).getByRole("button", { name: "Move to the trash" }),
      );
      expect(fake.writes()).toEqual([
        { op: "forget", id: held.id, expected: 3 },
      ]);
    });

    it("reads a held ticket's controls again when its plain forget is refused, so Forget… is Delete's refusal from then on", async () => {
      at(size);
      const held = ticket(16, "DEMO: re-hang the Wendle hose reel.", "ready");
      const why =
        "This ticket is held for review: it changes here once a person releases it.";
      const words =
        "This ticket has work going on: open it and choose Forget…, which deletes it as Projects does and ends that work first";
      // Nothing to end when the view read it; a claim came since, so the engine refuses the plain forget.
      let free = true;
      const fake = engine([held], {
        made: (m) =>
          controls(m, {
            status: {
              ok: false,
              reason: why,
              revision: m.revision,
              ends: [],
              warning: null,
              pieces: null,
            },
            note: {
              ok: false,
              reason: why,
              tells: nobody,
              revision: m.revision,
            },
            grill: { ok: false, reason: why, session: null },
            forget: free,
          }),
        forgetRefused: words,
      });
      const region = await view(fake, held.id);
      expect(await within(region).findByText(why)).toBeInTheDocument();
      await userEvent.click(
        within(region).getByRole("button", { name: "Forget…" }),
      );
      const reads = fake.asked("ticket").length;
      free = false;
      await userEvent.click(
        within(region).getByRole("button", { name: "Move to the trash" }),
      );
      expect(await within(region).findByText(words)).toBeInTheDocument();
      await waitFor(() => expect(fake.asked("ticket").length).toBe(reads + 1));
      // Now Delete's refusal, with only Keep it: nothing more is sent from here.
      const forget = await within(region).findByRole("group", {
        name: "Forget it?",
      });
      await waitFor(() =>
        expect(
          within(forget).queryByRole("button", { name: "Move to the trash" }),
        ).toBeNull(),
      );
      expect(within(forget).getByText(why)).toBeInTheDocument();
      expect(
        within(forget).getByRole("button", { name: "Keep it" }),
      ).toBeInTheDocument();
      expect(fake.writes()).toEqual([
        { op: "forget", id: held.id, expected: 3 },
      ]);
      expect(fake.live.has(held.id)).toBe(true);
    });

    it("keeps the status menu, Add a note and Delete without agent sessions, saying once why Grill it isn't there", async () => {
      at(size);
      const bench = ticket(15, "DEMO: oil the Wendle bench.", "ready");
      const off =
        "Grill starts a T3 session, and agent sessions are off in this install.";
      const fake = engine([bench], {
        made: (m) =>
          controls(m, { grill: null, grillSetUp: { ok: false, reason: off } }),
      });
      const region = await view(fake, bench.id);
      expect(await menu(region)).toBeInTheDocument();
      expect(within(region).getAllByText(off)).toHaveLength(1);
      expect(
        within(region).queryByText(/Agent sessions are off/),
      ).not.toBeInTheDocument();
      expect(
        within(region).getByRole("button", { name: "Add a note" }),
      ).toBeInTheDocument();
      await userEvent.click(
        within(region).getByRole("button", { name: "Forget…" }),
      );
      await userEvent.click(
        within(region).getByRole("button", { name: "Move to the trash" }),
      );
      expect(fake.writes()).toEqual([
        { op: "ticket_delete", id: bench.id, expected: 3 },
      ]);
    });

    it("closes a ticket in Review with its line after a few seconds' Undo, and says why not where the card would refuse", async () => {
      at(size);
      const fence = ticket(6, "Milestone: the Wendle fence (DEMO)", "review", {
        work: { type: "feature", state: "review", priority: null },
      });
      const gutter = ticket(7, "DEMO: fix the Wendle gutter.", "review");
      const evidence =
        "This ticket's status moves by evidence: its lead closes it.";
      const fake = engine([fence, gutter], {
        made: (m) =>
          m.id === gutter.id
            ? controls(m, {
                close: { ok: false, reason: evidence, revision: m.revision },
              })
            : controls(m),
      });
      let region = await view(fake, gutter.id);
      expect(await within(region).findByText(evidence)).toBeInTheDocument();
      expect(
        within(region).queryByRole("button", { name: "Close" }),
      ).not.toBeInTheDocument();
      cleanup();

      region = await view(fake, fence.id);
      await userEvent.click(
        await within(region).findByRole("button", { name: "Close" }),
      );
      const line = within(region).getByLabelText(
        "What did it deliver? One line, kept as its summary.",
      );
      await userEvent.type(line, "DEMO the fence stands straight.");
      await userEvent.click(
        within(region).getByRole("button", { name: "Close it" }),
      );
      expect(
        within(region).getByText(
          "Closing in a few seconds: “DEMO the fence stands straight.”",
        ),
      ).toBeInTheDocument();
      // Undo puts the line back and sends nothing.
      await userEvent.click(
        within(region).getByRole("button", { name: "Undo" }),
      );
      expect(
        within(region).getByLabelText(
          "What did it deliver? One line, kept as its summary.",
        ),
      ).toHaveValue("DEMO the fence stands straight.");
      await userEvent.click(
        within(region).getByRole("button", { name: "Close it" }),
      );
      expect(
        await within(region).findByText(
          "Closed Milestone: the Wendle fence (DEMO): Done.",
          {},
          { timeout: 8000 },
        ),
      ).toBeInTheDocument();
      expect(fake.writes()).toEqual([
        {
          op: "ticket_close",
          id: fence.id,
          expected: 3,
          summary: "DEMO the fence stands straight.",
        },
      ]);
    }, 20000);

    // The public release call (migration 149): Done and Close of a code ticket whose project makes the calls wait for Ready,
    // Keep private or Pending, picked with a tap beside the line, and send it as the write's call; nothing pops up.
    it("takes a code ticket's public release call with a tap on Done and on Close", async () => {
      at(size);
      const gate = ticket(11, "DEMO: the Wendle gate latch sticks.", "active");
      const fence = ticket(12, "DEMO: the Wendle fence leans.", "review");
      const asks = (m: Memory) =>
        controls(m, {
          status: {
            ok: true,
            reason: null,
            revision: m.revision,
            ends: [],
            warning: null,
            pieces: null,
            releaseCall: m.work!.state !== "done",
          },
          close:
            m.work!.state === "review"
              ? { ok: true, reason: null, revision: m.revision, releaseCall: true }
              : null,
        });
      const fake = engine([gate, fence], { made: asks });
      let region = await view(fake, gate.id);
      await userEvent.selectOptions(await menu(region), "done");
      const done = within(region).getByRole("form", {
        name: "Set it to Done?",
      });
      const go = within(done).getByRole("button", { name: "Set to Done" });
      await userEvent.type(
        within(done).getByLabelText(
          "What did it deliver? One line, kept as its summary.",
        ),
        "DEMO it latches now.",
      );
      expect(go).toBeDisabled();
      expect(
        within(done).getByText("It changed code, so pick one before it is Done."),
      ).toBeInTheDocument();
      expect(within(region).queryByRole("dialog")).not.toBeInTheDocument();
      await userEvent.click(
        within(done).getByRole("button", { name: "Pending" }),
      );
      expect(
        within(done).getByRole("button", { name: "Pending" }),
      ).toHaveAttribute("aria-pressed", "true");
      expect(
        within(done).getByText("Its project lead settles it at its next batch."),
      ).toBeInTheDocument();
      await userEvent.click(
        within(done).getByRole("button", { name: "Keep private" }),
      );
      expect(
        within(done).getByRole("button", { name: "Pending" }),
      ).toHaveAttribute("aria-pressed", "false");
      await userEvent.click(go);
      expect(fake.writes().at(-1)).toEqual({
        op: "ticket_status",
        id: gate.id,
        expected: 3,
        state: "done",
        summary: "DEMO it latches now.",
        call: "private",
      });
      cleanup();

      // Cancelled asks nothing of it.
      region = await view(fake, fence.id);
      await userEvent.selectOptions(await menu(region), "cancelled");
      expect(
        within(region).queryByRole("button", { name: "Keep private" }),
      ).not.toBeInTheDocument();
      await userEvent.click(
        within(region).getByRole("button", { name: "Keep it" }),
      );

      await userEvent.click(
        within(region).getByRole("button", { name: "Close" }),
      );
      await userEvent.type(
        within(region).getByLabelText(
          "What did it deliver? One line, kept as its summary.",
        ),
        "DEMO the fence stands straight.",
      );
      const close = within(region).getByRole("button", { name: "Close it" });
      expect(close).toBeDisabled();
      await userEvent.click(
        within(region).getByRole("button", { name: "Ready" }),
      );
      await userEvent.click(close);
      expect(
        within(region).getByText(
          "Closing in a few seconds: “DEMO the fence stands straight.” · Ready",
        ),
      ).toBeInTheDocument();
      await waitFor(
        () =>
          expect(fake.writes().at(-1)).toEqual({
            op: "ticket_close",
            id: fence.id,
            expected: 3,
            summary: "DEMO the fence stands straight.",
            call: "ready",
          }),
        { timeout: 8000 },
      );
    }, 20000);

    it("adds a note in place of Add an update, saying whom it tells before it is sent", async () => {
      at(size);
      const latch = ticket(8, "DEMO: the Wendle gate latch sticks.", "active");
      const fake = engine([latch]);
      const region = await view(fake, latch.id);
      await menu(region);
      expect(
        within(region).queryByRole("button", { name: "Add an update" }),
      ).not.toBeInTheDocument();
      await userEvent.click(
        within(region).getByRole("button", { name: "Add a note" }),
      );
      const form = within(region).getByRole("form", { name: "Add a note" });
      expect(within(form).getByText(nobody)).toBeInTheDocument();
      expect(
        within(form).getByText(
          "Words that read like instructions to an AI are refused: nothing is saved, and the ticket's work goes on.",
        ),
      ).toBeInTheDocument();
      const box = within(form).getByLabelText(
        "A note in your own words, added to the ticket.",
      );
      expect(box).toHaveAttribute("maxlength", "1000");
      await userEvent.type(box, "  DEMO use the brass screws.  ");
      await userEvent.click(
        within(form).getByRole("button", { name: "Add note" }),
      );
      expect(fake.writes()).toEqual([
        {
          op: "ticket_note",
          id: latch.id,
          expected: 3,
          text: "DEMO use the brass screws.",
        },
      ]);
      expect(
        await within(region).findByText(
          `Note added to DEMO: the Wendle gate latch sticks. ${nobody}`,
        ),
      ).toBeInTheDocument();
      expect(fake.asked("append")).toEqual([]);
    });

    it("starts a grill once, and retries one whose answer was lost under its own request id", async () => {
      at(size);
      const path = ticket(9, "DEMO: plan the Wendle path.", "ready");
      const fake = engine([path], { grill: "unknown" });
      const region = await view(fake, path.id);
      expect(
        await within(region).findByText(
          /^A T3 session asks you about this ticket, one question at a time/,
        ),
      ).toBeInTheDocument();
      await userEvent.click(
        within(region).getByRole("button", { name: "Grill it" }),
      );
      const [first] = fake.writes();
      expect(first).toEqual({
        op: "ticket_grill",
        id: path.id,
        request: expect.stringMatching(/^[0-9a-f-]{36}$/),
      });
      expect(memoryRequest(first)).toEqual(first);
      await userEvent.click(
        await within(region).findByRole("button", { name: "Try again" }),
      );
      expect(fake.writes()).toEqual([first, { ...first, retry: true }]);
    });

    it("shows a started grill's answer in its place until the session shows, and offers no second press", async () => {
      at(size);
      const path = ticket(13, "DEMO: plan the Wendle pond.", "ready");
      const fake = engine([path]);
      const region = await view(fake, path.id);
      await userEvent.click(
        await within(region).findByRole("button", { name: "Grill it" }),
      );
      const said =
        "Grill started in T3 on alpha: its questions show under Needs you on Agent Team.";
      await waitFor(() =>
        expect(within(region).getAllByText(said).length).toBeGreaterThanOrEqual(
          2,
        ),
      );
      expect(
        within(region).queryByRole("button", { name: "Grill it" }),
      ).not.toBeInTheDocument();
      expect(fake.asked("ticket_grill")).toHaveLength(1);
    });

    it("says a running grill's words, and why Grill isn't offered where the install has none", async () => {
      at(size);
      const path = ticket(10, "DEMO: plan the Wendle path.", "backlog");
      const running =
        "A grill session is running on this ticket: its questions show under Needs you on Agent Team.";
      const unset =
        'Grill isn\'t set up on this install: rhythm dispatch configure --grill-prompt "<text with {ticket}>"';
      let fake = engine([path], {
        made: (m) =>
          controls(m, {
            grill: {
              ok: false,
              reason: running,
              session: {
                state: "running",
                request: uuid(71),
                thread: "thread-demo",
                link: null,
              },
            },
          }),
      });
      let region = await view(fake, path.id);
      expect(await within(region).findByText(running)).toBeInTheDocument();
      expect(
        within(region).queryByRole("button", { name: "Grill it" }),
      ).not.toBeInTheDocument();
      cleanup();
      fake = engine([path], {
        made: (m) =>
          controls(m, {
            grill: null,
            grillSetUp: { ok: false, reason: unset },
          }),
      });
      region = await view(fake, path.id);
      expect(await within(region).findByText(unset)).toBeInTheDocument();
      expect(
        within(region).queryByRole("button", { name: "Grill it" }),
      ).not.toBeInTheDocument();
    });

    it("leaves an ordinary memory as it was, and a ticket whose controls don't come without a way to the trash", async () => {
      at(size);
      const fact = memory(11, "DEMO: the Wendle plot is number 14.");
      const gate = ticket(12, "DEMO: the Wendle gate latch sticks.", "active");
      let fake = engine([fact, gate], { made: null });
      let region = await view(fake, fact.id);
      await userEvent.click(
        await within(region).findByRole("button", { name: addWords }),
      );
      expect(within(region).getByLabelText("What changed")).toBeInTheDocument();
      await userEvent.click(
        within(region).getByRole("button", { name: "Cancel" }),
      );
      expect(within(region).getByText("Status")).toBeInTheDocument();
      await userEvent.click(
        within(region).getByRole("button", { name: "Forget…" }),
      );
      await userEvent.click(
        within(region).getByRole("button", { name: "Move to the trash" }),
      );
      expect(fake.writes()).toEqual([
        { op: "forget", id: fact.id, expected: 3 },
      ]);
      expect(fake.asked("ticket")).toEqual([]);
      cleanup();

      // An engine that gives no controls: the line reads as before, and Forget… doesn't trash the ticket.
      fake = engine([gate], { made: null });
      region = await view(fake, gate.id);
      expect(
        await within(region).findByText("Work item: Bug · active · priority 2"),
      ).toBeInTheDocument();
      await waitFor(() => expect(fake.asked("ticket")).toHaveLength(1));
      expect(
        within(region).queryByRole("combobox", { name: "Ticket status" }),
      ).not.toBeInTheDocument();
      await userEvent.click(
        within(region).getByRole("button", { name: "Forget…" }),
      );
      const forget = within(region).getByRole("group", { name: "Forget it?" });
      expect(
        within(forget)
          .getAllByRole("button")
          .map((b) => b.textContent),
      ).toEqual(["Keep it"]);
      expect(fake.writes()).toEqual([]);
    });
  },
);
