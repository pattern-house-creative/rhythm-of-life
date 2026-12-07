# Dashboard sharing, inside

How a person gives one dashboard, live, to named people outside the household, read-only unless they let that share's
guests make the page's own changes ([Guest changes](#guest-changes-migration-125)), and how each part keeps it to that. What it protects and what it does not is in [../security.md](../security.md#the-guest-door-dashboard-sharing);
turning it on is in [../operations.md](../operations.md#sharing-a-dashboard-with-people-outside-the-household) and the
[Cloudflare recipe](../../deploy/exposure/cloudflare/README.md#sharing-a-dashboard); the wire formats are
[contracts/README.md](../../contracts/README.md) 2.2 (`app_sharing`) and 8 (`POST /share`). Every person, email and host
here is made up.

## The parts

A guest signs in with Cloudflare Access and opens the guest page. The share container forwards reads
to the engine’s `POST /share` endpoint. The engine checks the guest, share and confirmed version.
For eligible pages it accepts declared writes only while both **Allow edits** and the share’s
**Guests’ changes** switch are enabled. Confirming a newer version resets the guest-change switch.

The household app can use a shared view or individual sign-in. It manages invitations, approved versions,
changes and history through `app_sharing`. The separate guest endpoint exposes only the invited share.

| Part | Where | What it holds |
|---|---|---|
| settings | `sharing` in `rhythm.yaml`, `Core/Sharing.cs` (`SharingSettings`) | `enabled` (off on every install), `address`, `team`, `audience`, `days`, `maxDays`, `cloudflare {account, policy}` |
| tables and rules | migrations `122_dashboard_sharing.sql`, `125_guest_changes.sql` | shares, the people on them (each a `guest` login with no token), an add-only history; the owner's and the door's functions; the version hold; the delete trigger; guest changes' switch, requests and Undo trigger (125) |
| owner tool | `Core/Mcp/AppSharing.cs` (`app_sharing`) | Share and Settings > Sharing, for the app's own login and, with signing in on, a signed-in adult's own session (migration 126) |
| the door's route | `Core/Mcp/ShareEndpoint.cs` (`POST /share`), `Core/AccessTokens.cs`, `Core/ShareReads.cs` | the guest's three reads and their write, the Access token check, the guests' pace |
| allow-list sync | `Core/ShareAccessSync.cs` | one Cloudflare Access policy's include list, kept matched to the shares |
| share container | `app/share/`, the `share` stage of `app/Dockerfile`, `deploy/compose/share.compose.yaml` | a small server and the guest page; one token; no data |
| app | `app/server/sharing.ts`, `app/src/ShareSheet.tsx`, `SharingSection.tsx`, `ShareNotes.tsx`, `sharing.ts`, `sharingStore.ts` | the Share item and sheet, Settings > Sharing, the first-open note |

## Off is nothing

`sharing.enabled` absent, empty or `off`: `Engine.ShareRoute` is null, so the door (`Perimeter`) answers `/share` as an
unknown route; `AppSharing.On` is null, so `app_sharing` is neither listed nor taken (403, as for a tool the role does not
have); `ShareStore`, `AccessTokens` and `ShareAccessSync` are not registered; the app hides Share and its server answers
`{enabled: false}`; the share container refuses to start. The tables and the two roles exist from migration 122 on, empty.

## Shares, people, history (migration 122)

- `dashboard_shares`: one dashboard (`dashboard_id`, set null when it is deleted), `title`, `from_name` (who it says
  shared it), `approved_version`, `kept_version`, `shared_by` (the app login), `ends_at`, `ended_at` and `ended_why`
  (`ended` by a person, `deleted` with its dashboard, `restored` by a backup's restore). A share is never deleted.
- `dashboard_share_people`: each email (lower case) with its own `guest` login (`principals.role = 'guest'`, a token hash
  of random bytes nobody keeps), `added_at`, `removed_at`, `first_opened_at`, `last_opened_at`. Removed and added again is
  a new row and a new login.
- `dashboard_share_history`: add-only (a trigger refuses update, delete and truncate): `made`, `person_added`,
  `person_removed`, `first_opened`, `opened` (at most hourly a person), `end_changed`, `version_held`,
  `version_confirmed`, `version_kept`, `ended`; `snapshot_made` (migration 124): a still snapshot of the dashboard
  saved in the app while the share has not ended, with `{title, version, format, width}` (the version's title, `png` or
  `pdf`, `phone` or `desktop`), never the image: it never leaves the person's device; and from 125 `changes_on`,
  `changes_off`, `change_begun` (a guest's Sheet or Doc change, named before Google is asked), `changed` (a guest's
  write) and `change_undone`. 125 rebuilds the event check from the events it already allows, so an event another
  migration added before it (124's `snapshot_made`) stays allowed.

All three, and 125's `dashboard_share_writes`, are in `checked_tables()`: the engine's login reads them and changes them
only through the functions, which check the caller first: each that writes opens with `principal_has_role` for its one
role (`app`, or `share-door`), as `EngineLoginTests` holds every definer that writes a checked table to; the two triggers
below, and 125's Undo trigger, write only for the row that fired them.

- **The owner's** (`share_owner`: the app's login with no person, enabled, or since 126 a signed-in adult's session, an `app`
  login bound to a current person within its 30 days, never a screen's; each answers only shares whose dashboard's subject
  the caller reads, `share_visible`, every one with memory scopes off): `share_make` (one share not ended per
  dashboard, of exactly the version the Share sheet showed, which must be one of the dashboard's; 1 to 20 people; each
  version already newer is recorded held), `share_add`, `share_remove`, `share_end`, `share_change_end` (also
  opens a share past its end again, unless the dashboard has a newer one), `share_confirm` and `share_keep` (only the
  dashboard's newest version), `share_list` (live and waiting first, then those ended in the last 30 days),
  `share_history` (from 125 `share_history_page`: 100 entries at a time, newest first, before the entry a cursor names,
  and only one email's entries when asked, so every entry stays reachable however many follow it), `share_notes` (first
  opens since a time), and `share_snapshot` (124: notes a snapshot saved in the history of the dashboard's share that
  has not ended, if there is one; a version not of the dashboard, or a format or width not one of these, is refused).
  A refusal a person can act on is SQLSTATE 22023, P0002 or
  55000 with words to show (`ShareRefused`); a wrong caller is 42501.
- **The door's** (`share_door`: a share-door login, enabled and not expired): `share_door_list(email)` and
  `share_door_open(share, email, op)`. The latter answers null for an unknown share or one that does not name the email
  now (never, or removed): the endpoint gives both the same 404. A share that names the email and is ended, past its end
  or without its dashboard answers `ended` with who shared it. Otherwise it gives what the engine reads: the dashboard,
  the approved version, the reader (the sharer’s tokenless reader for an adult’s share with personal scopes on, otherwise
  the household app login, as described in step 6), the title, from, the end, the controls for a view, and records a
  view's open.
- **`share_guest_emails()`**: every email on a live share, for the allow-list sync.

### Which version a guest reads

Guests read the approved version alone: the one the person saw when they shared, or the one they confirmed since. Every
newer version, whatever it changes, waits for a person: a new page, a new title or new controls as much as a new feed or
star, since a page an AI client writes can show guests anything its client read elsewhere. A trigger on
`dashboard_versions` writes `version_held` to each live share of the dashboard at every new version (and `share_make`
writes it for each version already newer than the one shared). The share then reads `waiting` until a person confirms the
newest version (it becomes the approved one) or keeps the approved one (`kept_version`: no longer waiting until a newer
one). `share_version_changes(dashboard, from, to)` says, for that person, what the waiting version changes: `page`,
`title` and `controls` (true when they differ), the `feeds` it adds (each feed whose reading, the feed with its name left
out, no feed of the approved version has) and the `stars` it adds. Arranging the newest version's layout in place (a
screen moving its parts) changes no version: guests see only the kinds and places of the parts, never what they show.

### A restore

A restore's quarantine (`engine/backup/restore-quarantine.sql`) ends every share not ended yet (`ended_why = restored`,
history `ended` with why "restore") and disables every guest's and the share door's login with every token, so an old
backup never brings back a share or a person ended or removed since. The shares and their history stay; a person shares
again, and the operator makes the share door a new token.

### Deleting a dashboard

A trigger before a dashboard's delete ends its open shares (`ended_why = deleted`, history `ended` with why "dashboard
deleted") and disables their guest logins; the foreign key then sets `dashboard_id` null. The shares and their history
stay, greyed in Settings for 30 days.

## Household dashboard shares

With memory scopes on, the owner can share one version with the Household. The share stores the layout shown
at confirmation. Rearranging that version changes the owner's copy. Sharing a newer version publishes its layout.
Household readers see only map focus stars and dashboard cards they can read themselves. A dashboard read through
its Household share cannot be placed in a corner yet.

When someone moves a Household dashboard into Private, the app shows how many live guest shares will end.
The move checks that count again and records each ended share and the mover in the share history. A guest
share made by that same adult continues with its original reader. A dashboard that writes another subject's
log and the Projects board used by dispatch stay in the Household.

## A guest's read, step by step (`POST /share`)

1. The door: no `Origin`, a known `Host`, the share-door token (`Database.Authenticate` never admits a `guest` login),
   and the role: `/share` is the share-door role's alone, and that token is refused on every other route (`403`).
2. The body: exactly `{op: list}`, or `{op: view|feeds, share: <uuid>}` (`ShareEndpoint.Read`).
3. The Access token from `Cf-Access-Jwt-Assertion`, checked by `AccessTokens`: RS256 with a key of the team's certificate
   list (fetched over https, kept an hour, fetched again for an unknown key id at most once a minute), `iss` the team's
   address, `aud` the application's tag, `type` app when given, not expired or early (a minute's leeway), lasting at most
   a day and five minutes, and an email. No accepted token: 401 `not_signed_in`.
4. The guest's pace (`ShareReads`), checked without counting: 240 reads of one share and 600 of all their shares in ten
   minutes for each verified email, and 1200 a share among all its people, else 429 `too_many_reads` with `Retry-After`.
   A dashboard with an Agent Team or sessions feed reads about 45 times in ten minutes in one tab, so a guest with it
   open in several tabs and devices stays well under. Its keys are kept in memory, at most 10,000; full, a new one is
   refused rather than an old one dropped.
5. The share, for that email (`share_door_open`): 404 `not_shared`, 410 `ended`, or what to read. A read is counted only
   now, once the email is proved on a live share (a list, once it names at least one), so a refused read costs nothing.
6. The guest reads the approved version as the person who created the share (`dashboard_shares.shared_by`).
   With memory scopes on, an adult's share uses their tokenless reader, including for a Household dashboard.
   The household view's shares and all shares with scopes off use the household app login. A screen cannot supply
   that reader. `view` reads its page, title, controls and the
   kinds and places of its layout's parts (no focus, no card's dashboard); `feeds` reads its stored feeds with
   `DashboardFeeds`, under the app's size limits, once for every guest of the share asking within five seconds (a copy
   each, in the engine's memory only; a read answered that way is not counted). `GuestFeeds.Strip` then takes out every string that is a web address (http or
   https at its start, case aside), as a member's value or an array's item, at any depth, and any string under `link`,
   `url`, `href`, `sourceUrl`, `source_url` or `deepLink`: no session's, thread's, document's or calendar's address
   reaches the page. An address inside prose stays, as text.
7. Every answer is `no-store` (the door sets it for every route).

Nothing is copied or kept outside the engine: the share container forwards and forgets, and the engine's five seconds of
folded reads are in its memory only.

## Guest changes (migration 125)

Off on every share. A person may turn on, for one share, that its guests make the dashboard's own declared writes (the
log entries, Sheet cells and Doc text its page already offers the household), through the same declared-write path, each
change recorded as the guest who made it. The engine decides all of it, at every write; the share container forwards.

**The switch.** `dashboard_shares.changes_version`: null is off; otherwise the approved version whose writes a person let
this share's guests make. It holds only while that version is the one guests read, so confirming a newer version (whose
writes may differ) turns it off until a person turns it on again for that one. `share_changes(principal, share, version,
on)` is the app login's alone (as every owner function: `principal_has_role` with `app`, then `share_owner`): off always
works and writes `changes_off`; on needs a live share, `version` equal to the approved one (the one Settings showed), no
problem (below) and the dashboard's Allow edits covering exactly that version's writes, and writes `changes_on`. No AI
client, reader, shared screen, capture or hook login can call it, and the share door can't either. `share_json` gains
`changes`: `{on, forVersion, writes: [{name, kind, log, star, title}], problem, editsAllowed, unsettled, unsettledCount}`.
`unsettled` names the guests' Sheet and Doc changes of the last 30 days that aren't settled, newest first, at most 20
(`unsettledCount`, how many in all): `{email, name, kind, file, askedAt, outcome}`, where `outcome` is `pending` (still
being made) or `unknown` (sent to Google with no answer back, or its record failed, or still pending two minutes after it
was asked, well past the engine's own deadline).

**Which writes a guest may make** (`share_changes_problem`, checked when the switch is turned on and again at every
write): every declared write of the version must be a `log` (but not one of agent work's `t3-` logs, the dispatch log
`t3-work-dispatch` and the old Good to go log among them), `sheet` or `doc` write, and the dashboard must not be the Projects
board dispatch uses (`dispatch_settings.board`). A `session`, `team` or `action` write anywhere on the page refuses the
whole page, so Agent Team, Projects and any page that starts, stops, steers, approves or answers agent work, or acts on a
connected account, is never a guest's to change. Its words are what Settings > Sharing shows instead of the switch.

**A write** (`{op: write, share, request, name, change}`; `ShareEndpoint.GuestWrite`), step by step:

1. As a read: the door, the body (exactly those five members: `request` a UUID the guest page makes for this one change,
   `name` a declared write's name, `change` an object; the body at most 64 KiB), the Access token's email.
2. The guests' write pace, checked without counting (`ShareReads`): 60 writes a guest and 300 a share in ten minutes, else
   429 `too_many_writes` with `Retry-After`.
3. The check (`share_door_write`, which writes nothing): the share names the email now (else 404 `not_shared`) and is
   live (else 410 `ended`); the person's guest login is enabled; a request this guest asked before answers what it
   answered then, marked `replayed` (`reused` when that id was another change: its name and change hash, `ask`, differ;
   `pending` while a Sheet or Doc change is under way or its outcome was never learnt). Then, in order, refused with
   `{ok: false, code, reason}`: `changes_off` (the switch is off, or was turned on for another version), `not_allowed`
   (the problem above), `not_declared` (the version guests read declares no write by that name; a newer version's
   writes are not theirs until a person confirms it), `edits_off` (the dashboard's Allow edits no longer covers that
   version's writes). Otherwise it answers the write's kind, the guest's login and the reader (the share's reader, as
   a guest's reads are made, determined from the sharer).
4. Counted, now that it is proved: the guests' pace, and `engine.writeLimit` for the guest's own login when it is on.
   Then every text in the change, its members' names and values at any depth, is checked once
   (`DashboardWriter.Clean`): half of a character (a lone surrogate such as `\ud800`, which JSON can carry and the
   engine can't read or store) or a control character other than tab and line breaks is refused ("not one this page's
   write takes") before anything starts: nothing pending, nothing in the history, a log note's as a Sheet's or a Doc's.
5. The change, as the share's reader, through the dashboard writers, each of which checks the declaration, Allow
   edits and (with memory scopes on) the dashboard's scope again. Both functions first lock the share's row (`FOR
   SHARE`) and then check it all again, so the owner's off, Remove and End (which lock it to change it) wait for a write
   under way, and the write after them is refused:
   - a **log** entry (`DashboardWriter.LogEntry`'s rules) is written whole in one transaction by `share_door_write_log`
     using the same checked log-entry writer as the app;
   - a **Sheet or Doc** change is begun by `share_door_write_start`, which checks the reader's write scope and the
     dashboard's declared write and keeps the request
     `pending` with the declaration and subject it was allowed under, and adds `change_begun` to the share's history
     (the guest's email, the write's name and kind, its file's title and the request) in the same step: every change
     begun is named before Google is asked, whatever happens next. The engine then makes it at Google, on its own
     deadline (`ShareEndpoint.ChangeDeadline`, 30 seconds), never a token tied to the guest's request, with the Drive
     adapter's own checks: a Sheet value with a control character other than tab and line breaks is refused before
     Google is called (for the household's writes too, which `Clean` checks the same way), and the staleness check comes
     first (the page's `revision` must
     still be the file's, so of two guests changing the same cell from the same read the second is refused and nothing
     of theirs is written). Then `share_door_write_record` records it on a deadline of its own (`RecordDeadline`, 10
     seconds) against the declaration kept at start, without asking Allow edits again: the change is made, so it is
     recorded even if the switch, Allow edits or the person went since, and its Undo works. A change refused before it was
     sent, or that Google answered it did not make, is kept as refused by `share_door_write_failed`: anything that fails
     before the change is sent (the declaration, the star, the adapter's own reads, text it can't read) is refused, never
     unknown (`DashboardWriter.Ready` is everything before the adapter; the Drive adapter turns any failure while nothing
     is sent into a refusal). A change sent with no answer back (a timeout, a dropped connection, an answer after the
     deadline) or answered with Google's own failure (a 5xx, or 408) is never "nothing was written": `share_door_write_unknown` keeps it
     pending and marks it `unknown_at`, the guest is answered `unknown`, and Settings lists it with the file and the
     guest. One whose record fails is kept the same way and answered `unrecorded`. Neither is made again.
6. `share_guest_written`: the dashboard's write is re-attributed to the guest's own login (`written_by`), the request is
   `done` with its answer, a log entry's resource is marked `by: guest` in its metadata (the log feed then gives
   `by: "guest"` on that entry, and `dashboard_data`'s description tells AI clients it is an outsider's words), and the
   share's history gets `changed` with the guest's email, the write's name, kind, summary and id. The guest is answered
   `{ok: true, write: {name, kind, summary, writtenAt}}`, with a summary of the guest's own in fixed words that name no
   file, tab or log ("Set B2", "Added a row", "Added to the end", "Rewrote a section"; for a log entry "Added a number",
   "Added a check-off" or "Added a note"): never what the change replaced, nor any id. The engine then drops the folded feed reads it keeps for that share (`ShareReads.Changed`), and
   only that share's, so the guest's next read of its feeds shows the change instead of the read folded before it.

What a guest is told when a change isn't made is one of a few fixed sentences (`GuestRefused`), never an adapter's or
the database's own words, which can name the install's Google set-up or a file: not allowed now, not one this page's
write takes, can't be made right now, couldn't be made, the file changed since the page read it, not known whether it
reached the file, or made but not recorded. The engine's own refusals at step 3 keep their words, which name only the
share's state, but `not_allowed`: why a page's changes are never a guest's (agent work, a connected account, dispatch's
board) is Settings > Sharing's alone, and the guest is told the change isn't allowed now.

**Each request once.** `dashboard_share_writes` keeps every request by the guest's login and the page's id (its primary
key), with a SHA-256 of the write's name and change as asked, its state (`pending`, `done`, `refused`), its write and its
answer. The log and Sheet/Doc functions take a transaction lock on the request's id before checking, so the same request
sent twice at once waits for the first and then answers as it did: one change, two answers, the second `replayed`.

**Undo and history.** The owner undoes a guest's change as one of their own, with the same Undo: `undo_dashboard_write`
checks who may undo, never who wrote it. A trigger, `dashboard_share_change_undone`, then adds `change_undone` to that
share's history with the guest's email. An AI client's `dashboard_history` lists the change marked `by: "guest"`
(`dashboard_write_json`, replaced by migration 125): its `after`, a log entry, Sheet values or Doc text, is an outsider's
words, and the tool's description says so, as `dashboard_data`'s does for a guest's log entry; no guest's email or login
reaches it. A Sheet change's `before` is read once, as entered (`spreadsheets.get` with `userEnteredValue`), which tells
a formula from text that only starts with `=` in the same answer, so no change landing between two reads can make one
look like the other; Undo sets each cell back as what it was (`updateCells`: text as text, a formula as a formula, a
number, true or false, or empty), so text never comes back as a live formula (the household's own Sheet writes share
this path). A change recorded without `formulas` takes its text starting with `=` for a formula, as before.

**Off, removed, ended.** Turning the switch off, removing the person, a share past its end or ended, the dashboard's
Allow edits off, or a newer version confirmed: the next write is refused at step 3, and reading goes on as before
(removed or ended stop reading too, as ever). The guest page learns whether to offer changes with each view
(`share.changes`, true only when every condition holds for that email); every write is checked again whatever it was told.

## The owner's side (`app_sharing`)

`AppSharing.Allowed` checks each op's exact members and ranges before any work (`make` names its `version`, the one the
sheet showed; `changes` takes exactly `share`, `version`, the one Settings showed, and `on`, a boolean); `AppSharing.Call` turns `days` or `ends`
into an instant within `sharing.maxDays` (a picked date's end of day counts as that day), calls the owner's function, adds
each share's `link` (`<address>/s/<id>`), and kicks the allow-list sync after any change. `status` also says how the
allow-list stands (`off`, `ok` or `failing` with a reason). `snapshot` (`dashboard`, `version`, `format`, `width`) answers
`{recorded}`: true when the dashboard's share noted it, false when the dashboard has no share now (nothing noted). It
is a write, so the app's server never sends it twice.

No AI client has a share tool. With sharing on, `save_dashboard`'s answer on a shared dashboard says the new version is
held from its guests until a person confirms it (`shared`): it never says guests see it. `delete_dashboard`'s says its
shares ended (`sharesEnded`); their descriptions say so.

## The allow-list sync (`ShareAccessSync`)

A hosted service, registered only while sharing is on. It runs a minute after start, three seconds after a change, and
every ten minutes. Without `sharing.cloudflare.account` and `policy`, or without `secrets/adapters/sharing_cloudflare_key`
(an API token limited to Access: Apps and Policies Edit), it does nothing (state `off`).

That token could change every Access application and policy of the account, the one guarding the household's own app
included, so before any change each pass proves the policy is the share's alone, and changes nothing otherwise (state
`failing`, with what to fix): the policy is a reusable (`reusable: true`) Allow policy; listing every Access application
of the account, page by page (up to `result_info.total_pages` when Cloudflare gives a usable one, else while a page comes
back full), each listing its `policies` (an application without that field can't be told apart from one that uses the
policy, and stops the pass), at least one uses it, as many as the policy's own `app_count` says, and every one that does
is the share application (its `aud` is `sharing.audience`, and its `domain`, every `self_hosted_domains` entry and every
destination's `uri` are the share address's host); and it holds no non-empty field beyond those Rhythm knows (`mfa_config`, `connection_rules` or anything
newer is refused, not dropped). Then, when its Emails rules differ from the live shares' people, it sends the policy back
with only `include` changed (one email rule each; with no guest, `no-guests@sharing.invalid`, which can receive no mail),
every other field it knows as it was read. A failure of any kind, an answer of a shape nobody expected included, is a
state Settings > Sharing shows and never stops the engine; the log names the HTTP status or the error's kind, never the
key, an email or Cloudflare's text. The engine checks every read whatever the list says.

## The share container (`app/share/`)

A Node server and a guest page, built from `app/` as the `share` stage of its Dockerfile: it imports nothing from
`app/server/` and holds no app or AI token. It reads `sharing.enabled` and `sharing.address` from `rhythm.yaml` and refuses
to start while sharing is off; its one secret is the share-door token. Routes: the guest page at `/` (the guest's shares)
and `/s/<share id>`, its assets, `GET /api/health`, and `POST /api/list`, `/api/view`, `/api/feeds` and `/api/write` (a
guest's change), each forwarded to the engine with the bearer and the incoming `Cf-Access-Jwt-Assertion` only (no cookie,
query or `Origin`), in a body the server writes itself from the members each takes (`share`; a write's `request`, a
UUID, `name`, a declared write's name, and `change`, an object), within 15 seconds for a read and 60 for a write (longer
than the engine's own 30 for Google and 10 for the record, so the guest hears how a change went). A read's body is at
most 1 KiB, a write's 60 KiB. It decides nothing about a write: whether the share's guest changes are on, the declaration and its kind
are the engine's to check, every time. It answers only the share address's host (and localhost for its healthcheck),
takes a POST only with an `Origin` equal to the share address, sends the app's security headers and `no-store`, refuses a
request with no Access token without calling the engine, and allows each guest 600 reads and writes in ten minutes, every share of
theirs together (a guest is a SHA-256 of the email the token's payload names, read without trusting it: the engine checks
it), a first filter as high as the engine's own cap, so it never refuses a read the engine would answer. It reads the share-door
token from its file at each read, so a replaced token counts at once, and refuses to start without one. Its own refusals
use the engine's error shape: `wrong_host` 421, `cross_origin` 403, `method_not_allowed` 405, `invalid_arguments`
400, 413 or 415, `not_signed_in` 401, `too_many_reads` 429 (with `Retry-After`), `unavailable` 503, `not_found` 404; one
log line per kind a minute, never a token, an email or a body. Its read limit keeps at most 10,000 guests: full, it
refuses a new one until a window ends, so a flood of made-up keys never resets a guest's count (the engine's own limit,
on verified emails, stands behind it).

Its network, `share`, is internal (no internet) and holds only it, the engine and `cloudflared`. On it the container can
send a request to any route on the engine's port, as the tunnel can: `/mcp`, `/capture`, `/work-hook` and
`/app/documents/` each refuse anything without their own token, and refuse the share door's (`403`); `/health` says only
whether the engine is up; the OAuth discovery and sign-in routes (with `engine.oauth` on) are the ones already public
through the tunnel. A second engine listener for `/share` alone is not built. `cloudflared`'s metrics server, which in a
container binds every interface by default, is pinned to its own `127.0.0.1:20241` (`TUNNEL_METRICS`); no healthcheck
reads it. `npm --prefix app run build:share` builds both halves (`app/share/server/`, `app/share/page/`)
into `app/build/share/`; `docker build --target share app` makes the image.

The guest page shows the page in the same sealed frame as the app (`PageFrame` with `guest`): `ready`, `idle` and `error`
work as in the app; `openStar` opens nothing (the page's status line says "Not available here"); `openLink` opens nothing;
a page asking for tilt hears it is unavailable; nothing it asks to keep on the device is kept (`rhythm.keep`
and `rhythm.place`, [screens.md](screens.md) 10.9). The page gets its feeds, when they were read, its title and version, no
focus, the guest's own control choices, kept in their browser, and edits as the view says (`share.changes`): off, and a
write is answered "Changes are off for guests." with nothing sent; on, a write is sent only on the guest's own press or
key (`navigator.userActivation.isActive`, which a frame shares with the page that holds it; a browser that can't say
refuses every change) and one at a time (another asked meanwhile is refused, unsent), so the page can't make changes in
the guest's name on its own. Each goes to `/api/write` with a UUID made for that one change, tried once more with the
same UUID when no answer came (the engine answers a request it has seen as it did then, so a change is never made
twice), and the page hears the engine's answer: the change's summary, or its refusal in the engine's words. A refusal
that says changes are off for this page (`changes_off`, `not_allowed`, `not_declared`, `edits_off`) reads the view
again, so the page hears edits off; a share ended or no longer naming the guest stops the page as a read does. After a
change the page's feeds are read again: the engine drops that share's folded reads, so the guest sees it at once. Under
the page, outside its frame, "Changes made in your name" lists this visit's changes, newest first: each made one by its
summary, and each that may have been made (`unknown`, `unrecorded`, `pending`, or no answer to either try) by the
write's name, saying the person who shared it sees it listed; the page is read again for those too. The status line says
"you can change it" instead of "read-only", and About says each change is saved under the guest's email for the person
who shared it to see and undo.
Other parts of the dashboard (the map, tiles, cards, insights) read "Not shared here". It refreshes as the app does: every
15 seconds while a feed is `team` or `sessions`, else every 120, paused while hidden, by hand at most every 10 seconds,
and checks for a newly confirmed version every two minutes.

## The app

Share sits in the reader's gear menu, next to Allow edits, only while sharing is on, and never in the launcher reader or
Studio. Its in-place sheet shows what guests will see (the version's number and its feeds in plain words; the page
only), says that later versions wait for Confirm (and, when the version shown is not the newest, that the newer ones
already wait), then who, the end and From, then the link, Copy invite, Email it and Send…. It shares exactly the version
it shows. A dashboard already shared shows "Shared with N" and opens its share in
Settings > Sharing, the section after Connections: each share's people (opened when, or not yet) with Remove; Add person,
Change end, Copy link, End share, History; on a waiting share, what the newest version changes since the approved one
(its page, title or controls, and the feeds and stars it adds), with View version N, which opens that version in the
app's own reader as its version list does (no popup, nothing written: `versionAsk.ts` holds the version a minute for the
reader that opens next), and Confirm or Keep approved version. On a share whose page declares writes, Guests' changes
says in plain words what the page lets whoever uses it change ("the runs log, cells of Race plan") and draws the switch
(`changes` for the approved version, the one shown); where the engine would refuse it (an ended share, a page with writes
no guest may make, Allow edits off) the reason is drawn in its place, and a switch turned on for an older version reads
as paused until it is turned on for the one guests read now. Changes not settled, drawn whatever the switch says and on
an ended share too, names each guest Sheet or Doc change still being made or whose outcome is unknown (who asked, the
file, when, where it stands), and the share's row adds "N changes not settled". A file's title is cut to fit 200 UTF-16
units wherever a share lists it (`share_title_fit` in the engine; the app cuts any longer with "…"), never refused, and a
share whose answer the app can't read is left out and counted ("1 share couldn't be shown here…") instead of failing the
list, so every other share can still be ended, changed and have people removed. History reads 100 entries at a time,
Older entries reading the next page, and Show picks everyone's entries or one person's; a begun change says where it
stands ("sam@example.invalid began a change to “Race plan”: not known whether it was made"). Each change a guest made
that the engine doesn't say was undone has Undo, the dashboards' own (`POST /api/dashboards` `{action: "undo", write}`,
as the reader's Undo), after which the history is read again and shows it undone. While sharing is off the section says what turning it on needs. The first time someone opens a share, open
screens show a note in the screen-note style ("alex@example.invalid opened Race Week for the first time"), from
`app_sharing` `notes`, polled every two minutes while the page is shown.

### Snapshots (design 6.7)

Snapshot sits in the same menu, after Share, wherever the host offers Share, whether or not sharing is on (the demo
included): never in the launcher reader or Studio. Its in-place sheet (`SnapshotSheet.tsx`) takes a width (phone, 390
CSS px, or desktop, 1280) and, where the page declares controls, a value for each (a tab, a filter), starting from the
reader's own. Make snapshot draws the page in a still frame of its own at that width (`PageFrame` `still`, from the data
the reader has read: nothing is read again), and its bridge draws what it shows into a PNG (docs/dev/screens.md 10.13);
the sheet shows the image, labelled "Snapshot of <title>, <date time>, not live" (the time the data was read), before
anything is saved. Save PNG and Save PDF write the file in the browser (`snapshot.ts`: a PNG with only its image chunks,
a one-page PDF of the same image with no info, id, link, script or font) and save it to the device. Nothing is uploaded
and no access is made; drawing asks no server anything. Saving asks `app_sharing` `snapshot` only when the dashboard has
a share now, so its history notes the title, time and format, never the image. A browser that can't draw the page
faithfully (its own check fails, or the page shows something a copy can't draw: a video, a frame, shadow DOM, a box
scrolled away) says so and makes nothing. A data file is left out: it would carry rows the view hides.

## Tests

- Engine, without a database: `AccessTokenTests` (every rule of the token check, with a key pair of the test's own),
  `SharingSettingsTests`, `ShareArgumentTests` (the owner's and the door's arguments; no guest payload of any feed kind
  holds an address; the engine's pace and its folded reads).
- Engine, on a database (`sh engine/test-db.sh --filter Knowledge.Tests.ShareTests`): an invited email's view and feeds
  through the real door; an uninvited email, a forwarded link, another share's id, a made-up id, no, forged, other
  application's or expired sign-ins, a removed person, an ended, expired or deleted share; every new version held,
  whatever it changes (a page and title alone included), with keep and confirm; a share of exactly the version given;
  only the app login manages and only the door reads; the add-only history; off is no route; `app_sharing`'s answers; the
  allow-list sync against a made-up Cloudflare API, and its refusals (the policy on another application too, not
  reusable, another AUD tag or domain, on no application, settings Rhythm doesn't know, not Allow, an answer of an
  unexpected shape). `MemoryRestoreTests` holds what a restore keeps and ends.
- Guest changes: `ShareWriteArgumentTests` (the write's exact body, what it asks, the guests' write pace) and, on a
  database, `ShareWriteTests` (`--filter Knowledge.Tests.ShareWriteTests`), through the real door with a made-up Google:
  a log entry, Sheet cells and a Doc's end, each made as the guest and undone by the owner, the history naming the guest;
  session, team, action, agent work's logs and dispatch's board refused at the switch and at each write, a write the
  version does not declare and one only a newer version declares; switched off, Allow edits off, removed, past its end;
  two guests on one cell; a request asked again, reused, sent twice at once, or pending; a change sent to a share that
  doesn't name the guest, or with the same request id to another share of theirs (its own request, on its own
  dashboard); only the app login turns it on,
  and the owner's own writes as before. Since rework 1: a Sheet change named before Google is asked and, its answer lost,
  listed as unknown and never made again; a change Google made recorded whatever happens to Allow edits or the guest's
  request; a write waiting for the owner's off and then refused; fixed sentences for a guest, and a NUL refused with
  nothing sent; the history paged with a cursor; every history event, `snapshot_made` among them, still valid after 124.
  `DriveAdapterTests` holds that Sheet text never comes back from Undo as a formula and that a change sent without an
  answer is unknown.
- App: `app/tests/sharing-route.test.ts` and `sharing.test.tsx` (the route, the Share item and sheet, Settings > Sharing,
  the note; guest changes' op and answers rebuilt from the contract, the switch on and off, each reason drawn in its
  place, paused, and Undo of a guest's change from History, refused or unanswered; changes not settled, on the row and
  in the share; the history a page at a time and one person's, with where a begun change stands), with a made-up engine. `snapshot.test.tsx` (the still frame's answer, the label and name, the PNG and PDF
  the app writes, the `snapshot` op and its history entry), `snapshot-sheet.test.tsx` (the sheet) and
  `snapshot-hosts.test.tsx` (where Snapshot is offered). `SnapshotMigrationTests` holds migration 124.
- Share container: `app/tests/share-server.test.ts` (forwarding, the host and origin checks, the read limit, the
  headers, no start while off; a write's body rebuilt from its four members and its own size limit, and its longer
  wait), `share-page.test.tsx` (the guest page's states and pace; with changes on, each write sent once with its own UUID
  and retried with the same one, only on the guest's press and one at a time, each listed outside the page, made or
  perhaps made, a refusal reading the view again, an ended share stopping) and `page-frame-guest.test.tsx` (the guest
  bridge, edits as the view says).
