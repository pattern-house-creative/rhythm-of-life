using System.Text.Json.Nodes;
using Knowledge.Cli;
using Knowledge.Connectors;
using Knowledge.Relationships;

namespace Knowledge.Tests;

// A person's own change of a ticket on Projects (docs/dev/agent-team.md, Projects; migration 112), through the starter
// page's declared write status with Allow edits on, as the page sends it: the card says beforehand what a change ends (a
// lead's work, a session's claim, a check under Needs you, an approval never handed), and the change ends exactly that in
// the same transaction: the lead told once, the claim ended, the checks closed as superseded, then the state set as the app
// with who and why in history; Delete ends the same and puts the ticket in the trash, which Memories brings back. Only the
// app's login, at the revision the page read. After each change one more read, and two more passes with a fresh
// observation, move nothing else: no second notice, no relaunch. Every project, ticket and person is made up.
public sealed partial class DispatchTests
{
    static JsonObject StatusOf(JsonObject card) => (JsonObject)card["work"]!["status"]!;

    static string[] Ends(JsonObject status) => [.. status["ends"]!.AsArray().Select(e => (string)e!)];

    async Task<string> StatusRefused(DashboardWriter writer, Stack s, (Guid Id, int Version) page, object change) =>
        (await Assert.ThrowsAsync<DashboardWriteRefused>(() => Send(writer, s, page, "status", change))).Message;

    async Task<string?> Assignee(Guid item) =>
        (string?)await MemoryRows.Scalar(fixture.Source, "SELECT assignee_label FROM memory_work WHERE memory_id=@i", ("i", item));

    // The newest history row of a kind on a ticket: channel|client|detail.
    async Task<string?> History(Guid item, string evt, string detail) => (string?)await MemoryRows.Scalar(fixture.Source,
        $"SELECT channel||'|'||client||'|'||coalesce(detail->>'{detail}','') FROM memory_events WHERE memory_id=@m AND event=@e ORDER BY id DESC LIMIT 1",
        ("m", item), ("e", evt));

    async Task<long> InForce(Guid item) => await Count("SELECT count(*) FROM work_approvals WHERE ticket=@i AND withdrawn_at IS NULL", ("i", item));
    async Task<long> Claims(Guid item) => await Count("SELECT count(*) FROM memory_work_claims WHERE memory_id=@i AND expires_at>now()", ("i", item));
    async Task<long> OpenChecks(Guid item) => await Count("SELECT count(*) FROM work_owner_state_checks(@i)", ("i", item));

    const string LeadWorks = "A lead is working on this ticket: changing it ends that work and tells the lead.";
    const string OneCheck = "It waits for your check under Needs you: changing it closes that check.";

    // A dispatched ticket a worker has Active, its lead older than dispatch's two minutes' grace for closing a lead with
    // nothing left (as every real lead is): the card says a lead works it; Ready from the page ends the approval (its lead
    // told once, at the next pass, before dispatch closes it), the dispatched claim and the worker's assignee, takes the
    // ticket out of its lane, records who and why, and nothing else moves after.
    [PostgresFact] public async Task Status_OnDispatchedWork_EndsTheLeadsWork_TellsTheLeadOnce_AndNothingElseMoves()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, _, _, _) = await Working(s, t3, board, "Lay the stepping stones.");
        await MemoryRows.Run(fixture.Source, "UPDATE dispatch_leads SET created_at=created_at-interval '30 minutes'");
        var lane = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT (work_lane_of(@i)).id", ("i", item)))!;
        var other = await Work(s, "Edge the lawn.");
        Assert.Equal("active", await State(item));
        Assert.NotNull(await Assignee(item));
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var status = StatusOf(await Card(feeds, s, page, item));
        Assert.Equal((true, (string?)null, await Rev(item)), ((bool)status["ok"]!, (string?)status["reason"], (int)status["revision"]!));
        Assert.Equal(["lead"], Ends(status));
        Assert.Equal(LeadWorks, (string?)status["warning"]);
        Assert.Null((string?)status["pieces"]);
        // A plain ticket: nothing to end, no words.
        var plain = StatusOf(await Card(feeds, s, page, other));
        Assert.Equal((true, 0, (string?)null), ((bool)plain["ok"]!, plain["ends"]!.AsArray().Count, (string?)plain["warning"]));
        var launches = t3.Launches.Count;
        var notices = (await Notices(item)).Count;
        var answer = await Send(writer, s, page, "status", new { work = item, revision = (int)status["revision"]!, state = "ready" });
        Assert.Equal(("status", "confirmed"), ((string?)answer["action"]!["verb"], (string?)answer["action"]!["state"]));
        Assert.Equal("Set to Ready: DEMO: Lay the stepping stones. Its lead's work ended, and the lead is told; the session's claim ended.", (string?)answer["summary"]);
        Assert.Equal("ready", await State(item));
        // Its approval withdrawn as the owner's, its claim and the worker's assignee gone, dispatch's log saying why.
        Assert.Equal(0L, await InForce(item));
        Assert.Equal("owner", await MemoryRows.Scalar(fixture.Source, "SELECT withdrawn_how FROM work_approvals WHERE ticket=@i ORDER BY given_at DESC LIMIT 1", ("i", item)));
        Assert.Equal(0L, await Claims(item));
        Assert.Null(await Assignee(item));
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE event='ended' AND ticket=@i AND reason='Set to Ready on Projects.' AND principal_id=@p",
            ("i", item), ("p", s.App)));
        Assert.Equal("app|Projects status|", await History(item, "work_changed", "summary"));
        Assert.Equal("app|Projects status|person", await History(item, "work_released", "cause"));
        // Out of its lane, which it alone held: the lane is finished.
        Assert.Equal(("finished", 0L), ((string?)await MemoryRows.Scalar(fixture.Source, "SELECT state FROM work_lanes WHERE id=@l", ("l", lane)),
            await Count("SELECT count(*) FROM work_lanes WHERE @i=ANY(tickets)", ("i", item))));
        // The lead's one notice, not yet told: the next pass tells it.
        Assert.Single(await Notices(item), n => n.Event == "withdrawn" && n.Role == "lead" && !n.Told);
        // One more read: the card ends nothing now.
        var after = StatusOf(await Card(feeds, s, page, item));
        Assert.Equal((0, (string?)null), (after["ends"]!.AsArray().Count, (string?)after["warning"]));
        await Pass(s);
        Assert.Single(await Notices(item), n => n.Event == "withdrawn" && n.Told);
        await TwoMorePasses(s, await Moved());
        Assert.Single(await Notices(item), n => n.Event == "withdrawn");
        Assert.Equal(notices + 1, (await Notices(item)).Count);
        // Told, its lead has nothing left: dispatch closed it.
        Assert.Equal("closed", await MemoryRows.Scalar(fixture.Source, "SELECT state FROM dispatch_leads ORDER BY created_at LIMIT 1"));
        Assert.Equal(launches, t3.Launches.Count);
        Assert.Equal(("ready", 0L, 0L), (await State(item), await InForce(item), await Claims(item)));
        // The same state again answers unchanged and ends nothing.
        var again = await Send(writer, s, page, "status", new { work = item, revision = await Rev(item), state = "ready" });
        Assert.Equal("unchanged", (string?)again["action"]!["state"]);
    }

    // A verified ticket in Review waiting on the owner's ship check: Done from the page ends its lead's work and closes the
    // ship check as superseded, so the check is gone from Needs you, takes no answer, and is no longer its lane's open check.
    [PostgresFact] public async Task Status_DoneOverAShipCheck_ClosesTheCheck_AndNothingItWouldMoveMovesLater()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, false);
        var (item, grant, _, _) = await Working(s, t3, board, "Fix the gutter.");
        var branch = $"t3/demo-{item:N}"[..20];
        await WorkReports.Close(fixture.Source, s.House, item);
        await Claim(s, item, grant, worker: "gutter-lead", target: "beta", branch: branch);
        await WorkReports.Verify(fixture.Source, s.House, item, "DEMO: Fix the gutter.", "DEMO poured water down it.");
        Assert.Equal("review", await State(item));
        var check = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT id FROM work_receipts WHERE ticket=@t AND kind='check' AND source='engine'", ("t", item)))!;
        Assert.Contains((await TeamFeed(s))["decisions"]!.AsArray(), d => (string?)d!["key"] == check.ToString());
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var status = StatusOf(await Card(feeds, s, page, item));
        Assert.Equal(["lead", "check"], Ends(status));
        Assert.Equal($"{LeadWorks} {OneCheck}", (string?)status["warning"]);
        var line = "DEMO the gutter drains; merged by hand.";
        var answer = await Send(writer, s, page, "status", new { work = item, revision = (int)status["revision"]!, state = "done", summary = line });
        Assert.Equal("confirmed", (string?)answer["action"]!["state"]);
        Assert.EndsWith("its check under Needs you is closed.", (string?)answer["summary"]);
        Assert.Equal("done", await State(item));
        Assert.Equal($"app|Projects status|{line}", await History(item, "work_changed", "summary"));
        // The check: superseded by one receipt of the engine's, gone from Needs you, no lane's open check, and no answer.
        Assert.Equal(0L, await OpenChecks(item));
        Assert.Equal(1L, await Count("SELECT count(*) FROM work_receipts WHERE ticket=@t AND kind='receipt' AND source='engine' AND detail->'supersedes' ? @c",
            ("t", item), ("c", check.ToString())));
        Assert.Equal(0L, await Count("SELECT count(*) FROM work_receipts r WHERE r.id=@c AND (work_open_ship_check(r.lane,r.ticket)).id IS NOT NULL", ("c", check)));
        Assert.DoesNotContain((await TeamFeed(s))["decisions"]!.AsArray(), d => (string?)d!["key"] == check.ToString());
        Assert.Contains("no longer current", await TeamRefused(s, "answer", new { work = item, decision = check, choice = "A", revision = await Rev(item) }));
        Assert.Equal(0L, await InForce(item));
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        Assert.Equal(("done", 0L), (await State(item), await OpenChecks(item)));
        Assert.Equal(0L, await Count("SELECT count(*) FROM work_receipts WHERE ticket=@t AND kind='check' AND answer IS NOT NULL", ("t", item)));
    }

    // A session outside T3 holds one ticket; another waits on the person's check of outside work. The cards say so, Not
    // needed (Cancelled with its line) ends the claim, and Active by hand closes the check; nothing else moves.
    [PostgresFact] public async Task Status_SessionClaimAndOutsideCheck_AreEndedByTheChange()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        var store = new MemoryStore(fixture.Source);
        var held = await Work(s, "Cache the photos.");
        const string label = "Outside/3f9a12c0 - Claude Code";
        await store.ClaimWork(s.House, held, null, label, await Rev(held), MemoryLogins.Mcp, default, "feat-photos");
        var reviewed = await Work(s, "Fix the footer.");
        await store.ClaimWork(s.House, reviewed, null, "Outside/9c1e77d2 - Codex", await Rev(reviewed), MemoryLogins.Mcp, default, "fix-footer");
        await WorkReports.Close(fixture.Source, s.House, reviewed);
        Assert.Equal("review", await State(reviewed));
        Assert.Equal(1L, await OpenChecks(reviewed));
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var claimed = StatusOf(await Card(feeds, s, page, held));
        Assert.Equal(["claim"], Ends(claimed));
        Assert.Equal($"A session is working on this ticket ({label}): changing it ends its claim.", (string?)claimed["warning"]);
        var checkedCard = StatusOf(await Card(feeds, s, page, reviewed));
        Assert.Equal(["check"], Ends(checkedCard));
        Assert.Equal(OneCheck, (string?)checkedCard["warning"]);
        // Not needed: Cancelled with its line.
        var line = "DEMO not needed: the photos load fast enough.";
        var answer = await Send(writer, s, page, "status", new { work = held, revision = (int)claimed["revision"]!, state = "cancelled", summary = line });
        Assert.Equal("Set to Cancelled: DEMO: Cache the photos. The session's claim ended.", (string?)answer["summary"]);
        Assert.Equal(("cancelled", 0L), (await State(held), await Claims(held)));
        Assert.Equal($"app|Projects status|{line}", await History(held, "work_changed", "summary"));
        // Active by hand: the person's check is closed, and its Mark completed moves nothing later.
        var check = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT id FROM work_receipts WHERE ticket=@t AND kind='check' AND source='outside'", ("t", reviewed)))!;
        await Send(writer, s, page, "status", new { work = reviewed, revision = (int)checkedCard["revision"]!, state = "active" });
        Assert.Equal(("active", 0L), (await State(reviewed), await OpenChecks(reviewed)));
        Assert.DoesNotContain((await TeamFeed(s))["decisions"]!.AsArray(), d => (string?)d!["key"] == check.ToString());
        Assert.Contains("no longer current", await TeamRefused(s, "answer", new { work = reviewed, decision = check, choice = "A", revision = await Rev(reviewed) }));
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        Assert.Equal(("cancelled", "active"), (await State(held), await State(reviewed)));
    }

    // Refused: a login that is not the app's (and its feed says so), a stale page, a state that is none, Done without its
    // line, a line with any other state, Delete with a state. Each changes nothing, a live claim included.
    [PostgresFact] public async Task Status_Refusals_ChangeNothing()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        var item = await Work(s, "Sweep the patio.");
        await new MemoryStore(fixture.Source).ClaimWork(s.House, item, null, "DEMO session - claude-code", await Rev(item), MemoryLogins.Mcp, default, "demo-patio");
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var before = await States(item);
        var rev = await Rev(item);
        // An AI client's harness login: its feed says why, and the team write refuses in those words.
        var harness = await feeds.Read(s.House, StarterWorkspace.Draft("projects").Feeds, false, default, page.Id);
        var seen = (JsonObject)harness["feeds"]!["work"]!["memories"]!.AsArray().Single(m => (string?)m!["id"] == item.ToString())!["work"]!["status"]!;
        Assert.Equal((false, "A person changes a ticket's status from the app."), ((bool)seen["ok"]!, (string?)seen["reason"]));
        // Its note too: no box on a ticket this reader may not change, in the same words.
        var noted = (JsonObject)harness["feeds"]!["work"]!["memories"]!.AsArray().Single(m => (string?)m!["id"] == item.ToString())!["work"]!["note"]!;
        Assert.Equal((false, "A person changes a ticket's status from the app."), ((bool)noted["ok"]!, (string?)noted["reason"]));
        Assert.Equal("A person changes a ticket's status from the app", await TeamRefused(s, "status", new { work = item, revision = rev, state = "done", summary = "DEMO swept." }, s.House));
        Assert.Equal($"The ticket changed since this page read it (revision {rev} now). Reload, then change it again",
            await StatusRefused(writer, s, page, new { work = item, revision = rev - 1, state = "ready" }));
        Assert.Equal("state is backlog, ready, active, review, done or cancelled.", await StatusRefused(writer, s, page, new { work = item, revision = rev, state = "finished" }));
        Assert.StartsWith("summary is one line", await StatusRefused(writer, s, page, new { work = item, revision = rev, state = "done" }));
        Assert.Equal("A summary goes with Done or Cancelled only.", await StatusRefused(writer, s, page, new { work = item, revision = rev, state = "ready", summary = "DEMO why." }));
        Assert.Equal("Delete takes the ticket and its revision only: no state, summary or call.", await StatusRefused(writer, s, page, new { work = item, revision = rev, delete = true, state = "done" }));
        Assert.Equal("delete is true, to move the ticket to the trash.", await StatusRefused(writer, s, page, new { work = item, revision = rev, delete = false }));
        Assert.Equal($"The ticket changed since this page read it (revision {rev} now). Reload, then delete it again",
            await StatusRefused(writer, s, page, new { work = item, revision = rev - 1, delete = true }));
        Assert.Equal(before, await States(item));
        Assert.Equal(1L, await Claims(item));
        Assert.Equal(0L, await Count("SELECT count(*) FROM memory_trash WHERE memory_id=@i", ("i", item)));
        // Its own state again: unchanged, and its claim stays.
        var same = await Send(writer, s, page, "status", new { work = item, revision = rev, state = "active" });
        Assert.Equal(("unchanged", "Active already: DEMO: Sweep the patio."), ((string?)same["action"]!["state"], (string?)same["summary"]));
        Assert.Equal((before, 1L), (await States(item), await Claims(item)));
    }

    // A milestone with a piece still open: no evidence closes it, so its owner may set it, and the card says how many
    // pieces are open. Its pieces stay as they are.
    [PostgresFact] public async Task Status_MilestoneWithPiecesOpen_SaysHowMany_AndItsOwnerSetsItDone()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        var milestone = await Milestone(s, "the summer tidy", ("Trim the hedge.", "done"), ("Clean the pond.", "ready"), ("Paint the shed.", "active"));
        var single = await Milestone(s, "the gate", ("Hang the gate.", "ready"));
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var status = StatusOf(await Card(feeds, s, page, milestone));
        Assert.Equal(("2 of its 3 pieces are still open.", true), ((string?)status["pieces"], (bool)status["ok"]!));
        Assert.Equal("Its one piece is still open.", (string?)StatusOf(await Card(feeds, s, page, single))["pieces"]);
        var pieces = await Pieces(milestone);
        var before = await States(pieces);
        await Send(writer, s, page, "status", new { work = milestone, revision = (int)status["revision"]!, state = "done", summary = "DEMO good enough for the summer." });
        Assert.Equal("done", await State(milestone));
        Assert.Equal(before, await States(pieces));
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        Assert.Equal(before, await States(pieces));
    }

    // Delete: an approved ticket handed to its lead, linked to another. The card says a lead works it; Delete ends that
    // work (its lead told once), cancels the ticket as Cancelled does, then puts it in the trash with its links as the app's
    // forget does; Memories brings it back Cancelled, links and all, with its dispatch still ended. Nothing relaunches.
    [PostgresFact] public async Task Delete_EndsTheWork_TrashesTheTicket_AndMemoriesBringsItBack()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, _, lead) = await Handed(s, board, "Build a bird box.");
        var store = new MemoryStore(fixture.Source);
        var after = await Work(s, "Hang the bird box.", state: "backlog");
        await store.Link(s.House, after, item, "depends_on", null, MemoryLogins.Mcp, default, work: true);
        Finish(t3, lead);
        await Pass(s);
        Assert.Contains(await Notices(item), n => n.Event == "arrival" && n.Told);
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var status = StatusOf(await Card(feeds, s, page, item));
        Assert.Equal(["lead"], Ends(status));
        var launches = t3.Launches.Count;
        var answer = await Send(writer, s, page, "status", new { work = item, revision = (int)status["revision"]!, delete = true });
        Assert.Equal("Cancelled and moved to the trash: DEMO: Build a bird box. Memories brings it back for 14 days. Its lead's work ended, and the lead is told.", (string?)answer["summary"]);
        Assert.Equal("app|Projects status|Deleted from Projects", await History(item, "work_changed", "summary"));
        Assert.True((bool)answer["action"]!["trashed"]!);
        Assert.Equal("forget|app", await MemoryRows.Scalar(fixture.Source, "SELECT reason||'|'||channel FROM memory_trash WHERE memory_id=@i", ("i", item)));
        Assert.Equal(1L, await Count("SELECT jsonb_array_length(links) FROM memory_trash WHERE memory_id=@i", ("i", item)));
        Assert.Equal(0L, await InForce(item));
        Assert.Single(await Notices(item), n => n.Event == "withdrawn" && n.Role == "lead");
        Assert.Equal("app|Projects status|forget", await History(item, "trashed", "reason"));
        // Gone from the work feed.
        var read = await feeds.Read(s.App, StarterWorkspace.Draft("projects").Feeds, false, default, page.Id);
        Assert.DoesNotContain(read["feeds"]!["work"]!["memories"]!.AsArray(), m => (string?)m!["id"] == item.ToString());
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        Assert.Single(await Notices(item), n => n.Event == "withdrawn" && n.Told);
        Assert.Equal(launches, t3.Launches.Count);
        // Memories brings it back with its link, Cancelled; its dispatch stays ended.
        var back = await store.Restore(s.App, item, null, new("app", "DEMO app"), default);
        Assert.Equal(1, back.Links);
        Assert.Equal(("cancelled", 0L), (await State(item), await InForce(item)));
        await TwoMorePasses(s, await Moved());
        Assert.Equal(0L, await InForce(item));
        Assert.Equal(launches, t3.Launches.Count);
    }

    // An approval never handed (Good to go, no lead yet): the card says nothing would end; Backlog keeps the approval, and
    // Done withdraws it, as its board Undo would.
    [PostgresFact] public async Task Status_ApprovalNeverHanded_StaysForBacklog_AndGoesWithDone()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var item = await Work(s, "Oil the mower.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
        Assert.Equal(1L, await InForce(item));
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var status = StatusOf(await Card(feeds, s, page, item));
        Assert.Equal(["approval"], Ends(status));
        Assert.Null((string?)status["warning"]);
        await Send(writer, s, page, "status", new { work = item, revision = (int)status["revision"]!, state = "backlog" });
        Assert.Equal(("backlog", 1L), (await State(item), await InForce(item)));
        var done = await Send(writer, s, page, "status", new { work = item, revision = await Rev(item), state = "done", summary = "DEMO oiled it myself." });
        Assert.Equal("Set to Done: DEMO: Oil the mower. Its Good to go is withdrawn.", (string?)done["summary"]);
        Assert.Equal(("done", 0L), (await State(item), await InForce(item)));
        Assert.DoesNotContain(await Notices(item), n => n.Event == "withdrawn");
    }

    // Delete in an open lane: the ticket is cancelled first, as Cancelled cancels one, so the lane whose every ticket is now
    // finished closes, and Memories brings the ticket back Cancelled.
    [PostgresFact] public async Task Delete_InAnOpenLane_CancelsFirst_TheLaneFinishes_AndMemoriesBringsItBackCancelled()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        var store = new MemoryStore(fixture.Source);
        var item = await Work(s, "Prune the roses.");
        await store.ClaimWork(s.House, item, null, "Outside/5b2e7a10 - Claude Code", await Rev(item), MemoryLogins.Mcp, default, "prune-roses");
        var lane = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT id FROM work_lanes WHERE state='open' AND @t=ANY(tickets)", ("t", item)))!;
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var status = StatusOf(await Card(feeds, s, page, item));
        Assert.Equal(["claim"], Ends(status));
        var answer = await Send(writer, s, page, "status", new { work = item, revision = (int)status["revision"]!, delete = true });
        Assert.Equal("Cancelled and moved to the trash: DEMO: Prune the roses. Memories brings it back for 14 days. The session's claim ended.",
            (string?)answer["summary"]);
        Assert.True((bool)answer["action"]!["cancelled"]!);
        Assert.Equal(("cancelled", 0L), (await State(item), await Claims(item)));
        Assert.Equal("app|Projects status|Deleted from Projects", await History(item, "work_changed", "summary"));
        Assert.Equal("finished", await MemoryRows.Scalar(fixture.Source, "SELECT state FROM work_lanes WHERE id=@l", ("l", lane)));
        Assert.Equal(1L, await Count("SELECT count(*) FROM memory_trash WHERE memory_id=@i", ("i", item)));
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        await store.Restore(s.App, item, null, new("app", "DEMO app"), default);
        Assert.Equal("cancelled", await State(item));
        Assert.Equal("finished", await MemoryRows.Scalar(fixture.Source, "SELECT state FROM work_lanes WHERE id=@l", ("l", lane)));
        await TwoMorePasses(s, await Moved());
    }

    // A lane's ship check sits on one of its tickets and covers the lane's other verified tickets. Done on that ticket from
    // the page closes the check there and raises the same check on the other ticket it covers, so that one stays under
    // Needs you; Mark completed on it then moves it, as the first would have, and the lane is merged.
    [PostgresFact] public async Task Status_OverALanesShipCheck_RaisesItAgainOnTheOtherVerifiedTicket_WhichItsMarkCompletedMoves()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, false);
        var left = await Work(s, "Fix the left gutter.");
        var right = await Work(s, "Fix the right gutter.");
        var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{left} +{right}");
        await Appoint(s, Demo);
        await s.Dispatch.Tick(default);
        var lead = (await LeadThread(left))!;
        var target = await WorkerTarget(s, left);
        const string branch = "t3/demo-gutters";
        Delegate(t3, lead, branch, target.Instance, target.Model);
        await s.Runtime.ObserveAll(default);
        await Claim(s, left, grant, worker: "gutter-fixer", target: target.Name, branch: branch);
        await Claim(s, right, grant, worker: "gutter-fixer", target: target.Name, branch: branch);
        await WorkReports.Close(fixture.Source, s.House, left);
        await WorkReports.Close(fixture.Source, s.House, right);
        await Claim(s, left, grant, worker: "gutter-lead", target: "beta", branch: branch);
        await WorkReports.Verify(fixture.Source, s.House, left, "DEMO: Fix the left gutter.", "DEMO water runs off the left side.");
        await Claim(s, right, grant, worker: "gutter-lead", target: "beta", branch: branch);
        await WorkReports.Verify(fixture.Source, s.House, right, "DEMO: Fix the right gutter.", "DEMO water runs off the right side.");
        Assert.Equal(("review", "review"), (await State(left), await State(right)));
        // One ship check for the lane, on one of its tickets.
        var check = (Guid)(await MemoryRows.Scalar(fixture.Source,
            "SELECT id FROM work_receipts WHERE ticket=ANY(@t) AND kind='check' AND source='engine' AND answer IS NULL", ("t", new[] { left, right })))!;
        var holder = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT ticket FROM work_receipts WHERE id=@c", ("c", check)))!;
        var lane = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT lane FROM work_receipts WHERE id=@c", ("c", check)))!;
        var other = holder == left ? right : left;
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var status = StatusOf(await Card(feeds, s, page, holder));
        Assert.Equal(["lead", "check"], Ends(status));
        Assert.Equal($"{LeadWorks} It waits for your check under Needs you with other tickets: changing it closes that check here, and they keep it.",
            (string?)status["warning"]);
        Assert.Equal(["lead"], Ends(StatusOf(await Card(feeds, s, page, other))));
        var answer = await Send(writer, s, page, "status", new { work = holder, revision = (int)status["revision"]!, state = "done", summary = "DEMO merged it by hand." });
        Assert.EndsWith("its check under Needs you is closed; the other tickets it covered keep that check.", (string?)answer["summary"]);
        Assert.Equal(("done", "review"), (await State(holder), await State(other)));
        // The same check again on the other ticket: open, its lane's open ship check, under Needs you; the first is gone.
        Assert.Equal(0L, await OpenChecks(holder));
        Assert.Equal(1L, await OpenChecks(other));
        var again = (Guid)(await MemoryRows.Scalar(fixture.Source,
            "SELECT id FROM work_receipts WHERE ticket=@t AND kind='check' AND source='engine' AND answer IS NULL", ("t", other)))!;
        Assert.Equal(again, await MemoryRows.Scalar(fixture.Source, "SELECT (work_open_ship_check(@l,@t)).id", ("l", lane), ("t", other)));
        Assert.Equal(1L, await Count("""
            SELECT count(*) FROM work_receipts a JOIN work_receipts b ON b.id=@b
            WHERE a.id=@a AND a.lane=b.lane AND a.outcome=b.outcome AND a.for_person=b.for_person AND a.detail-'supersedes'=b.detail AND b.lead_thread IS NULL
            """, ("a", check), ("b", again)));
        var decisions = (await TeamFeed(s))["decisions"]!.AsArray();
        Assert.Contains(decisions, d => (string?)d!["key"] == again.ToString() && (string?)d["work"] == other.ToString());
        Assert.DoesNotContain(decisions, d => (string?)d!["key"] == check.ToString());
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        Assert.Equal(1L, await OpenChecks(other));
        // Its Mark completed moves the other ticket, as the first would have, and the lane is merged.
        await TeamWrite(s, "answer", new { work = other, decision = again, choice = "A", revision = await Rev(other) });
        Assert.Equal(("done", "done"), (await State(holder), await State(other)));
        Assert.Equal("merged", await MemoryRows.Scalar(fixture.Source, "SELECT state FROM work_lanes WHERE id=@l", ("l", lane)));
        await Pass(s);
        await TwoMorePasses(s, await Moved());
    }

    // The person's check of outside work sits on its closing report's first ticket and moves every ticket of the report. A
    // change of a later ticket of the report leaves the check where it is, for the rest; a change of the check's own ticket
    // closes it there and raises it again on a ticket it still covers, whose Mark completed then moves that one.
    [PostgresFact] public async Task Status_OverAnOutsideCheck_LeavesItForTheRest_OrRaisesItAgainOnOneItStillCovers()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        var store = new MemoryStore(fixture.Source);
        const string label = "Outside/7d41c0e2 - Codex", branch = "fix-fences";
        var tickets = new List<Guid>();
        foreach (var words in new[] { "Mend the north fence.", "Mend the south fence.", "Mend the east fence." })
        {
            var t = await Work(s, words);
            await store.ClaimWork(s.House, t, null, label, await Rev(t), MemoryLogins.Mcp, default, branch);
            tickets.Add(t);
        }
        var items = new List<WorkReportItem>();
        foreach (var t in tickets.Skip(1)) items.Add(new(t, await WorkReports.LiveClaim(fixture.Source, t), await Rev(t)));
        await WorkReports.Report(fixture.Source, s.House, tickets[0], await WorkReports.LiveClaim(fixture.Source, tickets[0]), await Rev(tickets[0]),
            "closing", new JsonObject { ["outcome"] = "DEMO all three fences stand." }, branch, also: items);
        foreach (var t in tickets) Assert.Equal("review", await State(t));
        var check = (Guid)(await MemoryRows.Scalar(fixture.Source,
            "SELECT id FROM work_receipts WHERE ticket=ANY(@t) AND kind='check' AND source='outside' AND answer IS NULL", ("t", tickets.ToArray())))!;
        var holder = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT ticket FROM work_receipts WHERE id=@c", ("c", check)))!;
        var rest = tickets.Where(t => t != holder).Order().ToArray();
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        // A later ticket of the report: its card closes nothing, and its change leaves the check open for the rest.
        Assert.Empty(Ends(StatusOf(await Card(feeds, s, page, rest[0]))));
        await Send(writer, s, page, "status", new { work = rest[0], revision = await Rev(rest[0]), state = "ready" });
        Assert.Equal(1L, await OpenChecks(holder));
        Assert.Contains((await TeamFeed(s))["decisions"]!.AsArray(), d => (string?)d!["key"] == check.ToString());
        // The check's own ticket: its card says the others keep the check; Active closes it there and raises it again on the
        // one ticket it still covers (the other is Ready now).
        var status = StatusOf(await Card(feeds, s, page, holder));
        Assert.Equal(["check"], Ends(status));
        Assert.Equal("It waits for your check under Needs you with other tickets: changing it closes that check here, and they keep it.",
            (string?)status["warning"]);
        await Send(writer, s, page, "status", new { work = holder, revision = (int)status["revision"]!, state = "active" });
        Assert.Equal((0L, 0L, 1L), (await OpenChecks(holder), await OpenChecks(rest[0]), await OpenChecks(rest[1])));
        var again = (Guid)(await MemoryRows.Scalar(fixture.Source,
            "SELECT id FROM work_receipts WHERE ticket=@t AND kind='check' AND source='outside' AND answer IS NULL", ("t", rest[1])))!;
        Assert.Equal(1L, await Count("SELECT count(*) FROM work_receipts a JOIN work_receipts b ON b.id=@b WHERE a.id=@a AND a.detail-'supersedes'=b.detail",
            ("a", check), ("b", again)));
        var decisions = (await TeamFeed(s))["decisions"]!.AsArray();
        Assert.Contains(decisions, d => (string?)d!["key"] == again.ToString() && (string?)d["work"] == rest[1].ToString());
        Assert.DoesNotContain(decisions, d => (string?)d!["key"] == check.ToString());
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        // Its Mark completed moves the one still in Review; the two changed by hand stay as the person set them.
        await TeamWrite(s, "answer", new { work = rest[1], decision = again, choice = "A", revision = await Rev(rest[1]) });
        Assert.Equal(("active", "ready", "done"), (await State(holder), await State(rest[0]), await State(rest[1])));
        await Pass(s);
        await TwoMorePasses(s, await Moved());
    }

    // The terminal's end on an old lead's only ticket (the lead past dispatch's two minutes' grace): the lead is told once at
    // the next pass, and only then does dispatch close it, having nothing left. Before, the pass closed it first and its
    // notice went stale untold while its threads ran on.
    [PostgresFact] public async Task DispatchEnd_OnAnOldLeadsOnlyTicket_TellsTheLeadOnce_ThenDispatchClosesIt()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, _, _, _) = await Working(s, t3, board, "Fix the downpipe.");
        await MemoryRows.Run(fixture.Source, "UPDATE dispatch_leads SET created_at=created_at-interval '30 minutes'");
        var (code, text) = await Command("", "end", item.ToString("D"), "--reason", "DEMO no longer wanted");
        Assert.True(code == 0, text);
        Assert.Single(await Notices(item), n => n.Event == "withdrawn" && !n.Told && !n.Closed);
        await Pass(s);
        Assert.Single(await Notices(item), n => n.Event == "withdrawn" && n.Told);
        await TwoMorePasses(s, await Moved());
        Assert.Single(await Notices(item), n => n.Event == "withdrawn" && n.Told);
        Assert.Equal("closed", await MemoryRows.Scalar(fixture.Source, "SELECT state FROM dispatch_leads ORDER BY created_at LIMIT 1"));
    }

    // Done by hand on dispatched work, then Ready again: the ticket is nobody's (no claim, no approval, so the worker's
    // assignee goes), so it is eligible and Good to go takes it again.
    [PostgresFact] public async Task Status_DoneThenReady_TheTicketIsNobodysAgain_AndGoodToGoTakesIt()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, _, _, _) = await Working(s, t3, board, "Lay the stepping stones.");
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        await Send(writer, s, page, "status", new { work = item, revision = await Rev(item), state = "done", summary = "DEMO done by hand." });
        // Done keeps who did it.
        Assert.NotNull(await Assignee(item));
        await Send(writer, s, page, "status", new { work = item, revision = await Rev(item), state = "ready" });
        Assert.Null(await Assignee(item));
        Assert.Null(await MemoryRows.Scalar(fixture.Source, "SELECT dispatch_ineligible(@i)", ("i", item)));
        await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
        Assert.Equal(1L, await InForce(item));
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        Assert.Equal(1L, await InForce(item));
    }

    // Ready by hand on a lane's only ticket: the ticket leaves its lane and the lane is finished, so after a new Good to go
    // its new worker claims it on a branch of its own.
    [PostgresFact] public async Task Status_ReadyTakesTheTicketOutOfItsLane_SoANewWorkerClaimsItOnANewBranch()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, _, _, _) = await Working(s, t3, board, "Lay the stepping stones.");
        var lane = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT (work_lane_of(@i)).id", ("i", item)))!;
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var answer = await Send(writer, s, page, "status", new { work = item, revision = await Rev(item), state = "ready" });
        Assert.Equal("confirmed", (string?)answer["action"]!["state"]);
        Assert.Equal("finished", await MemoryRows.Scalar(fixture.Source, "SELECT state FROM work_lanes WHERE id=@l", ("l", lane)));
        Assert.Null(await MemoryRows.Scalar(fixture.Source, "SELECT (work_lane_of(@i)).id", ("i", item)));
        var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
        await s.Dispatch.Tick(default);
        Assert.NotNull(await LeadOf(item));
        await Claim(s, item, grant, worker: "second-worker", branch: "t3/demo-second");
        Assert.Equal(("active", "t3/demo-second"), (await State(item),
            (string?)await MemoryRows.Scalar(fixture.Source, "SELECT (work_lane_of(@i)).branch", ("i", item))));
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        Assert.Equal("active", await State(item));
    }

    // Backlog by hand on a ticket a session outside T3 works on its branch: its claim ends and the ticket leaves that lane
    // (finished), so an agent's update_work moves it again: it is in no lane and nobody approved it.
    [PostgresFact] public async Task Status_BacklogOnAnOutsideSessionsTicket_LeavesItsLane_AndAnAgentMovesItAgain()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        var store = new MemoryStore(fixture.Source);
        var item = await Work(s, "Cache the photos.");
        await store.ClaimWork(s.House, item, null, "Outside/3f9a12c0 - Claude Code", await Rev(item), MemoryLogins.Mcp, default, "feat-photos");
        var lane = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT (work_lane_of(@i)).id", ("i", item)))!;
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        await Send(writer, s, page, "status", new { work = item, revision = await Rev(item), state = "backlog" });
        Assert.Equal(("backlog", 0L), (await State(item), await Claims(item)));
        Assert.Equal("finished", await MemoryRows.Scalar(fixture.Source, "SELECT state FROM work_lanes WHERE id=@l", ("l", lane)));
        await store.UpdateWork(s.House, item, null, "ready", null, false, null, await Rev(item), MemoryLogins.Mcp, default);
        Assert.Equal("ready", await State(item));
        await Pass(s);
        await TwoMorePasses(s, await Moved());
    }

    // While dispatch is paused, the card and the answer say the lead hears of the change when dispatch resumes; it is told
    // once then, and never while paused.
    [PostgresFact] public async Task Status_WhileDispatchIsPaused_SaysTheLeadIsToldWhenItResumes_AndTellsItOnceThen()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, _, _, _) = await Working(s, t3, board, "Clear the gutters.");
        var connection = (await s.Store.Only(null, default)).Connection;
        await s.Store.SetMode(s.App, connection, DispatchSettings.Paused, "DEMO", default);
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var status = StatusOf(await Card(feeds, s, page, item));
        Assert.Equal("A lead is working on this ticket: changing it ends that work, and the lead is told when dispatch resumes.", (string?)status["warning"]);
        var answer = await Send(writer, s, page, "status", new { work = item, revision = (int)status["revision"]!, state = "backlog" });
        Assert.Equal("Set to Backlog: DEMO: Clear the gutters. Its lead's work ended, and the lead is told when dispatch resumes; the session's claim ended.",
            (string?)answer["summary"]);
        await Pass(s);
        await Pass(s);
        Assert.Single(await Notices(item), n => n.Event == "withdrawn" && !n.Told && !n.Closed);
        await s.Store.SetMode(s.App, connection, DispatchSettings.On, "DEMO", default);
        await Pass(s);
        Assert.Single(await Notices(item), n => n.Event == "withdrawn" && n.Told);
        await TwoMorePasses(s, await Moved());
        Assert.Single(await Notices(item), n => n.Event == "withdrawn" && n.Told);
    }

    // One fault must not break every work feed: a fault in the status or the note leaves only that part of each card out.
    [PostgresFact] public async Task WorkFeed_AFaultInTheStatusOrTheNote_LeavesOnlyThatPartOut()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        var item = await Work(s, "Sweep the patio.");
        var (feeds, _) = await Pages(s);
        var page = await Starter(s, "projects");
        foreach (var (fault, gone, kept) in new[] { ("work.status", "status", "note"), ("work.note", "note", "status") })
        {
            DashboardFeeds.StandInFault.Value = fault;
            try
            {
                var card = await Card(feeds, s, page, item);
                Assert.Null(card["work"]![gone]);
                Assert.NotNull(card["work"]![kept]);
                Assert.Equal("ready", (string?)card["work"]!["state"]);
            }
            finally { DashboardFeeds.StandInFault.Value = null; }
        }
    }
}
