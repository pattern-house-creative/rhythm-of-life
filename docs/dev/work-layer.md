# The work layer

Approvals, the lanes agents work in and the receipts they leave are records of their own, and a ticket's status moves by
itself as that evidence arrives. The owner approves as before, with **Good to go** on the Projects board; agents claim,
release and report, and never set a ticket's status or write report lines on a ticket. Migration 102
(`engine/migrations/102_work_layer.sql`) builds it; dispatch ([dispatch.md](dispatch.md)) runs on top of it.

The work layer needs no T3: an agent working outside T3 claims and reports exactly like one inside, and a project's
rules apply with no connection configured.

## Approvals

`work_approvals` holds one row per ticket a Good to go, an auto-approval rule, the owner's hand appointment
(`dispatch appoint`, source `owner`), an agent-filed bug's own approval (source `filed`) or a goal's Good to go for one of
its pieces (source `goal`, with `goal` naming the goal; migration 134) or a person's own bug report (source `reported`;
migration 136) gave. At most one is in force per ticket (`withdrawn_at` is null), and
`work_current_grant(ticket)` reads it, in the ticket's own project: a ticket moved to another project loses its approval.
The approval's `grant_id` is what a dispatched claim label (`T3 dispatch/<grant>/<worker> - <target>`) and `verify_grant`
name: for a Good to go, the board log entry's id; otherwise an id of its own. Since migration 106 an approval also
records the lead it was handed to (`lead`, `handed_at`), when its work began waiting on another ticket (`blocked_at`:
work started, or since migration 121 work handed and not started), and why and until when no model it may use has usage
(`waiting`, `waiting_until`)
([dispatch.md](dispatch.md#approvals)).

**Good to go.** A Good to go is a `t3-work-dispatch` log entry on a configured board (`dispatch_settings.board`) under
one of its grant writes (`setDispatch`, `handoffDispatch`), with the note `dispatch/1 <project> +<item> -<item> ...` (at
most 20 items, none twice) and today's date. A new entry under the names from before migration 106 is refused with a
pointer to the new ones; an Undo of an older entry still withdraws its approval.
The engine's trigger `work_board_choice` checks it before the entry is stored, and refuses the whole entry when any part
fails:

- the writer has the `app` role (the Projects editor);
- every unfinished prerequisite of a `+` item is approved already or in the same entry; a blocker in another project must
  be approved already, and a `-` in the same entry wins. A goal's own pieces are not asked for: its approval covers them;
- a `+` item is in Backlog or Ready, has no agent assignee and no person assignee but the writer (an app login the
  household shares, one with no person of its own, hands off any current person's ticket), is unclaimed, not held,
  listed, and no milestone unless it is a goal (below); one already approved in this project and Ready is refused (`Already approved`),
  while an approval given in another project, before the ticket moved, is withdrawn and replaced;
- a `-` item has an approval in force.

A `+` makes the ticket Ready and nobody's, and the approval remembers what it changed. A `-` withdraws the approval and
puts back what it changed while the ticket is unchanged since and unclaimed. Undo of a `+` withdraws its approval (only
the newest choice for the ticket; a stale Undo is refused). Undo of a `-` brings back the same grant id, so nothing can be
dispatched twice under it. A choice written before migration 102 cannot be undone: give Good to go again. Every other
dashboard write, another log or another write name, passes untouched. The entry's summary says
`Good to go: N approved, M withdrawn`.

**Agent-filed bugs** (migration 117). An agent-filed bug of a project whose lead may merge and deploy without asking
is approved when it is filed (source `filed`), Ready, and handed to the project's running lead together with every other
one waiting, with no cap (migration 119, [dispatch.md](dispatch.md#filing-what-an-agent-finds)). Its approval remembers Backlog, so a `-` or a withdrawal
puts it back. The 3 agent-filed tickets a project may hold unreviewed are read from the engine's record of each filing
(`work_agent_filed_waiting`), never from the tag.

**Goals** (migration 134, [dispatch.md](dispatch.md#goals)). A goal is a milestone whose words hold two to five
done-lines. Good to go on it approves the goal, and as that approval comes into force each piece it lists that may be
approved (open in Backlog or Ready, shared, unheld, nobody's, unclaimed, of its project, no milestone, not tagged
`owner-decision`, with no approval in force) gets one of its own, source `goal`; its lead's pieces get theirs as it files
them. A piece's approval in Backlog remembers it, so a withdrawal puts it back. When the goal's last approval is withdrawn
or the goal is finished, each piece approval of the goal not started (Backlog or Ready, unclaimed, in no lane) is
withdrawn, `withdrawn_how` `goal`; a started piece keeps its approval. A goal is never auto-approved.

**A bug a person reports** (migration 136, [dispatch.md](dispatch.md#a-bug-a-person-reports)). A bug made in one call
through the app's login or a login marked as speaking for its person (with scopes on, a Family admin's), shared, unheld,
not tagged `owner-decision`, in a project a T3 dispatches, is approved by that report: source `reported`, Ready, its
approval remembering Backlog so a withdrawal puts it back. Any other filing waits as before.

**Auto-approval.** A project's `autoApprove` rule (below) lists the work types approved in advance. Each minute, with
dispatch on for the T3 that keeps the project's rules, every Ready ticket of a listed type that is shared, not tagged
`owner-decision`, eligible, depending on nothing, with no accountable lead and never approved before gets an approval of
its own (`dispatch_auto_approve`). Taking a type off the rule withdraws its auto-approvals on unclaimed tickets that no
lead has started.

## Lanes

A lane (`work_lanes`) is a branch in a project: the tickets worked on it and the T3 threads seen on it. There is at most
one open lane per branch in a project, and a ticket is in at most one open lane.

- `claim_work` with `branch` puts the ticket in that branch's open lane, or opens it, in the same transaction as the
  claim; a ticket already in another open lane is refused, and the claim with it.
- `report_work` with `branch` does the same for a ticket with no lane; a ticket in a lane must name its lane's branch.
- Each minute, for a bound worker that holds its ticket's live claim and is seen on a branch, the ticket joins that
  branch's lane, and every thread of the lane's project seen on the lane's branch joins the lane's threads. So does each
  thread Rhythm found holding a live dispatched claim on one of the lane's tickets, whatever branch its checkout is on
  (since migration 116, [model-pool.md](model-pool.md#who-is-followed)); a thread whose checkout has left the lane's branch
  and that Rhythm has found holding no such claim leaves the list, unless a worker's usage-limit move of it is still
  open (a live claim whose thread is not found yet keeps nobody in the lane). The list says who works the lane now.
- `work_lane_admits(lane, ticket)` says why a ticket may not join a lane: since migration 105, a require pin
  (`model-require:<name>`) that none of the lane's observed threads satisfies ([model-pool.md](model-pool.md#pins)). A
  refusal is code `pinned`: claim it on a new branch, which opens a new lane. The minute pass that learns lanes from
  workers' branches leaves such a ticket out of the lane and tries the same branch again after an hour.
- A lane is `merged` when a merge is reported or the owner answers its ship check, and `finished` when every ticket in it
  is done or cancelled, also when a person closed them by hand. A merged or finished branch name may open a new lane.

Without a branch there is no lane, and every report still works.

## Receipts and `report_work`

`report_work` reports on tickets the caller holds by claim. Authority is the live claim id `claim_work` gave, the same
proof `update_work` takes: no T3 is needed. One call covers up to 20 tickets of one lane (`ticket` and `also`), each with
its claim id and the revision read, and writes one `work_receipts` row per ticket under the caller's `report_id`. The
same `report_id` with the same report answers again and moves nothing; with another report it is refused.

| kind | what it is | what it moves |
|---|---|---|
| `receipt` | a step done or found | nothing |
| `receipt` + `next` | a named team action with a timed re-check | nothing; the lead is woken when it falls due |
| `check` | something a person must run (`owner`, `action`, `reason`, `resumes`) | nothing; it shows under Needs you |
| `closing` | the lane's work is done | Active to Review; ends the caller's claim; wakes the lead (`review`) |
| `receipt` + `verified` | the lead's verification | Review to Done where the project may ship; else a ship check |
| `receipt` + `merged` | the lane's branch was merged (`into`, `commit`) | where the project may ship, the lane is merged and a ticket verified in the same report becomes Done. A merge is reported, not observed, so it never stands in for a verification: a ticket with only a closing report stays in Review |

Every text is one line within its length and screened like a work label: text that reads like instructions to an AI
client is refused, since leads read receipts. A check takes no options: a question goes in the agent's own thread.
`links`, `decisions`, `ruled_out` and `remaining` are kept with the receipt. `supersedes` retires obsolete checks by their
ids (anything else is refused); a new `verified`, `next` or `check` is refused while a check a person must run is open
on the ticket and not superseded.

## Verifying

A verification is made on a ticket in Review, under a claim taken after the ticket last entered Review and after its
newest closing report: the verifier releases any older claim and claims again. It quotes a criterion from the ticket,
needs nothing outstanding the ticket waits on, and gives destination evidence for each of the ticket's `Completion checks
v1:` entries, the one convention of a ticket's text Rhythm reads. `verified.checks` is a map from each check's name to
its evidence in words, such as `checks: {"private-main": "merged as 1a2b3c4"}`; `report_work` refuses any other shape
before it writes anything, in words that name the shape. A verification ends the claim.

## Public release calls

A project that publishes public versions can ask for a **public release call** on every code ticket before it is Done
(migration 149), so the Releases view's queue ([agent-team.md](agent-team.md#the-releases-view)) shows
everything that is waiting and nothing that should stay private.

**Opting in.** A project opts in with one line in its one canonical Decisions note (the note in its capsule's `decisions`
slot, as dispatch policy reads it):

    Public release calls v1: on

An `[Update <date>]:` prefix is taken off first. Any other value, the line twice, no such note, a draft or held one, or two
notes in the slot all mean the project has not opted in, and nothing below applies to it: no ticket of it is blocked or
queued. Only a person changes the note.

**Which tickets.** In an opted-in project a *code ticket* is one whose own `Completion checks v1:` lines name
`private-main`, read as a verification reads them. Every other ticket is not applicable by rule: it carries no call and
nobody marks it.

**The call** is a tag, exactly one of:

| tag | means | in the Releases queue |
|---|---|---|
| `public-release-ready` | public-safe | waits there once, until it ships |
| `public-release-private` | stays private, with a one-line reason | never |
| `public-release-pending` | unclear: the open question, who settles it and the next step | never, nor in Package these; never read as approval |

`public-release-shipped` stays the release coordinator's own step (below): nothing sets or clears it automatically, and a
shipped ticket counts as called. A change that adds one call tag to a ticket that carries another keeps only the new one,
whoever makes it; two call tags at once from the start are no call. The engine counts a call by its tag alone.

**Where each path takes it.**

- *A lead's verification* of a code ticket (not shipped) needs a `public-release` entry in `verified.checks` whose
  evidence starts with the call: `ready` (alone or followed by a reason), `private: <one-line reason>`, or
  `pending: <the open question>; <who settles it>; <next step>`. A missing or malformed entry is refused in words that
  say what to send, and nothing is recorded. The matching tag is set in the same transaction as the receipt, and the
  receipt takes the revision that leaves (migration 151), so a milestone, which stops at Review, is the owner's to close
  right after it. A later change of the ticket puts the verification out of date, as ever.
- *An agent's `update_work` to Done* (a ticket in no lane included) is refused until the ticket carries a call: the
  refusal says to set the tag (an update of its tags), then repeat. For a ticket called private or pending, the done
  summary starts with `private:` or `pending:` and the reason.
- *The owner's own close* (the status menu's Done and Close on Projects, and the status menu in a ticket's view in
  Memories) shows three inline presses, **Ready**, **Keep private** and **Pending**: no popup and nothing to type. The page
  sends the pick as the write's `call`; the engine refuses an owner's Done of such a ticket without one, and a call on any
  other change. The card says when one is asked (`work.status.releaseCall`, `work.close.releaseCall`).

**Where the reason is kept.** On the original ticket, by path: a lead's in its verification receipt
(`verified.checks["public-release"]`) and in the history event that set the tag (`memory_events` detail `releaseCall`,
with the call and its reason); an agent's in the ticket's done summary; the owner's in that history event, with a fixed
reason ("The owner's call from the app.", or "The owner left it pending; the project lead settles it at the next batch.").
A call settled later on a ticket already Done (a lead settling a pending one, or a missed one the backstop raised) is the
tag plus one appended line, the newest winning:

    Release call v1: <ready|private|pending>: <reason or evidence>

The line is the human record; no gate reads it.

**Pending calls** are the project lead's to settle at its next batch (scrub and privacy check). Only a real choice for the
owner, such as whether a feature should be public at all, goes to the owner as a decision under Needs you.

**The backstop.** Supervision raises a Done code ticket with no call, or a pending one, with its project lead
([dispatch.md](dispatch.md#release-calls-backstop)).

**Shipping.** The release coordinator ships as before: the version's release ticket links each shipped ticket as
`drawn_from`, and each moves from `public-release-ready` to `public-release-shipped`. Nothing here blocks that tag change
on a Done ticket. A ticket tagged shipped is out of the queue whatever tag is left beside it.

**Not gated.** The owner's **Mark completed** on a ship or outside check, and a ticket created Done, move it without a
call; the backstop finds those.

## Checks a person runs

Four kinds, each a `check` receipt shown under Needs you on Agent Team with **Mark completed** (A) and **Didn't work**
(B) ([agent-team.md](agent-team.md#checks-on-needs-you)): a lead's check (`report_work` with `kind: "check"`, source
`agent`), the ship check the engine raises (source `engine`), the person's check of work a session outside T3 closed
(source `outside`, [below](#outside-t3)), and a card the fresh checker's look raised on a goal (source `checker`:
a hard rule, an Ask me when line, a done-line only a person can test, or a lead's dispute of a finding;
[dispatch.md](dispatch.md#the-checker)). The checker's look also writes one plain receipt on the goal, source `checker`,
with every finding: the goal's report. A new kind of engine check takes a source of its own, so the pages and the
readers that tell them apart keep doing so. A check is addressed to `household` or to a person's id; with memory scopes off
the household's app login answers it either way, and with them on only that person's own app login answers one that names
a person (`work_answer_check`, migration 110).

**Ship checks.** Where a project's lead may not merge and deploy without asking, a verified ticket waits in Review and the
engine raises one check per lane (or per ticket worked without one) for the household: *Merge and deploy branch
&lt;branch&gt;, then mark this completed.* The owner's **Mark completed** makes the lane's verified tickets in Review Done
and the lane merged; **Didn't work** leaves them in Review and wakes the lead (the lead its approval was handed to, else
its accountable lead). Only a ticket verified since its newest closing report is completed: one reworked after its
verification waits for the next. A check is shown and answered on the ticket it was raised on, so once a person closes
that ticket by hand it is no longer the lane's open check, and the next verification in the lane raises a new one. A merge
an agent reports in such a project is recorded on the lane and waits for the owner.

**Milestones** (a feature tagged `milestone` or whose words start `Milestone:`) and features that depend on other work stop
at Review: the owner closes them, with **Close** on Projects once every piece is Done or Cancelled (and, for an approved
one, once its lead verified it; [agent-team.md](agent-team.md#projects)). A goal is one: its lead claims it once its
pieces are finished, sends its closing report and verifies it, and it waits in Review for the owner. Its close asks the
Learn question where its project has a charter (migration 137): the answer is a row of its own (`goal_learnings`), never a
receipt, and moves nothing but the charter suggestion it makes for a no or a partly
([dispatch.md](dispatch.md#closing-a-goal-the-learn-question)).

## Status by evidence

| evidence | moves (only from) |
|---|---|
| a claim | Backlog or Ready to Active |
| a release | Active to Ready (one in Review or another state keeps it) |
| a closing report | Active to Review |
| a verification, where the project may ship | Review to Done |
| the owner's ship check answered, where it may not | Review to Done, for the verified tickets |
| a person through the app or the terminal | anything |
| the owner's Close on Projects (migration 111) | Review to Done, only for a ticket the owner closes: no open check, no live claim, no evidence still to move it, every piece Done or Cancelled |
| a person's status menu on Projects, or on a ticket's view in Memories (migration 112) | anything, on any ticket the reader may change: it first ends the work on it (an approval ever handed to a lead, withdrawn and its lead told once; any live claim; every open check on it, closed as superseded), so no evidence moves it after; back to Backlog or Ready it leaves its open lane too |

Each rule moves a ticket only from the state it expects, so what a person set stands: a closing report on a ticket in
Review (rework) is recorded and moves nothing. Every move is a change of the memory (a version, its revision moved,
`work_changed` with action `evidence` and its cause and receipt in history).

On a ticket in the work layer (an approval in force, an open lane, or an accountable lead's outcome), `update_work`
through an AI client refuses a change of state with code `evidence`; its type, priority and assignee stay free to change.
A person's change through the app or the terminal wins over a live claim and ends it. `update_work` takes no `outcome`
any more: outcomes are receipts. A person's change from the Projects status menu, or from a ticket's view in Memories
([agent-team.md](agent-team.md#a-ticket-in-memories)), ends the rest of that work too ([agent-team.md](agent-team.md#projects)): the approval if it was ever handed to a lead (and, with Done, Cancelled or a
delete, one never handed), and the checks open on the ticket, which a receipt of the engine's supersedes. A ship check a
receipt superseded is no longer its lane's open check (migration 112). Nothing is left waiting without a check: a closed
check that covers other tickets too (a lane's ship check over the lane's other tickets verified in Review, the person's
check of outside work over the other tickets of its closing report still in Review) is raised again, the same check, on
the first of them, and its Mark completed moves them as the first would have. A change of a later ticket of an outside
closing report leaves that report's check where it is, for the rest. A delete cancels the ticket first (summary "Deleted
from Projects"), so its lane, its checks and its lead see a cancelled ticket, and Memories brings it back Cancelled.
Back to Backlog or Ready, the ticket leaves its open lane (`tickets` without it; the lane finished when no ticket in it
is left open), so it is in the work layer no more: a new worker claims it on a branch of its own, and an agent's
`update_work` moves it again. An agent's assignee (its label, no person) goes too once no live claim and no approval in
force are left, so a reopened ticket is nobody's and is eligible for Good to go again.

Plain work items, a person's own task list among them, are unaffected: with no approval, lane or outcome, `update_work`
moves their state as before.

## Who may change a ticket

With per-person scopes on, a Family work item is a team record (migration 146, `146_team_records.sql`;
[security.md](../security.md#household-tickets-are-team-records)). Any login that reads Family, whoever wrote the
ticket, may change its words and tags (`update`), append to it, change its work fields (`update_work`) and link from it
(`link`, and the links a save draws). That covers a person's login, the app's, and an AI client's with or without a
person, so a grill's write-back and another session's additions land on a ticket a person filed from ChatGPT or Codex.
The author stays, and history names the login, channel and client of each change.

The rules above still decide state: on a ticket in the work layer an AI client's change of state is refused (`evidence`)
whoever wrote the ticket. Claims (`claim_work`, `release_work`, `report_work`, a lane's join) keep the author lock and
dispatch's confirmed assignment (migration 131). Good to go, the Projects status menu, Close and Delete stay with who may
change the ticket under the author lock. A ticket in a capsule slot (a charter) or held for review is no team record.
A ticket's project, kind, importance, volatility and status, the trash, removing a link someone else made (but a
`depends_on` link, below) and undo keep the author lock. A Private ticket stays its owner's. With scopes off nothing
changes.

**Removing a dependency** (migration 150, `150_team_record_unlink.sql`). A `depends_on` link from a team record is
removed (`unlink`) by any login that may change that ticket's work fields, whoever made the link: it says only whether
the ticket can start, as its state and priority say where it stands. `connections` reports `may_unlink` true for it, so a
client can tell before it tries. Once the link is gone, an approved ticket that waited on it is no longer held: dispatch
reads what a ticket waits on at each pass (`memory_work_waiting`), its lead is told it can start (migration 121's
`unblocked` notice), and its claim is taken under the approval it already has, with no new Good to go. Every other link
from a ticket (`relates_to`, `drawn_from` and the rest, which may join it to a person's own note) keeps the maker's or
author's rule, and a link that ends at a ticket is not opened by that end.

In the database: `memory_team_record` decides, `memory_for_team_change` serves `update_memory` (content and tags only)
and `append_memory`, `dispatch_work_for_team_change` serves `update_memory_work`, and `link_memories` and
`infer_memory_links` accept a team record as their source. `memory_team_unlink` (150) is one more way in
`memory_link_may_remove`, which `unlink_memories` and `connections` read. `memory_for_change` and `memory_may_change` are
unchanged, so every other writer keeps its rule.

## The accountable lead

The accountable lead of an accepted ticket (`dispatch_owners`: its approval's lead) is kept on each receipt
(`lead_connection`, `lead_thread`). Its current outcome (`work_current_outcomes`) is the newest receipt of that lead under
that approval that carries one: a verified receipt,
a team action (`next`) or a check. A check answered on Agent Team wakes that lead (`owner_answer`); a team action falling
due wakes it (`team_check`). A lead whose run ended with the ticket still lacking an outcome is nudged (`missing_outcome`)
and then escalated (`lead_escalation`), but neither while the only one who may report the ticket is a stopped worker
whose live claim holds it and who waits for a usage-limit move or a reset
([dispatch.md](dispatch.md#accepted-work-and-the-accountable-lead)). The outcomes migration 098 kept were carried over by migration 102 as receipts with their
ids (source `carried`). A carried request is open only while it is its ticket's current outcome: one left behind when the
lead or the approval changed stays history, is shown to nobody, holds no verification up and takes no answer. A
verification refused for an open check names that check, so its holder can wait for the answer or retire it with
`supersedes`.

## Project rules

`dispatch_settings.project_rules` holds, per project id, `ship` (the project's lead may merge and deploy without asking),
`autoApprove` (the work types approved in advance), `lead` (its lead's model pin, [model-pool.md](model-pool.md)) and
`mode` (the permission mode its leads ask for). `dispatch_rule(project, key)` reads one. A missing project or key means
no: a new project starts with none. Only the operator changes them:

    rhythm dispatch rules                                       every project's rules
    rhythm dispatch rules <project> --ship on|off               whether its lead may merge and deploy without asking
    rhythm dispatch rules <project> --auto-approve bug,task     the types approved in advance (none: --auto-approve none)
    rhythm dispatch rules <project> --mode <mode>|default       the permission mode its leads ask for

Each change is a `rules` event in dispatch's log, with `by`: `operator` or `page`. A lead is told its project's ship rule
in its brief and in every wake that asks it to verify. `rhythm dispatch status` lists the approvals in force by where they
came from, the open lanes and each project's rules.

**From a page.** Where the operator turns page settings on for a T3 (`rhythm dispatch configure --page-settings on`), a
person's app login (with memory scopes on, a Family admin's) may change a project's `ship` and `lead` from Agent Team or
Projects, for a project that T3 dispatches; `autoApprove` and `mode` stay the operator's
([agent-team.md](agent-team.md#settings-from-a-page)).

**A dispatched claim's lane.** A claim labelled `T3 dispatch/...` names its branch, and the lane it opens or joins records
the T3 the claim came through; a ticket's require pin is checked at the claim against the target its label names and the
threads already seen on that branch ([dispatch.md](dispatch.md#the-claim-guard)).

## Outside T3

A Claude Code or Codex session a person runs on their own computer works tickets like any agent: it claims, reports and
closes with `claim_work`, `report_work` and `release_work`. With the work hooks switched on
([harness/hooks/work-hooks.md](../../harness/hooks/work-hooks.md)) it is briefed when it starts, claims under the label its
brief gives it, `Outside/<tag> - Claude Code` or `Outside/<tag> - Codex` (the tag is 8 hex characters of a hash of the
client's session id), and is asked once at the end of a turn that changed the code while it holds a claim and reported
nothing since. Rhythm keeps no record of sessions: only their claims and receipts.

**Kinds of claim.** A dispatched claim is labelled `T3 dispatch/<approval>/<worker> - <target>` and checked by dispatch's
claim guard ([dispatch.md](dispatch.md#the-claim-guard)); a person's claim comes through the app or the terminal (channel
`app` or `cli`) and is never refused by the rule below; any other claim through an AI client (channel `mcp`) is a plain
claim, and one labelled `Outside/…` is a hooked one.

**A lane dispatch works (migration 108, `work_lane_dispatched`).** A lane is dispatch's when it holds a ticket whose
approval in force was handed to a lead of the lane's T3. Its T3 connection alone never makes it so: each pass gives a lane the
T3 of any fresh thread of its project seen on its branch, whoever started it, the owner's own T3 sessions included. Every
reading of a lane as dispatch's or as *outside dispatch* is this one: the rule below, `dispatch status`, the migration's
NOTICE and Agent Team's outside items. An approval *in force* is one as dispatch reads it (`work_current_grant`): not
withdrawn, and given in the ticket's own project, so a handed ticket moved to another project takes a plain claim there (no
dispatch label can claim it), and moved back it is dispatch's again.

Two things a person may not expect. A lane stays dispatch's until it closes, even after its lead's ticket is Done: once a
lead's ticket is in a branch's lane, a session outside dispatch claims its next ticket on a branch of its own. And a ticket
handed to a lead stays dispatch's while T3 is disconnected: to work it outside, end its dispatch (`rhythm dispatch end
<ticket id> --reason <why>`).

**The rule (migration 108, `work_outside_claim`).** A plain claim needs no approval. It is refused, code `refused`, only
where it would collide with dispatch:

- the ticket's approval in force was ever handed to a lead, whether a lead is on it now, its lead is gone or it was given
  back before it started: *Rhythm's dispatch has handed this ticket to a lead in T3, so a claim outside dispatch is refused. If dispatch started you as that lead or its worker, claim it with the dispatch label your instructions give. To work it outside dispatch, the owner ends its dispatch first (rhythm dispatch end <ticket id> --reason <why>, or Undo its Good to go on Projects), then claim it again*. A ticket handed and given back would otherwise become started work without a lead once
  the claim made it Active, which the next pass routes to a lead under that claim. One exception: a milestone the owner
  appointed a lead to by hand keeps that lead's plain claim, since dispatch's claim check lets no dispatch label take a
  milestone; a work hook's label (`Outside/…`) is refused there all the same;
- the claim, or a report, names the branch of a lane dispatch works (`work_lane_sides`): *Branch <branch> is a lane
  Rhythm's dispatch works in T3: claim this ticket on a branch of your own*.

Everything else is as before: no approval (accepted), an approval in force never handed (accepted; the approval stays,
dispatch skips the ticket while it is claimed, tells the orchestrator nothing of it and hands it once it is released), a lane
outside dispatch (joined on its branch, whatever T3 its threads gave it), a milestone or a ticket that waits on other work
with no approval handed, a claim that ran out (the new claim's own ticket decides, never the old row). A renewal is never
checked again. Good to go on a ticket an outside session holds is refused as before ("This task can no longer be handed
off"). A ticket released from a lane outside dispatch and handed to a lead keeps that lane: its dispatched claim on the
lane's branch gives the lane its T3 if it has none (`work_lane_join`) and makes it dispatch's, so dispatch renews the claim
while the lead's threads work the lane, and the lane's pin check applies to the next ticket that joins.

**A lead taking back a stopped worker's ticket.** While the worker's claim is live nobody else may claim or report the
ticket, so a take-over waits for that claim to end; while a worker stopped on a usage limit holds it and waits to be
moved, its lead is not nudged at all ([dispatch.md](dispatch.md#accepted-work-and-the-accountable-lead)). Once the claim
has ended and while the ticket still names that worker as its assignee, the lead's dispatch label is refused as taking
over another worker, and its plain label by the rule above. Its `missing_outcome` and `interrupted` notices say: *While
its worker's claim is live only that worker can report it: ask it in its thread (Rhythm moves and continues a worker
stopped on a usage limit itself). Once that claim has ended, if your claim on it is refused as another worker's, clear
its assignee with update_work (clear ["assignee"], at the revision you read), then claim it under your dispatch label.*

**The person's check.** Outside work has no lead to verify it, so a closing report under a hooked label raises one check
for the household, source `outside`, on the report's first ticket (`work_outside_closing`): *Check the work on branch
<branch>, merge it if that is still to do, then mark this completed.* (why: *A session outside T3 (<label>) finished it.
Outside work has no lead, so you check it.*; then: *The tickets its closing report names become Done.*). `report_work`'s
answer says `waitingFor: owner` and names it in `checks`. It shows under Needs you with one button, Mark completed (A),
which makes each ticket of that closing report still in Review Done, a milestone too, unless it was closed again since. Its
answer and the timeline say what moved: *Checked: the tickets its closing report names are Done.* / *Checked: <n> of the <m>
tickets its closing report names are Done; the others were closed again since or are no longer in Review.* / *Answer
recorded, and nothing moved: its tickets were closed again since or are no longer in Review.* (timeline: *Checked by you ·
Done*, *Checked by you · <n> of <m> Done*, *Checked by you · nothing moved*). The starter page draws no Didn't work button for
it (the engine takes B, which moves nothing): work that is not right goes back through a new closing report, a session
claiming the ticket in Review, reworking it and closing it again, which raises a new check and supersedes the older one. While it waits, a verification, a next step or another
check on the ticket is refused, as for every open check; a new closing report is not. Its own source keeps it from every
reading of a ship check (`work_open_ship_check`, a merge report's auto-answer, `work_answer_check`'s ship branch). A closing
under a label no work hook gave raises nothing, as before.

**A claim that runs out on Active work.** Nothing moves the ticket. Agent Team lists a hooked claim that ran out in the last
seven days with its ticket still Active and nothing moved since (`outsideStopped`, and a timeline item), and the next
brief on that branch says "its claim ran out at <time>: claim it again to continue"; a new claim ends both.

**What the work hook reads.** `POST /work-hook` with a work-hook token (`work_hook_view`,
[contracts/README.md](../../contracts/README.md) section 7): one project's open lane on one branch, the tag's live claims
and the count of its receipts. Ids, first lines and states, never a ticket's text or a receipt's words.

**What each client gives, checked live.** Both clients ran the hooks against a stand-in engine. Codex 0.171 on Windows, with
the two entries passed for one run (`codex exec -c hooks.…` and `--dangerously-bypass-hook-trust`): SessionStart gives
`session_id`, `transcript_path`, `cwd`, `hook_event_name`, `model`, `permission_mode` and `source`, and no `turn_id`;
every SessionStart entry's `additionalContext` reaches the model; Stop adds `turn_id`, `stop_hook_active` and
`last_assistant_message`. A `block` at Stop continues the turn once, and the Stop after that continuation carries the same
`turn_id` with `stop_hook_active` true, so the hook keeps quiet there on either sign. Codex runs each command through
PowerShell (`pwsh -NoProfile -Command`), runs `commandWindows` in place of `command`, and a hook inherits its environment
(the way T3's originator variable would reach a hook that T3's Codex starts). Trusting entries saved in `hooks.json` is the
person's step and was not part of that run.

## History kept

Migration 102 carried every approval in force and every accountable lead's outcome onto the work layer. Migration 109
dropped the older tables ([agent-work.md](agent-work.md#history)), and kept the one fact the live code still needed: each
ticket a standing rule approved before migration 102 whose approval had ended by then is a withdrawn approval (source
`standing`, `carried`), so auto-approval, which never approves a ticket twice, still sees it. Board entries withdrawn or
undone stay in `dashboard_writes`. Report lines agents wrote on tickets
before (the older report, failed-check and outcome-answer lines) stay as text and are no longer read, nor, since
migration 103, are `Decision v1:` lines: a question is asked in a thread
([agent-team.md](agent-team.md#questions-in-a-thread)), nor, since migration 105, the older next-step lines (a
worker no longer changes its own model). `Completion checks v1:` lines are still read. A model pin on approved work is
the owner's to change: an AI client's change of it is refused (`pinned`).
