using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// Recent moves on Agent Team's Models tab (docs/dev/agent-team.md#the-models-tab): models.moves holds the newest moves of
// the T3 dispatch runs on, at most eight, as the timeline words them (one reader for both), the moves only, never another
// T3's, and nothing for a reader who doesn't read that T3. Every thread, target and person is made up.
public sealed partial class DispatchTests
{
    // A move by hand of a thread to a target, made `minutes` ago (why owner, done: "Switched by hand to ...").
    async Task MoveByHand(Guid connection, string thread, string target, int minutes) => await MemoryRows.Run(fixture.Source, """
        INSERT INTO model_moves(connection_id,thread,role,why,to_instance,to_model,to_target,state,key,created_at,updated_at)
        VALUES(@c,@t,'worker','owner','acct-b','model-two',@target,'done','owner:demo-'||gen_random_uuid(),now()-make_interval(mins=>@m),now()-make_interval(mins=>@m))
        """, ("c", connection), ("t", thread), ("target", target), ("m", minutes));

    [PostgresFact] public async Task Models_RecentMoves_NewestEight_InTheTimelinesWords_ScopedToItsT3()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        Assert.Empty((await TeamFeed(s))["models"]!["moves"]!.AsArray());
        // Ten moves of this T3, newest a minute ago; a move back still waiting, which draws no line; and one of another T3.
        for (var i = 1; i <= 10; i++) await MoveByHand(c.Id, $"thread-demo-moved-{i}", i % 2 == 0 ? "beta" : "spare", i);
        await MemoryRows.Run(fixture.Source, """
            INSERT INTO model_moves(connection_id,thread,role,why,from_instance,from_model,state,key)
            VALUES(@c,'thread-demo-back','worker','back','acct-b','model-two','waiting','back:demo-'||gen_random_uuid())
            """, ("c", c.Id));
        var other = Guid.NewGuid();
        await MemoryRows.Run(fixture.Source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,account,credential_ref,managed_by,mode,health_state,settings,projects)
              VALUES(@o,'t3','runtime','household','DEMO second T3','env-demo-second-moves','connection:'||@o::text,'rhythm','operate','ok','{"projects":{}}','{}')
            """, ("o", other));
        await MoveByHand(other, "thread-demo-elsewhere", "beta", 0);
        var feed = await TeamFeed(s);
        var moves = feed["models"]!["moves"]!.AsArray();
        // At most eight, newest first, this T3's only, each as the timeline words the same move.
        Assert.Equal([.. Enumerable.Range(1, 8).Select(i => $"thread-demo-moved-{i}")], moves.Select(m => (string)m!["thread"]!).ToArray());
        Assert.All(moves, m => Assert.Equal("dispatch", (string?)m!["kind"]));
        Assert.Equal("Switched by hand to spare · stays until it next runs out", (string?)moves[0]!["text"]);
        Assert.Equal("idle", (string?)moves[0]!["tone"]);
        var timeline = feed["timeline"]!.AsArray().Where(e => ((string?)e!["thread"])?.StartsWith("thread-demo-moved-", StringComparison.Ordinal) == true).ToArray();
        foreach (var m in moves)
            Assert.Equal(m!.ToJsonString(), timeline.Single(e => (string?)e!["thread"] == (string?)m["thread"])!.ToJsonString());
        // Moves only: no other kind of timeline row is among them.
        Assert.DoesNotContain(moves, m => !((string)m!["text"]!).StartsWith("Switched by hand", StringComparison.Ordinal));
        // A reader who doesn't read this T3, with scopes on, gets none.
        await Scoped.Mode(fixture.Source, "on");
        try
        {
            await Scoped.Members(fixture.Source, "alex", "sam");
            await MemoryRows.Run(fixture.Source, "UPDATE connector_connections SET subject_id='alex' WHERE id=@c", ("c", c.Id));
            var sam = await Scoped.Principal(fixture.Source, "moves-sam-" + Guid.NewGuid().ToString("N")[..6], "app", "sam");
            var hers = await Team(s).Feed(sam, await ConnectorStatus.Readable(fixture.Source, sam, default), default);
            Assert.Empty(hers["models"]!["moves"]!.AsArray());
            Assert.DoesNotContain(hers["timeline"]!.AsArray(), e => ((string?)e!["thread"])?.StartsWith("thread-demo-moved-", StringComparison.Ordinal) == true);
        }
        finally
        {
            await MemoryRows.Run(fixture.Source, "UPDATE connector_connections SET subject_id='household' WHERE id=@c", ("c", c.Id));
            await Scoped.Mode(fixture.Source, "off");
        }
    }
}
