# Known limits

What this alpha does not do yet, and the risks worth knowing before you put your household's data in
it. Each item says what to do about it today. Nothing here is hidden behind a setting: it is how the
software stands.

## Before you rely on it

- **No outside security review.** The code has been reviewed by its authors only.
  [security.md](security.md) says what it protects and what it does not.
- **New installs start in household mode.** Anyone who can reach the app sees the household view until
  you enable Private workspaces and require sign-in. Decide who can reach your install before you expose
  it. [Security model](security.md#the-model-sign-in-at-home-the-network-is-still-the-gate)
- **Alpha upgrades may need care.** Database migrations only go forward. Take a backup before every
  upgrade (`./rhythm upgrade` does), and read the [changelog](../CHANGELOG.md) first.

## A public address for your AI

If you put `/mcp` on the internet (the Cloudflare recipe, or any other), know that:

- **Tokens created without an expiry stay valid until revoked.** Give each client its own token, use
  `--expires-at` for time-limited access, and check last use with `./rhythm token list`.
- **Set a role filter for a public MCP host.** Without an `engine.hostRoles` entry, any valid token
  can reach its own role's routes there. Allow only `harness` at the public AI hostname and have
  the proxy preserve that host. Keep app and plugin access on the internal engine name.
- **The write limit is off by default.** Set `engine.writeLimit: on` for any install with a public
  address ([security.md](security.md#the-write-limit)), and add a rate-limit rule at your edge
  (Cloudflare or your proxy).

## Memories

Only with `memory.tools: on`.

- **History keeps the last copy of each wording.** After 20 earlier versions, Rhythm can prune duplicate
  states in the same scope and hold status. Wording lost before this change can be recovered only from a backup.
- **The trash empties itself after 14 days.**
  The brief flags five or more memories forgotten by one AI connection within ten minutes during the last
  48 hours. It counts memories still in the trash that the reader can restore.

## Running it

- **App-facing proxies are trusted.** Cloudflare, Tailscale and Caddy relay the entire app on
  the `edge` network and can reach its unauthenticated facade. The OpenAI tunnel and Cloudflare's MCP-only setup have
  no shared network with the app. Postgres has its own `database` network, separate from every proxy.
- **Recovering after a failed migration needs a restore.** Upgrade stops the stack and prints the exact
  pre-upgrade snapshot command. Restoring disables prior tokens and undoes data written since the backup.
- **Schedule and copy backups off-site.** Configure the nightly job, preview retention, keep the
  password offline and run a [restore drill](backups.md#the-restore-drill). Doctor checks snapshot age
  and shared filesystems; separate filesystems can still share the same physical disk.
- **Images are built on your machine.** There are no published images yet, so `./rhythm upgrade --pull`
  has nothing to pull. Third-party image defaults are pinned by manifest digest ([../deploy/README.md](../deploy/README.md#pinned-images)).

## Connections

- **Deployment coverage is limited.** One installation runs Rhythm on TrueNAS SCALE, serves the
  app over a tailnet, and uses a Cloudflare tunnel for MCP with ChatGPT and Claude. The Cloudflare
  Access app-login example and the full install procedure on a fresh NAS still need end-to-end
  verification. Automated adapter checks use fakes and deployment checks render the Compose files.
- **The CareLink plugin is not published yet.** It is a separate, unofficial repository, and when it is out it can
  stop working whenever the vendor changes its service ([adapters/carelink.md](adapters/carelink.md)).
- **Connector providers are the operator's to install and remove.** `./rhythm connector install` runs on the host;
  there is no removal command yet (stop the provider's compose project by hand), a connection's own settings and project
  mappings are stored but not editable in the app, and the keys people enter in Connections are not in the backup: a
  restore onto a new machine asks for each again ([dev/connectors.md](dev/connectors.md)).
- **T3 sessions refresh each minute and report less than T3's own app.** T3's MCP event stream is not used; T3 does not
  report a session's reasoning effort over MCP (it shows as unknown); there is no resume for a stopped run (a message
  starts a new turn); a launch uses the T3 project's own default model, modes and checkout; and the sign-in is pasted
  back by hand, since T3 sends the browser to an address on this computer that nothing serves
  ([dev/agent-sessions.md](dev/agent-sessions.md)).
- **Dispatch is off until an operator turns it on.** The engine can hand approved tickets to a T3 lead and keep its
  workers' claims alive once an operator configures it and runs `rhythm dispatch resume`
  ([dev/dispatch.md](dev/dispatch.md#turning-it-on)). A withdrawn worker is stopped by its lead when the lead acts on
  Rhythm's message.
- **A usage limit is learned from a failed turn.** T3 reports no usage windows over MCP, so a target is known to be out
  once a followed thread stops on it (from T3's own notice, else its error's mark and words), and only then moved around
  ([dev/model-pool.md](dev/model-pool.md#limits)); a person can mark one out by hand on Agent Team's Models tab.
- **A question's optional parts need an answer on Agent Team.** It answers part by part and does not use T3's
  `required: false` or `initialAnswer`, so answer every part there or open the question in T3
  ([dev/agent-team.md](dev/agent-team.md#questions-in-a-thread)).
- **A session outside T3 is checked by you, and one without the work hook not at all.** Codex runs a work hook only after
  you trust it; a session with no work hook leaves Rhythm only the claims and receipts it chose to make, and its work is
  checked under Needs you only when its closing report says it is done ([../harness/hooks/work-hooks.md](../harness/hooks/work-hooks.md)).

## Not in this release

- **A release of the Android launcher.** Its source is in [apps/android-launcher](../apps/android-launcher/README.md)
  as a development build: you build a debug APK yourself, it has been used on one phone, and it cannot
  sign in through a front door that sends you to another site.
- **Signing in to the app** (`app.viewers`) is off by default, and so is `memory.scopes`: until both are on, everyone
  at the app sees the household view. Signing in is a session per browser or phone, opened with a one-time code; it is
  no login against strangers, and the network or an access proxy still decides who reaches the app
  ([security.md](security.md#signing-in)). A hosted front end has no sessions: with `required` it answers every data
  route `401`, with `on` it serves the household view.
