# Changelog

What changed in each version, newest first. Versions follow [Semantic Versioning](https://semver.org/);
while the project is in alpha, any version may change settings or need a step from the operator, and
each entry says so under **Upgrading**.

## 0.1.0-alpha.5 (30 November 2026)

- **Upgrading from 0.1.0-alpha.4, in short.** Stop Rhythm, take a backup (`docs/backups.md`) and start the new
  version, the engine and the app together. The engine applies migrations 091 to 119 in one run on startup; nothing
  needs draining or pausing, and a migration that refuses changes nothing and says what to do. Then, if you use the
  starter pages, install the newest ones over those 0.1.0-alpha.4 gave you, `rhythm starter agents <Agents dashboard
  id>` (Agent Team, starter version 16) and `rhythm starter projects <Projects dashboard id>` (Projects, starter
  version 5), and turn on Allow edits for each new version: the earlier versions are kept, and a page you edited is
  not replaced unless you add `--replace`. Refresh the Rhythm connector in ChatGPT (`harness/chatgpt/README.md`,
  "After an upgrade"): its tool list changed. The Android launcher in this source is 0.1.30. Each entry below says
  under **Upgrading** what its own change needs.

- **Connections' T3 sign-in steps follow what T3 really shows.** They sent people to a path in T3's "Use T3 Code in
  another app (MCP)" dialog (Something else…, Get code, Copy Code) that T3 0.1.13 doesn't offer where T3 Connect
  approves agents (it shows only a URL), and told them to leave the code empty when the browser had a T3 session,
  which a T3 desktop install never gives a browser. Checked on T3 0.1.13's own approval page, the steps now go in the
  order that page asks:
  1. Open T3's approval page. If T3 asks you to sign in to T3 Connect first, do that; that page needs no code.
  2. Paste a code in **Sign-in code**. The line under that field says where to get one (on T3 0.1.13: Use T3 Code in
     another app (MCP), Settings → Sharing & access, or `t3 auth pairing create`), and if one of them shows no code,
     use another. The command needs T3's `t3` command on the machine running T3, run in PowerShell or cmd on Windows
     or a terminal elsewhere, such as `t3 auth pairing create --label Rhythm --ttl 10m`; paste the value after
     `Token:`.
  3. Under **What it may do**, choose Full access for everything Rhythm does, or Read only only to watch. A code made
     for one level sets it.
  4. Check **Access goes to**, then Approve.

  docs/dev/agent-sessions.md says the same, and docs/security.md says what proves a person approved.

  **Upgrading:** upgrade the app; no migration, no setting, and the engine is unchanged.

- **Needs you lists the tickets that wait in Review for you to close** (Agent Team starter version 16). A ticket in
  Review that only you can finish (no check open, no session holding it, no lead still to verify it, no piece still
  open: the ones Projects offers Close on), a milestone whose every piece is done above all, used to show nowhere on
  Agent Team, so Needs you could say 0 while three of them waited. Now each shows under **Yours to close**, after the
  checks: its project and title, how long it has waited in Review, and the Projects card's words ("It waits in Review
  for you to close." or "Every piece is done: close it with one line on what it delivered."). **Close** asks for that
  one line, waits five seconds with **Undo**, and marks it Done as Projects' Close does; it leaves the list at once.
  The Needs you count, the summary's and the card's "need you", a project's "need you" link and its planet count these
  tickets too, and Needs you opened from a project lists that project's. A ticket in Review with a check open shows
  once, as its check. Each card in Review on a feed now says since when it has been in Review (`work.close.since`), and
  Allow edits names what the close write does.

  **Upgrading:** no migration. Upgrade the engine and the app together, then `rhythm starter agents <Agents dashboard
  id>` for starter version 16, and turn on Allow edits for the new version: it declares one more write (close), so
  Allow edits asks once again. Nothing needs dispatch paused.

- **Rhythm confirms a finished `dispatch_handoff` call from a Claude thread.** T3 records a finished call of this tool
  from a Claude thread as `{content: [its text block], _meta}`, a shape Rhythm's check did not read, so such a call was
  confirmed only while it was still running (Claude publishes the input first). A retry after a first `sourceConfirmed:
  false` answer, or a check that came after the call finished, was never confirmed. Rhythm now reads a finished call's
  answer in every shape T3 records, Claude's and Codex's, as its search for a claim's thread already did. A failed or
  refused call, an answer for another decision, a call of an earlier run and another thread's call still confirm
  nothing.

  **Upgrading:** upgrade the engine; no migration and no setting. No tool's description changed.

- **Agent-filed bugs go to the project's lead together, and the lead stays open while any wait.** An agent-filed bug
  approved on its own was handed to a project's running lead one at a time, so each small bug was its own full cycle
  (worker, branch, tests, review, merge, deploy, check), and a lead whose last ticket was done was closed while the
  others still waited, stranding them with no lead. Now every such bug waiting is handed
  to the project's lead in the same pass, and the lead groups them as it groups the tickets you approve (related ones
  share a worker, a branch and one merge and deploy). A running lead that can take them is not closed for having
  nothing left while one of its project's waits. Nothing limits how many are approved on their own or worked at once; the filing rules stay the
  only guard. Still no lead is launched and the orchestrator is not asked for one; with no lead they wait, and the next
  lead the project gets takes them all at once. Migration 119.

  **Upgrading:** upgrade the engine; migration 119 changes no row. The instructions Rhythm serves AI clients say
  "together with every other one waiting" where they said "one at a time": refresh a ChatGPT connector so it reads them.

- **A worker reworking its ticket in Review is continued after a usage limit.** After its closing report, a worker a
  lead asks for rework claims the ticket again, and the ticket stays in Review. When such a worker stopped on a usage
  limit, Rhythm told its lead it would move and continue it, then read its Review ticket as no open work: the stop's move
  ended unsent, and the thread was only moved off its account and back at the reset between turns, never continued (its
  lead continued it by hand). A ticket in Review that the worker reworks under its own claim now keeps it the one to
  continue: it is moved to the next target and continued there once, as for a ticket in Ready or Active. A worker whose
  work is handed over (no claim of its own after its closing report, or its lead's verifying claim on the ticket) is
  still not continued, so it is never asked to claim the ticket again.

  **Upgrading:** upgrade the engine; no migration and no setting.

- **A ticket something still works on goes to the trash only through Delete, which ends that work first.** Forget… on
  a ticket's own view in Memories and Delete on Projects ended a lead's work, a session's claim and the checks on the
  ticket before trashing it, but every other way trashed it or hid it the plain way, leaving that work running on a
  ticket nobody could see. Now:
  - The Memories list's **Forget…** of several sends such a ticket through Delete: its work ends (its lead is told
    once), it is cancelled, then in the trash, and Undo brings it back cancelled. The question says so beforehand when
    tickets are chosen. One Delete won't take now (held for review, marked wrong or ended) stays, and the notice says
    to open it to see why.
  - The duplicates queue's **Forget this one…**, the contradictions queue's **Forget the other** and **Mark the other
    wrong**, and **Memory status** Deprecated refuse such a ticket, saying to Delete it (or set it Cancelled) from its
    own view or on Projects first.
  - An AI client's `forget` and `set_status` deprecated refuse it (`needs_person`): only a person ends a lead's work.
    So do its `update` with `valid_until` and its `supersede` (the plan too), which would end or replace the ticket.
    `rhythm forget` and `rhythm set-status` at the terminal point to Delete in the app.
  - A ticket with nothing to end, and every other memory, is forgotten or marked wrong as before.

  **Upgrading:** upgrade the engine and the app together; no migration and no setting. No tool's description changed,
  so AI clients need no refresh.

- **Connections names the T3 level Rhythm needs: Read only to watch, Full access for everything else.** The sign-in
  steps said Supervised was enough to launch, message and stop sessions, but everything Rhythm starts runs at Full
  access, and T3 refuses a launch above the sign-in's level and any control of a session above it. Now:
  - The steps say **Read only** to watch sessions, **Full access** for dispatch, Grill it, hand-offs, model moves and
    messaging, stopping or answering Rhythm's sessions, and that Supervised, Auto-accept edits and Auto steer only
    sessions running at or below that level. A read-only sign-in's refusals say to choose Full access.
  - Connections shows the sign-in's level: Read only, Full access, or below Full access with "Dispatch, Grill it and
    hand-offs need Full access. Sign in again and choose Full access." Rhythm reads it from T3's token answer on signing
    in, which tells those three apart but not Supervised, Auto-accept edits and Auto. A sign-in made before this shows
    "not known until it signs in again", and nothing is held for it.
  - Below Full access, Rhythm sends no launch that asks for Full access and says why once: a dispatch lead waits with
    its tickets (dispatch status names it) and launches on the first pass after a sign-in again at Full access; Grill it
    and Continue in T3 show "Needs a Full access sign-in" instead of their button. A lower mode set by a project rule is
    still sent. Agent Team's Message, Interrupt, Switch model and answers are off on a session running at Full access,
    with the same reason.
  - When T3 refuses something for its mode anyway, Rhythm says which level it needs in T3's words, instead of
    "T3 refused it (runtime_mode_escalation_denied)". A lead that runs lower than asked was changed in T3 after its
    launch, and its notice now says so: T3 never lowers a launch.

  **Upgrading:** upgrade the engine and the app together; no migration and no setting. To see the level, sign in to T3
  again in Connections and choose Full access.

- **A ticket's own view in Memories has its Projects card's controls.** Open a ticket in the app's Memories view and its
  "Work item:" line carries the status menu (Backlog, Ready, Active, In review, Done…, Cancelled…, Not needed… and
  Delete…), with Close and Grill it under it where the card shows them, and Add a note in place of Add an update. Each
  is offered and refused exactly where the card offers and refuses it, in the same words, and sends the card's own
  write, so a change ends a lead's work, a claim and the checks on the ticket first, and tells the lead once, just as
  on Projects; Rhythm's words of what it ended show after it. **Forget… on a ticket now does what Delete does**: before,
  it put a ticket in the trash and ended nothing, so a lead or a claim could keep working a trashed ticket. A ticket
  held for review, marked wrong or ended offers no control (each says why, in the status menu's words), and its Forget…
  is the plain one when nothing is left to end. Without agent sessions (the connector host off) everything but Grill it
  still works. An ordinary memory keeps Forget… and Add an update as they were; on a ticket the memory's own picker
  reads Memory status. Good to go stays on the Projects board. The engine gains `app_memories` op `ticket` and the writes `ticket_status`,
  `ticket_delete`, `ticket_close`, `ticket_note` and `ticket_grill` (no migration). A grill started from Memories
  is recorded as a person's launch with no page behind it; a launch Rhythm sends itself (dispatch's, a hand-off's
  Continue in T3) is now told apart by naming no write, where before it was by having no dashboard. Upgrading: the engine and the app together.

- **Agents file the work they find, with limits, and agent-filed bugs are approved on their own.** When the orchestrator
  or a lead hits a real problem while working, it files a ticket itself with its evidence (`dispatch_handoff` op `file`,
  checked in its own T3 run, so a worker or an outside session cannot), instead of waiting to be asked. Rhythm marks it
  agent-filed and keeps it in Backlog. Before anything is saved it names close open tickets of the project, and the agent
  either appends its evidence to the same problem or files again saying why its problem differs: Rhythm merges nothing by
  itself. A project holds at most 3 agent-filed tickets that are not bugs and that you have not reviewed (a Good to go,
  Drop, a note or an edit is a review); the 4th is refused, naming the 3, and the finding stays in dispatch's log and on
  Agent Team's log. Bugs never count. An agent-filed bug in a project whose lead may merge and deploy without asking is
  approved on its own and handed to that project's running lead together with every other one waiting: no lead is
  launched for it and the orchestrator is not asked; with no lead it waits, approved, for the next one. Everything else
  waits for your Good to go, and your own bugs are never approved this way. Projects gains a **Filed by agents** view
  with Good to go and Drop
  (Not needed), and says on each card who filed it; Agent Team's view of an agent says when its ticket was filed by an
  agent. `create_work`, `remember` and `update` refuse the tag `agent-filed` from an AI client. Migration 117.
  **Upgrading:** upgrade the engine; then update the starter pages (`rhythm starter projects <dashboard id>` for Projects
  starter version 5, `rhythm starter agents <dashboard id>` for Agent Team starter version 14) and turn Allow edits on
  again on each new version; refresh a ChatGPT connector so it sees the new `dispatch_handoff` op and the changed tool
  descriptions.

- **Dispatch keeps track of a stopped worker.** When a usage limit stopped a worker whose checkout was on a branch other
  than its lane's, Rhythm did not follow it: no move, no continuation, and its lead was not told. It is followed now by
  the dispatched claim it holds: after each claim, Rhythm reads from T3 which thread made it (only that thread's id is
  kept), and that thread works the claimed ticket's lane whatever branch its checkout is on. One worker may work several
  lanes. A lane also drops a thread whose checkout has left its branch and that Rhythm has found holding no claim there,
  so its thread list shows who works it now. The search for a claim's thread is bounded (at most 8 threads and 30 reads
  a pass, then again after 1, 2, 4 and 8 minutes and every 15), and a look that could not reach back to the claim looks
  from the claim again next time, so a busy project still finds its workers. A worker's move that waits only on a
  background task (an emulator never ends on its own) now tells its lead at once, once, which task it is as T3 names it;
  Rhythm never stops the task itself, and the move goes ahead a minute after the lead stops it. A newer run that stopped
  on the same usage limit keeps the move, instead of being read as "continued already". The lead is no longer nudged or
  escalated about a ticket that only its stopped worker can report while that worker's claim holds, and the advice names
  a take-over only for once that claim has ended. [docs/dev/model-pool.md](docs/dev/model-pool.md#who-is-followed).
  **Upgrading:** upgrade the engine; migration 116 runs at its start and needs nothing paused. Nothing changes for the
  app, the starter pages or the connectors' tools.

- **Agent Team keeps up: a change shows in about 15 to 30 seconds.** A session that starts, stops or asks used to reach
  an open Agent Team up to three minutes late, so the Tower mostly showed things already finished. Now, while Agent Team
  is open and on screen (the reader, a panel, a screen, the launcher's reader), the app reads its feeds every 15 seconds
  instead of every two minutes; every other dashboard stays at two minutes, Home's and the launcher's cards at five, and
  nothing is read while the page is hidden. Those reads tell the engine someone is watching: for 90 seconds after the
  last one it observes T3 every 15 seconds instead of each minute, in a quick pass that lists the sessions and reads
  again only those whose state moved, that hold a question or approval, or that stopped in the last ten minutes. With
  nobody watching it is back to once a minute by itself, so T3, which runs on your own computer, is asked more only
  while someone looks: on a busy team of 40 sessions a quick pass that finds nothing new makes 16 requests, about 48 a
  minute on top of the minute pass's 34. Dispatch, its notices and the health checks stay once a minute. A session that
  just started or stopped is now read at the next pass however many other sessions wait. Agent Team (starter version 13)
  compares each delivery with the one it drew and, when only the times of reading moved, builds and draws nothing, Tower
  and Sky alike; only the Tower's "as of" moves on, and once a minute such a delivery is drawn in full so durations move
  on. As a phone (the processor slowed six times, 40 robots), a delivery that brings nothing new takes 12 to 38 ms
  where the whole page took 36 to 127. A live push to the page is for later. **Upgrading:** upgrade the engine and the
  app together: the app alone reads every 15 seconds what an older engine observes once a minute, and the engine alone
  is watched only for 90 seconds after each of an older app's two-minute reads. Then run `rhythm starter agents <Agents
  dashboard id>` (its earlier versions are kept) and turn on Allow edits for the new version: until then the page of
  version 12 draws itself in full on every 15-second read. No migration, setting, feed or tool change.

- **Your own controls on each ticket: its status, a note, and Grill it.** Each card on the Projects starter (version 4)
  has three new controls.
  - **A status menu**: Backlog, Ready, Active, In review, Done, Cancelled, Not needed (Cancelled with your line) and
    Delete. Your change always goes through, also on work dispatch holds: before you confirm, the card says what it
    ends ("A lead is working on this ticket: changing it ends that work and tells the lead.", a session's claim, a check
    under Needs you) and what it leaves (a Good to go kept, a grill session that keeps running), and the change ends
    exactly that first: the approval handed to a lead is withdrawn and the lead told once, as `rhythm dispatch end` does
    (while dispatch is paused, once it resumes); a live claim ends; the checks open on the ticket close, so nothing they
    would have moved moves later, and a check that also covers other tickets (a lane's ship check, an outside session's
    check) moves to one of them, so they keep it under Needs you. Back to Backlog or Ready, the ticket leaves its
    branch's lane and is nobody's again, so Good to go can hand it to a new worker. Done, Cancelled and Not needed ask
    for one line, kept as the summary; Delete cancels the ticket, then puts it in the trash, where Memories brings it
    back (Cancelled) for 14 days. A milestone with pieces still open says how many.
  - **Add a note**: a few lines in your own words, added to the ticket itself as a dated update (as `append` adds one).
    No new kind of record. The card says whom the note tells before you send it: when dispatch has a lead on the ticket,
    that lead is told at its next wake, in Rhythm's words and never the note's ("the owner added a note to ticket <id>:
    read it again with get."), once, and not while dispatch is paused or off; a ticket no agent works, or one a session
    outside T3 holds, tells nobody and the note waits on it. A note whose words read like instructions to an AI is
    refused and nothing is saved, so a note never puts a ticket on hold and stops its work.
  - **Grill it**, on a Backlog or Ready card no agent works and nobody approved: it starts a T3 session on the ticket
    whose first message is a prompt you keep on the engine's host, with the ticket's id put in, in the T3 project mapped
    to the ticket's project and on the model a lead of that project would get (its lead pin, then the pool's first
    target with usage), at your leads' permission mode (full access unless you set another), in a new worktree of its
    own, so nothing it does touches your uncommitted work. The session asks its questions under **Needs you** on Agent
    Team, with the ticket. While one runs the card says so, a second press answers with it, and Good to go waits:
    dispatch leaves the ticket alone until the grill ends. A launch whose answer was lost offers **Try again**, which
    never starts a second session. A ticket approved for dispatch (until its Good to go is undone), or held by a live
    claim, shows why instead of the button, and the engine refuses it in the same words. Grill it locks the ticket
    through a checked function, so it works under the engine's own database login (before, every press there was refused
    with "permission denied for table memories" and nothing was recorded).

  Only the app's login uses them: an AI client cannot, and its read of Projects says so, Grill as the status menu and
  the note do. Close stays as it was. **Upgrading:** upgrade the engine and the
  app together (an older app drops a dashboard that declares one of the new writes, and an older engine refuses saving
  one). Migrations 112 (seven functions; a ship check a receipt superseded no longer counts as open), 113 (three
  functions and the dispatch log's `note` event) and 114 (one settings column, one table, two functions, and dispatch's
  eligibility rule replaced so a ticket being grilled waits) apply at start,
  each printing what it found; nothing needs pausing. Migration 115 (one function, `work_grill_hold`, the grill's lock
  on its ticket) applies at start after them and prints nothing; nothing needs pausing for it either. Then install the new Projects starter (`rhythm starter projects
  <Projects dashboard id>`) and turn on Allow edits for it again, or add the team writes `status`, `note` and `grill` to
  a page of your own (docs/dev/agent-team.md says what each sends and reads). For Grill, save the prompt on the engine's
  host: `rhythm dispatch configure --grill-prompt "<text with {ticket}>"` (or `--grill-prompt-file <f>`); a grill session
  runs with your leads' permission mode, full access by default (`rhythm dispatch rules <project> --mode` sets another).
  A lead whose last ticket you end is now told before dispatch closes it. The MCP tools are unchanged.

- **A cleaner, wider Tower, where a lead's team shares its office.** On Agent Team's Tower tab each lead now stands
  in an office of its team's colour, as tall as all its team's rows, with a banner that counts its crew hanging down
  past them; its workers sit at benches in rows that open onto the office, so a team on the floor below still reads as
  that lead's. The robots are smaller (about a third smaller on a phone, about half on a computer), the words under each
  robot are its name, its state and its ticket (its role, model and times are on its card), the signs and borders are
  plainer, and the key of poses sits behind a "?" beside the counts, sharing its open or closed state with the Sky's
  "?". On a phone the tower runs edge to edge; on a computer it is up to 800 pixels wide. Nothing moves that did not
  before, and nothing the tab offered is gone. Agent Team is starter version 12. **Upgrading:** after upgrading the
  engine, run `rhythm starter agents <Agents dashboard id>` (its earlier versions are kept) and turn on Allow edits for
  the new version. No migration, setting, feed or tool change.

- **A session in T3 no longer shows twice on Agent Team.** A session running in T3 that claims a ticket under the
  shared instructions' label, `<session title> - <agent>`, was drawn once as itself and again under Outside T3, a dashed
  robot per claim, on both Sky and Tower. Now a plain label whose session part is the title of exactly one live T3
  thread you can see is that thread's claim: the claim leaves Outside T3 (and `rhythm dispatch status`'s count of live
  claims outside T3), and the ticket becomes that session's work, so its moon, robot, view and controls show it once. It
  stays outside T3 when two live threads share the title (they can't be told apart: give sessions their own titles),
  when the thread is gone or archived, for a work hook's `Outside/` label, and when the label's agent (`claude-code`,
  `codex`) is not the one the thread runs. `docs/dev/agent-team.md` has the rule. **Upgrading:** nothing to do. No
  migration, setting, tool or starter page change; `rhythm dispatch status` now says "N live claims outside T3 (M
  labelled Outside/)" in place of "M live claims labelled Outside/".
- **The launcher opens a dashboard first.** Android launcher 0.1.30: the dashboard reader no longer starts Home's
  whole app before the dashboard. It asks for the dashboard's version and then its data as its page starts, beside the
  household check, and draws them as the app's full screen does, with no sky, insights or health reads; Home's app
  loads only when a mark on the page leads to a star, a dashboard is arranged with Home's own parts, or a dashboard
  cannot open. A Home preview asks for its version and data beside the household check instead of after it. The
  launcher itself makes a preview's and a reader's first reads before their web views exist (Home's previews as Home
  starts, a reader with the tap) and hands each answer to its page once, within 15 s; Home's household check reads the
  install, its dashboards and the companion together, and the previews and reader reuse that companion check for a
  minute. Reader identity, Back, Recents, rotation, a restore after Android ends the process, access loss and previews
  kept on return work as before. **Upgrading:** nothing on the install; the app and the launcher can update in either
  order (the launcher's reads ahead use the addresses the pages already ask for).

- **The sky rests on a full desktop too.** When the dashboard list arrives after the map, the sky lays out again and
  now glides its stars to their new places in 0.65 s, then stops; before, it eased them back for up to ten seconds,
  redrawing every star, which kept a desktop's main thread busy about 0.6 to 0.8 s of every second. A selection and a
  released star glide the same way; the drift, the names and reduced motion are unchanged.
  `perf-baseline.py --sky-stars 300 --late-dashboards 14` measures that shape on the demo. **Upgrading:** nothing to do.
- **Agent Team's Tower tab.** A fifth tab, after Sky: the same agents drawn as a living tower of robots, the
  orchestrator hovering on top, each project a set of floors with its lead on a stage and its workers at benches,
  Personal and Outside T3 below, and open milestones as constellations, a finished ticket fired into the sky as a star.
  Under it sit the Sky tab's own levels and timeline, and a level chosen on one tab is chosen on the other. Tap a robot
  for a small card (Controls, Answer it, Open in T3, Open the ticket), or a floor's sign for its project. Ambient motion
  means nothing happened; a move plays only when new data differs. It is light on a phone: only what means something
  moves, it makes no frame of its own at rest and is drawn again only when its data changed, and it does nothing at all
  while another tab is shown or it is scrolled away; it holds still with less motion. The Sky's orbit now also rests
  while its picture is hidden, and the five tabs work from the arrow keys. Sky stays the tab the page opens on. Agent
  Team is starter version 11; its manifest reads a fourth feed, `milestones`. `docs/dev/agent-team.md` has the details.
  **Upgrading:** after upgrading the engine, run `rhythm starter agents <Agents dashboard id>` (its earlier versions are
  kept) and turn on Allow edits for the new version. No migration, setting or tool change.

- **Faster loads, and Home keeps its previews.** The app's server compresses its text answers when the browser offers
  it (brotli, else gzip): the map's JSON and a dashboard's data go out several times smaller. Caching is as it was: API
  answers `no-store`, the page `no-cache`, hashed scripts immutable. The web app reads the map again on return only
  once it is two minutes old. Android launcher 0.1.29: its web views keep the app's scripts and styles in their cache
  (disconnecting clears it with the cookies and web storage), so a preview or the reader opens without downloading
  them again; coming back to Home shows the previews at once while Home checks the household behind them, and the map
  is read again only once it is five minutes old; a Home preview reads its dashboard's data at preview size
  (`app_dashboards` takes `preview: true` beside `data: true`); closed dashboard readers are freed from memory.
  **Upgrading:** upgrade the engine and the app together; an older engine answers a preview in full. No migration and no
  setting. The app's own tool list changed (`app_dashboards`); no MCP tool an AI client sees did.

- **A sky that rests.** The ambient sky's layout now stops moving once it has settled, so an idle sky of 300 stars
  keeps the browser's main thread busy about 0.03 s of every second instead of 0.7 to 0.9 s (heat and battery on wall
  screens and phones). Its slow drift is one transform on the whole sky, and its lines breathe together; the look,
  the labels and reduced motion are unchanged. A tap opens the explorer in about 0.3 s on 300 stars instead of about
  0.6 s: it skips a layout pass it threw away, and no longer waits on React's reveal of its already fetched code. `docs/dev/performance.md` says how it rests; `app/tests/perf-baseline.py --sky-stars 300` measures it on the
  demo. **Upgrading:** nothing to do.

- **The sky shows what matters, and says why a star is missing.** The map's bounded overview keeps places before its
  ranking, at most 80 of 300: pinned stars, projects with open work, every data star (glucose among them), the stars
  dashboards read, and memories saved in the last day that no rebuild has linked yet; the best-connected memories fill
  the rest as before. Every saved dashboard is on the sky, beside the stars it reads or on its own, in a place of its
  own that pushes no other star off, and a pinned star the overview left out is read by id. Under "Not on the sky now"
  the explorer says where the overview ranks a star it found; the map tools name, for a known star the overview leaves
  out, the rule it stopped at (`place` and `absent` on `app_graph` and `get_relationship_graph`, both additive).
  `docs/dev/sky-selection.md` has the rules. **Upgrading:** no migration or setting. The map tools' descriptions
  changed: refresh the connected app's tool definitions.

- **Which stars the sky shows, and measuring speed.** `docs/dev/sky-selection.md` follows a record to a drawn, named
  star rule by rule, says how to tell a missing star from an unnamed or off-screen one, and proposes rules for the
  stars a dense sky leaves out today (data stars, projects, pinned stars, new saves). Fixture tests on a fictional
  household pin today's rules in the engine and the app, with the proposed rules written as skipped tests.
  `docs/dev/performance.md` adds two read-only measuring scripts: `app/tests/perf-baseline.py` (web app, API and sky)
  and `apps/android-launcher/tests/perf-launcher.py` (the launcher on an emulator). The launcher script times a Home
  preview from the first frame that shows its value (a loading or error message no longer counts), watches every
  preview at once (watching them in turn had put each after the first about two seconds late), starts its clock in the
  same shell as the launch, and records whether the HTTP cache was empty; it has its own tests. Nothing changes for an
  install.

- **Settings, dashboards and T3 sign-in.** The settings gear opens a page with separate source diagnostics,
  account management and display controls. Dashboards can be searched and opened by address. Switching away
  keeps a browser or launcher reader mounted while access is checked again. On supported app addresses T3
  returns directly to Connections after approval. Upgrade the engine and app together. Refresh the connected
  app tool definitions for the optional return address on `app_connectors`.

- **Agent work: tickets, dispatch and Agent Team.** Rhythm can hand the tickets you approve to coding agents in T3 Code,
  pick a model for each from your own list, and record what they did; and a Claude Code or Codex session you run
  yourself can work a ticket the same way. How it fits together: `docs/dev/agent-work.md`.
  - **Tickets move by evidence.** Good to go on the Projects board approves a ticket. An agent claims it (it becomes
    Active), reports with `report_work` as it goes (receipts), and sends one closing report (Review). The ticket becomes
    Done when its lead checks the work, or when you mark it completed under Needs you, as each project's rule says: by
    default you merge and deploy, and you can let a project's lead do it without asking. Agents never set a ticket's
    status; you always can.
  - **Dispatch** (optional, with T3 connected): the orchestrator gives each approved ticket to a lead, the first lead of a
    project is its project lead and the others answer to it, and a lead picks its own workers. Conflicts inside a project
    go to its project lead; conflicts across projects go to the orchestrator. **Pause dispatch** on Agent Team, or
    `rhythm dispatch pause`, stops new launches and lets running work finish.
  - **The model pool.** Your ordered list of accounts and models, one per T3. Rhythm takes the first one with usage left,
    keeps a reserve account for last, moves a thread that hits a usage limit to the next and back when usage returns, and
    follows a ticket's `model:` or `model-require:` pin. When every model is out, work waits and Agent Team shows until
    when.
  - **Questions.** An agent that needs you asks in its own thread and ends its turn; Agent Team shows the question under
    Needs you, answers it (one or several parts, choices or your own words), and the thread carries on.
  - **Sessions outside T3.** With the work hooks switched on (`harness/hooks/work-hooks.md`), a Claude Code or Codex
    session in a folder you chose gets a short brief when it starts and is asked once to report after a turn that
    changed the code. You check its work under Needs you.
  - **Agent Team** (starter version 12): the sky of your projects and agents, the same team as a tower of robots, Needs
    you, hand-offs to pick up, and a Models tab with your pool, every usage limit and the recent moves; each project's project lead, who answers to it and each conflict;
    each branch a session outside T3 works. **Projects** (starter version 3) has Good to go and Undo on each card, Close
    on a card in Review that is yours to close, and a ship switch and a lead pin per project.
  - A page may change the pool, a project's ship rule and its lead pin only where you allow it on the engine's host
    (`rhythm dispatch configure --page-settings on`, per T3), only for a project that T3 dispatches, and with Family on
    only for a Family admin. Auto-approval and the permission mode stay on the host (`rhythm dispatch rules`).

  **Upgrading from 0.1.0-alpha.4.** Stop Rhythm, back up (`docs/backups.md`), and start the new version. It applies
  migrations 091 to 109 in one run: nothing needs draining, since dispatch did not exist before; each migration that
  carries data over prints a line of counts, all zero for you. A migration that refuses changes nothing and says what to
  do. Then, if you want them:
  install the new starter pages over the ones 0.1.0-alpha.4 gave you, `rhythm starter agents <Agents dashboard id>` and
  `rhythm starter projects <Projects dashboard id>` (each keeps the earlier versions; a page you edited is not replaced
  unless you add `--replace`), and turn on Allow edits for each. To dispatch work, connect T3 in Sources & settings,
  Connections, then `rhythm dispatch configure --connection <id> --board <Projects dashboard id>` and `rhythm dispatch
  resume`. To use the work hooks, follow `harness/hooks/work-hooks.md`. Refresh the Rhythm connector in ChatGPT
  (`harness/chatgpt/README.md`, "After an upgrade"): its tool list changed.

  **Upgrading from a build of this release that ran dispatch** (migration 107 or 108): stop the engine first (the old one
  still reads the tables 109 drops) and back up: the dropped tables come back only from that backup. No drain is needed.
  Migration 109 drops the 14 tables dispatch no longer uses. It refuses, changing nothing, while a check asked the old way
  is open with its own options, while a running lead has not had the rename message, or while anything outside Rhythm (a
  view, a function, a reference) still uses one of those tables; each refusal names what to settle, which you do on the
  version you ran before, since the new one does not start until the migration applies. Then install Agent Team version
  9 (`rhythm starter agents <id>`), turn on Allow edits for it, and refresh the ChatGPT connector. The Link to ticket
  control is gone, and a page of your own that declared `link` or `unlink` is refused when it uses them. A session linked
  by hand to a ticket no longer shows that ticket, and a T3 session a person started on a branch dispatch works no longer
  takes its controls from this page while a dispatched worker holds that branch's ticket.

- **Agent Team follow-ups.**
  - **A check that names a person can be answered on a shared login.** With memory scopes off (the default), the
    household's one app login speaks for no person, so a check a lead addressed to a person could not be marked from
    Agent Team at all. Now, while scopes are off, every check is the household's to mark, whoever it names; with scopes on
    only that person's own login marks it, and the page says who can under one you may not mark. Migration 110 changes
    the database function that records the answer. Checks already open become answerable.
  - **The orchestrator is the sun.** Its own T3 session no longer orbits the project its thread lives in: the sun shows
    its state (running, needs you, out of usage, idle) and opens its view, with Message, Interrupt, Switch model and
    Open in T3 as for any session. With none set the sun says so, with the command that sets one. The sessions feed marks
    that session `dispatch.role: "orchestrator"`, and dispatch's summary says whether one is set (`orchestratorSet`).

  - **A refused model option pauses its target.** The pool editor checks each target against its model’s listed options. When T3 rejects a launch for its options, Models and `dispatch status` name the target and how to fix it. Dispatch skips it until the next pool save.

  **Upgrading.** The engine applies migration 110 on startup and prints the count of open person-named checks. Install Agent Team starter 10 with `rhythm starter agents <dashboard id>`, then enable **Allow edits** on that version.
- **Close a milestone from Projects.** A card in Review that is yours to close, a milestone whose every piece is Done or
  Cancelled above all, has **Close** on the Projects starter (version 3): it asks for one line on what the step
  delivered, keeps it as the ticket's summary and marks it Done, after a few seconds in which **Undo** takes it back. A
  milestone with a piece still open says how many are done; a ticket whose status moves by evidence (approved for
  dispatch, or worked in a lane) shows why instead of the button, and the engine refuses a Close of it in the same
  words. Only the app's login closes: an AI client cannot. **Upgrading:** migration 111 adds two functions and no
  table, and prints how many tickets in Review you may close; then install Projects version 3 (`rhythm starter projects
  <Projects dashboard id>`) and turn on Allow edits for it again. The MCP tools are unchanged.

- **Fixed: the sky's search found only what the sky showed.** The sky holds a bounded part of the map (about 300
  stars), and a dashboard joins it only beside a star it reads, so a memory, project, work item or dashboard outside
  that part never matched. A moment after you stop typing, the explorer's search now also asks the engine, which
  searches every star you can read, and lists the matches the sky doesn't hold under **Not on the sky now**, with every
  saved dashboard that matches; the search's source and type filters apply, and **Look for more** reads the next page.
  Opening one brings it onto the sky (a dashboard into the reader) until you go Home; nothing else is drawn, and the
  sky's own switches stay as they were. A search that names a star exactly lists it first, in the app and in the
  engine's `app_graph` search. Current catalog records can open before their first sky refresh. The Android drawer's
  **More Rhythm results** opens the next page of the same search. Both clients can open a readable dashboard older
  than the 100 in the recent list. Update the app, engine and launcher together.
- **Garmin watch apps for the Fenix 6X Pro.** Four Connect IQ apps are in `apps/`, for you to build with Garmin's SDK
  and sideload: **Rhythm Sky**, a watch face with the time, date, heart rate and battery from the watch and, when you
  turn it on, the latest glucose reading with its age and trend; **Rhythm Glucose Now**, a glance and widget with the
  latest reading and a one-hour chart; **Rhythm Training**, today's planned session and the latest recorded activity;
  and **Rhythm Daily**, the day's insight. Each asks the app for one small read-only answer through Garmin Connect on
  the paired phone (`/api/watch/glucose`, `/api/watch/glucose-now`, `/api/watch/training`, `/api/watch/daily`), under
  a separate key of its own that you can revoke: the app service holds only the key's SHA-256 digest
  (`RHYTHM_WATCH_GLUCOSE_SHA256` and its three siblings), and a route with no digest set refuses every request. A reading
  keeps the time it was observed, turns stale after 20 minutes and loses its number at one hour. The displays are for
  information only: use the CGM or pump's own alerts and readings for treatment decisions. See
  [the watch apps' guide](apps/connect-iq/README.md) and [the watch face's design](docs/dev/rhythm-sky-watch-face.md).
  **Upgrading:** nothing to do unless you install a watch app; no migration.

- A page's link to another dashboard opens it. A page that points at a saved dashboard (`rhythm.openStar` with the
  dashboard's star, as Agent Team's **Approve** does for the Projects board) now opens that dashboard full screen, from
  the reader, a dashboard panel or full screen. Before, it only selected the dashboard's star, and did nothing at all
  when that star was not on the map, which is usual for a dashboard that names stars. App only: update the app.
- External MCP readers can use an existing harness credential's record visibility or one approved shared collection. Each reader has its own credential and exposes only approved reads. `rhythm token create --role reader --project` works on an install with its own engine database login (it locked the collection, which that login may not, and was refused).

- The Groceries starter now points to **Dashboard settings → Allow edits**. New installations get the updated wording. An engine upgrade or a repeat of `rhythm starter groceries` preserves the saved dashboard.

- T3 Connections shows why a project cannot launch with its default model. Signing in again revokes the replaced T3 session and shows any unconfirmed revocation on the connection.

- Dashboards can be marked as disposable test fixtures at creation or in Dashboard settings. Agents can delete marked fixtures by ID. Other dashboards still require confirmation by current title.

- Android launcher 0.1.28 gives an open dashboard its own card in Recents. Home and app switching leave the reader
  open. Recents and quick switch verify household access and return to the same document. Rotation keeps it open.
  After Android ends the process, Recents reopens the dashboard at its start. Back closes the card. Signing out,
  changing household, or losing access also closes a waiting dashboard. Preserving scroll, filters and selection
  inside the dashboard requires the companion web update. The APK upgrades over 0.1.27 with existing layouts and settings.

- Android launcher 0.1.24 remembers the last Home page for each profile and keeps temporary window changes from rewriting saved slots. Dashboard stacks gain opt-in Smart Rotate with private, time-of-day learning and a manual lock. Existing stacks keep their rotation setting.

- Android launcher 0.1.23 adds a two-column App Library and vertical dashboard switching. Stack dots sit on the right edge, horizontal swipes page Home, and manual selection respects the saved hourly rotation setting.

- Android launcher 0.1.22 opens folders on Home, moves individual members or whole stacks back to Home without losing pins, and opens the categorized app library beyond the final page. Existing layouts upgrade in place.

- Android launcher 0.1.21 updates category assignments, names and switches immediately in the open manager.

- Android launcher 0.1.20 groups Settings by task, shows folder drop targets before release, and adds category management to the drawer. Stacked dashboards now use the same preview area as a standalone dashboard. Existing Home layouts carry over.

- Android launcher 0.1.19 fixes the TalkBack label for a single notification. TalkBack says
  “1 notification” and reads the full count when an app has more than 99 notifications.

- Android launcher 0.1.18 adds native widgets, Home folders and profiles, optional dashboard stacks,
  command search, app shortcuts, local layout backup and Quick Capture. Notification indicators and
  on-card dashboard actions are opt-in. Setup and dashboard declarations are in the
  [launcher guide](apps/android-launcher/README.md#launcher-features).

- A writable dashboard no longer shows Allow edits and its full list of ranges below the page. A small Edit button (a
  pencil, mint with a dot while edits are on) sits in the reader's top bar, the dashboard panel's, or at the top of a
  full-screen page and the Android launcher's reader. It unfolds, in place above the page, the Allow edits switch, one
  short sentence on what the dashboard may change, and View permissions, folded, with every range, heading and verb.
  The settings scroll inside a bounded box, so a long budget never pushes the page under a phone's navigation. A page
  that asks for a change while edits are off unfolds them.
- Home's times are short: the source strip and the glucose, recovery and training tiles say "Today, 9:05 AM", "Nov 21,
  1:48 PM" or a daily figure's "Today", with no ISO date or IANA zone name, and a zone's abbreviation (standard or daylight, from the date) only
  when the time is not the viewer's own clock. Each time's tooltip, and the foot of the panel a tile opens, keep the whole
  time: source day, zone and seconds. The glucose tile says its time once; a recovery signal's state no longer runs into
  its time. One helper says them all ([design system, Times](docs/dev/design-system.md#times)); no stored time changes.

- Connections: *Open T3's approval page* opens T3's approval page in a new tab from the button itself, with a link
  drawn as a button when the browser blocks the tab; and a T3 project is mapped by choosing one of the household's
  collections, or *Not mapped*, instead of typing a collection's slug.
- T3 sessions on Agent Team: connect a T3 Code environment in **Sources & settings, Connections** with T3's own
  sign-in (read only, or a level that may act), map its T3 projects to collections, and **Agent Team → Sessions** shows
  each mapped session, started from T3 or by an agent, with its provider, requested and observed model, phase, times,
  runs, parent and children, a link that opens it in T3, its links to work and their claims. Where the sign-in, the
  connection and T3 allow it, a person steers, interrupts or launches a session from there, or links one to a work item.
  Every action is recorded before it is sent and confirmed only by observing the session; a lost answer is never sent
  again on its own, a retry across a new sign-in is refused, and a launch for a work item is never started twice. A
  manually started session stays Unlinked until a person links it. No prompt, message or transcript is kept. See
  [agent sessions](docs/dev/agent-sessions.md).

- **Upgrading:** the engine applies migration 092 on startup: the runtime connection origin and the agent session
  tables. Nothing changes until a person connects a T3 environment. An existing Agents dashboard keeps its pages; the
  starter's Agents gains a Sessions view for new installs, and an agent can add one to an existing page with
  `save_dashboard` (a `sessions` feed and `session` writes). Turn on Allow edits for it to use its controls.

- Connector providers: a provider packaged apart from the engine, in its own container, is installed or upgraded on
  the NAS with one command, `./rhythm connector install <folder>`, which checks its manifest and descriptor against
  this install and never rebuilds or restarts the engine. In **Sources & settings, Connections** a person connects an
  account with its key, checks it, turns it on and allows its actions; each account is a connection of its own, so two
  accounts may hold the same resource id without meeting, and one account's failed listing or disconnect never
  removes another's records. A dashboard may declare an `action` write on a provider's star: Rhythm records it before
  sending it under a request id the provider applies once, and reads back a lost answer instead of sending it again.
  Drive, Garmin, Nightscout, Calendar and ingest plugins show there too, managed as before in `rhythm.yaml`, and every
  connection shows its health apart from its data's age, as `get_sync_status` and `rhythm doctor` do. The reference
  provider is `connectors/reference/`. See [the connector host](docs/dev/connectors.md),
  [the protocol](contracts/connectors/README.md) and [the command](cli/README.md#connector).

- **Upgrading:** the engine applies migration 091 on startup: the connector tables, and the `action` kind for a
  dashboard's writes. Each enabled account adapter and ingest plugin is imported once as a connection that `rhythm.yaml`
  keeps managing; nothing about their stars, dashboards or syncs changes. The connector host is on unless
  `adapters.connectors.enabled: false`, and does nothing until a provider is installed. `/health` also gives the
  engine's `build`. Keys entered in Connections are not in the backup: after a restore onto a new machine, enter each
  again.

- **Agent Team archives a session, starts the orchestrator or a lead fresh, draws a usage limit as one, and times the
  current turn** (Agent Team starter version 15). On an agent's view, which the Sky and the Tower both open:
  - **Archive**: a finished or idle session is archived in T3 in one tap, and the toast's **Undo** brings it back. One
    that holds work first says what archiving ends (a running turn, its background tasks, the tickets it leads, the claim
    it holds) and asks; confirmed, the turn is stopped first and its work ends in the same step the archive is recorded:
    a worker's claim ends and its ticket goes back to Ready for its lead, which is told once; a lead's tickets lose their
    Good to go and go back to Ready, and the lead is closed, so dispatch starts no lead in its place and hands nothing on.
    T3 deletes no thread: archived, it leaves Agent Team and T3's list, and T3 keeps it.
  - **Archive all finished** on the Everything level says how many and asks, then archives each finished session once.
  - **Start fresh** for the orchestrator and a lead, between turns only: its own brief as a new session without its
    earlier context, so it reads its state again from Rhythm. Refused mid-turn, with the reason.
  - A session whose last run failed because its account or model hit a usage limit is drawn plugged in at its usage
    limit, with when it is back where Rhythm knows it, never on its back as stuck; any other failure is still stuck.
  - A working robot and its card show how long the current turn has run ("working 4m"), from that run's start; the
    thread's own start is its own line ("Started Nov 26"). Before, a days-old thread showed its age ("82h 31m").
  - Only a person at the app may archive or start fresh: an AI client is refused, and a refused control is drawn
    without its button and with its reason. A T3 server that does not list `t3_thread_organize` says so.
  - Fixed: Agent Team's feed closed its leads' reader twice, so a sessions feed read beside it could have its database
    connection closed under it and handed out again; the page then said "The agent sessions cannot be read right now."
    or "Agent Team cannot be read right now.", and a read could hang. It is closed once now.

  **Upgrading:** upgrade the engine and the app together, run the migrations (118 adds `agent_archive_end` and three
  agent action verbs; it prints what an archive could end now and changes no row), then `rhythm starter agents <Agents
  dashboard id>` for starter version 15, and turn on Allow edits for the new version. Nothing needs dispatch paused.

## 0.1.0-alpha.4 (23 November 2026)

- The whole app and the Android launcher (0.1.17) have one refreshed look. One set of design tokens (palette, type
  scale, spacing, corners, focus ring) draws everything the app itself draws: Home and its sky, the health tiles and
  panels, the Explorer, Sources & settings, Memories, Studio, the readers and the launcher. Text a person reads is at
  least 12 px, the app's own controls show keyboard focus, touch targets are 44 px on the web and 48 dp on Android
  wherever the layout has room, and closing a Home panel returns focus to what opened it. A dashboard's card on Home has a frame with its name, an opening arrow and a
  freshness line. What its author wrote inside is untouched, and the `--rhythm-*` names a page reads are unchanged.
  A wide sky names more stars at rest and scales names up on a wall display; a phone's sky lets names that would
  collide go quiet, and the selected star's name always shows. Wording says more exactly what a reading, a time, a
  permission or an action means: a dashboard's footer says when its data was recorded and when it was read, Allow
  edits says what each write may do, and the launcher's Settings says what saving a new household address clears
  before it is saved. The starter Projects, Agents and Groceries dashboards take the same look on new installs;
  pages already installed are not rewritten. See [the design system](docs/dev/design-system.md) and
  [the launcher](apps/android-launcher/README.md#what-you-get).

- Android launcher 0.1.16 draws app icons to fit the sky. On Home, in the dock and in the drawer, each app is a
  glyph on a dark glass tile in the launcher's own colours instead of a stock icon on a white circle. Settings,
  **App icons**, switches between **Sky** (the default), **Glass** (the app's own colours on the tile) and
  **Original**. See [the launcher](apps/android-launcher/README.md#what-you-get).

- When a check an install adds to the database refuses a memory or work write, such as a trigger that guards which
  agent session may claim a ticket, the agent is told `refused` with that check's own words instead of
  `unavailable`, which read as an outage and led agents to carry on without a claim. A database that does not answer
  is still `unavailable`. See [the contracts](contracts/README.md) and [harness/memory.md](harness/memory.md).

- Rhythm checks the final size before an agent appends to a work item. When an update would push the ticket over 32 KiB, the ticket stays usable and the agent receives instructions to consolidate it. The previous text remains in version history when the agent saves the summary.

- The Android launcher's Home is now a set of fixed-height pages instead of a scrolling grid. Apps and
  previews that do not fit go on the next page; swipe left and right between pages, or hold a lifted
  tile at the screen's edge to move it to another page. An existing Home is split into pages on first
  start without losing or reordering any pin. Launcher 0.1.15 keeps previews on the three most recently
  visited preview pages in memory so swiping back resumes the loaded dashboards.
  See [the launcher](apps/android-launcher/README.md#what-you-get).

- The starter Agents dashboard has a **T3 team** view: the orchestrator, project leads and their workers as a
  connected dispatcher reports them, each worker linked to its original ticket. It tells a ticket's claim, the
  session's last observed state and an overdue report apart. A fresh workspace shows a waiting message until a
  dispatcher connects. See [starter setup](harness/starter-workspace.md#t3-team-reporting).

- Collections and the Projects dashboard are now separate. A collection groups memories, tickets and capsule
  entries; **Memories → Collections**, **Edit → Show in Projects** lists it on the Projects dashboard, even with no
  tickets, and archiving hides it until it is restored. In Memories, **Start a project** on an idea gives it a
  collection of its own, with the original note as its overview and its links and history kept. Agent tools still
  take the collection's slug as `project`. See
  [starter setup](harness/starter-workspace.md#collections-and-the-projects-dashboard).

- **Upgrading:** the engine applies migrations 087 to 090 on startup. 087 turns **Show in Projects** on for
  collections that have open work, a tagged project overview or a starter project guide. 088 and 089 give the
  starter's Projects and Agents dashboards a new version, with the designated collections and the T3 team view,
  when their page is one of the known published shapes; the earlier version is kept, and a page customized
  separately is left as it is. 090 adds the 32 KiB check on agent updates to work items.

- The Second Brain adapter's guide says how to retire the service after importing its memories: the order of steps,
  what Rhythm keeps and what to remove. See [Second Brain](docs/adapters/second-brain.md#retiring-the-service-after-an-import).

- The web app's full npm audit, build and test tools included, now reports zero findings. The offline
  build plugin's file matcher is pinned to a patched release. See the
  [dependency review](docs/dependency-license-review-20261109.md#18-november-cleared).

- Android launcher 0.1.14 lets you respond to the daily insight from Home, include a note,
  and choose when a reminder should return.

## 0.1.0-alpha.3 (18 November 2026)

- Fresh installs include Projects with an Ideas inbox, Agents, shared agent instructions and editable starter capsules.
  Choose `--starter no` for a minimal install. Existing installations can add the workspace deliberately. Groceries is
  available separately as a native shared shopping list. See [starter setup](harness/starter-workspace.md).

## 0.1.0-alpha.2 (18 November 2026)

- The Android launcher drawer shows apps against the sky. Choose the icon grid or an alphabetical
  list with a draggable letter index. Both support search and remember the selected layout.
  The reader opens original Google files in the Android browser.
- **Upgrading:** the engine applies migrations 085 and 086 on startup. Memory history keeps distinct
  prior wording, and tokens can record their last use and an optional expiry. Existing tokens keep
  their previous access and have no expiry unless one is set.
- The web app's production npm audit reported zero findings. Its build and test tools have
  14 reported dependency findings, documented in [Known limits](docs/known-limits.md).

- Nightly backups can prune snapshots under an opt-in retention policy. The doctor command reports
  snapshot age and warns when the encrypted repository and engine data share a filesystem.
- Unusual-day comparisons now use completed source-local days. Current readings still appear in coverage.
- Set `engine.hostRoles` to accept only harness tokens on a public MCP hostname while preserving
  the app and plugin roles on the internal hostname. Existing settings retain their behavior.

- Postgres now uses its own private Compose network. App-facing proxies use a separate edge
  network. **Upgrading:** move any custom service that accesses Postgres directly (such as a
  separately managed backup) onto the project's `database` network before its next run.

- Third-party container defaults now use multi-platform manifest digests. Base image patches arrive
  when the inventory pin is updated.

- The optional BGE-small model now downloads from a pinned MIT-declared copy. Its quantized weights,
  vocabulary, and vector identity match the previous source. Existing vectors need no rebuild.

- AI clients now keep related feedback and acceptance criteria on the existing project item and file a new
  item when an outcome needs independent follow-up. The shared instructions also explain which decisions
  agents can settle and which need the person's approval.
- **Milestones for the project backlog** (with `memory.work` on). A step of a project's roadmap that takes
  several pieces can be a work item of its own that depends on each piece: it stays blocked until every
  piece is done or cancelled, and now says how far they have come. `list_work` and a dashboard's memories
  feed give each work item `dependencies`: how many work items it depends on in all, whatever their state,
  and how many of those are done and cancelled, so a board can show a milestone's progress. The served
  instructions tell AI clients to make milestones this way and to move one to review when its last piece
  is done. **Upgrading:** migration 084 applies at the next start; it adds one read-only function and
  changes no table.
- **Fixed: the explorer said "A source returned incomplete or unavailable results"** each time it loaded a
  star's connections, though nothing had failed. The engine's note on the snapshot it read came through
  as an issue on every search and neighbours read. The app's server now leaves that note out of a read
  the engine answered, and says the read is complete when no page is left, so the explorer says the
  neighbours were retrieved, and that a source couldn't be read only when the read failed.
- **Fixed: a dashboard's focused map always said "A source couldn't be read"** when nothing had failed. The
  engine notes on every map read it answers what it read (a scheduled-refresh snapshot, and how much of it
  is shown), under its own catalog provider, and the map part took that note for a source it couldn't
  read. It now says so only for an issue a source gave.
- **Fixed: a dashboard that reads memories by filter and names no star never showed on the sky**, so a
  board like a Projects board could only be opened by its link. It now sits beside the project stars its
  memories feeds filter on, as a dashboard sits beside the stars it reads; one that names no project (a
  board over every project) is a star of its own, on the sky's quieter outer ring where every star with no
  links goes, named and drawn as a dashboard and kept on a full sky. It opens as any dashboard star does,
  and the explorer's search finds it by its title. The app's dashboard list gives such a dashboard the
  project stars it sits beside (`projects`), found for each reader as its feed finds them. Dashboards that
  name stars are placed as before, and nothing else is added to Home.
- **Dashboards can read memories by filter** (with `memory.tools` on). A new feed kind, `memories`, gives a
  dashboard the memories its reader reads that match the Memories view's own filters: words, status, kind,
  project and tag, and with `memory.work` on work, type, state and priority. Within one filter any of
  several values matches, every filter given must match, and each can be turned round ("any state except
  done and cancelled"). Each memory comes with its project, tags, dates and a preview of its words, and a
  work item with its state, type, priority, assignee, who holds its claim and until when, and what blocks
  it, so an AI client can build a project board on it. A memory held for review, one in the trash and,
  unless the filter asks for them, those marked wrong are never in it; a feed gives at most 1,000, newest
  first, and says when there are more. The Memories view and the feed share one definition of the filters,
  so they show the same memories. A dashboard with a memories feed needs no star of its own. **Upgrading:**
  migration 083 applies at the next start.
- **A project backlog for AI clients, kept as memories** (off by default). `memory.work: on`, beside
  `memory.tools`, gives them `create_work`, `list_work` and `update_work`. A work item is a memory in a
  project with a type (task, bug, feature or improvement), a state (backlog, ready, active, review, done or
  cancelled) and maybe a priority, so recall finds it, links tie it to what it is about and its history
  keeps every change; what it must do stays in its own words. Each change is a version with an audit row
  naming the client, listed with the client's other changes in the brief, and `undo` puts it back; done
  and cancelled take a short summary. A work item is never a personal task: it stays off the open loops
  and out of digests, and your own commitments work as before. `rhythm export` and `import` carry work
  items. In the app the Memories view's list filters by work, its state, type and priority, and a work
  item says what it is on its row. On the sky a work item is a star drawn as a small box; "Work items
  on the sky" in Sources & settings leaves them off that screen's skies, and deletes nothing. There is
  no board, and nothing new on Home. One work item that waits on another says so with `link`'s
  `depends_on`, and `list_work` says which items are blocked and on what, read each time it lists them;
  a link that would close a loop is refused. A work item can be assigned to a person of the household
  or to an agent's label, and an AI session claims an item with `claim_work` before it starts on it:
  for 2 hours, renewed while it works, only that session moves the item's state, and another session is
  told who holds it and until when; `release_work` lets it go, and a person can release any claim from
  the item in the Memories view. **Upgrading:** migrations 079, 080 and 081 apply at the next start.
- **Fixed: Sources & settings said the Rhythm engine was not connected** on an install that kept an
  older engine's star ids (`RHYTHM_CATALOG_PROVIDER`), while the engine answered every read. Its row
  looked for the engine's own stars under `rhythm` alone; it now reads them under the catalog provider
  id the install uses, and with none of them on the map it says the engine is connected once it has
  answered the map.
- **Fixed: `update` cleared a memory's volatility when it changed only the words.** Saving new text
  through `update`, or editing the words in the Memories view, emptied the memory's volatility (durable,
  state or volatile), though only what a change names should change; a memory left with none drops out
  of the stale queue. New text now keeps it, as it keeps the kind, importance, project and tags. A memory
  that already lost its volatility keeps none until it is set again. **Upgrading:** migration 082
  applies at the next start.
- **AI clients can keep capsule slots, where you let them** (off by default). `memory.capsuleWrites: on`,
  beside `memory.tools` and `memory.capsules`, gives them `set_capsule`: one memory into a capsule slot,
  or out of it, as a change with a version and an audit row naming the client. A client's capsule
  changes are listed with its other changes in the brief and the app's Memories view, where a person can
  undo them; a slot another memory fills is refused. Without the setting a slot stays a person's step,
  as before. The engine cannot tell whether a person asked for a change, so read
  [security.md](docs/security.md#capsule-slots-set-by-an-ai-client) before turning it on.
  **Upgrading:** migration 078 applies at the next start.
- **Fixed: a map rebuild that slowed with the square of the map.** The step that retires old links
  searched the links once for every current record, so with a few thousand records it could pass the
  rebuild's four-second statement limit and fail. It now checks only the links it would retire.
- **Optional OAuth on the MCP endpoint** (off by default). With `engine.oauth.enabled: true` the engine
  takes an OAuth sign-in (authorization code with PKCE, one predefined public client) beside bearer
  tokens on the same `/mcp`, for clients that connect that way; it needs a canonical HTTPS
  `engine.publicMcpUrl` and an exact `engine.oauth.redirectUris` list
  ([setup](harness/chatgpt/oauth.md)). Bearer clients work as before. **Upgrading:** migration 077
  applies at the next start.
- **The memory instructions say how to keep a task.** The block the engine gives an AI client when it
  connects (and `harness/memory.md`) now says that something the person means to do is saved with the
  `task` tag, `owed_to` or `owed_by`, with no special phrase; that a memory has one date, which a snooze
  moves, so a deadline is never pushed back for a later reminder without saying so; that `append` and
  `update` read no date from their words; and that "what needs doing" walks `list_loops` and `list_due`
  to the end, not `brief` alone. No tool changed. A client reads the block when it connects, so
  reconnect it after upgrading.
- **The Android launcher's source** is in `apps/android-launcher`: a phone's Home screen with dashboard
  previews beside your apps, the sky and the day's insight. It is a development build that you compile
  yourself; there is no released APK. Opened from the launcher, a dashboard fills the screen with no exit
  bar, since Android's Back already leaves it.

## 0.1.0-alpha.1 (15 November 2026)

The first public version.

### What is in it

- **The app.** An installable web app for a wall screen, a laptop or a phone: the sky of stars, corner
  cards, dashboards, a daily insight, an explorer with search, a reader for documents, Sources &
  settings, and named live screens that an AI client or another screen can send things to.
- **The engine.** A .NET service on Postgres with pgvector: the catalog, the relationship graph with
  "similar in meaning" links from a local embeddings model, dashboards, insights and one MCP endpoint
  with a token per client.
- **Your own stars with no account:** a Markdown notes folder, CSV files and PDF, text and Markdown
  documents.
- **MCP for your AI:** 29 tools by default, with `recall`, the memory tools, capsules and sharing
  behind settings that are off until you turn them on. Studio lets a client draft a dashboard live on
  one screen before it is saved.
- **Memories** (off by default): native memories with history, undo, trash, holds for suspicious
  writes, projects, due dates, loops, decisions, duplicates and contradictions, in the app, over MCP
  and from the terminal; import and export; an importer for a Second Brain export.
- **Optional adapters:** Nightscout, Garmin, Google Drive, a calendar, Second Brain and a local titles
  model. The CareLink plugin is a separate repository, not published yet.
- **The `rhythm` command:** `init`, `up`, `down`, `connect`, `doctor`, tokens and people, encrypted
  `backup` and `restore`, and `upgrade` with rollback, for sh and PowerShell.
- **Exposure recipes:** Tailscale, Cloudflare Tunnel and Access, OpenAI's Secure MCP Tunnel, a reverse
  proxy, and a TrueNAS guide.

### Safety changes made for this release

- `./rhythm down -v` is refused in a checkout that names no Compose project, where it would have
  deleted the default project's data, whichever install that was. A first `init` is refused while the
  default project already has volumes, unless you name the project.
- The engine refuses a `rhythm.yaml` key it does not know, naming the line and the nearest known key.
  A misspelt key used to be ignored without a word.
- `init --exposure cloudflare` asks for the separate host name that carries `/mcp` (`--mcp-host`) and
  writes an MCP address that works behind Cloudflare Access.

### Upgrading

Nothing to upgrade from. If you ran a pre-release checkout: run `./rhythm doctor` before `./rhythm up`,
since a key the engine used to ignore in `rhythm.yaml` now stops it at start with a message naming
the key.

### Known limits

See [docs/known-limits.md](docs/known-limits.md).
