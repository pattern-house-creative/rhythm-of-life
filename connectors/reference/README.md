# Reference board: a connector provider

A small provider that speaks protocol 1 of Rhythm's connector contract (`contracts/connectors/README.md`). It is
packaged and deployed apart from the engine, in its own container, so installing it, connecting its accounts and
upgrading it prove that a provider can be added to an install without rebuilding Rhythm. It holds fictional data only.

What it serves:

- two **accounts**, `board-alex` and `board-sam`, each with its own key, made with random keys the first time it
  starts. Both start with a card called `card-1`, so their resource ids collide on purpose;
- one **resource type**, `card` (provider id `reference-board`, stars of kind `note`), listed in pages, each with a
  revision and a short overview, and read as Markdown;
- one **action**, `card.rename`, which renames a card when its revision is still the one the page read. Each request
  id is applied at most once, and its outcome can be read back (`/v1/actions/get`), so a lost reply never renames a card
  twice. `card.rename` is also its own Undo.

No dependencies: `board.mjs` (the store, one JSON file in `/data`) and `server.mjs` (the HTTP side), Node's own modules
only.

## Install it on a Rhythm stack

From the repository root, with the stack running:

```sh
./rhythm connector install connectors/reference
```

That makes the host token (`deploy/compose/secrets/adapters/connector-reference_host_token`), builds and starts this
folder's compose project (`rhythm-connector-reference`) on the stack's internal network, and registers the provider with
Rhythm after checking its descriptor. Then print the board keys:

```sh
docker compose -p rhythm-connector-reference -f connectors/reference/compose.yaml exec connector-reference node accounts.mjs
```

and connect an account in the app: **Sources & settings → Connections → Reference board → Connect an account**, paste
one key, check it, and turn it on.

To upgrade, change `version` in `connector.json` and run the same install command again: the connections keep their
ids, accounts, cursors and history.

## Faults, for the recovery check

`touch /data/faults/drop-next-response` inside the container makes the next action apply and then close the connection
without an answer, as a dropped reply would:

```sh
docker compose -p rhythm-connector-reference -f connectors/reference/compose.yaml exec connector-reference \
  sh -c 'mkdir -p /data/faults && touch /data/faults/drop-next-response'
```

Rhythm then shows that change as unknown until it reads it back by its request id.

## Tests

```sh
node --test connectors/reference/server.test.mjs
```
