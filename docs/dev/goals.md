# Goals, charters and the grill

How Rhythm takes a project from a jotted idea to finished work without the agents drifting from what its owner wanted,
and with the owner's yes once per goal instead of once per ticket. This page is the design; each part links to the page
that holds its detail. It was built in seven pieces, migrations 130 and 132 to 137.

## In one minute

- **What:** the owner approves a goal instead of every ticket, and a project carries a charter that every agent reads.
- **Why:** approvals, checks and the grill used to work one ticket at a time, and a project's vision, its limits and its
  never-do rules were loose prose in its capsule that nothing checked work against.
- **Shape:** two halves that meet in one page. A **grill** interviews the owner about an idea and writes a **charter**.
  Rhythm reads the charter: it takes one yes per **goal**, lets the goal's lead write its own pieces, and has a fresh
  **checker** test the result against the goal and the rules.
- **Where the owner is needed:** the grill, its verdict, Good to go on a goal, closing it (with one question, Learn), and
  anything on the charter's Ask me when list. Nothing else stops for them.
- **What stays:** everything the work layer and dispatch do today. A piece is a ticket with its own approval, claim,
  lane and receipts, and its status moves by evidence ([work-layer.md](work-layer.md)).
- **Guard rails:** nothing about any business in the engine; a charter that works with no agent dispatch; nothing new on
  Home.

## The words

The work layer's words keep their meaning (ticket, lane, thread, turn, receipt; [agent-work.md](agent-work.md#the-words)).
These are added.

| Word | Means |
|---|---|
| vision | where the project ends up, and for whom. It never finishes |
| charter | one page per project: Vision, Goals, Non-goals, Hard rules, Tie-breakers, Ask me when |
| goal | one outcome on the way to the vision: a milestone with two to five done-lines. It finishes, and the owner closes it |
| done-line | one checkable sentence that says what a finished goal looks like |
| piece | a ticket inside a goal: listed by the grill, or written by the goal's lead naming the done-line it serves |
| non-goal | something the project will not do |
| hard rule | something that must never happen, with its reason |
| tie-breaker | which of two good things wins when they conflict |
| ask-me line | a case where an agent stops and asks the owner. Everything else is the agents' to decide |
| grill | the interview that turns an idea into a verdict and a charter |
| verdict | what the grill ends on: go, test first, park or drop |
| checker | a fresh agent that did none of the work and tests it against the goal and the charter |
| Learn | the question asked when the owner closes a goal: did this move you toward the vision? |

The roles stay as they are (orchestrator, project lead, lead, worker), with the checker added.

## The flow, end to end

1. **Idea.** The owner jots an idea into the ideas inbox on Projects.
2. **Grill it.** They start the grill on that idea, from the button or in a chat. It asks, they answer
   ([grill.md](grill.md#an-idea-from-the-ideas-inbox)).
3. **Verdict.** The grill says go, test first, park or drop. The owner decides, and may overrule it.
4. **Charter.** On a go, the grill asks how agents may work, writes the charter from the answers and names the first
   goal. The idea becomes a project ([grill.md](grill.md#saving-on-a-go)).
5. **Good to go on a goal.** The owner approves one goal: one yes for everything inside it
   ([dispatch.md](dispatch.md#goals)).
6. **The lead writes its pieces,** each naming the done-line it serves.
7. **The checker's first look** reads the pieces against the done-lines and the hard rules, before any work starts
   ([dispatch.md](dispatch.md#the-checker)).
8. **Build.** Workers do the pieces, and the lead checks each one, as for any ticket.
9. **The checker's second look** tests each done-line against the finished result.
10. **The owner closes the goal** with one line on what it delivered, and answers Learn
    ([dispatch.md](dispatch.md#closing-a-goal-the-learn-question)). The next goal starts at step 5.

Between steps 6 and 9 the owner is reached only for an ask-me line, a hard rule at risk, a done-line only a person can
test, or a lead and the checker that disagree, each as one card under Needs you on Agent Team.

## The charter

| Section | Holds | Rhythm uses it to |
|---|---|---|
| Vision | two to four sentences: where this ends up, and for whom | settle what no rule covers; the Learn step adds to it |
| Goals | each goal with its done-lines | take one yes per goal |
| Non-goals | what the project will not do | keep a piece that fits no goal from starting |
| Hard rules | a few never-do lines, each with its reason | tell every agent, word for word, from Rhythm's own copy |
| Tie-breakers | which of two good things wins | let agents choose without asking |
| Ask me when | the cases that stop for the owner | raise a card under Needs you |

A good line rules something out. A vision that would fit any project is not one; a done-line is one a stranger could
check from outside; a hard rule carries its reason, so an agent can apply it to a case nobody wrote down; a tie-breaker
names both sides. Nothing is pre-filled: no starter list and no template lines. Every line comes out of grilling the
owner's own idea.

The charter is a box of its own in the project's capsule, beside current state, decisions and open questions, with its
own size limit, so what changes weekly never squeezes it out ([grill.md](grill.md#the-charters-own-box)). Any connected AI
client reads it at the start of a conversation and can follow it: goals and the checker are what dispatch adds on top.

**Who may change it.** Only the owner's word changes a charter. A chat on a connection marked as speaking for the owner
may write it; any other connection, and every agent dispatch starts, only suggests, and the owner's one tap under Needs
you applies the stored words exactly. Every change is a version, the owner is told of it, and one tap undoes it
([security.md](../security.md#a-projects-charter)).

## The grill

It has three parts: worth doing (ends in the verdict), what it is for (Vision, Goals, Non-goals), and how agents may
work (Hard rules, Tie-breakers, Ask me when), the third asked only after a go. It keeps a picture of what is known,
believed and guessed, and asks next whatever would change the verdict most. Every question offers tap options, and the
owner can always answer in their own words; the grill brings ideas of its own to react to.

Its words are instructions Rhythm holds and hands to whichever chat asks ([grill.md](grill.md#how-a-client-gets-them-the-grill-tool)),
so every chat runs the same grill and the owner can edit what it asks. The engine runs no part of the interview: it knows
only that a grill ends in go, test first, park or drop. A drop is advice the owner may overrule; test first hands them
the cheapest test as one dated task; park and drop keep the idea with its reason and a "bring it back if" line, and
nothing is deleted. Each verdict is a decision with a date, and on that date the idea asks how it turned out, so the
owner sees over time how often the grill was right, too harsh or too soft.

## Goals in dispatch

- **A goal is a milestone with done-lines.** No new kind of record: two to five done-lines under a "Done-lines" heading
  make a milestone a goal.
- **One Good to go covers it.** Each piece gets an approval record of its own (source `goal`), so claims, lanes,
  receipts, verification and the ship rule treat it like any ticket.
- **The lead writes the rest,** only inside the goal it leads, each piece naming its done-line. A piece naming none is not
  started and waits under Filed by agents. A piece tagged `owner-decision` waits for the owner while the rest goes on.
- **The hard rules ride word for word** in each lead's brief and wake, and in what a worker is given, from Rhythm's own
  copy of the charter and never from a lead's summary.
- **The checker looks twice:** at the lead's pieces before any starts, and at the finished goal before it comes to the
  owner. What the team can fix goes back to the lead; what is the owner's (a hard rule, an ask-me line, a done-line only a
  person can test, a lead that disagrees) is one card under Needs you. The owner reads every finding afterwards in the
  goal's report on Projects.
- **Stopping:** the owner stops a goal on Projects at any time. There is no budget: the done-lines are the brake.

## Closing a goal: Learn

When the owner closes a goal whose project has a charter, beside the one line on what it delivered they are asked one
more question: **Did this move you toward the vision?** Yes, Partly, No or Too soon to tell, with one optional line. It
is one tap.

- **A no or a partly** becomes a suggested change of the charter: the charter's words with one dated line at the end of
  its Vision, saying what the owner answered and their line. It waits under Needs you beside any other charter
  suggestion, and goes in only when the owner taps Apply. The engine judges nothing: the line is the owner's own answer,
  written down; where to take the project next stays the owner's to decide.
- **Too soon to tell** asks again on a later day, as a verdict's look-back does, twice at most; the question then waits
  under Needs you on Agent Team, where the owner taps, and on the goal's card on Projects.
- **Where it is asked.** Close under Yours to close on Agent Team asks it, where a finished goal reaches the owner, and
  so does Projects' Close. A goal closed without it, by an older page, waits under Needs you with the same four answers.
- **Only the owner's answer counts.** The database refuses any login but the app's, so an AI client cannot answer it for
  them.
- **A project with no charter** closes its goals exactly as before, with no question.

The detail: [dispatch.md](dispatch.md#closing-a-goal-the-learn-question), Agent Team in
[agent-team.md](agent-team.md#yours-to-close), and Projects in [agent-team.md](agent-team.md#closing-a-goal-and-learn).

## Adding to a project later

A project keeps its charter. Adding to it is another trip round the same loop, not a new start.

| What is added | How |
|---|---|
| One small thing | a ticket: Grill it if wanted, then Good to go. Exactly as for any ticket |
| A feature of several pieces | a new goal under the same charter: the grill reads the charter and asks only for the goal's done-lines and anything new for the Ask me when list. Then Good to go on the goal |
| Something the vision or the non-goals rule out | the grill says so. It is either a change to the charter, with the owner's yes, or a new idea of its own in the ideas inbox |

A project with no charter keeps working exactly as before: tickets, milestones, Good to go on each ticket, the lead's
check. It gets a charter when the owner grills the project, starting from what its capsule already says.

## Bugs

A bug restores something that was promised, so it needs no goal. It says what it broke: a goal's done-line, or something
that used to work; something nothing ever promised is a piece or a goal. A bug in the work of the goal being built is the
lead's to fix, as rework or a new piece. One an agent hits elsewhere is filed with its evidence, as before. One the owner
reports from the app, or through a connection marked as speaking for them, is approved by the report
([dispatch.md](dispatch.md#a-bug-a-person-reports)). One found after a goal is closed is a new bug, and the goal stays
closed. The hard rules and the Ask me when list apply to every fix.

## What stays, and what bends

Nothing the work layer and dispatch do is removed: a goal is a layer on top, and the path of one ticket is unchanged.
Four rules bend, on purpose:

| The rule | Becomes |
|---|---|
| A milestone is never approved or handed to a lead | a goal can be given Good to go |
| A lead never adds to the plan | a lead writes pieces, only inside an approved goal, each naming a done-line |
| Three roles: orchestrator, lead, worker | a fourth, the checker |
| Any AI client can edit the words in a capsule slot | a charter takes only a suggestion from a connection that does not speak for the owner |

## Guard rails

- **Nothing about any business in the engine.** What a grill asks about a business idea is words in its instructions,
  which the owner can edit; an install that never has one gets a grill that asks about whatever its instructions say.
- **The charter works with no agent dispatch.** Any connected AI client reads it and follows it.
- **Nothing new on Home.** All of it lives in Projects and under Needs you on Agent Team. The Learn answer, its date and
  its suggestion add no memory, nothing due and no loop; only Apply changes the charter itself.

## Risks

- **Two ways to approve.** A ticket belongs to at most one goal, and a ticket in no goal is approved alone.
- **Vague done-lines** make both looks worth nothing: the grill makes each one checkable before it saves the goal.
- **The chat route.** The engine cannot tell whether the owner asked a marked chat to change the charter; they are told
  of every change and can undo it.
- **Between the two looks** the lead still grades its own pieces; the second look tests the whole result.
- **No budget.** A goal that never finishes is stopped only by the owner.
- **Cost.** Each goal adds two checker runs.

## Out of scope

A grill for onboarding someone else's project, budgets of any kind, a starter list or template for the charter, and
usage or cost reporting per goal.
