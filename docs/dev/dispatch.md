# Dispatch: Rhythm hands approved work to T3 leads

How Rhythm takes approved project work to a lead in T3, lets that lead choose who works each ticket, checks each claim
against the approval and the ticket's model pin, keeps a working claim alive and tells leads what happened. It builds on
[agent-sessions.md](agent-sessions.md) (the T3 connection, observation and launches) and on the work layer
([work-layer.md](work-layer.md): approvals, lanes, receipts). The code is `engine/src/Core/Connectors/Runtime/`
(`DispatchStore*.cs`, `Dispatcher*.cs`, `DispatchDecisions.cs`) and `engine/src/Cli/DispatchCommand.cs`; the records are
migration 106 (`106_slim_dispatch.sql`) on top of 102 and 105.

## The settings of each T3

`dispatch_settings` keeps one row per T3 connection that dispatches:

| Field | Meaning |
|---|---|
| `connection_id` | the T3 connection, its key; deleting the connection deletes its row |
| `mode` | `off`: dispatch makes no call to T3 and writes nothing. `paused`: nothing new is handed, launched, woken by a model move or moved to another model; the work already dispatched is followed, its claims kept and its notices told (drain). `on` |
| `board` | the Projects dashboard whose `t3-work-dispatch` log holds the per-ticket approvals |
| `grant_writes` | that board's write names that record approvals (`setDispatch`, `handoffDispatch`) |
| `orchestrator` | the T3 thread that chooses leads (`dispatch orchestrator <thread>`) |
| `brief` | the operator's installation-specific lines added to every lead's instructions (at most 1500 characters) |
| `project_rules` | each project's rules, keyed by the project's id: `ship`, `autoApprove`, its lead's pin (`lead`) and the permission mode its leads ask for (`mode`) |
| `model_pool`, `model_offer` | the owner's model pool and the models T3 last offered, with T3's names for each account and model ([model-pool.md](model-pool.md)) |
| `page_settings` | whether a page (Agent Team, Projects) may change this T3's pool and its projects' ship rules and lead pins; off until the operator turns it on (`dispatch configure --page-settings on`), and then only for a person's app login (with memory scopes on, a Family admin's) and a project this T3 dispatches ([agent-team.md](agent-team.md#settings-from-a-page)) |
| `grill_prompt` | the first message of a session Projects' **Grill it** starts on a ticket of a project this T3 dispatches, with `{ticket}` where the ticket's id goes (at most 4000 characters, line ends and tabs kept); null: Grill isn't set up here. Set on the host only (`dispatch configure --grill-prompt "<text>"`, `--grill-prompt-file <f>` or `--no-grill-prompt`); a page never sends it and no feed gives it ([agent-team.md](agent-team.md#grill-it)). Dispatch itself never reads it |

Every change is a row of `dispatch_log` (kind `event`). There is no owner, generation or accountability switch: a
write is checked against the T3's row as it is (`dispatch_fenced`), under that row's lock.

### Turning it on

```
./rhythm dispatch configure --connection <connection id> --board <dashboard id>
./rhythm dispatch orchestrator <orchestrator thread>
./rhythm dispatch resume                    # on
./rhythm dispatch status
```

With more than one T3 dispatching, each command names the one it means with `--connection <id>`. `pause`, `resume` and
`off` change only the mode; Agent Team's **Pause dispatch** does the same for `paused` and `on`. A board, its writes or
the brief change only while dispatch is paused or off; `./rhythm dispatch configure --page-settings on|off` changes page
settings alone, while dispatch runs, and needs `--connection` only when more than one T3 dispatches. The grill prompt
changes the same way (`--grill-prompt`, `--grill-prompt-file`, `--no-grill-prompt`), and `dispatch status` says whether
one is set, never its words.

## Approvals

Approvals are records of the work layer ([work-layer.md](work-layer.md#approvals)): `work_approvals`, at most one in force
per ticket. A person's *Good to go* on Projects writes a log entry `dispatch/1 <project> +<item> -<item> ...` on a
configured board; the engine's own trigger checks it (the Projects editor, today's date, prerequisites approved first or
together, the ticket not started, unassigned, unclaimed, unheld and no milestone) and records one approval per `+` item,
its grant id the entry's id. Its Undo withdraws it, and the Undo of a `-` brings the same grant back. A new entry under
the names from before migration 106 is refused with a pointer to the new ones; the Undo of an older entry still
withdraws its approval. `work_current_grant(item)` is the approval in force in the item's own project.

A project's auto-approval rule (`rhythm dispatch rules <project> --auto-approve <types>`) approves in advance each Ready
ticket of a listed type that is shared, depends on nothing, is not tagged `owner-decision`, has no accountable lead and
was never approved before; taking a type off withdraws those approvals on unclaimed tickets. `dispatch appoint` makes the
owner's own approval (source `owner`) when a ticket it appoints a lead for has none.

An approval records the lead it was handed to (`lead`, `handed_at`), when its started work began waiting on another
ticket (`blocked_at`) and why and until when no model it may use has usage (`waiting`, `waiting_until`).

## What can be dispatched

`dispatch_ineligible(item)` says why an item cannot be handed now, or nothing: a shared, listed, current work item of an
active project, Ready, unassigned, unclaimed, not held, waiting on no open work item (`memory_work_waiting`), with no
live grill session on it (`grilled`, migration 114: `work_grill_live`, [agent-team.md](agent-team.md#grill-it)), and no
tracking milestone (a feature tagged `milestone` or whose words start `Milestone:`). A milestone never dispatches. Both
admission and auto-approval read it, so a ticket being grilled waits, approved or not, until its grill ends.
`dispatch_candidates(connection)` lists the approvals in force with no lead, of the projects that T3 dispatches, eligible
now (never handed, or handed and given back before the work started), oldest first.

## Leads

`dispatch_leads` records each lead: its T3 and project, its scope (`lead-scope:<slug>`), whether it accepts new tickets,
the verified Git base, the permission mode it asked for and got, the model it was launched on, its T3 thread and its
state: `launching`, `running`, `held` (T3's answer to its launch was lost: never launched twice until a person settles it
with `dispatch bind` or `dispatch end`) or `closed`. A running unscoped lead none of whose approvals is still open is
closed, but not while a notice to it is untold and unclosed and less than 30 minutes old: a lead whose only ticket was
ended (`dispatch end`, Undo, a person's status change) is woken and told first, at a pass while dispatch is on, and
closed at a later pass; a notice left untold that long no longer keeps it open. Nor is it closed while an approved,
eligible agent-filed bug of its project waits for a lead and admission can hand it to this one (a lead that is routable
and accepts tickets, [Filing what an agent finds](#filing-what-an-agent-finds)): it is handed on in the same pass.

A lead chooses who works each ticket without asking Rhythm: itself, a new worker it delegates with T3's own
`delegate_task`, or a worker already in a lane. T3 dedupes a delegation by its request id and runs a child in its
parent's project, at a permission mode no broader than its parent's, on the target it is given. Rhythm records who did
the work from the claim and the lane.

### The claim guard

A claim from outside dispatch (an AI client's claim under any other label) on a ticket dispatch has ever handed to a lead,
or naming the branch of a lane dispatch works, is refused since migration 108. A lane is dispatch's when it holds a ticket
handed to a lead of the lane's T3 (`work_lane_dispatched`), and it then takes only tickets handed to a lead of that T3. A
lead verifies under its own dispatch label. Agents outside T3 are in
[work-layer.md](work-layer.md#outside-t3).


A dispatched claim is labelled `T3 dispatch/<grant>/<worker> - <target>`: `<worker>` the worker's own short name (at
most 28 characters, no `/`), `<target>` the name of the pool target its thread runs on. It names its `branch`
(`claim_work`'s `branch`), which puts the ticket in that branch's lane; the engine refuses one with no branch before the
call and the database refuses it at commit (`dispatch_claim_lane`). `dispatch_claim_guard` (a trigger on
`memory_work_claims`) refuses it, in its own words, when:

1. the label is in the form from before 106: it says what the new one is;
2. the label has another shape, or a worker name longer than 28 characters;
3. its grant is not the approval in force;
4. the approval is not handed to a lead, or its lead is closed;
5. the ticket waits on other work or is a milestone;
6. the ticket is Active under another worker's name, or assigned to a person (`claimed`): it is never taken over. A
   Ready or Review ticket of the same approval may be claimed under another name: a lead verifies under its own name;
7. the ticket carries a require pin (`model-require:<name>`) and `<target>` names no pool target, or one that does not
   satisfy it (`pinned`). A prefer pin (`model:`) is not checked: it falls back by design. A claim on a ticket in Review
   is not checked against the pin: it may be the lead's verification, made under its own name on the target it runs on.
   It may also be rework, which is work: a closing report on a ticket in Review under a dispatched label whose target
   does not satisfy the require pin is refused (`pinned`), so rework runs on a model the pin allows. A lead is told the
   rule in its instructions and in each Review notice: rework on a ticket with a require pin goes to a worker on a target
   that satisfies the pin and ends in that worker's closing report; the lead itself only verifies such a ticket (nothing
   checks a lead that fixes it itself and then verifies).

A renewal of a live dispatched claim that changes its label is checked like a new claim, and keeps a `T3 dispatch/`
label. A claim that ran out is no renewal: the next claim takes its place under any label (a person's, an agent's own).

The claim then assigns the ticket to `<worker>`. The lane's own check refuses a ticket whose require pin no dispatch
thread already seen on that branch satisfies (`pinned`). The call itself does not say which thread made it, so each pass
also ends a live dispatched claim on a pinned ticket whose lane's observed dispatch threads all fail the pin, moves the
ticket back to Ready and tells its lead (`pinned`).

**Which thread made a claim** (migration 116). Since the call does not say, Rhythm reads it from T3 after the call: each
pass, for a live dispatched claim whose thread it does not know yet, it reads the newest tool activity of the dispatch
threads of the ticket's project updated since the claim, and keeps (`dispatch_claim_threads`) the thread whose own
successful `claim_work` answer names the claim, or whose `claim_work`, `report_work` or `release_work` input carries its
claim_id. Only the thread's id is kept, never a word of the activity; the reads are bounded and paced
([model-pool.md](model-pool.md#who-is-followed)). That thread then works the claimed ticket's lane whatever branch its
checkout is on: it is followed, moved and continued, its claim is renewed, and its lead is told when it stops. A claim
whose thread is not found yet leaves the lane to the threads on its branch, as before: a worker whose checkout leaves the
lane's branch before its claim is found leaves the lane until it is, at the latest at its next receipt, renewal or
release.

**Dispatch's threads.** A lane holds every fresh thread of its project T3 sees on its branch, and each thread found
holding a live dispatched claim on one of its tickets; a thread whose checkout has left the branch leaves it unless it
has been found holding such a claim or waits for a usage-limit move ([model-pool.md](model-pool.md#who-is-followed)).
Dispatch counts only its own (`dispatch_thread`): an open lead's thread, or a subagent an open lead started (T3 names its parent and the
relationship `subagent`). Every other thread on the same branch is outside it: the owner's own session, a fork or a side
chat of a lead's thread (relationship `fork`), a worker's own children, and the still-running worker of a lead that was
closed. Such a thread keeps no claim alive, is never moved to another model, and is invisible to the pin checks: a lane
with only such threads seen counts as one with none, so its claims are judged by their labels alone. A lead is told never to start a dispatched worker in a linked environment (`environmentId`), which T3
would run out of Rhythm's sight.

### Renewal

`dispatch_renew` renews the live dispatched claim on a ticket whose approval is in force with a lead on this T3, Active,
waiting on nothing, in an open lane of this T3 one of whose dispatch threads Rhythm observed running in the last five minutes,
when fewer than 75 minutes are left. It never brings back an expired claim (the worker claims again itself), and an
overdue claim is never taken as proof that the worker stopped. A ticket in Review is not renewed.

## Each minute

`Dispatcher.Tick`, after the T3 sessions are observed and open actions read back, for each T3 row:

1. Follow the leads launching: one T3 confirmed is running; one T3 refused is closed and its approvals given back; one
   whose answer was lost is held with its approvals.
2. `dispatch_follow`: a ticket that entered Review (`review`), went back to Ready in a lane with no claim or was
   Cancelled (`interrupted`), began or stopped waiting on another ticket (`blocked`, `unblocked`), each once; renewal.
3. The thread of each live dispatched claim is read from T3 ([above](#the-claim-guard)); the lanes learn their threads
   (on their branch, or holding a live claim on their tickets, and drop those that left); the pin backstop above.
4. A lead running in a lower permission mode than it asked for (changed in T3 after its launch): one `mode_capped`
   notice to a person.
5. On only: model moves ([model-pool.md](model-pool.md#moves)).
6. Accepted work (below).
7. Wakes (below).
8. On only: auto-approval, then admission, then the leads to launch (one asking for Full access under a sign-in below
   it waits instead: [Runtime mode](#runtime-mode)).

**Admission.** Each candidate goes to the one accepting lead of its project on this T3 that fits: the lead whose scope
is the ticket's single `lead-scope:<slug>` tag, or with no tag the one unscoped lead when it is the only accepting one,
and whose permission mode is at or below the project's. It is handed (`dispatch_hand`) and its lead gets an `arrival`,
one per hand: a ticket handed to the same lead again is told again. A ticket its lead gave back (`propose`) is left to the
orchestrator: admission does not hand it until the orchestrator routes it. With no orchestrator configured, it waits
until an operator sets one (`rhythm dispatch orchestrator <thread>`) or appoints a lead for it by hand (`rhythm dispatch
appoint <ticket> --revision <n> --lead <thread> --source <reference>`).

**Which T3 dispatches a project** (`dispatch_connection_of`): a T3 with dispatch settings whose mapping names the
project's slug, for a project of the T3 connection's own subject, or a household project when that subject has no project
of the same slug; with several, the T3 of the project's own subject first, then the oldest. A slug so names one project for each T3: a household T3 never dispatches a person's own project, and a
T3 of a person dispatches the household's project unless that person has one of the same slug.
With none, the approval waits and the project gets **one** `request` to the orchestrator, which later tickets join and
which is closed once none waits. A ticket of one project that waits on another's gets one `dependency` notice to the
orchestrator; started work whose lead is gone, one `missing_lead`. The ticket's row lock and the test that it has no lead
inside `dispatch_hand` mean two passes or two engines never hand one approval twice.

**What the lead is told.** The brief (at launch) and each arrival name, per ticket, its id, its approval and the worker
target Rhythm picks for it now from the pool and the ticket's pin, as the exact `delegate_task` target
(`{providerInstanceId, model, options}`); tickets with the same target share one line. With no target the pin allows
having usage, the arrival waits (`waiting`, `waiting_until`) and the first pass that can pick sends it.

Paused dispatch follows running work and tells its notices, and changes no thread's model and launches nothing. Off
suspends dispatch on that T3.

## Choosing leads and workers

The orchestrator (`dispatch orchestrator <thread>`) receives each project's request. It reads the waiting tickets, the
project capsule and the repository, and chooses a lead with the verified Git base for code work; T3 creates the isolated
checkout when Rhythm submits the recorded launch. A project normally has one lead; a split needs an independently
deliverable workstream, a distinct scope and a material benefit of parallel coordination. With no orchestrator, the
request waits for an operator.

The orchestrator and leads call Rhythm's **dispatch_handoff** from their own T3 thread: a fresh UUID as `decisionId` and
the choice as `choice` (at most 8,000 characters), with `project` and `op`; tickets are named by their ids (`tickets`,
up to 100). For an interrupted call, repeat both unchanged. Rhythm checks the actual tool input in the active run of the
responsible thread, recognised by the tool's own name (`dispatch_handoff`, whatever the agent's client calls its Rhythm
connector) and Rhythm's own answer in that call: a call still running by its input (T3 records no output yet), a
finished one by Rhythm's answer in whichever shape the agent's adapter keeps it (Claude's `{content: [its text block],
_meta}`, since this tool returns no structured content, or `{content: "<text>", _meta, structuredContent}` as for a tool
that does; Codex's content blocks or structured answer), the same reading as the claim search's. A failed call, an error
answer, an answer for another decision, a call of an earlier run and another thread's call confirm nothing. `choice` is
listed as an object; a client that sends that object as JSON text (one given no type for the argument sends it so, and
T3 records the input as it was sent) is read the same, at the call and in T3's record of it. On providers that publish
the call after the response, Rhythm answers `sourceConfirmed: false` and changes nothing: repeat the identical call in
the same run. A retry with the same id and choice answers the recorded result; another choice under the same id is
refused. A `generation` field an older client sends is ignored.

| `op` | Who | Fields | Effect |
| --- | --- | --- | --- |
| `appoint` | orchestrator | `title`, `reason`, `baseRef`?, `startFromOrigin`?, `tickets`? | a new lead, its tickets (or every waiting one) handed to it, launched as soon as it can be; refused while an accepting lead exists (route instead) |
| `split` | orchestrator | the appointment fields, `tickets`, `scope`, `otherOutcome`, `parallelBenefit`, `otherLead`?, `otherScope`? | another lead with a distinct scope, the named tickets handed to it |
| `route` | orchestrator | `lead`, `tickets`, `reason` | the named tickets handed to an existing lead (waiting, unstarted, or started with their lead gone) |
| `wake` | orchestrator | `lead`, `tickets` | an arrival again for those tickets of that lead |
| `propose` | lead | `lead`, `tickets`, `reason` | the named unstarted tickets given back, and one request to the orchestrator |
| `appoint` with `replaces` | orchestrator | the appointment fields, `replaces` (the project lead's id), no `tickets` | a new project lead; the old one closed (`replaced by <id>`), its open tickets (started ones too) and every approval waiting for a lead in the project handed to the new one (refused unless one is Ready, unclaimed and waiting on nothing: a lead launches only with a ticket it can start); the old one ended as `dispatch end` ends one, the escalations it held and those asking for its replacement sent to the new one, and its reporters moved to it; one `replace` decision |
| `escalate` | lead | `lead`, `about` (`conflict`, `release` or `owner`), `other`? (for a conflict), `tickets`?, `reason` | routed as [The project lead](#the-project-lead) says: one notice for its recipient, or none |
| `settle` | the lead an escalation is with now (the project lead it went to, or its successor; the orchestrator, with no `lead`, for one with it) | `lead`?, `escalation` (its decisionId), `decision` (one line, at most 300 characters), `tell` (lead ids) | one `settled` notice to each lead named, the escalation closed |
| `file` | the orchestrator (no `lead`) or an open lead of the project (`lead`) | `work_type` (bug, feature, improvement or task), `content` (the problem with its evidence, at most 6,000 characters), `priority`?, `tags`? (at most 8; no `task`, `agent-filed` or model pin), `differs`? ([{ticket, why}], at most 10) | an agent-filed ticket in Backlog, or refused: see [Filing what an agent finds](#filing-what-an-agent-finds) |

`self`, `worker` and `attach` are gone: the lead delegates with `delegate_task` and the target its brief names, and the
worker claims the ticket. Every op is tested as each client sends it: `choice` as an object, and as JSON text recorded so by
T3. The answer names the lead, its thread, link, run and model, and each ticket's approval and
delivery (`waiting for a lead`, `handed`, `lead notified`, `claimed`, `in review`, `done`, `withdrawn`). An agent that
still calls the tool's old name is refused before any tool runs, with a pointer to this one.

## The project lead

Each project has one **project lead** on a T3: the first lead appointed in it (migration 107). Every later lead of the
project reports to it (`dispatch_leads.reports_to`). The relationship is set in the transaction that makes the lead, under
the project's own lock, on both appointment paths (the orchestrator's `appoint` and `split`, and the owner's
`dispatch appoint`): with no open project lead the new lead becomes it (a `project_lead` event), otherwise it reports to
it. A lead that has one keeps it, so a retried decision, a launch whose answer was lost (held until `dispatch bind`, on
the same row) or a repeated `dispatch appoint` makes no second lead and no second relationship; an older open lead the
owner's appointment reuses with neither gets one then. A unique index keeps two open project leads of one project apart
even across two engines. The close rule leaves a project lead open while an open lead reports to it. A new project lead
also takes the project's open leads whose project lead closed. Leads open before 107 have neither: the next lead appointed
in their project becomes its project lead, and once it has one, their wakes name it and their accepted-work escalation
goes to it.

The orchestrator replaces a project lead with `appoint` and `replaces`. The new lead takes the old one's open tickets
(started ones too) and every approval waiting for a lead in the project; since a lead launches only with a ticket it can
start, the replacement is refused unless one of them is Ready, unclaimed and waiting on nothing. The refusal says what
can be done: settle the escalation yourself; if the project lead is gone for good, ask the owner to end it (`rhythm
dispatch end <lead> --reason ...`), after which its started tickets can be routed to a current lead; a Ready ticket
approved in the project lets a replacement launch. The old lead ends as `dispatch end` ends one (its open launch settled
as released, its other untold notices closed), and the escalations it held go to the new project lead, untold, as do the
project's escalations that asked the orchestrator to replace it; the answer counts them (`escalationsMoved`).

A lead raises a conflict with `escalate`. Where it goes is one pure function (`DispatchRouting.Recipient`):

| `about` | When | To | Notice |
|---|---|---|---|
| `owner` | always | nobody: the answer says to ask the owner in the lead's own thread with its question tool and end the turn | none |
| `release` | always | the orchestrator: a release step the project's adopted policy reserves for it | `release` |
| `conflict` | `other` missing, unknown or closed | refused: "Name the other open lead (other) from dispatch queue" | none |
| `conflict` | `other` leads another project or runs on another T3 | the orchestrator | `conflict` |
| `conflict` | the caller is the project lead | the caller: "You are this project's lead: decide it, and tell the other lead with settle" | none |
| `conflict` | no open project lead, or it is unavailable | the orchestrator, to replace it (`appoint` with `replaces`) or settle it | `lead_unavailable` |
| `conflict` | the project lead is available | the project lead | `conflict` |

A project lead is unavailable when it is closed or held, launching with no ticket it can start, its thread is gone,
archived or settled (or T3 never showed it), or its thread was not observed in the last five minutes. One launching with a
ticket to start, waiting for usage or holding a question for the owner is available: its notice waits for it. Each
routed escalation is one notice keyed by the decision (`escalation:<decisionId>`), its summary the reason's first 300
characters (screened as report lines are: one that reads like instructions to an AI is refused) and its detail what it
is about, who raised it, the other lead, the tickets, the project and why it went there; the decision records the
recipient and why. The project lead's own conflict is noted to itself, told already, so it settles it the same way. A
retry answers the recorded decision and writes nothing. The lead the escalation is with settles it with `settle`: one
`settled` notice to each lead in `tell` (open leads of the project; for a conflict across projects the orchestrator
settles, and may tell the other project's lead), the escalation's notice closed. The decision's words are screened as
report lines are. The orchestrator and the owner are not involved in a conflict a project lead settles.

An escalation never ends with its project lead. Replaced, its escalations go to the new project lead (above). Ended by
the owner (`dispatch end`, whose answer counts them), or closed any other way, or with its thread gone from T3, archived
or settled, each conflict it holds, told or not (its own included), goes to the orchestrator as `lead_unavailable`
naming it and why, and 098's escalation to the orchestrator too; the orchestrator then settles it or replaces the project
lead. "Any other way" is the close rule, a launch T3 refused, and a launch that could not start: a launching lead none of
whose tickets is Ready and unclaimed (each started, claimed or finished) and that sent no launch is closed by the pass
ten minutes after it was made, as `dispatch end` closes one (its started tickets a gap the orchestrator is told of). Not
observed for five minutes is no reason to move an escalation: that changes too often. The pass moves them once.

An escalation with the orchestrator does not end with the lead that raised it: ending that lead keeps it while any other
lead it names is open. Once every lead it names (the one that raised it, and the other lead) is closed, nobody is left to
settle it, and the pass closes it, saying so. A settle by a lead the escalation is not with is refused naming the lead
that has it now (or the orchestrator).

098's escalation (`lead_escalation`, below) goes to the stuck lead's project lead when it answers to an available one,
else to the orchestrator. Each lead's brief names its project lead (`Project lead: <id> (you)` or `Project lead: <id>`),
and the rules and the project's current project lead ride on every `arrival` wake.

## Filing what an agent finds

The orchestrator and a lead file a real problem they hit while working, with its evidence (what happened, where, when),
themselves: `dispatch_handoff` op `file` (migration 117, `117_agent_filed.sql`; `DispatchFile.cs`). It is checked like
every op of the tool: the call must be in the active run of the orchestrator's thread (no `lead`) or of the open lead it
names, of that project, on the T3 that dispatches it. Anyone else is refused, or never confirmed: *Only the orchestrator
or a lead of this project files an agent-filed ticket, from its own T3 thread. A worker tells its lead; a person files an
ordinary ticket.* A worker that names its lead's id is never confirmed, since the call is in its own thread. The first
answer to a filing (`sourceConfirmed: false`, the normal case on a provider that publishes the tool input late) says *If
you are the orchestrator or this project's lead, repeat the identical call from your own thread; a worker tells its lead
instead.* A filing is at most 6,000 characters as sent and its `content` at most 4,000: T3 shows a call's record of at
most 16,000 characters whole, pretty-printed and with a choice sent as JSON text escaped once more, beside Rhythm's
answer, and a longer one could never be confirmed; it is refused before it is looked for, in words that say so. A filing
takes no `task`, `agent-filed`, model pin or `lead-scope:` tag (an agent-filed bug goes to the project's lead). A ticket a person asks an agent to file is the person's own: `create_work`,
with no tag, no limit and no automatic approval. The tag `agent-filed` alone grants nothing: `create_work`, `remember` and
`update` refuse it from an AI client (`update` keeps it on a ticket that has it already), and the limit and the automatic
approval read the engine's own record of each filing (`work_agent_filings`), never the tag.

Before anything is saved:

1. **Close open tickets.** The open work items of the project that the copies check scores as close (the same words, or
   the live model at the duplicate threshold, as a save flags them: `DuplicateCheck.OpenWork`), at most 3. When one is
   not named in `differs`, nothing is saved and the refusal names each by its id and first line: *Close open tickets in
   this project: <id> (<first line>). Nothing was filed. If yours is the same problem, append your evidence to that
   ticket; if it is different, file again with differs naming each of them and why yours is different.* Rhythm appends
   and merges nothing by itself (D-211 stands): the agent appends its evidence, or files again with `differs`, whose
   reasons are kept on the new ticket (*Differs from <id>: <why>*) and in its record.
2. **The limit.** A project holds at most 3 agent-filed tickets that wait for a person's review: not bugs (a bug never
   counts, approved on its own or not, in any project), open, live, and not reviewed since filing. A ticket filed as
   something other than a bug counts even if it is a bug now, so an AI client's retype frees nothing. Reviewed means a
   person's approval (a Good to go, the owner's appointment) or a person's own change of this ticket through the app or
   the terminal (the status menu, Drop, a note, an edit, a Delete, an undo, a hold released). An AI client's change, a
   grill session's rewrite included, is no review; nor is the auto-approval rule's approval, nor an event a change
   elsewhere wrote on the ticket (a copy flag taken off when another memory went). The 4th is refused, naming the 3: *This project has 3 agent-filed tickets
   waiting for a person's review: <id> (<first line>); ... Nothing was filed, and dispatch's log keeps your finding. Add
   it to one of them only when it is the same problem; otherwise put it in your report_work receipt, never on an
   unrelated ticket.* The limit is on agents filing only: a person's Good to go is never limited.

A refusal is a `decision` row of dispatch's log (event `refused`) like any refused choice, with the choice (so the
finding's words), the project and the tickets it named (`detail.near` or `detail.limit`), so an orchestrator holding no
claim to report under loses nothing; Agent Team's log shows it as *A finding was not filed · <its first line> · <why>*.
A retry with the same `decisionId` answers the same; a filing again is a new decision.

Then the ticket is saved as the caller, in Backlog, shared, with the tag `agent-filed` and source `dispatch` (under the
idempotency key `dispatch-file:<decision>`), and recorded (`work_agent_file`), both in the decision's own transaction:
a refusal at either step, the database's own included (its limit, or a ticket that is no new filing), rolls the ticket
back with it and is recorded like any refused decision, so a retry answers the same refusal and no ticket is left that
the record does not name. `work_agent_file` records only the ticket saved for that decision (its tag, its source, its
key), so a person's own ticket is never recorded as filed. Its links on save are drawn once the decision has committed.
The decision is event `file`; the answer says `filed`, `type`, `state`, `approved` and `grant`.

**Approved on its own.** An agent-filed bug, shared, not held, not tagged `owner-decision`, in a project whose lead may
merge and deploy without asking (its `ship` rule, [work-layer.md](work-layer.md#project-rules)), is approved at once: it
moves to Ready (as the engine, channel `system`) and gets an approval of source `filed` that remembers it came from
Backlog, so a withdrawal puts it back. Everything else waits in Backlog for Good to go: features, improvements, tasks,
milestones, a bug tagged `owner-decision`, and every ticket of a project with ship off. A person's own bug is never
approved by this rule, tagged or not. The per-project auto-approval rule (`--auto-approve`) is unchanged: it approves
Ready tickets only, so it sees an agent-filed ticket only once someone moves it to Ready (an AI client may, on a ticket
in no lane). Its approval (source `standing`) is no review: the ticket still counts toward the limit until a person
reviews it.

**Handed to the running lead, together.** Admission hands such a bug to the lead that fits it, else to the project lead,
among the project's accepting leads on its T3, together with every other one waiting: `dispatch_candidates` lists every
approved, eligible agent-filed bug of a project at once (migration 119), so all of them reach the lead in the same pass,
and the lead groups them as it groups the tickets a person approved (related ones share a worker, a branch and one merge
and deploy; it splits only what is unrelated). Nothing limits how many
are approved on their own or worked at once. The filing rules stay the
only guard (only the orchestrator and leads file, only a problem actually met, with its evidence, after the close
tickets check). A running lead is not closed for having nothing left (`Dispatcher.CloseFinished`) while an approved,
eligible agent-filed bug of its project waits and admission can hand it to that lead: it is handed on later in the same
pass. A lead that could not take it (its thread settled, or it accepts no tickets) closes as before. With no lead it
stays approved and waiting (`work.dispatch.state` `waiting`, `next` `lead`, *Approved on its own: it waits for this
project's lead, and no lead is launched for it*): no lead is launched for it and no `request` goes to the orchestrator,
and the next lead the project gets takes every one waiting in one pass.

That holds only while the approval in force is the one it got on its own and its lead has not given it back (`auto` in
`work.filed`, `filed: "auto"` on its ticket). A lead that gives one back (`propose`) asks the orchestrator as for any
ticket: its request stays open and is told, and the views name the orchestrator; a given-back bug keeps no lead open,
and a later agent-filed bug of the project still goes to the lead at once. Undone, or approved again by a person's Good
to go, it is the orchestrator's like any other approval.

## Models, limits and moves

Which model each lead, worker and the orchestrator runs on comes from the owner's model pool, and a thread that stops on
a usage limit is moved to the next target and continued in its own thread, never replaced: see
[model-pool.md](model-pool.md). Decisions name no model; the arrival names the worker target. The workers followed are
the dispatch threads of open lanes whose tickets were handed to a lead: those on the lane's branch and those holding a
live dispatched claim on its tickets ([model-pool.md](model-pool.md#who-is-followed)).

## Verifying a grant

A worker verifies its own approval through its tools, independently of its lead: `verify_grant` (with work items on)
answers, for a work item it reads, the grant in force (the approval's id its claim label carries), whether it is in
force or was withdrawn, where it came from (`projects`, a person's Good to go; `standing`, its project's auto-approval;
`owner`, a hand appointment) and when, the
scope it covers (that one work item), the thread of the lead it was handed to and where it stands (`dispatched`:
`waiting`, `handed`, `working`, `review`, `done`). No claim's id and no receipt's words. A worker whose grant is not in
force, or not the one its claim names, stops and asks its lead.

A connected client whose tool list omits verify_grant can read the same current approval on the Projects memories feed
through dashboard_data: match the ticket ID and `work.dispatch.grant`, and require `work.dispatch.grantActive`.

## Runtime mode

A lead is launched asking for a permission mode (`runtimeMode`): full-access, unless the project's rules ask for less
(`dispatch rules <project> --mode <mode>`). T3 runs a launch at the mode it asks for or refuses it: a mode above Rhythm's
sign-in level is refused (`runtime_mode_escalation_denied`), never lowered. So:

- **Under a sign-in below Full access** ([agent-sessions.md](agent-sessions.md#the-sign-ins-level)), a lead that asks for
  Full access is not launched. It waits, launching, with its tickets, and says why once: the lead's `waiting` reason
  and one `waiting` line in `dispatch status` ("Needs a Full access sign-in: this launch asks for Full access, and
  Rhythm's T3 sign-in is below it. Sign in again in Settings → Connections and choose Full access."), and its tickets'
  `work.dispatch` (state `launching` and next `lead`, as for any lead not started, so a card draws "Handed to its
  lead"; and that reason). It is not retried; once the connection signs in again at Full access, the next pass launches
  it. A lead whose rule asks for a lower mode is launched as before; if T3
  refuses it for its mode, the lead closes and its tickets go back with Rhythm's words naming the level it needs.
- **A lower mode than asked** can now come only from a change in T3 after the launch: the mode a lead actually runs in
  is observed, and a lower one is one `mode_capped` notice for a person ("The lead runs in <mode>, lower than the
  <mode> asked for: its mode was changed in T3 after Rhythm launched it."), shown on Agent Team beside the lead ("lower
  than requested: its mode was changed in T3 after Rhythm launched it").

A worker runs no broader than its lead, which T3 enforces. Under a sign-in below Full access, Rhythm sends nothing to a
session it has observed at Full access, since T3 would refuse it (its controls' reason, `Needs a Full access sign-in: …`):
a wake to such a lead is not sent, its notices stay untold and each pass notes why, until a sign-in again at Full access
tells them; a model move of such a thread waits or is dropped ([model-pool.md](model-pool.md#moves)). Only a session
Rhythm has not yet observed at Full access reaches T3, which refuses it, in Rhythm's words.

## The inbox and wake-ups

The notices are rows of `dispatch_log` (kind `notice`), each to a lead, the orchestrator or a person, once each (`key`),
with when it was told and closed:

| Notice | Written by | To |
|---|---|---|
| `arrival` | admission and `route`, `appoint`, `split`, `wake` | the lead |
| `moved` | `route`: an unstarted ticket handed to another lead | the lead it left, when it had been told of it |
| `request`, `dependency`, `missing_lead`, `lead_escalation` | admission, `propose`, accepted work | the orchestrator (`lead_escalation`: the stuck lead's project lead first) |
| `conflict`, `release`, `lead_unavailable` | `escalate` | the project lead (`conflict` in its project) or the orchestrator |
| `settled` | `settle` | each lead named |
| `review`, `interrupted`, `blocked`, `unblocked` | a closing report, `dispatch_follow` | the lead |
| `withdrawn` | an approval withdrawn from handed work (board `-`, Undo, a rule narrowed, `dispatch end`, a person's status change or Delete on Projects) | the lead, when it had been told of it or started it |
| `followup` | carried from before 106, at its time | the lead, else a person |
| `resume`, `limited` | model moves (`limited` also when a stopped worker's move waits on background tasks: which, as T3 names them) | the lead of the thread's lane |
| `owner_answer`, `team_check`, `missing_outcome` | an answer under Needs you, accepted work | the lead |
| `pinned` | the pin backstop | the lead |
| `mode_capped` | a lead in a lower mode (changed in T3 after its launch) | a person |
| `note` | a person's note on the ticket from Projects (migration 113) | the lead of its approval in force, else of the approval a live dispatched claim names |

Each pass, every recipient with notices it hasn't been told gets **one** message naming each notice's kind, ticket and
revision and what to do, never a ticket's words. It is recorded before it is sent (`agent_actions`, the engine's
`dispatch` principal) under a request id made from the recipient and the notices it names, so a lost answer is never
sent again on its own; one T3 refused goes again under a new id. One pass at a time wakes a thread, at most once in ten
minutes unless it names an arrival or a stopped worker's move that background tasks hold (told at once), at most 12
notices a message; a wake never confirmed ends after 30 minutes. A thread
that holds a question for the owner, or waits for a model, is not woken until that is over. A notice whose lead is gone
is closed (an escalation goes on instead, [The project lead](#the-project-lead)). Notices to a person are never woken:
`dispatch inbox`, then `dispatch ack <notice>..` once handled; Agent Team counts those not told.

**A note** ([agent-team.md](agent-team.md#projects)) is a dated update a person adds to the ticket from Projects. Its
notice names only the ticket ("note on ticket <id> at revision <n>: the owner added a note to ticket <id>: read it again
with get."), never the note's words. A note not told yet gives way to the next note on the same ticket to the same lead,
so the lead is told once for both. It is told only to the lead that works the ticket when the wake goes out (one the
ticket left, by `dispatch end` or a withdrawal, never hears of it), and while the note's words keep the ticket held for
review it waits, untold, until a person releases it. A ticket no lead works gets no notice: the note waits on it.

### Work behind a question

A lead whose thread holds a question for the owner is not woken, so work handed to it waits on the owner's answer. That
is said wherever the work is shown: a ticket handed to such a lead and not started (Ready, no claim, no lane), or named by
a notice not told to it for that reason, reads `next: person` with the reason "Its lead waits for your answer under Needs
you" in `work.dispatch`, `dispatch queue` and `dispatch inbox`; the question's entry under Needs you carries
`ticketsBehind`, how many of that lead's tickets wait behind it (a count, never their words); `dispatch status` counts
them ("N wait behind a question for the owner"). The engine records each pass which threads ask
(`agent_threads.asks_owner_since`), so the operator's commands, which run apart from it, read the same, for a thread
observed in the last five minutes (with the engine stopped or the T3 unobserved, nothing reads as behind a question).
Only a ticket still handed to that lead counts: one moved to another lead is not behind the first one's question.

## What the views show

- **Agent Team** (a `sessions` feed and a `team` feed, [agent-team.md](agent-team.md)): `dispatch` is one T3's summary
  (its connection and mode, open and held leads, approvals that could be handed now or wait for a model, notices not
  told, moves, and `orchestratorSet`: whether its settings name an orchestrator thread). The session its T3's settings
  name as the orchestrator (`rhythm dispatch orchestrator <thread>`) carries `dispatch: {role: "orchestrator"}`, Rhythm's
  own word and nothing T3 says. A session that is a lead carries `dispatch: {role: "lead", project, state, projectLead, reportsTo,
  requestedMode, runtimeMode, capped}` (`reportsTo` the thread of the project lead it answers to); a worker (a thread of a
  lane of dispatched work) carries `dispatch: {role: "worker", work, lane, ticket}`. A question's entry under Needs you
  carries `ticketsBehind` for a lead ([Work behind a question](#work-behind-a-question)).
- **Projects** (a `memories` feed): a dispatched work item carries `work.dispatch`, the same `ticket`. A ticket an
  agent filed carries `work.filed` (`{by: orchestrator or lead, approved, auto, waiting, projectWaiting, at}`:
  `approved` whether it was approved on its own when filed, `auto` whether that approval is in force now and not given
  back, `waiting` while it counts toward its project's limit, `projectWaiting` how many of its project count), and its
  `ticket` carries `filed` (`agent`, or `auto` as above).
- A ticket is `{state, hold, reason, grant, grantActive, lead, leadId, worker, next, since, waitingUntil, branch,
  outcome, outcomeId, answer}` (`waitingUntil` when a `model` ticket's wait ends, `branch` the branch of its open
  lane): `state` is `waiting` (for a lead), `handed`, `launching`, `held`, `model` (waiting for a model),
  `working`, `review` or `tracking` (only an accepted outcome); `next` is who owns the next action: `orchestrator`,
  `lead`, `worker`, `person` (a hold, Review, or a question the lead's or worker's thread holds; work not started behind
  a lead's question also says why in `reason`) or `capacity`. Never a claim's id or a ticket's words.

## The operator's commands

```
./rhythm dispatch status
./rhythm dispatch configure --connection <id> [--board <dashboard id>] [--writes a,b] [--brief-file <f> | --no-brief] [--page-settings on|off]
    [--grill-prompt <text> | --grill-prompt-file <f> | --no-grill-prompt]
./rhythm dispatch pause|resume|off [--reason <text>]
./rhythm dispatch orchestrator <thread>|none
./rhythm dispatch rules [<project> [--ship on|off] [--auto-approve <types>|none] [--lead <pin>|none] [--mode <mode>|default]]
./rhythm dispatch queue <project>          # leads, waiting approvals, handed tickets, untold notices, escalations, gaps, decisions
./rhythm dispatch appoint <ticket> --revision <n> --lead <thread> --source <reference>
./rhythm dispatch end <ticket>|<lead> --reason <text>
./rhythm dispatch bind <lead> <thread>     # a held lead runs in that thread
./rhythm dispatch inbox [--all] | ack <notice>..
./rhythm dispatch pool | limits | limit | moves | move                  # model-pool.md, The operator's commands
```

`dispatch status` counts, per T3, the approvals that could be handed now (`dispatch_candidates`: never approvals of
finished tickets) and those waiting for a model, the tickets behind a question for the owner and the open leads whose
thread asks one now, the projects with open leads
but no project lead, and the open escalations with project leads and with the orchestrator; then, once for the install, work
outside T3: the open lanes outside dispatch (lanes holding no ticket handed to a lead, `project:branch`, the newest ten),
the live claims labelled `Outside/` and the
checks of outside work waiting for the owner ([work-layer.md](work-layer.md#outside-t3)). `dispatch queue <project>`
lists each lead with `projectLead`, `reportsTo` and `asksOwnerSince`, each handed ticket with its delivery and, behind a
question, `next` and `reason`, the notices not told yet, and the last 20 escalations with where each went, its notice
(told, closed) and how it was settled. `dispatch appoint` says whether the lead is its project's lead or whom it reports
to.

Each takes `--connection <id>` when more than one T3 dispatches. `dispatch end <ticket>` withdraws the ticket's
approval, ends a live dispatched claim on it and tells its lead; `dispatch end <lead>` closes the lead, gives back its
tickets not started and leaves started ones as gaps the orchestrator is told of. Ending twice changes nothing the second
time.

### Accepted work and the accountable lead

A lead stays responsible for its tickets when a worker stops, reports success, returns a ticket to Ready or hands a
release on. The claim holder reports the outcome with `report_work` ([work-layer.md](work-layer.md#receipts-and-report_work)):
a `verified` receipt (the ticket's own criterion, its evidence and a readback for each completion check), a `next` team
action with an owner, trigger and check time, or a `check` for a person (shown under Needs you; the authenticated answer
wakes the same lead). After a lead's run ends with a ticket still lacking a usable outcome, it gets one wake
(`missing_outcome`); when its next run ends with the same gap (or at once when its thread is gone), one `lead_escalation`
goes to its project lead when it reports to an available one, else to the orchestrator. A lead whose
thread holds a question for the owner is neither nudged nor escalated until the question is gone. Neither is sent while
the only one who may report the ticket is a stopped worker: a live dispatched claim holds it, and the thread holding it
(the one Rhythm found for the claim, else a worker of the ticket's lane that stopped after the claim was made) waits for
a usage-limit move or a reset. A claim made after the worker stopped (its lead's, say) holds nothing back. Nobody
else can report under that claim and no lead takes it over, so the nudge would ask for what can't be done; once the
claim ends, the nudge goes as before and its advice (clear the assignee, then claim) works.

For a lead the owner appointed by hand, the operator records the appointment: the ticket's current revision, the exact
observed thread in the ticket's mapped project, and a reference to the owner's authorization. It makes or reuses a lead
(source `owner`) for that thread, hands it the approval in force (the owner's own, made when there is none), and keeps a
live claim, its holder, expiry and state. A retry answers the same lead.

```sh
./rhythm dispatch appoint TICKET --revision REV --lead THREAD --source "owner appointment reference"
```

## What it does not do yet

- T3 reports no usage windows over MCP: a target at its usage limit counts as usable until a followed thread stops on
  it ([model-pool.md](model-pool.md), Limits).
- Rhythm learns which thread made a dispatched claim only after the call, from T3's record of it, within the bounds in
  [model-pool.md](model-pool.md#who-is-followed): the target in a label is still the claimer's word, checked against the
  pin, and the pass's backstop catches a lane whose threads all fail it.
- The lead handles withdrawal from its notice and stops only that ticket in a shared worker.
- Existing pages keep their own HTML: an installed Agent Team or Projects page is updated with `rhythm starter agents
  <dashboard id>` or `rhythm starter projects <dashboard id>` ([agent-team.md](agent-team.md), Installing them), and a
  page of one's own that reads `work.dispatch` is changed by hand to read the members listed under
  [What the views show](#what-the-views-show).
