using Knowledge.Connectors;

namespace Knowledge.Tests;

public sealed partial class DispatchTests
{
    [PostgresFact] public async Task A_completed_turn_on_the_actual_target_ends_an_automatic_limit()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, _, _, _) = await Working(s, t3, board, "usage recovery");
        var models = new ModelStore(fixture.Source);
        var tomorrow = DateTimeOffset.UtcNow.AddDays(1);
        await models.Limit(c.Id, "acct-a", "model-one", null, tomorrow, "snooze", 0, null, null, "observed", null, default);
        var limit = Assert.Single(await LiveLimits(c.Id));
        var observed = T3Runtime.Instant(limit.ObservedAt)!;
        Assert.Contains($"observed {observed}", (await Command("", "limits")).Text);
        Assert.Contains($"observed {observed}", (await Command("", "pool")).Text);
        var feed = await new AgentTeam(fixture.Source, s.Runtime).Feed(s.House, null, default);
        Assert.Equal(observed, (string?)feed["models"]!["limits"]![0]!["observedAt"]);
        Assert.Equal("beta", (await WorkerTarget(s, item)).Name);

        // A completed turn on a different executed model, an earlier request and a running turn
        // are all insufficient, even though T3's requested provider/model match.
        var after = DateTimeOffset.UtcNow;
        AgentRun Run(string id, string status, string? executed, DateTimeOffset requested) =>
            new(c.Id, id, FakeT3.Manual, null, status, "acct-a", "model-one", executed, requested, requested, DateTimeOffset.UtcNow);
        await s.Runtime.Agents.Runs(c.Id, [
            Run("demo-other-model", "completed", "model-three", after),
            Run("demo-unreported-model", "completed", null, after),
            Run("demo-earlier", "completed", "model-one", limit.ObservedAt.AddMinutes(-1)),
            Run("demo-active", "running", "model-one", after)], default);
        await s.Dispatch.Tick(default);
        Assert.Single(await LiveLimits(c.Id));

        await s.Runtime.Agents.Runs(c.Id, [Run("demo-recovered", "completed", "model-one", after)], default);
        await s.Dispatch.Tick(default);
        Assert.Empty(await LiveLimits(c.Id));
        Assert.Contains("No usage limit is live", (await Command("", "limits")).Text);
        Assert.Equal("alpha", (await WorkerTarget(s, item)).Name);

        await models.Limit(c.Id, "acct-a", "model-one", null, tomorrow, "owner", 0, null, null, "owner", s.App, default);
        await s.Runtime.Agents.Runs(c.Id, [Run("demo-owner-mark", "completed", "model-one", DateTimeOffset.UtcNow)], default);
        await s.Dispatch.Tick(default);
        Assert.Equal("owner", Assert.Single(await LiveLimits(c.Id)).SetBy);
    }

    [PostgresFact] public async Task A_stopped_worker_retries_a_stale_estimate_once_and_a_real_limit_is_recorded_again()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (_, _, _, worker) = await Working(s, t3, board, "retry a stale estimate");
        var models = new ModelStore(fixture.Source);
        var tomorrow = DateTimeOffset.UtcNow.AddDays(1);
        await models.Limit(c.Id, "acct-b", "model-two", null, tomorrow, "snooze", 0, null, null, "observed", null, default);
        await models.Limit(c.Id, "acct-c", "model-one", null, tomorrow, "owner", 0, null, null, "owner", s.App, default);
        await MemoryRows.Run(fixture.Source, "UPDATE model_limits SET observed_at=now()-interval '7 hours' WHERE connection_id=@c AND instance='acct-b'", ("c", c.Id));
        t3.UsageLimit(worker, "weekly", tomorrow);
        await Pass(s);
        Assert.Equal("acct-b", t3.Threads[worker].Provider);
        Assert.Contains("retrying beta", t3.Threads[worker].Items[^1].Text);
        var before = (await LiveLimits(c.Id)).Single(l => l.Instance == "acct-b");
        Assert.NotNull(before.LastTriedAt);
        var beta = new PickedTarget("beta", "acct-b", null, "model-two", null, null);
        Assert.False(await models.TryLimitedTarget(c.Id, beta, default));
        await Pass(s);
        t3.Threads[worker].SnoozedUntil = tomorrow;
        t3.UsageLimit(worker, "weekly", tomorrow, driver: "driverb");
        await Pass(s);
        await Pass(s);
        var after = (await LiveLimits(c.Id)).Single(l => l.Instance == "acct-b");
        Assert.Equal(before.LastTriedAt, after.LastTriedAt);
        Assert.True(after.ObservedAt > before.ObservedAt);
        Assert.Equal("snooze", after.UntilFrom);
        Assert.Single(t3.Threads[worker].Items, i => i.Text.Contains("retrying beta", StringComparison.Ordinal));
        Assert.Equal(ModelMove.Waiting, (await MovesOf(worker)).First(m => m.Open).State);
    }
}
