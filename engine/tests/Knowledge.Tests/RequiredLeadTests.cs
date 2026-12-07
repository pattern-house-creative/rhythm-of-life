using Knowledge.Connectors;

namespace Knowledge.Tests;

// A project's required lead target reaches a lead already running (docs/dev/model-pool.md, Moves): a lead switched by hand
// keeps its model while the project requires none; once the owner requires a lead target, the same thread moves there at its
// next safe moment. Every thread, target and ticket is made up.
public sealed partial class DispatchTests
{
    [PostgresFact] public async Task Existing_lead_switched_by_hand_moves_to_a_newer_required_lead_target_between_turns()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, _, lead, worker) = await Working(s, t3, board, "mend the fence");
        var leadId = await LeadOf(item);
        Finish(t3, lead);

        // Switched by hand in T3 to beta (another account) while its project requires no lead target: the switch holds.
        t3.Threads[lead].Provider = "acct-b"; t3.Threads[lead].Model = "model-two"; t3.Threads[lead].Updated = DateTimeOffset.UtcNow;
        await Pass(s);
        await Pass(s);
        Assert.Contains(await MovesOf(lead), m => m.Why == "outside" && m.ToInstance == "acct-b" && m.State == ModelMove.Done);
        Assert.Equal(("acct-b", "model-two"), (t3.Threads[lead].Provider, t3.Threads[lead].Model));
        Assert.DoesNotContain(t3.Configured, x => x.Thread == lead);

        // The lead runs a turn when the owner requires the reserve for the project's leads, and a newly approved ticket
        // arrives for it meanwhile.
        t3.Threads[lead].Runs.Add(($"run-{lead}-busy", "running", null));
        t3.Threads[lead].Status = "running"; t3.Threads[lead].Updated = DateTimeOffset.UtcNow;
        Assert.Equal(0, (await Command("", "rules", Demo, "--lead", "model-require:spare")).Code);
        var later = await Work(s, "paint the fence");
        await Receipt(s, board, $"dispatch/1 {Demo} +{later}");
        var said = t3.Threads[lead].Items.Count;
        await Pass(s);
        await Pass(s);
        // Busy: its move waits and says why, nothing is changed, and no wake starts a turn on the old account.
        var pending = Assert.Single(await MovesOf(lead), m => m.Why == "pin");
        Assert.Equal(ModelMove.Waiting, pending.State);
        Assert.Equal(("acct-b", "acct-c", "spare"), (pending.FromInstance, pending.ToInstance, pending.ToTarget));
        Assert.Equal("Moves to its required target spare between turns: It runs a turn.", pending.Reason);
        Assert.Equal(("acct-b", "model-two"), (t3.Threads[lead].Provider, t3.Threads[lead].Model));
        Assert.DoesNotContain(t3.Configured, x => x.Thread == lead);
        Assert.Equal(said, t3.Threads[lead].Items.Count);
        Assert.Equal(lead, await LeadThread(later));
        // The reason is visible where a person and the operator look: Agent Team's moves (newest first, the switch by hand
        // below it) and dispatch moves.
        var shown = (await TeamFeed(s))["models"]!["moves"]!.AsArray().First(m => (string?)m!["thread"] == lead)!;
        Assert.Equal(("wait", pending.Reason), ((string?)shown["tone"], (string?)shown["text"]));
        Assert.Contains($"pin waiting lead {lead}: beta -> spare: {pending.Reason}", (await Command("", "moves")).Text);

        // Its turn ends with a question for the owner: the move waits for the answer, and the question stays.
        Finish(t3, lead);
        t3.Ask(lead, "DEMO which paint?", FakeT3.Item("DEMO which paint?", ("White", null, null), ("Green", null, null)));
        t3.Threads[lead].Status = "completed";
        await MemoryRows.Run(fixture.Source, "UPDATE model_moves SET next_at=now()-interval '1 minute' WHERE id=@m", ("m", pending.Id));
        await Pass(s);
        var asking = (await MovesOf(lead)).Single(m => m.Id == pending.Id);
        Assert.Equal(ModelMove.Waiting, asking.State);
        Assert.Equal("Moves to its required target spare between turns: It holds a question for a person: answer it first.", asking.Reason);
        Assert.Equal(("acct-b", "model-two"), (t3.Threads[lead].Provider, t3.Threads[lead].Model));
        Assert.Single(t3.Threads[lead].Questions, q => q.Status == "pending");
        Assert.Equal(said, t3.Threads[lead].Items.Count);

        // Answered and between turns: the same thread is set to the reserve, then the held arrival wakes it there.
        t3.Threads[lead].Questions.Clear();
        await MemoryRows.Run(fixture.Source, "UPDATE model_moves SET next_at=now()-interval '1 minute' WHERE id=@m", ("m", pending.Id));
        await Pass(s);
        var done = (await MovesOf(lead)).Single(m => m.Id == pending.Id);
        Assert.Equal((ModelMove.Done, "Lead set to its required target spare."), (done.State, done.Reason));
        Assert.Equal(("acct-c", "model-one"), (t3.Threads[lead].Provider, t3.Threads[lead].Model));
        Assert.Equal("""{"instanceId":"acct-c","model":"model-one","options":[{"id":"effort","value":"high"}]}""",
            t3.Selections.Last(x => x.Thread == lead).Selection.ToJsonString());
        var woken = t3.Threads[lead].Items.Skip(said).Single(i => i.Text.Contains(later.ToString()));
        Assert.Equal(("acct-c", "model-one"), t3.RunTargets[woken.Run!]);
        Assert.Contains("Lead set to its required target spare", ((string?)(await TeamFeed(s))["models"]!["moves"]!.AsArray()
            .First(m => (string?)m!["thread"] == lead)!["text"])!);
        // The lead, its tickets and its worker are the same: nothing was relaunched, handed again or moved.
        Assert.Equal(leadId, await LeadOf(item));
        Assert.Equal((lead, lead), (await LeadThread(item), await LeadThread(later)));
        Assert.Equal("running", (string?)await MemoryRows.Scalar(fixture.Source, "SELECT state FROM dispatch_leads WHERE id=@l", ("l", leadId!.Value)));
        Assert.Equal("active", await State(item));
        Assert.Contains(await s.Dispatch.Models.Followed(c.Id, default), f => f.Thread == worker && f.Role == "worker");
        Assert.Equal(("acct-a", "model-one"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));
        Assert.DoesNotContain(t3.Configured, x => x.Thread == worker);
        // Settled there: later passes record no switch by hand and move nothing.
        Finish(t3, lead);
        var configured = t3.Configured.Count;
        await Pass(s);
        await Pass(s);
        Assert.Equal(configured, t3.Configured.Count);
        Assert.DoesNotContain(await MovesOf(lead), m => m.Why == "outside" && m.ToInstance == "acct-c");

        // With the requirement cleared, the project is unpinned again: a later switch by hand holds as before.
        Assert.Equal(0, (await Command("", "rules", Demo, "--lead", "none")).Code);
        t3.Threads[lead].Provider = "acct-b"; t3.Threads[lead].Model = "model-two"; t3.Threads[lead].Updated = DateTimeOffset.UtcNow;
        await Pass(s);
        await Pass(s);
        Assert.Equal(("acct-b", "model-two"), (t3.Threads[lead].Provider, t3.Threads[lead].Model));
        Assert.Equal(configured, t3.Configured.Count);
    }

    // A required lead target out of usage: the lead stays where it is and its wake waits (require waits); nothing is moved
    // until the target has usage again, and then the same lead moves before its next turn.
    [PostgresFact] public async Task Existing_lead_waits_for_its_required_target_to_have_usage_before_its_next_turn()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (_, _, lead, _) = await Working(s, t3, board, "mend the shed");
        Finish(t3, lead);
        var models = s.Dispatch.Models;
        await models.Limit(c.Id, "acct-c", "model-one", null, DateTimeOffset.UtcNow.AddHours(2), "owner", 0, null, null, "owner", s.App, default);
        Assert.Equal(0, (await Command("", "rules", Demo, "--lead", "model-require:spare")).Code);
        var later = await Work(s, "paint the shed");
        await Receipt(s, board, $"dispatch/1 {Demo} +{later}");
        var said = t3.Threads[lead].Items.Count;
        await Pass(s);
        await Pass(s);
        Assert.Equal("acct-a", t3.Threads[lead].Provider);
        Assert.DoesNotContain(t3.Configured, x => x.Thread == lead);
        Assert.Equal(said, t3.Threads[lead].Items.Count);
        var held = await Assert.ThrowsAsync<ConnectorRefused>(() => s.Runtime.SteerFor(s.App, c, lead, "DEMO continue", Guid.NewGuid(), default));
        Assert.Equal("This lead waits for its required target spare before its next turn.", held.Message);
        await models.ClearLimit(c.Id, "acct-c", ["model-one"], s.App, default);
        await Pass(s);
        Assert.Equal(("acct-c", "model-one"), (t3.Threads[lead].Provider, t3.Threads[lead].Model));
        var woken = t3.Threads[lead].Items.Skip(said).Single(i => i.Text.Contains(later.ToString()));
        Assert.Equal(("acct-c", "model-one"), t3.RunTargets[woken.Run!]);
    }
}
