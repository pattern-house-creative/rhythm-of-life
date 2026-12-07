using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// A lead's usage-limit continuation keeps to its project's Lead row (docs/dev/model-pool.md, Moves): the row as saved when
// the move is picked and when its message is sent, a save in between included. A lead whose row allows one account waits
// for it while the wider pool still holds another, and is continued there once usage is back; a role that allows more
// (a worker on the Default pool's Auto) falls back as before.
public sealed partial class DispatchTests
{
    const string OneAccountLead = """{"source":"account:acct-a","mode":"fixed","model":"model-one","effort":"high"}""";

    async Task<Guid> DemoProject() =>
        (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT id FROM memory_projects WHERE slug=@slug AND subject_id='household'", ("slug", Demo)))!;

    // The Lead row saved as a page or the operator saves it (ModelStore.SaveRouting's write and its new revision), from
    // inside a T3 call: synchronous, so it lands at that exact point of the engine's work.
    void SaveLeadRowNow(Guid connection, Guid project, string row)
    {
        using var cmd = fixture.Source.CreateCommand("""
            UPDATE dispatch_settings SET project_rules=project_rules||jsonb_build_object(@p::text,
                (coalesce(project_rules->(@p::text),'{}')-'lead')||jsonb_build_object('leadRoute',@v::jsonb)),
              model_pool=model_pool||jsonb_build_object('savedAt',to_char(clock_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.MS"Z"'))
            WHERE connection_id=@c
            """);
        cmd.Parameters.AddWithValue("p", project); cmd.Parameters.AddWithValue("v", row); cmd.Parameters.AddWithValue("c", connection);
        Assert.Equal(1, cmd.ExecuteNonQuery());
    }

    // What the moves of a thread say, for a failure's message.
    async Task<string> MovesSaid(string thread) =>
        string.Join("; ", (await MovesOf(thread)).Select(m => $"{m.Why}/{m.State}/{m.Attempts}/{m.ToTarget}/{m.Reason}"));

    [PostgresFact] public async Task A_lead_allowed_one_account_waits_for_it_while_a_worker_on_auto_falls_back()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (_, _, lead, worker) = await Working(s, t3, board, "rake the leaves");
        Assert.Equal(0, (await Command(OneAccountLead, "routing", Demo, "lead", "set")).Code);
        Assert.Equal(("acct-a", "model-one"), (t3.Threads[lead].Provider, t3.Threads[lead].Model));
        Assert.Equal(("acct-a", "model-one"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));

        // Both stop on acct-a's usage limit; the Default pool still holds acct-b.
        var reset = DateTimeOffset.UtcNow.AddHours(2);
        t3.UsageLimit(worker, "five_hour", reset);
        t3.UsageLimit(lead, "five_hour", reset);
        var leadSaid = t3.Threads[lead].Items.Count;
        await Pass(s);

        // The worker, on the Default pool's Auto, falls back to beta and is continued there.
        Assert.True(t3.Threads[worker].Provider == "acct-b", await MovesSaid(worker));
        Assert.Equal(ModelMove.Sent, (await MovesOf(worker)).Single(m => m.Why == "limit").State);
        // The lead waits for acct-a, its one account: nothing set, nothing sent, no attempt counted.
        var waiting = (await MovesOf(lead)).Single(m => m.Why == "limit");
        Assert.True(waiting.State == ModelMove.Waiting && waiting.Attempts == 0, await MovesSaid(lead));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(reset.ToUnixTimeSeconds()), waiting.Until);
        Assert.DoesNotContain(t3.Configured, x => x.Thread == lead);
        Assert.Equal(("acct-a", leadSaid), (t3.Threads[lead].Provider, t3.Threads[lead].Items.Count));
        var timeline = (await new AgentTeam(fixture.Source, s.Runtime).Feed(s.House, null, default))["timeline"]!.AsArray();
        Assert.Contains(timeline, e => (string?)e!["thread"] == lead
            && ((string)e["text"]!).StartsWith("Out of usage on every model it may use · waits until ", StringComparison.Ordinal));
        await Due(waiting.Id);
        await Pass(s);
        Assert.Equal(ModelMove.Waiting, (await MovesOf(lead)).Single(m => m.Id == waiting.Id).State);
        Assert.Equal(leadSaid, t3.Threads[lead].Items.Count);

        // Usage is back on acct-a: the lead is continued there, in its own thread, once.
        await MemoryRows.Run(fixture.Source, "UPDATE model_limits SET until=now()-interval '1 minute' WHERE instance='acct-a'");
        await Due(waiting.Id);
        await Pass(s);
        var continued = (await MovesOf(lead)).Single(m => m.Id == waiting.Id);
        Assert.True(continued.State == ModelMove.Sent && continued.ToTarget == "alpha", await MovesSaid(lead));
        Assert.Equal(("acct-a", "model-one"), (t3.Threads[lead].Provider, t3.Threads[lead].Model));
        Assert.Equal(leadSaid + 1, t3.Threads[lead].Items.Count);
        Assert.StartsWith("Rhythm: usage is back on alpha.", t3.Threads[lead].Items[^1].Text);
        Assert.All(t3.Configured.Where(x => x.Thread == lead), x => Assert.Equal("model-one", x.Model));
    }

    [PostgresFact] public async Task A_Lead_row_saved_between_the_pick_and_the_send_holds_the_continuation_to_the_saved_row()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (_, _, lead, _) = await Working(s, t3, board, "sweep the porch");
        var project = await DemoProject();
        var reset = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds());
        t3.UsageLimit(lead, "five_hour", reset);
        var said = t3.Threads[lead].Items.Count;
        var saves = 0;

        // 1. The Lead row (the Default pool's Auto, which would fall back to beta) is saved as acct-a's alone after the pass
        // read the pool, as the stop is read, before the pick: the pick takes the saved row. The lead waits for acct-a.
        await s.Runtime.ObserveAll(default);
        t3.BeforeTool = (name, args) =>
        {
            if (saves == 0 && name == "t3_thread_read" && (string?)args["threadId"] == lead && (string?)args["view"] == "activity" && (int?)args["limit"] == 24)
            { saves++; SaveLeadRowNow(c.Id, project, OneAccountLead); }
        };
        await s.Dispatch.Tick(default);
        Assert.Equal(1, saves);
        var move = (await MovesOf(lead)).Single(m => m.Why == "limit");
        Assert.True(move.State == ModelMove.Waiting && move.Attempts == 0 && move.Until == reset, await MovesSaid(lead));
        Assert.DoesNotContain(t3.Configured, x => x.Thread == lead);
        Assert.Equal(said, t3.Threads[lead].Items.Count);

        // 2. Set back to the Default pool's Auto, the next pick falls back to beta; the row is saved as acct-a's alone again
        // once beta is set and before the message goes. The send is refused, nothing is sent, and no attempt counts: the
        // move is picked again at the next pass.
        Assert.Equal(0, (await Command("""{"source":"default","mode":"auto"}""", "routing", Demo, "lead", "set")).Code);
        t3.BeforeTool = (name, args) =>
        {
            if (saves == 1 && name == "t3_thread_configure" && args["modelSelection"] is not null && (string?)args["threadId"] == lead)
            { saves++; SaveLeadRowNow(c.Id, project, OneAccountLead); }
        };
        await Due(move.Id);
        await Pass(s);
        Assert.Equal(2, saves);
        var held = (await MovesOf(lead)).Single(m => m.Id == move.Id);
        Assert.True(held.State == ModelMove.Waiting && held.Attempts == 0 && held.Until is null, await MovesSaid(lead));
        Assert.StartsWith("beta is no longer one its role may use now", held.Reason);
        Assert.Equal(said, t3.Threads[lead].Items.Count);
        Assert.Equal("acct-b", t3.Threads[lead].Provider);
        t3.BeforeTool = null;

        // 3. Picked again under the saved row: acct-a, its one account, is still out, so it waits until the reset (T3 does
        // not continue it itself: it is no longer on that instance). Still nothing sent on beta.
        await Pass(s);
        var waits = (await MovesOf(lead)).Single(m => m.Id == move.Id);
        Assert.True(waits.State == ModelMove.Waiting && waits.Attempts == 0 && waits.Until == reset, await MovesSaid(lead));
        Assert.Equal(reset, waits.NextAt, TimeSpan.FromSeconds(1));
        Assert.Equal(said, t3.Threads[lead].Items.Count);

        // 4. Usage is back on acct-a: the lead is set there and continued, its first message since it stopped.
        await MemoryRows.Run(fixture.Source, "UPDATE model_limits SET until=now()-interval '1 minute' WHERE instance='acct-a'");
        await Due(move.Id);
        await Pass(s);
        var continued = (await MovesOf(lead)).Single(m => m.Id == move.Id);
        Assert.True(continued.State == ModelMove.Sent && continued.ToTarget == "alpha" && continued.Attempts == 1, await MovesSaid(lead));
        Assert.Equal(("acct-a", "model-one"), (t3.Threads[lead].Provider, t3.Threads[lead].Model));
        Assert.Equal(said + 1, t3.Threads[lead].Items.Count);
        Assert.StartsWith("Rhythm: usage is back on alpha.", t3.Threads[lead].Items[^1].Text);
        Assert.Equal(("model-two", "model-one"), (t3.Configured.Where(x => x.Thread == lead).Select(x => x.Model).First(),
            t3.Configured.Where(x => x.Thread == lead).Select(x => x.Model).Last()));
    }
}
