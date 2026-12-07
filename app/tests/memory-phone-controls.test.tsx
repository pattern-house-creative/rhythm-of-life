// Memories on a phone (docs/dev/design-system.md): every control the view had there before the memories came first, reached by name from
// where it is now, in each state that offers one of its own; and what unfolds in place: focus into it and back to its line, Escape, and
// the words typed in it. Each place's controls are counted too, so one that goes missing or turns up twice fails here. The other
// sections' own controls are the same at both sizes. The install is made up (memorySample.ts); sizes are measured in a real browser
// (memory-browser.tsx).
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import MemoriesPlace from "../src/MemoriesPlace";
import type { MemoryClient, MemoryReply } from "../src/memories";
import { readSignIn } from "../src/signInState";
import { sample, sampleClient, sampleId, sampleMemories } from "./memorySample";
import { wholeInstall } from "./phoneFake";

// The phone, and a turn of the window to a desktop's size and back while the view is open.
let size: "phone" | "desktop" = "phone";
const turned = new Set<() => void>();
const turn = (to: typeof size) =>
  act(async () => {
    size = to;
    for (const told of turned) told();
  });
let standard: ((query: string) => MediaQueryList) | undefined;
beforeEach(() => {
  size = "phone";
  standard = vi.mocked(window.matchMedia).getMockImplementation() as (
    query: string,
  ) => MediaQueryList;
  vi.mocked(window.matchMedia).mockImplementation(
    (query: string) =>
      ({
        get matches() {
          return query.includes(
            size === "phone" ? "max-width: 760px" : "min-width: 1100px",
          );
        },
        media: query,
        addListener: vi.fn(),
        removeListener: vi.fn(),
        addEventListener: (_: string, told: () => void) => turned.add(told),
        removeEventListener: (_: string, told: () => void) =>
          turned.delete(told),
      }) as unknown as MediaQueryList,
  );
  Element.prototype.scrollIntoView = vi.fn();
});
afterEach(() => {
  vi.mocked(window.matchMedia).mockImplementation(standard!);
  delete (Element.prototype as Partial<Element>).scrollIntoView;
});

// As a phone has it: a place of its own (docs/dev/screens.md, One place per thing on a phone).
async function memories(client: MemoryClient = sampleClient().client) {
  render(<MemoriesPlace client={client} onClose={vi.fn()} />);
  const region = await screen.findByRole("region", { name: "Memories" });
  await waitFor(() =>
    expect(within(region).getByRole("heading", { level: 2 })).toHaveFocus(),
  );
  return region;
}

// One control: its role and its name now. `was`: what the phone called it before, when that changed.
type Control = [role: string, name: string | RegExp, was?: string];
const button = (name: string | RegExp, was?: string): Control => [
  "button",
  name,
  was,
];
const pick = (name: string): Control => ["combobox", name];

// What a person can use in one place, folded things aside.
const usable = (place: Element) =>
  [
    ...place.querySelectorAll<HTMLElement>(
      "button, a[href], input, select, textarea, summary",
    ),
  ].filter((el) => !el.closest("[hidden]"));
// Each control is in that place by its name, and there is nothing else there.
function holds(place: HTMLElement, controls: Control[]) {
  for (const [role, name] of controls)
    expect(within(place).getByRole(role, { name })).toBeVisible();
  expect(usable(place).map((el) => el.textContent || el.id)).toHaveLength(
    controls.length,
  );
}
const gone = (place: HTMLElement, controls: Control[]) => {
  for (const [role, name] of controls)
    expect(within(place).queryByRole(role, { name })).toBeNull();
};
const line = (name: string | RegExp) => screen.getByRole("button", { name });
const fold = (of: HTMLElement) =>
  of
    .getAttribute("aria-controls")!
    .split(" ")
    .map((id) => document.getElementById(id)!);

const top: Control[] = [
  button("Close memories"),
  ["searchbox", "Search memories", "Search memory text"],
  button("Find"),
];
const sections = [
  "Recent",
  "Tasks",
  "Due",
  "Decisions",
  "Standing",
  "Collections",
  "AI changes",
  "Review, 1 waiting",
  "Copies",
  "Conflicts",
  "To check, 2 waiting",
  "Insights",
  "Pairs",
  "Trash",
  "Settings",
];
const filters = [
  pick("Status"),
  pick("Kind"),
  pick("Collection"),
  pick("Tag"),
  pick("Work"),
  pick("Work type"),
  pick("Priority"),
];

describe("the list: every control the phone had, by name", () => {
  it.each([
    ["on", true],
    ["off", false],
  ])("with memory scopes %s", async (_, levels) => {
    const region = await memories(sampleClient({ levels }).client);
    await screen.findByText("The allotment gate code changes on Mondays.");
    const strip = screen.getByRole("toolbar", { name: "Memory sections" });
    await within(strip).findByRole("button", { name: "Review, 1 waiting" });

    // The title and the one row: the words to look for, and Filter.
    const bar = region.querySelector<HTMLElement>(".reader-bar")!;
    for (const [role, name] of [...top, button("Filter")])
      expect(within(bar).getByRole(role, { name })).toBeVisible();

    // Every section is on the strip, in its order.
    expect(
      within(strip)
        .getAllByRole("button")
        .map((b) => b.getAttribute("aria-label") ?? b.textContent!.trim()),
    ).toEqual(sections);

    // Each filter, and choosing several, under Filter; the box on each row once several are chosen.
    const picks = [...(levels ? [pick("Scope")] : []), ...filters];
    gone(region, picks);
    await userEvent.click(line("Filter"));
    const [filter] = fold(line("Filter"));
    expect(filter).toHaveAccessibleName("Filter");
    holds(filter, [...picks, ["checkbox", "Choose several"]]);
    expect(within(filter).getByText("12 memories.")).toBeVisible();
    const rows = within(
      screen.getByRole("list", { name: "Recent memories" }),
    ).getAllByRole("listitem");
    expect(rows).toHaveLength(12);
    expect(within(rows[0]).queryByRole("checkbox")).toBeNull();
    await userEvent.click(
      within(filter).getByRole("checkbox", { name: "Choose several" }),
    );
    for (const [i, m] of sampleMemories().entries()) {
      const words = m.held ? "a memory held for review" : m.content!;
      expect(
        within(rows[i]).getByRole("checkbox", {
          name: `Choose: ${words.slice(0, 60)}`.trim(),
        }),
      ).toBeVisible();
      // The row itself opens the memory, named by its words, its day and its collection.
      expect(
        within(rows[i]).getByRole("button", {
          name: new RegExp(
            `^${m.held ? "Held for review" : m.content!.slice(0, 30)}.*\\d+ Nov${m.project ? ` · ${m.project.slug}` : ""}$`,
          ),
        }),
      ).toBeVisible();
    }

    // Saving, and saving pages from the browser, under the bottom line.
    gone(region, [
      ["textbox", "Save a memory"],
      button("Save"),
      button("Copy the bookmark"),
    ]);
    await userEvent.click(line("Save a memory"));
    const [save] = fold(line("Save a memory"));
    expect(
      within(save).getByRole("textbox", { name: "Save a memory" }),
    ).toBeVisible();
    expect(within(save).getByRole("button", { name: "Save" })).toBeVisible();
    await userEvent.click(
      within(save).getByText("Save pages from your browser"),
    );
    expect(within(save).getByText(/^Save to /)).toBeVisible();
    expect(
      within(save).getByRole("button", { name: "Copy the bookmark" }),
    ).toBeVisible();
    expect(usable(save)).toHaveLength(5);
  });

  it("the steps for several chosen, which end the choosing when they are done", async () => {
    const { client } = sampleClient();
    await memories({
      ...client,
      call: ((request: { op: string; memories?: { id: string }[] }) =>
        request.op === "forget_all"
          ? Promise.resolve({
              available: true,
              ok: true,
              results: request.memories!.map((x, i) => ({
                id: x.id,
                result: "forgotten",
                nonce: sampleId(910 + i),
                days: 14,
                cascade: null,
              })),
            })
          : client.call(request)) as unknown as MemoryClient["call"],
    });
    await screen.findByText("The allotment gate code changes on Mondays.");
    await userEvent.click(line("Filter"));
    await userEvent.click(
      screen.getByRole("checkbox", { name: "Choose several" }),
    );
    await userEvent.click(line("Filter"));
    for (const words of ["Choose: Present idea", "Choose: The spare key"])
      await userEvent.click(
        screen.getByRole("checkbox", { name: new RegExp(`^${words}`) }),
      );
    const chosen = screen.getByRole("group", {
      name: "The memories you chose",
    });
    holds(chosen, [
      button("Forget…"),
      button("Share with Family…"),
      button("Make private…"),
      button("Choose all 12 shown"),
      button("Clear choice"),
    ]);
    await userEvent.click(
      within(chosen).getByRole("button", { name: "Forget…" }),
    );
    await userEvent.click(
      screen.getByRole("button", { name: "Move to the trash" }),
    );
    expect(
      await screen.findByText(/^Moved 2 memories to the trash/),
    ).toBeVisible();
    await waitFor(() =>
      expect(screen.queryAllByRole("checkbox")).toHaveLength(0),
    );
  });
});

// What an open memory offers: beside its words, at the bottom, and under More, in the order it stands there.
const first = [button("Edit"), button("Add a note", "Add an update")];
const organising = [
  button("Collection and tags…"),
  button("Kind and importance…"),
];
const standing = (ticket = false) => [
  pick(ticket ? "Memory status" : "Status"),
  pick("Capsule slot"),
];
const last = [
  button("Undo last change"),
  button("History"),
  button("Links"),
  button("Forget…"),
];
interface Offers {
  words?: Control[];
  work?: Control[];
  more?: Control[];
  held?: boolean;
  ticket?: boolean;
  // Whose memory it is, offered while memory scopes are on.
  whose: Control;
  // What its lines of facts say, always shown.
  says: RegExp[];
}
const mine = button("Make it mine…");
const offers: Record<keyof typeof sample, Offers> = {
  plain: {
    whose: mine,
    says: [/^Draft · .* · garden · 30 Nov$/, /^#allotment$/],
  },
  active: {
    ticket: true,
    work: [pick("Ticket status"), button("Release claim")],
    whose: mine,
    says: [
      /^Draft · .* · garden · 29 Nov$/,
      /^Bug · (Active|In progress) · priority 2$/i,
    ],
  },
  confirmed: { whose: mine, says: [/^Confirmed · .* · home · 28 Nov$/] },
  decision: { whose: mine, says: [/^Confirmed · .* · 27 Nov$/, /^#decision$/] },
  held: {
    held: true,
    words: [button("Release…")],
    whose: mine,
    says: [/^Held · Draft · .* · 26 Nov$/],
  },
  privateNote: {
    whose: button("Share with Family…"),
    says: [/^Draft · .* · 25 Nov$/],
  },
  review: {
    ticket: true,
    work: [pick("Ticket status"), button("Close")],
    whose: mine,
    says: [/^Draft · .* · garden · 24 Nov$/, /^Task · (In )?review$/i],
  },
  ready: {
    ticket: true,
    work: [pick("Ticket status"), button("Grill it")],
    whose: mine,
    says: [/^Draft · .* · garden · 23 Nov$/, /^Task · Ready · priority 3$/i],
  },
  replaced: {
    words: [button("Open what replaced it")],
    whose: mine,
    says: [/^Draft · .* · home · 22 Nov$/],
  },
  flagged: {
    words: [
      button("Open the memory it was built on"),
      button("It still holds: take the flag off"),
    ],
    whose: mine,
    says: [/^Draft · .* · 21 Nov$/],
  },
  idea: {
    more: [button("Start a project…")],
    whose: mine,
    says: [/^Draft · .* · project-ideas · 20 Nov$/, /^#project-idea$/],
  },
  family: {
    whose: button("Make private…"),
    says: [/^Draft · .* · home · 19 Nov$/],
  },
};
const opening = async (which: keyof typeof sample) => {
  const m = sampleMemories().find((x) => x.id === sample[which])!;
  const list = await screen.findByRole("list", { name: "Recent memories" });
  await userEvent.click(
    await within(list).findByRole("button", {
      name: new RegExp(
        `^${m.held ? "Held for review" : m.content!.slice(0, 30)}`,
      ),
    }),
  );
  return screen.findByRole("article", { name: "Memory" });
};

describe("one memory: every control the phone had, by name", () => {
  const states = Object.keys(offers) as (keyof typeof sample)[];
  it.each(
    states.flatMap((which) => [
      [which, "on", true] as const,
      [which, "off", false] as const,
    ]),
  )("%s, with memory scopes %s", async (which, _, levels) => {
    const o = offers[which];
    const region = await memories(sampleClient({ levels }).client);
    const article = await opening(which);
    await screen.findByRole("button", { name: "Add a note" });
    const under = [
      ...(o.more ?? []),
      ...(o.held ? [] : organising),
      ...standing(o.ticket),
      ...(levels ? [o.whose] : []),
      ...last,
    ];

    // The way back, the words, its facts, and what stands beside the words.
    holds(region.querySelector<HTMLElement>(".reader-bar")!, [
      button("Back to Memories", "Back to the list"),
    ]);
    holds(article, o.words ?? []);
    const said = article.querySelector<HTMLElement>(".memory-facts")!;
    for (const says of o.says)
      expect(
        within(said).getByText(
          (_, el) =>
            el?.tagName === "P" &&
            says.test(el.textContent!.replace(/\s+/g, " ").trim()),
        ),
      ).toBeVisible();

    // The two first steps and More, at the bottom.
    holds(screen.getByRole("group", { name: "This memory" }), [
      ...first,
      button("More"),
    ]);

    // Everything else, under More.
    gone(article, [...(o.work ?? []), ...under]);
    await userEvent.click(line("More"));
    const [facts, steps] = fold(line("More"));
    expect(facts).toHaveAccessibleName("More about this memory");
    expect(facts).toHaveTextContent(/revision 4/);
    holds(facts, o.work ?? []);
    holds(
      within(steps).getByRole("group", { name: "More for this memory" }),
      under,
    );
    await userEvent.click(line("More"));
    gone(article, [...(o.work ?? []), ...under]);
  });

  // Locking (docs/security.md, Locked things): the person's own Private note, while their session reaches their vault.
  const now = "2026-11-20T09:00:00.000Z";
  async function vault(answer: {
    offered: boolean;
    lockable?: boolean;
    items?: number;
  }) {
    const json = (value: unknown) =>
      new Response(JSON.stringify(value), {
        headers: { "content-type": "application/json" },
      });
    vi.mocked(fetch).mockImplementation(async (url, init) => {
      if (url === "/api/viewer")
        return json({
          available: true,
          required: false,
          person: { id: "alex", name: "Alex" },
          screen: null,
          admin: false,
        });
      if (url !== "/api/vault" || !answer.offered)
        return new Response("", { status: 404 });
      const asked = init?.body ? JSON.parse(String(init.body)) : null;
      if (asked?.op === "lockable")
        return json({
          available: true,
          ok: true,
          notes: asked.ids.map((id: string) => ({
            id,
            lockable: answer.lockable !== false,
            reason: answer.lockable === false ? "A source keeps it" : null,
          })),
        });
      if (asked?.op === "list")
        return json({
          available: true,
          ok: true,
          items: [
            {
              id: sampleId(70),
              kind: "note",
              size: 120,
              created: now,
              updated: now,
              locked: now,
            },
          ],
        });
      return json({
        available: true,
        ok: true,
        person: "alex",
        vault: {
          iterations: 600_000,
          salt: "A".repeat(24),
          wrapped: "A".repeat(84),
          recoveryKey: sampleId(71),
          revision: 1,
          since: now,
          changed: now,
        },
        recovery: null,
        mayMakeKit: false,
        mayRecover: false,
        waiting: null,
        items: answer.items ?? 0,
      });
    });
    await act(async () => void (await readSignIn()));
  }
  // Nobody is signed in again, so what one test's vault said is not the next one's.
  afterEach(async () => {
    vi.mocked(fetch).mockImplementation(
      async () => new Response("", { status: 404 }),
    );
    await act(async () => void (await readSignIn()));
  });

  it("a private note while the vault is offered: Lock… is under More, with its question in place", async () => {
    await vault({ offered: true });
    await memories();
    await opening("privateNote");
    gone(document.body, [button("Lock…")]);
    await userEvent.click(line("More"));
    await userEvent.click(await screen.findByRole("button", { name: "Lock…" }));
    const asked = screen.getByRole("group", { name: "Lock this note?" });
    expect(asked).toBeVisible();
    await waitFor(() =>
      expect(asked.contains(document.activeElement)).toBe(true),
    );
    await userEvent.click(
      within(asked).getByRole("button", { name: "Keep it as it is" }),
    );
    expect(await screen.findByRole("button", { name: "Lock…" })).toBeVisible();
  });

  it("a note that can't be locked says why, under More", async () => {
    await vault({ offered: true, lockable: false });
    await memories();
    await opening("privateNote");
    const why = await screen.findByText(/Can’t be locked: A source keeps it/);
    expect(why).not.toBeVisible();
    await userEvent.click(line("More"));
    expect(why).toBeVisible();
    gone(document.body, [button("Lock…")]);
  });

  it("without a vault offered nothing is said of locking", async () => {
    await vault({ offered: false });
    await memories();
    await opening("privateNote");
    await userEvent.click(line("More"));
    expect(line("Share with Family…")).toBeVisible();
    expect(screen.queryByText(/lock/i)).toBeNull();
  });

  it("a locked note stays a row of the list, opened in place", async () => {
    await vault({ offered: true, items: 1 });
    await memories();
    const row = await screen.findByRole("button", { name: /^Locked note/ });
    await userEvent.click(row);
    expect(row).toHaveAttribute("aria-expanded", "true");
    expect(screen.getByLabelText("Vault passphrase")).toBeVisible();
    expect(screen.getByRole("button", { name: "Open" })).toBeVisible();
  });
});

describe("the other sections keep their own controls under the same top", () => {
  it("each is the same at a phone's size and a desktop's, with the search over it and no form first", async () => {
    const region = await memories(wholeInstall().client);
    const strip = () =>
      screen.getByRole("toolbar", { name: "Memory sections" });
    const body = () => region.querySelector<HTMLElement>(".memory-body")!;
    const named = () =>
      usable(body()).map(
        (el) =>
          el.getAttribute("aria-label") ||
          el.textContent!.trim() ||
          (el as HTMLInputElement).labels?.[0]?.textContent?.trim(),
      );
    let controls = 0;
    for (const section of sections.slice(1).map((s) => s.split(",")[0])) {
      const go = new RegExp(`^${section}`);
      await userEvent.click(within(strip()).getByRole("button", { name: go }));
      await act(async () => {});
      for (const [role, name] of top)
        expect(screen.getByRole(role, { name }), section).toBeVisible();
      gone(region, [button(/^Filter/), button(/^Save a memory/)]);
      const onPhone = named();
      controls += onPhone.length;
      await turn("desktop");
      expect(named(), section).toEqual(onPhone);
      await turn("phone");
      expect(named(), section).toEqual(onPhone);
    }
    expect(controls).toBeGreaterThan(40);
  }, 30_000);
});

describe("what unfolds in place", () => {
  const listed = () =>
    screen.findByText("The allotment gate code changes on Mondays.");

  it("Filter: focus goes into it, and back to its line when Escape folds it; nothing is a popup", async () => {
    const user = userEvent.setup();
    const region = await memories();
    await listed();
    expect(line("Filter")).toHaveAttribute("aria-expanded", "false");
    await user.click(line("Filter"));
    expect(line("Filter")).toHaveAttribute("aria-expanded", "true");
    const [filter] = fold(line("Filter"));
    await waitFor(() =>
      expect(filter.contains(document.activeElement)).toBe(true),
    );
    expect(
      document.querySelector("[role=dialog], dialog, [aria-modal]"),
    ).toBeNull();
    await user.keyboard("{Escape}");
    expect(filter).not.toBeVisible();
    expect(line("Filter")).toHaveFocus();
    expect(region).toBeInTheDocument();
  });

  it("a filter in force shows on the line, with how many were found, and one tap beside it lets go of them all", async () => {
    const user = userEvent.setup();
    await memories();
    await listed();
    expect(screen.queryByRole("button", { name: "Clear filters" })).toBeNull();
    await user.click(line("Filter"));
    await user.selectOptions(
      screen.getByRole("combobox", { name: "Collection" }),
      await screen.findByRole("option", { name: /^Garden/ }),
    );
    await user.selectOptions(
      screen.getByRole("combobox", { name: "Status" }),
      "draft",
    );
    expect(await screen.findByText("4 memories match.")).toBeVisible();
    await user.click(line("Filter, 2 in force"));
    // Folded, the list says what it found; it is said once.
    expect(screen.getByText("4 memories match.")).toBeVisible();
    await user.click(line("Clear filters"));
    await waitFor(() => expect(line("Filter")).toHaveFocus());
    expect(screen.queryByText(/match/)).toBeNull();
    await waitFor(() =>
      expect(
        within(
          screen.getByRole("list", { name: "Recent memories" }),
        ).getAllByRole("listitem"),
      ).toHaveLength(12),
    );
  });

  it("words looked for from another section are looked for in the list, which says how many it found", async () => {
    const user = userEvent.setup();
    const { client, calls } = sampleClient();
    await memories(client);
    await user.click(await screen.findByRole("button", { name: "Trash" }));
    expect(
      await screen.findByRole("heading", { name: "Trash" }),
    ).toBeInTheDocument();
    await user.type(
      screen.getByRole("searchbox", { name: "Search memories" }),
      "gate{Enter}",
    );
    expect(
      await screen.findByRole("heading", { name: "Memories" }),
    ).toBeInTheDocument();
    expect(await screen.findByText("2 memories match.")).toBeVisible();
    expect(calls.filter((c) => c.op === "list").at(-1)).toMatchObject({
      query: "gate",
    });
    // Words are no filter: they show in their own box, and Clear filters empties it.
    expect(line("Filter")).toBeVisible();
    await user.click(line("Clear filters"));
    expect(
      screen.getByRole("searchbox", { name: "Search memories" }),
    ).toHaveValue("");
  });

  it("saving: its words stay when it folds, in another section, on an open memory, at another size and when the page comes back", async () => {
    const user = userEvent.setup();
    await memories();
    await listed();
    const words = "The kettle lives on the left.";
    const box = () => screen.getByRole("textbox", { name: "Save a memory" });
    await user.click(line("Save a memory"));
    expect(box()).toHaveFocus();
    await user.type(box(), words);
    await user.keyboard("{Escape}");
    expect(line(/^Save a memory ?· words not saved yet$/)).toHaveFocus();

    await user.click(screen.getByRole("button", { name: "Due" }));
    expect(screen.queryByRole("button", { name: /^Save a memory/ })).toBeNull();
    await user.click(screen.getByRole("button", { name: "Recent" }));
    await opening("plain");
    await user.click(line("Back to Memories"));
    await user.click(line(/^Save a memory ?· /));
    expect(box()).toHaveValue(words);

    await turn("desktop");
    expect(box()).toHaveValue(words);
    await turn("phone");
    await act(async () => {
      document.dispatchEvent(new Event("visibilitychange"));
    });
    expect(box()).toHaveValue(words);
  });

  it("a tap on Save folds the form over the new memory; from the keyboard it stays open for the next one", async () => {
    const user = userEvent.setup();
    await memories();
    await listed();
    const box = () => screen.getByRole("textbox", { name: "Save a memory" });
    await user.click(line("Save a memory"));
    await user.type(box(), "The kettle lives on the left.");
    await user.click(screen.getByRole("button", { name: "Save" }));
    expect(await screen.findByText(/^Saved as a draft/)).toBeVisible();
    await waitFor(() =>
      expect(line("Save a memory")).toHaveAttribute("aria-expanded", "false"),
    );
    expect(
      await screen.findByRole("button", { name: /^The kettle lives/ }),
    ).toBeVisible();

    await user.click(line("Save a memory"));
    await user.type(box(), "The lid is blue.");
    await user.tab();
    expect(screen.getByRole("button", { name: "Save" })).toHaveFocus();
    await user.keyboard("{Enter}");
    await waitFor(() => expect(box()).toHaveValue(""));
    expect(line("Save a memory")).toHaveAttribute("aria-expanded", "true");
    expect(box()).toHaveFocus();
  });

  it("More: focus goes into it and back, Escape folds it before it leaves the memory, and a memory opens with it folded", async () => {
    const user = userEvent.setup();
    await memories();
    await opening("plain");
    await user.click(line("More"));
    const [facts, steps] = fold(line("More"));
    await waitFor(() =>
      expect(
        facts.contains(document.activeElement) ||
          steps.contains(document.activeElement),
      ).toBe(true),
    );
    await user.keyboard("{Escape}");
    expect(steps).not.toBeVisible();
    expect(line("More")).toHaveFocus();
    await user.click(line("More"));
    // A step asked under it takes its place, with the bottom line away, and Escape goes back to what asked.
    await user.click(line("Forget…"));
    const asked = screen.getByRole("group", { name: "Forget it?" });
    await waitFor(() =>
      expect(asked.contains(document.activeElement)).toBe(true),
    );
    expect(screen.queryByRole("group", { name: "This memory" })).toBeNull();
    await user.keyboard("{Escape}");
    await waitFor(() => expect(line("Forget…")).toHaveFocus());
    await user.keyboard("{Escape}");
    expect(line("More")).toHaveAttribute("aria-expanded", "false");
    await user.keyboard("{Escape}");
    await opening("family");
    expect(line("More")).toHaveAttribute("aria-expanded", "false");
  });

  // An engine that can't be reached for a moment, as when a phone wakes before its network does.
  function failing() {
    const { client } = sampleClient();
    const state = { lost: false };
    return {
      state,
      client: {
        ...client,
        call: ((request: Record<string, unknown>) =>
          state.lost
            ? Promise.resolve({
                available: true,
                ok: false,
                code: "unavailable",
                reason: "Rhythm can't be reached.",
                revision: null,
                known: [],
              } as unknown as MemoryReply<never>)
            : client.call(request)) as MemoryClient["call"],
      },
    };
  }
  it.each([
    ["an edit", "plain", "Edit"],
    ["a note", "plain", "Add a note"],
    ["an edit of a ticket", "ready", "Edit"],
    ["a ticket's note", "ready", "Add a note"],
  ] as const)(
    "%s keeps its words at another size and when the page comes back, reached or not",
    async (_, which, opens) => {
      const user = userEvent.setup();
      const { client, state } = failing();
      await memories(client);
      const article = await opening(which);
      await user.click(await screen.findByRole("button", { name: opens }));
      const box = () => within(article).getByRole("textbox");
      await waitFor(() => expect(box()).toHaveFocus());
      await user.clear(box());
      await user.type(box(), "Typed on the way.");
      for (const lost of [false, true]) {
        state.lost = lost;
        await act(async () => {
          document.dispatchEvent(new Event("visibilitychange"));
        });
        expect(box()).toHaveValue("Typed on the way.");
      }
      await turn("desktop");
      expect(box()).toHaveValue("Typed on the way.");
      await turn("phone");
      expect(box()).toHaveValue("Typed on the way.");
      await user.click(screen.getByRole("button", { name: "Cancel" }));
      await waitFor(() => expect(line(opens)).toHaveFocus());
    },
  );
});
