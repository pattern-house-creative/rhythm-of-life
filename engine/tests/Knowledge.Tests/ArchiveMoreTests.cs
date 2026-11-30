using Knowledge.Adapters;
using Knowledge.Adapters.Demo;
using Knowledge.Connectors;
using Knowledge.Relationships;

namespace Knowledge.Tests;

// Archive and Start fresh, the review's cases (docs/dev/agent-team.md, Archive and Start fresh): a worker whose usage-limit
// move waits has the move end with its archive, so its lead is told once; a lead whose tickets are all Done archives in one
// tap and ends nothing; T3 read just before anything ends refuses a busy session, and a refusal after the work ended says
// so; a ticket the person may not change refuses a lead's archive in the status menu's words; a Start fresh retry never
// sends another brief; and the three writes under the engine's own database login. Every project, thread and word is made up.
public sealed partial class DispatchTests
{
    // The review's case: a worker archived while its usage-limit move waits. The move ends with the archive, so the move
    // pass gives nothing up and its lead is told once, that its ticket is Ready again.
    [PostgresFact] public async Task Archive_AWorkerWhoseLimitMoveWaits_EndsTheMove_AndItsLeadIsToldOnce()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, _, _, worker) = await Working(s, t3, board, "Trim the hedge.");
        var w = t3.Threads[worker];
        // A background task holds the move waiting, as FollowWorkerTests does.
        w.BackgroundTasks = 1;
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(3));
        await Pass(s);
        var move = Assert.Single(await MovesOf(worker), m => m.Why == "limit");
        Assert.Equal(ModelMove.Waiting, move.State);
        w.BackgroundTasks = 0;
        await s.Runtime.ObserveAll(default);
        var (_, writer) = await Pages(s);
        var page = await Starter(s, "agents");
        var ends = EndsOf(ArchiveOf(await Sessions(s), worker));
        Assert.Contains("claim", ends);
        var earlier = (await Notices(item)).Select(n => n.Event).ToList();
        var answer = await Send(writer, s, page, "archive", new { connection = c.Id, thread = worker, request = Guid.NewGuid(), ends });
        Assert.Equal("confirmed", (string?)answer["action"]!["state"]);
        Assert.Equal($"{ModelMove.Superseded}|{T3Runtime.ArchiveReason}", await MemoryRows.Scalar(fixture.Source,
            "SELECT state||'|'||reason FROM model_moves WHERE id=@m", ("m", move.Id)));
        await Due(move.Id);
        await Pass(s); await Pass(s); await Pass(s);
        var since = (await Notices(item)).Select(n => n.Event).ToList();
        foreach (var e in earlier) since.Remove(e);
        Assert.Equal(["interrupted"], since);
        Assert.DoesNotContain(await MovesOf(worker), m => m.State == ModelMove.GaveUp);
    }

    // A lead whose every ticket is Done: nothing to end, so one tap; nothing is withdrawn and dispatch's log gains no row; the
    // lead is closed as dispatch's own close rule closes one. Two more passes start nothing.
    [PostgresFact] public async Task Archive_ALeadWhoseTicketsAreAllDone_IsOneTap_AndEndsNothing()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, item, _, lead, _, _) = await Crew(s, t3, "Paint the fence.", 0);
        Finish(t3, lead);
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work SET state='done' WHERE memory_id=@i", ("i", item));
        await s.Runtime.ObserveAll(default);
        var (_, writer) = await Pages(s);
        var page = await Starter(s, "agents");
        var control = ArchiveOf(await Sessions(s), lead);
        Assert.True((bool)control["ok"]!);
        Assert.Empty(EndsOf(control));
        var log = await Count("SELECT count(*) FROM dispatch_log");
        var before = await Relaunch(t3);
        Assert.Equal("confirmed", (string?)(await Send(writer, s, page, "archive", new { connection = c.Id, thread = lead, request = Guid.NewGuid() }))["action"]!["state"]);
        Assert.Equal((1L, log, 0L), (await InForce(item), await Count("SELECT count(*) FROM dispatch_log"), await OpenLeads()));
        await ArchiveThenTwoMorePasses(s, t3, before);
    }

    // T3 read just before anything ends: a question T3 now holds (the page read none) refuses the archive in T3's words, and
    // nothing ends. A worker T3 runs that Rhythm has not seen yet makes T3 refuse the archive after the work ended: said
    // plainly, as "its work was ended, and T3 kept the session".
    [PostgresFact] public async Task Archive_ReadsT3First_AndSaysPlainlyWhenT3KeepsTheSessionAfterItsWorkEnded()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, _, _, worker, _) = await Claimed(s, t3, board, "Fix the gutter.", "t3/demo-gutter", "t3/demo-gutter");
        Finish(t3, worker);
        await s.Runtime.ObserveAll(default);
        var (_, writer) = await Pages(s);
        var page = await Starter(s, "agents");
        Assert.Equal(["claim"], EndsOf(ArchiveOf(await Sessions(s), worker)));
        // A question asked since the page read it.
        t3.Threads[worker].PendingRequests = 1;
        Assert.Equal("T3 says it holds a question for a person: answer it first. Nothing was archived.",
            await ArchiveRefused(writer, s, page, "archive", new { connection = c.Id, thread = worker, request = Guid.NewGuid(), ends = new[] { "claim" } }));
        Assert.Equal((1L, "active", 0), (await Claims(item), await State(item), t3.Organized.Count));
        // The question answered in T3, and seen so by the next pass.
        t3.Threads[worker].PendingRequests = 0;
        t3.Threads[worker].Updated = DateTimeOffset.UtcNow;
        await s.Runtime.ObserveAll(default);
        // A worker of its own that T3 runs and Rhythm has not listed yet: T3 refuses the archive once its work has ended.
        t3.Threads["thread-demo-late-child"] = new() { Id = "thread-demo-late-child", Project = FakeT3.MappedProject, Title = "DEMO late worker", Status = "running",
            Parent = worker, Relationship = "subagent", Runs = [("run-late-1", "running", null)] };
        var answer = await Send(writer, s, page, "archive", new { connection = c.Id, thread = worker, request = Guid.NewGuid(), ends = new[] { "claim" } });
        Assert.Equal("refused", (string?)answer["action"]!["state"]);
        Assert.Equal("Its work was ended, and T3 kept the session: T3 refused it: its workers are still running. Archive them, or stop them, first.",
            (string?)answer["summary"]);
        Assert.Equal((0L, "ready"), (await Claims(item), await State(item)));
        Assert.False(t3.Threads[worker].Archived);
    }

    // A ticket a lead leads that the person may not change (held for review): the card draws Archive without its button and
    // says why in the status menu's words, and the write is refused in the same words, changing nothing.
    [PostgresFact] public async Task Archive_ALeadWithATicketThePersonMayNotChange_IsRefusedInTheStatusMenusWords()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, item, _, lead, _, _) = await Crew(s, t3, "Mend the roof.", 0);
        Finish(t3, lead);
        await MemoryRows.Run(fixture.Source, "UPDATE memories SET hold='instruction' WHERE id=@i", ("i", item));
        await s.Runtime.ObserveAll(default);
        var (_, writer) = await Pages(s);
        var page = await Starter(s, "agents");
        const string words = "It leads a ticket that can't be changed from the app: This ticket is held for review: it changes here once a person releases it.";
        var control = ArchiveOf(await Sessions(s, reader: s.App), lead);
        Assert.Equal((false, words), ((bool)control["ok"]!, (string?)control["reason"]));
        Assert.Equal(words, await ArchiveRefused(writer, s, page, "archive", new { connection = c.Id, thread = lead, request = Guid.NewGuid(), ends = new[] { "lead" } }));
        Assert.Equal((1L, 1L, 0), (await InForce(item), await OpenLeads(), t3.Organized.Count));
        await MemoryRows.Run(fixture.Source, "UPDATE memories SET hold=NULL WHERE id=@i", ("i", item));
    }

    // A Start fresh retry sends the brief recorded with the first attempt or nothing: once the lead's tickets changed, its
    // brief is another, and the retry is refused, the first staying unknown.
    [PostgresFact] public async Task StartFresh_ARetryNeverSendsAnotherBrief()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, item, _, lead, _, _) = await Crew(s, t3, "Sweep the yard.", 0);
        Finish(t3, lead);
        await s.Runtime.ObserveAll(default);
        var (_, writer) = await Pages(s);
        var page = await Starter(s, "agents");
        t3.DropNextAnswer = true;
        var request = Guid.NewGuid();
        Assert.Equal("unknown", (string?)(await Send(writer, s, page, "fresh", new { connection = c.Id, thread = lead, request }))["action"]!["state"]);
        Assert.Single(t3.FreshSends);
        // Its ticket is no longer its own: the brief made now names none.
        await MemoryRows.Run(fixture.Source, "UPDATE work_approvals SET withdrawn_at=now(),withdrawn_how='owner' WHERE ticket=@i AND withdrawn_at IS NULL", ("i", item));
        Assert.StartsWith("Its brief has changed since this was sent",
            await ArchiveRefused(writer, s, page, "fresh", new { connection = c.Id, thread = lead, request, retry = true }));
        Assert.Single(t3.FreshSends);
        Assert.Equal("unknown", await MemoryRows.Scalar(fixture.Source, "SELECT state FROM agent_actions WHERE id=@r", ("r", request)));
    }

    // Archive with work, its Undo and Start fresh under the engine's own database login (as GrillLoginTests runs Projects'
    // controls), which changes the memory tables only through their checked functions.
    [PostgresFact] public async Task Archive_Undo_AndStartFresh_WorkUnderTheEnginesOwnLogin()
    {
        await Clean();
        await using var login = await TestLogin.Make(fixture.Source, fixture.Name);
        var config = TestSettings.Use();
        var t3 = new FakeT3();
        var s = await Start(t3, database: new Database(login.Source, new AdapterRegistry([new DemoAdapter()]).Policies(config)));
        s = s with { Dashboards = new DashboardStore(login.Source) };
        Assert.Equal(login.Name, await MemoryRows.Scalar(s.Host.Store.Source, "SELECT current_user::text"));
        var (c, item, _, lead, _, _) = await Crew(s, t3, "Weed the beds.", 0);
        Finish(t3, lead);
        Finish(t3, FakeT3.Manual);
        await s.Runtime.ObserveAll(default);
        var (_, writer) = await Pages(s, login.Source);
        var page = await Starter(s, "agents");
        // Start fresh on the orchestrator, between turns.
        Assert.Equal("confirmed", (string?)(await Send(writer, s, page, "fresh", new { connection = c.Id, thread = FakeT3.Manual, request = Guid.NewGuid() }))["action"]!["state"]);
        Assert.Single(t3.FreshSends);
        // Archive the lead: its work ends through agent_archive_end, under this login.
        var answer = await Send(writer, s, page, "archive", new { connection = c.Id, thread = lead, request = Guid.NewGuid(), ends = new[] { "lead" } });
        Assert.Equal("confirmed", (string?)answer["action"]!["state"]);
        Assert.Equal((0L, 0L, "ready"), (await InForce(item), await OpenLeads(), await State(item)));
        // Its Undo: back in T3, and the lead stays closed.
        Assert.Equal("confirmed", (string?)(await Send(writer, s, page, "archive", new { connection = c.Id, thread = lead, request = Guid.NewGuid(), undo = true }))["action"]!["state"]);
        Assert.False(t3.Threads[lead].Archived);
        Assert.Equal(0L, await OpenLeads());
    }
}
