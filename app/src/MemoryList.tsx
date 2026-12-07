import { useRef } from "react";
import { Search, SlidersHorizontal, X } from "lucide-react";
import { personName } from "./instance";
import {
  maxQuery,
  releaseAllMax,
  stateNames,
  statusNames,
  workStateNames,
  workStates,
  workTypeNames,
  workTypes,
  workWords,
} from "./memories";
import type {
  Memory,
  MemoryForgottenAll,
  MemoryProject,
  MemoryReads,
  MemoryRestoredAll,
  MemoryScope,
  MemorySharedAll,
  MemoryStatus,
  TagCount,
  WorkListed,
  WorkType,
} from "./memories";
import { cascadeWords } from "./memories";
import { BulkBar, several, severalWords } from "./MemoryBulk";
import type { BulkAction } from "./MemoryBulk";
import {
  cascades,
  counted,
  kindNames,
  scopeName,
  shortDay,
  when,
  workWho,
} from "./memoryScreen";
import type { MemoryTools } from "./memoryScreen";
import type { Fold } from "./memoryPhone";
import { LockedRow } from "./Vault";
import { useLockedItems } from "./vault/state";
import type { LockedItem } from "./vault/api";

// The list under the quick capture (SB-P6-01): its filters, each narrowing what this reader reads already, a count that is the
// whole list's length and tags with how many carry each, both from the engine's own predicates (op tags), and a box on each row
// for the steps that take several: forget, and with memory.share on share or make private. Each step says what it did, and a
// forget of several can be undone at once. What it filters by and which rows are chosen live in MemoryView, so they survive
// opening a memory and coming back. Since run 22 it also filters by kind and by words its memories hold (op list's and tags'
// query), looked for once a person asks, never on each key, so its count is still the length of what it lists. With the
// engine's memory.work on (migration 079) it is a project's backlog too: its work filter keeps work items only, by state, type
// and priority, and a work item's row says what it is. The list is still the one list; nothing here changes a work item.
// On a phone (memoryPhone.ts) the words to look for stand at the top of the view with Filter beside them, which unfolds the filters,
// the count and choosing several (MemoryTop); a row is its words over the day and the collection, and has a box only while several
// are being chosen.

export interface MemoryFilters {
  scope?: MemoryScope;
  status?: MemoryStatus;
  kind?: "episodic" | "semantic";
  tag?: string;
  // Words its memories hold, as they were asked for.
  query?: string;
  // A slug may be in each scope a reader reads, so a project is named with its scope.
  project?: { id: string; slug: string; scope: MemoryScope };
  // Work items only (migration 079): all of them, the open ones or one state's; of one type; of one priority, 0 for those
  // nobody ranked. Offered only while the install has work items on.
  work?: WorkListed;
  workType?: WorkType;
  workPriority?: number;
}

// A filter as a list and its tags take it. A project's own scope is the one it is read in.
// eslint-disable-next-line react/only-export-components -- Shared feature API; edits to this module may reload its consumers.
export const filterArgs = (
  f: MemoryFilters,
): Record<string, string | number> => ({
  ...(f.scope ? { scope: f.scope } : {}),
  ...(f.status ? { status: f.status } : {}),
  ...(f.kind ? { kind: f.kind } : {}),
  ...(f.tag ? { tag: f.tag } : {}),
  ...(f.query ? { query: f.query } : {}),
  ...(f.project ? { project: f.project.slug, scope: f.project.scope } : {}),
  ...(f.work ? { work: f.work } : {}),
  ...(f.workType ? { workType: f.workType } : {}),
  ...(f.workPriority !== undefined ? { workPriority: f.workPriority } : {}),
});

// How many filters are in force, the words looked for aside: those show in their own box.
const inForce = (f: MemoryFilters) =>
  [
    f.scope,
    f.status,
    f.kind,
    f.tag,
    f.project,
    f.work,
    f.workType,
    f.workPriority !== undefined,
  ].filter(Boolean).length;

// What the list is narrowed by, with the words being typed to look for: kept in MemoryView, since on a phone they stand in its top.
export interface MemoryFinding {
  filters: MemoryFilters;
  setFilters: (next: MemoryFilters) => void;
  words: string;
  setWords: (next: string) => void;
  // Looks for the words typed, in the list, whichever section is shown.
  find: () => void;
  // Every filter off and the box emptied, words typed but not yet looked for among them.
  clear: () => void;
  tags: MemoryReads["tags"] | null;
  projects: MemoryProject[] | null;
  tools: MemoryTools;
}

// The words to look for, with Find: on a phone Find stands at the end of the box itself.
function MemoryFind({
  words,
  setWords,
  find,
  phone = false,
}: Pick<MemoryFinding, "words" | "setWords" | "find"> & { phone?: boolean }) {
  const go = useRef<HTMLButtonElement>(null);
  return (
    <form
      className="memory-find"
      role="search"
      aria-label="Find memories by their words"
      onSubmit={(e) => {
        e.preventDefault();
        // Off the box on a phone, so its keyboard goes and what was found shows.
        if (phone) go.current?.focus({ preventScroll: true });
        find();
      }}
    >
      <label htmlFor="memory-find">
        {phone ? "Search memories" : "Search memory text"}
      </label>
      <input
        id="memory-find"
        type="search"
        className="memory-input"
        placeholder={phone ? "Search memories" : undefined}
        enterKeyHint={phone ? "search" : undefined}
        value={words}
        maxLength={maxQuery}
        onChange={(e) => setWords(e.target.value)}
      />
      {phone ? (
        <button ref={go} type="submit" aria-label="Find">
          <Search size={18} aria-hidden="true" />
        </button>
      ) : (
        <button type="submit" className="secondary-action">
          Find
        </button>
      )}
    </form>
  );
}

// The filters, each a pick that narrows what this reader reads already. `clear`: Clear filters, where it stands among them.
function MemoryFilterPicks({
  finding: { filters, setFilters, tags, projects, tools },
  clear,
}: {
  finding: MemoryFinding;
  clear?: () => void;
}) {
  // The work filter, only while the install has work items on, or while the list filters by it already.
  const working =
    tools.settings?.work === true ||
    Boolean(
      filters.work || filters.workType || filters.workPriority !== undefined,
    );
  const scoped = tools.settings?.scopes === "on" && tools.settings.person;
  const named = (p: MemoryProject) =>
    tools.settings?.scopes === "on" ? `${p.name} (${scopeName(p)})` : p.name;
  // Active ones to choose from, and the one chosen whatever it is now.
  const offered = (projects ?? []).filter(
    (p) =>
      p.status === "active" ||
      (filters.project?.slug === p.slug && filters.project.scope === p.scope),
  );
  const tagged: TagCount[] = [
    ...(filters.tag && !tags?.tags.some((t) => t.tag === filters.tag)
      ? [{ tag: filters.tag, count: 0 }]
      : []),
    ...(tags?.tags ?? []),
  ];
  return (
    <div
      className="memory-filters"
      role="group"
      aria-label="Filter these memories"
    >
      {scoped && (
        <label className="memory-status-pick">
          <span>Scope</span>
          <select
            value={filters.scope ?? ""}
            onChange={(e) => {
              const scope = e.target.value as MemoryScope | "";
              setFilters({
                ...filters,
                scope: scope || undefined,
                // A project of the other scope isn't in this one.
                project:
                  scope && filters.project?.scope !== scope
                    ? undefined
                    : filters.project,
              });
            }}
          >
            <option value="">All I read</option>
            <option value="shared">Family</option>
            <option value="private">
              {personName(tools.settings!.person!)}'s own
            </option>
          </select>
        </label>
      )}
      <label className="memory-status-pick">
        <span>Status</span>
        <select
          value={filters.status ?? ""}
          onChange={(e) =>
            setFilters({
              ...filters,
              status: (e.target.value as MemoryStatus) || undefined,
            })
          }
        >
          <option value="">Any</option>
          {(["draft", "canonical", "deprecated"] as const).map((s) => (
            <option key={s} value={s}>
              {statusNames[s]}
            </option>
          ))}
        </select>
      </label>
      <label className="memory-status-pick">
        <span>Kind</span>
        <select
          value={filters.kind ?? ""}
          onChange={(e) =>
            setFilters({
              ...filters,
              kind:
                (e.target.value as "episodic" | "semantic" | "") || undefined,
            })
          }
        >
          <option value="">Any</option>
          {(["episodic", "semantic"] as const).map((k) => (
            <option key={k} value={k}>
              {kindNames[k]}
            </option>
          ))}
        </select>
      </label>
      <label className="memory-status-pick">
        <span>Collection</span>
        <select
          value={
            filters.project
              ? `${filters.project.scope}:${filters.project.slug}`
              : ""
          }
          onChange={(e) => {
            const project = offered.find(
              (p) => `${p.scope}:${p.slug}` === e.target.value,
            );
            setFilters({
              ...filters,
              project: project
                ? { id: project.id, slug: project.slug, scope: project.scope }
                : undefined,
              scope: project ? undefined : filters.scope,
            });
          }}
        >
          <option value="">Any</option>
          {offered.map((p) => (
            <option key={p.id} value={`${p.scope}:${p.slug}`}>
              {named(p)}
            </option>
          ))}
        </select>
      </label>
      <label className="memory-status-pick">
        <span>Tag</span>
        <select
          value={filters.tag ?? ""}
          onChange={(e) =>
            setFilters({ ...filters, tag: e.target.value || undefined })
          }
        >
          <option value="">Any</option>
          {tagged.map((t) => (
            <option key={t.tag} value={t.tag}>
              {t.tag} ({t.count})
            </option>
          ))}
        </select>
      </label>
      {working && (
        <>
          <label className="memory-status-pick">
            <span>Work</span>
            <select
              value={filters.work ?? ""}
              onChange={(e) =>
                setFilters({
                  ...filters,
                  work: (e.target.value as WorkListed) || undefined,
                })
              }
            >
              <option value="">Any memory</option>
              <option value="all">Work items</option>
              <option value="open">Open work</option>
              {workStates.map((s) => (
                <option key={s} value={s}>
                  {workStateNames[s]}
                </option>
              ))}
            </select>
          </label>
          <label className="memory-status-pick">
            <span>Work type</span>
            <select
              value={filters.workType ?? ""}
              onChange={(e) =>
                setFilters({
                  ...filters,
                  workType: (e.target.value as WorkType) || undefined,
                })
              }
            >
              <option value="">Any</option>
              {workTypes.map((t) => (
                <option key={t} value={t}>
                  {workTypeNames[t]}
                </option>
              ))}
            </select>
          </label>
          <label className="memory-status-pick">
            <span>Priority</span>
            <select
              value={
                filters.workPriority === undefined
                  ? ""
                  : String(filters.workPriority)
              }
              onChange={(e) =>
                setFilters({
                  ...filters,
                  workPriority:
                    e.target.value === "" ? undefined : Number(e.target.value),
                })
              }
            >
              <option value="">Any</option>
              {[1, 2, 3, 4].map((p) => (
                <option key={p} value={p}>
                  {p === 1 ? "1, first" : p === 4 ? "4, last" : String(p)}
                </option>
              ))}
              <option value="0">Not ranked</option>
            </select>
          </label>
        </>
      )}
      {clear && (
        <button className="memory-filter-clear" onClick={clear}>
          Clear filters
        </button>
      )}
    </div>
  );
}

// How many there are, for what the list is narrowed by now.
function MemoryCount({
  tags,
  filtered,
  shown,
}: {
  tags: MemoryReads["tags"] | null;
  filtered: boolean;
  shown: number | null;
}) {
  if (!tags || !(filtered || tags.count > 0)) return null;
  return (
    <p className="memory-hint">
      {tags.count === 0
        ? "No memories match."
        : `${counted(tags.count, "memory", "memories")}${filtered ? " match" : ""}${shown !== null && shown < tags.count ? `, the newest ${shown} shown` : ""}.`}
    </p>
  );
}

// The phone's top, under the title in every section: the words to look for, and in the list Filter, which says how many filters are
// in force, has the one tap that lets go of them beside it, and unfolds them in place.
export function MemoryTop({
  finding,
  fold: { open, set, trigger, inside },
  listed,
  shown,
  choosing,
  setChoosing,
}: {
  finding: MemoryFinding;
  fold: Fold;
  // The list's own section: only there do its filters say anything.
  listed: boolean;
  shown: number | null;
  choosing: boolean;
  setChoosing: (on: boolean) => void;
}) {
  const n = inForce(finding.filters);
  const filtered = n > 0 || Boolean(finding.filters.query);
  return (
    <>
      <div className="memory-top">
        <MemoryFind
          words={finding.words}
          setWords={finding.setWords}
          find={finding.find}
          phone
        />
        {listed && (
          <button
            ref={trigger}
            className="memory-filter-open"
            aria-label={n ? `Filter, ${n} in force` : undefined}
            aria-expanded={open}
            aria-controls="memory-filter-fold"
            data-on={n > 0 || undefined}
            onClick={() => set(!open)}
          >
            <SlidersHorizontal size={15} aria-hidden="true" /> Filter
            {n > 0 && (
              <span className="memory-waits" aria-hidden="true">
                {n}
              </span>
            )}
          </button>
        )}
        {listed && filtered && (
          <button
            className="memory-filter-off"
            aria-label="Clear filters"
            data-then="Filter"
            onClick={finding.clear}
          >
            <X size={18} aria-hidden="true" />
          </button>
        )}
      </div>
      {listed && (
        <div
          ref={inside}
          id="memory-filter-fold"
          className="memory-filter-fold"
          role="group"
          aria-label="Filter"
          hidden={!open}
        >
          <MemoryFilterPicks finding={finding} />
          <label className="memory-choose">
            <input
              type="checkbox"
              checked={choosing}
              onChange={(e) => setChoosing(e.target.checked)}
            />{" "}
            Choose several
          </label>
          {open && (
            <MemoryCount
              tags={finding.tags}
              filtered={filtered}
              shown={shown}
            />
          )}
        </div>
      )}
    </>
  );
}

export function MemoryList({
  list,
  finding,
  chosen,
  setChosen,
  more,
  reload,
  phone = null,
}: {
  list: { items: Memory[]; next: string | null } | null;
  finding: MemoryFinding;
  chosen: Memory[];
  setChosen: (next: Memory[]) => void;
  more: () => void;
  reload: () => Promise<void>;
  // On a phone the filters are in the view's top (MemoryTop), unfolded there or not, and the rows have boxes only while several are
  // being chosen, which Clear choice ends.
  phone?: {
    unfolded: boolean;
    choosing: boolean;
    setChoosing: (on: boolean) => void;
  } | null;
}) {
  const { filters, tags, tools } = finding;
  const restoring = useRef(false);
  const filtered = inForce(filters) > 0 || Boolean(filters.query);
  // Locked things (docs/security.md, Locked things) stay listed where they were, by when they last changed: a lock mark,
  // their kind and dates, nothing more. Only the unfiltered list and Private's hold them, since nothing else about them
  // can be read to filter by; with more to show, those older than the oldest row shown wait for Show more.
  const lockedAll = useLockedItems();
  const plainList =
    !filtered ||
    (filters.scope === "private" &&
      Object.keys(filterArgs(filters)).length === 1);
  const oldest =
    list?.next && list.items.length
      ? list.items[list.items.length - 1].updatedAt
      : null;
  const locked: LockedItem[] =
    plainList && list && lockedAll
      ? lockedAll.filter((l) => !oldest || l.updated >= oldest)
      : [];
  const rows: ({ memory: Memory } | { locked: LockedItem })[] = [
    ...(list?.items ?? []).map((memory) => ({ memory })),
    ...locked.map((l) => ({ locked: l })),
  ].sort((a, b) => {
    const at = (r: { memory: Memory } | { locked: LockedItem }) =>
      "memory" in r ? r.memory.updatedAt : r.locked.updated;
    return Date.parse(at(b)) - Date.parse(at(a));
  });
  const picked = (id: string) => chosen.some((m) => m.id === id);
  // Done with the choice: nothing is chosen, and a phone's rows go back to having no boxes.
  const choiceDone = () => {
    setChosen([]);
    phone?.setChoosing(false);
  };

  async function forgetChosen() {
    const asked = chosen.map((m) => ({ id: m.id, expected: m.revision }));
    const { results, failed } = await several<MemoryForgottenAll["results"][0]>(
      tools,
      "forget_all",
      asked,
    );
    // Refused whole, its reason on screen: the choice stays to try again, against what is there now.
    if (!results.length) {
      await reload();
      return;
    }
    choiceDone();
    const gone = results.filter((r) => r.nonce !== null);
    const days = gone[0]?.days ?? tools.settings?.trashDays ?? 14;
    // A ticket something still works on that Delete won't take now (held, marked wrong or ended): its view says why.
    const working = results.filter((r) => r.result === "working").length;
    tools.say({
      text: [
        gone.length
          ? `Moved ${counted(gone.length, "memory", "memories")} to the trash, deleted for good after ${days} days unless you bring ${gone.length === 1 ? "it" : "them"} back.`
          : "Nothing was moved to the trash.",
        working
          ? `${working === 1 ? "1 ticket stays" : `${working} tickets stay`}: something still works on ${working === 1 ? "it" : "them"}, and Delete won't take ${working === 1 ? "it" : "them"} now. Open ${working === 1 ? "it" : "each"} to see why.`
          : "",
        severalWords(results, ["forgotten", "working"], failed),
        cascadeWords(cascades(results.map((r) => r.cascade))),
      ]
        .filter(Boolean)
        .join(" "),
      failed: failed || gone.length < results.length,
      action: gone.length
        ? {
            label: "Undo",
            run: () =>
              void restoreForgotten(
                gone.map((r) => ({ id: r.id, nonce: r.nonce! })),
              ),
          }
        : undefined,
    });
    await reload();
  }

  // A forget of several, undone: each from the trash row it just got.
  // The notice's Undo stays on screen until this answers, so a second tap on it sends nothing.
  async function restoreForgotten(memories: { id: string; nonce: string }[]) {
    if (restoring.current) return;
    restoring.current = true;
    try {
      const { results, failed } = await several<
        MemoryRestoredAll["results"][0]
      >(tools, "restore_all", memories);
      if (!results.length) return;
      const back = results.filter((r) => r.result === "restored");
      tools.say({
        text: [
          `Brought back ${counted(back.length, "memory", "memories")}.`,
          severalWords(results, ["restored"], failed),
          cascadeWords(cascades(results.map((r) => r.cascade))),
        ]
          .filter(Boolean)
          .join(" "),
        failed: failed || back.length < results.length,
      });
      await reload();
    } finally {
      restoring.current = false;
    }
  }

  async function moveChosen(to: MemoryScope, memories: Memory[]) {
    const { results, failed } = await several<MemorySharedAll["results"][0]>(
      tools,
      "share_all",
      memories.map((m) => ({ id: m.id, expected: m.revision })),
      { scope: to },
    );
    if (!results.length) {
      await reload();
      return;
    }
    choiceDone();
    const moved = results.filter((r) => r.result === "moved");
    const held = results.filter((r) => r.result === "held").length;
    const stuck = results.filter((r) => r.result === "invalid").length;
    const left = results.filter((r) => r.projectLeft).length;
    tools.say({
      text: [
        moved.length
          ? to === "shared"
            ? `Shared ${counted(moved.length, "memory", "memories")} with Family: every member reads ${moved.length === 1 ? "it" : "them"} now, with ${moved.length === 1 ? "its author" : "their authors"}.`
            : `Took ${counted(moved.length, "memory", "memories")} back: Family's members no longer read ${moved.length === 1 ? "it" : "them"}.`
          : "Nothing moved.",
        held
          ? `${held === 1 ? "1 is" : `${held} are`} held for review: a person releases ${held === 1 ? "it" : "them"} first.`
          : "",
        stuck
          ? `${stuck === 1 ? "1 couldn't move and stays" : `${stuck} couldn't move and stay`} where ${stuck === 1 ? "it is" : "they are"}${to === "private" ? ": a memory linked to another person's private record stays in Family" : ""}.`
          : "",
        severalWords(
          results.filter((r) => r.result !== "held" && r.result !== "invalid"),
          ["moved", "unchanged"],
          failed,
        ),
        left
          ? `${left === 1 ? "1 left its collection behind, so it is" : `${left} left their collections behind, so they are`} in no collection now.`
          : "",
      ]
        .filter(Boolean)
        .join(" "),
      failed: failed || moved.length === 0,
    });
    if (moved.length) tools.saved();
    await reload();
  }

  // A private memory is shared only once a person has released it; a Family memory goes back only to an author.
  const toShare = chosen.filter((m) => m.scope === "private" && !m.held);
  const toTakeBack = chosen.filter((m) => m.scope === "shared" && m.author);
  // A ticket something still works on goes to the trash only through Delete, which ends that work first and cancels it
  // (docs/dev/agent-team.md, One way to trash a ticket): asked beforehand, as Projects asks.
  const tickets = chosen.filter((m) => m.work).length;
  const ticketWords = !tickets
    ? ""
    : ` ${chosen.length === 1 ? "If something still works on this ticket" : tickets === 1 ? "If something still works on the ticket among them" : "Where something still works on a ticket among them"} (a lead, a session's claim, a check under Needs you), that work ends first and the ticket is cancelled, as Delete does on Projects; it comes back cancelled.`;
  const actions: BulkAction[] = [
    {
      label: "Forget…",
      asks: `Move ${chosen.length === 1 ? "this memory" : `these ${chosen.length} memories`} to the trash? Each stays there ${tools.settings?.trashDays ?? 14} days, and you can bring it back.${ticketWords}`,
      go: "Move to the trash",
      keep: "Keep them",
      run: forgetChosen,
    },
    ...(tools.sharing && toShare.length
      ? [
          {
            label: "Share with Family…",
            asks: `Share ${toShare.length === 1 ? "this memory" : `these ${toShare.length} memories`} with Family? Every member reads ${toShare.length === 1 ? "it" : "them"} from now on, with the author; earlier history stays the author's. The author or a Family admin can take ${toShare.length === 1 ? "it" : "them"} back.`,
            go: "Share with Family",
            keep: "Keep them private",
            run: () => moveChosen("shared", toShare),
          },
        ]
      : []),
    ...(tools.sharing && toTakeBack.length
      ? [
          {
            label: "Make private…",
            asks: `Take ${toTakeBack.length === 1 ? "this memory" : `these ${toTakeBack.length} memories`} back to ${toTakeBack.length === 1 ? "its author's" : "their authors'"} own memories? Family's members stop reading ${toTakeBack.length === 1 ? "it" : "them"}. Only an author or a Family admin can.`,
            go: "Take them back",
            keep: "Keep them in Family",
            run: () => moveChosen("private", toTakeBack),
          },
        ]
      : []),
  ];

  return (
    <>
      {!phone && (
        <>
          <MemoryFind
            words={finding.words}
            setWords={finding.setWords}
            find={finding.find}
          />
          <MemoryFilterPicks
            finding={finding}
            clear={filtered ? finding.clear : undefined}
          />
        </>
      )}
      {/* On a phone the count stands with the filters, and here while they are folded and something narrows the list. */}
      {(!phone || (filtered && !phone.unfolded)) && (
        <MemoryCount
          tags={tags}
          filtered={filtered}
          shown={list?.items.length ?? null}
        />
      )}
      <ul
        className="memory-list"
        aria-label="Recent memories"
        aria-busy={!list || undefined}
        data-choosing={phone ? phone.choosing : undefined}
      >
        {rows.map((row) => {
          if ("locked" in row)
            return <LockedRow key={row.locked.id} item={row.locked} />;
          const item = row.memory;
          return (
            <li
              key={item.id}
              className={`memory-listed${item.held ? " memory-listed-held" : ""}`}
            >
              {/* Its box, with a finger's room round it on a phone (MemoryView.css); elsewhere the room draws nothing. */}
              {(!phone || phone.choosing) && (
                <label className="memory-pick-room">
                  <input
                    type="checkbox"
                    className="memory-pick"
                    aria-label={`Choose: ${item.held ? "a memory held for review" : (item.content ?? "").slice(0, 60)}`}
                    checked={picked(item.id)}
                    disabled={
                      !picked(item.id) && chosen.length >= releaseAllMax
                    }
                    onChange={(e) =>
                      setChosen(
                        e.target.checked
                          ? [...chosen, item]
                          : chosen.filter((m) => m.id !== item.id),
                      )
                    }
                  />
                </label>
              )}
              <button onClick={() => tools.open(item.id)}>
                {phone ? (
                  <>
                    {/* Its words without the empty lines between them, and one line: the day and the collection. */}
                    <span className="memory-preview">
                      {item.held
                        ? "Held for review"
                        : (item.content ?? "").replace(/\n\s*\n/g, "\n")}
                      {item.truncated ? "…" : ""}
                    </span>
                    <span className="memory-meta">
                      <time dateTime={item.updatedAt}>
                        {shortDay(item.updatedAt)}
                      </time>
                      {item.project ? ` · ${item.project.slug}` : ""}
                    </span>
                  </>
                ) : (
                  <>
                    <span className="memory-preview">
                      {item.held ? "Held for review" : (item.content ?? "")}
                      {item.truncated ? "…" : ""}
                    </span>
                    {/* The row's time on its own, so every row's time shares the list's right edge. */}
                    <time className="memory-when" dateTime={item.updatedAt}>
                      {when(item.updatedAt)}
                    </time>
                    <span className="memory-meta">
                      {item.work
                        ? `${[workWords(item.work), workWho(item.work)].filter(Boolean).join(" · ")} · `
                        : ""}
                      {statusNames[item.status]} · {scopeName(item)}
                      {item.held ? " · held" : ""}
                      {stateNames[item.state] &&
                        ` · ${stateNames[item.state]!.toLowerCase()}`}
                      {item.retractedSources.length > 0 &&
                        " · flagged for a check"}
                      {item.project ? ` · ${item.project.slug}` : ""}
                      {item.tags.length > 0 &&
                        ` · ${item.tags
                          .slice(0, 3)
                          .map((t) => `#${t}`)
                          .join(" ")}`}
                    </span>
                  </>
                )}
              </button>
            </li>
          );
        })}
      </ul>
      {list && !list.items.length && !locked.length && (
        <p className="memory-empty">
          {filters.query
            ? `No memories match “${filters.query}”${filtered && Object.keys(filterArgs(filters)).length > 1 ? " with these filters" : ""}.`
            : filtered
              ? "No memories match these filters."
              : "No memories yet."}
        </p>
      )}
      {list?.next && (
        <button className="secondary-action memory-more" onClick={more}>
          Show more
        </button>
      )}
      <BulkBar
        count={chosen.length}
        shown={list?.items.length ?? 0}
        max={releaseAllMax}
        actions={actions}
        onAll={() =>
          setChosen(
            [
              ...chosen,
              ...(list?.items ?? []).filter((m) => !picked(m.id)),
            ].slice(0, releaseAllMax),
          )
        }
        onClear={choiceDone}
        tools={tools}
      />
    </>
  );
}
