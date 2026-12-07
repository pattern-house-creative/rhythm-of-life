using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

public sealed partial class DispatchTests
{
    [PostgresFact] public async Task Project_worker_pin_controls_the_brief_arrival_and_queue_and_is_local_to_the_project()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        await s.Runtime.Map(c.Id, FakeT3.OtherProject, Other, new HashSet<string> { Demo, Other }, s.App, default);
        var first = await Work(s, "replace the latch");
        var other = await Work(s, "fix a hinge", project: Other);
        Assert.Equal(0, (await Command("", "rules", Demo, "--worker", "model-require:spare@xhigh")).Code);
        await Receipt(s, board, $"dispatch/1 {Demo} +{first}");
        await Appoint(s, Demo);
        await s.Dispatch.Tick(default);
        const string target = """{"providerInstanceId":"acct-c","model":"model-one","options":[{"id":"effort","value":"xhigh"}]}""";
        Assert.Contains($"Workers for these tickets run on spare: target {target}", (string)t3.Launches[^1]["message"]!);
        var lead = (await LeadThread(first))!;
        Finish(t3, lead);
        var later = await Work(s, "fix the gate");
        var own = await Work(s, "oil the hinge", tags: ["model:beta"]);
        await Receipt(s, board, $"dispatch/1 {Demo} +{later}");
        await Receipt(s, board, $"dispatch/1 {Demo} +{own}");
        await Pass(s);
        await Pass(s);
        var arrivalLines = t3.Threads[lead].Items.SelectMany(i => i.Text.Split('\n')).ToArray();
        Assert.Contains(arrivalLines, line => line.Contains(later.ToString()) && line.Contains($"workers run on spare: target {target}"));
        Assert.DoesNotContain(arrivalLines, line => line.Contains(own.ToString()) && line.Contains("workers run on beta: target"));
        async Task<JsonObject> Queued(Guid ticket) => JsonNode.Parse((await Command("", "queue", Demo)).Text)!["workers"]!.AsArray()
            .Single(w => (string?)w!["ticket"] == ticket.ToString())!.AsObject();
        var conflict = await Queued(own);
        Assert.Null(conflict["target"]);
        Assert.Contains("conflicts", (string?)conflict["waits"]);
        Assert.Equal("acct-c", (string?)(await Queued(later))["target"]?["providerInstanceId"]);
        // After a remap, the rules can still live on the previous T3, which has a different pool.
        var previous = Guid.NewGuid();
        await MemoryRows.Run(fixture.Source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,account,credential_ref,managed_by,mode,health_state)
              VALUES(@old,'t3','runtime','household','DEMO previous T3','previous','connection:'||@old::text,'rhythm','operate','ok');
            INSERT INTO dispatch_settings(connection_id,project_rules,model_pool) SELECT @old,project_rules,model_pool FROM dispatch_settings WHERE connection_id=@c;
            UPDATE dispatch_settings SET project_rules='{}' WHERE connection_id=@c;
            """, ("old", previous), ("c", c.Id));
        var inherited = await Queued(later);
        Assert.Equal("project", (string?)inherited["pinFrom"]);
        Assert.Null(inherited["target"]);
        Assert.Contains("another T3", (string?)inherited["waits"]);
        var overridden = await Queued(own);
        Assert.Equal("ticket", (string?)overridden["pinFrom"]);
        Assert.Null(overridden["target"]);
        Assert.Contains("another T3", (string?)overridden["waits"]);
        await Receipt(s, board, $"dispatch/1 {Other} +{other}");
        await Appoint(s, Other);
        await s.Dispatch.Tick(default);
        Assert.Contains("""Workers for these tickets run on alpha: target {"providerInstanceId":"acct-a","model":"model-one","options":[{"id":"effort","value":"high"}]}""",
            (string)t3.Launches[^1]["message"]!);
        Assert.Equal(0, (await Command("", "rules", Demo, "--worker", "none", "--connection", previous.ToString())).Code);
        Assert.DoesNotContain("worker pin", (await Command("", "rules", Demo, "--connection", previous.ToString())).Text);
    }

    [PostgresFact] public async Task Required_worker_starts_on_the_reserve_and_waits_through_a_usage_stop()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await Work(s, "prepare the project");
        Assert.Equal(0, (await Command("", "rules", Demo, "--worker", "model-require:spare")).Code);
        var (_, _, _, worker) = await Working(s, t3, board, "fix the latch");
        Finish(t3, worker);
        await Pass(s);
        Assert.Empty(await MovesOf(worker));
        Assert.Equal("acct-c", t3.Threads[worker].Provider);
        t3.Threads[worker].Runs.Add(("run-required-worker", "running", null));
        var reset = DateTimeOffset.UtcNow.AddHours(3);
        t3.UsageLimit(worker, "five_hour", reset);
        var messages = t3.Threads[worker].Items.Count;
        await Pass(s);
        var move = Assert.Single(await MovesOf(worker), m => m.Why == "limit");
        Assert.Equal(ModelMove.Waiting, move.State);
        Assert.StartsWith("Waits for spare", move.Reason);
        Assert.NotNull(move.Until);
        Assert.Equal("acct-c", t3.Threads[worker].Provider);
        Assert.Equal(messages, t3.Threads[worker].Items.Count);
        Assert.DoesNotContain(t3.Configured, x => x.Thread == worker);
    }

    [PostgresFact] public async Task Required_worker_on_another_account_waits_or_is_aligned_before_its_wake()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (_, _, _, worker) = await Working(s, t3, board, "oil the hinge");
        Finish(t3, worker);
        Assert.Equal(0, (await Command("", "rules", Demo, "--worker", "model-require:spare")).Code);
        var models = s.Dispatch.Models;
        await models.Limit(c.Id, "acct-c", "model-one", null, DateTimeOffset.UtcNow.AddHours(2), "owner", 0, null, null, "owner", s.App, default);
        await Pass(s);
        var before = t3.Threads[worker].Items.Count;
        var request = Guid.NewGuid();
        Task<AgentAction> Wake() => s.Runtime.SteerFor(s.App, c, worker, "DEMO continue", request, default);
        var held = await Assert.ThrowsAsync<ConnectorRefused>(Wake);
        Assert.Contains("waits for its required target spare", held.Message);
        Assert.Equal(before, t3.Threads[worker].Items.Count);
        await models.ClearLimit(c.Id, "acct-c", ["model-one"], s.App, default);
        await Pass(s);
        Assert.Equal("acct-c", t3.Threads[worker].Provider);
        // A hand switch after the dispatch observation is still checked immediately before a wake.
        t3.Threads[worker].Provider = "acct-a";
        await Assert.ThrowsAsync<ConnectorRefused>(Wake);
        Assert.Equal(before, t3.Threads[worker].Items.Count);
        await Pass(s);
        Assert.Equal("acct-c", t3.Threads[worker].Provider);
        var sent = await Wake();
        Assert.NotNull(sent.SentAt);
        Assert.Equal("DEMO continue", t3.Threads[worker].Items[^1].Text);
    }

    [PostgresFact] public async Task First_manual_worker_switch_is_outside_and_stays_while_idle()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (_, _, _, worker) = await Working(s, t3, board, "mend the gate");
        Assert.Empty(await MovesOf(worker));
        Finish(t3, worker);
        t3.Threads[worker].Provider = "acct-c";
        await Pass(s);
        await Pass(s);
        var move = Assert.Single(await MovesOf(worker));
        Assert.Equal(("outside", "acct-a", "acct-c"), (move.Why, move.FromInstance, move.ToInstance));
        Assert.Equal("acct-c", t3.Threads[worker].Provider);
        Assert.DoesNotContain(t3.Configured, x => x.Thread == worker);
    }

    [PostgresFact] public async Task Worker_first_observed_on_a_fallback_records_a_launch_and_returns_when_idle()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (_, _, _, worker) = await Working(s, t3, board, "hang a door", launchTarget: "spare");
        var move = Assert.Single(await MovesOf(worker));
        Assert.Equal(("launch", "alpha", "spare"), (move.Why, move.FromTarget, move.ToTarget));
        Finish(t3, worker);
        await Pass(s);
        Assert.Equal("acct-a", t3.Threads[worker].Provider);
        Assert.Contains(await MovesOf(worker), m => m.Why == "back" && m.State == ModelMove.Done);
    }
}
