using System.Text.Json.Nodes;
using Knowledge;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// Approved tickets that wait on other tickets go to their prerequisites' lead with them (docs/dev/dispatch.md, Tickets that
// wait on others; migration 121): the request names them behind the tickets it asks a lead for, the lead that takes the
// batch is handed them too and its brief names each with what it waits on, no second lead is launched for them, and when
// the last of what one waits on is finished, the same pass wakes its lead with the target its workers run on and its claim
// is taken. One that waits on a ticket nobody approved, or on two leads' work, waits as before. Every project, thread and
// ticket is made up.
public sealed partial class DispatchTests
{
    async Task DependsOn(Stack s, Guid item, Guid on) =>
        await new MemoryStore(fixture.Source).Link(s.House, item, on, MemoryWork.DependsOn, null, MemoryLogins.Mcp, default, work: true);

    async Task<MemoryWorkGrant> Grant(Stack s, Guid item) => await new MemoryStore(fixture.Source).WorkGrant(s.House, item, default);

    async Task<long> Untold(Guid lead) => await Count(
        "SELECT count(*) FROM dispatch_log WHERE kind='notice' AND lead=@l AND told_at IS NULL AND closed_at IS NULL", ("l", lead));

    async Task<IReadOnlyList<(string Event, string Role, bool Told, bool Closed)>> NoticesOf(Guid item, string @event) =>
        [.. (await Notices(item)).Where(n => n.Event == @event)];

    // A ticket worked and verified through dispatch as a lead does it: its worker's claim and closing report, then the lead's
    // own verifying claim and its verification, which makes it Done where the project ships on its own.
    async Task Verified(Stack s, Guid item, Guid grant, string branch)
    {
        var worked = await Claim(s, item, grant, worker: "demo-worker", branch: branch);
        await WorkReports.Report(fixture.Source, s.House, item, worked.Claimed!.Id, await Rev(item), "closing", new JsonObject { ["outcome"] = "DEMO: done." });
        var verifying = await Claim(s, item, grant, worker: "demo-lead", target: "beta", branch: branch);
        var words = (string)(await MemoryRows.Scalar(fixture.Source, "SELECT content FROM memories WHERE id=@i", ("i", item)))!;
        var verified = await WorkReports.Report(fixture.Source, s.House, item, verifying.Claimed!.Id, await Rev(item), "receipt", new JsonObject
        {
            ["outcome"] = "DEMO: looked at it.", ["verified"] = new JsonObject { ["criterion"] = words, ["evidence"] = "DEMO: looked at it." },
        });
        Assert.Equal("done", (string?)verified["tickets"]![0]!["state"]);
    }

    // The case of 30 November: four tickets in one Good to go, A and B free, C waiting on B, D waiting on A and B. The
    // orchestrator's request names A and B, and C and D behind them; its appointment for A and B hands all four to the
    // lead; the launch brief names A and B with their worker target and C and D with what each waits on; no second lead
    // and no second request, whatever the passes. A's Done starts nothing (C and D still wait on B). B's Done: in that same
    // pass the lead stays open, is woken with C's and D's worker target, and their claims are taken. After every change,
    // two more passes move nothing.
    [PostgresFact] public async Task Waiting_FourApprovedTogether_TwoWaitOnTheOtherTwo_OneLeadKnowsAllFour_AndStartsEachWhenItsWaitEnds()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, true);
        var a = await Work(s, "Lay the garden path.");
        var b = await Work(s, "Build the garden gate.");
        var c = await Work(s, "Hang the gate.");
        var d = await Work(s, "Edge the path and paint the gate.");
        await DependsOn(s, c, b);
        await DependsOn(s, d, a);
        await DependsOn(s, d, b);
        var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{a} +{b} +{c} +{d}");
        foreach (var t in new[] { a, b, c, d }) Assert.Equal(grant, await s.Store.CurrentGrant(t, default));

        // No lead yet: one request to the orchestrator, naming A and B, and C and D behind them with what each waits on.
        await Pass(s);
        await Pass(s);
        Assert.Equal(1L, await Requests());
        var asked = t3.Threads[FakeT3.Manual].Items[^1].Text;
        Assert.Contains($"approved tickets wait for a lead: {a:D} (approval {grant:D}), {b:D} (approval {grant:D}).", asked);
        Assert.Contains($"Approved with them and waiting on them, so they go to the same lead and start once what they wait on is finished: {c:D} (waits on {b:D}), {d:D} (waits on {a:D}, {b:D}).", asked);
        foreach (var t in new[] { c, d }) Assert.Equal(("waiting", (string?)null), ((await Grant(s, t)).Dispatched, (await Grant(s, t)).Lead));
        await TwoMorePasses(s, Snapshot);

        // The orchestrator appoints a lead for the two it was asked about: the two that wait on them go to it too.
        var appointed = await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, new JsonObject
        {
            ["project"] = Demo, ["op"] = "appoint", ["title"] = "Garden path lead", ["baseRef"] = "main", ["reason"] = "DEMO one lead for the path and the gate.",
            ["tickets"] = new JsonArray(a.ToString("D"), b.ToString("D")),
        }, default);
        var lead = (Guid)appointed["lead"]!;
        Assert.Equal(new[] { a, b, c, d }.Order(), appointed["tickets"]!.AsArray().Select(t => (Guid)t!).Order());
        Assert.Equal(new[] { c, d }.Order(), appointed["waiting"]!.AsArray().Select(t => (Guid)t!).Order());
        foreach (var t in new[] { a, b, c, d }) Assert.Equal(lead, await LeadOf(t));

        // The pass launches it: its brief names A and B with their worker target, and C and D with what each waits on.
        await Pass(s);
        Assert.Single(t3.Launches);
        var brief = (string)t3.Launches[0]["message"]!;
        Assert.Contains($"- Ticket {a:D}, approval {grant:D}.", brief);
        Assert.Contains($"- Ticket {b:D}, approval {grant:D}.", brief);
        Assert.Contains("providerInstanceId", brief);
        Assert.Contains(Dispatcher.WaitingIntro, brief);
        Assert.Contains($"- Ticket {c:D}, approval {grant:D}: waits on {b:D}.", brief);
        Assert.Contains($"- Ticket {d:D}, approval {grant:D}: waits on {a:D}, {b:D}.", brief);
        Assert.DoesNotContain($"- Ticket {c:D}, approval {grant:D}.", brief);
        var leadThread = (await LeadThread(a))!;
        foreach (var t in new[] { a, b, c, d })
        {
            var g = await Grant(s, t);
            Assert.Equal((grant, true, leadThread, "handed"), (g.Grant, g.InForce, g.Lead, g.Dispatched));
        }
        Assert.Equal(0L, await Untold(lead));
        Assert.Equal((1L, 1L), (await Leads(), await Requests()));
        Assert.All(await Notices(), n => Assert.True(n.Event != "request" || n.Closed));
        await TwoMorePasses(s, Snapshot);
        Assert.Single(t3.Launches);

        // A claim on a ticket that still waits is refused, as before.
        Assert.Contains("waits on other work", await Refused(() => Claim(s, c, grant, branch: "t3/demo-hang")));

        // A is done: D still waits on B, so the lead is told nothing of C or D, and nothing else moves.
        Finish(t3, leadThread);
        await Verified(s, a, grant, "t3/demo-path");
        await Pass(s);
        Assert.Equal("running", await LeadState(lead));
        foreach (var t in new[] { c, d }) Assert.Empty(await NoticesOf(t, "unblocked"));
        await TwoMorePasses(s, Snapshot);
        Assert.Equal((1L, 1L), (await Leads(), await Requests()));

        // B is done: in that same pass the lead stays open, is woken with C's and D's worker target, and can claim them.
        Finish(t3, leadThread);
        var said = t3.Threads[leadThread].Items.Count;
        await Verified(s, b, grant, "t3/demo-gate");
        await Pass(s);
        Assert.Equal("running", await LeadState(lead));
        Assert.Equal((1L, 1L), (await Leads(), await Requests()));
        Assert.Single(t3.Launches);
        foreach (var t in new[] { c, d })
        {
            var unblocked = await NoticesOf(t, "unblocked");
            Assert.Single(unblocked);
            Assert.True(unblocked[0].Told && unblocked[0].Role == "lead");
        }
        Assert.True(t3.Threads[leadThread].Items.Count > said, "the lead was not woken");
        var woken = t3.Threads[leadThread].Items[^1].Text;
        var target = await WorkerTarget(s, c);
        foreach (var t in new[] { c, d })
            Assert.Contains($"- unblocked on ticket {t:D} at revision {await Rev(t)}: what it waited on is finished, so it can start now (approval {grant:D}). You decide when to start each ticket and how it fits with your current work. Its workers run on {target.Name}: target ",
                woken);
        Assert.DoesNotContain(Dispatcher.WaitingIntro, woken);
        await TwoMorePasses(s, Snapshot);
        Assert.Equal(1, t3.Threads[leadThread].Items.Count - said);
        await Claim(s, c, grant, worker: "gate-hanger", target: target.Name, branch: "t3/demo-hang");
        await Claim(s, d, grant, worker: "painter", target: target.Name, branch: "t3/demo-paint");
        Assert.Equal(("active", "active"), (await State(c), await State(d)));
        await TwoMorePasses(s, Snapshot);
        Assert.Equal((1L, 1L), (await Leads(), await Requests()));
    }

    // A ticket approved later that waits on a ticket a running lead holds goes to that lead at the next pass: no new lead, no
    // request; its arrival names what it waits on, and its approval is marked (migration 121), so when what it waits on is
    // finished the lead, which held nothing else, stays open and is told it can start.
    [PostgresFact] public async Task Waiting_ApprovedLater_GoesToTheLeadThatHoldsWhatItWaitsOn()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, _, leadThread) = await Handed(s, board, "Dig the pond.");
        var lead = (await LeadOf(item))!.Value;
        var run = t3.Threads[leadThread].Runs[^1].Id;
        await Pass(s);
        var later = await Work(s, "Stock the pond.");
        await DependsOn(s, later, item);
        var laterGrant = await Receipt(s, board, $"dispatch/1 {Demo} +{later}");
        var (leads, requests) = (await Leads(), await Requests());
        // Admission hands it at the end of a pass. Its blocked arrival reaches the active turn on the next pass.
        await Pass(s);
        Assert.Equal(lead, await LeadOf(later));
        await Pass(s);
        Assert.Equal((leads, requests), (await Leads(), await Requests()));
        Assert.Equal("handed", (await Grant(s, later)).Dispatched);
        var arrival = await NoticesOf(later, "arrival");
        Assert.Single(arrival);
        Assert.True(arrival[0].Told);
        Assert.Equal(run, t3.Threads[leadThread].Items[^1].Run);
        Assert.Contains($"- arrival on ticket {later:D} at revision {await Rev(later)}: {Dispatcher.BehindLine(laterGrant, [item])}", t3.Threads[leadThread].Items[^1].Text);
        Assert.NotNull(await MemoryRows.Scalar(fixture.Source, "SELECT blocked_at FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL", ("t", later)));
        await TwoMorePasses(s, Snapshot);

        // The pond is dug and the lead held nothing else: in the pass that sees it done the lead stays open and is told it
        // can start, and its claim is taken.
        await MemoryRows.Run(fixture.Source, "UPDATE dispatch_leads SET created_at=created_at-interval '30 minutes'");
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work SET state='done' WHERE memory_id=@i", ("i", item));
        await s.Runtime.Reconcile(default);
        await Pass(s);
        Assert.Equal("running", await LeadState(lead));
        Assert.Single(await NoticesOf(later, "unblocked"), n => n.Told);
        Assert.Equal(run, t3.Threads[leadThread].Items[^1].Run);
        Assert.Contains("can start now", t3.Threads[leadThread].Items[^1].Text);
        Assert.Equal((leads, requests), (await Leads(), await Requests()));
        await TwoMorePasses(s, Snapshot);
        await Claim(s, later, laterGrant, worker: "stocker", branch: "t3/demo-stock");
        Assert.Equal("active", await State(later));
    }

    // What keeps today's behaviour: a ticket that waits on one nobody approved (Good to go asks for every unfinished
    // prerequisite first or together, so the link came after its approval) is not handed and asks nothing, and once that
    // is done it is an ordinary candidate (the project's only lead takes it); one that waits on two leads' work is handed
    // to neither, and waits.
    [PostgresFact] public async Task Waiting_OnAnUnapprovedTicket_OrOnTwoLeads_WaitsAsBefore()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (first, _, _) = await Handed(s, board, "Clear the shed.");
        var lead = (await LeadOf(first))!.Value;
        var unapproved = await Work(s, "Choose the shed paint.");
        var waits = await Work(s, "Paint the shed.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{waits}");
        await DependsOn(s, waits, unapproved);
        var (leads, requests) = (await Leads(), await Requests());
        await Pass(s);
        await Pass(s);
        Assert.Null(await LeadOf(waits));
        Assert.Equal("waiting", (await Grant(s, waits)).Dispatched);
        Assert.Equal((leads, requests), (await Leads(), await Requests()));
        await TwoMorePasses(s, Snapshot);
        // Its prerequisite is done: an ordinary candidate, handed to the project's only lead.
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work SET state='done' WHERE memory_id=@i", ("i", unapproved));
        await Pass(s);
        Assert.Equal(lead, await LeadOf(waits));
        Assert.Empty(await NoticesOf(waits, "unblocked"));

        // A second lead (a split) holds one prerequisite, the first lead the other: the ticket that waits on both goes to neither.
        var seeds = await Work(s, "Sort the seeds.", tags: ["lead-scope:seeds"]);
        await Receipt(s, board, $"dispatch/1 {Demo} +{seeds}");
        var split = await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, new JsonObject
        {
            ["project"] = Demo, ["op"] = "split", ["title"] = "Seed lead", ["reason"] = "DEMO seeds ship apart.", ["scope"] = "seeds",
            ["otherOutcome"] = "DEMO the shed", ["parallelBenefit"] = "DEMO two seasons", ["tickets"] = new JsonArray(seeds.ToString("D")),
        }, default);
        Assert.Null(split["waiting"]);
        var both = await Work(s, "Plant the seeds by the shed.");
        await DependsOn(s, both, seeds);
        await DependsOn(s, both, first);
        await Receipt(s, board, $"dispatch/1 {Demo} +{both}");
        (leads, requests) = (await Leads(), await Requests());
        await Pass(s);
        Assert.Null(await LeadOf(both));
        Assert.Equal((leads, requests), (await Leads(), await Requests()));
        await TwoMorePasses(s, Snapshot);
    }

    // The ticket approved in the same minute its last prerequisite is finished (the owner's Good to go, then Close on the
    // one it waits on): the lead whose only ticket that was is not closed for having nothing left; the ticket goes to it in
    // that pass, and no lead is launched or asked for.
    [PostgresFact] public async Task Waiting_ApprovedWhileWaiting_ItsPrerequisiteDoneBeforeThePass_GoesToThatLead_WhichStaysOpen()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, true);
        var (item, grant, _) = await Handed(s, board, "Fell the dead tree.");
        var lead = (await LeadOf(item))!.Value;
        await MemoryRows.Run(fixture.Source, "UPDATE dispatch_leads SET created_at=created_at-interval '30 minutes'");
        var later = await Work(s, "Plant a new tree.");
        await DependsOn(s, later, item);
        await Receipt(s, board, $"dispatch/1 {Demo} +{later}");
        await Verified(s, item, grant, "t3/demo-fell");
        await Heard(lead);
        var (leads, requests) = (await Leads(), await Requests());
        await Pass(s);
        Assert.Equal("running", await LeadState(lead));
        Assert.Equal(lead, await LeadOf(later));
        Assert.Equal((leads, requests), (await Leads(), await Requests()));
        await TwoMorePasses(s, Snapshot);
        // Done too, and nothing waits: the lead, told of every change, closes as it always did.
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work SET state='done' WHERE memory_id=@i", ("i", later));
        await Heard(lead);
        await Pass(s);
        Assert.Equal("closed", await LeadState(lead));
        await TwoMorePasses(s, Snapshot);
    }

    // The follow rule alone: a chain follows its first link's lead; a ticket on two leads' work, or on one with no lead, or
    // whose lead does not fit it, follows none; one finished since it was approved counts while its lead is open.
    [Fact] public void Waiting_FollowRule()
    {
        Guid N() => Guid.NewGuid();
        var (l1, l2, p) = (N(), N(), N());
        var (x, y, z) = (N(), N(), N());
        DispatchStore.Unhanded Item(Guid t, Guid[] open, Guid[]? since = null, string[]? scopes = null) =>
            new(t, p, open.Length > 0, scopes ?? [], open, since ?? []);
        var (c, d, e, f, g, h) = (N(), N(), N(), N(), N(), N());
        var items = new[]
        {
            Item(d, [c]),            // waits on c, which follows l1: follows l1 (handed after c)
            Item(c, [x]),            // waits on x (l1): l1
            Item(e, [x, y]),         // l1 and l2: none
            Item(f, [z]),            // z has no lead: none
            Item(g, [x], scopes: ["seeds"]), // its scope does not fit l1: none
            Item(h, [], since: [x]), // eligible, x finished since its approval: l1
        };
        var led = new Dictionary<Guid, Guid> { [x] = l1, [y] = l2 };
        var got = DispatchStore.Follow(items, led, (i, lead) => i.Scopes.Count == 0 || lead == l2);
        Assert.Equal([(c, l1), (h, l1), (d, l1)], got.Select(r => (r.Item.Ticket, r.Lead)).ToArray());
    }
}
