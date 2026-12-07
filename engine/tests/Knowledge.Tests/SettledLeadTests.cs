using System.Text.Json.Nodes;
using Knowledge;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// A lead whose T3 thread is settled (migration 123, docs/dev/dispatch.md, Leads): while it holds an unfinished ticket it
// takes work, from admission and from a route, and hears of it in its settled thread, which Rhythm never unsettles; with
// none it takes no new work, and a route to it, or to a lead its thread's state keeps from work, is refused naming that
// state and what to do. Every project, thread and ticket is made up.
public sealed partial class DispatchTests
{
    async Task<bool> Routable(Guid lead) => (bool)(await MemoryRows.Scalar(fixture.Source,
        "SELECT EXISTS(SELECT 1 FROM dispatch_routable_leads WHERE id=@l)", ("l", lead)))!;

    async Task<bool> SettledInRhythm(string thread) => (bool)(await MemoryRows.Scalar(fixture.Source,
        "SELECT settled FROM agent_threads WHERE thread_id=@t", ("t", thread)))!;

    static JsonObject RouteTo(Guid lead, Guid ticket) => new()
    {
        ["project"] = Demo, ["op"] = "route", ["lead"] = lead.ToString("D"), ["tickets"] = new JsonArray(ticket.ToString("D")), ["reason"] = "DEMO it is yours.",
    };

    // T3 settles a lead's thread as its run ends (as it did to a lead holding two open tickets).
    static void SettleInT3(FakeT3 t3, string thread, bool settled = true)
    {
        t3.Threads[thread].Settled = settled;
        t3.Threads[thread].Updated = DateTimeOffset.UtcNow;
    }

    // The case that refused a route: the lead's thread settled while its ticket is open. A ticket approved now goes to it
    // (admission) with no request to the orchestrator; given back and routed to it again, the route hands it the ticket;
    // each arrival reaches its thread, still settled, and nothing else moves in two more passes.
    [PostgresFact] public async Task SettledLead_HoldingAnOpenTicket_TakesAnAdmissionAndARoute_AndHearsOfThemInItsThread()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (first, _, thread) = await Handed(s, board, "Mend the fence.");
        var lead = (await LeadOf(first))!.Value;
        Finish(t3, thread);
        await Pass(s);
        Assert.Contains(await Notices(first), n => n.Event == "arrival" && n.Told);
        Assert.True(await Routable(lead));

        Finish(t3, thread);
        SettleInT3(t3, thread);
        await Pass(s);
        Assert.True(await SettledInRhythm(thread));
        Assert.Equal("ready", await State(first));
        Assert.True(await Routable(lead));

        // Admission: a ticket approved now goes to it in the next pass, and its arrival reaches the settled thread after.
        var second = await Work(s, "Paint the fence.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{second}");
        await Pass(s);
        Assert.Equal(lead, await LeadOf(second));
        Assert.DoesNotContain(await Notices(), n => n.Event == "request" && !n.Closed);
        Finish(t3, thread);
        await Pass(s);
        Assert.Single(await Notices(second), n => n.Event == "arrival" && n.Told);
        Assert.Contains(t3.Threads[thread].Items, m => m.Text.Contains(second.ToString("D")));

        // The lead gives it back; the orchestrator routes it to the same lead, still settled and still holding the fence.
        await s.Dispatch.Decide(Guid.NewGuid(), thread, new JsonObject
        {
            ["project"] = Demo, ["op"] = "propose", ["lead"] = lead.ToString("D"), ["tickets"] = new JsonArray(second.ToString("D")),
            ["reason"] = "DEMO the paint belongs to the next stage.",
        }, default);
        Finish(t3, thread);
        await Pass(s);
        Assert.Null(await LeadOf(second));
        Assert.Single(await Notices(), n => n.Event == "request" && !n.Closed);
        Assert.True(await SettledInRhythm(thread));
        Assert.True(await Routable(lead));
        var routed = await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, RouteTo(lead, second), default);
        Assert.Equal(lead, (Guid)routed["lead"]!);
        Assert.Equal(lead, await LeadOf(second));
        Finish(t3, thread);
        await Pass(s);
        Assert.Equal(2, (await Notices(second)).Count(n => n.Event == "arrival" && n.Told));
        Assert.DoesNotContain(await Notices(), n => n.Event == "request" && !n.Closed);
        // Rhythm never touched the thread's settled state: T3 still has it settled, and Rhythm sent it only messages.
        Assert.True(t3.Threads[thread].Settled);
        Assert.True(await SettledInRhythm(thread));
        Assert.Equal(0L, await Count("SELECT count(*) FROM agent_actions WHERE target=@t AND verb<>'steer'", ("t", thread)));
        Assert.Equal("running", await LeadState(lead));
        Finish(t3, thread);
        await TwoMorePasses(s, Snapshot);
    }

    // A route to a lead that takes no new work says which state keeps it from work and what to do: its thread settled with
    // no unfinished ticket, archived, not seen for five minutes, cancelled; a lead not of the project. Each refusal is kept
    // and changes nothing. Unsettled in T3, the same lead takes the route.
    [PostgresFact] public async Task Route_ToALeadThatTakesNoWork_SaysWhichStateAndWhatToDo_UnsettledItTakesTheRoute()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (first, _, thread) = await Handed(s, board, "Clear the gutters.");
        var lead = (await LeadOf(first))!.Value;
        Finish(t3, thread);
        await Pass(s);
        // Its only ticket is done and T3 settles its thread: no unfinished ticket, so it takes no new work.
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work SET state='done' WHERE memory_id=@i", ("i", first));
        SettleInT3(t3, thread);
        await Pass(s);
        Assert.False(await Routable(lead));
        // A ticket approved now waits for a lead, and the orchestrator is asked.
        var waiting = await Work(s, "Oil the gate.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{waiting}");
        await Pass(s);
        Assert.Null(await LeadOf(waiting));
        Assert.Single(await Notices(), n => n.Event == "request" && !n.Closed);
        var before = await Snapshot();

        async Task<string> Route(Guid to) => await Refused(() => s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, RouteTo(to, waiting), default));
        // One state of the thread at a time, as Rhythm last observed it, then as it was.
        async Task<string> RouteWith(string set)
        {
            await MemoryRows.Run(fixture.Source, $"UPDATE agent_threads SET {set} WHERE thread_id=@t", ("t", thread));
            try { return await Route(lead); }
            finally
            {
                await MemoryRows.Run(fixture.Source, "UPDATE agent_threads SET archived=false,observed_at=now(),status='completed' WHERE thread_id=@t", ("t", thread));
            }
        }
        const string Cannot = "That lead cannot take work in this project: ";
        Assert.Equal(Cannot + "its T3 thread is settled and it holds no unfinished ticket. Unsettle its thread in T3 (t3_thread_organize unsettle) "
            + "and route again, or appoint a new lead.", await Route(lead));
        Assert.Equal(Cannot + "its T3 thread is archived. Unarchive it in T3 (t3_thread_organize unarchive) and route again, or appoint a new lead.",
            await RouteWith("archived=true"));
        Assert.Equal(Cannot + "Rhythm has not seen its T3 thread in the last five minutes. Check that T3 is reachable, wait until dispatch queue shows "
            + "the lead routable and route again, or appoint a new lead.", await RouteWith("observed_at=now()-interval '6 minutes'"));
        Assert.Equal(Cannot + "its T3 thread is cancelled. Send it a message in T3 to start a new turn and route again, or appoint a new lead.",
            await RouteWith("status='cancelled'"));
        // Archived and cancelled at once: the first that applies.
        Assert.StartsWith(Cannot + "its T3 thread is archived.", await RouteWith("archived=true,status='cancelled'"));
        Assert.Equal(DispatchRouting.NotALead, await Route(Guid.NewGuid()));
        // A retry answers the recorded refusal; every refusal is kept, and nothing moved.
        var id = Guid.NewGuid();
        var once = await Refused(() => s.Dispatch.Decide(id, FakeT3.Manual, RouteTo(lead, waiting), default));
        Assert.Equal(once, await Refused(() => s.Dispatch.Decide(id, FakeT3.Manual, RouteTo(lead, waiting), default)));
        Assert.Equal(7L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='decision' AND event='refused' AND choice->>'op'='route'"));
        Assert.Equal(before, await Snapshot());
        Assert.Null(await LeadOf(waiting));

        // The orchestrator unsettles the thread in T3: the next observation makes the lead take work again, and the route lands
        // (left to the pass, admission would hand it the ticket itself).
        SettleInT3(t3, thread, settled: false);
        await s.Runtime.ObserveAll(default);
        Assert.True(await Routable(lead));
        await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, RouteTo(lead, waiting), default);
        Assert.Equal(lead, await LeadOf(waiting));
        Finish(t3, thread);
        await Pass(s);
        Assert.Single(await Notices(waiting), n => n.Event == "arrival" && n.Told);
        Finish(t3, thread);
        await TwoMorePasses(s, Snapshot);
    }

    // The refusal as one pure function: the first state that keeps a lead from new work, in the view's terms, and null
    // where the view keeps the lead (a settled thread whose lead holds an unfinished ticket among them).
    [Fact, Trait("Dispatch", "SettledLead")] public void Unroutable_NamesTheFirstStateThatKeepsALeadFromWork_AndWhatToDo()
    {
        var now = DateTimeOffset.UtcNow;
        var seen = new DispatchRouting.ThreadSeen(false, false, false, false, now.AddMinutes(-1));
        string? Why(string state = DispatchLead.Running, DispatchRouting.ThreadSeen? thread = null, string? status = "completed", bool elsewhere = false,
            bool holds = false, DateTimeOffset? created = null) =>
            DispatchRouting.Unroutable(state, created ?? now.AddHours(-1), thread ?? seen, status, elsewhere, holds, now);

        Assert.Null(Why());
        Assert.Null(Why(thread: seen with { Settled = true }, holds: true));
        Assert.Null(Why(DispatchLead.Launching, seen with { Gone = true }));
        Assert.Null(Why(thread: seen with { Unknown = true }, created: now.AddMinutes(-4)));
        Assert.Null(Why(thread: seen with { ObservedAt = now.AddMinutes(-4) }));
        Assert.Null(Why(status: "running"));

        const string Cannot = "That lead cannot take work in this project: ";
        foreach (var (words, expected) in new (string?, string)[]
        {
            (Why(DispatchLead.Closed), "it is closed. Route to an open lead of this project, or appoint one."),
            (Why(DispatchLead.Held), "it is held: T3's answer to its launch was lost, and only the owner binds or ends it (rhythm dispatch bind or end). "
                + "Route to another lead meanwhile, or appoint one."),
            (Why(thread: seen with { Unknown = true }), "T3 has not shown its thread in the five minutes since it launched. Wait until dispatch queue shows it "
                + "routable and route again, or appoint a new lead."),
            (DispatchRouting.Unroutable(DispatchLead.Running, now.AddHours(-1), null, null, false, true, now), "T3 has not shown its thread in the five "
                + "minutes since it launched. Wait until dispatch queue shows it routable and route again, or appoint a new lead."),
            (Why(thread: seen with { Gone = true, Archived = true, Settled = true }), "its T3 thread is gone from T3. Route to another open lead, or appoint a new lead."),
            (Why(thread: seen with { Archived = true, Settled = true }, holds: true), "its T3 thread is archived. Unarchive it in T3 (t3_thread_organize unarchive) "
                + "and route again, or appoint a new lead."),
            (Why(elsewhere: true, holds: true), "its T3 thread is in another T3 project. Route to a lead of this project, or appoint one."),
            (Why(thread: seen with { ObservedAt = now.AddMinutes(-6), Settled = true }, status: "cancelled", holds: true),
                "Rhythm has not seen its T3 thread in the last five minutes. Check that T3 is reachable, wait until dispatch queue shows the lead routable "
                + "and route again, or appoint a new lead."),
            (Why(thread: seen with { ObservedAt = null }), "Rhythm has not seen its T3 thread in the last five minutes. Check that T3 is reachable, wait until "
                + "dispatch queue shows the lead routable and route again, or appoint a new lead."),
            (Why(thread: seen with { Settled = true }, status: "cancelled", holds: true), "its T3 thread is cancelled. Send it a message in T3 to start a new turn "
                + "and route again, or appoint a new lead."),
            (Why(status: "rolled_back"), "its T3 thread is rolled back. Send it a message in T3 to start a new turn and route again, or appoint a new lead."),
            (Why(thread: seen with { Settled = true }), "its T3 thread is settled and it holds no unfinished ticket. Unsettle its thread in T3 "
                + "(t3_thread_organize unsettle) and route again, or appoint a new lead."),
        })
            Assert.Equal(Cannot + expected, words);
        Assert.Equal(Cannot + "it runs in Full access, above this project's Supervised. Route to a lead within it, or appoint one.",
            DispatchRouting.AboveMode("full-access", "approval-required"));
        Assert.Equal(Cannot + "it is not a lead of this project on this T3. Name one from dispatch queue.", DispatchRouting.NotALead);
    }

    // As it happened live after 123: a lead holding started work, its run ended and its thread settled a while ago, was
    // escalated to the orchestrator at once (lead_escalation), its worker still running. It is not now: it holds the ticket
    // and a message still reaches a settled thread, so its gap is read as any lead's (here none: its worker works), and two
    // more passes move nothing. Archived, the same lead cannot be reached and is escalated once.
    [PostgresFact] public async Task SettledLead_HoldingStartedWork_IsNotEscalated_ArchivedItIs()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, _, lead, worker, _) = await Claimed(s, t3, board, "mend the trellis", "t3/demo-trellis", "t3/demo-trellis");
        var leadId = (await LeadOf(item))!.Value;
        Assert.Equal("active", await State(item));
        t3.Threads[lead].Settled = true;
        await Quiet(s, t3, lead);
        Assert.True(await SettledInRhythm(lead));
        Assert.Equal("running", t3.Threads[worker].Status);
        async Task<(long Nudged, long Escalated)> Gaps() => (
            await Count("SELECT count(*) FROM dispatch_log WHERE ticket=@i AND event='missing_outcome'", ("i", item)),
            await Count("SELECT count(*) FROM dispatch_log WHERE ticket=@i AND event='lead_escalation'", ("i", item)));
        for (var i = 0; i < 3; i++) await s.Store.CheckAcceptedWork(c.Id, default, s.Runtime.Asking());
        Assert.Equal((0L, 0L), await Gaps());
        await Pass(s);
        Assert.Equal((0L, 0L), await Gaps());
        await TwoMorePasses(s, Snapshot);
        Assert.Equal((0L, 0L), await Gaps());
        Assert.True(await SettledInRhythm(lead));
        Assert.Equal("running", await LeadState(leadId));

        t3.Threads[lead].Settled = false;
        t3.Threads[lead].Archived = true;
        await Quiet(s, t3, lead);
        for (var i = 0; i < 3; i++) await s.Store.CheckAcceptedWork(c.Id, default, s.Runtime.Asking());
        Assert.Equal((0L, 1L), await Gaps());
        Assert.Equal("orchestrator", Assert.Single(await Notices(item), n => n.Event == "lead_escalation").Role);
    }

    // An escalation for a project lead whose thread is settled while it holds open work goes to that lead, not the
    // orchestrator: a conflict between two of its leads, and 098's escalation of a lead that answers to it and cannot be
    // reached. The pass's move of escalations leaves both with it over two more passes. With no unfinished ticket left,
    // the same project lead is unavailable as before, and the next conflict goes to the orchestrator.
    [PostgresFact, Trait("Dispatch", "ProjectLead")] public async Task SettledProjectLead_HoldingOpenWork_TakesItsEscalations()
    {
        var (s, t3, _, l1, l2, l3) = await ThreeLeads();
        var c = await Conn();
        var gate = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT ticket FROM work_approvals WHERE lead=@l AND withdrawn_at IS NULL", ("l", l1.Id)))!;
        Assert.Equal("ready", await State(gate));
        Finish(t3, l1.Thread);
        SettleInT3(t3, l1.Thread);
        await s.Runtime.ObserveAll(default);
        Assert.True(await SettledInRhythm(l1.Thread));

        var conflict = Guid.NewGuid();
        var raised = await s.Dispatch.Decide(conflict, l2.Thread, EscalateChoice(l2.Id, "conflict", l3.Id, "DEMO lead three and I both claim migration 120."), default);
        Assert.Equal(("project_lead", $"its project lead {l1.Id:D} decides it"), ((string?)raised["recipient"], (string?)raised["why"]));

        // 098's escalation: a lead answering to it, holding active work, its thread gone from T3 and quiet.
        var north = await HandThread(s, t3, "north");
        var stuckItem = await Work(s, "Fix the north latch.", state: "active");
        var (code, text, _) = await HandAppoint(s, north, stuckItem);
        Assert.True(code == 0, text);
        t3.Threads[north].Archived = true;
        t3.Threads[north].Updated = DateTimeOffset.UtcNow.AddMinutes(-5);
        await s.Runtime.ObserveAll(default);
        await MemoryRows.Run(fixture.Source, "UPDATE agent_threads SET updated_at=now()-interval '5 minutes' WHERE thread_id=@t", ("t", north));
        await s.Store.CheckAcceptedWork(c, default);
        var toLead = Assert.Single(await Notices(stuckItem), n => n.Event == "lead_escalation");
        Assert.Equal("lead", toLead.Role);
        Assert.Equal(l1.Id, await MemoryRows.Scalar(fixture.Source,
            "SELECT lead FROM dispatch_log WHERE kind='notice' AND event='lead_escalation' AND ticket=@i", ("i", stuckItem)));

        async Task<string> Held() => (string)(await MemoryRows.Scalar(fixture.Source, """
            SELECT string_agg(event||':'||to_role||':'||coalesce(lead::text,'-')||':'||(closed_at IS NOT NULL)::text,',' ORDER BY id)
            FROM dispatch_log WHERE kind='notice' AND event IN ('conflict','lead_unavailable','lead_escalation')
            """))!;
        Assert.Equal($"conflict:lead:{l1.Id:D}:false,lead_escalation:lead:{l1.Id:D}:false", await Held());
        Finish(t3, l1.Thread);
        await Pass(s);
        Finish(t3, l1.Thread);
        await Pass(s);
        Finish(t3, l1.Thread);
        await Pass(s);
        Assert.Equal($"conflict:lead:{l1.Id:D}:false,lead_escalation:lead:{l1.Id:D}:false", await Held());
        Assert.True(t3.Threads[l1.Thread].Settled);
        Assert.Contains(t3.Threads[l1.Thread].Items, m => m.Text.Contains($"escalation {conflict:D}"));

        // Its gate ticket done, it holds no unfinished ticket: settled, it is unavailable, and the next conflict goes to the
        // orchestrator.
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work SET state='done' WHERE memory_id=@i", ("i", gate));
        var later = await s.Dispatch.Decide(Guid.NewGuid(), l2.Thread, EscalateChoice(l2.Id, "conflict", l3.Id, "DEMO we both edit the gate docs."), default);
        Assert.Equal("orchestrator", (string?)later["recipient"]);
        Assert.Contains("its thread is settled and it holds no unfinished ticket", (string?)later["why"]);
    }
}
