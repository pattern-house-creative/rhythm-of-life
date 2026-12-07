# Family accounts: architecture and security audit

This design describes individual sign-in, Household sharing and encrypted vaults. Sections 1–4
record the architecture and the starting point before those features shipped. For the current settings,
sign-in steps and visibility rules, see [Security](../security.md#signing-in) and [Collection visibility](#collection-visibility).
The owner is the adult who runs the install. Examples use two fictional adults.

## 1. In plain words

Today, whoever reaches the household app sees everything in it, and whoever runs the NAS can read everything in its
database and backups ([../security.md](../security.md) lines 8-21 and 551-555). This plan gives each adult their own
sign-in on the app and the phone launcher, and lets the household's shared AI account act for whichever adult its
secret word names. Everything then sits at one of three levels:

- **Private**: you alone.
- **Household**: every adult signed in at home.
- **Guest**: one dashboard you share with named people outside the home, through the guest door that is already built.

Most of the hard parts already exist and are switched off: the rules that keep one person's things from another,
one-time sign-in codes, and AI tokens tied to one person. What is missing is mostly the front door: a page to type a
code, sign-out and switching on the phone, a Members page, a way for the shared AI account to act for the adult who is
typing, and a Share with Household button.

Sign-in keeps the other adult out of your Private things in the app and the launcher. The shared AI account goes by a
secret word, which is a convenience and not protection: whoever types in it can reach the Private things of the
person it takes them for. Sign-in does not keep out whoever runs the NAS: they can still read Private things in the
database and in backups. Only locked things, which come after the family beta, are hidden from the NAS, backups,
search and AI. The owner keeps a recovery key that can open anything locked.

```mermaid
flowchart LR
  O["The owner<br/>app, launcher"] --> PO["The owner's Private"]
  O --> H["Household"]
  S["A second adult<br/>app, launcher"] --> PS["The second adult's Private"]
  S --> H
  A["The shared AI account"] -->|no word: the owner| PO
  A -->|the second adult's word| PS
  A --> H
  W["A wall screen"] --> H
  G["A guest<br/>emailed code"] --> D["One dashboard<br/>shared with them"]
  PO -.-> VO["The owner's locked things<br/>after the beta"]
  PS -.-> VS["The second adult's locked things<br/>after the beta"]
  N["Whoever runs the NAS"] -.->|database and backups| X["Every Private and Household thing,<br/>never what is locked"]
```

Section 4 explains the six design choices summarized below.

| | Decided |
|---|---|
| (a) AI with one shared ChatGPT account | The shared account acts for whoever its secret word names, the owner when none, and reads that person's Private and the Household. A convenience, not protection. |
| (b) Where the vault's backup key lives | A recovery kit, kept off the NAS beside the backup password but as its own entry, and on paper. The NAS holds only its public half. |
| (c) What a vault holds | A Lock option on any Private note or small file: locked in place, its plain copies removed, opened with a vault passphrase on the web app and the launcher. Never searched, mapped or read by AI. |
| (d) The launcher's sign-in | One person per phone, signed in through the household app's own sign-in page; switching is sign out, then sign in. |
| (e) The household admin | The owner, with a Members page in the app to invite and remove members and make sign-in codes. |
| (f) Moving Household things to Private | A Make private action: your own things move as built; a thing nobody wrote can be made yours once, and the others see it was moved. |

Later sections refer to these design decisions by number.

1. Three levels: Private, Household and guest. Inside the household nobody picks single people.
2. Q-153 (no login in the household app) is reversed for the household app; the guest door stays exactly as built.
3. Protection is sign-in plus a small locked vault per person. Encrypting all private content is out.
4. The owner keeps a recovery key for every vault, so the owner could open any vault; the docs and the vault say so.
5. The first version is for two adults; more adults later with the same sign-in and no extra roles.
6. Everything in Rhythm today stays Household at the switch. Nothing moves by itself.
7. The order: this audit, then sign-in, private spaces and Household sharing, then the family beta; the vault is its
   own release after the beta.

## 2. Implementation before individual sign-in

Status words: **working** (on and used), **built, off** (in the code, switched off or refused), **incomplete** (some
of it is missing), **absent** (not found).

| Area | Status | What is there | What later pieces build on |
|---|---|---|---|
| People and Family membership | working, host only | `people` in `rhythm.yaml` become subjects at each start (`Principals.Install`, `engine/src/Core/Principals.cs:591`); the operator adds, removes and makes admins with `rhythm family add`, `remove`, `admin`, `unadmin` (`engine/src/Cli/ScopeCommands.cs`; [memory.md](memory.md) section 4); suspend, unsuspend and offboard (`OffboardingTests`). No page in the app shows or changes members; the admin view is not built ([memory.md](memory.md) line 164) | membership, the admin role and the setup audit, as they are |
| Per-person memory scopes (`memory.scopes`) | built, off | accepted by this engine (`MemorySettings.ScopesAccepted = true`, `engine/src/Core/MemorySettings.cs:33`); one predicate on every read path ([memory.md](memory.md) section 7; `MemoryScopeTests` lists every tool and route and fails on a new one); switching on only narrows, and the mode is kept in the database so a lost setting cannot widen it ([memory.md](memory.md) 6.2; `MemorySettingsDatabaseTests`). Off on every install ([../security.md](../security.md) lines 16-21) | private workspaces switch it on; nothing to rebuild |
| Viewer sessions (`app.viewers`), the app's per-person sign-in | built, off and refused | refused by the engine and the app until a reviewed change (`ViewerSettings.Accepted = false`, `engine/src/Core/ViewerSessions.cs:17`; `viewersAccepted = false`, `app/server/viewerGate.ts:5`); a one-time code made on the host (`rhythm viewer invite`), an HttpOnly cookie holding only a random handle, a credential the app's server derives from it (`app/server/viewerScope.ts`), 30 days at most, sign-out, revoke and suspend ([../security.md](../security.md) Viewer sessions; `ViewerSessionDatabaseTests`, `ViewerSessionScopeTests`, `app/tests/viewer-session.test.ts`, `viewer-off.test.ts`, `viewer-corners.test.tsx`). A browser that changes login takes a new screen id (`takeNewScreenId` in `app/src/screens.ts`; `app/tests/screen-login.test.tsx`) | sign-in turns this on and adds the missing pages |
| The app's sign-in page, sign-out and Family choice on uploads | absent | no code in `app/src` calls `/api/viewer`; [../security.md](../security.md) lines 637-638 say the code page and the Family control are not built | individual sign-in |
| App login in general | absent, by decision | the app has no login (Q-006, Q-153; [../security.md](../security.md) lines 8-11); a request with no session cookie is the household view (`app/server/viewer.ts:31`). The app's server sits on the `internal` network with installed plugins and the titles model (`deploy/compose/compose.yaml:37-40`, `app.compose.yaml:34-37`), so they reach it with no credential and get the household view | Q-153 is reversed for the household app (section 4) |
| AI and MCP credentials | working | one harness token per client, optionally bound to a person (`rhythm token create <name> --person <id>`; [../security.md](../security.md) line 68); expiry, last use and a log line per call (lines 78-81); a host rule for the public AI name (`engine.hostRoles`, [../configuration.md](../configuration.md) line 51); a separately revocable read-only `reader` credential (lines 61-63). A terminal login per person (line 70) | each adult's own AI binds to their person; the shared account keeps a household token |
| OAuth for hosted ChatGPT | working where turned on (off by default) | the consent page takes any enabled harness token (`engine/src/Core/OAuth/OAuthServer.cs:221-222`) and the grant speaks for that token's principal (`:233`), checked again with its person at every access and refresh (`:134`); one client id, exact callbacks ([../../harness/chatgpt/oauth.md](../../harness/chatgpt/oauth.md); `OAuthConfigTests`, `OAuthDatabaseTests`). So one ChatGPT connection is one principal: a person's, if a person-bound token was typed at consent | (a) below; no engine change for the recommended option |
| The OpenAI tunnel | working where turned on | one harness token for everyone in the associated ChatGPT workspace ([../security.md](../security.md) lines 118-121) | bind it to no person, as (a) recommends |
| The guest door (dashboard sharing) | working | its own container and host name, Cloudflare Access with an emailed code, one share-door token, every check in the engine ([../security.md](../security.md) lines 208-296; [sharing.md](sharing.md)). Shares are made only by the app's login with **no person**: `share_owner` refuses any other (`engine/migrations/122_dashboard_sharing.sql:191-197`). A guest's reads use the household's app login (`122_dashboard_sharing.sql:428`; `125_guest_changes.sql:292`). Tests: `ShareTests`, `ShareWriteTests`, `AccessTokenTests`, `ShareArgumentTests`, `app/tests/share-server.test.ts`, `share-page.test.tsx`, `sharing.test.tsx` | kept as built for guests; its owner side must accept a signed-in adult (section 7) |
| Databases and backups | working | one Postgres; the engine's login cannot change the schema (`EngineLoginTests`; [../security.md](../security.md) lines 142-144). A backup is the whole database and archive, every scope, under the backup password ([../backups.md](../backups.md) lines 27-35); a restore disables every token, session and share (`engine/backup/restore-quarantine.sql`; `MemoryRestoreTests`). An off-site copy recipe exists ([../backups.md](../backups.md) lines 85-105) | the vault adds encrypted rows only; backups need no change |
| Adapters and connected accounts | working | each adapter's rows land under its `owner` setting ([../configuration.md](../configuration.md) lines 106-116); with scopes on a person's adapter rows are Private unless the person or the operator records a source share (`rhythm share add`; [memory.md](memory.md) lines 148-153); `app_connectors` and `app_sync` list only what the caller reads (`ConnectorDatabaseTests`, `SyncRequestsTests`). Connection keys live in the engine's data folder, not the database or backups ([../security.md](../security.md) lines 717-719) | the switch-on keeps every source Household (section 5) |
| Dashboards and their feeds | working, incomplete for this plan | every feed reads through the predicate ([memory.md](memory.md) 7.3; `MemoryDashboardTests`, `DerivedScopeTests`). A dashboard lands in the narrowest scope of what it cites, and a next version never widens it ([memory.md](memory.md) line 1187): a person's dashboard of Household data lands in the Household, and there is no step to share a Private one with the Household. Every existing dashboard has no person author ([memory.md](memory.md) line 209). A Family dashboard whose log names no subject logs as the first person in `people` after the switch ([../security.md](../security.md) lines 575-579) | Private by default and Share with Household |
| Background jobs | working | the engine's jobs read everything as system principals and write in the subject of what they read ([memory.md](memory.md) section 9, lines 2105-2127); the daily insight is an AI client and reads as its token | unchanged; tested per scope in the matrix |
| Map rebuild, search and the semantic index | working | the rebuild reads everything and each reader is served only its own stars (`RelationshipEngine.Served`; [sky-selection.md](sky-selection.md) rule 2); passages and vectors follow their record ([memory.md](memory.md) section 8); index counts are hidden from everyone with scopes on (`ModelStatusDatabaseTests`). Tests: `RecallScopeTests`, `RecallStarsScopeTests`, `SkySelectionTests`, `ScreenScopeTests` | unchanged; the vault stays out of all of it |
| Caches | working, incomplete for switching people | the app's server keeps tool listings per token (`app/server/engine.ts:526-528`); no other data cache was found in `app/server`. The service worker caches static files only (`runtimeCaching: []`, `app/vite.config.ts:137`). The browser keeps the screen's identity and Home's layout, tiles and grid in `localStorage` per browser, not per person (`app/src/screens.ts:646-968`), and Settings > Sharing keeps when notes were last read (`app/src/sharingStore.ts:142-151`). The engine folds a share's feed reads for five seconds ([sharing.md](sharing.md) line 122). The launcher keeps data in memory only and its web views cache scripts and styles ([../../apps/android-launcher/README.md](../../apps/android-launcher/README.md) lines 202-206) | per-person keys or clearing on sign-out |
| Exports | working, host only | `rhythm export --person <id>` writes what that one reader reads ([memory.md](memory.md) lines 1992-2028; `MemoryArchiveTests`); a snapshot is pixels on the device only ([../security.md](../security.md) lines 765-770) | unchanged; the vault exports ciphertext or nothing |
| The Android launcher | working, no per-person sign-in | holds no token and uses the web app's session through its web view's cookies, for its own requests too (README lines 212-213; `HouseholdClient.kt:35`); "Open household sign-in" opens the install's own page in its reader (`MainActivity.kt:980`); a sign-in that leaves the install's address, as Cloudflare Access does, is refused (README lines 218-220); a 401 or 403 stops showing data and points to sign-in (`RestrictedWeb.kt:105`, `:177`); "Disconnect and clear web session" clears cookies, storage and cache (README lines 144-145); "No per-person sign-in" (README line 223) | the launcher reuses the web app's sign-in (d) |
| Audit trails | working, not shown | memory changes (`memory_events`, migration 025), setup changes (memberships, admins, source shares, tokens, sessions, suspensions, the switch: `admin_events`, migration 037, `Core/AdminAudit.cs`; `AdminAuditTests`), the guest door's add-only history (migration 122). Whoever holds the database can still rewrite them, and the setup trail is shown nowhere ([../security.md](../security.md) lines 561-565) | moves to Private and vault recoveries are recorded there |

**Subsequent changes.** The browser assigns a new screen identity when its login changes.
Migration 127 selects the reader of a guest share from its maker and the current scopes setting.
See [Dashboard sharing](sharing.md) for the current read and write rules.

## 3. Threat model

Who or what we protect against, and where each stands.

| Who or what | Today | With sign-in (the beta) | With the vault (after the beta) |
|---|---|---|---|
| The other adult at home | reads everything | reads only their own Private and the Household, on the app, launcher, map, search, dashboards, AI tools and exports | the same |
| Someone holding a signed-in phone or browser | reads everything | reads what that person reads, until sign-out, revoke or 30 days ([../security.md](../security.md) lines 627-628) | still needs the vault passphrase |
| A wall or kitchen screen in a shared room | shows everything | shows the Household only (a screen code, section 5) | the same |
| A guest outside the home | one shared dashboard | unchanged | unchanged |
| Anyone using the shared ChatGPT account, and its provider | reads and writes everything its token reaches | the Private of whoever the account takes them for (the owner unless the second adult's word is used) and the Household (a); both adults' answers stay in that account's chat history, which either can open | never what is locked |
| A leaked AI token | everything | what its person reads; refused at once when revoked; a leaked shared-account token reads either adult's Private | never what is locked |
| Hostile text steering an AI client (a document, a guest's note) | what that client's token reaches; held writes ([../security.md](../security.md) lines 263-268, 380-387) | narrower: the Private of the person the call acts for, and the Household | never what is locked |
| Another container on the stack's `internal` network | the household view of the app, with no credential (A-SEC-1) | must get nothing without a session (section 5) | never the vault |
| Someone on the home network or tailnet | the app, with no login | the sign-in page only; the network stays the outer gate ([../security.md](../security.md) lines 631-632) | the same |
| A Family admin | reads everything | can make a sign-in code for any member and so sign in as them; recorded in the setup audit | the same, but not what is inside a member's vault, which opens with that member's passphrase |
| Whoever runs the NAS (the operator): the database, `secrets/`, `.env`, `rhythm` commands | everything | still everything: every Private and Household thing, in the database and in backups ([../security.md](../security.md) lines 551-555) | not what is inside a vault from the database, backups, logs or the index; the owner's recovery kit opens any vault (decision 4) |
| Someone with only a backup copy (the off-site copy, a stolen disk) | everything, with the backup password | the same | not what is inside a vault: the backup holds no passphrase and no recovery kit |
| Someone who controls the client code the NAS delivers (a changed app image, a compromised host) | everything | everything a signed-in person sees | can capture a vault passphrase the next time a vault is opened with that code. The vault does not protect against this |

Said plainly:

- **Sign-in protects you from other people.** The other adult, a guest and a shared screen cannot read your Private
  things through the app, the launcher, the guest door or an AI login of the other adult's own.
- **The shared AI account goes by a secret word.** It acts for the second adult when it hears their word and for the
  owner otherwise. Rhythm cannot tell who is typing, so a missed or guessed word, or anyone reading that account's chat
  history, reaches the other adult's Private things there. The shared-account cue is a convenience (section 4a).
- **Sign-in does not protect you from the operator.** Whoever runs the NAS, or holds its database or a backup and its
  password, reads every Private thing outside a vault. The docs and the app must say so.
- **The vault adds one thing:** what is locked is encrypted on the person's device and stored only as ciphertext, so
  the database, backups made after the lock, logs, search, the map and AI never hold it in plain text. It does not stop
  someone who changes the code the NAS serves, it does not stop the owner, who holds the recovery kit, and a thing
  locked after it was saved stays plain in backups made before the lock until they age out.

## 4. Design choices

Each subsection describes the selected behavior and its trade-offs.

### (a) AI clients while two adults share one ChatGPT account

**Decided: the secret word.** The shared account keeps working as it does today: the AI goes by the identity cue the
second adult uses, and takes the owner when there is none. Its connection (OAuth or the tunnel) is bound to a new
shared-account token for the household's adults; each call names the person the AI takes to be typing, the owner when
it names none, and the engine reads and writes as that person: their Private and the Household. What it saves lands as
that person's would, Private unless the call asks for the Household. The shared account cannot verify who typed the cue. A missed or guessed cue can expose
another adult's Private records, and both adults' answers remain in the shared chat history.
Anyone who obtains that shared credential may act for either adult.
The app, the launcher and any AI login an adult uses alone stay strict. Scheduled tasks in the shared account, such as
the daily insight, act for the owner. The shared-account token can act for the adult named in the request.

What the code does: an OAuth grant speaks for whichever harness token was typed at consent
(`OAuthServer.cs:221-233`), so one ChatGPT connection is one principal. The OpenAI tunnel uses one token for its whole
workspace ([../security.md](../security.md) lines 118-121). Everyone who uses a ChatGPT account uses its connectors and
sees its conversations; Rhythm cannot tell who is typing.

- **Recommended by the audit, not chosen: the shared account reads the Household only.** Its connection (OAuth or the
  tunnel) is bound to a token with no person, which with scopes on reads and writes the Household alone
  ([memory.md](memory.md) section 2, "household view"). Each adult reaches their own Private through an AI login only
  they use: a ChatGPT account or seat of their own, Claude, or a coding agent, with a token bound to them
  (`rhythm token create <name> --person <id>`, typed at that client's own OAuth consent or sent as a bearer). No engine
  change.
- **Alternative: the connect page asks who is signing in.** The consent takes a person's sign-in instead of a token.
  Still one ChatGPT account: the other adult can open the same connector, and every answer with Private text stays in
  the shared chat history and the provider's memory.
- **Alternative: two connectors in the shared account, one per adult.** The same leak, and twice the set-up.

Trade-off: the recommended option costs each adult an AI login of their own for Private work; the alternatives cost
nothing but give privacy in name only. The daily insight scheduled in the shared account then reads and writes the
Household only.

### (b) Where the vault's backup key lives, and how a recovery runs

**Decided: the recovery kit, as recommended.**

- **Recommended: a recovery kit off the NAS.** When the first vault is set up, the owner's browser makes a recovery
  key pair with the browser's own cryptography (WebCrypto). The NAS keeps only the public half, and each vault's key
  is also locked to it. The private half is shown once as a recovery kit (text and a QR code) that the owner keeps in a
  password manager reachable without the NAS, as an entry of its own beside the backup password
  ([../backups.md](../backups.md) line 43), and on paper. It is never in `secrets/`, a backup or the off-site copy.
  To recover: the person who lost their passphrase asks the owner; the owner opens Recover vault while signed in and
  pastes the kit; their browser unlocks that vault's key and locks it to a one-time code; the person signs in, types
  the code and sets a new passphrase. The NAS never receives the kit or a vault key in plain form, and each recovery is
  in the setup audit.
- **Alternative: split the recovery key in two** (one part in the owner's password manager, one sealed on paper with
  the second adult; any two of three with a third copy). A stolen password manager alone opens nothing, but a recovery
  needs both people, and losing a part loses recovery.
- **Alternative: a hardware security key as the recovery key.** Nothing to copy or steal online, but it costs two keys
  (one spare), and whether the launcher's web view can use one was not checked.

Trade-off: the recommended kit is the simplest and matches how the backup password is kept; whoever reads the owner's
password manager can open every vault, which decision 4 already accepts.

### (c) What a vault holds, and how a person opens it

**Locking a Private note or small file in place.** A person's vault contains the items they have locked.

- **What can be locked:** a Private memory note or a Private file of a few megabytes. A Household thing is made Private
  first (f); a dashboard, a connected source's rows and a large file cannot be locked.
- **Locking** encrypts the thing in the person's browser with their vault key (as the recommended option below), stores
  the ciphertext in the vault's own storage, and removes the plain copy with its versions, passages, vectors, stars and
  links. It stays listed where it was as a locked item showing only its kind and dates (its title is encrypted too).
- **Opening** asks for the vault passphrase on the web app or in the launcher's reader. **Unlocking** saves it back as
  a new Private thing.
- **The limit, said plainly:** a thing locked after it was saved stays plain in backups made before the lock until they
  age out, and in anything already shared, exported or said to an AI. A thing locked when it is first saved is never
  plain on the NAS.

Underneath, locked things use the vault design of the recommended option, so search, the map, dashboards, AI, exports
and jobs never read them: they meet a locked row only as its kind and dates.

- **Recommended by the audit, not chosen: short notes and small files in a separate vault.** A vault item is a title
  and text, or one file of a few megabytes. It is encrypted and decrypted in the browser with that person's vault key
  (AES-GCM through WebCrypto; the key unlocked from a vault passphrase with a slow, standard key derivation from a
  vetted library; no cryptography of Rhythm's own). The engine stores the ciphertext and only the owner, size and
  dates; titles are encrypted too. A vault item is never a star, never searched or embedded, read by no dashboard, AI
  tool, export or job, and never logged. It opens in the web app's Vault view with the passphrase (asked each time,
  closed after a few idle minutes and at sign-out), and on the launcher through the same page in its reader; the key is
  kept in memory only, never in browser storage. The chosen Lock option uses these same pieces.
- **Alternative: notes only.** Simpler, but no room for a scanned document.
- **Alternative, chosen in a narrowed form: a Lock switch on any Private memory or document.** It fits today's
  screens, but every read path (map, search, recall, dashboards, AI) must meet locked rows, and decision 3 ruled out
  encrypting all private content. Limiting it to notes and small files a person chooses to lock, and removing the plain
  copy and everything derived from it at the lock, answers both.

Trade-off: a small, separate vault keeps the encrypted part out of every existing read path; locking in place keeps a
thing where the person put it, at the cost of removing its plain copies and of backups made before the lock. Either
way AI and search never see what is locked, and a person can still copy text out of it into a conversation themselves.

### (d) How the Android launcher signs in and switches people

What the code does: the launcher holds no token and carries the web app's session cookie, in its web views and its own
requests (`HouseholdClient.kt:35`); it opens the install's own sign-in page (`MainActivity.kt:980`) and refuses a
sign-in on another site (README lines 218-220).

**Decided: one person per phone, as recommended.**

- **Recommended: one person per phone, through the household app's sign-in page.** Open household sign-in shows the new
  sign-in page in the launcher's reader; the code typed there gives the launcher that person's session cookie. Sign out
  in the launcher's settings ends the session at the engine, clears cookies, web storage, the web views' cache, the
  Home previews and pinned stars (as changing the address already does, README lines 137-139), and keeps the apps on
  Home. Then the other adult signs in. A tablet the household shares uses a screen code and shows the Household only.
- **Alternative: two profiles in one launcher**, each with its own cookie store (Android WebView's multi-profile
  support, where the phone's WebView has it; not checked), switched behind the phone's lock. Quick to switch, but more
  code and a second gate that must be right.
- **Alternative: Android's own users or a work profile**, one launcher in each. The strongest separation with no
  launcher code, but the phone's own switching is slow and doubles storage.

Trade-off: the recommended option reuses everything the launcher has and fits each adult having their own phone.

### (e) Who the household admin is

What the code does: an admin is a Family member with the admin role, given only by the operator on the host
([memory.md](memory.md) line 101); an admin may change Household things others wrote and never reads anything Private
([memory.md](memory.md) line 211); with scopes on, dispatch settings from a page need an admin's own sign-in
([../security.md](../security.md) lines 306-308).

**Decided: the owner is the one admin, with a Members page in the app** (the third option below), built with sign-in
(individual sign-in) rather than after the beta. The page invites and removes members, makes and revokes sign-in codes and screen
codes, and shows each member's sessions; it shows nothing anyone keeps Private, and only an admin's own session opens
it. The host commands stay as they are.

- **Recommended by the audit, not chosen: the owner is the one admin, and membership stays on the host for the
  beta** (`rhythm family add`, sign-in codes from `rhythm viewer invite`). The second adult can be made an admin later
  with one command.
- **Alternative: both adults are admins from the start.** Either can change any Household thing; nothing to build.
  The second adult also gets the dispatch settings on pages, which they may not want.
- **Alternative: a Members page in the app** where the admin invites, removes and makes sign-in codes. No host step,
  but a new screen and an app path that must never touch anything Private; better after the beta.

### (f) How a person moves existing Household things to Private

What the code does: a Household memory goes back to its author's Private when its author or an admin asks (the
`share` take-back, `rhythm share-memory`; [memory.md](memory.md) line 191). One that no person wrote, or whose author
left, stays in the Household ([../configuration.md](../configuration.md) line 186). Things saved through a token with
no person, and every existing dashboard ([memory.md](memory.md) line 209), have no person author. A source's rows
follow the adapter's `owner` setting.

**Decided: one Make private action, as recommended.**

- **Recommended: one Make private action, by kind.**
  - A memory you wrote: the take-back that is built.
  - A memory or dashboard nobody wrote: a new step, Make it mine. Any member may move it into their own Private, once.
    It is recorded in its history and the setup audit, and the other members see "moved to Private by" the mover, with
    its title, for 14 days (they could read it until then, so nothing new leaks). The mover can share it back.
  - A connected source: the operator sets that adapter's `owner` to the person, or ends its source share; all of that
    source's rows move together.
- **Alternative: copy, then remove.** Save a Private copy as yourself and trash the Household one (anyone in the
  Household may trash a memory nobody wrote, [memory.md](memory.md) line 188). Nothing to build, but the copy loses its
  id, history and links, and the other adult can restore the original from the trash for 14 days.
- **Alternative: only authors move things.** Nothing to build, but most of today's things stay Household for good.

### Q-153: a login for the household app

Q-006 and Q-153 said the household app has no login, and the guest door work kept that: the household seeing
everything was a matter of signing in at home, not of sharing. The reconciliation of decision 2, for the household app
only:

- **Sign-in becomes required when the family beta goes live.** The viewer sessions that are built become the app's
  sign-in, through the reviewed change their own comments ask for (`ViewerSessions.cs:10-17`, `viewerGate.ts:1-5`). A
  request with no session gets the sign-in page and the app's static files, nothing else.
- **The network stays the outer gate.** Tailscale (or the install's chosen route) still decides who reaches the app at
  all; sign-in sits behind it and never replaces it ([../security.md](../security.md) lines 631-632).
- **The guest door stays exactly as built for guests**: its container, host name, Cloudflare Access code, token,
  limits, reads and writes. Two things beside it change, or sharing would stop working once sign-in is required: a
  signed-in adult must be able to make and manage shares (before sign-in only the app login with no person could,
  `122_dashboard_sharing.sql:194`), and a share must read as the adult who made it. Guests see no difference, and every
  existing guest-door test must pass unchanged.
- [../../CONTRIBUTING.md](../../CONTRIBUTING.md) lines 12-13 ask for a real need written down before a new login
  system. This page is that record, and the login reuses the viewer sessions already built instead of adding a system.

## 5. Identity, sessions, migration and sharing

### Who signs in, and with what

| Login | Who or what | Reads | Made by | Exists today |
|---|---|---|---|---|
| a person's session (web app and launcher) | one adult in one browser or phone | their Private and the Household | a one-time code typed on the sign-in page | built, off; the page is absent |
| a screen session | a wall or kitchen screen, a shared tablet | the Household only | a one-time screen code | absent |
| a person's AI token or OAuth grant | that adult's own AI client | their Private and the Household | `rhythm token create <name> --person <id>`, then OAuth consent with it if needed | working |
| a shared-account token | the shared ChatGPT account, the daily insight there | the Private of the adult each call names (the owner when none) and the Household (a) | a new kind of `rhythm token create` | absent |
| a household AI token | any other AI client meant for the whole household | the Household only | `rhythm token create <name>` | working |
| the terminal login | an adult at the host | as their own AI client | the first `rhythm remember`, `recall` or `list --person` | working |
| capture and work-hook tokens | a webhook, a coding agent's hook | as built, optionally for one person | `rhythm capture connect`, `rhythm token create --role work-hook` | working |
| a guest | one email on a share | that share's dashboard | a share | working, unchanged |
| the shared app token | the app's server only, never a browser | the Household (household view) | `rhythm init` | working, unchanged |

**Signing in.** The admin makes a one-time code for a person on the Members page (e) or on the host
(`rhythm viewer invite <person>`: 12 letters and digits, used once, within 15 minutes or at most an hour). The person
types it on the app's new sign-in page; the app's server
registers the session with the engine (`app_viewer` `enrol`) and sets the HttpOnly, SameSite=Strict cookie that holds
only a random handle ([../security.md](../security.md) lines 593-601). The header then says who is signed in. Sessions
need HTTPS off this computer (lines 633-634), which the tailnet gives.

**Required mode (new).** With sign-in required, the app's server answers every data route with no session `401`, so a
container on the `internal` network, a hosted front end or a stale tab gets nothing. A hosted front end has no sessions
([../security.md](../security.md), Signing in): with `required` its functions answer every data route `401` too
(`hostedRoute` in `app/server/viewer.ts`), so it shows the sign-in page alone (whether one is in use: not found in the
repository).

**Screen codes (new).** A screen code makes an app credential with no person that is not the shared token's: revocable
on its own, reading the Household. The engine assumes today that the one enabled `app` login with no person is the
shared token's ([memory.md](memory.md) line 72), so a screen credential needs a mark of its own to keep that rule.

**Ending and expiry.** As built: sign-out, `rhythm viewer revoke`, suspending the person, replacing the app token, or 30
days; the engine refuses at once with `401` and the app clears the cookie. Proposed later: a list of your sessions with
Sign out elsewhere.

**Switching people.** Sign out, then sign in. The screen takes a new id (built). New: clear, or key by person, what the
browser keeps (`rhythm-of-life.home`, `.layout`, `.tiles`, `.grid` and Settings > Sharing's notes time), and on the
launcher clear its previews and pins.

**Recovery.** There are no passwords to reset. A lost phone: revoke that person's sessions and make a new code. A lost
vault passphrase: (b).

### Migration: today's data stays Household

Turning scopes on only narrows ([memory.md](memory.md) 6.2), and the decision is that nothing narrows at the switch:
everything stays Household and nothing moves by itself. The steps reuse "How an install switches on"
([../security.md](../security.md) lines 567-581):

1. **Rehearse first** on a restored copy (the restore drill, [../backups.md](../backups.md) line 123), with a synthetic
   second adult, never on live data.
2. **Bind the tokens.** The shared ChatGPT connection moves to the shared-account token (a); an AI login an adult uses
   alone gets a token bound to them; any other household AI keeps a token with no person.
3. **Make the preview show no loss.** Run `rhythm doctor` with scopes off. For each adapter whose `owner` is a person,
   record a source share (`rhythm share add <person> <provider>`) or keep `owner: household`, so its rows stay
   Household. Re-save each Family dashboard the preview lists so its logs name `subject: household`. Name the admin.
4. **Switch scopes on** and run `./rhythm up`. The first start adds everyone in `people` to Family. Nothing is Private
   yet.
5. **Switch sign-in on**, give each adult a code and each shared screen a screen code.
6. **Check** that the preview's counts for every token are the same before and after.
7. **Afterwards** each adult moves their own things to Private (f). What they make from then on lands Private by
   default.

**Rollback.** Until the first thing becomes Private, `rhythm scopes off` returns the install as it was; after that it
is refused while a Private memory, its retained Private history, a Private memory project or a dashboard that landed
in Private or moved there remains. Sharing a dashboard version with the Household keeps the Private original.
See [memory scopes](memory.md#62-no-accidental-widening). Turning `app.viewers` off
returns every browser to the household view at once ([../security.md](../security.md) lines 648-651), which with scopes
on is the Household only.

### Household sharing

- **Three levels, shown everywhere.** Every memory, dashboard, document and connected source says Private, Household or
  Shared with guests. No reader lists and no picking single people inside the household.
- **Private by default.** What a signed-in adult makes lands Private: memories already do (`MemorySettings.Lands`,
  `engine/src/Core/MemorySettings.cs:143`) and so does a session's upload unless it chooses Family
  ([../security.md](../security.md) lines 611-619). Dashboards need a change: today they land in the narrowest scope of
  what they cite. What a screen makes is Household; what the shared AI account makes lands as the named adult's would
  (a).
- **Share with Household is its own action**, separate from Share (guests). It moves a memory into the Household
  (built). For a dashboard it shares the version the adult saw: the Household reads that version's own feeds as its
  owner, and nothing else. New versions wait until the owner confirms, as the guest door does
  ([sharing.md](sharing.md), "Which version a guest reads"). Sharing a dashboard never opens its sources on the map or
  in search, other dashboards, connected accounts or the knowledge under them.
- **Make private** takes a thing back (f). The other adult stops seeing it at their next read; what they already saw,
  they keep ([../security.md](../security.md) lines 553-554).

### Collection visibility

With personal workspaces and sharing enabled, open **Memories / Collections**, choose a collection, and preview its
visibility change. Creation offers Private and Household. A lock marks Private. The collection owner controls the
move. A household admin may move an ownerless Household collection. Individual items keep their own visibility controls.

**Household to Private.** Review the visible titles and check each ownerless item you agree to claim. Confirmation
moves the collection and its direct members in one transaction. Each claim records ownership, history, and the same
14-day title notice as **Make it mine**. The other adult can read that notice without access to the item or collection.
Another adult's item blocks the entire move. Remove its direct membership first. An item in two Household collections
lists its other visible collection. Resolve its matching tag, alias or assignment and preview again. Resolve a name
collision by removing the conflicting alias or using a collection with an available slug.

**Private to Household.** Review the collection name and check exactly the items to share. An empty selection shares
the name alone. If an item's tags would also list it in another Household collection, the preview names that
collection. Leave the item unchecked, or change its tags and preview again. Unchecked direct members leave the collection and remain in the owner's Private memories. Its private
description and aliases stay with the owner and return on a move back to Private. Capturing inside a private collection
uses its private scope, and assigning a memory uses the scope that memory already has.

**Which records move.** Rhythm stores direct membership on native memories, including notes, work items, decisions,
commitments and digests. Ordinary links and citations keep their targets' existing access. Uploaded documents, Drive
files, connected source records and dashboards have independent ownership and sharing controls. They can be referenced
from a collection. Existing approved guest or Household dashboard versions retain their own feed grants. Alias-only
matches are identified in the preview. For a move to Private, assign them directly or remove the matching tag.
Resolve held or trashed members through their own review or trash view. Remove a capsule slot or an incompatible
link, or finish an active work claim, before moving its item. Source-managed mirrors and projects with shared
dispatch or charter administration need a separate eligible collection. Changes during review require a new preview.

## 6. Security verification matrix

Each cell names the test that proves it: an existing test by name, or **new** with what it holds. "Other person" means
`sam` reading `alex`'s Private; "signed out" no session or token; "expired or revoked" a session past 30 days, signed
out, revoked or suspended, or a revoked token; "switch" one browser or phone that changes from `alex` to `sam`.

| Surface | Other person | Signed out | Expired or revoked | Switch | Owner |
|---|---|---|---|---|---|
| App API (the app's server routes) | `ViewerSessionScopeTests`; new: each route with two sessions | new: every data route answers `401` without a session, the sign-in route excepted | `ViewerSessionDatabaseTests`, `app/tests/viewer-session.test.ts` | `app/tests/screen-login.test.tsx`; new: browser keys cleared or per person | individual sign-in |
| App (pages) | new: a journey in `cli/journeys.sh` with two synthetic adults; the Members page opens for an admin's session only and shows nothing Private | new: only the sign-in page shows | new: the page returns to sign-in, nothing left on screen | new: Home, layout and notes are the new person's | individual sign-in |
| Launcher | new: instrumented test with two sessions against the fixture install | new: no data without a session | new: a 401 clears Home (`RestrictedWeb.kt` path) | new: Sign out clears cookies, cache, previews and pins | individual sign-in |
| Search and recall | `MemoryScopeTests`, `RecallScopeTests`, `RecallStarsScopeTests` | covered by the app API row | `MemoryScopeTests.A_revoked_principal_and_one_whose_person_is_suspended_read_nothing` | n/a (per request) | private workspaces |
| Map | `SkySelectionTests`, `ScreenScopeTests`, `MemoryScopeTests` (graph tools) | covered by the app API row | as above | `ScreenBindingTests` | private workspaces |
| Dashboards and feeds | `MemoryDashboardTests`, `DerivedScopeTests`; new: Private by default, Share with Household reads only that version's feeds | covered by the app API row | new: a shared dashboard stops at the next read after Make private | `viewer-corners.test.tsx` | Household sharing |
| MCP and AI | `MemoryScopeTests` (every tool); new: an OAuth grant from a person's token reads that person and the Household only; the shared-account token reads only the named adult's Private (the owner's when none is named) and the Household, never both adults' in one call; a household token reads the Household only | `PerimeterTests.A_missing_malformed_long_or_unknown_token_is_401_with_a_json_rpc_body` | `OAuthDatabaseTests` (revoked principal), `McpClientCompatibilityTests.A_real_token_connects_and_a_revoked_one_is_refused_on_its_next_call`; new: a suspended person's grant and refresh | n/a | individual sign-in |
| Jobs | new: each nightly job's output (insight candidates, staleness, link pruning) read by the other person finds nothing of theirs | n/a | n/a | n/a | private workspaces |
| Caches | new: the app's server, the share's folded reads and the launcher hold nothing of one person for another | n/a | new: nothing served from a cache after revoke | new: covered with the switch rows above | individual sign-in |
| Exports | `MemoryArchiveTests` (an export per person) | n/a (host only) | n/a | n/a | private workspaces |
| Backup and restore | `MemoryRestoreTests`; new: a restored copy refuses old session cookies and keeps the mode | n/a | restore disables every session (`MemoryRestoreTests`) | n/a | family verification |
| Guest door | `ShareTests`, `ShareWriteTests`, `AccessTokenTests`, `ShareArgumentTests`, `share-server.test.ts`, `share-page.test.tsx`, `sharing.test.tsx`, all unchanged; new: a signed-in adult manages shares, and a share reads as its sharer | unchanged | unchanged | n/a | Household sharing, rerun by family verification |
| Locked things | new: the other person, the household view and every AI tool are refused; locking leaves no plain copy, version, passage, vector, star or link | new: refused | new: a revoked session can't open them | new: the key is gone after sign-out | locked vault |
| Locked things, operator side | new: a scan of the database, a `rhythm backup` copy made after the lock, the engine and app logs and the search index finds no plaintext of them or usable key | n/a | n/a | n/a | locked vault |

The family beta runs every row again on a restored drill copy before the NAS is switched.

## 7. Follow-up work packages

The following implementation areas follow the design in section 4.

### Sign-in and accounts

Overlaps and gaps: reuse viewer sessions rather than build accounts; "secure recovery" is a new code, with no
passwords (section 5). Missing pieces found: the sign-in page and sign-out in the app; the required mode, so the app's
server gives nothing without a session (A-SEC-1); screen codes; the launcher's Sign out and switch; clearing browser
keys on a switch; the guest door's owner functions accepting a signed-in adult (`122_dashboard_sharing.sql:194`); the
shared-account token that acts for the adult each call names, the owner when none (a); the Members page (e).

Done when two synthetic adults and a synthetic wall screen each sign in with a one-time code on the web app and the
launcher, see who is signed in, sign out and switch; a request with no session, an ended, revoked or lapsed session, or
the other adult's session gets no data from any app route, launcher request or engine tool; a person's AI token or OAuth
grant reads only that person's Private and the Household, the shared-account token reads only the named adult's Private
(the owner's when none is named) and the Household, and a household token only the Household; an admin's session opens
a Members page that invites and removes members and makes and revokes codes, shows nothing Private and refuses every
other session; a signed-in adult makes, changes and ends guest shares; and the existing viewer, OAuth and guest-door
tests pass.

`Completion checks v1: private-main, connected-agent, launcher-apk`

### Private workspaces

Overlaps and gaps: the ticket's "review ownership with affected people" is replaced by decision 6 (all stays
Household). Missing pieces found: Make it mine for things nobody wrote (f); the switch-on preview reaching zero loss
(source shares for person-owned adapters, Family dashboards' logs, section 5); the upload's Family choice in the app.
Per-person capsules and corner cards are built.

Done when, with scopes on and two synthetic adults, each one's new memories and uploads land Private by default; each
sees only their own Private and the Household on the app, launcher, map, search, recall, dashboards, AI tools, jobs and
exports; a rehearsed switch-on of a copy holding only Household data leaves every token's counts unchanged and makes
nothing Private; each adult moves one thing they wrote and one thing nobody wrote to Private, and the other stops seeing
it at the next read; and turning scopes off before the first Private thing returns the copy as it was.

`Completion checks v1: private-main, connected-agent`

### Household sharing

Overlaps and gaps: dashboards land in the narrowest cited scope and a next version never widens, so there is no Share
with Household for a dashboard ([memory.md](memory.md) line 1187); reading a shared dashboard's feeds as its owner is
the same piece the guest door needs with scopes on (`122_dashboard_sharing.sql:428`), so build it once for both; the
level badge is new. Settled: no direct grants inside the household.

Done when a synthetic adult's new dashboard lands Private; they share a Private memory and a Private dashboard with the
Household and take both back; the other adult sees exactly the shared item, and for a dashboard only its shared
version's feeds, never its sources on the map or in search, other dashboards, connected accounts or AI tools beyond
those feeds; a new version waits for the owner's confirm; every item shows Private, Household or Shared with guests; a
Private dashboard shared with a guest reads as its sharer; and every existing guest-door test passes unchanged.

`Completion checks v1: private-main, connected-agent`

### Verification and family beta

Run the verification matrix on a disposable install with two fictional adults. Restore an encrypted backup and
compare visibility before and after enabling scopes. Confirm that shared and individual sessions show only their
permitted records, a wall screen stays in Household, and an invited guest can read only the confirmed dashboard.
See [Security](../security.md#signing-in) for enabling the feature on your own install.

### The locked vault

Overlaps and gaps: narrowed to a small vault per person (decision 3), which is the Private notes and small files a
person locks in place (c), with the recovery kit (b).

Settled in its build (migration 139, the app tool `app_vault`; [../security.md](../security.md#locked-things)):

- **Delivered code: both.** The web app's vault code (`app/src/vault/crypto.ts`) is served by the NAS, a residual the
  security doc names under What locking does not protect. The launcher carries its own copy in its APK
  (`apps/android-launcher/launcher/src/main/assets/vault/`, kept equal to the web app's by a test) and uses it to open
  and lock in its Locked things page, which loads nothing from the NAS but its answers.
- **Size: a note at today's limit, a file at 5 MiB,** the upload limit: a PDF, text or Markdown file the person added.
- **In Memories: in place,** by its date among the others, as a lock mark, its kind and its dates, no title. Opening it
  asks for the passphrase inline, in the row; nothing pops up, and nothing is added to Home.
- **The derivation is the platform's own,** PBKDF2-HMAC-SHA-256 at 600,000 iterations through WebCrypto, in place of
  (c)'s "from a vetted library": a library would be more code the NAS serves (the reason is in the security doc).
- **What a lock removes:** the memory or document with its versions, pages, passages and vectors, its stars and links,
  in one transaction, and the archived original once nothing names it. A locked thing has no trash; Delete is final.
- **What could bring it back is refused or can't:** a note a connected source keeps in step (067's mirror) is never
  locked, since the source's next sync would save it again, and the app and the launcher draw Lock only where the engine
  would lock (`app_vault` `lockable`). An import skips a record it imported before (the origin map keeps ids, never
  words), and a capture retry answers its first answer; only an export of this install made before the lock, imported
  again, would add the note back, and that export is a plain copy outside the vault.
- **Recovery** as (b): the kit's text is `RHYTHM-KIT1-` and 58 letters, also shown as a QR code; a one-time code lasts
  an hour. Each step is in the setup audit (`vault_kit_made`, `vault_set_up`, `vault_passphrase_set`,
  `vault_recovery_issued`, `vault_recovery_ended`).
- **Residuals found:** a backup made while a lock is being made may lack the file's original; a new upload of the same
  bytes while a lock deletes the original can lose that original; the recall log keeps words searched for before a
  lock; the NAS sees kinds, sizes and dates and when a vault is used.

Done when each synthetic adult sets a vault passphrase, locks a Private note and a small file in place and opens them
on the web app and the launcher; once they are locked, no plain copy, version, passage, vector, star or link of either
is left in the database, and a scan of a `rhythm backup` copy made after the lock, the engine's and app's logs, the
search index and every AI tool's answers finds no plaintext of them and no usable key; the other adult, the household
view and every AI token are refused; a lost passphrase is recovered with the recovery kit while the NAS never receives
the kit; and docs/security.md says what locking does not protect (the owner's kit, delivered code, backups made before
a lock).

`Completion checks v1: private-main, nas, launcher-apk`

## 8. Operator guidance

See [Signing in](../security.md#signing-in) for supported viewer modes, member enrollment and the limits of
shared accounts. See [Dashboard sharing](sharing.md) for the guest endpoint and version-specific changes.
A share made by a signed-in adult uses that adult’s reader when personal scopes are on. Shares made from
the shared Household view, and shares with scopes off, use the household app login. Each guest change is
attributed to the guest. See [Backups](../backups.md) before enabling personal workspaces or a vault.

## Installation-specific checks

Use the switch-on preview to check adapter ownership, connector scope and the front end in use.
Rehearse the backup and restore on a disposable copy. Confirm WebView support on the devices that will enroll.

## Related

[../security.md](../security.md), [memory.md](memory.md) (scopes, identity and ownership), [sharing.md](sharing.md)
(the guest door), [screens.md](screens.md), [../backups.md](../backups.md),
[../../harness/chatgpt/oauth.md](../../harness/chatgpt/oauth.md),
[../../apps/android-launcher/README.md](../../apps/android-launcher/README.md).
