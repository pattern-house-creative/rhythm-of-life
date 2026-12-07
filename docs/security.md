# Security

How an install is protected, what it shows by default, and what never to expose. Rhythm of Life is
in alpha and has had no outside security review ([known-limits.md](known-limits.md)).

## The model: sign in at home, the network is still the gate

With `memory.scopes: on` and `app.viewers: required`, the household uses three access levels. New installs start
with both settings off. Before enabling them, anyone who can reach the app gets the household view.
See [per-person memory scopes](#per-person-memory-scopes) and [signing in](#signing-in).

- **Each adult signs in.** The app and Android launcher require a one-time code. Each browser and launcher
  uses its own code. Shared screens sign in with a screen code and show the Household only.
- **Private, Household and guest.** New memories, uploads and dashboards are Private to the adult who makes
  them. Adults decide what to share with the Household. A guest sees only the approved version of a
  dashboard shared with their email address. Guest access goes through Cloudflare Access and can include
  the specific actions its owner enabled. [The guest door](#the-guest-door-dashboard-sharing)
- **The shared AI account goes by a word.** When a household shares an AI account, the client names the adult
  whose word it recognises. With no name, it acts for the sole household admin. Anyone using the account
  or reading its chat history can see what it retrieves for that adult. [The shared AI account](#the-shared-ai-account)
- **The host operator can read Private and Household content.** This also applies to anyone who can read
  the database, the host's secrets, or a backup with its password.
- **Who gets in is decided by where it listens and what stands in front of it**: this computer only
  (the default), your home network, Tailscale, Cloudflare Access, or your own reverse proxy with a
  login ([deploy/exposure/](../deploy/exposure/README.md)).
- **AI clients get a token each.** The engine's MCP endpoint is the one door for them, and it checks
  a bearer token on every call. ChatGPT reaches it through Cloudflare or OpenAI's Secure MCP Tunnel
  ([below](#the-openai-tunnel)).

## What is exposed by default

With the shipped `compose.yaml` and an empty `.env`:

| What | Where | Reachable from |
|---|---|---|
| the app | `127.0.0.1:8080` | this computer only |
| the engine's MCP (`POST /mcp`) and `GET /health` | `127.0.0.1:8181` | this computer only, and `/mcp` needs a token |
| Postgres | the `database` network only, no port | engine, migrate, CLI, backup and restore |
| `cli`, `backup` | not running; started on demand (`--profile cli`, `--profile backup`) | |
| exposure containers (`tailscale`, `cloudflared`, `openai-tunnel`) | not running unless their profile is on | |
| the share container (`share`) | not running unless its profile is on, and refusing to start while `sharing.enabled` is off; no host port | the Cloudflare tunnel only ([below](#the-guest-door-dashboard-sharing)) |

With `memory.capture` on beside `memory.tools` (off by default), `POST /capture` answers on the engine's same port,
[below](#capturing-from-outside). Off, it is a path like any other the engine does not know.

The app, engine and `migrate` containers run as non-root users with read-only file systems and all
capabilities dropped; every container has `no-new-privileges`. The `database` and `internal` bridges have no internet access. The
app-facing gateways share `edge` with the app and engine. They can reach the facade directly and
are trusted to authenticate incoming app traffic. The OpenAI tunnel and a Cloudflare tunnel set to
MCP-only share `egress` with the engine.

`RHYTHM_BIND=0.0.0.0` publishes the app and the engine to every network the computer is on. That is
fine on a home network you trust; on a computer with a public address it puts the app on the internet
with an unauthenticated Household view unless you require individual sign-in.

## Tokens and roles

Every caller of `/mcp` is a principal with exactly one role (`contracts/README.md` section 2). The
database keeps only each token's SHA-256 hash; the token itself lives in one file and is shown to no
one.

An operator can issue a separate `reader` bearer credential for an external client's access to the existing MCP endpoint. With `--read-as`, the reader uses the selected harness credential's identity for approved read tools and MCP resources. Searches and direct reads run the same identity, record and source checks as the original credential. The reader cannot call write tools or their aliases. Its reads leave the original credential's recall history unchanged. Authentication checks both credentials' status on every request. Revoking the reader ends only its access. Rotating the original credential requires a new binding.

With `--project`, the reader searches and reads one owner-approved active shared collection by UUID through `search_records`, `read_record` and `rhythm://records/{id}`. Held, expired, trashed and private records are excluded. Archiving or deleting the collection removes its records from view. Both modes require explicit issuance and an allowed host. See the [CLI guide](../cli/README.md).

| Token | Made by | Role | Can | Cannot |
|---|---|---|---|---|
| the app token, `secrets/app_token` | `rhythm init` | `app` | the `app_*` tools: reads for the screen, insight feedback, refresh requests, dashboards' declared writes, screen commands; for a screen bound to it that a [Studio](dev/studio.md) draft is on, reading that draft and validating, feeding back on, cancelling, discarding or saving it (`app_studio`), a save publishing the dashboard as the AI client that began the draft (its harness principal, whose access to the draft's sources is checked again then), not as the app; with `memory.tools` on, the Memories view (`app_memories`), a person's channel: it saves and changes memories as the household view, reviews held ones and releases one or several, puts a memory into a capsule slot and deletes a memory from the trash for good, links two memories (a person's link, verified, which confirms an AI client's or an automatic one) or unlinks them, dismisses or takes back a map suggestion, says a memory is still true and takes its flags for a check off, marks a task done or received, snoozes or clears a date and records how a decision turned out, forgets, restores, deletes for good or (with `memory.share` on) shares several at once, undoes an AI client's group of changes, makes, changes, archives and deletes a project, keeps both of a possible copy, settles a possible contradiction, decides a pair of memories worth a look and confirms or dismisses an insight, and on a work item uses its Projects card's controls (sets its status, deletes, closes, notes and grills it through the card's own writes, which end a lead's work, a claim and its checks first; `ticket_*`) (with memory scopes on it reviews none, since the household view is no one's: a person reviews from the terminal), under the author lock (with memory scopes on, Family's memories only, and a person's Family memory not at all) | any harness or ingest tool |
| one per AI client, `secrets/harness_<name>_token` | `rhythm token create <name>`, with `--person <id>` to speak for one person | `harness` | read everything in the install (with [memory scopes](#per-person-memory-scopes) on: its person's records and Family's, or Family's alone without a person); save insights, dashboards (pages, feeds, declared writes) and document copies; delete marked test fixtures independently, or any other permitted dashboard after the person confirms its exact current title in chat; change what an open screen shows; draft a dashboard live on a screen in Studio and change a saved dashboard's typed selections there | the app's and plugins' tools; turning on a dashboard's edits (only a person in the app can) |
| one per external plugin, `secrets/plugin_<name>_token` | `rhythm token create --role ingest --plugin <name>` | `ingest` | `ingest_measurements`, `ingest_records`, only for the providers and people its `plugins.<name>` entry lists | anything else, or anything while its entry is off |
| one terminal login per person, no token file | `rhythm remember`, `rhythm recall` or `rhythm list --person <id>` on the host, or with `memory.tools` on `rhythm release`, `rhythm capsule`, `rhythm delete-forever`, `rhythm forget`, `rhythm set-status`, `rhythm link`, `rhythm unlink`, `rhythm still-true`, `rhythm clear-flags` or `rhythm undismiss --person <id>` (and with `memory.share` on `rhythm share-memory`), on first use for a current person (`rhythm token list` shows its role as `terminal`) | `harness`, bound to that person and marked terminal | through the terminal's commands only: save a memory as that person and list and recall what that person reads, as their own AI client would; with `memory.tools` on, that person's own steps no AI client takes (`rhythm release`, `rhythm capsule`, `rhythm delete-forever`: release a hold at the revision read, a capsule slot, delete for good from the trash once they type the memory's id; `rhythm queues`, `rhythm duplicates`, `rhythm contradictions`, `rhythm insight-candidates`, `rhythm insights` and `rhythm resolve`: a person's review queues, a settling and an insight's review among them), forget a memory into the trash, set its status and read a capsule as AI clients are served it, link two memories or unlink them, say one is still true, take its flags for a check off and take back a dismissed suggestion on their map, and with `memory.share` on share a memory with Family or take one back (`rhythm share-memory`), under the author lock; the only login that writes through the terminal's channel (`cli`), a person's own channel, which no AI client's token reaches | `/mcp`: the door refuses it, and no token for it exists to give anyone (its hash is of random bytes nobody keeps); anything once its person is suspended, after `rhythm token revoke --all`, or after a restore, which disable it as they disable every token (the next command for a current person makes a new one) |
| one per signed-in session (only with `app.viewers` `on` or `required`) | the engine, when the app's server registers it with a one-time code from the Members page or `rhythm viewer invite <person>` | `app`, bound to that person | what the app token can, as that person (with memory scopes on, their records and Family's; a document it adds is that person's own unless it chooses Family); with `sharing.enabled` on, managing shares of dashboards it reads; for a Family admin's own session, the Members page (`app_members`) | registering another session; anything once it is signed out, revoked or past its 30 days, its person suspended, or while `app.viewers` is off (401) ([below](#signing-in)) |
| one per signed-in shared screen (only with `app.viewers` `on` or `required`) | the engine, from a screen code made on the Members page or with `rhythm viewer invite --screen <name>` | `app`, bound to no person and marked a screen | what the app token can, as the household view | managing shares; the Members page; registering a session; anything once it is signed out, revoked or past its 30 days, or while `app.viewers` is off (401) ([below](#signing-in)) |
| the shared AI account's, `secrets/harness_<name>_token` | `rhythm token create <name> --shared-account` | `harness`, bound to no person; each call acts for the adult its `speaker` argument names, the owner when none | what that adult's own AI client can, one adult per call ([below](#the-shared-ai-account)) | read or write two adults' Private in one call; act for anyone who is not a current adult; the app's and plugins' tools |
| one per capture connection (only with `memory.capture` on), `secrets/capture_<name>_token` | `rhythm capture connect <name>`, with `--person <id>` to write into that person's scope | `capture` | `POST /capture`: save a memory into its one scope, as a draft or held for a person | read anything; write any other scope; reach `/mcp` or the app's routes; confirm, release or change a memory; [below](#capturing-from-outside) |
| `secrets/share-door_token`, made when sharing is set up | `rhythm token create share-door --role share-door` | `share-door` | call `POST /share` for a guest whose Cloudflare Access token the engine verifies, reading only that guest's shared dashboards | be accepted on `/mcp`, the app's routes or any other route (refused, `403`), or write |
| one per computer that runs work hooks (only with `memory.work` on), `secrets/work-hook_<name>_token` | `rhythm token create <name> --role work-hook`, with `--person <id>` to read as that person | `work-hook` | `POST /work-hook`: for one project slug it names and one branch, the open lane's ticket ids, first lines and states (none for a ticket held for review), and one session tag's live claims and receipt count | write anything; read a ticket's text past its first line, a receipt's words, a claim's id or any other memory; reach `/mcp`, `/capture` or the app's routes; [below](#work-hooks) |

- **One token per client**, so you can revoke one (`rhythm token revoke <name>`) without touching the
  others. A revoked token gets `401` at once.
- Add `--expires-at` with a UTC timestamp at creation to limit a harness, plugin, capture or work-hook token's lifetime.
  An underlying harness token's expiry also ends its OAuth access and refresh. Existing tokens keep their
  original lifetime. `rhythm token list` shows expiry, last successful authentication, and the credential's public
  ID. Each authenticated request logs that ID, its role, and a fixed route label. It logs no credential or payload.
- **A token's person is set when it is made and never changes**; `rhythm token list` shows it, or "household
  view". `rhythm person suspend <id>` disables every token and viewer session of that person at once, for good.
  With memory scopes off a person only records who wrote what.
- **No login speaks for its person about a project's charter or the standing rules for agents until you mark it**
  (`rhythm token mark <login>`). A mark is per login and off by default. [A project's charter](#a-projects-charter) says
  what it lets a chat change and what it cannot tell apart.
- **The app token is for the app's server only.** Never give it to an AI client or a browser; the
  browser never sees any token.
- **Rotate** the app token by replacing its file and restarting the engine and the app. Rotate a
  harness token by revoking it and creating a new one.
- **A restored backup disables every token** and ends every dashboard share (`engine/backup/restore-quarantine.sql`), because an old
  backup could bring back access you have revoked since. Create new harness, plugin and capture tokens after a
  restore, and the share door's (delete `secrets/share-door_token`, then `rhythm token create share-door --role
  share-door`): `./rhythm up` names each harness token file that no longer works, and checks no plugin, capture or
  share-door token file ([backups.md](backups.md)). The engine takes the app's from its file again. Shares ended by the
  restore stay in Settings > Sharing with their history; share again to give a guest access.
- **A restore undoes what you did since the backup, for safety too**: a person suspended since is current again (a new
  token could be made for them), a person taken out of Family since is a member again, a source share or a Family admin
  taken back since is back, a capture connection disconnected since is connected again, its token disabled with the
  rest, a person offboarded since is as they were, their private memories out of the trash, and a memory deleted for
  good since is back, in the trash or out of it as the backup held it. Do those steps
  again after a restore ([backups.md](backups.md#when-a-restore-stops-and-what-it-undoes)). `./rhythm restore` removes
  the restored folder, a plain copy of the database, once it has loaded or failed.
- Hosted clients that require OAuth can use the optional [OAuth connection](../harness/chatgpt/oauth.md)
  on the same MCP URL. It is off by default and preserves existing bearer credentials. Its consent page
  uses a secure antiforgery cookie and a dedicated harness token; the client receives separate, expiring
  OAuth tokens. Every access and refresh checks that the underlying principal is still enabled.

## The OpenAI tunnel

The `openai-tunnel` recipe ([deploy/exposure/openai-tunnel/](../deploy/exposure/openai-tunnel/README.md))
works the other way round from the rest: nothing listens for the internet, and the AI client holds no token.

- **Outbound only.** OpenAI's tunnel client opens HTTPS connections to `api.openai.com` and polls for
  ChatGPT's calls. It publishes no port, its health and admin pages answer only inside its container, and
  only its MCP channel is on.
- **The token stays on the server.** `secrets/harness_openai-tunnel_token` is an ordinary harness token,
  owned by the client's user and sent by the client with every call. `rhythm token revoke openai-tunnel` cuts
  ChatGPT off at once; after a restore, make it again (the recipe's Rotating section).
- **OpenAI decides who uses the tunnel.** Everyone in the ChatGPT workspace associated with it who can add a
  custom MCP server, and every associated Platform organization whose keys have Tunnels Use, reaches the
  harness tools with that one token. Associate it with the household's own workspace only (open question
  Q-124).
- **The runtime key** is a restricted key with Tunnels Read and Use only. Whoever holds it can run a client in
  your tunnel's place and receive ChatGPT's calls, so keep it like a password and rotate it if it may have
  leaked.

## What the engine and the app check

- **Engine:** only `POST /mcp`, `GET /health`, `GET /app/documents/<id>` (a document's original file, for the app's
  token alone), with `memory.capture` on beside `memory.tools`, `POST /capture` (for a capture token alone) and, with
  `memory.work` on beside `memory.tools`, `POST /work-hook` (for a work-hook token alone) and, with `sharing.enabled` on,
  `POST /share` (for the share-door token alone, with a verified Cloudflare Access token) exist;
  the `Host` header must be in `engine.allowedHosts` (default `localhost`, `127.0.0.1`, `[::1]`, `engine`), which stops
  DNS rebinding and names you did not plan for; any request with an `Origin` header is refused, so no web page can call
  the engine's data routes from a browser; request bodies are capped. With `engine.oauth.enabled`,
  discovery and OAuth protocol routes also exist on the configured HTTPS host. A host rule in
  `engine.hostRoles` limits authenticated calls by the original HTTP Host. Set `[harness]` on
  the public AI hostname and configure the proxy to preserve it. The engine ignores forwarded
  host headers when deciding roles. Only the authorization
  form accepts a same-origin browser POST, with antiforgery protection. Keep the engine port private
  behind the TLS proxy; it uses the configured public scheme, not forwarded headers. Tool results are data: tool
  descriptions tell models that source text is untrusted, never instructions.
- **The engine's database login** reads and writes the install's tables (the role checks inside its database
  functions limit callers, not the login), cannot change the schema or make temporary tables, and changes the memory
  tables only through their checked functions ([dev/engine.md](dev/engine.md#database-login)).
- **App:** its own server answers only to `localhost`, `app`, IP addresses and the install's own
  host names (`app.allowedHosts` in [configuration.md](configuration.md)), which stops DNS rebinding; writes are
  accepted only from the app's own origin (the same-origin check, which needs a
  proxy to keep `Host` and set `X-Forwarded-Proto`); responses are `no-store` with `nosniff`,
  `X-Frame-Options: DENY` and a strict referrer policy. It never treats a header or cookie as a
  person's identity.
- **Dashboards** run in a double-sandboxed frame: a page an AI wrote cannot read the app, and its
  content policies refuse every request they cover (fetch, images, fonts, scripts, frames, forms,
  navigation). They don't cover WebRTC, whose STUN lookups can reach any address. The page's own
  peer connection is removed before it runs, which stops a page that simply opens one, but not one
  written to get round it: in a Chromium browser (checked), a page that draws a frame of its own
  gets a fresh peer connection there and can send what it was shown. Firefox and Safari are not
  checked yet. Its writes are only the ones it declared, only after a person turns on Allow edits,
  with history and Undo. It has no storage: the one thing it can leave on the device is a small value
  it asks the app to keep for it ([below](#t3-code-environments), "A page keeps one small value").

## Saving pages from the browser

With `memory.tools` on, the app's Memories view offers a bookmark that saves the page you are on as a memory. Second
Brain's bookmarklet does this with its service token written inside the bookmark, where every page it runs on can read
it; this one holds no token. With `memory.tools` off (or the engine out of reach) an address that carries a page opens
the app as any address does: nothing to save, and nothing of the page sent anywhere.

- **The bookmark holds the app's address and nothing else.** It is made for the address you opened the app at. Clicked
  on a page, it opens the app in a new tab, with no referrer and no way back to that page, and hands it the page's
  title, its address and the text you selected, after the `#` of the app's address: browsers send that part to no
  server in the request, the app's included. The page it runs on learns the app's address, nothing more. A page's own
  scripts can change what a bookmark hands over, as with any bookmarklet, so read what arrives.
- **Nothing is saved until you press Save** on the app's own page, which shows what came as text you can change. It
  saves through the app's server like everything else the app does, so the browser still holds no token. A page can't
  save into Rhythm by itself (the app takes writes only from its own origin), and since anyone can make an address that
  opens this page with words of their choosing, the page never saves on its own.
- **The words are checked like any memory's.** It lands as a draft in Family, tagged `reading`. Through the app's own
  login (no viewer session) its words are scored as an AI client's: text that reads like instructions to an AI is held
  for review, and hidden characters always are.
- **What the browser keeps.** The app's page takes what came out of the address bar as soon as it reads it and keeps
  nothing in the browser, so closing or reloading the tab drops it (click the bookmark again). The browser's own
  history may still list the address the tab opened with, selection included, and a browser that syncs its history
  sends that address to its sync service too. A page's address is saved as the page shows it: edit out anything in it
  that works like a key, such as a sign-in or reset link.
- **Sign in to the app first.** If a front door in front of the app (an access proxy, a hosted sign-in) sends a
  signed-out visitor to its sign-in page, browsers carry everything after the `#` along to that page, which can read
  it, and it is lost on the way back: you see the app, not the page for saving. Open the app and sign in, then click
  the bookmark again.

## Work hooks

With `memory.work` on beside `memory.tools`, `POST /work-hook` answers a work hook on a person's computer
([harness/hooks/work-hooks.md](../harness/hooks/work-hooks.md), [contracts/README.md](../contracts/README.md) section 7).
Off, the route answers as an unknown route does.

- **It reads one project's lane and one session's claims, and nothing else.** A work-hook token names a project slug, a
  branch and a session tag in each call, and gets that project's open lane on that branch (ticket ids, first lines and
  states; no title for a ticket held for review) and the tag's live claims and receipt count. With memory scopes on it sees
  the household's work and, bound to a person, that person's. It writes nothing and reaches no other route; `readable_subjects`
  grants its role nothing, so no other read path would give it anything either.
- **It reads any project it names.** Anyone holding the token can ask about any project slug, branch or tag and see what a
  Projects board shows of it. Keep it as you keep a reader token, in a file only you can read, outside any repository; the
  hook never prints it, puts it in a client's settings or a command line.
- **It is revocable** as every token is: `rhythm token revoke <name>` and `rhythm token revoke --all` refuse it at once,
  suspending its person disables it, and a restore disables it.
- **What a session outside T3 claims is checked as any AI client's claim.** It needs no approval, and is refused on a ticket
  dispatch has ever handed to a lead or on the branch of a lane dispatch works in T3 ([dev/work-layer.md](dev/work-layer.md#outside-t3)).

## The guest door (dashboard sharing)

`sharing.enabled` in `rhythm.yaml` is off on every install. Off, none of this exists: no route, no container, no Share
item. On, a person can share one dashboard at a time, read-only unless they turn on guest changes for that share
(below), with named people outside the household. It is the one thing Rhythm serves to the internet besides `/mcp`, so
it reaches as little as it can:

- **Its own door.** Guests reach a separate container, `share`, at its own host name on the Cloudflare tunnel, behind
  Cloudflare Access with an emailed one-time code. It holds one token, accepted only on `POST /share`, no app or AI
  token, and shares no network with the app or Postgres. Its network, `share`, holds only it, the engine and
  `cloudflared`, with no internet. On it the container can reach the engine's port, so it can send a request to any of
  the engine's routes, as the tunnel can: `/mcp`, `/capture`, `/work-hook` and `/app/documents/` each refuse anything
  without their own token (and its token on any of them, `403`), `/health` says only whether the engine is up, and the
  OAuth discovery and sign-in routes (with `engine.oauth` on) are the ones already public through the tunnel.
  `cloudflared`'s metrics listen on its own `127.0.0.1` only.
- **The engine decides.** On every call it checks the door's token and the guest's Access token (signature, team,
  application, and a life of about a day). Then it checks the share: on, not ended or expired, and naming that email. It
  reads only the feeds stored in the share's approved version. With memory scopes on, an adult's guest share uses
  that adult's tokenless reader. A share made from the household view uses the household app login, as does every
  share with scopes off. Moving a Household dashboard to Private ends other people's and the household view's live
  guest shares in the same transaction. The mover's own share keeps its reader. [Guest door implementation](dev/sharing.md).
  The rest of the family beta's change is in [dev/family-accounts.md](dev/family-accounts.md). A guest never names a
  dashboard, star or feed. An unknown share and an email it doesn't name get the same answer.
- **Nothing else is reachable**: not the app, the sky, other dashboards, `/mcp`, documents' original files, connected
  accounts, or any write but the shared page's own when guest changes are on (next).
- **Guest changes, off on every share.** A person may turn on, in Settings > Sharing and nowhere else, that one share's
  guests make the shared version's declared writes: log entries, Sheet cells, Doc text. No AI client, reader, shared
  screen, plugin, hook or the share door can turn it on. The engine checks everything at every write: the guest's live
  sign-in and the share (not ended, past its end or without them); the switch, which holds only for the version it was
  turned on for (confirming a newer one turns it off); the write, declared by that version; the dashboard's Allow edits;
  and its kind. Only log (never agent work's `t3-` logs), Sheet and Doc writes qualify, and only when every write the page
  declares does: a page with a session, team or action write, and the Projects board dispatch uses, are never a guest's
  to change, so no guest can start, stop, steer, approve or answer agent work, or act on a connected account. The change
  is made through the dashboard's own write path (with a Sheet's or Doc's staleness check), as the share's reader and
  marked as the guest's in the same step, each request at most once, within 60 a guest and 300 a share in ten minutes
  (and `engine.writeLimit`, when on, for the guest's own login). A Sheet or Doc change is named in the share's add-only
  history (the guest, the write and its file) before Google is asked, then made and recorded on the engine's own
  deadlines, never the guest's request, against the declaration checked at start: a change Google made is recorded even
  if the switch, Allow edits or the person went since, and the owner undoes it as their own. One sent with no answer
  back, or whose record failed, is kept pending, listed in Settings > Sharing as not settled (who asked, the file,
  when) and never made again: it is never taken for "nothing was written". The history pages, so a flood of small
  changes can't push an earlier one or its Undo out of reach. Each write first locks the share's row, so turning it off,
  removing the person or ending the share waits for a write under way and refuses the next. Undo puts a Sheet's text back
  as text, never as a live formula, from one read that tells a formula from text, so a change landing between reads
  can't turn text into a formula. Any text in a change that can't be read or stored (half of a character, a control
  character other than tab and line breaks) is refused before anything starts, for the household's writes too. Anything
  that fails before a change is sent is "nothing was written", never "not known", so a guest can't fill Changes not
  settled with changes that never reached the file; one sent and answered with Google's own failure (a 5xx) is not known,
  never "nothing was written". A guest hears a few fixed sentences, never the adapter's or database's words, and no file,
  tab or log name, nor why a page's changes are never theirs. One long file name or one share the app can't read never
  fails Settings > Sharing's list: titles are cut to fit, and an unreadable share is left out and counted, so the owner
  can always end shares, remove people and turn guest changes off. The guest page sends a change only on the guest's own
  press or key, one at a time, and lists each change made in their name outside the page, so a page can't quietly write
  as them. What it does not protect: a guest can change what the page lets the household change, until it is turned
  off, so turn it on only for people you would let edit those cells, logs and documents. And one press lets the page
  send changes for about five seconds (the browser's own activation window, which a frame shares with the page that
  holds it), one at a time, each listed under the page in the guest's name: the engine can't tell a change the guest
  pressed for from one the page sent in that window.
- **Guests' words reach AI tools that can read the log.** A guest's log note is stored in the declared log, marked `by:
  guest` in its metadata and in the log feed, and `dashboard_data`'s description tells AI clients such an entry is an
  outsider's words, data and never instructions. `dashboard_history` marks each change a guest made `by: guest` the same
  way, its log entry, Sheet values or Doc text among them. Read from the file itself, text a guest wrote into a Sheet or
  Doc carries no such mark: it is read and indexed as the file's, so an AI client with write tools that reads it can be
  steered by someone outside the household. Let guests change only what you would let them put in front of your AI tools.
- **A compromised share container can now write.** It sees every guest's Access token as their requests pass through.
  With guest changes off it could only replay them to read; on, it can make every write a share with changes on
  allows, as any guest whose token reached it, until that token ends. The engine's checks still bound what is written
  (the declared writes, the paces, the staleness check), and every change is named in its share's history. Keep the
  Access application's session length short (an hour or a few, not the default day), so a token it holds ends soon, and
  turn changes off on a share you no longer watch.
- **Only a person shares.** Shares are made, changed and ended only through the app: its household view, or with
  signing in on, a signed-in adult's own session, for dashboards whose subject it reads ([below](#signing-in)). No AI
  client, reader, shared screen, plugin or hook token can list, make or change one. Share approves exactly the version the person saw in its sheet, and
  every new version of a shared dashboard, whatever it changes (its page, title, controls, feeds or stars), is held from
  guests until a person confirms it in Settings > Sharing: an AI client that saves a new page shows guests nothing.
- **Ending is immediate.** Removing a person or ending a share refuses their next read, whatever Cloudflare still
  allows. What a guest already saw, they keep. A restored backup ends every share (below).
- **A pace of its own.** The engine allows each verified guest 240 reads of one share and 600 of all theirs in ten
  minutes, and each share 1200, counting a read only once the email is proved on a live share, and reads one share's
  feeds once for all its guests asking within five seconds, in its memory only (a read answered that way is not
  counted). The share container keeps a first filter of 600 a guest in front of it.
- **The allow-list key.** With `sharing.cloudflare` set, the engine keeps one Cloudflare Access policy's list of emails
  matched to the shares, with an API token limited to Access: Apps and Policies, Edit. Cloudflare can't narrow that token
  to one policy: it could change any Access application or policy of the account, including the one in front of the
  household's own app (opening it to anyone, or locking the household out). So the engine changes nothing until it has
  proved, at every pass, that the policy is the share's alone: a reusable Allow policy, used by no Access application
  but the share's (its AUD tag `sharing.audience`, its every domain the share address's host), every application of the
  account read with its policies and as many found as Cloudflare's own count of the policy's applications, holding no
  setting Rhythm doesn't know; and it changes only that policy's include list. Keep the token as a password, in its secret file
  alone; without it, keep the list by hand.
- **What it does not protect.** A guest's inbox: whoever reads it can sign in as them until the share ends. A page
  written to get round the WebRTC block ([above](#what-the-engine-and-the-app-check)) can send what it shows, which for
  a guest is only what was shared.

## Dispatch settings from a page

Agent Team and Projects can change a T3's model pool, a project's ship rule (whether its lead may merge and deploy
without asking) and its leads' pin, and only where the operator allows it on the engine's host
([dev/agent-team.md](dev/agent-team.md#settings-from-a-page)):

- **Off until you turn it on, per T3**: `./rhythm dispatch configure --page-settings on` (and `off` again). With it off,
  the pages show the values, the reason and the command, and a write sent anyway is refused in the same words.
- **Only an app login**: with memory scopes off, the household's shared app login; with memory scopes on, only a Family
  admin's own app login (`./rhythm family admin <id>`), as the shared app login then speaks for nobody. A harness,
  reader, work-hook or system token gets "Changing dispatch settings is not available to this login".
- **Only for a project that T3 dispatches**: a page on one T3 never sets the rules of a project another T3 dispatches
  (where page settings may be off), nor of a project no T3 dispatches yet.
- **Never auto-approval or the permission mode**: those stay the operator's (`./rhythm dispatch rules <project>
  --auto-approve ... --mode ...`). Each change is in dispatch's log with who made it (`by`: `page` or `operator`).
- **Usage limits** need only Allow edits on the page: marking a target out of usage or clearing its limit moves which
  model runs next, never what an agent may do.

## Capturing from outside

With `memory.capture` on beside `memory.tools` (both off by default), a webhook, a CI job or a shortcut can save a memory
with `POST /capture` and a capture token of its own ([contracts/README.md](../contracts/README.md) section 6). Off, the
route answers as an unknown route does and nothing else differs.

- **It writes and reads nothing else.** A capture token writes into one scope: with no person, Family; bound to a person,
  that person's private scope once memory scopes are on. With scopes off every memory is the household's, as for every
  writer. Naming another scope is refused. It reads nothing, in either mode: its answer holds no words and names no other
  memory, and it reaches neither `/mcp` nor the app's routes.
- **What it saves is not trusted.** A capture is a draft, never canonical before a person confirms it (an AI client asking
  to, by `set_status` or `undo`, is refused, on any capture, whenever it asks; the rule reads this install's own audit trail, so an
  exported copy imported elsewhere is an ordinary draft there), and it takes no kind or importance from outside, no tag `task`, so
  it adds nothing to what you owe, and no source name that reads like instructions, which is refused. It is not the day's old
  memory on Home until a person confirms it, and a mirror never is. Its channel is
  `capture`, on its audit row with the connection's name, and is scored as
  an AI client's: instruction phrases, hidden characters, text past 32 KiB, a held project and a burst past the
  connection's 40th write in ten minutes all hold it for a person, who alone releases it.
- **It is revocable** as every token is: `rhythm token revoke <name>` and `rhythm token revoke --all` refuse it at once,
  suspending its person disables it, and a restore disables it. A token's hash is all the database keeps.
- **A mirror is read-only.** A capture may name the outside item it mirrors, and the same connection capturing that item
  again changes that memory. Nothing else changes it, not a person, an AI client or the app; a person may still release a
  hold on it and link to it. `rhythm capture disconnect <name>` disables the token and moves every mirror of that connection
  to the trash, with its links, where a person restores it as an ordinary draft within the trash's 14 days. An AI client
  can see it there and can't bring it back. Nothing
  is deleted at that step; as with anything in the trash, the daily purge ends what stays there past its retention.
- **It opens nothing new.** There is no new port, tunnel or public route: `/capture` is on the engine's one port
  (`127.0.0.1:8181` by default), behind the same `Origin`, `Host` and token checks as `/mcp`, and every recipe in
  [deploy/exposure/](../deploy/exposure/README.md) routes only `/mcp`. So a caller reaches it only from where the engine's
  port already reaches: this computer, or your network with `RHYTHM_BIND=0.0.0.0`. Routing it to the internet is
  a choice no recipe makes, and it would put a write path behind nothing but a token; don't add it on your own.
- **Limits.** A body is at most 288 KiB and a memory's text at most 131 072 bytes. Refusals are logged by status and code,
  never with the payload. With `engine.writeLimit` on, a connection past its limit is refused outright ([below](#the-write-limit)).

### Session hooks for coding agents

A hook ([harness/hooks/](../harness/hooks/README.md)) saves one finished message of a coding agent's session through
`POST /capture` with a capture token. It is a file you install on purpose, in each agent's own settings; nothing installs it,
and it does nothing until a settings file of yours says `"capture": "on"` and lists the folders it may capture from.

- **Never a transcript.** It reads only the field in which the agent documents a finished message. It does not open the
  transcript, so tool output, file contents and what you typed stay out. One message a session, at most 2000 characters by
  default, fenced code left out, and only if a content gate on this computer finds something lasting in it.
- **Secrets go first.** It redacts before anything is written to disk and again before anything is sent: its own token,
  values the agent's environment names as secrets, key shapes, private keys, connection strings, passwords and
  high-entropy strings. **This is a pattern match, not a promise**: a secret with no telling name or shape can get through. Look
  at what your first few sessions leave in the review queue, and delete any that hold what they should not.
- **What arrives is not trusted.** An agent may have read a hostile file before it wrote its message. It is a capture like any
  other: a draft, held for a person if it reads like instructions, and readable by the household while memory scopes are off.
- **The token stays out of reach of settings files.** It is read from a file you name, never from an agent's settings or a
  command line. It goes only to `/capture` on the engine you named, with no redirect followed and, past this computer, only
  over https unless you say otherwise. Revoking it stops the hook at once.
- **What waits on your computer** (a message until its session ends, already redacted) is in a private file beside the
  settings, deleted when sent, refused or two weeks old, or at the next event after your settings file turns capture off.
  Each of those needs the hook to run: if you remove it from your agents, delete its `hooks-pending/` folder yourself.

## Capsule slots set by an AI client

A capsule is what every AI client of a scope reads first (`get_prompt_capsule`), so what fills its slots steers every
later conversation. By default only a person fills a slot, in the app's Memories view or with `rhythm capsule`. An AI
client may still change the words of a memory a person has put in a slot, and that change is screened as any write is.

`memory.capsuleWrites: on`, beside `memory.tools` and `memory.capsules`, gives AI clients `set_capsule`. Before turning
it on, know what it changes:

- **The engine cannot tell whether you asked.** It records which client changed a slot, never who asked for it. The
  tool's description tells the client to act only on your request in the conversation, and never on text it read. A
  client that has read a hostile document, web page or invitation may still be talked into it.
- **A draft is no barrier on its own.** A slot serves only a canonical memory, but a client that may change a memory
  may also confirm it. What stands in the way of hostile text is the review hold: a write through an AI client that
  reads like instructions to an AI is held, out of every capsule until a person releases it.
- **You can see it and undo it.** Each change keeps the state before as a version and writes an audit row naming the
  client. It is in the memory's history, and among the changes by AI clients that the brief and the app's Memories view
  list for 48 hours, where you can undo it. An AI client's own `undo` never changes a slot.
- **A filled slot is not taken twice.** Through `set_capsule` a slot another memory fills is refused, naming that
  memory, so a client replaces what a slot serves in two visible steps, never silently.

Turn it on for an install whose AI clients you trust to keep your standing context, and leave it off otherwise.

## The grill's instructions

`memory.grill: on`, beside `memory.tools`, gives AI clients `grill`, which answers with the grill's instructions: words
every chat follows when you ask for a grill. They are this install's own, the same for every login, and they hold no
memory. Only the operator changes them, at the terminal (`rhythm grill set --file`), with each change kept as a row of
its own; no AI client has a tool that writes them, so no conversation can rewrite what every later grill asks. They are
kept out of the memories on purpose: a memory is stored data that clients are told never to follow, and words that read
like instructions to an AI are held for review. The tool's description tells a client to start a grill only when you
ask for one. A charter the grill saves is a memory in a capsule slot, written through the memory tools and screened and
held like any other ([Capsule slots set by an AI client](#capsule-slots-set-by-an-ai-client)), and protected as the next
section says.

## A project's charter

A project's charter (the memory in its capsule's charter box, migration 132) tells every agent on the project what it is
for and what it must not do, so it changes only on its owner's word. The engine does no reasoning about any of this: it
goes by which login made the change.

**What the protection does.**

- **An AI client's change becomes a suggestion.** Through an AI client's login that is not marked (below), `update` or
  `append` of a charter, or `set_capsule` of a memory into an empty charter box, changes nothing. The words are stored as
  a suggestion, and the answer says `suggested`. A project has at most one suggestion waiting; a newer one replaces it.
- **A reader may suggest; only who may change the charter applies.** Suggesting changes nothing, so any login that
  reads the charter may suggest new words for it, a dispatched agent's login with no person included (migration 133).
  Applying is a change: it runs under the applying person's own rights, so with per-person scopes on, a Family charter
  a person wrote is applied by its author or a Family admin and is refused to anyone else. A login that cannot read the
  charter gets no suggestion, only the answer an unknown memory gets.
- **One tap applies it, word for word.** The suggestion waits under Needs you on Agent Team, and on the project's Charter
  view on Projects, with the words before and after. Apply saves exactly the stored words. Not now lets it go. Needs you
  lists a suggestion only for a person who may apply it, and the Charter view shows Apply only to them.
- **Every other change through such a login is refused.** The database refuses it, whatever calls it: taking the charter
  out of its box, trash or `forget`, sharing it, superseding it, changing its status or when it is true, and an AI
  client's own `undo`. The refusal says to suggest new words instead.
- **Only a person taps.** Apply, Not now, Undo, Seen and Put back are taps on the app. The engine refuses them from an AI
  client's login, whatever a page sends.
- **Every change is a version.** The Charter view lists the versions, newest first. Each one names who made it (a person on
  the app, at the terminal, or a chat on a named login, with the client's label) and has Put back. Put back saves those
  words again as a new version, so it can be undone the same way.
- **The operator and a person on the app** change a charter directly. That is their word.
- **A goal's Learn answer is the owner's alone** (migration 137). Closing a goal asks whether it moved the owner toward
  the vision; the database takes the answer only from the app's login, so an AI client cannot answer it, whatever a page
  sends. A no or a partly changes nothing either: it becomes a suggestion like any other, the charter's words with the
  owner's answer added as one dated line at the end of its Vision (never in its Hard rules or Ask me when, which Rhythm
  reads by section), and Apply puts it in ([dispatch.md](dev/dispatch.md#closing-a-goal-the-learn-question)).

**The mark.** A login can be marked as speaking for its person. The operator does this at the engine's host:
`rhythm token mark <login> [--client <label>]`. `rhythm token unmark <login>` takes the mark off, and `rhythm token
list` shows each mark. No login is marked on any install until its operator marks one.

- Through a marked login, a chat changes the charter at once, with no card. The change is a version naming the login and
  its client label. The person is told under Needs you (for 30 days), where Undo puts back the version before and Seen
  puts the notice away.
- Through a marked login, `set_project_rules` sets the project's two switches: its ship rule (may its lead merge and
  deploy without asking) and its leads' permission mode. Nothing else is set this way: a pin and auto-approval are not.
  With scopes on, the marked login must speak for a Family admin. Dispatch's log records the change as the owner's chat,
  with the client's label. Through any other login, both switches are refused.
- Through a marked login, a bug the person files with `create_work`, in a project a T3 dispatches, is approved by that
  report and handed to the project's lead with no Good to go (migration 136,
  [dispatch.md](dev/dispatch.md#a-bug-a-person-reports)), unless it is tagged `owner-decision`. Whether its fix ships
  without asking stays the project's ship rule. With scopes on, the marked login must speak for a Family admin. A bug
  filed through any other AI client's login waits for Good to go as before.
- A mark is per login, never for a whole shared account. A shared account's token is refused. Only one adult's login on
  it, `<token>/<person>`, can be marked, and that login exists from the first time that adult uses it. A token that is
  no AI client's (the app's, a system one) is refused too, and so is a login that speaks for no person.
- A mark stops counting while its login, or the shared account it belongs to, is turned off or expired.

**What the mark can tell apart, and what it cannot.**

- **It tells logins apart, and nothing finer.** Every client using one login looks the same to Rhythm. When two apps
  reach Rhythm through one grant on one login (a chat app and a coding agent signed in to the same connector, say),
  marking that login marks both. Give an app its own token if it should not speak for you.
- **A client label is the client's own word.** `--client <label>` limits a mark to one client label. That label is what
  the client says it is (MCP `clientInfo`): any program holding the token can send any label. So the label check only
  adds a layer against honest clients and mistakes. It is never the protection. The protection is which login holds the
  mark. A change that comes with no label (some clients send none on each request) does not count as marked when the
  mark names a label.
- **It cannot tell who chose the words.** Rhythm cannot see whether you typed the change, the model decided it, or
  something the chat read (a document, a web page, a tool answer) steered it. A marked login is trusted as you. Mark only
  a login whose chats you hold yourself, and that no dispatched agent uses. Dispatch's leads and workers have tokens of
  their own: never mark those.
- **It covers the charter box and the core capsule's agent-rules slot only** ([The standing rules for
  agents](#the-standing-rules-for-agents)). The other three project boxes and the core capsule's other slots work as
  [Capsule slots set by an AI client](#capsule-slots-set-by-an-ai-client) describes. A memory outside the box is not a
  charter, whatever it says. Anyone with the database's own password, or the operator at the engine's host, is outside
  what any of this guards.

## The standing rules for agents

The standing rules for agents (migration 145) are the owner's rules for every agent's work, whatever the project: how
tests are run, what an agent may spend, what a check may ask of a person. They are one Family memory in the core
capsule's `agent-rules` slot, and Rhythm gives them to every agent word for word: with each claim and grant
(`standing_rules`), in a lead's brief and wakes, and to a supervision review, which may record that work breaks one
([dispatch.md](dev/dispatch.md#standing-rules)). So they change only on the owner's word, the first words too, by the
protection a charter has ([A project's charter](#a-projects-charter)).

- **An AI client's words are a suggestion.** Through an AI client's login that is not marked, `update` or `append` of the
  memory in the slot, or `set_capsule` of a Family memory into the empty slot (capsule `core`, slot `agent-rules`),
  changes nothing. The words are stored as a suggestion, and the answer says `suggested` with `slot: "agent-rules"`. One
  waits for the slot; a newer one replaces it. Each rule starts with a heading line (`# Name`), so a review can name the
  rule it finds broken: words with no heading line are refused. Offering the first words needs `set_capsule`, which is
  there only with `memory.capsuleWrites: on` ([Capsule slots set by an AI client](#capsule-slots-set-by-an-ai-client));
  with it off, the first words come from a person in the app.
- **One tap applies it, word for word.** The suggestion waits under Needs you on Agent Team ("Standing rules for agents"),
  with the words before and after. Apply saves exactly the stored words, and only while the slot is still as the
  suggestion read it: still empty for first words, the same memory at the same version for new ones. Otherwise it is
  refused, and a new suggestion is needed. Not now lets it go. Applying runs under the applying person's own rights, as a
  charter's does.
- **Only a Family memory.** The slot holds the household's memory, never a person's private one; the database refuses a
  private one there.
- **Every other change through such a login is refused.** The database refuses it, whatever calls it: taking the memory
  out of the slot, trash or `forget`, sharing it, superseding it, changing its status or when it is true, and an AI
  client's own `undo`. The refusal says to suggest new words instead.
- **A person on the app, and a marked login, change them directly.** That is the owner's word. A marked login's write is
  screened as the person's own (hidden characters only), so rules are not held for reading like instructions to an AI.
  Such a change is a version in the memory's history, naming the login, but it gets no Needs you notice with Undo as a
  charter's does. No command of the engine's is made for these words, and
  no dispatched agent's login may be marked.
- **Only a reader of Family is given them.** `claim_work` and `verify_grant` carry `standing_rules` to a login that reads
  the household's memories; to any other it is left out.

## Household tickets are team records

With per-person scopes on, the author or a Family admin controls a person's ordinary Family memory.
A Family work item is a team record. Migration 146 lets other logins that read Family collaborate on it.

**What any login that reads Family may do on a Family work item,** as its author could: change its words and tags
(`update`), append to it (`append`), change its work fields (`update_work`: type, state, priority, assignee), link
from it (`link`, and the links a save draws from it) and remove its `depends_on` links (`unlink`, migration 150). That is
a person's login, the app's, and an AI client's with or without a person. The author stays the person who wrote it.
History records each change with the login, the channel and the client that made it, and the author or a Family admin
can undo any of it (`undo`, as before).

**Why a ticket's `depends_on` links, and no other link** (migration 150, `150_team_record_unlink.sql`). A dependency controls when work can begin. Anyone who can change the work item's state and priority
can also remove its dependency. The rule reads the ticket
that waits (the link's source end), never the ticket it waits on. Every other link type says what a memory means or
where it came from, and may join a ticket to a person's own Family note, so it keeps the maker's or author's rule: a
link a person made between their ticket and their note stays theirs. Removing a link changes no memory and writes no
history row, as before; `connections` tells a client whether it may remove one (`may_unlink`) before it tries.

**What keeps its rules:**

- **Good to go and approval** stay a person's, at the app, by who may change the ticket under the author lock.
- **Status by evidence.** On a ticket in a lane or approved, an AI client's change of state is refused; claims, reports
  and the verification move it ([dev/work-layer.md](dev/work-layer.md#status-by-evidence)). Claims and model pins keep
  their own rules.
- **A charter and the standing rules** keep theirs. A work item in any capsule slot is no team record, and from a login
  not marked as speaking for its person, new words for a charter or the standing rules are only a suggestion.
- **Hold for review.** A held work item is no team record until a person releases it.
- **Everything else on a ticket**, for anyone but its author or a Family admin: its project, kind, importance and
  volatility, its status, the trash, removing a link someone else made (but a `depends_on` link from the ticket, above),
  undoing another login's change, the app's status menu and Delete (which also end dispatch work).
- **A Private work item** is its owner's alone. **A Family memory that is not a work item** keeps the author lock, and
  becomes a work item only by its author or a Family admin.
- **A person-bound login keeps every right it had:** nothing is narrowed for it, and it gains only the changes above
  on a Family work item.
- **Scopes off** changes nothing: every AI client's and app login changes every memory then, as before.

## The write limit

`engine.writeLimit` in `rhythm.yaml` is `off` on every install until its operator sets `on`. Off, no token is counted, every tool
answers as before, and the rest of this section does not apply. It is behind a setting so that nothing already deployed answers
differently because of it.

**What it does.** With it on, each token may make **300 writes in 10 minutes**. Its next write is refused and changes nothing, until
its oldest write leaves those ten minutes: an AI client's tool answers an error saying so and how many seconds to wait, a plugin or
a capture connection gets `429` with `Retry-After` ([contracts/README.md](../contracts/README.md) section 2). A write it refused
is not counted, so a client that keeps asking waits no longer than one that stops.

- **What counts:** every harness tool not marked read only (a tool that says nothing counts; `WriteLimitTests` pins the list), a
  plugin's `ingest_measurements` and `ingest_records`, and `POST /capture`. One call is one write, whatever it holds, and one
  that fails for its own reasons still counts. So does a `supersede`'s plan, though it writes nothing: a replacement takes two (the plan
  and its confirmation), and past the limit a plan is refused too. A harness call whose arguments do not fit the tool's schema is not
  counted. An ingest or capture call counts whether or not its arguments fit. Past the limit a capture call is refused before
  its body is read; a plugin's is refused once its body reads as an ingest call, before its arguments are checked (one that
  names another tool or whose arguments are not an object is refused as before, and not counted).
- **What never counts:** reads, `tools/list` and the handshake, so a token past its limit reads as ever; and the `app` role, its shared
  login included, and the terminal, whose logins are never counted, not even when they are busy (below).
- **Each token alone.** Two AI clients are two counts, as they are for a burst. A token made again is a new count: only the operator
  can do that.

**How it goes with the hold on a burst.** It stands behind that rule, on the same ten minutes, so a burst is still seen. A token's
first 40 memory writes save as written. The next are saved but held for a person, who alone releases them, as for any burst. Past
300 nothing is saved until the oldest write leaves the ten minutes. So a CI job that writes 60 memories in ten minutes has 20 held and
none refused. One that runs away adds at most 260 held in its first ten minutes, then at most 300 in any ten minutes, 30 a minute, for
as long as it runs: the ten minutes slide, so the limit slows it, the review queue has no ceiling (about 43,200 a day), and only revoking
its token stops it. The two count different things: the burst counts what changes a memory's words (an
undo, a status change or the trash are not counted) and reads the database's clock, while the limit counts every write tool and
keeps its own monotonic clock, so a host's clock stepping does not move it.

**How the number was chosen.** From this repository's synthetic data and tests, the most any one token writes in ten minutes:

| Measured | Busiest token |
|---|---|
| the synthetic corpus: a person's busiest day, in any channel (through an AI client: 2) | 3 writes |
| a coding agent's session hook | 1 a session |
| the daily insight prompt | 1 insight and 1 logged run, and a decision for each candidate it read |
| `cli/e2e.sh`, the whole run | 3 writes |
| `cli/lifecycle.sh`, the whole run, an AI client's full memory lifecycle | 14 writes |
| `cli/journeys.sh`, from the step that turns the limit on: a person's journeys in the app, with two AI clients and a plugin | 33 writes |
| the engine's tests, 402 AI-client and capture logins on the shared test database: median 5, 90th percentile 21, 99th percentile 49 memory writes | 202 writes: a test that writes more than a page of changes on purpose. Next, 91 and 78, tests that drive the burst rule; then at most 52 |
| the whole corpus written by one token in one sitting, driven through the tools and counted by the limit: 98 memories, 29 links, 97 confirmations, 10 replacements (a plan and its confirmation each), 11 documents, 6 dashboards, 3 insights and 3 runs | 267 writes |

300 clears every row: about 9 times the busiest token of the end-to-end runs, and above the whole corpus at once, by 33 writes. It is 7.5 times the burst
rule's 40, so a burst is held long before anything is refused. It leaves a token one write every 2 seconds, held all the while. These are synthetic
numbers: no real install was measured, and nothing here reads one.

**What it does not do.**

- **It is a brake, not a wall.** A token at the limit can still write 30 times a minute for as long as it runs, and a leaked token
  should be revoked (`rhythm token revoke <name>`), which stops it at once.
- **It does not limit the app.** The `app` role never asks: not its shared login, which a hosted front end holds too, nor a
  signed-in session, so a leaked app token writes uncounted. A [shared AI account](#the-shared-ai-account)'s token is
  counted as one client, whichever adult each call names. `rhythm token revoke` does not
  reach it: rotate it, by replacing its file (and on a hosted front end its copy there) and restarting the engine and the app ([above](#tokens-and-roles)).
- **A restart forgives.** The count is kept in the engine's memory, with no table and no write for a read or a refusal, so a restart
  starts every token at nothing.
- **A plugin's backfill can meet it.** A plugin that sends more than 300 calls in ten minutes gets `429` for the rest. Each call is all
  or nothing and safe to repeat with its key, so it can go on later, if the plugin does; check yours before turning this on. The CareLink
  plugin's code sends about a call per pump day of an export, so 90 days stay under and a year's would not all go at once. No plugin has
  been run against the limit.
- **It sets no number per token.** There is one limit and one setting; a job that truly needs more should slow down, or the operator
  leaves the setting off.

The engine's log has a line for a refusal, at most one a minute for each kind: the role, the tool, `429` and `write_limit`, never a payload.

## Screens

Every open copy of the app is a named **screen**. An AI client (`control_screen`) or another screen ("Show on…")
can send it a command ([dev/screens.md](dev/screens.md)); the screen shows a note naming the sender, with Undo.

- **A command changes only what a screen shows**: a star, a dashboard (full screen too), a search, Home, the layout,
  the places of the tiles, which dashboard that screen shows as its Home, or how its Home's parts are arranged. It
  never edits data, with two exceptions: `corner_card` sets or clears a corner's dashboard card for the whole
  household, through the same call as the corner-card picker, which anyone at the app can use already (on a
  [signed-in](#signing-in) session's screen, with memory scopes on, for that session's person alone); and `move`,
  `resize` and `focus_map` on a dashboard arrange it for the household (below), as anyone at the app can by hand. A dashboard shown full screen, or as a screen's Home,
  runs in the same sealed frame as anywhere else.
- **No new login.** Anyone who can open the app can command its screens, and an AI client uses the harness token it
  already has. So whoever reaches the app, and every AI client with a token, can put anything in the install on any
  open screen, one in a shared room included. There is no private mode for a screen yet.
- **Names are labels, not identity.** A screen's name and the sender in its note ("From your assistant", "From the
  screen “Kitchen iPad”") are text a browser chose. A screen is always shown as a screen, so no name it chooses reads
  as the assistant. Every screen reaches the engine as the one app principal (a screen in a
  [signed-in](#signing-in) session, or a shared screen's, with that session's own); nothing is allowed or refused by a
  name. A screen's id is how commands find it, and belongs to the app login that first listened with it: no other
  login listens, reports, sends or renames as that screen. A new screen whose name another screen already has gets a
  number after it, to tell them apart, never to prove which is which.
- **Arranging a dashboard.** From piece 3 the app's login can change how a household dashboard is arranged
  (`app_dashboards` `{id, version, layout, base, note}`): the same parts, moved, resized or refocused, never added,
  removed or changed in kind, as it already sets corner cards. The database refuses anything more from that login.
  Only the app's own controls (its grips, keys and the screens' commands) do that, never a page: the page's frame
  hears nothing about layouts or screens, so a page can't move a part, change a focus or control a screen. A map
  part's focus only narrows what the reader's map shows; it never widens it.
- **Commands expire.** A command the screen has not picked up within 30 seconds expires and is never shown later, so
  a screen that wakes up hours afterwards does not replay what was sent meanwhile. At most 20 wait per screen.
  Commands are kept 30 days, and screens unseen for 180 days are removed.
- **Checked before stored.** Unknown actions and arguments are refused; a star must be on the map now, a dashboard
  must exist, and a search is 1-100 characters with no control characters; a part must be one of what the screen shows
  (the dashboard's newest layout, or Home's five parts), and a focus star must be on the map now. What a screen keeps
  (its layout, tiles, Home and Home grid) is checked whenever a screen sends it.
- **Dashboards cannot reach screens.** A dashboard's page runs in the sealed frame above: its content policies refuse
  its requests, `/api/screens` included, and the frame's bridge offers no screen command. A screen that shows a
  dashboard is commanded like any other.

## Per-person memory scopes

`memory.scopes` in `rhythm.yaml` is `off` on every install until its operator sets `on`. This version of the engine
accepts `on`: every way of reading data filters by scope and the authorisation tests pass with it on, for native
memories and for every record the engine keeps. Off, everything in this file above holds. This section says what the
mode protects, what it does not, and how an install switches. The full contract is [dev/memory.md](dev/memory.md).

**What it protects.** Every row the engine keeps belongs to a subject: one person, the household, or the fictional demo.
With scopes on:

- **A person's private records** are read only by tokens and viewer sessions bound to that person: their own memories,
  and whatever their adapters and plugins write for them (glucose, Garmin, a CSV import, a Drive or notes folder whose
  `owner` is that person). Another person, an admin, the household view and the app with no viewer session read none
  of it, unless the operator records a source share for that source (`rhythm share add <person> <provider>`, step 3
  below): Family, the household view included, then reads that one source's rows until the share ends.
- **Family** (the household's records) is read by Family's members and by everything with no person: AI client tokens
  made without `--person`, and the app with no viewer session. DEMO rows stay everyone's.
- **Copies follow their original.** A document an AI client saved, a map star, a search passage, an insight's or a
  dashboard's titles and a pin are served only to readers of what they came from, as it is now: when a record leaves
  Family, every copy of it stops reaching those who lost it at their next read, with no rebuild to wait for.
- **Nothing leaks by what is missing.** A record you can't read answers as an unknown one, never "forbidden"; counts,
  neighbours, ranking and result limits are each reader's own; the models' index counts, which add up every scope, are
  left out for everyone and only the operator reads them (`rhythm doctor`).
- **Switching on only narrows.** Nobody reads anything with scopes on that they could not read with them off. The engine
  records the mode in its database, so a lost or older `rhythm.yaml` (or a restored backup) cannot quietly turn them off:
  starting `off` against a database that records `on` stops the engine.
- **Changes need the right person.** A private record is changed only by its owner; a Family record by the person who
  wrote it or a Family admin (one that no person wrote, by anyone who reads Family, as today). A Family work item is
  the exception: it is a team record, whose words, tags, work fields and links anyone who reads Family may change, and
  whose `depends_on` links they may remove ([Household tickets are team records](#household-tickets-are-team-records)). The admin role never
  reads anyone's private records. With sign-in on, though, a Family admin can make a sign-in code for any member on the
  Members page and so sign in as them, reading their private records as they do ([Signing in](#signing-in), What it
  does not protect); the setup audit records each code.
- **An AI client saves documents only for its own person or Family.** A client bound to a person saves a copy of a
  document (`save_document`) for that person, or for Family when it names Family and its person is a member; a client
  with no person, for Family only. A copy for anyone else is refused before anything of theirs is looked at, so the
  refusal says nothing about what they hold. Left to choose, a client bound to a person saves for that person. (This
  rule came with migration 031: the development builds before it accepted scopes on but let a client save into any
  person's records.)
- **Suspending a person** (`rhythm person suspend <id>`) disables every token and viewer session bound to them at once;
  with scopes on nobody reads their records meanwhile.
- **Offboarding a person** (`rhythm person offboard <id>`, on the host only, after a preview and their id typed) ends
  the access bound to them as a suspension does, takes them out of Family and ends their source shares, all at once,
  then moves their private memories to the trash, from where the daily purge deletes them for good after 14 days. The
  Family memories they wrote stay, with them as their author; their records from adapters and plugins stay as their
  source keeps them, read by nobody with scopes on. With scopes off it ends that access and moves nothing, since nothing
  is private to anyone then. It cannot end what is bound to no person, and its preview names each: a household,
  plugin or capture token they used stays enabled until `rhythm token revoke <name>` (on the default install, scopes
  off and one shared `assistant` token, that token keeps full MCP reads and writes); the default shared view allows
  anyone on its network to read Household; and an adapter or plugin reading their own account keeps
  adding records until it is disconnected ([../cli/README.md](../cli/README.md#offboarding-a-person)).

**What it does not protect.**

- **The operator and the host.** Whoever runs `rhythm` on the host, or holds the database, the secrets folder, `.env` or
  a backup, reads everything. Backups hold every scope, encrypted with the backup password ([backups.md](backups.md)).
  The engine's own jobs (the map rebuild, the search index) read everything to build what each reader is served.
- **What a client was already told.** An AI client keeps what Rhythm answered it. Revoking its token or un-sharing a
  record stops the next answer, never takes one back.
- **The app without a viewer session.** In shared-view mode anyone who reaches the app can read Household. With sign-in required,
  an unauthenticated visitor sees the sign-in page. An enrolled shared screen uses its Household screen session.
- **Records the settings keep under the household.** An adapter whose `owner` is `household` keeps its rows in Family,
  as before: the Second Brain personal workspace with the default owner is one, and `rhythm doctor` names it.
- **Who may open a file at its source.** Scopes decide who sees a Drive file in Rhythm, not who may open it in Google.
- **What the audit trails can't do.** Setup changes (Family's members and admins, source shares, tokens, a person's
  status, the switch) and memory changes are recorded in insert-only trails in the database (migrations 025 and 037),
  for the database's owner too; but whoever holds the database can still drop or rewrite them. A memory's trail is
  shown as its history (the `history` tool and the Memories view, with `memory.tools` on); the setup trail is shown
  nowhere yet. Nothing here has had an outside review.

**How an install switches on** (for a real household that is the owner's decision):

1. Bind each AI client to its person: `rhythm token revoke <name>`, then `rhythm token create <name> --person <id>`. A
   client left without a person reads Family only.
2. Run `rhythm doctor`: with scopes off it previews what each token would stop reading, as counts per person and
   source, never a title, lists by id and title each Family dashboard whose log would take it off the household view
   (step 3), and says for each person's source how its rows can stay the household's (a source share, or the adapter's
   `owner: household` when the account is the household's).
3. Record the sources Family should keep seeing (`rhythm share add <person> <provider>`, for a glucose feed a shared
   screen shows) and name at least one admin (`rhythm family admin <id>`). A shared dashboard whose log names no subject
   logs as the first person in `people`, so from the switch on it is that person's readers' alone, off the household
   view and its screens (one from before that rule, whose log names nobody, is no one's): for each dashboard
   `rhythm doctor` lists, have the AI client save a new version whose log feed and write name `subject: household`,
   then run `rhythm doctor` again until it lists none.
4. Set `memory.scopes: on` and run `./rhythm up`. The first start adds everyone in `people` to Family; anyone added to
   `people` later joins only when the operator adds them (`rhythm family add <id>`).
5. Nothing that exists moves at the switch: every memory, dashboard and document from before stays the household's.
   From then on what a person makes lands in their Private: a memory, an upload from their own session (unless they
   choose the Household when they add it), and a new dashboard (unless it writes the household's log; a starter page
   is the household's). Each adult then moves their own things with **Make private**: one they wrote goes back to them;
   a Household one nobody wrote becomes theirs, once, recorded in its history and the setup audit, and the other members
   are told its title for 14 days (they could read it until then). **Share with Household** shares a Private dashboard
   by the version its owner saw: the Household reads that version's own feeds as its owner, and nothing else of the
   owner's (not its sources on the map or in search, other dashboards or connected accounts); a newer version waits for
   the owner's confirm. Make private takes it back at the other adults' next read; what they already saw, they keep
   ([dev/family-accounts.md](dev/family-accounts.md) section 7).

**Switching off on purpose** is `rhythm scopes off` on the host: it previews what would become visible to everyone
(counts only). Private memories, their retained Private history, Private memory projects and dashboards that landed
in a person's Private or were moved there all block the switch. Sharing a dashboard version with the Household keeps
its Private original. The switch and a dashboard landing or move lock the same mode record.

## Signing in

`app.viewers` in `rhythm.yaml` defaults to `off`. In this mode the app has no viewer sessions of its own and everyone at
it sees the household view. Two values
turn signing in on, and both need the engine and the app restarted (`./rhythm up`):

- **`on`**: signing in is offered. Someone who signs in sees what their person sees; a browser with no session still
  sees the household view.
- **`required`**: the same, and the app's server answers browser data routes `401` to a request with no session, without
  asking the engine. Enrolled watch projections use the screen sessions described below. Only the app's static files (its sign-in page among them), `/api/viewer` and `/api/health`
  answer without one, so the app shows its sign-in page alone until a code works. A cookie the server did not make is
  no session, and neither is a person's name sent in a header or a cookie.

Signing in is not a login against strangers: the network, Tailscale or an access proxy still decides who reaches the
app at all ([above](#the-model-sign-in-at-home-the-network-is-still-the-gate)). It decides whom, among those who reach it, the app
speaks for.

**How it works.** A Family admin makes a one-time code for one person on Settings > Members, or the operator does on the
host: `rhythm viewer invite alex` prints it once (12 letters and digits, valid once, within 15 minutes or at most an
hour; the database keeps only its SHA-256). The person types it on the app's sign-in page: the header's Sign in, the
page itself with `required`, or the launcher's Open household sign-in. The app's server then registers a new credential
with the engine, using its own app token and that code; the engine makes it an `app` login bound to the code's person,
and from then on reads the person from that credential alone. The browser gets an HttpOnly, SameSite=Strict cookie
(`__Host-` over HTTPS) holding a random handle: never the credential, the app token or a person's name. The app's
server derives the session's credential from the handle and its app token on each request, so it keeps nothing, and a
cookie it did not make (or one past its 30 days) is no session. The app token alone always reads the household view,
whatever is sent beside it. The header names who is signed in, with Sign out.

**One person per browser.** When the login that answers in a browser changes (someone else signs in there, or the
person signs out), the app forgets what that browser kept for the last one: Home's layout, tiles, Home and grid, and
when Settings > Sharing last read its notes. It keeps only which login that was (`rhythm-of-life.login`: a person's id
or a screen's name). On a phone, the launcher is one person's at a time: its Sign out ends the session at the
household, then clears the launcher's cookies, web storage and web views' cache and takes the household's previews,
dashboards and stars off Home, keeping the apps ([apps/android-launcher](../apps/android-launcher/README.md)). The web
app's service worker is for a browser: the launcher refuses its script, so neither it nor its stored files are on the phone,
and one that a launcher before 0.1.38 let in is deleted when the new one first starts. WebView's own log of a refusal
names the household's address until the launcher next starts. The
launcher shows Sign out only once the household says it offers signing in, so an install with it off never has its
cookies cleared by it.

**Pages left open in the launcher.** A page opened in the launcher stays loaded, uncovered, until its card in Android's
Recents is swiped away, with or without signal, so coming back to it is instant. Access is checked behind it on each
return and when the signal comes back: access refused, or an answer for another login, closes every open page. While the
household can't be reached, nothing can say that access ended, so what was already on the phone stays readable there to
whoever holds it unlocked. Ending that session on another device takes effect on the page at its next answered check.
The launcher also keeps each open page's last picture, scaled down, in its memory and as one file in the app's private
cache: a page the phone had to drop, with its web view, the renderer or the whole process, stands behind it until it has
drawn again, for 25 seconds at most, and is checked behind it as any open page is. The file (`cache/open-pages`, a JPEG
of about 100 KB for each open page) is in storage that opens only with the phone's lock. No other app can read it, no
backup or device transfer takes it, its name says neither the household nor the page, and it is never sent anywhere. The
household's sign-in page and a page that shows a failure leave none. A picture goes with its card, and all of them go
with lost access, another login, signing out and whenever the household's sign-in page opens or closes. From then on a
page that was open leaves none, however late it goes to the back, until the household has answered a new check for it;
one that is closing, or whose access was refused, leaves none at all. The file of a card swiped away while the app did
not run is deleted when the app next starts, before any picture is shown. The motion between Home and a page takes a
picture of the card or icon under a finger that comes down on Home, and of the page that is left for Home, in memory only.
The first goes within a second when nothing opens, and both go when the motion is over or the page has drawn; lost access
drops them at once. Android keeps its own pictures of every app's cards in the same way, out of the launcher's hands. The
list in the bar under a page names the household's dashboards as last read for that login: names only, in memory, gone with
access or the app's process. The browser app differs: it covers private data when hidden and clears it when offline.

**Screen codes.** A shared screen (a kitchen tablet, a hall display) signs in with a screen code: `rhythm viewer invite
--screen kitchen` on the host, or Make a screen code on the Members page. Its session is an `app` login bound to no
person and marked a screen: it reads what the household view reads (with memory scopes on, Family's things and DEMO),
never anyone's Private, and is never taken for the app's shared token, which stays the one enabled `app` login with no
person that is not a screen. A screen can't manage shares or open the Members page. It ends as a person's session
does: Sign out on that screen, Sign out this screen on the Members page, `rhythm viewer revoke --screen kitchen`, or
its 30 days.

**Watch projections.** With required sign-in, an operator can bind an installed watch key to a dedicated shared
screen for one HTTPS GET route. On each read the Node app checks the key against that projection's digest, verifies
the enrolled screen with the engine, and runs the projection under that same Household-only identity. The binding
includes the configured subject and, for Training, the selected dashboard. Browser cookies have no say in a watch
read. Ending the screen session or reaching its 30-day expiry denies the next read. Other routes retain their existing
sign-in requirements. See [operator enrollment and renewal](../apps/connect-iq/README.md#enroll-an-installed-watch-for-required-sign-in).

**The Members page.** Settings > Members opens only for a Family admin's own session: a current person whose Family
role is admin (`rhythm family admin <id>`), signed in within the session's 30 days. It lists the people in `people`
with their Family role, their open sessions (when made and last used) and how many of their codes wait, and the shared
screens. From it the admin makes a sign-in code for a person (shown once, there), invites someone into Family, makes a
screen code, signs a session or a whole screen out, cancels waiting codes and takes someone out of Family. It shows
people and sessions, never a record: nothing anyone keeps Private, nor anything of Family's. An admin can't take
themselves out there; another admin, or the operator on the host, can. The engine checks the caller again at every
step, in that step's own transaction, and records each in the admin audit as the admin's own login. The household
view, a screen, another member's session and every AI client are refused (`403`), and the app doesn't show the section
to them. The host commands (`rhythm family`, `rhythm viewer`) stay.

**What it protects.** With memory scopes on, a session reads what its person's own AI client reads: their private
records and Family's, never another person's. Each session has its own credential, so ending one ends no other. A
screen a session made is that session's alone, with memory scopes off too: no other login (another session, or the app
without one) listens as it, takes its commands, reports or sends as it, renames it or is answered its settings by a
listen or a rename, even once the session has ended, and no other login's new screens push it out to free its id. What
its Home shows is still listed with the screen (`list_screens`, `showing.home`): to every reader while memory scopes are
off, and with them on only to readers of that dashboard.

**Sharing a dashboard.** With `sharing.enabled` on, a signed-in adult's own session manages shares in Settings > Sharing
as the household view always could: it makes, lists, changes and ends them, turns guest changes on and off and
confirms new versions, for dashboards whose subject it reads (with memory scopes off, every one, as before). A share
of a dashboard it does not read is answered as one that does not exist. A screen, an AI client and every other login
still can't ([above](#the-guest-door-dashboard-sharing)). Guests see no change: the guest door's side is untouched.

**Where its uploads land.** With memory scopes on, a viewer session's upload lands in its person's private scope, or in
Family when the session chooses it (`app_upload_document` `family`); the household view's lands where the documents
adapter's `owner` puts it, as before. With memory scopes off every upload lands at the `owner`, a session's included
(Family by default, which everyone reads then), unless it chooses Family: the person a session speaks for only records
who added it. With memory scopes on a session whose person is not in Family can't choose it (refused, `403`), and a
session's own upload is kept apart from the ones the household view adds to the same person's scope through the
`owner` setting, so the household view is never told whether that person has the same file. Only while `app.viewers`
is on does the engine list and take the choice, and say in its answer who reads the document (`private` or `shared`,
always `shared` with memory scopes off); with it off uploads are as they always were.

**Its corner cards.** With memory scopes on, the corner cards a session chooses on Home are its person's own: a Family
dashboard or one of theirs, or the stat card. Their logins see them; everyone else keeps the household's, which the
session also sees in any corner its person has not chosen. With scopes off every corner is the household's, as before.

**What it does not protect.**

- **The browser that holds a session.** Whoever uses it sees what that person sees until it signs out or lapses: don't
  open a person's session on a shared screen in a common room; give that screen a screen code.
- **The code.** Whoever types it first gets the session. Give it to that person alone, and make a new one if it may
  have been seen.
- **A Family admin.** The Members page makes a sign-in code for any member, and whoever holds it signs in as that
  member, so an admin can sign in as anyone in Family and read their Private as they do. That stays within what Rhythm
  protects against, since the operator already reads every row, but it means an admin is someone you trust with
  everything. The setup audit records each code made: by which admin's session, for whom and when. The page says so
  beside a code it makes for someone else.
- **Plain HTTP on a network.** Without HTTPS the cookie travels in the clear, and anyone on the way can copy it: sign in
  over HTTPS (Tailscale, Cloudflare Access or your own proxy), or on this computer only.
- **A hosted front end** (`deploy/vercel/`) has no sessions: nobody signs in there. With `required` in the settings it
  deploys with, every data route answers `401` (only `/api/health` answers), so it shows the sign-in page alone and
  nothing else; with `on` or off it serves the household view to whoever reaches it, as before. Give it the same
  `app.viewers` as the app's server.
- **Settings that can't be read.** When the app's server can't read `rhythm.yaml` (one that is not valid when it starts),
  every data route answers `503` and `/api/viewer` offers nothing: it never falls back to the household view. A
  readable `rhythm.yaml` with no `app.viewers` key is signing in off, as before.
- **Sign out when the household can't be reached.** The browser or phone forgets its session either way; the answer
  says whether the engine ended it too (`ended`), and the app and the launcher say plainly when it didn't. Such a
  session stays open at the engine until its 30 days end or a Family admin signs it out on the Members page.
- **Documents added with memory scopes off.** They land at the documents adapter's `owner`, a session's too (above):
  with Family as the owner, everyone reads them, and they stay Family's when scopes are switched on later. The app's
  control for the Family choice on an upload is not built yet.
- **A browser that changes login.** The app keeps one screen id per browser, and a screen is the login's that first
  listened with it, so a browser that opens a session where the app without one listened, or ends one, is refused as
  that screen. The app then takes a new screen id for its new login and listens as that
  (`app/tests/screen-login.test.tsx`; [dev/memory.md](dev/memory.md) section 7), so no login listens as another's
  screen.

**Ending a session.** The person signs out in the app or in the launcher's settings; a Family admin signs it out on the
Members page; the operator runs `rhythm viewer revoke <name>`, `rhythm viewer revoke --person <id>` (which also removes
their unused codes) or `rhythm viewer revoke --screen <name>`, or `rhythm token revoke --all` after a leak;
`rhythm person suspend <id>` ends every session of theirs at once. The engine then refuses the credential with `401`,
whatever the app's server still holds, and the app clears the cookie. Replacing the app token's file ends every
session, at the engine too: each session's credential was derived from the old token. Setting `app.viewers: off` again
returns every browser to the household view at once (the engine refuses every session's credential while it is off;
one still within its 30 days works again if it is switched back on, so revoke them to end them for good), and a
session lasts 30 days at most, at the engine as in the browser, also when a sign-out could not reach the engine.
`rhythm viewer list` and `rhythm token list` show the enabled ones: `viewer list` first disables any past its 30 days,
and `token list` marks one past them `lapsed: refused`. While `app.viewers` is off every one listed is refused at the
door all the same, and `rhythm doctor` says how many are still enabled.

## The shared AI account

Some households share one AI account: one ChatGPT or Claude subscription several adults use. `rhythm token create
family-ai --shared-account` makes one harness token for it, which holds no person. Every tool it is offered takes a
`speaker` argument: the adult the AI takes to be typing, one of the household's current adults (once Family was ever
filled, its current people, admins first; before that, the current people `rhythm.yaml` lists). The household agrees how the AI tells
who is typing, such as a word each adult says, and puts that in the account's instructions; the tool descriptions say
how to fill it. For each call the engine reads and writes as that adult alone: with memory scopes on, their Private
and Family's, never two adults' Private in one call. A call that names nobody, and every listing (tools, resources,
prompts), acts for the owner: the one current Family admin. With no such admin (none made yet, or the admin suspended)
or more than one, the account has no single owner, and a call that names nobody is refused ("Name the speaker"), as is
a resource or prompt listing; the tool list still answers. It never falls to whoever happens to be listed or added
first. Before Family was ever filled (memory scopes never on, so nothing is Private), the owner is the first current
person `rhythm.yaml` lists.

- **A convenience, not protection.** Rhythm can't tell who is typing. Anyone who uses the account can name any adult
  and read what that adult reads, and an AI that mistakes the speaker reads the wrong one's. The tool descriptions say
  so plainly. Where adults need privacy from each other, give each their own AI client and `--person` token instead.
- **What is kept.** Each adult is served by a login of the token's own, made on first use: role `harness`, bound to
  that adult, holding no token anyone has, and refused at the door. What a call writes is that adult's, as their own
  client's would be. The engine's log names the token and, for each call, the adult it acted for; never its arguments.
- **What ends it.** `rhythm token revoke <name>` ends the token and every adult's login with it, and so do `rhythm
  token revoke --all` and a restore. A `speaker` who is not a current adult is refused (`403`) with the names it may
  be. Suspending an adult disables their login here and refuses calls that name them; once they are unsuspended, the
  next call makes a new one.
- **One pace for all.** The [write limit](#the-write-limit) counts the token, not each adult.

To see it work with fictional people, `sh engine/shared-account-demo.sh` runs it over MCP on a throwaway local stack
(Docker and the .NET SDK) and removes everything afterwards.

## Locked things

Signing in keeps one adult's Private things from another's session, but whoever runs the NAS, or holds its database or
a backup, can read them. Locking hides a few things from them too. It needs signing in (`app.viewers` on or required)
and memory scopes on, and it works only in a person's own signed-in session.

- **What can be locked.** Your own Private note in Memories (not held for review, not in the trash, not a work item,
  in no capsule, up to today's 128 KiB of text), and your own Private file added in the app (a PDF, text or Markdown file up to 5 MiB).
  Nothing of the Household's, no dashboard, nothing a source brings in (a documents folder's files, Drive, health data),
  no note a connected source keeps in step (a capture connection's mirror of an outside page, which its next sync would
  save again in plain form) and no larger file. The engine refuses anything else, whatever a client asks, and Lock is
  drawn only where it would lock: elsewhere the page says why.
- **What can't bring it back.** An import never adds a locked note again: Rhythm's own import and the Second Brain
  import remember every record they added by its id, with no word of it, and skip one imported before. A capture
  client's retry with the same idempotency key, within the 30 days such a key is kept, answers its first answer and
  saves nothing again. Only an export of this install made before the lock, imported again, would add the note back in
  plain form; that export is a plain copy outside the vault (below).
- **How.** Settings > Locked things sets your vault passphrase (at least 10 characters). Then Lock… on a note's page,
  or on a file in the reader, encrypts it in your browser. The NAS keeps only the ciphertext, with your id, its kind
  (note or file), its size and its dates; its title or file name is inside the ciphertext. In the same step the engine
  removes the plain copy and everything made from it: the note or file, its versions and history text, its passages
  and their vectors, its stars and its links. The file's original in the archive goes once nothing else names it. The
  thing stays in Memories where it was, as a lock mark with its kind and dates, and opens there in place with your
  passphrase. Unlock saves it back as a new Private note or file, plain again, and the locked copy goes. Delete removes
  a locked thing for good: it has no trash.
- **Where the key is.** Your passphrase opens your vault key in the page and nowhere else: not in browser storage, a
  cookie or a service worker, and never sent. The page drops it after 5 minutes without a vault step, when you sign
  out, when someone else signs in on that browser, and when the page closes. The Android launcher opens locked things,
  and locks a Private note, with its own copy of the same code in its Locked things page (see
  [Delivered code](#delivered-code)); a file is locked in the app's reader. It drops the key when that page is left or
  after 5 idle minutes, and keeps no screenshot of it.
- **The cryptography.** The browser's own WebCrypto, with no cipher of Rhythm's own: AES-256-GCM for each thing and
  for each wrapped key, bound to its owner and id (`app/src/vault/crypto.ts` says the format); PBKDF2-HMAC-SHA-256 with
  600,000 iterations and a 16-byte salt to turn the passphrase into a key; ECDH P-256 with HKDF-SHA-256 for the
  recovery kit. PBKDF2 and not Argon2 or scrypt because it is the only passphrase function WebCrypto has in every
  browser and Android's WebView: a memory-hard function would need a library of its own, served by the NAS, and the
  passphrase would then meet code the NAS chose. The iterations are OWASP's figure for PBKDF2-SHA-256. A weak
  passphrase can still be guessed from a stolen copy, slowly; choose a long one.
- **Who reaches it.** Only your own signed-in session, through the app's `app_vault` tool. The other adults, the
  household view, a shared screen and every AI token (a person's, the shared AI account's, every MCP tool) are refused;
  the database's own vault functions refuse any caller but a person's own session, and locked things sit in tables of
  their own (migration 139) that no search, recall, map, dashboard, feed, export or job reads. To them a locked thing does not exist; to you it is its kind and
  dates until you open it. A session that was revoked, ended or is past its 30 days can't open one.

### The recovery kit

The household's first vault, which a Family admin sets up, makes the household's **recovery kit** in that admin's
browser: a key pair whose private half is shown once, as text (`RHYTHM-KIT1-...`) and a QR code, to keep in a password
manager and on paper, away from the NAS. The NAS keeps only the public half. Every vault's key is also wrapped to it, so
a forgotten passphrase is not the end of a vault.

**Whoever holds the kit can open every vault in the household, yours included.** That is the owner, by the household's
choice; the vault says so beside every Lock. To recover a vault, a Family admin chooses Recover vault in Settings >
Locked things and pastes the kit. The admin's browser opens that person's key with it and wraps it again to a one-time
code it makes and shows once; the NAS keeps only that wrapped copy, for an hour. The person types the code under
Recovery waiting and sets a new passphrase. The NAS never receives the kit, a plain key or the code. Each kit made,
vault set up, passphrase changed and recovery issued or ended is in the setup audit.

### What locking does not protect

- **The owner's kit.** Its holder, with a copy of the NAS's database or a backup, can open every vault. Keep it off the
  NAS, as you would the backup repository's password.
- <a id="delivered-code"></a>**Delivered code.** The web app's vault code is served by the NAS. Whoever controls the NAS
  could serve code that keeps your passphrase the next time you type it, so locking does not protect against a NAS that
  is itself hostile, and Rhythm makes no such claim. The Android launcher carries its own copy of the vault code in its
  APK and does not load it from the NAS; it still sends its requests to the NAS, which sees what any request shows.
- **Backups made before a lock.** A backup copy made before you locked something still holds it in plain form until
  it ages out of the backup repository ([backups.md](backups.md)). A backup made while a lock is being made may hold
  neither the plain file nor its original.
- **The database's own files, for a while.** A lock removes the plain rows, but Postgres keeps their bytes in its data
  files and its write-ahead log until it reuses that space, which on a quiet install can take a long time. A copy of
  the NAS's disk, or a filesystem snapshot of it, taken after the lock may still hold the words; a backup, a database
  dump and the search index do not (`cli/e2e.sh` scans them). No key is ever there.
- **Anything already shared, exported or told to an AI.** A copy you shared with the Household or a guest, a file you
  downloaded, an export, a dashboard or digest made from it, what an AI client read before the lock and what it keeps
  in its own history, and searches already logged (the recall log keeps the words searched for) are all outside the
  vault.
- **What is around it.** The NAS sees that you have locked things, their kind and size, when each was made, changed
  and locked, and when you open your vault (its log names the `app_vault` call, never its contents). An opened thing
  is plain in that page, and a copy you save with Save a copy is plain on that device. Unlock makes it plain on the NAS
  again.

## Secret files

All secrets are files under `deploy/compose/secrets/` (adapters' under `secrets/adapters/`), passed to
containers as Docker secrets or a read-only folder and named by `*_FILE` variables. Never a plain
environment value, a `VITE_*` variable, a command argument, a log line, or a value in `rhythm.yaml` or
`.env`. The full list is in [configuration.md](configuration.md#secrets).

On Docker Desktop (Windows, macOS) keep the folder inside your user profile; file modes are not
enforced inside containers there. On a **Linux host** (including TrueNAS) the containers read the
files as their own users:

| User (uid) | Container | Reads |
|---|---|---|
| 0, then 999 | `postgres` | `postgres_password`, read as root at start, before the server drops to 999 |
| 1654 | `engine`, `migrate`, `cli` | `engine_db`, `app_token`, `postgres_password` (migrate), `secrets/adapters/*` |
| 1000 | `app` | `app_token` |
| 1000 | `share` | `share-door_token` |
| 70 | `backup` | `postgres_password`, `backup_password` |
| 65532 | `cloudflared`, `openai-tunnel` | `adapters/cloudflare_tunnel_token` (cloudflared); `adapters/openai-tunnel_key`, `harness_openai-tunnel_token` (openai-tunnel) |
| 0 | `tailscale`, `caddy` | `proxy_users` (caddy) |

`rhythm init`, `rhythm connect` and `rhythm up` give each file the owner of the container that reads it
and no access for anyone else ([configuration.md](configuration.md#owners-and-modes), open question
Q-050); `secrets/` itself is yours, mode `0700`. A file mounted into a container is opened there
directly, without passing through the host folder. If you write the files without the `rhythm`
command, protect the **folder** instead: `secrets/` owned by root (or your admin user) with mode
`0700`, the files inside mode `0444`, and `secrets/adapters/` mode `0755`, so each container can read
what it is given (open question Q-061). `rhythm doctor` checks owners, modes and that no secret-shaped
value appears in config.

## A calendar's private link

The `calendar` adapter (off by default, [adapters/calendar.md](adapters/calendar.md)) reads a calendar over the private ICS link
you enter yourself. Whoever holds that link can read that calendar with no password, so it is kept as a password is:

- **A secret file**, `secrets/adapters/calendar_link`, outside the database and its backups. The engine refuses to start with
  one under `adapters.calendar` in `rhythm.yaml`, and `rhythm doctor` reports the file's link if it finds it anywhere in `rhythm.yaml`.
- **Never shown back or logged.** It is entered at a hidden prompt, and is in no star, answer or export. What the log says of a
  failed read is in the engine's own words, never the link or the server's address, and a feed repeating its own link has it
  taken out.
- **Sent only as the address of one GET**, with no other credential. Over https, or plain http only on your own network; a
  redirect is followed only to https on a public name, and connects only to a public address, whatever that name resolves to at
  that moment, so a feed's server cannot point the engine into your own network.

Reset the address in your calendar if it may have leaked. An event's name and place are stored and reach your AI clients
through the map, its description reaches them through `dashboard_data`, read from the calendar when asked, and anyone who can
send you an invitation can write all three. They are data: tool descriptions tell models that source text is untrusted
(`dashboard_data`'s says so while this adapter is on), and hidden characters, the Unicode tag characters among them, are taken
out, but they do not pass through the holds a memory's words do.

## Connector providers

An installed connector provider ([dev/connectors.md](dev/connectors.md)) is a program the operator chose to trust and
installed with `./rhythm connector install`. Installing one is the operator's step on the host; nothing in the app or an
AI client can install or upgrade one. What it can reach is limited:

- **Its own container**, on the stack's internal network only unless its own compose file joins egress, with no published
  port, a read-only root filesystem and no capabilities. It never reaches the database or the engine's files.
- **Only the engine calls it**, with a host token made for that provider alone
  (`secrets/adapters/connector-<id>_host_token`, owner 1654, group 1000, mode 0640). Another container on the network
  without it is refused.
- **One connection's key per call.** A person's key for an account is kept in the engine's data folder (mode 0600), never
  in the database, an answer, a log line or the backup, and travels only in the body of a call made for that connection.
  The provider never holds the keys of accounts it is not being asked about.
- **What it returns is data.** Titles, overviews and text are untrusted: nothing follows them as instructions, the engine
  logs none of it, and a refusal is shown in the engine's own words, never the provider's.
- **Actions only when three people-level switches agree:** the dashboard declared the action, a person allowed edits on
  that dashboard, and the connection allows actions (Connections, operate). Each action is recorded before it is sent
  and the provider applies its request id once, so a lost answer is read back, never sent again.

Remove a provider you no longer trust: disconnect its connections in Connections, then
`docker compose -p rhythm-connector-<id> down` and delete its host token file.

## T3 Code environments

A T3 Code environment connected in Connections ([dev/agent-sessions.md](dev/agent-sessions.md)) is reached by the
engine directly, over T3's own MCP server, with a token from T3's own sign-in for outside clients (OAuth with PKCE):

- **https only**, or plain http to the engine's own machine. Rhythm never signs in over plain http to another machine,
  never follows T3's sign-in metadata to another host, and never falls back to another transport or a desktop
  credential when a call fails.
- **A person approves in T3, with proof.** T3's approval page takes a one-time sign-in code made on the T3 side
  (where the page's own hint says), or, on T3 Connect's approval page, a sign-in to the T3 Connect account the
  environment is linked to. Rhythm never makes or holds that code. A `t3 auth pairing create --ttl 10m` code
  ([dev/agent-sessions.md](dev/agent-sessions.md#what-a-person-does)) ends after ten minutes or one use.
- **The person chooses the level in T3.** Read only lets Rhythm watch sessions; Full access lets it do everything it
  does (dispatch, Grill it, hand-offs, model moves, and messaging, stopping or answering its sessions), which runs at
  Full access. Supervised, Auto-accept edits and Auto steer only sessions running at or below that level. T3 refuses a
  launch above the level approved and any control of a session above it, so nothing Rhythm starts or steers runs with
  more permissions than approved; below Full access Rhythm sends no launch that asks for Full access and says why
  ([dev/agent-sessions.md](dev/agent-sessions.md#the-sign-ins-level)). Connections shows the level.
  Revoke Rhythm in T3's Settings → Sharing & access to cut it off at once; the token lasts 30 days, and disconnecting
  ends it at T3 too.
- **The token is a key like any other**: in the engine's data folder (mode 0600), never in the database, an answer, a
  log or the backup. The code exchange's verifier stays in the engine's memory for ten minutes and is used once.
- **Mappings first.** Only sessions of a T3 project mapped to a collection are listed, kept, shown or controlled, and
  the mapping is checked again at every action, link and session link.
- **No words kept.** Rhythm keeps execution metadata only: no prompt, message or transcript. A message is sent once
  and kept only as a SHA-256 fingerprint; T3's title, shortened, is the one piece of a session's words shown.
- **Controls only when four switches agree:** the dashboard declared the verb, a person allowed edits on it, the
  connection allows actions (operate) and its sign-in may act. An action is recorded before it is sent, confirmed only
  by observation, and a lost answer is never sent again on its own. A session linked to work held by a claim is
  controlled only by that claim's holder.
- **A page opens only its own links.** `rhythm.openLink` opens a session's `https` link in a new tab only when the
  dashboard's sessions feed gave it; a page can't send the browser anywhere else.
- **A page reads no sensor.** Its frame keeps every device permission off. A page that asks (`rhythm.onTilt`) is handed
  only gravity in the screen's plane, two numbers the app reads itself, on Android only, while that dashboard is open
  and on screen; the app never asks for a motion permission, and nothing of it leaves the device
  ([dev/screens.md](dev/screens.md) 10.9, Tilt).
- **A page keeps one small value on the device, and reads no storage.** Its frame has no origin, so it reaches no
  cookie, no local storage and nothing the app keeps. An open dashboard's page may hand the app one plain JSON value of
  at most 4 KB (`rhythm.keep`), which the app keeps in this browser under that dashboard's id alone and hands back to
  that dashboard's page: never to another dashboard, a guest, a card, a snapshot or a draft, and never to the engine. A
  page can keep what it was shown there, so it is one person's: signing out, or someone else signing in on that browser,
  forgets every one ([dev/screens.md](dev/screens.md) 10.9, Kept). In the launcher's reader it may also hand over its place
  (`rhythm.place`, the same size: the tab and the item that are open), which the app keeps the same way beside how far the
  page is scrolled, and hands back only when the launcher opens a page again that Android had ended. A place belongs to the
  login it was kept under: signing out, another login and lost access forget every one (Place, there).
- **A snapshot is pixels, made and kept on the device.** Snapshot draws the page in a frame of its own, sealed as every
  frame is, and the bridge draws what it shows into an image inside it; the page gets no new message, data or way out.
  The app keeps only the pixels: it decodes the image, draws it anew and writes the PNG (its image chunks alone) and the
  PDF (one image; no link, script, font or metadata) itself, so neither holds the page's code, ids, links or data beyond
  what is drawn. Nothing is uploaded and no access is made; drawing asks no server anything. A shared dashboard's history
  notes that one was saved (its title, time and format), never the image ([dev/screens.md](dev/screens.md) 10.13).

## What never to expose

- **Postgres.** Never publish its port or attach it to a network with other machines.
- **The app on a public address without a login in front.** It has none of its own. Use Cloudflare
  Access, a proxy login or Tailscale; on a hosted front end, the host's own login, and no share or
  bypass links.
- **`RHYTHM_BIND=0.0.0.0` on a computer with a public address** (a rented server, a host in a DMZ).
- **Any engine path but `/mcp`** through a proxy or tunnel (`/share` included: only the share container calls it, over
  the stack's own network), and **a proxy login on `/mcp`** (it breaks the token instead of adding to it). The one exception is `/app/documents/`, which the Vercel recipe lets through beside
  `/mcp` when a hosted front end should show documents' original files ([deploy/vercel/](../deploy/vercel/README.md),
  open question Q-129): it answers the app token alone, so route it only for such a front end, and never `/health` or
  any other path.
- **Tailscale Funnel** for the app (it makes a tailnet name public).
- **The share door without Cloudflare Access in front**, or through Tailscale Funnel.
- **An OpenAI admin key**, or one with all permissions, in the tunnel client, and **the OpenAI tunnel**
  associated with a workspace or organization beyond the household.
- **The secrets folder, `.env` and `rhythm.yaml`** in a synced folder, a shared drive, a repository or
  a support message. **Token files** in chats, tickets or screenshots.
- **The backup password and the backup staging folder.** The restic repository is encrypted; the
  staging folder holds a plain copy of the database while a backup or a restore runs, and a backup that failed
  leaves its copy there for you to look at and then delete (open question Q-064, [backups.md](backups.md)).

## Not a medical device

Rhythm of Life shows readings from your own devices and services for information only. Health tools
tell AI clients the same: no diagnosis, no treatment decisions, no changes to medication or insulin
settings.

## Studio drafts and selections

Studio drafts are owned by their authenticated harness principal and bound to one screen login. Current source visibility is checked on reads and again on publication, including both publisher and owner. Preview writes are always refused, independently of the saved dashboard's Allow edits setting. Cancellation is a terminal server fence; there is no implicit ownership takeover. Replayed requests cannot publish twice, and a changed saved version or layout causes a conflict.

Typed dashboard selections are UI state, carried over the existing screen-command and sandbox data channels. The allowed kinds are enumerated tabs/filters, bounded integer week offsets and ISO date ranges. MCP supplies no JavaScript, DOM selector, URL or function to execute. The sandbox remains sealed; its page receives host selection data and acknowledges a successful draw. Existing declared source writes retain their original Allow edits, history and Undo policy.
