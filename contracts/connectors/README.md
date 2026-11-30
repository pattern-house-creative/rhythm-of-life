# Connector providers: protocol 1

A **connector provider** is a program packaged and deployed apart from the Rhythm engine, in its own container,
that the engine calls to list, read and act on one kind of outside account. The operator installs a trusted provider
with one command on the NAS (`rhythm connector install <folder>`); a person then connects accounts to it in the app's
**Sources & settings → Connections**. Installing or upgrading a provider never rebuilds the engine.

This page is the agreement between the engine (the **host**) and a provider. The reference provider
(`connectors/reference/`) implements all of it and is the worked example. How the host stores connections, routes calls
and records actions is in `docs/dev/connectors.md`.

Words: **MUST**, **SHOULD** and **MAY** mean what RFC 2119 says.

## Words

| Word | Meaning |
|---|---|
| connector definition | one installed provider as Rhythm records it: its id, version, protocol versions, providers (with policies), resource types, actions and capabilities, taken from its descriptor at install |
| connection | one account (or environment) of one definition, connected by a person: a stable id, whose it is (a person or the household), the provider account it is bound to, a credential reference, its mode, health, cursor and record counts |
| provider id | the `provider` part of every resource key the definition's records carry (`ResourceKey(Subject, Provider, Account, ExternalId)`); fixed by the descriptor, never by a caller |
| account | the provider's own id for the account a credential opens, returned by `/v1/health`; the `Account` of every key a connection lists. A connection is bound to one account for good |

## 1. Packaging

A provider is a folder holding:

- `connector.json`, the **manifest** the install command reads (schema `manifest.schema.json`):

  ```json
  { "id": "reference", "name": "Reference board", "version": "1.0.0", "protocol": [1],
    "service": "connector-reference", "port": 8080, "compose": "compose.yaml", "docs": "README.md" }
  ```

  `id` matches `^[a-z][a-z0-9-]{1,30}$`; `version` is `MAJOR.MINOR.PATCH` with an optional `-label`; `service` is the
  compose service name the engine reaches it by (`^[a-z][a-z0-9-]{1,62}$`); `port` is the port it listens on inside the
  container.
- its own compose file, a project of its own named `rhythm-connector-<id>`, that:
  - builds or pulls the provider's image, tagged with `CONNECTOR_VERSION`;
  - mounts the host token from `RHYTHM_CONNECTOR_HOST_TOKEN_FILE` as a compose secret;
  - joins the stack's internal network as an **external** network named `${RHYTHM_INTERNAL_NETWORK:-rhythm_internal}`,
    and the egress network (`${RHYTHM_EGRESS_NETWORK:-rhythm_egress}`) only if it must reach the internet;
  - publishes no port, runs with a read-only root filesystem, no capabilities and `no-new-privileges`.

A provider MUST NOT reach Rhythm's database, the engine's files or another provider's container, and MUST NOT need
the engine rebuilt or its settings file changed.

## 2. Transport

- HTTP/1.1 with JSON bodies (`application/json`, UTF-8), from the engine to `http://<service>:<port>`, on the internal
  network only.
- Every call but `GET /healthz` carries `Authorization: Bearer <host token>`. The install makes one host token per
  provider (`secrets/adapters/connector-<id>_host_token`, owner 1654, group 1000, mode 0640) and the provider reads it
  from its compose secret on every call, so a replaced file takes effect without a restart. A call without it is `401`
  with code `host_unauthorized`.
- Every call carries `Rhythm-Connector-Protocol: <n>`, the protocol version the host chose (section 3). A provider that
  does not speak it answers `400` with code `protocol_unsupported`.
- A connection's **credential** (the key, token or password a person entered for one account) travels only in the body
  of each call made for that connection, as `credential`, and only that connection's. A provider MUST NOT log it, echo
  it, keep it past the call, or return it in any field.
- A request is at most 64 KiB and an answer at most 1 MiB; the host gives each call 30 seconds. Redirects are never
  followed.
- A refusal is a non-2xx status with `{"error": {"code": "...", "message": "..."}}`. Codes: `host_unauthorized` (401),
  `unauthorized` (401: the credential opens no account), `invalid_request` (400), `unknown_action` (400),
  `protocol_unsupported` (400), `not_found` (404), `request_conflict` (409), `too_large` (413), `not_configured` (503),
  `internal` (500). The message is shown to the operator and MUST NOT carry a credential or an account's own data.

Everything a provider returns is untrusted data: the host never follows instructions in it and never logs its text.

## 3. Versions and compatibility

The host speaks protocol `1`. At install and at every upgrade the host reads the descriptor and refuses the provider,
before any connection can use it, when:

- no version in the descriptor's `protocol` is one the host speaks;
- the descriptor's `connector.id` or `connector.version` differs from the manifest's;
- a provider id is not valid, is reserved (`memory`), belongs to the core (`documents`, `household-documents`, `log`),
  to a built-in adapter or a plugin in this install, or to another definition;
- on an upgrade, a provider id, resource type or action that existing connections use is gone.

The host records the installed version, the protocol versions it offers, the protocol chosen (the highest both speak)
and the time, and keeps the version before it. A compatible upgrade keeps every connection's id, account, credential
reference, cursor and history: nothing is relisted from scratch and no record changes identity.

## 4. Calls

`connection` in a body is `{"id": "<uuid>", "account": "<account id or null>", "settings": {}}`: the connection's stable
id, the account it is bound to (null before the first check) and its own settings (an object of at most 4 KiB, never a
secret; empty until a provider defines settings and an operator sets them).

### 4.1 `GET /healthz`

No token. `200` while the process is up. For the container's own health check only; the host never relies on it.

### 4.2 `GET /.well-known/rhythm-connector`: the descriptor

```json
{
  "protocol": [1],
  "connector": { "id": "reference", "name": "Reference board", "version": "1.0.0" },
  "providers": [{ "id": "reference-board", "policy": "reference", "domain": "household" }],
  "capabilities": ["health", "resources.list", "resources.read", "actions"],
  "credential": { "label": "Board key", "help": "..." },
  "resources": [{ "type": "card", "provider": "reference-board", "kind": "note", "label": "Card" }],
  "actions": [{ "name": "card.rename", "label": "Rename a card", "target": "card",
                "input": { "title": { "type": "string", "minLength": 1, "maxLength": 200 } },
                "revision": true, "undo": "card.rename" }]
}
```

- `providers`: 1-5, each `id` as in section 3, `policy` `live` or `reference` (an installed provider is never a trusted
  archive), `domain` `health`, `household` or `unclassified`.
- `capabilities`: `health` is required; `resources.list`, `resources.read` and `actions` are each optional. The host
  calls only what is listed.
- `resources`: 1-5 types, each `type` (`^[a-z][a-z0-9-]{0,39}$`), the `provider` of its records (each type a provider of
  its own, so a record's provider says its type), the `kind` of star it makes (`note` or `document`) and a `label`.
- `actions`: 0-20, each `name` (`^[a-z][a-z0-9.-]{0,63}$`), a `label`, the resource `type` it acts on (`target`), its
  `input` (1-10 members, each `{type: "string", minLength, maxLength}` in protocol 1), whether it takes the revision
  the page read (`revision`) and the action that puts it back (`undo`, optional; it takes the same input).
- `credential.label` and `credential.help` are what Connections asks for (at most 60 and 300 characters).

### 4.3 `POST /v1/health`

Body `{connection, credential}`. Answer `{"state": "ok", "account": {"id": "...", "label": "..."}, "checkedAt": "..."}`.
`account.id` (1-200 characters, no control characters) is the account the credential opens: the host binds a new
connection to it, and refuses a later credential for that connection that opens another one. A bad credential is `401`
`unauthorized`. The host checks health when a person connects, rotates or checks a connection, and on its own clock.

### 4.4 `POST /v1/resources/list`

Body `{connection, credential, checkpoint?, after?, limit?}`. Answer:

```json
{ "resources": [{ "type": "card", "externalId": "card-1", "title": "...", "revision": "r3",
                  "modifiedAt": "2026-10-28T11:55:00Z", "overview": "...", "url": null }],
  "next": null, "complete": true, "checkpoint": "c7" }
```

- A listing is a snapshot of everything the account holds now, in pages: `next` names the cursor (`after`) for the next
  page and is null on the last; `complete: true` on the last page says the listing is whole. Up to 50 pages and 4,000
  records a connection a pass.
- `checkpoint` (at most 200 characters) is the provider's own word for "the state I listed". The host keeps it per
  connection (its cursor) and passes it back; a provider MAY then answer `{"unchanged": true, "complete": true,
  "checkpoint": "c7"}` when nothing changed, and the host keeps the connection's last listing as it is.
- Each resource: `type` one of the descriptor's, `externalId` (1-200 characters, `[A-Za-z0-9._:-]`), `title` (1-200),
  `revision` (at most 200), `modifiedAt` (RFC 3339, optional), `overview` (at most 500, optional), `url` (`https:`
  only, optional). Two accounts MAY use the same `externalId`: the host keys every record by its connection's account.
- A failed or incomplete listing removes nothing: only a complete listing of one connection makes that connection's
  records that it no longer lists leave the map, and never another connection's.

### 4.5 `POST /v1/resources/read`

Body `{connection, credential, target: {"externalId": "..."}}`. Answer `{type, externalId, title, revision, format,
text}` with `format` `text` or `markdown` and `text` at most 200,000 characters; `404` `not_found` when the account has
no such resource. The host reads on demand (a star opened, a dashboard's contents feed) and keeps none of the text for
a `reference` provider.

### 4.6 `POST /v1/actions/invoke`

Body:

```json
{ "connection": {...}, "credential": "...", "requestId": "4b0d...", "action": "card.rename",
  "target": { "externalId": "card-1" }, "input": { "title": "..." }, "expectedRevision": "r3" }
```

- `requestId` (8-200 characters, `[A-Za-z0-9._:-]`) is the host's, recorded before the call is sent. A provider MUST
  apply a request id at most once: the same id with the same payload answers the first outcome again with
  `"replayed": true`; the same id with another payload is `409` `request_conflict`.
- Answer `{requestId, status, receipt?, target?, before?, after?, code?, reason?, replayed}`: `status` `applied` (with
  a `receipt` `{id, at, revision}`, and `before` and `after`, each an object of at most 4 KiB) or `rejected` (with a
  `code` such as `not_found` or `revision_conflict` and a `reason` to show). A rejected request is an outcome too, kept
  like an applied one.
- `expectedRevision`, when the action takes one, is the revision the page read: a provider MUST refuse the action
  (`rejected`, `revision_conflict`) when the resource has changed since.

### 4.7 `POST /v1/actions/get`

Body `{connection, credential, requestId}`. Answer `{"found": true, ...the outcome as 4.6 answered it}` or
`{"found": false, "requestId": "..."}`: whether that account's provider ever applied or refused that request id. The
host reads a request back when its answer was lost (a dropped connection, a timeout, a restart), and never sends an
action again to find out.

## 5. What the host promises a provider

- Calls only for connections a person connected and enabled, with only that connection's credential, and actions only
  while the connection allows them and a dashboard declared them and a person allowed edits on it.
- One request id per action a person asked for, recorded before it is sent and never reused for another payload.
- After a lost answer: a read-back (4.7) by the same request id; the outcome stays `unknown` until a read-back answers.
  A retry a person asks for sends the same request id again, so a provider that keeps its promise in 4.6 never applies
  it twice.
