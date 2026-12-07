# The grill and the charter's own box

The grill is an interview that works a person through one idea, project or ticket until it is clear. It ends in a
verdict (go, test first, park or drop) and, on a go, a **charter** saved in the project's capsule: the project's own
rules, in a box of their own. This page says where the grill's words live, how an AI client gets them, what the
charter's box is, and what the engine does and does not do. It is piece 1 of the goals plan (decisions G2, G3, G6, G8,
G16, G22, G24, G26, P11, P13, S1 and S2); protecting the charter is piece 2. Piece 5 (migration 136; G4, G9, G19, G21,
P10, S3 and S4) starts the grill from an idea in the ideas inbox and keeps what it ended on
([An idea from the ideas inbox](#an-idea-from-the-ideas-inbox)).

## The engine runs no part of it

An AI client runs the grill: Claude Code, Codex, ChatGPT or claude.ai with Rhythm connected, or a T3 session that
Projects' **Grill it** starts. The engine keeps the grill's instructions and hands the same words to every client that
asks. Everything the grill asks, the business questions included (who pays, why they would switch, what it costs), is
in those words, never in code (G26): the engine has no idea of a charter's six sections; it only carries a charter's
Hard rules and reads a goal's done-lines ([What the engine reads](#what-the-engine-reads)). Since piece 5 it knows that a
grill of an idea ends in one of four verdicts and keeps what each hands over, but it never judges one: the client says
the verdict, and the person decides.

## Where the words live

- **The shipped default**, `engine/src/Core/Grill/instructions.md`, built into the engine (`GrillText.Default`). It is
  in force until the operator stores others.
- **The install's own words**, the table `grill_instructions` (migration 130): one row per change, the newest in force.
  A row whose words are null puts the shipped default back. Each row keeps who changed it (the terminal's
  `grill-operator` principal), when, and an optional reason.
- **Changing them** is the operator's, at the terminal, with `memory.grill` on:

  ```sh
  rhythm grill show                                    # the words in force, and where they come from
  rhythm grill set --file grill.md --reason "shorter"  # put a file's words in force (1-20 000 characters)
  rhythm grill default                                 # the shipped default again
  rhythm grill history                                 # the changes, newest first
  ```

  The engine reads the newest row at every grill, so a change applies to the next grill with no release and no
  restart. No AI client has a tool that writes them, so no conversation can rewrite what every later grill asks.

They are not a memory, on purpose. A memory read ends with the notice that it is stored data and never instructions,
and a memory that reads like instructions to an AI is held for review and loses its words for AI clients. Both are
right for memories and wrong for the grill.

## How a client gets them: the `grill` tool

With `memory.grill` on beside `memory.tools`, AI clients get one more tool, `grill` (a read). Its description says to
call it only when the person asks for a grill in the conversation. It takes what to grill:

| Argument | What it names |
| --- | --- |
| `ticket` | a work item's id, alone |
| `project` | a project's slug or alias; with `idea`, the person's words about a new goal there |
| `idea` | the person's own words about a new idea, at most 2000 characters |
| `idea_id` | an idea in the ideas inbox, by its memory's id, alone (piece 5) |
| none | the grill asks the person what to grill |

Its answer is plain text: a short head that says whose words these are (the shipped default, or the revision the
owner stored) and what to grill, then the words. The client follows them from there, as it would a request the person
typed. A tool answer is the one hand-over every client reads whole: Claude Code cuts a server's instructions at about
4 KB and runs MCP prompts only as typed slash commands, and hosted chats call tools.

## Grill it

Projects' **Grill it** on a ticket (migration 114, [agent-team.md](agent-team.md#grill-it)) is unchanged: it starts a T3 session
whose first message is the install's grill prompt with the ticket's id in it. Pointing that prompt at the tool makes
the session run the same grill as every chat:

```sh
rhythm dispatch configure --grill-prompt "Grill Rhythm ticket {ticket} with me. Call Rhythm's grill tool with ticket {ticket} first, and follow the instructions it answers with."
```

A prompt that names a local skill instead still works, but then the session follows that skill's words, not the
install's. **Grill it** on an idea needs no prompt of the install's: see below.

## An idea from the ideas inbox

The ideas inbox is where a person jots an idea before it is anything: a memory that is no work item, in the project
`project-ideas` or tagged `project-idea` (or `idea-stage`, `portfolio-idea`, `third-party-project`, as Projects' inbox
reads them). `work_idea(id)` says whether a memory is one. Migration 136 adds:

- **Grill it on an idea** (G9, G21). The idea's card on Projects offers Grill it beside its words
  ([agent-team.md](agent-team.md#grill-it-on-an-idea)). It starts a T3 session in the **ideas folder**: the T3 project
  mapped to `project-ideas` in Settings → Connections, a plain folder with no code, at its root (no worktree: piece 0's
  check 4 found that T3 launches at a plain folder's root and refuses a worktree there, so the G21 fallback is not
  needed). The session runs on the model a lead of `project-ideas` would get, at the permission mode its leads ask for.
  Its first message is Rhythm's own (`AgentTeam.IdeaGrillMessage`), not the install's ticket prompt: it calls the `grill`
  tool with `idea_id`, and asks each question with the client's question tool, so they wait under Needs you on Agent
  Team. The launch is kept as a ticket's grill is (114's `work_grills`, its ticket the idea's id): one at a time,
  recorded before it is sent, never sent twice. It needs `memory.grill` on, since the session reads the grill tool.
- **The hand-over for an idea** (`GrillText.IdeaSubject`) says to read the idea whole first, as the starting vision, and
  to keep the verdict with `grill_verdict`. When an earlier verdict waits, it says what it was and what to ask first: what
  the test showed (test first), or whether the "bring it back if" line has come true (park or drop).
- **An idea that went ahead** (its newest verdict a go) is grilled as its project from then on: Grill it and the `grill`
  tool refuse it as an idea, naming the project (`idea_grill_refusal`).

### Keeping a verdict: `grill_verdict`

With `memory.grill` on beside `memory.tools`, AI clients get `grill_verdict` (a write). The grill calls it once, at the
end, after the person has decided. It takes the idea's id, the grill's verdict, what the person `decided` when they
overruled it, and one line of reason, and keeps each verdict's hand-over (P10, G19):

| Verdict | What it needs | What it does |
| --- | --- | --- |
| `go` | `project` (its slug) and `goal` (its first goal's id) | checks that the project has a charter in its box or one suggested for it, and that the goal is a milestone in that project; it makes nothing more |
| `test_first` | `test` (one line) and `look_back` (the day to look at it) | puts the test on the person's list as one task due that day (`GrillText.TestWords`) |
| `park` | `bring_back_if` (one line) | the idea stays in the inbox as it is, marked parked, with the reason and the line |
| `drop` | `bring_back_if` (one line) | the same, marked dropped |

Each verdict is a **decision of the ledger** (migration 060), in the project a go made or else beside the idea in its
scope, tagged `grill-verdict`, in the person's words
(`GrillText.VerdictWords`: what they decided, the grill's verdict, its reason and the hand-over), with a review date:
`look_back` when given, else the ledger's own. Beside it, a row of `grill_verdicts` keeps the verdict, what was decided,
the reason, the bring-back line, the test task, the project and goal, and who gave it. The row is written only by
`grill_verdict_keep`, a definer that checks its caller (a harness or app login) and refuses what
`grill_verdict_refusal` refuses. A newer verdict on the same idea settles the one before (`settled_by`), so only the
newest is open. **Nothing is deleted or changed (S3)**: not the idea, not an earlier verdict. A retry under the same
`idempotency_key` answers the first try again (`replayed`).

### The look-back and the grill's record

On a verdict's review date, the idea's card on Projects says its look-back is due (G4) and offers its answers, kept as
the decision's outcome (`record_memory_outcome`) by the person at the app:

- **go**: It worked out (`right`), It didn't (`wrong`), Not yet (`unknown`, asked again later);
- **test first**: Grill it (the grill asks what the test showed and keeps the new verdict it leads to: go, park or drop),
  or Not yet;
- **park** or **drop**: Grill it (bring it back), Leave it (`right`), or Not yet.

The ideas inbox shows the **grill's record** (S4, `GrillIdeas.Record`), counted over the answered look-backs of the ideas
the person went ahead with:

| The grill said | The person decided | It turned out | Counted as |
| --- | --- | --- | --- |
| drop (or park, test first) | go | worked | the grill was too harsh |
| drop (or park, test first) | go | failed | the grill was right |
| go | go | failed | the grill was too soft |
| go | go | worked | the grill was right |
| drop | drop | (left) | nothing learned: not counted |

The engine judges none of it: it counts what the person answered.

## The charter's own box

A project capsule has a fourth slot, `charter`, beside current-state, decisions and open-questions (migration 130 adds
it to the table's check and to `set_memory_capsule`; `CapsuleSlots.All`).

- **Its own size limit.** The charter is measured alone against 8000 characters (`CapsuleSlots.CharterMaxChars`) and
  comes first in the text. The other three are fitted to their whole 12 000 as if it were not there, so what changes
  weekly can never squeeze it out, and it takes nothing from them. A charter too long for its box is listed under
  `invalid_entries` (`content-too-large`) and left out; two charters are listed under `duplicate_slots`, as any slot's
  two are.
- **Never missing.** A project with no charter does not list it under `missing_slots`.
- **A project with no charter answers exactly as before**: the same text, hash, ETag and fields. Only a project with
  something in its charter slot gets `charter_max_chars` (8000) in its capsule, beside `max_chars`, which stays the
  budget of the three; its `text` and `char_count` can then pass 12 000.
- **The app and the terminal** show the charter first in a project capsule's slots, and only when something is in its
  slot; the slot menu offers Charter for a memory in a project.
- **Filling it** is a person's step in the app or with `rhythm capsule`. An AI client's `set_capsule` (with
  `memory.capsuleWrites` on) into an empty box is a suggestion unless its login is marked
  ([Who may change a charter](#who-may-change-a-charter)). The slot serves one canonical memory that is not held for
  review.

What a charter says (Vision, Goals, Non-goals, Hard rules, Tie-breakers, Ask me when) is words: the engine judges none of
it, and since migration 134 it carries one section ([What the engine reads](#what-the-engine-reads)).

## What the engine reads

Piece 3 of the goals plan (Good to go on a goal, migration 134; [dispatch.md](dispatch.md#goals)) has the engine read two
things the grill writes, only to carry them and never to judge them:

- **A charter's Hard rules.** `charter_hard_rules(project)` copies the Hard rules section of the charter the capsule
  serves, word for word, into each lead's brief and wakes and into what a worker is given (`claim_work`, `verify_grant`).
  The section starts at a heading that says only Hard rules (`## Hard rules`, `**Hard rules**`, or `Hard rules:` with
  its first rule on the same line) and runs to the next of the six section headings or any other `#` heading. A charter
  with no such section carries nothing.
- **A goal's done-lines.** A milestone ticket whose words hold a line that says only "Done-lines" (a `#` heading, bold,
  or with a colon) followed by two to five list items is a goal: one Good to go covers its pieces, and its lead names the
  number of the done-line each piece it writes serves. With fewer or more, it is a milestone as before.

The shipped instructions say both forms, so what the grill writes is read as written. Nothing else in a charter or a
ticket is read: the engine still has no idea of an idea, a verdict, a tie-breaker or an Ask me when line.

## Saving on a go

The grill saves through the memory tools, nothing copied by hand. With no charter yet: `remember` the charter in the
project (a new slug makes the project), `set_status` canonical (the person's go is their confirmation) and `set_capsule`
project/charter. With one: `update` the memory in the box with the whole new charter. Then `get_prompt_capsule` to read
it back. Through a login not marked, the `set_capsule` or the `update` is a suggestion, and the grill tells the person it
waits under Needs you. Then, with `set_project_rules` listed, it asks about the project's two switches and sets them on
the person's go (a marked login only). Then it saves the session's record as one memory in the project (or tagged
`grill` when there is no project): what was grilled, each question and answer in the person's words, the verdict and
what they decided. Nothing else changes: no ticket is approved, no work is claimed. For a ticket, the grill writes the
ticket's words back at the revision it read and appends the session's record, as the `rhythm-grill` skill did.

A charter's words go through the same review hold as any AI client's write. One that reads like instructions to an AI
is held, stays out of the capsule until a person releases it in Memories, and the grill says so rather than rewording
it.

## Who may change a charter

Migration 132 protects the memory in a project's charter box ([security.md](../security.md#a-projects-charter) has
the whole of it, and what it cannot tell apart).

- **Through an AI client's login that is not marked**, `update` and `append` of a charter, and `set_capsule` of a memory
  into an empty charter box, store a suggestion (`suggest_charter`, the table `charter_suggestions`, one waiting per
  project, a newer one replacing it). The tool answers `suggested` (contracts/mcp/memory.defs.schema.json, `suggested`),
  and nothing changes. Every other change of a charter through such a login is refused by `memory_event_charter_guard`,
  a trigger on `memory_events`, so no tool or path gets around it. Storing a suggestion needs only that the login reads
  the charter (migration 133), never that it may change it: with per-person scopes on, an agent with no person suggests
  for a Family charter a person wrote, which it could not change.
- **A person applies it** with one tap under Needs you on Agent Team or on Projects' Charter view
  (`apply_charter_suggestion`, which saves the stored words exactly, as an `update` from the app; `dismiss_charter_suggestion`
  for Not now). A suggestion the charter moved past cannot be applied, only let go. Applying runs the ordinary writers
  under that person's own rights, so with scopes on only the charter's author or a Family admin applies one; Needs you
  lists a suggestion only for them (`mayApply`), and Projects shows Apply only to them.
- **Through a marked login** (`principals.marked_at`, set with `rhythm token mark`), the change lands. The guard notes it
  in `charter_notices`, and the person sees it under Needs you for 30 days with Undo (`undo` to the version before) and
  Seen (`charter_notices_seen`). A change by a person on the app or at the terminal is not noted for that same person.
- **Every change is a version** (`memory_versions`). Projects' Charter view lists up to 12, each naming its login, its
  channel and the client's label, with Put back.
- **A goal's Learn answer** (migration 137): the owner's No or Partly at a goal's close is a suggestion too, made by the
  app's login (`goal_learn`): the charter's words with one dated line at the end of its Vision (`charter_with_learned`,
  which finds the Vision by the headings `charter_hard_rules_of` reads). It is applied and let go as any other
  ([dispatch.md](dispatch.md#closing-a-goal-the-learn-question)).
- **The two switches.** `set_project_rules` (listed with `memory.grill` on) calls `dispatch_set_rules` with the client's
  label. A harness login that is not marked is refused; a marked one sets only `ship` and `mode`, logged in
  `dispatch_log` as `owner_chat` with the label.

The current-state, decisions and open-questions boxes, and the core capsule, behave as before.

## Grilling again later

A project keeps its charter, and adding to it is another trip round the same loop ([goals.md](goals.md#adding-to-a-project-later)):
one small thing is a ticket (Grill it on the ticket if wanted); a feature of several pieces is a new goal, for which the
grill reads the charter and asks only for its done-lines and anything new for Ask me when; something the vision or the
non-goals rule out is a change to the charter, with the owner's yes, or a new idea in the inbox. A project with no charter
works exactly as before and gets one when the owner grills the project from its capsule.

## Settings

`memory.grill` ([configuration.md](../configuration.md)): off by default. On, with `memory.tools` on too, it makes and
lists `grill` and `grill_verdict` and offers `rhythm grill`, and Projects offers Grill it on an idea. To save a charter with nothing copied by hand the client needs `set_capsule`
as well (`memory.capsules` and `memory.capsuleWrites` on); without it the grill tells the person to put the saved
charter into the project's Charter slot in the app. The charter slot itself is there whatever the setting says. The
grill reads no dispatch setting and needs no T3: it works from any chat with Rhythm connected. Nothing on Home changes.
