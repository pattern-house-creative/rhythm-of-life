using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// Dispatch follows a stopped worker (docs/dev/model-pool.md, Who is followed; migration 116): the thread of a dispatched
// claim read from T3's own record of the call, as each client's adapter records it; a worker whose checkout is on another
// branch followed by its claim, moved, continued and its lead told; a lane that lists who works it now; a move held by a
// background task told to the lead once, at once; a newer run stopped on the same limit keeping the move; and no nudge
// or escalation while only a stopped worker may report. Every project, thread, model and word is made up.
public sealed class ClaimCallTests
{
    static readonly Guid Ticket = Guid.Parse("0f1e2d3c-4b5a-4968-8778-695a4b3c2d1e"), Claim = Guid.Parse("1a2b3c4d-5e6f-4071-8293-a4b5c6d7e8f9"),
        Other = Guid.Parse("9f8e7d6c-5b4a-4392-8170-6f5e4d3c2b1a");
    static readonly T3Runtime.WantedClaim[] Wanted = [new(Claim, Ticket)];
    const string Label = "T3 dispatch/2c3d4e5f-6a7b-4c8d-9e0f-a1b2c3d4e5f6/demo-worker - alpha";

    static string Text(JsonObject item) => (string)item["text"]!;
    static JsonObject Input(Guid ticket, Guid? claim = null)
    {
        var input = new JsonObject { ["id"] = ticket.ToString("D"), ["expected_revision"] = 4, ["label"] = Label, ["branch"] = "t3/demo-lane" };
        if (claim is { } c) input["claim_id"] = c.ToString("D");
        return input;
    }

    static FakeT3 T3(string thread)
    {
        var t3 = new FakeT3();
        t3.Threads[thread] = new() { Id = thread, Project = FakeT3.MappedProject, Title = "DEMO worker", Status = "running", Runs = [("run-demo-1", "running", null)] };
        return t3;
    }

    // Both shapes, read whole: a claim_work whose answer names the claim and its ticket proves it; so does a later call whose
    // input carries its claim_id (a renewal, a report, also given as JSON text); a refused call, another ticket's claim or
    // another claim's id proves nothing.
    [Fact] public void A_claim_is_proved_by_the_threads_own_successful_call_in_either_clients_shape()
    {
        var t3 = T3("thread-demo-w");
        foreach (var codex in new[] { false, true })
        {
            var claimed = FakeT3.RhythmCall(t3, "thread-demo-w", "claim_work", Input(Ticket), FakeT3.ClaimAnswer(Ticket, Claim, Label, 5), codex);
            Assert.Equal([(Claim, "claimed")], T3Runtime.Proofs(Text(claimed), Wanted).ToArray());
            var renewed = FakeT3.RhythmCall(t3, "thread-demo-w", "claim_work", Input(Ticket, Claim), FakeT3.ClaimAnswer(Ticket, Claim, Label, 6), codex);
            Assert.Equal([(Claim, "claimed"), (Claim, "named")], T3Runtime.Proofs(Text(renewed), Wanted).ToArray());
            var report = FakeT3.RhythmCall(t3, "thread-demo-w", "report_work", new JsonObject
            {
                ["report_id"] = Guid.NewGuid().ToString("D"), ["ticket"] = Other.ToString("D"), ["claim_id"] = Guid.NewGuid().ToString("D"),
                ["kind"] = "receipt", ["outcome"] = "DEMO step done.", ["also"] = new JsonArray(new JsonObject { ["ticket"] = Ticket.ToString("D"), ["claim_id"] = Claim.ToString("D") }).ToJsonString(),
            }, new JsonObject { ["reportId"] = Guid.NewGuid().ToString("D"), ["waitingFor"] = null, ["replayed"] = false }, codex);
            Assert.Equal([(Claim, "named")], T3Runtime.Proofs(Text(report), Wanted).ToArray());
            // Refused: Rhythm's answer says so (Codex keeps {error} for a failed call).
            var refused = FakeT3.RhythmCall(t3, "thread-demo-w", "claim_work", Input(Ticket, Claim), new JsonObject { ["ok"] = false, ["error"] = "claimed", ["message"] = "DEMO held." }, codex);
            Assert.Empty(T3Runtime.Proofs(Text(refused), Wanted));
            foreach (var status in new[] { "confirm_work", "awaiting_source" })
            {
                var pending = FakeT3.RhythmCall(t3, "thread-demo-w", "report_work", Input(Ticket, Claim),
                    new JsonObject { ["ok"] = true, ["status"] = status }, codex);
                Assert.Empty(T3Runtime.Proofs(Text(pending), Wanted));
            }
            Assert.Empty(T3Runtime.Proofs(Text(FakeT3.RhythmCall(t3, "thread-demo-w", "claim_work", Input(Other), FakeT3.ClaimAnswer(Other, Claim, Label, 5), codex)), Wanted));
            Assert.Empty(T3Runtime.Proofs(Text(FakeT3.RhythmCall(t3, "thread-demo-w", "claim_work", Input(Ticket), FakeT3.ClaimAnswer(Ticket, Other, Label, 5), codex)), Wanted));
            // Another tool that names the claim is no proof.
            Assert.Empty(T3Runtime.Proofs(Text(FakeT3.RhythmCall(t3, "thread-demo-w", "get", Input(Ticket, Claim), FakeT3.ClaimAnswer(Ticket, Claim, Label, 5), codex)), Wanted));
        }
        // The tool by its own name, whatever the client calls its Rhythm connector.
        Assert.Equal("claim_work", T3Runtime.ClaimTool("mcp__claude_ai_Rhythm_Demo_MCP__claim_work"));
        Assert.Equal("report_work", T3Runtime.ClaimTool("rhythm_demo.report_work"));
        Assert.Equal("release_work", T3Runtime.ClaimTool("release_work"));
        Assert.Null(T3Runtime.ClaimTool("mcp__x__claim_works"));
        Assert.Null(T3Runtime.ClaimTool("xclaim_work"));
        // An older shape: content blocks, or the answer's text alone; an error flag at the top is no answer.
        Assert.NotNull(T3Runtime.Answer(new JsonArray(new JsonObject { ["type"] = "text", ["text"] = """{"ok":true}""" })));
        Assert.NotNull(T3Runtime.Answer(JsonValue.Create("""{"ok":true}""")));
        Assert.Null(T3Runtime.Answer(new JsonObject { ["isError"] = true, ["content"] = """{"ok":true}""" }));
    }

    const string Worker = "thread-demo-w", Lead = "thread-demo-l";
    static readonly JsonObject Refused = new() { ["ok"] = false, ["error"] = "claimed", ["message"] = "DEMO held by another session." };

    // The search over the stand-in's own t3_thread_read, as the engine's reads reach it.
    static Task<T3Runtime.ClaimSearch> Search(FakeT3 t3, string thread, DateTimeOffset since, int budget = Dispatcher.ClaimReadsPerPass) =>
        T3Runtime.ClaimProofs((args, _) => Task.FromResult(t3.Read(args)), thread, Wanted, since, budget, default);

    // A Rhythm call of the thread at `at` that proves nothing here (a read of a memory), its text longer than a scan shows.
    static JsonObject Filler(FakeT3 t3, string thread, DateTimeOffset at) =>
        FakeT3.RhythmCall(t3, thread, "get", new JsonObject { ["id"] = Guid.NewGuid().ToString("D") },
            new JsonObject { ["ok"] = true, ["content"] = "DEMO " + new string('x', 600) }, at: at);

    static void Add(FakeT3 t3, string thread, int count, DateTimeOffset at)
    {
        for (var i = 0; i < count; i++) t3.Threads[thread].ToolActivity.Add(Filler(t3, thread, at));
    }

    static int Scans(FakeT3 t3) => t3.ReadArgs.Count(a => a["itemId"] is null);
    static int Whole(FakeT3 t3) => t3.ReadArgs.Count(a => a["itemId"] is not null);

    // T3 0.1.13 keeps a read's answer within 30,000 bytes (timelineItemsWithinBudget): a page of 100 short items holds what
    // fits from the tail, earlierPosition is its first kept item, and a page before it goes on from there; an item too large
    // alone is kept with its text cut to fit.
    [Fact] public void The_stand_in_keeps_a_read_within_T3s_answer_limit()
    {
        var t3 = T3(Worker);
        Add(t3, Worker, 100, DateTimeOffset.UtcNow);
        JsonElement Page(long before) => t3.Read(new JsonObject
        {
            ["threadId"] = Worker, ["view"] = "activity", ["beforePosition"] = before, ["limit"] = 100, ["maxCharsPerItem"] = 400, ["runLimit"] = 1,
        });
        var tail = Page(9_007_199_254_740_991L);
        var positions = tail.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("position").GetInt32()).ToArray();
        Assert.InRange(positions.Length, 10, 60);
        Assert.Equal(Enumerable.Range(100 - positions.Length, positions.Length), positions);
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(JsonNode.Parse(tail.GetRawText())!.ToJsonString(new System.Text.Json.JsonSerializerOptions
            { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })), 1, FakeT3.ReadMaxBytes);
        Assert.Equal((positions[0], 99, false), (tail.GetProperty("earlierPosition").GetInt32(), tail.GetProperty("nextPosition").GetInt32(), tail.GetProperty("hasMore").GetBoolean()));
        var before = Page(positions[0]);
        Assert.Equal(positions[0] - 1, before.GetProperty("items").EnumerateArray().Last().GetProperty("position").GetInt32());

        var big = Filler(t3, Worker, DateTimeOffset.UtcNow);
        big["text"] = new string('"', 25_000);
        t3.Threads[Worker].ToolActivity.Add(big);
        var alone = t3.Read(new JsonObject
        {
            ["threadId"] = Worker, ["view"] = "activity", ["itemId"] = (string)big["itemId"]!, ["limit"] = 1, ["maxCharsPerItem"] = 20_000, ["runLimit"] = 1,
        }).GetProperty("items")[0];
        Assert.True(alone.GetProperty("textTruncated").GetBoolean());
        Assert.InRange(alone.GetProperty("text").GetString()!.Length, 1_000, 14_999);
        Assert.Equal(alone.GetProperty("text").GetString()!.Length, alone.GetProperty("nextTextOffset").GetInt32());
    }

    // The scan reads page after page from the tail until activity older than the claim: here the claim_work is past the first
    // page, the second reaches it and the older activity, and the search ends there, covered. A thread with no earlier page
    // is covered by one read.
    [Fact] public async Task A_search_pages_back_to_the_claim_and_stops_at_older_activity()
    {
        var now = DateTimeOffset.UtcNow;
        var t3 = T3(Worker);
        Add(t3, Worker, 40, now.AddHours(-2));
        t3.Threads[Worker].ToolActivity.Add(FakeT3.RhythmCall(t3, Worker, "claim_work", Input(Ticket), FakeT3.ClaimAnswer(Ticket, Claim, Label, 5), at: now.AddMinutes(-20)));
        Add(t3, Worker, 60, now.AddMinutes(-5));
        var search = await Search(t3, Worker, now.AddMinutes(-30));
        Assert.Equal([(Claim, "claimed")], search.Held.ToArray());
        Assert.True(search.Covered);
        Assert.Equal((2, 1, 3), (Scans(t3), Whole(t3), search.Reads));

        var quiet = T3(Worker);
        Add(quiet, Worker, 5, now.AddMinutes(-5));
        search = await Search(quiet, Worker, now.AddMinutes(-30));
        Assert.Equal((0, true, 1), (search.Held.Count, search.Covered, search.Reads));
    }

    // A search that stops before it reaches back to the claim covers nothing: three pages that are all newer than the claim,
    // or a budget spent; so does one given no budget.
    [Fact] public async Task A_search_that_stops_short_of_the_claim_covers_nothing()
    {
        var now = DateTimeOffset.UtcNow;
        var t3 = T3(Worker);
        t3.Threads[Worker].ToolActivity.Add(FakeT3.RhythmCall(t3, Worker, "claim_work", Input(Ticket), FakeT3.ClaimAnswer(Ticket, Claim, Label, 5), at: now.AddMinutes(-20)));
        Add(t3, Worker, 150, now.AddMinutes(-5));
        var search = await Search(t3, Worker, now.AddMinutes(-30));
        Assert.Equal((0, false, T3Runtime.ClaimScanPages, 0), (search.Held.Count, search.Covered, search.Reads, Whole(t3)));
        search = await Search(t3, Worker, now.AddMinutes(-30), budget: 2);
        Assert.Equal((0, false, 2), (search.Held.Count, search.Covered, search.Reads));
        search = await Search(t3, Worker, now.AddMinutes(-30), budget: 0);
        Assert.Equal((0, false, 0), (search.Held.Count, search.Covered, search.Reads));
    }

    // Calls that may concern the claim are read whole newest first, at most six: a refused claim_work proves nothing, the
    // newest one that succeeded proves the claim at the first read. Seven refused ones: six are read, and the search covers
    // nothing; six: all are read, and it covers the thread.
    [Fact] public async Task A_search_reads_at_most_six_calls_newest_first()
    {
        var now = DateTimeOffset.UtcNow;
        FakeT3 Tried(int refused, bool claimed)
        {
            var t3 = T3(Worker);
            for (var i = 0; i < refused; i++)
                t3.Threads[Worker].ToolActivity.Add(FakeT3.RhythmCall(t3, Worker, "claim_work", Input(Ticket), Refused, at: now.AddMinutes(-10 + i)));
            if (claimed) t3.Threads[Worker].ToolActivity.Add(FakeT3.RhythmCall(t3, Worker, "claim_work", Input(Ticket), FakeT3.ClaimAnswer(Ticket, Claim, Label, 5), at: now.AddMinutes(-1)));
            return t3;
        }
        var t3 = Tried(7, true);
        var search = await Search(t3, Worker, now.AddMinutes(-30));
        Assert.Equal([(Claim, "claimed")], search.Held.ToArray());
        Assert.Equal((1, true), (Whole(t3), search.Covered));
        t3 = Tried(7, false);
        search = await Search(t3, Worker, now.AddMinutes(-30));
        Assert.Equal((0, T3Runtime.ClaimItemReads, false), (search.Held.Count, Whole(t3), search.Covered));
        t3 = Tried(6, false);
        search = await Search(t3, Worker, now.AddMinutes(-30));
        Assert.Equal((0, T3Runtime.ClaimItemReads, true), (search.Held.Count, Whole(t3), search.Covered));
    }

    // Only the thread's own completed call proves a claim: not a copy of another thread's call that T3 shows in it (inherited
    // by a fork, or another thread's item with its source thread), and not its own call still running, whatever its text.
    [Fact] public async Task Only_a_threads_own_completed_call_proves_a_claim()
    {
        var now = DateTimeOffset.UtcNow;
        var t3 = T3(Worker);
        t3.Threads[Lead] = new() { Id = Lead, Project = FakeT3.MappedProject, Title = "DEMO lead", Status = "running", Runs = [("run-demo-l", "running", null)] };
        var call = FakeT3.RhythmCall(t3, Worker, "claim_work", Input(Ticket), FakeT3.ClaimAnswer(Ticket, Claim, Label, 5), at: now.AddMinutes(-5));
        var inherited = (JsonObject)call.DeepClone();
        inherited["visibility"] = "inherited";
        var shown = (JsonObject)call.DeepClone();
        var running = FakeT3.RhythmCall(t3, Lead, "claim_work", Input(Ticket), FakeT3.ClaimAnswer(Ticket, Claim, Label, 5), at: now.AddMinutes(-5), status: "running");
        foreach (var copy in new[] { inherited, shown, running })
        {
            t3.Threads[Lead].ToolActivity = [copy];
            var search = await Search(t3, Lead, now.AddMinutes(-30));
            Assert.Empty(search.Held);
            Assert.True(search.Covered);
        }
        t3.Threads[Worker].ToolActivity.Add(call);
        Assert.Equal([(Claim, "claimed")], (await Search(t3, Worker, now.AddMinutes(-30))).Held.ToArray());
    }
}

public sealed partial class DispatchTests
{
    async Task<string[]> LaneThreads(Guid item) => (string[])(await MemoryRows.Scalar(fixture.Source,
        "SELECT threads FROM work_lanes WHERE state='open' AND tickets @> ARRAY[@i]", ("i", item)))!;

    async Task<(int Tries, string? Thread, string? How)> ClaimRow(Guid claim)
    {
        await using var cmd = fixture.Source.CreateCommand("SELECT tries,thread,how FROM dispatch_claim_threads WHERE claim_id=@c");
        cmd.Parameters.AddWithValue("c", claim);
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync() ? (r.GetInt32(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)) : (0, null, null);
    }

    async Task<IReadOnlyList<(string Thread, string Role, Guid? Project)>> FollowedOn(Guid connection) => await new ModelStore(fixture.Source).Followed(connection, default);

    async Task Due(Guid move) => await MemoryRows.Run(fixture.Source, "UPDATE model_moves SET next_at=now()-interval '1 second' WHERE id=@m", ("m", move));

    // A claim not found is due to be looked for again now.
    async Task LookNow(Guid claim) => await MemoryRows.Run(fixture.Source, "UPDATE dispatch_claim_threads SET next_at=now()-interval '1 second' WHERE claim_id=@c", ("c", claim));

    // The last look for a claim: the looks so far, the thread found, where the next look reads from (tried_at: the last look
    // that covered it), and the minutes until the next look.
    async Task<(int Tries, string? Thread, DateTimeOffset? TriedAt, double Wait)> Looked(Guid claim)
    {
        await using var cmd = fixture.Source.CreateCommand("SELECT tries,thread,tried_at,extract(epoch FROM next_at-now())::float8/60 FROM dispatch_claim_threads WHERE claim_id=@c");
        cmd.Parameters.AddWithValue("c", claim);
        await using var r = await cmd.ExecuteReaderAsync();
        Assert.True(await r.ReadAsync());
        return (r.GetInt32(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateTimeOffset>(2), r.GetDouble(3));
    }

    // The reads made to look for claims since read number `from`: scan pages (activity at a scan's 400 characters an item)
    // and calls read whole (by item id); no other read of the engine asks for either.
    static IEnumerable<JsonObject> ClaimReadArgs(FakeT3 t3, int from) =>
        t3.ReadArgs.Skip(from).Where(a => a["itemId"] is not null || (int?)a["maxCharsPerItem"] == T3Runtime.ClaimScanChars);
    static int ClaimReads(FakeT3 t3, int from) => ClaimReadArgs(t3, from).Count();
    static HashSet<string> ScannedFor(FakeT3 t3, int from) => [.. ClaimReadArgs(t3, from).Where(a => a["itemId"] is null).Select(a => (string)a["threadId"]!)];

    // A refused claim_work of the thread on the ticket (as a worker trying a ticket another holds): it may concern the claim,
    // so a search reads it whole, and it proves nothing.
    static void Tries(FakeT3 t3, string thread, Guid item, int count)
    {
        for (var i = 0; i < count; i++)
            t3.Threads[thread].ToolActivity.Add(FakeT3.RhythmCall(t3, thread, "claim_work", new JsonObject { ["id"] = item.ToString("D"), ["expected_revision"] = 2 },
                new JsonObject { ["ok"] = false, ["error"] = "claimed", ["message"] = "DEMO held by another session." }));
    }

    // A ticket handed to its lead, with `workers` workers of that lead, each running on its own branch and updated now.
    async Task<(Connection C, Guid Item, Guid Grant, string Lead, string[] Workers, PickedTarget Target)> Crew(Stack s, FakeT3 t3, string words, int workers)
    {
        var (c, board) = await Pooled(s, t3);
        var item = await Work(s, words);
        var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
        await Appoint(s, Demo);
        await s.Dispatch.Tick(default);
        var lead = (await LeadThread(item))!;
        var target = await WorkerTarget(s, item);
        var crew = Enumerable.Range(0, workers).Select(i => Delegate(t3, lead, $"t3/demo-crew-{i}", target.Instance, target.Model)).ToArray();
        await s.Runtime.ObserveAll(default);
        return (c, item, grant, lead, crew, target);
    }

    // T3 shows the worker's own claim_work call with Rhythm's answer (as Claude's adapter records it, or Codex's).
    static void ShowsClaim(FakeT3 t3, string worker, Guid item, Guid grant, Guid claim, string target, string branch, bool codex = false)
    {
        var label = Label(grant, target: target);
        t3.Threads[worker].ToolActivity.Add(FakeT3.RhythmCall(t3, worker, "claim_work", new JsonObject
        {
            ["id"] = item.ToString("D"), ["expected_revision"] = 2, ["label"] = label, ["branch"] = branch,
        }, FakeT3.ClaimAnswer(item, claim, label, 3), codex));
        t3.Threads[worker].Updated = DateTimeOffset.UtcNow;
    }

    // An approved ticket handed to its lead, whose worker (a child it delegated, its checkout on `checkout`) claims it on
    // `branch`; then T3 shows that claim_work call and the next pass finds its thread.
    async Task<(Guid Item, Guid Grant, string Lead, string Worker, Guid Claim)> Claimed(Stack s, FakeT3 t3, Guid board, string words, string checkout,
        string branch, bool codex = false)
    {
        var item = await Work(s, words);
        var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
        await Appoint(s, Demo);
        await s.Dispatch.Tick(default);
        var lead = (await LeadThread(item))!;
        var target = await WorkerTarget(s, item);
        var worker = Delegate(t3, lead, checkout, target.Instance, target.Model);
        await s.Runtime.ObserveAll(default);
        var claim = (await Claim(s, item, grant, target: target.Name, branch: branch)).Claimed!.Id;
        ShowsClaim(t3, worker, item, grant, claim, target.Name, branch, codex);
        await Pass(s);
        return (item, grant, lead, worker, claim);
    }

    // The done-when, first case: a worker whose checkout is on a branch other than its lane's is followed (by the claim T3
    // shows it made), stops on a usage limit, is moved to the next target and continued in its own thread, and its lead is
    // told; two more passes move nothing else.
    [PostgresFact] public async Task A_worker_on_another_branch_is_followed_by_its_claim_moved_continued_and_its_lead_told()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var item = await Work(s, "tune the pond pump");
        var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
        await Appoint(s, Demo);
        await s.Dispatch.Tick(default);
        var lead = (await LeadThread(item))!;
        var target = await WorkerTarget(s, item);
        var worker = Delegate(t3, lead, "t3/demo-checkout", target.Instance, target.Model);
        await s.Runtime.ObserveAll(default);
        var claim = (await Claim(s, item, grant, target: target.Name, branch: "t3/demo-pump")).Claimed!.Id;

        // Before T3 shows the call: no thread is known for the claim, the worker is in no lane and not followed, and the
        // claim is looked for again later.
        await Pass(s);
        Assert.Equal((1, (string?)null, (string?)null), await ClaimRow(claim));
        Assert.DoesNotContain(worker, await LaneThreads(item));
        Assert.DoesNotContain(await FollowedOn(c.Id), f => f.Thread == worker);
        await Pass(s);
        Assert.Equal(1, (await ClaimRow(claim)).Tries);

        // T3 shows the worker's claim_work call with Rhythm's answer: the claim's thread is the worker's, it joins the lane
        // although its checkout is elsewhere, and it is followed as a worker.
        ShowsClaim(t3, worker, item, grant, claim, target.Name, "t3/demo-pump");
        await LookNow(claim);
        await Pass(s);
        Assert.Equal((2, worker, "claimed"), await ClaimRow(claim));
        Assert.Contains(worker, await LaneThreads(item));
        Assert.Contains(await FollowedOn(c.Id), f => f.Thread == worker && f.Role == "worker");
        Assert.Equal("t3/demo-checkout", (await s.Runtime.Agents.Thread(c.Id, worker, default))!.Branch);
        // Found: no claim is looked for again, so two more passes read nothing for claims.
        var reads = t3.ReadArgs.Count;
        await Pass(s);
        await Pass(s);
        Assert.Equal(0, ClaimReads(t3, reads));

        // It stops on a usage limit: the same stop record, move and continuation as a worker on its lane's branch, and its
        // lead told. The continuation names no branch: the worker carries on in its own checkout.
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(3));
        await s.Runtime.ObserveAll(default);
        var stopped = await s.Dispatch.Tick(default);
        Assert.True(stopped.Resumed == 1, string.Join(" | ", stopped.Notes ?? []));
        Assert.Equal(("acct-b", "model-two"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));
        var said = t3.Threads[worker].Items[^1].Text;
        Assert.StartsWith("Rhythm: your last turn stopped on a usage limit on alpha. This thread now runs on beta.", said);
        Assert.Contains("in the same checkout", said);
        Assert.DoesNotContain("t3/demo-pump", said);
        Assert.DoesNotContain("tune the pond pump", said);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='limited' AND ticket=@i AND to_role='lead'", ("i", item)));
        Assert.Equal(1L, await Count("SELECT count(*) FROM model_limits WHERE until>now()"));

        // Two more passes: nothing else is sent, moved or told.
        var sent = t3.Threads[worker].Items.Count;
        var notices = await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice'");
        await Pass(s);
        await Pass(s);
        Assert.Equal(sent, t3.Threads[worker].Items.Count);
        Assert.Equal(notices, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice'"));
        var moves = await MovesOf(worker);
        Assert.Equal(ModelMove.Done, Assert.Single(moves, m => m.Why == "limit").State);
        Assert.Equal(("acct-b", "model-two"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));
        _ = lead;
    }

    // More threads than the cap (the review's case): the lead and nine workers of the project are updated since the claim, and
    // the one that made it ten minutes ago was updated longest ago, so it ranks past the eight a look reads. That look covers
    // nothing: the claim keeps its range and is looked for again in a minute, and the next look reads the threads left out
    // first, back to the claim, and finds it.
    [PostgresFact] public async Task A_claim_holder_past_the_thread_cap_is_found_at_a_later_look()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, item, grant, _, crew, target) = await Crew(s, t3, "sort the seed packets", 9);
        var holder = crew[^1];
        var claim = (await Claim(s, item, grant, target: target.Name, branch: "t3/demo-seeds")).Claimed!.Id;
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work_claims SET claimed_at=now()-interval '10 minutes' WHERE claim_id=@c", ("c", claim));
        ShowsClaim(t3, holder, item, grant, claim, target.Name, "t3/demo-seeds");
        t3.Threads[holder].ToolActivity[^1]["updatedAt"] = DateTimeOffset.UtcNow.AddMinutes(-10).ToString("O");
        t3.Threads[holder].Updated = DateTimeOffset.UtcNow.AddMinutes(-9);

        var reads = t3.ReadArgs.Count;
        await Pass(s);
        var first = ScannedFor(t3, reads);
        Assert.Equal(Dispatcher.ClaimCandidates, first.Count);
        Assert.DoesNotContain(holder, first);
        var looked = await Looked(claim);
        Assert.Equal((1, (string?)null, (DateTimeOffset?)null, 1.0), (looked.Tries, looked.Thread, looked.TriedAt, Math.Round(looked.Wait)));
        Assert.DoesNotContain(holder, await LaneThreads(item));

        await LookNow(claim);
        reads = t3.ReadArgs.Count;
        await Pass(s);
        Assert.Contains(holder, ScannedFor(t3, reads));
        Assert.Equal((2, holder, "claimed"), await ClaimRow(claim));
        Assert.Contains(holder, await LaneThreads(item));
        // Two more passes: nothing is read for the claim again.
        reads = t3.ReadArgs.Count;
        await Pass(s);
        await Pass(s);
        Assert.Equal(0, ClaimReads(t3, reads));
    }

    // Looks that cannot cover a claim (more threads than the cap, and each thread's calls cost seven reads, so the budget runs
    // out) read thirty times each and no more, keep the claim's range (no tried_at), still wait 1, 2, 4, 8, then 15 minutes,
    // and read every thread in turns; a pass between looks reads nothing for it.
    [PostgresFact] public async Task Looks_that_cannot_cover_a_claim_keep_its_range_read_every_thread_in_turns_and_wait_longer()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, item, grant, _, crew, target) = await Crew(s, t3, "label the jam jars", 10);
        foreach (var w in crew)
        {
            Tries(t3, w, item, T3Runtime.ClaimItemReads);
            t3.Threads[w].Updated = DateTimeOffset.UtcNow;
        }
        var claim = (await Claim(s, item, grant, target: target.Name, branch: "t3/demo-jars")).Claimed!.Id;
        var scanned = new HashSet<string>();
        foreach (var (look, wait) in new[] { (1, 1.0), (2, 2.0), (3, 4.0), (4, 8.0), (5, 15.0), (6, 15.0) })
        {
            if (look > 1) await LookNow(claim);
            var reads = t3.ReadArgs.Count;
            await Pass(s);
            Assert.Equal(Dispatcher.ClaimReadsPerPass, ClaimReads(t3, reads));
            scanned.UnionWith(ScannedFor(t3, reads));
            var looked = await Looked(claim);
            Assert.Equal((look, (string?)null, (DateTimeOffset?)null, wait), (looked.Tries, looked.Thread, looked.TriedAt, Math.Round(looked.Wait)));
            if (look == 3) Assert.Superset(crew.ToHashSet(), scanned);
            reads = t3.ReadArgs.Count;
            await Pass(s);
            await Pass(s);
            Assert.Equal(0, ClaimReads(t3, reads));
            Assert.Equal(look, (await Looked(claim)).Tries);
        }
    }

    // A claim that no thread shows yet, where every look covers it: looked for again after 1, 2, 4 and 8 minutes, then every
    // 15; each look moves where the next one reads from, and a pass before the next look reads nothing for it.
    [PostgresFact] public async Task An_unfound_claim_is_looked_for_after_1_2_4_8_then_every_15_minutes()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, item, grant, _, _, target) = await Crew(s, t3, "oil the gate", 1);
        var claim = (await Claim(s, item, grant, target: target.Name, branch: "t3/demo-gate")).Claimed!.Id;
        DateTimeOffset? last = null;
        foreach (var (look, wait) in new[] { (1, 1.0), (2, 2.0), (3, 4.0), (4, 8.0), (5, 15.0), (6, 15.0) })
        {
            if (look > 1) await LookNow(claim);
            await Pass(s);
            var looked = await Looked(claim);
            Assert.Equal((look, (string?)null, wait), (looked.Tries, looked.Thread, Math.Round(looked.Wait)));
            Assert.True(looked.TriedAt is { } at && (last is null || at > last), $"look {look}: {looked.TriedAt:O} after {last:O}");
            last = looked.TriedAt;
            var reads = t3.ReadArgs.Count;
            await Pass(s);
            await Pass(s);
            Assert.Equal(0, ClaimReads(t3, reads));
            Assert.Equal(look, (await Looked(claim)).Tries);
        }
    }

    // Only the thread that made the call is kept for its claim: not another worker whose thread shows the maker's call as an
    // inherited copy, not the lead whose thread shows the maker's item with the maker as its source, and not the lead's own
    // claim_work still running though its text carries the answer. Then the maker shows its own call: it alone is kept.
    [PostgresFact] public async Task Only_the_thread_that_made_a_claim_is_kept_for_it()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, item, grant, lead, crew, target) = await Crew(s, t3, "sharpen the shears", 2);
        var (maker, other) = (crew[0], crew[1]);
        var claim = (await Claim(s, item, grant, target: target.Name, branch: "t3/demo-shears")).Claimed!.Id;
        ShowsClaim(t3, maker, item, grant, claim, target.Name, "t3/demo-shears");
        var call = t3.Threads[maker].ToolActivity[^1];
        t3.Threads[maker].ToolActivity.Clear();
        var inherited = (JsonObject)call.DeepClone();
        inherited["visibility"] = "inherited";
        t3.Threads[other].ToolActivity.Add(inherited);
        t3.Threads[lead].ToolActivity.Add((JsonObject)call.DeepClone());
        var label = Label(grant, target: target.Name);
        t3.Threads[lead].ToolActivity.Add(FakeT3.RhythmCall(t3, lead, "claim_work", new JsonObject { ["id"] = item.ToString("D"), ["label"] = label },
            FakeT3.ClaimAnswer(item, claim, label, 3), status: "running"));
        foreach (var t in new[] { lead, other }) t3.Threads[t].Updated = DateTimeOffset.UtcNow;
        var reads = t3.ReadArgs.Count;
        await Pass(s);
        Assert.Superset(new HashSet<string> { lead, other }, ScannedFor(t3, reads));
        Assert.Equal((1, (string?)null, (string?)null), await ClaimRow(claim));
        Assert.Empty(await LaneThreads(item));

        t3.Threads[maker].ToolActivity.Add(call);
        t3.Threads[maker].Updated = DateTimeOffset.UtcNow;
        await LookNow(claim);
        await Pass(s);
        Assert.Equal((2, maker, "claimed"), await ClaimRow(claim));
        Assert.Equal([maker], await LaneThreads(item));
        await Pass(s);
        await Pass(s);
        Assert.Equal([maker], await LaneThreads(item));
        Assert.Equal(maker, (await ClaimRow(claim)).Thread);
    }

    // A claim made after the worker stopped is not held for it (the review's case): the worker's claim ended (its closing
    // report, say), then it stopped on a usage limit and its move waits. Its lead claims the ticket to check it and its run
    // ends without an outcome. Its claim's thread is not found yet, and the stopped worker cannot be holding a claim made
    // after it stopped, so the lead is nudged.
    [PostgresFact] public async Task A_claim_made_after_a_worker_stopped_is_not_held_for_it()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, grant, lead, worker, _) = await Claimed(s, t3, board, "repot the basil", "t3/demo-basil", "t3/demo-basil");
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work_claims SET claimed_at=now()-interval '3 hours',renewed_at=now()-interval '3 hours',expires_at=now()-interval '1 minute' WHERE memory_id=@i", ("i", item));
        t3.Threads[worker].BackgroundTasks = 1;
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(3));
        await Pass(s);
        Assert.Equal(ModelMove.Waiting, Assert.Single(await MovesOf(worker), m => m.Why == "limit").State);
        Assert.Contains(worker, await LaneThreads(item));

        // As the advice says once the worker's claim has ended: clear the assignee, then claim under the lead's own label.
        var target = await WorkerTarget(s, item);
        await new MemoryStore(fixture.Source).UpdateWork(s.House, item, null, null, null, false, null, await Rev(item), MemoryLogins.Mcp, default, noAssignee: true);
        var checking = (await Claim(s, item, grant, worker: "demo-lead", target: target.Name, branch: "t3/demo-basil")).Claimed!.Id;
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_claim_threads WHERE claim_id=@c", ("c", checking)));
        await Quiet(s, t3, lead);
        await s.Store.CheckAcceptedWork(c.Id, default, s.Runtime.Asking());
        await s.Store.CheckAcceptedWork(c.Id, default, s.Runtime.Asking());
        await s.Store.CheckAcceptedWork(c.Id, default, s.Runtime.Asking());
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE ticket=@i AND event='missing_outcome'", ("i", item)));
    }

    // The lead's run ended a while ago, with the ticket still open and no outcome, and nothing woke it lately.
    async Task Quiet(Stack s, FakeT3 t3, string lead)
    {
        Finish(t3, lead);
        t3.Threads[lead].Updated = DateTimeOffset.UtcNow.AddMinutes(-5);
        await s.Runtime.ObserveAll(default);
        await MemoryRows.Run(fixture.Source, "UPDATE agent_threads SET updated_at=now()-interval '5 minutes' WHERE thread_id=@t", ("t", lead));
        await MemoryRows.Run(fixture.Source, "UPDATE agent_actions SET created_at=now()-interval '20 minutes' WHERE target=@t", ("t", lead));
    }

    // Two more passes after a change: the lane's threads, who is followed and as what, the notices, the moves and every
    // thread's messages stay as they are.
    async Task Steady(Stack s, FakeT3 t3, Guid connection, Guid item)
    {
        async Task<string> Now() => string.Join(" ", (await LaneThreads(item)).Order(StringComparer.Ordinal)) + " # "
            + string.Join(" ", (await FollowedOn(connection)).Select(f => $"{f.Thread}:{f.Role}").Order(StringComparer.Ordinal)) + " # "
            + await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice'") + " # " + await Count("SELECT count(*) FROM model_moves") + " # "
            + string.Join(" ", t3.Threads.Values.Select(t => t.Items.Count));
        var before = await Now();
        await Pass(s);
        await Pass(s);
        Assert.Equal(before, await Now());
    }

    // The lane lists who works it now: the lead's own thread, seen on the lane's branch once, leaves
    // the lane when its checkout moves on and is still followed as the lead; a worker whose checkout leaves for a while
    // stays while its live claim is known; once its claim ends with its checkout elsewhere, it leaves too. A Codex worker's
    // call proves its claim the same way.
    [PostgresFact] public async Task A_lane_lists_the_threads_that_work_it_now()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var item = await Work(s, "edge the lawn");
        var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
        await Appoint(s, Demo);
        await s.Dispatch.Tick(default);
        var lead = (await LeadThread(item))!;
        var target = await WorkerTarget(s, item);
        const string branch = "t3/demo-lawn";
        t3.Threads[lead].Branch = branch;
        t3.Threads[lead].Updated = DateTimeOffset.UtcNow;
        var worker = Delegate(t3, lead, branch, target.Instance, target.Model);
        await s.Runtime.ObserveAll(default);
        var claim = (await Claim(s, item, grant, target: target.Name, branch: branch)).Claimed!.Id;
        ShowsClaim(t3, worker, item, grant, claim, target.Name, branch, codex: true);
        await Pass(s);
        Assert.Equal((worker, "claimed"), ((await ClaimRow(claim)).Thread, (await ClaimRow(claim)).How));
        Assert.Equal(new[] { lead, worker }.Order(StringComparer.Ordinal).ToArray(), (await LaneThreads(item)).Order(StringComparer.Ordinal).ToArray());
        Assert.Contains(await FollowedOn(c.Id), f => f.Thread == lead && f.Role == "lead");
        await Steady(s, t3, c.Id, item);
        // A lead that is held is followed as no worker, though its thread is in the lane.
        await MemoryRows.Run(fixture.Source, "UPDATE dispatch_leads SET state='held' WHERE thread=@t", ("t", lead));
        Assert.DoesNotContain(await FollowedOn(c.Id), f => f.Thread == lead);
        await MemoryRows.Run(fixture.Source, "UPDATE dispatch_leads SET state='running' WHERE thread=@t", ("t", lead));

        // The lead's checkout moves to another branch: it leaves the lane, and is followed as the lead still.
        t3.Threads[lead].Branch = "main";
        t3.Threads[lead].Updated = DateTimeOffset.UtcNow;
        await Pass(s);
        Assert.Equal([worker], await LaneThreads(item));
        Assert.Contains(await FollowedOn(c.Id), f => f.Thread == lead && f.Role == "lead");
        await Steady(s, t3, c.Id, item);

        // The worker's checkout leaves for a while: its live claim keeps it in the lane, followed.
        t3.Threads[worker].Branch = "t3/demo-elsewhere";
        t3.Threads[worker].Updated = DateTimeOffset.UtcNow;
        await Pass(s);
        Assert.Equal([worker], await LaneThreads(item));
        Assert.Contains(await FollowedOn(c.Id), f => f.Thread == worker && f.Role == "worker");
        await Steady(s, t3, c.Id, item);

        // Its closing report ends the claim with its checkout still elsewhere: nobody works the lane now.
        await WorkReports.Close(fixture.Source, s.House, item, branch: branch);
        await Pass(s);
        Assert.Empty(await LaneThreads(item));
        Assert.DoesNotContain(await FollowedOn(c.Id), f => f.Thread == worker);
        await Steady(s, t3, c.Id, item);
    }

    // The done-when, second case: a move that waits only on a background task tells the lead at once which task (as T3 names
    // it), once; Rhythm never stops it. A worker whose claim runs out meanwhile stays in its lane, followed; once the task
    // is stopped the move goes ahead.
    [PostgresFact] public async Task A_move_held_by_a_background_task_tells_the_lead_which_task_once_and_at_once()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        await Work(s, "prepare the project", state: "backlog");
        // The lead can receive a notice while the worker's ordinary account is out of usage.
        Assert.Equal(0, (await Command("""{"source":"account:acct-b","mode":"fixed","model":"model-two"}""",
            "routing", Demo, "lead", "set")).Code);
        var (item, _, lead, worker, _) = await Claimed(s, t3, board, "test the pond app on a phone", "t3/demo-phone", "t3/demo-pond");
        Assert.Contains(worker, await LaneThreads(item));
        var w = t3.Threads[worker];
        w.BackgroundTasks = 1; w.BackgroundKind = "command"; w.BackgroundDescription = "DEMO phone emulator";
        var leadMessages = t3.Threads[lead].Items.Count;
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(3));
        await Pass(s);

        var move = Assert.Single(await MovesOf(worker), m => m.Why == "limit");
        Assert.Equal((ModelMove.Waiting, "It waits on background tasks that a move would cut off: DEMO phone emulator (command task-0)."), (move.State, move.Reason));
        Assert.Equal("acct-a", w.Provider);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='limited' AND ticket=@i AND key LIKE 'blocked:%'", ("i", item)));
        var blocking = JsonNode.Parse((string)(await MemoryRows.Scalar(fixture.Source, "SELECT detail::text FROM dispatch_log WHERE key LIKE 'blocked:%'"))!)!;
        var task = Assert.Single(blocking["blocking"]!.AsArray())!;
        Assert.Equal(("task-0", "command", "DEMO phone emulator", (string?)null, worker),
            ((string?)task["taskId"], (string?)task["kind"], (string?)task["description"], (string?)task["command"], (string?)blocking["thread"]));
        // Told at once, though the lead's last wake was minutes ago (its arrival).
        Assert.True(t3.Threads[lead].Items.Count == leadMessages + 1, string.Join(" | ", t3.Threads[lead].Items.Select(i => i.Text)));
        var told = t3.Threads[lead].Items[^1].Text;
        Assert.Contains($"limited on ticket {item:D}", told);
        Assert.Contains("\"DEMO phone emulator\" (command task-0)", told);
        Assert.Contains("Rhythm never stops one itself", told);
        Assert.DoesNotContain("test the pond app", told);
        Assert.Equal("", (string?)await MemoryRows.Scalar(fixture.Source,
            "SELECT coalesce(string_agg(event||':'||coalesce(key,''),', '),'') FROM dispatch_log WHERE kind='notice' AND told_at IS NULL AND to_role='lead' AND ticket=@i", ("i", item)));

        // Two more passes that look at the move again: still waiting, nothing told again.
        for (var i = 0; i < 2; i++) { await Due(move.Id); await Pass(s); }
        Assert.Equal(ModelMove.Waiting, (await MovesOf(worker)).Single(m => m.Id == move.Id).State);
        Assert.Equal(leadMessages + 1, t3.Threads[lead].Items.Count);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND key LIKE 'blocked:%'"));
        Assert.Equal(1, w.BackgroundTasks);

        // Its claim runs out while it waits: the worker stays in its lane and followed, because its move is open.
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work_claims SET claimed_at=now()-interval '3 hours',renewed_at=now()-interval '3 hours',expires_at=now()-interval '1 minute' WHERE memory_id=@i", ("i", item));
        await Due(move.Id);
        await Pass(s);
        Assert.Contains(worker, await LaneThreads(item));
        Assert.Contains(await FollowedOn(c.Id), f => f.Thread == worker && f.Role == "worker");

        // The lead stops the task: the move goes ahead at the next look.
        w.BackgroundTasks = 0;
        await Due(move.Id);
        await Pass(s);
        Assert.Equal(("acct-b", "model-two"), (w.Provider, w.Model));
        Assert.StartsWith("Rhythm: your last turn stopped on a usage limit on alpha.", w.Items[^1].Text);
        Assert.Contains("claim again if it ended", w.Items[^1].Text);
        var sent = w.Items.Count;
        await Pass(s);
        await Pass(s);
        Assert.Equal(sent, w.Items.Count);
        Assert.Equal(ModelMove.Done, (await MovesOf(worker)).Single(m => m.Id == move.Id).State);
        // Its move done, its claim gone and its checkout elsewhere: it no longer works the lane.
        Assert.DoesNotContain(worker, await LaneThreads(item));
    }

    // The done-when, third case: T3 wakes the stopped worker on the account that is out (its background task ended) and
    // that run stops on the same limit. The move is kept, follows that run and goes on; it is never read as continued.
    [PostgresFact] public async Task A_newer_run_that_stops_on_the_limit_too_keeps_the_move()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, _, _, worker) = await Working(s, t3, board, "trim the hedge");
        var w = t3.Threads[worker];
        w.BackgroundTasks = 1;
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(3));
        await Pass(s);
        var move = Assert.Single(await MovesOf(worker), m => m.Why == "limit");
        var first = move.SourceRun;
        Assert.Equal(ModelMove.Waiting, move.State);

        // The task ends and T3 wakes the worker on the same account: while that run runs on the model that is out, the move
        // waits to see how it ends.
        w.BackgroundTasks = 0;
        var newer = $"run-{worker}-woken";
        w.Runs.Add((newer, "running", null)); w.Status = "running"; w.Updated = DateTimeOffset.UtcNow;
        t3.RunTargets[newer] = ("acct-a", "model-one");
        t3.RunAsked[newer] = DateTimeOffset.UtcNow;
        await Due(move.Id);
        await Pass(s);
        var waiting = (await MovesOf(worker)).Single(m => m.Id == move.Id);
        Assert.Equal((ModelMove.Waiting, first, "A newer run started on the model that is out of usage: Rhythm waits to see how it ends."),
            (waiting.State, waiting.SourceRun, waiting.Reason));
        Assert.Equal("acct-a", w.Provider);

        // It stops on the same limit: the move follows it and goes on, moved to beta and continued.
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(3));
        await Due(move.Id);
        await Pass(s);
        var kept = (await MovesOf(worker)).Single(m => m.Id == move.Id);
        Assert.Equal((ModelMove.Sent, newer, "beta"), (kept.State, kept.SourceRun, kept.ToTarget));
        Assert.Equal(("acct-b", "model-two"), (w.Provider, w.Model));
        Assert.DoesNotContain(await MovesOf(worker), m => m.Reason?.Contains("continued already", StringComparison.Ordinal) == true);
        Assert.Single(await MovesOf(worker), m => m.Why == "limit");
        // Two more passes: the continuation's run settles the move; no second stop for the newer run, no second notice.
        var sent = w.Items.Count;
        await Pass(s);
        await Pass(s);
        Assert.Equal(sent, w.Items.Count);
        Assert.Equal(ModelMove.Done, (await MovesOf(worker)).Single(m => m.Id == move.Id).State);
        Assert.Single(await MovesOf(worker), m => m.Why == "limit");
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='limited' AND key NOT LIKE 'blocked:%' AND ticket=@i", ("i", item)));
        _ = c;
    }

    // A newer run that ended well, or failed for another reason, still ends the move; two more passes change nothing.
    [PostgresFact] public async Task A_newer_run_that_ended_well_ends_the_move() =>
        await NewerRunEnds("completed", "A newer run followed in the thread: it was continued already.");

    [PostgresFact] public async Task A_newer_run_that_failed_for_another_reason_ends_the_move() =>
        await NewerRunEnds("failed", "A newer run followed in the thread and failed for another reason.");

    // A newer run a person stopped was not continued: the move ends, saying so.
    [PostgresFact] public async Task A_newer_run_that_was_stopped_ends_the_move() =>
        await NewerRunEnds("interrupted", "A newer run followed in the thread and was stopped before it ended.");

    async Task NewerRunEnds(string ends, string why)
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (_, _, _, worker) = await Working(s, t3, board, "rake the leaves");
        var w = t3.Threads[worker];
        w.BackgroundTasks = 1;
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(3));
        await Pass(s);
        var move = Assert.Single(await MovesOf(worker), m => m.Why == "limit");
        w.BackgroundTasks = 0;
        var newer = $"run-{worker}-later";
        w.Runs.Add((newer, ends, "model-one")); w.Status = ends; w.Updated = DateTimeOffset.UtcNow;
        if (ends == "failed") w.Errors.Add((newer, "Provider error", "DEMO the tool server timed out."));
        t3.RunTargets[newer] = ("acct-a", "model-one");
        await Due(move.Id);
        await Pass(s);
        var ended = (await MovesOf(worker)).Single(m => m.Id == move.Id);
        Assert.Equal((ModelMove.Superseded, why), (ended.State, ended.Reason));
        var sent = w.Items.Count;
        await Pass(s);
        await Pass(s);
        // No message: an idle thread on the target that is out moves off it before its next turn (a limit learned), as any.
        Assert.Equal(sent, w.Items.Count);
        // Nothing in flight; a newer run that failed otherwise is read once more as a stop that was no usage limit (ignored).
        var after = await MovesOf(worker);
        Assert.DoesNotContain(after, m => m.Open);
        Assert.Equal(ends == "failed" ? 1 : 0, after.Count(m => m.Why == "limit" && m.State == ModelMove.Ignored && m.SourceRun == newer));
    }

    // The done-when, fourth case: while the only possible reporter is a stopped worker whose claim is live and who waits for
    // a move, its lead is not nudged (missing_outcome) and, with the lead's thread archived so the gap would go to the
    // orchestrator, nothing is escalated (lead_escalation); once that claim has ended each is made once, and the advice names
    // a take-over only for then. Its thread settled is no reason to escalate: the lead holds the ticket and a message still
    // reaches a settled thread (worker continuation; this case used a settled thread as the unreachable one before).
    [PostgresFact] public async Task No_nudge_or_escalation_while_a_stopped_workers_claim_holds()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, _, lead, worker, _) = await Claimed(s, t3, board, "paint the shed", "t3/demo-shed", "t3/demo-shed");
        t3.Threads[worker].BackgroundTasks = 1;
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(3));
        await Pass(s);
        Assert.Equal(ModelMove.Waiting, Assert.Single(await MovesOf(worker), m => m.Why == "limit").State);
        Assert.False(string.IsNullOrEmpty((string?)await MemoryRows.Scalar(fixture.Source, "SELECT orchestrator FROM dispatch_settings WHERE connection_id=@c", ("c", c.Id))));
        async Task<(long Nudged, long Escalated)> Gaps()
        {
            for (var i = 0; i < 3; i++) await s.Store.CheckAcceptedWork(c.Id, default, s.Runtime.Asking());
            return (await Count("SELECT count(*) FROM dispatch_log WHERE ticket=@i AND event='missing_outcome'", ("i", item)),
                await Count("SELECT count(*) FROM dispatch_log WHERE ticket=@i AND event='lead_escalation'", ("i", item)));
        }
        await Quiet(s, t3, lead);
        Assert.Equal((0L, 0L), await Gaps());
        // The lead's thread is archived: the lead can't be nudged, so the gap would go to the orchestrator. Held too.
        t3.Threads[lead].Archived = true;
        await Quiet(s, t3, lead);
        Assert.Equal((0L, 0L), await Gaps());
        // The same with the claim's thread not found (a worker of its lane that stopped after the claim waits instead).
        await MemoryRows.Run(fixture.Source, "DELETE FROM dispatch_claim_threads");
        Assert.Equal((0L, 0L), await Gaps());

        // The worker's claim ends while it still waits, the lead's thread back: now the lead may take the ticket over, and is
        // nudged once.
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work_claims SET claimed_at=now()-interval '3 hours',renewed_at=now()-interval '3 hours',expires_at=now()-interval '1 minute' WHERE memory_id=@i", ("i", item));
        t3.Threads[lead].Archived = false;
        await Quiet(s, t3, lead);
        Assert.Equal((1L, 0L), await Gaps());
        // Its thread settled, as T3 may settle it when a run ends: it holds the ticket and is reached as before, so the nudge
        // waits for its next run, as any lead's does, and nothing is escalated.
        t3.Threads[lead].Settled = true;
        await Quiet(s, t3, lead);
        Assert.Equal((1L, 0L), await Gaps());
        Assert.Equal((1L, 0L), await Gaps());
        // Its thread archived again: the gap goes to the orchestrator, once.
        t3.Threads[lead].Settled = false;
        t3.Threads[lead].Archived = true;
        await Quiet(s, t3, lead);
        Assert.Equal((1L, 1L), await Gaps());
        Assert.Equal((1L, 1L), await Gaps());
        Assert.Equal("orchestrator", (string?)await MemoryRows.Scalar(fixture.Source, "SELECT to_role FROM dispatch_log WHERE ticket=@i AND event='lead_escalation'", ("i", item)));
        var advice = Dispatcher.LeadLine("missing_outcome");
        Assert.Contains("While its worker's claim is live only that worker can report it", advice);
        Assert.Contains("Once that claim has ended, if your claim on it is refused as another worker's, clear its assignee", advice);
    }

    // A worker reworking its ticket in Review: its closing report sent, the lead asked for rework and the worker
    // claimed the ticket again (it stays in Review), on its lane's branch; T3 shows that claim_work call.
    async Task<(Guid Item, Guid Grant, string Lead, string Worker, Guid Claim, string Branch)> Reworking(Stack s, FakeT3 t3, Guid board, string words, string branch)
    {
        var (item, grant, lead, worker, first) = await Claimed(s, t3, board, words, branch, branch);
        var target = await WorkerTarget(s, item);
        await WorkReports.Close(fixture.Source, s.House, item, branch: branch);
        Assert.Equal("review", await State(item));
        await Pass(s);
        var again = (await Claim(s, item, grant, target: target.Name, branch: branch)).Claimed!.Id;
        Assert.NotEqual(first, again);
        Assert.Equal("review", await State(item));
        ShowsClaim(t3, worker, item, grant, again, target.Name, branch);
        await Pass(s);
        Assert.Equal(worker, (await ClaimRow(again)).Thread);
        return (item, grant, lead, worker, again, branch);
    }

    // The case that stranded a worker: one reworking its ticket in Review under its own claim
    // stops on the first target's limit an hour before it resets. It is moved to the next target and continued there once
    // (one run started) and its lead is told; when the first target's usage is back it moves back between turns with no
    // message; two more passes start nothing else. Before, the Review ticket read as no open work: the stop's move ended
    // unsent, and the thread was moved off and back between turns with no run in between, never continued.
    [PostgresFact] public async Task A_worker_reworking_its_ticket_in_review_is_continued_once_when_it_stops_on_a_limit()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, _, _, worker, _, branch) = await Reworking(s, t3, board, "re-hang the shed door", "t3/demo-door");
        Assert.Contains(await FollowedOn(c.Id), f => f.Thread == worker && f.Role == "worker");
        var w = t3.Threads[worker];
        var runs = w.Runs.Count;

        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddMinutes(55));
        await s.Runtime.ObserveAll(default);
        var stopped = await s.Dispatch.Tick(default);
        Assert.True(stopped.Resumed == 1, string.Join(" | ", stopped.Notes ?? []) + " :: " + string.Join("; ", (await MovesOf(worker)).Select(m => $"{m.Why}/{m.State}/{m.Reason}")));
        Assert.Equal(("acct-b", "model-two"), (w.Provider, w.Model));
        Assert.Equal(runs + 1, w.Runs.Count);
        var said = w.Items[^1].Text;
        Assert.StartsWith("Rhythm: your last turn stopped on a usage limit on alpha. This thread now runs on beta.", said);
        Assert.Contains($"on branch {branch}", said);
        Assert.DoesNotContain("re-hang the shed door", said);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='limited' AND ticket=@i AND to_role='lead'", ("i", item)));

        // Its continued turn ends, then the first target's usage is back: it moves back between turns, with no message.
        Finish(t3, worker);
        await Pass(s);
        var sent = w.Items.Count;
        await new ModelStore(fixture.Source).ClearLimit(c.Id, "acct-a", ["model-one", "*"], s.App, default);
        await Pass(s);
        Assert.Equal(("acct-a", "model-one"), (w.Provider, w.Model));
        Assert.Contains(await MovesOf(worker), m => m.Why == "back" && m.State == ModelMove.Done && m.ToTarget == "alpha");
        Assert.Equal((sent, runs + 1), (w.Items.Count, w.Runs.Count));

        // Two more passes start nothing else: one continuation and its one run, the lead told once, nothing in flight.
        var notices = await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice'");
        await Pass(s);
        await Pass(s);
        Assert.Equal((sent, runs + 1), (w.Items.Count, w.Runs.Count));
        Assert.Single(w.Items, i => i.Text.StartsWith("Rhythm:", StringComparison.Ordinal));
        Assert.Equal(notices, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice'"));
        var moves = await MovesOf(worker);
        Assert.Equal(ModelMove.Done, Assert.Single(moves, m => m.Why == "limit").State);
        Assert.DoesNotContain(moves, m => m.Open);
        Assert.Equal(("acct-a", "model-one"), (w.Provider, w.Model));
    }

    // Not every ticket in Review is rework: after its closing report a worker holds no claim on it, and once its lead
    // claims it to verify the claim is the lead's. A worker that stops on a usage limit then is not continued (its work is
    // handed over), so it is never asked to claim the ticket again: its move ends, and three passes send it nothing.
    [PostgresFact] public async Task A_worker_whose_ticket_is_in_review_without_its_own_claim_is_not_continued()
    {
        foreach (var verifying in new[] { false, true })
        {
            await Clean();
            var t3 = new FakeT3();
            var s = await Start(t3);
            var (_, board) = await Pooled(s, t3);
            var branch = "t3/demo-hinge";
            var (item, grant, lead, worker, _) = await Claimed(s, t3, board, "oil the gate hinges", branch, branch);
            await WorkReports.Close(fixture.Source, s.House, item, branch: branch);
            if (verifying)
            {
                // The lead claims it to verify, and T3 shows that call in the lead's own thread.
                var verify = (await Claim(s, item, grant, worker: "demo-lead", target: "beta", branch: branch)).Claimed!.Id;
                ShowsClaim(t3, lead, item, grant, verify, "beta", branch);
                await Pass(s);
                Assert.Equal(lead, (await ClaimRow(verify)).Thread);
            }
            await Pass(s);
            var w = t3.Threads[worker];
            var (sent, runs) = (w.Items.Count, w.Runs.Count);
            t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddMinutes(55));
            await Pass(s);
            await Pass(s);
            await Pass(s);
            Assert.Equal((sent, runs), (w.Items.Count, w.Runs.Count));
            var move = Assert.Single(await MovesOf(worker), m => m.Why == "limit");
            Assert.Equal((ModelMove.Superseded, "Its tickets are no longer approved, open and unblocked."), (move.State, move.Reason));
        }
    }
}
