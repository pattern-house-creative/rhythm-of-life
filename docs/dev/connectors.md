# The connector host

Rhythm's side of providers installed apart from the engine, and of every account Rhythm reads: what is stored where,
how a call is routed to the right account, how an action is recorded so a lost answer never repeats it, and how health
and data age are kept apart. The wire protocol a provider speaks is [contracts/connectors/README.md](../../contracts/connectors/README.md);
the reference provider is [connectors/reference/](../../connectors/reference/README.md). An agent runtime (T3 Code) is a
connection of a fourth origin, `runtime`, that the engine reaches directly with the runtime's own sign-in: see
[agent-sessions.md](agent-sessions.md).

## What an operator and a person do

1. The operator installs a trusted provider with one command, from the repository root on the NAS:
   `./rhythm connector install <folder>` (`.\rhythm.ps1 connector install <folder>` in PowerShell). The folder holds the
   provider's `connector.json` and its own compose file. The command checks the manifest, makes the provider's host token
   once (`secrets/adapters/connector-<id>_host_token`), starts the provider's own compose project
   (`rhythm-connector-<id>`) on the stack's internal network, then registers it: the engine image reads the provider's
   descriptor, checks it against this install and records the definition. The engine is not rebuilt or restarted; it
   reads definitions from the database.
2. A person opens **Settings → Connections**, picks the provider, names the connection, says whose it is and
   enters a key. Rhythm checks the key with the provider and binds the new connection to the account the key opens. It
   starts paused.
3. They turn it on (**observe**: health, listing and reading) and, when the provider has actions, allow actions
   (**operate**). Its resources become stars at the next map refresh; a dashboard may read them and declare actions on
   them.
4. An upgrade is the same command after the provider's `connector.json` names a new version. Connections keep their
   ids, accounts, keys, cursors and history.

`./rhythm connector list` prints every connector and connection, with health and data age, as Connections shows them.
`./rhythm doctor` checks each installed provider's host token and each connection's health.

## Definitions, connections and identity

| Thing | Where | Writer |
|---|---|---|
| connector definition: id, name, version and the one before, protocols offered and chosen, endpoint, descriptor | `connector_definitions` (migration 091) | `rhythm connector register` (the install command), checked by `ConnectorProtocol.Check` and `.CheckUpgrade` |
| connection: stable id, connector, origin, subject, label, bound account, credential reference, mode, health, listing outcome | `connector_connections` | the app (`app_connectors`), `ConnectorJobs` (imports, health), the map pass (listing) |
| what happened: installed, upgraded, refused, connected, rotated, disconnected, checked (with the engine build) | `connector_events` | the same writers |
| a connection's listing cursor | `job_cursors` (job `connector-list`, scope `connection-<id>`) | the map pass |
| an action asked of a provider, and its outcome | `connector_requests` | the dashboard writer, the read-backs |
| a connection's key | `connections/<id>.credential` in the engine's data folder (`RHYTHM_DATA`), mode 0600 | the app (`connect`, `rotate`), deleted on `disconnect` |
| the provider's host token | `secrets/adapters/connector-<id>_host_token`, owner 1654, group 1000, mode 0640 | `rhythm connector token`; read by the engine on every call and by the provider's container |

Identity is `ResourceKey(Subject, Provider, Account, ExternalId)`: the connection's subject, the provider id its resource
type names, the account the connection is bound to, and the provider's own id. Two accounts of one provider may use the
same external id; their stars are `provider:account-a:id` and `provider:account-b:id`. Renaming a connection, rotating
its key, pausing it or reconnecting the same verified account keeps its id and every key, so stars, pins, dashboard
targets, cursors and receipts still resolve. A key that opens a different account is refused for an existing
connection; that account becomes a connection of its own. A live connection never shares its account with another of
the same connector.

## The host as an adapter

`ConnectorHost` (`engine/src/Core/Connectors/`) is one adapter in `AdapterCatalog`, on unless
`adapters.connectors.enabled: false` (`IAdapter.OnByDefault`). Unlike every other adapter its providers are not fixed in
code: `Providers` is read from the installed definitions (`Reload`), so `AdapterRegistry.Shows` asks it each time.
An installed provider's policy is `live` or `reference`, never a trusted archive, and its ids may not collide with the
core's, a built-in adapter's, a plugin's or another definition's.

It implements:

- **IMemorySource and IDocumentSource** with one `List`: each connection that is on lists its account in pages, within
  its subject's share of `graph.maxMemories`, at most 4,000 records in 50 pages. A provider may answer `unchanged`
  for the checkpoint it gave last time; the host then keeps that connection's records as they were. The listing is
  `Complete: false` as a whole with `CompleteFor` naming the accounts listed whole: only those accounts' records that
  are gone leave the map (`RelationshipHost`), so one account's failed or partial listing, or a provider that is down,
  never removes another's. A disconnected connection's account is listed whole and empty once, so its stars leave.
- **ReadText and Contents**: a star opened, or a dashboard's contents feed, is read now from the record's own
  connection, found by its key's provider and account, with that connection's key only. Nothing is cached for a
  `reference` provider.
- **IDashboardWriter** for the `action` write kind (`DashboardWrite.Action`): see below.
- an app tool, `app_connectors` (`AppConnectors`), present only while the host is on.

## Actions, request ids and read-backs

A dashboard version may declare `{name, kind: "action", star, action}`. When a person allowed edits for it and the
star's connection allows actions (`operate`), `ConnectorHost.Write`:

1. checks the change against the action's declared input (strings within their bounds, and the revision the page read
   when the action takes one);
2. records a `connector_requests` row in state `pending` under a new request id, with who asked and from which dashboard
   version, **before** anything is sent;
3. sends it once (`/v1/actions/invoke`). The provider applies a request id at most once;
4. settles it from the answer: `applied` (with the receipt, what it replaced and what it made; the dashboard's history
   then gets its row, so Undo works) or `rejected` (with the provider's code). A refusal of the request itself (a bad
   key, a conflict) is `rejected` too: by the protocol nothing was applied;
5. on a lost answer (the connection dropped, a timeout, an answer outside the protocol) marks it `unknown` and tells the
   page so. Nothing is sent again.

`ConnectorJobs` reads back, each minute, every request still `unknown` and every one `pending` for over two minutes (an
engine that stopped mid-call): `/v1/actions/get` by its request id settles it as the provider holds it, or as
`not_applied` when the provider never received it. One that cannot be read now stays `unknown`. An applied action whose
history row is missing (its answer was lost, or the engine stopped before recording it) gets it then, once.

Undo sends the action's declared `undo` action with what the action replaced, under a request of its own that names
the one it undoes, checked against the revision the action made.

## Built-in adapters and plugins as connections

An adapter that reads one outside account implements `IConnectionCheck` (`Account`, and optionally `CheckConnection`):
Drive (a token check that reads no file), Garmin, Nightscout and Calendar. At each start `ConnectorJobs.Import` makes
one connection row for each such adapter and each ingest plugin `rhythm.yaml` turns on, once (an `imported` event), and
brings every such row's mode in line with the settings file: rhythm.yaml stays their one writer (`managed_by`
`settings`), so Connections shows them and checks them but never changes them, and a restart can never undo a change
made in the app. One turned off in the settings is paused, never removed.

## Health apart from data age

Each connection carries both, and Connections, `get_sync_status` (its `connections` member, same shapes as
`app_connectors`) and `rhythm doctor` read the same `ConnectorStatus.Overview`:

- **health**: `ok`, `unauthorized` (the key or grant no longer works), `unreachable` (no answer), `incompatible`
  (protocol), `error`, `unchecked`, `ingest-only` (a plugin that only writes in: Rhythm cannot reach it to check),
  `not-configured` (off in rhythm.yaml); its reason and when it was checked. Checked when a person connects, rotates or
  asks, and every 15 minutes for each connection that is on.
- **data age**: when Rhythm last had a whole listing of the account (or an accepted ingest call, for a plugin or a
  measurement adapter), how many records, the newest reading's time where the source gives one, and when the last
  listing failed and why.

So a healthy connection with old data, a failed check with last-known data, an ingest-only plugin and an optional
connector nobody configured each read as what they are. States, times and counts only: no key, host token or source
text reaches any of them.

## What it does not do yet

- No removal command: stop the provider's compose project and remove its definition row by hand
  (`docker compose -p rhythm-connector-<id> down`); its connections then read as `error` (provider not installed).
- An installed provider's own settings per connection (`connection.settings`) and allowed project mappings
  (`connector_connections.projects`) are stored but not yet editable in the app; a T3 connection's project mappings are
  ([agent-sessions.md](agent-sessions.md)).
- Keys live in the engine's data folder, which the encrypted backup does not carry: a restore onto a new machine asks
  for each key again (Check reads `unauthorized`, "Its key is missing").
