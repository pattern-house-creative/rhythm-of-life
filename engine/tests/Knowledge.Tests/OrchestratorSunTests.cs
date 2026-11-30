using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// Agent Team's sun (docs/dev/agent-team.md, The page; docs/dev/dispatch.md, What the views show): the sessions feed marks the
// session its T3's dispatch settings name as the orchestrator, with Rhythm's own word only, and no other session; the
// dispatch summary says whether one is set. Unset, no session carries the mark; set again, the same one does. Each change of
// the setting is followed by two more passes with a fresh observation that move nothing else. Every thread is made up.
public sealed partial class DispatchTests
{
    static JsonNode[] Marked(JsonObject feed, string role) =>
        [.. feed["sessions"]!.AsArray().Where(x => (string?)x!["dispatch"]?["role"] == role).Select(x => x!)];

    [PostgresFact] public async Task SessionsFeed_MarksTheOrchestratorsThread_AndNoOther()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        // A lead with its thread too, so the mark has others to stay off.
        var (_, _, lead) = await Handed(s, board, "Mend the garden gate.");
        // Settled first, so the passes after each change below have nothing of their own to do.
        await Pass(s);
        await Pass(s);
        await s.Runtime.ObserveAll(default);
        var feed = await s.Runtime.Feed(null, default);
        var sun = Assert.Single(Marked(feed, "orchestrator"));
        Assert.Equal(FakeT3.Manual, (string?)sun["thread"]);
        // Rhythm's own word and nothing else: no T3 words, no project, no ticket.
        Assert.Equal("""{"role":"orchestrator"}""", sun["dispatch"]!.ToJsonString());
        Assert.Contains(Marked(feed, "lead"), x => (string?)x["thread"] == lead);
        Assert.DoesNotContain(Marked(feed, "lead").Concat(Marked(feed, "worker")), x => (string?)x["thread"] == FakeT3.Manual);
        Assert.Equal(1, feed["sessions"]!.AsArray().Count(x => x!["dispatch"]?["role"] is not null && (string?)x["thread"] == FakeT3.Manual));
        Assert.True((bool)feed["dispatch"]!["orchestratorSet"]!);
        Assert.True((bool)(await TeamFeed(s))["dispatch"]!["orchestratorSet"]!);
        Schemas.ValidDef(Schemas.Folder("mcp"), "app_dashboards.output.schema.json", "dispatch-summary", feed["dispatch"]!);

        // None set: no session carries the mark, and the summary says so; the manual thread is a plain session again.
        var before = await Moved();
        await s.Store.SetOrchestrator(s.App, c.Id, null, default);
        await TwoMorePasses(s, before);
        feed = await s.Runtime.Feed(null, default);
        Assert.Empty(Marked(feed, "orchestrator"));
        Assert.Null(feed["sessions"]!.AsArray().Single(x => (string?)x!["thread"] == FakeT3.Manual)!["dispatch"]);
        Assert.False((bool)feed["dispatch"]!["orchestratorSet"]!);
        Assert.False((bool)(await TeamFeed(s))["dispatch"]!["orchestratorSet"]!);
        Schemas.ValidDef(Schemas.Folder("mcp"), "app_dashboards.output.schema.json", "dispatch-summary", feed["dispatch"]!);

        // Set again: the same thread, and only it.
        await s.Store.SetOrchestrator(s.App, c.Id, FakeT3.Manual, default);
        await TwoMorePasses(s, await Moved());
        Assert.Equal(FakeT3.Manual, (string?)Assert.Single(Marked(await s.Runtime.Feed(null, default), "orchestrator"))["thread"]);
    }
}
