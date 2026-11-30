using System.Text.Json.Nodes;
using Knowledge;
using Knowledge.Cli;
using Knowledge.Connectors;
using Knowledge.Mcp;
using ModelContextProtocol;
using ModelContextProtocol.Client;

namespace Knowledge.Tests;

// Dispatch's own behaviour on the twelve tables (docs/dev/dispatch.md): admission, the claim and its checks, the notices a
// lead is told once, the hand-off tool's operations, ending work, the board's names and the settings of each T3.
public sealed partial class DispatchTests
{
    // An approved ticket of the demo project handed to the project's first lead, launched: the ticket, its grant and the
    // lead's thread.
    async Task<(Guid Item, Guid Grant, string Lead)> Handed(Stack s, Guid board, string words, string[]? tags = null)
    {
        var item = await Work(s, words, tags: tags);
        var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
        if (await LeadOf(item) is null && await Count("SELECT count(*) FROM dispatch_leads WHERE state<>'closed'") == 0) await Appoint(s, Demo);
        await s.Dispatch.Tick(default);
        return (item, grant, (await LeadThread(item))!);
    }

    async Task<string> State(Guid item) => (string)(await MemoryRows.Scalar(fixture.Source, "SELECT state FROM memory_work WHERE memory_id=@i", ("i", item)))!;

    async Task<Guid> Operator() => await new Principals(fixture.Source).System(Dispatcher.OperatorName, default);

    // How many of the 14 tables migration 109 dropped still exist: none.
    async Task<long> OldTables() => await Count("""
        SELECT count(*) FROM unnest(ARRAY['pickup_assignments','pickup_capacity','pickup_followups','pickup_leads','pickup_manual_owners',
          'pickup_policies','pickup_receipts','pickup_resumes','pickup_route_decisions','pickup_route_requests','pickup_standing',
          'pickup_waits','pickup_work_outcomes','agent_links']) t WHERE to_regclass(t) IS NOT NULL
        """);

    // 33. Good to go, the arrival naming the worker target, a worker's claim under a name it chose, its closing report,
    // Review, the lead's own verifying claim (under its own name and the target it runs on, which the ticket's require pin
    // does not allow: a verification is not the work), Done where its project may ship; the lead never calls
    // dispatch_handoff, and every write lands in the twelve tables: the old ones do not exist.
    [PostgresFact] public async Task TicketRun_OnTheTwelveTables()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, true);
        Assert.Equal(0L, await OldTables());
        var item = await Work(s, "Mend the garden gate.", tags: ["model-require:alpha"]);
        var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
        await Appoint(s, Demo);
        await s.Dispatch.Tick(default);
        var lead = (await LeadThread(item))!;
        // The lead's brief names the ticket, its approval and the delegate_task target its worker runs on.
        var brief = (string)t3.Launches[^1]["message"]!;
        Assert.Contains(item.ToString("D"), brief);
        Assert.Contains(grant.ToString("D"), brief);
        Assert.Contains("providerInstanceId", brief);
        var target = await WorkerTarget(s, item);
        var branch = "t3/demo-gate-lane";
        Delegate(t3, lead, branch, target.Instance, target.Model);
        await s.Runtime.ObserveAll(default);
        var claim = await Claim(s, item, grant, worker: "gate-fixer", target: target.Name, branch: branch);
        Assert.Equal("active", await State(item));
        Assert.Equal("gate-fixer", await MemoryRows.Scalar(fixture.Source, "SELECT assignee_label FROM memory_work WHERE memory_id=@i", ("i", item)));
        var closing = await WorkReports.Report(fixture.Source, s.House, item, claim.Claimed!.Id, await Rev(item), "closing",
            new JsonObject { ["outcome"] = "The gate swings and latches." });
        Assert.Equal("review", (string?)closing["tickets"]![0]!["state"]);
        Assert.Contains(await Notices(item), n => n.Event == "review" && n.Role == "lead");
        // The lead verifies under its own name and its own target (beta), on the same approval and lane.
        Assert.Equal("alpha", target.Name);
        var verifying = await Claim(s, item, grant, worker: "gate-lead", target: "beta", branch: branch);
        var verified = await WorkReports.Report(fixture.Source, s.House, item, verifying.Claimed!.Id, await Rev(item), "receipt", new JsonObject
        {
            ["outcome"] = "Opened and closed it twice.",
            ["verified"] = new JsonObject { ["criterion"] = "DEMO: Mend the garden gate.", ["evidence"] = "Opened and closed it twice." },
        });
        Assert.Equal("done", (string?)verified["tickets"]![0]!["state"]);
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='decision' AND actor=@l", ("l", lead)));
        Assert.Equal(0L, await OldTables());
    }

    // 9. No lead: one request to the orchestrator, which a later ticket joins, closed once the lead takes them.
    [PostgresFact] public async Task Admission_NoLead_OneRequestToTheOrchestrator_LaterTicketsJoinIt_ClosedWhenHanded()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var first = await Work(s, "Weed the beds.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{first}");
        await s.Dispatch.Tick(default);
        var second = await Work(s, "Water the beds.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{second}");
        await s.Dispatch.Tick(default);
        var requests = (await Notices()).Where(n => n.Event == "request").ToArray();
        Assert.Single(requests);
        Assert.Equal("orchestrator", requests[0].Role);
        Assert.Null(await LeadOf(first));
        await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, new JsonObject
        {
            ["project"] = Demo, ["op"] = "appoint", ["title"] = "Bed lead", ["baseRef"] = "main", ["reason"] = "One lead for the beds.",
            ["generation"] = 7,
        }, default);
        await s.Dispatch.Tick(default);
        Assert.NotNull(await LeadOf(first));
        Assert.Equal(await LeadOf(first), await LeadOf(second));
        Assert.All((await Notices()).Where(n => n.Event == "request"), n => Assert.True(n.Closed));
    }

    // 10. Two passes (two engines) at once hand each approval once.
    [PostgresFact] public async Task Admission_NeverHandsOneApprovalTwice()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (_, _, _) = await Handed(s, board, "Prune the roses.");
        var more = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            var item = await Work(s, $"Tie up rose {i}.");
            await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
            more.Add(item);
        }
        var other = await Start(t3, s.App, s.House);
        await Task.WhenAll(s.Dispatch.Tick(default), other.Dispatch.Tick(default), s.Dispatch.Tick(default));
        foreach (var item in more)
        {
            Assert.NotNull(await LeadOf(item));
            Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='arrival' AND ticket=@i", ("i", item)));
        }
    }

    // 12-17. The claim: its label, its approval, its lead, its branch, the require pin, and who holds the ticket.
    [PostgresFact] public async Task Claim_IsCheckedAgainstItsLabelApprovalLeadBranchAndPin()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, grant, lead) = await Handed(s, board, "Fix the shed door.");
        var store = new MemoryStore(fixture.Source);
        async Task<string> Labelled(string label, string? branch = "t3/demo-shed") =>
            await Refused(async () => await store.ClaimWork(s.House, item, null, label, await Rev(item), MemoryLogins.Mcp, default, branch));
        // The old label: refused with the pointer to the new one.
        Assert.Contains("T3 dispatch/<approval>/<you> - <target>\" since Rhythm renamed", await Labelled($"T3 pickup/{grant:D}/demo-worker - alpha"));
        // Another shape, and a worker name past 28 characters: refused saying what to shorten.
        Assert.Contains("at most 28 characters", await Labelled($"T3 dispatch/{grant:D}/demo-worker"));
        Assert.Contains("at most 28 characters", await Labelled(Label(grant, new string('w', 29))));
        // No branch: refused before the call.
        Assert.Contains("names its branch", await Labelled(Label(grant), null));
        // A grant not in force.
        Assert.Contains("not in force", await Labelled(Label(Guid.NewGuid())));
        Assert.Equal("ready", await State(item));
        // On a branch: claimed; the same approval Active under another name is refused, never taken over.
        await Claim(s, item, grant, worker: "shed-fixer", branch: "t3/demo-shed");
        // Its claim runs out with the ticket still Active under that worker's name: another name is refused, never taken over.
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work_claims SET claimed_at=now()-interval '2 hours',expires_at=now()-interval '1 second' WHERE memory_id=@i", ("i", item));
        var taken = await Assert.ThrowsAsync<MemoryRefused>(() => Claim(s, item, grant, worker: "someone-else", branch: "t3/demo-shed"));
        Assert.Equal("claimed", taken.Code);
        Assert.Contains("shed-fixer", taken.Message);
        Assert.Contains("is not taken over", taken.Message);
        // The same worker claims again.
        await Claim(s, item, grant, worker: "shed-fixer", branch: "t3/demo-shed");
        // An approval not handed to a lead (dispatch paused, so nothing hands it): not the worker's to claim yet.
        await s.Store.SetMode(s.App, c.Id, DispatchSettings.Paused, "DEMO", default);
        var waiting = await Work(s, "Oil the shed hinge.");
        var waitingGrant = await Receipt(s, board, $"dispatch/1 {Demo} +{waiting}");
        Assert.Contains("has not handed this approval to a lead", await Refused(() => Claim(s, waiting, waitingGrant, branch: "t3/demo-hinge")));
        // A dispatched claim made in SQL without a lane is refused at commit, and nothing is claimed.
        var unlaned = await Work(s, "Sweep the shed.");
        var unlanedGrant = await Receipt(s, board, $"dispatch/1 {Demo} +{unlaned}");
        Assert.True(await s.Store.Hand(await Operator(), unlaned, (await LeadOf(item))!.Value, "route", default));
        Assert.NotNull(await MemoryRows.Fails(fixture.Source, """
            INSERT INTO memory_work_claims(memory_id,claim_id,label,claimed_by,channel,claimed_at,expires_at)
            VALUES(@i,gen_random_uuid(),@l,@p,'mcp',now(),now()+interval '1 hour')
            """, ("i", unlaned), ("l", Label(unlanedGrant)), ("p", s.House)));
        Assert.Equal(0L, await Count("SELECT count(*) FROM memory_work_claims WHERE memory_id=@i", ("i", unlaned)));
        _ = lead;
    }

    // 14. A require pin: refused for a target that does not satisfy it or names none, accepted for one that does; a prefer
    // pin is not checked at the claim.
    [PostgresFact] public async Task Claim_RequirePin_RefusedForATargetThatDoesNotSatisfyIt_AcceptedForOneThatDoes()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (pinned, grant, _) = await Handed(s, board, "Graft the apple tree.", ["model-require:alpha"]);
        var no = await Assert.ThrowsAsync<MemoryRefused>(() => Claim(s, pinned, grant, target: "beta", branch: "t3/demo-graft"));
        Assert.Equal(("pinned", true), (no.Code, no.Message.Contains("requires alpha, and beta does not satisfy it")));
        var unknown = await Assert.ThrowsAsync<MemoryRefused>(() => Claim(s, pinned, grant, target: "nosuch", branch: "t3/demo-graft"));
        Assert.Contains("No target of the model pool is named nosuch", unknown.Message);
        await Claim(s, pinned, grant, target: "alpha", branch: "t3/demo-graft");
        var (prefer, preferGrant, _) = await Handed(s, board, "Water the apple tree.", ["model:alpha"]);
        await Claim(s, prefer, preferGrant, target: "beta", branch: "t3/demo-water");
        Assert.Equal("active", await State(prefer));
    }

    // 20, 21. What happens to a handed ticket is told to its lead once: Review, released back to Ready, withdrawn by the
    // board, by an Undo of its Good to go, or from the terminal.
    [PostgresFact] public async Task Follow_And_Withdrawal_TellTheLeadOnce()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (released, grant, _) = await Handed(s, board, "Clean the pond.");
        var claim = await Claim(s, released, grant, branch: "t3/demo-pond");
        await new MemoryStore(fixture.Source).ReleaseWork(s.House, released, claim.Claimed!.Id, MemoryLogins.Mcp, default);
        Assert.Equal("ready", await State(released));
        await s.Dispatch.Tick(default);
        await s.Dispatch.Tick(default);
        var why = (string?)await MemoryRows.Scalar(fixture.Source, """
            SELECT concat_ws(' / ',a.lead::text,l.state,w.state,(work_lane_of(a.ticket)).id::text,(memory_work_claim(a.ticket)).claim_id::text,l.connection_id::text,
              (SELECT string_agg(event||':'||coalesce(summary,''),',') FROM dispatch_log WHERE ticket=a.ticket))
            FROM work_approvals a LEFT JOIN dispatch_leads l ON l.id=a.lead JOIN memory_work w ON w.memory_id=a.ticket WHERE a.ticket=@i AND a.withdrawn_at IS NULL
            """, ("i", released));
        Assert.True((await Notices(released)).Count(n => n.Event == "interrupted" && n.Role == "lead") == 1, why);
        // The board's "-": withdrawn, told once.
        var (boarded, _, lead) = await Handed(s, board, "Net the pond.");
        // Between its turns the lead is told of it; a lead never told of a ticket is not told of its withdrawal.
        Finish(t3, lead);
        await Pass(s);
        Assert.Contains(await Notices(boarded), n => n.Event == "arrival" && n.Told);
        await Receipt(s, board, $"dispatch/1 {Demo} -{boarded}");
        await s.Dispatch.Tick(default);
        Assert.Single(await Notices(boarded), n => n.Event == "withdrawn" && n.Role == "lead");
        // An Undo of the Good to go.
        var (undone, undoneGrant, _) = await Handed(s, board, "Feed the fish.");
        Finish(t3, lead);
        await Pass(s);
        await MemoryRows.Run(fixture.Source, "UPDATE dashboard_writes SET undone_at=now(),undone_by=@p WHERE entry=@e", ("p", s.App), ("e", undoneGrant));
        Assert.Null(await LeadOf(undone));
        Assert.Single(await Notices(undone), n => n.Event == "withdrawn");
        // The terminal's end: withdrawn, its live claim ended, told once; ending twice changes nothing.
        var (ended, endedGrant, _) = await Handed(s, board, "Skim the pond.");
        await Claim(s, ended, endedGrant, branch: "t3/demo-skim");
        var (code, text) = await Command("", "end", ended.ToString("D"), "--reason", "DEMO no longer wanted");
        Assert.True(code == 0, text);
        Assert.Equal(0L, await Count("SELECT count(*) FROM memory_work_claims WHERE memory_id=@i AND expires_at>now()", ("i", ended)));
        Assert.Null(await LeadOf(ended));
        Assert.Single(await Notices(ended), n => n.Event == "withdrawn");
        var again = await s.Store.EndTicket(await Operator(), ended, "DEMO again", default);
        Assert.NotEqual(true, (bool?)again["ended"]);
        Assert.Single(await Notices(ended), n => n.Event == "withdrawn");
    }

    // 25. Ending a lead gives back its unstarted tickets and leaves started ones as gaps the orchestrator is told of.
    [PostgresFact] public async Task EndLead_GivesBackUnstarted_LeavesStartedAsGaps()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (started, grant, _) = await Handed(s, board, "Build the compost bin.");
        var (unstarted, _, _) = await Handed(s, board, "Turn the compost.");
        await Claim(s, started, grant, branch: "t3/demo-compost");
        var lead = (await LeadOf(started))!.Value;
        var ended = await s.Store.EndLead(await Operator(), lead, "DEMO lead retired", default);
        Assert.True((bool?)ended["ended"] == true, ended.ToJsonString());
        Assert.Null(await LeadOf(unstarted));
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_owner_gaps WHERE item=@i", ("i", started)));
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_owner_gaps WHERE item=@i", ("i", unstarted)));
        var twice = await s.Store.EndLead(await Operator(), lead, "DEMO again", default);
        Assert.NotEqual(true, (bool?)twice["ended"]);
    }

    // 23. The orchestrator's and a lead's choices, each once under its id; the old execution ops refused with the pointer.
    [PostgresFact] public async Task Handoff_Ops_Retries_And_Refusals()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, _, lead) = await Handed(s, board, "Paint the bench.");
        var leadId = (await LeadOf(item))!.Value;
        foreach (var op in new[] { "self", "worker", "attach" })
        {
            var refused = await Refused(() => s.Dispatch.Decide(Guid.NewGuid(), lead, new JsonObject
                { ["project"] = Demo, ["op"] = op, ["lead"] = leadId.ToString("D"), ["tickets"] = new JsonArray(item.ToString("D")) }, default));
            Assert.Contains("delegate with delegate_task and the target your brief names", refused);
        }
        // Wake: the orchestrator asks for the arrival again; a retry answers the recorded result; another choice under the
        // same id is refused.
        var id = Guid.NewGuid();
        JsonObject Wake() => new() { ["project"] = Demo, ["op"] = "wake", ["lead"] = leadId.ToString("D"), ["tickets"] = new JsonArray(item.ToString("D")) };
        var first = await s.Dispatch.Decide(id, FakeT3.Manual, Wake(), default);
        var retry = await s.Dispatch.Decide(id, FakeT3.Manual, Wake(), default);
        Assert.Equal(first.ToJsonString(), retry.ToJsonString());
        var other = Wake();
        other["op"] = "route";
        other["reason"] = "DEMO";
        Assert.Contains("already names another choice", await Refused(() => s.Dispatch.Decide(id, FakeT3.Manual, other, default)));
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='decision' AND decision=@d", ("d", id)));
        // Only the orchestrator routes.
        Assert.Contains("Only the configured orchestrator", await Refused(() => s.Dispatch.Decide(Guid.NewGuid(), lead, Wake(), default)));
        // A lead gives back an unstarted ticket: the orchestrator is asked once.
        await s.Dispatch.Decide(Guid.NewGuid(), lead, new JsonObject
        {
            ["project"] = Demo, ["op"] = "propose", ["lead"] = leadId.ToString("D"), ["tickets"] = new JsonArray(item.ToString("D")),
            ["reason"] = "DEMO this belongs to the furniture work.",
        }, default);
        Assert.Null(await LeadOf(item));
        Assert.Contains(await Notices(), n => n.Event == "request" && n.Role == "orchestrator" && !n.Closed);
    }

    // 24. The old tool's name is an unknown tool now (migration 109's release dropped its pointer): refused before any tool
    // runs, in the SDK's own words.
    [Fact] public async Task RetiredTool_PickupHandoff_IsAnUnknownToolNow()
    {
        await using var engine = await McpEngine.Start(TestSettings.Use());
        await using var client = await McpEngine.Connect(engine.Handler());
        // The SDK answers the filter's refusal as the call's error, before any tool runs (this engine has no database).
        var words = "";
        try
        {
            var called = await client.CallToolAsync("pickup_handoff",
                new Dictionary<string, object?> { ["decisionId"] = Guid.NewGuid().ToString("D"), ["choice"] = new Dictionary<string, object?>() });
            Assert.True(called.IsError);
            words = string.Join(" ", called.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(c => c.Text));
        }
        catch (McpException e) { words = e.Message; }
        Assert.Contains("pickup_handoff", words);
        Assert.DoesNotContain("dispatch_handoff", words);
        Assert.DoesNotContain("read the newest message from Rhythm", words);
    }

    // 22. A person's notice is never woken; a notice whose lead is gone is closed by the pass.
    [PostgresFact] public async Task Wake_PersonNoticesAreNeverWoken_AndANoticeWhoseLeadIsGoneIsClosed()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, _, lead) = await Handed(s, board, "Fix the fence post.");
        var person = await s.Store.Notice(c.Id, "mode_capped", null, "person", null, null, "DEMO capped", "demo-person-notice", default);
        await s.Dispatch.Tick(default);
        Assert.Contains(await s.Store.Inbox(false, 50, default), r => (long?)r["id"] == person);
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE id=@n AND told_at IS NOT NULL", ("n", person)));
        var (code, _) = await Command("", "ack", person!.Value.ToString());
        Assert.Equal(0, code);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE id=@n AND closed_at IS NOT NULL", ("n", person)));
        // A notice to a lead that closed before it was told: closed, never sent.
        var leadId = (await LeadOf(item))!.Value;
        var orphan = await s.Store.Notice(c.Id, "review", item, "lead", leadId, await Rev(item), null, "demo-orphan-notice", default);
        await s.Store.CloseLead(leadId, "DEMO gone", default);
        var before = t3.Threads[lead].Items.Count;
        await s.Dispatch.Tick(default);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE id=@n AND closed_at IS NOT NULL AND told_at IS NULL", ("n", orphan)));
        Assert.Equal(before, t3.Threads[lead].Items.Count);
    }

    // 27. The board's new log approves; a new entry in the old log is refused with the pointer; an Undo of an entry written
    // before 106 still withdraws its approval.
    [PostgresFact] public async Task BoardChoice_NewNamesApprove_OldNamesRefused_OldUndoStillWithdraws()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3, mode: DispatchSettings.Paused);
        var item = await Work(s, "Lay the path.");
        Assert.Contains("under its old name: install its new version", await Refused(() => Receipt(s, board, $"pickup/1 {Demo} +{item}", "t3-work-pickup", "handoffPickup")));
        Assert.Null(await s.Store.CurrentGrant(item, default));
        var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
        Assert.Equal(grant, await s.Store.CurrentGrant(item, default));
        // An entry written before 106 (its log the old one), and the approval it made.
        var old = await Work(s, "Edge the path.");
        var (write, entry) = (Guid.NewGuid(), Guid.NewGuid());
        await MemoryRows.Run(fixture.Source, """
            ALTER TABLE dashboard_writes DISABLE TRIGGER work_board_choice;
            INSERT INTO resources(id,subject_id,provider,external_id,kind,scope,title,content,checksum,source_updated_at,status,local_date,timezone,metadata)
            VALUES(@e,'household','log','t3-work-pickup:'||@e,'log-entry','shared','T3 work pickup log · note','',md5(@n),now(),'current',current_date,'UTC',
              jsonb_build_object('log','t3-work-pickup','note',@n));
            INSERT INTO dashboard_writes(id,dashboard_id,version,name,kind,target,summary,after,entry,written_by,subject_id,written_at)
            VALUES(@w,@b,1,'handoffPickup','log','{"log":"t3-work-pickup","subject":"household"}','T3 pickup saved',
              jsonb_build_object('note',@n,'date',install_today()),@e,@p,'household',clock_timestamp());
            ALTER TABLE dashboard_writes ENABLE TRIGGER work_board_choice;
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,board_write,item_revision,given_by)
              SELECT m.id,m.project_id,@e,'board',@w,m.revision,@p FROM memories m WHERE m.id=@i;
            """, ("e", entry), ("w", write), ("n", $"pickup/1 {Demo} +{old}"), ("b", board), ("p", s.App), ("i", old));
        Assert.Equal(entry, await s.Store.CurrentGrant(old, default));
        await MemoryRows.Run(fixture.Source, "UPDATE dashboard_writes SET undone_at=now(),undone_by=@p WHERE id=@w", ("p", s.App), ("w", write));
        Assert.Null(await s.Store.CurrentGrant(old, default));
    }

    // 28. Each T3 keeps its own settings row: its mode and its projects' rules.
    [PostgresFact] public async Task Settings_OneRowPerT3_ModeAndRulesPerConnection()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        var second = Guid.NewGuid();
        await MemoryRows.Run(fixture.Source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,managed_by,mode) VALUES(@c,'t3','runtime','household','DEMO second T3','rhythm','operate');
            INSERT INTO dispatch_settings(connection_id,mode) VALUES(@c,'off');
            """, ("c", second));
        Assert.Equal(2, (await s.Store.AllSettings(default)).Count);
        await s.Store.SetMode(s.App, second, DispatchSettings.Paused, "DEMO", default);
        Assert.Equal((DispatchSettings.On, DispatchSettings.Paused), ((await s.Store.Settings(c.Id, default))!.Mode, (await s.Store.Settings(second, default))!.Mode));
        var project = (await s.Store.ProjectsNamed(Demo, default)).Single();
        await new WorkStore(fixture.Source).SetRules(await Operator(), second, project, true, null, null, null, default);
        Assert.True((bool?)(await s.Store.Rules(second, default))[project.ToString()]?["ship"] == true);
        Assert.Null((await s.Store.Rules(c.Id, default))[project.ToString()]?["ship"]);
        // A command names the T3 it means once more than one has settings.
        Assert.Contains("--connection", (await Command("", "pause")).Text);
        var (code, text) = await Command("", "pause", "--connection", second.ToString("D"));
        Assert.True(code == 0, text);
    }

    // 34. Nothing outside the allowed places still says "pickup": the engine's sources, the app's, the contracts, the
    // harness's instructions and the docs. Only these exact names stay, and each is taken out of a line before the line is
    // read, so an old name beside an allowed one is still found: a hand-off's pickup (handoff_pickups, the words "hand-off
    // pickup", PickupFor), a made-up title of a test fixture, and agent-work.md's history paragraph, which names the old
    // design and the two old names still refused with a pointer. Migrations, tests and the changelog's older entries are
    // outside it.
    [Fact] public void Rename_NoPickupLeftInTrackedFiles()
    {
        var root = Path.GetFullPath(Path.Combine(Here(), "..", "..", ".."));
        Assert.True(File.Exists(Path.Combine(root, "CHANGELOG.md")), root);
        string[] allowedFiles = [];
        string[] allowed = ["handoff_pickups", "hand-off pickup", "PickupFor", "Recycling Pickup",
            // agent-work.md's history, the one place that names the old design and the two old names still refused.
            "dispatch was called pickup", "a claim labelled `T3 pickup/…`", "the `t3-work-pickup` log"];
        var found = new List<string>();
        foreach (var dir in new[] { "engine/src", "app/src", "contracts", "harness", "docs" })
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, dir), "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (rel.Contains("/bin/") || rel.Contains("/obj/") || rel.Contains("/node_modules/") || allowedFiles.Contains(rel)) continue;
                if (!(file.EndsWith(".cs") || file.EndsWith(".ts") || file.EndsWith(".tsx") || file.EndsWith(".md") || file.EndsWith(".json") || file.EndsWith(".html")
                    || file.EndsWith(".sql") || file.EndsWith(".mjs"))) continue;
                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    var line = lines[i];
                    var rest = allowed.Aggregate(line, (l, name) => l.Replace(name, "", StringComparison.Ordinal));
                    if (rest.Contains("pickup", StringComparison.OrdinalIgnoreCase))
                        found.Add($"{rel}:{i + 1}: {line.Trim()[..Math.Min(line.Trim().Length, 160)]}");
                }
            }
        Assert.True(found.Count == 0, string.Join("\n", found));
        // A stray old name beside an allowed one is found: the check itself.
        var stray = allowed.Aggregate("handoff_pickups and pickup_handoff", (l, name) => l.Replace(name, "", StringComparison.Ordinal));
        Assert.Contains("pickup", stray, StringComparison.OrdinalIgnoreCase);
    }

    static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
