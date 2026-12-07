# Changelog

What changed in each version, newest first. Versions follow [Semantic Versioning](https://semver.org/);
while the project is in alpha, any version may change settings or need a step from the operator, and
each entry says so under **Upgrading**.

## 0.1.0-alpha.6 (7 December 2026)

This release adds individual sign-in, Private workspaces and invited dashboard guests. On a phone,
open pages keep their place and a bottom bar lets you move between them. Agent Team and Projects
now track goals, reviews and release decisions from approval through delivery.

**Upgrading from alpha.5.** Take an encrypted backup and keep the recovery material off the host.
The engine applies migrations 120 through 151. Existing items stay in Household when you first
enable personal workspaces. Read the [sign-in and scope guide](docs/security.md#signing-in)
before enabling them, and keep the app on a protected route. Existing installs can keep using the
shared view. Refresh installed [starter dashboards](harness/starter-workspace.md) to get their new
controls. The Android launcher in this source release is 0.1.38 (code 41).
See [known limits](docs/known-limits.md) for recovery and access on shared or offline devices.

- **Preview a collection’s visibility change.** With personal workspaces and sharing enabled, its owner can
  move a Household collection and eligible direct members to Private. Claiming an ownerless item requires
  explicit selection. When sharing back to Household, choose which items to include, or share the collection
  name alone. Linked documents, dashboards and connected records keep their existing permissions.
  [Collection visibility](docs/dev/family-accounts.md#collection-visibility)

- **Choose accounts by dispatch role and review active work across accounts.** The orchestrator, leads and
  workers can use separate sets of accounts. Agent Team can schedule periodic reviews and archive eligible
  finished sessions after a grace period. Reviews and automatic archiving each require an operator to enable
  them. The session history records the reason for an archive and offers Undo.
  [Supervision settings](docs/dev/dispatch.md#proactive-supervision)

- **A finished goal shows its Close again.** In a project that makes public release calls, a goal its lead had just verified did
  not show under Needs you, and its card said that the lead verifies it first. The verification set the goal's release call, and
  that small change made Rhythm take the verification for an old one. [Public release calls](docs/dev/work-layer.md#public-release-calls)

  **Upgrading:** migration 151; it changes no data. A goal already left waiting this way needs its lead to verify it once more.

- **Rhythm OS: a dashboard opened from inside another one gets its own card.** Tapping Tower on Agents · Sky, or a ticket that
  opens on Projects, showed the second dashboard in the first one's card. The first one's place was lost, and opening it from
  Home showed the second. Now the second has a card of its own, or comes forward as you left it when it is open already, and
  unfolds the ticket you tapped. The first stays where it was. A star opens in the sky's card, and a dashboard opened from
  the sky in its own. [The launcher's reader](docs/dev/screens.md)

  **Upgrading:** roll the app, then install the new launcher (0.1.38). With only one of them new, it works as before. No
  migration, and nothing to set.

- **Signing out of Rhythm OS leaves none of the web app on the phone.** Opening the household's sign-in page in the launcher
  put the web app's service worker on the phone, with its stored files. Signing out left both there, and the worker could
  show a Home card from an older version. The launcher now lets no service worker in, and deletes one that is there when it
  first starts. They held the app's own code and the household's address, none of the household's things.
  [Signing in](docs/security.md#signing-in)

  **Upgrading:** install the new launcher (0.1.38).

- **Pick up the Tower's robots.** On Agents · Tower, put a finger or the mouse on a robot and move: it lifts a little, follows
  you anywhere in the tower, and goes back to its own floor and station when you let go. It is play only. Nothing is sent
  or changed, and its name, state and alarm stay true while you hold it, also when news comes in. A tap still opens its
  card, a swipe that starts anywhere but on a robot still scrolls, and tilting the phone goes on for the others. On a phone
  the other robots pause while you hold one, stuck alarms aside. With less motion asked for it follows you plainly and is
  home at once. [The Tower](docs/dev/agent-team.md)

  **Upgrading:** upgrade the engine, then run `./rhythm starter agents <Agents · Sky dashboard id>`, `./rhythm starter tower`
  and `./rhythm starter planets` (starter version 31: the Tower's page changes, the other two only their version). No feed
  and no declared write changes, so Allow edits stays. No migration, and no new app or launcher is needed.

- **The sky on a phone shows the stars first.** Opening the sky on a phone covered more than a third of it with a list, a
  row of modes and a column of zoom buttons. Now only a search field, **View** and one line ("Tap a star") are over it, and
  about four fifths of the screen is sky. Tap a star and the line becomes its name, a sentence about it and **Open**,
  **Connections** and **More**. **View** holds how to look (Focus, Trace, Discover), zoom, Fit and Names, and folded below
  them the filters and Add a document. Memories and Home are in the bar's list, and under View in Rhythm OS. Tap empty sky
  and the sheet folds back to its line. A star you tap is never left under the sheet. Pulling the sheet down no longer
  takes you Home: use Back, or Home in the bar's list. A wider screen, and a phone on its side, look as before.
  [The sky on a phone](docs/dev/design-system.md#the-sky-on-a-phone)

  **Upgrading:** roll the app. No migration, and nothing to set.

- **Rhythm OS: every page you open is its own card in Recents and stays as you left it.** The launcher had one reader, so
  opening a second dashboard replaced the first, and with family sign-in on, every return drew the dashboard again from
  its start. Now each dashboard has its own card until you swipe it away. Coming back, from Recents, a quick switch or
  Home, shows the same place, tab and open ticket at once, without signal too, while access is checked and data read
  behind it. Back goes Home and leaves the card. Losing access, signing out or someone else signing in closes every open
  page. The three pages used last always stay loaded, and up to eight while the phone has memory to spare. One the phone
  had to drop comes back behind its last picture and at the same place. A page left open can be read on the unlocked phone
  while the household can't be reached, and its last picture is kept as a file in the app's private storage until its card
  is closed.
  [Every page you open waits for you](apps/android-launcher/README.md),
  [Pages left open in the launcher](docs/security.md)

  **Upgrading:** roll the app, then install the new launcher (0.1.37). Either works with the older other, without the whole
  change: a new launcher on an older app still draws a dashboard again on return.

- **Rhythm OS: a tapped card grows into its dashboard and shrinks back.** Opening a dashboard from Home went through a
  dark screen that said "Opening household…", and going back cut to Home. Now the card you tap grows to the whole screen
  with its own picture and stays until the dashboard has drawn, so there is no blank screen on the way. An icon, a stack or
  a name in the list grows from where it is into the dashboard's name. A dashboard still in memory grows into how you left
  it, even offline. If Android had to free its memory, its last view stands there while it reopens, and says so when that
  takes more than a moment, when you are offline and when your household isn't answering. Back, Return to Home and the
  bar's Home shrink it into its card or its icon. A slow one shows a small ring, and one that cannot open says why, with Try
  again and Return to Home. When the household refuses this phone, the dashboard's place says "Household access lost", and
  Home says it under its title with Connect again, which opens the household's page in Settings. With reduced motion a
  dashboard appears and goes without moving. While the bar's list is unfolded, TalkBack and a keyboard stay in it and go back
  to the bar when it folds, and its last rows fade while there are more below.
  [Opening a page](apps/android-launcher/README.md#opening-a-page)

  **Upgrading:** install the new launcher. On an older app a page shows as soon as it is there, as before.

- **Rhythm OS: a slim bar under every page takes you to the others.** Getting from one dashboard to another went through
  Home. Now the bar names the page before, the one you are on and the one after, in the order you opened them. Slide along
  it, or tap a side name, and the next page is there as you left it, with nothing loading again. Tap the middle for the
  list: what is open, each with a close button, then Memories, Search, every other dashboard by name, and Home. Closing one
  there takes its card out of Recents. TalkBack has every move as a button and as a named action, and with reduced motion
  nothing slides. [The bar under a page](apps/android-launcher/README.md#the-bar-under-a-page)

  **Upgrading:** roll the app, then install the new launcher. On an older app the list has no Memories and Search rows.

- **On a phone, what you open stays open, with a slim bar to move between it.** A dashboard opened in a panel from a Home
  card, in tabs under Dashboards and in a reader over the sky, and going Home closed it. Now each thing has one place on a
  phone. Every dashboard you open, Memories and the sky stay open as you left them, and a bar at the foot of the screen
  shows the one before, the one you are on and the one after. Slide along the bar, or tap a side, to move one over:
  nothing loads again. Tap the middle for the list: what is open, each with a close button, then Memories, Search, every
  other dashboard by name, and Home. Back folds the list, then goes Home, and everything is still open there. Six
  dashboards stay open at most; one more closes the one you used longest ago. The bar takes the place of the tabs and Open
  beside on a phone. A desktop is as it was: three dashboards side by side.
  [One place per thing on a phone](docs/dev/screens.md#one-place-per-thing-on-a-phone)

  **Upgrading:** roll the app. No migration, and no engine, starter or setting changes.

- **Memories on a phone starts with the memories.** The box to save one, the search, every filter and fifteen sections
  filled the first screen, so you scrolled before you saw a memory. Now the title, the search and one row of sections are at
  the top and the memories right under them, each its words with its day and its collection. **Filter** unfolds under the
  search, shows how many filters are in force and clears them with one tap, and **Choose several** is in it.
  **+ Save a memory** is one line at the bottom that unfolds into the whole form. An open memory is its words and two lines
  of facts, with **Edit**, **Add a note** and **More** at the bottom, and everything else it offers is under More. Nothing
  was taken away, words you typed stay when you fold their box, and a desktop looks as it did. At either size, putting a
  ticket's note or its Close away now leaves the keyboard on the button that opened it.
  [Memories on a phone](docs/dev/design-system.md#memories-on-a-phone)

  **Upgrading:** roll the app. No migration, and no engine, starter or setting changes.

- **A dashboard your phone had to drop comes back at the same place.** Android may end an open page to free memory, and
  coming back to it in Rhythm OS started it from its top. Now it opens where you left it: every dashboard at the same
  scroll, its own page unchanged; Projects at the same view, sections and open ticket; the Sky, the Tower and the Planets
  at the same tab, project, agent and open card. A page that grew shorter lands at its end, and a ticket that is gone opens
  the list. Opened afresh, each starts at its start as before, and a reload in the browser does too. The place stays on
  that phone, and signing out or losing access forgets it. [Place](docs/dev/screens.md), [Security](docs/security.md)

  For pages of your own, the bridge has one new call, `rhythm.place(value)`: where the person is in the page (plain JSON,
  at most 4 KB), handed back only when the page is brought back.

  **Upgrading:** upgrade the engine and roll the app, install the new launcher, then run `./rhythm starter projects`
  (starter version 22), `./rhythm starter agents <Agents · Sky dashboard id>`, `./rhythm starter tower` and
  `./rhythm starter planets` (starter version 31). No feed and no declared write changes, so Allow edits stays. No migration.
  Each works with the older others: without all of them a dropped page loads plainly, or comes back at its scroll alone.

- **Projects → Work is shorter, starts with what waits on you, and has filters that stay.** On a phone the board was five
  lanes of cards under a list of projects and every milestone, with finished work in between. Now **Waits on you** comes
  first, each ticket drawn once: what your Good to go or your Close is wanted on, a refusal, words not sent yet, and the
  open tickets assigned to you. On a phone one list follows: In review, Active and Ready, then Backlog, Milestones and
  Done folded behind their counts, the whole page within three screens however much work there is. On a wide page
  Backlog, Ready, Active and In review stand side by side, and Done is a column only when you ask for it. Milestones are
  one line each ("3 of 5 done"). The filters combine: **Waits on me**, **Yours**, **Blocked** and **Needs a look** are one
  tap, **+ Filter** adds State, Project, Type and Priority, each filter in force is a chip you take off with one tap, and
  **Clear** takes off all of them. Your filters and your sort are there when you open the page again on that device.
  Picking a project is the Project filter now; one project picked shows its rules, its guide and its milestone menu as
  before. A ticket another page opens the board at opens whatever filters are on, and they stay.
  [The Work board](docs/dev/agent-team.md#the-work-board)

  For pages of your own, the bridge has one new call, `rhythm.keep(value)`: one small value (plain JSON, at most 4 KB) the
  app keeps in this browser for this dashboard and hands back with the page's data; signing out forgets it.
  [A dashboard's page](docs/dev/screens.md)

  **Upgrading:** upgrade the engine and roll the app, then run `./rhythm starter projects` (starter version 21: no feed and
  no declared write changes, so Allow edits stays). No migration. With an app from before this release the page works, and
  opens with no filters each time.

- **Grill it is back on the idea cards, and notes about capturing ideas are no longer listed as ideas.** Since the one
  Projects page, an idea had to be opened to press Grill it. It is on each idea's card again, wherever the opened idea
  offers it, and the card says when a grill is starting or running. Notes that tell agents how to save ideas (tagged
  `inbox-guide`, `capture-rule`, `capture-workflow`, `standing` or `idea-inbox`) are left out of the ideas inbox and its
  count. [Grill it on an idea](docs/dev/agent-team.md#grill-it-on-an-idea)

  **Upgrading:** with starter version 21, above.

- **Projects draws its own card on the launcher and in a corner of Home.** The launcher's Projects tile showed its generic
  summary of the first feed it knew, often the install's own source under Ideas ("From your source", a document's title
  and when it was read), not your work. Projects now draws its card: Active, Review and Ready, each the tickets in that
  state as the board counts them (in a project the board shows, milestones not counted), and one line under them: what
  waits on you in the board's words (a lead's question, Good to go on a Ready ticket, a ticket in Review yours to close),
  else what is blocked by other work, else the first Active ticket by priority. A count that can't be read is a dash in
  a dashed box, never 0, and one read only in part ends in "+". On the launcher it draws the header the launcher's
  previews have; in a corner of Home, under the title Home draws, it draws none. A tap opens the board, as before.
  [The Projects card](docs/dev/agent-team.md#the-projects-card)

  **Upgrading:** upgrade the engine, then run `./rhythm starter projects` (starter version 20: three small feeds,
  `pipelineActive`, `pipelineReview` and `pipelineReady`, give the launcher's preview its counts; the declared writes
  are unchanged, so Allow edits stays). No migration. The launcher picks the new card up on its next reading, with no
  new APK.

- **A code ticket gets its public release call before it is Done.** In a project whose Decisions note says
  `Public release calls v1: on`, a ticket whose `Completion checks v1:` lines name `private-main` (it changed code)
  needs a call before it is Done: **Ready** (public-safe, it waits once in the Releases queue), **Keep private** (it
  never waits to go out) or **Pending** (its project lead settles it at its next batch). The call is the ticket's tag
  (`public-release-ready`, `public-release-private` or `public-release-pending`), one at a time. A lead's verification
  carries it as a `public-release` check whose evidence starts with `ready`, `private: <reason>` or
  `pending: <question>; <who>; <next>`, and sets the tag with it. An agent's Done waits for the tag, and a private or
  pending one's summary says why. On Projects and in a ticket's view in Memories, Done and Close of such a ticket ask
  for the call beside their line: one press, no popup, nothing to type. Supervision sends the project lead one follow-up
  per Done code ticket with no call or a pending one, ten at a time, never twice, and closes it once the call is
  settled. Pending and private tickets stay out of the Releases queue and Package these; a shipped ticket counts as
  called and is never retagged by Rhythm. A ticket with no `private-main` check, and every project that has not opted
  in, works as before. [Public release calls](docs/dev/work-layer.md#public-release-calls)

  **Upgrading:** upgrade the engine and roll the app, then run `./rhythm starter projects` (starter version 19: the
  `status` and `close` writes take a `call`, with the same write names, so Allow edits stays). Migration 149 (after 148)
  adds the readers, the tag rules and the follow-up and changes no row; its one NOTICE counts the opted-in projects and
  their Done code tickets with no call or a pending one. Dispatch need not be paused. Nothing is opted in until a
  project's Decisions note says so.

- **Any of your agents can remove a "depends on" link between two Household tickets.** When one AI client linked two
  tickets so the second waited on the first, no other session could take the link away, even on your word: lead,
  orchestrator and grill were each told "Only the link's maker, the owner, the source memory's author or a Family admin
  may remove it", and the approved ticket stayed blocked until you removed the link by hand. Now, with per-person scopes
  on, any login that reads the Household and may change the waiting ticket's state and priority may remove its "depends
  on" links, whoever made them, and `connections` says so (`may_unlink`) before it tries. Once the link is gone, dispatch
  stops holding the ticket at its next pass: its lead is told it can start, under the approval it already has, with no
  new Good to go. Every other kind of link keeps its rule, so a link a person made between their ticket and their own
  note stays theirs; a ticket held for review or in a charter slot, and a Private ticket, keep theirs too.
  [Household tickets are team records](docs/security.md#household-tickets-are-team-records)

  **Upgrading:** upgrade the engine. Migration 150 (after 149) replaces one line of the link-removal check and changes no
  row, so dispatch need not be paused; its one NOTICE counts the "depends on" links from Household tickets it opens. An
  engine of the release before runs against it unchanged.

- **A supervision review cut short by an account move gets a fresh one.** A review goes to the orchestrator on one
  account, and only that account may answer it. When the orchestrator's turn stopped on a usage limit and Rhythm
  continued its thread on another account (Claude to Codex, say), every assessment was refused with "The review, its
  lead or the sampled grant is no longer current", and Agent Team showed no pending review until the next regular one.
  Now the next minute pass retires that review, logs why on the timeline, and, while some of its tickets are not
  assessed, queues one fresh review for the account the thread runs on now. It goes out once the thread is between
  turns, leaves out the tickets already assessed, and says which review it replaces. The account check stays: the
  retired review is refused on every account, its own included, with words that name the fresh one. Any account move
  counts (a usage-limit move, a move between turns, the owner's, a switch by hand), and a move back too.
  [Proactive supervision](docs/dev/dispatch.md#proactive-supervision)

  **Upgrading:** upgrade the engine. Migration 148 adds one event name to the dispatch log's check and changes no row,
  so dispatch need not be paused.

- **Releases on Projects.** Starter version 18 of Projects adds a Releases view: for each project, its delivery targets
  (Public GitHub, the launcher APK and the Play Store), the tickets waiting to go out, the release being packaged, and
  each version that went out with its notes, commit, tag, CI run, verification and the tickets in it, or "not recorded".
  It reads the records Rhythm keeps already, each as the reader reads it and in that project only: a release ticket's
  labelled lines and its `drawn_from` links, and a verified report's `launcher-apk` evidence that starts with the
  version. **Package these** files one release ticket for the tickets waiting (the new team write `package`) and gives
  it Good to go for the packaging only; publishing still waits for the owner's explicit approval. A second press while
  it is open files nothing. No new table, migration or approval step.
  **Upgrading:** roll the app with the engine, then run `./rhythm starter projects`. The page declares a new write, so
  select Allow edits on Projects again.
- **One Projects dashboard, and one template to build it from.** An install could end up with two Projects dashboards:
  the board dispatch uses, and a second that `starter projects <id>` was pointed at. Starter version 17 of Projects is the
  one page for both. It adds a search, the filters Blocked, Yours (the person viewing) and Needs a look, a sort, eight
  cards a lane with Show all, one milestone's board, counts under All projects, and Choose several for Good to go on
  many tickets at once. The install's own sources show under Ideas. `starter projects` and `starter workspace` now find
  the install's one Projects (the board dispatch names, else the newest one the starter installed, else the one titled
  Projects) and install over it, never making a second. `starter projects <id>` naming another dashboard is refused.
  Installing over a dashboard keeps its own source feeds. The projects feed gives `viewer`, the person reading it.
  `projects.html` and `projects.json` are now the one place to build shared Projects features.
  **Upgrading:** run `./rhythm starter projects`. An install with two Projects dashboards runs
  `./rhythm starter projects consolidate <Projects id> <duplicate id> --dry-run --replace --retire`, then again without
  `--dry-run`. That moves corner cards, screen Homes, Sky pins and other dashboards' cards to Projects, and leaves the
  second a notice that links to it. `./rhythm starter projects unmerge <duplicate id>` undoes the notice. Nothing is
  deleted and dispatch is not changed. Then select Allow edits on Projects again, since its declared writes changed.
  Engine and starter page; no migration.

- **The map stores a smaller record for ordinary reads.** Migration 147 adds a generated column to
  `resources`. Dashboard reads use this record without unpacking embedding vectors. Rebuilding the
  graph still uses the full record. Applying the migration rewrites the table once.
  [Map reads](docs/dev/performance.md#what-a-dashboard-read-asks-the-map)

- **Household tickets are team records.** With per-person scopes on, a ticket a person filed (from ChatGPT or Codex,
  say) was locked against every other session: a Claude session could not write back a grill's result, add to the
  ticket or link it, and was told "Only this memory's author or a Family admin may change it". Now any login that reads
  the Household, a person's, the app's or an AI client's with or without a person, may change a Household ticket's
  words and tags, append to it, change its work fields and link from it, as its author could. The author stays, and
  history names who changed it, through which channel and client; Undo works as before. Everything else keeps its
  rules: Good to go and approval stay a person's, an approved ticket's status moves by evidence, claims, model pins,
  charters and holds are unchanged, a Private ticket is its owner's, and a Household memory that is not a ticket keeps
  its author's lock. Migration 146. [Household tickets are team records](docs/security.md#household-tickets-are-team-records)

- **The map resolves each star's memory once per read.** Permission, replacement and work-item checks
  reuse the same memory id. Project visibility uses one per-query list. The rows returned to each reader
  retain their ordering and visibility. [Map reads](docs/dev/performance.md#what-a-dashboard-read-asks-the-map)

- **A worker with no open work stays within its project's Workers accounts.** A worker its lead assigned a ticket that
  is now Done stays followed while the lead runs, but no Workers row matched it any more, so a usage limit learned on
  another thread, or moving back, picked its next account from the whole pool, accounts its project's Workers row rules
  out included. Such a worker is no longer moved between turns, and a move between turns already queued for it is set
  aside, saying why. Its own stop is read as before; a new ticket gives it its row again. Engine only; no migration.

- **A usage-limit continuation keeps to the role's accounts as saved when it is sent.** A stopped lead, worker or
  orchestrator was picked a new account from the routing the dispatch pass read when it began, so a Lead or Workers row
  saved during the pass was missed at the pick, and when setting the model or sending the message then refused the
  picked account, that counted as a failed attempt: 15 minutes' wait, doubling, and after five a give-up. The row is now
  read again right before the pick; a refusal because the row (or a limit) no longer allows the picked account sends
  nothing, counts no attempt, and is picked again at the next pass under the saved row. A lead whose row allows one
  account waits for it while the wider pool still holds another, and is continued there once usage is back, with
  "usage is back on …". Roles that allow more fall back as before. Engine only; no migration.

- **An update no longer breaks agents' running sessions.** An AI client checks each answer against the tool list it
  loaded when its session started. After the standing rules came in, a session from before the update refused
  set_capsule's standing-rules suggestion with "Structured content does not match the tool's output schema", though
  Rhythm had stored it. Every suggestion now also has the shape of a plain write, so a session of any age takes it. A
  new test pins the answers' schemas as shipped and fails a change that an older session would refuse. Adding a field
  stays safe. `get_sync_status` now also gives the engine's `schema` and `started` time, so an agent can tell an
  update came after its session began. Its instructions say what to do then: don't repeat the call, read it back, and
  restart. [Answers across an update](contracts/README.md),
  [When a client refuses an answer after an update](docs/dev/agent-work.md#when-a-client-refuses-an-answer-after-an-update)

- **A Home card can read a whole document.** A launcher card reads its dashboard's feeds at preview size, which keeps
  the first 4,000 characters of a document. A card that needs more, such as a training plan whose weekly schedule
  starts further down, showed "Plan unavailable" although the plan was readable. A contents feed saved with
  `fullText: true` now gets its whole text, and every sheet row, in a card's preview too, as the full dashboard does;
  every other feed is cut as before. The document is read once either way, the text still counts toward the
  dashboard's 3 MB, and who may read it is unchanged. The dashboard guide asks a card to tell three cases apart: a
  feed unavailable (its reason), a cut text (`previewOf` or `truncated`) and a whole text it can't read. A dashboard
  opts in with its next version; nothing changes for one that doesn't. It needs the new engine (the app keeps the
  setting in its view of a version's feeds); no new launcher.

- **Your standing rules for agents, given with every claim.** Rules that hold for every agent's work in every project
  (how tests are run, what an agent may spend, what a check may ask of you) now live once in Rhythm: one Family memory
  in a new slot of the core capsule, `agent-rules`, each rule under a heading line of its own. Rhythm gives them word for
  word with every `claim_work` and `verify_grant` (`standing_rules`, beside a charter's `hard_rules`), in every lead's
  brief and wake, and to the orchestrator's supervision reviews, which now look for rule breaches: a review can record
  that work on a ticket breaks one (`dispatch_handoff` op `assessment`, finding `rule`, naming its heading), and the
  ticket's lead is told once, with that rule's words. They change only on your word, the first words too: an agent's
  login offers words as a suggestion that changes nothing, shown under Needs you on Agent Team with the words before and
  after, and Apply puts them in exactly, only while the slot is as the suggestion read it. Every other change of them
  from an agent's login is refused. A login you marked as speaking for you, and you in the app, change them directly.
  [The standing rules for agents](docs/security.md#the-standing-rules-for-agents),
  [Standing rules](docs/dev/dispatch.md#standing-rules)

  **Upgrading:** upgrade the engine and the app, then reinstall Agent Team with `rhythm starter agents <id>`, `rhythm
  starter tower` and `rhythm starter planets` (starter version 29); Allow edits stays as it was on each. Migration 145, a
  provisional number that runs after 144, adds the slot, its guard and the suggestion's slot, and changes no memory: no
  agent is given standing rules until you apply the first suggestion. An agent offers the first words with `set_capsule`,
  which needs `memory.capsuleWrites: on`; with it off, put a Family memory in the slot from the app's Memories view.
  The descriptions of `claim_work`, `verify_grant`, `get_prompt_capsule`, `update`, `append`, `set_capsule` and
  `dispatch_handoff` changed:
  refresh a ChatGPT connector, and restart running agent sessions to see them.

- **Launcher dashboard previews** recover automatically after a temporary source failure. Each card retries
  independently and shows when its last reading is being refreshed. A dashboard that becomes unavailable
  drops its previous reading. A card keeps its reading while the launcher has it off screen (another Home page, the
  app library, another app), so coming back shows it at once instead of "Checking dashboard access…"; it reads again
  once the reading is five minutes old, and starts over when another login was kept on the phone meanwhile. This needs
  the app only, no new launcher. Launcher 0.1.34 also fixes a race that could delay the reader's first feed request.
  Launcher 0.1.35 opens the previews sooner on a cold start: with the last household check's answer, beside the new
  check, and with each card's page read ahead with its first reads. On the local emulator fixture a summary card drew
  0.4 s sooner and an authored card 0.3 s sooner (medians). The last answer is forgotten on sign-out, a household switch
  and lost access, and each card still checks the household itself.

- **Dashboards share permission lookups within each request.** A dashboard reads the visible stars
  once for its access check and feeds. Every new request checks permissions again. Engine logs report the
  role, tool and elapsed time for slow app calls, at most once a minute per tool. Agent Team also batches
  the role and latest model-move lookup across the sessions on each T3 connection.
  [Measuring dashboard reads](docs/dev/performance.md#what-a-dashboard-read-asks-the-map)

- **Locked things.** With signing in and memory scopes on, each adult can lock their own Private note, or a Private
  PDF, text or Markdown file of up to 5 MiB, with a vault passphrase: Settings > Locked things sets it up, and Lock… is
  on a note's page and on a file in the reader. A note a connected source keeps in step can't be locked, since the
  source would bring it back; the page says so in place of Lock. The browser encrypts it; the NAS keeps only the ciphertext, and the
  plain copy goes with its versions, passages, vectors, stars, links and archived original. It stays in Memories where
  it was, as a lock mark with its kind and dates, and opens there in place with the passphrase; Unlock saves it back as
  a new Private thing. The other adults, the household view, screens and every AI client never reach it. The household's
  first vault makes a recovery kit in a Family admin's browser, shown once as text and a QR code; with it an admin
  recovers a forgotten passphrase through a one-time code, and the NAS never receives the kit or a plain key. Whoever
  holds the kit can open every vault, and the page says so. The Android launcher opens and locks them with its own copy
  of the vault code, in its Locked things page. What locking does not protect (the kit, code the NAS serves, backups
  made before a lock, anything already shared or told to an AI) is in
  [security.md](docs/security.md#locked-things).

  **Upgrading:** upgrade the engine, the app and the launcher (0.1.33). Migration 139, a provisional number that runs
  after 138, adds four empty tables and their functions; it changes no row. The app has one new tool of its own,
  `app_vault`, listed only while signing in is on and answered only to a person's own session: no tool an AI client
  sees changed, so no connector needs a refresh. Nothing is locked until someone locks it.

- **Fixed: a lead's completion check reads again now that sign-in is required.** The completion check a lead runs on
  the engine's host read a ticket, the household's core Principles note and its project's Decisions note through the
  app's memory API without signing in, which the app now refuses. `rhythm dispatch completion <ticket>` reads them on the
  engine's host instead, read only: the ticket's work state and revision, the names its `Completion checks v1:` lines and
  those of the two notes ask for, and the names verified, from the ticket's `Verified checks v1:` lines and its standing
  `report_work` verification, printed as one JSON line of names; when the ticket or a note is missing from view,
  ambiguous or unreadable, it prints one plain reason. It reads as dispatch's own login, never prints anyone's words,
  writes nothing and needs no new login. [The operator's commands](docs/dev/dispatch.md#the-operators-commands)

  **Upgrading:** upgrade the engine; no migration, and no MCP tool changed. A completion check that read through the app
  switches to this command, run where `dispatch policy` runs.

- **Fixed: a publisher can read a project's delivery policy again now that sign-in is required.** A publisher on the
  engine's host that releases a project's work unattended read the policy (its Decisions note's `Private delivery v1:`
  line) through the app's memory API without signing in, which the app now refuses. `rhythm dispatch policy <project>`
  reads it on the engine's host instead, read only: the project's one canonical Family note in its decisions slot, that
  note's delivery line and the project's ship rule, printed as one JSON line; when any of them is missing, ambiguous or
  off, it prints one plain reason and no policy. It reads as dispatch's own login, reads no other memory, writes nothing
  and needs no new login. [The operator's commands](docs/dev/dispatch.md#the-operators-commands)

  **Upgrading:** upgrade the engine; no migration, and no MCP tool changed. A publisher that read the policy through the
  app switches to this command, run where it already runs `dispatch rules`.

- **Fixed: a lead can recover a claim no live thread can use.** When a lead's thread moved to another provider, a claim
  its earlier session had taken kept being renewed while the lead worked on, though no session held the claim's id any
  more: nobody could report on the ticket, and the lead could neither claim it nor assign a worker to it. The ticket's
  accountable lead now ends such a claim in its own name with `dispatch_handoff` op `recover` (project, lead, the ticket,
  its grant and a reason), from its own thread, which Rhythm checks in T3 as for every hand-off. It works only on a claim
  the lead's own thread took, one a thread that has stopped took, or one whose thread Rhythm never found while nothing
  else of its lane or of the lead's workers runs; a claim a live worker holds is never taken over. The ticket keeps its
  approval, lead, lane and state, the ended worker's name comes off it, and history and dispatch's log say who ended
  which claim, when and why. A refused claim under the ticket's grant, and a refused assignment, tell the lead how.
  [Recovering a claim](docs/dev/dispatch.md#recovering-a-claim)

  **Upgrading:** upgrade the engine. Migration 138, a provisional number that runs after 137, adds three functions and
  lets dispatch's log record a recovery; it changes no row and ends no claim, so dispatch need not be paused. The
  `dispatch_handoff` tool's description changed (op `recover`): refresh a ChatGPT connector, and restart running agent
  sessions to see it.

- **Learn, when you close a goal.** Closing a goal whose project has a charter asks one more question beside the line on
  what it delivered: "Did this move you toward the vision?" Yes, Partly, No or Too soon to tell, with one optional line.
  A no or a partly becomes a suggested change of the charter, your answer added as one dated line at the end of its
  Vision, and it goes in only when you tap Apply under Needs you on Agent Team. It is asked under Yours to close on
  Agent Team, where a finished goal reaches you, and by Close on Projects. Too soon to tell asks again on a later day,
  twice at most, under Needs you with the same four answers; so does a goal closed before this version. Only you answer
  it: an AI client cannot. A goal's panel on Projects now lists each of its done-lines with whether it is met, beside
  what the checker found, and its report says how you answered. A project with no charter, and a ticket in no goal, work
  exactly as before; nothing is added to Home. [Closing a goal](docs/dev/dispatch.md#closing-a-goal-the-learn-question)

- **Goals, charters and the grill, written up.** A design page says how the pieces fit, from a jotted idea to a closed
  goal, including how to add to a project later: one small thing is a ticket, a feature of several pieces is a new goal
  under the same charter, and something the vision rules out is a charter change or a new idea.
  [goals.md](docs/dev/goals.md)

- **Fixed:** Agent Team's page stopped loading once the fresh checker had recorded a look, since the timeline read the
  look's count of findings as a lead. The `dashboard_data` contract now describes the projects feed's grill record, each
  project's charter on the portfolio, and a goal's report, done-lines and Learn answer.

  **Upgrading:** upgrade the engine, then reinstall Agent Team with `rhythm starter agents <id>`, `rhythm starter tower`
  and `rhythm starter planets` (starter version 26), and Projects with `rhythm starter projects <id>` (starter version
  15); Allow edits stays as it was on each. Migration 137, a provisional number that runs after 136, adds one table and
  changes no existing row; its NOTICE counts the goals, those Done in a project with a charter (whose question waits
  under Needs you and on Projects from then on) and the charter suggestions waiting. No MCP tool is added or renamed;
  `dashboard_data`'s answer gains a goal's `lines` and `learn` on Projects' and Agent Team's work cards and the team
  feed's `learn` (each question waiting), and the close write takes `learn` and `line`: refresh any client that keeps a
  copy of the tool list after the upgrade.

- **From the ideas inbox.** An idea in the ideas inbox on Projects now offers **Grill it**: a T3 session in your ideas
  folder (a plain folder with no code, mapped to `project-ideas`) asks you about it, one question at a time under Needs
  you, on the model a lead would get, and ends in a verdict that Rhythm keeps. Go makes a project with its charter and a
  first goal; test first puts the cheapest test on your list as one task with a date, and on that date the idea asks what
  it showed; park and drop leave the idea in the inbox with the reason and a "bring it back if" line, the drop marked
  dropped, and nothing is ever deleted. Each verdict is a decision with a date: on that date the idea's card asks how it
  turned out, and the ideas inbox counts how often the grill was right, too harsh or too soft. An idea that went ahead is
  grilled as its project from then on. [An idea from the ideas inbox](docs/dev/grill.md#an-idea-from-the-ideas-inbox)

- **Your own bug reports need no Good to go.** A bug you file yourself, from the app or through a connection marked as
  speaking for you, in a project a T3 dispatches, is approved by your report and handed to the project's lead. Whether
  its fix ships without asking still follows the project's ship rule. Tag it `owner-decision` to hold it back. A bug filed
  through a connection that is not marked, or by an agent, waits as before. A bug says what it broke (a goal's done-line,
  or something that used to work), and one found after its goal is closed is a new bug: the goal stays closed.
  [A bug a person reports](docs/dev/dispatch.md#a-bug-a-person-reports)

  **Upgrading:** upgrade the engine, then reinstall Projects with `rhythm starter projects <id>` (starter version 14).
  Migration 136, a provisional number that runs after 135, adds one table and one trigger and changes no existing row;
  no bug filed before it is approved. Its NOTICE counts the ideas, the open bugs in dispatched projects and the marked
  logins. For Grill it on an idea: turn `memory.grill` on, make the project `project-ideas` and map a plain folder to it
  as a T3 project in Settings → Connections. MCP tools changed: `grill` takes `idea_id`, `grill_verdict` is new, and the
  descriptions of `create_work` and `verify_grant` (which may answer source `reported`) changed: refresh any client that
  keeps a copy of the tool list after the upgrade.

- **The fresh checker.** A fresh agent that did none of a goal's work now looks at it twice: at the pieces its lead wrote,
  before any of them starts, and at the finished goal, before it comes to you to close. Rhythm starts it itself, on the
  model a lead of the project gets, in a mode where it changes nothing, and tells the orchestrator. What the team can fix
  (a piece that serves no done-line, a done-line not really met) goes back to the lead, and you read it afterwards in the
  goal's panel on Projects. Only what is yours reaches you under Needs you: a hard rule at risk or broken, an Ask me when line
  decided without you, a done-line only a person can test (one card with Mark completed and Didn't work), or a lead and
  the checker that disagree. No piece starts before the first look is in, and the goal comes to you to close only once
  the second has passed and its cards are answered. A ticket in no goal, and a goal approved before this version, work as
  before. [The checker](docs/dev/dispatch.md#the-checker)

  **Upgrading:** upgrade the engine, then reinstall Projects with `rhythm starter projects <id>` (starter version 13).
  Migration 135, a provisional number that runs after 134, adds two tables and changes
  no existing row; its NOTICE counts the goals it finds. The checker needs no setting (see the next entry).
  `dispatch_handoff` changed (ops `look`, `check` and `dispute`): refresh any client that keeps a copy of the tool list
  after the upgrade.

- **The checker finishes on its own, with no setting.** A look no longer waits on a permission nobody gives. Rhythm
  now puts into the checker's brief everything it holds for the look:
  - the goal's words and its done-lines;
  - the charter's numbered Hard rules and Ask me when lines;
  - each piece's id, title and state;
  - at the second look, each piece's receipts and its branch and merged commit.

  The checker reads the code with tools that never ask for permission. It hands its findings back as its session's
  final result, which Rhythm reads from the session it started. The brief stays within a fixed size and says what it
  cut. A look whose session ends without findings, sends a result Rhythm does not take, or stops on a question nobody
  answers ends with why, and its lead is told. [The checker](docs/dev/dispatch.md#the-checker)

  **Upgrading:** upgrade the engine. No migration, starter or tool changed. The earlier step that allowed the
  checker's read tools and `dispatch_handoff` is no longer needed; a setting made for it can be taken out.

- **Fixed: Projects could stop loading for good.** Projects reads its feeds all at once. For a project with no
  charter, the engine closed one database read twice, and the second close could land on another feed's read that
  had taken over the same connection. That feed then broke or waited forever, so the board never finished loading (and
  the engine's own test run could stall on it). Each read is now closed once. Nothing to do but upgrade the engine; no
  migration, starter or tool changed.

- **Good to go on a goal.** A goal is a milestone whose words hold a "Done-lines:" list of two to five checkable lines.
  One Good to go on it, on its card under Milestones on Projects, covers its pieces: the ones it lists are approved with
  it, and its lead writes the rest itself, each naming the done-line it serves, and works them with no Good to go from
  you on each. Every piece still gets an approval record of its own that names the goal, and is claimed, reported,
  verified and shipped like any ticket. A piece tagged `owner-decision` waits for your own Good to go while the rest goes
  on; one that names no done-line is not started and waits under Filed by agents, held to the limit of 3. Outside an
  approved goal a lead files as before. **Stop goal** withdraws the goal and its pieces not started yet; the started
  ones finish. When every piece is finished, its lead checks the done-lines and hands the goal to you in Review, to
  close as any milestone. A milestone without done-lines, and a ticket in no goal, work exactly as before. The Hard
  rules of a project's charter now reach every lead (in its brief and each wake) and every worker (in `claim_work`'s and
  `verify_grant`'s answers, `hard_rules`) word for word from Rhythm. [Goals](docs/dev/dispatch.md#goals)

  **Upgrading:** upgrade the engine, then reinstall Projects with `rhythm starter projects <id>` (starter version 12).
  Migration 134, a provisional number that runs after 133, adds two columns and two triggers and changes no existing
  row; its NOTICE counts the goals it finds. `claim_work`, `verify_grant` and `dispatch_handoff` changed: refresh any
  client that keeps a copy of the tool list after the upgrade.

- **A dispatched agent's charter edit becomes a suggestion with per-person scopes on too.** With `memory.scopes: on`,
  an agent whose login speaks for no person could not change a Family charter a person wrote, so its `update`,
  `append` or `set_capsule` of that charter was refused outright instead of being stored as a suggestion. Now any
  login that reads a charter may suggest new words for it, and the charter stays as it was. Applying is unchanged: only
  a person who may change the charter (its author or a Family admin) applies it, so Needs you lists a suggestion only
  for them, and Projects' Charter view shows Apply only to them. [A project's charter](docs/security.md#a-projects-charter)

  **Upgrading:** upgrade the engine, then reinstall Projects with `rhythm starter projects <id>` (starter version 11).
  Migration 133, a provisional number that runs after 132, replaces one function and changes no memory or table.

- **A project's charter changes only on your word.** An AI client's change of a project's charter (`update` or
  `append` of it, or `set_capsule` of a memory into its empty box) is now stored as a suggestion, and the charter stays
  as it was. It waits under Needs you on Agent Team, and on a new Charter view on Projects, with the words before and
  after: Apply saves exactly the suggested words, Not now lets it go. Any other change of a charter by an AI client is
  refused. You can mark one login as speaking for you, at the engine's host with `rhythm token mark <login>`: a chat on
  it changes the charter at once, you are told under Needs you, and Undo puts back the version before. From a marked
  login the grill can also set a project's ship rule and permission mode on your go, with the new `set_project_rules`
  tool; any other login is refused. A mark is per login (one adult's login on a shared account, never the whole
  account), and it tells logins apart, nothing finer: a client's label is its own word. The Charter view lists every
  version, who made it and from where, with Put back. The other three project boxes work as before.
  [A project's charter](docs/security.md#a-projects-charter)

  **Upgrading:** upgrade the engine and the app, then reinstall Agent Team and Projects with `rhythm starter agents
  <id>` and `rhythm starter projects <id>` (starter versions 25 and 10). Migration 132, a provisional number that runs
  after 131, marks no login and changes no memory. From then on an AI client's change of a charter is a suggestion until
  you mark a login. Clients connected before keep their old tool list until they reconnect.

- **A required lead target reaches a lead that is already running.** When the owner sets
  `rhythm dispatch rules <project> --lead model-require:<name>`, a running lead on another account or model now moves
  to that target in its own thread between turns, including one switched by hand before the rule was set. While it runs
  a turn, holds a question for a person or waits on background work, Agent Team's Recent moves and `dispatch moves` say
  why the move waits, and no wake starts a turn before the move. Its tickets, workers and questions stay as they are.
  Projects with no required lead target behave as before. [Moves](docs/dev/model-pool.md#moves)

- **The grill, from any chat, and a project's charter in a box of its own.** With `memory.grill: on` (and
  `memory.tools`), Rhythm keeps the grill's instructions and hands them to any AI client that asks through a new
  `grill` tool: ask ChatGPT, claude.ai, Claude Code or Codex with Rhythm connected to grill an idea, a project or a
  ticket, and it interviews you one question at a time, ends in a verdict (go, test first, park or drop) and, on a go,
  saves the project's charter (Vision, Goals, Non-goals, Hard rules, Tie-breakers, Ask me when) into the project's
  capsule itself. The words ship as a default and are yours to change at the terminal with `rhythm grill set --file`;
  the next grill reads them, with no release. A project capsule gains a fourth slot, `charter`, with its own size limit
  (8000 characters), served first, so the other three keep their whole 12 000; a project with no charter reads exactly
  as before. Projects' Grill it can run the same grill by pointing its prompt at the tool. docs/dev/grill.md describes
  it.

  **Upgrading:** upgrade the engine and the app; migration 130, a provisional number that runs after 129, adds the
  charter slot and the table of the grill's stored words, and changes no row. Nothing else changes until you set
  `memory.grill: on`; for the grill to save a charter itself, clients also need `memory.capsules` and
  `memory.capsuleWrites` on. Clients connected before keep their old tool list until they reconnect.

- **Installed watches with required sign-in.** An operator can enroll each existing projection key against its own
  Household-only screen session. Each read checks the current screen identity and stays within its configured
  projection. See [watch enrollment, renewal and revocation](apps/connect-iq/README.md#enroll-an-installed-watch-for-required-sign-in).

- **Private, Household and Shared with guests, with memory scopes on.** For an install that turns `memory.scopes` on
  (none does by default), each adult's new things now land in their own Private: memories already did, and now a new
  dashboard does too, whatever it cites (one that writes the household's log, and the starter page, stay the
  household's), as does an upload from their own session unless they choose the Household when they add it. Every
  dashboard says which level it is at, beside its version. **Share with Household** shares one version of a Private
  dashboard: the rest of the household reads exactly that version, its feeds read as its owner, and nothing else of the
  owner's (not its sources on the map or in search, other dashboards or connected accounts); a newer version waits for
  the owner to share it too. **Make private** takes a share back, moves a memory or dashboard you wrote back to your
  Private, and makes a Household one nobody wrote yours, once ("Make it mine" in the Memories view); the others stop
  seeing it at their next read. When nobody wrote it, they also see its title for 14 days. AI clients get the same
  two steps as `make_private` and `share_with_household`. A guest share reads as the adult or household view
  that made it. Make private shows how many other guest shares it ends. A Household dashboard share keeps the
  layout the owner confirmed. A dashboard that landed in Private or moved there blocks `rhythm scopes off`.
  `rhythm doctor`'s switch-on preview now
  says for each person's source how its rows can stay the household's. docs/dev/family-accounts.md (section 7),
  docs/dev/memory.md, docs/dev/sharing.md, docs/security.md ("How an install switches on") and docs/configuration.md
  describe it.

  With `memory.scopes` off, which is every install today, nothing changes: no level shows, no new step or tool is
  offered or listed, everything lands where it did, and a guest share reads as before.

  **Upgrading:** upgrade the engine and the app; migration 127, a provisional number that runs after 126, adds two
  tables (the Household's shares of dashboards and the moves to Private) and a nullable dashboard ownership mark.
  It updates the dashboard and guest-door functions listed in [migration compatibility](docs/dev/migration-compat.md#127-family_levels-new-provisional-number)
  and extends `checked_tables()` with the two tables. Existing rows keep their scopes. No setting
  and no starter to install. With scopes on, the tool list gains `make_private` and `share_with_household` (each takes
  `speaker` through a shared-account token, as every tool does), so refresh a connected AI client's tools after
  upgrading.

- **Sign in to the app, one person at a time (off by default).** With `app.viewers: on` in `rhythm.yaml`, each adult
  signs in to the app with a one-time code and sees what their person sees; with memory scopes on, their Private stays
  theirs. `app.viewers: required` also answers every data route `401` without a session, so the app shows its sign-in
  page alone until a code works (`/api/health` and the app's files still answer). The header names who is signed in,
  with Sign out, and a browser forgets the last person's Home layout, tiles and Sharing notes time when someone else
  signs in there. A shared screen (a kitchen tablet, a hall display) signs in with a screen code
  (`rhythm viewer invite --screen kitchen`) and sees the household's things only. Settings > Members, for a Family
  admin's own session, lists who can sign in with their sessions and waiting codes, makes sign-in and screen codes,
  invites someone into Family, signs a session or a screen out and takes someone out of Family; it never shows a
  record. With sharing on, a signed-in adult manages their own shares in Settings > Sharing, as the household view
  could; guests see no change. On the Android launcher, Open household sign-in shows the new page, Settings says who
  the phone is signed in as, and Sign out (shown only when the household offers signing in) ends the session at the
  household, then clears the launcher's cookies, web storage and cache and takes the household's previews and stars
  off Home, keeping the apps, and says so when the household couldn't end it. A household that shares
  one AI account can make its token with `rhythm token create <name> --shared-account`: each call names the adult
  typing (`speaker`, which the AI fills from a word the household agrees on) and acts as that adult alone, the owner
  (the one current Family admin) when none is named; with no such admin, or two, a call must name its speaker. That is
  a convenience, not protection: anyone using the account can name any adult. See Signing
  in and The shared AI account in `docs/security.md`.

  **Upgrading:** upgrade the engine (migration 126, a provisional number, adds three columns to `principals` and one to
  `viewer_codes` and replaces ten functions; it changes no row, and its notice counts the viewer sessions enabled
  now), then the app, and rebuild the launcher to get its Sign out. Nothing changes until you set `app.viewers: on` or
  `required` and restart the engine and the app, or make a shared-account token. Before turning it on: serve the app
  over HTTPS or on this computer only, turn on memory scopes for Private to mean anything, make yourself a Family
  admin (`rhythm family admin <id>`) for the Members page, and give a hosted front end the same `app.viewers` (it has
  no sessions: with `required` it answers every data route `401`, with `on` it serves the household view).

- Dispatch tells a lead about newly approved work on the pass after admission, even during an active turn or while
  delegated workers are running. It also tells the lead when a ticket's last prerequisite finishes. The lead decides
  when to start the ticket alongside its current work. [Dispatch timing and holds](docs/dev/dispatch.md#the-inbox-and-wake-ups)

- **Project worker accounts.** Set a default worker target with `rhythm dispatch rules <project> --worker <pin>`
  or beside the lead pin on Projects and Agent Team. A ticket's own pin takes precedence. Briefs, arrivals and
  `dispatch queue <project>` show the chosen target. A worker with an inherited require pin waits for an allowed
  account before Rhythm continues it.

  Rhythm also remembers the first account and model it observes for each thread. A worker's first manual switch
  in T3 now holds while idle. A worker launched on a fallback still returns when a preferred target has usage.

  **Upgrading** — Apply migration 128 with the engine. Every project's worker pin starts unset. The migration uses
  recorded first turns to correct worker launches that were actually manual switches. Install Projects starter 9 and
  Agent Team starter 23 to get the picker on existing pages. Use `--worker none` to clear a project's setting.

- Dispatch clears an automatic usage limit when T3 reports a later completed turn on that
  account and model. If work is waiting on an old estimated reset, one continuation or lead
  launch can retry it every six hours. The Models tab and the dispatch commands show when the
  limit was observed.

- **Family accounts and dashboard visibility.** The design guide describes the threats and limits of
  individual sign-in and the checks for Private, Household and guest access. Changing login gives the
  browser a new screen identity. With personal scopes enabled, a share made by a signed-in adult reads
  the approved version's feeds through that adult's reader. Shares from the shared Household view,
  and shares with personal scopes disabled, use the household app login.
  [Family accounts](docs/dev/family-accounts.md) · [Guest access](docs/dev/sharing.md)

- **A lead whose T3 thread is settled still takes work while it holds an open ticket.** T3 may mark a lead's thread
  settled on its own as a run ends, while the lead still holds open tickets. Dispatch then stopped counting it as a
  lead that can take work: the orchestrator's route to it was refused, and a newly approved ticket of its project waited
  for the orchestrator instead of going to it. Such a lead now takes work from both, and hears of each ticket in its
  thread (a message still reaches a settled thread, and Rhythm never unsettles it). A lead whose thread is settled and
  that holds no open ticket still takes none. A route to a lead that can't take work now says why (its thread settled,
  archived, gone, not seen for five minutes, cancelled, in another project; the lead closed, held or above the
  project's mode) and what to do, where it said only "That lead cannot take work in this project." docs/dev/dispatch.md
  (Leads) describes it.

  The rest of dispatch reads a settled lead the same way. A lead that settled its thread while holding open tickets
  had each of them escalated to the orchestrator about two minutes later (`lead_escalation`), as if it were gone. Now,
  while it holds an open ticket, a settled thread is no reason to escalate its accepted work, to pass an escalation
  meant for it as project lead on to the orchestrator, or to move the escalations it holds; and a worker running with
  its thread settled counts as working. An archived or gone thread is still escalated at once.

  **Upgrading:** upgrade the engine; migration 123 makes one view again and changes no row, and its notice counts the
  leads it lets take work again. The settled-lead reads beyond that view are engine code: no further migration. No
  setting and no starter to install. Only words changed: `dispatch_handoff`'s refusal of a route, and the reason an
  `escalate` answer and a `lead_unavailable` notice give for a lead whose thread is settled ("its thread is settled and
  it holds no unfinished ticket", where it said "its thread is settled"); no tool's name, arguments or description did.

- **The Tower's tilt comes back after you switch apps.** Leaving the app with the focus still in a dashboard's page
  (a tap there just before, such as Open in T3) and coming back, Chrome and the launcher's web view put the focus back
  into the page's sealed frame, and current Chromium then reads no motion at all for the app, devicemotion included,
  with no error. The app did take the focus back, but Chromium decides again whether to read the phone only when an
  element of the app's own page gains or loses the focus, and the frame giving it up is not that, so the robots stayed
  level for good (on Chromium 161 the same followed a plain tap in the page, with no switch). Now, every time the app
  takes the focus back from a page that reads tilt, and whenever the app's window gets the focus back with nothing of
  the app's focused, a hidden element of the app's takes the focus and gives it up at once: Chromium decides again and
  the robots follow the phone within a moment. Shown on an Android emulator
  with Chromium 161, in Chrome and in a WebView app: without this, the sensors stayed silent after the return; with it,
  they read again. Nothing changes for a field you type in, the keyboard or a screen reader, and nothing on screen
  moves. docs/dev/screens.md (10.9, Tilt) describes it.

  **Upgrading:** upgrade the app; no migration, no setting and no starter to install (the Tower's page is unchanged at
  starter version 21, and the launcher is unchanged).

- **A still snapshot of a dashboard, as a PNG or a PDF.** Snapshot, in a dashboard's settings menu after Share, makes
  an image of the page at phone or desktop width (and with the tab or filter you choose, where the page has them), shows
  it, and saves it to your device as a PNG or as a PDF of the same image, labelled "Snapshot of <title>, <date time>,
  not live", for you to send as you like. Your browser makes it from the dashboard's own sealed frame, which stays as
  sealed as ever: the file holds only what is drawn (no code, ids, links or data), nothing is uploaded and nobody gets
  access. A browser that can't copy the page faithfully says so and makes nothing. When the dashboard is shared, its
  share's history in Settings › Sharing notes each snapshot saved (title, time and format), never the image. It is in
  the web app on a computer or a phone's browser, whether or not sharing is on; not in the launcher's reader.
  docs/dev/screens.md (10.13) and docs/dev/sharing.md (Snapshots) describe it.

  **Upgrading:** upgrade the engine (migration 124 adds the share history's `snapshot_made` and `share_snapshot`; it
  changes no row), then the app. No setting and no starter to install.

- **Open the ticket on Agent Team opens the ticket in the Projects board (Agent Team starter version 22).** Agent
  Team's Open the ticket and Ticket links sent the app the ticket alone, and the Dashboards view opens a ticket only
  when it is on the sky's map, so the press did nothing, in one pane or beside the board. Now each sends the ticket
  with the Projects board that shows it (`rhythm.openStar(ticket, {beside: board})`), and the app opens that board at
  the ticket, as Approve does: with the board open beside, the ticket opens there in its panel, Agent Team left as it
  was, each press again (Projects 8); with the board in no pane, the board opens at the ticket in Agent Team's place.
  An app before this one drops the board and does what it did. docs/dev/screens.md (10.9, Focus; "Dashboards side by
  side") and docs/dev/agent-team.md describe it.

  **Upgrading:** upgrade the app and the engine, then install Agent Team version 22 over its views:
  `./rhythm starter agents <Agents dashboard id>`, `./rhythm starter tower` and `./rhythm starter planets` (a page you
  changed is refused unless `--replace`). It declares the writes version 21 did, so Allow edits stays as it was. No
  migration and no setting.

- **Approve pressed again on the same ticket opens it again in a Projects board open beside Agent Team (Projects
  starter version 8).** With Agent Team in one pane and Projects in the other, the first Approve on a ticket opened it in
  the board's panel; once that panel was put away, Approve on the same ticket showed nothing, because the board's page
  acted on each ticket once, and the app handed it the same focus again. Now each delivery to a dashboard's page also
  says how many focuses the app has handed it (`focusAsked`, one higher with each ask, the same ticket again included,
  and the same on a refresh), and Projects 8 opens the ticket each time it is asked: in its pane, with Agent Team left
  as it was and nothing loaded again. A refresh still moves nothing. Projects 7, and a Projects page of your own that
  reads only `focus`, behave as before; with an app before this one, Projects 8 does as 7. docs/dev/screens.md (10.9,
  Focus) and docs/dev/agent-team.md (Projects) describe it.

  **Upgrading:** upgrade the app and the engine, then run `./rhythm starter projects <Projects dashboard id>` to install
  Projects version 8 over a page the starter installed (a page you changed is refused unless `--replace`). It declares
  the writes version 7 did, so Allow edits stays as it was. No migration and no setting. A Projects page of your own
  needs its focus check to read the pair (`focusAsked`, `focus`) for the same.

- **Full screen with dashboards side by side fills the screen with all of them.** With two or three dashboards open,
  Full screen on one drew a fresh copy of that dashboard alone over the panes: its page loaded again at its top, so a
  ticket open in Projects, a tab chosen on Agent Team or words being typed were not there. Now Full screen takes the
  whole view to full screen: every pane side by side at the widths it had, the bar between them, each page as it was.
  Each pane's Full screen control does this one thing and reads Exit full screen while it holds. Leaving (Exit full
  screen in any pane, Escape or Back) brings the view back as it was, its widths, scroll and open tickets, and no page
  loads again. On a phone the tabs stay, and still switch. A full screen anywhere else is unchanged.
  docs/dev/screens.md ("Dashboards side by side") describes it.

  **Upgrading:** upgrade the app; no migration, no setting and no starter to install.

- **A share's guests can make the page's own changes, when you let them.** Settings > Sharing has a Guests' changes
  switch on each share whose page declares writes, off on every share. On, the share's guests can add a log entry, set
  a Sheet's cells or change a Doc's text through the page, exactly as it lets you, each change made as the guest, with
  the same staleness check (of two guests changing one cell from the same read, the second is refused), each request
  made once however often it is sent, and a pace of 60 changes a guest and 300 a share in ten minutes. The share's
  history names the guest and the change, and you undo it there (or in the reader) like one of your own. The switch
  needs the dashboard's Allow edits, holds only for the version guests read (confirming a newer one turns it off), and
  is never offered on a page that starts, steers or answers agent work, acts on a connected account or is dispatch's
  board: there Settings says why instead. Turning it off, removing the person or ending the share stops the next
  change at once (one under way finishes first); reading goes on until removed or ended. The engine decides every
  change; the share container only forwards it.

  Every Sheet or Doc change is named in the share's history before Google is asked, and made and recorded on the
  engine's own time, so none can land unseen: one whose answer was lost, or whose record failed, is listed under
  Changes not settled with who asked, the file and when, and never made again. A share's history reads a page at a
  time (Older entries) and can show one person's entries alone, so every change and its Undo stay reachable. The
  guest's page sends a change only when the guest presses or types in it, one at a time, and lists under the page each
  change made in their name; what a guest is told never names your file, tab or Google set-up. A log entry a guest
  wrote is marked as theirs, and `dashboard_data` tells AI clients it is an outsider's words.

  Undo of a Sheet change, yours or a guest's, now puts text back as text: a cell that held text starting with `=` no
  longer comes back as a live formula. A Sheet value with a control character other than tab or a line break is
  refused before Google is asked. docs/dev/sharing.md (Guest changes) and docs/security.md describe it all.

  Checked again before release: text in a change that can't be stored (half of a character, a control character) is
  refused before anything starts, a log note's too, and only a change Google was sent and didn't confirm (no answer, or
  Google's own failure) is listed as not known; a Sheet's cells are read once, as entered, so Undo can't be fooled into
  putting text back as a formula; a long file name is cut to fit, and a share Settings can't read is left out and
  counted instead of emptying the whole list; `dashboard_history` marks a guest's change as an outsider's words, as
  `dashboard_data` does; and a guest is told fixed words for a log entry or a page guests can't change, never the log's
  name or why.

  **Upgrading:** migration 125 (`guest_changes`; a new table and a column, nothing rewritten, every share's switch
  off; its history check keeps every event already allowed). Release one service at a time, a snapshot first and the
  engine's checks before and after: the engine with its migration, then the app, then the `share` container (which
  now waits up to 60 seconds for a change). `dashboard_data`'s and `dashboard_history`'s descriptions changed, so
  refresh an AI client's connector after the release. Nothing changes for guests until a person turns the switch on for a share; no setting
  and no starter to install. Keep the share's Cloudflare Access session short (docs/security.md).

- **An open dashboard uses the reader's whole width on a desktop.** The Dashboards reader drew one open dashboard no
  wider than about 900 px (56rem, the list's reading width), so on any desktop a page got about 810 px of its own:
  Projects then opened a ticket full width with Back instead of in its panel beside the board, which needs 900 px. One
  open dashboard now spans the reader as side-by-side panes already did; the list of dashboards keeps its width, and a
  phone or the launcher's web view is unchanged.

  **Upgrading:** upgrade the app; no migration, no setting and no starter to install.

- **The Tower's tilt keeps following the phone after a tap on its robots or tabs.** A current Android browser reads
  the phone for the app only while the app's own page holds the focus: a tap in a dashboard's page moved the focus into
  its sealed frame, and from then on the app's gravity sensor said nothing and its motion events repeated the last
  reading, so the robots stopped where they were. Now, for a page that asks for tilt, the page's frame tells the app
  when a tap in it has settled and whether a field you type in holds the focus; when none does, the app takes the focus
  back at once and the robots follow the phone again. A field you type in keeps the focus, its cursor and its keyboard,
  and so does moving through the page with a keyboard or a screen reader; meanwhile the robots rest level (the app
  can't read the phone then). Pages that don't ask for tilt, such as
  Projects with its notes, are never touched. In Dashboards side by side, a press in such a page still makes its pane
  the one last used. docs/dev/screens.md (10.9, Tilt) describes it.

  **Upgrading:** upgrade the app; no migration, no setting and no starter to install (the bridge is the app's, and the
  Tower's page is unchanged at starter version 21).

- **A ticket on Projects opens in a panel, full width on a phone** (Projects starter version 7). The board's cards are
  compact now: a ticket's title, its type, its dispatch line and a mark when it wants you (Good to go offered, yours to
  close, a refusal, words you started and didn't send), and a card that offers Good to go, Undo or Close keeps that one
  button, so the common press is still one press. Pressing a card opens the ticket in a panel on the right of the board:
  its words in full, who holds it, and every control it had (Good to go, Undo or Withdraw approval, Close, Grill it, the
  status menu, Add a note, Drop, and the words why something isn't offered). The board stays in view and in use beside
  it; another card swaps the panel, and Hide or Escape puts it away. The page's own width decides, never the device:
  under 900px (a phone, or the page in a narrow pane) the ticket takes the full width with Back, which returns to the
  board where you left it. There is no popup and no dimmed backdrop. Opened at a ticket (Agent Team's Approve, a crate on
  a planet's house), the panel opens on that ticket. A note or a line you are writing keeps its words, focus and cursor
  when the feed refreshes, and stays when you put the ticket away. The same holds on Work, Filed by agents, the ideas
  inbox and Milestones. docs/dev/agent-team.md (Projects) describes it.

  **Upgrading:** no migration and no setting. On the engine's host: `./rhythm starter projects <Projects dashboard id>`
  installs starter version 7 over a Projects dashboard the starter made; it declares the same writes as version 6, so
  Allow edits stays as it was. A Projects page of your own is unchanged.

- **Dashboards side by side.** In Dashboards, **Open beside** on an open dashboard lists the other saved dashboards in
  place and opens the one you choose in a pane to its right, up to three, so Agent Team and Projects can stay open
  together. Drag the bar between two panes (or focus it and use the arrow keys) to resize them; no page loads again.
  Each pane keeps the dashboard's own controls, with a close control. Where they don't fit side by side (two from about
  900 px, three from about 1400 px; a phone, the launcher's web view) the open dashboards show as tabs, and switching
  keeps each as you left it. The address names them (`#/dashboards/<id>+<id>`), so Back and Forward close and reopen
  them, and a reload brings them back with their widths, which this device keeps for each set. When a page opens a
  dashboard that another pane has open (Agent Team's Approve opening Projects at a ticket), that pane shows the ticket
  and the pane you pressed in stays as it was. A screen command that opens a dashboard, and what a screen reports, act on
  the pane last used. docs/dev/screens.md (Dashboards side by side) describes it.

  **Upgrading:** upgrade the app; no migration, no setting and no engine change.

- **Open in T3 works in the Android launcher.** On a dashboard in the launcher's reader, **Open in T3** (on a session, a
  question or a key card) hands that session's link to Android, which opens it in the T3 app when one takes that address,
  else in your browser; Back returns to the dashboard as you left it. The launcher opens only a link your install vouches
  for, never on the page's word: at the tap it reads Connections, where each T3 connection now lists `runtime.linkPrefix`
  (T3's web app address, `/threads/` and the environment, the start of every session link the engine builds), and the
  link must be exactly that and one thread, tapped on the reader's own page as a plain `https` GET that no redirect
  started. Any other link a tap asks for no longer takes the page away: the dashboard stays and a short notice says the
  link was not opened. apps/android-launcher/README.md (How it is kept safe) describes it.

  **Upgrading:** upgrade the engine and install the launcher's new APK; no migration and no setting. A launcher talking
  to an older engine opens no T3 link and says the link was not opened.

- **The Tower's tilt keeps following the phone, and a harmless browser notice no longer shows as a failure** (Agent
  Team starter version 21). On an Android phone, tapping the Tower's robots or tabs moved the focus into the page's
  frame, where the browser stops giving the app its gravity sensor's readings without saying so, and the robots stayed
  against one wall. The app now reads the phone's motion events whenever the focus leaves its own document and goes back
  to the sensor once it reads with the focus back; a reading held back under the privacy curtain (coming back from
  another app) reaches the page once it lifts; and when the app hears nothing at all for a second and a half it tells
  the page it can't read the phone now, so the Tower's robots walk back instead of staying on an old reading.
  Separately, every dashboard page's bridge no longer reports the browser's "ResizeObserver loop completed with
  undelivered notifications." (or the older "ResizeObserver loop limit exceeded") as "The last refresh stopped"; a real
  error still shows. The Tower and Planets do their resize work in the next animation frame, so the notice isn't raised.
  docs/dev/screens.md (10.9: Tilt, and What counts as a page failing) describes both.

  **Upgrading:** upgrade the app and the engine; no migration and no setting. On the engine's host: `./rhythm starter
  agents <Agents · Sky dashboard id>`, `./rhythm starter tower` and `./rhythm starter planets` install starter version 21 over the three
  views (the Sky's page changes only in its version comment); they declare the same writes as version 20, so Allow edits
  stays as it was.

- **A key card shows under Needs you** (Agent Team starter version 20). When an agent asks you for a key in T3 (its
  `request_secret`: a private card in the agent's thread), Needs you lists the card after the questions: who asks, its
  ticket and project, the card's label, how long it has waited and **Open in T3**. You fill it in T3 only; Agent Team
  never takes a key. The session counts as needing you wherever a question counts: the counts, its project's "need you"
  and the tickets waiting behind it, its planet or robot amber, a lead's line ("waiting for a key from you"), Projects and
  dispatch's wakes. The row goes within a pass once the card is filled, declined or timed out, or its turn ends. T3 counts
  no card among a thread's pending requests, so the engine's own read of a thread that runs a turn now takes the newest 8
  items of its activity, one character of text each, instead of one message (no call more); while Agent Team is watched, a
  quick pass also reads a running thread that went quiet with something new. A card shows within a minute, 15 to 30
  seconds while you watch. Rhythm reads a card's label and state, never any item's text, and keeps them in memory only.
  docs/dev/agent-team.md (Key cards in a thread) describes it.

  **Upgrading:** upgrade the engine; no migration and no setting. On the engine's host: `./rhythm starter agents <Agents
  · Sky dashboard id>`, `./rhythm starter tower` and `./rhythm starter planets` install starter version 20 over the three
  views; Allow edits stays as it was.

- **Share one live dashboard with people outside the household** (migration 122; off on every install).
  With `sharing.enabled: on`, **Share** in a dashboard's gear menu, beside Allow edits, gives it to the email addresses
  you name until a date you pick (30 days unless you choose 7, 90 or another day), with an invite to send yourself.
  Guests open the link on a phone or a computer, get a one-time code from Cloudflare Access, and see that dashboard's
  page updating live. The map, tiles and cards outside the share read "Not shared here". Guests start read-only.
  Eligible pages allow guest changes only when both **Allow edits** and the share’s **Guests’ changes** switch are on. **Settings > Sharing** shows who can open each share and when they last did, adds or removes a
  person, changes the end, ends a share at once and shows its history. Guests see exactly the version you shared: every
  new version, whatever it changes, is held until you confirm it there, after View version N shows it to you. Open screens note the first time someone opens a share. The household app keeps its own routing and sign-in settings. Guests come through a separate `share` container on its own Cloudflare host name, holding one token that only
  `POST /share` accepts; the engine checks each guest's Cloudflare sign-in itself and reads only the shared version's
  feeds, with no web address in them, at its own pace (in ten minutes, 240 reads of one share and 600 of all a guest's shares). No AI client can see, make or
  change a share; `save_dashboard` says a shared dashboard's new version is held from guests. Optionally the engine keeps
  a Cloudflare Access policy's list matched to the shares, with an API token limited to Access, and only after proving
  that no other Access application uses that policy. A restore ends every share. docs/security.md (The guest door), docs/operations.md and docs/dev/sharing.md describe it; the Cloudflare
  recipe has its steps.

  **Upgrading:** migration 122 adds the share tables and the `share-door` and `guest` token kinds and changes nothing
  else; take a snapshot first. With sharing off nothing differs. To turn it on, follow docs/operations.md (Sharing a
  dashboard): the Cloudflare host name and Access application, `./rhythm token create share-door --role share-door`,
  the `sharing` settings and the `share` compose profile, one service at a time (engine, app, share container). `rhythm
  token revoke --all` now also revokes the share-door token. `cloudflared`'s metrics now listen on its own 127.0.0.1
  only (`TUNNEL_METRICS`); nothing in the stack read them.

- **Agents · Planets: each project a little ball planet you can roll and play with** (Agent Team starter version 19). A
  third view of Agent Team on the same core, beside the Sky and the Tower, with the same Needs you, Pick up, Models and
  list, and the View row reaching it. It opens on all your planets, amber where one needs you, with Sol, the
  orchestrator, as a jetpack robot on its station between them; one tap flies to a planet, shown whole: the lead's house
  with its flag and bell, Ready tickets as crates on its pad, a workshop for each working robot by its ticket's type
  (workshop, repair bay, greenhouse, lookout), a bunkhouse where a robot at its usage limit sleeps until the time it
  wakes, the rocket for archive, a pond and a fire for free robots, and the visitors' pad for sessions outside T3. A
  crowded planet keeps every robot readable: the extras wait at a workshop's door under a +N badge, and the list names
  every one. Roll it, fling it, drop robots in the pond or on the fire, shake a tree, drag the rain cloud over, ring the
  bell, and about ten more: play never sends anything. The real actions are the core's own, each with its way back:
  your pocket's Stop and Fresh start wait five seconds with Undo, the rocket archives with Undo, a question of one part
  is answered from its robot's card, and a crate dropped on the house opens the Projects board at that ticket, where
  Good to go is given. A real change plays its own move (a robot flies in, boards the rocket, walks to the bunkhouse; Sol
  flies to the planet it hands work to); it rests while unseen and holds still with less motion. The Sky and the Tower
  share starter version 19 with it, with the writes 16 to 18 declared, so their Allow edits holds. As saved: the Planets
  290,164 characters (its own bound, 400,000), the Sky 168,324 and the Tower 261,061 (each under 280,000).

  docs/dev/agent-team.md (the Planets) describes it, with its phone budget.

  **Upgrading:** upgrade the engine (the pages are its own; the app's focus comes with the entry below); no migration
  and no setting. On the engine's host: `./rhythm starter agents <Agents · Sky dashboard id>`, `./rhythm starter tower`
  and `./rhythm starter planets` (a new dashboard, "Agents · Planets"). Turn on **Allow edits** on Agents · Planets once.

- **Approve opens the Projects board at its ticket** (Projects starter version 6). A page that opens another dashboard
  can name one thing on it to open at: `rhythm.openStar(star, focus)`, a star's id. The app holds it for that dashboard
  for a minute and hands it to the next frame of it that opens, once, as the delivery's `focus`; it never leaves the
  app. Agent Team's **Approve** names the ticket, and the starter's Projects page shows that ticket's project, opens its
  card, outlines it and brings it into view. Good to go is still pressed there, by you. A Projects page of your own opens
  at its top as before until it reads `focus` (docs/dev/screens.md 10.9, Focus; docs/dev/agent-team.md, Projects).

  **Upgrading:** upgrade the app (the bridge and the focus it holds) and the engine (the pages); no migration and no
  setting. A Projects dashboard the starter made takes version 6 with `./rhythm starter projects <its id>`.

- **Tilt the phone and the Tower's robots slide to the low side** (Agent Team starter version 18). On an Android phone,
  in the launcher's dashboard reader or the phone's browser, turning the phone with Agents · Tower open slides each robot
  along its own floor to the low side, where they pile against that floor's low wall; held upright again (or laid flat),
  they walk back to their places. It is play only: nothing is sent or written, the tower is never drawn again for it, a
  stuck robot stays on its back where it lies, and a real change shows at once while the phone is turned. **Tilt the
  phone** in the Tower's settings (on by default) turns it off on that phone; less motion turns it off too. On an iPhone
  or a computer the Tower is as it was.
  - **The bridge's tilt message**: a page's frame stays closed to the device, so the app reads the tilt itself and hands
    a page that asks (`rhythm.onTilt`) gravity in the screen's plane, only on Android, only while its dashboard is open,
    shown and on screen, at most ten times a second; `rhythm.setTilt` is the page's switch, which the app keeps per
    dashboard on this device. No page that did not ask, no card and no hidden or off-screen dashboard gets a value.
  - **A view's settings** in Agent Team's core can be kept outside the page (the Tower's switch is the app's); both views
    share starter version 18 and declare the same writes as 17, so Allow edits holds on both. The Tower as saved is
    259,185 characters (the Sky 166,448), under the 280,000 each view keeps to.

  docs/dev/screens.md (10.9, Tilt) describes the bridge's message, and docs/dev/agent-team.md the Tower's answer and the
  kept setting.

  **Upgrading:** upgrade the app (the bridge and the tilt it reads are the app's) and the engine (the pages are its own);
  no migration and no setting. Then, on the engine's host, install both views: `./rhythm starter agents <Agents · Sky
  dashboard id>` and `./rhythm starter tower`. Each becomes its dashboard's newest version, its Allow edits kept.

- **Agent Team's views are dashboards of their own, built from one shared core** (Agent Team starter version 17). The
  one page with five tabs is now two dashboards: **Agents · Sky**, the solar system, and **Agents · Tower**, the tower of
  robots. Everything else on them is one core, kept once in the starter's sources (`team-core.html`) and put into each
  view's page when the starter assembles it: the header with the summary and Pause dispatch, Needs you, Pick up, Models,
  the levels and timeline under the picture with every agent's controls, every action, and the robots. Each dashboard's
  tabs are its own picture, Needs you, Pick up and Models; each page is smaller than the one it replaces (the Sky 165,958
  characters as saved, the Tower 251,759, against 254,872).
  - **A View row** in the header ("View: Sky Tower") opens the other view's dashboard in one tap, in place, on the web,
    in the full-screen reader and in the launcher's reader; it lists only the views installed, from the team feed's new
    `views`, which the engine reads from the starter's install receipts.
  - **A session has the same name on every view**: the robot kit's, in the list, on its own view, in the breadcrumb and
    on its robot (the orchestrator is Sol). The robot kit (name, antenna and body by provider, and Sol's jetpack) is the
    core's, so a later view draws the same robots.
  - **The Tower's card** on Home and the launcher: the counts over a small tower, a window per robot in its colour of
    state, and Sol. The Sky keeps today's card.
  - A later view (Pocket planets) joins the View row by its own install, with no change to the core.

  docs/dev/agent-team.md describes the two dashboards, the core and both install commands.

  **Upgrading:** upgrade the engine (the pages, both starter commands and the team feed's `views` are its own); no
  migration, no setting, and the app is unchanged. Then, on the engine's host, install the Sky over your Agents dashboard
  with `./rhythm starter agents <Agents dashboard id>` (it keeps its id, link, card and Allow edits, since its writes are
  unchanged, and a dashboard the starter named "Agents" becomes "Agents · Sky"), and make the Tower with
  `./rhythm starter tower` (a new dashboard, "Agents · Tower"). Turn on **Allow edits** on Agents · Tower once.

- **A dashboard page may hold 2,000,000 characters, up from 300,000.** Room for a 3D library such as three.js (about
  700,000 characters) and the page's own code, still all inside the page: nothing loads from outside. The engine, the
  database and the app take the new number, and the save_dashboard description says it. To let such a page in, an AI
  client's `save_dashboard` or `studio_dashboard` call may now be 12,524,288 bytes (the page at six bytes a character,
  the most JSON spends on one, and 512 KiB for the rest); every other call keeps 512 KiB and is refused with `413`
  `too_large` over it, before any tool runs, as before. The app reads a dashboard answer of up to 13,800,000 bytes and
  a Studio answer of up to 26,800,000. Studio's drafts take a page of 2,000,000 characters too, however many quotes or
  line ends it has. Every saved version keeps its whole page, so one version may now be about 2 MB. Rhythm's own Agent
  Team pages keep their own budget of 280,000 characters for phones.

  **Upgrading:** upgrade the engine and the app together. Migration 120 runs at the engine's start: it replaces the
  page check on saved versions and Studio's bound on a draft, changes no saved version, and prints how many versions
  there are and the longest page. The save_dashboard tool's description changed: refresh the tool list of a connected
  client that keeps one (a ChatGPT connector, for one). A hosted front end on Vercel answers at most 4.5 MB, so a page
  much over 2 MB, or one with many characters outside ASCII, opens from the install's own address
  ([deploy/vercel/README.md](deploy/vercel/README.md#limits)).

- **Approved tickets that wait on other tickets go to the same lead.** When a Good to go approved several tickets and
  some waited on others in the same batch, the orchestrator and the new lead heard only of the ones that could start;
  the rest sat approved in Ready as if nothing took them. Now an approved ticket whose open prerequisites all go to one
  lead is handed to that lead with them (at admission, or in the same `appoint`, `split` or `route`, whose answer lists
  them in `waiting`): the orchestrator's request names it behind them, the lead's brief and arrivals name it with what it
  waits on, and in the pass that finds the last of them finished the lead is woken with the target its workers run on.
  No second lead is launched for it, and a lead is not closed while a ticket approved during its work still follows it.
  One that waits on another project's ticket, on two leads' work or on an unapproved ticket waits as before
  ([docs/dev/dispatch.md](docs/dev/dispatch.md#tickets-that-wait-on-others)).

  **Upgrading:** migration 121 adds one function (`dispatch_mark_waiting`) and changes no row; upgrade the engine. No
  setting, no page, and no MCP tool's name, arguments or description changes.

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
