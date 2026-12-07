using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// A lead whose worker target changed is told what to do and whom to ask, and an op only the orchestrator sends (wake) is
// refused when T3 shows it in a lead's thread, naming the orchestrator, instead of asking the lead to repeat a call it can
// never confirm; the orchestrator's own wake still goes through once T3 shows it (docs/dev/dispatch.md, Choosing leads and
// workers). Every thread, project and word is made up.
public sealed partial class DispatchTests
{
    static async Task<string> HandoffRefused(MemoryToolClient tools, Guid decision, string choiceText)
    {
        var r = await tools.Raw("dispatch_handoff", new Dictionary<string, object?> { ["decisionId"] = decision.ToString("D"), ["choice"] = choiceText });
        Assert.True(r.IsError == true, MemoryToolClient.Text(r));
        return MemoryToolClient.Text(r);
    }

    // The assignment names a target that is no longer the one Rhythm picks: refused with the one it picks now, op select,
    // the orchestrator's thread to ask for a fresh arrival, and that only the orchestrator sends op wake. Nothing is bound,
    // and op select names the same target the refusal does.
    [PostgresFact] public async Task Assign_on_a_changed_target_tells_the_lead_to_select_again_or_ask_the_orchestrator()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, grant, lead) = await Handed(s, board, "Oil the wheelbarrow.");
        var worker = Delegate(t3, lead, "t3/demo-wheelbarrow", "acct-b", "model-two");
        await s.Runtime.ObserveAll(default);
        await using var tools = await HandoffTools(s);
        var leadId = (await LeadOf(item))!.Value;
        var id = Guid.NewGuid();
        var assign = new JsonObject { ["op"] = "assign", ["project"] = Demo, ["lead"] = leadId.ToString("D"), ["tickets"] = new JsonArray(item.ToString("D")),
            ["grant"] = grant.ToString("D"), ["thread"] = worker, ["target"] = "beta" }.ToJsonString();
        t3.Threads[lead].ToolActivity.Add(RecordedCall(t3, lead, id, assign));
        var words = await HandoffRefused(tools, id, assign);
        Assert.Contains("Recheck the worker choice before assignment. Its target or available capacity changed: Rhythm's worker target for this ticket is now alpha, not beta.", words);
        Assert.Contains("Get the current target with dispatch_handoff op select (project, lead, tickets [one], grant), delegate the worker on it, then assign that target.", words);
        Assert.Contains($"ask the orchestrator for one: message the orchestrator's thread ({FakeT3.Manual}) with t3_thread_send, naming the tickets and why.", words);
        Assert.Contains("Only the orchestrator sends op wake: do not send it yourself.", words);
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_bound_work WHERE ticket=@t", ("t", item)));
        // The step the refusal names gives the target it named.
        var select = Guid.NewGuid();
        var choice = new JsonObject { ["op"] = "select", ["project"] = Demo, ["lead"] = leadId.ToString("D"), ["tickets"] = new JsonArray(item.ToString("D")),
            ["grant"] = grant.ToString("D") }.ToJsonString();
        t3.Threads[lead].ToolActivity.Add(RecordedCall(t3, lead, select, choice));
        Assert.Equal("alpha", (string?)(await Handoff(tools, select, choice))["name"]);
    }

    // A wake from the lead's own thread: before T3 shows the call anywhere (a provider that publishes it late) the first
    // answer authorizes nothing and says only the orchestrator sends it; once T3 shows it in the lead's thread it is refused,
    // every time, naming the orchestrator's thread and the fresh arrival to ask it for, never "repeat the call". Nothing is
    // recorded and no arrival is sent.
    [PostgresFact] public async Task Wake_from_a_leads_thread_is_refused_naming_the_orchestrator()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, _, lead) = await Handed(s, board, "Sharpen the shears.");
        await using var tools = await HandoffTools(s);
        var leadId = (await LeadOf(item))!.Value;
        var id = Guid.NewGuid();
        var wake = new JsonObject { ["project"] = Demo, ["op"] = "wake", ["lead"] = leadId.ToString("D"), ["tickets"] = new JsonArray(item.ToString("D")) }.ToJsonString();
        var arrivals = await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='arrival'");

        var first = await Handoff(tools, id, wake);
        Assert.Equal((false, Dispatcher.AwaitingSource), ((bool?)first["sourceConfirmed"], (string?)first["status"]));
        Assert.Contains("Only the orchestrator sends op wake, from its own thread: a lead or worker does not repeat it, and asks the orchestrator instead: "
            + $"message the orchestrator's thread ({FakeT3.Manual}) with t3_thread_send, naming the tickets and why.", (string?)first["detail"]);

        t3.Threads[lead].ToolActivity.Add(RecordedCall(t3, lead, id, wake));
        foreach (var _ in new[] { 1, 2 })
        {
            var words = await HandoffRefused(tools, id, wake);
            Assert.Contains($"Only the orchestrator sends dispatch_handoff op wake. This call came from lead {leadId:D}'s thread, so it can never be confirmed; nothing was recorded. Do not repeat it.", words);
            Assert.Contains($"For a fresh arrival of your tickets (Rhythm picks their worker target again), ask the orchestrator: message the orchestrator's thread ({FakeT3.Manual}) with t3_thread_send", words);
            Assert.DoesNotContain(Dispatcher.AwaitingSource, words);
            Assert.DoesNotContain("Repeat the identical call", words);
        }
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE decision=@d", ("d", id)));
        Assert.Equal(arrivals, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='arrival'"));
    }

    // The orchestrator idle (T3 shows its thread with no active run, the usual case when a lead acts) and the wake shown in
    // the lead's own thread: refused naming the orchestrator, as when the orchestrator is busy, never only "could not verify".
    [PostgresFact] public async Task Wake_from_a_lead_while_the_orchestrator_is_idle_is_refused_naming_the_orchestrator()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, _, lead) = await Handed(s, board, "Stack the flower pots.");
        await using var tools = await HandoffTools(s);
        var leadId = (await LeadOf(item))!.Value;
        Finish(t3, FakeT3.Manual);
        var id = Guid.NewGuid();
        var wake = new JsonObject { ["project"] = Demo, ["op"] = "wake", ["lead"] = leadId.ToString("D"), ["tickets"] = new JsonArray(item.ToString("D")) }.ToJsonString();
        var arrivals = await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='arrival'");
        t3.Threads[lead].ToolActivity.Add(RecordedCall(t3, lead, id, wake));
        var words = await HandoffRefused(tools, id, wake);
        Assert.Contains($"Only the orchestrator sends dispatch_handoff op wake. This call came from lead {leadId:D}'s thread, so it can never be confirmed; nothing was recorded. Do not repeat it.", words);
        Assert.Contains($"ask the orchestrator: message the orchestrator's thread ({FakeT3.Manual}) with t3_thread_send", words);
        Assert.DoesNotContain(T3Runtime.NoActiveRun, words);
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE decision=@d", ("d", id)));
        Assert.Equal(arrivals, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='arrival'"));
    }

    // The orchestrator idle and the wake shown in no thread: refused with the same fact as before (T3 could not verify an
    // active run), now saying that only the orchestrator sends op wake and how a lead asks it. Nothing is recorded. A lead's
    // own op whose thread is idle keeps the answer it had: the fact alone.
    [PostgresFact] public async Task Wake_shown_nowhere_while_the_orchestrator_is_idle_says_who_sends_it()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, _, lead) = await Handed(s, board, "Rake the gravel.");
        await using var tools = await HandoffTools(s);
        var leadId = (await LeadOf(item))!.Value;
        Finish(t3, FakeT3.Manual);
        var id = Guid.NewGuid();
        var wake = new JsonObject { ["project"] = Demo, ["op"] = "wake", ["lead"] = leadId.ToString("D"), ["tickets"] = new JsonArray(item.ToString("D")) }.ToJsonString();
        var words = await HandoffRefused(tools, id, wake);
        Assert.Contains($"{T3Runtime.NoActiveRun} Only the orchestrator sends op wake, from its own thread: a lead or worker does not repeat it, and asks the orchestrator instead: "
            + $"message the orchestrator's thread ({FakeT3.Manual}) with t3_thread_send, naming the tickets and why.", words);
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE decision=@d", ("d", id)));

        Finish(t3, lead);
        var propose = new JsonObject { ["project"] = Demo, ["op"] = "propose", ["lead"] = leadId.ToString("D"), ["tickets"] = new JsonArray(item.ToString("D")),
            ["reason"] = "DEMO this belongs to the path work." }.ToJsonString();
        var proposal = Guid.NewGuid();
        var refused = await HandoffRefused(tools, proposal, propose);
        Assert.Contains(T3Runtime.NoActiveRun, refused);
        Assert.DoesNotContain("Only the orchestrator", refused);
        Assert.Equal(leadId, await LeadOf(item));
    }

    // The orchestrator's wake: a lead's thread holding a call of another decision changes nothing; the first answer awaits
    // T3, and once T3 shows the call in the orchestrator's thread it is applied once, with an arrival for the lead.
    [PostgresFact] public async Task Wake_from_the_orchestrator_is_applied_once_T3_shows_it()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, _, lead) = await Handed(s, board, "Coil the hose.");
        await using var tools = await HandoffTools(s);
        var leadId = (await LeadOf(item))!.Value;
        var id = Guid.NewGuid();
        var wake = new JsonObject { ["project"] = Demo, ["op"] = "wake", ["lead"] = leadId.ToString("D"), ["tickets"] = new JsonArray(item.ToString("D")) }.ToJsonString();
        t3.Threads[lead].ToolActivity.Add(RecordedCall(t3, lead, Guid.NewGuid(), wake));

        var first = await Handoff(tools, id, wake);
        Assert.Equal((false, Dispatcher.AwaitingSource), ((bool?)first["sourceConfirmed"], (string?)first["status"]));
        t3.Threads[FakeT3.Manual].ToolActivity.Add(RecordedCall(t3, FakeT3.Manual, id, wake));
        var applied = await Handoff(tools, id, wake);
        Assert.Equal(true, (bool?)applied["sourceConfirmed"]);
        Assert.Contains(applied["tickets"]!.AsArray(), t => (string?)t!["ticket"] == item.ToString("D"));
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='decision' AND event='wake' AND decision=@d", ("d", id)));
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='arrival' AND key LIKE @k", ("k", $"arrival:%:{leadId:N}:{id:N}")));
        // An identical retry answers what was recorded.
        Assert.Equal(true, (bool?)(await Handoff(tools, id, wake))["sourceConfirmed"]);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='decision' AND decision=@d", ("d", id)));
    }
}
