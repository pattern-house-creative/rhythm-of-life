# Live screens: the contract (pieces 1, 2 and 3)

Every open copy of the app is a named **screen**. An AI client (through two harness tools) or another screen (through
"Show on…") sends a **command**; the engine checks it, stores it and wakes the screen's waiting request; the screen
applies it within about a second, shows a small note naming the sender with Undo, and reports back. Commands only change
what a screen shows. They never edit data, except `corner_card`, which sets the household's corner card exactly as the
corner-card picker does today, and, from piece 3, `move`, `resize` and `focus_map` on a dashboard, which change how that
dashboard is arranged for the whole household (section 10), never its page, feeds or writes.

This file is the agreement between the engine, the app and the docs for piece 1, "send to a screen", piece 2 (full
screen and Home, section 8) and piece 3 (composable layouts, section 10): Home and dashboards become grids of parts, the
assistant's page one of them and the app's own map and tiles the others. Where this file and the code disagree, fix one
of them in the same change.

## 1. Words

| Word | Meaning |
|---|---|
| screen | one browser running the app. Its id is random, made by the browser once and kept in `localStorage` |
| open screen | a screen the engine has heard from (`listen`) in the last 60 seconds |
| command | one typed action for one screen, stored in `screen_commands` |
| sender | who sent a command: `{kind:"assistant"}` for a harness caller, `{kind:"screen", screen, name}` for another screen. Names are labels the browser chose, never identity |
| showing | what a screen reports it shows now (section 5) |

There is no new login: anyone who can open the app can control its screens, and an AI client uses the harness login it
already has. All screens reach the engine as the one app principal, so the screen id is always an argument. (Once
viewer sessions are on, a screen in one reaches it as that session's own app login, and a screen's id belongs to the
login that first listened with it, 3.2.)

## 2. Commands (piece 1)

| `action` | Arguments | What the screen does | Lasts |
|---|---|---|---|
| `open_star` | `star` (graph id) | Opens the explorer in Focus on that star, clearing any search. A dashboard star (`<catalog provider>:dashboard:<uuid>`) is turned into `open_dashboard` by the engine | until the next command or Home |
| `open_dashboard` | `dashboard` (uuid) | Opens that dashboard in the reader, as a card's "open" does | until the next command or Home |
| `home` | none | This screen's Home: the sky and tiles, or its Home dashboard full screen (section 8) | |
| `layout` | `layout`: `corners`, `hero` or `band` (shown as Corners, Tall column, Rhythm band) | Switches the Home layout and saves it for this screen | kept on this screen |
| `move_tile` | `tile` and `to`, each `main`, `recovery`, `training` or `changed` | Swaps two Home tiles: `tile` moves to the place `to` names, and whatever was there takes `tile`'s old place. Places are named after the tile that sits there by default (default layout: `main` top left, `recovery` top right, `training` bottom left, `changed` bottom right) | kept on this screen |
| `corner_card` | `corner` (`main`, `recovery`, `training`, `changed`) and `dashboard` (uuid, or absent/null to clear) | Sets or clears that corner's dashboard card for the household, through the same call the picker uses | household-wide, as today; on a viewer session's screen with `memory.scopes` on, that person's own corner (migration 030, SB-P1-20), which Undo drops again where the corner showed the household's (032, section 6) |
| `search` | `query`, 1-100 characters | Opens the explorer in Focus with the search box filled and the matching stars lit. Reports how many stars matched and the first 10 titles | until the next command or Home |
| `undo` | none | Reverses the last command applied on this screen (section 6) | |

A star, dashboard or search opened by a command does not close after the usual 2 idle minutes: it stays until the next
command or `home`, or until someone uses that screen, which turns the normal idle return back on. `layout` and
`move_tile` are saved even on a screen too narrow to show layouts; the report says so (`detail.note`).

## 3. Engine

### 3.1 Tables (migration `020_screens.sql`)

```sql
-- One row per browser that has run the app.
CREATE TABLE screens(
  id text PRIMARY KEY CHECK (id ~ '^[A-Za-z0-9_-]{16,64}$'),
  name text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 60),
  created_at timestamptz NOT NULL DEFAULT now(),
  seen_at timestamptz NOT NULL DEFAULT now(),
  showing jsonb NOT NULL DEFAULT '{}' CHECK (jsonb_typeof(showing)='object' AND length(showing::text)<=4000),
  settings jsonb NOT NULL DEFAULT '{}' CHECK (jsonb_typeof(settings)='object' AND length(settings::text)<=2000));
-- One row per command, kept 30 days.
CREATE TABLE screen_commands(
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  screen_id text NOT NULL REFERENCES screens(id) ON DELETE CASCADE,
  action text NOT NULL CHECK (action ~ '^[a-z_]{1,32}$'),
  args jsonb NOT NULL DEFAULT '{}' CHECK (jsonb_typeof(args)='object' AND length(args::text)<=2000),
  sender jsonb NOT NULL CHECK (jsonb_typeof(sender)='object' AND length(sender::text)<=500),
  sent_at timestamptz NOT NULL DEFAULT now(),
  expires_at timestamptz NOT NULL,
  delivered_at timestamptz,
  done_at timestamptz,
  result text NOT NULL DEFAULT 'pending' CHECK (result IN ('pending','delivered','shown','failed','expired')),
  detail jsonb NOT NULL DEFAULT '{}' CHECK (jsonb_typeof(detail)='object' AND length(detail::text)<=4000));
```

Plus indexes for "oldest pending command of a screen" and for pruning by `sent_at`. The action list is checked in code,
not by the table, so pieces 2 and 3 add actions without a migration. Follow the conventions of migrations 013-019:
a header comment, `REVOKE ALL ... FROM PUBLIC`, SECURITY DEFINER functions gated by `dashboard_reader(p_principal,
ARRAY[...], '...')` with the search path pinned, errors raised with `22023` (bad input), `P0002` (unknown) or `42501`
(role). The database is the source of truth; the wait (3.3) only decides when to look again. Document 020 in
`docs/dev/migration-compat.md` and `docs/dev/engine.md`.

### 3.2 Rules the engine enforces

- Actions and their arguments exactly as in sections 2 and 8: unknown actions, missing arguments and arguments the action does
  not use are refused (400 / `invalid_arguments`, or an `isError` naming the argument).
- `star` must be a star on the map now (`RelationshipHost.Known`), or a dashboard star whose dashboard exists (then it
  becomes `open_dashboard`). `dashboard` must exist. `query` is trimmed, 1-100 characters, no control characters.
  Names and searches are counted in characters (Unicode scalar values) by the engine and the app alike, as the table
  counts them: an emoji is one.
- The target must be an open screen. A command not delivered within **30 seconds** expires (`result='expired'`) and is
  never delivered later.
- At most 20 pending commands per screen; at most 100 screens per app login (a new screen replaces the one its own
  login has seen least lately, never another login's; with one login, every install's today, that is every screen).
- Daily (the scheduler's daily block): delete commands sent more than 30 days ago and screens unseen for 180 days.
- A screen's name as section 8 gives it: a new screen's numbered when another screen has it, and a listen never
  strips that number from the stored name; `rename` sets any valid name.
- Times are recorded on every command (`sent_at`, `delivered_at`, `done_at`), each by the clock when that step happens
  (`clock_timestamp()`, never a transaction's start, so a delay is never negative), and answers carry
  `ms: {deliver, show}` in milliseconds from `sent_at`, so the real delay is visible.
- Refusals say why in the error's message. A target that is not open and an unknown star, dashboard, screen or command
  are 404 `not_found`; a full queue, input out of bounds and a `done` for a command that is not waiting for one
  (reported already, or expired) are 400 `invalid_arguments`; another login's screen is 403 `forbidden` (below).
- A screen's id is the app login's that first listened with it (`screens.bound_to`, second-brain's migration 029,
  `docs/dev/memory.md` 7.5, SB-P1-19), whatever `memory.scopes` says. Only that login listens as the screen (and so
  takes its commands), reports for it (`done`), sends as it (`send`'s `screen`) and renames it, so the `settings` a
  `listen` and a `rename` answer, a Home dashboard's id among them, reach that login alone. Any other app login is
  refused before anything is written or claimed (`42501` in the database, 403 `forbidden` at `app_screens`, naming
  nothing about the screen), and a listen counts as its screen listening only once its first look is answered, so a
  refused one never makes the screen seem to listen. The household view is one login here: a screen the shared app
  token's login made is every such login's, a new token's included. A screen from before 029 is the household view's
  alone until its next listen from the household view binds it, which is never refused for it. Another login's new
  screens never push a bound screen out (the cap above is per login), so its id is never free to take. A viewer
  session's screen stays that session's once it has ended. While `app.viewers` is off every app login is the household view's, so nothing is refused and every answer is
  as above. A browser whose login changed (a viewer session started or ended in it) is refused for the screen it
  listened as, and then takes a new screen id and listens as a new screen of its new login (sections 4 and 6).
- With `memory.scopes` on (second-brain's migration 027, `docs/dev/memory.md` 7.5; never on today), what a screen shows
  and reports is the view of the app login it listens with: the household view's (the shared app token's) or a viewer
  session's (an app login bound to one person, SB-P1-11). The engine keeps which login last reported what each screen
  shows and each command's outcome (`screens.shown_by`, `screen_commands.reported_by`), and:
  - reads every dashboard a command names as its sender (`DashboardStore.Get`), so one it can't read is refused exactly
    as an unknown one (404, "Unknown dashboard."), as a star it can't read already is;
  - lets a command for a screen whose login doesn't read all its sender reads (another person's session, or the
    household view's screen for a person's client) carry only what that login reads: its star, focus star and
    dashboard are refused otherwise (404, "That screen can't show that: it reads another scope than yours."), and a
    `search` sent from a viewer session goes only to that person's own screens (400);
  - sends `undo`, which names nothing but has the screen save its earlier arrangement back through its own login, only
    from a sender that reads all the screen's login reads (404, "That screen's last change is in another scope than
    yours, so it can't be undone from here."), so no one undoes a change to a dashboard they can't read;
  - tells `list_screens` and `app_screens list` of each screen's `showing` only the star, dashboard and Home dashboard
    the reader reads now (a record that has left its scopes since the screen reported it included) and a dashboard's
    `parts` with their dashboard, and the `query` only to a reader that reads all the screen's login reads (that
    person's own logins, or for the household view's screen every reader of Family);
  - answers a command's outcome to any other reader with `detail: {summary}` saying only that it is not passed on.

  With scopes off none of this is read and every answer is as above.

### 3.3 The wait

One in-memory singleton (the engine is one process) holds a wake signal per screen and per command. `send` wakes the
target screen's waiting `listen`; `done` wakes whoever waits for that command. A wait never holds a database connection
and always looks at the database again after waking or timing out. When the engine stops, every wait ends as if its
time ran out (a `listen` answers `command: null`), so a stop never waits on a held request. A restart drops waiters;
the screens simply listen again.

### 3.4 App tool `app_screens` (role `app`)

One tool, with `op` choosing the shape. Every answer is `200` JSON on success. Errors use the existing app error shape.

| `op` | Arguments | Answer |
|---|---|---|
| `listen` | `screen`, `name`, `hold` (0-25 s, default 25), optional `showing`, optional `settings` (checked as in section 8) | Upserts the screen (name, numbered for a new screen and never stripped of that number as in section 8, `seen_at`, and `showing`/`settings` when given), expires overdue commands, and claims this screen's oldest pending command (`result='delivered'`, `delivered_at` set). With none, waits up to `hold` seconds for one, then looks once more, updating only `seen_at` (a rename made meanwhile stays). `{command: Command \| null, screen: {id, name, settings}}`, the name as stored. An empty wait is a normal `200` with `command: null` |
| `done` | `screen`, `command` (uuid), `result` (`shown` or `failed`), optional `detail`, optional `showing` | Records the outcome of a delivered command of this screen, and `showing`. `{ok: true}` |
| `send` | `screen` (the sender's own id), `to`, `action`, and the action's arguments as one object `args` (or beside the others, never both; not for `move_tile`, whose own `to` would be taken for the target) | Checks as in 3.2, stores the command with sender `{kind:"screen", screen, name}`, wakes `to`, then waits up to 8 s for its outcome. `{command: Command}` |
| `list` | `screen` | Screens seen in the last 24 hours, most recent first: `{screens: [{id, name, open, seenAt, showing, self}]}` |
| `rename` | `screen`, `name` | `{screen: {id, name, settings}}` |

`Command` is `{id, action, args, sender, sentAt, deliveredAt, doneAt, result, detail, ms}`, null fields included.
`listen`, `done`, `send` and `rename` act as `screen`, which must be the calling login's (3.2); `list` only marks it
`self`.
Add `contracts/mcp/app_screens.output.schema.json`, a fixture in `contracts/fixtures/`, and the tool to the engine's
`Known`/`Tools`/`Allowed`, the schema test list and `scripts/contracts.test.mjs`.

### 3.5 Harness tools

- `list_screens` (read-only): `{screens: [{id, name, open, seenAt, showing, home}]}` for screens seen in the last 24
  hours, open ones first, `home` as in section 8. Lets an AI client say what each screen shows.
- `control_screen`: `action` (enum of sections 2 and 8) plus `screen` (optional: an id or a name, in any case; an exact
  id first, then an id in another case when only one matches), `star`, `dashboard`, `layout`, `tile`, `to`, `corner`,
  `query` as the action needs. Without `screen`, the target is the open screen a person used last (section 8, Q-147);
  with none open the answer says so; a name matching two open screens is refused, listing them. Sender
  `{kind:"assistant"}`. Waits up to 8 s for the outcome and answers `{screen: {id, name}, action, result, detail, ms}`,
  where `result` is `shown`, `failed`, or `waiting` (sent, not confirmed yet).

Both need `ToolText` templates; descriptions name no product or host (the existing tool-list test checks this). Update
the harness tool contract array in the tests and the tool counts in the docs.

## 4. App server and hosting

- `POST /api/screens` (`server/screens.ts`, registered in `routes.ts`, with `api/screens.ts` for Vercel exporting POST
  and OPTIONS). Body `{op, ...}` with an exact key allowlist per op, mirroring 3.4. `requestGuard` applies. In demo mode
  (no engine) it answers `200 {available: false}` and the browser keeps screens itself (section 7). So does an install
  whose engine does not list `app_screens` (one older than the app), and then there are no screens.
- The facade passes on `showing`, `settings` and `detail` with only their own fields (sections 5 and 6): titles and
  plain words cut to 200 characters, the search to 100, at most 10 titles, and `showing.activeAgo` as `activeAt` by
  its own clock (section 8). A `send` reaches the engine with the action's arguments as `args`, whichever way the
  browser sent them.
- Engine call limits: `app_screens` gets its own `limits()` entry, 35 s per try and in total, and is never retried.
- Timeout chain, each longer than the one before: engine hold 25 s < app server 35 s < browser `read()` 40 s < Vercel
  `maxDuration` 60 s (`vercel.json`: `"functions": {"api/screens.ts": {"maxDuration": 60, "supportsCancellation": true}}`).
- While viewer sessions are on (`app.viewers`), a `listen` the engine refuses as another app login's screen (403,
  3.2) answers `200 {taken: true}`, never a 403 (which would read as lost access), and the browser takes a new id
  (section 6); `done`, `send` and `rename` fail as before. While they are off no login is refused, and a 403 is the
  failure (502) it always was.
- An abandoned request must end its engine call: the browser's disconnect reaches `request.signal` in `server/node.ts`
  (`toRequest`) and `server/devApi.ts`, and on Vercel only because `supportsCancellation` is set.

## 5. What a screen reports (`showing`)

`{view, star?, dashboard?, query?, layout, tiles, narrow, home?, activeAt?}` (`home` and `activeAt` in section 8; the
browser sends `activeAgo` in place of `activeAt`), at
most 4000 characters as the database stores it (its text form spaces the JSON out a little, so keep well below), titles
cut to 200 characters:
- `view`: `home`, `star`, `dashboard`, `search`, `full_screen` (section 8) or `other`.
- `star` / `dashboard`: `{id, title}` of what is open. At Dashboards with dashboards open, `view` is `dashboard` and
  `dashboard` the one in the pane last used ("Dashboards side by side", below). A phone says the one open place in sight
  and nothing of the others ("One place per thing on a phone", below): a dashboard as above, the sky as the explorer
  (its star or its search), Memories as `other`.
- `query`: the active search.
- `layout`: `corners`, `hero` or `band`; `tiles`: the place of each tile (`{main: "recovery", recovery: "main", ...}`);
  `narrow`: true when the screen is too narrow to show layouts.

`settings` (sent on the first `listen` and after a change) is `{layout, tiles, home}` (section 8). The browser keeps
its own copy in `localStorage` so the app still opens offline. A browser that kept its screen id but lost its layout
and tiles takes the engine's copy, unless someone changed them there first; the next listen, which may leave before the
app has drawn them, never sends back the ones they replaced. Clearing a browser clears its id too, so it starts as a new
screen with the default settings.

## 6. The app

- **Identity.** `localStorage["rhythm-of-life.screen"] = {id, name, chosen}` (`chosen` from piece 2, section 8). The id
  is 16 random bytes in base64url. The default name comes from the device ("iPhone", "iPad", "Android phone", "Android
  tablet", "Mac", "Windows PC", "Linux PC", "Chromebook", else "Browser"), and from piece 2 the browser too. The
  Details panel, next to the layout picker, gets a "This screen's name" field that renames it. With an engine, the
  browser's other tabs follow a rename (the `storage` event, and a look at the identity whenever the page is shown),
  so their listens carry the new name.
  A listen answered `{taken: true}` (3.2: this browser's login changed) has the app take a new id, keeping a name a
  person chose (a default name starts again from the device's, which the engine numbers anew), and listen at once as
  that new screen, its first listen carrying this browser's settings; the Undo stack starts empty, since what it held
  was done as the other login's screen. The browser's other tabs, refused in turn, take the id the first one stored. An
  id taken this way and refused again before any listen with it was answered is not replaced (the listen backs off as
  after any failure), so a refusal for another reason never takes one id after another.
- **Listening.** A hook keeps one `listen` waiting while the app has a session, the page is visible and the browser is
  online, and stops on hidden, `pagehide`, offline and `observatory-access-lost`, as `useMapRebuild` and
  `useDashboards` do. It backs off after errors (1, 2, 5, 10, then 30 s). It sends `showing` with each `listen`, and
  for a touch a short one beside it (section 8). Commands are applied and reported one at a time, whichever listen
  claimed them.
- **Applying.** A runner applies each command through App's own functions (`selectNode`, `openDashboard`, `close`,
  `setLayout`, the corner-card setter, and new ones for tiles and search), reached through refs so it always calls the
  current version. The explorer gets a request prop (with a nonce) so a command can open a star, a dashboard or a search
  while it is already open; opening a star clears any search so the star panel shows. A search asked for without words
  (the app's own, never a command's) puts the focus in the search field, ready to type. A star or dashboard missing from
  the screen's map (the bounded overview read every 15 minutes, plus what it has reached since; the engine checks its
  whole map) is fetched before the screen reports `failed`: a star comes with its neighbours, a dashboard by reading the
  dashboards again. What a command opened stays on the map until Home, and a refresh fetches it again; Undo fetches what
  it goes back to the same way. `corner_card` reports `failed`, changing nothing, while the dashboard is not among the
  screen's saved dashboards. Then it reports `done` with `result`, `detail` (`{summary}` in
  plain words, and for `search` `{matches, titles}`) and `showing`.
- **The note.** A small non-modal note, outside the `inert` main content so it stays clickable, reads
  "From your assistant: Opened Training plan" (or "From the screen “Kitchen iPad”: …", so a screen can never read as
  the assistant) with an Undo button, and fades after 10 s.
- **Undo.** Before each command the runner saves what it is about to change (view, star, dashboard, search, layout,
  tiles, the corner's previous card) on a stack of at most 20, in memory. On a viewer session's screen with
  `memory.scopes` on, a corner that showed the household's (none of the session's own, the cards' `own`) is saved as
  no choice of its own, and Undo drops the session's choice with the nil uuid, so the corner follows the household's
  again (second-brain's migration 032, SB-P1-20). `undo` (or the note's button) restores the
  last one. With nothing to undo it reports `failed`, `detail.summary` "Nothing to undo".
- **Tiles.** A per-screen tile map in `localStorage` (`rhythm-of-life.tiles`) gives each tile its place; each tile's
  `grid-area` follows the map (place `changed` is grid area `context`). The default map changes nothing on screen.
- **Work items on the sky.** With the engine's `memory.work` on, a memory that is a work item is a star drawn as a
  small box (a dot in it while the work is open, a tick once done, a bar when cancelled; finished work is quieter), named
  as a work item to a screen reader. Settings has "Work items on the sky", on by default and kept per screen in
  `localStorage` (`rhythm-of-life.work-items`), followed by the browser's other tabs (`watchSettings`); it is offered
  only while the map has a work item, or while they are hidden on that screen. Like the automatic links it is display
  only and never reaches the engine: off, no sky of that screen (Home's, a dashboard's map part, the explorer's) draws a
  work item's star or a link to one (`graphView.ts` `withoutWork`), so a hidden star takes no room either; the chosen
  star and pinned ones are still drawn, the explorer's lists and a star's panel still read them, and the Memories view
  lists every one. Nothing is deleted or changed.
- **Search beyond the sky.** The explorer's search lights the matching stars the sky holds at once, as it always did
  (the bounded overview, plus what the screen reached since). A moment after the words stop changing (0.3 s, 1–200
  characters) it also asks the engine's own search (`app_graph` `search`, every star the reader is served,
  the title itself first) and lists, under "Not on the sky now", the matches the sky doesn't hold, each with where the
  engine's overview ranks it when it says ("ranked 412 of 699"; `place`, docs/dev/sky-selection.md P4), and every saved
  dashboard whose title or description matches that the sky shows nowhere (only while the sky has no stars yet, since
  every dashboard joins a sky with stars), under the search's own source and type filters, a page at a time ("Look for
  more"). Nothing is drawn until one is opened:
  a star then comes onto the sky with its neighbours if the engine still serves it, a dashboard opens in
  the reader beside its star, and either stays on the map until Home, as a command's does; the sky's own switches
  ("Work items on the sky", "Automatic links on the sky") stay as they were. The engine applies its read rules to
  each search as to every map read (held, trashed, retracted and unshared memories are no one's match). A search it
  couldn't answer says so, and the stars on the sky that match still show. The search includes native memories,
  work items, projects and authorized saved documents outside the latest refresh. It also searches readable dashboards
  older than the 100 in the recent list. Selecting an older dashboard opens its current page and feeds by ID.
  Pinning and screen placement need a mapped star. A `search` command still reports the
  matches on the screen's map.
- **Lines on the sky.** Settings has "Automatic links on the sky" (first "Similar links on the sky"), on by
  default and kept per screen in `localStorage` (`rhythm-of-life.similar-links`, the first name's key, so an "off" chosen
  then holds); the browser's other tabs follow it (`watchSettings`). Unlike the layout and tiles it is display only and
  never reaches the engine. Off, a sky draws no dashed line: similar, topic, plugin and Second Brain links and every other
  link nobody confirmed (`graphView.ts` `dashedLink`, the one rule for dashing and hiding). A calm sky (Home's, a
  dashboard's map part and the explorer's Focus) also draws no folder or project line at rest, and draws every line
  thinner and fainter; the chosen star's own lines, and on a mouse or pen a hovered star's, are lit and the rest dim,
  easing over 0.3 s (at once with reduced motion). The chosen star always draws all its own links, so a chosen folder or
  project draws its members' lines. Trace and Discover keep every folder and project line and their earlier look, and
  Discover draws every suggestion whatever the switch says. A star's panel lists every link, and the layout reads every
  link, so turning the switch, choosing a star or hovering over one moves no star.
- **Show on…** In a star's panel (`item-actions`; behind More in an upright phone's sheet,
  [design-system.md](design-system.md#the-sky-on-a-phone)), a "Show on…" button lists the other open screens inline, in
  the panel (no popup). Choosing one sends `open_star` (`open_dashboard` for a dashboard star) and says inline "Shown on Kitchen
  iPad", "Sent to Kitchen iPad, not confirmed yet" or why it failed: the facade maps the engine's known refusals (a
  closed screen, a full queue, a star off the map, an unknown dashboard or sender) to the app's words, and anything else
  to the general reason. With no other screen open it says so.

## 7. Demo mode

Without an engine the browser plays the engine's part: screens in the same browser find each other over a
`BroadcastChannel`, with the same commands, checks, expiry, note and Undo, and nothing stored. Each tab is its own demo
screen: its id is the browser's id plus a per-tab suffix kept in `sessionStorage`, so two tabs can command each other.
Where `BroadcastChannel` is missing (tests), screens are simply off. The demo never calls `/api/screens`.

With an engine, the tabs of one browser share its screen (one id in `localStorage`). One visible tab listens at a time,
holding a Web Lock named after the screen, and the others stand by, so a command and its Undo reach the same tab. Without
Web Locks each visible tab listens and the first to claim a command gets it. Undo is per tab.

## 8. Piece 2: full screen and Home

Piece 2 adds two commands, a per-screen Home choice, and two fixes found in piece 1's end-to-end test. Everything else
above stays as it is, except where this section says otherwise.

| `action` | Arguments | What the screen does | Lasts |
|---|---|---|---|
| `full_screen` | `dashboard` (uuid), optional | Shows a dashboard filling the whole display: no sky, tiles or panels, only the dashboard's page (its sealed frame unchanged) and an exit icon beside freshness; Escape also exits. Without `dashboard`, the dashboard open on that screen; with none open it reports `failed`, "No dashboard is open" | until `home`, the next command, or someone exits |
| `set_home` | `dashboard` (uuid), or absent/null | Makes that dashboard this screen's Home: whenever the screen goes Home (the `home` command, the idle return, the close button) it shows that dashboard full screen. Absent or null restores the default Home (the sky and tiles) | kept on this screen until restored |

- **Settings** become `{layout, tiles, home}`, where `home` is `null` (the default Home) or `{dashboard}`; kept like layout
  and tiles (in `localStorage` as `rhythm-of-life.home`, and on the engine). `app_screens listen` checks them: each
  member optional (a new screen keeps nothing yet, one older than piece 2 keeps no home), `layout` one of the three,
  `tiles` each tile in exactly one place, `home` null or `{dashboard: uuid}`, and nothing else. The dashboard is not
  checked to exist: a Home deleted since must fall back, not break the screen's listen. The facade still takes `{layout,
  tiles}` from an older cached bundle.
- **What a screen shows.** `showing` adds `view: "full_screen"` with `dashboard` the one shown, and `home: {dashboard:
  {id, title}, missing?: true} | null`, the title from the saved dashboards (or the dashboard's star on the sky until
  they are read). A Home dashboard that has been deleted (the engine's whole list was read without it) falls back to the
  default Home and reports `missing: true`, title `""`; one not read yet is shown and says itself if it can't be. Only a
  list the engine answered, shorter than the 100 dashboards it lists at most (the most recently changed), tells:
  `/api/dashboards` answers a failed or unreadable read as 502, never as an empty list, and a failed read, or one of
  100, leaves the Home shown. `list_screens` adds each screen's `home` from this, `missing` included, or null when it
  reports none.
- **Engine.** Both actions join the checked list, `control_screen`'s enum and `app_screens send`. A named dashboard must
  exist. `full_screen` without `dashboard` is stored as `{}`; null is refused, as for `open_dashboard`. `set_home`
  without one, or with null, is stored as `{dashboard: null}`, as `corner_card` clears.
- **App.** The dashboard reader and panel have a Full screen icon beside a gear labeled Dashboard settings.
  The gear offers Set as Home here (or shows the current Home) and, in the panel, Open in the explorer. The Details panel,
  next to the layout picker, always says what this screen's Home is and offers "Restore default Home". Undo covers both
  commands. The full-screen view follows the app's phone and desktop rules, and keeps its data fresh as the dashboard
  does today. A screen takes `full_screen` and `set_home` only for its saved dashboards (read again once, as for
  `corner_card`), and reports `failed` otherwise.
- **Dashboard settings** (`DashboardActions.tsx`, `DashboardEdits.tsx`, `dashboardEditScope.ts`). On a writable dashboard,
  the gear opens the **Allow edits** switch, its scope summary and the folded **View permissions** list. The gear marks
  enabled edits with a mint dot and an accessible label. The anchored menu scrolls for long permission lists.
  An attempted write while edits are off opens the settings. Desktop full screen keeps its viewing-only controls.
  The Android dashboard reader places the gear beside freshness and uses the launcher's Back and Home.
- **Full screen** sits over whatever is open (on a dashboard open in a pane of Dashboards, the whole view of open
  dashboards fills the screen itself: "Dashboards side by side"; on a phone it is always one of the open dashboards
  filling the screen, the Home dashboard's too, with the bar under it: "One place per thing on a phone"). Exiting (its button, Escape, Back; for the Home dashboard's, not Back)
  returns to what is under it: the Home dashboard when it replaced that, else the view or the sky beneath. Undo brings
  back both. `open_star`, `open_dashboard`, `search` and `home` replace
  it; `layout`, `move_tile` and a `corner_card` that changed the card end it so the change shows; `set_home` leaves a
  full screen of another dashboard alone. Full-screen dashboards and corner cards show when their data was last
  read, when measurement feeds were recorded (or their source day), and any failed refresh, saying whether the
  last data read is still shown; the reader's status line names each feed's recorded time. Native health
  tiles show the observation alongside the value at narrow widths too. Settings opens Changed
  lately on phones, including the stale-source warning. The web exit icon shares the freshness row and stays directly available.
  The first tap or scroll reaches the dashboard after idle. The browser's Fullscreen API is not used: a command has no user gesture to start it. A
  full screen that can't open (its code didn't load, or it broke while drawing) gives way to what is under it by
  itself, with no alert to dismiss, and is not tried again by itself until the app reloads: going Home skips a Home
  dashboard that couldn't open, as it does a deleted one, and the Details panel says so. A command or a tap may still
  ask for it again.
- **Home.** The app opens at its Home dashboard. Going Home (the `home` command, the idle return, closing a view, Escape
  from a view, the brand link, Back from a view) shows it full screen. Exiting it shows the sky, which drifts back to it
  after the usual 2 idle minutes (Q-155); Escape on the plain sky does nothing. Chosen while the screen is at Home, a
  new Home shows at once. With an engine, a layout, tiles or Home chosen in one tab of a browser shows in its other tabs
  too, and whichever tab listens sends it on; only a new Home changes what such a tab shows (at Home), a layout or tiles
  change alone leaves it as it is.
- **History.** The app keeps a history entry for an open view and one for a full screen over the sky or a view, so Back
  steps back through them as above instead of leaving the app, and what closes otherwise takes its own entry off again.
  The Home dashboard's full screen is Home itself and keeps none: there, as on the sky, Back leaves the app. A phone's
  open places share one entry over Home, however many are open and however often a person moves between them.
- **Distinct default names.** A default name names the browser too ("Windows PC · Chrome", "iPhone · Safari"; the
  device alone when the browser can't be told). When a screen first registers (an id the engine has no row for) with a
  name another screen seen in the last 30 days already has, compared trimmed and in any case, the engine adds the lowest
  free " 2", " 3"..., cutting the name to fit 60 characters. A known screen's listen stores the name it sends, except
  that it never replaces a stored numbered name ("Windows PC · Chrome 2") with its bare one ("Windows PC · Chrome",
  compared and cut as for numbering): a listen may leave before its browser took the number. `rename` still sets any
  name, the bare one included. The listen answer carries the stored name and a browser still on its default name (or
  on one the engine numbered) adopts it at once: the next listen and a touch's carry it, though the app has not drawn
  it yet, and a render still showing the old name does not put it back. (Sending the old name back made the stored name
  flip between the two on every listen until a reload.) The identity's `chosen` says whether a person chose the name
  (in Details), and a name a person chose is never changed by an answer: its listens keep sending it, and a tab that
  missed another tab's rename (the `storage` event; a page kept in the back-forward cache hears none) takes it from
  the browser's identity when it is shown again, or from the next answer at the latest. Since a listen never strips a
  number, while the engine keeps another name than the chosen one (a rename that never reached it, a listen that left
  before the rename and arrived after it, or a number the engine gave a screen it no longer knew), the listening tab
  sends the chosen name again as a `rename`, at most once a minute, until an answer carries it. An identity from piece
  1 whose name is its device's old default takes the new default (an update, so it is not numbered, and two such
  screens can share a name); any other piece 1 name counts as chosen. The demo never numbers.
- **Default target (Q-147).** `showing` adds `activeAt`: when a person last touched that screen (pointer, key or touch;
  not commands), an ISO 8601 time; it is not kept across reloads, so a screen nobody touched since it opened reports
  none. One clock sets it: the browser sends `activeAgo`, the whole milliseconds since that touch when it sends what it
  shows (any `activeAt` of its own is left out), and the facade passes it on as `activeAt` by its own clock (the demo
  by the browser's, as it plays the facade's part). A touch while a listen waits goes to the engine in a short listen
  beside it (`hold` 0), at most every 10 seconds, so it reaches the engine within 10 seconds; the waiting listen is
  never cut short, since the engine may already have given it a command on its way to the screen, and a command the
  short one claims is applied in turn like any other. Without `screen`, `control_screen` targets, among the open
  screens that still listen (a listen of it under way in the engine, or one answered in the last 10 seconds; any open
  screen when none does), the one with the latest `activeAt` (one without an offset is read as UTC, one later than the
  screen's `seenAt` counts as `seenAt`, anything else as none), then the one seen most recently. A screen whose app
  was hidden or closed ends its listen, so it stops counting at once, though it stays open for a minute. The tool text
  still says to name the screen when several are open.

## 9. Not in pieces 1, 2 and 3

A voice agent, TVs, a private mode for shared rooms (later). Next to piece 3 but not in it: adding or removing a
dashboard's parts by command or by hand (an AI client does that with `save_dashboard`, 10.7); a page that drives native
parts, the layout or a screen (the frame's bridge stays exactly as it is); tags in a map focus (the map has none yet,
10.4); a Home grid on narrow screens and phones (they keep today's fixed Home, 10.5); arranging by hand on a folded
screen (commands still apply there, 10.6.3); layout history beyond Undo and restoring a version; a dashboard arranged
differently for each person or screen.

## 10. Piece 3: composable layouts

Piece 3 makes Home and every dashboard a **grid of parts**. A dashboard's page, the one an AI client writes, becomes one
part, still in its sealed frame. The app's own working pieces (the map, the health tiles, the daily insights) become
**native parts** that the app draws around the page, never inside it. Parts move and resize in place, by command or by
hand, without writing a new page or a new version. Everything in sections 1-8 stays as it is, except where this section
says otherwise.

### 10.1 Words

| Word | Meaning |
|---|---|
| part | one rectangle of a grid showing one thing: the page, the map, a tile, another dashboard's card |
| native part | a part the app draws itself from its own data: every kind except `page` and `card` |
| layout | a dashboard's grid, `{parts: [Part, ...]}` (10.2, 10.3), kept with a version. Not Home's `layout` setting, which names a preset (section 2) |
| Home grid | one screen's arrangement of Home's five parts, `{parts: [{id, x, y, w, h}, ...]}` (10.5) |
| cell | one twelfth of the grid's width by one twelfth of its height |
| focus | what a map part narrows its sky to (10.4) |
| layout revision | a change to the newest version's layout made in place, without a new version (10.7); revision 0 is the layout the version was saved with |
| band | the parts beside a part that trade sides with it as one when it moves (10.6.1) |
| fold | how a dashboard's grid is drawn when its box is too small to draw it as saved (10.2). Home never folds |

### 10.2 The grid

- The grid is **12 columns by 12 rows of cells** filling the box it is drawn in: the reader's page area, a full screen,
  or Home's area under the app bar. A part is placed and sized in whole cells: `x` and `y` (0-11) are its top left
  cell, `w` and `h` (1-12) its width and height, with `x + w <= 12` and `y + h <= 12`. The app's gap sits between every
  two tracks (CSS grid `gap`: Home's gaps at Home, the reader's spacing in a dashboard's hosts), so a part `w` columns
  wide spans `w` columns and the `w - 1` gaps between them. There are no borders or card frames between parts.
- Every layout keeps these rules, checked by the engine and the app alike (a Home grid keeps them with Home's own parts
  and smallest sizes, 10.5):
  - 1-12 parts, each with a unique `id`: a lowercase letter, then up to 31 lowercase letters, digits or underscores
    (`^[a-z][a-z0-9_]{0,31}$`).
  - No two parts overlap. Cells that no part covers are allowed: they show the surface behind, and nothing is drawn
    there.
  - Each part is at least its kind's smallest size (10.3).
  - A dashboard's layout has exactly one `page` part (a version always has its page, as today), at most 2 `map` parts,
    at most 4 `card` parts, and at most one part of each other kind.
  - A layout is at most 8,000 characters as the database stores it.
- **Reading order** is by `y`, then `x`, then `id`: the top row first, left to right. Folds, the arranging announcements
  and `showing.parts` follow it; keyboards and screen readers follow it as 10.9 says.
- **Folding** applies to dashboards only. The app measures the box, not the window. A layout whose only part is a page
  covering the grid never folds: it draws as today.
  - **As saved** while every part gets at least its kind's smallest size in pixels (10.3).
  - **Two columns** when that fails and the box is at least 560 px wide. Parts flow in reading order. A part 7 or more
    columns wide spans both columns; the others take one. Each part takes its kind's folded height (10.3); a row is as
    tall as its taller part, and the shorter one fills its cell with its content centred.
  - **One column** when that fails and the box is narrower than 560 px (phones). Parts stack full width in reading
    order, each at its folded height. A narrow box where every part still gets its smallest size draws as saved.
  - In a fold, the grid host is the scroll container; its own host (the reader, the dashboard panel, full screen)
    stays unscrolled as today. A map part never takes a vertical swipe from it (10.9), and a page's frame never covers
    more than 70% of the box, so there is always room to scroll past it.
  - A fold is drawn, never stored. The layout stays as saved, and each screen folds it to fit its own box. Nothing is
    arranged by hand on a fold (10.9).
- Parts are placed only with CSS (`grid-column`, `grid-row`). Each part's element is keyed by its id and mounted once,
  in reading order as the grid first draws, and moving, resizing or folding never moves it in the DOM, so nothing is
  mounted again: a page's frame never loads twice (its one-load rule stays), and a map never settles again because a
  neighbour moved.

### 10.3 Parts

A part is `{id, kind, x, y, w, h}`, plus `focus` for a `map` (optional) or `dashboard` for a `card` (required), and
nothing else.

| `kind` | What it shows | Arguments | Smallest, in cells | Smallest, in px (about) | Folded height |
|---|---|---|---|---|---|
| `page` | the dashboard's own page in its sealed frame, in mode `full`, as the reader shows it today | none | 3 × 3 | 280 × 180 | 70% of the box's height, so at least 30% stays free to scroll past it |
| `map` | the real sky, with the stars, links, drift, labels and pins Home's sky shows, narrowed only by its own focus | `focus` (10.4), optional | 4 × 4 | 280 × 220 | half the box's height, at least 220 px; drawn settled, and a vertical swipe on it scrolls the column (10.9) |
| `glucose` | Home's glucose tile: the latest reading, the three-hour line, time in range | none | 2 × 2 | 200 × 110 | as in Home's phone layout |
| `recovery` | Home's recovery tile | none | 2 × 2 | 180 × 110 | as in Home's phone layout |
| `training` | Home's training tile | none | 2 × 2 | 180 × 110 | as in Home's phone layout |
| `changed` | Home's changed-lately corner, with the current insight when there is one | none | 2 × 2 | 200 × 110 | its content's |
| `insights` | the daily insights: the current insight, the earlier ones and the last run | none | 3 × 2 | 260 × 140 | its content's |
| `card` | another saved dashboard's card in its own sealed frame (mode `card`), as a corner shows it: shape `tall` when the cell is more than one and a half times as tall as it is wide, else `compact` | `dashboard`: a dashboard's id, never this dashboard's | 2 × 2 | 200 × 140 | a compact card's |

The app owns and tunes the pixel sizes and pins them in its tests; they decide only when a dashboard folds. The engine
checks the cell sizes. Home has its own smallest sizes and never folds (10.5).

- Native parts read the app's own data the way Home does (the glucose, Garmin summary, insights and map reads). The
  only new engine read is a focused map (10.4). Each native part uses the same component as Home's tile, laid out by
  its cell's size (container queries) rather than by the window or the Home layout.
- Activating a native part does what the same tile does at Home: a tile opens its panel, which grows from that part; a
  card opens its dashboard; a star on a map opens that star the way a command opens one (section 6): a star beyond the
  screen's map is fetched onto it first, with its neighbours, so every star a part shows opens.
- **When the data isn't there**, a part keeps its place and says so quietly, in the app's own words. Nothing reflows:

| Part | Shows |
|---|---|
| `glucose`, when no glucose source has data | the hint Home's main corner shows today |
| `recovery` or `training`, when no training source is on | its label and "Appears once a training source is connected" |
| `changed` or `insights`, with nothing yet | its label and "Nothing yet", with the last run when there was one |
| `map`, when its focus matches nothing | an empty sky and "Nothing on the map matches this focus", naming the focus |
| `map`, while the map can't be read | an empty sky and the line Home's sky shows ("Knowledge graph unavailable") |
| `card` of a dashboard deleted since, or one this viewer can't read (10.11) | "Dashboard unavailable", with no title and no opening arrow: the dashboard list doesn't tell the two apart, so neither names anything |
| `page` | its states as today, its fallback included: when the newest version's page fails to draw, the whole dashboard falls back to the version before it, that version's layout included, and says so; nothing is arranged until the newest version draws |
| a part of a kind this app doesn't know (a later piece's) | nothing: its cell stays empty, and the app doesn't arrange that dashboard (10.9) |
| any part, while access is lost | nothing, as Home shows nothing |
| any part, in demo mode | the demo's data, labelled DEMO as everywhere |

### 10.4 Map focus

`focus` narrows a map part's sky. Absent or null, the part shows everything the main map shows. Otherwise it is an
object with at least one member. A star is shown when it meets every member given, and for a list, any one of its
values:

| Member | Takes | A star is shown when |
|---|---|---|
| `query` | 1-100 characters once trimmed, no control characters | its title, its overview or one of its groups' labels contains the text, in any case |
| `near` | `{star, depth}`: a graphId, and `depth` 1 or 2 (default 1, stored written out) | it is that star, or within `depth` links of it in either direction, following only the links the sky draws (every verification but `disputed`) |
| `types` | 1-7 of `theme`, `project`, `note`, `record`, `document`, `memory`, `decision` | its `type` is one of them |
| `providers` | 1-20 sources (`^[a-z][a-z0-9-]{0,40}$`: `garmin`, `drive`, `notes`...) | its source (below) is one of them |
| `groups` | 1-20 group ids, 1-300 characters each | one of its `groups` has that id exactly: a project, a notes folder, or a source facet (`<catalog provider>:<subject>:<provider>`) |
| `owners` | 1-10 subjects (`^[a-z][a-z0-9-]{0,31}$`) | its owner is one of them |
| `links` | 1-4 of `verified`, `suggested`, `inferred`, `unverified` | (this one picks links, not stars) a link between two shown stars is drawn when its verification is one of them; without it, every link the sky draws is. A disputed link is never drawn on a map part, as on the sky |

- A star's **source** is the provider its records came from, worked out the same way by the engine (`DashboardMap`)
  and the app (`mapFocus.ts`, as `starSource` does today). Both pin each row of this table in their tests:

| Star | Its source |
|---|---|
| a data star: the catalog's provider, account `data:<provider>` | the provider after `data:`, such as `garmin` |
| a record saved in Rhythm: the catalog's provider, type `document`, not a data star | its account, such as `drive` |
| any other star | its own provider (`provenance.sourceId`), such as `drive`, `notes` or `second-brain` |

- A focus is at most 1,500 characters as the database stores it (as a layout, 10.2: a space after each colon and
  comma). Values are stored as given, trimmed, and lists without repeats; a list's bounds count its values as given,
  repeats included, and a `query` has no control character even before it is trimmed. `near.star` and each group id
  have none once trimmed, and every length counts characters. The engine (`MapFocus`) and the app (`parts.ts`) check
  it alike.
- "Only training stars on this map" becomes whichever member says it best: `{query: "training"}`, `{near: {star:
  <the training plan's graphId>}}`, or `{providers: ["garmin"]}` for every star whose readings come from that source.
  The map has **no tags** today; when stars carry tags, `focus` gains a `tags` member that works the same way, as an
  additive change.
- **Only what the map shows.** The focused read starts from the reader's own view of the map
  (`RelationshipHost.Readable(principal)`). Before it matches, walks, ranks, counts or picks links, it keeps only the
  stars whose provider the map shows (`AdapterRegistry.Shows`, as `Known`, the explorer and `app_graph` do) and the
  links between two kept stars that aren't disputed. It walks `near` itself over those links (the explorer's `Explore`
  stops at 60 stars) and projects with `GraphProjection.Create` and the same `shows`. `owners` and `providers` only
  narrow what is drawn; they never widen what a reader may see, and once the map is filtered per reader, a map part
  shows only what that reader may see.
- **Where a focus is applied.** A map part with no focus draws the app's own sky data (what Home's sky draws: the map,
  the pins and the dashboard stars) and needs no new read. A focused part asks the engine (10.7, the `map` read). The
  engine filters the whole readable map, not the app's bounded overview, so nothing that matches is dropped. It
  answers in `app_graph`'s page shape (`nodes`, `edges`, `nextCursor`, `completeness`, `issues`), ranked as the
  overview ranks stars (memories and what they cite first, then documents, then themes, then the rest; within each,
  most linked, then newest, then by graphId), `graph.nodeLimit` stars per page with an `o:N` cursor, plus `matched`,
  the count of every match. The part draws the first page as Home's sky draws its overview, adds the dashboard stars
  linked to a shown star, and says when a source couldn't be read: an issue a source gave. The engine's own note on
  what it read (every map read it answers has one, under its catalog provider: a scheduled-refresh snapshot, and how
  much of it is shown) is no failure, and the part says nothing of it. Its caption names the
  focus in the words `showing.parts` uses (10.8) and the count: "near Training plan · 42 stars", or "near Training
  plan · 300 of 1,240 stars" when there are more pages.
- **Explore.** The caption's "Explore" adds the stars of the part's page to the screen's map (kept until Home, as a
  command's star is, section 6) and opens the explorer with them lit. A focus that is only a `query` opens the
  explorer's search for that text instead.
- **Dashboard only.** A focus lives in one dashboard's layout. It never changes the main sky, Home or another
  dashboard. Home's map takes no focus, and `focus_map` at Home is refused.
- A focused part is read again when its focus changes, when the main map is read again (every 15 minutes, and after
  Sync now or a rebuild) and when the app becomes visible.

### 10.5 Home as a layout

Home has five parts, with fixed ids: `map` (the main sky; it takes no focus) and the four corners `main`, `recovery`,
`training` and `changed`, each showing what it shows today: its tile, or the household's card for that corner. Every
Home grid has each of them exactly once. At Home the smallest sizes are `map` 4 × 4 and each corner 2 × 3 cells.

- **A screen without a grid looks and behaves exactly as today**, apart from the arranging grips (10.10). Its `layout`
  and `tiles` drive Home's CSS as sections 2, 5 and 8 say. A grid exists only after someone moves or resizes a Home
  part on that screen.
- **The first move or resize** turns what the screen shows into a grid, then applies the change:
  - On a screen drawing Home's layouts, the grid comes from what is drawn: each part's area in Home's CSS grid (not
    its content), measured, with every edge snapped to the nearest grid line (a gap counts half to each side). So Home
    looks the same after the first move, within a cell, at the size it was drawn.
  - When a part has no drawn area (an empty corner gives its room away today), when a snapped part ends up below its
    smallest size or the grid breaks a rule, and on a screen not drawing layouts, the grid comes from this table
    instead, each corner taking the rectangle of the place that `tiles` gives it in the current layout (places named
    as in section 2), as `x, y, w × h`:

| Layout | `map` | place `main` | place `recovery` | place `training` | place `changed` |
|---|---|---|---|---|---|
| `corners` | 2, 0, 8 × 12 | 0, 0, 2 × 8 | 10, 0, 2 × 8 | 0, 8, 2 × 4 | 10, 8, 2 × 4 |
| `hero` | 3, 0, 9 × 8 | 0, 0, 3 × 12 | 3, 8, 3 × 4 | 6, 8, 3 × 4 | 9, 8, 3 × 4 |
| `band` | 0, 0, 12 × 8 | 0, 8, 4 × 4 | 4, 8, 3 × 4 | 7, 8, 3 × 4 | 10, 8, 2 × 4 |

  - A change that only swaps two corners is applied as `move_tile`, and makes no grid.
  - **Back to the designed Home.** A change whose grid is the designed Home, the map in its own rectangle and each
    corner in one of the places' (as the grid the first change made has them; for a grid kept from before the app
    opened, as the table has them), keeps no grid: the corners take those places in `tiles` and the grid goes. So
    moves made back leave the screen exactly as it was, and a swap of two corners is one of these.
  - A grid is kept only when the change succeeds. A drop where the part started, Escape, a refused change or a
    `failed` report leaves the screen without a grid and saves nothing.
- **Never folds.** A Home grid shows only where layouts show today, at 1100 × 501 px or more, and there it is always
  drawn as saved: each tile lays itself out for its cell (container queries), down to its smallest cells. The pixel
  sizes of 10.3 play no part at Home. Narrower screens and phones keep today's fixed Home; a change made there is saved
  and reported with `detail.note`, as `layout` and `move_tile` are.
- **Kept** per screen, like `layout` and `tiles`: `settings.grid = {parts: [{id, x, y, w, h}, ...]}`, in `localStorage`
  as `rhythm-of-life.grid`, followed across a browser's tabs and sent with `listen` as in section 8. `app_screens
  listen` checks it by 10.2's rules, with the five ids exactly once and Home's smallest sizes. Absent means no grid;
  `grid` is never null (null is refused, and the app never sends it). It stays well inside the settings' 2,000
  characters. A listen stores the settings whole (section 5), so the engine's copy follows the browser's: when a listen
  answers settings without the grid the browser keeps (an older tab of the same browser listened since), the app sends
  its settings again with its next listen.
- **Looks follow the place.** Without a grid, a corner takes the look of the place it sits in, not its own: on the
  Tall column layout the main place's tall look (glucose large with its ring and GMI at the foot, another reading
  filling the column) and the row's for its other places, as for every place of the Rhythm band (glucose with the
  reading beside its line); on the Corners layout each place's alignment. With a grid each part lays itself out by
  its cell, and glucose in a tall, narrow cell reads as in the tall column.
- **Empty corners.** With a grid, a corner with neither its source nor a card keeps its cells and shows its quiet state
  (10.3). Without a grid, it gives its room away as today.
- **`layout`** puts that preset back exactly as today and **drops the grid** (Undo brings the grid back). Choosing the
  layout already shown drops it too, so choosing a layout is always the way back to the designed Home. Choosing one in
  Settings does the same: while there is a grid it shows the command's note ("Switched to the … layout")
  with Undo, and without one it is chosen exactly as today.
- **`move_tile`** works as before: it swaps `tiles`, and with a grid it also swaps the two corners' rectangles, sizes
  included (a grid that comes back to the designed Home goes, as above). It stays the way to swap two corners (10.6).
- On the Corners layout the corners beside the map are usually at their smallest, so the map can't grow there; the
  answer says so and names the layout with room (10.6.2).

### 10.6 Commands (piece 3)

| `action` | Arguments | What the screen does | Lasts |
|---|---|---|---|
| `move` | `part`, and exactly one of: `place` (`left`, `right`, `up`, `down`, `top_left`, `top_right`, `bottom_left`, `bottom_right`), `with` (another part's id), or `x` and `y` (0-11); optional `dashboard` | Moves that part (10.6.1) | saved with the layout (below) |
| `resize` | `part`, and either `size` (`bigger`, `smaller`, `wider`, `narrower`, `taller`, `shorter`) or `w` and `h` (1-12); optional `dashboard` | Resizes that part (10.6.2) | saved with the layout |
| `focus_map` | `focus` (10.4; absent or null shows everything again), optional `part` (a map part; it may be left out when the dashboard has exactly one) and optional `dashboard` | Changes that map part's focus | saved with the dashboard's layout |

`dashboard` is a dashboard's id, or null for the screen's default Home. Left out, the engine fills it in from what the
screen last reported (10.7).

- **Target.** A command changes what the screen shows: the dashboard open there (in the reader, the dashboard panel or
  full screen, a Home dashboard included), or else its Home when the screen is at the default Home. Anywhere else (a
  star, a search, the explorer) the screen reports `failed`, "Nothing here has parts; open a dashboard or go Home".
  `dashboard` is a guard: the screen must be showing that dashboard (null: its default Home), or it reports `failed`
  and changes nothing. A dashboard shown at an earlier version (through the version picker, or after its newest
  version failed to draw) reports `failed`, "This is an earlier version; open the newest to arrange it". Nothing is
  arranged until the newest version's page has drawn (10.3): a command that comes while it is still drawing waits up
  to 3 seconds for it, then reports `failed`, "This dashboard hasn't finished drawing yet; nothing was changed". A
  change to a dashboard shown full screen keeps it full screen. A Home change never meets a full screen, because a full
  screen is then what the screen shows.
- **How long.** On a dashboard, the change is saved for the household with the dashboard's newest version as a layout
  revision (10.7). The screen that made it shows it at once, in every view of that version it has drawn (the reader or
  the dashboard panel stays drawn under a full screen), and every other screen showing that dashboard within about 2
  minutes (at its next feed read). At Home, the change is kept on that screen, like `layout`.
- **No new version.** A move, a resize or a focus change never writes a page or a version. The version list and its
  notes, Allow edits, and the dashboard's place in the list (`updatedAt`) stay as they are. A later version keeps the
  arrangement unless it brings its own (10.7).
- **At Home**, `move_tile` stays the way to swap two corners, and makes no grid. A `move` that comes to the same swap
  is applied as one (10.5). `move` and `resize` are for sizes and for putting the map somewhere else.
- **Undo.** Before each change the runner saves what it is about to change on its stack (section 6): for a dashboard,
  its id, version and layout with its revision; at Home, the grid or its absence. Undo saves the earlier layout back as
  a new revision, provided nobody changed it since (otherwise `failed`, "The layout changed since; nothing undone"),
  or puts the Home grid back. An Undo whose answer was lost, or that couldn't be sent or taken right now, stays on the
  stack to be tried again; one the engine refuses for good goes, and says why ("The dashboard has a newer version
  since; nothing undone", or "Nothing undone: " and the engine's reason), so it never blocks what is beneath it. A
  person's own in-place changes (10.9) go on the same stack, with the same note.
- **Refusals.** A part that isn't among what the screen shows, or a part that isn't a map for `focus_map`, reports
  `failed` naming it. A change that would leave things as they are (already there, already at its smallest) reports
  `failed` saying why.
- A screen whose app is older than piece 3 reports `failed`, "This screen can't do that.", as it does for any action it
  doesn't know.

#### 10.6.1 How a part moves

Two parts **line up** when they share exactly the same rows (the same `y` and `h`) or exactly the same columns (the
same `x` and `w`), with no other part between them there.

A part's **band** on one side (`left`, `right`, `up` or `down`) starts at the nearest part on that side that shares rows
(for left and right) or columns (for up and down) with it. The band is the smallest range of columns (rows) holding
that part such that every part overlapping the range within the moving part's rows (columns) lies wholly inside the
range and wholly within those rows (columns). When a part there reaches outside the moving part's rows (columns), there
is no band. Two parts that line up are a band of one.

- **`left`, `right`, `up`, `down`**:
  - With a band on that side, the part and its band **trade sides**. Everything in the band keeps its size and its
    place inside the band, free cells included; the moving part keeps its size; free columns (rows) between them stay
    between them. With the map on the left (0, 0, 7 × 12) and the page and glucose stacked on its right (7, 0, 5 × 8
    and 7, 8, 5 × 4), "move the map right" puts the page and glucose at `x` 0 and the map at 5, 0, 7 × 12.
  - Without a band, the part **trades rectangles**, sizes included, with the nearest part on that side that shares the
    most rows (columns), then the topmost or leftmost, provided each fits its kind's smallest size in the other's
    rectangle. The summary says so ("Traded places and sizes with the map"). Otherwise `failed`, naming the part that
    doesn't fit.
  - With no part on that side sharing rows (columns), the part slides to that edge of the grid over free cells; if it
    is already at that edge, `failed`.
- **`with`**: when the two line up, they **trade order** along that line: each keeps its own size, and the gap between
  them stays. Otherwise they trade rectangles as above, and the summary says so. At Home two corners always trade
  places, rectangles and all, as `move_tile` does.
- **`top_left`, `top_right`, `bottom_left`, `bottom_right`**: the part covering that corner cell of the grid is the
  other part, as for `with`. With none, the part goes into that corner when the cells are free, and otherwise reports
  `failed`, "No room there". A part already covering that corner reports `failed`.
- **`x` and `y`**: the part moves there at its own size (pulled back inside the grid) when the cells are free or its
  own. Otherwise the part covering cell (`x`, `y`) is the other part, as for `with`; with none, `failed`.
- **A drag** drops onto free cells as `x` and `y`, onto a part in the moving part's band on that side as a move to that
  side, and onto any other part as `with`. At Home a corner dropped on another part goes `with` it when each fits the
  other's rectangle (two corners always do), even a part in its band, so dropping it back where it was puts both back;
  otherwise as above.

#### 10.6.2 How a part resizes

- A step is 2 cells. `wider` moves one side edge outward, `taller` one top or bottom edge, and `bigger` does both.
  `narrower`, `shorter` and `smaller` move the same edges back. The edge that moves is the one away from the grid
  edge the part touches: the right edge, or the left edge when the part touches the grid's right edge but not its left;
  the bottom edge, or the top edge when it touches the grid's bottom but not its top.
- **Growing** takes cells from the parts in the way. Each gives them up from the side facing the growing part and keeps
  at least its smallest size. When one of them can't give up a whole step, the part grows only as far as all of them
  can. When it can't grow at all, `failed`, naming what is in the way: "No room: the page is at its smallest there",
  or "The map already fills the grid". At Home the answer also names the layout with room: "The map fills the space
  between the tiles; the Rhythm band layout gives it the full width". `bigger` succeeds when either direction grows.
- **Shrinking** never goes below the kind's smallest size (`failed` at it). The freed cells go to the parts that line
  up with the part on that side, which grow into them; with none, they stay empty.
- `w` and `h`: the part takes that size from its top left corner (moved up or left to stay inside the grid), and the
  other parts give way as for growing; refused when they can't.

#### 10.6.3 On a folded screen

A dashboard folded into one or two columns still takes every command. The change is made on the grid as saved, by the
rules above, and the screen shows the new reading order, reported with `detail.note`: "Saved; this screen shows the
parts in a column". Nothing is arranged by hand on a fold (10.9). A Home grid is not shown on a narrow screen (10.5).

### 10.7 Engine

#### Storage (migration `022_composable_layouts.sql`)

The number is provisional: it is renumbered above `main`'s highest migration before merging.

```sql
-- The grid a version was saved with. NULL is the page alone, as for every version before piece 3.
ALTER TABLE dashboard_versions ADD COLUMN layout jsonb
  CHECK (layout IS NULL OR (jsonb_typeof(layout)='object' AND length(layout::text)<=8000));
-- The newest version's arrangement as moves, resizes and focus changes leave it: at most one row per version.
CREATE TABLE dashboard_layouts(
  dashboard_id uuid NOT NULL,
  version int NOT NULL,
  revision int NOT NULL CHECK (revision BETWEEN 1 AND 1000000),
  layout jsonb NOT NULL CHECK (jsonb_typeof(layout)='object' AND length(layout::text)<=8000),
  note text NOT NULL CHECK (length(note) BETWEEN 1 AND 500),
  saved_by uuid NOT NULL REFERENCES principals,
  saved_at timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (dashboard_id, version),
  FOREIGN KEY (dashboard_id, version) REFERENCES dashboard_versions ON DELETE CASCADE);
REVOKE ALL ON dashboard_layouts FROM PUBLIC;
```

- A version's **layout** is its `dashboard_layouts` row's when it has one, and otherwise its own column; its
  `layoutRevision` is that row's `revision`, or 0 for the column. Versions stay immutable. Deleting a dashboard removes
  its layouts with its versions, and there is nothing to prune.
- **The page alone.** A NULL column (every version saved before piece 3, and any saved without a layout) means exactly
  one part, `{id: "page", kind: "page", x: 0, y: 0, w: 12, h: 12}`. The engine (`Resolve`, `save_dashboard_layout`, the
  map read), the app's `parts.ts` and `showing.parts` all read it so, and each has a test for it. `dashboard_json`
  still answers `layout: null` for it, so a reader can tell a dashboard never arranged.
- A layout change touches nothing else: not `dashboards.updated_at` or `edits_allowed`, not `dashboard_writes`,
  `ambient_cards` or `sky_pins`. `screens` and `screen_commands` need no change: `settings.grid` and `showing.parts`
  are members of their objects, and the new actions are checked in code.
- Functions follow migrations 013-020: role-gated through `dashboard_reader`, errors raised as `22023`, `P0002` or
  `42501`, `REVOKE ALL ... FROM PUBLIC`. Every `CREATE OR REPLACE` is followed, in the same migration, by `ALTER
  FUNCTION ... SET search_path TO pg_catalog,<schema>,pg_temp` (see 019).
  - `dashboard_json` adds `layout` (as above, or null), `layoutRevision`, `layoutNote` and `layoutSavedAt` (both null
    for revision 0), in the list as in one version.
  - `save_dashboard` (harness): a new dashboard stores `p_version->'layout'`, or NULL without one. A next version stores
    the layout it is given, or without one the newest version's layout, so revising the page keeps the arrangement. A
    restore copies the restored version's layout as it was last arranged into the new version's column. Feeds, stars
    and writes are saved as today.
  - New `save_dashboard_layout(p_principal, p_dashboard, p_version, p_base, p_layout, p_note)`, for the roles `app` and
    `harness`. It locks the dashboard (`FOR UPDATE`) and refuses a version that isn't the newest (`22023`). The `app`
    role always gives `p_base` (`22023` without it), so no screen skips the stale check; a harness may leave it out
    to arrange whatever is there. When `p_base` is given and isn't the current `layoutRevision`, it saves nothing and
    answers the current layout with `saved: false` (never null: a version without a layout answers the page alone, so
    a screen can apply its change to it). Otherwise it writes the row with the next revision and answers `{id,
    version, layout, layoutRevision, saved: true}`. With `memory.scopes` on (second-brain's 027) it also takes, last
    and with defaults, the stars its caller reads and the subject of each map part's focus star (`p_stars`,
    `p_cited`; `DashboardStore.SaveLayout` passes both), and refuses (`22023`) a focus that would narrow the
    dashboard: a Family dashboard's map refocused onto a person's private star. With scopes off it answers as above.
  - Two helpers, both with the search path pinned and revoked from `PUBLIC`: `dashboard_layout(uuid, int)`, a
    version's layout as it stands (the page alone for NULL), its revision and the revision's note and time, and
    `layout_identity(jsonb)`, a layout without its rectangles and its map parts' focus, parts ordered by id, which the
    next rule compares.
- **The app arranges; the harness composes.** For the `app` role, `save_dashboard_layout` saves only an arrangement of
  the current layout: the same part ids, each with the same `kind` and, for a card, the same `dashboard`. Only `x`,
  `y`, `w`, `h` and a map part's `focus` may differ. The database enforces it (`layout_identity`, `22023`), and the
  endpoint answers `{ok: false, reason}`. So no screen, and no older or broken app, can add or drop a part or a focus
  member it doesn't understand. The harness may save any layout that keeps the rules.
- **Checks.** The engine checks every layout before saving it, from either role, with `DashboardLayout.Problem()`
  (10.2-10.4). It reads a layout with case-sensitive member names and strict numbers, and refuses a member a layout, a
  part or a focus doesn't take. The harness tools read `save_dashboard`'s `layout` and `control_screen`'s `focus` so
  too, from the arguments as written, since the SDK's own binding takes member names in any case and numbers written
  as strings. An app save meets the stale check (`base`) first, so a stale screen always gets the
  current layout back. Parts are matched to the current layout by id, and only their reference members count as
  changed: a map's `focus` (compared as stored) and a card's `dashboard`. A new part, or one whose reference member
  changed, has its references checked: a focus star (`near.star`) must be readable by whoever saves
  (`DashboardFeeds.Stars` for the harness, `RelationshipHost.Known` for the app), and a card's dashboard must exist and
  isn't this one. A part whose rectangle alone changed is never checked again, for either role or for Undo, so a part
  whose star or dashboard has gone since still moves, resizes, trades places and comes back, and shows as 10.3 says.
- The demo seed (`DemoAdapter`) inserts versions without a layout. It treats a layout row saved by another principal as
  someone changing the dashboard, so it stops updating that dashboard and Retire keeps it.

#### `app_dashboards` (role `app`): two new shapes

| Arguments | Answer |
|---|---|
| `id`, `version`, `layout`, `base` (the `layoutRevision` the change started from), `note` (1-500 characters: the change in plain words, as the screen's note says it) | `{ok: true, layout, layoutRevision}`. `{ok: false, reason}` when the version isn't the newest, the change is more than an arrangement, or the engine refuses the layout. `{ok: false, reason, layout, layoutRevision}` when the layout changed since `base`: the screen applies its change once more to that layout and saves again, and reports `failed` if it changed again |
| `id`, optional `version`, `map` (a map part's id), optional `cursor` | `{map: {part, focus, matched, nodes, edges, nextCursor, completeness, issues}}`: the focused read of 10.4, with `nodes`, `edges` and `issues` as `app_graph` gives them. 400 when that part isn't a map or has no focus, 404 when there is no such part |

- Every summary and version adds `layout`, `layoutRevision`, `layoutNote` and `layoutSavedAt`. The feed read (`id` with
  `data`) adds them to its `dashboard: {id, version}`, so a screen sees another screen's change at its 2-minute read.
- The listed input schema adds `layout` (an object), `base` (an integer, at least 0), `note`, `map` and `cursor`, each
  shape exclusive, as `DashboardArgs` keeps them. `contracts/mcp/app_dashboards.output.schema.json`, its fixtures,
  `contracts/README.md` 2.2 and `scripts/contracts.test.mjs` change in the same commit.
- **The facade** chooses an engine call's limits by tool and shape: the map read gets `app_graph`'s, and a layout save
  keeps `app_dashboards`' own. The map read (`{id, version?, map, cursor?}`) only reads, so it may be tried again; it
  refuses (400) a cursor the engine wouldn't take (`o:` and at most five digits) rather than ask. A layout save is
  never repeated: a second try after a lost answer would meet its own revision as stale and apply a relative change
  twice. The facade's answer to a layout save it couldn't make or hear back from (no answer, the engine unreachable or
  without piece 3) adds `transient: true`, as the browser's own lost answer does: trying again later may work, so the
  screen's Undo keeps it (10.6).

#### `app_screens`

`listen` takes `settings.grid` (10.5). `send` takes the new actions and arguments, as `args` or beside the others
(`with` never collides with the target `to`). `listen` and `done` take `showing.parts` (10.8). The listed input schema
names `grid` among `settings`' properties, which is how the facade knows the engine has piece 3 (10.10). The schema,
the fixtures, `contracts/README.md` 2.1 and the contracts test change in the same commit.

#### Rules the engine enforces, beside 3.2

- `move`, `resize` and `focus_map` join the checked actions, `control_screen`'s enum (`ScreenAction`) and `app_screens
  send`. Every new argument has its own case in `ScreenCommands.Problem` and `Expected`, so none falls to the search
  rule: `part` and `with` are part ids and differ; `place` and `size` come from their lists; `x` and `y` are integers
  0-11 and `w` and `h` 1-12, each given with its pair; `move` takes exactly one of `place`, `with` or `x` and `y`, and
  `resize` one of `size` or `w` and `h`; `focus` is as 10.4 says, and absent or null is stored as `focus: null`, as
  `corner_card` clears; `dashboard` is a uuid or null.
- **Filling the guard.** When `move`, `resize` or `focus_map` comes without `dashboard`, the engine fills it in from the
  target's last reported `showing`: its `dashboard.id` when `view` is `dashboard` or `full_screen`, null when `view` is
  `home`. With any other view, or none reported, it stays out, and the screen checks the command against what it
  shows. So a screen that has moved on since the caller looked refuses the command instead of changing another
  dashboard. With `memory.scopes` on, a screen showing a dashboard the caller can't read reports none to it (3.2), and
  such a command is refused as for an unknown dashboard (404) instead of being left to the screen.
- With `dashboard` a uuid, `Resolve` reads that dashboard's newest layout (the page alone when it has none). It refuses
  (404) a `part` or `with` the layout doesn't have and, for `focus_map`, refuses (400) a part that isn't a map, or a
  missing `part` when there is no map or more than one. A focus star must be on the map now (`RelationshipHost.Known`,
  404), as for `open_star`. With `dashboard` null, `Resolve` checks `part` and `with` against Home's five ids and
  refuses `focus_map` (400, "Home's map takes no focus").

#### Harness tools

- `save_dashboard` adds an optional `layout` (`{parts: [...]}`, 10.2-10.4) for a new dashboard or a next version, and
  a third form: `dashboardId`, `layout`, `note` and an optional `layoutRevision` arrange the newest version without
  making a new one, refused when the layout changed since that revision (read it again), and answer `{id, version,
  layoutRevision}`. Without `layoutRevision` it arranges whatever is there, from the revision it reads (tried again,
  at most three times, when another change lands in between). A next version without `layout` keeps the arrangement.
  To go back to the page alone, send a layout whose only part is a `page` covering the grid. `restoreVersion` brings
  back that version's arrangement too. The feed, write and 12-star rules don't change, and a layout's stars don't
  become sky links.
- `list_dashboards` returns `layout`, `layoutRevision`, `layoutNote` and `layoutSavedAt`. Its `star` filter also keeps
  the dashboards with a map part focused `near` that star.
- `list_screens` returns `showing.parts` (10.8). `control_screen` adds the three actions and the arguments `part`,
  `place`, `with`, `x`, `y`, `size`, `w`, `h` and `focus` (an object), and `dashboard` may be null. A null counts as
  given only for `move`'s, `resize`'s and `focus_map`'s `dashboard` (the screen's default Home, told from one left
  out); any other null is left out as before piece 3, so a client may send null for every argument it doesn't use.
- Piece 3 adds no harness tool. The `ToolText` templates (no names, products or hosts) say:
  - for `save_dashboard`, what parts are for (add the map, the health tiles and the insights as parts instead of
    drawing them; the page draws what only it can), the grid, the kinds and their smallest sizes, the focus members and
    the forms above;
  - for `control_screen`, the three actions, that they change a dashboard for the household and Home for that screen
    only, to read `list_screens` for the part ids and pass `dashboard` (null at Home) so a screen that moved on
    refuses, and that at Home `move_tile` swaps two corners without changing the designed Home;
  - for `list_screens`, the `parts`.
- The dashboard guide (`rhythm://guides/dashboards`) gains a short part on layouts: a map wants room (at least 4 × 4),
  the page goes where its content reads well, and phones stack parts top left first.

A new dashboard with the map on the left, its page at the top right and the glucose tile below the page (graphIds come
from `explore_graph`):

```json
{
  "title": "Training",
  "html": "<main>…</main>",
  "feeds": [{"name": "training", "kind": "data", "star": "<graphId of a data star>"}],
  "note": "First version: the map, the plan page and glucose",
  "layout": {"parts": [
    {"id": "map", "kind": "map", "x": 0, "y": 0, "w": 7, "h": 12,
     "focus": {"near": {"star": "<graphId of the training plan>", "depth": 1}}},
    {"id": "page", "kind": "page", "x": 7, "y": 0, "w": 5, "h": 8},
    {"id": "glucose", "kind": "glucose", "x": 7, "y": 8, "w": 5, "h": 4}]}
}
```

On a screen showing it, "put the map on the right" is `control_screen` `{action: "move", part: "map", place: "right",
dashboard: <its id>}`: the page and glucose are the map's band on the right, so they trade sides with it, and the map
lands at 5, 0, 7 × 12 at its own size. "Make the map bigger" is `{action: "resize", part: "map", size: "bigger"}`, and
"only my garmin stars on this map" is `{action: "focus_map", focus: {providers: ["garmin"]}}`.

### 10.8 What a screen reports

`showing` adds `parts`: what the screen shows as a grid, `[{id, kind, x, y, w, h, focus?}]` in reading order, with
rectangles as saved.

- For an open dashboard, its layout. A dashboard without one reports the page alone, `[{id: "page", kind: "page", x:
  0, y: 0, w: 12, h: 12}]` (10.7).
- At Home, its grid, or without one the grid the first move would make (10.5): measured on a screen drawing layouts,
  else from the table. Home's parts report `kind` `map` or `corner`.
- For anything else, `[]`. An app with piece 3 always sends `parts`.
- `focus` is the focus in plain words, cut to 100 characters ("near Training plan; providers garmin"). The whole focus
  is in `list_dashboards`.
- `narrow` is also true when a dashboard's grid is folded.

Twelve parts stay well inside the 4,000 characters `showing` may take.

### 10.9 The app

- **One grid.** A shared module, `app/src/parts.ts` (beside `screens.ts` and `dashboards.ts`, used by the app, the
  facade and the demo), holds the kinds and their sizes, the rules, Home's presets and the measured first grid,
  reading order, folding, and the moves, resizes and focus changes of 10.6, as pure functions with tests. The engine's
  `DashboardLayout` checks the same rules. One grid component draws Home with a grid and every dashboard with a layout,
  in each of the dashboard's hosts: the explorer's reader, the dashboard panel and full screen (a Home dashboard
  included). The dashboard's own line (title, version picker, refresh, freshness and write Undo) stays where it is
  today, below the page, and the grid takes the page's place above it; its Edit settings stay at the top (8); each
  part's own states stay in its
  cell. A corner card stays the page's card alone.
- **The page part's frame stays exactly as strict.** It keeps the same two sealed frames, the same policies and the
  same bridge: data in, the device's tilt for a page that asks, what the page kept on this device and, in the launcher's
  reader, where it was left (Kept and Place, below); `ready`, `idle`, `error`, `openStar`,
  `openLink` (a session link the page's sessions feed gave; [agent-sessions.md](agent-sessions.md)), the tilt ask, its
  switch and, for a page that asked, whether it keeps its focus (Tilt, below), a small value to keep (Kept, below), where
  the person is in it (Place, below), and declared writes out. A frame the app
  makes only for a snapshot is also asked for one and answers with its image (10.13); no other frame is ever asked.
  `openStar` leads to a star on this screen's map;
  when it names a saved dashboard's star it opens that dashboard full screen, whether or not that star is on the map
  (`markLeadsTo`), so one page can point at another, as Agent Team's Approve points at the Projects board, at the ticket
  it names (Focus, below); a star named with the dashboard that shows it (`beside`, Focus, below) opens that dashboard
  at the star the same way. In the launcher's reader a dashboard opens in its own card and a star in the sky's ("The
  launcher's reader", below). No message reaches layouts, parts
  or screens, so a page can never move a part, change a focus or control a screen. Everything that arranges parts is
  the app's own and drawn outside the frame. Arranging listens only to pointer events (with pointer capture) and key
  events that start on the app's own grips and corners; the grid registers no `dragstart`, `dragover` or `drop`
  handlers, so a drag that a page starts in its frame can never move a part. A card part is a corner card's frame
  (mode `card`, writes refused).
- **What counts as a page failing.** The bridge sends `error` (its message cut to 300 characters) for each uncaught
  error and each unhandled rejection in the page (`app/src/dashboardFrame.ts`), and for a delivery whose `onData`
  throws or rejects. Before the page has drawn, that is "The page stopped: ..." and a new version falls back to the one
  before it, once; after, the page stays and the app notes "The last refresh stopped: ..." (`PageFrame.tsx`). One
  window error event is not a failure and is never sent, for every page (a person's own, a card, a guest's): the
  browser's own ResizeObserver loop notice, an error event with no error object whose message is "ResizeObserver loop
  completed with undelivered notifications." (or, from older browsers, "ResizeObserver loop limit exceeded"). It only
  says that some size changes, made by an observer's callback, wait for the next frame. A page that throws an error
  with those words, or any other, still shows. A page avoids the notice by doing an observer's work in the next
  animation frame, one pending at a time, as Agent Team's Tower and Planets do.
- **Tilt.** A page's frame has every device permission off (`allow=""`, no `allow-same-origin`) and keeps it, so a page
  never reads the phone's motion; the app reads it, outside the frame, and hands over one small value (`app/src/tilt.ts`,
  `PageFrame.tsx`). The page asks with `rhythm.onTilt(fn)` (the bridge sends `{type: "tilt", ask: true}`, once, as soon
  as it has its channel). The app answers a page that asked, and only one, where its host is an open dashboard (the
  explorer's reader, a panel, full screen, the launcher's dashboard reader; never a corner or launcher card, which has
  no page frame of this kind, nor a draft in Studio): `fn({available, on})` once, and again when either changes:
  `available`, whether the app reads tilt on this device, and `on`, the person's switch for this dashboard. While it is
  read it sends `fn({available: true, on: true, x, y})`: gravity in the screen's plane, against the screen as it is
  drawn now (so auto-rotate on or off both work), in g from -1 to 1, x to the right and y down the screen; lying flat
  reads about {0, 0}, held upright about {0, 1}. It comes from `devicemotion`'s `accelerationIncludingGravity`, which
  comes sixty times a second, turned by `screen.orientation.angle` (or `deviceorientation`'s angles on a device whose
  motion events carry none), from the moment reading starts; and at once the app tries a sensor read ten times a second
  against the screen (`GravitySensor`, else `Accelerometer`, `{frequency: 10, referenceFrame: "screen"}`, each given a
  second, counted only while the app's document holds the focus): once one reads with the focus there, it is used and
  the motion events stop (they come back if it fails after). Measured as a
  phone ([agent-team.md](agent-team.md), the Tower's tilt), the sensor costs next to nothing at rest, where motion
  events cost 5 to 25 ms of main-thread work a second. Android's WebView in the launcher offers a `GravitySensor` that,
  on the emulator (WebView 113), neither reads nor fails, so there the motion events carry it (WebView 161 on the same
  emulator image reads it, as Chrome 161 does). **Focus:** a browser
  reads the phone for a document only while it holds the focus, or one of its origin does (Generic Sensor API,
  "focused area"; current Chromium suspends every sensor session of the document otherwise, in the browser process
  (`FrameSensorProviderProxy`), the ones behind `devicemotion` too). A tap in the page (a robot, one of its tabs) moves
  the focus into its frame, which has no origin of its own, and another app or the notification shade can take it too:
  the sensor then falls silent with no error, and motion events keep coming with the reading held when it stopped (an
  older Chromium, as the emulator's Chrome 113, kept them reading). So for a page that asked, its bridge says, once
  each tap or focus change in the page settles (the frame's `focus`, `focusin`, `focusout` or a click, then a task
  later), whether the page keeps its focus: `{type: "tilt", typing}`, true while a text area, a `select`, an editable
  element or any `input` but a button, checkbox, radio or image holds it, and whenever the page's last input was not a
  pointer's press (`pointerdown`): the keyboard (a Tab into the page), or a click with no press before it, as a screen
  reader's may be, so a keyboard or a screen reader stays in the page and the robots rest level meanwhile. While tilt
  is read and the page doesn't keep it (a tap on a robot, a tab, a button), the app's document takes the focus back
  (`takeFocusBack`: the frame's `blur()`, else
  `window.focus()`, only from that frame and only while the app's window has the focus), a few tens of milliseconds
  after the tap, and the browser reads again; a field the person types in keeps the focus, its caret and its keyboard.
  Tilt turning on with the focus left in the page (a tap on its own switch, or coming back to the app, below) takes it
  back the same way. **Asking again** (`wakeSensors`): current Chromium (Chrome and Android's WebView) decides whether
  to read for the app's document again only when the window gains or loses the focus, when the tab is shown or hidden,
  and when an element of the document holding the focus gains or loses it (`FrameSensorProviderProxy`:
  `OnWebContentsFocused` and `OnWebContentsLostFocus`, `OnVisibilityChanged`, and `OnFocusChangedInPage`, which
  `WebContentsImpl` sends only for an element change in the focused frame; `SetFocusedFrame` tells no one). The frame's
  `blur()` moves the focused frame back to the app's document and changes no element of it, so nothing decides again
  and every sensor of the app stays suspended, silently. So each time the app takes the focus back, and a task after
  the app's window gets its focus back with no element of the app's focused (however it came there: a tap on a bare part
  of the app after typing in the page, say), a hidden element of the app's takes the focus (`focus({preventScroll:
  true})`) and gives it up at once, and is removed: a `span`, `tabindex="-1"`, `aria-hidden`, fixed, 1 px and
  transparent, beside the frame (so a pane that notes a focus within it sees its own). The focus ends on the body as
  before, nothing is drawn, and an element of the app's that holds the focus is never touched; Chromium then decides
  again and reads. **Coming back to the app:** leaving it with the focus in the page's frame (a tap just before, such
  as Open in T3, before the tap settles), on return Chrome shows the page and a moment later puts the focus back into
  the frame (the frame's window gets `focus`, the app's window none, `document.activeElement` the frame), and Android's
  WebView fires no focus or blur event at all, leaving and coming back, and keeps the focus where it was
  (`document.hasFocus()` true throughout). In both every sensor of the app stays silent, devicemotion included. Reading
  starts afresh when the page is shown and takes the focus back at once where the window has it (WebView); in Chrome
  the frame's `focus` makes its bridge say whether the page keeps it, and the app takes it back then. Shown on an
  Android 14 emulator with Chromium 161 (Chrome and System WebView snapshot builds, the emulator's own sensors): with
  the focus in the app's document, leaving and coming back reads again at once; with it in the frame, nothing reads
  after the return, nor after the frame's `blur()`, until the hidden element takes and gives up the focus, and then
  every sensor reads within half a second (on 161 a plain tap in the page, then `blur()`, was the same). A page that
  doesn't ask for tilt (Projects, with its notes) is never touched, nor is a guest's. While the focus is away (in a
  frame, `document.activeElement` an iframe, or out of the window since its `blur` until `document.hasFocus()` again;
  a document that has had no focus since reading started, as the launcher's web view before it is touched, is not
  counted away), nothing heard is taken, and three tenths of a second away the page hears once that the app can't
  read the phone now (below), so the Tower's robots rest level while the person types; with the focus back, readings
  are taken again and the next one is sent whatever it is. The moment the window blurs, the motion events come back
  too, and they stop again once the sensor reads with the focus back in the app's document; a sensor that never read
  gets its second again when the focus comes back. **No reading:** while the motion events carry it, nothing heard for
  a second and a half (no motion event and no sensor reading) means the same, the app can't read the phone now: it
  sends `fn({available: true, on: true})`, with no x or y, once, and a page takes that as level (the Tower's robots walk
  back), never as the last reading; the next reading is sent whatever it is. A sensor that reads with the focus here
  and then hears nothing is a phone held still, not a loss. Motion events are
  smoothed; a sensor's reading, which comes only when it changes, is taken as it is. Each is sent to two places, only
  when it moved by 0.02 or more, at most ten times a second, the last move sent when that tenth of a second ends. A
  reading held back (no channel yet, or the privacy curtain up, as when the app comes back from the background until
  its first read answers) is offered again a tenth of a second later until it is delivered, so the page gets the tilt
  of now once the curtain lifts, even from a still phone's sensor, which sends nothing more. It is
  read only while all of these hold: the page asked; the device is an Android one (a browser that names its
  platform, through `navigator.userAgentData`, is taken at its word, any other by "Android" in its user
  agent; an iPhone, an iPad or a computer is never read and never asked for motion); the switch is on; less motion is
  not asked for (`prefers-reduced-motion`); and the frame is shown and on screen (its document visible, the frame in
  sight by an `IntersectionObserver`, not hidden by the app, and not under the app's privacy curtain). The moment one
  stops holding, the listener is removed and nothing more is sent; once all hold again (back from another app or tab,
  scrolled back), reading starts afresh and its first reading is sent whatever it is. The page's switch is `rhythm.setTilt(on)` (`{type:
  "tilt", on}`, sent only by a page that asked): the app keeps it in this browser's local storage for this dashboard
  (`rhythm-of-life.tilt.<dashboard id>`, `off` only, on by default; the launcher's web view keeps its own; without
  storage it lasts the visit), stops or starts reading, and tells the page. Tilt sends nothing to the engine and is
  never a write. Agents · Tower is the one page that asks today ([agent-team.md](agent-team.md)). The launcher's web
  view denies permission requests (`RestrictedWeb.kt`, `onPermissionRequest`), and device motion is not one, so the
  reader passes tilt with no launcher change (checked on the emulator with the launcher's fixture build: motion events
  reach the app's document in the reader sixty times a second, and the Tower's robots slide and walk back).
- **Kept.** A page's frame has no origin, so `localStorage` throws in it. A page that should open as the person left it
  hands the app one small plain value to keep: `rhythm.keep(value)` (the bridge sends `{type: "keep", value}`, the value
  as JSON text). The app keeps it outside the frame, in this browser's local storage for this dashboard
  (`rhythm-of-life.kept.<dashboard id>`, `app/src/kept.ts`; the launcher's web view keeps its own), in place of what was
  kept before. At most 4 KB of JSON text in UTF-8: anything longer, or that is no JSON, is ignored, and `null` forgets it.
  It comes back as `kept` in each delivery to the page (`null` for none), so the first drawing already has it and nothing
  flashes. Only an open dashboard's page (`keep` on `PageFrame`: the reader, a panel, full screen, the launcher's
  dashboard reader) keeps or gets anything: a guest's frame, a snapshot's, a draft in Studio, a corner card and a launcher
  card get `kept: null`, and what they would keep goes nowhere. It is the person's: signing out, or someone else signing
  in on that browser, forgets every dashboard's (`signInState.ts`, with Home's layout). It is never sent to the engine and
  is never a write, so it needs no Allow edits. Without storage nothing is kept and the page works for the visit. A page
  reads `kept` as it would any input: it takes the fields and values it knows and drops the rest, since an older version
  of the page, or another page saved over the same dashboard, may have written it; and it calls `rhythm.keep?.(…)`, since
  an app before it has none. The starter's Projects page (since version 21) keeps its filters and its sort
  ([agent-team.md](agent-team.md#projects)).
- **Place.** Android may end an open dashboard to free memory. When the person comes back to it, the launcher opens it
  again with a mark, `&return=1` after the percent-encoded id
  (`launcher.html#rhythm-launcher=dashboard:<id>&return=1`; `launcherReturns` in `launcherNavigation.ts`), and only then is
  it put back where it was left. Opened afresh it starts at its start, as everywhere else, and where it was left before is
  forgotten. `launcher-companion.json` says `"returns": true` where the app reads the mark: an older app would take it for
  part of the id, so a launcher that doesn't find it loads the page plainly.
  - **The scroll needs nothing from the page.** In the launcher's reader the app keeps how far the page's document is
    scrolled. The bridge says it once a scroll has rested for 0.2 s, or as the page is hidden (`{type: "scroll", top}`), and
    on a return puts the document back once the first delivery has drawn. A page still growing is followed for at most two
    seconds, one that grew shorter lands at its end, and a touch, a key or a wheel ends it at once. Only the document's
    scroll is kept: let the document scroll on a phone, or keep a panel's own place as below. A dashboard arranged with
    Home's parts (10.2) folds into one column on a phone, which the app scrolls: that column's scroll is kept too
    (`useColumnPlace.ts`).
  - **A page can keep its own place:** `rhythm.place(value)`, called whenever it changes, with the small plain value that
    says where the person is in the page: the tab, the open item. It is sent, checked and limited as `rhythm.keep` is (JSON
    text of at most 4 KB, `null` forgets it), and kept apart from it, so neither overwrites the other. What should be there
    at every opening (a filter) is `keep`'s; what only a return brings back (an open ticket) is `place`'s.
  - **On a return** each delivery until the page has drawn says `returning: true`, with the value the page last gave as
    `place` (`null` for none). Every other delivery says `returning: false, place: null`, the page's later ones included, so
    a page may act on each delivery that says `returning` and is never thrown back by a refresh:

    ```js
    let tab = "list", open = null;
    const went = () => rhythm.place?.({ tab, open });  // an app before this has no rhythm.place
    rhythm.onData((data) => {
      if (data.returning && data.place) {
        if (["list", "chart"].includes(data.place.tab)) tab = data.place.tab;
        open = data.feeds.items.memories.some((m) => m.id === data.place.open) ? data.place.open : null;
      }
      draw(data);
    });
    ```

    Draw the place in that delivery: the scroll is put back right after it. Read it as any input: take the fields and
    values you know, drop the rest, and where the open item is gone, show the list. A page that plays something as it opens
    should not play it on a return. A focus asked for now (below) wins: that delivery is no return, and the place is
    forgotten. The starter's Projects (version 22) and Agent Team's three views (version 30) do this
    ([agent-team.md](agent-team.md#the-work-board)).
  - **Where it is kept:** `rhythm-of-life.place.<dashboard id>` in the launcher's web view (`app/src/pagePlace.ts`): two
    numbers and the page's value, never sent to the engine, never a write. It is one login's: signing out, someone else
    signing in, another login's read scope (`rhythm-of-life.place-of` keeps the tag the places belong to), access that is
    lost and a dashboard that may no longer be read forget every dashboard's; a lost connection does not. The web app in a
    browser, a guest's frame, a snapshot's, a draft in Studio, a corner card and a launcher card keep and get nothing.
    Without storage a return starts at the top.
- **Focus.** A page that opens a saved dashboard can name one thing on it to open at: `rhythm.openStar(star, focus)`,
  the dashboard's star and a star's id (`provider:kind:id`, at most 200 characters, as a ticket's `graphId`); the bridge
  sends `{type: "open", star, focus}`. The app keeps the focus for that dashboard for a minute
  (`app/src/dashboardFocus.ts`), whatever host opens it (the explorer's reader, full screen, the Dashboards view, the
  launcher's reader), and the next frame of that dashboard to connect takes it, once, and hands it to its page with each
  delivery as `focus` (`null` when there is none); a focus that is no star's id, or a star that is no dashboard's, is not
  kept. When that dashboard is open already in another pane of the Dashboards reader ("Dashboards side by side"), its
  frame, which has handed its page data, takes the focus when the reader asks (`focusAsk`) and hands its page the data
  it has again with it, so a page that reads each delivery's `focus` (the starter's Projects page does) goes to that
  ticket; with no focus held it sends nothing. Each delivery also carries `focusAsked`, how many focuses this frame has
  handed its page (0 for none, as a guest's): it goes up by one with each focus taken, the same star again included,
  and stays as it is on a refresh, after a write and when the data is read again, so a page that acts once on each
  `(focusAsked, focus)` pair goes to a ticket each time it is asked (a second Approve on the same ticket, with the
  board open beside) and never on a refresh. A frame that loads again starts from 0. In the launcher that dashboard has a
  card, and so a document, of its own: the focus goes there through this device's storage (`handFocus`, `receiveFocus`), one
  at a time and for the same minute, and is deleted as its dashboard takes it, on opening or on coming to the front. It
  never leaves the app, and the
  opened page reads it as data only: the id of something it may show. Agent Team's Approve and a crate dropped on a
  planet's house name the ticket ([agent-team.md](agent-team.md)); the starter's Projects page (version 6 and later)
  shows that ticket's project and outlines its card, from version 7 opens the ticket in its panel (beside the board, or
  full width on a narrow page), and from version 8 does so each time it is asked; version 7 acts on a ticket once and
  shows nothing for the same ticket asked again in a frame it has open. A page that does not read `focus` opens as
  before; a page that reads `focus` but not `focusAsked` acts as it did; an app before focus drops it and opens the
  dashboard at its top, and an app before the count sends no `focusAsked` (version 8 then acts once on each ticket).
  A page can also name a star and the saved dashboard that shows it: `rhythm.openStar(star, {beside: that dashboard's
  star})`, sent as `{type: "open", star, beside}` (`beside` a string of at most 1000 characters; anything else in the
  second place is dropped, so the mark is the star alone). For a star that can be a focus and a `beside` that is a
  dashboard's star, the frame takes it exactly as `openStar(that dashboard's star, star)`: it holds the star as that
  dashboard's focus and its host opens that dashboard, wherever the page is shown (in the Dashboards reader the pane
  that has it open, else the pressing pane's place, "Dashboards side by side"; full screen elsewhere). Otherwise, and
  for a guest, it is the star alone; an app before it drops the second argument, so there it is the star alone too.
  Agent Team's Open the ticket and Ticket links (starter version 22) name the ticket and the Projects board this way
  when the team feed names a board; Approve names the board with the ticket as its focus, which an app before this
  form already opens.
- **Maps.** A map part is the app's sky component in its cell. Only Home's sky seeds the explorer's star positions. A
  part's sky pauses when hidden, off screen, under reduced motion or while a panel covers it, as Home's does, and a
  resize settles it again once, when the resize ends. While a dashboard with a map part is in the explorer's reader,
  the explorer's own sky behind it pauses, as Home's sky pauses under the explorer, so no more than the dashboard's own
  two maps move at once. In a fold a map part is drawn settled and still: a vertical swipe on it scrolls the column
  (`touch-action: pan-y`), a tap opens a star, and panning and zooming happen in the explorer, through "Explore".
- **In place, with no mode.** Arranging is always there where it applies: a dashboard's newest version drawn as saved
  (not folded), with more than one part or a part with room to grow, whose kinds and focus members this app knows; and
  Home at 1100 × 501 px or more. There is no Edit button, mode or popup.
  - **Pointer.** Each part has a quiet grip at its top right and a resize corner at its bottom right, drawn by the app
    over the cell, never inside a frame, and shown on hover or focus. Dragging the grip shows where the part would go
    and drops it as 10.6.1 says; dragging the corner resizes it by whole cells. While a part is held, a clear layer
    covers every frame so the drag isn't lost into one.
  - **Touch.** On touch screens (a coarse pointer) a dashboard's grips and corners show quietly all the time instead,
    since a touch inside a frame or on a map is never heard as a touch on the part. Home's show for a few seconds after
    any touch on Home outside a frame (a tile or the sky), so an unchanged Home looks as it does today. At Home a grip
    or corner takes the pointer only while it shows (hovered, focused, held, or in those seconds after a touch), so a
    hidden one never takes a click or a tap from the tile or sky beneath it. A press and hold on a grip, for the app's
    hold time (`holdMs` in `gestures.ts`), picks the part up; on the corner, it resizes it. Nothing is arranged by hand
    on a folded grid: it shows no grips, and the commands still work there (10.6.3).
  - **Keyboard and screen readers.** Each part is a group (`role="group"`, not a landmark) labelled "Map, near
    Training plan", "Glucose", or the dashboard's title for its page. Its grip is a button, "Arrange map", the first
    thing in its part. Enter or Space picks the part up; the arrow keys move it one step (`left`, `right`, `up`,
    `down`); Shift with the arrows resizes it (`wider`, `narrower`, `taller`, `shorter`); Enter or Space drops it;
    Escape puts it back. While a part is held the root element carries `data-arranging`, and the explorer's, the app's
    and the Details panel's own Escape handlers stand aside, so Escape only puts the part back. Each step is announced
    politely, in plain words: "Map moved right, beside the page"; "Map wider, 7 of 12 columns". Tab and screen readers
    follow the parts' DOM order, which is the reading order as the grid first drew. After a move they follow the new
    reading order where the browser supports CSS `reading-flow: grid-rows`, and otherwise the drawn order until the
    host opens the grid again; the announcement always says where the part went.
  - Each change is saved when it is dropped, never while dragging. It shows the same small note as a command ("Moved
    the map", with Undo; a person's own change names no sender) and goes on the same Undo stack, which the runner
    shares with in-place changes. A change that isn't made (a drop with no room there, a refusal, an answer that
    didn't come back) shows why in that note, with no Undo, besides saying it to screen readers; the part goes back
    where it was. Without the runner a dashboard says it below the page, where a write's outcome shows.
  - A focused map's caption names its focus and offers "Show everything" in place, which clears it as `focus_map`
    would, with the same note and Undo. It shows on a fold too: it changes the focus and moves nothing. Other focus
    changes come from commands or `save_dashboard`.
- **Arranging only what it knows.** The app arranges only a layout it read whole. When it meets a part kind or a focus
  member it doesn't know (a later piece's), it draws what it knows, leaves that cell empty, shows no grips, and reports
  `failed`, "This screen can't arrange this dashboard yet", for commands on that dashboard. A layout it arranges goes
  back with every part and member exactly as read, apart from the change.
- **Full screen** with a layout draws the grid over the whole display. The exit icon works as section 8 describes. Grips work the same, and Escape while a part is held puts it back without leaving full screen.
- **Saving.** A dashboard change goes through `app_dashboards` `{id, version, layout, base, note}` (in the facade,
  `POST /api/dashboards` `{action: "layout", ...}` with an exact key allowlist), never retried (10.7). A Home change
  goes into the screen's settings. The feed read every 2 minutes brings other screens' changes; a newer layout than the
  one drawn is drawn without loading any frame again.
- **Looks.** Parts use the app's fonts, colours and gaps. Tiles keep their designed looks at every size through
  container queries, and a folded column fills the phone's width with the app's phone spacing.

### 10.10 Compatibility and demo mode

- **Nothing changes until someone changes it.** A dashboard without a layout (every one saved before piece 3, and any
  saved without one) draws exactly as today: its page fills the reader, the full screen and its card. A layout whose
  only part is a page covering the grid draws the same way. A screen without `grid` draws Home exactly as today.
  Existing commands and settings mean what they meant. The one addition on an unchanged Home is the way to arrange it:
  the grips on hover or focus (on touch screens, for a few seconds after a touch), and five "Arrange …" buttons in its
  tab order, one per part. Nothing moves until someone uses them.
- **Engine first.** The engine refuses settings members and argument shapes it doesn't know, so an app with piece 3
  must not send them to an older engine. The facade learns what the engine offers from its tool list, keeping each
  tool's input properties beside the names it caches today: piece 3 lists `grid` among `app_screens`' settings, and
  `layout` and `map` among `app_dashboards`' arguments. A listing the facade couldn't read counts as no piece 3 (the
  opposite of `offered`'s default): it drops `settings.grid` and answers layout saves and map reads as unavailable. A
  listen refused with `invalid_arguments` while it carried `grid` drops the cached listing and is sent once more
  without `grid`; the refused listen claimed nothing.

| Engine | App | What happens |
|---|---|---|
| with piece 3 | with piece 3 | everything in this section |
| older | with piece 3 | the facade drops `settings.grid` before listening (the browser keeps its Home grid alone) and answers layout saves and focused reads as unavailable; dashboards draw their page alone, with no arranging; the new commands can't be sent |
| with piece 3 | older | every dashboard draws its page alone (the app's cleaners drop `layout`); the app never sends a grid and ignores one it is given; the new commands report `failed`, "This screen can't do that." |

- **An older tab** of the same browser (a cached bundle) listens with settings that carry no `grid`, which replaces the
  engine's copy. The browser keeps its grid, and its next piece-3 listen sends it again (10.5).
- **Demo mode** (section 7). The demo's dashboards include one fictional dashboard with a layout (the map, its page and
  glucose; labelled DEMO), arranged in the browser only. The demo's screens take the three actions with the same checks
  and Undo. A focused map filters the demo's map in the browser, which holds all of it, with the same rules as the
  engine (10.4: what the map shows, no disputed links, sources as in the table), so nothing that matches is dropped.
  Nothing is sent to an engine.

### 10.11 Tables and fields, for second-brain's subject and scope

Second-brain plans to give dashboards, their pins, corner cards, refresh requests and insights a subject and a scope
(SB-P1-06), with author rules: a private dashboard is changed by its owner, a Family one by its author or an admin, and
every existing dashboard keeps today's rules. Piece 3 adds no subject or scope column anywhere, and needs none:
everything it adds hangs off a dashboard or a screen, and SB-P1-06's migration comes after piece 3's. This table is
what SB-P1-06 builds on.

| Where | What piece 3 adds or changes | Keyed by | Subject and scope |
|---|---|---|---|
| `dashboard_versions` | new nullable column `layout jsonb` | (`dashboard_id`, `version`) | its dashboard's |
| `dashboard_layouts` | new table: `dashboard_id`, `version`, `revision`, `layout`, `note`, `saved_by`, `saved_at` | (`dashboard_id`, `version`), removed with the version | its dashboard's; `saved_by` is read like `dashboard_versions.saved_by` |
| `dashboards` | unchanged; a layout change touches neither `updated_at` nor `edits_allowed` | `id` | where SB-P1-06 adds them |
| `ambient_cards`, `sky_pins`, `dashboard_writes`, `relationship_refresh_requests`, insights | unchanged | | as SB-P1-06 plans |
| `screens.settings` | new member `grid` (no column) | the screen | none: a screen's settings stay household-wide |
| `screens.showing` | new member `parts` | the screen | none; with scopes on, the view of the login that reported it (`shown_by`, 027), told to another principal only as far as it reads it (3.2) |
| `screen_commands` | new actions `move`, `resize`, `focus_map`; new `args` members `part`, `place`, `with`, `x`, `y`, `size`, `w`, `h`, `focus`; `dashboard` may be null | the command | none; with scopes on, its arguments are checked against the target's login and its outcome is the reporting login's view (`reported_by`, 027; 3.2) |
| functions | `dashboard_json` and `save_dashboard` replaced, `save_dashboard_layout` new, with the helpers `dashboard_layout` and `layout_identity` (10.7); `read_dashboards` and `delete_dashboard` unchanged (layouts go with their versions) | | SB-P1-06 replaces `dashboard_json` and `save_dashboard` after piece 3, keeping their `layout` handling |
| `save_dashboard_layout` | a new way to change a dashboard: the `app` role (every screen) arranges it, the harness arranges or composes it | (`dashboard_id`, `version`) | SB-P1-06 gates it with the author rule it gives `save_dashboard`, and decides what the `app` role may arrange, as it decides for the app's other dashboard changes; with scopes on a focus never narrows its dashboard (027, the engine passing each focus star's subject) |
| card parts | a layout can name another dashboard (`card.dashboard`) | | a viewer who can't read the named dashboard sees it as unavailable, with no title (10.3); SB-P1-06 decides whether `dashboard_json` shows that id to them |
| reads | the focused map read (10.4) and `list_dashboards`' `near` filter | | both read through `RelationshipHost` and the dashboard list, so the shared read predicate applies by itself; a focus star that a reader may not see shows as gone, and a card's dashboard as unavailable (10.3) |
| native parts | read Home's data | | as Home reads it (the app principal, the first person), until SB-P1-06 says otherwise |

Native memories in feeds (second-brain's SB-P6-03, agreed with that program): a `contents` or `links` feed on a
native memory's star reads it as any other star, through its reader's own view of the map, so with `memory.scopes` on
it serves only memories that reader reads. A memory's star is on the map while its reader reads the memory's own row
and it is not held, deprecated or past its validity, judged at each read (`docs/dev/memory.md` 7.3): otherwise the feed
is `unavailable` ("This star isn't on the map now.") with no title. `contents` gives the memory's current text, read
from the memory tables at that read; `links` the stars around it, its project's star among them; a project's star has
no text of its own. A dashboard citing a person's private memory lands in that person's scope (027's
`derived_subject`). No dashboard code or function changed for it, so with no native memories every dashboard answers
as before (`MemoryDashboardTests`).

`docs/security.md` gains one point with piece 3: the `app` role can now change how a household dashboard is arranged
(the same parts, moved, resized or refocused; never added or removed), as it already sets corner cards, and only the
app's own controls can do that, never a page.

### 10.12 Memories feeds

A dashboard can read native memories by filter rather than by star: a feed of kind `memories` (`DashboardFeed`,
`MemoryMatch`, `DashboardFeeds`), only with `memory.tools` on, and its work filters and fields only with `memory.work`
on as well. It is what a project board is built on.

- **Filters.** `where` holds the filters of the app's Memories view, defined once in `MemoryMatch`, which both the
  view's list (`MemoryStore.Filtered`, through `MemoryMatch.Of` for its one-value arguments) and the feed
  (`MemoryStore.Matching`) turn into the same SQL, so the two give the same memories for the same filters
  (`MemoryFeedTests`): `words` (text its words hold, case aside, 1-200 characters), `status` (canonical, draft or
  deprecated), `kind` (episodic or semantic), `project` (a slug or an alias), `tag`, `work` (true: work items only;
  false: no work items), `workType`, `state` and `priority` (1 to 4, or 0 for the unranked). Each filter but `work` is
  one value, a list of 1-20 values (any of them) or `{"not": values}` (none of them); every filter given must match,
  and there is no nesting, so two unrelated sets are two feeds. Any of `workType`, `state` and `priority` keeps work
  items only, negated or not, and `work: false` beside any of them is refused. A held memory's words, tags and project
  never select it, by a filter or by its negation. A member it doesn't know is refused.
- **As stored** (`DashboardFeed.Normalized`): each filter a list or `{"not": [...]}`, and a feed that names no status
  gets `{"not": ["deprecated"]}`, so it leaves out the memories marked wrong unless its status filter names them.
  `limit` is 1-1000, default 200.
- **What it serves.** The memories the dashboard's reader reads (the one read predicate on each memory's own row,
  `Database.Visible`, as every memory read), so each reader of the same dashboard gets only their own; never one held
  for review (not even without its words, as the list shows one) and never one in the trash, which has its own view.
  Every project it names must be one the reader reads, or the feed is `unavailable`, naming them; `save_dashboard` and
  Studio refuse a project the saver doesn't read, with the projects it does.
- **Payload** (`memories-payload` in `app_dashboards.output.schema.json`, fixture `app_dashboards.memories.example.json`):
  `{kind: "memories", status, asOf, where, limit, count, memories, truncated}`, no star: `count` is how many match in
  all, `memories` the newest `limit` of them, newest first as the list orders them, and `truncated` that more match.
  Each memory has `id`, `graphId` (its star, for `rhythm.openStar`), `scope`, `owner`, `project` (`{id, slug, name,
  graphId}`, the project's star) or null, `tags`, `kind`, `status`, `state` (current, replaced, ended or retracted, as
  the list says it: the list shows a replaced or ended memory, so the feed does too), `createdAt`, `updatedAt`, `due`
  (`{at, local, kind}`) or null, `preview` (its first 300 characters by default, or its whole text with `fullText: true`) and `truncated`,
  and `work`: null for an ordinary memory and with `memory.work` off, else `{type, state, priority, assignee, claim,
  blocked, blockedBy, dependencies, dispatch, close, status, note, grill}`, where
  `claim` is `{label, claimedAt, expiresAt}`, who holds it and until when, never the claim's id, and `blockedBy` the
  unfinished items it waits on (080's `memory_work_waiting`), first by priority, at most 20, each `{id, graphId, type,
  state, priority}` with no words. `blocked` is true when the item is open and waits on any. `dependencies` (migration
  084) is `{total, done, cancelled}`: every work item it depends on, whatever its state, and how many of those are
  finished each way, so a milestone that depends on each piece of a step says how many are done. `close` (migration
  111) is, for an item in Review, `{ok, reason, revision, since}`: whether the owner may close it from a page with the
  team write `close`, the words it is refused with when not, the revision a Close names, and when it entered Review this
  time ([agent-team.md](agent-team.md#yours-to-close)); null in any other state. `status` (migration 112) is, for every work item,
  `{ok, reason, revision, ends, warning, pieces}`: whether the reader may set its status or delete it from a page with
  the team write `status` and the words it is refused with when not, the revision it names, and what a change would end
  now, in Rhythm's words ([agent-team.md](agent-team.md#projects)). `note` (migration 113) is, for every work item,
  `{ok, reason, tells, revision}`: whether the reader may add a note to it from a page with the team write `note` and
  the words it is refused with when not (the status menu's), whom a note on it tells, in the card's words, and the
  revision the write names. A fault reading `status` or `note` leaves only that member null.
  `grill` (migration 114) is, for an item in Backlog or Ready while Grill is set up on the install, `{ok, reason,
  session}`: whether the team write `grill` starts a T3 session on it now, the words it is refused with when not, and a
  grill of it starting or running ([agent-team.md](agent-team.md#grill-it)); null otherwise. For a reader other than
  the app's login it is never ok, and its reason is the write's refusal ("A person starts a grill session from the
  app."), as for `status` and `note`. `dashboard_data`'s
  preview keeps the newest 20, with `previewOf`; a feed past the dashboard's 3 MB is unavailable ("ask for fewer
  memories (limit) or narrow the filters").
- **Off.** With `memory.tools` off, `save_dashboard`, `dashboard_data` and Studio refuse a memories feed, and a saved
  one is `unavailable` ("Memories are off in this install (memory.tools)."); with `memory.work` off, a work filter is
  refused the same way, a saved one is unavailable, and every `work` is null. The tool descriptions name the feed only
  with `memory.tools` on, its work filters and fields only with `memory.work` on, so with them off every description
  is as before; the tools' input schema gains `where` on a feed in every install.
- **The star rule.** A dashboard names 1-12 stars across its feeds and writes, unless one of its feeds is a memories
  feed, when it may name none (`DashboardDraft.Unanchored`, in `save_dashboard` and Studio; migration 083 relaxes 013's
  check on `dashboard_versions.stars` to the same rule, which a restore keeps since it copies feeds and stars
  together). A memories feed reads by filter, so a board over every project has no star to name, and an anchor star
  would be decoration that, with `memory.scopes` on, would narrow who sees the dashboard. A version that names no star
  cites none: with scopes on it lands in Family unless its logs or its earlier version narrow it, and each reader's
  feed still serves only what that reader reads. The app lists such a dashboard, shows it on a screen and as a card,
  and puts it on the sky as below.
- **On the sky.** A dashboard is a star beside the stars it reads (`withDashboards`), and one that names no star
  reads memories by filter, so it sits beside the projects its feeds filter on:
  - **Its projects.** The app's dashboard list (`app_dashboards {}`, not the harness's `list_dashboards`) gives a
    version that names no star `projects`: the project stars its memories feeds name in a `project` filter that is
    not negated, `[{graphId, title}]`, at most 12, by name (`DashboardFeeds.ProjectStars`). They are found for the
    list's reader as the feed finds them (`MemoryStore.NamedProjects`, the same `ProjectsNamed` and `ProjectListed`
    predicates), so a slug or an alias stands for its project in each scope that reader reads and never for a held
    one, and the list never names a project the feed wouldn't read. None with `memory.tools` off, and none for a
    filter of `{"not": [...]}`, which says what a board is not about. A version that names stars has no `projects`,
    and an engine from before sends none.
  - **Beside them.** The app links the dashboard's star to each of those project stars that is on the map, with the
    same `draws_on` link, strength and look as a dashboard beside a star it reads ("reads this project's memories"),
    so the sky draws it in that project's cluster, its panel lists the projects it "reads", and each project's panel
    offers it one tap away, as a star's panel offers the dashboards that read it.
  - **A star of its own.** With none of them on the map (a board over every project, like a Projects board, or one
    whose projects have no star now), and so too for a dashboard none of whose named stars is on the map (the overview
    left them out: docs/dev/sky-selection.md P3), it is a star with no links, labelled with its title and drawn as dashboards
    are (the panel glyph, the DASHBOARD tag, named at rest wherever it fits). The sky places it as it places every star with no links
    and no cluster mates (`createGraph`): on the quieter outer ring, its place there ordered by a hash of its id
    among the ring's other stars, so it stays put while they do and never crowds the clusters; only its colour and
    name are a dashboard's, not the ring's grey. It waits for the map to have a star, so it never shows alone while the sky loads.
  - **Always drawn.** A sky draws at most 300 of the engine's stars, and every dashboard star in a place of its own
    beside them (`ambientWindow`), so a dashboard joining a full sky pushes no served star off. A star with no links
    ranks low, so a dashboard's star with no link is kept in every sky's window as a pinned star is (`graphWindow`),
    without a pin's ring; a dashboard beside its stars is ranked as before. Being a star on the sky, it opens as any dashboard star does, and the explorer's
    search finds it by its title.

  Nothing is added to Home but the star, and a dashboard that names stars is placed as before. The dashboard guide
  (`rhythm://guides/dashboards`, under Memories feeds) says where such a board shows, so a client filters on a project
  when a board is about one.

### 10.13 Still snapshots

A person can save a still image of a dashboard's page as a PNG or a PDF, from Snapshot in the reader's settings menu
(the sheet is in [sharing.md](sharing.md#snapshots-design-67); design 6.7). The app cannot read a sealed frame's
document, and the frame stays as sealed as ever: the image is drawn inside it, by the bridge.

- **A still frame.** The sheet makes a frame of its own (`PageFrame` `still`) at the width chosen (390 by 844 CSS px for
  a phone, 1280 by 800 for a desktop), drawn small in the sheet, `inert` and out of the pointer's reach, with the data
  the reader has read and the selection chosen (a tab, a filter), and edits as the reader has them so the page draws as
  it does there. Like a guest's frame it reaches nothing past the page: nothing kept on this device (so the Projects
  board is drawn with its default filters), no focus, no star's focus, no link, no tilt
  (answered unavailable); its writes are refused ("A snapshot changes nothing."). Only a still frame is asked for a
  snapshot, and only its answer to the ask it was sent reaches the sheet, once.
- **The ask.** When the page has drawn (`ready`), and 0.7 s later, the app sends `{type: "snapshot", id, scale: 2}` on
  the frame's channel. Nothing reaches the page itself: no message, data or permission.
- **The bridge draws** (`snapshotRoutine` in `dashboardFrame.ts`), with the browser's own functions it kept before the
  page ran. First it checks this browser: a red block, then a large green picture as an image and as a background,
  copied and drawn the same way, must come back as drawn, read from a canvas. Then it copies the document as drawn now:
  each canvas becomes an image of its pixels (an empty one an empty box of its size), each image not already `data:` a
  `data:` one, each image is marked `decoding="sync"`, each field's state an attribute; each style sheet is written
  anew from the page's rules as this frame applies them (an `@media` block kept when it matches here, dropped when not;
  viewport units turned into this frame's pixels), since the copy is drawn in an SVG image whose viewport and colour
  scheme are not the frame's; an animation running now is held at its current values and every other animation and
  transition stopped; scripts, metas, links, bases and templates are left out. The copy is drawn
  through an SVG `foreignObject` onto a canvas at the scale asked, less for a long page (at most 16 million pixels,
  16384 a side and 16000 CSS px tall; `full` says how tall the page is, and the sheet says when it was cut), twice, two
  frames apart: WebKit leaves a large image inside an SVG image (an image or a background) out of the first drawing,
  decoding it only once asked, and the check above makes a browser that still leaves it out say so. It answers
  `{type: "snapshot", id, ok: true, image (a PNG Blob), width, height, full, scale}`, or `{ok: false, why}`: `test`
  (this browser's check failed), `copy` with `notes` (the page shows what a copy can't draw: shadow DOM, a box scrolled
  away, a video, audio, a frame, an object, an unreadable canvas, image or style sheet), or `draw`. Nothing is fetched:
  everything the copy draws is in the frame already, and the frame's policies still refuse any request.
- **The app takes pixels alone** (`snapshot.ts`). It checks the answer's exact shape for the width asked, decodes the
  image with `createImageBitmap` and checks its size, draws it on the reader's background (`--ui-night`) under its own
  label band ("Snapshot of <title>, <date time>, not live", the time the data was read, in the household's zone), and
  writes the files itself: a PNG with only `IHDR`, `IDAT` and `IEND` (a browser's encoder may add its own chunks:
  Firefox an id, WebKit a colour profile) and a one-page PDF 1.4 of the same pixels (`DeviceRGB`, `FlateDecode` through
  the browser's `CompressionStream`; no info dictionary, id, link, script, font or metadata), the page the image's size
  at 0.75 pt a CSS pixel. A browser without `CompressionStream` is offered the PNG alone. The file is saved from memory;
  nothing is uploaded.
- **Proved** in Edge, Firefox and WebKit (standing in for Safari, which is unverified), Chrome on Android and the
  launcher's WebView, against each browser's own screenshot of the frame, with no request while drawing: the ticket's
  probe; and the built sheet, at both widths and both tabs of a page with a canvas, in Edge, Firefox and WebKit. Not
  offered in the launcher's reader in this milestone.

## 11. Studio

[Studio](studio.md) adds persisted full-screen drafts and host-owned typed selections. `open_studio`, `dashboard_controls` and `dashboard_action` are internal commands sent by the new tools through the same screen queue and acknowledged by the active browser. They are not arbitrary new `control_screen` actions. Studio follows the tab already holding `rhythm-of-life.screen:<id>`, so background tabs do not compete to validate drafts. The app facade multiplexes `app_studio` through `POST /api/screens?studio=1`, preserving the existing origin, authentication and viewer boundary and the hosted function count. Existing screen actions and saved dashboards keep their behaviour.

### Disposable test dashboards

A harness can set `test: true` when creating a dashboard with `save_dashboard`. The mark is visible in `list_dashboards` and persists across versions and restores. A person with permission to change the dashboard can switch **Test fixture** on or off in Dashboard settings. Existing dashboards start unmarked.

For a marked fixture, `delete_dashboard` accepts the dashboard ID alone. For other dashboards, ask the person in chat using its current title and pass that exact title after confirmation. An explicit mismatched title is always refused. A successful deletion records the dashboard ID, title, mark, actor and time. Log entries survive deletion.


## Settings and Dashboards

The top-bar gear opens `#/settings`. Each section has an address. Sources shows diagnostics, observation and
retrieval times and sync controls. Connections manages accounts and T3. Sharing, right after it, lists the shares of
dashboards with people outside the household, or says what turning sharing on needs ([sharing.md](sharing.md)). Home &
this screen groups layout, Home and its previews. Display groups motion and sky visibility. This device offers
installation. Models, Connections and Sharing appear on live installations. The source strip opens Sources directly.
With `sharing.enabled` on, a dashboard's gear menu in the reader also holds Share, beside Allow edits; the launcher
reader and Studio never show it.

Dashboards at `#/dashboards` searches saved titles, descriptions and projects. Open a result at
`#/dashboards/<uuid>`, and others beside it (below). Browser Back returns to the list. The URL and scroll offset can
survive a reload. On a phone Memories (`#/memories`) and the sky (`#/sky`) have addresses too; on a desktop those open
the explorer, which holds both.
Free-text searches and unsaved fields stay in memory. Hiding pauses private reads behind the privacy curtain.
On return the shell checks access and refreshes data in place. Offline or lost access clears private data.

**The launcher's reader** (`launcher.html`, `launcherPage.tsx`) keeps an open page instead. Each page has a task and a web
view of its own in Android (`OpenPages.kt`, `ReaderActivity.kt`), and once its first household check passed, hiding it,
losing the signal and coming back neither cover nor unmount it, so the dashboard's frame, scroll, tab and open ticket are
there at once. Hidden or offline only pauses its reads (`stays` on `useHealthRefresh`, `useDashboards`, `useInsights`,
`useKnowledge`, `useDashboardVersion` and `DashboardView`; the browser app never sets it). Each return, and the signal
coming back, checks the household behind the page and reads its data again. Data a failed read leaves in place keeps the
time it was read. `checkInstance()` tells the answers apart:

| The check | An open page |
|---|---|
| read, same login | stays, with new data |
| access refused, not a live household, another read scope or login | is cleared at once; the native reader closes every open page |
| nobody answered (no signal, a timeout, 408, 429, 5xx) | stays, and is checked again |

The page says once, on its document's root, when it shows what it was opened for (`data-rhythm-drawn`, `launcherDrawn.ts`):
the dashboard's own page has drawn its first delivery, or the sky, Memories or a star shows its content, or the page has a
failure and its button to show. The rule reads the page itself, so a view in the launcher only has to say what is still
opening with `aria-busy="true"`. The native reader asks for the mark with a fixed query and takes its cover away then. Until
then the page's last picture stands in front when there is one (`OpenPages.picture`). A page that is there and never says
it is shown after 8 seconds, and one of an install without `returns` in `launcher-companion.json` as soon as it is there.

A page there that leads to another dashboard, or a dashboard that leads to a star, does not show it in its own place: it asks
the launcher for a card (`launcherCards.ts`) and stays as it is. It asks by opening
`launcher.html?open=1#rhythm-launcher=<dashboard or star>:<id>` in its own window. The launcher takes that address when a tap
on the page asked for it, never loads it, and opens the card or brings it forward as it was left (`askedTile`, `openAsked`).
A star opens in the sky's card. The launcher says that it does this in the address it gives its page, `cards=1`, as
`openOriginal=1` says that it opens originals; in a launcher that doesn't say it, the page shows the dashboard or the star in
its own card. So does a star whose read took so long that the tap no longer counts.

Before the first check passed, every answer but "read" shows no data. The native reader makes the same check itself, and
covers the page for an answer that is not the household's.

A page can also lose its web view and keep its card: more are loaded than the phone has room for (`OpenPages.makeRoom`: the
three used last always stay), the renderer all of them share ended, or Android ended the process. It loads again when its
reader is next seen, behind its last picture (`PagePictures.kt`) and with the same check beside it. A dashboard opens at its
`launcher.html#rhythm-launcher=dashboard:<uuid>` address, with `&return=1` after it, and comes back where it was left (10.9,
Place); an install that doesn't say `returns` gets the plain address. The picture stands for 25 seconds at most; then the
reader says what keeps the page. Without signal that is the signal, and the page loads once there is some. A first check nobody answers keeps the place and the mark for Try again or the signal coming back; an
answer that clears an open page forgets every place.

While no screen of the launcher is visible, the timers of its web views stand still (`WebView.pauseTimers`, one switch for the
whole app). While Home or another page is in front, a page that waits is hidden: no frames and no reads, and its own timers
at most once a second.

For a T3 return, tab storage holds only the attempt id, row and deadline. The app strips the callback query
before bootstrap and the engine checks the registered return address, state, issuer and PKCE. See
[Agent sessions](agent-sessions.md) for approval and the manual fallback.

### Dashboards side by side

Up to three dashboards open at once in the Dashboards reader, so two can be read and used together (Agent Team beside
Projects). It is this device's own arrangement: nothing reaches the engine, and no dashboard's saved layout changes.
A phone (`(max-width: 760px), (max-height: 500px)`) has no panes, tabs or Open beside: it keeps up to six dashboards
open, one in sight, with a bar to move between them ("One place per thing on a phone", next). What follows is every
wider window, a narrow one that draws tabs included.

- **Open beside.** An open dashboard's controls start with Open beside, which unfolds the saved dashboards not open yet
  in place under the pane's title (no popup; a search when there are more than six; Escape folds it away). The one
  chosen opens in a pane just to the right. Each pane has its dashboard's title, the controls a dashboard has in the
  reader (full screen, the gear menu with Allow edits and Share) and, with more than one open, a close control. A
  dashboard is open in at most one pane.
- **How many fit** (`app/src/panes.ts`, pure functions with tests in `app/tests/panes.test.ts`). The reader is the app
  below its top bar, gutters included. Two panes fit from 900 px of it and three from 1400 px, and a pane is never drawn
  narrower than 360 px (starting values, to tune). One dashboard draws as the reader always has, across the reader's
  whole width like the panes (the list of dashboards keeps its reading width), so a page that sets things side by side
  when it has the room, such as Projects' ticket panel from 900 px of its own width, does so on a desktop. More draw
  side by side while they all fit, else as tabs across the top, one shown at a time (a window wider than a phone but too
  narrow for two). Open beside is offered while one more fits side by side, and where only one fits, up to three tabs.
- **Widths.** A bar between two panes resizes them: drag it with a mouse, a finger or a pen (a finger gets 44 px across
  it), or focus it and use the arrow keys (Shift for bigger steps), Home and End. It is a `separator` with its value as
  the left pane's share of the two. While it is dragged no frame takes the pointer. Widths are shares of the reader: a
  new pane takes an even share and the others share the rest as they were, a closed pane gives its room back, and a
  pane whose dashboard was replaced keeps its own. The widths of each set of dashboards, in order, are kept on this
  device (`localStorage["rhythm-of-life.pane-widths"]`, the twelve sets used last, by their opaque ids).
- **Frames load once.** Every pane keeps its sealed frame for as long as its dashboard is open there: resizing,
  switching from side by side to tabs, choosing a tab, opening or closing another pane and full screen never load a
  page again. The panes keep one order in the document in every mode, and a tab not chosen stays drawn at the same size,
  out of sight (`visibility: hidden`, `inert`), so its scroll, an open ticket and words being typed are as they were. It
  reads no tilt while out of sight (PageFrame's `away`).
- **The address.** `#/dashboards/<id>+<id>+<id>`, left to right (`places.ts`); an id twice, or more than three (a
  phone's address names up to six), is read as each once and the first three. Opening one beside, closing one or replacing one is one step in the browser's
  history: Back closes the pane opened last (or reopens one closed) and Forward does it again, as for one dashboard. A
  reload brings back the panes in order with their widths, and the pane last used (drawn as tabs, the one that showed).
- **The pane last used.** A press or focus in a pane, its page's frame included, or a tab chosen, makes it the pane
  last used; opening one beside makes the new one. A press in a page's frame is read from the window's `blur`, at once
  and a task later, so a page that reads tilt, whose frame gives the focus back to the app right after (10.9, Tilt),
  still counts. A screen reports it (section 5), and `open_dashboard` at Dashboards
  with dashboards open acts on it: a dashboard open in a pane is shown there, any other opens in that pane in place of
  its own; anywhere else `open_dashboard` opens the explorer's reader as before. `full_screen` with no dashboard named
  shows it, and Undo brings back the panes as they were.
- **A page's mark.** A mark on a pane's page that names a saved dashboard (`openStar`, Focus in 10.9) shows it where it
  is open already, in its own pane, which takes the focus the page named and the keyboard focus on its title, and the
  pane the press came from stays as it is; a dashboard open in no pane opens in the pane the press came from, in place
  of its own, as with one dashboard. Pressed again for the same ticket, the pane's page is asked again (`focusAsked`
  one higher), so Projects 8 opens that ticket's panel again, with nothing loaded again; Projects 7 does not.
- **A star shown on its board.** A mark that names a star and the saved dashboard that shows it
  (`rhythm.openStar(star, {beside: that dashboard's star})`, 10.9 Focus; Agent Team's Open the ticket and Ticket
  links name the ticket and the Projects board) is a mark naming that dashboard at the star, as above: with that
  dashboard open in another pane, the ticket's panel shows in the board's pane, again on each press, and the pressing
  pane stays as it is; with it open in no pane (one dashboard, or others beside), the board opens at the ticket in
  the pressing pane's place, and Back returns to what was there.
- **Full screen** with dashboards open is the whole view filling the screen: every open pane, side by side at the
  shares it had, with the bars between them (still resizing), or drawn as tabs, the tabs and the one shown (the tabs
  still choose), over the app's top bar, each pane with its own frame as it is (an open ticket, words being typed, its
  scroll): nothing moves a frame in the document, so no page loads again. One Full screen for the view: each pane's
  Full screen control does it, and while it holds each reads Exit full screen (keyboard focus on the one in the pane
  last used, the one pressed); the link back to the list, Open beside and close are out of reach. A placeholder keeps
  the view's place (alone, its height), so leaving (Exit full screen in any pane, Escape, Back) puts the view back at
  the widths it had, the tab it showed and the place at its scroll, keyboard focus on the Full screen control of the
  pane last used. It is App's full screen (section 8: its history entry, Escape and Back, what the screen reports,
  Undo) of the dashboard in the pane last used, or of the one `full_screen` names when that one is open here, drawn in
  place instead of over what is open; a full screen of any other dashboard, and any full screen while a view is open
  over Dashboards, draws over what is open as always (FullScreen). A page's mark in full screen keeps it: a dashboard
  open in another pane shows there, and one open in no pane takes the pressing pane's place, full screen still.

### One place per thing on a phone

A phone is the app where `(max-width: 760px), (max-height: 500px)` matches (`openPlaces.ts` `phoneRule`, the one rule the
app's phone layout has always had). There each thing has one place, and what was open stays open: every dashboard opened,
Memories and the sky, one in sight at a time, with a slim bar under it to move between them. Like the panes it is this
device's own: nothing of it reaches the engine. `App.tsx` holds what is open, `openPlaces.ts` has the rules as pure
functions (tests in `app/tests/open-places.test.ts`), `PhoneBar.tsx` draws the bar, and `app/tests/phone-places.test.tsx`
has the whole app on a phone.

- **What opens where.** A dashboard opens as one of the open ones from anywhere: a Home card, the bar's list, a mark on a
  page, the sky, a screen command. One open already is shown as it was left, never a second time and never in a panel or a
  reader over something else. Memories and the sky are one open place each. "Open in Memories" on a star shows Memories at
  that memory, starting the view again there, as on a desktop. What a star's panel reads besides (a note, a document)
  stays in the sky. How Memories itself is laid out on a phone is in
  [design-system.md](design-system.md#memories-on-a-phone).
- **The bar.** 48 px and the safe area at the foot of the screen, under every dashboard, Memories and the sky, full screen
  included, and never at Home's own sky, in Settings, over a panel or on a desktop. It has the name of the one shown in the
  middle, the one opened before it on the left and the one after it on the right, each cut with an ellipsis. Sliding along
  it follows the finger, both pages with it; letting go past a third of the width, or with a flick, moves one place, less
  goes back, and at either end it gives a little and stays. A tap on a side name moves the same way. It takes only gestures
  that start on it, so a page keeps every swipe of its own. With reduced motion nothing moves and the next page simply
  appears. The order is the order they were opened, and using one never changes it.
- **The list.** The middle name unfolds it in place above the bar, to about two thirds of the screen and scrolling in
  itself: no popup, nothing dimmed. First the open ones, the one shown marked, each with a close control; then Memories
  (while the engine serves it) and Search, and every other saved dashboard by name; and Home, always in view at its foot.
  Search is the sky with its field ready to type. Closing the one shown shows the one after it, else the one before it, else
  Home. Back folds the list first, and so do Escape, the middle name and a tap beside it.
- **Six at most.** One dashboard more closes the one used longest ago (one the address named but nobody looked at first).
  Memories and the sky are beside the six and never closed for room. A dashboard deleted since is closed once the engine's
  whole list says so; the one in sight says it itself.
- **Frames load once.** Moving along the bar, choosing in the list, closing another, Settings and Home never load a page
  again. Everything shown this visit stays in the document, in an order of its own (by id) that nothing changes; out of
  sight it is `visibility: hidden` and `inert` at the same size, so its scroll, an open ticket and words being typed are as
  they were. It is at rest there: its app parts pause, it reads no tilt, and its feeds are not read (`useDashboardVersion`'s
  `resting`); shown again, it reads at once what was due meanwhile. One that only the address names is loaded when it is
  first shown.
- **Home.** Home's own sky stays a view of its own, with no star chosen on it; a star pressed there opens the sky at it.
  This phone's Home dashboard (section 8) is always one of the open ones, first along the bar unless it was open before it
  became Home, filling the screen, with no close control, and it does not count toward the six. Its exit shows Home's sky.
- **Back and the address.** All the open places share one history entry over Home, so Back goes Home whatever was moved to,
  and one full screen or the unfolded list is one more entry above it. The address is `#/dashboards/<id>+…` with every open
  dashboard in order while one is in sight, `#/memories` or `#/sky`. The history entry also keeps what is open and which
  one showed, as opaque ids and those two words, so a reload, or a phone's browser that dropped the tab, comes back to it.
  It is Home's entry too. An address from elsewhere opens what it names beside what is open.
- **Commands** (sections 2, 5 and 8). `open_dashboard` shows its dashboard among the open ones, `open_star` and `search`
  the sky, `full_screen` with none named the one in sight; moved along the bar, a full screen stays one. A screen reports
  the one in sight and never the others, so an engine that knows three panes reads what it always has. Undo shows what was
  in sight and opens again a dashboard the command closed for room, where it was.
- **The keyboard and a screen reader.** The bar is a navigation landmark, "Open pages". Its middle button says the name,
  which of how many it is, and whether the list is unfolded; the side buttons say Previous and Next with the name. Moving
  along leaves the keyboard on the bar and says the place aloud; a row chosen moves it to the heading of what opened; a row
  closed, to the one that took its place. Every target is 44 px or more.
- **`--phone-bar`** (`index.css`) is the room the bar takes: its height and the safe area on a phone, 0 anywhere else. It
  stays that at Home and in Settings, where no bar shows, so nothing behind them is laid out again. Whatever a phone draws
  down to its foot ends above it.
- **Crossing the rule.** A window made narrow, or a folding phone opened, keeps what is in sight: a phone's dashboards
  become the first three panes (the one in sight among them), Memories and the sky the explorer, and back.
- **The launcher** draws a bar of its own outside the page, so in its web view the app draws none, `--phone-bar` is 0 and
  one page shows at a time. `launcher.html#rhythm-launcher=place:memories`, `place:sky` and `place:search` open Memories, the
  sky, and the sky with its search field ready to type, beside `dashboard:<uuid>`. `launcher-companion.json` names the ones
  this app opens under `places`; an app from before has no such key, and the launcher offers none of them there.
