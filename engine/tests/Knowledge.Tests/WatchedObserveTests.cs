using System.Text.Json.Nodes;
using Knowledge.Connectors;
using Knowledge.Relationships;

namespace Knowledge.Tests;

// Agent Team keeping up (docs/dev/agent-sessions.md#observing): a full read of a team or sessions feed is someone watching,
// and while someone watches the connector loop makes a quick pass every 15 seconds between its minutes. A quick pass lists
// the threads and reads only those whose listing moved, that hold a request or that stopped lately, never the project list;
// any pass reads a thread whose listing just moved first, however many others wait; and passes that find nothing new give
// the page the same words but their times, so the page draws nothing for them. Every thread and question is fictional.
public sealed partial class QuestionTests
{
    DashboardFeeds Feeds(Stack s) => new(s.Db, s.Map, s.Registry, MemoryToolSettings.With("tools: on, work: on"));

    [PostgresFact] public async Task A_full_read_of_a_team_or_sessions_feed_is_someone_watching_and_a_cards_preview_is_not()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Connect(s, t3);
        Assert.False(s.Runtime.Watching.Watched, "nobody has read Agent Team");
        await Feeds(s).Read(s.App, [new("team", "team", null!), new("sessions", "sessions", null!)], true, default);
        Assert.False(s.Runtime.Watching.Watched, "a launcher card's preview");
        await Feeds(s).Read(s.App, [new("sessions", "sessions", null!)], false, default);
        Assert.True(s.Runtime.Watching.Watched, "the sessions feed, read in full");
        // A new engine process: nobody watches until a read; the team feed alone is enough.
        var next = await Start(t3);
        Assert.False(next.Runtime.Watching.Watched);
        await Feeds(next).Read(next.App, [new("team", "team", null!)], false, default);
        Assert.True(next.Runtime.Watching.Watched, "the team feed, read in full");
    }

    [PostgresFact] public async Task A_quick_pass_reads_what_moved_asks_or_stopped_lately_and_leaves_the_rest_to_the_minute()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Connect(s, t3);
        // Whole seconds, as T3's times are kept exactly (a time more precise than the database's would read as moved).
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        // Nothing moved: the quick pass lists the threads, reads none, and asks T3 for no project list.
        t3.Reads.Clear();
        t3.Calls.Clear();
        await s.Runtime.ObserveAll(default, quick: true);
        Assert.Empty(t3.Reads);
        Assert.Contains("t3_thread_list", t3.Calls);
        Assert.DoesNotContain("t3_project_list", t3.Calls);
        // The minute's pass still reads the sessions that run or wait, and lists the projects.
        t3.Calls.Clear();
        await s.Runtime.ObserveAll(default);
        Assert.Contains(FakeT3.Manual, t3.Reads);
        Assert.Contains(FakeT3.Child, t3.Reads);
        Assert.Contains("t3_project_list", t3.Calls);

        // A session stops: the next quick pass reads it, and only it, and the feed shows it stopped with its run ended.
        var child = t3.Threads[FakeT3.Child];
        child.Status = "completed";
        child.Updated = now;
        child.Runs[0] = (child.Runs[0].Id, "completed", "model-demo");
        t3.Reads.Clear();
        await s.Runtime.ObserveAll(default, quick: true);
        Assert.Equal([FakeT3.Child], t3.Reads);
        var fed = (await s.Runtime.Feed(null, default))["sessions"]!.AsArray().Single(x => (string?)x!["thread"] == FakeT3.Child)!;
        Assert.Equal(("completed", "completed"), ((string?)fed["status"], (string?)fed["runs"]![0]!["status"]));

        // Stopped lately, it is read again at each quick pass: a question it asks as its turn ends, with no new update time
        // (Codex's form), shows at the next one.
        t3.Reads.Clear();
        child.Questions.Add(new FakeT3.Question { Id = "req-quick-ended", Items = new JsonArray(Two("DEMO asked as the turn ended?")) });
        await s.Runtime.ObserveAll(default, quick: true);
        Assert.Equal([FakeT3.Child], t3.Reads);
        Assert.Equal("req-quick-ended", (string?)(await Asked(s, FakeT3.Child))["request"]);

        // A running session that asks is set waiting by T3, so its listing moves: read first; the stopped one holding a
        // request after it; the lead, waiting with nothing new, and the other running session wait for the minute's pass.
        t3.Ask(FakeT3.Manual, "req-quick-run", Two("DEMO asked mid-turn?"));
        t3.Threads[FakeT3.Manual].Updated = now.AddSeconds(1);
        t3.Reads.Clear();
        await s.Runtime.ObserveAll(default, quick: true);
        Assert.Equal([FakeT3.Manual, FakeT3.Child], t3.Reads);
        Assert.Equal("req-quick-run", (string?)(await Asked(s, FakeT3.Manual))["request"]);
        t3.Reads.Clear();
        await s.Runtime.ObserveAll(default);
        Assert.Contains(FakeT3.Lead, t3.Reads);
        Assert.Contains(FakeT3.Unmapped, t3.Reads);
    }

    [PostgresFact] public async Task A_thread_that_just_stopped_is_read_on_the_next_pass_however_many_others_wait()
    {
        await Clean();
        var t3 = new FakeT3();
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        // More running sessions than a pass reads, every one updated after the one that will stop.
        for (var i = 0; i < T3Runtime.MaxDetailReads + 5; i++)
        {
            var id = $"thread-demo-busy-{i:D2}";
            t3.Threads[id] = new() { Id = id, Project = FakeT3.MappedProject, Title = $"DEMO busy {i}", Status = "running", Updated = now.AddMinutes(-1).AddSeconds(-i),
                Runs = [($"run-{id}-1", "running", "model-demo")] };
        }
        var stops = t3.Threads[FakeT3.TwinB];
        stops.Status = "running";
        stops.Updated = now.AddHours(-1);
        stops.Runs = [("run-twin-b-1", "running", "model-demo")];
        var s = await Start(t3);
        await Connect(s, t3);
        await s.Runtime.ObserveAll(default);
        // It stops, and T3 leaves its update time where it was: the oldest of more than 30 sessions a pass would read again.
        stops.Status = "completed";
        stops.Runs = [("run-twin-b-1", "completed", "model-demo")];
        t3.Reads.Clear();
        await s.Runtime.ObserveAll(default);
        Assert.Equal(T3Runtime.MaxDetailReads, t3.Reads.Count);
        Assert.Equal(FakeT3.TwinB, t3.Reads[0]);
        // A quick pass reads it first too.
        stops.Status = "running";
        t3.Reads.Clear();
        await s.Runtime.ObserveAll(default, quick: true);
        Assert.Equal(FakeT3.TwinB, t3.Reads[0]);
    }

    // What watching costs T3, which runs on the owner's own computer: on a busy team of 40 sessions (21 running, 7 waiting,
    // 5 of those asking a question, 6 completed and 6 failed, 3 of the stopped ones in the last 10 minutes), a quick pass
    // that finds nothing new asks T3 14 times (the listing, 8 reads, 5 question lists), the minute's pass 32 (the project
    // list, the listing, the 25 reads of its bound, 5 question lists); each pass also opens its session (2 requests).
    [PostgresFact] public async Task On_forty_sessions_a_quick_pass_that_finds_nothing_new_asks_T3_14_times_and_the_minutes_pass_32()
    {
        await Clean();
        var t3 = new FakeT3();
        t3.Threads.Clear();
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        for (var i = 0; i < 40; i++)
        {
            var id = $"thread-demo-team-{i:D2}";
            // 0-4 waiting with a question (asked a minute ago, so T3 moved them), 5-6 waiting, 7-27 running, 28-33 completed,
            // 34-39 failed; 28, 29 and 34 stopped in the last 10 minutes, the rest two hours ago.
            var status = i < 7 ? "waiting" : i < 28 ? "running" : i < 34 ? "completed" : "failed";
            var updated = i < 5 ? now.AddMinutes(-1).AddSeconds(-i) : i is 28 or 29 or 34 ? now.AddMinutes(-3).AddSeconds(-i)
                : i >= 28 ? now.AddHours(-2).AddSeconds(-i) : now.AddMinutes(-20).AddSeconds(-i);
            var thread = t3.Threads[id] = new() { Id = id, Project = FakeT3.MappedProject, Title = $"DEMO team {i}", Status = status, Updated = updated,
                Runs = [($"run-{id}-1", status, "model-demo")] };
            if (i < 5) thread.Questions.Add(new FakeT3.Question { Id = $"req-team-{i:D2}", Items = new JsonArray(Two($"DEMO question {i}?")) });
        }
        var s = await Start(t3);
        await Connect(s, t3);
        await s.Runtime.ObserveAll(default);
        Assert.Equal(5, (await Questions(s)).Count);

        t3.Calls.Clear();
        t3.Reads.Clear();
        await s.Runtime.ObserveAll(default, quick: true);
        int Made(string tool) => t3.Calls.Count(c => c == tool);
        Assert.Equal((1, 8, 5, 0, 14), (Made("t3_thread_list"), Made("t3_thread_read"), Made("t3_pending_request"), Made("t3_project_list"), t3.Calls.Count));
        Assert.Equal(["thread-demo-team-00", "thread-demo-team-01", "thread-demo-team-02", "thread-demo-team-03", "thread-demo-team-04",
            "thread-demo-team-28", "thread-demo-team-29", "thread-demo-team-34"], t3.Reads.Order(StringComparer.Ordinal));

        t3.Calls.Clear();
        await s.Runtime.ObserveAll(default);
        Assert.Equal((1, 25, 5, 1, 32), (Made("t3_thread_list"), Made("t3_thread_read"), Made("t3_pending_request"), Made("t3_project_list"), t3.Calls.Count));
    }

    [PostgresFact] public async Task Passes_that_find_nothing_new_give_the_page_the_same_words_but_their_times()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Connect(s, t3);
        await s.Runtime.ObserveAll(default);
        // The team and sessions feeds as Agent Team reads them, without the times the page leaves out of its comparison
        // (when the feeds were read, when T3 was last observed, when the connection was last checked).
        async Task<(string Read, string Words)> Read()
        {
            var feeds = (await Feeds(s).Read(s.App, [new("team", "team", null!), new("sessions", "sessions", null!)], false, default))["feeds"]!;
            return (Without(feeds.DeepClone(), "asOf").ToJsonString(), Without(feeds.DeepClone(), "asOf", "observedAt", "checkedAt").ToJsonString());
        }
        var before = await Read();
        // The feeds' times are kept to the second: wait past the next one, so the passes' times differ.
        await Task.Delay(1100);
        await s.Runtime.ObserveAll(default, quick: true);
        await s.Runtime.ObserveAll(default);
        var after = await Read();
        Assert.NotEqual(before.Read, after.Read);
        Assert.Equal(before.Words, after.Words);
    }

    static JsonNode Without(JsonNode node, params string[] names)
    {
        if (node is JsonObject o)
        {
            foreach (var name in names) o.Remove(name);
            foreach (var (_, v) in o) if (v is not null) Without(v, names);
        }
        else if (node is JsonArray a) foreach (var v in a) if (v is not null) Without(v, names);
        return node;
    }
}
