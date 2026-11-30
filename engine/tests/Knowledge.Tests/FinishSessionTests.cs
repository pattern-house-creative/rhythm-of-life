using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// The sessions feed after the session links went (migration 109, docs/dev/agent-sessions.md): a session's work is the
// tickets of the open lanes it works in, then the work item of the confirmed launch that started it; two more passes with
// a fresh observation change neither and send nothing. A lane no dispatch works shows in work[] and stops none of
// the session's controls: a session a person started that claims its own ticket on its own branch is still steered.
// Every thread and ticket is made up.
public sealed partial class AgentSessionDatabaseTests
{
    [PostgresFact] public async Task Sessions_WorkFromLaneAndLaunch_NoLinks()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        // A ticket in the lane a session works on its branch.
        var laned = await Work(s, "sand the deck");
        await new MemoryStore(fixture.Source).ClaimWork(s.House, laned, null, "DEMO desk - claude-code", null, MemoryLogins.Mcp, default, "demo/deck");
        await using (var lane = fixture.Source.CreateCommand("UPDATE work_lanes SET connection_id=@c,threads=ARRAY[@t] WHERE branch='demo/deck'"))
        {
            lane.Parameters.AddWithValue("c", c.Id); lane.Parameters.AddWithValue("t", FakeT3.TwinA);
            Assert.Equal(1, await lane.ExecuteNonQueryAsync());
        }
        // A session Agent Team launched for another ticket.
        var launched = await Work(s, "oil the deck");
        var request = Guid.NewGuid();
        Assert.Equal("confirmed", (string?)(await Act(s, d, "launch", new { connection = c.Id, project = FakeT3.MappedProject, title = "DEMO deck session",
            message = "DEMO: begin.", work = launched.ToString(), request }))["state"]);
        await s.Runtime.ObserveAll(default);
        var started = (string)(await s.Runtime.Agents.Action(request, default))!.Receipt!["threadId"]!;
        async Task Same()
        {
            var feed = (await Feed(s))["sessions"]!.AsObject();
            var lanedRow = Session(feed, FakeT3.TwinA);
            Assert.Equal((laned.ToString("D"), "lane", "Works on branch demo/deck", false),
                ((string?)lanedRow["work"]![0]!["id"], (string?)lanedRow["work"]![0]!["source"], (string?)lanedRow["work"]![0]!["evidence"], (bool)lanedRow["unlinked"]!));
            var launchedRow = Session(feed, started);
            Assert.Equal((launched.ToString("D"), "launch", $"Launched from Agent Team, request {request:D}"),
                ((string?)launchedRow["work"]![0]!["id"], (string?)launchedRow["work"]![0]!["source"], (string?)launchedRow["work"]![0]!["evidence"]));
            // A session that works on neither shows no work.
            Assert.True((bool)Session(feed, FakeT3.Manual)["unlinked"]!);
            // The lane is no lane dispatch works: its plain claim keeps none of the session's controls.
            Assert.True((bool)lanedRow["controls"]!["steer"]!["ok"]!);
        }
        await Same();
        var actions = await Count("SELECT count(*) FROM agent_actions");
        var sent = (t3.Count("t3_thread_send"), t3.Count("t3_thread_launch"));
        for (var i = 0; i < 2; i++)
        {
            await s.Runtime.ObserveAll(default);
            await Same();
        }
        Assert.Equal((actions, sent), (await Count("SELECT count(*) FROM agent_actions"), (t3.Count("t3_thread_send"), t3.Count("t3_thread_launch"))));
        Assert.Empty(Session((await Feed(s))["sessions"]!.AsObject(), FakeT3.Manual)["work"]!.AsArray());
    }

    // A T3 session a person started claims its own ticket with a plain label and a branch, as
    // a work-hook brief tells it to; T3 shows the thread on that branch, so the lane takes it in. Its work shows the ticket,
    // and it is still offered and steered; two more passes with a fresh observation change nothing.
    [PostgresFact] public async Task Sessions_OwnPlainClaimOnItsBranch_KeepsTheControls()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        var own = await Work(s, "plane the door");
        await new MemoryStore(fixture.Source).ClaimWork(s.House, own, null, "DEMO desk - claude-code", null, MemoryLogins.Mcp, default, "demo/own");
        t3.Threads[FakeT3.Manual].Branch = "demo/own";
        await s.Runtime.ObserveAll(default);
        await Scoped.Execute(fixture.Source, "SELECT work_lane_observe(@c)", ("c", c.Id));
        Assert.Equal(1L, await Count("SELECT count(*) FROM work_lanes WHERE branch='demo/own' AND @t=ANY(threads) AND NOT work_lane_dispatched(id)", ("t", FakeT3.Manual)));
        async Task Offered()
        {
            var row = Session((await Feed(s))["sessions"]!.AsObject(), FakeT3.Manual);
            Assert.Equal((own.ToString("D"), "lane"), ((string?)row["work"]![0]!["id"], (string?)row["work"]![0]!["source"]));
            Assert.Equal((true, (string?)null), ((bool)row["controls"]!["steer"]!["ok"]!, (string?)row["controls"]!["steer"]!["reason"]));
        }
        await Offered();
        Assert.Equal("confirmed", (string?)(await Act(s, d, "steer", new { connection = c.Id, thread = FakeT3.Manual, message = "DEMO: carry on.", request = Guid.NewGuid() }))["state"]);
        var actions = await Count("SELECT count(*) FROM agent_actions");
        var sent = t3.Count("t3_thread_send");
        for (var i = 0; i < 2; i++)
        {
            await s.Runtime.ObserveAll(default);
            await Offered();
        }
        Assert.Equal((actions, sent), (await Count("SELECT count(*) FROM agent_actions"), t3.Count("t3_thread_send")));
    }
}
