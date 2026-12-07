# Account pools and model selection

## The pool

Each T3 connection has named account pools and one designated Default pool. A pool member is an exact T3 provider instance with a usual model, optional effort and reserve flag. Order accounts within each tier. Reserve accounts become eligible when the ordinary accounts cannot take the work. A newly connected or similarly named account becomes eligible only after the operator selects it. A fresh connection starts with an empty Default pool.

The Models tab manages pools and the Orchestrator row. Projects and Agent Team expose independent Lead and Workers rows for each project. A row can use Default, another named pool or a single account. Account and model names come from the connected T3 catalog. Search Models for an offered model omitted from the initial list. A disconnected account stays selected and its work waits or falls back within the same row.

This example uses fictional IDs. Use the values listed on your own connection.

```json
{
  "defaultPool": "Default",
  "pools": {
    "Default": [{"instance": "a1", "model": "m1"}, {"instance": "a2", "model": "m2", "reserve": true}],
    "Reviews": [{"instance": "a3", "model": "m3"}]
  },
  "orchestrator": {"source": "default", "mode": "auto"}
}
```

## Picking

| Mode | What happens |
| --- | --- |
| Fixed | The specified model and optional explicit effort must be available on an allowed account. Otherwise the work waits. |
| Prefer | The specified model takes priority within its account tier. Another eligible target can take work while it is unavailable. The preferred model becomes eligible for return when capacity recovers. |
| Auto | The orchestrator can choose a lead model and the project lead can choose a worker model from the role's accounts. The usual model on the first eligible account provides a deterministic starting choice. |

A Fixed or Prefer row with no effort set for its selected model uses the pool member’s configured effort, if present, or the provider default. Auto choices carry a reason and use `xhigh` where offered unless the chooser specifies another supported effort. The resolved selection records the account, model, effort and reason. Before there is an orchestrator thread, `rhythm dispatch routing orchestrator` resolves its deterministic startup target using the configured accounts and current limits.

A chooser passes `selection` with `instance`, `model`, optional `effort` and a one-line `reason` on `dispatch_handoff` ops `appoint` or `split` for a lead, or `select` for an unclaimed worker ticket. For a worker, include project, lead, grant and the ticket ID in `tickets`. The response includes the T3 delegate target and its claim-label name. The lead assigns the actual thread with `assign`. A ticket pin can narrow the row. An incompatible pin or an empty account source gives a wait with the reason. Grill and goal-checker launches use their project's Lead row and retain their own launch permissions.

Migration 141 reads each connection's stored targets, order, reserve flags, orchestrator pin and project pins. It keeps former target names for claims and ticket pins. An exact required target becomes a Fixed row on its account. A family or ambiguous preference keeps its historical eligible targets until the operator replaces it. A previously auto-built pool retains its saved membership and move-on-stop behavior. The operator can import an initial legacy target list with `dispatch pool set`. After editing a role policy use the routing commands to change it.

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

On each active dispatch pass, a completed T3 turn can end an automatic limit early. Its request must
postdate the observation and its provider instance and executed model must match. A completed turn
on any model of that instance also disproves an automatic instance-wide limit. This includes turns
the owner started in a mapped project. The dispatcher rechecks work waiting on a usage reset in
the same pass. An owner-set limit stays until its stated time or the owner clears it.

When a lead needs to launch or a stopped thread has work to continue and all its eligible targets
are unavailable, it may try a target with a T3 snooze, guessed or carried-over reset after six hours.
The same interval applies after each try or fresh limit observation. The reservation lives in the
database and covers matching model and instance-wide limits across threads and engine restarts.
Other work still sees the limit until a turn succeeds or the reset arrives. A further usage refusal
records the limit again. Provider-reported reset times and owner marks are excluded from early tries.
The Models tab, `dispatch pool` and `dispatch limits` show when Rhythm observed a live limit.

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
and why. An upgraded auto-built pool keeps its earlier move-on-stop behavior.

- **A stop.** A thread whose turn stopped on a usage limit is moved to the first target its role and pin allow that has
  usage (`t3_thread_configure`) and continued in its own thread with one message, recorded before it is sent: a worker is
  told to carry on in the same lane, on its lane's branch when its checkout is on it (else in the same checkout), and to
  recheck its ticket, approval and claim; never a replacement. Its lead is told (a `limited` notice to the lead of each ticket its lane carries). With nothing usable it waits, and Agent Team shows until when.
- **The role's row when it is sent.** A stop's continuation keeps to the thread's role row (Lead, Workers, the
  orchestrator's) as saved when it is picked and when it is sent, not as the pass read it when it began: the row is read
  again right before the pick, and setting the model and sending the message each check it once more. A row saved after
  the pick (or a limit learned meanwhile) that no longer allows the picked target sets that pick aside: nothing is sent,
  no attempt is counted, and the next pass picks again under the saved row. A lead whose row allows only an account that
  is out waits for it, though the wider pool holds another, and is continued there once usage is back ("usage is back
  on …", also when it was set elsewhere meanwhile). A row saved once the message has gone (the continued turn already
  runs on the account it was sent to) leaves that turn where it runs: Rhythm never stops a turn. Between turns the thread
  is aligned to the saved row, waiting for usage there when its accounts are out, and its wakes wait until it runs there.
  A role that allows more (a worker or a lead on a pool's Auto) falls back to the next account as before.
- **A limit learned elsewhere.** An idle thread on a target another thread found limited is moved before its next turn,
  with no message; not one the owner switched there by hand after the limit was seen.
- **Moving back.** An idle thread off the first target of its order moves up as soon as a better target has usage (a
  thread on the reserve first, at most ten a pass), with no message, read fresh from T3 right before; a run seen then
  cancels the move until the next pass. Work launched on a fallback returns the same way. Back on its first target, the
  moves that took the thread away are marked returned; each keeps the time it was made, on Agent Team's timeline and when
  Rhythm compares a thread's model with the one it last set, so its own move back is never read as a switch by hand.
- **No role row, no move between turns.** With account routing saved, a followed worker none of its role's rows matches
  (none of its tickets is in Ready, Active or Review under an open lead: its ticket is Done while its lead's assignment,
  `dispatch_bound_work`, still follows it, say) is not moved between turns. A limit learned elsewhere, moving back and
  alignment would otherwise pick from every account of the pool, which its project's Workers row rules out
  (`ModelStore.ForThread` gives such a thread the whole pool and no role). A move between turns already queued for it is
  superseded, saying so. Its own stop is still read and its limit recorded; its continuation is set aside before any
  pick (*Still the one to continue*, below). A new ticket gives it its row again, and its moves follow that row. Leads
  and the orchestrator are followed by the rows that give them their role, so this is only ever a worker.
- **The orchestrator** follows its own global row. Its startup target can be resolved before its session exists. Once running, the same account and model limits apply to its wakes, stops and returns.
- **A worker's first observed target.** Rhythm keeps the first complete account and model it observes across restarts.
  A worker first seen on a fallback gets a launch record and returns when a better target is available. A worker first
  seen on its preferred target and later switched in T3 gets an `outside` record even when Rhythm has never moved it.
- **Switched by hand.** A hand switch within the allowed accounts and model policy holds until the next usage stop. The operator can select a target whose usage is already exhausted. A wake or new turn there waits for capacity. A switch outside that policy schedules alignment on the same thread. A subsequent policy edit also applies to running leads and workers, including a thread previously switched by hand. The move waits for the current turn, questions and background tasks. Agent Team shows the pending reason and the completed move. A worker carrying several tickets must satisfy their combined restrictions.
- A thread observed at **Full access under a sign-in below it** ([agent-sessions.md](agent-sessions.md#the-sign-ins-level))
  is never moved: T3 would refuse its model and its message. A stop's move waits, looked at again every five minutes and
  counted as no attempt, until a sign-in again at Full access; a move between turns is dropped (superseded) and made
  again by a later pass once it can be, except a move to a required target, which waits and says why.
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
./rhythm dispatch routing catalog [model-name]
./rhythm dispatch routing                    # global account pools and orchestrator policy
./rhythm dispatch routing set < routing.json
./rhythm dispatch routing orchestrator       # startup target and reason, or why it waits
./rhythm dispatch routing orchestrator set < role.json
./rhythm dispatch routing <project> lead
./rhythm dispatch routing <project> worker set < role.json
./rhythm dispatch pool set < pool.json       # initial legacy target import
./rhythm dispatch limits
./rhythm dispatch limit <target>|<instance>:<model> --until <time with offset>
./rhythm dispatch limit clear <target>|<instance>:<model>
./rhythm dispatch moves [--all]
./rhythm dispatch move <thread> <target>
```

A catalog search asks the connected T3 for additional models. Other terminal reads use the engine's latest
`orchestrator_capabilities` answer for each T3 that dispatches (`dispatch_settings.model_offer`, refreshed as it observes
T3). `pool` and `pool set` say when it was read. `dispatch move` is recorded and made by the engine between turns. Each
command takes `--connection <id>` when more than one T3 dispatches.
