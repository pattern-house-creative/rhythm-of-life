# Agent work: tickets, dispatch and Agent Team

The hub for how Rhythm handles work done by coding agents. Each section links to the page that holds the detail.

## In one minute

A **ticket** is a work item in a Rhythm project. You approve one with **Good to go** on the Projects board. An agent
**claims** it (it becomes Active), reports what it did as it goes (**receipts**, with `report_work`), and sends one
**closing report** when the work is done (the ticket moves to Review). The ticket becomes **Done** when the work is
checked: by its lead, or by you under **Needs you** on Agent Team, as the project's rules say. Agents never set a ticket's
status in a lane; claims and reports move it.

With T3 Code connected, **dispatch** hands approved tickets to agents for you: an **orchestrator** gives each ticket to a
**lead**, the first lead of a project is its **project lead**, and a lead picks its own **workers**. Every launch picks a
model from your **model pool**. Without T3, a Claude Code or Codex session you run yourself can claim and report the same
way ([work hooks](../../harness/hooks/work-hooks.md)). Agent Team shows all of it on one page.

## The words

| Word | Means |
|---|---|
| ticket | a work item in a Rhythm project, with its state (Backlog, Ready, Active, Review, Done, Cancelled) |
| claim | who works a ticket now, by its label; it lasts two hours and is renewed while the work goes on |
| approval | Good to go on a ticket, given on the Projects board (or by a project's auto-approval rule); dispatch takes only approved tickets |
| lane | one branch and the tickets worked on it; it opens with the first claim that names the branch |
| receipt | what an agent reports with `report_work`: what was done, links, decisions, what it ruled out, what is left |
| closing report | the one receipt that hands a lane's work over for checking (`kind: "closing"`) |
| check | something a person must do or try, raised as a receipt (`kind: "check"`); it shows under Needs you with Mark completed and Didn't work |
| orchestrator | the T3 thread that gives approved tickets to leads and settles conflicts across projects |
| project lead | the first lead of a project; the project's other leads answer to it, and it settles conflicts inside the project |
| lead, worker | a lead holds a ticket and delegates its implementation to workers, each in a thread of its own |
| thread, turn | a T3 session, and one run of it |
| pool, target, reserve, pin | your ordered list of models (targets) for one T3; a reserve is used only when every other target is out; a pin on a ticket or a project names the target it runs on |
| session outside T3 | a Claude Code or Codex session a person runs, which claims and reports through the work hooks |

## Three layers

1. **Rhythm's core**: memories, projects and their capsules, and the permissions every reader has
   ([memory.md](memory.md)).
2. **Work**, for any agent: tickets, claims, approvals, lanes and receipts; status moves by evidence
   ([work-layer.md](work-layer.md)). An agent with Rhythm's tools can work a ticket with or without T3.
3. **T3 dispatch**, optional: the settings of each T3, leads, the orchestrator, the model pool, and the sessions Rhythm
   observes and controls ([dispatch.md](dispatch.md), [model-pool.md](model-pool.md),
   [agent-sessions.md](agent-sessions.md)).

## The tables

| Family | Table | Holds |
|---|---|---|
| work | `work_approvals` | each approval of a ticket: who gave it, the ticket's revision, the lead it was handed to, when it was withdrawn |
| work | `work_lanes` | each lane: its project, branch, tickets, threads and state |
| work | `work_receipts` | every receipt, closing report and check, with a check's answer |
| dispatch | `dispatch_settings` | one row per T3: mode, board, Good to go writes, brief, orchestrator, project rules, model pool, page settings |
| dispatch | `dispatch_leads` | each lead: its project, thread, state, and the project lead it answers to |
| dispatch | `dispatch_log` | dispatch's events, decisions and notices, the history of what it did |
| dispatch | `dispatch_claim_threads` | the T3 thread that made each dispatched claim, as Rhythm read it from T3 (its id only; migration 116) |
| models | `model_limits` | each usage limit: the target or instance, until when, and where the time came from |
| models | `model_moves` | each move of a thread from one target to another, and why |
| sessions | `agent_threads` | each T3 thread Rhythm observes |
| sessions | `agent_turns` | each turn of a thread |
| sessions | `agent_actions` | each action a person or dispatch asked of T3, once, with its outcome |
| hand-offs | `handoff_pickups` | who picked up a hand-off note, how, and until when |

## The flows

**One ticket, from Good to go to Done.** Good to go on Projects approves it ([work-layer.md](work-layer.md#approvals)).
Dispatch hands it to a lead of its project, which claims it on a branch: the lane opens and the ticket is Active
([dispatch.md](dispatch.md#leads)). Its worker reports receipts; the lead sends the closing report and the ticket moves
to Review. The lead verifies the work, and the ticket is Done; where the project's lead may not merge and deploy without
asking, Rhythm raises a ship check for you first ([work-layer.md](work-layer.md#verifying)).

**Lanes.** A lane is a branch and its tickets. A lane dispatch works holds tickets handed to a lead of its T3; a claim
from outside dispatch on its branch is refused. A lane closes when its closing report is checked and its branch merged
([work-layer.md](work-layer.md#lanes)).

**A question.** An agent that needs you asks in its own thread with its question tool and ends its turn. Agent Team shows
the question under Needs you, with each of its parts; you answer, and the thread carries on
([agent-team.md](agent-team.md#questions-in-a-thread)). Tickets that wait behind a lead's question say so.

**Out of usage.** A turn that stops on a usage limit marks its target out until the time T3 gives; the thread moves to the
next target of the pool and back when usage returns. When every target is out, work waits, and Agent Team shows until
when ([model-pool.md](model-pool.md)).

**A conflict.** A lead raises it with `dispatch_handoff` (op `escalate`); its project lead settles one inside the project
and the orchestrator one across projects (op `settle`). Agent Team lists each in Rhythm's words
([dispatch.md](dispatch.md#the-project-lead)).

**A session outside T3.** With the work hooks on, a session in a listed folder gets the project's brief when it starts,
claims with a label `Outside/<tag> - <agent>`, and is asked once to report after a turn that changed the code. Its
closing report raises a check for you under Needs you ([work-layer.md](work-layer.md#outside-t3)).

## Evidence moves status

| Evidence | Moves the ticket |
|---|---|
| a claim | Backlog or Ready → Active |
| a closing report | Active → Review |
| its lead's verified receipt, or your Mark completed on its check | Review → Done |
| a claim released, or run out, with no closing report | stays Active (Agent Team shows it), back to Ready once released |
| Undo, or Withdraw approval, on Projects | its approval withdrawn; a started ticket's lead stops and the ticket goes back to Ready |

A person can always set a ticket's status; an agent in a lane, or on an approved ticket, cannot.

## The pages

- **Projects** (starter version 5): each project's tickets in their lanes, milestones and the ideas inbox; **Good to go**
  and **Undo** on each card; **Close** on a card in Review that is yours to close, a milestone above all; a status menu on
  each card to set its status yourself, mark it Not needed or delete it, which first ends the work an agent has on it;
  **Add a note** on each card, a few lines in your own words added to the ticket, its lead told when dispatch has one;
  **Grill it** on a Backlog or Ready card no agent works and nobody approved, a T3 session that asks you about the
  ticket; a project's ship rule and its leads' pin ([agent-team.md](agent-team.md#projects)).
- **Agent Team** (starter version 16): the sky of your projects and agents, the same team as a tower of robots on its
  **Tower** tab (each lead in an office with its team beside it), **Needs you** (questions, checks, and the tickets in
  Review that are yours to close), hand-offs to pick up, and a **Models** tab with your pool and every
  usage limit ([agent-team.md](agent-team.md)).

## Operating it

| Job | Command |
|---|---|
| set a T3 up for dispatch | `rhythm dispatch configure --connection <id> --board <Projects dashboard id>`, then `rhythm dispatch resume` |
| let a page change ship, the lead pin and the pool | `rhythm dispatch configure --page-settings on` |
| pause or resume | `rhythm dispatch pause`, `rhythm dispatch resume` (or Pause dispatch on Agent Team) |
| a project's rules | `rhythm dispatch rules <project> --ship on --auto-approve task,bug --lead model:alpha --mode auto` |
| the pool and its limits | `rhythm dispatch pool set < pool.json`, `rhythm dispatch limits`, `rhythm dispatch limit <target> --until <time>` |
| what needs a person | `rhythm dispatch inbox`, `rhythm dispatch queue <project>` |
| a lead by hand | `rhythm dispatch appoint <ticket> --revision <n> --lead <thread> --source <reference>`, `rhythm dispatch end <lead> --reason <text>` |
| install the pages | `rhythm starter agents <dashboard id>`, `rhythm starter projects <dashboard id>` (`--replace` over a page you changed) |

The commands in full: [dispatch.md](dispatch.md#the-operators-commands), [model-pool.md](model-pool.md#the-operators-commands)
and [../../cli/README.md](../../cli/README.md).

## History

Before this design, dispatch was called pickup and kept 22 tables; migrations 102 to 109 moved what was worth keeping
onto the 12 and dropped the rest. Two old names are still refused with a pointer, as a running session or a stored
page could still send them: a claim labelled `T3 pickup/…` (the session is told to read Rhythm's newest message in its
thread and claim again as `T3 dispatch/…`) and a Good to go written to the `t3-work-pickup` log (the page is told to
install its new version; Undo of an entry written before still works). Every other old name is simply unknown.
