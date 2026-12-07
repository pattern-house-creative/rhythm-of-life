using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Connectors;
using Knowledge.Relationships;

namespace Knowledge.Tests;

// Archive, its Undo, Archive all finished and Start fresh on Agent Team (docs/dev/agent-team.md, The agent's controls;
// migration 118), through the starter page's declared writes with Allow edits on, as the page sends them, against the T3
// stand-in's t3_thread_organize and freshContext: a session that holds nothing is archived in one tap and brought back by
// its Undo; one that holds work is archived only once the page asked about exactly that work, and its work ends in the same
// step (a worker's claim, a lead's approvals and the lead itself, a running turn stopped first); after each archive two
// more dispatcher passes relaunch nothing, hand nothing on and raise nothing. A retry never acts twice, a lost answer is
// read back, and an AI client's login is refused. Then the sessions feed's run start and usage limit. Every project,
// thread and word is made up.
public sealed partial class DispatchTests
{
    static JsonObject SessionOf(JsonObject feed, string thread) =>
        feed["sessions"]!.AsArray().OfType<JsonObject>().Single(x => (string?)x["thread"] == thread);

    static JsonObject ArchiveOf(JsonObject feed, string thread) => (JsonObject)SessionOf(feed, thread)["controls"]!["archive"]!;

    static string[] EndsOf(JsonObject control) => [.. control["ends"]!.AsArray().Select(e => (string)e!)];

    async Task<JsonObject> Sessions(Stack s, Guid? reader = null) => await s.Runtime.Feed(null, default, reader);

    async Task<string> ArchiveRefused(DashboardWriter writer, Stack s, (Guid Id, int Version) page, string write, object change) =>
        (await Assert.ThrowsAsync<DashboardWriteRefused>(() => Send(writer, s, page, write, change))).Message;

    async Task<long> OpenLeads() => await Count("SELECT count(*) FROM dispatch_leads WHERE state<>'closed'");
    async Task<long> AllLeads() => await Count("SELECT count(*) FROM dispatch_leads");

    // What two more passes must leave as it is after an archive: launches sent, leads made, approvals handed, and the
    // notices that would hand or raise work again (an arrival, a request or a gap for the orchestrator).
    async Task<(int Launches, long Leads, long Handed, long Raised)> Relaunch(FakeT3 t3) => (t3.Launches.Count, await AllLeads(),
        await Count("SELECT count(*) FROM work_approvals WHERE handed_at IS NOT NULL"),
        await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event IN ('arrival','request','missing_lead','lead_escalation','dependency')"));

    // After an archive: one pass (which tells a lead whose worker it was), then two more that move nothing; and nothing since
    // before the archive relaunched, handed or raised.
    async Task ArchiveThenTwoMorePasses(Stack s, FakeT3 t3, (int, long, long, long) before)
    {
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        Assert.Equal(before, await Relaunch(t3));
    }

    // An idle session that holds nothing: one tap, confirmed as T3 answers, out of T3's list at the next pass; its Undo
    // unarchives it and it is listed again. The same request again acts once; a lost answer is read back, never sent again.
    [PostgresFact] public async Task Archive_AnIdleSession_IsOneTap_ItsUndoBringsItBack_AndNothingActsTwice()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Dispatching(s, t3);
        var (_, writer) = await Pages(s);
        var page = await Starter(s, "agents");
        var before = await Relaunch(t3);
        var control = ArchiveOf(await Sessions(s), FakeT3.TwinA);
        Assert.Equal((true, (string?)null, 0, (string?)null), ((bool)control["ok"]!, (string?)control["reason"], EndsOf(control).Length, (string?)control["warning"]));
        var request = Guid.NewGuid();
        var answer = await Send(writer, s, page, "archive", new { connection = c.Id, thread = FakeT3.TwinA, request });
        Assert.Equal(("archive", "confirmed"), ((string?)answer["action"]!["verb"], (string?)answer["action"]!["state"]));
        Assert.Equal("Archive: DEMO same title", (string?)answer["summary"]);
        Assert.Equal([(FakeT3.TwinA, "archive")], t3.Organized);
        Assert.Equal("archived", (string?)SessionOf(await Sessions(s), FakeT3.TwinA)["status"]);
        // The same press again is the same action: answered from its record, nothing sent.
        Assert.Equal("confirmed", (string?)(await Send(writer, s, page, "archive", new { connection = c.Id, thread = FakeT3.TwinA, request }))["action"]!["state"]);
        Assert.Single(t3.Organized);
        // T3 lists no archived thread: the next pass has it gone, and it stays off the page.
        await s.Runtime.ObserveAll(default);
        Assert.NotNull((string?)SessionOf(await Sessions(s), FakeT3.TwinA)["goneAt"]);
        Assert.Contains("archived in T3", (string?)ArchiveOf(await Sessions(s), FakeT3.TwinA)["reason"]);
        // Its Undo: unarchived in T3, and on the page again, listed by the next pass.
        var undone = await Send(writer, s, page, "archive", new { connection = c.Id, thread = FakeT3.TwinA, request = Guid.NewGuid(), undo = true });
        Assert.Equal(("unarchive", "confirmed", "Undo archive: DEMO same title"),
            ((string?)undone["action"]!["verb"], (string?)undone["action"]!["state"], (string?)undone["summary"]));
        Assert.Equal((FakeT3.TwinA, "unarchive"), t3.Organized[^1]);
        Assert.False(t3.Threads[FakeT3.TwinA].Archived);
        await s.Runtime.ObserveAll(default);
        var back = SessionOf(await Sessions(s), FakeT3.TwinA);
        Assert.Equal(((string?)null, "completed"), ((string?)back["goneAt"], (string?)back["status"]));
        Assert.Equal("This session isn't archived: there is nothing to undo.",
            await ArchiveRefused(writer, s, page, "archive", new { connection = c.Id, thread = FakeT3.TwinA, request = Guid.NewGuid(), undo = true }));
        // A lost answer leaves it unknown; the retry reads T3 back and finds it archived: confirmed, never sent again.
        t3.DropNextAnswer = true;
        var lost = Guid.NewGuid();
        Assert.Equal("unknown", (string?)(await Send(writer, s, page, "archive", new { connection = c.Id, thread = FakeT3.TwinB, request = lost }))["action"]!["state"]);
        var organized = t3.Organized.Count;
        Assert.Equal("confirmed", (string?)(await Send(writer, s, page, "archive", new { connection = c.Id, thread = FakeT3.TwinB, request = lost, retry = true }))["action"]!["state"]);
        Assert.Equal(organized, t3.Organized.Count);
        Assert.Equal("That request id belongs to another action.",
            await ArchiveRefused(writer, s, page, "archive", new { connection = c.Id, thread = FakeT3.TwinA, request = lost }));
        await ArchiveThenTwoMorePasses(s, t3, before);
    }

    // Who may archive: only the app's login; never the orchestrator; on a server that does not list t3_thread_organize the
    // control says so plainly, as for every other control T3 does not list.
    [PostgresFact] public async Task Archive_IsRefused_ToAnAiClient_ForTheOrchestrator_AndWhereT3DoesNotListIt()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Dispatching(s, t3);
        var page = await Starter(s, "agents");
        // An AI client's login reads the feed with both controls refused in their writes' words, and their writes refused.
        var ai = await Sessions(s, reader: s.House);
        Assert.Equal((false, T3Runtime.ArchiveAppOnly), ((bool)ArchiveOf(ai, FakeT3.TwinA)["ok"]!, (string?)ArchiveOf(ai, FakeT3.TwinA)["reason"]));
        Assert.Equal(T3Runtime.FreshAppOnly, (string?)SessionOf(ai, FakeT3.Manual)["controls"]!["fresh"]!["reason"]);
        Assert.Equal(T3Runtime.ArchiveAppOnly, (await Assert.ThrowsAsync<DashboardWriteRefused>(() => s.Runtime.Act(s.House, page.Id, page.Version, "archive", "archive",
            JsonSerializer.SerializeToElement(new { connection = c.Id, thread = FakeT3.TwinA, request = Guid.NewGuid() }), null, default))).Message);
        Assert.Equal(T3Runtime.FreshAppOnly, (await Assert.ThrowsAsync<DashboardWriteRefused>(() => s.Runtime.Act(s.House, page.Id, page.Version, "fresh", "fresh",
            JsonSerializer.SerializeToElement(new { connection = c.Id, thread = FakeT3.Manual, request = Guid.NewGuid() }), null, default))).Message);
        // The orchestrator is never archived from the page.
        var (_, writer) = await Pages(s);
        var sun = ArchiveOf(await Sessions(s), FakeT3.Manual);
        Assert.False((bool)sun["ok"]!);
        Assert.StartsWith("This is dispatch's orchestrator", (string?)sun["reason"]);
        Assert.StartsWith("This is dispatch's orchestrator", await ArchiveRefused(writer, s, page, "archive",
            new { connection = c.Id, thread = FakeT3.Manual, request = Guid.NewGuid(), ends = new[] { "turn" } }));
        Assert.Empty(t3.Organized);
        // A T3 whose server lists no t3_thread_organize: the control is drawn without its button, with the words.
        t3.MissingTools.Add("t3_thread_organize");
        await s.Runtime.Probe((await s.Host.Store.Connection(c.Id, default))!, default);
        var words = (string?)ArchiveOf(await Sessions(s), FakeT3.TwinA)["reason"];
        Assert.Equal("This T3 server (version 0.1.11) has no t3_thread_organize; a T3 Code release that lists it is needed.", words);
        Assert.Equal(words, await ArchiveRefused(writer, s, page, "archive", new { connection = c.Id, thread = FakeT3.TwinA, request = Guid.NewGuid() }));
        Assert.Empty(t3.Organized);
    }

    // A worker that holds a ticket: the card asks first and names the claim; archived, the claim ends and the ticket goes back
    // to Ready in the same step, its approval stays with its lead (told once that its ticket is Ready again), and two more
    // passes relaunch nothing, hand nothing on and raise nothing.
    [PostgresFact] public async Task Archive_AWorkerHoldingATicket_AsksFirst_EndsItsClaim_AndNothingRelaunches()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, grant, lead, worker, _) = await Claimed(s, t3, board, "Oil the gate hinge.", "t3/demo-hinge", "t3/demo-hinge");
        Finish(t3, worker);
        await s.Runtime.ObserveAll(default);
        Assert.Equal(("active", 1L), (await State(item), await Claims(item)));
        var (_, writer) = await Pages(s);
        var page = await Starter(s, "agents");
        var control = ArchiveOf(await Sessions(s), worker);
        Assert.True((bool)control["ok"]!);
        Assert.Equal(["claim"], EndsOf(control));
        Assert.Contains($"It holds the claim on a ticket ({Label(grant, target: (await WorkerTarget(s, item)).Name)})", (string?)control["warning"]);
        // Sent without asking about its claim (a page that read it holding nothing): refused, nothing changes.
        Assert.StartsWith("Archiving it ends work this page has not asked you about:",
            await ArchiveRefused(writer, s, page, "archive", new { connection = c.Id, thread = worker, request = Guid.NewGuid() }));
        Assert.Equal((1L, 0), (await Claims(item), t3.Organized.Count));
        var before = await Relaunch(t3);
        var launches = t3.Launches.Count;
        var answer = await Send(writer, s, page, "archive", new { connection = c.Id, thread = worker, request = Guid.NewGuid(), ends = new[] { "claim" } });
        Assert.Equal("confirmed", (string?)answer["action"]!["state"]);
        Assert.Equal("Archive: DEMO worker · a claim ended, a ticket back in Ready", (string?)answer["summary"]);
        Assert.Equal(("ready", 0L, 1L), (await State(item), await Claims(item), await InForce(item)));
        Assert.Equal(lead, await LeadThread(item));
        Assert.Equal("app|Agent Team archive|archived", await History(item, "work_released", "cause"));
        Assert.Equal([(worker, "archive")], t3.Organized);
        await ArchiveThenTwoMorePasses(s, t3, before);
        // Its lead is told once that the ticket is Ready again, and it still leads it; nothing was launched.
        Assert.Single(await Notices(item), n => n.Event == "interrupted");
        Assert.Equal((1L, launches, "ready"), (await InForce(item), t3.Launches.Count, await State(item)));
    }

    // A lead that holds a ticket: the card asks first; archived, its approval is withdrawn as the owner's and the ticket is
    // nobody's in Ready, the lead is closed in the same step, and two more passes start no lead in its place.
    [PostgresFact] public async Task Archive_ALeadHoldingATicket_WithdrawsItsApproval_ClosesTheLead_AndNoLeadIsStartedInItsPlace()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, item, _, lead, _, _) = await Crew(s, t3, "Rake the gravel path.", 0);
        Finish(t3, lead);
        await s.Runtime.ObserveAll(default);
        Assert.Equal((1L, 1L), (await InForce(item), await OpenLeads()));
        var (_, writer) = await Pages(s);
        var page = await Starter(s, "agents");
        var control = ArchiveOf(await Sessions(s), lead);
        Assert.True((bool)control["ok"]!);
        Assert.Equal(["lead"], EndsOf(control));
        Assert.StartsWith("It leads a ticket: archiving withdraws its Good to go", (string?)control["warning"]);
        Assert.EndsWith("Dispatch starts no lead in its place: give it Good to go again to restart the work.", (string?)control["warning"]);
        var before = await Relaunch(t3);
        var launches = t3.Launches.Count;
        var answer = await Send(writer, s, page, "archive", new { connection = c.Id, thread = lead, request = Guid.NewGuid(), ends = new[] { "lead" } });
        Assert.Equal("confirmed", (string?)answer["action"]!["state"]);
        Assert.EndsWith("its ticket's Good to go withdrawn, it leads nothing now", (string?)answer["summary"]);
        // In the one step: the approval withdrawn as the owner's, the lead closed with why, dispatch's log saying so, the
        // ticket nobody's in Ready.
        Assert.Equal((0L, 0L, "ready"), (await InForce(item), await OpenLeads(), await State(item)));
        Assert.Equal("owner", await MemoryRows.Scalar(fixture.Source, "SELECT withdrawn_how FROM work_approvals WHERE ticket=@i ORDER BY given_at DESC LIMIT 1", ("i", item)));
        Assert.Equal(T3Runtime.ArchiveReason, await MemoryRows.Scalar(fixture.Source, "SELECT reason FROM dispatch_leads WHERE thread=@t", ("t", lead)));
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE event='ended' AND ticket=@i AND reason=@r AND principal_id=@p",
            ("i", item), ("r", T3Runtime.ArchiveReason), ("p", s.App)));
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE event='ended' AND ticket IS NULL AND detail->>'archived'=@t", ("t", lead)));
        Assert.Null(await Assignee(item));
        // The lead's one withdrawn notice reaches nobody: its lead is closed, so no wake is sent to an archived thread.
        Assert.Single(await Notices(item), n => n.Event == "withdrawn" && n.Closed && !n.Told);
        Assert.Equal([(lead, "archive")], t3.Organized);
        await ArchiveThenTwoMorePasses(s, t3, before);
        Assert.Equal((launches, 1L, 0L, 0L), (t3.Launches.Count, await AllLeads(), await OpenLeads(), await InForce(item)));
        Assert.Equal("ready", await State(item));
    }

    // A session in the middle of a turn: the card says archiving stops it first; archived, its turn is interrupted first
    // (one interrupt, recorded as a person's), then archived.
    [PostgresFact] public async Task Archive_ASessionMidTurn_StopsTheTurnFirst()
    {
        await Clean();
        var t3 = new FakeT3();
        const string busy = "thread-demo-busy";
        t3.Threads[busy] = new() { Id = busy, Project = FakeT3.MappedProject, Title = "DEMO busy session", Status = "running", CreatedBy = "user", Source = "app",
            Created = DateTimeOffset.UtcNow.AddDays(-3), Updated = DateTimeOffset.UtcNow, Runs = [("run-busy-1", "completed", "model-demo"), ("run-busy-2", "running", null)] };
        var s = await Start(t3);
        var (c, _) = await Dispatching(s, t3);
        var (_, writer) = await Pages(s);
        var page = await Starter(s, "agents");
        var before = await Relaunch(t3);
        var control = ArchiveOf(await Sessions(s), busy);
        Assert.True((bool)control["ok"]!);
        Assert.Equal(["turn"], EndsOf(control));
        Assert.Equal("It is in the middle of a turn: archiving stops it first.", (string?)control["warning"]);
        var answer = await Send(writer, s, page, "archive", new { connection = c.Id, thread = busy, request = Guid.NewGuid(), ends = new[] { "turn" } });
        Assert.Equal("confirmed", (string?)answer["action"]!["state"]);
        Assert.Equal(1, t3.Count("t3_thread_interrupt"));
        Assert.Equal(("interrupted", true), (t3.Threads[busy].Runs[^1].Status, t3.Threads[busy].Archived));
        Assert.Equal(1L, await Count("SELECT count(*) FROM agent_actions WHERE verb='interrupt' AND target=@t AND state='confirmed' AND principal_id=@p", ("t", busy), ("p", s.App)));
        await ArchiveThenTwoMorePasses(s, t3, before);
    }

    // Archive all finished: each finished session the page lists that still holds nothing, under its own id; a running one
    // is left, and a retry of the press archives none twice.
    [PostgresFact] public async Task ArchiveAllFinished_ArchivesEachFinishedSessionOnce_AndLeavesTheRest()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Dispatching(s, t3);
        var (_, writer) = await Pages(s);
        var page = await Starter(s, "agents");
        var before = await Relaunch(t3);
        var request = Guid.NewGuid();
        var change = new { connection = c.Id, threads = new[] { FakeT3.TwinA, FakeT3.TwinB, FakeT3.Lead }, request };
        var answer = await Send(writer, s, page, "archive", change);
        Assert.Equal(("confirmed", 2), ((string?)answer["action"]!["state"], (int)answer["action"]!["archived"]!));
        Assert.Equal("Archived 2 finished sessions. 1 was left: not finished now, or T3 did not archive it.", (string?)answer["summary"]);
        Assert.Equal([FakeT3.Lead], answer["action"]!["left"]!.AsArray().Select(x => (string)x!).ToArray());
        Assert.Equal([(FakeT3.TwinA, "archive"), (FakeT3.TwinB, "archive")], t3.Organized);
        Assert.Equal(2, (int)(await Send(writer, s, page, "archive", change))["action"]!["archived"]!);
        Assert.Equal(2, t3.Organized.Count);
        Assert.Contains("1 to 50", await ArchiveRefused(writer, s, page, "archive", new { connection = c.Id, threads = Array.Empty<string>(), request = Guid.NewGuid() }));
        await ArchiveThenTwoMorePasses(s, t3, before);
    }

    // Start fresh: the orchestrator and a lead, between turns, get their own brief as a fresh-context message, once; mid-turn
    // and for any other session it is refused with the reason.
    [PostgresFact] public async Task StartFresh_SendsTheThreadsOwnBrief_BetweenTurnsOnly_AndOnce()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, item, _, lead, _, _) = await Crew(s, t3, "Paint the shed door.", 0);
        var (_, writer) = await Pages(s);
        var page = await Starter(s, "agents");
        // Mid-turn: the orchestrator runs.
        var sun = (JsonObject)SessionOf(await Sessions(s), FakeT3.Manual)["controls"]!["fresh"]!;
        Assert.Equal((false, "It is in the middle of a turn: Start fresh waits until the turn ends, never mid-turn. Interrupt it first if it must stop now."),
            ((bool)sun["ok"]!, (string?)sun["reason"]));
        Assert.StartsWith("It is in the middle of a turn", await ArchiveRefused(writer, s, page, "fresh", new { connection = c.Id, thread = FakeT3.Manual, request = Guid.NewGuid() }));
        // Any other session: its controls say Start fresh is not for it.
        Assert.StartsWith("Start fresh is for the orchestrator and a lead", (string?)SessionOf(await Sessions(s), FakeT3.TwinA)["controls"]!["fresh"]!["reason"]);
        Assert.Empty(t3.FreshSends);
        // Between turns: the lead's brief, for the ticket it leads now.
        Finish(t3, lead);
        Finish(t3, FakeT3.Manual);
        await s.Runtime.ObserveAll(default);
        Assert.True((bool)SessionOf(await Sessions(s), lead)["controls"]!["fresh"]!["ok"]!);
        var request = Guid.NewGuid();
        var answer = await Send(writer, s, page, "fresh", new { connection = c.Id, thread = lead, request });
        Assert.Equal(("fresh", "confirmed"), ((string?)answer["action"]!["verb"], (string?)answer["action"]!["state"]));
        var (to, brief) = Assert.Single(t3.FreshSends);
        Assert.Equal(lead, to);
        Assert.StartsWith(Dispatcher.FreshLine, brief);
        Assert.Contains($"Ticket {item:D}", brief);
        Assert.Contains(Dispatcher.LeadInstructions[..60], brief);
        Assert.Equal("confirmed", (string?)(await Send(writer, s, page, "fresh", new { connection = c.Id, thread = lead, request }))["action"]!["state"]);
        Assert.Single(t3.FreshSends);
        // The orchestrator's: its instructions, as every wake to it carries them. A lost answer is retried under the same
        // sign-in, and T3 answers the first outcome: nothing is sent twice.
        t3.DropNextAnswer = true;
        var lost = Guid.NewGuid();
        Assert.Equal("unknown", (string?)(await Send(writer, s, page, "fresh", new { connection = c.Id, thread = FakeT3.Manual, request = lost }))["action"]!["state"]);
        Assert.Equal("confirmed", (string?)(await Send(writer, s, page, "fresh", new { connection = c.Id, thread = FakeT3.Manual, request = lost, retry = true }))["action"]!["state"]);
        Assert.Equal(2, t3.FreshSends.Count);
        Assert.Equal(FakeT3.Manual, t3.FreshSends[1].Thread);
        Assert.StartsWith(Dispatcher.FreshLine, t3.FreshSends[1].Message);
        Assert.Contains(Dispatcher.OrchestratorInstructions, t3.FreshSends[1].Message);
        // Neither changed a ticket, an approval or a lead.
        Assert.Equal((1L, 1L), (await InForce(item), await OpenLeads()));
    }

    // The sessions feed: the start of the turn running now (never the thread's age), and a session whose last run failed on a
    // usage limit at that limit, with when usage is back where Rhythm knows it; any other failure is no limit.
    [PostgresFact] public async Task SessionsFeed_GivesTheTurnsStart_AndAUsageLimitApartFromAnyOtherFailure()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Dispatching(s, t3);
        // Four sessions whose last run failed, seen first by the observation below: T3's usage-limit notice and error mark on
        // one, a provider error on another, and two whose stops the model pool already read.
        const string limited = "thread-demo-limited", broken = "thread-demo-broken", moved = "thread-demo-moved", ignored = "thread-demo-ignored";
        foreach (var id in new[] { limited, broken, moved, ignored })
            t3.Threads[id] = new() { Id = id, Project = FakeT3.MappedProject, Title = "DEMO " + id, Status = "failed", CreatedBy = "user", Source = "app",
                Created = DateTimeOffset.UtcNow.AddDays(-2), Updated = DateTimeOffset.UtcNow, Runs = [($"run-{id}-1", "failed", "model-demo")] };
        var reset = DateTimeOffset.UtcNow.AddHours(2);
        reset = reset.AddTicks(-(reset.Ticks % TimeSpan.TicksPerSecond));
        t3.UsageLimit(limited, "five_hour", reset);
        t3.Threads[broken].Errors.Add(($"run-{broken}-1", "Provider error", "DEMO the tool server stopped."));
        // Two the model pool read already (a followed thread's stop): its reading stands, and T3 is not asked again.
        var until = DateTimeOffset.UtcNow.AddMinutes(90);
        until = until.AddTicks(-(until.Ticks % TimeSpan.TicksPerSecond));
        await MemoryRows.Run(fixture.Source, """
            INSERT INTO model_moves(connection_id,thread,role,why,from_instance,from_model,source_run,state,until,key) VALUES
              (@c,@m,'worker','limit','acct-a','model-demo',@mr,'waiting',@u,'limit:demo:moved'),(@c,@g,'worker','limit',NULL,NULL,@gr,'ignored',NULL,'limit:demo:ignored')
            """, ("c", c.Id), ("m", moved), ("mr", $"run-{moved}-1"), ("u", until), ("g", ignored), ("gr", $"run-{ignored}-1"));
        await s.Runtime.ObserveAll(default);
        var feed = await Sessions(s);
        var limit = (JsonObject)SessionOf(feed, limited)["limit"]!;
        Assert.Equal((T3Runtime.Instant(reset), "notice"), ((string?)limit["until"], (string?)limit["from"]));
        Assert.NotNull((string?)limit["untilText"]);
        Assert.Null(SessionOf(feed, broken)["limit"]);
        Assert.Equal(T3Runtime.Instant(until), (string?)SessionOf(feed, moved)["limit"]!["until"]);
        Assert.Null(SessionOf(feed, ignored)["limit"]);
        Assert.DoesNotContain(t3.ReadArgs, a => (string?)a["view"] == "activity" && (string?)a["threadId"] is moved or ignored);
        // Each failed run is read once: the next pass reads none of them again (a running session's own read takes its
        // newest activity at every pass, for a key card: not a stop's read).
        static bool StopRead(JsonObject a) => (string?)a["view"] == "activity" && (int?)a["limit"] != T3Runtime.CardScan;
        var reads = t3.ReadArgs.Count(StopRead);
        await s.Runtime.ObserveAll(default);
        Assert.Equal(reads, t3.ReadArgs.Count(StopRead));
        // The running session's turn started a minute after its thread did (the stand-in's second run); a stopped one has none.
        var manual = SessionOf(feed, FakeT3.Manual);
        Assert.Equal(("2026-11-20T10:00:00Z", "2026-11-20T10:01:00Z"), ((string?)manual["createdAt"], (string?)manual["runStartedAt"]));
        Assert.Null(SessionOf(feed, FakeT3.TwinA)["runStartedAt"]);
        Assert.Null(manual["limit"]);
    }
}
