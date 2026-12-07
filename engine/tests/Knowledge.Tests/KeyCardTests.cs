using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// Key cards under Needs you (docs/dev/agent-team.md#key-cards-in-a-thread), through the engine's own paths on a real
// database and the fake T3: an agent opens a private card for a key in its own thread (T3's request_secret), which T3 counts
// in no pendingRequestCount and lists with no t3_pending_request; the pass's own read of a running thread takes its newest
// activity and finds the card there, kept in memory only; Agent Team's team feed shows it under Needs you with who asks,
// its label and Open in T3, never answered from the page; the session counts as needing the owner wherever a question
// counts; it goes once the card is filled, declined, timed out or its turn ends; and no value, reason or call's words are
// anywhere in Rhythm. Every thread, card and label is fictional.
public sealed partial class QuestionTests
{
    async Task<JsonArray> Cards(Stack s, Guid? reader = null) => (await Team(s, reader))["cards"]!.AsArray();

    static IEnumerable<JsonObject> CardScans(FakeT3 t3, string thread) =>
        t3.ReadArgs.Where(a => (string?)a["threadId"] == thread && (string?)a["view"] == "activity" && (int?)a["limit"] == T3Runtime.CardScan);

    [PostgresFact] public async Task A_key_card_T3_holds_shows_under_needs_you_with_who_asks_its_label_and_Open_in_T3()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var work = await Work(s, "rotate the deploy token");
        await Dispatched(c, work.Id);
        // Three agents ask for a key: the worker, its lead and the orchestrator; each card a minute apart.
        var worker = t3.OpenCard(FakeT3.Child, "DEMO deploy token", "DEMO the deploy needs it", "Token");
        worker.At = DateTimeOffset.UtcNow.AddMinutes(-3);
        var lead = t3.OpenCard(FakeT3.Lead, "DEMO two keys", "DEMO the sync needs both", "Key id", "Key secret");
        lead.At = DateTimeOffset.UtcNow.AddMinutes(-2);
        var orchestrator = t3.OpenCard(FakeT3.Manual, "DEMO a sign-in code");
        orchestrator.At = DateTimeOffset.UtcNow.AddMinutes(-1);
        t3.Pending.Clear();
        await s.Runtime.ObserveAll(default);
        var cards = await Cards(s);
        // Longest waiting first, each with who asks, its ticket and project, its label, since when and its link.
        Assert.Equal([FakeT3.Child, FakeT3.Lead, FakeT3.Manual], cards.Select(x => (string)x!["thread"]!));
        Assert.Equal(["worker", "lead", "orchestrator"], cards.Select(x => (string)x!["role"]!));
        Assert.Equal(["DEMO deploy token", "DEMO two keys", "DEMO a sign-in code"], cards.Select(x => (string)x!["label"]!));
        var first = cards[0]!;
        Assert.Equal((work.Id.ToString("D"), "DEMO: rotate the deploy token", "agent-demo", c.Id.ToString("D")),
            ((string?)first["work"], (string?)first["title"], (string?)first["project"], (string?)first["connection"]));
        Assert.StartsWith("memory:", (string?)first["graphId"]);
        Assert.Equal(T3Runtime.Instant(worker.At), (string?)first["since"]);
        Assert.Equal($"{T3Runtime.DefaultApp}/threads/{t3.Environment}/{FakeT3.Child}", (string?)first["link"]);
        Assert.Matches("^[0-9a-f]{16}$", (string?)first["card"]);
        // A lead says how many of its tickets wait behind it; another role says nothing.
        Assert.Equal((0, (int?)null), ((int?)cards[1]!["ticketsBehind"], (int?)first["ticketsBehind"]));
        // A card is never a question: no question row, no t3_pending_request call, and T3's held-request count stays 0.
        Assert.Empty(await Questions(s));
        Assert.Empty(t3.Pending);
        Assert.Equal(0, await PendingOn(s, FakeT3.Child));
        // Each was found by the pass's own read of its running thread: its newest activity, one character of text an item.
        Assert.All(new[] { FakeT3.Child, FakeT3.Lead, FakeT3.Manual }, thread => Assert.Contains(CardScans(t3, thread), a => (int?)a["maxCharsPerItem"] == 1));
        // The session counts as needing the owner wherever a question counts: Projects, dispatch's wakes, the operator's commands.
        Assert.Equal(new HashSet<(Guid, string)> { (c.Id, FakeT3.Child), (c.Id, FakeT3.Lead), (c.Id, FakeT3.Manual) }, s.Runtime.Asking().ToHashSet());
        Assert.Equal("person", (string?)(await new DispatchStore(fixture.Source).Views([work.Id], default, s.Runtime.Asking()))[work.Id]["next"]);
        Assert.Equal(3L, await Count("SELECT count(*) FROM agent_threads WHERE connection_id=@c AND asks_owner_since IS NOT NULL", ("c", c.Id)));
        // An AI client reading the feed gets each card without its label, as a question without its words.
        Assert.All(await Cards(s, s.House), x => Assert.Null((string?)x!["label"]));
    }

    [PostgresFact] public async Task A_key_card_leaves_needs_you_once_it_is_filled_declined_timed_out_or_its_turn_ends()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var filled = t3.OpenCard(FakeT3.Manual, "DEMO filled");
        var declined = t3.OpenCard(FakeT3.Child, "DEMO declined");
        var timedOut = t3.OpenCard(FakeT3.Unmapped, "DEMO timed out");
        await s.Runtime.ObserveAll(default);
        Assert.Equal(3, (await Cards(s)).Count);
        // Filled, declined, timed out (T3 records it cancelled): each leaves at the next pass, which reads every thread
        // holding a card again.
        filled.SecretStatus = "saved";
        declined.SecretStatus = "declined";
        timedOut.SecretStatus = "cancelled";
        t3.Reads.Clear();
        await s.Runtime.ObserveAll(default);
        Assert.Empty(await Cards(s));
        Assert.Empty(s.Runtime.Asking());
        Assert.Equal(0L, await Count("SELECT count(*) FROM agent_threads WHERE connection_id=@c AND asks_owner_since IS NOT NULL", ("c", c.Id)));

        // Its turn ends: the thread runs no turn, so it holds no card, whatever T3 still says of the card.
        var ended = t3.OpenCard(FakeT3.Child, "DEMO turn ends");
        await s.Runtime.ObserveAll(default);
        Assert.Single(await Cards(s));
        var child = t3.Threads[FakeT3.Child];
        child.Status = "completed";
        child.Runs[^1] = (child.Runs[^1].Id, "completed", "model-demo");
        await s.Runtime.ObserveAll(default);
        Assert.Empty(await Cards(s));
        Assert.Equal("pending", ended.SecretStatus);

        // A card left waiting on a run that ended, while a newer turn runs, is not open: T3's own page shows none.
        var manual = t3.Threads[FakeT3.Manual];
        t3.OpenCard(FakeT3.Manual, "DEMO left behind");
        manual.Runs[^1] = (manual.Runs[^1].Id, "completed", "model-demo");
        manual.Runs.Add(("run-manual-3", "running", null));
        await s.Runtime.ObserveAll(default);
        Assert.Empty(await Cards(s));

        // The thread gone from T3: its card goes with it; an unmapped project's never shows.
        t3.OpenCard(FakeT3.Manual, "DEMO thread gone");
        await s.Runtime.ObserveAll(default);
        Assert.Single(await Cards(s));
        t3.Threads.Remove(FakeT3.Manual);
        await s.Runtime.ObserveAll(default);
        Assert.Empty(await Cards(s));
        Assert.Empty(s.Runtime.Asking());
    }

    // While someone watches, a quick pass reads a running thread only once it goes quiet with something new since Rhythm
    // last read it: a card shows within one or two quick passes, a busy agent is never read between minutes, and a thread
    // holding a card is read every pass until it closes.
    [PostgresFact] public async Task A_quick_pass_finds_a_key_card_once_its_thread_goes_quiet_and_leaves_busy_threads_to_the_minute()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Connect(s, t3);
        var busy = t3.Threads[FakeT3.Unmapped];
        void Work() => busy.ToolActivity.Add(FakeT3.RhythmCall(t3, FakeT3.Unmapped, "recall", new JsonObject { ["query"] = "DEMO" }, new JsonObject { ["ok"] = true }));
        async Task<List<string>> Quick()
        {
            Work();
            t3.Reads.Clear();
            await s.Runtime.ObserveAll(default, quick: true);
            return [.. t3.Reads];
        }
        Assert.Empty(await Quick());
        // The card opens: the first quick pass sees the thread grow, the next sees it quiet and reads it.
        var card = t3.OpenCard(FakeT3.Manual, "DEMO quick card");
        Assert.Empty(await Quick());
        Assert.Empty(await Cards(s));
        Assert.Equal([FakeT3.Manual], await Quick());
        Assert.Equal("DEMO quick card", (string?)Assert.Single(await Cards(s))!["label"]);
        // Held, it is read at each quick pass; the busy thread never is.
        Assert.Equal([FakeT3.Manual], await Quick());
        card.SecretStatus = "saved";
        Assert.Equal([FakeT3.Manual], await Quick());
        Assert.Empty(await Cards(s));
        // Closed and read, it is quiet with nothing new: not read again until the minute's pass.
        Assert.Empty(await Quick());
        t3.Reads.Clear();
        await s.Runtime.ObserveAll(default);
        Assert.Contains(FakeT3.Unmapped, t3.Reads);
        Assert.Contains(FakeT3.Manual, t3.Reads);
    }

    // A key goes into T3's card and nowhere else: Rhythm reads one character of each item's text, so neither the card's
    // reason, its field labels nor anything the request_secret call holds reaches the feeds or the database.
    [PostgresFact] public async Task Nothing_of_a_key_card_but_its_label_is_anywhere_in_Rhythm()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Connect(s, t3);
        t3.OpenCard(FakeT3.Manual, "DEMO label shown", string.Concat("DEMO reason ", "never-kept-", "k3y9"), string.Concat("DEMO field ", "never-kept-", "k3y9"));
        await s.Runtime.ObserveAll(default);
        Assert.Single(await Cards(s));
        foreach (var table in new[] { "agent_actions", "agent_threads", "agent_turns", "dispatch_log", "memories", "memory_events", "connector_events" })
            Assert.Equal(0L, await Count($"SELECT count(*) FROM {table} x WHERE x::text LIKE '%never-kept-k3y9%' OR x::text LIKE '%DEMO label shown%'"));
        Assert.DoesNotContain("never-kept-k3y9", (await Team(s)).ToJsonString());
        Assert.DoesNotContain("never-kept-k3y9", (await s.Runtime.Feed(null, default)).ToJsonString());
        Assert.DoesNotContain("request_secret", (await Team(s)).ToJsonString());
    }
}
