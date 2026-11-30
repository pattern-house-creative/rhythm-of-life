# Work hooks

A Claude Code or Codex session you run on your own computer, in a folder you switched on, gets a short **brief** from
Rhythm when it starts: which Rhythm project the folder is, the label to claim under, the open tickets on the current
branch and how to report. At the end of a turn that changed the code while the session holds a claim and reported
nothing since, it is **asked once** to report. Its claims and receipts land where every agent's do, and Agent Team shows
them beside the work dispatch runs in T3.

Nothing here runs by itself. The hooks are off until you write a settings file saying so, per computer and per folder,
and paste two entries into each client's settings. They are a second kind of hook beside the [capture hooks](README.md),
which they do not change.

## What they do, and never do

| When | What the hook does | Network |
|---|---|---|
| A session starts (`SessionStart`) | In a listed folder, outside T3: asks Rhythm for the project's open lane on the branch and this session's own claims, and gives the session the brief | one `POST /work-hook` |
| A turn ends (`Stop`) | When the checkout changed since the last turn's end, the session holds a claim and no receipt came since: asks the session once to report | one `POST /work-hook`, or none |

- **It never blocks or ends a session.** It exits 0 whatever happens and has ten seconds at most. Rhythm unreachable at the
  start: one line saying so. At a turn's end: nothing.
- **It asks at most once per turn, and never twice in a row.** The stop right after an ask never asks, whatever the client
  sends, and a turn that only talked or read is never asked about.
- **It reads no transcript.** "A turn that did real work" is a turn after which the git checkout differs: another commit, a
  changed, added, deleted or renamed file, or a changed untracked file. No git: never asked.
- **It is silent in every thread T3 runs**, dispatch's leads and workers and your own T3 threads alike (`T3CODE_THREAD_ID`
  is set there, also in a terminal T3 opened; for Codex, also T3's originator variable). Dispatch briefs its own agents, and
  every T3 thread is on Agent Team already. Your own sessions inside T3 get no brief and no nudge: that would be a later
  change.
- **It never launches, messages, stops or moves a session.** Rhythm keeps no record of sessions: only the claims and
  receipts the session makes.
- **It never installs itself** and never edits a client's settings. You paste the entries, or you don't.

### The label, and who checks the work

A session is known to Rhythm only by the label its brief gives it: `Outside/<tag> - Claude Code` or `Outside/<tag> - Codex`,
where the tag is the first 8 hex characters of a hash of the client's session id (the id itself never leaves the computer).
A resumed session keeps its tag. In Claude Code `/clear` starts a new session id, so the session after it has a new tag:
claims made before it show as another session's until they run out (two hours) or a person releases them.

A session needs no approval to claim a ticket. Rhythm refuses a claim only where it would collide with dispatch: a ticket
dispatch has ever handed to a lead in T3, or the branch of a lane that holds such a ticket. A lane where only your own
sessions work stays yours, whatever T3 session also sits on its branch. With no lead to verify outside work, **you check
it**: when the session reports its work closed, a check shows under **Needs you** on Agent Team ("Check the work on branch
…, merge it if that is still to do, then mark this completed."), and **Mark completed** makes the tickets Done; it says how
many moved, since a ticket closed again since is left for the newer check. If the work is not right, don't press it: have
a session claim the ticket again (it is in Review), rework it on the same branch and report closing again, which raises a
new check in place of the old one. A claim that runs out with its ticket Active stays Active; Agent
Team's timeline and the next session's brief on that branch say so.

## The token

The work hook has a token of its own, role `work-hook`. It reaches one route, `POST /work-hook`, and nothing else: no
tool, no memory, no write. Through it the hook reads, for one project slug and one branch, the open lane's tickets (ids,
first lines and states; no title for a ticket held for review), the live claims of one session's tag and how many receipts
it reported. **It reads any project it names**, so anyone holding it can see what a Projects board shows of every project:
keep it as you keep a reader token, in a file only you can read, outside any repository. The capture token is a different
token and stays write-only.

Make it on the engine's host:

```sh
./rhythm token create laptop --role work-hook            # household view
./rhythm token create laptop --role work-hook --person <id>   # reads as that person once memory scopes are on
```

It is written to `secrets/work-hook_laptop_token` and shown to no one; `rhythm token list` lists it (`reads work briefs`),
`rhythm token revoke laptop` refuses it at once. Copy the file to your computer into a private folder, never through a
terminal's output. The engine needs `memory.tools: on` and `memory.work: on` in `rhythm.yaml`: with work items off, the
route is no route (`404`).

### How your computer reaches the engine

The hook calls `<engineUrl>/work-hook` on the engine's one port, which no recipe in `deploy/exposure/` routes. Use the
address your computer already reaches the engine by: an address on your home network or tailnet, with that host name in
`engine.allowedHosts` (and, if your install uses `engine.hostRoles`, `work-hook` among that host's roles). `http://` is
allowed only to this computer unless you set `allowPlainHttp: true`, which sends the token unencrypted on your network;
`https://` needs nothing else.

## Set it up

Node 22 or later, on the `PATH` your clients' hooks see.

**1. Copy the hook files to a folder of their own** that you update by copying the files over: for example
`~/.config/rhythm/hooks/`, holding everything in `harness/hooks/` (`rhythm-work-hook.mjs`, `work.mjs`, `core.mjs`,
`agents.mjs` and the rest). Then a branch switch in a development checkout never takes the hook away from under a session,
and the entries below never change.

**2. Write the settings file**, `~/.config/rhythm/work-hooks.json` (`RHYTHM_WORK_HOOK_CONFIG` names another), from
[examples/work-hooks.config.example.json](examples/work-hooks.config.example.json):

| Setting | Means |
|---|---|
| `work` | `"on"`, exactly, or the hook does nothing |
| `folders` | full paths, each to a project's slug, 1 to 50. A session is looked at only in or under one; the project is the deepest listed folder holding it. On Windows a path may use backslashes (`"C:\\code\\demo-app"` in JSON) or forward slashes, and matches in any case |
| `tokenFile` | full path to the work-hook token's file |
| `engineUrl` | the engine (default `http://127.0.0.1:8181`); the hook always calls `/work-hook` on it |
| `allowPlainHttp` | `true` to allow `http://` past this computer |
| `nudge` | `"off"` keeps the brief and never asks at a turn's end; default `"on"` |

Any wrong value turns the hook off, with one line on the client's stderr.

**3. Check it:** `node ~/.config/rhythm/hooks/rhythm-work-hook.mjs check` prints the settings it read, each folder and its
project, whether the token's file can be read, for each project whether the engine knows it (`project known`), the project,
branch and label for the folder you run it in, and the hook's last decision. It never prints the token or a title. `brief
[--agent codex]` prints what a session started in the current folder would be told now (with the test tag `00000000`).

**4. Paste the two entries into each client's settings.**

### Claude Code

Each Claude account has its own settings: `~/.claude/settings.json`, or `settings.json` in the folder `CLAUDE_CONFIG_DIR`
names. Add the entries of [examples/claude-code.work.settings.example.json](examples/claude-code.work.settings.example.json)
to the accounts you want it in (beside the capture hook's, if you have those). They name the program and its arguments
apart (`command` `node`, `args`), so Claude Code starts Node with no shell and the path may hold spaces and backslashes as
it is. On Windows, in JSON:

```json
"hooks": [{ "type": "command", "command": "node",
  "args": ["D:\\Tools\\Rhythm hooks\\rhythm-work-hook.mjs", "--agent", "claude-code"], "timeout": 15 }]
```

The same in one line, run by Claude Code's shell (Git Bash on Windows), needs the path in double quotes; forward slashes
work there too:

```json
"hooks": [{ "type": "command", "command": "node \"D:/Tools/Rhythm hooks/rhythm-work-hook.mjs\" --agent claude-code", "timeout": 15 }]
```

For one run only, `claude --settings <a file holding the two entries>` adds them without touching the account's settings.
An interactive session in a folder whose workspace trust you have not accepted runs no hooks.

### Codex

Codex's user hooks are in `~/.codex/hooks.json` (`%USERPROFILE%\.codex\hooks.json` on Windows, or `$CODEX_HOME/hooks.json`).
Add the entries of [examples/codex.work.hooks.example.json](examples/codex.work.hooks.example.json). Codex runs the command
in a shell. On Windows, Codex 0.171 runs it through PowerShell (`pwsh -NoProfile -Command <the command>`), where a path
with a space works in double quotes and backslashes are kept, and it runs an entry's `commandWindows`, when the entry has
one, in place of `command`. Still put the hook files in a folder whose path holds no space and write it with forward
slashes and no quotes: that one form is read the same by PowerShell, `cmd.exe` and Git Bash, so it keeps working whatever
shell a later Codex starts.

```json
"hooks": [{ "type": "command", "command": "node C:/rhythm-hooks/rhythm-work-hook.mjs --agent codex", "timeout": 15 }]
```

After trusting the entries, start a session in a listed folder and see `work-hooks-last.json` change: that proves your
Codex runs them. A session asked to quote its brief may answer that it has none, since a model can keep its developer
context to itself: ask it instead which label it would claim a ticket with.

Then start Codex, open `/hooks`, review and **trust both work entries**. Codex runs a hook you added only after you trust
it, and keeps that trust by the entry's own definition (its event, matcher, command and timeout): **never edit those two
entries afterwards**, not the command, not the timeout, not their event, or Codex skips them until you trust them again.
Everything that may change lives in the hook's files and in `work-hooks.json`: a new version of the files is copied over
the old ones in their folder and keeps the trusted entries. The command never gains an argument; new behaviour gets a
setting in `work-hooks.json`.

### Per run and per folder

Per folder: the `folders` map. Per run: `RHYTHM_WORK_HOOK=off` in the client's environment.

## What it says

The brief, at the start of a new session (and after `/clear`, a fork or a compaction):

```text
Rhythm work brief (from the work hook, not from the person). This folder is Rhythm project demo-app, on branch feat-x.
To work a ticket of this project in this session:
1. Claim it first: claim_work with its id, expected_revision (the revision you read), label "Outside/3f9a12c0 - Claude Code" and branch "feat-x". Keep the claim_id it answers.
2. Report as you go with report_work under that claim: kind receipt for each real step (outcome, links, decisions, ruled_out, remaining).
3. When the ticket's work is done, report kind closing once. It moves the ticket to Review and ends your claim, and the owner checks the work under Needs you. Do not verify your own work.
4. A claim lasts two hours: renew it with claim_work and your claim_id. If you stop before the work is done, release it with release_work.
Never set a ticket's status with update_work. Never claim a ticket another claim holds. Rhythm refuses a claim on a ticket its dispatch has handed to a lead in T3.
Open work on branch feat-x:
- 5b1c2d3e-… "DEMO: add the export button": Active, claimed by this session until 14:05.
If your first message is from Rhythm dispatch, ignore this brief and follow that one.
```

A resumed session is told only the claims it still holds. At a turn's end, when it asks:

```text
Rhythm work hook: this turn changed the code on branch feat-x while this session holds 5b1c2d3e-… "DEMO: add the export button", and no receipt has been reported since. Report it now with report_work under that claim: kind receipt for what this turn did, or kind closing if the ticket's work is done. If this turn's work was not for that ticket, say so in one line instead. Then end your turn: Rhythm asks once per turn.
```

When something is wrong, the session is told one line instead of a brief, and `check` says why:

| The session is told | What to do |
|---|---|
| Rhythm could not be reached | the engine is down, or `engineUrl` is not its address from this computer |
| Rhythm refused this hook's token | the token was revoked, expired, or is not a work-hook token: make one |
| this folder is switched on for project …, which Rhythm does not know | the slug in `folders` names no project you read |
| work items are off in Rhythm | set `memory.work: on` (and `memory.tools: on`) in `rhythm.yaml` |

The hook's last decision is in `work-hooks-last.json` beside the settings file, `{at, event, agent, decision, recent}`
(`recent`: the last ten decisions, newest last), with no text and no ids: `brief`, `resume`, `silent-resume` (resumed, no claim held), `silent-off`, `silent-folder`, `silent-t3`,
`unreachable`, `refused`, `work-off`, `unknown-project`, `asked` or `quiet`. Each session's own state is in
`work-hooks-state/` (the fingerprint of the checkout at the last turn's end, the count of its receipts, whether it holds a
claim and whether it was just asked), deleted after two weeks.

## Turn it off, or remove it

- Off for good: set `work` to anything but `"on"`, or delete `work-hooks.json`.
- Remove everything: take the two entries out of each Claude account's settings and out of Codex's `hooks.json`; delete
  `work-hooks.json`, `work-hooks-state/`, `work-hooks-last.json` and the token's file; then `rhythm token revoke <name>` on
  the engine's host. Claims and receipts already made stay as history, like any other.
