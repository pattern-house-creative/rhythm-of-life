using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// Supervision sees across accounts (cross-account supervision, docs/dev/dispatch.md, Proactive supervision): the orchestrator's review
// names every observed lead's tickets whatever provider account the lead runs on, an assessment takes a sampled ticket and
// peer on either account, and a lead contact names the related ticket. What stays: private and held records never enter,
// a withdrawn grant or an ended lead closes a waiting contact, and a lead a live read does not confirm is only counted.
public sealed partial class DispatchTests
{
    // Two approved tickets in two projects: the demo project's lead on acct-a (the orchestrator's account), the other
    // project's lead fixed to acct-b by its project's lead policy. Both leads observed; supervision still off.
    async Task<(Stack S, FakeT3 T3, Connection C, Guid Board, Guid First, string A, Guid Second, string B)> AcrossAccounts(string firstWords, string secondWords)
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await SupervisedConnection(s, t3, other: true);
        var (first, _, a) = await Handed(s, board, firstWords);
        var second = await Work(s, secondWords, Other);
        var project = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT project_id FROM memories WHERE id=@i", ("i", second)))!;
        var (pool, _) = await s.Dispatch.Models.Pool(s.Runtime, c, default);
        await s.Dispatch.Models.SaveRouting(await Operator(), c.Id, project, "lead",
            JsonNode.Parse("""{"source":"account:acct-b","mode":"fixed","model":"model-two"}""")!.AsObject(), pool.Revision, false, default);
        await Receipt(s, board, $"dispatch/1 {Other} +{second}");
        await Appoint(s, Other);
        await Pass(s);
        var b = (await LeadThread(second))!;
        Assert.Equal(("acct-a", "acct-b", "acct-a"), (t3.Threads[a].Provider, t3.Threads[b].Provider, t3.Threads[FakeT3.Manual].Provider));
        await s.Runtime.ObserveAll(default);
        return (s, t3, c, board, first, a, second, b);
    }

    // Review on, the orchestrator between turns, and no thread's last wake holding the next one back.
    async Task ReviewOn(Stack s, FakeT3 t3, Connection c)
    {
        await s.Store.SetSupervision(await Operator(), c.Id, true, null, null, null, default);
        Finish(t3, FakeT3.Manual);
        await NoWakeCooldown();
    }

    async Task NoWakeCooldown() => await MemoryRows.Run(fixture.Source, "UPDATE agent_actions SET created_at=now()-interval '1 hour' WHERE verb='steer'");

    async Task<Guid> GrantNow(Guid item) => (Guid)(await MemoryRows.Scalar(fixture.Source,
        "SELECT grant_id FROM work_approvals WHERE ticket=@i AND withdrawn_at IS NULL", ("i", item)))!;

    async Task WakeOnly(Stack s, Connection c, string thread) =>
        await s.Dispatch.Wake(await new Principals(fixture.Source).System(Dispatcher.PrincipalName, default), c, [], default, thread);

    [PostgresFact] public async Task SupervisionAccounts_ReviewListsTicketsOfBothAccounts_AndAnAssessmentTakesAPeerOnTheOther()
    {
        var (s, t3, c, _, first, a, second, b) = await AcrossAccounts("Tidy the herb shelf.", "Paint the shed door.");
        await ReviewOn(s, t3, c);
        await Pass(s);
        var review = Assert.Single(t3.Threads[FakeT3.Manual].Items, i => i.Text.Contains("- supervision:")).Text;
        Assert.Contains($"{Demo} {first}", review);
        Assert.Contains($"{Other} {second}", review);
        Assert.Contains("2 authorized tickets with observed leads on any account, 0 counted only", review);
        Assert.DoesNotContain("aggregate-only", review);
        Assert.DoesNotContain("herb shelf", review);
        Assert.DoesNotContain("shed door", review);
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE event='alignment'"));

        // The orchestrator, on acct-a, relates its account's ticket to the one led on acct-b, then records the acct-b ticket itself.
        long number = await Count("SELECT id FROM dispatch_log WHERE event='supervision' AND told_at IS NOT NULL");
        var ordering = await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, new JsonObject { ["op"]="assessment", ["project"]=Demo,
            ["tickets"]=new JsonArray(first.ToString()), ["review"]=number, ["finding"]="ordering", ["peer"]=second.ToString() }, default);
        Assert.Equal("ordering", (string?)ordering["finding"]);
        var healthy = await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, new JsonObject { ["op"]="assessment", ["project"]=Other,
            ["tickets"]=new JsonArray(second.ToString()), ["review"]=number, ["finding"]="healthy" }, default);
        Assert.Equal("healthy", (string?)healthy["finding"]);
        Assert.Equal(2L, await Count("SELECT count(*) FROM dispatch_log WHERE event='alignment' AND (detail->>'assessed')::boolean"));
        // A ticket the review did not sample is still refused.
        var unsampled = await Work(s, "Not in any review.");
        Assert.Contains("no longer current", await Refused(() => s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, new JsonObject { ["op"]="assessment",
            ["project"]=Demo, ["tickets"]=new JsonArray(unsampled.ToString()), ["review"]=number, ["finding"]="healthy" }, default)));

        // Each lead is told the other account's ticket.
        await NoWakeCooldown();
        await Pass(s);
        foreach (var (thread, own, other) in new[] { (a, first, second), (b, second, first) })
        {
            var contact = Assert.Single(t3.Threads[thread].Items, i => i.Text.Contains("- alignment on ticket")).Text;
            Assert.Contains(own.ToString(), contact);
            Assert.Contains($"Related approved ticket {other}", contact);
            Assert.Contains("prerequisite and release ordering", contact);
        }

        // A lead a live read does not confirm (archived since its last observation) is counted, not named.
        t3.Threads[b].Archived = true;
        Finish(t3, FakeT3.Manual);
        await NoWakeCooldown();
        var next = await s.Store.NoticeWith(c.Id, "supervision", null, "orchestrator", null, null, "Review.",
            $"fixture:{Guid.NewGuid()}", new JsonObject { ["thread"]=FakeT3.Manual, ["offset"]=0 }, default);
        await WakeOnly(s, c, FakeT3.Manual);
        var reduced = Assert.Single(t3.Threads[FakeT3.Manual].Items, i => i.Text.Contains($"Review {next}:")).Text;
        Assert.Contains($"{Demo} {first}", reduced);
        Assert.DoesNotContain($"{Other} {second}", reduced);
        Assert.Contains("1 authorized tickets with observed leads on any account, 1 counted only", reduced);
    }

    [PostgresFact] public async Task SupervisionAccounts_AnOverlapContactNamesTheOtherAccountsTicket_WhilePrivateAndHeldWorkNeverAppears()
    {
        var (s, t3, c, board, first, a, second, b) = await AcrossAccounts("Check migration 433 and the importer.", "Sequence migration 433 after the importer.");
        // Two more approved tickets, one led on each account: then one is held for review and the other made private.
        var held = await Work(s, "Repaint the gate.", Other);
        await Receipt(s, board, $"dispatch/1 {Other} +{held}");
        var mine = await Work(s, "Water the ferns.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{mine}");
        await s.Dispatch.Tick(default);
        Assert.Equal((a, b), (await LeadThread(mine), await LeadThread(held)));
        await s.Store.SetSupervision(await Operator(), c.Id, true, null, null, null, default);
        Assert.Equal(4L, await Count("SELECT count(*) FROM dispatch_supervision_work"));
        await MemoryRows.Run(fixture.Source, "UPDATE memories SET hold='instruction' WHERE id=@i", ("i", held));
        await MakeFixturePrivate(mine);
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_supervision_work WHERE item=ANY(@i)", ("i", new[] { held, mine })));
        await ReviewOn(s, t3, c);
        await Pass(s);
        foreach (var (thread, own, other) in new[] { (a, first, second), (b, second, first) })
        {
            var contact = Assert.Single(t3.Threads[thread].Items, i => i.Text.Contains("- alignment on ticket")).Text;
            Assert.Contains(own.ToString(), contact);
            Assert.Contains($"Related approved ticket {other}", contact);
            Assert.DoesNotContain("separate account", contact);
            Assert.DoesNotContain("migration 433", contact);
        }
        var review = Assert.Single(t3.Threads[FakeT3.Manual].Items, i => i.Text.Contains("- supervision:")).Text;
        Assert.Contains($"{Demo} {first}", review);
        Assert.Contains($"{Other} {second}", review);
        Assert.Contains("2 authorized tickets with observed leads on any account, 0 counted only", review);
        Assert.DoesNotContain($"{Other} {held}", review);
        Assert.DoesNotContain($" {mine} r", review);
        var sampled = (string)(await MemoryRows.Scalar(fixture.Source,
            "SELECT string_agg(s.item,',') FROM dispatch_log n, jsonb_object_keys(n.detail->'sample') s(item) WHERE n.event='supervision' AND n.told_at IS NOT NULL"))!;
        Assert.Equal(new[] { first.ToString(), second.ToString() }.Order(StringComparer.Ordinal), sampled.Split(',').Order(StringComparer.Ordinal));
    }

    [PostgresFact] public async Task SupervisionAccounts_AWithdrawnGrantOrAnEndedLeadOnTheOtherAccountClosesAWaitingContact()
    {
        var (s, t3, c, board, first, a, second, b) = await AcrossAccounts("Sweep the porch.", "Oil the hinges.");
        var third = await Work(s, "Hang the lantern.", Other);
        await Receipt(s, board, $"dispatch/1 {Other} +{third}");
        await s.Dispatch.Tick(default);
        Assert.Equal(b, await LeadThread(third));
        await ReviewOn(s, t3, c);
        await Pass(s);
        var (leadA, leadB) = ((await LeadOf(first))!.Value, (await LeadOf(second))!.Value);
        var grants = new Dictionary<Guid, Guid> { [first] = await GrantNow(first), [second] = await GrantNow(second), [third] = await GrantNow(third) };
        // A contact as an assessment records one, waiting for its lead: told to one lead, naming a ticket led on the other account.
        async Task<long> Waiting(Guid ticket, Guid lead, Guid peer, Guid peerLead) =>
            (await s.Store.NoticeWith(c.Id, "alignment", ticket, "lead", lead, await Rev(ticket), "Compare prerequisite and release ordering.",
                $"fixture:{Guid.NewGuid()}", new JsonObject { ["finding"]="ordering", ["assessed"]=true, ["grant"]=grants[ticket].ToString(),
                    ["peer"]=peer.ToString(), ["peerGrant"]=grants[peer].ToString(), ["peerLead"]=peerLead.ToString() }, default))!.Value;
        async Task<bool> ClosedUntold(long id) => await Count("SELECT count(*) FROM dispatch_log WHERE id=@id AND closed_at IS NOT NULL AND told_at IS NULL", ("id", id)) == 1;

        // While both grants and leads hold, it is told and names the acct-b ticket.
        await Waiting(first, leadA, third, leadB);
        await NoWakeCooldown();
        await WakeOnly(s, c, a);
        Assert.Contains(t3.Threads[a].Items, i => i.Text.Contains($"Related approved ticket {third}"));

        // The acct-b ticket's grant is withdrawn while a contact naming it waits for lead a: it is closed, never told.
        var withdrawn = await Waiting(first, leadA, second, leadB);
        await Receipt(s, board, $"dispatch/1 {Other} -{second}");
        await s.Dispatch.Tick(default);
        Assert.Null(await LeadOf(second));
        var before = t3.Threads[a].Items.Count;
        await NoWakeCooldown();
        await WakeOnly(s, c, a);
        Assert.True(await ClosedUntold(withdrawn));
        Assert.DoesNotContain(t3.Threads[a].Items.Skip(before), i => i.Text.Contains(second.ToString()));

        // The acct-a lead ends while a contact naming its ticket waits for the acct-b lead: it is closed, never told.
        var ended = await Waiting(third, leadB, first, leadA);
        await s.Store.EndLead(await Operator(), leadA, "Fixture ownership ended.", default);
        before = t3.Threads[b].Items.Count;
        await NoWakeCooldown();
        await WakeOnly(s, c, b);
        Assert.True(await ClosedUntold(ended));
        Assert.DoesNotContain(t3.Threads[b].Items.Skip(before), i => i.Text.Contains($"Related approved ticket {first}"));
    }
}
