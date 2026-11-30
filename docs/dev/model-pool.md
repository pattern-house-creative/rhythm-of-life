# The model pool: which model each thread runs on

Dispatch ([dispatch.md](dispatch.md)) launches leads, names each ticket's worker target in its arrival, and follows the
workers of its lanes (the threads its leads started, [Who is followed](#who-is-followed)) and the orchestrator in T3. Which model each of those threads runs on comes from the **model pool**: the owner's own ordered list of targets,
one list per T3. Work goes to the first target on the list that can run now. When a target runs out of usage, the threads
on it move to the next one and carry on in their own threads; when its usage returns, they move back. A second account of
the same provider can be kept as the **reserve**, touched only when everything else is out. Nothing about which models
or accounts an install has is written in the code: an install without a pool saved runs on one built from what T3 lists.

Code: `engine/src/Core/Connectors/Runtime/ModelPool.cs` (the pool, pins and picking, pure), `ModelStore.cs` (its records),
`ModelMoves.cs` (limits and moves, each minute), migration `105_model_pool.sql`. Every name below is made up.

## The pool

Saved in `dispatch_settings.model_pool`, one per T3 that dispatches (`dispatch configure --connection`); a T3 with no
settings has none.

```json
{
  "targets": [
    {"name": "alpha", "instance": "acct-a", "model": "model-one", "effort": "high"},
    {"name": "beta",  "instance": "acct-b", "model": "model-two", "effort": "high"},
    {"name": "spare", "instance": "acct-c", "model": "model-one", "effort": "high", "reserve": true},
    {"name": "lite",  "instance": "acct-a", "model": "model-three", "pinOnly": true}
  ],
  "orchestrator": "lite"
}
```

| Field | Meaning |
| --- | --- |
| `targets` | 1 to 16 targets, in the order they are tried. |
| `name` | `a-z`, `0-9` and `-`, starting with a letter, at most 40; unique. Also the agent part of a worker's claim label. |
| `instance` | A provider instance as `orchestrator_capabilities` lists it (`providerInstanceId`). |
| `model` | A model id that instance lists. |
| `effort` | Optional. One of the values of the model's effort option; absent, the model runs at its own default. |
| `option` | Optional: the id of the effort option. Absent: the model's option whose id ends in `effort`, as T3 lists it. |
| `reserve` | Used only when every other target the rule allows is out of usage. Every role may use it. |
| `pinOnly` | Used only when a pin names it (the orchestrator's included); never reached by falling down the list. |
| `orchestrator` | The orchestrator's pin: a target or family name with an optional `@effort`. |
| `reserveInstances` | With no targets saved: the instances the built pool keeps for last. |

`dispatch pool set` checks a pool against what T3 lists and saves it. It writes each target's `driver` (T3's
`driverKind`) itself, so a family is known without asking T3. A target T3 does not list now, on an instance T3 lists
as unusable, or on a model it does not list is saved with a warning and skipped until T3 lists it; an effort the model
does not offer, an explicit option missing from its model, a boolean option used for an effort, or an orchestrator pin that names nothing in the pool, refuses the save.

**No pool saved.** The pool is built from T3's listing: one target per instance with no constraint, in T3's order, on
the instance's first listed model, with no effort; its name is the instance id made into a name. `dispatch pool reserve
<instance>..` marks the instances kept for last. The built targets are written back (marked `auto`), so the claim check
below can read them. A pool built this way is nobody's choice, so it moves only a thread that stopped on a usage limit
(to the next target, continued in place, as earlier versions resumed one): the orchestrator is never aligned, no idle
thread leaves a limited target and nothing is moved back. Save a pool to get those.

**Families.** A target's family is the leading lowercase letters and digits of its driver (`fooAgent` is `foo`): two
instances of one driver are one family. The rule is textual and knows no provider.

## Picking

Every launch, move and check calls one rule. A role's work tries the pool in this order:

| Pin | Order |
| --- | --- |
| none | the targets that are neither reserve nor pin-only, then the reserves |
| prefer a target `T` | `T`, then the others, then the reserves |
| prefer a family `F` | `F`'s base targets, the other base targets, `F`'s reserves, the other reserves |
| require a target `T` | `T` alone |
| require a family `F` | `F`'s base targets, then `F`'s reserves |
| a name that is neither | prefer: as no pin, and the reason says so; require: nothing (it waits) |

A pin's `@effort` replaces the effort of the target or family it names; a fallback keeps its own (so a fallback model
that lacks that effort still runs). The first candidate that can run now is picked. One is skipped when
T3 does not list its instance, lists it with a constraint (or, for a worker, as unable to run a delegated task), does
not list its model (after a search by name), does not offer its effort, or when a live usage limit stands on its
instance and model or on the whole instance. When none can run, the work waits, with the time the first allowed target
comes back. When the connection has no capabilities listing, a pick sends no option and uses the model's default.

| Who | Pin |
| --- | --- |
| The orchestrator | the pool's `orchestrator`, a prefer pin |
| A lead | its project's lead pin (`dispatch rules <project> --lead <pin>`) |
| A worker | its ticket's pin tag: the arrival names the target its worker runs on; a require pin is checked at the claim against the target the claim's label names ([dispatch.md](dispatch.md#the-claim-guard)) |
| Continue in T3 (a hand-off session) | none |

No decision names a model: the orchestrator's `appoint` and `split` leads run on what Rhythm picks, and each ticket's
arrival (and the lead's brief) names the worker target Rhythm picks for it now, as the exact `delegate_task` target
(`{providerInstanceId, model, options}`); tickets with the same target share one line. With no target its pin allows
having usage, the arrival waits and says until when. The target is advice the lead follows, not a reservation: a worker
started later on a target that ran out since stops on its first turn and is moved like any other thread. A worker names
its target in its claim label (`T3 dispatch/<grant>/<worker> - <target>`).

## Pins

A ticket carries at most one pin tag: `model:<name>[@effort]` (preferred: it falls down the list and comes back) or
`model-require:<name>[@effort]` (it waits for that target or family). Whoever may edit a ticket may pin it before it is
approved; on approved work only the owner (through the app or the terminal) may change its pin, and an AI client's change
is refused (`pinned`) on every write path. A claim that would put a ticket with a require pin into a lane none of whose
observed threads satisfies it is refused (`pinned`), with the advice to claim on a new branch; a lane outside T3, or one
with no thread observed yet, admits it.

## Limits

When a followed thread's turn fails, Rhythm reads the failed run's terminal items once (their words are never kept):

1. T3's own usage-limit notices: a `system_notice` whose item id names the window and the reset
   (`usage-limit:<turn>:<window>:<reset epoch seconds>`, each part URI-encoded). A run that hit two windows has one notice
   each; the latest reset is the run's, as T3's own resume takes it.
2. T3's error mark: an `error` item titled `Usage limit reached` is a limit; one titled `Provider error` is not, whatever
   words a notice of the run holds (a tool server's "Too Many Requests", a quoted message).
3. With neither, usage-limit words in an error or a notice (an older T3).
4. Any other error: no usage limit (recorded as ignored). No terminal item yet: read again next pass.

The reset is the notice's; else the thread's snooze time (T3 snoozes a limited thread until its reset); else a time the
words name; else a guess of 15 minutes, twice as long after each guess in a row within a day, at most 4 hours. A reset
already past (the engine was down over it) is usage back: no limit is recorded and the thread is continued where it is.

Only T3's Claude adapter writes the notice. A provider that writes none (Codex) has its reset from the thread's snooze,
and T3 snoozes a limited thread only with its **snooze limited threads** setting on: turn it on in T3, or every such
limit is a guess. A target whose last limit was a guess is not proven to have usage when the guess runs out, so no idle
thread is moved back onto it (nor the orchestrator aligned to it) until a run there (a launch, or a stopped thread moved
there) has started since. The limit
is kept for the T3, the instance and the model the run used (`model_limits`); when two models of one instance stop on the
same window with resets within two minutes, the window is the instance's and the whole instance (`*`) is limited. The
owner marks one by hand with `dispatch limit <target> --until <time>` and ends one with `dispatch limit clear <target>`.

A lead launch T3 refuses because its model is out of usage limits that model (a guessed reset) and the next pick passes
over it. When T3 rejects the options of a selected model at launch, Rhythm marks that target in the pool revision that supplied it and records one notice. Every automatic pick skips the target until the pool is saved again. Other targets on the same model stay available. The Models tab and `dispatch status` show which target to fix. Change the effort, remove and re-add the target to use the advertised effort option, or edit its option with `dispatch pool set`.

## Who is followed

Rhythm follows each running lead, the orchestrator, and each **worker**: a dispatch thread (a lead's own, or a subagent a
lead started, [dispatch.md](dispatch.md#the-claim-guard)) of an open lane holding a ticket handed to a lead. A thread is in
a lane's thread list (`work_lanes.threads`, `work_lane_observe`, migration 116) when:

- T3 shows it on the lane's branch (a fresh thread of the lane's project on its T3), or
- Rhythm has found it holding a live dispatched claim on one of the lane's tickets (below), whatever branch its checkout
  is on: a worker may keep its checkout on a branch of its own and claim on the lane's, and one worker may work several
  lanes.

A thread leaves the list once its checkout is on another branch and Rhythm has found no live claim of it on the lane's
tickets, unless a worker's usage-limit move of it is still open (a stopped worker whose claim runs out while it waits is
still moved and continued). So the list says who works the lane now: the lead's own thread, seen on the branch once,
leaves when its checkout moves on, and stays followed as the lead. A claim counts only once its thread is found: a worker
whose checkout leaves the lane's branch before then leaves the lane, and comes back when its claim is found, at the
latest at its next receipt, renewal or release (whose input carries the claim's id). An open lead's own thread is never
followed as a worker, whatever lane its claim puts it in.

**Which thread holds a claim.** An MCP call does not say which T3 thread made it, so Rhythm reads it from T3 after the
call (`Dispatcher.ClaimThreads`, `T3Runtime.ClaimProofs`). Each pass, before the lanes learn their threads, for each live
dispatched claim of the T3 whose thread is not known yet and that is due:

- **Which threads.** The dispatch threads of the ticket's project that T3 shows updated since the claim, at most 8 a
  pass, each once for every claim it may hold: first those not read for claims yet (the approval's own lead and its
  workers first, then threads not yet known to hold a live claim, newest first), then the one read longest ago, so a
  longer list is read in turns. The engine keeps when it last read each thread in memory; a restart starts the turns over.
- **The scan.** Newest first, the tail of the thread's activity in pages of up to 100 items, as many as T3's 30 KB
  answer holds (about 34 at 400 characters an item), each item's text cut to 400 characters (a tool item's text starts
  with its tool name and input), until an item older than the claim, no earlier page, or 3 pages.
- **The calls read whole.** Each call to `claim_work`, `report_work` or `release_work` (known by its own name, whatever
  the client calls its Rhythm connector: `mcp__<connector>__claim_work` from Claude, `<server>.claim_work` from Codex)
  that names the claim or its ticket, or names no ticket in what the scan shows, is read whole by its item id: those
  naming the claim first, then its ticket, then the rest, each newest first, at most 6, until every claim is proved.
- **The proof.** A thread holds the claim when its own completed call succeeded (Rhythm's answer is no error) and either
  its `claim_work` answer names the claim and its ticket (`claimed`) or the call's input carries the claim's id (`named`:
  a renewal, a report, a release). A copy of another thread's call that T3 shows (a fork's inherited items, a child's
  item with its own source thread) and a call still running prove nothing. The thread's id alone is kept
  (`dispatch_claim_threads`), never a word of the activity.
- **Covered, or not.** A pass makes at most 30 such reads. A look covers a claim when every thread that may hold it was
  read back to the claim and every call that may prove it was read; the next look then reads only what is newer
  (`tried_at`). A look that did not cover it (more than 8 threads, the 30 reads spent, a scan stopped by its 3 pages, more
  than 6 calls to read, a read T3 refused) leaves `tried_at` alone, so the next look reads back to the claim again.
- **Pacing.** A claim not found is looked for again after 1, 2, 4 and 8 minutes, then every 15 while it lives, whether
  its looks covered it or not (`tries` counts the looks). Found, a claim costs no read again.

With four workers that each claim one ticket, the pass after the claims reads each of the five dispatch threads once (a
page each) and each worker's own `claim_work` once: about 9 reads, then none. With more than 8 dispatch threads in the
project, each look of an unfound claim reads up to 30 times: right after the claim, then 1, 3, 7, 15 and 30 minutes after
it, and every 15 minutes after that.

## Moves

Each pass while dispatch is **on** (paused, no thread's model is changed), for the threads Rhythm follows
([Who is followed](#who-is-followed)), `model_moves` records each change of model, from, to
and why. With no pool saved, only the first kind below happens:

- **A stop.** A thread whose turn stopped on a usage limit is moved to the first target its role and pin allow that has
  usage (`t3_thread_configure`) and continued in its own thread with one message, recorded before it is sent: a worker is
  told to carry on in the same lane, on its lane's branch when its checkout is on it (else in the same checkout), and to
  recheck its ticket, approval and claim; never a replacement. Its lead is told (a `limited` notice to the lead of each ticket its lane carries). With nothing usable it waits, and Agent Team shows until when.
- **A limit learned elsewhere.** An idle thread on a target another thread found limited is moved before its next turn,
  with no message; not one the owner switched there by hand after the limit was seen.
- **Moving back.** An idle thread off the first target of its order moves up as soon as a better target has usage (a
  thread on the reserve first, at most ten a pass), with no message, read fresh from T3 right before; a run seen then
  cancels the move until the next pass. Work launched on a fallback returns the same way. Back on its first target, the
  moves that took the thread away are marked returned; each keeps the time it was made, on Agent Team's timeline and when
  Rhythm compares a thread's model with the one it last set, so its own move back is never read as a switch by hand.
- **The orchestrator** is pinned to its own target with fallback and return: when the saved pool names an orchestrator
  pin, aligned to it between turns once per pool save; down the list on a stop (the reserve included); back when its pin
  has usage. With no pin it takes the list like any role and is never aligned.
- **Switched by hand.** A switch from Agent Team, `dispatch move <thread> <target>`, or one made in T3 itself stays until
  the thread next runs out: it ends the moves that took the thread off its first target, and nothing moves it back.
- A thread observed at **Full access under a sign-in below it** ([agent-sessions.md](agent-sessions.md#the-sign-ins-level))
  is never moved: T3 would refuse its model and its message. A stop's move waits, looked at again every five minutes and
  counted as no attempt, until a sign-in again at Full access; a move between turns is dropped (superseded) and made
  again by a later pass once it can be.
- A thread that **holds a question** for a person is never moved (T3 ends the question when the provider session is
  released): every move waits until it is answered, and Agent Team's Switch model says "Answer its question first."
- **Background tasks.** A stopped thread with background tasks is not moved to another instance until they finish, for
  the same reason, and Rhythm never stops one itself. A worker's lead is told at once (a `limited` notice on each ticket
  its lanes carry, once a move, told within the same pass even inside the ten minutes between wakes) which tasks hold it,
  as T3 names them: each task's description (its command, if T3 ever gives one), kind and id, e.g. *"DEMO phone
  emulator" (command task-0)*. A task such as an emulator never ends on its own; once the lead stops it, the move goes
  ahead at the next look, a minute later. The move's reason names the tasks too (`dispatch moves`, Agent Team).
- **A newer run.** A run after the one that stopped (T3 woke the thread when a background task ended, or a person
  continued it) is read before the waiting move is set aside. It ended well, or runs on a target with usage: the thread
  was continued already, and the move is superseded. It stopped on a usage limit too: that limit is recorded, the move
  is kept and follows that run (`model_move_rebase`), and the thread is moved and continued as for any stop. It failed
  for another reason, or was stopped (interrupted or cancelled, as a person stops a run): the move is superseded, saying
  which. While it still runs on the model that is out of usage, or its failure is not read yet, the move waits a minute.
- **Still the one to continue.** A stopped worker is moved and continued while its lanes carry an approved, unblocked
  ticket in Ready or Active, or one in Review that it reworks under its own claim: after its closing report a lead asks
  for rework and the worker claims the ticket again, which stays in Review (`DispatchStore.Reworked`: the ticket's claim
  now is a dispatched claim Rhythm found this thread made, or, its thread not read yet, one made before the stop while
  the worker works the ticket's lane). With none of those its work is handed over (a closing report ended its claim, or
  its lead claimed the ticket to verify it): the move is superseded with *Its tickets are no longer approved, open and
  unblocked*, nothing is sent, and the worker is never asked to claim the ticket again. A lead's stop holds while the lead
  is open, the orchestrator's while it is still the orchestrator.

**Beside T3's own wait-and-resume.** T3 continues a limited thread itself only while it is still on the instance of the
failed run and its newest run is still the failed one. A thread Rhythm moves to another instance, or continues at once on
another model, is therefore never continued twice. A thread that waits for its own instance's reset is looked at ten
minutes after the reset and read fresh first: when T3 continued it already, Rhythm leaves it. Rhythm never changes T3's
snooze or auto-resume settings.

A continuation is sent once per attempt under a stable request id. One never seen in the thread within 30 minutes gives
up; a refused one is tried again after a backoff (15 minutes doubling, at most 4 hours), and the fifth gives up: an
event, and for work a `resume` notice its lead is woken with. Waiting for usage is no attempt and never gives up: the work waits.

## What a person sees

Agent Team's **Models** tab shows the pool in its order, each target by its name and T3's names for its account and
model, marked reserve, pin only, out until when (and where the time came from), or not offered by T3 now; and every live
usage limit, with **Clear** and **Mark out until**, and its **Recent moves**, the newest moves in the timeline's words
([agent-team.md](agent-team.md#the-models-tab)). When every target a
role may use is out, it says until when work waits; nothing else alerts you. Its timeline shows each move on its thread,
and a thread that waits for usage is drawn as out of usage with its time. Switch model offers the pool's targets, each
by its label (`alpha · Model One · xhigh`), marked reserve or out until when. Times a person reads are in the install's
time zone, named; command output and JSON keep UTC.

**From a page.** Where the operator turns page settings on for the T3 (`rhythm dispatch configure --page-settings on`),
the Models tab reorders the pool, changes a target's effort or reserve, removes or adds a target and sets the
orchestrator's pin, all sent at once by **Save the pool** as the same JSON `pool set` reads, under the revision the page
read (a pool changed since is refused: "The pool changed since this page read it. Reload, then try again."). With
memory scopes on, only a Family admin may. Marking and clearing a limit needs only Allow edits. Each save is a
`configured` event with `by: page`.

## The operator's commands

```
./rhythm dispatch pool                       # the pool in force, each target's family, whether T3 lists it, its limit
./rhythm dispatch pool auto                  # the pool built from what T3 lists, as JSON ready to edit
./rhythm dispatch pool set < pool.json
./rhythm dispatch pool reserve <instance>..
./rhythm dispatch pool orchestrator <pin>|none
./rhythm dispatch rules <project> --lead <pin>|none
./rhythm dispatch limits
./rhythm dispatch limit <target>|<instance>:<model> --until <time with offset>
./rhythm dispatch limit clear <target>|<instance>:<model>
./rhythm dispatch moves [--all]
./rhythm dispatch move <thread> <target>
```

The terminal does not reach T3 itself: what T3 lists is read from the engine, which keeps T3's latest
`orchestrator_capabilities` answer for each T3 that dispatches (`dispatch_settings.model_offer`, refreshed as it observes
T3). `pool` and `pool set` say when it was read. `dispatch move` is recorded and made by the engine between turns. Each
command takes `--connection <id>` when more than one T3 dispatches.
