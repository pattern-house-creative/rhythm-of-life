# Agent sessions: T3 Code on Agent Team

How Rhythm shows the sessions of a T3 Code environment on Agent Team, and how a person steers, interrupts or launches
one from there. Rhythm talks to the environment directly, over T3's own MCP server and sign-in for outside clients,
through no provider or proxy of its own. The code is `engine/src/Core/Connectors/Runtime/`; the tables are migration 092.
How connections in general are stored and checked is in [connectors.md](connectors.md).

## What a person does

1. **Connect.** In **Settings → Connections**, under **Agent runtimes**, *Connect a T3 environment* takes a
   name, whose it is and the environment's address: its `https` address from T3's **Settings → Environments → Copy MCP
   URL** (a T3 Connect address, or Tailscale HTTPS), or `http://localhost` on the machine that runs it. Rhythm never
   signs in over plain `http` to another machine, and never falls back to another transport or a desktop credential.
2. **Approve in T3.** Choose *Open T3’s approval page*. Connections shows four steps, in the order T3's page asks
   (checked on T3 0.1.13's own page, and its code for the parts a browser can't reach):
   - **The page.** T3 opens its approval page for the environment, which asks for a **Sign-in code**. When Rhythm's
     address is the environment's T3 Connect address, T3 sends the browser to T3 Connect's own approval page instead:
     sign in with the account the environment is linked to, then choose the level and approve, with no code (its
     *Use a sign-in code instead* leads to the environment's page).
   - **The code.** The line under **Sign-in code** says where to get one, and is the source of truth when T3 changes.
     On T3 0.1.13 it reads "Get one from Use T3 Code in another app (MCP), Settings → Sharing & access, or
     `t3 auth pairing create` on this machine." Not every place gives a code: where T3 Connect approves agents,
     *Use T3 Code in another app (MCP)* shows only its URL, so Connections says to use another place when one shows
     none. `t3 auth pairing create` needs T3's `t3` command on the machine running T3 (the desktop app installs
     it); on Windows it runs in PowerShell or cmd, not Git Bash, whose PATH lacks it. Connections suggests
     `--label Rhythm --ttl 10m`; the code is the value after `Token:` (`credential` with `--json`). T3 approves without
     a code only in a browser already signed in to that environment (T3 served to a browser); its desktop app gives a
     browser no such session, so Connections doesn't offer that.
   - **The level.** Under **What it may do**, **Full access** for everything Rhythm does: dispatch, Grill it,
     hand-offs, model moves, and messaging, stopping or answering its sessions; **Read only** only to watch.
     **Supervised**, **Auto-accept edits** and **Auto** steer only sessions running at or below that level, and
     Rhythm's own sessions run at Full access ([The sign-in's level](#the-sign-ins-level)). A code made for one level
     (`FULL-…`, as *Use T3 Code in another app (MCP)* gives one) sets it, and the page shows it as **Access**.
   - **Approve.** Check **Access goes to**, then **Approve** (its button names the level).

   On an HTTPS app or HTTP loopback with tab storage available, T3 returns to **Settings → Connections** in the
   same tab. Rhythm finishes once. An older engine or a private HTTP app uses the manual alternative. Follow the
   approval link and paste the full localhost address into the original tab. **Deny** ends an attempt. After an
   expired attempt or an engine restart, start again. The engine keeps the pending attempt for ten minutes.
3. **Map projects.** *T3 projects* lists the environment's projects live. Map each one whose sessions should show to a
   collection, chosen from the household's collections this login reads (or *Not mapped*), so a typo can't name one
   that doesn't exist. Only a mapped project's sessions are listed, kept, shown or controlled; unmapping one removes
   its sessions at once.
4. **Turn it on** (*observe*: sessions are read each minute, and every 15 seconds while someone watches Agent Team) and, with a sign-in that may act, **allow actions**
   (*operate*).
5. **Agent Team** shows the sessions on its live map and agent pages ([agent-team.md](agent-team.md)). Its controls work
   once someone turns on **Allow edits** for the dashboard.

A sign-in lasts 30 days, as T3 sets it; *Sign in again* on the connection replaces the token for the same environment
(another environment is refused) and moves the connection's **sign-in serial** on. Revoking Rhythm in T3's **Settings →
Sharing & access** cuts it off at once; Connections then reads *Not authorized*. Disconnecting ends the token at T3 too
and forgets what Rhythm observed of that environment.

## What is stored

| Thing | Where | What |
|---|---|---|
| the connection | `connector_connections`, origin `runtime`, connector `t3` | account = T3's environment id; `settings`: address, T3 app address for links, server name and version, the tools the server lists that Rhythm uses, the access granted (`operate` or `read-only`) and the sign-in's `level` (`read-only`, `below-full` or `full`), sign-in serial, sign-in and expiry times, T3's revocation endpoint, and `projects` (T3 project id → collection); `projects` (column): the collections mapped |
| a replaced sign-in | connection settings | After binding the replacement, Rhythm submits the old token to its original revocation endpoint. Connections keeps a warning if revocation could not be confirmed. The new sign-in remains usable. |
| the token | `connections/<id>.credential` in the engine's data folder, mode 0600 | as for an installed provider's key: never in a reply, a log or a backup |
| a session | `agent_threads` | one row per thread of a mapped project: thread id, T3 project, collection, T3's title (at most 120 characters), parent thread and relationship, who and what created it, status, provider, model, runtime mode, branch, latest and active run ids, archived, T3's created and updated times, and when Rhythm first saw it, last observed it and saw it gone |
| a turn | `agent_turns` | one row per turn (T3's run), apart from its thread: ordinal, status, provider, the model it asked for and the one T3 says executed it, requested, started and completed times |
| an action | `agent_actions` | request id, verb, target (thread, or T3 project for a launch), run, work item, the sign-in serial it was sent under, who asked through which dashboard version, a SHA-256 of the payload and of the message alone (never the message), state, T3's receipt (ids, statuses), code, reason and times |

No prompt, message or transcript is stored or logged. A message's words travel once to T3; to recognise it later in
the session (after a lost answer) Rhythm reads the session's recent items, hashes each item's words in memory and keeps
none of them. T3's title is the one piece of a session's words kept: T3 makes it from the first line of the first
message when nobody names the session, so it is shortened to 120 characters and shown, never searched or indexed.

## The sign-in's level

T3's approval page offers five levels (T3 0.1.13, `AuthMcpClientAccess`): **Read only**, **Supervised**
(`approval-required`), **Auto-accept edits**, **Auto** and **Full access**. T3 refuses, with `runtime_mode_escalation_denied`,
a launch that asks for a mode above the sign-in's level ("Child runtime mode full-access is broader than parent mode
approval-required.", `resolveRuntimeMode`), and a message, interrupt, model or answer to a session that runs above it
("Thread … runs in full-access/default, above this caller's … limit.", `assertTargetWithinLimits`). It does not lower a
launch to the level: one that names no mode runs at the level. Everything Rhythm starts on its own asks for Full access
(a dispatch lead unless its project's rule says less, `dispatch rules --mode`; Grill it at its leads' mode; a hand-off
session), so only a Full access sign-in can do it all.

- **Recorded on signing in**, from the scope of T3's token answer (`T3SignIn.Level`; T3's `mcpClientScopes`): Read only
  is `orchestration:read`; Full access is `orchestration:read orchestration:operate settings:write source-control:write`;
  Supervised, Auto-accept edits and Auto all answer `orchestration:read orchestration:operate`. So Rhythm tells three
  levels apart, `read-only`, `full` and `below-full`, and keeps it in the connection's settings (`level`) beside its
  access. The exact level is in the token's signed claims and in `orchestrator_capabilities`' `runtimeMode` (T3's
  `clientModeCeiling`); Rhythm reads neither (decided). A sign-in made before the level was recorded shows it as not
  known until it signs in again, and nothing is held for it.
- **Connections shows it**: `Sign-in level: Full access.`, `Sign-in level: Read only.`, or `Sign-in level: below Full
  access. Dispatch, Grill it and hand-offs need Full access. Sign in again and choose Full access.` (`not known until it
  signs in again` for an older sign-in). The connection's `runtime.level` carries it.
- **Below Full access, a launch that asks for Full access is not sent** (`T3Runtime.HeldLaunch`), and Rhythm says why
  once, in its own words: `Needs a Full access sign-in: this launch asks for Full access, and Rhythm's T3 sign-in is below
  it. Sign in again in Settings → Connections and choose Full access.` A dispatch lead waits, launching, with that reason
  (its tickets' `work.dispatch`: state `launching`, next `lead` as for any lead not started, and that reason; one
  `waiting` line in `dispatch status`), and a sign-in again at Full access launches it on the next pass
  ([dispatch.md](dispatch.md#runtime-mode)). Grill it's card and Agent Team's Continue in T3 say it instead of offering
  the button, and their writes are refused in it. Nothing is retried.
  A launch at a lower mode a project's rule sets is still sent, since Rhythm can't know whether the sign-in covers it,
  and so is a launch from Agent Team, which names no mode.
- **Below Full access, a session observed at Full access offers no Message, Interrupt, Switch model or answer**, with
  `Needs a Full access sign-in: this session runs at Full access, above Rhythm's T3 sign-in. Sign in again in Settings →
  Connections and choose Full access.` (the controls' reason and the questions' `reason`; the writes are refused in it).
  A session at a lower mode keeps them.
- **T3's refusal in Rhythm's words**: when T3 refuses a launch or a session's control for its mode anyway (a sign-in not
  known, or a lower rule's mode above the level), the action's reason names the level it needs in T3's words, as `T3
  refused it: this session runs at Full access, above Rhythm's T3 sign-in. It needs a Full access sign-in: sign in again
  in Settings → Connections and choose Full access.` (`T3Client.ModeWords`), never `T3 refused it (<code>)`. The refusal
  of a model option that sets the agent's own mode keeps its own handling ([model-pool.md](model-pool.md)).
- **The limitation**: the three middle levels look the same to Rhythm, so a sign-in at Auto is "below Full access" like
  one at Supervised. T3's source for it: `mcpClientScopes` (`packages/contracts/src/auth.ts`), the same in 0.1.11 and
  0.1.13. Only a session at Full access is known to be above a sign-in below it; a control on a session at a middle mode
  is offered, and T3 answers for it.

## Observing

Each minute (`ConnectorJobs` → `T3Runtime.ObserveAll`), for each T3 connection that is on: `t3_thread_list` with
`allProjects` and `includeSubagents`, in pages of 50 up to 500 sessions (scoped cursor polling); a thread of a project
that is not mapped is dropped before anything is kept; then `t3_thread_read` (one item of one character, five runs;
for a thread that runs a turn, the newest 8 items of its activity view instead, each of one character, where a key card
shows: [agent-team.md](agent-team.md#key-cards-in-a-thread)), at most 25 a pass, for each thread's runs, branch, active
run and the count of requests T3 holds for a person, which a list item does not carry. First the threads whose listing moved since the last pass (new, or its update time or status
changed), so a session that just started or stopped is read at the next pass however many others wait; then those that
are running, that were updated in the last 10 minutes, or that hold requests for a person (each group newest first);
then, newest first, each thread this engine has not read since it started, unless it is archived, or stopped and last
updated more than three days ago. So after a start every recent thread is read once within a few passes: on an install
with 300 threads of which 100 are recent, about four or five minutes, at most 25 small reads a minute, and a thread
stopped longer ago is not read for it.

**While someone watches Agent Team** the engine observes more often. A read in full of a `team` or `sessions` feed (the
app reads an open Agent Team every 15 seconds; a launcher card's preview read does not count) sets a time kept in the
engine's memory only (`T3Runtime.Watching`). While that time is under 90 seconds old, the connector loop makes a quick
pass 15, 30 and 45 seconds after each minute's work: `ObserveAll` quick, then `Reconcile`. A quick pass lists the
threads as above and reads only those whose listing moved, that hold requests or a key card, that stopped in the last 10
minutes (a question can arrive as a turn ends without moving its thread's update time), or that run and went quiet with
something new since their last read (T3's `itemCount` the same as at the listing before, and not the count at that read:
an agent waiting on a key card adds no item); it leaves the project list, the model pool and the other running threads
whose listing did not move to the minute's pass. Listings of other connectors, read-backs,
dispatch and health stay once a minute: dispatch never runs faster. Every observation runs in the one loop, so no two
overlap; a beat the last pass ran past is skipped, as is one where that pass's length says the next would run into the
minute's work, so a slow T3 skips beats rather than holding the minute up. With nobody watching, nothing changes: one
pass a minute. Why only while watched: T3 runs on the owner's own computer, and a quick pass every 15 seconds is only
worth its calls while a person is looking. On a busy team of 40 sessions (21 running, 7 waiting, 5 of those asking, 12
stopped, 3 of them in the last 10 minutes) a quick pass that finds nothing new makes 16 requests to T3 (its session's
two, the listing, 8 reads, 5 question lists), so watching adds about 48 a minute to the minute pass's 34 (its session's
two, the project list, the listing, the 25 reads of its bound, 5 question lists). Each session that started, stopped or
asked adds one read to the next pass, up to the same bound of 25, and each open action Reconcile reads back one more. A whole
listing marks the threads it no longer names as gone. The connection's data age is the last
whole observation; a failed one leaves the last sessions as they were and the feed says the view is stale. T3's MCP
event stream is not used: polling covers every gap.

## The sessions feed

A dashboard declares `{name, kind: "sessions"}` (no star, no other member). For its reader it holds:

- `connections`: each T3 connection the reader reads, with its environment, mode, access, health, `observedAt`,
  `failure` and `stale` (no whole observation in five minutes, or the last one failed), and its **capability matrix**:
  `observe`, `steer`, `interrupt`, `launch`, `resume`, `model`, `answer`, `archive`, `fresh`, each `{supported, reason}`. A control is unsupported when
  the server does not list its tool (`t3_thread_send`, `t3_thread_interrupt`, `t3_thread_launch`, `t3_thread_organize` for
  `archive`, `t3_thread_send` for `fresh`; the reason names the
  T3 version and says a release that lists it is needed), when the sign-in is read only ("Rhythm's T3 sign-in is read
  only. Sign in again and choose Full access to allow it."), or while actions are off.
  `resume` is always unsupported: T3 has no resume operation for a stopped run, so a message starts a new turn instead.
- `sessions`: each observed session, newest first, at most 300: connection, thread, title, project `{id, collection}`,
  status, provider, `model` (asked for), `observedModel` (what T3 says ran the latest run), `effort` (always null:
  T3's MCP server does not report it, so a page shows it as unknown), runtime mode, branch, created, updated, ended,
  first seen, observed and gone times, `runStartedAt` (when the turn running now started: T3's run's `startedAt`, else when
  it was asked for; null between turns: a page times a working session by it, never by `createdAt`, the thread's age),
  `limit` (its last run failed because its account or model is out of usage: `{until, untilText, from}`, until when in
  the install's time zone where Rhythm knows it, else null; null for any other failure and while it runs; below), `parent` and `relationship` (T3's own evidence of a lead and its worker),
  `children`, its newest runs, `link` (the session in T3's web app), `work` (the tickets it works on, each with its state
  and live claim, its `source` and `evidence`: first the tickets of the open lanes it works in, `lane`, "Works on branch
  <branch>"; then the ticket of the confirmed launch that started it, `launch`, "Launched from Agent Team, request
  <id>"; then the tickets of the live claims whose label names it, `claim`, "Claimed as <label>"), `unlinked` (true when
  it works on none), `controls` and its newest `actions`.
- `launches`: launches whose outcome is open or whose session is not observed yet.
- `models`: what Switch model offers: every target of the model pool T3 lists now, in the pool's order
  (`{target, label, model, modelId, provider, effort, reserve, limitedUntil}`; [model-pool.md](model-pool.md)).
  `label` is `<target> · <T3's model label> · <effort>`, so a main and a reserve account on one model read apart;
  `model` is T3's label for the model (its id when T3 gives none) and `modelId` the id.
- On each session, what it waits on, kept in memory only: `pendingRequests` (requests T3 holds for a person: an agent's
  questions and permission approvals alike), from the newest read of the thread (null until this engine has read it
  since it started), and `backgroundTasks` and `blockedOnThreadWait` (a thread it waits on), from T3's last listing. The questions themselves are listed apart,
  in Agent Team's team feed ([agent-team.md](agent-team.md#questions-in-a-thread)), and answered there with the team
  write `answer`: an action recorded here like the others (verb `answer`, the T3 request id it answers as `question`),
  sent once with `t3_pending_request` and never sent again. Each connection's capability `answer` says whether it can be
  answered: the server lists `t3_pending_request`, the sign-in allows actions and the connection's actions are on.

A session works on a ticket only by evidence: a lane that took its thread in (T3 shows the thread on the lane's branch),
a launch Rhythm sent for that ticket and T3 confirmed, or a live claim whose label `<session title> - <agent>` names it:
its session part is the session's title, no other live session of the T3s the reader reads has that title, and its agent
part says no other agent than the session runs ([agent-team.md](agent-team.md#a-claim-of-a-session-in-t3)). A title
alone or a shared run never counts; two sessions with one title stay two, and a claim naming that title is neither's.
None of it gives execution authority or changes a ticket, an approval or a claim, and a claim's ticket stops none of the
session's own controls.

**A usage limit, not stuck.** A session's `limit` is Rhythm's own reading of why its last run failed, from T3's terminal
items for that run (`T3Runtime.RunFailure`, [model-pool.md](model-pool.md#limits): T3's usage-limit notice, its "Usage limit
reached" error mark, else usage words; "Provider error" is no limit): for a thread dispatch follows, the stop the model
pool recorded (`model_moves`, why `limit`, on that run; `ignored` when it was no limit); for any other session, the same
reading, made once a failed run by the minute's observation (at most 4 a pass, newest first, runs of the last three days,
taken from the pass's own 25 reads after the threads whose listing moved; a reading that finds no terminal item is read
again after 1, then 2 minutes, then counts as no limit) and kept in memory only, never stored (a restart reads each
again). So a failure costs one of the pass's reads, and a pass asks T3 no more than before; a quick pass makes none. When usage is back: the stop's own time (the move's
wait, the notice's reset, a time its words name), else the model pool's live limit on the account and model the run used
(the whole account's too), else T3's snooze of the thread. A reset already past gives no time. Words on a page are never
read for it.

`rhythm.openLink(url)` in a dashboard page opens a session's `link` in a new tab; the app opens only a link the
dashboard's own sessions feed gave it (resolved by the engine through the connection's mappings), and only `https`.

**In the Android launcher** the reader opens no new tab, so the link becomes the reader's own navigation, which the
launcher hands to Android (the T3 app when it takes that address, else a browser) only when the household vouches for it:
at the tap it reads Connections (`GET /api/connections`) and takes each T3 connection's `runtime.linkPrefix`
(`T3Runtime.LinkPrefix`: T3's web app address, `/threads/`, the environment and a slash, the start of every `link`
`DeepLink` builds), and the link must be one of those and one thread after it, with the same host and port and no user
name, query or fragment. The Google-file rule's guards hold too: the reader's own page, shown, its main frame, a tap, a
GET, no redirect, `https`. The page's word never counts. Any other link a tap asks for is refused with a short notice
under the page, and the dashboard stays as it was ([the launcher's README](../../apps/android-launcher/README.md#how-it-is-kept-safe)).

## Controls

A dashboard declares one write per verb: `{name, kind: "session", verb}`. Each control is eligible only when the
connection allows it (capability matrix), the connection is healthy and its observation fresh, the session is still
listed, not archived, not known to run above the sign-in's level (a session at Full access under a sign-in below it:
[The sign-in's level](#the-sign-ins-level)), and has **one action owner**: no live claim holds a ticket that dispatch or a launch gave it (that
claim's holder owns it: the tickets of a lane dispatch works on its thread, and the ticket of its launch), and no earlier
action on it is still open. A dispatched worker's own claim on its own ticket names no other owner, and a lane no
dispatch works (a session a person started that claims its own ticket on its own branch) stops none of its controls,
though its tickets show in `work`. The feed shows each control's reason when not.

| Verb | Change | T3 tool | Confirmed when |
|---|---|---|---|
| `steer` | `{connection, thread, message, request}` | `t3_thread_send`, mode `auto`: steers a running turn, starts a new turn on a stopped session, or queues | the message shows in the session; a queued one only once its turn starts. The readback keeps the runs and the thread's state it shows, so Interrupt reaches a run the message started at once |
| `interrupt` | `{connection, thread, run?, request}` | `t3_thread_interrupt` (a top-level session; a delegated one is stopped through its parent) | the run shows interrupted or cancelled, read again right after sending, a second apart a few times, so it confirms within seconds (the stopped run and thread state kept from that read); one that ended first is refused (`run_ended`), nothing running is refused (`no_active_run`). `run` is the turn in progress, never a follow-up queued behind it: T3 lists a queued run as the session's latest and cancels a queued run that is named, leaving the turn running, so the control names the run that is executing, a write that names a queued run is refused, and with no run named T3 interrupts the turn in progress |
| `launch` | `{connection, project, title, message, work?, request}` | `t3_thread_launch` in the mapped project, with the project's own model and modes | the session exists in that project; with a ticket, it then works on it (`work`, source `launch`) |
| `model` | `{connection, thread, target, request}` | `t3_thread_configure` with the pool target's model selection, at its own effort (refused while the session holds a question) | T3's answer: the next turn runs on it, in the same thread; a lost answer ends failed |
| `release` | `{connection, request}` | none | a launch whose outcome stays unknown is recorded failed (`released`), by the person who released it |
| `resume` | `{connection, thread, request}` | none | always refused with the capability matrix's reason |
| `archive` | `{connection, thread, request, ends?}`, its Undo `{connection, thread, request, undo: true}`, or every finished one `{connection, threads, request}` | `t3_thread_organize` `archive` (or `unarchive`), with the thread and the action only; a running turn first `t3_thread_interrupt` | T3's answer (it archives as it answers); a lost one read back with `t3_thread_read` (`archived`), never sent again. The [person's archive and Undo](agent-team.md#archive-and-start-fresh) can also end the work selected by the person. The [opt-in dispatch pass](dispatch.md#proactive-supervision) can archive a settled managed session after its work ends. |
| `fresh` | `{connection, thread, request}` | `t3_thread_send`, mode `auto`, `freshContext: true`, the thread's own brief as its message | the message shows in the session, as for `steer`. Only the app's login, only the orchestrator or an open lead, only between turns ([agent-team.md](agent-team.md#archive-and-start-fresh)) |

`request` is a UUID the page makes once per action and keeps while the outcome is open: the same request id and
payload again is the same logical action and is answered from the record without sending anything; the same id with
another payload is refused. The answer is `{ok: true, action: {state, code, reason}}`, the state one of `requested`,
`queued`, `confirmed`, `refused`, `failed` or `unknown`. A session action has no Undo of the app's own: an archive's Undo is a
write of its own (`archive` with `undo: true`, which unarchives the thread), and no other has a genuine inverse.
Only the dashboard's newest version may ask; an older page is told to reload.

### Lost answers, retries and the sign-in

Every action is recorded (`agent_actions`, state `requested`) **before** it is sent, under its request id, which T3
receives as `clientRequestId`. T3 deduplicates a `clientRequestId` only within the sign-in that sent it: its command
ids are scoped by the MCP client session its token belongs to. So:

- An answer lost to a dropped connection, a timeout or an answer Rhythm cannot read leaves the action `unknown`. It is
  **never sent again on its own**. Each minute (and every 15 seconds while someone watches Agent Team)
  `T3Runtime.Reconcile` reads the session back and settles it when the session shows the outcome: the message by the
  id T3 answered or, after a lost answer, by its fingerprint; the interrupted run; the launched session.
- An engine that stopped mid-call leaves it `requested` with no answer: after two minutes it is `unknown`, and is
  reconciled the same way.
- A person may retry an `unknown` action (the page sends the same request id with `retry: true`) only while the
  connection's sign-in serial is the one it was sent under: T3 then answers the first outcome and applies nothing
  twice. After a sign-in again the retry is refused, since T3 could not match it, and the outcome stays unknown until
  observation settles it.
- A launch for a ticket holds a **reservation**: while it is open, another launch for that ticket is refused, so the
  original worker is never started twice. A lost launch answer is retried from the page under the same sign-in (T3 then
  answers with the session it started) or released; one that cannot be matched any more (Rhythm signed in again since)
  stays unknown until a person releases it, then starts it again.

## Verifying it live

The release check exercises, on a disposable mapped project and disposable sessions: a manual session and a lead with
its worker visible with their tickets; steer and interrupt on a session that works on no ticket with their receipts read
back, and no ticket, approval or claim changed; an unmapped project absent from reads and controls; a stale feed beside usable
Activity; a dashboard of an older version, a read-only sign-in, a wrong target, a revoked sign-in and resume each
refused with its reason; a dropped answer and a restart settling as one action; and a launch whose answer is lost
across a sign-in again never started twice. The engine's tests do the same against an in-process fake environment
(`engine/tests/Knowledge.Tests/AgentSessionTests.cs`, `T3Fakes.cs`), which refuses as T3 0.1.13 does at each level
(`SignInLevelTests.cs`: the token's scope, a launch above the level, a session above it, the holds and their reasons).
Live, Connections shows the household's sign-in level once it signs in again (`Sign-in level: Full access.`), and
dispatch still launches.

## What it does not do yet

- T3's MCP event stream (`io.modelcontextprotocol/events`) is not used; sessions refresh each minute, and every 15
  seconds while someone watches Agent Team. A live push from the engine to the page is for later.
- T3 does not report a session's reasoning effort over MCP, so it shows as unknown.
- The exact level of a sign-in below Full access is not known ([The sign-in's level](#the-sign-ins-level)). T3 0.1.13's
  `orchestrator_capabilities` answers an outside client's ceiling as its `runtimeMode` (`clientModeCeiling`); Rhythm
  does not read it for the level.
- An administrator's ceiling is not seen: T3's managed policy (`maxRuntimeMode`) can hold a Full access sign-in below Full
  access without changing its scope. Rhythm then records `full` and sends a Full access launch, T3 refuses it ("…
  broader than parent mode auto."), and Rhythm's words ask for a Full access sign-in the person already chose.
- There is no resume: T3 lists no operation for it. A message to a stopped session starts a new turn.
- Connections shows each project’s default-model launch availability. Rhythm reads the project again before a default-model launch. Explicit model selections used by dispatch can launch without a project default. A dashboard launch uses the T3 project's own default model, modes and checkout (its root, not a new worktree); Projects' Grill it launches the same way, recorded as a person's launch for its ticket, but on the model a lead of the ticket's project would get and at its leads' permission mode ([agent-team.md](agent-team.md#grill-it)).
- Agent Team's controls do not dispatch work or take claims. Dispatch of approved work (to a lead, the checks at each
  claim, claim renewal) is its own engine job over the same connection: [dispatch.md](dispatch.md).
