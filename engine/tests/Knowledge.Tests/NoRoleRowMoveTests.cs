using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// A followed thread none of its role's rows match is not moved between turns (docs/dev/model-pool.md, Moves). A worker
// whose ticket is Done stays followed while its lead runs (its binding, dispatch_bound_work, holds whatever the ticket's
// state), but ModelStore.ForThread gives it the whole pool and no role, since a Workers row needs a ticket in Ready,
// Active or Review. Its idle moves would pick from every account, which its project's Workers row rules out.
public sealed partial class DispatchTests
{
    [PostgresFact] public async Task A_worker_whose_ticket_is_done_is_never_set_to_an_account_its_Workers_row_excludes()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var done = await Work(s, "mend the gate");
        var open = await Work(s, "oil the hinges");
        var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{done} +{open}");
        await Appoint(s, Demo);
        await s.Dispatch.Tick(default);
        var lead = (await LeadThread(done))!;
        var worker = Delegate(t3, lead, "t3/mend-the-gate");
        await s.Runtime.ObserveAll(default);
        // The lead assigns its worker the first ticket; the second stays with the lead, which keeps running.
        await using (var tools = await HandoffTools(s))
        {
            var id = Guid.NewGuid();
            var decision = new JsonObject { ["op"] = "assign", ["project"] = Demo, ["lead"] = await LeadOf(done),
                ["tickets"] = new JsonArray(done), ["grant"] = grant, ["thread"] = worker, ["target"] = "alpha" }.ToJsonString();
            t3.Threads[lead].ToolActivity.Add(RecordedCall(t3, lead, id, decision));
            Assert.True((bool)(await Handoff(tools, id, decision))["sourceConfirmed"]!);
        }
        // The project's Workers row allows acct-a alone; its Lead row is the Default pool's Auto, which also holds acct-b.
        Assert.Equal(0, (await Command("""{"source":"account:acct-a","mode":"auto"}""", "routing", Demo, "worker", "set")).Code);
        var (all, offer) = await s.Dispatch.Models.Pool(s.Runtime, c, default);
        Assert.Equal("worker", (await s.Dispatch.Models.ForThread(all, offer, c.Id, worker, default)).Role);
        Assert.Equal("acct-a", t3.Threads[worker].Provider);

        // Its ticket is Done: still followed as the lead's worker, with no row, so the whole pool, accounts its Workers row
        // excludes included.
        Finish(t3, worker);
        Finish(t3, lead);
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work SET state='done' WHERE memory_id=@i", ("i", done));
        await s.Runtime.ObserveAll(default);
        Assert.Equal("worker", await s.Dispatch.Models.RoleOf(c.Id, worker, default));
        var (unscoped, role) = await s.Dispatch.Models.ForThread(all, offer, c.Id, worker, default);
        Assert.Null(role);
        Assert.Contains(unscoped.Targets, t => t.Instance != "acct-a");

        // A limit learned on the account it runs on: the lead, which keeps its row, leaves it between turns; the worker is
        // not moved, so it is never set to acct-b or acct-c.
        await s.Dispatch.Models.Limit(c.Id, "acct-a", "model-one", null, DateTimeOffset.UtcNow.AddHours(1), "owner", 0, null, null, "owner", s.App, default);
        await Pass(s);
        await Pass(s);
        Assert.True(t3.Threads[lead].Provider == "acct-b", await MovesSaid(lead));
        Assert.Contains(await MovesOf(lead), m => m.Why == "learned" && m.State == ModelMove.Done);
        Assert.Equal("worker", await s.Dispatch.Models.RoleOf(c.Id, worker, default));
        Assert.DoesNotContain(await MovesOf(worker), m => m.Why is "learned" or "back" or "pin");
        Assert.DoesNotContain(t3.Selections, x => x.Thread == worker);
        Assert.Equal(("acct-a", "model-one"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));

        // A move between turns queued for it (made while it still had its row) is superseded, not made from the whole pool.
        var queued = await s.Dispatch.Models.AddMove(c.Id, worker, "worker", "learned", ("acct-a", "model-one", "alpha"), (null, null, null, null), null,
            ModelMove.Waiting, $"learned:test:{worker}", default);
        Assert.NotNull(queued);
        await Due(queued!.Value);
        await Pass(s);
        var superseded = (await MovesOf(worker)).Single(m => m.Id == queued);
        Assert.Equal((ModelMove.Superseded, Dispatcher.NoRoleRowReason), (superseded.State, superseded.Reason));
        Assert.DoesNotContain(t3.Selections, x => x.Thread == worker);
        Assert.Equal("acct-a", t3.Threads[worker].Provider);
    }
}
