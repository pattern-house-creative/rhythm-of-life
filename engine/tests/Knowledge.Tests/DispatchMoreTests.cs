using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge;
using Knowledge.Connectors;
using Knowledge.Relationships;

namespace Knowledge.Tests;

// The review of release A (docs/dev/dispatch.md): a lead's give-back and the orchestrator's routes told to each lead once,
// the Review notice once, only dispatch's own threads followed on a lane, the admission's scope and mode rules, the claim's
// remaining refusals, the pin backstop, renewal, the follow-up notices, wakes held back, the feeds' shapes, a worker's
// launch move, and the operator's controls kept to their own T3.
public sealed partial class DispatchTests
{
    async Task<Guid> DispatchPrincipal() => await new Principals(fixture.Source).System(Dispatcher.PrincipalName, default);

    // A thread of the demo project, as T3 lists it, on a branch, running on the given instance and model.
    static string Session(FakeT3 t3, string like, string branch, string instance, string model, string? parent = null, string status = "running")
    {
        var id = $"thread-demo-{like}-{Guid.NewGuid():N}"[..40];
        var run = $"run-{Guid.NewGuid():N}";
        t3.Threads[id] = new() { Id = id, Project = t3.Threads[FakeT3.Lead].Project, Title = "DEMO " + like, Status = status, Parent = parent,
            Relationship = parent is null ? null : "subagent", IsolatedCheckout = true, Created = DateTimeOffset.UtcNow, Updated = DateTimeOffset.UtcNow,
            Runs = [(run, status, null)], Provider = instance, Model = model, Branch = branch };
        t3.RunTargets[run] = (instance, model);
        t3.RunAsked[run] = DateTimeOffset.UtcNow;
        return id;
    }

    // P1. A lead gives an unstarted ticket back: the next pass leaves it to the orchestrator (asked once); routed back to
    // the same lead, it is told of it again.
    [PostgresFact] public async Task Propose_GivesTheTicketToTheOrchestrator_AdmissionLeavesIt_ARouteTellsTheLeadAgain()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, _, lead) = await Handed(s, board, "Paint the bench.");
        Finish(t3, lead);
        await Pass(s);
        var leadId = (await LeadOf(item))!.Value;
        Assert.Contains(await Notices(item), n => n.Event == "arrival" && n.Told);
        await s.Dispatch.Decide(Guid.NewGuid(), lead, new JsonObject
        {
            ["project"] = Demo, ["op"] = "propose", ["lead"] = leadId.ToString("D"), ["tickets"] = new JsonArray(item.ToString("D")),
            ["reason"] = "DEMO this belongs to the furniture work.",
        }, default);
        await Pass(s);
        await Pass(s);
        Assert.Null(await LeadOf(item));
        Assert.Single(await Notices(), n => n.Event == "request" && n.Role == "orchestrator" && !n.Closed);
        // The orchestrator routes it back: a new arrival for the same lead, told again.
        await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, new JsonObject
        {
            ["project"] = Demo, ["op"] = "route", ["lead"] = leadId.ToString("D"), ["tickets"] = new JsonArray(item.ToString("D")), ["reason"] = "DEMO it is yours.",
        }, default);
        Assert.Equal(leadId, await LeadOf(item));
        Assert.Equal(2, (await Notices(item)).Count(n => n.Event == "arrival"));
        Finish(t3, lead);
        await Pass(s);
        Assert.Equal(2, (await Notices(item)).Count(n => n.Event == "arrival" && n.Told));
    }

    // P2 and split and route: a ticket routed from lead A to a second lead B and back to A. A, which knew of it, is told it
    // moved; B, never told of it, is not; A gets a new arrival when it comes back.
    [PostgresFact] public async Task Route_AwayAndBack_EachLeadIsToldOnce_SplitMakesTheScopedLead()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, _, leadA) = await Handed(s, board, "Fix the swing.");
        var a = (await LeadOf(item))!.Value;
        Finish(t3, leadA);
        await Pass(s);
        // Split: a second lead for the swings, its ticket tagged with the scope.
        var swing = await Work(s, "Oil the swing chains.", tags: ["lead-scope:swings"]);
        await Receipt(s, board, $"dispatch/1 {Demo} +{swing}");
        var split = await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, new JsonObject
        {
            ["project"] = Demo, ["op"] = "split", ["title"] = "Swing lead", ["baseRef"] = "main", ["reason"] = "DEMO the swings ship on their own.",
            ["scope"] = "swings", ["otherOutcome"] = "DEMO the gate work", ["parallelBenefit"] = "DEMO two releases", ["tickets"] = new JsonArray(swing.ToString("D")),
        }, default);
        var b = (Guid)split["lead"]!;
        Assert.Equal(b, await LeadOf(swing));
        Assert.Equal(("swings", "primary"), ((string?)await MemoryRows.Scalar(fixture.Source, "SELECT scope FROM dispatch_leads WHERE id=@l", ("l", b)),
            (string?)await MemoryRows.Scalar(fixture.Source, "SELECT scope FROM dispatch_leads WHERE id=@l", ("l", a))));
        JsonObject Route(Guid to) => new()
        {
            ["project"] = Demo, ["op"] = "route", ["lead"] = to.ToString("D"), ["tickets"] = new JsonArray(item.ToString("D")), ["reason"] = "DEMO rebalance.",
        };
        await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, Route(b), default);
        Assert.Equal(b, await LeadOf(item));
        await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, Route(a), default);
        Assert.Equal(a, await LeadOf(item));
        var notices = await MemoryRows.Scalar(fixture.Source, """
            SELECT string_agg(event||':'||(lead=@a)::text||':'||(told_at IS NOT NULL)::text||':'||(closed_at IS NOT NULL)::text,',' ORDER BY id)
            FROM dispatch_log WHERE kind='notice' AND ticket=@i
            """, ("i", item), ("a", a));
        // A: its told arrival, the move away; B: an arrival closed untold; A: a new arrival.
        Assert.Equal("arrival:true:true:false,moved:true:false:false,arrival:false:false:true,arrival:true:false:false", notices);
    }

    // P4. The worker's closing report tells the lead once; the lead's own verifying claim is no second entry into Review.
    [PostgresFact] public async Task Review_IsToldOnce_TheLeadsVerifyingClaimIsNoSecondEntry()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, false);
        var (item, grant, lead) = await Handed(s, board, "Hang the bird box.");
        var target = await WorkerTarget(s, item);
        Delegate(t3, lead, "t3/demo-birdbox", target.Instance, target.Model);
        await s.Runtime.ObserveAll(default);
        var claim = await Claim(s, item, grant, worker: "box-hanger", target: target.Name, branch: "t3/demo-birdbox");
        await WorkReports.Report(fixture.Source, s.House, item, claim.Claimed!.Id, await Rev(item), "closing", new JsonObject { ["outcome"] = "Hung it." });
        await s.Dispatch.Tick(default);
        Assert.Single(await Notices(item), n => n.Event == "review");
        await Claim(s, item, grant, worker: "box-lead", target: "beta", branch: "t3/demo-birdbox");
        await s.Dispatch.Tick(default);
        await s.Dispatch.Tick(default);
        Assert.Single(await Notices(item), n => n.Event == "review");
    }

    // Item 4. A session on a lane's branch that no dispatch lead started (the owner's own, say) is no worker: it is not
    // followed or moved, its running keeps no claim alive, and its model does not count for the pin backstop.
    [PostgresFact] public async Task ASessionOnALanesBranch_ThatNoLeadStarted_IsNotFollowedRenewedOrCountedForThePin()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, grant, lead) = await Handed(s, board, "Graft the pear tree.", ["model-require:alpha"]);
        const string branch = "t3/demo-pear";
        // The dispatch worker (the lead's child) claims on alpha, then stops; the owner's own session runs on the same
        // branch on beta.
        var worker = Delegate(t3, lead, branch, "acct-a", "model-one");
        await s.Runtime.ObserveAll(default);
        await Claim(s, item, grant, worker: "grafter", target: "alpha", branch: branch);
        Finish(t3, worker);
        var own = Session(t3, "owner", branch, "acct-b", "model-two");
        await s.Runtime.ObserveAll(default);
        await s.Store.ObserveLanes(c.Id, default);
        Assert.Contains(own, (string[])(await MemoryRows.Scalar(fixture.Source, "SELECT threads FROM work_lanes WHERE tickets @> ARRAY[@i]", ("i", item)))!);
        // Not followed (no move can reach it).
        var followed = await new ModelStore(fixture.Source).Followed(c.Id, default);
        Assert.Contains(followed, f => f.Thread == worker && f.Role == "worker");
        Assert.DoesNotContain(followed, f => f.Thread == own);
        // Its running renews nothing.
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work_claims SET expires_at=now()+interval '10 minutes' WHERE memory_id=@i", ("i", item));
        Assert.Equal("idle", await s.Store.Renew(await DispatchPrincipal(), c.Id, item, default));
        // Its model (beta) does not breach the alpha pin; only dispatch's own threads count.
        Assert.Equal(0, await s.Store.PinBreach(await DispatchPrincipal(), c.Id, default));
        Assert.Equal("active", await State(item));
        // The sessions feed calls it no worker.
        var sessions = (await s.Runtime.Feed(null, default))["sessions"]!.AsArray();
        Assert.Null(sessions.Single(x => (string?)x!["thread"] == own)!["dispatch"]);
        Assert.Equal("worker", (string?)sessions.Single(x => (string?)x!["thread"] == worker)!["dispatch"]!["role"]);
    }

    // 18a. The pin backstop: a live claim whose lane's dispatch threads all run off the ticket's require pin is ended, the
    // ticket goes back to Ready and its lead is told once; with no such thread seen, nothing happens.
    [PostgresFact] public async Task PinBreach_EndsTheClaim_MovesToReady_TellsTheLeadOnce_NoThreadSeen_DoesNothing()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, grant, lead) = await Handed(s, board, "Prune the plum tree.", ["model-require:alpha"]);
        const string branch = "t3/demo-plum";
        // The claim names alpha, but no dispatch thread on the branch is seen yet: nothing to judge.
        await Claim(s, item, grant, worker: "pruner", target: "alpha", branch: branch);
        Assert.Equal(0, await s.Store.PinBreach(await DispatchPrincipal(), c.Id, default));
        Assert.Equal("active", await State(item));
        // The lead's worker on that branch runs on beta: the claim's word was wrong.
        Delegate(t3, lead, branch, "acct-b", "model-two");
        await s.Runtime.ObserveAll(default);
        await s.Store.ObserveLanes(c.Id, default);
        Assert.Equal(1, await s.Store.PinBreach(await DispatchPrincipal(), c.Id, default));
        Assert.Equal("ready", await State(item));
        Assert.Equal(0L, await Count("SELECT count(*) FROM memory_work_claims WHERE memory_id=@i AND expires_at>now()", ("i", item)));
        Assert.Single(await Notices(item), n => n.Event == "pinned" && n.Role == "lead");
        Assert.Equal(0, await s.Store.PinBreach(await DispatchPrincipal(), c.Id, default));
        Assert.Single(await Notices(item), n => n.Event == "pinned");
    }

    // 18b. Renewal: only while a dispatch thread of the lane runs, only when little time is left, never an expired claim.
    [PostgresFact] public async Task Renew_OnlyWhileALaneThreadRuns_NeverBringsBackAnExpiredClaim()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, grant, lead) = await Handed(s, board, "Stake the tomatoes.");
        const string branch = "t3/demo-stakes";
        var worker = Delegate(t3, lead, branch, "acct-a", "model-one");
        await s.Runtime.ObserveAll(default);
        await Claim(s, item, grant, worker: "staker", target: "alpha", branch: branch);
        await s.Store.ObserveLanes(c.Id, default);
        var p = await DispatchPrincipal();
        Assert.Equal("fresh", await s.Store.Renew(p, c.Id, item, default));
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work_claims SET expires_at=now()+interval '10 minutes' WHERE memory_id=@i", ("i", item));
        Assert.Equal("renewed", await s.Store.Renew(p, c.Id, item, default));
        Assert.True(await Count("SELECT count(*) FROM memory_work_claims WHERE memory_id=@i AND expires_at>now()+interval '60 minutes'", ("i", item)) == 1);
        // Its worker stopped: nothing keeps it alive.
        Finish(t3, worker);
        await s.Runtime.ObserveAll(default);
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work_claims SET expires_at=now()+interval '10 minutes' WHERE memory_id=@i", ("i", item));
        Assert.Equal("idle", await s.Store.Renew(p, c.Id, item, default));
        // Ran out: never brought back, whatever runs.
        t3.Threads[worker].Status = "running";
        t3.Threads[worker].Runs[^1] = (t3.Threads[worker].Runs[^1].Id, "running", null);
        await s.Runtime.ObserveAll(default);
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work_claims SET claimed_at=now()-interval '3 hours',expires_at=now()-interval '1 second' WHERE memory_id=@i", ("i", item));
        Assert.Equal("no_claim", await s.Store.Renew(p, c.Id, item, default));
        Assert.Equal(0L, await Count("SELECT count(*) FROM memory_work_claims WHERE memory_id=@i AND expires_at>now()", ("i", item)));
    }

    // 18e and item 11. Each fact told once: blocked, unblocked and blocked again (each told), and a cancelled ticket.
    [PostgresFact] public async Task Follow_BlockedUnblockedBlockedAgain_AndCancelled_EachToldOnce()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, grant, _) = await Handed(s, board, "Build the cold frame.");
        await Claim(s, item, grant, worker: "builder", branch: "t3/demo-frame");
        var store = new MemoryStore(fixture.Source);
        var p = await DispatchPrincipal();
        async Task BlockOn(string words)
        {
            var blocker = await Work(s, words);
            await store.Link(s.House, item, blocker, MemoryWork.DependsOn, null, MemoryLogins.Mcp, default, work: true);
            await s.Store.Follow(p, c.Id, default);
            await s.Store.Follow(p, c.Id, default);
            await store.UpdateWork(s.House, blocker, null, "cancelled", null, false, "DEMO no longer needed.", null, MemoryLogins.Mcp, default);
            await s.Store.Follow(p, c.Id, default);
            await s.Store.Follow(p, c.Id, default);
        }
        await BlockOn("Buy the glass.");
        await BlockOn("Buy the hinges.");
        var notices = await Notices(item);
        Assert.Equal(2, notices.Count(n => n.Event == "blocked"));
        Assert.Equal(2, notices.Count(n => n.Event == "unblocked"));
        // Cancelled: told once.
        var (gone, _, _) = await Handed(s, board, "Build a second frame.");
        await store.UpdateWork(s.App, gone, null, "cancelled", null, false, "DEMO one is enough.", null, new MemoryCall("app", "DEMO app"), default);
        await s.Store.Follow(p, c.Id, default);
        await s.Store.Follow(p, c.Id, default);
        Assert.Single(await Notices(gone), n => n.Event == "interrupted");
    }

    // 18f. Admission: a ticket with a lead-scope tag goes to the lead of that scope (after a split the first lead keeps the
    // scope primary, so an untagged ticket waits for the orchestrator); a lead asking for a mode above its project's
    // ceiling takes nothing, and the orchestrator is asked.
    [PostgresFact] public async Task Admission_LeadScopeTagPicksTheScopedLead_ModeCeilingSkipsALead()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (first, _, _) = await Handed(s, board, "Repair the arbour.");
        var main = (await LeadOf(first))!.Value;
        var seeds = await Work(s, "Sort the seeds.", tags: ["lead-scope:seeds"]);
        await Receipt(s, board, $"dispatch/1 {Demo} +{seeds}");
        var split = await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, new JsonObject
        {
            ["project"] = Demo, ["op"] = "split", ["title"] = "Seed lead", ["reason"] = "DEMO seeds ship apart.", ["scope"] = "seeds",
            ["otherOutcome"] = "DEMO the arbour", ["parallelBenefit"] = "DEMO two seasons", ["tickets"] = new JsonArray(seeds.ToString("D")),
        }, default);
        var seedLead = (Guid)split["lead"]!;
        var more = await Work(s, "Label the seeds.", tags: ["lead-scope:seeds"]);
        var primary = await Work(s, "Paint the arbour.", tags: ["lead-scope:primary"]);
        var plain = await Work(s, "Sweep the arbour.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{more} +{primary} +{plain}");
        await s.Dispatch.Tick(default);
        Assert.Equal(seedLead, await LeadOf(more));
        Assert.Equal(main, await LeadOf(primary));
        Assert.Null(await LeadOf(plain));
        // The project now caps its leads below what the main lead asked for: it takes no new ticket.
        await MemoryRows.Run(fixture.Source, "UPDATE dispatch_leads SET requested_mode='full-access',runtime_mode=NULL WHERE id=@l", ("l", main));
        var project = (await s.Store.ProjectsNamed(Demo, default)).Single();
        await new WorkStore(fixture.Source).SetRules(await Operator(), c.Id, project, null, null, null, "auto-accept-edits", default);
        var capped = await Work(s, "Oil the arbour hinges.", tags: ["lead-scope:primary"]);
        await Receipt(s, board, $"dispatch/1 {Demo} +{capped}");
        await s.Dispatch.Tick(default);
        Assert.Null(await LeadOf(capped));
        Assert.Contains(await Notices(), n => n.Event == "request" && n.Role == "orchestrator" && !n.Closed);
        // Within the ceiling again, it goes.
        await new WorkStore(fixture.Source).SetRules(await Operator(), c.Id, project, null, null, null, "full-access", default);
        await s.Dispatch.Tick(default);
        Assert.Equal(main, await LeadOf(capped));
    }

    // 18g. A handed ticket that waits on other work, or is a milestone, is refused at the claim.
    [PostgresFact] public async Task Claim_Blocked_And_Milestone_Refused()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, grant, _) = await Handed(s, board, "Lay the patio.");
        var store = new MemoryStore(fixture.Source);
        var blocker = await Work(s, "Level the ground.");
        await store.Link(s.House, item, blocker, MemoryWork.DependsOn, null, MemoryLogins.Mcp, default, work: true);
        Assert.Contains("waits on other work or is a milestone", await Refused(() => Claim(s, item, grant, branch: "t3/demo-patio")));
        var (feature, featureGrant, _) = await Handed(s, board, "Build the summer house.");
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work SET work_type='feature' WHERE memory_id=@i; UPDATE memories SET tags=array_append(tags,'milestone') WHERE id=@i",
            ("i", feature));
        Assert.Contains("waits on other work or is a milestone", await Refused(() => Claim(s, feature, featureGrant, branch: "t3/demo-house")));
        Assert.Equal(0L, await Count("SELECT count(*) FROM memory_work_claims WHERE memory_id=ANY(@i)", ("i", new[] { item, feature })));
    }

    [PostgresFact] public Task Arrival_ReachesALeadWaitingOnADelegate_OnThePassAfterAdmission() => BusyArrival(waitingOnWorker: true);

    [PostgresFact] public Task Arrival_SteersTheActiveRun_OnThePassAfterAdmission() => BusyArrival(waitingOnWorker: false);

    async Task BusyArrival(bool waitingOnWorker)
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (first, _, lead) = await Handed(s, board, "Repair the fence.");
        var thread = t3.Threads[lead];
        var run = thread.Runs[^1].Id;
        const string timing = "You decide when to start each ticket and how it fits with your current work.";
        var brief = (string)t3.Launches[^1]["message"]!;
        Assert.Contains(timing, brief);
        Assert.Contains("If starting later, recheck the ticket, grant and resolved target.", brief);
        var worker = Delegate(t3, lead, "t3/demo-fence");
        if (waitingOnWorker)
        {
            Finish(t3, lead);
            thread.Status = "waiting";
            thread.BackgroundTasks = 1;
            thread.BackgroundKind = "subagent";
        }
        await s.Runtime.ObserveAll(default);
        var observed = (await s.Runtime.Agents.Thread(c.Id, lead, default))!;
        Assert.Equal(waitingOnWorker ? "waiting" : "running", observed.Status);
        Assert.Equal(waitingOnWorker ? null : run, observed.ActiveRun);

        var (item, grant, destination) = await Handed(s, board, "Paint the gate.");
        Assert.Equal(lead, destination);
        Assert.False(Assert.Single(await NoticesOf(item, "arrival")).Told);
        await Pass(s);
        Assert.True(Assert.Single(await NoticesOf(item, "arrival")).Told);
        var message = Assert.Single(thread.Items, m => m.Text.Contains($"- arrival on ticket {item:D}"));
        Assert.Contains($"approved and handed to you (approval {grant:D}). {timing} Its workers run on alpha:", message.Text);
        if (!waitingOnWorker) Assert.Equal(run, message.Run);
        Assert.Equal("running", t3.Threads[worker].Status);
        Assert.Equal("ready", await State(item));
        Assert.Equal(await LeadOf(first), await LeadOf(item));
        await Pass(s);
        Assert.Single(thread.Items, m => m.Text.Contains($"- arrival on ticket {item:D}"));
        Assert.Equal(1L, await Count("""
            SELECT count(*) FROM dispatch_log w JOIN dispatch_log n ON w.detail->'notices' @> jsonb_build_array(n.id)
              WHERE w.event='woken' AND w.detail->>'thread'=@l AND n.event='arrival' AND n.ticket=@i
            """, ("l", lead), ("i", item)));
    }

    [PostgresFact] public async Task Arrival_GetsSpaceInTheNextBoundedWake_OrdinaryNoticesKeepTheirInterval()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (first, _, lead) = await Handed(s, board, "Plant the hedge.");
        await s.Runtime.ObserveAll(default);
        var leadId = await LeadOf(first);
        var item = await Work(s, "Water the hedge.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
        for (var i = 0; i < 2 * Dispatcher.WakeMax; i++)
            await s.Store.Notice(c.Id, "followup", first, "lead", leadId, null, null, $"demo-hedge-{i}", default);
        await Pass(s); // One full wake, then admission.
        await s.Runtime.Reconcile(default);
        Assert.Equal(Dispatcher.WakeMax, (await NoticesOf(first, "followup")).Count(n => !n.Told));
        Assert.False(Assert.Single(await NoticesOf(item, "arrival")).Told);
        await Pass(s);
        Assert.True(Assert.Single(await NoticesOf(item, "arrival")).Told);
        Assert.Single(t3.Threads[lead].Items, m => m.Text.Contains($"- arrival on ticket {item:D}"));
        await s.Runtime.Reconcile(default);
        await Pass(s);
        Assert.Single(await NoticesOf(first, "followup"), n => !n.Told);
    }

    [PostgresFact] public async Task Arrival_RequestedAgainForALaterStart_PicksFromCurrentUsage()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, _, lead) = await Handed(s, board, "Repair the handcart.");
        Assert.Contains("Workers for these tickets run on alpha:", t3.Threads[lead].Items[^1].Text);
        await s.Runtime.ObserveAll(default);
        await new ModelStore(fixture.Source).Limit(c.Id, "acct-a", "model-one", "five_hour", DateTimeOffset.UtcNow.AddHours(1), "notice", 0, null, null, "observed", null, default);
        await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, new JsonObject
        {
            ["project"] = Demo, ["op"] = "wake", ["lead"] = (await LeadOf(item))!.Value.ToString("D"), ["tickets"] = new JsonArray(item.ToString("D")),
        }, default);
        await Pass(s);
        Assert.DoesNotContain(t3.Threads[lead].Items, m => m.Text.Contains($"- arrival on ticket {item:D}"));
        Finish(t3, lead);
        await Pass(s);
        await Pass(s);
        var refreshed = Assert.Single(t3.Threads[lead].Items, m => m.Text.Contains($"- arrival on ticket {item:D}"));
        Assert.Contains("Its workers run on beta:", refreshed.Text);
        Assert.Equal("ready", await State(item));
    }

    // 18h. A wake waits while its thread holds the owner's question, and while it waits for a model; it goes after.
    [PostgresFact] public async Task Wake_SkipsAThreadAskingTheOwner_AndOneWaitingForAModel()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, _, lead) = await Handed(s, board, "Mend the fence.");
        Finish(t3, lead);
        await Pass(s);
        var leadId = (await LeadOf(item))!.Value;
        var p = await DispatchPrincipal();
        async Task<bool> Told(long id) => await Count("SELECT count(*) FROM dispatch_log WHERE id=@n AND told_at IS NOT NULL", ("n", id)) == 1;
        // Asking the owner: held.
        var asked = t3.Ask(lead, "req-demo-fence", FakeT3.Item("DEMO which wood?", ("Oak", null, null), ("Larch", null, null)));
        await s.Runtime.ObserveAll(default);
        var first = (await s.Store.Notice(c.Id, "arrival", item, "lead", leadId, await Rev(item), null, "demo-wake-asking", default))!.Value;
        await s.Dispatch.Wake(p, c, [], default);
        Assert.False(await Told(first));
        asked.Status = "resolved";
        await s.Runtime.ObserveAll(default);
        await s.Dispatch.Wake(p, c, [], default);
        Assert.True(await Told(first));
        // Waiting for a model: held.
        await MemoryRows.Run(fixture.Source, """
            INSERT INTO model_moves(connection_id,thread,role,why,from_instance,from_model,source_run,state,key)
              VALUES(@c,@t,'lead','limit','acct-a','model-one','run-demo-wait','waiting','limit:demo-wake-wait')
            """, ("c", c.Id), ("t", lead));
        var second = (await s.Store.Notice(c.Id, "arrival", item, "lead", leadId, await Rev(item), null, "demo-wake-model", default))!.Value;
        // The first wake settled and an hour ago, so only the model wait can hold this one.
        await MemoryRows.Run(fixture.Source, "UPDATE agent_actions SET state='confirmed',created_at=created_at-interval '1 hour' WHERE target=@t AND verb='steer'", ("t", lead));
        await s.Dispatch.Wake(p, c, [], default);
        Assert.False(await Told(second));
        await MemoryRows.Run(fixture.Source, "UPDATE model_moves SET state='done',to_instance='acct-a',to_model='model-one' WHERE key='limit:demo-wake-wait'");
        await s.Dispatch.Wake(p, c, [], default);
        Assert.True(await Told(second));
    }

    [PostgresFact] public async Task Arrival_WaitsThroughAPauseAndAnExhaustedWorkerTarget()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (_, _, lead) = await Handed(s, board, "Repair the wheelbarrow.");
        await s.Runtime.ObserveAll(default);
        var (item, _, _) = await Handed(s, board, "Paint the handles.", ["model-require:alpha"]);
        var thread = t3.Threads[lead];
        await s.Store.SetMode(s.App, c.Id, DispatchSettings.Paused, "DEMO", default);
        await Pass(s);
        Assert.False(Assert.Single(await NoticesOf(item, "arrival")).Told);
        Assert.DoesNotContain(thread.Items, m => m.Text.Contains(item.ToString("D")));

        var models = new ModelStore(fixture.Source);
        await models.Limit(c.Id, "acct-a", "model-one", "five_hour", DateTimeOffset.UtcNow.AddHours(1), "notice", 0, null, null, "observed", null, default);
        await s.Store.SetMode(s.App, c.Id, DispatchSettings.On, "DEMO", default);
        await Pass(s);
        Assert.False(Assert.Single(await NoticesOf(item, "arrival")).Told);
        Assert.DoesNotContain(thread.Items, m => m.Text.Contains(item.ToString("D")));
        Assert.Equal(1L, await Count("SELECT count(*) FROM work_approvals WHERE ticket=@t AND waiting_until>now()", ("t", item)));

        await models.ClearLimit(c.Id, "acct-a", ["model-one", "*"], s.App, default);
        await Pass(s);
        Assert.True(Assert.Single(await NoticesOf(item, "arrival")).Told);
        Assert.Contains("Its workers run on alpha:", Assert.Single(thread.Items, m => m.Text.Contains($"- arrival on ticket {item:D}")).Text);
    }

    // 18i. What the feeds give: Projects' work.dispatch and Agent Team's summary in the contract's shape; a lead and a worker
    // of a lane named on the sessions feed; the timeline's dispatch items; Outside T3 without dispatched claims.
    [PostgresFact] public async Task Feeds_WorkDispatchShape_SessionsRoles_TimelineKind_OutsideExcludesDispatchClaims()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, grant, lead) = await Handed(s, board, "Clear the gutters.");
        var target = await WorkerTarget(s, item);
        var worker = Delegate(t3, lead, "t3/demo-gutters", target.Instance, target.Model);
        await s.Runtime.ObserveAll(default);
        await Claim(s, item, grant, worker: "gutter-clearer", target: target.Name, branch: "t3/demo-gutters");
        await s.Store.ObserveLanes(c.Id, default);
        var view = (await s.Store.Views([item], default))[item];
        Schemas.ValidDef(Schemas.Folder("mcp"), "app_dashboards.output.schema.json", "dispatch-ticket", view);
        Assert.Equal(("working", worker, lead), ((string?)view["state"], (string?)view["worker"], (string?)view["lead"]));
        var feed = await s.Runtime.Feed(null, default);
        Schemas.ValidDef(Schemas.Folder("mcp"), "app_dashboards.output.schema.json", "dispatch-summary", feed["dispatch"]);
        var sessions = feed["sessions"]!.AsArray();
        Assert.Equal("lead", (string?)sessions.Single(x => (string?)x!["thread"] == lead)!["dispatch"]!["role"]);
        var w = sessions.Single(x => (string?)x!["thread"] == worker)!["dispatch"]!;
        Assert.Equal(("worker", item.ToString("D"), "t3/demo-gutters"), ((string?)w["role"], (string?)w["work"], (string?)w["lane"]));
        // A claim outside dispatch is Outside T3; the dispatched one is not.
        var other = await Work(s, "Sweep the yard.");
        await new MemoryStore(fixture.Source).ClaimWork(s.House, other, null, "DEMO helper - demo-agent", await Rev(other), MemoryLogins.Mcp, default);
        var team = await new AgentTeam(fixture.Source, s.Runtime).Feed(s.App, null, default);
        var outside = team["outside"]!.ToJsonString();
        Assert.Contains("DEMO helper", outside);
        Assert.DoesNotContain("gutter-clearer", outside);
        Assert.Contains(team["timeline"]!.AsArray(), e => (string?)e!["kind"] == "dispatch");
        Schemas.ValidDef(Schemas.Folder("mcp"), "app_dashboards.output.schema.json", "dispatch-summary", team["dispatch"]);
    }

    // 18j. A worker a lead delegated off the first target of its order is recorded as launched there, once, so it moves back.
    [PostgresFact] public async Task FirstFollowedWorker_OffRankZero_GetsALaunchMove()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, grant, lead) = await Handed(s, board, "Net the strawberries.");
        Assert.Equal("alpha", (await WorkerTarget(s, item)).Name);
        var worker = Delegate(t3, lead, "t3/demo-berries", "acct-b", "model-two");
        await s.Runtime.ObserveAll(default);
        await Claim(s, item, grant, worker: "netter", target: "beta", branch: "t3/demo-berries");
        await Pass(s);
        await Pass(s);
        Assert.Equal(1L, await Count("SELECT count(*) FROM model_moves WHERE thread=@t AND why='launch' AND role='worker'", ("t", worker)));
    }

    // Item 7. A person's own project of the same slug is not the T3's: the hand-off still works and admission still hands.
    [PostgresFact] public async Task Handoff_AndAdmission_IgnoreAnotherSubjectsProjectOfTheSameSlug()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await MemoryRows.Run(fixture.Source, """
            INSERT INTO memory_projects(id,subject_id,slug,name,author_id) SELECT gen_random_uuid(),'alex',@s,'DEMO a person''s own',@a
            WHERE NOT EXISTS(SELECT 1 FROM memory_projects WHERE subject_id='alex' AND slug=@s)
            """, ("s", Demo), ("a", "alex"));
        try
        {
            var (item, _, _) = await Handed(s, board, "Weed the path.");
            Assert.NotNull(await LeadOf(item));
            var next = await Work(s, "Edge the path.");
            await Receipt(s, board, $"dispatch/1 {Demo} +{next}");
            await s.Dispatch.Tick(default);
            Assert.Equal(await LeadOf(item), await LeadOf(next));
        }
        finally { await MemoryRows.Run(fixture.Source, "DELETE FROM memory_projects WHERE subject_id='alex' AND slug=@s", ("s", Demo)); }
    }

    // Item 10. Pause and Resume on Agent Team reach only a T3 of a subject its reader reads.
    [PostgresFact] public async Task AgentTeam_PauseRefusedForAT3OutsideTheReadersSubjects()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        var team = new AgentTeam(fixture.Source, s.Runtime);
        var change = JsonSerializer.SerializeToElement(new { mode = "paused", connection = c.Id.ToString("D") });
        var refused = await Assert.ThrowsAsync<DashboardWriteRefused>(() => team.Act(s.App, Guid.NewGuid(), 1, "dispatch", "dispatch", change,
            new HashSet<string> { "alex" }, default));
        Assert.Contains("not one you can see", refused.Message);
        Assert.Equal(DispatchSettings.On, (await s.Store.Settings(c.Id, default))!.Mode);
        await team.Act(s.App, Guid.NewGuid(), 1, "dispatch", "dispatch", change, new HashSet<string> { RhythmConfig.Household }, default);
        Assert.Equal(DispatchSettings.Paused, (await s.Store.Settings(c.Id, default))!.Mode);
    }

    // Item 14. The upgrade message to a lead whose thread T3 no longer has is closed, not tried every pass.
    [PostgresFact] public async Task UpgradeNotice_ToAThreadThatIsGone_IsClosed()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, _, lead) = await Handed(s, board, "Fix the shed roof.");
        var leadId = (await LeadOf(item))!.Value;
        var notice = (await s.Store.Notice(c.Id, "upgrade", null, "lead", leadId, null, null, $"upgrade:106:{leadId}", default))!.Value;
        t3.Threads.Remove(lead);
        await s.Runtime.ObserveAll(default);
        await s.Dispatch.Tick(default);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE id=@n AND closed_at IS NOT NULL AND told_at IS NULL", ("n", notice)));
    }

    // Item 12. A lead is told never to start a dispatched worker in a linked environment.
    [Fact] public void LeadInstructions_KeepWorkersInThisEnvironment() =>
        Assert.Contains("never with an environmentId", Dispatcher.LeadInstructions);

    // The rule for rework on a pinned ticket, in the lead's instructions and its Review notice.
    [Fact] public void LeadsAreToldReworkOnAPinnedTicketGoesToAWorkerOnATargetThePinAllows()
    {
        Assert.Contains("rework goes to a worker on a target that satisfies the pin and ends in that worker's closing report", Dispatcher.LeadInstructions);
        Assert.Contains("rework goes to a worker on a target that satisfies the pin and ends in that worker's closing report",
            Dispatcher.LeadLine("review"));
    }

    // A renewal that changes a dispatched claim's label is checked like a new claim; one to another kind of label is refused.
    [PostgresFact] public async Task ARenewalUnderAnotherLabel_IsChecked()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, grant, _) = await Handed(s, board, "Repot the fern.", ["model-require:alpha"]);
        var claim = await Claim(s, item, grant, worker: "potter", target: "alpha", branch: "t3/demo-fern");
        var store = new MemoryStore(fixture.Source);
        // Renewed under a target that does not satisfy the pin: refused, the label kept.
        var pinned = await Assert.ThrowsAsync<MemoryRefused>(() => store.ClaimWork(s.House, item, claim.Claimed!.Id, Label(grant, "potter", "beta"), null, MemoryLogins.Mcp, default,
            "t3/demo-fern"));
        Assert.Equal("pinned", pinned.Code);
        Assert.Contains("keeps its \"T3 dispatch/\" label",
            await Refused(() => store.ClaimWork(s.House, item, claim.Claimed!.Id, "DEMO helper - demo-agent", null, MemoryLogins.Mcp, default, "t3/demo-fern")));
        Assert.Equal(Label(grant, "potter", "alpha"), await MemoryRows.Scalar(fixture.Source, "SELECT label FROM memory_work_claims WHERE memory_id=@i", ("i", item)));
        // Renewed under its own label: fine.
        var renewed = await store.ClaimWork(s.House, item, claim.Claimed!.Id, null, null, MemoryLogins.Mcp, default, "t3/demo-fern");
        Assert.True(renewed.Claimed!.Renewed);
    }

    // ---- the second review ----

    // A dispatched claim that ran out keeps its row; the next claim takes it, under any label: a person's in the app, and an
    // agent's own once dispatch no longer holds the ticket (migration 108 refuses an agent's plain claim on a ticket still
    // handed to a lead, whatever row it overwrites). Only a live claim's renewal keeps its dispatched label.
    [PostgresFact] public async Task AnExpiredDispatchedClaim_ThenPlainClaims_AreAccepted()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var store = new MemoryStore(fixture.Source);
        var app = new MemoryCall("app", "DEMO app");
        async Task<(Guid Item, Guid Grant)> Expired(string words)
        {
            var (item, grant, _) = await Handed(s, board, words);
            await Claim(s, item, grant, worker: "weeder", branch: "t3/demo-" + Guid.NewGuid().ToString("N")[..6]);
            await MemoryRows.Run(fixture.Source, "UPDATE memory_work_claims SET claimed_at=now()-interval '3 hours',expires_at=now()-interval '1 second' WHERE memory_id=@i",
                ("i", item));
            return (item, grant);
        }
        var (byPerson, _) = await Expired("Weed the beds.");
        Assert.NotNull((await store.ClaimWork(s.App, byPerson, null, null, null, app, default)).Claimed);
        var (byAgent, _) = await Expired("Weed the borders.");
        Assert.Contains("Rhythm's dispatch has handed this ticket to a lead in T3, so a claim outside dispatch is refused",
            await Refused(() => store.ClaimWork(s.House, byAgent, null, "DEMO owner session - demo-agent", null, MemoryLogins.Mcp, default)));
        await MemoryRows.Run(fixture.Source, "UPDATE work_approvals SET withdrawn_at=now(),withdrawn_how='owner' WHERE ticket=@i AND withdrawn_at IS NULL", ("i", byAgent));
        Assert.NotNull((await store.ClaimWork(s.House, byAgent, null, "DEMO owner session - demo-agent", null, MemoryLogins.Mcp, default)).Claimed);
        var (withdrawn, grant) = await Expired("Weed the path.");
        await MemoryRows.Run(fixture.Source, "UPDATE work_approvals SET withdrawn_at=now(),withdrawn_how='owner' WHERE ticket=@i AND withdrawn_at IS NULL", ("i", withdrawn));
        Assert.Contains("not in force", await Refused(() => store.ClaimWork(s.House, withdrawn, null, Label(grant, "weeder", "alpha"), null, MemoryLogins.Mcp, default, "t3/demo-path")));
        Assert.NotNull((await store.ClaimWork(s.App, withdrawn, null, null, null, app, default)).Claimed);
    }

    // Rework in Review is work: a worker's closing report under a target the ticket's require pin refuses is refused (the
    // claim in Review is let through, as a verification is); under a target that satisfies it, it is recorded.
    [PostgresFact] public async Task ReworkInReview_UnderATargetThePinRefuses_ItsClosingReportIsRefused()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, false);
        var (item, grant, lead) = await Handed(s, board, "Lay the path.", ["model-require:alpha"]);
        const string branch = "t3/demo-path";
        Delegate(t3, lead, branch, "acct-a", "model-one");
        await s.Runtime.ObserveAll(default);
        await Claim(s, item, grant, worker: "layer", target: "alpha", branch: branch);
        await WorkReports.Close(fixture.Source, s.House, item, branch: branch);
        Assert.Equal("review", await State(item));
        await Claim(s, item, grant, worker: "reworker", target: "beta", branch: branch);
        var refused = await Assert.ThrowsAsync<MemoryRefused>(() => WorkReports.Close(fixture.Source, s.House, item, "DEMO reworked on beta.", branch));
        Assert.Equal("pinned", refused.Code);
        Assert.Contains("Rework in Review: This ticket requires alpha, and beta does not satisfy it", refused.Message);
        Assert.Equal(1L, await Count("SELECT count(*) FROM work_receipts WHERE ticket=@i AND kind='closing'", ("i", item)));
        await new MemoryStore(fixture.Source).ReleaseWork(s.House, item, await WorkReports.LiveClaim(fixture.Source, item), MemoryLogins.Mcp, default);
        await Claim(s, item, grant, worker: "reworker", target: "alpha", branch: branch);
        await WorkReports.Close(fixture.Source, s.House, item, "DEMO reworked on alpha.", branch);
        Assert.Equal(2L, await Count("SELECT count(*) FROM work_receipts WHERE ticket=@i AND kind='closing'", ("i", item)));
    }

    // A fork or a side chat of a lead's thread (T3 lists it with the lead as parent, relationship fork) is not dispatch's:
    // not followed, it renews nothing, and it does not count for the pin.
    [PostgresFact] public async Task AForkOfALeadsThread_IsNotADispatchWorker()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, grant, lead) = await Handed(s, board, "Graft the apple tree.", ["model-require:alpha"]);
        const string branch = "t3/demo-apple";
        await Claim(s, item, grant, worker: "grafter", target: "alpha", branch: branch);
        var fork = Session(t3, "side-chat", branch, "acct-b", "model-two", parent: lead);
        t3.Threads[fork].Relationship = "fork";
        await s.Runtime.ObserveAll(default);
        await s.Store.ObserveLanes(c.Id, default);
        Assert.Equal(false, await MemoryRows.Scalar(fixture.Source, "SELECT dispatch_thread(@c,@t)", ("c", c.Id), ("t", fork)));
        Assert.DoesNotContain(await new ModelStore(fixture.Source).Followed(c.Id, default), f => f.Thread == fork);
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work_claims SET expires_at=now()+interval '10 minutes' WHERE memory_id=@i", ("i", item));
        Assert.Equal("idle", await s.Store.Renew(await DispatchPrincipal(), c.Id, item, default));
        Assert.Equal(0, await s.Store.PinBreach(await DispatchPrincipal(), c.Id, default));
    }

    // A T3 of a person dispatches a household project its mapping names (the person has no project of that slug), and its
    // own project of the slug once it has one; a household T3 never a person's own.
    [PostgresFact] public async Task ATThreeOfAPerson_DispatchesAHouseholdProject_UnlessThePersonHasOneOfTheSlug()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3, mode: DispatchSettings.Paused);
        var item = await Work(s, "Check the garden.");
        var household = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT project_id FROM memories WHERE id=@i", ("i", item)))!;
        async Task<object?> Of(Guid project) => await MemoryRows.Scalar(fixture.Source, "SELECT dispatch_connection_of(@p)", ("p", project));
        Assert.Equal(c.Id, await Of(household));
        var own = Guid.NewGuid();
        try
        {
            await MemoryRows.Run(fixture.Source, "INSERT INTO memory_projects(id,subject_id,slug,name,author_id) VALUES(@p,'alex',@s,'DEMO alex''s own','alex')", ("p", own), ("s", Demo));
            Assert.Equal(c.Id, await Of(household));
            Assert.True(await Of(own) is null or DBNull);
            await MemoryRows.Run(fixture.Source, "UPDATE connector_connections SET subject_id='alex' WHERE id=@c", ("c", c.Id));
            Assert.Equal(c.Id, await Of(own));
            Assert.True(await Of(household) is null or DBNull);
            await MemoryRows.Run(fixture.Source, "DELETE FROM memory_projects WHERE id=@p", ("p", own));
            Assert.Equal(c.Id, await Of(household));
        }
        finally
        {
            await MemoryRows.Run(fixture.Source, "UPDATE connector_connections SET subject_id='household' WHERE id=@c; DELETE FROM memory_projects WHERE id=@p",
                ("c", c.Id), ("p", own));
        }
    }

    // ---- the third review ----

    // A rework's closing report in Review after the approval was withdrawn meanwhile is recorded, as before: there is no
    // approval's pool to judge its label by.
    [PostgresFact] public async Task AReworkClosing_AfterTheApprovalWasWithdrawn_IsRecorded()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, false);
        var (item, grant, lead) = await Handed(s, board, "Probe the path.", ["model-require:alpha"]);
        const string branch = "t3/demo-probe";
        Delegate(t3, lead, branch, "acct-a", "model-one");
        await s.Runtime.ObserveAll(default);
        await Claim(s, item, grant, worker: "layer", target: "alpha", branch: branch);
        await WorkReports.Close(fixture.Source, s.House, item, branch: branch);
        Assert.Equal("review", await State(item));
        await Claim(s, item, grant, worker: "reworker", target: "alpha", branch: branch);
        await MemoryRows.Run(fixture.Source, "UPDATE work_approvals SET withdrawn_at=now(),withdrawn_how='owner' WHERE ticket=@i AND withdrawn_at IS NULL", ("i", item));
        await WorkReports.Close(fixture.Source, s.House, item, "DEMO reworked on alpha.", branch);
        Assert.Equal(2L, await Count("SELECT count(*) FROM work_receipts WHERE ticket=@i AND kind='closing'", ("i", item)));
    }

    // Two T3s with settings both map the household's project; a person's T3 (with no project of that slug) is the older:
    // the household's own T3 dispatches it.
    [PostgresFact] public async Task TwoT3sMapAHouseholdProject_TheHouseholdsOwnT3DispatchesIt()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3, mode: DispatchSettings.Paused);
        var household = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT id FROM memory_projects WHERE subject_id='household' AND slug=@s", ("s", Demo)))!;
        var person = Guid.NewGuid();
        await MemoryRows.Run(fixture.Source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,managed_by,mode,account,settings,created_at)
              SELECT @n,connector,origin,'alex','DEMO alex T3',managed_by,mode,'env-demo-alex',settings,created_at-interval '1 day' FROM connector_connections WHERE id=@c;
            INSERT INTO dispatch_settings(connection_id,mode) VALUES(@n,'paused');
            """, ("n", person), ("c", c.Id));
        Assert.Equal(c.Id, await MemoryRows.Scalar(fixture.Source, "SELECT dispatch_connection_of(@p)", ("p", household)));
        // With the household's own T3 gone, the person's dispatches it.
        await MemoryRows.Run(fixture.Source, "DELETE FROM dispatch_settings WHERE connection_id=@c", ("c", c.Id));
        Assert.Equal(person, await MemoryRows.Scalar(fixture.Source, "SELECT dispatch_connection_of(@p)", ("p", household)));
    }

    // ---- the hand-off fix for clients that send choice as JSON text, on the branch's own path ----

    // T3's record of a dispatch_handoff call, its input as the client sent it: here choice as JSON text, as a client given
    // no type for the argument sends it and T3 keeps it.
    static JsonObject RecordedCall(FakeT3 t3, string thread, Guid decision, string choiceText) => new()
    {
        ["sourceThreadId"] = thread, ["runId"] = t3.Threads[thread].Runs[^1].Id, ["type"] = "dynamic_tool", ["visibility"] = "local", ["status"] = "running",
        ["text"] = new JsonObject { ["toolName"] = "mcp__demo_server__dispatch_handoff",
            ["input"] = new JsonObject { ["decisionId"] = decision.ToString("D"), ["choice"] = choiceText } }.ToJsonString(),
    };

    // The harness tools in process, as an AI client reaches them over /mcp, for the household's own login.
    async Task<MemoryToolClient> HandoffTools(Stack s, Database? database = null)
    {
        var config = MemoryToolSettings.With("tools: on, work: on");
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<Microsoft.AspNetCore.Http.IHttpContextAccessor>(services, new HarnessLogin(s.House));
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, database ?? fixture.Db);
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, config);
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, new Retrieval(fixture.Db));
        var registry = s.Host.Registry;
        Assert.NotNull(registry);
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, registry);
        return await MemoryToolClient.Start(Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services), config);
    }

    static async Task<JsonObject> Handoff(MemoryToolClient tools, Guid decision, string choiceText)
    {
        var r = await tools.Raw("dispatch_handoff", new Dictionary<string, object?> { ["decisionId"] = decision.ToString("D"), ["choice"] = choiceText });
        Assert.True(r.IsError != true, MemoryToolClient.Text(r));
        return JsonNode.Parse(MemoryToolClient.Text(r))!.AsObject();
    }

    // An orchestrator's decision and a lead's propose, each sent through dispatch_handoff with choice as JSON text while
    // T3's record of the call holds that same text, are confirmed and applied; a record of a different choice's text
    // confirms nothing. tools/list gives choice as an object.
    [PostgresFact] public async Task Handoff_ChoiceSentAsJsonText_AndRecordedSo_IsConfirmedAndApplied()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var item = await Work(s, "Lay the stepping stones.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
        await s.Dispatch.Tick(default);
        await using var tools = await HandoffTools(s);
        var listed = (await tools.Client.ListToolsAsync()).Single(x => x.Name == "dispatch_handoff");
        Assert.Equal("object", listed.JsonSchema.GetProperty("properties").GetProperty("choice").GetProperty("type").GetString());

        // The orchestrator appoints a lead, sending choice as JSON text.
        var appoint = new JsonObject
        {
            ["project"] = Demo, ["op"] = "appoint", ["title"] = "Path lead", ["baseRef"] = "main", ["reason"] = "DEMO one lead for the path.",
            ["tickets"] = new JsonArray(item.ToString("D")),
        }.ToJsonString();
        var decision = Guid.NewGuid();
        // T3 holds no record of the call yet, then the text of another choice: nothing is confirmed or applied.
        Assert.Equal(false, (bool?)(await Handoff(tools, decision, appoint))["sourceConfirmed"]);
        var other = JsonNode.Parse(appoint)!.AsObject();
        other["reason"] = "DEMO another reason.";
        t3.Threads[FakeT3.Manual].ToolActivity.Add(RecordedCall(t3, FakeT3.Manual, decision, other.ToJsonString()));
        Assert.Equal(false, (bool?)(await Handoff(tools, decision, appoint))["sourceConfirmed"]);
        Assert.Null(await LeadOf(item));
        // T3's record holds the same text: confirmed, and the lead is made with the ticket.
        t3.Threads[FakeT3.Manual].ToolActivity.Add(RecordedCall(t3, FakeT3.Manual, decision, appoint));
        Assert.Equal(true, (bool?)(await Handoff(tools, decision, appoint))["sourceConfirmed"]);
        var lead = (await LeadOf(item))!.Value;
        var thread = (await LeadThread(item))!;

        // The lead gives the ticket back, sending choice as JSON text, recorded so in its own thread.
        var propose = new JsonObject
        {
            ["project"] = Demo, ["op"] = "propose", ["lead"] = lead.ToString("D"), ["tickets"] = new JsonArray(item.ToString("D")),
            ["reason"] = "DEMO this belongs to the garden lead.",
        }.ToJsonString();
        var proposal = Guid.NewGuid();
        Assert.Equal(false, (bool?)(await Handoff(tools, proposal, propose))["sourceConfirmed"]);
        Assert.Equal(lead, await LeadOf(item));
        t3.Threads[thread].ToolActivity.Add(RecordedCall(t3, thread, proposal, propose));
        Assert.Equal(true, (bool?)(await Handoff(tools, proposal, propose))["sourceConfirmed"]);
        Assert.Null(await LeadOf(item));
    }
}
