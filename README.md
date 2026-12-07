# Rhythm of Life

Rhythm of Life is a self-hosted workspace for household notes, documents, data and projects.
When something needs a repair, you can find the manual, look up what you decided last time and
give your assistant a ticket for the next step. A shared home screen shows your
dashboards and a map of how your notes and sources connect.

The web app runs on your computer. You can explore it on your own, or connect an assistant such
as ChatGPT or Claude through the Model Context Protocol (MCP).

[Try the alpha locally](#quick-start) · [Work on a project](#your-first-project) · [Connect your AI](#connect-your-ai)

![Rhythm’s fictional demo home screen shows a step chart, a training dashboard and a daily insight beside a map of linked notes and projects.](docs/images/home-desktop.png)

## Quick start

For a first install, use Git and Docker with Compose 2.20 or later. The commands below build the
tagged alpha on your machine. During setup, keep the local-only address and choose the fictional
demo data and starter workspace. The demo works without an AI account.

```sh
git clone --branch v0.1.0-alpha.6 https://github.com/pattern-house-creative/rhythm-of-life.git
cd rhythm-of-life
./rhythm init
./rhythm up
```

In Windows PowerShell, run `.\rhythm.ps1 init` and `.\rhythm.ps1 up` after cloning.
Open the app address printed by `up` (normally `http://127.0.0.1:8080`). Try **Week at a glance**,
then select a star on the map to explore what it’s linked to. Run `./rhythm doctor` to check
the install. The walkthrough includes sample notes, a PDF and a CSV you can import. [First walk on sample data](docs/operations.md#a-first-walk-on-sample-data-only)

## Your first project

Open **Settings → Dashboards → Projects**. The starter includes an Ideas inbox and a project called
`first-project`. Each project can keep a short brief, called a *capsule*, with its current state,
decisions and open questions. A connected assistant can read that brief at the start of a new
conversation. [Starter workspace](harness/starter-workspace.md)

If you imported the sample boiler manual, try asking your agent to create a Ready ticket in
`first-project` to draft a service checklist and link back to the manual. The agent can claim
the ticket and record its result. Open **Agents** for Agent Team, where **Needs you** shows
questions and checks that need a person. When an agent works on a branch, its closing report
sends the ticket to Review with the evidence. [How agent work fits together](docs/dev/agent-work.md)

You can work with a connected agent directly. For automatic assignment, connect T3 Code, map the
project and enable dispatch. On the configured Projects board, **Good to go** approves a ticket
for dispatch. Turn on **Allow edits** for the board to use its controls. [Dispatch setup](docs/dev/dispatch.md#turning-it-on)

## What you can ask your AI

| Try asking | What Rhythm provides |
| --- | --- |
| “Find the boiler manual and show me the servicing instructions.” | Search across imported notes and documents, then open the matching source to check the answer. |
| “Make a dashboard of this week’s steps and show it on the kitchen screen.” | Your assistant saves a dashboard and sends it to a named screen where Rhythm is open. The saved page reads fresh data on refresh without another AI call. |
| “Remember why we chose this repair and find that decision next time.” | With memory tools enabled, your assistant can save a decision in a project. Another connected client with access can look it up later. |
| “Tell me when there’s something worth noticing in my notes or readings.” | An assistant with a scheduler can run the [daily insight prompt](harness/chatgpt/daily-insight.md), save a finding with its sources, or record a quiet day. |

Start with local Markdown notes, PDFs or CSV readings. A local search model helps find related text
even when it uses different words. Optional adapters can bring in Google Drive documents, calendar
events or device readings. Health readings are for information only. Use your device and care team
for treatment decisions. [Data sources](docs/README.md#adapters) · [Search models](docs/models.md)

## Connect your AI

`up` prints the MCP address (normally `http://127.0.0.1:8181/mcp`) and the path to the first
client’s token file. A client on that computer can use Streamable HTTP with the token as a bearer
credential. Give each additional client its own revocable token. A hosted client needs a route to
the engine. Follow the guide for your client before exposing anything. [Claude and other MCP clients](harness/generic-mcp/README.md) · [Hosted ChatGPT](harness/chatgpt/README.md)

With the local search model ready, the base connection lists 29 tools (30 with `engine.recall: on`).
It offers 41 more with `memory.tools: on`, which starter workspace setup enables. [Memory tools](harness/memory.md)

## Before you rely on it

- **Access.** New installs start in Household mode. Anyone who can reach the app can read that shared view. Enable per-person workspaces and require sign-in to give each adult a Private workspace. Guests can see a dashboard when its owner shares it with them and the guest door is configured. Keep the app local or use a protected route such as a private tailnet. This alpha has had no outside security review. [Security](docs/security.md) · [Remote access](deploy/exposure/README.md)
- **AI privacy.** The database and imported files live on your machine. When a hosted assistant reads a document, its provider receives the content the assistant reads. Choose which clients get access. A dashboard that changes a log needs a person to enable **Allow edits** for that page. [Security and permissions](docs/security.md)
- **Recovery.** Alpha database migrations run forward. Keep an off-machine copy of your encrypted backups and an offline copy of the backup password. Try a restore before relying on it. [Backup and restore](docs/backups.md) · [Known limits](docs/known-limits.md)

## Documentation

| If you want to… | Read |
| --- | --- |
| Add a source or run an install | [Documentation index](docs/README.md) · [Configuration](docs/configuration.md) · [CLI commands](cli/README.md) |
| Put dashboard previews on your Android home screen or see a daily insight on your Fenix 6X Pro | [Android launcher](apps/android-launcher/README.md) · [Garmin watch apps](apps/connect-iq/README.md) |
| Understand how the browser app, engine and database fit together | [App server](app/server/README.md) · [Engine](docs/dev/engine.md) · [API contracts](contracts/README.md) |
| Contribute or report a security issue privately | [Contributing](CONTRIBUTING.md) · [Code of conduct](CODE_OF_CONDUCT.md) · [Security reporting](SECURITY.md) |
| Check a release or its licence | [Changelog](CHANGELOG.md) · [Apache License 2.0](LICENSE) · [Notices](NOTICE) · [Third-party licences](docs/licenses/README.md) |
