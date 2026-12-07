# Agent Team and Projects: the two starter pages for agent work

How the starter's Agent Team (starter version 31) shows a household's agents on three dashboards built from one shared
core, **Agents · Sky**, **Agents · Tower** and **Agents · Planets**, how the Projects dashboard (starter version 22) gives Good to go, Close,
the status menu, Add a note, Grill it, the tickets agents filed and a project's charter, and what each of their controls writes. They build
on [agent-work.md](agent-work.md) (the words and the flows), [agent-sessions.md](agent-sessions.md) (T3 sessions and
their controls) and [dispatch.md](dispatch.md) (dispatch, notices and wake-ups). The pages are
`engine/src/Cli/Starter/team-core.html` (Agent Team's shared core), `agents.html` (the Sky's view of it), `tower.html`
(the Tower's) and `planets.html` (the Planets'), put together as [below](#its-views-from-one-core), and `projects.html`,
with their manifests (`agents.json`, `tower.json`, `planets.json`, `projects.json`); the engine side is
`engine/src/Core/Connectors/Runtime/AgentTeam.cs`, `AgentTeamSettings.cs`, `AgentTeamClose.cs`, `AgentTeamStatus.cs`,
`AgentTeamNote.cs`, `AgentTeamGrill.cs`, `AgentTeamCharter.cs` and `T3Questions.cs`, `Charters.cs` for a project's
charter, and `DashboardFeeds.cs` for the projects feed and the work items' `close`, `status`, `note` and `grill`. The
approved design is the clickable picture
[agent-team-mockup.html](agent-team-mockup.html) (invented data). A ticket opened in the app's Memories view has the same
controls but Good to go, through the same writes ([A ticket in Memories](#a-ticket-in-memories)).

## Its views, from one core

Agent Team is three dashboards, each a page of its own: **Agents · Sky**, whose picture is a solar system, **Agents ·
Tower**, whose picture is a tower of robots, and **Agents · Planets**, whose picture is each project as a little ball
planet. Everything else on them is one shared core, kept once in the starter's sources (`team-core.html`) and put into
each view's page when the starter assembles it, as the shared style (`style.html`) is: the team's data and feeds, the
header (the summary, **Pause dispatch** and the View row), Needs you, Pick up and Models, the levels and timeline under
the picture with every agent's controls, every action, the card's counts, a view's settings and the robot kit. A change
to the core shows in every view after one starter install.

- **How a page is put together** (`StarterWorkspace.Compose`, and `scripts/starter-page.mjs` for the page tests): a view
  is one `<style>`, its picture's markup, then one `<script>`, and nothing else. The core holds three slot lines, each
  once: `/* view style */` in its style, `<!-- view picture -->` in the picture's tab and `/* view script */` in its
  script, after the core's own code and before it starts; each becomes the view's part. The saved page is the launcher's
  marker, the shared style, then the core with the view in it. Documentation paragraphs beginning with `// @source ` stay in the shared source to keep installed pages within the phone budget. A view's script defines `VIEW`: its `key` (`sky`,
  `tower`, `planets`) and `name` (its picture tab's and the View row's), `draw(as, ps, fresh)` (its picture, on every draw;
  `pictureShown()` says whether it is on screen, and it rests otherwise), `rest()` (no work at all while unseen),
  `card(card, as, ps)` (its small picture on the card), and, when it has them, `legend` (its "?" and its key), `resize`
  and `read` (a delivery with the words drawn: only its time moves). A view acts only through the core's `actions`
  (`show` a level, `needs`, `approve` with the ticket the board opens at, `interrupt` and `fresh`, each waiting five
  seconds with Undo before it is sent, `archive` with its Undo, `answer`, `pick` one option of a question of one part,
  `check`, and `waiting` and `question` to tell an action in its five seconds), with the core's request ids and toasts,
  and draws robots with the kit. A later bridge message a view asks for (the
  Tower's tilt, for one) is the view's own: asked for in `draw` while `pictureShown()`, and nothing done with what comes
  while it rests.
- **The robot kit** (`kit` in the core, its paint in the core's hidden SVG, `kitPaint`): a robot's name, its antenna
  (from its thread's id) and its body by provider (Claude's warm and round, Codex's boxy, any other steel), drawn at
  any size and in any pose (`kit.robot({state, provider, ant, k, pose, ...})`, markup in the robot's own units), and
  the orchestrator, Sol, the jetpack robot (`kit.sol({state, k})`). Names come from the feeds alone (`kit.names`): Sol
  for the orchestrator, every other session the name its thread's id picks, or the next free one when an older session
  has it, never a project's name; so every view gives a session the same name, in the list, on its own view, in the
  breadcrumb and on its robot. (A session can take another name only when an older session with the same name leaves.)
  The Sky draws moons, not robots: there the name is the list's and the agent view's.
- **The View row**, in the header above the tabs ("View: **Sky** Tower"): the views of Agent Team installed on this
  engine, in their fixed order, this one marked (`aria-current`); a tap opens that view's dashboard in place, on its
  picture, with the page's `openStar` and the dashboard's own star, which the app's Dashboards view, its full-screen
  reader and the launcher's dashboard reader each open in place (`markLeadsTo`, `LauncherReader.tsx`), as Agent Team's
  Approve opens the Projects board. No popup and no new bridge message. It lists only installed views (the team
  feed's `views`, [below](#the-team-feed)); with no other view installed there is nothing to switch to, and it is not
  drawn. A later view joins it by its install alone: one line in `AgentTeam.TeamViews` with its own starter template,
  and no change to the core, as the Planets did. Four short names fit one line of a phone 360 pixels wide.
- **Where the engine finds the views**: the starter's install receipts. Each install of a view writes
  `starter.<template>.<version>.<dashboard>` in `install_settings` (with the SHA-256 of the page it saved), and the team
  feed lists, per view, the dashboard its newest receipt names while that dashboard is here and the reader reads it, with
  its title now. No migration and no setting. A view saved by hand, with no receipt, is not listed; its own row shows it
  as this view all the same.
- **A view's settings**: a view adds a switch with `setting(key, label, value, help, kept)` and reads it with
  `settingOf(key)`; the core draws "<view> settings" under the picture's timeline, one switch a row (`help` may be a
  function, for words that change), only when the view has one to show. A page has no storage of its own and Agent
  Team declares all 12 writes a page may (`Dashboards.MaxWrites`), so a switch keeps its value on that screen until the
  page is opened again, unless the view keeps it elsewhere: `kept` is `{on(), set(on), shown(), where}`, which reads and
  sets it there, draws it only while `shown()`, and says under the switches where it is kept (`where`). The Tower's
  **Tilt the phone** is the one today: the app keeps it, per dashboard on this device, outside the frame
  ([screens.md](screens.md) 10.9, Tilt); the Sky has none.
- **Back where it was left** (version 30, dashboard navigation): when a phone had to end the page and Rhythm OS opens it again,
  each view opens where the person was, through `rhythm.place` ([screens.md](screens.md) 10.9, Place): the tab, the project
  Needs you shows, the level under the picture, the timeline's kind and length, the open "?" key, and the card the view has
  open (the Tower's robot; on the Planets a robot, a crate by its ticket, or a place). The core says it at the end of a draw
  (`placed()`), and a view adds its card with `VIEW.at()` and opens it again with `VIEW.back(open)`. The tab comes back at
  once, the level and the card once the team and T3's sessions are read. An agent that is gone leaves its project, and a
  project that is gone Everything; a card whose robot or ticket is gone stays shut. Nothing hops or flies in, and nothing
  typed or half answered is kept. Opened any other way, a view opens on its picture at Everything.
- **Each dashboard's own**: its title, its Allow edits (both declare the same 12 writes), its card, its place on Home
  and the launcher. The Sky and the Planets read the team, sessions and work feeds; the Tower the milestones too.

## The page

Each view's page sits on a galaxy (with a fixed field of faint stars). A header on every tab holds the summary (running,
needing you, at a usage limit, hand-offs to pick up), **Pause dispatch** and the View row. Below it, four tabs (a tab
list: from the keyboard the arrow keys, Home and End move between them, and only the tab shown is in the tab order; on a
phone they fit one line down to 360 pixels wide): the view's picture (**Sky**, **Tower** or **Planets**), **Needs you**,
**Pick up where you left off** and **Models**.

- **Sky**, the picture of Agents · Sky and its default tab: the live map, then the levels below it, then the timeline
  (its orbit runs only while the Sky is the tab shown and the page is seen; its places come from the clock). The map is
  a solar system drawn edge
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
  - **An agent**: its name (the kit's, the same on every view) and role ("Project lead", or "Answers to <the project
    lead's ticket>" for a lead), ticket, model,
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
- **Tower**, the picture of Agents · Tower and its default tab: the core's model (`agents()`, `projects()`, each
  session's state and lead exactly as the Sky has them) drawn as a living tower of robots, and under it the same levels
  and timeline, from the same core; every link that chooses a level keeps the person on the picture. The scene runs edge
  to edge on a phone, as the sky does, and the tower is up to 800 pixels wide on a wider screen (the scene up to 1,200).
  Top to bottom: the counts and when the feeds were read, with a "?" at their end that says a robot can be tapped and
  picked up and shows what each pose means; a sky of open milestones as constellations (up to two, three on a wide
  screen: one with a piece being worked first, then the newest;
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
  knows when its account or model has usage again); idle stands with grey eyes. A robot and its name are the kit's, the
  same on every view ([above](#its-views-from-one-core)). **Tapping** a robot (or Sol) opens a small card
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
  tab or off screen. A resize is sized in the next frame, one at a time, never inside the browser's ResizeObserver
  callback, so coming back to the page raises no ResizeObserver loop notice ([screens.md](screens.md) 10.9, What
  counts as a page failing). **Tilt**: on an Android phone (the launcher's dashboard reader or the phone's browser), turning the
  phone slides each robot along its own floor to the low side, where they pile against that floor's low wall; held
  upright again, or laid flat, they walk back to their places on their wheels. The page asks for the phone's tilt
  through the bridge (`rhythm.onTilt`, [screens.md](screens.md) 10.9) when the tower is first shown, and the app sends it
  only while the dashboard is open, shown and on screen, after a tap on the page's robots and tabs too (the browser
  reads the phone for the app only while the app's document holds the focus, so after a tap that leaves no typing
  field focused the app takes the focus back from the page's frame; while the person types in one of its fields the
  robots rest level); the page uses x, gravity across the screen as drawn now, and a tilt message with no x (the app
  can't read the phone now) as level, so no robot stays against a wall on an old reading. Past a
  lean of about 17 degrees (x 0.3) a robot slides, gathering speed with the lean; under about 10 (x 0.18) it walks back;
  in between it stays where it is. Each robot stays in its own room: the robots of a row pile from its low wall, side by
  side in the order they stood, never past a wall or uphill; a lead stays on its stage; a stuck robot (on its back, or
  an outline whose claim ran out) stays where it lies, under its alarm, and the robots beyond it pile against it; a robot
  in a move of its own (rolling in, carrying a star) finishes it first, then takes the tilt of now. It is play only: it
  sends and writes nothing, never draws the floors again (only the moving robots' places change, a frame at a time and
  only while one moves), never puts a robot on its back, and a delivery that changes something draws it at once with
  every robot already where the tilt puts it. The tower's settings, under its timeline, have **Tilt the phone**, on by
  default, kept by the app on this device for this dashboard, and shown only where the app reads tilt; off, or with
  less motion asked for, nothing moves. On an iPhone or a computer, in the card and on another tab nothing changes.
  Measured as a phone, the crash fix's way, with the app's own reading in front of it (the app and the page's two
  frames on one main thread; a virtual gravity sensor, then motion events alone): once settled and at rest, level or
  turned, 2 to 30 ms of main-thread work a second on 8 robots and 2 to 63 on 40, the same as the release before tilt in
  the same windows on the same busy computer (6 to 21 and 1 to 64), with no frame of its own (0 to 2 a second, the
  shooting star's); held in a hand, the reading wobbling, 7 to 40 on 40 robots against 1 to 37 before; on another tab or
  off screen 2 to 14. Where only motion events carry it (a WebView whose sensor never reads), about 10 to 25 more. While
  robots slide or walk back, for a second or two, the main thread is busy about half of each second at that speed, as
  with a star's flight; at most 30 frames a second. Canvases stay at a pixel ratio of 2 and no animation has a filter.
  **Picking one up** (version 31, project board actions): a finger, or the mouse's main button, that goes down on a robot (Sol, a
  lead, a worker, a stuck one or an outline) and moves more than five pixels picks it up at once; the same press without the
  move is the tap above, and the click a browser sends after a drag is none. It lifts a little (a tenth larger, its shadow
  falling away under it), stays under the finger at the point that was pressed, over every floor, and whole inside the tower.
  Let go, it goes home in one calm move: down or up to its own floor, then along it on its wheels to its station, or to
  where the tilt puts it while the phone is turned (a stuck one goes home as it lies, under its alarm). It is play only: no
  write, nothing sent to the app but what any press tells it, nothing kept, so a return finds each robot at home; where it
  is put down means nothing. Only the robots stop a finger from scrolling the page (`touch-action` on the robot alone, two
  fingers still zoom): a swipe that starts on the floor between them, on the words, a sign or an empty bench scrolls as
  always. Picking one up closes an open card, and opening a card (a tap, or the keyboard) puts every robot that is up home.
  A second finger, a pointer the browser takes back, another tab, a hidden page, the tower scrolled off the screen and a
  mouse button let go where the page can't hear it each put it down too, and the finger left on the glass then moves
  nothing. Data goes on coming in under the hand: the words under the tower's robots, the counts and the robot's own label
  are the delivery's, a robot whose session fails turns on its back in the hand while its alarm goes on over its place, the
  floors drawn again give the hand the same robot, and one whose session is gone leaves the hand. The tilt leaves the one
  in the hand alone and goes on for the others, its place in their pile kept free. A robot in a move of its own (rolling in,
  carrying a star) can't be picked up until that ends, and a star finished while its robot is up goes by the lift without
  it. There is no keyboard twin, since it does nothing: every robot is reached and opened from the keyboard as before. With
  less motion asked for it follows the finger with no lift and no falling shadow, and is home at once when let go. Home's
  card has no robot to pick up. It runs in the tilt's own step loop (`glideTick()`), which asks for a frame only when the
  finger moved or something is on its way: held still, it makes none. On a phone everything but the alarm lights over stuck
  robots holds still while one is held (`tw-hold`: hammers, waves, the beam and the smoke pause as they are and go on when
  it is let go), because each animated arm is worked out again in every frame the page makes. Measured as a phone in the
  same way (412 by 915, pixel ratio 3, the processor slowed six times, the page in the app's two sealed frames, on a
  computer busy with other work): at rest, level or tilted, and with one held still, 1 to 44 ms of main-thread work a
  second on 8 robots and 2 to 75 on 40, the windows of three seconds swinging that much from one to the next, with no frame
  of its own (the release before in the same hour: 1 to 21 and 1 to 49); dragging without a pause, 430 to 484 ms a second
  at about 41 frames on 8 robots and 662 to 773 at about 28 on 40 (without `tw-hold`, about 900 at 14 on 40); on another
  tab 1 to 2. Sliding with the tilt costs what it did, the two releases measured in turns.
  It reads the page's fourth feed, `milestones` (open work items of
  type feature: `{work: true, workType: "feature", state: {not: [done, cancelled]}, status: {not: [deprecated]}}`, at
  most 60; the tower keeps those with `work.dependencies.total` above 0, as Projects does). With that feed unreadable it
  draws without constellations and says so in one quiet line; a team, sessions or work feed it cannot read is one line
  with its reason.
- **Planets**, the picture of Agents · Planets and its default tab: the core's model (`agents()`, `projects()`, each
  session's state and lead exactly as the Sky and the Tower have them) drawn as little ball planets in a night scene of
  their own, whatever the palette, with the same levels and timeline under it.
  - **Your system** first: every project with agents (or anything that waits for you there) a small planet, its house
    on top when it has a lead and its robots as lights round its rim in their colours of state, amber (a ring and a
    flare) where something there needs you by the project's own rule (`pState`), a crate when Ready tickets wait, its
    name and counts under it ("3 working · 1 asks you · 1 asleep · 1 crate waits"); Personal is a planet of its own
    when it has sessions. Sol, the orchestrator, rests on a small station between them (a ring with a deck and a lamp),
    in its colour of state. One tap flies to a planet; Everything in the breadcrumb, or **‹ All planets**, flies back.
    The level chosen below leads the picture: a project's level is its planet, Everything your system.
  - **A planet**, shown whole (the ball always in view, never a close-up), under its name and counts: the lead's
    **house** at the top of the side it shows first, with its flag, its bell and a chimney that smokes while its lead
    works (the project lead at home, a second lead on the porch, more under the house's +N); a dotted path from it to
    each workshop, amber to one whose robot asks you; the **landing pad** beside it, where Ready tickets waiting for
    approval sit as crates (four, then +N). Each working robot has a **workshop** by its ticket's type: a feature or an
    improvement builds in the workshop, a bug is mended in the repair bay, a task (a chore) is tended in the
    greenhouse, and research (a ticket tagged research or spike) or a session with no ticket studies at the lookout;
    its star or plants grow with the time its current turn has run (time, never progress). The **bunkhouse** sits in a
    night patch: a robot at its usage limit sleeps there, charging, its name followed by the time it wakes ("Rivet ·
    15:20", from its lead's wait for a model, its own limit or its model's); two in bunks, more under its +N. Archive
    is the **rocket**. Free robots (idle and holding no ticket) fish at the **pond**, sit by the **fire** and stroll on
    the green (four, more under the fire's +N). A robot whose turn stopped (`interrupted`, or idle with its ticket
    still Active) stays at its workshop under a pause plaque; a stuck one (its last run failed for any reason but a
    usage limit) lies on its back there under a red light, the Tower's sign for stuck; one waiting on its worker stands
    by its lit workshop. Sessions started outside T3 land on the **visitors' pad** of the planet of the project their
    branch or claim works in, as the kit's outline robots, red once a claim ran out (two, more under its +N). Every
    robot is the kit's, with the same name and look as on the Tower, never smaller than half the kit's drawing (about
    38 units of a scene 390 wide); under each its name.
  - **A crowded planet** keeps every robot readable: seven plots hold workshops (asking robots first, then working,
    stuck and stopped ones, oldest first); past that the rest of a kind wait at the door of a workshop of their kind
    (or the first) under a **+N** badge, whose card names each, and the list under the picture names every one.
  - **Rolling and playing**: a finger rolls the ball and a quick release flings it (it slows by itself); the arrow keys
    roll it too, and **⌂** rolls back to the side it shows first. A question on the far side shows as a name tag at the
    rim ("Waffle ?"); a tap rolls the planet round to it. Tapping a robot makes it hop and say what it is on, and
    opens its card under the scene (never a dialog): its name, state, role and ticket, and only the controls the
    engine allows it, drawn without the control and with the reason where the engine would refuse. Play, which never
    sends anything and never means anything: drop a robot in the pond (it paddles and climbs out), on the fire (it runs
    for the pond), on another robot (a high five), on the house's roof (it sits and waves), or fling it into space (its
    jetpack brings it back); shake a tree (an apple falls: a bonk, or a free robot fetches it); drag the rain cloud over
    (umbrellas open, flowers come up); ring the bell (a roll call: each says what it is on); spin the planet hard
    (everyone is dizzy); poke the pond (a fish jumps); and ten more: a long press makes a robot dance, three quick pokes
    tickle it, a double tap on the ground plants a sapling, the chimney blows a smoke ring, the flag flutters and its
    lead waves, a workshop's robot tapped again makes it clank, the bunkhouse snores (nobody wakes), a tap on the sky
    sends a shooting star, the night patch lights its fireflies, the rocket rumbles but stays, and Sol, picked up on
    your system and let go over a planet, waves at it and flies back to its station. What a play did is said in one
    line under the scene ("Splash. Waffle paddles about, then climbs out. Nothing changed.").
  - **The real actions** are the core's own, each with its way back: **your pocket** along the bottom holds **Stop**
    (a bolt to drop on a working robot: the core's interrupt, the current run only) and **Fresh start** (a spark to
    drop on a lead), each waiting five seconds with Undo in the toast before it is sent; a free robot dropped in the
    **rocket** is archived at once, and the toast's Undo brings it back (one that holds work stays out and says to
    archive it from its Controls, which asks first); a question of one part with options is answered from the asking
    robot's card, after five seconds with Undo, and any other with **Answer it** (Needs you for its project). A
    **crate dropped on the house** lands there, then the Projects board opens at that ticket ([screens.md](screens.md)
    10.9, Focus), where Good to go is given as Approve gives it: the planet never sends a Good to go. Each card also has
    **Controls** (the agent's level below, with Message, Interrupt, Switch model and Open in T3), **Open in T3** and
    **Open the ticket**. With edits off the pocket is drawn dim and takes nothing, and the card's controls are drawn but
    not used.
  - **What moves**: at rest each robot holds its pose (a hammer raised at work, a clipboard for a lead, an arm up under
    its "?", its battery charging, its zZ) and the scene holds still (the chimney's smoke and the repair bay's drawn as
    puffs); free robots stroll between the pond, the fire and the green, and now and then a working one steps out of its
    workshop and back (at most two at once), which means nothing. A robot's own moves (its hammer swinging, its arm
    waving) run for a moment after a tap, at a roll call and in play, and the flag flutters when tapped. A real change
    plays its own move, once, only for a delivery
    whose feeds differ from the one before: a robot new on the planet flies in on its jetpack to its place, one that
    left walks to the rocket and boards it, one whose place changed (asleep at its limit, awake again, asking, done)
    walks there, a new crate floats down to the pad on its parachute, a finished ticket flies up as a star, and Sol
    flies from its station to the planet it hands work to (dispatch's "Handed to …", "Appointed project lead",
    "Assigned lead" or "Split project lead scope" since the delivery before) and back, landing on that planet's pad
    when it is the one shown. Nothing plays on the first delivery, the same words again, a redraw with no delivery,
    across a feed that could not be read, or with less motion asked for (then everything is placed at once and nothing
    strolls). It rests while unseen: no frame, timer or animation on another tab, in the card or in a hidden document,
    and none of its own while scrolled off the screen. It never asks for tilt. When the scene resizes, its scale is
    read and the scene laid out in the next frame, one at a time, never inside the browser's ResizeObserver callback,
    so coming back to the page raises no ResizeObserver loop notice ([screens.md](screens.md) 10.9, What counts as a
    page failing).
  - **Light enough for a phone**: each robot is a small picture of its own over the scene (with its name), moved as a
    layer of its own, so a robot that walks never paints the scene again; the scene's ground is drawn again only when
    the ball turns; at rest it makes no frame of its own beyond a robot's stroll (at most fifteen a second, only while
    one walks); nothing animates with a filter, nothing runs hidden (an animation under a hidden group still asks for
    every frame, so the rain falls only while it rains), and it has no canvas of its own. Measured as a phone, the
    crash fix's way (412 by 915, pixel ratio 3, the processor slowed six times, the page in the app's sealed frames), on
    8, 12 and 40 robots: your system at rest 4 to 5 ms of main-thread work a second and no frame of its own; a planet at
    rest 10 to 17 ms a second and 1 to 3 frames (a stroll's); rolling with a finger 60 frames a second drawn; during play
    30 to 49 frames a second; in the few seconds after play, while robots walk back, 33 to 75 ms a second at 3 to 15
    frames; on another tab or scrolled off the screen 0 to 6 ms and no frame. A robot's own moves running at rest would
    cost about 130 ms a second, which is why they rest with it.
- **Needs you (n)**: first each question an agent asked in its own thread, longest waiting first
  ([below](#questions-in-a-thread)); then each key card an agent opened in its thread, with **Open in T3**
  ([below](#key-cards-in-a-thread)); then each check a person must run ([below](#checks-on-needs-you)), with **Mark
  completed** and **Didn't work**; each Ready ticket waiting for approval (**Approve** opens the Projects board at that
  ticket, its focus ([screens.md](screens.md) 10.9, Focus), where
  approvals are kept; with no board, "Good to go is given on the Projects board, and no board is set: rhythm dispatch
  configure --board <id> on the engine's host."); and each session T3 holds a request of that Rhythm can't list or
  answer, such as a permission approval (**Open in T3**). Each Done goal whose Learn question waits shows after the
  checks and the charter's cards, with its four answers (starter version 26,
  [below](#a-goals-learn-question-under-needs-you)). Then, under a heading of
  its own, **Yours to close (n)** ([below](#yours-to-close)): each ticket in Review that is yours to close, milestones
  included. Opened from a project, it shows that project's only, with **Show all**. Its count, the summary's and the
  card's "need you", a project's "N need you" link and its planet (amber, "needs you" on its row) count every one of
  these, the tickets to close and the Learn questions too.
- **Open the ticket** and **Ticket** (starter version 22), wherever a view shows one (Needs you, Yours to close, a
  project's waiting approvals, a robot's card on the Tower, a house or a crate on the Planets): the ticket's star, with
  the Projects board as the dashboard that shows it when the team feed names a board (`rhythm.openStar(ticket, {beside:
  board})`, [screens.md](screens.md) 10.9, Focus). The app opens that board at the ticket, as it does for Approve:
  with the board open beside Agent Team in its Dashboards ("Dashboards side by side") the ticket opens there in its
  panel and Agent Team stays as it was, each press again (Projects 8 acts on each ask); with the board in no pane, the
  board opens at the ticket in Agent Team's place (Back returns). An app before it drops the board, so there it is the
  ticket's star alone (on the explorer's map when the map holds it, else nothing), as version 21 sent it everywhere.
- **Pick up where you left off (n)**: the hand-offs by their subject (without "OPEN hand-off from ...:"), each open,
  picked up (by whom, until when) or done, with **Continue in T3** and the quiet links Copy (for another app) and Done.
- **Models (n out of usage now)**: the model pool and its limits ([below](#the-models-tab)).

Sections are a heading and rows with thin dividers; each row has one main action, a pill, and quiet text links for the
rest; the tabs and the timeline's filters are segmented controls; on a phone, padding and buttons are about half a
desktop's.

**The palette** follows the app: the night sky when the app shows the page dark, a pale dawn with the same bodies and
colours of state when it shows it light (`prefers-color-scheme` in the page's frame). One constant at the top of the
page's script, `ALWAYS_DARK`, keeps the night sky whatever the app shows; the starter ships it `false`. The app's frame
is dark today, so the page shows the night sky until the app has a light theme. The Tower is a night scene in a frame of
its own whatever the palette (its colours of state, and every robot's, are the night sky's); the page around it follows
the palette.

**What an agent is doing.** *Needs you* only when its ticket has an open check or waits for approval, T3 holds a
request of it for a person (`pendingRequests`: its questions and any permission approval), or it holds a key card open
(the team feed's `cards`). T3's `waiting` with work of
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

**The card.** In a corner of Home or on the launcher each view draws only its card, with no controls and nothing to
scroll: the core's counts first, "N running · N need you · N to pick up", and "N out of usage" when any target is out
now, over the view's own small picture. The Sky's is a tiny sky with the orchestrator's glow and a planet for each of
the first projects (amber where something needs you); the Tower's a small tower at night, a floor for each of the first
four projects with a window for each of its first robots in its colour of state, the roof's light amber while something
needs you, and Sol, the kit's jetpack robot, by the roof; the Planets' a few small ball planets in their colours, amber
where something needs you, with Sol beside them. Each fits the compact and tall shapes and a launcher tile of
150-200 pixels. Tapping it opens the page. Each page opts into the launcher's own preview with the app's marker,
`<meta name="rhythm-launcher-preview" content="1">`, which the launcher reads only at the very start of the saved page:
the core starts with it, and the starter puts it first, before the shared style (`StarterWorkspace.Draft`).

Every control uses a declared write and works once someone turns on **Allow edits** for the dashboard; with it off, the
controls are drawn but not used, under "Edits are off for this page, so its controls are shown but not used. Turn on
Allow edits to answer, pause, steer, change models or pick up." Each asks with the revision the page read, so a page
that is out of date is refused and told to reload; an action that goes to T3 carries a request id made once, so a
second click is the same action.

## The Models tab

Models shows named pools, the designated Default and the global Orchestrator row. Add accounts from the connected catalog, order them, choose their usual models and mark reserves. Use model search for additional catalog entries. On Projects or Agent Team, set Lead and Workers independently to a pool or single account and choose Fixed, Prefer or Auto. The selected accounts and fallback behavior appear beside each row. With page settings enabled, save a changed row against the revision the page read. The operator can also inspect or change the settings with `rhythm dispatch routing`. [Account pools and model selection](model-pool.md)

**Usage limits** shows one row per live limit with the account or target, when Rhythm observed it, the expected
reset in the install's time zone, and the source of that estimate. Each row offers **Clear**. Use **Mark <target> out until <time>** to set a limit. Allow edits
is enough for these: page settings are not needed. Under them: "When every model is out, work waits and this page shows
until when. Nothing else alerts you.", or, while it does, "Every model is out of usage: work waits until 15:20. Nothing
else alerts you."

**Recent moves**: the newest moves of that T3's threads (`models.moves`), each a time, a dot of its tone and the words
the timeline gives the same move, after the name its agent has on the sky ("Fix cart totals: switched by hand to alpha ·
stays until it next runs out"; a move of the orchestrator names itself: "Orchestrator set to steady"), with **Open in
T3** on its thread. A move to a worker's or a lead's required target that waits for the thread to be between turns
says why ("Moves to its required target spare between turns: It runs a turn."), then "Lead set to its required target
spare" once made ([model-pool.md](model-pool.md#moves)). With none: "No thread has moved to another model yet." It is a
list, with no control.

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
| `dispatch` | dispatch's summary for one T3 ([dispatch.md](dispatch.md#what-the-views-show)) and `pause: {ok, reason}`: whether a person may pause or resume it here; for a T3 the reader reads, `supervision: {enabled, minutes, archive, archiveOne, grace, next, sent, reviewed, finding, pending, editable: {ok, reason}}` always, both off included ([below](#the-orchestrators-supervision-switches)), and `hygiene` while it has a row |
| `board` | the Projects board where Good to go is given (`{id, graphId}`), or null |
| `views` | Agent Team's views installed here, in the View row's order (`AgentTeam.TeamViews`: the Sky, the Tower, then the Planets): `{view, label, id, graphId, title}`, `view` its id (`sky`, `tower`, `planets`), `label` its name in the row, `id` and `graphId` its dashboard and that dashboard's own star, `title` its title now; each the dashboard the newest of its starter receipts names while that dashboard is here and the reader reads it, and a view the starter never installed left out ([above](#its-views-from-one-core)) |
| `decisions` | each open check a person must run on an unfinished ticket: `{work, graphId, revision, state, project, title, key, question, owner, reason, resumes, canAnswer, whoAnswers, action, lead, source, commitment, options}`; `whoAnswers` is null when the reader may answer it, else who can ([below](#checks-on-needs-you)); `options` are always A Completed and B Didn't work, `action` always true; `source` is `engine` (the ship check), `agent` (a lead's check) or `outside` (the person's check of work a session outside T3 closed, `lead` false: no lead follows it and its answer wakes none) |
| `questions` | each request T3 holds in a thread Rhythm observes, longest waiting first, at most 50: `{connection, thread, request, role, title, project, work, graphId, since, link, items, answerable, reason, ticketsBehind}` (`ticketsBehind`: for a lead, how many of its tickets wait behind the question, [dispatch](dispatch.md#work-behind-a-question); null for another role); `items` are its parts (at most 4), each `{header, question, options: [{label, description}] (at most 8), multiSelect, allowsText}` |
| `cards` | each key card T3 holds open in a thread Rhythm observes (T3's `request_secret`), longest waiting first, at most 50: `{connection, thread, card, role, title, project, work, graphId, since, link, label, ticketsBehind}`; `card` a 16-character fingerprint of T3's id for it, `label` the card's label (at most 120 characters), `since` T3's time for the card, `ticketsBehind` as for a question ([below](#key-cards-in-a-thread)) |
| `ready` | Ready tickets that could be picked up and have no approval in force |
| `charters` | a project's charter under Needs you ([below](#a-charters-suggestions-and-changes)): `suggestions`, newest first, at most 20, each `{id, kind, project: {id, slug, name}, memory, graphId, revision, before, words, at, by, current}` (`kind` `words` or `fill`; `current` false once the charter moved past it); and `notices`, the changes not yet seen, newest first, at most 10, within 30 days, each `{id, memory, graphId, project, revision, event, what, by, at, applied, canUndo, after, before}`; `by` is `{login, role, person, client, channel}`, `client` the client's own label. `before`, `words` and `after` only for a person on the app, null for any other reader |
| `learn` | each Done goal whose Learn question waits now (migration 137, starter version 26): closed without an answer, or a "too soon to tell" whose day has come, in a project with a charter, of a goal the reader sees; the longest waiting first, at most 20: `{work, graphId, title, project, learn}`, `project` its slug and `learn` as a goal's card gives it (`{charter, waits, answer, line, at, asks, askAt, suggestion, unsuggested}`) ([below](#a-goals-learn-question-under-needs-you)) |
| `handoffs` | the newest 40 notes of `agent-handoffs` tagged `handoff` or starting OPEN or DONE (not the activity log): `{id, revision, private, title, from, kind, state, by, how, until, thread, pickedAt, updatedAt, text}` |
| `personal` | where Continue in T3 starts a session and on which model: `{ok, state, reason, connection, project, model}`; `state` is `not_ready`, with why, when no T3 project is mapped to `agent-handoffs`, it can't launch, its sign-in is below Full access, or no model can run |
| `outside` | live claims on tickets that are no dispatched claim, no claim on a ticket a launch from Agent Team started in a thread T3 still lists, and no claim whose label names one live T3 thread ([below](#a-claim-of-a-session-in-t3)), with the label's session and agent, the branch of its open lane outside dispatch (`lane`), the label's agent part (`client`), whether a work hook gave the label (`hooked`: it starts `Outside/`), and the receipts under this claim (`receipts`, `lastReceiptAt`) |
| `outsideStopped` | hooked claims that ran out in the last seven days with their ticket still Active and nothing moved since, newest first, at most 20: `{work, graphId, title, project, label, session, agent, lane, ranOutAt}`; a new claim ends the entry ([work-layer.md](work-layer.md#outside-t3)) |
| `outsideLanes` | the open lanes dispatch does not work, newest first, at most 20, leaving out every claim of a session in T3 (one Agent Team launched while T3 lists its thread, and a live one whose label names one live T3 thread) and a lane with no other claim, live or ran out: `{branch, project, openedAt, tickets: [{work, graphId, title, state, check, claimedUntil}], claims: [{work, label, session, agent, hooked, until}], receipts, lastReceiptAt, ranOut: [{work, at}]}`; `check` is `open` (waiting for your check) or `notWorking` (you answered Didn't work) |
| `leadership` | one entry per project with an open lead, a waiting approval or a conflict of the last seven days: `{project, leads: [{id, thread, title, projectLead, reportsTo, state, held, heldWhy, waitingUntil, asksOwner, asksOwnerSince, ticket, tickets, target}], escalations: [{id, at, about, from, fromTitle, other, otherTitle, recipient, with, state, settledAt, settledBy, told}], waiting: [{work, graphId, title, since, until, untilText, why}]}`; `heldWhy` and `why` are fixed words ("waits for a person", "no lead yet", "waits for a model"), `with` Rhythm's words for where a conflict went, `state` `open`, `settled` or `closed` |
| `models` | the pool of the T3 dispatch runs on: `{connection, auto, revision, targets: [{name, instance, instanceLabel, model, modelLabel, effort, efforts, option, reserve, ownReserve, pinOnly, offered, passedOver: {at, atText, why} or null, limit: {until, untilText, from} or null}], reserveInstances, orchestrator, orchestratorOn, offer: [{instance, label, family, usable, models: [{id, label, efforts}]}], limits: [{target, instance, instanceLabel, model, until, untilText, from, setBy}], waitsUntil, waitsUntilText, editable: {ok, reason}, moves}`; `revision` is the saved pool's `savedAt`, null when none is saved; `option` is the effort option a saved target names (null when none); `reserve` is true when the target or its account is kept for last, `ownReserve` when the target itself is, so the page saves back the pool as `pool set` reads it, nothing lost; `moves` are that T3's newest moves, at most 8, each the timeline's own row for the move (`{at, kind, project, thread, work, who, tone, text, link}`), read apart from the timeline so its bound of 120 rows never pushes one out |
| `activity` | the agents' activity lines: memories tagged `agent-activity` and the lines of the ACTIVITY log |
| `projects` | each project shown on Projects: its pipeline counts and newest title per state, its latest delivery, and its `rules: {ship, autoApprove, lead, worker, mode, editable: {ok, reason}, targets}`; and each project in `leadership` that is not shown on Projects, by its slug, with its rules and an empty pipeline |
| `doneThisWeek` | how many tickets reached Done in the last seven days |
| `timeline` | dispatch's log (its events, decisions and notices), session actions, the model pool's moves, activity and hand-offs, newest first, at most 120. Entries contain `{at, kind, project, thread, work, who, tone, text}`. Every dispatch event has Rhythm's own words ("Appointed project lead", "Raised a conflict", "Settled a conflict", "Stopped on a usage limit · resumes in the same thread", ...), never an event's raw name. A routing entry can include a `link` to the acknowledged destination in T3 and its observed run status. A move is on its thread: a stop continued on another target, a thread moved off a limited target or back, the orchestrator set to its pin, a switch by hand, or (tone `limit`) a thread that waits for usage with the time in the install's time zone ([model-pool.md](model-pool.md#what-a-person-sees)). Work a session outside T3 did under a work hook's label is kind `activity`, with its ticket as `work`: `Receipt on <branch>`, `Verified on <branch>`, `Branch merged on <branch>`, `A check for a person`, `Closing report on <branch> · waiting for your check`, `Waiting for you to check the work on <branch>`, `Checked by you · Done` or `You marked it as not working`, and `Claim ran out with the ticket Active on <branch>`, each followed by the ticket's title. A filing (`dispatch_handoff` op `file`, migration 117) is `Filed a ticket it found` or `Filed a bug it found · approved on its own`, with its ticket as `work`, and a refused one `A finding was not filed · <the finding's first line> · <why>`, so the finding of an orchestrator at a project's limit is in the log |

Only Rhythm's own words, T3's titles and what the reader reads already, plus the words of a question while T3 holds it
and a key card's label while it is open (never kept): never a message, a transcript, a key or the reason a lead gave for
a conflict. A question's words go to a person only: a reader that is not the app's own (an AI client reading the feed
through Rhythm's dashboard tools) gets each question with `items` empty, `answerable` false and the reason `A person
answers it on Agent Team or in T3.`, and each key card with `label` null.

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

## Key cards in a thread

**What T3 holds.** An agent that needs a key, a token or a password from the owner asks with T3's `request_secret`: T3
opens a private card in the agent's own thread, and the agent's turn waits on it until the owner fills it in T3, declines
it, or it closes by itself at its time limit. T3 (0.1.13) counts no card in the thread's `pendingRequestCount`, lists
none with `t3_pending_request`, and its listing names none. The card is a turn item of the thread, of type
`secret_request`, status `waiting` while it is open (`completed` once saved, `cancelled` once declined, timed out or its
turn ended), titled with the card's label, on the run that asked; beside it is the `request_secret` call itself (a
`dynamic_tool` item, `running` while the card waits). Only the activity view of `t3_thread_read` shows them, and the card
waits only while its run is live.

**How Rhythm notices one.** The minute's pass already reads every thread that runs a turn
([agent-sessions.md](agent-sessions.md#observing)). For such a thread (preparing, queued, starting, running or waiting)
that read takes the newest 8 items of its activity, each item's text cut to one character, instead of one message: no
call more. A thread that runs no turn holds no card and is read as before. A card counts when the read shows an item of
type `secret_request`, status `waiting`, on a run that is live in the same read (its active run, or a recent run that is
preparing, starting, running or waiting), as T3's own page counts one. While someone watches Agent Team, a quick pass also
reads a running thread that went quiet with something new: T3's `itemCount` the same at this listing as at the one
before, and not what it was when Rhythm last read the thread. An agent waiting on a card adds no item, so its card shows
within one or two quick passes (15 to 30 seconds), and within a minute otherwise; a busy agent, whose count moves every
pass, is left to the minute's pass, so watching adds no read for it. A thread holding a card is read again at every pass,
quick or not, so its row goes within one pass once the card is filled, declined or timed out, at once when its thread
runs no turn, and when the thread leaves the listing.

**Never a value.** Rhythm reads a card's type, status, title (its label), run, id and time, and nothing of any item's
text: the `request_secret` call's input may hold a value pasted into a chat, and one character of it is all a read
returns, read by nothing. What the read found is kept in the engine's memory only, as for questions: replaced at each
read, lost on a restart and rebuilt from T3 by the next pass, never written to the database or a log. A card is never
answered from Agent Team: a key goes into T3's card and nowhere else.

**How the page draws one**, under Needs you after the questions: its project and label ("A key card waits in T3" when the
reader gets no label), then "A key card waits in T3 · <title> · <who asks> · waiting <time>", and for a lead "<n> tickets
wait behind this card"; then "Fill it in T3: a key goes into T3's card and nowhere else. The card closes by itself at its
time limit."; **Open in T3** (or "Open it in T3." without a link) and **Open the ticket**. The session counts as needing
the owner wherever a question counts: Needs you's number, the summary's "need you", a project's "N need you" link and its
tickets waiting behind, its planet or robot amber ("needs you"), and a lead's line ("waiting for a key from you for
<time>"); and in the engine's `Asking()`, so Projects says a person owns the next action of its work, dispatch holds its
notices to the thread until the card closes, and the operator's commands see it ask (`asks_owner_since`). On the Planets,
the robot's card says "A key card waits in T3: <label>" with **Open in T3**.

## Checks on Needs you

A check is something a person must run, kept as a receipt of the work layer
([work-layer.md](work-layer.md#checks-a-person-runs)): a lead's check (`report_work` with `kind: "check"`), the **ship
check** the engine raises for a lane whose verified tickets wait for the owner to merge and deploy, and the person's
check of work a session outside T3 closed, and a card the fresh checker raised on a goal
([dispatch.md](dispatch.md#the-checker)): a hard rule at risk or broken, an Ask me when line decided without the owner, a
done-line only a person can test, or a lead's dispute of a finding. They all look alike: the ticket, the check's action, who owns it, why, and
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

**A goal asks the Learn question here too** (starter version 26, migration 137;
[dispatch.md](dispatch.md#closing-a-goal-the-learn-question)). On a goal whose project has a charter (its card's
`work.goal.learn.charter`, which the `work` feed carries as Projects' does), the card's words add "and say whether it
moved you toward the vision", and **Close** asks below the line: "Did this move you toward the vision?" with **Yes**,
**Partly**, **No** and **Too soon to tell** as a group of buttons, one pressed at a time (`aria-pressed`; the one pressed
keeps the focus), then "Anything to add? One optional line." (at most 280 characters) and "A no or a partly becomes a
suggested change of the project's charter, here under Needs you: it goes in only when you tap Apply." **Close it** waits
for the line and one of the four. Its five seconds say the answer too ("Closing: “<line>” · Partly · Undo in the toast");
**Undo** gives back the line, the answer and its own line. Then the write is `close` `{work, revision, summary, learn,
line}` (`line` only when one is written), the same write Projects' Close sends. The answer picked and the line being
written survive a feed refresh. A goal whose project has no charter, and any other ticket, closes exactly as before, with
no question.

A ticket in Review that is not yet yours to close stays out: its open check already shows under Needs you (once, as its
check), and a live claim, a lead still to verify or a piece still open each speak for it elsewhere. The counts follow the
list: Needs you's count, the summary's and the card's "need you", a project's "N need you" link and Needs you opened from
it, and the project's planet and row ("needs you") all count these tickets. With edits off the list is drawn, its
**Close** unused.

### A goal's Learn question under Needs you

A Done goal whose Learn question waits (starter version 26): closed without an answer (by a page before version 26, or
before migration 137), or a "too soon to tell" whose day has come. The `team` feed lists each in `learn` (`Learning` in
`AgentTeamClose.cs`: in a project with a charter, of a goal the reader sees, the longest waiting first, at most 20; each
`{work, graphId, title, project, learn}`, `learn` as a goal's card gives it). Needs you shows each after the charter's
cards: its project and title, why it asks ("You closed this goal without answering its Learn question." or "Its day has
come: you said it was too soon to tell."), the question, "Anything to add? One optional line, sent with your answer." and
the four answers, none marked: one press answers. It waits five seconds in a toast with **Undo** ("Recording “No”"), as a
check's answer does, then sends `close` `{work, learn, line}`; taken, it leaves at once and stays out until the feed no
longer lists it, and a No or a Partly brings the charter's suggestion under Needs you on the next read. Refused, the toast
says why and it is asked again. With edits off its answers and its line are drawn, unused. A project's "need you", its
row and Needs you for it count it, as they count a ticket to close.

## A charter's suggestions and changes

A project's charter changes only on its owner's word (migration 132; [security.md](../security.md#a-projects-charter)
has what it protects and what it cannot tell apart; [grill.md](grill.md#who-may-change-a-charter) the engine side). Needs
you (starter version 25) shows what waits on the person about one:

- **A suggestion**: new words a chat on a login not marked as speaking for the person sent for a charter, a memory it
  offered for an empty charter box, or the charter with a Learned line the person's own No or Partly at a goal's close
  wrote at the end of its Vision ("From someone on the app"; [dispatch.md](dispatch.md#closing-a-goal-the-learn-question)). Its card names the project, who sent it ("From a chat on `<login>` (client
  `<label>`)") and when, and shows the words now beside the suggested ones. **Apply** saves exactly the stored words;
  **Not now** lets it go. A suggestion the charter moved past says so, with Apply off: only Not now. Any login that
  reads a charter may suggest words for it (migration 133), but only a person who may change the charter applies them,
  so a person's Needs you lists only the suggestions that person may apply (`mayApply`, `Charters.Waiting`): with
  per-person scopes on, for a Family charter a person wrote, its author or a Family admin. The charter's page on
  Projects shows the one waiting to every reader.
- **A change**: one a chat on a marked login made (or a person on another login, at the app or the terminal). Its card
  says who made it and how, with the words before and after. **Undo** puts back the version before, while the charter
  has not changed again since; **Seen** puts the card away. It shows for 30 days.
- **The standing rules for agents** (migration 145, starter version 29; [security.md](../security.md#the-standing-rules-for-agents)):
  a suggestion for the core capsule's `agent-rules` slot (`slot: "agent-rules"`, `project` null) shows the same card on
  every view, titled "Standing rules for agents: words offered for them" (the first words, for the empty slot) or "...:
  new words suggested for them", with Apply only while the slot is as the suggestion read it, Not now, and **Open the
  memory**. A marked login's change of them has no card.

Each tap waits five seconds with Undo in the toast, as an answer does, and goes through the `answer` write. **Open the
charter** opens the memory. The counts include them: Needs you's count, the summary's and the card's "need you". With
edits off the cards are drawn, their taps unused. The feed holds the words for a person on the app only: another reader
gets each card with its words null. Only a person taps: the engine refuses Apply, Not now, Undo and Seen from an AI
client's login, whatever a page sends.

## The team writes

A dashboard declares one write per verb: `{name, kind: "team", verb}`. No Undo: each has its own record. A team write
names no star, like a session write, so save_dashboard and the studio take a page whose only feeds are team, sessions
and memories.

| Verb | Change | What it does | Refused when |
|---|---|---|---|
| `answer` | a question's `{connection, thread, question, answers, request}`, a check's `{work, decision, choice, revision}`, or a charter's `{suggestion, choice}` (`apply` or `dismiss`) or `{notice, choice}` (`undo` or `seen`) | a question: sends the answers back to the thread that asked, once ([above](#questions-in-a-thread)); a check: records A or B on its receipt and wakes the lead that follows it ([above](#checks-on-needs-you)); a charter's suggestion: applies its stored words exactly, or lets it go; a charter's change: puts back the version before, or marks it seen ([above](#a-charters-suggestions-and-changes)) | a question: see above; a check: the ticket isn't one the reader reads, or is finished; the revision is not the ticket's now; `decision` is not the check's id; the check is answered or obsolete; a charter's: the login is no person's on the app ("A charter's suggestion is applied, and its changes undone, by a person on the app, never by an AI client."), the suggestion was decided already or the charter moved past it (`apply`), or the charter changed again since the change (`undo`) |
| `dispatch` | `{mode, connection?}`, or the supervision switches' `{connection?, review?, minutes?, archive?, graceMinutes?}` | `paused` or `on` for every project of the T3 named (or the only one that dispatches); a pause drains: running work goes on, nothing new launches, wakes or moves. With any of the switches' members (never with `mode`), the orchestrator's reviews and automatic archive ([below](#the-orchestrators-supervision-switches)): each the value wanted, as `rhythm dispatch supervision` takes it ("Reviews on, every 30 minutes.", "Automatic archive off."); a change that changes nothing answers `unchanged` | dispatch is off there (an operator's `rhythm dispatch resume` turns it on); more than one T3 dispatches and none is named. The switches: the page may not change settings ([below](#settings-from-a-page)); a value out of its range; a grace under a day with archive on for all sessions ("Automatic archive across sessions needs at least one day of grace. ...") |
| `handoff` | `{note, revision, how, request?}` | `t3`: picks it up and launches a session in the personal project at full access, on the model pool's first target that can run, told to read the note itself (its words never travel in the message); `copy`: picks it up for the person, who copies its context for another app; `done`: closes it | the note isn't a hand-off the reader reads; the revision is not the note's now; it is picked up already (until its hand-off pickup runs out) or done; for `t3`, no request id, or no personal project that can launch |
| `pool` | `{connection?, revision, pool}` | saves the pool: `pool` is exactly what `rhythm dispatch pool set` reads, `{targets, reserveInstances, orchestrator}`, checked against what T3 lists as pool set checks it; the summary carries its warnings ("Pool saved: 4 targets, spare kept for last.") | the page may not change settings ([below](#settings-from-a-page)); `revision` is not the saved pool's now ("The pool changed since this page read it. Reload, then try again."); the pool does not parse or does not check ("Nothing was saved: ...") |
| `limit` | `{connection?, target, until}` or `{connection?, target, clear: true}` (or `instance` and `model` in place of `target`, `model` `*` for every model of the account) | marks a target out of usage until a time, or clears its limit ("beta marked out until 18:00 CET.", "beta's limit cleared.") | `until` has no offset, is past, or is more than 14 days away; the target is not the pool's |
| `rules` | `{project, ship?, lead?, worker?}` | a project's ship rule (`true`: its lead may merge and deploy without asking) and pins for its leads and workers (`model:<target>` falls back, `model-require:<target>` waits for it, `""` the pool's order) | the page may not change settings ([below](#settings-from-a-page)); another T3 dispatches the project, or none does; the target names nothing in the pool; all three fields are omitted ("Change ship, lead or worker.") |
| `close` | `{work, revision, summary, learn?, line?, call?}`, or `{work, learn, line?}` | Projects' Close ([below](#projects)), and Close under Needs you on Agent Team ([above](#yours-to-close)): a ticket in Review that is the owner's to close becomes Done, with `summary` (one line, at most 280 characters) kept as its summary, as a person through the app (`work_owner_close`, migration 111; history `work_changed`, client `Projects Close`) ("Closed <title>: Done."). With `learn` (`yes`, `partly`, `no` or `later`) and an optional `line` of at most 280 characters, a goal's Learn answer is kept in the same transaction (`goal_learn`, migration 137, [dispatch.md](dispatch.md#closing-a-goal-the-learn-question)), and the summary adds what became of it ("Kept: it did not move you toward the vision. A change of the <slug> charter waits under Needs you on Agent Team: Apply adds your answer to its Vision."). Without `summary`, the answer alone, on a Done goal ("Kept: too soon to tell. It asks again on <day>."; a "too soon" after the last one answers `unchanged`). With `call` (`ready`, `private` or `pending`), a code ticket's public release call is set as its tag in the same transaction, before it moves (migration 149, [work-layer.md](work-layer.md#public-release-calls)), and the summary says it ("Closed <title>: Done. Its public release call: keep private."). | the login is not the app's ("A person closes a ticket from the app"; a Learn answer alone: "Only the owner answers whether a goal moved them toward the vision, on the app: an AI client may not answer it for them"); the revision is not the ticket's now; no line; and in the words its card's `work.close.reason` gives ([below](#projects)); a Learn answer that is not one of the four, a line too long or with no answer, a ticket that is no goal, a goal not Done, a project with no charter, and a goal answered already ("You answered it already: no."), refusing the close with it; a code ticket that needs its public release call without one ("Pick its public release call first: Ready, Keep private or Pending. Nothing was changed"), a call where none is needed, and a call that is not one of the three |
| `status` | `{work, revision, state, summary?, call?}`, or `{work, revision, delete: true}` | Projects' status menu ([below](#projects)): a person's own change, which always goes through. First it ends the work on the ticket, in the same transaction (`work_owner_state_end`, migration 112): an approval in force that was ever handed to a lead is withdrawn as `rhythm dispatch end <ticket>` withdraws one (its untold notices closed, its lead told once by a `withdrawn` notice, dispatch's log recording `ended` with the reason "Set to Ready on Projects."); with Done, Cancelled or delete, an approval never handed goes too; any live claim ends (`work_released`, cause `person`); every check still open on the ticket (a ship check, a lead's check, the person's check of outside work) is closed by one receipt of the engine's that supersedes it, and a closed check that covers other tickets too (a lane's ship check over the lane's other verified tickets in Review, the person's check of outside work over the other tickets of its closing report still in Review) is raised again, the same check, on the first of them (`work_owner_state_cover`), so they stay under Needs you and its Mark completed moves them. Then `state` is set as the app (`work_owner_state`; history `work_changed`, client `Projects status`), with `summary` (one line, at most 280 characters) for `done` or `cancelled`, and for `done` of a code ticket whose project makes public release calls its `call` (`ready`, `private` or `pending`), set as its tag first in the same transaction (migration 149; "Set to Done: <title>. Its public release call: ready, so it waits in the Releases queue."). Back to Backlog or Ready, the ticket leaves its open lane (the lane finished when that empties it, so a new worker claims it on a branch of its own, and an agent's `update_work` moves it again), and an agent's assignee (an agent's label, no person) goes once no live claim and no approval in force are left, whatever the change ended, so a reopened ticket is nobody's and Good to go takes it again. `delete` ends the same work, cancels the ticket as `cancelled` does (summary "Deleted from Projects"; one already Done or Cancelled keeps its state), so a lane, a check or a lead reading it sees a cancelled ticket, then puts it in the trash with its links as the app's forget does (`work_owner_state_delete`), where Memories brings it back, Cancelled, for 14 days. ("Set to Ready: <title>. Its lead's work ended, and the lead is told; the session's claim ended."; while dispatch is paused or off, "...and the lead is told when dispatch resumes"; "Cancelled and moved to the trash: <title>. Memories brings it back for 14 days.") A state it has already answers `unchanged` and ends nothing. | the login is not the app's ("A person changes a ticket's status from the app"); the revision is not the ticket's now ("The ticket changed since this page read it (revision <n> now). Reload, then change it again"); a state that is none; Done or Cancelled without its line, or a line with any other state; `delete` with a state, a line or a call; Done of a code ticket that needs its public release call without one ("Pick its public release call first: Ready, Keep private or Pending. Nothing was changed"), a call with any state but Done ("A public release call goes with Done only."), on a ticket that needs none, or that is not one of the three; and in the words its card's `work.status.reason` gives ([below](#projects)) |
| `note` | `{work, revision, text}` | Projects' note ([below](#projects)): `text` (a few lines in the person's own words, at most 1000 characters) is added to the ticket memory itself as a dated update, as `append` adds one, by a person through the app (`work_owner_note`, migration 113; history `appended`, client `Projects note`); when dispatch has a lead on the ticket, that lead gets one `note` notice ([dispatch.md](dispatch.md#the-inbox-and-wake-ups)). "Note added to <title>. <whom it tells>" | the login is not the app's ("A person adds a note from the app"); the revision is not the ticket's now ("The ticket changed since this page read it (revision <n> now). Reload, then add the note again"); no words or more than 1000 characters; a ticket the reader doesn't see now (one held for review included: "That work item isn't here."); a note that would hold the ticket for review (its words screened, or the ticket past its size), which is not saved, so a note never stops the work on a ticket ("Nothing was saved: this note would hold the ticket for review (<why>), and a held ticket stops the work on it. Say it in other words.") |
| `grill` | `{work, request, retry?}` | Projects' Grill it ([below](#grill-it)): a T3 session on a Backlog or Ready ticket no agent works and nobody approved, its first message the install's grill prompt with the ticket's id put in, launched through the session write `launch`'s own path on a lead's model ("Grill started in T3 on alpha: its questions show under Needs you on Agent Team."); while a grill of the ticket is starting or running, answered with that one (state `unchanged`) | the login is not the app's ("A person starts a grill session from the app."); no request id; Grill isn't set up; and in the words its card's `work.grill.reason` gives ([below](#grill-it)) |
| `charter` | `{suggestion, choice}`, or `{memory, to, revision}` | Projects' Charter view ([below](#the-charter-view)): a suggestion applied (its stored words, exactly) or let go, as with `answer`; or the charter put back to version `to`, saved again as a new version, while it is still at the `revision` the page read ("Put back: the charter holds revision 2's words again, as a new version.") | the login is no person's on the app; the suggestion was decided already or the charter moved past it; `to` names no kept version; the revision is not the charter's now |
| `package` | `{project, target, tickets, request}` | Projects' Package these ([below](#the-releases-view)): one release ticket for the target's waiting tickets (`target` `public-github`; `tickets` the 1 to 100 ids the page showed), filed in the project in Backlog, tagged `release` and `public-release`, linking each as `drawn_from`, in one transaction under a lock on the project and target. The page then sends the board's own Good to go for it. While that target's release ticket is open it files nothing and names it (`unchanged`). The answer adds `{work, revision, project, filed, approved, tickets}` | a login other than the app's ("A person presses Package these, on Projects in the app."), a target with no queue, a project not read or not the Household's, nothing waiting, a waiting list that changed since the page read it, and words that would be held |

A verb this list doesn't have, the old name included, is refused with the list: "A team write's verb is answer,
dispatch, handoff, pool, limit, rules, close, status, note, grill, charter, package."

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

The agent's view (which a moon on the Sky and a robot's **Controls** on the Tower both open, so the two views never
differ) has two more controls, each a session write ([agent-sessions.md](agent-sessions.md#controls)): **Archive**
`{name, kind: "session", verb: "archive"}` and **Start fresh** `{name, kind: "session", verb: "fresh"}`. Each view
declares 12 writes, all a page may: archive, its Undo and Archive all finished are one write, told apart by their
change. Only the app's login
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

**Supervision history.** The Orchestrator view shows the last recorded assessment, the next review or wait, and the reason and result for each managed session hygiene decision. A finished managed session the records cannot prove safe is listed there with its reason and no result, for a person to archive from its own card. A confirmed managed archive offers **Undo archive** there after a page reload or engine restart. Restoring the thread also exempts it from automatic archive. Projects shows the local reason when a lead has a coordination suggestion. Reviews and automatic archive are switched on and off there too ([below](#the-orchestrators-supervision-switches)), or by the host operator's command. See [dispatch supervision](dispatch.md#proactive-supervision).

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

## The orchestrator's supervision switches

**Agent Team → Orchestrator** (the sun's view, the same on every view) always shows **Supervision settings** where
dispatch is set up, both off included: **Reviews** (On: the orchestrator is asked to review active work every N; Off)
with its switch and **Review every** (10, 15 or 30 minutes, 1, 2, 4 or 12 hours, 1 or 7 days), and **Automatic archive**
(On: finished managed sessions are archived after N; Off) with its switch and **Archive after** (1, 2, 3, 7, 14 or 30
days). A value saved that is none of these (set with the command) shows as itself. Each control sends the `dispatch`
write's change ([above](#the-team-writes)) with the value wanted: `{connection, review: true}`, `{connection, minutes:
60}`, `{connection, archive: false}`, `{connection, graceMinutes: 1440}`. Agent Team declares all 12 writes a page may
(`Dashboards.MaxWrites`), so the switches are the `dispatch` write, told apart from a pause by their change, and a page's
Allow edits for it covers them.

The engine changes them as `rhythm dispatch supervision` does (`DispatchStore.SetSupervision`, the same columns, so each
way reads what the other wrote): reviews 10 minutes to 7 days, a grace of at least a day with archive on for all managed
sessions, and untold review requests closed when reviews go off. Only where the page may change settings
([below](#settings-from-a-page)); an agent's login is refused ("Changing dispatch settings is not available to this
login"), and the feed it reads has `editable.ok` false, so its page draws no switch. Not editable: each setting's state
(`on`/`off`), the reason, and the command for the engine's host. A refusal shows in the toast in its own words. One exact
thread's archive (`--archive <thread>`) stays the operator's: the row says "On for one session, set on the engine's host"
(`archiveOne`, never the thread's id), and its switch turns it off. **Session hygiene** below keeps its reasons, states
and **Undo archive**. The timeline's **Supervision settings changed** names the person who changed them on the page, or
says the engine's host, with what they are now ("Supervision settings changed · reviews on, every 30 minutes · automatic
archive on, after 1 day").

## Settings from a page

Named pools, the Orchestrator row, a project's ship rule and its Lead and Workers rows, and the orchestrator's supervision switches may be changed from a page only where the operator allows it for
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
projects feed; `dispatch.supervision.editable` in the team feed). Not ok: the value without its control, the reason, and the command for the host, for example "Changing
these from a page is off for this T3. On the engine's host: rhythm dispatch configure --page-settings on", "Only a
Family admin changes these here (the operator makes one with rhythm family admin <id>)", "Another T3 dispatches this
project: ...", or "No T3 dispatches this project yet, so a page does not change its rules: ...". A write sent anyway (a
stale page) gets the same words back as a refusal. The `rules` and `supervision_settings` events in dispatch's log record
`by`: `page` or `operator`.

## Projects

The Projects starter (version 22, `projects.html`) shows the work of every project on one board ([below](#the-work-board)):
what waits on you, the tickets by state, and the milestones; and the ideas inbox. Version 2 added Good to go, the rules and the plain words; version 3
added Close; version 4 added the status menu, Add a note and Grill it; version 5 added Filed by agents, with Good to go
and Drop; version 6 opens at a ticket another page names; version 7 makes each ticket a compact card that opens in a
panel; version 8 opens a ticket another page names each time it is asked, the same ticket again included. Version 9 adds the worker pin beside the lead pin. Version 10 adds the Charter view ([below](#the-charter-view)). Version 11 offers a charter suggestion's Apply only to who may apply it. Version 12 adds Good to go on a goal and Stop goal (migration 134). Version 13 lists the fresh checker's findings in a goal's panel (migration 135). Version 14 adds Grill it on an idea, an idea's verdicts and its look-back, and the grill's record ([below](#grill-it-on-an-idea)). Version 15 lists a goal's done-lines with which are met, and asks the Learn question when you close a goal (migration 137, [below](#closing-a-goal-and-learn)). Version 16 adds the Lead and Workers account and model rows. Version 17 is the install's one Projects page ([One Projects dashboard](#one-projects-dashboard)): a search, the filters Blocked, Yours and Needs a look, a sort, eight cards a lane, one milestone's board, counts under All projects, Choose several, and the install's own sources under Ideas. Version 18 adds the Releases view ([below](#the-releases-view)). Version 19 asks for a code ticket's public release call on Done and Close. Version 20 draws its own card in a corner of Home and on the launcher ([below](#the-projects-card)). Version 21 makes Work shorter, with what waits on you first and filters that combine and are kept on the device ([below](#the-work-board)), and puts Grill it back on an idea's card. The panel draws a ticket's controls in this order: Good to go, Undo or Withdraw approval, Drop, Close, then (after
its words) Grill it, the status menu, Add a note.

- **Cards** (version 7): each ticket on Work and Filed by agents, each idea in the ideas inbox, and each project's guide,
  is a compact card: its title, the press that opens it (a press anywhere on the card but on its own button does too; a
  44px target; a long title ends in an ellipsis, and the opened ticket has all of it); a mark when it wants the person,
  with a mint edge: "Waits for your Good to go", "Waits for you to close it", "Closing in a few seconds", "Not sent yet:
  open it to finish" (a note, a Close line or a status question started and put away), "Assigned to you", or, with a red
  edge, "Refused: open it to see why"; Blocked, Needs a look, its project (unless the board shows one project), its type
  and its state (unless it stands under it); its dispatch line; who filed it; and a milestone's pieces done. A card that offers Good to go (with its prerequisites), Undo or Close keeps that one button, so the common press
  stays one press: Good to go and Undo send at once, Close opens the ticket with its line ready and the focus in it, and
  while a Close waits its few seconds the card offers its Undo. Withdraw approval, Drop and every other control are in
  the panel only. On the one list, and among what waits on you, a card's facts are one line beside its button, cut with an
  ellipsis, and a mark the button says too ("Waits for your Good to go") is left to the button.
- **The panel**: pressing a card opens its ticket: Back to the board and Hide, its title (which takes the focus), its
  project, type and state, who holds it ("Held by <claim label>", "Assigned to <name>" or "No one holds it now."), its
  dispatch line, who filed it, its pieces and what it waits for (and, from version 17, which open tickets need it, when
  it is due, Overdue once its day is over, and its tags), its approval and why not, Drop, Close, its words in full
  (the feed's `fullText`; "Open memory for the rest of its words." when the feed cut them), Open memory, then Grill it,
  the status menu and Add a note; each refusal in the board's words under the control that met it. At 900px of the
  page's own width and more (the page has a frame of its own, so a page in a narrow pane counts as narrow; never the
  device), the panel sits beside the board, sticky and scrolling on its own, and the board stays in view and in use, its
  columns taking the room left (two to a row under 700px); pressing another card swaps the panel to it.
  Hide or Escape puts it away (Escape in a line or a note being written puts that away first), and the focus goes back
  to the ticket's card. Narrower, the ticket takes the board's place at full width, with Back to the board held at the
  top; Back returns to the board where it was left, the focus on the ticket's card. There is no backdrop and no dialog:
  nothing covers the board. The open ticket stays open across a refresh, whichever view or project the board shows; one
  that leaves the feeds keeps its title and the board's last words of it ("In the trash: Memories brings it back for 14
  days.", else "It is no longer on this board."). A line or a note being written keeps its words, its focus and its
  cursor across a refresh, and stays when the ticket is put away.
- **Opened at a ticket**: when another page opens the board naming a ticket (Agent Team's Approve, a crate dropped on a
  planet's house), the delivery's `focus` is that ticket's star ([screens.md](screens.md) 10.9, Focus): the board
  outlines its card, unfolds its section and opens the ticket in the panel with the focus on its title, bringing the card
  into view beside it on a wide page. From version 21 no filter changes for it (before, the board went to the ticket's
  project): a ticket the filters in force leave out is drawn first, under **Not in this view**, until the person changes
  the filters. It does so once each time it is asked (version 8): the page acts on each new pair of the
  delivery's `focusAsked` and `focus`, so Approve pressed again on the same ticket while the board is open beside
  Agent Team opens that ticket again, and a refresh, a write's answer or the data read again keep the outline and move
  nothing. Version 7 acts once on each ticket, so the same ticket asked again in a board it has open shows nothing; from
  an app before the count, version 8 does as 7. On a narrow page the ticket takes the page, and Back brings its card
  into view. A focus that names nothing on the board opens it as it is. Good to go is still the person's own press
  there.
- **Finding a ticket** (version 17, its filters version 21): a search over a card's words, type, state, assignee, project
  and tags (on Ideas the ideas', on Filed by agents the filed tickets'), and the filters and the sort of
  [the Work board](#the-work-board), on Work and Filed by agents.
- **One project's board**: the Project filter with exactly one project picked shows its rules, its guide, Choose several
  and, where it has milestones, the **Show** menu (version 17): All work, one open milestone (its card, then its open
  pieces) or Not in a milestone. Releases and Charter open at that project, and have a Project menu of their own that
  leaves the filters alone.
- **Choose several** (version 17): on a project's board, and in an open milestone's panel, the tickets Good to go is
  offered for, as each card offers it (its prerequisites ticked with it and approved first), with **Save choices** and
  **Approve all offered**. Each is the card's own `setDispatch` write, at most 20 tickets a write; an approved ticket not
  started can be unticked (its Undo). A save that stops part way says how many went and shows each ticket as it stands.
  With Allow edits off it says to turn it on.
- **Sources** (version 17): a contents feed of the dashboard's own that the template does not declare, which the starter
  keeps when it installs over the dashboard (below), is drawn under Ideas as **Sources this page reads**, each a card with
  Open source. Nothing of it is in the template. An idea tagged `third-party-project` says **For someone else**.

- **Good to go** on a Backlog or Ready card, when the projects feed's `goodToGo.ok`: a `log` write (`setDispatch`, log
  `t3-work-dispatch`) of `{date: goodToGo.today, note: "dispatch/1 <slug> +<id>"}`, which dispatch takes as an approval
  only on the dashboard its T3 names as its board and under a write name of its `grant_writes` (`rhythm dispatch
  configure --board <id>`, [work-layer.md](work-layer.md#approvals)). With unfinished prerequisites in the same project
  that have no approval (theirs too, the whole chain, at most 20), it reads "Good to go (and 2 prerequisites)" and
  approves them with it, as the board asks; with one in another project, it is disabled: "Waits on <title> in
  <project>: approve that there first."
- **Undo** on an approved card not started (`-<id>`), and **Withdraw approval** once started, with "Its lead stops, and
  the ticket goes back to Ready." The app's own Undo notice right after a Good to go takes it back too.
- **Good to go on this goal** (version 12, migration 134, [dispatch.md](dispatch.md#goals)) on a goal's card, a milestone
  with two to five done-lines (`work.goal: {doneLines}`), in Backlog or Ready and not approved: the same `log` write with
  `+<goal>` alone, since its approval covers its pieces, with "One Good to go covers its 2 listed pieces and the pieces its
  lead writes for its 3 done-lines, each with an approval of its own. A piece that asks you (owner-decision) waits for you;
  one that names no done-line waits under Filed by agents." Once approved, until Review, **Stop goal** (`-<goal>`), with
  "Its pieces not started yet are withdrawn and not worked; the started ones finish. Its lead is told." Good to go is on the
  goal's card under Waits on you and in its panel; an approved goal is a line under Milestones, and Stop goal is in its
  panel. A live plain claim or a grill session holds a goal as any ticket, in the same words;
  in Review it is closed by you, as any milestone. A milestone with no done-lines keeps its plain words below.
- **The goal's report** (version 13, migration 135, [dispatch.md](dispatch.md#the-checker)): a goal's panel, never its
  card, lists the fresh checker's newest look of each number (`work.goal.report`) in plain lines with no button: "Checker,
  first look (the pieces): 1 finding.", then each finding in Rhythm's words with the checker's line and where it went
  ("for its lead to fix", "under Needs you", "you marked it completed", "you answered Didn't work", or its lead's
  dispute and how you settled it); a look not done says so ("about to start", "running", "ended without findings"). A
  finding still waiting on you is drawn as a warning. The cards themselves are answered under Needs you on Agent Team.
- **The goal's done-lines** (version 15, `work.goal.lines`): above its report, a goal's panel lists each done-line in its
  own words with where it stands by the checker's newest second look: "· met", "· not met yet", "· yours to test, under
  Needs you on Agent Team" (a card that waits on you), or "· not checked yet" before any second look; on a Done goal never
  looked at a second time, "· closed without the checker's second look". Not met and yours are drawn as warnings. The
  card shows none of it.
- **Plain words instead of Good to go**: a live claim labelled `Outside/…` ("A session outside T3 is working this ticket
  (Outside/3f9a12c0 - Claude Code). Good to go waits until it releases the ticket or closes its work."), any other plain
  claim ("<label> is working this ticket. Good to go waits until it releases it."), a grill session live on it ("A grill
  session is running on this ticket: Good to go waits until it ends."; one sent anyway, from a page read before the grill
  started, is recorded, and dispatch leaves the ticket alone until the grill ends: [Grill it](#grill-it)), and a
  milestone that is no goal, not yet in Review ("A milestone is closed by you when its pieces are done; it is not handed
  to a lead.").
- **Close** on a card in Review that is the owner's to close (`work.close.ok`): a milestone whose every piece is Done or
  Cancelled ("Every piece is done: close it with one line on what it delivered."), or any ticket that waits in Review for
  the owner ("It waits in Review for you to close."). Pressing it asks for one line ("What did it deliver? One line, kept
  as its summary.", at most 280 characters; Enter sends, Escape or Cancel puts it away), then waits five seconds with
  **Undo** ("Closing in a few seconds: “<line>”"), then sends the team write `close` with the revision the card gave;
  once the board takes it the panel says "Closed: it moves to Done." until the feed has it Done. A line being written
  keeps its words, its focus and its cursor when the feed refreshes. On a goal whose project has a charter it also asks
  the Learn question ([below](#closing-a-goal-and-learn)). On a code ticket whose project makes public release calls
  (`work.close.releaseCall`, version 19, [work-layer.md](work-layer.md#public-release-calls)) it also asks for the call,
  beside the line: **Public release call** with **Ready**, **Keep private** and **Pending**, one press each, no popup and
  nothing to type, with what the pick means under them ("Public-safe: it waits in the Releases queue.", "It stays private
  and never waits to go out.", "Its project lead settles it at its next batch."). **Close it** waits for one, the few
  seconds' line names it ("Closing in a few seconds: “<line>” · Keep private"), and the write sends it as `call`.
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
  stays in the panel, and its words when refused (a note that would hold the ticket for review included), with the
  note kept to send again. A note being written keeps its words, its focus and its cursor when the feed refreshes.
- **Why not, instead of Close**, in the board's own words (`work.close.reason`, which a Close sent anyway is refused
  with): a piece still open ("1 of 2 pieces done. Close is offered once every piece is Done or Cancelled."); a ticket
  whose status moves by evidence, approved for dispatch or worked in an open lane, unless it stops at Review ("This
  ticket's status moves by evidence: its lead's check or your Mark completed under Needs you closes it."); a check under
  Needs you closes it, its own or an outside session's whose closing report names it ("It waits for your check under
  Needs you: Mark completed there closes it."); a live claim ("<label> holds this ticket now: Close waits until it
  releases it or closes its work."); and an approved milestone or feature that waits on other work, which stops at
  Review whatever its lane, until its lead has verified it since its newest closing report ("Its lead verifies it first:
  then it is yours to close here.").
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
  Enter sends, Escape or Keep it puts it away); Done of a code ticket whose project makes public release calls
  (`work.status.releaseCall`) also asks for its call beside the line, as Close does, and **Set to Done** waits for one
  ("Set: it moves to Done · public release call: Keep private."); Delete asks "Cancel it and move it to the trash? Memories brings it
  back, Cancelled, for 14 days." (for a ticket already Done or Cancelled, "Move it to the trash? Memories brings it back
  for 14 days.") Set to sends the team write `status` with the revision the feed gave, once; the panel says "Set: it moves to
  <state>." (or "In the trash: Memories brings it back for 14 days.") until the feed has it so, and a refusal in the
  board's words with the question back. Without Allow edits the menu is drawn disabled; a ticket the reader may not change
  shows why instead (`work.status.reason`: "A person changes a ticket's status from the app." for a reader that is no
  app login, such as an AI client reading the feed). A cancelled ticket has it too, and the Cancelled list stays as the
  person left it, and open while one of its tickets is in the panel or was refused. Close stays for a page that sends
  it; the menu covers its case.
- **The strip** where Good to go isn't offered, with why (`goodToGo.reason`): dispatch isn't set up; this page is not
  the board dispatch uses ("On the engine's host: rhythm dispatch configure --board <id>"); its write is not one
  dispatch takes ("rhythm dispatch configure --writes <name>"); or a preview.
- **A project's rules** when one project is chosen: "Its lead may merge and deploy without asking" (a switch) and "Its
  leads run on" (the pool's order, each target "(falls back)" or "only (waits)"), sent as the team write `rules`;
  "Approved in advance" shown, set on the host. Where the page may not change them, their values, the reason and the
  command ([above](#settings-from-a-page)).
- A rules refusal goes when another project is chosen.
- **A card's dispatch line** in plain words, from `work.dispatch`: "Approved · waiting for a lead", "Approved · waiting
  for a model until 15:20", "Handed to its lead", "A worker has it on <branch>", "In review · its lead verifies it",
  "In review · waits for your check", "Waits behind its lead's question to you".
- **Grill it** on a Backlog or Ready card no agent works and nobody approved (`work.grill.ok`), below ([Grill it](#grill-it)).
- **Filed by agents** (migration 117, a view beside Work and the ideas inbox): the open tickets the orchestrator or a lead
  filed (`work.filed`), by project under "<project> · N of 3 wait for your review" (N the engine's count,
  `work.filed.projectWaiting`, so a feed that holds part of the work still counts them all; "Agents file nothing more here, but
  bugs, until you give one Good to go, drop it or change it." at 3), each card saying who filed it ("Filed by the
  orchestrator · waits for your review", "Filed by a lead · approved on its own" while that approval is in force and not
  given back: `work.filed.auto`), with Good to go (or Undo) as on Work, and in its panel
  **Drop**: the status menu's Not needed, which asks for one line and sends `status` `{work, revision, state:
  "cancelled", summary}`; where the menu is not the reader's, its words instead. On Work a ticket an agent filed says who
  filed it too, on its card and in its panel. A Good to go, Drop, a note or an edit is a review: the ticket no longer counts toward the 3
  ([dispatch.md](dispatch.md#filing-what-an-agent-finds)). A goal's piece that names one of its done-lines
  (`work.filed.doneLine`) is the goal's and is not listed here ("Filed by a lead · a piece of its goal" on Work); one a lead
  filed under a goal naming none is ("Filed by a lead under its goal · names no done-line, so it waits for your review",
  `work.filed.goal` naming the goal). Version 12.

The projects feed (`{name, kind: "projects"}`) gives each project with its `rules` and the portfolio's `goodToGo: {ok,
reason, write, today}` for the page that reads it. A memories feed gives each work item in Review `work.close: {ok,
reason, revision, since, releaseCall}` (`work_owner_close_refusal`, migration 111: null when the owner may close it, else the words
above; `since`: when it entered Review this time, from `memory_work_states`, [above](#yours-to-close); `releaseCall`:
whether Close takes its public release call, `release_call_needed`, migration 149), and null in any other state. A goal carries `work.goal: {doneLines, report, lines, learn}` (migrations 134, 135 and 137: its done-lines'
count, the checker's report, each done-line `{line, text, state}` with state `met`, `unmet`, `yours` or `unchecked`, and
`learn`, null where its project has no charter and it has no answer, else `{charter, waits, answer, line, at, asks, askAt,
suggestion: {id, state}, unsuggested}`), every other item `work.goal` null. Every work item carries `work.status: {ok, reason, revision, ends, warning, pieces, releaseCall}` (`releaseCall`: whether Done takes its public release call, migration 149)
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
`done` or `cancelled`) or `{work: <id>, revision: work.status.revision, delete: true}`. Where `work.status.releaseCall` is
true, Done adds `call` (`ready`, `private` or `pending`), the person's pick.

### Closing a goal and Learn

Version 15 (migration 137; [dispatch.md](dispatch.md#closing-a-goal-the-learn-question)). On a goal whose project has a
charter (`work.goal.learn.charter`), Close asks one more question below its line, as a group of four buttons: "Did this
move you toward the vision?" **Yes**, **Partly**, **No** or **Too soon to tell**, one pressed at a time (`aria-pressed`),
with "Anything to add? One optional line." (at most 280 characters) and "A no or a partly becomes a suggested change of the
project's charter, under Needs you on Agent Team: it goes in only when you tap Apply." **Close it** waits for the line and
one of the four. The few seconds with Undo say the answer too ("Closing in a few seconds: “<line>” · Partly"; Undo keeps
both), then the write `close` carries `learn` and `line`, and the panel shows the board's own words of what became of it
until the feed has the goal Done. The answer picked and the line being written survive a feed refresh. A goal whose
project has no charter asks nothing and closes exactly as before.

A Done goal whose question waits (`learn.waits`: closed without it, as a page before Agent Team 26 or Projects 15 and a
goal closed before 137 are, or "too soon to tell" whose day has come; it waits under Needs you on Agent Team too,
[above](#a-goals-learn-question-under-needs-you)) marks its card "Did it move you toward the vision? Open it to answer", and its
panel says why ("You closed this goal without answering its Learn question." or "Its day has come: you said it was too soon
to tell.") and asks; there one press sends the answer, with the line if one is written (`close` `{work, learn, line}`).
Refused, the board's words show under it and it is asked again. With edits off its buttons are drawn disabled, with "Turn
on Allow edits in Dashboard settings to answer it here."

Once answered, the goal's report says so in plain lines: "You said this goal did not move you toward the vision." (or
moved you, or only partly), "Your line: …", and what became of the charter change it suggested ("The charter change it
suggested waits under Needs you on Agent Team.", "You applied the charter change it suggested.", let go, or replaced by a
newer one), or why none was made (no charter then, no room for one more line, held for review); for too soon to tell,
"You said it was too soon to tell: it asks again on <day>." or, after the third, that it won't ask again. Nothing of it is
on Home.

### The Charter view

**Charter** (version 10; version 11 offers Apply only to who may apply it), beside Work, Filed by agents and the Ideas
inbox, shows one project's charter ([A charter's suggestions and changes](#a-charters-suggestions-and-changes)). With All
projects it lists the projects, each saying when a suggestion waits or no charter is there yet. For one project it shows:

- **The words**, as stored, line breaks kept, with the revision and Open memory. When a person put a second memory in
  the charter box, it says so (the capsule leaves both out) and shows the one changed last.
- **The suggestion waiting**, if any: who sent it and when, the words now beside the suggested ones, **Apply** and
  **Not now**. Apply is off when the charter moved past it. Apply shows only when the suggestion's `mayApply` is true:
  with per-person scopes on, a Family charter a person wrote is applied by its author or a Family admin, and anyone
  else reads "Only its author or a Family admin can apply it." (migration 133).
- **Its versions**, newest first, at most 12: each its revision, who made it (a person on the app, at the terminal, or
  a chat on a named login with the client's label) and what changed, its words under a fold, and **Put back** on each
  earlier one whose words are kept. Put back saves those words again as a new version.
- A project with no charter says how one is made (grill it with your agent).

The portfolio feed gives each project with a charter, or a suggestion for one, `charter: {memory, graphId, revision,
words, others, versions, suggestion}` (`Charters.Page`); the words go to a person on the app only. Each tap is the
`charter` write: `{suggestion, choice}` or `{memory, to, revision}` ([The team writes](#the-team-writes)). A refusal
shows in the engine's words above the charter. With edits off, the taps are drawn off with a line on how to turn them
on.

### The Work board

Version 21 makes Work shorter and clearer: what waits on you first, then the work under way, and the
rest behind its count.

- **One place for each ticket.** Each ticket the search and the filters take is drawn once, in the first of these that
  fits: **Waits on you**, whatever its state; **Milestones**, for every other milestone and goal; the section of its
  state, for every other ticket.
- **Waits on you** is every card with a mark of its own (Good to go offered, yours to close, a Close on its way, a refusal,
  words not sent yet) and every open ticket assigned to the person reading (`portfolio.viewer`), milestones and goals
  included. A Done goal whose vision question waits is there too: the one Done ticket the board draws without being
  asked. Under Priority first, what is furthest along comes first: In review, a goal's question, Active, Ready, then
  Backlog, in each what is assigned to you and then by priority. With nothing waiting it takes no room.
- **Counts.** A section's count is the cards it holds; beside it, "+ 2 waiting on you" says how many more of its kind are
  above. So the counts add up to the tickets, and none is counted twice. The line under the filters says how many cards
  are drawn now, of how many the sections hold ("14 of 90 tickets shown", "4 of 6 matching tickets shown"); a folded Done
  is not among them until it is unfolded.
- **Below 900px of the page's own width, one list** (a phone, a tablet upright, a narrow pane): Waits on you, In review,
  Active and Ready open, then Backlog, Milestones and Done folded behind their counts. Each heading is a button that folds
  and unfolds its section. An open section draws four cards and **Show all**, which holds the page as it opens within
  three phone screens (390 by 844) however much work there is; a wider list puts several cards on a row.
- **At 900px and more, four columns**: Backlog, Ready, Active and In review, eight cards each and Show all, with Waits on
  you as a row of cards that wraps, and the folded Milestones line, above them.
- **Done and Cancelled** tickets are drawn when asked for: State picks them, a search finds them, or on the list Done is
  unfolded. In the columns they are columns of their own then. Done and Cancelled milestones come with State only, never with a search.
- **Milestones**: one line each, its title and its pieces ("3 of 5 done"); a press opens it, with its pieces.
- **The filters** are chips above the board. **Waits on me** (exactly the section Waits on you), **Yours** (the work
  assigned to the person reading, a reader the projects feed names as a person; hidden for any other), **Blocked** and
  **Needs a look** (Active a day or more with no agent holding it, or In review two days or more with no change, counted
  from when the work feed was read) are always there, on or off. **+ Filter** offers the values of State, Project, Type
  (bug, feature, improvement, task) and Priority (1 to 4, or none): any of the values picked within one filter, and every
  filter in force at once. Each of these in force is a chip with its values and ×, which one press takes off; **Clear**
  takes off every filter and the search's words. The sort is at the end: priority (newest first within one), recently
  changed or oldest first.
- **A search or a filter never hides its own result**: a section with a match is open while one is in force (Done where
  the search or State asks for it), and a search draws every match. A fold made then is forgotten with the next change of
  the filters.
- **Kept on the device**: the filters and the sort, through `rhythm.keep` ([screens.md](screens.md) 10.9, Kept), so the
  page opens with them. The search's words are kept nowhere. What comes back is checked: a
  field, a value or a project the page doesn't know is dropped. From an app without `rhythm.keep` the page opens with no
  filters, and a snapshot of it does too.
- **Back where it was left** (version 22, dashboard navigation): when a phone had to end the page and Rhythm OS opens it again,
  it opens at the same view, with the project Releases and Charter show, the milestone Work shows, the folded and whole
  sections, and the open ticket, through `rhythm.place` ([screens.md](screens.md) 10.9, Place). Back then returns the board
  to where it stood when the ticket was opened. A ticket that is gone opens the board; a ticket asked for now wins. Opened
  any other way, the page starts at Work with nothing open.
- **A card that moves**: Good to go on a card takes it out of Waits on you at the next read; its card, with Undo and the
  focus, is drawn where it went, its section unfolded for it, and under Not in this view when the filters no longer take
  it. A ticket open, outlined or refused is drawn past its section's limit. Put away while its card isn't drawn, it leaves
  the focus on its section's Show all or heading.

### The Releases view

**Releases** (version 18, release history), between the Ideas inbox and Charter, shows one project's releases: what
waits to go out, what is being packaged, and each version that went out, for each delivery target. With All projects it
lists the projects, each with its targets, how many tickets wait and its latest version. There is no release table: it
reads the records Rhythm keeps already, each through the memories' one read predicate, in that project only.

| Target | A version is | What waits |
|---|---|---|
| **Public GitHub** | a release ticket tagged `release` and `public-release`, Done | tickets tagged `public-release-ready` (not Cancelled); once shipped, `public-release-shipped` |
| **Launcher APK** | a verified report whose `launcher-apk` check's evidence starts with the version, `0.1.27 (code 28) ...`; every ticket so verified with one version is in it | nothing: it ships with each ticket |
| **Play Store** | a release ticket tagged `release` and `google-play`, Done | nothing: each upload waits for the owner's explicit approval, so there is no queue to package |

A target is shown when it has a version, a release ticket open, or a ticket waiting; the launcher APK also when a ticket
of the project names `launcher-apk` on a `Completion checks v1:` line. A project with none says how one starts.

**A release ticket's record** is in its own words, one labelled line each, written when it ships: `Version:`,
`Released:` (the date), `Commit:`, `Tag:`, `CI run:`, `Store read-back:`, `Artifact:`, `Link:`, `Notes:` (one short plain
line each, up to 8) and `Verification:`. A line may follow a dated update (`[Update 2026-12-05]: Commit: ...`); the last
of a label wins, Notes add up. With no Version line, the first version its title names is taken, then its Done summary's
(`0.22.1/code35`, `v0.1.27 (code 28)`). It links each ticket it shipped as `drawn_from` (directed: from the release to the
ticket; `relates_to` stays free for suggestions). Anything not recorded shows as not recorded: nothing is made up.

**Each version** shows its number and build code, the day it was released (else the day its ticket became Done), its
notes (else its Done summary), Commit, Tag, CI run, Store read-back, Artifact and Source (its Link) as text, how it was
verified, and the tickets in it, or "Tickets in it: not recorded." A ticket opens in the panel when the board has it,
else its own memory; **Open its release ticket** opens the release.

**Package these** (Public GitHub, where Good to go is offered) is one press for the tickets waiting. It sends the team
write `package` ([The team writes](#the-team-writes)), which files one release ticket in the project in Backlog, its
words saying it is approved for the packaging only (cut the candidate, run the checks, write the notes) and that
publishing waits for the owner's explicit approval under Needs you; then, once the read after the write shows that ticket,
the page sends the board's own Good to go for it (`setDispatch`, `dispatch/1 <slug> +<id>`), so its approval is the one
any ticket gets and dispatch hands it on. No new approval step and no pipeline: the project's own rules decide every
push, tag, upload and publish, and those wait for the owner. While the target's release ticket is open, a press files
nothing new and names it, and sends its Good to go if it has none; Package these is not offered while it has one. With
Allow edits off it is drawn off with how to turn it on; where Good to go is not offered, the reason shows instead.

The portfolio feed gives each project `releases: {targets: [{key, name, queue, shipped, waiting, packaging, versions}]}`
(`MemoryStore.Releases`, `engine/src/Core/MemoryReleases.cs`); `waiting` is null for a target with no queue, and a fault
reading them leaves `releases` out of every project, which the view shows as "This project's releases couldn't be read
just now."

**The release coordinator's report** carries the record, so a version appears with no second entry by hand: a public
release's ticket gets the labelled lines and its `drawn_from` links when it ships; a launcher build's verified report
starts its `launcher-apk` evidence with the version; a Play build's release ticket (tagged `release` and `google-play`)
gets its Version, Store read-back and Verification lines.

### The Projects card

In a corner of Home (compact or tall, under the title Home draws) and on the launcher (version 20, release summaries) the
page draws only its card, with no controls and nothing to scroll; Home's and the launcher's own press opens the board.
Before it, the launcher had no card of the page's own and fell back to its generic summary, which showed the first feed
it knew: an install's own source under Ideas ("From your source", the document's title and its time of reading).

- **Three columns**, Active, Review and Ready: the tickets in that state as the board counts them, in a project the board
  shows (the projects feed), a milestone not counted, a blocked ticket counted in its state. Backlog is not a column.
- **One line under them**, the first that holds: what waits on you, in the board's words ("2 wait for your Good to go",
  "1 waits for you to close it", or "3 wait on you" when the kinds are mixed: a lead's question or check, Good to go on a
  Ready ticket the board offers it on, a ticket in Review yours to close; Review alone never waits on you); else "2
  blocked by other work"; else "Now:" and the first Active ticket by priority, in two lines at most; else "Nothing
  active, in review or ready".
- **What it reads.** Home reads every feed whole, so the work feed holds every ticket. The launcher reads a preview
  (`&preview=1`: each memories feed's 20 newest, with `count` of all), so there each column comes from its state's own
  small feed, `pipelineActive`, `pipelineReview` and `pipelineReady` (`where: {work: true, state}`, limit 20, no full
  text), whole while 20 or fewer tickets are in that state. The page's board ignores those three.
- **Unknown is never 0.** A count that can't be read (its feed, or the projects feed, unavailable) is a dash in a dashed
  box, and the line says "Can't read the work now" or "Can't read your projects now", the feed's reason in its tooltip.
  A count read in part (more in the state than its feed gave, or the work feed cut with no state feed) is the tickets
  seen and "+", and the line's count takes the "+" too. 0 is a count read whole.
- **Its shapes.** On the launcher it draws the header the launcher's previews draw (one line 8 px in, the mark first
  while there is room, the title in Manrope 650 at 15 px, the mint opening arrow); in a corner of Home it draws none.
  What a short tile can't hold is left out whole, the line first, then the header, never cut through.
- It opts into the launcher's own preview with the marker `<meta name="rhythm-launcher-preview" content="1">` first in
  `projects.html`, which the starter puts before the shared style (`StarterWorkspace.Draft`), as Agent Team's views do.

### Grill it

**Grill it** starts a T3 session on a ticket that asks the person about it, one question at a time. Its first message is a
prompt the install keeps, never one a page sends: the operator saves it on the engine's host, for the T3 that dispatches
the ticket's project (`rhythm dispatch configure --grill-prompt "<text with {ticket}>"`, or `--grill-prompt-file <f>`;
`--no-grill-prompt` clears it; [dispatch.md](dispatch.md#the-settings-of-each-t3)), and `{ticket}` becomes the ticket's
id. The prompt may name a skill or say what to ask; Rhythm keeps it only in the T3's settings (dispatch's log records
that one is set, never its words), and a feed never gives it. With `memory.grill` on, a prompt that asks the session to
call Rhythm's `grill` tool with the ticket makes it run the same grill as every chat, from the instructions the install
keeps ([grill.md](grill.md#grill-it)); the session then writes back through the memory tools as any grill does.

- **Where it starts**: in the one T3 project mapped to the ticket's project, on the T3 that dispatches it
  (`dispatch_connection_of`), titled "Grill: <the ticket's first line>" ("Grill: a private ticket" for a private one).
- **On which model**: the one a lead of that project would get now, as dispatch picks a lead's: the first available target of the project's Lead row, with its selected effort,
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

### Grill it on an idea

Version 14 (migration 136, [grill.md](grill.md#an-idea-from-the-ideas-inbox)). An idea in the ideas inbox opens in the
panel as before, with Grill it under its words, the verdicts its grills ended on and, once a verdict's day comes, its
look-back.

Version 21 puts Grill it on the idea's card too, wherever the opened idea offers it: one press there
starts the same session, and the card then says it is starting, that it runs, or offers Try again, as the panel does.
What a grill is and where it runs is said once, in a line above the list. Why an idea offers none stays in its panel. The
notes about how ideas are captured, which the same feeds hold (tagged `inbox-guide`, `capture-rule`, `capture-workflow`,
`standing` or `idea-inbox`), are never listed as ideas, nor counted.

- **Grill it** sends the same team write as a ticket's, `{idea, request}` (or `{idea, request, retry: true}`), and is
  offered, refused and shown as a ticket's is: one at a time, "Starting a grill session…", the running session's words,
  Try again for a launch whose answer was lost, the board's words when refused. The card says beside it: "A T3 session
  asks you about this idea, one question at a time, under Needs you on Agent Team, and ends in a verdict: go, test first,
  park or drop. It runs in your ideas folder."
- **Where it starts**: the T3 project mapped to `project-ideas` (the idea's own when it is in that project, else the one
  of the idea's subject, else the household's) on the T3 that dispatches it, at the folder's root with no worktree, on the
  model a lead of `project-ideas` would get and at its leads' permission mode. Its first message is Rhythm's own
  (`AgentTeam.IdeaGrillMessage`): it never reads the install's grill prompt. The launch is recorded in `agent_actions`
  with no work item, and in `work_grills` with the idea as its ticket.
- **Why not**, in the write's words: "Grill starts in the ideas folder: the T3 project mapped to project-ideas, and there
  is no project project-ideas yet. Make it, then map a plain folder to it in Settings → Connections."; the place's own
  reasons as a ticket's ("… no T3 that dispatches maps it …", "More than one T3 project is mapped …"); "Grill it on an idea
  hands the session Rhythm's grill tool, which is off in this install (memory.grill)."; and `idea_grill_refusal`'s:
  "That memory is not in the ideas inbox …", "This idea is held for review: approve it in Memories first.", and "This idea
  went ahead as the project <slug>: grill that project instead." Only a person at the page starts one.
- **Its verdicts**: the card says "Grilled: <verdict>" or "Went ahead: <slug>"; the panel says the newest open verdict
  ("Grilled: park." or "The grill said drop; you decided go."), its reason, its "Bring it back if" line, the test and its
  day, the project it became, how its look-back was answered or the day it comes back, and how many earlier verdicts a
  later grill settled.
- **Its look-back**: once due, the card says "Its look-back is due: open it" with a mint edge, and the panel asks: a go
  "how did going ahead turn out?" (It worked out, It didn't, Not yet); a park or a drop "bring it back with Grill it, or
  leave it?" (Leave it, Not yet, and Grill it below); test first "Grill it to say what the test showed." (Not yet, and
  Grill it). An answer is the team write `grill` with `{decision, revision, answer}` (`right`, `wrong` or `unknown`), the
  revision the feed gave, kept by `record_memory_outcome` as the app's login ("A person answers a look-back from the
  app." for any other). A verdict a newer grill settled is refused ("A newer verdict on this idea settled that one: its
  look-back is over."), as is an answer the verdict does not take. What the board said stays until the feed has it.
- **Without Allow edits**, every press is drawn disabled, with "Turn on Allow edits in Dashboard settings to answer it
  here." or "… to grill it here.", and nothing is sent.
- **The grill's record** is one line at the top of the ideas inbox (the projects feed's `grillRecord`:
  `{counted, right, tooHarsh, tooSoft, line}`).

The feeds: a memories feed gives each idea the reader reads `idea: {grill: {ok, reason, session}, verdicts: [...]}`,
each verdict `{decision, revision, verdict, decided, overruled, reason, bringBackIf, test: {id, due}, project, goal,
settled, outcome, reviewAt, due, answers, givenAt}`, newest first; `answers` is empty unless `due`. Without the connector
host, `grill` says "Grill starts a T3 session, and agent sessions are off in this install."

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
  `summary` for done and cancelled, `call` for done where `status.releaseCall` asks it) is `status` (`work_owner_state`);
  `ticket_delete` is `status` with `delete` (`work_owner_state_delete`); `ticket_close` (`summary`, and `call` where
  `close.releaseCall` asks it) is `close` (`work_owner_close`); `ticket_note` (`text`, at most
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
  kept as the summary; Done of a code ticket whose project makes public release calls (`status.releaseCall`) also takes
  its call, **Ready**, **Keep private** or **Pending**, pressed beside the line as on the card. Set to … or Move to the
  trash sends it; Keep it puts it away. On a ticket, the memory's own picker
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
  summary."), and the public release call where `close.releaseCall` asks it, Close it, then five seconds of "Closing in a
  few seconds: “…”" with Undo before it is sent; leaving the
  ticket meanwhile sends nothing. Not ok: its reason, unless the status line says the same already.
- **Grill it** where the card shows it, with the card's line under it; "Starting a grill session…" while it is sent; a
  running grill's words in its place; Try again for one whose answer was lost, under its own request id
  (`retry: true`), so a second session is never started; and in Backlog or Ready while Grill isn't set up,
  `grillSetUp.reason`. A grill from Memories has no page behind it: its launch is recorded with no dashboard and the
  write name `memories` (`AgentTeam.MemoriesWrite`). A launch `LaunchFor` records names no write: dispatch's own, and a
  hand-off's Continue in T3. That is how the engine tells them apart: a retried launch T3 refuses settles refused when it
  names a write and stays unknown when it names none, and the timeline's "A person · Launched a session" lists only the
  ones that name a write.
- **On a phone** the ticket's type, state and priority are words under its text, and **Add a note** is at the bottom of
  the screen. The "Work item:" line with the status menu, Release claim, Close, Grill it and Forget… are under **More**,
  in the same words and through the same writes ([Memories on a phone](design-system.md#memories-on-a-phone)).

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

A new workspace gets Projects, Agents · Sky, Agents · Tower and Agents · Planets from the starter, each with its receipt.
An existing dashboard takes the new version with the same id and title, its earlier versions kept, once per dashboard and
starter version; the Tower and the Planets are dashboards of their own, which their first installs make:

```
./rhythm starter agents <Agents dashboard id>
./rhythm starter tower
./rhythm starter planets
./rhythm starter projects
```

`starter agents` installs the Sky over the Agents dashboard: its id, link, card and Allow edits stay (it declares the
writes version 16 did), and one the starter named "Agents" is named "Agents · Sky" (any other title is the person's and
stays). `starter tower` makes **Agents · Tower** the first time ("Agent Team's Tower (starter version 31) is a new
dashboard, "Agents · Tower" (<id>). Select Allow edits on it to use its controls.") and from then on installs over the
one it made (the newest of its receipts whose dashboard is still here: "... is the newest version of its dashboard"), or
says it has this version already; with that dashboard deleted, the next run makes a new one. `starter planets` does the
same for **Agents · Planets** ("Agent Team's Planets (starter version 31) is a new dashboard, "Agents · Planets"
(<id>). ..."), and neither touches the other's dashboard. All three are Agent Team's views, of one starter version. The
View row lists a view once its install's receipt is written.

A starter command installs only over a page the starter put there and nobody changed since: its receipt keeps the
SHA-256 of the page it saved (for a receipt from before this release, the newest version must carry the starter's own
note and have been saved by the terminal login). Over a changed page it refuses, changing nothing: "This dashboard was
changed after the starter installed it (its newest version is <n>, "<note>"): add --replace to install starter version
<v> over it (its versions are kept), or port the change by hand". With `--replace` it installs as before. Then turn on
**Allow edits** for the new version: Allow edits covers exactly the writes a version declares, so a new version with the
same writes keeps it, and one that declares another write asks again (Agent Team 16 added `close`; 17, 18 and 19 add
none, so the Sky keeps its Allow edits, the Tower made by 17 keeps its own, and a Tower or a Planets made new needs it
turned on once);
for Good to go, name the Projects dashboard as dispatch's board once (`rhythm
dispatch configure --board <id>`). A page of your own keeps working: a `link` or `unlink` write it declares is refused,
and every check it shows offers Completed and Didn't work.

### One Projects dashboard

An install has one Projects dashboard, and `projects.html` with `projects.json` (`engine/src/Cli/Starter`) is the one
place to build a shared Projects feature: an install's board takes it with the next starter version, never by hand. The
Releases view (version 18, release history), the public release call on Done and Close (version 19, public release calls),
its card for Home and the launcher (version 20, release summaries), the Work board (version 21, project board navigation) and its
return to where it was left (version 22, dashboard navigation) were built there. The starter finds that dashboard in this order: the board
dispatch names (`dispatch_settings.board`); else the dashboard of the newest Projects receipt that is still here; else
the oldest Household dashboard titled Projects. A test dashboard is never it. When dispatch names two boards, the starter
refuses ("Dispatch names 2 Projects boards (...)") until one connection is pointed at the other.

- `starter projects` installs over it once per version ("Projects (<id>) has starter version 22 already."), or makes it
  when there is none. `starter projects <id>` must name it: another id is refused, changing nothing, in words that name
  Projects and the consolidate command.
- `starter workspace` makes Projects only when there is none. It installs over one the starter put there, and over one
  changed since it says "Projects (<id>) is left as it is: ..." and goes on.
- Installing over a dashboard keeps its own contents feeds that the template does not declare, and their stars (the
  sources above). With memory scopes on, the terminal names the stars it reads now from the map as the engine last saved
  it. A source feed whose star it can't read is refused in its own words, never dropped.

An install that already has two, such as a board built by hand that dispatch uses and a second the starter installed,
makes them one:

```
./rhythm starter projects consolidate <Projects id> <duplicate id> --dry-run --replace --retire
./rhythm starter projects consolidate <Projects id> <duplicate id> --replace --retire
```

In one transaction under the starter's lock, it:

1. Refuses first when dispatch uses the duplicate or another board, or grants no `setDispatch` (the template's Good to
   go write), and prints the `rhythm dispatch configure` line to run with dispatch off. It never changes dispatch itself.
2. Installs the current starter version over Projects (`--replace` over a page changed since the starter installed it), keeping
   its earlier versions. Its declared writes change, so Allow edits is off until someone selects it again.
3. Renames the duplicate's receipts `starter.projects-merged.<version>.<id>`, so no install finds it as Projects again.
4. Moves to Projects what names the duplicate: corner cards, screens' Home, Sky pins (one already on Projects is taken
   off), and other dashboards' cards (their newest version's arrangement, through `save_dashboard_layout`). A person's own
   dashboard it can't arrange is counted and left for its owner.
5. Counts the duplicate's open guest shares and Household shares, and leaves them: a share is its owner's to make. A
   launcher's or a browser's own Home card stays as each device keeps it.
6. With `--retire`, saves the duplicate's next version as a notice, "Projects (merged)", that says it was merged and
   opens Projects. The notice declares no writes, so Allow edits covers nothing, and stays in the Household. It carries
   one inert feed, since a version reads at least one: `none`, memories tagged `rhythm-merged-notice`, limit 1, which
   reads nothing and is never shown. The retire is refused while a guest share of the duplicate is open.
7. Reads back Projects' version and receipt, what still names the duplicate, and the duplicate's newest version.

`--dry-run` does all of it, prints it and rolls it back. A second run changes nothing it changed before. Nothing is
deleted: `./rhythm starter projects unmerge <duplicate id>` restores the version before the notice as the next version,
renames its receipts back, and Allow edits comes back as it was, since it covers that version's writes again. What moved
to Projects stays there. Deleting the duplicate stays the owner's own step; the starter has none.

## Verifying it live

The release check exercises, against T3 through a connected agent: a question of several parts asked in a thread, shown
first under Needs you, answered from Agent Team and the thread carrying on (one `answer` action, confirmed, and no
question words kept anywhere); a key card opened in an observed thread (`request_secret`), shown under Needs you within a
minute (15 to 30 seconds while Agent Team is watched) with its label and Open in T3 and the counts including it, filled
in T3 and gone within a pass, with no key anywhere in Rhythm; a check answered with Mark completed and one with Didn't work; pause and resume dispatch;
message, interrupt and switch model each with its receipt; the Tower drawing the same agents, with the same names, as
the Sky, the View row opening one from the other in place (web and the launcher's reader), a robot's
Controls reaching its view, and a ticket finished during the check fired as a star; the Planets opening on every
project with agents, amber where one needs you, one tap flying to a planet shown whole with each robot in its place, a
crate dropped on the house opening the Projects board at that ticket, the pocket's Stop and Fresh start and the rocket
each with their Undo, play sending nothing, and on a phone the whole planet in view and resting off screen; on an Android phone, the Tower's
robots sliding to the low side when the phone is turned and walking back when it is held upright, in the launcher's
reader and in the browser, and staying still with Tilt the phone off; a robot picked up there with a finger and with the
mouse on a computer, following it and going home when let go, a tap still opening its card and a swipe between the robots
still scrolling; the pool saved and a limit marked and cleared from the Models
tab with page settings on; continuing a hand-off once; Outside T3 reading a branch a session outside T3 works; a finished
session archived and brought back with Undo, a disposable worker holding a ticket archived (its claim ended, the ticket in
Ready, its lead told once, nothing relaunched over the next passes), a disposable lead started fresh between turns and
refused mid-turn, a session stopped on a usage limit drawn plugged in, and each ticket in Review that Projects offers
Close on listed under Needs you (the counts matching), one closed from there and gone within a refresh. The engine's
tests do the same against the fake environment (`engine/tests/Knowledge.Tests/AgentTeamTests.cs`, `FinishTeamTests.cs`,
`FinishQuestionTests.cs`, `KeyCardTests.cs`, `FinishPageTests.cs`, `ArchiveTests.cs`, `OwnerCloseTests.cs`); the pages run in a small document on the feeds
the engine gives (`scripts/starter-agents.test.mjs`, `scripts/starter-planets.test.mjs`, `scripts/starter-projects.test.mjs`),
and in the app's frame
(`app/tests/agent-team.test.ts`).

## What it does not do yet

- Good to go is given on the Projects board; Agent Team opens it at the ticket rather than recording approvals itself. A
  Projects page of your own opens at its top until it reads the delivery's `focus` (above), and shows the same ticket
  asked again only once it reads `focusAsked` too.
- A session outside T3 is seen only through the claims it holds, the receipts it reports and the activity it logs.
- Interrupt works on a top-level session; T3 stops a delegated worker through its lead.
- A conflict is settled by a lead, never from the page; a lead is ended or appointed on the engine's host.
- The Tower has no light palette: it stays a night scene.
- A view's settings are kept on that screen until the page is opened again, unless the view keeps one elsewhere, as the
  Tower's tilt switch is kept by the app ([above](#its-views-from-one-core)).
- Tilt is read on Android only: an iPhone asks for motion with a prompt of its own, which is not built; the Sky and the
  Planets can ask for the same tilt message when they want it (a planet does not roll by tilt yet).
- The Planets has no notes or Grill it of its own (they are on Projects), and no 3D world; its new reactions come as small
  tickets when asked for. Sol flies to a planet for a hand-off the timeline names; work handed with no such line plays no
  flight.
- The View row opens a view's dashboard on its picture, at Everything: the level chosen on the other view is not
  carried over.
- A robot of the Tower that is picked up only goes home again: it can't be tossed, poked or put to anything, and nothing in
  the rooms reacts to it.
- The tower's hammers throw sparks only where there is a mouse or trackpad: sparks need a frame drawn many times a
  second, which a phone's launcher is spared.
