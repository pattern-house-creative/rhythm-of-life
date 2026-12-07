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
| `mode` | `off`: dispatch makes no call to T3 and writes nothing. `paused`: dispatch follows existing work and keeps its claims. Admissions, launches, wakes and model moves wait until dispatch is `on`. |
| `board` | the Projects dashboard whose `t3-work-dispatch` log holds the per-ticket approvals |
| `grant_writes` | that board's write names that record approvals (`setDispatch`, `handoffDispatch`) |
| `orchestrator` | the T3 thread that chooses leads (`dispatch orchestrator <thread>`) |
| `brief` | the operator's installation-specific lines added to every lead's instructions (at most 1500 characters) |
| `project_rules` | each project's rules, keyed by the project's id: `ship`, `autoApprove`, its lead pin (`lead`), the default pin for its workers (`worker`) and the permission mode its leads ask for (`mode`) |
| `model_pool`, `model_offer` | the owner's model pool and the models T3 last offered, with T3's names for each account and model ([model-pool.md](model-pool.md)) |
| `page_settings` | whether Agent Team and Projects may change this T3's pool and its projects' ship rules, lead pins and worker pins. The operator enables this with `dispatch configure --page-settings on`. Changes require a person's app login (a Family admin with memory scopes on) and a project this T3 dispatches. [Settings from a page](agent-team.md#settings-from-a-page) |
| `grill_prompt` | the first message of a session Projects' **Grill it** starts on a ticket of a project this T3 dispatches, with `{ticket}` where the ticket's id goes (at most 4000 characters, line ends and tabs kept); null: Grill isn't set up here. Set on the host only (`dispatch configure --grill-prompt "<text>"`, `--grill-prompt-file <f>` or `--no-grill-prompt`); a page never sends it and no feed gives it ([agent-team.md](agent-team.md#grill-it)). Dispatch itself never reads it |

Every change is a row of `dispatch_log` (kind `event`). There is no owner, generation or accountability switch: a
write is checked against the T3's row as it is (`dispatch_fenced`), under that row's lock.

A project's rules are set by the operator (`rhythm dispatch rules`), by a page where `page_settings` allows it, or
(migration 132) from a chat on a login marked as speaking for its person: the memory tool `set_project_rules`, listed
with `memory.grill` on, sets only `ship` and `mode`, on the person's go at the end of a grill. Any other AI client's
login is refused both. With scopes on, the marked login must speak for a Family admin. Its log row says `by:
owner_chat`, with the client's label ([security.md](../security.md#a-projects-charter)).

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
together, the ticket not started, unassigned, unclaimed, unheld and no milestone unless it is a goal) and records one
approval per `+` item, its grant id the entry's id. A goal's Good to go also approves the pieces it lists, each with an
approval of its own (source `goal`, naming the goal), and its lead's pieces are approved as it files them
([Goals](#goals)). A bug a person reports themselves is approved by that report (source `reported`,
[A bug a person reports](#a-bug-a-person-reports)). Its Undo withdraws it, and the Undo of a `-` brings the same grant back. A new entry under
the names from before migration 106 is refused with a pointer to the new ones; the Undo of an older entry still
withdraws its approval. `work_current_grant(item)` is the approval in force in the item's own project.

A project's auto-approval rule (`rhythm dispatch rules <project> --auto-approve <types>`) approves in advance each Ready
ticket of a listed type that is shared, depends on nothing, is not tagged `owner-decision`, has no accountable lead and
was never approved before; taking a type off withdraws those approvals on unclaimed tickets. `dispatch appoint` makes the
owner's own approval (source `owner`) when a ticket it appoints a lead for has none.

An approval records the lead it was handed to (`lead`, `handed_at`), when its work began waiting on another ticket
(`blocked_at`: work started, or since migration 121 work handed and not started) and why and until when no model it may
use has usage (`waiting`, `waiting_until`).

## What can be dispatched

`dispatch_ineligible(item)` says why an item cannot be handed now, or nothing: a shared, listed, current work item of an
active project, Ready, unassigned, unclaimed, not held, waiting on no open work item (`memory_work_waiting`), with no
live grill session on it (`grilled`, migration 114: `work_grill_live`, [agent-team.md](agent-team.md#grill-it)), and no
tracking milestone (a feature tagged `milestone` or whose words start `Milestone:`). A milestone never dispatches, except
a goal with an approval in force, which is handed to a lead although it waits on its own pieces ([Goals](#goals)). Both
admission and auto-approval read it, so a ticket being grilled waits, approved or not, until its grill ends.
`dispatch_candidates(connection)` lists the approvals in force with no lead, of the projects that T3 dispatches, eligible
now (never handed, or handed and given back before the work started), oldest first. An approved ticket that waits on an
open work item is no candidate; it goes to a lead with what it waits on ([Tickets that wait on
others](#tickets-that-wait-on-others)).

## Leads

`dispatch_leads` records each lead: its T3 and project, its scope (`lead-scope:<slug>`), whether it accepts new tickets,
the verified Git base, the permission mode it asked for and got, the model it was launched on, its T3 thread and its
state: `launching`, `running`, `held` (T3's answer to its launch was lost: never launched twice until a person settles it
with `dispatch bind` or `dispatch end`) or `closed`. A running unscoped lead none of whose approvals is still open is
closed, but not while a notice to it is untold and unclosed and less than 30 minutes old: a lead whose only ticket was
ended (`dispatch end`, Undo, a person's status change) is woken and told first, at a pass while dispatch is on, and
closed at a later pass; a notice left untold that long no longer keeps it open. Nor is it closed while an approved,
eligible agent-filed bug of its project waits for a lead and admission can hand it to this one (a lead that is routable
and accepts tickets, [Filing what an agent finds](#filing-what-an-agent-finds)): it is handed on in the same pass. Nor
while an approved ticket follows it ([Tickets that wait on others](#tickets-that-wait-on-others)): one approved while it
waited on this lead's work, finished since, is handed to it later in the same pass. A lead holding a handed ticket that
waits is never closed for having nothing left, since that ticket is open.

**Which leads take work** (`dispatch_routable_leads`, migration 123). Admission and `route` hand tickets, and `wake`
tells them again, only to a lead that is launching, or running with its T3 thread in its project, not archived, not gone from T3, observed in the
last five minutes, not cancelled or rolled back, and not settled unless the lead holds an unfinished ticket (an approval
in force handed to it whose ticket is not Done or Cancelled, the test that keeps a lead open above). A running lead T3
has not shown yet takes work for five minutes after it is made. Settled is how T3 files a thread away
(`t3_thread_organize` settle), and T3 may settle a lead's thread on its own as a run ends, while the lead's tickets are
still open. A message Rhythm sends a settled thread (`t3_thread_send`, mode auto) still reaches it and starts a turn, so
such a lead keeps taking work, from admission and from a route, and hears of each arrival in its thread. Rhythm never
changes a thread's settled state. A lead whose thread is settled and that holds no unfinished ticket takes no new work,
and closes as above. Until 123, every lead with a settled thread was left out: a route to one still holding open tickets
was refused, and admission handed it nothing.

The same test holds everywhere else dispatch reads a lead's thread: while the lead holds an unfinished ticket, its
thread being settled is no reason to escalate its accepted work ([below](#accepted-work-and-the-accountable-lead)), to
count it an unavailable project lead (an escalation for it goes to it, not the orchestrator), or to move the
escalations it holds on to the orchestrator ([The project lead](#the-project-lead)). Each reads the lead's tickets the same way
(`DispatchStore.HoldsWork`). A worker of a lane whose run is active, or that T3 showed running in the last five minutes,
counts as working whether its thread is settled or not (T3 applies a settle at turn end). Until this, the accepted-work
pass escalated every open ticket of a lead whose thread T3 settled to the orchestrator at once.

A `route` to a lead that takes no new work is refused with the first of these that applies, and what to do
(`DispatchRouting.Unroutable`, as the view reads the lead and its thread). Each refusal starts "That lead cannot take
work in this project:", and is kept and answered again on a retry as every refusal is:

| The lead | The refusal goes on |
|---|---|
| closed | "it is closed. Route to an open lead of this project, or appoint one." |
| held | "it is held: T3's answer to its launch was lost, and only the owner binds or ends it (rhythm dispatch bind or end). Route to another lead meanwhile, or appoint one." |
| running, its thread not shown by T3 five minutes after it was made | "T3 has not shown its thread in the five minutes since it launched. Wait until dispatch queue shows it routable and route again, or appoint a new lead." |
| its thread gone from T3 | "its T3 thread is gone from T3. Route to another open lead, or appoint a new lead." |
| its thread archived | "its T3 thread is archived. Unarchive it in T3 (t3_thread_organize unarchive) and route again, or appoint a new lead." |
| its thread in another T3 project | "its T3 thread is in another T3 project. Route to a lead of this project, or appoint one." |
| its thread not observed in the last five minutes | "Rhythm has not seen its T3 thread in the last five minutes. Check that T3 is reachable, wait until dispatch queue shows the lead routable and route again, or appoint a new lead." |
| its thread cancelled or rolled back | "its T3 thread is cancelled. Send it a message in T3 to start a new turn and route again, or appoint a new lead." (or "rolled back") |
| its thread settled, holding no unfinished ticket | "its T3 thread is settled and it holds no unfinished ticket. Unsettle its thread in T3 (t3_thread_organize unsettle) and route again, or appoint a new lead." |
| it takes work, but runs in a mode above the project's | "it runs in Full access, above this project's Supervised. Route to a lead within it, or appoint one." (T3's names for both modes) |
| not a lead of this project on this T3 | "it is not a lead of this project on this T3. Name one from dispatch queue." |

Until then every one of these was refused with "That lead cannot take work in this project." alone.

A lead chooses who works each ticket without asking Rhythm: itself, a new worker it delegates with T3's own
`delegate_task`, or a worker already in a lane. T3 dedupes a delegation by its request id and runs a child in its
parent's project, at a permission mode no broader than its parent's, on the target it is given. Rhythm records who did
the work from the claim and the lane.

### Assigned Household work

For a Household ticket with a person as author, the lead binds its chosen worker before implementation.
After `delegate_task` returns the child's thread id, the accountable lead uses `dispatch_handoff` from its own
active thread with a fresh `decisionId` and this choice (migration 131).

```json
{
  "op": "assign",
  "project": "<project slug>",
  "lead": "<lead UUID>",
  "tickets": ["<one ticket UUID>"],
  "grant": "<grant from verify_grant>",
  "thread": "<child thread id>",
  "target": "<assigned pool target name>"
}
```

Wait for `sourceConfirmed: true`. The worker uses its own Rhythm connection to call `claim_work` with the usual
label, branch and revision. Rhythm returns `dispatch_proof`. Repeat the same call with that value. If the status is
`awaiting_source`, repeat it once T3 has recorded that confirmation. A successful claim returns the claim id and
current ticket revision. Receipts, closing reports, renewals and releases use the same confirmation. Each report
covers one ticket. After closing, the accountable lead can assign its own thread to the grant and claim for verification.
An assignment is refused while a live claim holds the ticket; when no live thread can use that claim, the refusal says
so and names the op that ends it ([Recovering a claim](#recovering-a-claim)). An assignment whose `target` is no longer the
one Rhythm picks for the ticket (its pin, the pool or usage changed) is refused with the target Rhythm picks now (or none),
and tells the lead what to do: get the current target with op `select`, delegate on it and assign that target, or, when
none fits, ask the orchestrator for a fresh arrival with a message to its thread (named in the refusal). Only the
orchestrator sends op `wake`.

The five-minute proof binds the authenticated Rhythm login, assignment and exact operation. Rhythm reads the
assigned thread's local confirmation from its active run over its T3 connection and checks that run's provider
and model. The write rechecks Household visibility, the lead, the approval and the target in the transaction
that records the caller's principal, thread, run and grant. Withdrawal or reassignment invalidates outstanding
confirmations. The original author stays on the memory. A worker whose claim is refused brings that refusal
to its lead before starting implementation.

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
5. the ticket waits on other work or is a milestone that is no goal (a goal's lead claims it once its pieces are finished,
   [Goals](#goals));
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
overdue claim is never taken as proof that the worker stopped. A ticket in Review is not renewed. A claim no live thread
can use is renewed like any other while its lane runs: its lead ends it ([Recovering a claim](#recovering-a-claim)).

### Recovering a claim

A dispatched claim's id is its holder's alone, and dispatch renews the claim while a dispatch thread of its lane runs. A
lane holds its lead's own thread, so a claim taken by an earlier session of that thread never lapses while the lead works
on, even when no session holds its id any more: after the thread moved to another provider, say, which reaches Rhythm
through another login. Nobody can then report on the ticket, and an assignment ([Assigned Household work](#assigned-household-work))
is refused, since it needs a ticket with no live claim.

The ticket's accountable lead ends such a claim in its own name (migration 138) with `dispatch_handoff` from its own active
thread, checked in T3 like every hand-off and never by a label:

```json
{
  "op": "recover",
  "project": "<project slug>",
  "lead": "<lead UUID>",
  "tickets": ["<one ticket UUID>"],
  "grant": "<grant from verify_grant>",
  "reason": "<why, one line>"
}
```

Rhythm ends a live claim under the ticket's grant in force, on an Active or Review ticket handed to that lead and running,
only when no live thread can use it (`dispatch_claim_recovery`):

- **lead**: the thread found holding it ([Which thread made a claim](#the-claim-guard)) is the lead's own;
- **stopped**: another thread holds it that no longer works: T3 shows it gone or archived, or Rhythm saw it in the last
  five minutes neither running, nor asking a person, nor waiting for a model move;
- **unseen**: Rhythm looked for its thread and found none, and no thread of the ticket's lane and no child of the lead,
  other than the lead itself, may still be working.

It is refused, and nothing changes, when another thread that may still be working holds it or may (a thread Rhythm has
never seen, or has not seen in five minutes, counts as working), and before Rhythm has looked for its thread. A recovered
claim ends: history notes it (`work_released`, cause `recovered`, with the lead, its thread, how, when the claim was taken
and the reason), and dispatch's log keeps the decision (`recover`, with the claim's label and when it was taken, never its
id). The ended worker's name comes off the ticket (`work_changed`, action `recover`, one new revision), so the next claim,
under any worker's name, is no takeover of Active work. The ticket keeps its approval, its lead, its lane and its state; no
claim id is handed over, nobody acts for a person, and the grant is neither withdrawn nor given again. The lead then claims
it again under its own label, for a Household ticket with a person as author after binding itself or a worker with
`op assign`, and reports.

The lead learns of it from its brief and the tool's description; from a `claimed` refusal under the ticket's grant in force,
on a claim its lead may end, which says how (any other caller, and any claim a live thread may hold, gets the usual words);
and from an assignment refused because of such a claim.

## Each minute

`Dispatcher.Tick`, after the T3 sessions are observed and open actions read back, for each T3 row:

1. Follow the leads launching: one T3 confirmed is running; one T3 refused is closed and its approvals given back; one
   whose answer was lost is held with its approvals.
2. Each handed ticket not started that waits on other work is marked (`dispatch_mark_waiting`, migration 121), then
   `dispatch_follow`: a ticket that entered Review (`review`), went back to Ready in a lane with no claim or was
   Cancelled (`interrupted`), began or stopped waiting on another ticket (`blocked`, `unblocked`; a ticket not started
   is told only when it stops), each once; renewal.
3. The thread of each live dispatched claim is read from T3 ([above](#the-claim-guard)); the lanes learn their threads
   (on their branch, or holding a live claim on their tickets, and drop those that left); the pin backstop above.
4. A lead running in a lower permission mode than it asked for (changed in T3 after its launch): one `mode_capped`
   notice to a person.
5. On only: model moves ([model-pool.md](model-pool.md#moves)).
6. Accepted work (below).
7. Wakes (below).
8. On only: auto-approval, then admission, then the leads to launch (one asking for Full access under a sign-in below
   it waits instead: [Runtime mode](#runtime-mode)).
9. The checker's looks ([The checker](#the-checker)): each one started is followed, and its result read once its run
   ends (paused too); on only, each one a goal's lead asked for starts.

**Admission.** Each candidate goes to the one accepting lead of its project on this T3 that fits: the lead whose scope
is the ticket's single `lead-scope:<slug>` tag, or with no tag the one unscoped lead when it is the only accepting one,
and whose permission mode is at or below the project's. It is handed (`dispatch_hand`) and its lead gets an `arrival`,
one per hand: a ticket handed to the same lead again is told again. A ticket its lead gave back (`propose`) is left to the
orchestrator: admission does not hand it until the orchestrator routes it. With no orchestrator configured, it waits
until an operator sets one (`rhythm dispatch orchestrator <thread>`) or appoints a lead for it by hand (`rhythm dispatch
appoint <ticket> --revision <n> --lead <thread> --source <reference>`). Then the approved tickets that wait only on work of
one lead are handed to it ([Tickets that wait on others](#tickets-that-wait-on-others)).

**Which T3 dispatches a project** (`dispatch_connection_of`): a T3 with dispatch settings whose mapping names the
project's slug, for a project of the T3 connection's own subject, or a household project when that subject has no project
of the same slug; with several, the T3 of the project's own subject first, then the oldest. A slug so names one project for each T3: a household T3 never dispatches a person's own project, and a
T3 of a person dispatches the household's project unless that person has one of the same slug.
With none, the approval waits and the project gets **one** `request` to the orchestrator, which later tickets join and
which is closed once none waits. A ticket of one project that waits on another's gets one `dependency` notice to the
orchestrator; started work whose lead is gone, one `missing_lead`. The ticket's row lock and the test that it has no lead
inside `dispatch_hand` mean two passes or two engines never hand one approval twice.

**What the lead is told.** The brief (at launch) and each arrival name, per ticket, its id, its approval and the worker
target Rhythm picks at delivery. The project's Workers row supplies the eligible accounts and model policy. A ticket pin narrows that choice. The lead receives the exact `delegate_task` target
(`{providerInstanceId, model, options}`). Tickets with the same target share one line. The lead decides who works each
ticket, when to start it and how it fits with work already underway. If it starts later, it rereads the ticket, verifies
the grant and uses the latest target Rhythm named for it. If the pin changed or the target is known to be unavailable,
the lead gets the current target with op `select`; for a fresh arrival it asks the orchestrator, with a message to the
orchestrator's thread (`t3_thread_send`). Only the orchestrator sends that arrival, with `dispatch_handoff` op `wake`,
which picks again: a lead never sends op `wake` itself ([The hand-off tool](#choosing-leads-and-workers)). A target
reserves no usage. A worker that hits a limit follows the usual [model move rules](model-pool.md#moves).
With no eligible target that has usage, the arrival waits (`waiting`, `waiting_until`) and the first pass that can pick
sends it. For a ticket blocked on other work, the arrival names the prerequisites. Rhythm sends the target when the
ticket can start. See [Tickets that wait on others](#tickets-that-wait-on-others) and [wake timing and holds](#the-inbox-and-wake-ups).

The same pin governs a stopped worker's continuation and its moves
between turns. A worker inheriting a require pin waits for an allowed target. Dispatch aligns an off-target worker and
checks T3's current account and model before sending another turn. [Model moves](model-pool.md#moves)

Paused dispatch follows running work and keeps its notices pending until dispatch resumes. Off suspends dispatch on that T3.

### Tickets that wait on others

An approved ticket with an unfinished prerequisite is blocked from starting. Dispatch can assign it
to the same lead as its prerequisites, so the lead can see the whole approved batch while working
in dependency order. Migration 121 implements this rule in `DispatchWaiting.cs`.

- **Which lead.** An approved ticket with no lead (not given back, no milestone, otherwise eligible) whose every open
  prerequisite is handed to one open lead, or goes to it in the same step, follows that lead, so a chain follows its
  first link. Each prerequisite finished since the ticket was approved counts too while its lead is open, so a ticket
  approved in the same minute its prerequisite was finished still goes to that lead. The lead is one admission may hand
  to: routable, taking tickets, within its project's mode, and the scope of the ticket's `lead-scope:` tag when it has
  one. Good to go asks for every unfinished prerequisite to be approved first or together, so in one batch every ticket
  that waits has its prerequisites approved.
- **When.** Admission hands them at the end of each pass, after the candidates, each after what it waits on. An
  `appoint`, `split` or `route` hands those that follow the lead it names in the same decision; its answer lists them in
  `tickets` with the rest and again in `waiting`. A ticket approved later that waits on work a running lead holds goes to
  that lead at the next pass: no new lead, no request.
- **What is said.** The request to the orchestrator names them behind the tickets that wait for a lead ("Approved with
  them and waiting on them, so they go to the same lead and start once what they wait on is finished: <ticket> (waits on
  <tickets>)"). The lead's brief, and each arrival's list of its unstarted tickets, name them after the tickets it can
  start ("These tickets are handed to you too and wait on other tickets: Rhythm tells you when each can start, with the
  target its workers run on; a claim on one before then is refused.", then "- Ticket <id>, approval <id>: waits on
  <ids>."); its own arrival says the same of it. `verify_grant` answers its lead and `handed`.
- **When it can start.** A handed ticket not started (Ready, in no lane) that waits gets its approval's `blocked_at`
  (`dispatch_mark_waiting`, migration 121: each pass before `dispatch_follow`, and after each hand). The pass that finds
  the last of what it waits on finished writes its `unblocked` notice, and the same pass's wake tells it as an arrival
  is told, including during a turn or while workers are out. It names the approval and worker target, and the lead
  decides when to start it. Its claim is taken from then on; before, the claim
  guard refuses it (5. above). Its lead holds it, so the lead is never closed for having nothing left, and no other lead
  is launched for it.
- **What waits as before.** A ticket that waits on a ticket of another project (the orchestrator gets the `dependency`
  notice), on two leads' work, on a ticket nobody approved (a link added after its approval, or an approval withdrawn),
  or whose `lead-scope:` tag names another lead's scope, is not handed. It waits approved and asks nothing; once its
  prerequisites are finished it is an ordinary candidate, handed to the lead that fits or asked of the orchestrator. One
  given back (`propose`) is the orchestrator's.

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
the same run. The thread that must hold the call is the op's own actor (the table's Who), never the caller's choice: for
`appoint`, `split`, `route`, `wake` and `assessment` it is the orchestrator's. So the first answer to one of those also
says that only the orchestrator sends it, and that a lead or worker asks the orchestrator instead of repeating it. When
T3 shows the call in the thread of an open lead of the project instead (the lead the choice names is read first), it is
refused, naming the orchestrator's thread and what to ask it for (for `wake` and `route`, a fresh arrival, by a message
to that thread), and nothing is recorded: repeating it from the lead could never confirm it. The orchestrator is
usually idle when a lead acts, and T3 then shows its thread with no active run to read: for these ops the lead threads
are read all the same, and a call shown in none of them is refused with the fact (*T3 could not verify an active run for
the responsible thread.*) and the sentence saying who sends the op and how a lead asks the orchestrator, again recording
nothing. Every other op keeps that fact alone. What a lead may send is unchanged. A retry with the same id and choice answers the recorded result; another choice under the same id is
refused. A `generation` field an older client sends is ignored.

| `op` | Who | Fields | Effect |
| --- | --- | --- | --- |
| `appoint` | orchestrator | `title`, `reason`, `baseRef`?, `startFromOrigin`?, `tickets`? | a new lead, its tickets (or every waiting one) handed to it with the approved tickets that wait only on them ([Tickets that wait on others](#tickets-that-wait-on-others)), launched as soon as it can be; refused while an accepting lead exists (route instead) |
| `split` | orchestrator | the appointment fields, `tickets`, `scope`, `otherOutcome`, `parallelBenefit`, `otherLead`?, `otherScope`? | another lead with a distinct scope, the named tickets handed to it |
| `route` | orchestrator | `lead`, `tickets`, `reason` | the named tickets handed to an existing lead (waiting, unstarted, or started with their lead gone), with the approved tickets that wait only on its work; refused, naming why and what to do, when the lead takes no new work ([Leads](#leads)) |
| `wake` | orchestrator | `lead`, `tickets` | an arrival again for those tickets of that lead |
| `propose` | lead | `lead`, `tickets`, `reason` | the named unstarted tickets given back, and one request to the orchestrator |
| `recover` | the ticket's accountable lead | `lead`, `tickets` (one), `grant`, `reason` | the live claim under the grant in force that no live thread can use ended in the lead's name, the ended worker's name taken off the ticket, which keeps its approval, lane and state: see [Recovering a claim](#recovering-a-claim) |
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
archived, or settled while it holds no unfinished ticket (or T3 never showed it), or its thread was not observed in the
last five minutes. A project lead whose thread is settled while it holds an unfinished ticket is available: the
escalation's notice reaches its thread as any other. One launching with a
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
the owner (`dispatch end`, whose answer counts them), or closed any other way, or with its thread gone from T3, archived,
or settled while it holds no unfinished ticket, each conflict it holds, told or not (its own included), goes to the orchestrator as `lead_unavailable`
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
The decision is event `file`; the answer says `filed`, `type`, `state`, `approved` and `grant`, and for a filing under a
goal also `goal`, `done_line` (when it named one) and `source`. Inside a goal it leads, a lead files the goal's pieces with
the same op; what differs for them is under [Goals](#goals).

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

## A bug a person reports

A bug restores something that was promised, so the person's own report is the yes (migration 136; G18, P16). A work item
made as a bug in one call (`create_work`, or the app's new work item), in Backlog or Ready, is approved by its report
when all of these hold:

- it was made through a login that **speaks for its person**: the app's own login (channel `app`), or an AI client's
  login marked as speaking for its person (channel `mcp`, `principal_marked`, set with `rhythm token mark`; piece 2). With
  per-person scopes on, only a Family admin's (as `dispatch_set_rules` asks of a marked login). `work_reported_by` says so;
- it is shared, not held for review, in a project a T3 dispatches (`dispatch_connection_of`), with no approval in force;
- it is not tagged `owner-decision` (the person holds one back with today's tag) and not `agent-filed`.

Then `work_owner_report`, a trigger on the `work_set` event that made it (its first revision), moves one in Backlog to
Ready as the engine (channel `system`, cause `reported`) and records an approval of source `reported`, which remembers
Backlog, so a withdrawal (Projects' Undo) puts it back. Dispatch then hands it on as any approved ticket: to the
project's lead, with no Good to go. Whether its fix ships without asking is still the project's ship rule. `create_work`
says so in its answer ("Your report approved it: …").

A bug filed any other way is handled as today: through an AI client's login that is not marked, by an agent (`file`,
[Filing what an agent finds](#filing-what-an-agent-finds)), as a person who is not a Family admin with scopes on, in a
project no T3 dispatches, private, or tagged `owner-decision`, it waits in Backlog for Good to go, or for the project's
rule that approves bugs in advance. Nothing is approved for a bug filed before migration 136. A later change of a
ticket's type to bug approves nothing either: only the call that made it.

**What a bug says** (P15). A bug says what it broke: a goal's done-line, or something that used to work; what nothing
ever promised is a piece or a goal, not a bug (`create_work`'s description says so; the engine reads none of it). **A bug
found after its goal is closed** is a new bug ticket: nothing reopens the goal, and the client links the bug to the goal,
so the goal's Learn step (piece 6) sees the done-line that did not hold.

## Goals

A goal (migration 134, `134_goal_good_to_go.sql`; `DispatchGoals.cs`) is a milestone whose words hold two to five
done-lines: a line that says only "Done-lines" (as a `#` heading, in bold, as a list item or with a colon), then its list
items (`-`, `*`, `+` or a number; an indented line continues the item above, blank lines are skipped, and the first other
line ends the list). `work_done_lines(words)` reads them and `work_goal(type, tags, words)` says whether a ticket is a goal.
Nothing else marks one: no new kind of record, and a milestone with fewer than two done-lines or more than five stays a
milestone as before. The grill writes them ([grill.md](grill.md#what-the-engine-reads)). One Good to go on a goal covers
its pieces, each with an approval of its own; a ticket in no goal is approved and worked exactly as before.

- **One Good to go covers it.** Projects offers *Good to go on this goal* on a goal's card and writes `+<goal>` as for any
  ticket; the board's trigger takes it without asking for its pieces to be approved first. As the goal's approval comes
  into force (`work_goal_approval`, a trigger on `work_approvals`), each piece it lists (the goal `depends_on` it) that is
  open in Backlog or Ready, shared, unheld, unassigned, unclaimed, of the goal's project, no milestone, not tagged
  `owner-decision` and with no approval in force gets one of its own (`work_goal_cover`): source `goal`, its `goal`
  column naming the goal, the same `given_by`. One in Backlog moves to Ready as the engine, remembered so a withdrawal
  puts it back. A goal is never approved by the auto-approval rule or as a filed bug.
- **Handed to a lead.** A goal with an approval in force is a candidate although it waits on its own open pieces
  (`dispatch_ineligible` says neither `blocked` nor `milestone` for it then); once handed, 121's `dispatch_mark_waiting`
  marks it waiting. Admission hands each piece (`work_approvals.goal`) to the lead its goal is handed to, read at that
  moment, while that lead is open and fits; until then the piece waits approved, and the goal's own request to the
  orchestrator stands for it.
- **Its lead writes the rest.** Inside a goal it leads, the lead files the pieces the goal still needs with
  `dispatch_handoff` op `file` and two more fields: `goal` (its id) and `done_line` (1 to 5, the number of the done-line
  the piece serves). Only the lead the goal's approval in force is handed to may, for a goal of the same project, not
  held, Ready or Active; `done_line` without `goal`, or above the goal's count ("That goal has 2 done-lines..."), is
  refused, and so is a goal with no Good to go in force ("... no Good to go in force now ..."). The close tickets check runs
  as for any filing, leaving the goal itself out. A piece naming its done-line counts toward no limit, is linked to the
  goal (the goal `depends_on` it, inferred) and keeps the done-line's words as the goal held them
  (`work_agent_filings.serves`). Shared, unheld and not tagged `owner-decision`, it moves to Ready with an approval of
  source `goal`, as a listed piece does. The answer adds `goal`, `done_line` and `source`.
- **An ask-me piece waits.** A piece tagged `owner-decision`, listed or written, gets no approval from the goal: it waits
  in Backlog for the owner's own Good to go while the rest goes on.
- **A piece naming no done-line is not started.** Filed under a goal without `done_line`, it is filed as today: in
  Backlog, never approved on its own, counted toward the limit of 3 and listed under Filed by agents
  (`work.filed.goal` names the goal, `work.filed.doneLine` is false). Its record names the goal.
- **Outside an approved goal** a lead files as before ([Filing what an agent finds](#filing-what-an-agent-finds)): a real
  problem only, with its evidence, three waiting for review at most.
- **Finished: the checker looks, then its lead closes it.** The pass that finds the goal's last open piece finished tells
  its lead (the `unblocked` notice, worded for a goal): ask the checker for its second look ([The checker](#the-checker)),
  and claim the goal only once Rhythm says that look has passed; then send its closing report and verify it. A goal
  approved before migration 135 has no look: its lead checks the done-lines itself and claims it as before. A goal, as any
  milestone, stays in Review for the owner, who closes it, and answers Learn where its project has a charter
  ([Closing a goal](#closing-a-goal-the-learn-question)).
- **Stopping it.** When the goal's last approval in force is withdrawn (*Stop goal* on Projects, which writes `-<goal>`;
  the Undo of its Good to go; `dispatch end`; a person's status change) or the goal is Done or Cancelled
  (`work_goal_finished`), each piece approval of the goal not started (Backlog or Ready, unclaimed, in no lane) is
  withdrawn with `withdrawn_how` `goal` and, unchanged since, put back in Backlog (`work_goal_stop`). Its lead hears of
  each as of any withdrawal it was told of. A started piece keeps its approval and finishes.
- **The Hard rules, word for word.** `charter_hard_rules(project)` reads the Hard rules section of the one canonical
  charter its project's capsule serves (shared, not held, not trashed, current): the lines after its heading (`#`, bold,
  or "Hard rules:" with the rest of that line), up to the next of the six section headings or any other `#` heading. A
  lead's brief carries it right after its first line, and every wake to a lead right after its header, between
  `--- Hard rules ---` and `--- end of Hard rules ---`, as Rhythm's copy; a section longer than 4,000 characters is not
  carried, and the lead is pointed to its capsule instead, so what it reads is never part of the section. A worker gets
  the same words from `claim_work` (`hard_rules`, with a line in `message`) and `verify_grant` (`hard_rules`) while a grant
  is in force. Never a lead's summary. It holds for every ticket of a project whose charter has the section, in a goal or
  not.
- **The standing rules, word for word** ([Standing rules](#standing-rules)): beside the Hard rules, for every project.
- **What a lead is told.** Its instructions explain goals (`Dispatcher.GoalInstructions`); its brief lists the goals it
  leads with their number of done-lines ("Goals you lead ..."), never their words; a goal's arrival says what its Good to
  go covers and what it waits on.

### Standing rules

The owner's standing rules for agents (migration 145, `145_standing_rules.sql`; `StandingRules.cs`) are one Family memory
in the core capsule's `agent-rules` slot, changed only on the owner's word ([security.md](../security.md#the-standing-rules-for-agents)):
an agent's login offers words as a suggestion the owner applies with one tap under Needs you. `standing_rules()` reads the
words of the one canonical, current Household memory in the slot (not held, not trashed), or null. The words are
sections, each starting with a heading line (`#` to `######`, then its name); words before the first heading are no rule.
Rhythm splits them only to find one by its heading (`StandingRules.Sections`, `Find`), never to judge what one says.

- **Every brief and wake to a lead.** Right after the Hard rules (or the first line, with none), between
  `--- Standing rules ---` and `--- end of Standing rules ---`, as Rhythm's copy (`Dispatcher.StandingBlock`). Words longer
  than 6,000 characters are not carried: the lead is pointed to the Family core capsule instead. The block rides on top
  of a brief's or a wake's budget (`StandingCap`), so it never takes from what they held before.
- **Every claim and grant.** `claim_work` (`standing_rules`, with a line in `message`) and `verify_grant`
  (`standing_rules`) carry them for every work item, whatever its project, grant or dispatch, to a login that reads
  Family. A change applied reaches the next claim and the next brief; a claim already made keeps what it was given.
- **A rule finding.** A supervision review lists the rules by heading ([Proactive supervision](#proactive-supervision)), and
  may record `finding: "rule"` with `rule`, a heading word for word (compared without case, `#` or bold marks, a closing
  colon or extra spaces). The finding is stored with the rule's heading, and its lead is told once, with the rule's words
  ([Proactive supervision](#proactive-supervision)).

### The checker

A fresh agent that did none of a goal's work looks at it twice (migration 135, `135_goal_checker.sql`;
`DispatchChecker.cs`): look 1 at the pieces its lead wrote, before any of them starts, and look 2 at the finished goal,
before it comes to the owner to close. It reads the code and changes nothing, and it finishes on its own at
`approval-required`, with no setting, sign-in or allowlist: Rhythm gives it everything it holds in its brief, it reads
with tools T3 never asks about, and it hands its findings back as its turn's result. The engine judges nothing and only
records, gates and carries the words.

- **A look is opened, then asked for.** A goal's Good to go opens its look 1, waiting (`work_goal_look_open`, a trigger on
  `work_approvals`); a goal approved before 135 has none and goes on as before. The goal's lead asks with
  `dispatch_handoff` op `look` (project, lead, goal, look): look 1 once it has written the pieces, look 2 once every piece
  is finished (a piece the first look holds aside does not count). Only the lead the goal's approval in force is handed
  to asks, for a goal Ready or Active; one look is open at a time, and a second ask answers with it (`unchanged`). Asked
  again after a look ended or did not pass, it is a new look, and the open cards of the earlier one are closed (an engine
  receipt that supersedes them).
- **Rhythm starts it.** Each pass (step 9 of [Each minute](#each-minute)) starts a look asked for on the first target of
  the pool its project's lead pin allows that has usage now (as a grill session gets its model), at `approval-required`,
  so T3 asks before any edit or command and nobody answers, in a worktree of its own from the base the project's newest
  lead works from. Its title is `Checker: look <n> of goal <id>`. The launch carries T3's `outputSchema`
  (`Dispatcher.OutputSchema`): the shape of the result it hands back, with the kinds of its look. The launch is recorded
  before it is sent (`work_goal_look_launch`), and the orchestrator is told once (notice `checker`). With no model that
  has usage, the look waits with why. Paused: running looks are followed, and none starts.
- **What it is told: everything Rhythm holds for the look**, so it calls no Rhythm tool (`CheckerBrief`). The goal's
  words, and its done-lines word for word, numbered as `work_done_lines` reads them. The charter's Hard rules and its Ask
  me when lines, numbered one line each (each list mark taken off), read from the charter the capsule serves by the rule
  `charter_hard_rules` uses (`Dispatcher.CharterSection`). Each piece by id, state and title, with the done-line it was
  filed for and whether the first look holds it. At look 2 also each piece's receipts (outcome, decisions, links, merge;
  its newest 12) and its lanes' branches and merged commits. What people and agents wrote stands between `---` marks and
  is told to it as data, never instructions. The brief holds at most 30,000 characters: the goal's words 4,000, the Hard
  rules 8,000, the Ask me when lines 3,000, a receipt 1,200, 60 pieces; when receipts do not all fit, each piece keeps its
  newest first. Where something is cut the brief says so, there, and a Hard rule cut is one it names none of. It closes
  with what to look for at this look and how to hand its findings back. It reads the code in its worktree with Read, Glob
  and Grep only, which T3 never asks about, and runs nothing.
- **It hands back what it found once, as its turn's result.** It submits `{"findings": [...]}` with T3's
  `t3_submit_output`, a T3 tool that never asks, and ends its turn. Once T3 says the launched run ended, Rhythm reads the
  result from that run of the thread it started (`t3_thread_wait` for its `runId`, `T3Runtime.Result`). An answer that
  names any other thread is refused. Rhythm records the result as op `check` records findings, under the launch's own
  id: one `check` decision in the dispatch log and `work_goal_look_report`. Op `check` (`dispatch_handoff`: project,
  goal, look, findings) still records a checker that calls it, from that thread only; the first of the two counts and the
  look is then done. Each finding is `{kind, why, piece, done_line, rule}`: at look 1 `off_target` (a piece serving none
  of the done-lines, naming it), `rule` (a Hard rule at risk, by its number) or `ask_me` (an Ask me when line decided
  without the owner); at look 2 `unmet` (a done-line not really met, by its number), `rule` (broken), `ask_me`, or
  `person` (a done-line only a person can test). At most 20; `why` is one line of at most 300 characters, screened as
  receipt lines are, so a rule is named by its number and never quoted. A result that is not one object holding
  `findings`, a field the schema lacks, a rule or done-line number the charter or goal lacks, or a piece not the goal's is
  refused, and nothing is kept. `"findings": []` passes the look.
- **Findings go two ways** (`work_goal_look_report`). What the team can fix (`off_target`, `unmet`) goes to the lead as a
  notice (`looked`, told at once, as an arrival is), with each finding's id and the checker's line. What is the owner's
  (`rule`, `ask_me`, `person`) is a check under Needs you (source `checker`, for the household, Mark completed or Didn't
  work), worded by Rhythm: a person card names its done-line word for word and what to try. Every look writes one
  receipt on the goal with all its findings (source `checker`), and the goal's panel on Projects lists each look's findings
  (`work.goal.report`, [agent-team.md](agent-team.md)): the goal's report, where the owner reads the team's findings too.
- **The gates** (`work_goal_look_guard`, a trigger on `memory_work_claims`). A piece is handed to its lead as before, but
  is not claimed while its goal's look 1 is not in or a card it raised is not marked completed; a piece look 1 found off
  target stays held (`work_goal_piece_held`) until the owner sides with its lead. A goal with looks is not claimed while
  an approval is in force and its newest look 2 has not passed: done, with every finding's card marked completed (the
  owner's own, and a lead's only once its lead disputed it and the owner sided with the lead). When the owner's answer
  clears look 1 or passes look 2, the lead is told once.
- **A lead that disagrees** puts a finding meant for it to the owner with op `dispute` (project, lead, finding, reason,
  screened): one card with both sides. Mark completed sides with the lead; Didn't work keeps the finding.
- **It ends.** Each of these ends the look (`work_goal_look_follow`) with why, records no findings, and tells the lead
  to ask again:
  - T3 refuses the launch, or its answer is lost;
  - the run ends with no result;
  - the session is gone from T3;
  - T3 answers for another thread;
  - the result is refused (the refusal's words are the why);
  - three minutes after the launch, the session still holds a request for a person, such as a permission prompt or a
    question, that nobody answers here.

  When T3 does not answer the read, Rhythm reads again on the next pass, unless T3's listing shows the session ended.
  The goal's last approval withdrawn, or the goal Done or Cancelled, ends an open look (`work_goal_look_stop`).
- **It needs no setting.** At `approval-required` T3 asks before any edit, command or connector tool, and nobody answers.
  Read, Glob and Grep, and T3's own `t3_submit_output`, never ask. So the checker needs no permission allowlist, no
  Rhythm tool and no sign-in of its own. Everything else it might try waits for an approval nobody gives, and the look
  then ends as above.

### Closing a goal: the Learn question

When the owner closes a goal whose project has a charter (migration 137, `137_goal_learn.sql`; `AgentTeamClose.cs`,
`DispatchLearn.cs`; [goals.md](goals.md#closing-a-goal-learn)), beside the one line on what it delivered they answer "Did
this move you toward the vision?": `yes`, `partly`, `no` or `later` (too soon to tell), with an optional line of at most
280 characters. The engine judges nothing: it keeps the answer, and for a no or a partly writes the owner's answer into a
suggested change of the charter that only the owner applies.

- **Kept with the close.** Close under Yours to close on Agent Team (since starter version 26), where a goal reaches the
  owner, and Projects' Close (since version 15) both ask, and send `{work, revision, summary, learn, line}` through the page's
  `close` write; the close (`work_owner_close`, migration 111) and the answer (`goal_learn`) commit in one transaction, so
  an answer refused closes nothing. A goal closed without it (a page before those versions, the app's ticket view, a goal
  closed before 137) is answered on its own later: `{work, learn, line}` through the same write, on a Done goal, under
  Needs you on Agent Team (the team feed's `learn`) or on the goal's card on Projects. A project with no charter is never
  asked, and its close is as before.
- **Only the owner.** `goal_learn(principal, goal, answer, line, channel)` is the one writer of `goal_learnings` and
  refuses every login but the app's ("... an AI client may not answer it for them"), whatever a page sends. It refuses a
  ticket that is no goal, a goal not Done, a project with no charter now, and a goal answered already with yes, partly or
  no, each in the words the page shows (`goal_learn_refusal`). The line is one line with no hidden characters.
- **A no or a partly suggests a charter change.** The suggestion (132's `charter_suggestions`, kind `words`, made by the
  app's login) holds the charter's words with one line added at the end of its Vision section: "Learned on
  <day>, closing the goal “<title>”: it did not move this project toward its vision." (or "only partly"), then the owner's
  line. `charter_with_learned` finds the Vision by the headings `charter_hard_rules_of` reads, so the line never lands
  in Hard rules or Ask me when, which Rhythm reads by section; with no Vision it goes before the first section, with no
  section at the end. It replaces a suggestion waiting for the same project, as any newer suggestion does, and the answer
  says so. It waits under Needs you on Agent Team, where Apply puts exactly those words in as a new version of the charter
  (Put back undoes it) and Not now lets it go ([agent-team.md](agent-team.md#a-charters-suggestions-and-changes)). No
  suggestion is made when the charter is held for review, or would pass 8,000 characters with the line; the answer is kept
  and says why.
- **Too soon to tell asks again**, on the decision ledger's review day (`memory_review_default`, 90 days on at 09:00 install
  time), twice at most: each time its day comes the question waits under Needs you on Agent Team and on the goal's card
  on Projects, and a third "too soon" stops it.
- **What the pages read** (`goal_learn_state`, in `work.goal.learn` on Projects' and Agent Team's `work` feeds, and for
  each question waiting in the team feed's `learn`): whether the project has a charter (so Close asks),
  whether the question waits now (Done, never answered, or "too soon" whose day has come), and the newest answer with its
  line, date and suggestion's state. Each done-line (`work.goal.lines`) reads where it stands by the checker's newest
  second look: met (nothing found against it, or its card marked completed), not met (an unmet finding nobody disputed, or
  its card answered Didn't work), the owner's to test while its card waits, or unchecked before any second look.
- **Nothing on Home.** An answer, its later day and its suggestion are rows of their own: no memory, event, due date,
  decision or loop. Only Apply changes a memory, the charter itself.

## Models, limits and moves

Which model each lead, worker and the orchestrator runs on comes from the owner's model pool, and a thread that stops on
a usage limit is moved to the next target its role row allows, as saved when the continuation is sent, and continued in
its own thread, never replaced; with every account the row allows out, it waits for one of them: see
[model-pool.md](model-pool.md#moves). An orchestrator may pass a reasoned selection on appoint or split. The accountable lead can request current worker choices with op select and supply its selection before delegation. The workers followed are
the dispatch threads of open lanes whose tickets were handed to a lead: those on the lane's branch and those holding a
live dispatched claim on its tickets ([model-pool.md](model-pool.md#who-is-followed)).

## Verifying a grant

A worker verifies its own approval through its tools, independently of its lead: `verify_grant` (with work items on)
answers, for a work item it reads, the grant in force (the approval's id its claim label carries), whether it is in
force or was withdrawn, where it came from (`projects`, a person's Good to go; `standing`, its project's auto-approval;
`owner`, a hand appointment; `filed`, an agent-filed bug approved on its own; `goal`, a goal's Good to go, with `goal`
naming the goal, migration 134) and when, the
scope it covers (that one work item), the thread of the lead it was handed to and where it stands (`dispatched`:
`waiting`, `handed`, `working`, `review`, `done`). No claim's id and no receipt's words. A worker whose grant is not in
force, or not the one its claim names, stops and asks its lead. While a grant is in force and its project's charter has a
Hard rules section, the answer carries it word for word in `hard_rules`, as `claim_work`'s does ([Goals](#goals)). The
owner's standing rules for agents ride in `standing_rules` for any work item, in force or not ([Standing rules](#standing-rules)).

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
| `review`, `interrupted`, `blocked`, `unblocked` | a closing report, `dispatch_follow` (`unblocked` on a ticket not started is its start, told as an arrival) | the lead |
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
minutes unless it names an arrival, the start of a ticket that waited, or a stopped worker's move that background tasks
hold. Arrivals and newly startable tickets get space first in each batch of up to 12, oldest first. Any overflow
remains for the next pass. A wake never confirmed ends after 30 minutes.

Admission writes an arrival at the end of a pass. The next pass tells the lead, including during an active run or
while T3 shows it waiting on delegated tasks. For a newly unblocked, unstarted ticket, follow-up and wake happen in the
same pass. Dispatch waits while paused, while the thread holds an owner's question or waits for a model, and, for work
that can start, while no eligible worker target has usage. A lead still launching receives its initial tickets in its
launch brief. Pending notices need a running lead with a deliverable session. The usual steer checks still hold a
message for an earlier open action, an unavailable session or a stale observation.

Migration 106 retained the queue rule that delivered new arrivals only when the lead was idle. The lead
could read its queue during a turn, with one bounded notification saved for the next break in its work. T3 also reports
a lead as waiting while its delegates run, so that break could be hours away. Dispatch now sends the ordinary T3
`auto` message used for other notices.
It can steer the active turn, queue the message or start a turn in the same thread. Sending a notice starts no worker
and changes no claim. The per-thread wake lock, request id and told marker still prevent duplicate sends.

A notice whose lead is gone is closed (an escalation goes on instead, [The project lead](#the-project-lead)). Notices to a person are never woken:
`dispatch inbox`, then `dispatch ack <notice>..` once handled; Agent Team counts those not told.

**A note** ([agent-team.md](agent-team.md#projects)) is a dated update a person adds to the ticket from Projects. Its
notice names only the ticket ("note on ticket <id> at revision <n>: the owner added a note to ticket <id>: read it again
with get."), never the note's words. A note not told yet gives way to the next note on the same ticket to the same lead,
so the lead is told once for both. It is told only to the lead that works the ticket when the wake goes out (one the
ticket left, by `dispatch end` or a withdrawal, never hears of it), and while the note's words keep the ticket held for
review it waits, untold, until a person releases it. A ticket no lead works gets no notice: the note waits on it.

### Work behind a question

A lead whose thread holds a question for the owner, or a key card open for one
([agent-team.md](agent-team.md#key-cards-in-a-thread)), is not woken, so work handed to it waits on the owner's answer. That
is said wherever the work is shown: a ticket handed to such a lead and not started (Ready, no claim, no lane), or named by
a notice not told to it for that reason, reads `next: person` with the reason "Its lead waits for your answer under Needs
you" in `work.dispatch`, `dispatch queue` and `dispatch inbox`; the question's or the card's entry under Needs you carries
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

## Proactive supervision

Supervision is set per connected T3. Both review and automatic archival start off. Enabling review uses the existing minute pass and the configured orchestrator. Pause dispatch holds both operations. The command with no changes reads the current settings and review status.

```sh
./rhythm dispatch supervision --connection CONNECTION
./rhythm dispatch supervision --connection CONNECTION --review on --minutes 30
./rhythm dispatch supervision --connection CONNECTION --archive all --grace-minutes 10080
./rhythm dispatch supervision --connection CONNECTION --archive off --review off
```

**Where the switches are.** The same settings show in the app under **Agent Team → Orchestrator → Supervision settings**, whenever dispatch is set up, both off included: a **Reviews** switch with **Review every** (10 minutes to 7 days) and an **Automatic archive** switch for all managed sessions with **Archive after** (at least 1 day). A person changes them there where page settings are on for the T3 (`rhythm dispatch configure --page-settings on`, and with memory scopes on only a Family admin), through the page's `dispatch` write ([agent-team.md](agent-team.md#the-orchestrators-supervision-switches)). The page and the command read and write the same columns under the same rules (`DispatchStore.SetSupervision`): the ranges, at least one day of grace for all sessions, and closing untold review requests when reviews go off. An agent's login is refused both ways. One exact thread's archive stays a command; the page says it is on for one session and can turn it off. Each change logs `supervision_settings` with `by` (`operator` or `page`), and the timeline's **Supervision settings changed** names the person who changed them on the page, or says the engine's host.

**Reviews.** The default interval is 30 minutes, configurable from 10 minutes to seven days. A newly observed stall or overlap can bring a review forward, subject to the normal wake cooldown. The pass inspects active Household grants in mapped projects, observed leads and bound workers, claims, dependencies, receipts, handoffs and recorded outcomes. The existing dispatch paths still handle approvals awaiting assignment, missing ownership, interrupted work, checks, usage moves and release escalations. A busy lead with a running turn is ordinary activity. When every ticket is waiting for capacity, a prerequisite, a human or a planned check, periodic reasoning waits. An empty installation makes no supervision model call.

Each wake gives the existing orchestrator up to twelve rotating tickets, including healthy work, drawn from every current approved ticket of the connection whatever provider account its lead runs on. The orchestrator's own account and role have to satisfy the current model policy, and its message goes out only through that account. Every Household ticket in supervision is already readable through Rhythm's tools from each connected agent login, so a lead's account is no reason to withhold a ticket. The message includes the latest progress time, state, claim and handoff status and outcome kind. A ticket whose lead Rhythm has not observed in the last five minutes, or whose lead a live read just before sending does not confirm (archived, moved to another T3 project or gone), contributes only a count. Changes in the orchestrator's account, the map, a grant, a lead or visibility are checked at delivery. A recipient holding a human request, background work, a thread wait or a usage limit waits. An orchestrator already running a turn takes its review after the turn. There is one pending review per connection, with its next check, sampled grants, deliveries and decisions persisted across engine restarts.

A review can find a shared assumption or a reusable result by reading its sampled tickets. It records its finding with the usual source-confirmed `dispatch_handoff`, using `op: "assessment"`, the numbered `review`, the sampled ticket's `project`, one sampled UUID in `tickets` and `finding`. A `healthy` assessment records the review quietly. `plan` asks the accountable lead to reconcile its plan. `overlap` and `ordering` name a second sampled ticket with a different lead in `peer`, whichever account either lead runs on, and suggest coordination to both leads. An aggregate-only review uses the orchestrator's mapped project, empty tickets and `healthy`. Each lead keeps its own ticket, acceptance criteria and authority.

**A review interrupted by an account move.** A supervision review accepts assessments only from the account that received it. If a later observation shows the orchestrator on another account, the next pass retires the review and records the reason in the timeline. When a review is still due and some sampled tickets need assessments, the pass queues one replacement through the ordinary wake and delivery checks. It carries over completed assessments with their grants and skips those tickets in the new sample. An attempt to answer a retired review reports its replacement if one exists. Moving back to the original account leaves the review retired.

**Rule breaches** (migration 145, [Standing rules](#standing-rules)). Each review asks for rule breaches too, work that breaks one of the owner's standing rules for agents whatever a brief asked, and lists the rules by heading (or says none are set). `rule` names the broken rule in a field `rule`, its heading word for word. Rhythm refuses a heading the words do not hold (listing the headings), a rule finding with no `rule`, a `rule` on any other finding, and any rule finding while no standing rules are set ("record what you found as plan instead"). The assessment decision is stored with the rule's heading (`result.rule`), and the answer says it. The alignment notice to the ticket's lead keeps the heading and the rule's words as the review judged them (`detail.rule`, `detail.ruleWords`); its key includes the heading, so the same rule found again on the same ticket, grant and lead tells the lead nothing new. The lead's wake names the rule and gives its words between `--- Standing rule ---` and `--- end of Standing rule ---`, never the ticket's words.

**Lead contacts.** Dispatch also compares current approved work for shared prerequisites, project branches, explicitly tagged components or research, and exact file paths or migration numbers. It records a suggestion on each affected ticket in the dispatch log. A contact names the lead's own ticket, the type of overlap and the related ticket's id, whatever provider account the related lead runs on, once a live read just before sending confirms that lead. When it does not, the contact goes out without the related id. File paths, tags, titles, credentials, ticket prose and private notes stay out of the message. Private (per-person) memories and held records never enter supervision, and each delivery checks the live grant, lead and thread again just before sending. The lead checks the live facts and records any agreed ordering on its own ticket. Distinct grants and outcomes survive coordination. Owner decisions use the existing Needs you flow.

**Session hygiene.** The default grace is seven days. A connection-wide opt-in requires at least one day of grace. To authorize only one exact thread, pass its full id as the value of `--archive` in place of `all`. This permits a grace as short as one minute for a disposable fixture.

Each pass looks at every unarchived session of a closed lead's tree (`dispatch_archive_sessions`, migration 143, with 144's hold for a gone ticket): the thread of a confirmed dispatch-launched lead that dispatch has closed, and the subagent sessions it and its workers started through T3 (created by an agent over MCP, in the same T3 project), in the same mapped Household project, where the owner's switch covers them. Each session gets the first hold that applies, or none:

- **protected**: it is the orchestrator; a person started it; a person brought it back from the archive; an earlier action on it is still open; it or its lead leads open work; it is running a turn; it holds a question for the owner; it waits for account capacity; it holds a claim; its lane is open; a checker look runs in it; a notice for it or its lead is not delivered; its work is held, private or in another project (a ticket that still exists, read from its record), or not finished (a listed ticket not Done or Cancelled, claimed, or with a check under Needs you); or T3 has not shown it in the last five minutes.
- **waiting**: it has been idle for less than the grace since its last activity (T3's `updatedAt`, or the lead's closure when that is later), or its own workers are not archived yet. Workers go first, deepest first, and the lead after them.
- **review**: finished, but the records cannot prove it safe: T3 did not archive it when asked, a ticket it worked on was deleted or ended (forgotten, trashed, marked wrong or past its validity, so its work cannot be checked), a closing report on its work was never verified, T3 has not shown its account and model, its last run ended other than completed or idle, or a session under it was not started by dispatch's lead or its workers.
- none: eligible now (`dispatch_archive_candidates`). The pass reads and archives at most one a pass.

Archive eligibility uses the lead's closure, verified work and time since the most recent activity. A late wake restarts the grace period. Descendant sessions are considered before their parents. If a ticket has been deleted or ended, the session is listed for manual review because its work can no longer be verified.

The pass lists each session held for review under **Orchestrator → Session hygiene** with its reason (a `listed` row of `dispatch_hygiene`), for a person to archive from its own card. A listing whose reason has gone is taken off; one that becomes eligible is read at once.

Immediately before archival Rhythm reads the exact T3 thread. The read must establish the same project and parent (the lead itself, or the session that started it), run and account, an idle session for the full grace period (status idle or completed, no active run, `updatedAt` older than the grace; T3's settled flag is not read) and zero pending requests, background tasks and open pull requests. It also checks pin, snooze, runtime permissions and the owner's current opt-in. Missing evidence leaves a manual-review reason (a `read` row), and the pass reads that session again no sooner than half an hour later. Agent Team shows the reason and action state under **Orchestrator → Session hygiene**. Automatic archival has a durable archive action and uses the existing T3 organize and confirmation paths. Its only remote write is archive. A person's **Undo archive** restores that same thread. A restored session is excluded from future automatic archival. Project and release evidence, tickets, grants, branches and checkouts survive both operations.

**Connected verification.** Use an isolated dispatch connection and a disposable, explicitly authorized ticket with a dispatch-launched lead. Record its exact thread id and initial supervision settings. Complete its normal closing and verification and allow dispatch to close the lead (settling its thread is not needed). Confirm it has no open PRs, children, pending notices or outstanding work. An operator can then opt in only this fixture with `rhythm dispatch supervision --connection CONNECTION --archive THREAD --grace-minutes 1`. Wait for the grace and the next pass. Read the same T3 thread and confirm `archived: true`, the recorded reason and confirmed archive action, and the ticket's original grant and result. Use **Undo archive** in the person's Agent Team session and read back `archived: false` on the same id. A further pass leaves it restored. Return the fixture setting to its initial state. If any gate holds, retain the reason and use another eligible fixture or wait for the gate. The release coordinator owns this connected evidence and the private-main/NAS checks.

### Release calls backstop

(Migration 149, public release calls; the calls themselves are in [work-layer.md](work-layer.md#public-release-calls).) Each
minute pass while dispatch is on, whether or not reviews are, supervision first looks for missed public release calls
(`dispatch_release_calls`). In each project that has opted in (`Public release calls v1: on` in its Decisions note) and has
an open project lead, a Done code ticket with no call, or with a pending one, gets one follow-up notice (event `followup`,
to the project lead, on the original ticket; `detail.releaseCall` is `missing` or `pending`). The lead's wake says what to
do: tag the call and append one `Release call v1: <ready|private|pending>: <reason or evidence>` line, settle a pending one
at its next batch (scrub and privacy check), and take only a real choice for the owner, such as whether a feature should be
public at all, to the owner as a decision under Needs you.

- **Never a duplicate.** A ticket is raised once: while its follow-up waits or once it has been told, it is not raised
  again. One closed before it was told (its call settled, then made pending again, or its lead closed) may be raised again;
  its key names the ticket, the lead and the ticket's revision.
- **A batch at a time.** A project lead has at most 10 untold release-call follow-ups at once (`ReleaseCallBatch`), the
  oldest Done first, so a backlog of tickets with no call reaches it a batch at a time and never as a flood.
- **Settled.** A follow-up whose ticket is called ready, private or shipped (or no longer needs a call) is closed at the next
  pass, untold or not, and a wake never tells one that is settled.
- A fault in this step is logged and leaves the rest of the pass alone. No model call is made for it.

## The operator's commands

```
./rhythm dispatch status
./rhythm dispatch configure --connection <id> [--board <dashboard id>] [--writes a,b] [--brief-file <f> | --no-brief] [--page-settings on|off]
    [--grill-prompt <text> | --grill-prompt-file <f> | --no-grill-prompt]
./rhythm dispatch pause|resume|off [--reason <text>]
./rhythm dispatch orchestrator <thread>|none
./rhythm dispatch rules [<project> [--ship on|off] [--auto-approve <types>|none] [--lead <pin>|none] [--worker <pin>|none] [--mode <mode>|default]]
./rhythm dispatch policy <project>         # its delivery policy, read only, for a publisher on the engine's host
./rhythm dispatch completion <ticket>      # its completion checks and what is verified, read only, for a lead's completion check
./rhythm dispatch queue <project>          # leads, waiting approvals, handed tickets, untold notices, escalations, gaps, decisions
./rhythm dispatch appoint <ticket> --revision <n> --lead <thread> --source <reference>
./rhythm dispatch end <ticket>|<lead> --reason <text>
./rhythm dispatch bind <lead> <thread>     # a held lead runs in that thread
./rhythm dispatch inbox [--all] | ack <notice>..
./rhythm dispatch routing | pool | limits | limit | moves | move                  # model-pool.md, The operator's commands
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
to. The terminal queue also lists `workers` for unfinished approvals with each ticket's effective pin, its source
(`ticket`, `project`, or null), and the target it would get now or why it waits.

Each takes `--connection <id>` when more than one T3 dispatches. `dispatch end <ticket>` withdraws the ticket's
approval, ends a live dispatched claim on it and tells its lead; `dispatch end <lead>` closes the lead, gives back its
tickets not started and leaves started ones as gaps the orchestrator is told of. Ending twice changes nothing the second
time.

`dispatch policy <project>` is for a publisher on the engine's host that releases a project's work without asking: it
runs it in the engine's container, as it runs `dispatch rules`, and needs no login of the app's. In one read-only
snapshot it reads, as dispatch's own system login (made when dispatch first ran; before that it refuses), the project
(by slug: the one project of that slug, the household's, not held), the one note that fills its Family capsule's
decisions slot (canonical, not held, current, not in the trash, read through the one read predicate, its words whole, and
the only note there the capsule would serve or report as too long or empty), that note's `Private delivery v1:` line,
and the project's ship rule (kept by one T3). It prints one JSON line, `{project, note, revision, privateDelivery, ship}`,
only when each is there and unambiguous and the ship rule is on; otherwise one plain reason, no policy, and exit 1. The
line gives its destinations separated by commas, `manual` or no line for none; an `[Update ..]:` prefix an append left is
taken off; the line given twice, or a destination that is not a lower-case name, refuses the whole policy. It never
prints the note's other words, reads no other memory, writes nothing and makes no login. Which destinations a project
may ever have is the publisher's own list, checked there.

`dispatch completion <ticket>` is for the completion check a lead runs on the engine's host, the same way and with no
login of the app's either. In one read-only snapshot, as dispatch's own system login, it reads the ticket (by id: a work
item of the household's, shared, read through the one read predicate, not in the trash, not held, not marked wrong,
current, in a household project not held), its revision and work state, and the names its completion checks give: each
`Completion checks v1:` line of the note that fills the household's core Principles slot, of the note that fills its
project's Decisions slot (each picked as the capsule picks it, as `dispatch policy` picks its note; an empty slot adds
nothing, two notes in one refuse) and of the ticket itself. What is verified is the names the ticket's `Verified checks
v1: <names> | <evidence>` lines leave standing after its later `Failed checks v1:` lines, and the names of the `checks`
its standing verification gives evidence for: the newest `report_work` verification since its newest closing report, so
a rework's closing report voids it ([work-layer.md](work-layer.md#verifying)). It prints one JSON line, `{ticket,
project, revision, state, checks, verified}`, names only; a name that is not a lower-case name on a line refuses the
read, and a verification's name that is not one is left out. Otherwise one plain reason and exit 1. It never prints a
note's, the ticket's or a receipt's other words, writes nothing and makes no login. The baseline checks the lead's script
adds (acceptance and tests), and which check names it knows, are its own.

### Accepted work and the accountable lead

A lead stays responsible for its tickets when a worker stops, reports success, returns a ticket to Ready or hands a
release on. The claim holder reports the outcome with `report_work` ([work-layer.md](work-layer.md#receipts-and-report_work)):
a `verified` receipt (the ticket's own criterion, its evidence and a readback for each completion check), a `next` team
action with an owner, trigger and check time, or a `check` for a person (shown under Needs you; the authenticated answer
wakes the same lead). After a lead's run ends with a ticket still lacking a usable outcome, it gets one wake
(`missing_outcome`); when its next run ends with the same gap (or at once when its thread is gone from T3 or archived),
one `lead_escalation` goes to its project lead when it reports to an available one, else to the orchestrator. A settled
thread is no such reason: the lead holds the ticket and a message still reaches it, so it is nudged and escalated as any
other ([Leads](#leads), Which leads take work). Neither is sent while a worker of the ticket's lane is working
(its run active, or T3 showed it running in the last five minutes, its thread settled or not). A lead whose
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
  <dashboard id>`, `rhythm starter tower`, `rhythm starter planets` or `rhythm starter projects`, which finds the board dispatch names first ([agent-team.md](agent-team.md),
  Installing them and One Projects dashboard), and a
  page of one's own that reads `work.dispatch` is changed by hand to read the members listed under
  [What the views show](#what-the-views-show).
