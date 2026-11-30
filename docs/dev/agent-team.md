# Agent Team and Projects: the two starter pages for agent work

How the starter's Agents dashboard (Agent Team, starter version 16) shows a household's agents on one page, how the
Projects dashboard (starter version 5) gives Good to go, Close, the status menu, Add a note, Grill it and the tickets
agents filed, and what each of their controls writes. They build on
[agent-work.md](agent-work.md) (the words and the flows), [agent-sessions.md](agent-sessions.md) (T3 sessions and their
controls) and [dispatch.md](dispatch.md) (dispatch, notices and wake-ups). The pages are
`engine/src/Cli/Starter/agents.html` and `projects.html` with their manifests; the engine side is
`engine/src/Core/Connectors/Runtime/AgentTeam.cs`, `AgentTeamSettings.cs`, `AgentTeamClose.cs`, `AgentTeamStatus.cs`,
`AgentTeamNote.cs`, `AgentTeamGrill.cs` and `T3Questions.cs`, and `DashboardFeeds.cs` for the projects feed and the work
items' `close`, `status`, `note` and `grill`. The approved design is the clickable picture
[agent-team-mockup.html](agent-team-mockup.html) (invented data). A ticket opened in the app's Memories view has the same
controls but Good to go, through the same writes ([A ticket in Memories](#a-ticket-in-memories)).

## The page

The whole page sits on a galaxy (with a fixed field of faint stars). A header on every tab holds the summary (running,
needing you, at a usage limit, hand-offs to pick up) and **Pause dispatch**. Below it, five tabs (a tab list: from the
keyboard the arrow keys, Home and End move between them, and only the tab shown is in the tab order; on a phone they fit
one line down to 360 pixels wide):

- **Sky**, the default: the live map, then the levels below it, then the timeline (its orbit runs only while the Sky is
  the tab shown and the page is seen; its places come from the clock). The map is a solar system drawn edge
  to edge on the page: the orchestrator the sun at the centre, with its corona (its name above the sky, clear of every
  orbit, and under it its state, the open lead count and its observed model). The sun follows the connection in the dispatch summary. It is the orchestrator's own session: the
  session the sessions feed marks `dispatch.role: "orchestrator"` is never a moon of a project, its state is the sun's
  (a ring of its colour, pulsing amber when it needs you), and tapping the sun opens that session's view with the same
  controls any session has. With no orchestrator set the sun is drawn plain and says "no orchestrator set"; set, with its
  session not seen here (its T3 project not mapped), it says so. Each project a planet on a tilted ring of its own distance,
  slowly orbiting it (nearer the viewer a little larger and brighter); its leads and workers its moons, the project lead
  the larger moon with a ring of its own; Personal (sessions in the T3 project mapped to `agent-handoffs`) and Outside T3
  on the outer ring, where each branch a session outside T3 works is a dashed moon, red once a claim on it ran out with
  its ticket Active; a haze and twinkling dust behind. Running is green and shimmers, a usage limit blue, needs you
  amber and pulsing, stuck red (a lead held for a person too), idle grey, waiting on worker a teal ring; a session
  started by hand is a ring. The orbits are slow enough to tap, every star has a wide tap target, and with less motion
  asked for the sky holds still. At most six projects are drawn; every project is in the rows below. Tapping a planet
  drills into its project; tapping a moon drills into that agent or branch. A small "?" key beside the sky says what
  each colour means. The breadcrumb (Everything › a project › an agent) goes back up.
  - **Everything**: each project as one compact row (its agents, and how many tickets wait behind its project lead's
    question), Outside T3 (its branches, and how many claims ran out), **Archive all finished (n)**
    ([below](#archive-and-start-fresh)), "done this week", then the timeline.
  - **A project**: how many things there need you (a link that opens Needs you for it) and how many tickets wait behind
    its project lead's question; **Leads**: the project lead first, then each lead that answers to it (indented; one
    from before project leads "answers to the orchestrator"), each with its ticket, its target ("alpha · Model One ·
    xhigh"), and its state ("held: waits for a person", "waiting for a model until 15:20", "asking you a question for 14
    min"), then its workers and sessions, and "End or appoint a lead on the engine's host: rhythm dispatch end, rhythm
    dispatch appoint."; **Conflicts** of the last seven days in Rhythm's words only ("Conflict: <lead> with <lead> · with
    the project lead · 9 min", "… · settled by the project lead · 2 leads told", "… · across projects: with the
    orchestrator", "Release step: with the orchestrator"), never the words a lead gave; **Waiting**: approvals waiting for
    a lead or a model, and "N tickets wait behind the project lead's question to you" with **Answer it**; **Rules**
    ([below](#settings-from-a-page): a project dispatch works has them here whether or not it shows on Projects, and
    "Its leads run on" shows a saved pin that is none of its choices, a family or a removed target, as itself, so a save
    that does not touch it keeps it); its pipeline (Ready, Active, Review, done this week) and its latest verified
    delivery (the checks and evidence of its newest Done ticket's verified receipt,
    [work-layer.md](work-layer.md#receipts-and-report_work)).
  - **The orchestrator** (the sun): its state and dispatch's (mode, open leads, approvals waiting for a lead), the target it
    runs on, and its session as a row that opens it; with none set, "No orchestrator is set: approvals no lead can take
    wait. On the engine's host: rhythm dispatch orchestrator <thread>." Its own view is an agent's, below.
  - **An agent**: its role ("Project lead", or "Answers to <the project lead's ticket>" for a lead), ticket, model,
    permissions, **This turn** (how long the turn running now has worked, "working 4 min", from that run's own start, or
    "between turns"; never the thread's age), **Started** (the thread's own start, "Nov 26"), **Usage limit** when its last
    run failed on one ("its account or model is out of usage: back 15:20 UTC"), claim, state and T3 thread title, **Filed** when an agent filed its ticket ("By an agent",
    or "By an agent · approved on its own" while that approval is in force and not given back: the ticket's `filed`, or
    the work feed's `work.filed.auto`), then **Message** (steer: queued, then delivered once
    T3 shows it) with **Send**, and quiet links under it: **Interrupt** (the current run only; the ticket and claim
    stay), **Open in T3** and **Switch model** (the same thread; each target by its label, marked " · reserve" and " ·
    out until 15:20" when so), **Archive** (one tap with Undo, or **Archive…** that asks first) and, for the orchestrator
    and a lead, **Start fresh** ([below](#archive-and-start-fresh)). A personal session also has **Finish and leave a
    hand-off** (a message asking it to save an OPEN hand-off and stop). A control the engine would refuse is drawn without
    its button, with its reason ("Archive: This is dispatch's orchestrator: ...").
  - **Outside T3**: each branch a session outside T3 works (its project, the session holding it, its tickets, receipts
    and the last one's time), and under it each ticket: its state, "claimed until 16:05", "waiting for your check",
    "you marked it as not working", or, in red, "its claim ran out at 14:05 with the ticket Active · a session on this
    branch can claim it again"; then each claim on no such branch. "Rhythm sees sessions outside T3 through the claims
    they hold and the receipts they leave, and can't message or stop them." A branch's own view adds its check: "Waiting
    for you to check the work on <branch>", with **Go to the check under Needs you**, and its timeline. Controls: none.
    A branch that a session in T3 works (a session on the sky lists one of its tickets as its work, while a claim no
    session in T3 holds is on the branch too) is listed too, "a session in T3 works it", and its own view names that
    session in place of "Controls: none", with **Show** <that session>, whose own view has its controls. A claim of a
    session in T3 is never listed here, nor a branch whose only claims are such: a session Agent Team launched, while T3
    lists its thread, and a session whose claim's label names its thread
    ([below](#a-claim-of-a-session-in-t3)) are on the sky, with the ticket as their work.
  - **The timeline**: one list scoped to where you are, with the filters All, Dispatch, Activity and Hand-offs; the four
    newest, then **Show more**.
- **Tower**: the Sky tab with another picture. The same model (`agents()`, `projects()`, each session's state and lead
  exactly as the sky has them) drawn as a living tower of robots, and under it the same levels and timeline, drawn by the
  same code; a level chosen on one of the two tabs is the level on the other, and every link that chooses a level keeps
  the person on the picture tab last shown. The scene runs edge to edge on a phone, as the sky does, and the tower is up
  to 800 pixels wide on a wider screen (the scene up to 1,200). Top to bottom: the counts and when the feeds were read,
  with a "?" at their end that shows the key of what each pose means (the Sky's "?" and the Tower's share one state:
  the key open on one tab is open on the other); a sky of open
  milestones as constellations (up to two, three on a wide screen: one with a piece being worked first, then the newest;
  a star filled per piece done, "3 of 5" or "done ✓") and "N stars this week" (`doneThisWeek`); the roof, whose chimney
  smokes while a robot works and whose light sweeps amber while something needs you; the orchestrator's room on top
  (its robot, Sol, hovering by a board of each project's states; its state and model, open leads, approvals waiting,
  dispatch on or paused, or the words the sky gives when there is no session to show); then one block of floors per
  project in the sky's order, each under a sign with its counts by state: a bay per lead (the project lead first, a star
  on its flag, then each lead that answers to it), each a **lead's office**: the lead on its stage in a room of its
  team's colour as tall as all its team's rows, with a banner hanging down past them that counts its crew (a star on it
  for a project lead), and its workers at benches in rows that open onto the office, their floors in the team's colour
  (three benches to a row where the floors are under 560 pixels wide, four above; an empty bench after the last worker
  is drawn dim); a session started by hand with no team scarf and the sessions it started beside it, any other session
  in a bay of its own, a project whose every session is idle folded into a break room (at most four robots drawn, then
  "+N"; its sign opens the project's level, which lists every agent), and a lead with no session its stage and held
  words; Personal (a lock on its sign); Outside T3, each branch or claim an outline robot, red once a claim on it ran out
  with its ticket Active; under the tower, a slim base. Under each robot, its name and its state in the state's colour,
  then its ticket on at most two lines (a lead held, waiting for a model or asking you shows those words as its state);
  its role, model and times are on its card and in its label for a screen reader. Poses: working hammers at its bench (a lead holds a clipboard on its
  stage), its anvil's star growing with the time its current turn has run (time, never progress; "working 4m" under it,
  from the run's own start, never the thread's age); waiting on worker stands by, its
  lamp on; needs you waves under a "?" in an amber light; stuck lies on its back under a red light and a small rain
  cloud (a run that failed for any reason but a usage limit); usage limit charges, plugged in ("back 15:20" where Rhythm
  knows when its account or model has usage again); idle stands with grey eyes. A robot's name is the page's own, made from its
  thread's id, and a robot keeps its name while it is on the tower. **Tapping** a robot (or Sol) opens a small card
  beside it, never a dialog (a tap elsewhere, or Escape anywhere on the page, closes it; it opens above its robot when
  below would pass the tower or the screen, and is brought into view): its name, role, model, ticket, state and time (a working one's current turn), when its thread started, and at
  most four actions: **Controls** (its level below, brought into sight, with Message, Interrupt, Switch model and Open in
  T3), **Answer it** only when it needs you (Needs you for its project), **Open in T3** and **Open the ticket**. A
  floor's sign chooses that project's level (Outside T3's and the orchestrator's sign theirs). The level chosen is
  marked on the tower: its floor's sign, or a ring under its robot. Every tap target is at least 44 pixels down to a
  screen 320 pixels wide and works from the keyboard; after Controls the focus is on the view it brought into sight, and
  a refresh gives the focus back to the robot, sign or card action that had it. No live region speaks on a refresh; the
  constellations are one picture for a screen reader ("1 milestone: … 3 of 5; 4 stars this week"). **What moves**: only
  ambient motion that means something, and it means nothing happened: a working robot's hammer (with sparks where there
  is a mouse or trackpad), an arm waving under a "?" for you, a stuck robot's alarm light, the amber light sweeping, the
  chimney's smoke, the break room's catch and now and then a shooting star; the rest of the picture holds still. An
  event plays once, and only for a delivery whose feeds differ from the one before: a
  finished ticket (`doneThisWeek` or a milestone's done rose) as a star carried to the lift and fired from the roof
  into its constellation, a session arriving (a ticket capsule down the left tube to a lead's floor, then it rolls in)
  or leaving (it rolls to the lift). Nothing plays when the tab is first shown or shown again (the feeds of then are what
  the next delivery is compared with, so the first change after plays), on a redraw with no delivery (a tab, a level, a
  write's answer), across a delivery whose team or sessions feed could not be read, or with less motion asked for; no
  lead walks to its workers on a timer. It is drawn again only when what it shows changed: the clock's words change in
  place, a level chosen moves only its mark, and a delivery whose words are the ones drawn builds nothing at all (How
  fresh it is, below). The tower rests while unseen: no work at all (no model built, no
  animation, frame, timer or canvas) while another tab, the card or a hidden document is shown, and no animation, frame
  or canvas while it is scrolled off the screen. Light enough for a phone: at rest it makes no frame of its own (its few
  animations run on the compositor, none with a filter), its one canvas covers only the scene on screen at most 2 pixels
  to a CSS pixel and has no size while nothing flies, and its far stars are a pattern drawn once. Measured as a phone
  (412 by 915, pixel ratio 3, the processor slowed six times) on 40 robots: 15 to 45 ms of main-thread work a second at
  rest (most of it a shooting star's one frame now and then), about 75 layers, no canvas, and nothing at all on another
  tab or off screen. It reads the page's fourth feed, `milestones` (open work items of
  type feature: `{work: true, workType: "feature", state: {not: [done, cancelled]}, status: {not: [deprecated]}}`, at
  most 60; the tower keeps those with `work.dependencies.total` above 0, as Projects does). With that feed unreadable it
  draws without constellations and says so in one quiet line; a team, sessions or work feed it cannot read is one line
  with its reason.
- **Needs you (n)**: first each question an agent asked in its own thread, longest waiting first
  ([below](#questions-in-a-thread)); then each check a person must run ([below](#checks-on-needs-you)), with **Mark
  completed** and **Didn't work**; each Ready ticket waiting for approval (**Approve** opens the Projects board, where
  approvals are kept; with no board, "Good to go is given on the Projects board, and no board is set: rhythm dispatch
  configure --board <id> on the engine's host."); and each session T3 holds a request of that Rhythm can't list or
  answer, such as a permission approval (**Open in T3**). Then, under a heading of its own, **Yours to close (n)**
  ([below](#yours-to-close)): each ticket in Review that is yours to close, milestones included. Opened from a project,
  it shows that project's only, with **Show all**. Its count, the summary's and the card's "need you", a project's "N
  need you" link and its planet (amber, "needs you" on its row) count every one of these, the tickets to close too.
- **Pick up where you left off (n)**: the hand-offs by their subject (without "OPEN hand-off from ...:"), each open,
  picked up (by whom, until when) or done, with **Continue in T3** and the quiet links Copy (for another app) and Done.
- **Models (n out of usage now)**: the model pool and its limits ([below](#the-models-tab)).

Sections are a heading and rows with thin dividers; each row has one main action, a pill, and quiet text links for the
rest; the tabs and the timeline's filters are segmented controls; on a phone, padding and buttons are about half a
desktop's.

**The palette** follows the app: the night sky when the app shows the page dark, a pale dawn with the same bodies and
colours of state when it shows it light (`prefers-color-scheme` in the page's frame). One constant at the top of the
page's script, `ALWAYS_DARK`, keeps the night sky whatever the app shows; the starter ships it `false`. The app's frame
is dark today, so the page shows the night sky until the app has a light theme. The Tower tab is a night scene in a frame
of its own whatever the palette (its colours of state are the night sky's); the page around it follows the palette.

**What an agent is doing.** *Needs you* only when its ticket has an open check or waits for approval, or T3 holds a
request of it for a person (`pendingRequests`: its questions and any permission approval). T3's `waiting` with work of
its own still running (a background task, a thread it waits on, a child session that runs) is *waiting on worker*; any
other `waiting`, a completed or stopped session is *idle*. A session whose last run failed is *stuck*, unless it failed
because its account or model hit a usage limit: then it is at its *usage limit* (a normal, temporary pause), by the
sessions feed's `limit` ([agent-sessions.md](agent-sessions.md#the-sessions-feed): Rhythm's own reading of T3's error for
that run), with when usage is back where Rhythm knows it. A working session's time is its current turn's, from that run's
start (`runStartedAt`), never its thread's age. A dispatched worker is named by its ticket's title; its T3 thread's title
shows only on its own page.

**How fresh it is.** A change in T3 (a session starting, stopping or asking) shows in about 15 to 30 seconds while
the page is open and on screen. The app reads an open dashboard's feeds again every 15 seconds when its version reads a
`team` or `sessions` feed (`refreshFor` in `app/src/useDashboardVersion.ts`; the reader, a panel, a screen and the
launcher's reader alike), and every two minutes for every other dashboard; nothing is read while the page is hidden, a
beat whose last read is still under way is skipped, and the look for a newer version of the page stays at two minutes.
Home's and the launcher's cards keep their five minutes. Those reads are what tell the engine someone is watching: for
90 seconds after a read in full of either feed it observes T3 every 15 seconds instead of each minute, a quick pass that
reads only what moved ([agent-sessions.md](agent-sessions.md#observing)); with nobody watching it goes back to once a
minute by itself, so T3, which runs on your own computer, is asked more only while someone looks. A screen that shows
Agent Team all day keeps it watched. Dispatch, its notices and the checks stay once a minute. The page compares each
delivery with the one it drew, without the times that move on every read and draw nothing (`asOf`, `observedAt`,
`checkedAt`): when the words and Allow edits are the same, it builds and draws nothing (Tower and Sky alike) and only the
Tower's "as of" moves on; once a minute such a delivery is drawn in full all the same, so durations and "since" words
move on, in place. A changed delivery draws as before and plays its move. Measured as a phone (412 by 915, pixel ratio
3, the processor slowed six times) on 40 robots, a delivery every 15 seconds: one with the same words takes 12 to 38 ms
of the main thread (version 12 drew the whole page each time, 36 to 127 ms), the minute's full draw 44 to 115 ms, so
the deliveries cost about 130 ms a minute instead of 260 to 310; the main thread over three minutes, 39 to 51 ms a
second, is as before within that machine's noise; no canvas at rest, about 1 ms a second on another tab. A change of
floors draws in 250 to 690 ms (240 to 420 before): the most after a quiet spell, when the drawing code has run less
often. A live push from the engine to the page would bring a change at once; it is for later.

**An answer** waits five seconds before it is sent, in a small toast with **Undo**; Undo takes it back before anything
is written. Every outcome shows as a toast that goes by itself (a refusal stays a little longer), on as many lines as
its words need. A tab in words of one's own is sent as a space. The app shows no notice
of its own for a session or team write, and its Allow edits text says what each does.

**The card.** In a corner of Home or on the launcher the page draws only its card, with no controls and nothing to
scroll: its counts first, "N running · N need you · N to pick up", and "N out of usage" when any target is out now, over
a tiny sky with the orchestrator's glow and a planet for each of the first projects (amber where something needs you).
It fits the compact and tall shapes and a launcher tile of 150-200 pixels. Tapping it opens the page. The page opts into
the launcher's own preview with the app's marker, `<meta name="rhythm-launcher-preview" content="1">`, which the
launcher reads only at the very start of the saved page: the starter puts it first, before the shared style
(`StarterWorkspace.Draft`).

Every control uses a declared write and works once someone turns on **Allow edits** for the dashboard; with it off, the
controls are drawn but not used, under "Edits are off for this page, so its controls are shown but not used. Turn on
Allow edits to answer, pause, steer, change models or pick up." Each asks with the revision the page read, so a page
that is out of date is refused and told to reload; an action that goes to T3 carries a request id made once, so a
second click is the same action.

## The Models tab

The pool of the T3 dispatch runs on (`team.models`), in its order: one row per target with its number (a pin-only
target has none), its name, T3's names for its account and model, and chips: "reserve: used only when the others are
out", "pin only: used when something is pinned to it", "out until 15:20 · T3 said" (or "from its error", "a guess",
"marked by you"), "T3 doesn't offer it now", or "has usage". With no pool saved: "No pool saved: Rhythm builds one from
what T3 lists. Mark your last-resort account as reserve, then save."

Where the page may change it (`models.editable.ok`): **↑** and **↓** to reorder, an effort select (the efforts T3 lists
for that model), **Reserve** or **Not reserve**, **Remove**, **Add a target** (an account and model T3 offers, a name,
an effort), **The orchestrator runs on** (a target, a family, or the pool's order), and **Save the pool**. Nothing is
sent until Save; **Discard changes** goes back to the saved pool. Otherwise the rows show without their controls, with
the reason and the command for the engine's host (`rhythm dispatch pool set < pool.json`).

**Usage limits**: one row per live limit, the target's name (or the account, "every model"), until when in the
install's time zone and where the time came from, with **Clear**; and **Mark <target> out until <time>**. Allow edits
is enough for these: page settings are not needed. Under them: "When every model is out, work waits and this page shows
until when. Nothing else alerts you.", or, while it does, "Every model is out of usage: work waits until 15:20. Nothing
else alerts you."

**Recent moves**: the newest moves of that T3's threads (`models.moves`), each a time, a dot of its tone and the words
the timeline gives the same move, after the name its agent has on the sky ("Fix cart totals: switched by hand to alpha ·
stays until it next runs out"; a move of the orchestrator names itself: "Orchestrator set to steady"), with **Open in
T3** on its thread. With none: "No thread has moved to another model yet." It is a list, with no control.

## Who sees what

Visibility follows Rhythm's scopes ([memory.md](memory.md)): the feed holds only the tickets, hand-offs and activity
lines of subjects the reader reads. With per-person scopes off, everything shows; with them on, a private hand-off shows
only to its owner. A question shows only to a reader of its T3 connection, and its ticket only to a reader of the ticket
(else the row names T3's title for the thread). The pool, the limits and a project's rules show to a reader of their T3.

## The team feed

A dashboard declares `{name, kind: "team"}` (no star, no other member; such a dashboard may name no star). It needs the
connector host, like the sessions feed. For its reader it holds:

| Member | What |
|---|---|
| `dispatch` | dispatch's summary for one T3 ([dispatch.md](dispatch.md#what-the-views-show)) and `pause: {ok, reason}`: whether a person may pause or resume it here |
| `board` | the Projects board where Good to go is given (`{id, graphId}`), or null |
| `decisions` | each open check a person must run on an unfinished ticket: `{work, graphId, revision, state, project, title, key, question, owner, reason, resumes, canAnswer, whoAnswers, action, lead, source, commitment, options}`; `whoAnswers` is null when the reader may answer it, else who can ([below](#checks-on-needs-you)); `options` are always A Completed and B Didn't work, `action` always true; `source` is `engine` (the ship check), `agent` (a lead's check) or `outside` (the person's check of work a session outside T3 closed, `lead` false: no lead follows it and its answer wakes none) |
| `questions` | each request T3 holds in a thread Rhythm observes, longest waiting first, at most 50: `{connection, thread, request, role, title, project, work, graphId, since, link, items, answerable, reason, ticketsBehind}` (`ticketsBehind`: for a lead, how many of its tickets wait behind the question, [dispatch](dispatch.md#work-behind-a-question); null for another role); `items` are its parts (at most 4), each `{header, question, options: [{label, description}] (at most 8), multiSelect, allowsText}` |
| `ready` | Ready tickets that could be picked up and have no approval in force |
| `handoffs` | the newest 40 notes of `agent-handoffs` tagged `handoff` or starting OPEN or DONE (not the activity log): `{id, revision, private, title, from, kind, state, by, how, until, thread, pickedAt, updatedAt, text}` |
| `personal` | where Continue in T3 starts a session and on which model: `{ok, state, reason, connection, project, model}`; `state` is `not_ready`, with why, when no T3 project is mapped to `agent-handoffs`, it can't launch, its sign-in is below Full access, or no model can run |
| `outside` | live claims on tickets that are no dispatched claim, no claim on a ticket a launch from Agent Team started in a thread T3 still lists, and no claim whose label names one live T3 thread ([below](#a-claim-of-a-session-in-t3)), with the label's session and agent, the branch of its open lane outside dispatch (`lane`), the label's agent part (`client`), whether a work hook gave the label (`hooked`: it starts `Outside/`), and the receipts under this claim (`receipts`, `lastReceiptAt`) |
| `outsideStopped` | hooked claims that ran out in the last seven days with their ticket still Active and nothing moved since, newest first, at most 20: `{work, graphId, title, project, label, session, agent, lane, ranOutAt}`; a new claim ends the entry ([work-layer.md](work-layer.md#outside-t3)) |
| `outsideLanes` | the open lanes dispatch does not work, newest first, at most 20, leaving out every claim of a session in T3 (one Agent Team launched while T3 lists its thread, and a live one whose label names one live T3 thread) and a lane with no other claim, live or ran out: `{branch, project, openedAt, tickets: [{work, graphId, title, state, check, claimedUntil}], claims: [{work, label, session, agent, hooked, until}], receipts, lastReceiptAt, ranOut: [{work, at}]}`; `check` is `open` (waiting for your check) or `notWorking` (you answered Didn't work) |
| `leadership` | one entry per project with an open lead, a waiting approval or a conflict of the last seven days: `{project, leads: [{id, thread, title, projectLead, reportsTo, state, held, heldWhy, waitingUntil, asksOwner, asksOwnerSince, ticket, tickets, target}], escalations: [{id, at, about, from, fromTitle, other, otherTitle, recipient, with, state, settledAt, settledBy, told}], waiting: [{work, graphId, title, since, until, untilText, why}]}`; `heldWhy` and `why` are fixed words ("waits for a person", "no lead yet", "waits for a model"), `with` Rhythm's words for where a conflict went, `state` `open`, `settled` or `closed` |
| `models` | the pool of the T3 dispatch runs on: `{connection, auto, revision, targets: [{name, instance, instanceLabel, model, modelLabel, effort, efforts, option, reserve, ownReserve, pinOnly, offered, passedOver: {at, atText, why} or null, limit: {until, untilText, from} or null}], reserveInstances, orchestrator, orchestratorOn, offer: [{instance, label, family, usable, models: [{id, label, efforts}]}], limits: [{target, instance, instanceLabel, model, until, untilText, from, setBy}], waitsUntil, waitsUntilText, editable: {ok, reason}, moves}`; `revision` is the saved pool's `savedAt`, null when none is saved; `option` is the effort option a saved target names (null when none); `reserve` is true when the target or its account is kept for last, `ownReserve` when the target itself is, so the page saves back the pool as `pool set` reads it, nothing lost; `moves` are that T3's newest moves, at most 8, each the timeline's own row for the move (`{at, kind, project, thread, work, who, tone, text, link}`), read apart from the timeline so its bound of 120 rows never pushes one out |
| `activity` | the agents' activity lines: memories tagged `agent-activity` and the lines of the ACTIVITY log |
| `projects` | each project shown on Projects: its pipeline counts and newest title per state, its latest delivery, and its `rules: {ship, autoApprove, lead, mode, editable: {ok, reason}, targets}`; and each project in `leadership` that is not shown on Projects, by its slug, with its rules and an empty pipeline |
| `doneThisWeek` | how many tickets reached Done in the last seven days |
| `timeline` | dispatch's log (its events, decisions and notices), session actions, the model pool's moves, activity and hand-offs, newest first, at most 120. Entries contain `{at, kind, project, thread, work, who, tone, text}`. Every dispatch event has Rhythm's own words ("Appointed project lead", "Raised a conflict", "Settled a conflict", "Stopped on a usage limit · resumes in the same thread", ...), never an event's raw name. A routing entry can include a `link` to the acknowledged destination in T3 and its observed run status. A move is on its thread: a stop continued on another target, a thread moved off a limited target or back, the orchestrator set to its pin, a switch by hand, or (tone `limit`) a thread that waits for usage with the time in the install's time zone ([model-pool.md](model-pool.md#what-a-person-sees)). Work a session outside T3 did under a work hook's label is kind `activity`, with its ticket as `work`: `Receipt on <branch>`, `Verified on <branch>`, `Branch merged on <branch>`, `A check for a person`, `Closing report on <branch> · waiting for your check`, `Waiting for you to check the work on <branch>`, `Checked by you · Done` or `You marked it as not working`, and `Claim ran out with the ticket Active on <branch>`, each followed by the ticket's title. A filing (`dispatch_handoff` op `file`, migration 117) is `Filed a ticket it found` or `Filed a bug it found · approved on its own`, with its ticket as `work`, and a refused one `A finding was not filed · <the finding's first line> · <why>`, so the finding of an orchestrator at a project's limit is in the log |

Only Rhythm's own words, T3's titles and what the reader reads already, plus the words of a question while T3 holds it
(never kept): never a message, a transcript or the reason a lead gave for a conflict. A question's words go to a person
only: a reader that is not the app's own (an AI client reading the feed through Rhythm's dashboard tools) gets each
question with `items` empty, `answerable` false and the reason `A person answers it on Agent Team or in T3.`

## A claim of a session in T3

A session in T3 that claims a ticket with the label the shared instructions give, `<session title> - <agent>` (the owner's
own sessions, and one that manages others), is that session's, not Outside T3's. Rhythm ties a claim to a thread only by
its label: a plain label (no `T3 dispatch/…`, no `Outside/…`), split at its last " - ", whose session part is the title of
**exactly one** live T3 thread the reader can see: observed, not gone, not archived, on a T3 connection the reader reads,
compared in the case as T3 keeps it after taking `|` and `:` out of both (the shared instructions take them out of the
label), making each run of spaces one and trimming, so a thread titled "Build | Rhythm: tower" has the claim labelled
"Build Rhythm tower - claude-code", and two threads whose titles differ only by those characters have one title. Its
agent part must not name another agent than the thread runs, when both can be told: the agent part's family and the
family of the thread's driver (the driver T3's kept offer, else the saved pool, gives the thread's provider), each by the
model pool's family rule ([model-pool.md](model-pool.md): `claude-code` and `claudeAgent` are `claude`), disagree only
when one is `claude` and the other `codex`.

Such a claim leaves `outside` and `outsideLanes` (a branch whose only claims are such is not listed), and its ticket is
that session's work in the sessions feed ([agent-sessions.md](agent-sessions.md#the-sessions-feed): source `claim`,
evidence "Claimed as <label>"), so the session's moon, its robot on the Tower, its view and its controls show it, once.
The claim stays outside T3 when no live thread has that title, when the thread is gone or archived, when the label is a
work hook's (`Outside/<tag> - <client>`, even if a thread has the same name), when its agent part disagrees with the
thread's driver, and when **two or more** live threads have that title: Rhythm can't tell which of them holds it, so it
names neither (give each session its own title). `rhythm dispatch status` counts the same claims on its Outside T3 line:
"N live claims outside T3 (M labelled Outside/)". The title is evidence for the page only: it moves no ticket, approval or
claim, and gives no session another's controls.

## Questions in a thread

**One way to ask.** An agent that needs the owner asks in its own thread with its question tool, one question at a
time, and ends its turn; never on a ticket, in a report or in a memory. The lead's brief, the wake texts, the
orchestrator's instructions, the tool descriptions and the instructions every client is served all say so. An agent
with no question tool ends its turn with the question as its last line, and it is answered in T3. An agent outside T3
asks in its own session the same way, and the person running it answers there: Rhythm shows nothing of it.

**What T3 holds.** T3 keeps the question as a pending user-input request of the thread, and the agent's turn waits on
it. Its sessions feed count `pendingRequests` covers these and permission approvals alike. `t3_pending_request` lists the
pending questions of a thread (approvals are not listed), reads one, and answers one.

**The minute read.** Each minute's observation already reads the threads whose state moved, that run, that changed
lately or that hold a request, and each recent thread once after the engine starts ([agent-sessions.md](agent-sessions.md#observing)),
and while someone watches Agent Team each quick pass between reads those whose state moved, that hold a request or
that stopped lately, so a question shows within about 15 seconds:
T3 gives the count of requests a thread holds on that read, not on its list item. Once the listing is recorded, only
the threads with a count above zero are asked which questions they hold (`list`), at most 20 a pass, the longest
waiting first, at most 4 requests each; a question seen for the first time is read once (`read`). A thread with nothing
pending costs no call. A question leaves Needs you when T3 no longer lists it (answered or withdrawn in T3, its turn
interrupted, its session lost), when its thread is gone, archived away or unmapped, or at once when it is answered from
Agent Team. A failed read keeps what the thread had; a T3 that does not answer ends the pass for that connection at its
first unanswered call, every thread keeping what it had. A T3 server without the tool shows each pending request as one
T3 holds.

**A snapshot, not a record.** What the read found is kept in the engine's memory only, replaced every pass, lost on a
restart and rebuilt from T3 by the next pass. It is never written to the database and never the source of truth: an
answer is always checked against T3 itself. Rhythm keeps no question or answer of its own. "Since" is the thread's update
time at the pass that first saw the question (T3 gives no time for it).

**How the page draws one**: who asks (Lead, Project lead, Worker with "Its lead may answer it first.", Orchestrator,
Personal session, Session), its ticket and project, how long it has waited, and for a lead "<n> tickets wait behind this
question". Then each part with its header and words: one choice as option cards (radios), several choices as check
boxes, and, where T3 takes words of one's own (`allowsText`), a box "Or answer in your own words" under the cards (or
alone, for a part with no options), up to 2,000 characters. **Confirm** (or **Confirm all three**) is enabled once every
part has an answer (two parts: **Confirm both**); typing words clears that part's choice, and choosing clears its words.
A part T3 marks optional still takes an answer here, or the question is answered in T3: the page does not use T3's
`required: false` or `initialAnswer`. **Open in T3** is on every
question; without a link (no environment id, or an app address that is not https) the row says `Answer it in T3.`

**Answerable here** is a request of up to four parts, each with up to eight options, several choices or words of one's
own where T3 takes them, on a connection whose server lists the tool, whose sign-in allows actions (not Read only) and
whose actions are on, with T3 usable, Rhythm's view fresh and the session still there, and not a session at Full access
under a sign-in below it (`Needs a Full access sign-in: …`, [agent-sessions.md](agent-sessions.md#the-sign-ins-level)). Unlike a session's
controls, no claim on the session's work and no earlier action on it stops an answer. Anything else shows its words, the
reason and Open in T3, and is answered in T3: a request too big for the page (more than four parts, more than eight
options in one), the connection's or session's reason as for its controls, and a permission approval or a request not
read yet (no question row: the session's row says `T3 holds a request Rhythm can't answer here (n)`).

**The answer.** The page's `answer` write takes `{connection, thread, question, answers, request}`: the T3 request id
the feed gives, one answer for each part in order (`{choice: n}` for one choice, its place from 0; `{choices: [n, ...]}`
for several; `{text: "..."}` for words of one's own), and the action's own id, made once per question and its answers.
`choice` alone is still taken for a request of one part. The engine checks the connection, the mapping and the reasons
above, reads the question again from T3, checks each answer against its part (in words that name the part: "Part 2
takes one or more of its choices (choices).", "Part 3 takes no answer in words: choose one of its options.", "An answer
in words is at most 2,000 characters."), records the action in `agent_actions` (verb `answer`, T3's request id as
`question`, a fingerprint of the answers and never their words), then sends it once with `respond`: for each part, the
option's value when T3 gave one (else its label), the list of them for several choices, or the words. T3 applies it as
it answers, so the action is confirmed at once and the thread carries on. What the owner sees:

| Outcome | Toast |
|---|---|
| sent | `Answer sent · <thread title> carries on` |
| answered already, in T3 or from another page | `This question was already answered, in T3 or from another page. Nothing was sent.` |
| the turn ended first (T3 says the request was cancelled or expired, or no longer has it) | `The agent's turn ended before your answer, so T3 no longer waits for it. Nothing was sent.` |
| the thread is gone | `T3 no longer has this session. Nothing was sent.` |
| T3 unreachable before sending | `T3 can't be reached now. Nothing was sent; try again.` |
| T3's answer lost | outcome unknown: `Rhythm checks within a few minutes and never sends it again.` |
| T3 refuses it for another reason (the question stays) | `Not answered: <T3's words>`, on the page only; the record keeps `Not answered: T3 refused it (<T3's code>).` |
| an answer already on its way | `An answer to this question is already on its way from Agent Team. Nothing was sent twice.` |

**Never twice.** The page keeps one request id per question and answers while the outcome is open, and a confirmed
answer hides the row; the same request id answers from its record and sends nothing; migration 103's unique index
`agent_actions_answer_once` lets only one requested, queued, unknown or confirmed answer exist per question (a refused or
failed one frees the place); and T3 itself refuses an answer to a request no longer pending. `respond` takes no request id
of its own, so Rhythm never retries it: a lost answer is settled by reading. Two minutes after it was sent, an answer
whose outcome is unknown is checked with `list`: T3 no longer listing the question confirms it; still listed, it is
refused `not_delivered`, and the owner answers again (the page's next Confirm is a new action). Nothing T3 says in its
own words is stored.

**A session launched for a ticket** (from Agent Team, or Projects' Grill it) asks as a Session, with that ticket and its
project: the confirmed launch names it.

**Codex.** Both of Codex's question forms reach T3 as pending requests and are answered the same way; one delivered with
its final message is answered by T3 as a new message, which starts a new turn. A Codex agent that asks in plain words
holds no request, and Rhythm, which reads no messages, shows nothing: it is answered in T3.

## Checks on Needs you

A check is something a person must run, kept as a receipt of the work layer
([work-layer.md](work-layer.md#checks-a-person-runs)): a lead's check (`report_work` with `kind: "check"`), the **ship
check** the engine raises for a lane whose verified tickets wait for the owner to merge and deploy, and the person's
check of work a session outside T3 closed. They all look alike: the ticket, the check's action, who owns it, why, and
what follows ("Afterward · ..."), then **Mark completed** (answers A, Completed) and **Didn't work** (answers B), each
after five seconds with Undo. The check of outside work names the session ("A session outside T3 (Outside/3f9a12c0 -
Claude Code) finished it. Outside work has no lead, so you check it."). Who answers is `work_answer_check`'s rule
(migration 110), which the feed's `canAnswer` reads too: an app login. With memory scopes off, every install's default,
the household is one reader and its shared app login speaks for no person, so it answers every check, whoever the check
names. With scopes on, any app login answers a check addressed to `household`, and only the named person's own app login
one that names a person. A check the reader may not answer is drawn with its buttons unused and the words who can
(`whoAnswers`): "Only Alex can mark this check, signed in as themselves.", or, for a reader that is no app login, "A
person marks it on Agent Team."

A check has its own id (the card's key). The `answer` write `{work, decision, choice: "A" | "B", revision}` checks that
id and the ticket's revision, records the answer on the receipt and wakes the lead that follows it, in one transaction;
nothing is appended to the ticket. Repeating the same answer is safe; any other letter is refused ("Choose A (Completed)
or B (Didn't work)"). A ship check answered Completed makes its lane's verified tickets in Review Done and the lane
merged; the check of outside work answered Completed makes the tickets its closing report names Done. Didn't work moves
nothing: work that is not right goes back through a new closing report. A later report can retire an obsolete check by
its id with `supersedes`. A check can name an open commitment in the same scope (`commitment`), which opens under its
own permissions.

## Yours to close

Some tickets wait in Review for the owner alone: no check is open on them, no session holds them, no lead still has to
verify them and no piece of theirs is still open. A milestone whose every piece is done is the usual one (it never raises
a check: it stops at Review for the owner), and so is a ticket a session moved to Review by hand. Projects offers
**Close** on each ([below](#projects)); Needs you lists the same tickets under **Yours to close (n)**, after the checks,
so work that waits only on the owner is on the page the owner watches.

The page reads them from its own `work` feed (Ready, Active and Review work items, at most 200): each ticket in Review
there carries the Projects card's `work.close` (`{ok, reason, revision, since}`, `work_owner_close_refusal`, migration
111), and the page lists those with `ok` true, longest waiting first. Each shows its project and title, how long it has
waited (`since`: when it entered Review this time, the first revision of its newest unbroken run in Review, so a note or
a priority since leaves it as it was, and a ticket that left Review and came back counts from its return) and the card's
own words: "It waits in Review for you to close." or, for a milestone (a feature that depends on other work), "Every piece
is done: close it with one line on what it delivered."; then **Close** and **Open the ticket**. **Close** asks for one
line on what it delivered ("What did it deliver? One line, kept as its summary."; Enter sends, Escape puts it away, as
**Cancel** does); **Close it** waits five seconds in a toast with **Undo** (which gives the line back), then sends the team
write `close` `{work, revision, summary}` with the revision the page read, the same write and the same refusals as
Projects' Close (`AgentTeamClose.cs`). Taken, it leaves the list at once and stays out until the feed has it out of
Review; refused, the toast says why in the engine's words and the line comes back.

A ticket in Review that is not yet yours to close stays out: its open check already shows under Needs you (once, as its
check), and a live claim, a lead still to verify or a piece still open each speak for it elsewhere. The counts follow the
list: Needs you's count, the summary's and the card's "need you", a project's "N need you" link and Needs you opened from
it, and the project's planet and row ("needs you") all count these tickets. With edits off the list is drawn, its
**Close** unused.

## The team writes

A dashboard declares one write per verb: `{name, kind: "team", verb}`. No Undo: each has its own record. A team write
names no star, like a session write, so save_dashboard and the studio take a page whose only feeds are team, sessions
and memories.

| Verb | Change | What it does | Refused when |
|---|---|---|---|
| `answer` | a question's `{connection, thread, question, answers, request}`, or a check's `{work, decision, choice, revision}` | a question: sends the answers back to the thread that asked, once ([above](#questions-in-a-thread)); a check: records A or B on its receipt and wakes the lead that follows it ([above](#checks-on-needs-you)) | a question: see above; a check: the ticket isn't one the reader reads, or is finished; the revision is not the ticket's now; `decision` is not the check's id; the check is answered or obsolete |
| `dispatch` | `{mode, connection?}` | `paused` or `on` for every project of the T3 named (or the only one that dispatches); a pause drains: running work goes on, nothing new launches, wakes or moves | dispatch is off there (an operator's `rhythm dispatch resume` turns it on); more than one T3 dispatches and none is named |
| `handoff` | `{note, revision, how, request?}` | `t3`: picks it up and launches a session in the personal project at full access, on the model pool's first target that can run, told to read the note itself (its words never travel in the message); `copy`: picks it up for the person, who copies its context for another app; `done`: closes it | the note isn't a hand-off the reader reads; the revision is not the note's now; it is picked up already (until its hand-off pickup runs out) or done; for `t3`, no request id, or no personal project that can launch |
| `pool` | `{connection?, revision, pool}` | saves the pool: `pool` is exactly what `rhythm dispatch pool set` reads, `{targets, reserveInstances, orchestrator}`, checked against what T3 lists as pool set checks it; the summary carries its warnings ("Pool saved: 4 targets, spare kept for last.") | the page may not change settings ([below](#settings-from-a-page)); `revision` is not the saved pool's now ("The pool changed since this page read it. Reload, then try again."); the pool does not parse or does not check ("Nothing was saved: ...") |
| `limit` | `{connection?, target, until}` or `{connection?, target, clear: true}` (or `instance` and `model` in place of `target`, `model` `*` for every model of the account) | marks a target out of usage until a time, or clears its limit ("beta marked out until 18:00 CET.", "beta's limit cleared.") | `until` has no offset, is past, or is more than 14 days away; the target is not the pool's |
| `rules` | `{project, ship?, lead?}` | a project's ship rule (`true`: its lead may merge and deploy without asking) and its leads' pin (`model:<target>` falls back, `model-require:<target>` waits for it, `""` the pool's order) | the page may not change settings ([below](#settings-from-a-page)); another T3 dispatches the project, or none does; the target names nothing in the pool; neither is given ("Change ship or lead.") |
| `close` | `{work, revision, summary}` | Projects' Close ([below](#projects)), and Close under Needs you on Agent Team ([above](#yours-to-close)): a ticket in Review that is the owner's to close becomes Done, with `summary` (one line, at most 280 characters) kept as its summary, as a person through the app (`work_owner_close`, migration 111; history `work_changed`, client `Projects Close`) ("Closed <title>: Done.") | the login is not the app's ("A person closes a ticket from the app"); the revision is not the ticket's now; no line; and in the words its card's `work.close.reason` gives ([below](#projects)) |
| `status` | `{work, revision, state, summary?}`, or `{work, revision, delete: true}` | Projects' status menu ([below](#projects)): a person's own change, which always goes through. First it ends the work on the ticket, in the same transaction (`work_owner_state_end`, migration 112): an approval in force that was ever handed to a lead is withdrawn as `rhythm dispatch end <ticket>` withdraws one (its untold notices closed, its lead told once by a `withdrawn` notice, dispatch's log recording `ended` with the reason "Set to Ready on Projects."); with Done, Cancelled or delete, an approval never handed goes too; any live claim ends (`work_released`, cause `person`); every check still open on the ticket (a ship check, a lead's check, the person's check of outside work) is closed by one receipt of the engine's that supersedes it, and a closed check that covers other tickets too (a lane's ship check over the lane's other verified tickets in Review, the person's check of outside work over the other tickets of its closing report still in Review) is raised again, the same check, on the first of them (`work_owner_state_cover`), so they stay under Needs you and its Mark completed moves them. Then `state` is set as the app (`work_owner_state`; history `work_changed`, client `Projects status`), with `summary` (one line, at most 280 characters) for `done` or `cancelled`. Back to Backlog or Ready, the ticket leaves its open lane (the lane finished when that empties it, so a new worker claims it on a branch of its own, and an agent's `update_work` moves it again), and an agent's assignee (an agent's label, no person) goes once no live claim and no approval in force are left, whatever the change ended, so a reopened ticket is nobody's and Good to go takes it again. `delete` ends the same work, cancels the ticket as `cancelled` does (summary "Deleted from Projects"; one already Done or Cancelled keeps its state), so a lane, a check or a lead reading it sees a cancelled ticket, then puts it in the trash with its links as the app's forget does (`work_owner_state_delete`), where Memories brings it back, Cancelled, for 14 days. ("Set to Ready: <title>. Its lead's work ended, and the lead is told; the session's claim ended."; while dispatch is paused or off, "...and the lead is told when dispatch resumes"; "Cancelled and moved to the trash: <title>. Memories brings it back for 14 days.") A state it has already answers `unchanged` and ends nothing. | the login is not the app's ("A person changes a ticket's status from the app"); the revision is not the ticket's now ("The ticket changed since this page read it (revision <n> now). Reload, then change it again"); a state that is none; Done or Cancelled without its line, or a line with any other state; `delete` with a state or a line; and in the words its card's `work.status.reason` gives ([below](#projects)) |
| `note` | `{work, revision, text}` | Projects' note ([below](#projects)): `text` (a few lines in the person's own words, at most 1000 characters) is added to the ticket memory itself as a dated update, as `append` adds one, by a person through the app (`work_owner_note`, migration 113; history `appended`, client `Projects note`); when dispatch has a lead on the ticket, that lead gets one `note` notice ([dispatch.md](dispatch.md#the-inbox-and-wake-ups)). "Note added to <title>. <whom it tells>" | the login is not the app's ("A person adds a note from the app"); the revision is not the ticket's now ("The ticket changed since this page read it (revision <n> now). Reload, then add the note again"); no words or more than 1000 characters; a ticket the reader doesn't see now (one held for review included: "That work item isn't here."); a note that would hold the ticket for review (its words screened, or the ticket past its size), which is not saved, so a note never stops the work on a ticket ("Nothing was saved: this note would hold the ticket for review (<why>), and a held ticket stops the work on it. Say it in other words.") |
| `grill` | `{work, request, retry?}` | Projects' Grill it ([below](#grill-it)): a T3 session on a Backlog or Ready ticket no agent works and nobody approved, its first message the install's grill prompt with the ticket's id put in, launched through the session write `launch`'s own path on a lead's model ("Grill started in T3 on alpha: its questions show under Needs you on Agent Team."); while a grill of the ticket is starting or running, answered with that one (state `unchanged`) | the login is not the app's ("A person starts a grill session from the app."); no request id; Grill isn't set up; and in the words its card's `work.grill.reason` gives ([below](#grill-it)) |

A verb this list doesn't have, the old name included, is refused with the list: "A team write's verb is answer,
dispatch, handoff, pool, limit, rules, close, status, note, grill."

`handoff_pickups` holds a hand-off's state, one row per note: `picked_up` (by which session or person, how, the
connection, launch request and thread, and until when: 24 hours) or `done`. A hand-off pickup that ran out leaves the
note open again; a note whose first word is DONE is done whatever its row says. A `t3` hand-off pickup that T3 refuses,
or that Rhythm's own checks stop, is forgotten, so the hand-off is open again. The same `t3` request again is answered
from its record.

**The personal project** is the one T3 project mapped to the `agent-handoffs` collection in Connections, on a connection
that may launch. With none, or more than one, Continue in T3 says so. A hand-off session runs at Full access, so under a
sign-in below Full access the feed says personal is not ready, `Needs a Full access sign-in: this launch asks for Full
access, …`, and the write is refused in those words before anything starts
([agent-sessions.md](agent-sessions.md#the-sign-ins-level)). The session's model is the first target of the
model pool ([model-pool.md](model-pool.md)) that can run now, with no pin. When none can run, the feed says personal is
not ready, with why (and until when, when every target is out of usage), and the write is refused before anything
starts.

**Who picked it up**: a T3 session by its label (`<session title> - <target name>`); a person by name. The household's
shared app login says nothing of who is using it, so a person's hand-off pickup or answer is named for the install's one
person, or the household when it lists more than one.

**Switch model** is the session write `{name, kind: "session", verb: "model"}` with `{connection, thread, target,
request}`: `target` is the name of one of the sessions feed's `models`, every target of the model pool T3 lists now, in
the pool's order, pin-only ones too, at the target's own effort. The page draws each by its `label` (`<target> · <T3's
model label> · <effort>`). A limited target is still offered. It is refused with "Answer its question first." while the
session holds a question for a person (T3 would end the question), recorded before it is sent and sent once with
`t3_thread_configure`; the next turn runs on that model in the same thread. For a thread dispatch follows, the switch
stays until it next runs out of usage.

## Archive and Start fresh

The agent's view (which the Sky and the Tower's **Controls** both open, so the two tabs never differ) has two more
controls, each a session write ([agent-sessions.md](agent-sessions.md#controls)): **Archive** `{name, kind: "session",
verb: "archive"}` and **Start fresh** `{name, kind: "session", verb: "fresh"}`. The page declares 11 writes of the 12 a
page may: archive, its Undo and Archive all finished are one write, told apart by their change. Only the app's login
uses them (a person at the page): an AI client's login is refused ("A person archives a session from the app.", "A
person starts a session fresh from the app."), and a feed it reads draws both without their button and with that reason.

**What T3 offers.** T3 deletes no thread: `t3_thread_organize` archives one (`action: "archive"`) and unarchives it
(`"unarchive"`), and `t3_thread_send` with `freshContext: true` starts a new provider session without the thread's
earlier context, like /clear, and never steers. A T3 server that does not list `t3_thread_organize` has Archive drawn
without its button: "This T3 server (version 0.1.13) has no t3_thread_organize; a T3 Code release that lists it is
needed." (Start fresh needs `t3_thread_send`, Message's tool, and the same words name it when it is missing.) A read-only
sign-in, actions off, and a session above the sign-in's level refuse both as they refuse Message.

**Archive.** On the session's view, the feed's `controls.archive` is `{ok, reason, ends, warning}`: `ends` the kinds of work
archiving ends now, in the order the page asks (`turn`, `background`, `lead`, `claim`), and `warning` Rhythm's words for
them:

| Kind | When | Words |
|---|---|---|
| `turn` | it runs a turn | "It is in the middle of a turn: archiving stops it first." |
| `background` | T3 lists background tasks on it (archiving stops them) | "Its 2 background tasks stop." |
| `lead` | it is an open lead with unfinished tickets handed to it | "It leads 2 tickets: archiving withdraws their Good to go and ends their work (a worker's claim on them too), and they go back to Ready. Dispatch starts no lead in their place: give them Good to go again to restart the work." |
| `claim` | it holds a live claim (one dispatch found it made, a dispatched claim on a lane whose only thread but a lead's is this one, or one whose label names it) | "It holds the claim on a ticket (<label>): archiving ends it, and the ticket goes back to Ready." |

With none, **Archive** is one tap: the write `{connection, thread, request}`, and its toast offers **Undo**, which sends
`{connection, thread, request, undo: true}` (a new request id) and unarchives it. Undo brings the session back, not what
the archive closed: a lead's record stays closed, so its toast says "Undo brings its session back; it no longer leads."
With some, **Archive…** first shows the words and asks (**Archive and end its work**, or **Keep it**); then it sends
`{connection, thread, request, ends}` with the kinds it asked about, and no Undo follows (its work ended). The engine works
the kinds out again and refuses a page that asked about others ("Archiving it ends work this page has not asked you
about: <words> Reload, then archive it."). A lead whose every ticket is Done or Cancelled holds nothing: one tap, nothing
withdrawn, no row in dispatch's log, and its lead record closed as dispatch's own close rule closes one. Refused, with
the button drawn away: the orchestrator ("This is dispatch's orchestrator: set another on the engine's host first (rhythm
dispatch orchestrator <thread>), then archive it."); a project lead other leads answer to ("Another lead answers to this
project lead: archive it first."); a lead whose ticket in Ready, Active or Review waits for a person's check ("A ticket it
leads waits for your check under Needs you: answer it there, then archive it."); a lead with an unfinished ticket the
person may not change, in the status menu's own words ("It leads a ticket that can't be changed from the app: This ticket
is held for review: it changes here once a person releases it."); a session holding a question for you (T3 would close
it); one whose workers still run (T3 refuses that archive); a running delegated session (T3 stops one only through the
session that started it); an earlier action on it still open.

How archiving ends the work, in the order it happens:

1. A running turn is interrupted first, as **Interrupt** stops one (recorded under an id made from the archive's, sent
   once, read back within seconds). A turn that does not stop refuses the archive, and nothing else changes.
2. T3 is read just before anything ends (`t3_thread_read`, as the model pool reads a thread before it moves one). A
   session T3 shows still running a turn, holding a question for a person, or running delegated work is refused there, in
   those words, and nothing ends.
3. The archive's record (`agent_actions`, verb `archive`) and the end of its work are one transaction
   (`agent_archive_end`, migration 118), under the T3's dispatch lock, as `rhythm dispatch end` takes it, so a dispatch
   pass beside it sees the work ended or not, never half. What the session holds is read again under that lock, after
   the interrupt: a claim it took meanwhile is ended too, and work of a kind the page did not ask about refuses the
   archive. Every archive runs it, one tap and Archive all finished too:
   - **a lead**: each approval in force handed to it on an unfinished ticket ends as a person's status change ends one
     (`work_owner_state_end`, migration 112: withdrawn as the owner's, its untold notices closed, dispatch's log recording
     `ended` with "Its session was archived on Agent Team.", any live claim on the ticket ended), and the ticket is set to
     Ready as the status menu's Ready sets it (its agent assignee cleared once nothing holds it, out of its open lane), so
     Good to go takes it again, and only a new Good to go restarts it. Then the lead is closed with that reason and the log
     records it. A closed lead is handed nothing more and its notices reach nobody, so the lead's one `withdrawn` notice is
     closed with it rather than sent to an archived thread (the lead is told nothing); with its approvals withdrawn there
     is no gap for the orchestrator, and dispatch launches no lead in its place.
   - **a worker or any session holding a claim**: each claim it holds ends (`work_released`, cause `archived`) and an
     Active ticket goes back to Ready, as `rhythm dispatch end` moves one; its approval stays with its lead, which
     dispatch tells once at its next pass (`interrupted`: Ready in its lane with no claim), so the lead chooses who works
     it next. A claim another session took meanwhile (another label now) is left alone.
   - **its usage-limit move**, waiting or sent, is superseded: the model pool neither moves nor continues an archived
     thread, and does not give the move up later, so a worker's lead is not told of it again.
4. Then it is sent once: `t3_thread_organize` with the thread and `archive`. T3 applies it as it answers, so it is
   confirmed at once, the session leaves the page, and the next listing has it gone (T3 lists no archived thread).
   T3 takes no request id for it, so it is never sent twice: the same request id answers from the record; an answer lost
   is read back with `t3_thread_read` (archived: confirmed; not: refused, "The archive did not reach T3: the session is
   still there. Archive it again."), by the page's retry or two minutes later by the reconcile; "already archived" is
   confirmed. When T3 refuses it after its work ended (a delegated task started after T3 was read), the answer says so
   plainly: "Its work was ended, and T3 kept the session: T3 refused it: its workers are still running. Archive them, or
   stop them, first." Undo is the same, with `unarchive`.

The answer's summary says what ended: "Archive: <title> · its ticket's Good to go withdrawn, it leads nothing now", "… ·
a claim ended, a ticket back in Ready". The timeline shows "Archived <title>" and "Brought back <title> (archive undone)".

**Archive all finished.** On the Everything level, **Archive all finished (n)** counts the finished sessions the page
lists (idle, not failed, archive allowed with nothing to end; never the orchestrator, and not a session the owner started
by hand or a Personal one, each of which is archived from its own card), at most 50 a press, asks ("Archive these 6
finished sessions? They leave Agent Team and T3's list; T3 keeps each in its archive. 2 you started by hand or in Personal
are left: archive each from its own card."), then sends one write per T3: `{connection, threads, request}`. The engine
archives each one that is still finished and holds nothing, each its own action under an id made from the press's request
id and its thread, so a retry archives none twice; the rest are left and counted ("Archived 5 finished sessions. 1 was
left: not finished now, or T3 did not archive it."). An open lead with nothing left is closed with its session.

**Start fresh.** For the orchestrator and an open lead only, and only between turns: "It is in the middle of a turn:
Start fresh waits until the turn ends, never mid-turn. Interrupt it first if it must stop now." (also while its
background tasks run, or while it holds a question for you); any other session's view has no Start fresh. The write
`{connection, thread, request}` sends the thread's own brief as a fresh-context message (`t3_thread_send` with
`freshContext: true`, `clientRequestId` the request id): the brief dispatch gives it today (`Dispatcher.FreshBrief`):
for the orchestrator its instructions, as every wake to it carries them; for a lead its launch brief for the unfinished
tickets it leads now; each opened by "Rhythm dispatch: a person started your session fresh from Agent Team, so your
earlier context is cleared. Read your state again from Rhythm before you act." They then reload their state from Rhythm.
It changes no ticket, approval or lead. Confirmed once T3 shows the message (read back by its id, or after a lost answer
by its fingerprint). A lost answer is retried under the same sign-in, where T3 answers the first outcome; a retry sends
the brief recorded with the first attempt or nothing: when the brief made now differs (the lead's tickets changed), the
retry is refused ("Its brief has changed since this was sent, so a retry could send another one. ...") and the first stays
unknown until the session shows it. No Undo.

**Known limits.** Pressed again after its turn did not stop, an archive reads back the interrupt it sent rather than
sending another, so it waits until the session shows the turn stopped (or Interrupt stops it). The page reads a lost archive back no sooner than the
reconcile does (two minutes after it was sent). Start fresh relies on `freshContext`, which T3 0.1.11 and 0.1.13 both
take; an older T3 that ignores it would send the brief with the thread's context kept. A claim counts as a session's when
its label names that session's title, by the rule of [A claim of a session in T3](#a-claim-of-a-session-in-t3).

## Settings from a page

The pool, a project's ship rule and its leads' pin may be changed from a page only where the operator allows it for
that T3 (`rhythm dispatch configure --page-settings on`; off on every T3 until then), only by an app login (with memory
scopes off, the household's shared app login; with them on, only a Family admin's own app login: `dispatch_page_allowed`),
and every change from a page is to a T3 its reader reads ("This T3 is not one you can see: its own people change it.").
A project's rules change from a page only on the T3 that dispatches it (`dispatch_page_project`), so a page on one T3
never sets the rules of a project another T3 dispatches. Dispatch applies the rules of the one T3 whose settings name the
project, so when a project moves to another T3 its rules stay with the first until the operator changes them there
(`rhythm dispatch rules <project> --connection <id>`); both pages show those rules and say so. And only while the
project is active: "This project is held for review: its rules change here once a person
releases it." or "This project is archived: its rules change here once it is restored." Auto-approval and the
permission mode stay on the engine's host (`rhythm dispatch rules <project> --auto-approve ... --mode ...`). Usage
limits need only Allow edits.

Each page reads `editable: {ok, reason}` (`models.editable`, each project's `rules.editable`, in the team and the
projects feed). Not ok: the value without its control, the reason, and the command for the host, for example "Changing
these from a page is off for this T3. On the engine's host: rhythm dispatch configure --page-settings on", "Only a
Family admin changes these here (the operator makes one with rhythm family admin <id>)", "Another T3 dispatches this
project: ...", or "No T3 dispatches this project yet, so a page does not change its rules: ...". A write sent anyway (a
stale page) gets the same words back as a refusal. The `rules` event in dispatch's log records `by`: `page` or
`operator`.

## Projects

The Projects starter (version 5, `projects.html`) shows each project's tickets in their lanes (Backlog, Ready, Active,
In review, Done), its milestones and the ideas inbox. Version 2 added Good to go, the rules and the plain words; version 3
added Close; version 4 added the status menu, Add a note and Grill it; version 5 adds Filed by agents, with Good to go
and Drop. A card draws its controls in this order: Good to go or Undo, Close, Grill it, the status menu, Add a note.

- **Good to go** on a Backlog or Ready card, when the projects feed's `goodToGo.ok`: a `log` write (`setDispatch`, log
  `t3-work-dispatch`) of `{date: goodToGo.today, note: "dispatch/1 <slug> +<id>"}`, which dispatch takes as an approval
  only on the dashboard its T3 names as its board and under a write name of its `grant_writes` (`rhythm dispatch
  configure --board <id>`, [work-layer.md](work-layer.md#approvals)). With unfinished prerequisites in the same project
  that have no approval (theirs too, the whole chain, at most 20), it reads "Good to go (and 2 prerequisites)" and
  approves them with it, as the board asks; with one in another project, it is disabled: "Waits on <title> in
  <project>: approve that there first."
- **Undo** on an approved card not started (`-<id>`), and **Withdraw approval** once started, with "Its lead stops, and
  the ticket goes back to Ready." The app's own Undo notice right after a Good to go takes it back too.
- **Plain words instead of Good to go**: a live claim labelled `Outside/…` ("A session outside T3 is working this ticket
  (Outside/3f9a12c0 - Claude Code). Good to go waits until it releases the ticket or closes its work."), any other plain
  claim ("<label> is working this ticket. Good to go waits until it releases it."), a grill session live on it ("A grill
  session is running on this ticket: Good to go waits until it ends."; one sent anyway, from a page read before the grill
  started, is recorded, and dispatch leaves the ticket alone until the grill ends: [Grill it](#grill-it)), and a
  milestone not yet in Review ("A milestone is closed by you when its pieces are done; it is not handed to a lead.").
- **Close** on a card in Review that is the owner's to close (`work.close.ok`): a milestone whose every piece is Done or
  Cancelled ("Every piece is done: close it with one line on what it delivered."), or any ticket that waits in Review for
  the owner ("It waits in Review for you to close."). Pressing it asks for one line ("What did it deliver? One line, kept
  as its summary.", at most 280 characters; Enter sends, Escape or Cancel puts it away), then waits five seconds with
  **Undo** ("Closing in a few seconds: “<line>”"), then sends the team write `close` with the revision the card gave;
  once the board takes it the card says "Closed: it moves to Done." until the feed has it Done. A line being written
  keeps its words and its focus when the feed refreshes. A milestone drawn again in its lane leaves the control to its
  card under Milestones.
- **Add a note** on every card where a note can be saved (`work.note.ok`; else why, `work.note.reason`, unless the
  status menu says it already): one box of a few lines ("A note in your own words, added to the ticket.",
  at most 1000 characters; **Add note** or Ctrl+Enter sends, Enter starts a new line, Escape or **Cancel** puts it away),
  and under it whom the note tells, in the feed's words (`work.note.tells`): "Its lead is told to read it again at its
  next wake." (paused: "Dispatch is paused: its lead is told to read it again once dispatch is resumed."; off: "...once
  dispatch is on."), "A session outside T3 is working this ticket (<label>): Rhythm can't reach it, so the note waits
  on the ticket.", "<label> is working this ticket: Rhythm doesn't tell it, so the note waits on the ticket.",
  "Approved and waiting for a lead: the lead reads the note with the ticket." or "No agent works this ticket: nobody is
  told, and the note waits on it."; and "Words that read like instructions to an AI are refused: nothing is saved, and
  the ticket's work goes on." It sends the team write `note` with the revision the card gave, once; the board's answer
  stays under the card, and its words when refused (a note that would hold the ticket for review included), with the
  note kept to send again. A note being written keeps its words, its focus and its cursor when the feed refreshes. A
  milestone drawn again in its lane leaves the box to its card under Milestones.
- **Why not, instead of Close**, in the board's own words (`work.close.reason`, which a Close sent anyway is refused
  with): a piece still open ("1 of 2 pieces done. Close is offered once every piece is Done or Cancelled."); a ticket
  whose status moves by evidence, approved for dispatch or worked in an open lane, unless it stops at Review ("This
  ticket's status moves by evidence: its lead's check or your Mark completed under Needs you closes it."); a check under
  Needs you closes it, its own or an outside session's whose closing report names it ("It waits for your check under
  Needs you: Mark completed there closes it."); a live claim ("<label> holds this ticket now: Close waits until it
  releases it or closes its work."); and an approved milestone or feature that waits on other work, which stops at
  Review whatever its lane, until its lead has verified it since its newest closing report ("Its lead verifies it first:
  then it is yours to close here."). A milestone's or a stop-at-review feature's words draw its card open; an ordinary
  ticket's are in its card, drawn closed.
- **The status menu** on each card (`work.status`, migration 112): Backlog, Ready, Active, In review, Done, Cancelled,
  Not needed and Delete…, at the ticket's own state. A person's change always goes through, on any ticket the reader may
  change, work dispatch holds included; choosing asks first and says what the change ends, in the board's words
  (`work.status.warning`): "A lead is working on this ticket: changing it ends that work and tells the lead." (while
  dispatch is paused or off there: "...changing it ends that work, and the lead is told when dispatch resumes."), "Dispatch
  handed this ticket to a lead before: changing it ends its dispatch.", "A session is working on this ticket (<label>):
  changing it ends its claim.", "It waits for your check under Needs you: changing it closes that check." (or "<n>
  checks under Needs you wait on it: changing it closes them."; for a check that covers other tickets too, "It waits
  for your check under Needs you with other tickets: changing it closes that check here, and they keep it."); on a
  ticket approved and never handed, for Done, Cancelled, Not needed and Delete "Its Good to go is withdrawn too.", and
  for any other state "Its Good to go is kept."; on a card whose grill runs, for any state but Backlog and Ready, "A
  grill session on it keeps running in T3." (a change never stops a session); for a milestone with pieces still open, how many
  (`work.status.pieces`: "2 of its 3 pieces are still open.", "Its one piece is still open."): no evidence closes a
  milestone, so its owner may set it all the same. Done, Cancelled and Not needed (which is Cancelled) ask for one line
  ("What did it deliver?", "Why was it dropped?", "Why isn't it needed?"; at most 280 characters, kept as its summary;
  Enter sends, Escape or Keep it puts it away); Delete asks "Cancel it and move it to the trash? Memories brings it
  back, Cancelled, for 14 days." (for a ticket already Done or Cancelled, "Move it to the trash? Memories brings it back
  for 14 days.") Set to sends the team write `status` with the revision the card gave, once; the card says "Set: it moves to
  <state>." (or "In the trash: Memories brings it back for 14 days.") until the feed has it so, and a refusal in the
  board's words with the question back. Without Allow edits the menu is drawn disabled; a card the reader may not change
  shows why instead (`work.status.reason`: "A person changes a ticket's status from the app." for a reader that is no
  app login, such as an AI client reading the feed). The menu alone draws no card open; a card asking is open. A
  milestone drawn again in its lane leaves the menu to its card under Milestones; a cancelled card has it too, and the
  Cancelled list stays as the person left it, and open while one of its cards asks. Close stays for a page that sends
  it; the menu covers its case.
- **The strip** where Good to go isn't offered, with why (`goodToGo.reason`): dispatch isn't set up; this page is not
  the board dispatch uses ("On the engine's host: rhythm dispatch configure --board <id>"); its write is not one
  dispatch takes ("rhythm dispatch configure --writes <name>"); or a preview.
- **A project's rules** when one project is chosen: "Its lead may merge and deploy without asking" (a switch) and "Its
  leads run on" (the pool's order, each target "(falls back)" or "only (waits)"), sent as the team write `rules`;
  "Approved in advance" shown, set on the host. Where the page may not change them, their values, the reason and the
  command ([above](#settings-from-a-page)).
- **Open cards**: a card that offers Good to go, Undo, Withdraw approval or Close, asks about a status change, or holds a
  refusal, a note's answer or a note being written, or the words why it waits, is drawn open (the status menu or Add a
  note alone does not open it); one the person opens or closes stays so across a redraw. A rules refusal goes when
  another project is chosen.
- **A card's dispatch line** in plain words, from `work.dispatch`: "Approved · waiting for a lead", "Approved · waiting
  for a model until 15:20", "Handed to its lead", "A worker has it on <branch>", "In review · its lead verifies it",
  "In review · waits for your check", "Waits behind its lead's question to you".
- **Grill it** on a Backlog or Ready card no agent works and nobody approved (`work.grill.ok`), below ([Grill it](#grill-it)).
- **Filed by agents** (migration 117, a view beside Work and the ideas inbox): the open tickets the orchestrator or a lead
  filed (`work.filed`), by project under "<project> · N of 3 wait for your review" (N the engine's count,
  `work.filed.projectWaiting`, so a feed that holds part of the work still counts them all; "Agents file nothing more here, but
  bugs, until you give one Good to go, drop it or change it." at 3), each card open with who filed it ("Filed by the
  orchestrator · waits for your review", "Filed by a lead · approved on its own" while that approval is in force and not
  given back: `work.filed.auto`), Good to go (or Undo) as on Work, and
  **Drop**: the status menu's Not needed, which asks for one line and sends `status` `{work, revision, state:
  "cancelled", summary}`; where the menu is not the reader's, its words instead. On Work a card an agent filed says who
  filed it too. A Good to go, Drop, a note or an edit is a review: the ticket no longer counts toward the 3
  ([dispatch.md](dispatch.md#filing-what-an-agent-finds)).

The projects feed (`{name, kind: "projects"}`) gives each project with its `rules` and the portfolio's `goodToGo: {ok,
reason, write, today}` for the page that reads it. A memories feed gives each work item in Review `work.close: {ok,
reason, revision, since}` (`work_owner_close_refusal`, migration 111: null when the owner may close it, else the words
above; `since`: when it entered Review this time, from `memory_work_states`, [above](#yours-to-close)), and null in any
other state. Every work item carries `work.status: {ok, reason, revision, ends, warning, pieces}`
(migration 112): whether this reader may set its status or delete it from a page (`work_owner_state_refusal`: an app
login that may change the memory), and when not the words a status write is refused with; the revision a status write
names; what a change would end now (`work_owner_state_ends`: `lead` an approval in force handed to a lead that is open,
`dispatch` handed before with no lead open now, `approval` in force and never handed, `claim` a live claim that is not the
lead's own dispatched one, `check` a check under Needs you on it), those but `approval` in the words above, and how many
pieces of a ticket that stops at Review are still open; never a ticket's words or a claim's id. Each work item also carries
`work.note: {ok, reason, tells, revision}` (migration 113): whether this reader may add a note from a page, and when not
the words why (the status menu's, `work_owner_state_refusal`); whom a note tells (`work_owner_note_tells`), in the words
above; never the ticket's text or a claim's id. A fault reading the status or the note leaves only that part out of each
card (null), as the grill's does, and the rest of the feed stands. "Only for a person's app login": a page's writes reach the engine only through the app's
login (`app_dashboards`; an AI client's harness login has no page write), and `work_owner_close`, `work_owner_state`,
`work_owner_state_delete` and `work_owner_note` refuse any other; on an install with scopes off and one shared app
login, that is whoever uses the page.

**Porting the status menu to a page of your own.** Declare `{name: "status", kind: "team", verb: "status"}` beside the
page's writes, and read a memories feed of work items (`where: {work: true}`); each card reads `work.state`,
`work.status.ok`, `work.status.reason`, `work.status.revision`, `work.status.ends` (for `approval`), `work.status.warning`
and `work.status.pieces`, and sends `{work: <id>, revision: work.status.revision, state, summary}` (summary only with
`done` or `cancelled`) or `{work: <id>, revision: work.status.revision, delete: true}`.

### Grill it

**Grill it** starts a T3 session on a ticket that asks the person about it, one question at a time. Its first message is a
prompt the install keeps, never one a page sends: the operator saves it on the engine's host, for the T3 that dispatches
the ticket's project (`rhythm dispatch configure --grill-prompt "<text with {ticket}>"`, or `--grill-prompt-file <f>`;
`--no-grill-prompt` clears it; [dispatch.md](dispatch.md#the-settings-of-each-t3)), and `{ticket}` becomes the ticket's
id. The prompt may name a skill or say what to ask; Rhythm keeps it only in the T3's settings (dispatch's log records
that one is set, never its words), and a feed never gives it.

- **Where it starts**: in the one T3 project mapped to the ticket's project, on the T3 that dispatches it
  (`dispatch_connection_of`), titled "Grill: <the ticket's first line>" ("Grill: a private ticket" for a private one).
- **On which model**: the one a lead of that project would get now, as dispatch picks a lead's: the project's lead pin,
  then the model pool's order, the first target T3 offers with usage (`ModelPool.Pick`, role `lead`), at its own effort;
  and at the permission mode the project's leads ask for (`dispatch rules --mode`, full access by default). So it does
  not depend on the T3 project's own default model. At Full access under a sign-in below it, the card says `Needs a Full
  access sign-in: …` in place of Grill it and the write is refused in it, with nothing sent
  ([agent-sessions.md](agent-sessions.md#the-sign-ins-level)); at a lower mode the rule sets, it is sent.
- **In a new worktree of its own**, never the project's checkout, so nothing it does touches uncommitted work there: T3's
  workspace strategy `worktree`, from the base the project's newest lead was given (`baseRef`, `startFromOrigin`), else
  the checkout's `HEAD`. The card says so beside Grill it: "It runs in a new worktree with your leads' permission mode
  (full access unless you set another)."
- **The launch** is Agent Team's own (`launch`, [agent-sessions.md](agent-sessions.md#controls)) with that model: one
  action in `agent_actions` under the page's request id, recorded before it is sent with the dashboard that asked and
  the ticket as its work item, sent once with that id as T3's `clientRequestId`. The action and its grill are recorded in
  one step, with the ticket locked as a Good to go or a claim locks it and `work_grill_refusal` read again once the lock
  is held: a Good to go or a claim that landed while the person pressed refuses the grill in its words, and nothing is
  recorded, so no launch is left open to block a later grill. The lock is `work_grill_hold`'s (migration 115), a checked
  function: a row lock needs UPDATE rights, which the engine's own database login has on no memory table
  ([engine.md](engine.md#database-login)). Once T3 confirms it, the sessions feed
  shows the session on the ticket ("Launched from Agent Team, request <id>"), and Agent Team's timeline "Launched a
  session". `work_grills` (migration 114) keeps each grill launch with its ticket, target, mode and worktree.
- **Its questions**: the prompt asks the session to ask with its question tool, so T3 holds each one and Needs you shows
  it as a Session's question with the ticket and its project, answered there in parts and in words
  ([Questions in a thread](#questions-in-a-thread)). Nothing on the ticket changes unless the session changes it, as any
  client may.
- **One at a time**: while a grill of the ticket is starting (its launch open) or running (its session listed and
  running or holding a question; one T3 confirmed and Rhythm has not listed yet counts as starting for ten minutes), the
  card says so ("A grill session is running on this ticket: its questions show under Needs you on Agent Team."), and a
  press with a new request id is answered with that session. The same request id again answers from its record. A
  launch whose answer was lost stays `unknown` ("T3's answer to this ticket's grill was lost: Rhythm checks the session
  within a few minutes and never starts it twice."); **Try again** sends it again under its own request id with `retry`,
  only under the sign-in it was sent with and exactly as it was sent, so T3 answers with the session it started. Once
  the session stops, Grill it is offered again. A live grill is what the card shows first, whatever else changed on the
  ticket meanwhile.
- **Dispatch waits for it**: while a grill of the ticket is live (`work_grill_live`: its launch open, or confirmed and
  its session starting, running or holding a question), the card offers no Good to go, and dispatch's admission and
  auto-approval leave the ticket alone (`dispatch_ineligible`: `grilled`), so a Good to go recorded meanwhile hands the
  ticket to a lead only once the grill ends.
- **Offered only on a ticket no agent works and nobody approved**, in the words the write is refused with
  (`work_grill_refusal`): "Grill is for a ticket in Backlog or Ready, and this one is Active."; "Dispatch handed this
  ticket to a lead: Grill is for a ticket no agent works." (an approval in force that was ever handed to a lead); "This
  ticket is approved for dispatch: Undo its Good to go to grill it first." (any other approval in force: the ticket is
  about to be worked, and a grill would rewrite its words); "<label> holds this ticket now: Grill is for a ticket no agent
  works." (a live claim). Once its Good to go is undone, Grill is offered.
- **Why not, for the install or the project**: "Grill isn't set up on this install: rhythm dispatch configure
  --grill-prompt "<text with {ticket}>"" (no T3 holds a prompt: the projects feed's `grill`, drawn once under the
  toolbar, and no card offers Grill); "Grill isn't set up for this project's T3: rhythm dispatch configure --connection
  <id> --grill-prompt ..."; "Grill starts in the T3 project mapped to <slug>, and no T3 that dispatches maps it: map it in
  Settings → Connections."; "More than one T3 project is mapped to <slug>; map one."; the T3's own reason when it can't
  launch; "A launch for this ticket is still <state>; it is never started twice."; and "Every model a lead of this
  project may use is out of usage until 15:20: Grill waits for one."
- **Only a person at the page**: the app's login; an AI client's harness login is refused ("A person starts a grill
  session from the app."). Pressing it waits for nothing: there is no Undo, as for every session action.

The feeds: the projects feed's `grill: {ok, reason}` says whether Grill is set up on the install; a memories feed gives
each work item in Backlog or Ready, while it is, `work.grill: {ok, reason, session}`, `session` being `{state: starting,
running or unknown, request, thread, link}` or null; null in any other state, while Grill isn't set up, and without the
connector host. Read by a login other than the app's (an AI client's), both are never ok and give the write's refusal
of it, "A person starts a grill session from the app.", as the status menu's and the note's do; a live grill's
`session` is still given. A page declares the team write `{name: "grill", kind: "team", verb: "grill"}` and sends `{work, request}`
(a UUID made once per press), or `{work, request, retry: true}` for a launch whose answer was lost.

## A ticket in Memories

A work item opened in the app's Memories view has its Projects card's controls (`app/src/MemoryTicket.tsx`): the status
menu, Close, Add a note and Grill it, each offered and refused exactly where the card offers and refuses it, in the same
words, through the same writes, as the app's own login. Good to go is not there: approvals stay on the Projects board. It
is one page: each step opens in place and closes back to the ticket.

- **The read.** `app_memories` op `ticket` (`{id}`, with `memory.work` on, `Mcp/AppMemoriesTickets.cs`) answers
  `{ticket: {id, revision, state, status, close, note, grill, grillSetUp, forget}}`: for that one ticket what the projects feed
  gives its card (`work.status`, `work.close` in Review, `work.note`, `work.grill` in Backlog or Ready, and the feed's
  `grill` as `grillSetUp`), from the same functions (`AgentTeam.Controls`: `Statuses`, `Closing`, `Noting`, `Grilling`,
  `GrillSetUp`). It reads a ticket the store's `get` gives the reader, which may be one no feed lists: held for review,
  marked wrong or ended. Every write refuses such a ticket, so there each control is refused in the status menu's words
  ("This ticket is held for review: it changes here once a person releases it."), Close and Grill it too, whose own
  refusals don't look at that (a live grill's `session` is still given). `forget` says Forget… is the plain forget
  (below). The view reads it with the ticket; an engine that gives none leaves the "Work item:" line as it was.
- **The writes** are the card's own team writes, sent through `AgentTeam` itself (`FromMemories`), with the card's
  change made from the op's members (`id` the work, `expected` the revision read): `ticket_status` (`state`, and
  `summary` for done and cancelled) is `status` (`work_owner_state`); `ticket_delete` is `status` with `delete`
  (`work_owner_state_delete`); `ticket_close` (`summary`) is `close` (`work_owner_close`); `ticket_note` (`text`, at most
  1000 characters) is `note` (`work_owner_note`); `ticket_grill` (`request`, `retry`) is `grill`. Each answers `{op, id,
  state, summary, revision, request}`, `summary` the write's own words of what it did and ended ("Set to Ready: DEMO: Lay
  the stepping stones. Its lead's work ended, and the lead is told; the session's claim ended."), or is refused (`code`
  `refused`) in the write's words. So the database ends a lead's work, a claim and the checks on the ticket exactly as
  for the card, tells the lead once at its next wake, and history and dispatch's log keep the functions' own words
  (client "Projects status", "Projects Close" and "Projects note"; "Set to Ready on Projects."). Status, Delete, Close
  and the note touch only the database, so they work with the connector host (agent sessions) off too
  (`AgentTeam.DatabaseOnly`); a claim needs no T3 either. Only Grill it needs T3: then it is not offered, and refused,
  in the projects feed's words ("Grill starts a T3 session, and agent sessions are off in this install.").
- **The status menu** is the state on the "Work item:" line itself ("Work item: Bug · [Active ▾] · priority 2 · for
  Sam"): Backlog, Ready, Active, In review, Done…, Cancelled…, Not needed… and Delete…. Choosing asks first, just below
  the line, with `work.status.warning` in amber, "Its Good to go is withdrawn too." (Done, Cancelled, Not needed,
  Delete) or "Its Good to go is kept." where an approval was never handed, "A grill session on it keeps running in T3."
  where one runs, and the pieces still open of a milestone. Done, Cancelled and Not needed (Cancelled) take one line,
  kept as the summary. Set to … or Move to the trash sends it; Keep it puts it away. On a ticket, the memory's own picker
  (Draft, Canonical, Deprecated) reads **Memory status**. Where the status write would be refused, the line keeps its
  plain words and the reason shows under it.
- **Forget… on a ticket** is the menu's Delete: the same words and the same write, so its lead's work, its claim and its
  open checks end before it goes to the trash, cancelled ([one way to trash a ticket](#one-way-to-trash-a-ticket)). The
  view goes back to the list with the write's words and Open the trash; the trash brings it back, Cancelled, for 14
  days. A ticket Delete refuses because it is held for review, marked wrong or ended takes the plain forget, as an
  ordinary memory does, when nothing is left to end: no approval in force, no live claim and no open check (`forget`,
  `AgentTeam.PlainForget`). Otherwise Forget… shows Delete's refusal with only Keep it, and so it does while the
  ticket's controls haven't come. Should work start on it after the view read it, the engine refuses the plain forget
  (below) and the view reads the ticket's controls again, so Forget… is Delete's refusal from then on. An ordinary
  memory keeps Forget… as it was.
- **Add a note** takes Add an update's place on a ticket whose note can be saved: the card's box ("A note in your own
  words, added to the ticket.", at most 1000 characters), whom it tells (`work.note.tells`) and "Words that read like
  instructions to an AI are refused: nothing is saved, and the ticket's work goes on." before it is sent. Where a note
  can't be saved, the reason instead (once, if the status menu says the same). Edit stays as it is.
- **Close** where the card shows it: in Review, `work.close.ok`, one line ("What did it deliver? One line, kept as its
  summary."), Close it, then five seconds of "Closing in a few seconds: “…”" with Undo before it is sent; leaving the
  ticket meanwhile sends nothing. Not ok: its reason, unless the status line says the same already.
- **Grill it** where the card shows it, with the card's line under it; "Starting a grill session…" while it is sent; a
  running grill's words in its place; Try again for one whose answer was lost, under its own request id
  (`retry: true`), so a second session is never started; and in Backlog or Ready while Grill isn't set up,
  `grillSetUp.reason`. A grill from Memories has no page behind it: its launch is recorded with no dashboard and the
  write name `memories` (`AgentTeam.MemoriesWrite`). A launch `LaunchFor` records names no write: dispatch's own, and a
  hand-off's Continue in T3. That is how the engine tells them apart: a retried launch T3 refuses settles refused when it
  names a write and stays unknown when it names none, and the timeline's "A person · Launched a session" lists only the
  ones that name a write.

The engine's tests send each of these through the app's endpoint and compare each read with the card's
(`engine/tests/Knowledge.Tests/MemoriesTicketTests.cs`); the app's tests check the view sends exactly these and that the
app's server passes each on as it is (`app/tests/memory-ticket.test.tsx`).

## One way to trash a ticket

There is one way to trash a ticket something still works on (an approval in force, a live claim, or a check open on it
under Needs you): the Projects card's Delete (`work_owner_state_delete`, migration 112), which ends that work first in
the same transaction: the approval withdrawn as the owner's (its lead told once, at its next wake), the claim ended, the
checks closed, the ticket cancelled, then in the trash. Its two doors are Delete on Projects and Forget… on the ticket's
own view in Memories. Every other way into the trash, or out of dispatch's sight, looks for that work in its own write's
transaction, after the write's own checks and under the locks it took (`Core/MemoryTicketTrash.cs`,
`MemoryStore.WorkGoingOn`, which `AgentTeam.PlainForget` reads too):

| Way | What a ticket something works on gets | Why |
|---|---|---|
| The Memories list's Forget… of several (`app_memories` op `forget_all`) | Delete, at the revision the person saw: its work ended, cancelled, in the trash (`forgotten`). One Delete won't take now (held for review, marked wrong or ended) stays where it is (`working`): "1 ticket stays: something still works on it, and Delete won't take it now. Open it to see why." | A person's change always goes through, work included, as on Projects. The rows say which are tickets, so the question says it beforehand: "…that work ends first and the ticket is cancelled, as Delete does on Projects; it comes back cancelled." |
| The app's single `forget`: the duplicates queue's Forget this one…, the contradictions queue's Forget the other | Refused (`refused`): "This ticket has work going on: open it and choose Forget…, which deletes it as Projects does and ends that work first" | A queue's row doesn't say it is a ticket, so its question can't say what would end; the row's Open is beside it. |
| Mark wrong (`status` deprecated, from the app's Memory status menu and the contradictions queue's Mark the other wrong) | Refused (`refused`): "This ticket has work going on: Delete it, or set it Cancelled, from its own view or on Projects, which ends that work first. Then mark it wrong if it still is" | Marked wrong hides a ticket from dispatch and ends nothing; Delete and Cancelled say beforehand what they end. |
| An AI client's `forget` and `set_status` deprecated | Refused `needs_person`, in words that say a person ends that work with Delete or Cancelled | An agent never ends a lead's work or withdraws a Good to go. One whose own claim is the only work releases it first (`release_work`). |
| An AI client's `update` with `valid_until` and its `supersede` (the plan too) | Refused `needs_person`: "…only a person ends that work, with Delete or Cancelled on Projects or on the ticket's view in Memories, and then ends or replaces it" | An ended or replaced ticket leaves dispatch's sight as a marked-wrong one does. A plan is refused too, so no confirmation is handed out that could only be refused; one planned earlier and applied after work started is refused all the same. |
| The terminal's `rhythm forget` and `rhythm set-status … deprecated` | Refused, pointing to Delete or Cancelled in the app | Delete is the app's login only. |

A ticket with nothing to end, and every other memory, keeps the plain way through each of them. Delete's own words are
recorded wherever it is sent from: "Deleted on Projects." in dispatch's log, the summary "Deleted from Projects", and the
client "Projects status", as for Forget… on the ticket's view. Undo of a forget of several brings such a ticket back
Cancelled, its work still ended. The engine's tests send each way as its caller sends it
(`engine/tests/Knowledge.Tests/TrashTicketTests.cs`); the app's tests check the list asks first and says which tickets
stayed, and that a queue shows the refusal's words and keeps the row (`app/tests/memory-list-view.test.tsx`,
`app/tests/memory-queues-view.test.tsx`, `app/tests/memory-ticket.test.tsx`).

## Installing them

A new workspace gets both from the starter. An existing dashboard takes the new version with the same id and title, its
earlier versions kept, once per dashboard and starter version:

```
./rhythm starter agents <Agents dashboard id>
./rhythm starter projects <Projects dashboard id>
```

A starter command installs only over a page the starter put there and nobody changed since: its receipt keeps the
SHA-256 of the page it saved (for a receipt from before this release, the newest version must carry the starter's own
note and have been saved by the terminal login). Over a changed page it refuses, changing nothing: "This dashboard was
changed after the starter installed it (its newest version is <n>, "<note>"): add --replace to install starter version
<v> over it (its versions are kept), or port the change by hand". With `--replace` it installs as before. Then turn on
**Allow edits** for the new version: Allow edits covers exactly the writes a version declares, so a new version with the
same writes keeps it, and one that declares another write asks again (Agent Team 16 adds `close`); for Good to go, name the Projects dashboard as dispatch's board once (`rhythm
dispatch configure --board <id>`). A page of your own keeps working: a `link` or `unlink` write it declares is refused,
and every check it shows offers Completed and Didn't work.

## Verifying it live

The release check exercises, against T3 through a connected agent: a question of several parts asked in a thread, shown
first under Needs you, answered from Agent Team and the thread carrying on (one `answer` action, confirmed, and no
question words kept anywhere); a check answered with Mark completed and one with Didn't work; pause and resume dispatch;
message, interrupt and switch model each with its receipt; the Tower tab drawing the same agents as the Sky, a robot's
Controls reaching its view, and a ticket finished during the check fired as a star; the pool saved and a limit marked and cleared from the Models
tab with page settings on; continuing a hand-off once; Outside T3 reading a branch a session outside T3 works; a finished
session archived and brought back with Undo, a disposable worker holding a ticket archived (its claim ended, the ticket in
Ready, its lead told once, nothing relaunched over the next passes), a disposable lead started fresh between turns and
refused mid-turn, a session stopped on a usage limit drawn plugged in, and each ticket in Review that Projects offers
Close on listed under Needs you (the counts matching), one closed from there and gone within a refresh. The engine's
tests do the same against the fake environment (`engine/tests/Knowledge.Tests/AgentTeamTests.cs`, `FinishTeamTests.cs`,
`FinishQuestionTests.cs`, `FinishPageTests.cs`, `ArchiveTests.cs`, `OwnerCloseTests.cs`); the pages run in a small document on the feeds
the engine gives (`scripts/starter-agents.test.mjs`, `scripts/starter-projects.test.mjs`), and in the app's frame
(`app/tests/agent-team.test.ts`).

## What it does not do yet

- Good to go is given on the Projects board; Agent Team links to it rather than recording approvals itself.
- A session outside T3 is seen only through the claims it holds, the receipts it reports and the activity it logs.
- Interrupt works on a top-level session; T3 stops a delegated worker through its lead.
- A conflict is settled by a lead, never from the page; a lead is ended or appointed on the engine's host.
- The Tower tab has no light palette: it stays a night scene. The page's card on Home and the launcher is the sky's.
- The tower's hammers throw sparks only where there is a mouse or trackpad: sparks need a frame drawn many times a
  second, which a phone's launcher is spared.
