# Migration compatibility

The engine's migrations are `engine/migrations/NNN_name.sql`, applied in order by the one-shot `migrate` service.
Each applied migration is recorded in `schema_versions` with its **version** (the embedded resource name,
`Knowledge.Migrations.NNN_name.sql`) and the SHA-256 of its text. On every run the migrator recomputes the checksum of
each recorded migration and refuses to continue when one differs ("Applied migration changed"). That keeps an install
from silently running a schema that no longer matches its history.

The migrations came from the private, single-household version of the engine. An install created by that version
already holds 001-016 in `schema_versions`, so this repository keeps every migration it could byte for byte and
records here what it changed in the rest. It never records the old checksums themselves: those are hashes of private
files and belong to that install's private overlay (open question Q-013).

## What is kept

- **Resource names.** The project embeds the SQL with `LogicalName="Knowledge.Migrations.%(Filename)%(Extension)"`,
  so the recorded versions stay `Knowledge.Migrations.001_foundation.sql` and so on, whatever the project is called.
- **Line endings.** Checksums include them. `.gitattributes` stores every text file with LF, as the originals were.
- **Byte-identical migrations:** 002, 003, 004, 005, 006, 007, 009. Their checksums match an existing install's.

## Upgrading a development build to alpha.6

All migrations in public alpha.5 are byte-identical in alpha.6. Some pre-release builds contained different
comments in migrations 127, 139, 143, 144 and 146–151. Operators upgrading an install that already
applied one of those development versions must include the trusted original file's checksum in their
private compatibility file. Follow [Moving an existing install onto this repository](#moving-an-existing-install-onto-this-repository-milestone-4).
The SQL executed by these migrations is identical. An install upgrading from public alpha.5 needs no extra mapping.

## What changed (same schema, neutral text)

| Migration | Change | Schema effect |
|---|---|---|
| 001 `foundation` | the subjects it inserts are only `household` and the synthetic `fixture`; people now come from `rhythm.yaml` at start | none for an existing install (its people rows stay) |
| 008 `carelink_csv_jobs` | keeps the `sync_jobs.metadata` column; the plugin-specific resync queue function moved out with the CareLink plugin (Q-007, Q-015) | a fresh install lacks that one function; an existing install keeps it |
| 010 `garmin_sync_requests` | the gating principal name and the fixed time zone replaced by neutral values; comments neutral | none: 017 replaces the function |
| 011 `insights`, 012 `insight_pilot`, 013 `dashboards`, 014 `relationship_refresh_requests`, 015 `dashboard_writes`, 016 `dashboard_delete_and_pins` | principal names in the gate checks replaced by neutral names (`harness`, `app`), a fixed time zone by UTC, and comments that named people or hosting rewritten | none: 017 replaces every gated function |

Because 017 replaces every function whose body changed in 010-016, a fresh install and an existing install end in the
same schema after 017, whichever wording of 001-016 they recorded.

## 017 `roles_and_install` (new)

- `principals.role` (`legacy`, `system`, `harness`, `app`, `ingest`), `principals.plugin`, `principals.created_at`;
  at most one enabled `app` principal; enabled role principals have distinct names.
- Every entry point that 011-016 gated on a principal's **name** is replaced by the same function gated on its
  **role** (`dashboard_reader` now takes role names). Function bodies are otherwise unchanged, except
  `write_dashboard_log` and `request_garmin_sync`, which read the install's time zone from `install_settings`.
- `install_settings` (the engine writes `timezone` and `instance.name` at start), `install_timezone()`, `install_today()`.
- Insight labels: `generated_by` accepts any short label (`^[a-z][a-z0-9-]{0,39}$`), default `harness-daily`.
- `save_document` (006's save, generalized to any subject, any https URL or none, provider `documents`).
- `claim_relationship_refresh()` and `finish_relationship_refresh()` for the engine's scheduler.
- `ingest_calls` and `ingest_freshness` for the ingest contract.

Existing principals get role `legacy`: they still read through their grants exactly as before, and reach none of the
role-gated entry points until they are given a role.

## 019 `definer_search_path` (new)

018 replaced `set_ambient_card` with `CREATE OR REPLACE`, which drops a function's settings, so it ran as its owner
with the caller's search path. 019 gives every `SECURITY DEFINER` function in the installation schema that has no
search path of its own (that one, and any an older install kept, such as a plugin function 008 no longer creates)
`pg_catalog, <schema>, pg_temp`, and revokes `TEMPORARY` on the database from PUBLIC. The migrate service revokes it
again at every run, so a restored database (a new one) loses it too.

## 020 `screens` (new)

New tables only, for live screens (`docs/dev/screens.md` 3.1): `screens` (one row per browser that has run the app)
and `screen_commands` (one row per command, kept 30 days), their indexes, and `SECURITY DEFINER` functions gated by role
with their search path pinned. It changes no existing table or function, and nothing carries over: the private
version had no screens, so an existing install needs no accepted checksum and no data step for it. Screens appear as
each browser first runs the app.

## 022 `composable_layouts` (new)

For composable layouts (`docs/dev/screens.md` 10.7). `dashboard_versions` gains a nullable `layout` column: every
version saved before 022 keeps NULL, its page alone, so every existing dashboard draws exactly as before. A new table,
`dashboard_layouts`, keeps the newest version's arrangement (at most one row per version, removed with it).
`dashboard_json` and `save_dashboard` are replaced with the same signatures (the first adds `layout`,
`layoutRevision`, `layoutNote` and `layoutSavedAt`; the second stores a layout, keeps the newest one for a next version
and copies the restored one), each with its search path pinned again, and `save_dashboard_layout` is new, for the
`app` and `harness` roles. No data step: nothing is arranged until someone arranges it. The number is provisional; it is
renumbered above `main`'s highest migration before it merges.

## 027 `derived_scopes` (new)

A subject and a scope on derived records (`docs/dev/memory.md` sections 5 and 8; SB-P1-06). `insights`,
`insight_runs` and `dashboards` gain `subject_id` and `scope`, and `ambient_cards` and `sky_pins` a `subject_id`, all
defaulting to the household's, so every existing row is `household`/`shared`; `sky_pins` is keyed by
(`subject_id`, `graph_id`). `insights` also gains `sources_checked`, null on every existing row: what an insight's
sources named, kept only for one saved with scopes on. `dashboard_writes` gains `subject_id`, filled once: a log write's from its target's subject
(its entry's), every other write `household`. The read and write functions of insights, runs, dashboards, their writes,
pins and corner cards are replaced by ones that take the stars their caller reads as a last argument with a default,
and the stars a pin cites likewise, so a call from the release before still resolves and, with `memory.scopes` off
(every install), is answered as before; each has its search path pinned. With scopes off every harness and app
principal reads every subject, as today, every new row is the household's and nothing new is refused (superseding an
insight saved private while scopes were on included). With scopes on, rows made before it are checked at each read by
what they draw on: a dashboard's stars and logs, an insight's stars and every locator of its sources not on the web.
`save_dashboard_layout` also takes, last and with a default, the subject of each map part's focus star, and with scopes on
refuses only a focus that would narrow the dashboard. For the live screens (SB-P1-15), `screens` gains `shown_by` and
`screen_commands` gains `reported_by`, the app login whose view a screen's showing and a command's outcome are, null on
every existing row; `listen_screen`, `done_screen_command` and `read_screen_command` are replaced with the same
signatures and `read_screens` with one that takes the reader's stars last, with a default, each with its search path
pinned. With scopes off neither column is read and every screens answer is 020's; with scopes on a row with no login is
told whole to no one until its screen reports again. The number is provisional.

## 028 `viewer_sessions` (new)

Viewer sessions in the app (`docs/security.md`, Viewer sessions; SB-P1-11). One new table, `viewer_codes`: the SHA-256
of each one-time code the operator makes for one person (`rhythm viewer invite`), when it expires (at most an hour after
it was made), and once used the principal it made, an `app` principal bound to that person (023 allows one, D-070). It
changes no existing table or function, and nothing writes it while `app.viewers` is off, every install's setting and
the only one this version accepts. No data step. The number is provisional.

## 029 `screen_binding` (new)

A screen's id bound to the app login that first listened with it (`docs/dev/screens.md` 3.2, `docs/dev/memory.md` 7.5;
SB-P1-19). `screens` gains `bound_to`, that login, null on every existing row and set by each such screen's next
listen from the household view, which is never refused for it (until then the row is the household view's alone). `listen_screen`, `listen_screen_again`,
`send_screen_command`, `done_screen_command` and `rename_screen` are replaced with the same signatures, each with its
search path pinned again, and refuse (`42501`) another app login's listen, report, send as the screen and rename; the
household view's screens are every login of the shared app token's, so a new app token keeps them, and a row not bound
yet is the household view's until a listen binds it. The 100-screen cap counts each login's screens apart. While
`app.viewers` is off every app login is the household view's, so nothing is refused and every answer is as before, with
`memory.scopes` off or on. No data step. The number
is provisional.

## 030 `person_corners` (new)

Corner cards per person (`docs/dev/memory.md` section 5; SB-P1-20). `ambient_cards` is keyed by (`subject_id`,
`corner`) instead of `corner`, and `dashboard_id` may be null on a person's row (their stat card), never on the
household's; every existing row is the household's (027), so none changes. `set_ambient_card`, `read_ambient_cards`,
`dashboard_json` and `delete_dashboard` are replaced with the same signatures and their search path pinned, and one
helper is added (`ambient_cards_of`). With `memory.scopes` off every corner is the household's and only those rows are
read, so every answer is 027's; with it on, a login bound to a person (a viewer session, only with `app.viewers` on)
chooses its person's corners. No data step. The number is provisional.

## 031 `document_scopes` (new)

Where a `save_document` copy lands with `memory.scopes` on (`docs/dev/memory.md` section 5; SB-P1-09).
`save_document` is replaced with the same signature and its search path pinned again. With scopes on it lands a copy
only for the caller's own person or, for a caller that reads Family, the household, and refuses any other subject
(`42501`) before it reads anything there, so a refusal says nothing about what another person holds; a subject left
out (null, which the tool now sends when the call names none) is the caller's own person, or the household for a
login with no person. With scopes off every answer is 017's: any harness login saves for any person or the household,
and a subject left out is the household's, the tool's default before. An engine of the release before always names
the subject. No data step. The number is provisional.

## 032 `own_corners` (new)

A person's own corner choice dropped again (`docs/dev/screens.md` 6, Undo; SB-P1-20, D-139). `set_ambient_card` and
`read_ambient_cards` are replaced with 030's signatures and their search path pinned again. With `memory.scopes` on, a
login bound to a person (a viewer session, only with `app.viewers` on) drops that person's choice in a corner with the
nil uuid as the dashboard, so the corner shows the household's again, and such a reader's corners carry `own`, the
corners that are its person's own choice. From any other login, and with scopes off, the nil uuid is an unknown
dashboard and no answer carries `own`, so every answer is 030's. No data step. The number is provisional.

## 033 `memstore` (new)

The native memory store's checked writers (`docs/dev/memory.md` sections 5, 6.2 and 10; SB-P3-01, SB-P3-02):
`create_memory`, `append_memory`, `update_memory` and `set_memory_status`, `SECURITY DEFINER` with their search paths
pinned, and their helpers; a new checked table, `memory_requests` (idempotency keys), with `checked_tables()` replaced to
list it; a check that no source share names the provider `memory` (the migration stops, naming it, on an install
that has one; `rhythm share add` never made one); and `memories.text_revision`, the revision a memory's text was last
written at, kept by a trigger, at which its passages are made (`PassageSources.Revision`, D-149). No data step and no
change to any existing function's answer: nothing calls the new functions yet, so every install keeps no native memory,
and an engine of the release before, which keys a memory's passages on its revision, finds none to key. The number is
provisional.

## 111 `owner_close` (new)

The owner's Close on Projects ([agent-team.md](agent-team.md#projects)): two functions, no table.
`work_owner_close_refusal(ticket)` says why the owner may not close a ticket from a page, or null, and the projects
feed's work items in Review carry it (`work.close`); `work_owner_close(principal, ticket, revision, summary)`,
`SECURITY DEFINER` with its search path pinned and public execution revoked, takes only the app's login, at the
revision read, and makes the ticket Done through `update_memory_work` as the app channel. No existing function changes,
and no data step: it prints how many tickets are in Review and how many of them the owner may close. An engine of the
release before never calls either function; a Projects page that declares `close` on an older engine is refused with
the verbs it takes. The preceding migration is 110, shared-login checks.

## 112 `owner_status` (new)

A person's own change of a ticket from Projects' status menu ([agent-team.md](agent-team.md#projects)): no table, seven
new functions and one replaced. `work_owner_state_checks(ticket)`, `work_owner_state_cover(check, ticket)`,
`work_owner_state_ends(ticket)` and `work_owner_state_refusal(principal, ticket)` are read by the projects feed's work
items (`work.status`); `work_owner_state_end` ends the work on a ticket and raises a closed check that covers other
tickets again on one of them (no definer, called by the two writes); `work_owner_state(principal, ticket, revision,
state, summary)` and `work_owner_state_delete(principal, ticket, revision)`, `SECURITY DEFINER` with their search path
pinned and public execution revoked, take only the app's login at the revision read, then set the state through
`update_memory_work`, or cancel the ticket through it and trash it through `forget_memory`; back to Backlog or Ready,
`work_owner_state` takes the ticket out of its open lane (finishing a lane that leaves no ticket open) and clears an
agent's assignee once no live claim and no approval in force are left. `work_open_ship_check` is replaced with
migration 102's body and one line more: a ship check a receipt superseded is no longer its lane's open check. No data
step: it prints how many work items are listed, how many of them a person's change would end work on now, by kind, and
how many superseded ship checks stop counting as open. It checks only that 111 has run and that its own functions do not
exist yet. An engine of the release before never calls the new functions and reads a superseded ship check as open, as
before; a Projects page that declares `status` on an older engine is refused with the verbs it takes. The preceding
migration is 111, the owner's Close.

## 113 `owner_note` (new)

A note on a ticket from Projects ([agent-team.md](agent-team.md#projects)): three functions and one event name, no
table. `work_owner_note_lead(ticket)` names the open lead a note tells (the lead of the approval in force, else of the
approval a live dispatched claim names), `work_owner_note_tells(ticket)` says so in the card's words, and the projects
feed's work items carry it (`work.note`); `work_owner_note(principal, ticket, revision, text)`, `SECURITY DEFINER` with
its search path pinned and public execution revoked, takes only the app's login, at the revision read, adds the note
through `append_memory` as the app channel (client `Projects note`) and writes one `note` notice to that lead; a note
that would hold the ticket for review is refused (SQLSTATE 22023, the hold's reason as its hint) and nothing is saved. The
dispatch log's event check is rebuilt from the names it takes now with `note` added, so no other migration's names are
lost; it refuses, changing nothing, when the check is missing, already takes `note`, or is not one it knows. No
existing function changes, and no data step: it prints how many open tickets a note would tell a lead about (and on how
many dispatch is on), how many a session Rhythm can't reach holds, and how many event names the log takes. It needs
111 and nothing of 112 or 114. An engine of the release before never writes a `note`; a Projects page that declares
`note` on an older engine is refused with the verbs it takes. The number is provisional.

## 114 `work_grill` (new)

Projects' Grill it ([agent-team.md](agent-team.md#grill-it)): one column, one table, two functions, and one function
replaced. `dispatch_settings` gains `grill_prompt` (null on every row: Grill isn't set up until the operator saves a
prompt, which names the ticket with `{ticket}`); `work_grills` keeps each grill launch by its request id (its
`agent_actions` launch, deleted with it), with its ticket, the model pool target it was sent on, its permission mode and
the worktree T3 was asked to make (`workspace`); `work_grill_refusal(ticket)` says why a ticket may not be grilled (not
in Backlog or Ready, an approval in force, handed to a lead or not, a live claim), or null; `work_grill_live(ticket)`
says whether its newest grill is live (its launch open, or confirmed and its session starting, running or holding a
question). `dispatch_ineligible` is replaced with migration 106's body, line for line, and one line more: a ticket with
a live grill is `grilled`, so admission and auto-approval leave it alone until the grill ends. Each has its search path
pinned and public execution revoked. No event is added to dispatch's log, and no data step: it prints how many T3s have
dispatch settings and how many tickets are in Backlog or Ready, with how many of them are unapproved and unclaimed. It
needs only 111 (it checks that `work_owner_close` exists), so it applies before or after 112 and 113. An engine of the
release before reads `dispatch_settings` by its columns and never sees the new one, and has no grill to make a ticket
`grilled`; a Projects page that declares `grill` on an older engine is refused with the verbs it takes.

## 115 `grill_hold` (new)

Grill it's lock on its ticket as a checked function ([agent-team.md](agent-team.md#grill-it),
[engine.md](engine.md#database-login)): one function, no table, nothing replaced. `work_grill_hold(ticket)`, `SECURITY
DEFINER` with its search path pinned and public execution revoked, locks the ticket's memory row `FOR UPDATE` for the
caller's transaction and changes nothing; the engine's login gets EXECUTE at migrate, as for every function. The engine
took that lock itself before, and PostgreSQL asks UPDATE rights for a row lock, which the engine's own login has on no
memory table, so on an install with a login of its own every Grill it press was refused ("permission denied for table
memories"). No data step and no notice. It checks only that 114 has run (`work_grill_refusal` and `work_grills` exist)
and that its function does not exist yet. An engine of the release before never calls it and keeps taking the lock
itself, which works only under the owner login; nothing needs pausing.

## 116 `follow_worker` (new)

Dispatch follows a stopped worker ([model-pool.md](model-pool.md#who-is-followed), [dispatch.md](dispatch.md#the-claim-guard)):
one table, one function added, one replaced. `dispatch_claim_threads` keeps, per dispatched claim id, the T3 thread the
engine read from T3 as the one that made the claim (`how`: `claimed`, its claim_work answer names the claim; `named`, a
later call's input carries its claim_id), or no thread yet with when to look again; a plain table the engine's login
writes, as it writes `agent_threads`, deleted with its ticket or its T3 connection. `model_move_rebase(caller, move,
run, reason)` lets a waiting usage-limit move follow a newer run of its thread that stopped on a usage limit too.
`work_lane_observe` is replaced with migration 102's body, line for line, and three changes: a lane also takes each
thread found holding a live dispatched claim on one of its tickets, and a thread it listed leaves once its checkout's
branch is another one, unless it holds such a claim or a worker's usage-limit move of it is open. Both functions have
their search path pinned and public execution revoked. No event is added to dispatch's log, and no data step: the
lanes' thread lists change at the engine's next pass. Its NOTICE says how many open lanes there are, how many threads
they list whose checkout is on another branch now, and how many live dispatched claims wait for their thread to be
read. It checks only that 115 has run (`work_grill_hold` exists), that 102 and 105 have, and that its own objects do
not exist yet, so it applies before or after 117 to 119. An engine of the release before never writes the table and
calls 102's observation through the same name, which now also drops threads that left their branch; nothing needs
pausing.

## 117 `agent_filed` (new)

Agents file the work they find, with limits ([dispatch.md](dispatch.md#filing-what-an-agent-finds)): one table, three
functions, one function replaced and two checks rebuilt. `work_agent_filings` keeps one row a ticket the orchestrator or a
lead filed with `dispatch_handoff` op `file` (its decision, who filed it and from which thread, its type then, the close
tickets it named with why it differs, whether it was approved on its own, when), a checked table written only through
`work_agent_file`. `work_agent_filed_reviewed(ticket)` says whether a person reviewed it since (a person's approval,
`board` or `owner`, or a person's own change of this ticket through the app or the terminal, by its event: `updated`,
`appended`, `work_changed`, `status_changed`, `due_set`, `due_changed`, `validity_changed`, `released`, `trashed`,
`reverted`, `flags_cleared`); `work_agent_filed_waiting(project)` lists the ones that count toward the project's limit of
3 (filed as or now not a bug, open, live, not reviewed). `work_agent_file(principal, ticket, decision, connection, by,
lead, thread, differs)`, `SECURITY DEFINER`, takes only the engine's own login (role system), on a new Backlog ticket no
filing and no approval names that was saved for this decision (tagged `agent-filed`, source `dispatch`, under the
idempotency key `dispatch-file:<decision>`), under the project's own lock; a 4th waiting ticket that is not a bug is refused (SQLSTATE
22023, the 3 ids as its hint); a bug, shared, not held and not tagged `owner-decision`, of a project whose `ship` rule is
on is moved to Ready (channel system) and approved with source `filed`, its approval remembering Backlog; a retry of the
same decision answers the same filing. `dispatch_candidates` is replaced with migration 106's body, line for line, and one
clause more: a `filed` approval is a candidate only while no other open one of its project is handed or started and none
older waits that could be handed (one its lead gave back keeps its place). Migration 119 drops that clause again
(agent-filed bugs go to the lead together). The dispatch log's event check gains `file` and the approvals' source check `filed`,
each rebuilt from the names it takes now, so no other migration's names are lost; it refuses, changing nothing, when
either check is missing, already takes its name, or the event check is not one it knows. Each function has its search
path pinned and public execution revoked. No data step: it prints how many projects ship on their own, the approvals in
force by source and how many event names the log takes. It needs only 115 (it checks that `work_grill_hold` exists), so
it applies before or after 116, 118 and 119. An engine of the release before never files one, lists a `filed` approval as
a candidate like any other and reads no filing; nothing needs pausing. The number is provisional.

## 118 `agent_archive` (new)

Archive and Start fresh on Agent Team ([agent-team.md](agent-team.md#archive-and-start-fresh)): one function added and one
check rebuilt, no table. `agent_actions`' verb check gains `archive`, `unarchive` and `fresh`, rebuilt from the verbs it
takes now, so no other migration's verbs are lost; it refuses, changing nothing, when the check is missing, already takes
`archive`, or does not take the five it knows (steer, interrupt, launch, model, answer). `agent_archive_end(principal,
connection, thread, tickets, labels, reason)`, `SECURITY DEFINER`, takes only the app's login (a person at the page; an AI
client's harness login is refused, SQLSTATE 42501), under the T3's dispatch lock as `rhythm dispatch end` takes it: each
open lead of the thread is refused while another open lead reports to it, while a ticket it leads in Ready, Active or Review
waits for a person's check, or while an unfinished ticket it leads is one the login may not change (112's
`work_owner_state_refusal`, in its words) (SQLSTATE 22023, nothing changed); else each approval in force handed to it on an
unfinished ticket ends through 112's `work_owner_state_end`, the ticket is set to Ready as the status menu's Ready sets
it, and the lead is closed with dispatch's log recording it ended (a lead that led nothing unfinished is closed with no
log row); each other ticket named with the label of its live claim has that claim ended (`work_released`, cause
`archived`) and an Active ticket moved back to Ready, a claim with another label now left alone; and the thread's waiting
or sent usage-limit move (`model_moves`) is superseded. The engine records the archive's
action in the same transaction. Its search path is pinned and public execution revoked. No data step: it prints how many
sessions Rhythm observes, how many open leads with a thread and live claims there are, and how many verbs agent actions
take. It checks that 117 has run (`work_agent_filings` exists), that 116 has (`dispatch_claim_threads`) and that 112's
`work_owner_state_end` exists, and that its own function does not. An engine of the release before never calls it and
never records those verbs; nothing needs pausing.

## 119 `filed_together` (new)

Agent-filed bugs go to the project's lead together ([dispatch.md](dispatch.md#filing-what-an-agent-finds)): one function
replaced, no table. `dispatch_candidates` is replaced with migration 117's body less its one-at-a-time clause, which is
106's body line for line: every approved, eligible agent-filed bug of a project is a candidate at once, so the engine's
next pass hands every one waiting to the project's lead. Its search path stays pinned and public execution revoked.
The engine keeps a running lead open while such a bug of its project waits and admission can hand it to that lead
(`Dispatcher.CloseFinished`); no table changes for that. No data step and no row changes: its NOTICE says how many agent-filed bugs approved on their own wait for a
lead now, and in how many projects. It checks that 117 has run (`work_agent_filings` and `dispatch_candidates` exist)
and refuses, changing nothing, when `dispatch_candidates` no longer has 117's clause (it has run). It needs nothing of
118. An engine of the release before reads the candidates through the same name and hands the bugs together too, but
may close a lead with nothing left before it hands them; nothing needs pausing.

## 120 `page_limit` (new)

A dashboard page may hold 2,000,000 characters, up from 300,000 (`DashboardDraft.MaxHtml`, the app's `maxPage`): one
check replaced and one function replaced, no table. `dashboard_versions`' check on its page, which 013 wrote inline
(`length(html) BETWEEN 1 AND 300000`), is found by what it says, whatever its name, and replaced by
`dashboard_versions_html_check`, `length(html) BETWEEN 1 AND 2000000`; adding it reads every saved version once, and each
keeps its whole page. `studio_change` is replaced with 075's body, line for line, but for its one bound on an update's
draft: 075 refused a payload whose text was over 350000 characters (the page and 50,000 for the rest), so a page with
many quotes or line ends, which that text writes as two characters each, was refused below the page limit; now the
page is held to 2,000,000 characters, as a saved version's, and everything else in the payload to 075's 350000, so no
draft 075 took is refused. Its search path is pinned again and public execution revoked, as 076 left it. No data step:
its NOTICE says how many versions are saved, the longest page among them in characters, and how many Studio drafts are
open. It checks that 075 has run (`studio_sessions` and `studio_change` exist), that `dashboard_versions` has exactly one
check on its page and that it is 013's (300000), and that `studio_change` has 075's bound; it refuses, changing nothing,
otherwise, a second run included. An engine of the release before refuses a page over 300,000 characters itself and
never sends one; nothing needs pausing.

## 121 `waiting_behind` (new)

Approved tickets that wait on other tickets go to their prerequisites' lead with them ([dispatch.md](dispatch.md#tickets-that-wait-on-others)):
one function added, no table, no row changed. The engine hands such a ticket through `dispatch_hand`, as every hand goes,
and tells its lead when it can start with `dispatch_follow`'s `unblocked` notice, which reads the approval's `blocked_at`;
`dispatch_mark_waiting(principal, connection)`, `SECURITY DEFINER`, takes only the engine's own login (role system;
another is refused, SQLSTATE 42501) and gives `blocked_at` (now, once) to each approval in force handed to an open lead
of that T3 whose ticket is Ready, in no lane and waiting on an open work item; it answers how many it marked. The engine
calls it each pass before `dispatch_follow` and after it hands tickets. Its search path is pinned and public execution
revoked. No data step: its NOTICE says how many handed tickets not started wait on other work now (the engine's next pass
marks each) and how many approved tickets with no lead wait. It checks that 106 has run (`dispatch_follow` and
`work_approvals.blocked_at` exist) and refuses, changing nothing, when its function exists already; it needs nothing of
117-120. An engine of the release before never calls it, and reads `blocked_at` only through `dispatch_follow`, which
tells the lead `unblocked` for a marked ticket in its own words; nothing needs pausing. It follows 120 (the page
limit), which it does not need.

## 123 `settled_lead` (new)

A lead whose T3 thread is settled takes work while it holds an unfinished ticket ([dispatch.md](dispatch.md#leads)): one
view made again, no table, no row changed. `dispatch_routable_leads` is 106's view line for line but for a running lead
whose thread is settled, which stays in it while an approval in force handed to it names a ticket that is not Done or
Cancelled (the test `Dispatcher.CloseFinished` keeps a lead open by). Archived, gone, not observed in the last five
minutes, cancelled or rolled back, in another T3 project, and settled with no unfinished ticket stay out as before. The
view is dropped and made again rather than replaced: 106 made it over `dispatch_leads.*`, and 107 and 110 added columns
since, which `CREATE OR REPLACE VIEW` cannot put before `observed_status`; it now carries those columns too. The engine
reads it by name and by column, and no view or function reads it. No data step: its NOTICE says how many running leads
whose thread is settled hold an unfinished ticket (they take work again) and how many hold none (they stay out). It
checks that 106 has run (the view exists) and refuses, changing nothing, when the view reads approvals already (it has
run) or is not 106's. It needs nothing of 107-122. An engine of the release before reads the same view by the same
columns, so it routes and hands work to such a lead too, with its old refusal words; nothing needs pausing.

## 124 `dashboard_snapshots` (new)

A still snapshot saved in the app is noted in its dashboard's share's history ([sharing.md](sharing.md#snapshots-design-67)):
one check replaced and one function added, no table, no row changed. `dashboard_share_history`'s check on `event`, which
122 wrote inline, is found by what it says, whatever its name and whichever way the catalog prints its list, and written
again as `dashboard_share_history_event_check` with every event it took and `snapshot_made`, so an event a migration
before it added is kept; adding it reads every history row once. `share_snapshot(principal, dashboard, version, format,
width)`, `SECURITY DEFINER`, takes only the app's own login (as 122's owner functions; another is refused, SQLSTATE
42501), refuses a version not of the dashboard, a format other than `png` or `pdf` and a width other than `phone` or
`desktop`, and notes `{title, version, format, width}` in the history of the dashboard's share that has not ended, if
there is one, answering `{recorded}`. Its search path is pinned and public execution revoked. No data step: its NOTICE
says how many shares are live or waiting now. It checks that 122 has run and that the history has exactly one check on
`event` taking `made` and `ended`, and refuses, changing nothing, otherwise, a second run included. Only an app of this
release calls it, so no `snapshot_made` is noted before the app is upgraded (an app of the release before refuses a
history holding an event it doesn't know): upgrade the engine, then the app; nothing needs pausing. It needs nothing of
123.

## 125 `guest_changes` (new)

A shared dashboard's guests may make its declared writes when a person turns that on for the share
([sharing.md](sharing.md#guest-changes-migration-125)): one column, one table, one check replaced, two functions replaced,
new functions and one trigger; no existing row changes. `dashboard_shares.changes_version` (null, off, on every existing
share) is the switch. `dashboard_share_writes` keeps each guest request once (its primary key the guest's login and the
page's request id, with a Sheet or Doc change's declaration, subject and `unknown_at` while it is pending) and joins
`checked_tables()`, so the engine's login reads it and changes it only through the functions. `dashboard_share_history`'s
event check, found by what it says rather than by name, is written again with every event it already takes (another
migration's too, `snapshot_made` from the dashboard snapshots' whichever ran first) and `changes_on`, `changes_off`,
`change_begun`, `changed` and `change_undone`; every existing row passes it. `share_json` is replaced with 122's body line
for line plus `changes` (`share_changes_json`, with the unsettled Sheet and Doc changes), and 015's
`dashboard_write_json` with its body as it was plus `by: "guest"` on a write a share's guest made. New:
`share_changes_problem`, `share_edits_allowed`, `share_title_fit` (a title cut to fit 200 UTF-16 units),
`share_changes_json`, `share_write_file`, `share_write_outcome`, `share_guest_summary`,
`share_reader`, `share_guest_write`, `share_guest_written`, `share_guest_pending` (invoker helpers), `share_changes` and
`share_history_page` (the app login's alone; 122's `share_history` stays as it was), the door's `share_door_changes`,
`share_door_write`, `share_door_write_log`, `share_door_write_start`, `share_door_write_record`, `share_door_write_failed`
and `share_door_write_unknown` (the share-door login's alone; each that writes opens with `principal_has_role`, and a log
write and a change's start lock the share's row `FOR SHARE` first), and `dashboard_share_change_undone`, a trigger after
`dashboard_writes.undone_at` is set that adds `change_undone` to the history of the share whose guest made that write.
Every one has its search path pinned and public execution revoked. No data step: its NOTICE counts the shares, none with
guest changes on. It checks that 122 has run (`dashboard_shares` and `share_door_open` exist) and that one history check
on the event is there, naming 122's events, and refuses, changing nothing, when it has run in part (the column, the
table, `share_changes`, `share_door_write`, or a guest change's event in that check). An engine of the release before
never sets the switch or calls the door's write functions, reads `share_json` and a write's JSON through the same names
(the extra members are ignored), and undoes a write as before (the trigger only adds a history row for a guest's); an app of the release before
shows shares as before; nothing needs pausing. It needs nothing of 123.

## 126 `family_sign_in` (new, provisional number)

Signing in to the app per person ([../security.md](../security.md#signing-in)): screen logins, the shared AI account's
token and its per-adult logins, screen codes, and the guest door's owner side for a signed-in adult. Its number is
provisional: the family accounts work has two lanes, and the one merged second takes the next number. Three columns on
`principals`, all false or null on every existing row: `screen` (an `app` login with no person, for a shared screen's
session), `shared_account` (a harness token with no person, for a household's shared AI account) and `delegate_of` (a
per-adult login of such a token: role `harness`, bound to that adult, holding no token), each with a check that keeps
it to its own kind, and a trigger (`principal_kind_unchanged`) that refuses changing what a login is after it is made.
`principals_one_app`, the index that keeps one enabled `app` login with no person (the shared token's), is made again
leaving screens out; `principals_one_delegate` keeps one enabled login per token and adult. `viewer_codes.person_id`
may now be null for a screen code, which names its screen in the new `screen_name`, never both. Functions replaced in
place, signatures kept and search paths pinned again: `admin_audit_principals`, `screen_login_is`, `share_owner` (a
signed-in adult's session, an `app` login bound to a current person within its 30 days, now manages shares, never a
screen's), `share_for_owner`, `share_make`, `share_list`, `share_history`, `share_notes` (122), `share_history_page`
(125) and `share_snapshot` (124), each answering a share whose dashboard's subject the caller does not read as one that
does not exist (with memory scopes off, every one is read, as before). New: `share_visible`. The guest door's functions
are untouched. It checks that 122, 124 and 125 have run and refuses, changing nothing, when it has run in part (any of
the three columns). No data step: its NOTICE counts the viewer sessions enabled now, none changed. An engine of the
release before never sets the new columns or makes a screen code, reads `principals` and `viewer_codes` as before, and
answers every share as before (it has no signed-in sessions while `app.viewers` is off, its only accepted value); an
app of the release before shows everything as before; nothing needs pausing.

## 127 `family_levels` (new, provisional number)

Private, Household and Shared with guests, with memory scopes on ([memory.md](memory.md),
[sharing.md](sharing.md), [family-accounts.md](family-accounts.md) section 7). Its number is provisional, as 126's is.
Two new tables, both empty and both joining `checked_tables()`: `dashboard_household_shares` (one row per dashboard
whose owner shared one version with the Household) and `private_moves` (a memory or dashboard made someone's Private,
its title kept 14 days for the others' notices). Functions replaced in place, signatures kept and search paths pinned
again: `save_dashboard` (099; with scopes on a person's new dashboard lands in their scope unless its writes name the
household's log or it is marked the household's), `dashboard_version_readable`, `dashboard_readable` and
`read_dashboards` (027; a version read through its Household share), `dashboard_json` (099; the level, its owner, the
Household share and the move), `share_door_open` (122), `share_guest_write` and `share_reader()` (125).
The guest door resolves the reader from the share's maker. `save_dashboard_layout` checks the arranger before
returning a layout, including on a stale edit. `write_dashboard_log`, `share_door_write_log` and `share_door_write_start`
keep the app and door entry checks and use the same dashboard write rules. New: `person_reader` and
`person_reader_of` (a person's own login that holds no token, the terminal's kind, made when first needed),
`share_dashboard_household`, `make_dashboard_private`, `make_memory_private`, `make_memory_mine`,
`private_move_notices` and their helpers. A nullable `dashboards.private_by` records a new Private landing or move
for the switch-off check. Existing rows keep a null mark. A Household share stores the version's approved layout.
With memory scopes off every replaced function answers as the one before, nothing lands differently and no row is
written. It checks that 125 and 126 have run and refuses, changing nothing, when it has run in part (either table,
`person_reader` or `make_dashboard_private`). No data step and no row changed. An engine of the release before reads
dashboards through the same names (the extra members are ignored) and never calls the new functions; an app of the
release before shows no level and offers no step; nothing needs pausing.

## Moving an existing install onto this repository (milestone 4)

Done from that install's private overlay, never from this repository:

1. **Accepted checksums.** Write a file of lines `<version> <old sha256>` for each rewritten migration (001, 008,
   010-016), computed from the private copies, and point the migrate service at it with
   `RHYTHM_MIGRATION_COMPAT_FILE`. The migrator then accepts either checksum for those versions. Lines starting with
   `#` are comments.
2. **Roles.** After 017 applies, give each existing principal its role once (for example the AI client's login
   `harness`, the app's reader `app`), or retire them and create new tokens with `token create`. The app's principal
   is re-created from `RHYTHM_APP_TOKEN_FILE` at every start.
3. **Graph ids.** Catalog stars' graph ids start with the catalog provider id, `rhythm` by default. An install whose
   pins, dashboards and insights name the old id keeps it with `RHYTHM_CATALOG_PROVIDER=<old id>` (open question Q-022).
   Set it for the app too, to the same value: the app container (`app.compose.yaml` passes the variable through) or a
   hosted front end (`deploy/vercel/README.md`). The app serves it at `/api/instance` and finds the data stars, saved
   documents and dashboards by it. Without it an added document opens without its text or original, a data star
   without its readings, and a pin or insight naming a dashboard's old star id finds no star.
4. **Tool names.** Set `engine.legacyToolNames: true` so the old tool names stay listed for clients set up against them.
5. **Star accounts.** The private version's Drive and Second Brain star ids carried its account identifiers
   (`drive:<account>:<file id>`); this repository's carry the provider (`drive:drive:<file id>`, open question Q-091).
   `RHYTHM_DRIVE_STAR_ACCOUNT=<old account>` and `RHYTHM_SECOND_BRAIN_STAR_ACCOUNT=<old account>` on the engine keep the
   old ids, so pins, dashboards, insights and the map's titles and links carry over without a rewrite. Set them in the
   overlay's compose file rather than `.env`: they are not secrets, but `rhythm doctor` may take a long one for one.
6. **Data star groups.** The private version named its data star groups in its own settings; `graph.catalog.groups` and
   `graph.catalog.providers` in `rhythm.yaml` give the same groups and labels, so the data stars keep their ids
   (`<catalog provider>:data:<provider>:<subject>:<group>`) and their measurements.
7. **Providers nobody owns now.** Records of a provider that no adapter or plugin here writes (one the private version
   imported) are served only with a `providers.<id>` entry giving its policy, usually `archive`.
8. **The install's own data.** Anything that differs in the data itself (a provider renamed per kind, a unit spelled
   differently, readings stored without an instant) is fixed by the overlay's own SQL after 017, never by a migration
   here.

## Studio (075)

`075_studio.sql` adds durable draft sessions, idempotency receipts and per-version typed selection manifests. Existing dashboard and screen tables and functions retain their contracts. It adds three security-definer functions with pinned search paths and revoked public execution: `studio_access`, `studio_change`, `studio_publish`. Publication locks the session and saved dashboard, compares the original version and layout revision, then calls the existing `save_dashboard` author/scope policy atomically. No existing migration is edited. A deployment must apply 075 before running the new engine; an older app may continue reading saved dashboards. The newer app reports Studio unavailable against an older engine. 075 is on `main` (`4afda144`) and deployed, so it is not edited again.

## Studio's search path (076)

`076_studio_search_path.sql` changes no table and no behaviour: it gives 075's three security-definer functions the
search path every other definer function here has (`pg_catalog`, the schema the migration runs in, `pg_temp` last),
where 075 had named `public`. An install that already ran 075 gets it at its next start, as any new migration.

## 110 `shared_login_checks` (new)

Migration 110 requires 109. It updates `work_answer_check` so the shared app login can answer existing and new
person-named checks while scopes are off. With scopes on, only the named person's app login can answer.
It preserves the function's pinned search path and revokes public execute. One NOTICE counts the open checks that name a person.

Three nullable columns on `dispatch_leads` record the selected target name, option and pool revision before a launch.
`dispatch_settings.refused_options` starts empty and resets on each pool save. Keeping refusals separately lets a
full-size pool record one for each target. Existing leads need no backfill.

## 129 `usage_limit_recovery`

Migration 129 adds a nullable last-try time to each model limit and preserves its observation
time when a completed turn ends it early. The two dispatch functions reconcile limits with
observed T3 turns and reserve a retry across concurrent processes. Existing moves scheduled for
a predicted usage reset become eligible for one scheduling pass under the current pool and pins.

## 130 `grill_charter`

Migration 130 requires 078. It gives a project's capsule a fourth slot, `charter`: memories' project-slot check is
dropped and made again under the name `memories_project_slot` with `charter` among a project's slots, and
`set_memory_capsule` is replaced in place (078's body, with `charter` in its check and its refusal's words; same
arguments). It adds `grill_instructions`, the grill's stored words, one row per change, with no row at first, so the
shipped default is in force. No existing row changes and no project's capsule reads differently until a memory is put
into a charter slot. One NOTICE counts the projects whose capsule has a slot filled.

## 132 `protected_charter` (new, provisional number)

Migration 132 requires 130 and 131, and refuses in its own words before them, and when run a second time. It protects
the memory in a project's charter box (docs/security.md, A project's charter). It adds two nullable columns to
`principals`, `marked_at` and `marked_client`, with no login marked, and a trigger that writes an admin audit row for
each mark and unmark (`principals_mark_audit`); the tables `charter_suggestions`,
`charter_notices` and `charter_notices_seen`, empty; and the trigger `memory_events_charter_guard`, which refuses a
change of a charter by an AI client's login that is not marked and notes every other change for its person.
`memory_event_channel_hold` is replaced in place (045's body, with a marked login's change of a charter decided as a
person's own write is). `dispatch_set_rules` is dropped and made again with a ninth argument, `p_client` (default
null), so a marked login may set a project's ship rule and permission mode; any other AI client's login is refused as
before, in the same words. It adds `suggest_charter`, `apply_charter_suggestion`, `dismiss_charter_suggestion`,
`see_charter_notice`, `principal_marked`, `memory_in_charter` and `memory_charter_voice`, and puts the three tables in
`checked_tables()`. No memory or project changes. One NOTICE counts the charters in a project's box and says no login
is marked. From then on, an AI client's change of a charter answers `suggested` until the operator marks a login.

## 133 `charter_reader_suggests` (new, provisional number)

Migration 133 requires 132, and refuses in its own words before it, and when run a second time (it finds
`suggest_charter` no longer as 132 left it). It replaces `suggest_charter` in place, same arguments: 132's body line
for line, with the lock that `memory_for_change` took written out (the memory's `resources` row, then the memory, both
`FOR UPDATE`, and the same re-check under the lock, answering an unknown memory as before), and without its refusal of a
login that may not change the memory. So storing a suggestion needs only that the login reads the charter; applying one
still runs the ordinary writers under the applying person's rights. It stays SECURITY DEFINER, its search path is
pinned again, and PUBLIC may not execute it. No table, row or other function changes, and nothing is backfilled.

## 134 `goal_good_to_go` (new, provisional number)

Migration 134 requires 133, and refuses in its own words before it ("Migration 134 follows 133 (a reader suggests):
upgrade to it first") and when run a second time, or after part of it ran ("Migration 134 has run already, or in part:
tell the maintainers"). It makes Good to go on a goal (docs/dev/dispatch.md, Goals). `work_approvals` takes the source
`goal`, a withdrawal of the way `goal` (each check rebuilt from the names it takes now, with the new one added, as 117
did) and a nullable column `goal`, set exactly when the source is `goal`, with an index of a goal's pieces.
`work_agent_filings` takes two nullable columns, `goal` and `serves` (the done-line a piece names, as the goal held it).
It adds `work_done_lines`, `work_goal`, `work_goal_item`, `charter_hard_rules_of`, `charter_hard_rules`,
`work_goal_cover` and `work_goal_stop`, and two triggers, `work_goal_approval` on `work_approvals` and
`work_goal_finished` on `memory_work`. `dispatch_ineligible`, `dispatch_claim_guard` and `work_board_choice` are patched in
place, one clause at a time, each anchor checked to occur once, so every earlier change to their bodies stays.
`work_agent_file` is dropped and made again with two more arguments, `p_goal` and `p_line` (default null), so every
earlier caller's arguments mean what they did; it stays the only SECURITY DEFINER among them and checks its caller as
117's did. `work_agent_filed_waiting` leaves out a piece that names a done-line. Every function it adds or replaces has
its search path pinned, and PUBLIC may not execute it. No existing row changes: every approval and filing keeps its
values, with `goal` and `serves` null, and no notice is written and no ticket moves when it runs, so dispatch need not
be paused. One NOTICE counts the open milestones that are goals and those that are not, the goals already approved, the
approvals in force by source, and the projects whose charter has a Hard rules section.

## 135 `goal_checker` (new, provisional number)

Migration 135 requires 134, and refuses in its own words before it ("Migration 135 follows 134 (Good to go on a goal):
upgrade to it first") and when run a second time, or after part of it ran ("Migration 135 has run already, or in part:
tell the maintainers"). It adds the fresh checker (docs/dev/dispatch.md, The checker). `work_receipts` takes the source
`checker` (its check rebuilt from the names it takes now, with the new one added), and `dispatch_log` the events `look`,
`check`, `dispute`, `checker` and `looked` (before the rule it has now, as 131 did). Two new checked tables,
`work_goal_looks` and `work_goal_findings`, are written only through five SECURITY DEFINER functions that check their
caller is the engine's own login (`work_goal_look_ask`, `work_goal_look_launch`, `work_goal_look_follow`,
`work_goal_look_report` and `work_goal_finding_dispute`). It adds the readers `work_goal_look_now`, `work_goal_look_clear`,
`work_goal_passed`, `work_goal_piece_held` and `work_goal_piece_waits`, the helpers `work_goal_look_lead`,
`work_goal_look_notice`, `work_goal_look_supersede` and `work_goal_card`, and five triggers: `work_goal_look_open` and
`work_goal_look_stop` on `work_approvals`, `work_goal_look_finished` on `memory_work`, `work_goal_look_guard` on
`memory_work_claims` and `work_goal_look_settled` on `work_receipts`. No existing function body is replaced. Every function
it adds has its search path pinned, and PUBLIC may not execute it. No existing row changes: no look is made for a goal
approved already, so it goes on as before, and no notice is written and no ticket moves when it runs, so dispatch need
not be paused. One NOTICE counts the open goals, those approved already (kept with no look) and the open checks under
Needs you.

## 136 `grill_ideas` (new, provisional number)

Migration 136 requires 135, and refuses in its own words before it ("Migration 136 follows 135 (the fresh checker):
upgrade to it first") and when run a second time, or after part of it ran ("Migration 136 has run already, or in part:
tell the maintainers"). It starts the grill from the ideas inbox and keeps its verdicts (docs/dev/grill.md, An idea from
the ideas inbox), and approves a bug a person reports themselves (docs/dev/dispatch.md, A bug a person reports). One new
checked table, `grill_verdicts`, is written only by `grill_verdict_keep`, a SECURITY DEFINER function that checks its
caller (a harness or app login) and refuses what `grill_verdict_refusal` (also a definer) refuses. It adds the readers
`work_idea_of`, `work_idea`, `grill_verdicts_of`, `idea_grill_refusal` and `work_reported_by`, and one trigger,
`work_owner_report` on `memory_events` (event `work_set`). `work_approvals` takes the source `reported` (its check rebuilt
from the names it takes now, with the new one added, as 134 did). No existing function body is replaced. Every function
it adds has its search path pinned, and PUBLIC may not execute it. No existing row changes: no bug filed before it is
approved, and no notice is written and no ticket moves when it runs, so dispatch need not be paused. One NOTICE counts
the ideas in the inbox, the open bugs in projects a T3 dispatches (left as they are) and the logins marked as speaking for
their person, whose bug reports approve themselves from then on.

## 137 `goal_learn` (new, provisional number)

Migration 137 requires 136, and refuses in its own words before it ("Migration 137 follows 136 (from the ideas inbox):
upgrade to it first") and when run a second time, or after part of it ran ("Migration 137 has run already, or in part:
tell the maintainers"). It asks the Learn question when the owner closes a goal (docs/dev/dispatch.md, Closing a goal: the
Learn question). One new checked table, `goal_learnings`, is written only by `goal_learn`, a SECURITY DEFINER function
that refuses every login but the app's and what `goal_learn_refusal` refuses; for a no or a partly it inserts a suggestion
into 132's `charter_suggestions` (replacing one waiting for the same project, as a newer suggestion does). It adds the
readers `charter_with_learned`, `goal_learn_title`, `goal_learn_charter`, `goal_learn_refusal` and `goal_learn_state`, and
no trigger. No existing function body is replaced. Every function it adds has its search path pinned, and PUBLIC may not
execute it. No existing row changes: no suggestion is made until the owner answers, and no notice is written and no
ticket moves when it runs, so dispatch need not be paused. A goal closed before it, in a project with a charter, asks its
question under Needs you on Agent Team (starter version 26) and on Projects from then on. One NOTICE counts the goals, those Done in a project with a charter (whose question
waits from then on) and the charter suggestions waiting, which it leaves as they are.

## 138 `claim_recovery` (new, provisional number)

Migration 138 requires 137, and refuses in its own words before it ("Migration 138 follows 137 (the Learn question):
upgrade to it first") and when run a second time, or after part of it ran ("Migration 138 has run already, or in part:
tell the maintainers"). It lets a lead end a claim no live thread can use (docs/dev/dispatch.md, Recovering a claim). It
adds no table. It adds `dispatch_thread_live` and `dispatch_claim_recovery`, two readers, and `dispatch_recover_claim`, a
SECURITY DEFINER function that refuses every login but dispatch's own (the engine, once T3 showed the call in the lead's
own run) and every claim but one under the ticket's grant in force whose thread is the lead's own, has stopped, or was
never found while nothing else of its lane or the lead's children may still be working. `dispatch_log`'s event check
takes `recover` (rebuilt from the names it takes now, with the new one added, as 131 did). No existing function body is
replaced. Every function it adds has its search path pinned, and PUBLIC may not execute it. No existing row changes: no
claim ends and no ticket moves when it runs, so dispatch need not be paused. One NOTICE counts the live dispatched claims
and those whose lead may now end them, each way.

## 139 `locked_vault` (new, provisional number)

Migration 139 requires 138, and refuses in its own words before it ("Migration 139 follows 138 (claim recovery): upgrade
to it first") and when run a second time, or after part of it ran ("Migration 139 has run already, or in part: tell the
maintainers"). It adds locked things (docs/security.md, Locked things; docs/dev/family-accounts.md section 7). Four new
checked tables, `vault_recovery_keys` (the household's recovery public key), `vault_keys` (one vault per person: the
passphrase's PBKDF2 settings, the vault key wrapped under it and to the recovery key, and a SHA-256 check of the key),
`vault_items` (what is locked: owner, kind, size, dates and ciphertext) and `vault_recoveries` (a recovery waiting at
most 24 hours), are written only by its SECURITY DEFINER functions (`vault_status`, `vault_setup`, `vault_passphrase`,
`vault_list`, `vault_item`, `vault_lockable`, `vault_lock_memory`, `vault_lock_document`, `vault_original_named`, `vault_remove`,
`vault_recover_people`, `vault_recover_start`, `vault_recover_issue`, `vault_recover_take`, `vault_recover_finish`), each
refusing every login but a person's own signed-in session (`vault_person`), and the recovery steps every one but a
Family admin's. A trigger function, `vault_audit`, writes the setup audit for the first, second and fourth table, never a
key or a code. `checked_tables()` is rebuilt with the four added, as 137 did. No existing function body is replaced.
Every function it adds has its search path pinned, and PUBLIC may not execute it. No existing row changes and nothing is
locked when it runs, so nothing need be paused. One NOTICE says the tables were added, empty.

## 143 `archive_finished_leads` (new, provisional number)

Migration 143 requires 142, and refuses in its own words before it ("Migration 143 follows 142 (dispatch supervision):
upgrade to it first") and when run a second time, or after part of it ran ("Migration 143 has run already, or in part:
tell the maintainers"). It lets automatic archive find the completed sessions of closed leads
(docs/dev/dispatch.md, Proactive supervision). `dispatch_hygiene` takes `kind` (`read`, the default, for every row already
there; or `listed`, a finished session listed for a person with its reason). A new reader, `dispatch_archive_sessions`,
gives every unarchived session of a closed lead's tree its hold and reason, and `dispatch_archive_candidates` is dropped
and made again over it, with the columns it had and `parent_thread`; no view or function reads either. No function or
table is replaced and no row moves: nothing is archived or listed when it runs, so dispatch need not be paused, and an
engine of the release before reads the new candidates view by its old columns. One NOTICE counts the sessions of closed
leads eligible now, for a person to review, waiting and protected.

## 144 `archive_gone_tickets` (new, provisional number)

Migration 144 requires 143, and refuses in its own words before it ("Migration 144 follows 143 (archive finished leads):
upgrade to it first") and when run a second time ("Migration 144 has run already: tell the maintainers"). It remakes
`dispatch_archive_sessions` in place (`CREATE OR REPLACE VIEW`, the same columns in the same order), so
`dispatch_archive_candidates` over it stays as it is. One hold changes (docs/dev/dispatch.md, Proactive supervision): a
session tied to a ticket that is gone (no longer listed as work: forgotten, trashed, marked wrong, past its validity, or
its record missing) goes to review with its own reason, where 143 protected it as held, private or in another project
and never showed it; a ticket that still exists and is private, held or in another project keeps the session protected.
Unfinished work and an unverified closing report are read over the tickets still listed. No table or function changes
and no row moves: nothing is archived or listed when it runs, so dispatch need not be paused, and an engine of the
release before reads the view by the same columns. One NOTICE counts the sessions of closed leads eligible now, for a
person to review (and how many of those are tied to a deleted or ended ticket), waiting and protected.

## 145 `standing_rules` (new, provisional number)

Migration 145 requires 144, and refuses in its own words before it ("Migration 145 follows 144 (archive gone tickets):
upgrade to it first") and when run a second time, or after part of it ran ("Migration 145 has run already, or in part:
tell the maintainers"). It adds the owner's standing rules for agents (docs/security.md, The standing rules for agents;
docs/dev/dispatch.md, Standing rules): a core capsule slot, `agent-rules`, for one Family memory. `memories`' unnamed
check of the core slots is dropped (it refuses unless it finds exactly one) and made again as `memories_core_slot` with
`agent-rules` added, beside a new `memories_agent_rules_household` (a memory in that slot is the household's).
`set_memory_capsule` (130's) and `memory_charter_voice` (132's) are replaced in place with the same arguments.
`charter_suggestions` takes `slot` (`charter`, the default for every row already there, or `agent-rules`), its
`project_id` may be null only for `agent-rules`, and one suggestion waits for that slot (a partial unique index).
`suggest_charter` (133's) and `apply_charter_suggestion` (132's) are replaced in place with the same arguments, the slot
carried; `dismiss_charter_suggestion` is unchanged. It adds the readers `memory_in_agent_rules`, `standing_rules` and
`suggestion_slot`, and one trigger on `memory_events`, `memory_events_agent_rules_guard`, 132's guard for the new slot.
Every function it adds or replaces has its search path pinned, and PUBLIC may not execute it. No memory moves: the slot
is empty until the owner applies a suggestion or puts a memory there in the app, so no agent is given standing rules
until then. No notice is written and no ticket moves, so dispatch need not be paused. An engine of the release before
reads every charter suggestion as before, but would list one for the new slot without a project: roll the engine with
the migration. One NOTICE counts the memories in the slot and the charter suggestions kept.

## 146 `team_records` (new, provisional number)

Migration 146 requires 145, and refuses in its own words before it ("Migration 146 follows 145 (standing rules): upgrade
to it first") and when run a second time, or after part of it ran ("Migration 146 has run already, or in part: tell the
maintainers"). It makes a Family work item a team record with per-person scopes on (docs/security.md, Household tickets
are team records): any login that reads Family may change its words and tags, append to it, change its work fields and
link from it. It adds `memory_team_record`, `memory_for_team_change` and `dispatch_work_for_team_change`, and replaces
five functions in place, one line each, from their current definitions (`pg_get_functiondef`), refusing to run if that
line is not there exactly once: `update_memory`, `append_memory`, `update_memory_work`, `link_memories` and
`infer_memory_links`, all with the same arguments, so every caller is answered as before. `memory_for_change`,
`memory_may_change`, the claim writers and 132's and 145's guards on `memory_events` are untouched. Every function it
adds has its search path pinned, and PUBLIC may not execute it. No row changes and no ticket moves, so dispatch need not
be paused. An engine of the release before runs against it unchanged (the functions keep their arguments and answers);
only who is refused changes. One NOTICE counts the Family work items that are team records and how many a person wrote.
A later migration that replaces one of the five functions from its text must keep the new line.

## 147 `star_record` (new, provisional number)

Migration 147 requires 047's search vector and guard, and refuses in its own words before them ("The star record
migration follows 047 (search vector): upgrade to it first") and when run a second time ("The star record migration has
run already: tell the maintainers"). It adds `resources.relationship_record`, a stored generated column: the row's
`relationship_snapshot` without `Embedding`, `MapEmbedding` and `MapEmbeddingModel`, null for a row with no snapshot,
which every read of the map but a rebuild's with vectors reads (docs/dev/performance.md, What a dashboard read asks the
map). PostgreSQL computes it at every insert and update, after the BEFORE triggers, so every writer of a snapshot (the
engine's star saves, 009's trigger that marks a record Unavailable, a quarantine restore) keeps it in step and none
names it. `guard_memory_resources` (047's) is replaced in place, line for line, with the new column left out of its
whole-row comparison as `search_english` is; its search path is pinned and PUBLIC may not execute it. Adding the column
rewrites `resources` once under its lock (well under a second at a few thousand rows). No record changes and no ticket
moves, so dispatch need not be paused. An engine of the release before runs against it unchanged (it never names the
column); this release's engine reads the column, so it needs the migration. A later migration that replaces
`guard_memory_resources` must keep the column out of the comparison, and one that copies whole `resources` rows must
leave the generated column out.

## 148 `supervision_retired` (new, provisional number)

Migration 148 requires 147, and refuses in its own words before it ("Migration 148 follows 147 (star record): upgrade
to it first") and when run a second time ("Migration 148 has run already: tell the maintainers"). It adds one event
name, `supervision_retired`, to `dispatch_log_event_check`, as 141 and 142 added theirs: the check is read, dropped and
made again with the name in front of every name it allowed. The minute pass writes that event when it retires a
supervision review the orchestrator's account move left unanswerable (docs/dev/dispatch.md, Proactive supervision). No
table, view or function changes, no row changes, no notice, and no ticket moves, so dispatch need not be paused. An
engine of the release before runs against it unchanged (it never writes the name); this release's engine writes it, so
it needs the migration.

## 149 `public_release_calls` (new, provisional number)

Migration 149 requires 148, and refuses in its own words before it ("Migration 149 follows 148 (supervision retired):
upgrade to it first") and when run a second time, or after part of it ran ("Migration 149 has run already, or in part:
tell the maintainers"). It adds the public release calls (see Public release calls in docs/dev/work-layer.md): the readers `release_code_ticket`, `release_call`, `release_call_word`, `release_calls_on`,
`release_call_required`, `release_call_needed`, `release_call_open`, `release_call_how` and `release_call_done_refusal`;
`release_call_set` and `release_call_owner_reason`; the trigger `memory_release_call` on an update of `memories.tags`
(`release_call_tags`), which keeps one call tag of the three; `work_owner_state` and `work_owner_close` with a `call`
argument, the older signatures now calling them with none; and `dispatch_release_calls`, the supervision backstop
(docs/dev/dispatch.md, Release calls backstop). It patches `work_report` (two lines) and `update_memory_work` (one line)
in place from their current definitions (`pg_get_functiondef`), refusing to run if an anchor is not there exactly once
("Migration 149 found an unexpected <function>: tell the maintainers"). Every function it adds or changes has its search
path pinned, and PUBLIC may not execute it. No row changes, nothing is backfilled and no ticket moves, so dispatch need
not be paused; nothing is gated until a project's Decisions note says `Public release calls v1: on`. One NOTICE counts
the opted-in projects and their Done code tickets with no call or a pending one. An engine of the release before runs
against it unchanged (its owner writes call the older signatures, refused only on Done of a code ticket with no call in
an opted-in project); this release's engine passes the call, so it needs the migration. A later migration that
replaces `work_report` or `update_memory_work` from its text must keep the lines this one adds.

## 150 `team_record_unlink` (new, provisional number)

Migration 150 follows 149 (public release calls); it needs only 148 and 146, and refuses in its own words before
148 ("Migration 150 follows 148 (supervision retired): upgrade to it first") and when run a second time, or after part
of it ran ("Migration 150 has run already, or in part: tell the maintainers"). It lets a login remove a `depends_on`
link from a Family work item that is a team record for it (migration 146; docs/security.md, Household tickets are team
records; team dependency removal). It adds `memory_team_unlink(uuid,made_links,boolean)` and replaces `memory_link_may_remove`
(052, as 062 replaced it) in place, one line, from its current definition (`pg_get_functiondef`), refusing to run if
that line is not there exactly once; its arguments, its answer for every other link and the refusal's words are
unchanged. `unlink_memories` and the `connections` read both call it, so neither changes. Both functions have their
search path pinned, and PUBLIC may not execute them. No row changes and no ticket moves, so dispatch need not be paused;
a ticket whose last open `depends_on` link a client removes starts under its approval at dispatch's next pass, as when
its prerequisite is finished. An engine of the release before runs against it unchanged (only who is refused changes).
One NOTICE counts the `depends_on` links from a Family work item that it opens. A later migration that replaces
`memory_link_may_remove` from its text must keep the new line.
