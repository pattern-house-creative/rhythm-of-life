# docs

Start with the repository's [README](../README.md): what Rhythm of Life is, what you can ask your AI to do with it, and
the two commands that install it.

## If you are new

1. [operations.md](operations.md#a-first-walk-on-sample-data-only): a first walk on fictional sample data, from the
   install to a backup and an upgrade. It needs Docker and no account anywhere.
2. [../harness/README.md](../harness/README.md): connect ChatGPT, Claude or another MCP client, then set up the daily
   insight.
3. [known-limits.md](known-limits.md) and [security.md](security.md): read both before you put your own data in, or
   reach the install from another device. This is an alpha with no outside security review.

## Running an install

- [../cli/README.md](../cli/README.md): every `rhythm` command (`init`, `up`, `connect`, `doctor`, `token`,
  `backup`, `restore`, `upgrade`) and what it runs underneath.
- [operations.md](operations.md): the operator's guide: a first walk on sample data, every setting that is off until you
  turn it on, the connectors that need an outside account, schedules, limits, freshness and privacy opt-ins.
- [configuration.md](configuration.md): `rhythm.yaml`, `.env`, secret files and their owners.
- [security.md](security.md): the no-login model, what is exposed by default, tokens and roles, what never to expose.
- [models.md](models.md): every model and its job (search, titles, your AI client), and how to see each one's state.
- [backups.md](backups.md): encrypted backups, an offline copy of the password, the restore drill, recovering.
- [known-limits.md](known-limits.md): what this alpha does not do yet, and the risks to know about before you rely on it.
- [../deploy/compose/README.md](../deploy/compose/README.md): the compose files, networks and profiles.
- [../deploy/exposure/README.md](../deploy/exposure/README.md): reaching it from other devices
  ([Tailscale](../deploy/exposure/tailscale/README.md), [Cloudflare](../deploy/exposure/cloudflare/README.md),
  [a reverse proxy](../deploy/exposure/reverse-proxy/README.md), [the OpenAI tunnel for
  ChatGPT](../deploy/exposure/openai-tunnel/README.md)).
- [../deploy/truenas/README.md](../deploy/truenas/README.md): TrueNAS SCALE as a custom app.
- [../deploy/vercel/README.md](../deploy/vercel/README.md): the app on a hosted front end (optional).
- [../apps/android-launcher/README.md](../apps/android-launcher/README.md): an Android Home screen with dashboard
  previews beside your apps (optional; a development build you compile yourself).

## Adapters

One page per adapter: what it does, what to set up first, its settings and limits.

- No account needed, on in the example settings (`rhythm init` turns on csv and documents, and notes when given
  `--notes <folder>`): [notes](adapters/notes.md), [csv](adapters/csv.md), [documents](adapters/documents.md).
- Optional: [nightscout](adapters/nightscout.md), [garmin](adapters/garmin.md), [drive](adapters/drive.md),
  [second-brain](adapters/second-brain.md), [titles](adapters/titles.md), [calendar](adapters/calendar.md).
- Exposure: [tailscale](adapters/tailscale.md), [cloudflare](adapters/cloudflare.md),
  [openai-tunnel](adapters/openai-tunnel.md).
- The [CareLink plugin](adapters/carelink.md): a separate, optional, unofficial plugin; not published yet.

## Your AI

- [../harness/README.md](../harness/README.md): connecting an MCP client with its own token
  ([ChatGPT](../harness/chatgpt/README.md), [Claude and other MCP clients](../harness/generic-mcp/README.md)) and
  the [daily insight template](../harness/chatgpt/daily-insight.md).
- [../harness/hooks/README.md](../harness/hooks/README.md): session hooks for coding agents, off until you install them.

## Contributors

- [../CONTRIBUTING.md](../CONTRIBUTING.md): making a change: what you need, the checks to run, the content rules.
- [dev/conventions.md](dev/conventions.md): for maintainers: branches, the shared commit identity, the private scrub patterns, releases.
- [dev/importing.md](dev/importing.md): how code from the private version comes in.
- [dev/engine.md](dev/engine.md): the engine's services, roles, tools, scheduler and adapters.
- [dev/adapters.md](dev/adapters.md): writing an adapter.
- [dev/connectors.md](dev/connectors.md): the connector host: providers installed apart from the engine, connections,
  actions recorded before they are sent, and health apart from data age ([the protocol](../contracts/connectors/README.md),
  [the reference provider](../connectors/reference/README.md)).
- [dev/migration-compat.md](dev/migration-compat.md): migration checksums and an existing install's overlay.
- [dev/connection-ideas.md](dev/connection-ideas.md): ways the map could find more links, kept for later.
- [dev/screens.md](dev/screens.md): live screens, the contract between the engine, the app and the docs.
- [dev/sky-selection.md](dev/sky-selection.md): which stars the sky shows and names, rule by rule, and how to tell a
  missing star from an unnamed or off-screen one. [dev/performance.md](dev/performance.md): the scripts that measure
  the web app, its API and the Android launcher.
- [dev/studio.md](dev/studio.md): Studio, an AI client drafting a dashboard live on one screen before it is saved.
- [dev/agent-work.md](dev/agent-work.md): agent work, the hub: the words, the tables, the flows and the
  commands. Then [dev/work-layer.md](dev/work-layer.md) (tickets, approvals, lanes, receipts and status by evidence),
  [dev/dispatch.md](dev/dispatch.md) (Rhythm handing approved tickets to leads in T3), [dev/model-pool.md](dev/model-pool.md)
  (the pool every launch and move picks from), [dev/agent-team.md](dev/agent-team.md) (the Agent Team and Projects
  pages), [dev/agent-sessions.md](dev/agent-sessions.md) (T3 sessions and their controls) and
  [../harness/hooks/work-hooks.md](../harness/hooks/work-hooks.md) (sessions you run outside T3).
- [dev/design-system.md](dev/design-system.md): the app's design tokens (palette, type, space, focus, touch, motion), the
  frame Rhythm draws around a dashboard and what its author owns, and the launcher's matching names.
- [dev/rhythm-sky-watch-face.md](dev/rhythm-sky-watch-face.md): the design of Rhythm Sky, a watch face for a round
  64-colour Garmin screen (time, glucose with its trend and age, heart rate, battery), with an exact-size
  [mockup](dev/rhythm-sky-watch-face-mockup.html) that checks its own layout. The
  [Fenix 6X Pro guide](../apps/connect-iq/README.md) covers installation, updates, relay setup and
  combined tests for Sky, Daily, Training and Glucose Now.
- [dev/second-brain-parity/](dev/second-brain-parity/README.md): the design notes of the memory and search work: measurements, rules and verdicts.
- [dev/memory.md](dev/memory.md): memory scopes, identity and ownership: who may read and change what once memories can
  be private, the `memory.scopes` switch, what each read path filters, and who owns each record.
- [dev/family-accounts.md](dev/family-accounts.md): the family accounts audit: what exists for per-person sign-in,
  Private and Household spaces and a locked vault, the threat model, the design choices and the checks for each access level.
- [../contracts/README.md](../contracts/README.md): the app, MCP, adapter and plugin contracts, with JSON Schemas and
  fictional fixtures.
- [../app/server/README.md](../app/server/README.md): the app's server facade.
