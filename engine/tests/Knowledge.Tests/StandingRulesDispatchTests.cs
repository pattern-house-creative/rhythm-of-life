using System.Text.Json.Nodes;
using Knowledge;
using Knowledge.Connectors;
using Knowledge.Mcp;

namespace Knowledge.Tests;

// The standing rules for agents in dispatch (migration 145; docs/dev/dispatch.md, Standing rules): the words the owner
// applied ride word for word in a lead's brief and wakes, and in every claim and grant whatever the ticket; a change of
// them reaches the next claim; a supervision review records a breach of one (finding rule, naming its heading) and Rhythm
// tells the ticket's lead once, with the rule's words. Every rule, ticket and thread is made up.
public sealed partial class DispatchTests
{
    const string StandingWords = StandingRulesTextTests.Words;
    const string StandingChanged = "# Quick checks in the worker\nDEMO: a worker runs the quick checks only.\n\n## No paid keys\nDEMO: no agent spends pay-per-use model money.";
    const string StandingBlockText = "--- Standing rules ---\n" + StandingWords + "\n--- end of Standing rules ---\n";

    // The slot empty, and no suggestion for it waiting.
    async Task NoStandingRules() => await MemoryRows.Run(fixture.Source, """
        UPDATE memories SET capsule=NULL,capsule_slot=NULL WHERE capsule_slot='agent-rules';
        UPDATE charter_suggestions SET state='dismissed',decided_at=clock_timestamp() WHERE slot='agent-rules' AND state='waiting';
        """);

    // An AI client's words for the standing rules, through the household's login (not marked as speaking for anyone): a
    // suggestion (an offer of a new Family memory for the empty slot, or new words for the one in it) that the owner applies
    // with one tap on the app. Its memory.
    async Task<Guid> SuggestAndApply(Stack s, string words)
    {
        var store = new MemoryStore(fixture.Source);
        var current = (Guid?)await MemoryRows.Scalar(fixture.Source, "SELECT id FROM memories WHERE capsule_slot='agent-rules'");
        CharterSuggested suggested;
        if (current is { } id)
            suggested = await Assert.ThrowsAsync<CharterSuggested>(() => store.Update(s.House, id, new(words), null, MemoryLogins.Mcp, default));
        else
        {
            var made = await store.Create(s.House, new(words), MemoryLogins.Mcp, default);
            suggested = await Assert.ThrowsAsync<CharterSuggested>(() =>
                store.SetCapsule(s.House, made.Id, CapsuleSlots.Core, CapsuleSlots.AgentRules, null, MemoryLogins.Mcp, default, clients: true));
        }
        Assert.Equal(CapsuleSlots.AgentRules, suggested.Suggestion.Slot);
        Assert.NotEqual(words, (string?)await MemoryRows.Scalar(fixture.Source, "SELECT standing_rules()"));
        await new Charters(fixture.Source).Apply(s.App, suggested.Suggestion.Suggestion, "app", null, default);
        Assert.Equal(words, (string?)await MemoryRows.Scalar(fixture.Source, "SELECT standing_rules()"));
        return suggested.Suggestion.Memory;
    }

    // The owner applies the first words: the lead's brief and its next wake carry them whole, verify_grant gives them for an
    // approved ticket and for one in no dispatch, the worker's claim carries them, and once the owner applies new words the
    // next claim carries those.
    [PostgresFact] public async Task StandingRules_RideInBriefsWakesClaimsAndGrants_AndAChangeReachesTheNextClaim()
    {
        await Clean();
        await NoStandingRules();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        try
        {
            await SuggestAndApply(s, StandingWords);
            var item = await Work(s, "Plant the beans.");
            var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
            await Appoint(s, Demo);
            await s.Dispatch.Tick(default);
            var lead = (await LeadThread(item))!;
            var brief = (string)t3.Launches[^1]["message"]!;
            Assert.Contains(StandingBlockText, brief);
            Assert.Contains(item.ToString("D"), brief);

            // A second approved ticket wakes the lead: the wake carries them right after its first line and the project charter's
            // Hard rules. Read the charter rather than assume none: other tests of this class may leave one on the project.
            var second = await Work(s, "Stake the beans.");
            await Receipt(s, board, $"dispatch/1 {Demo} +{second}");
            await Pass(s);
            await Pass(s);
            var woken = Assert.Single(t3.Threads[lead].Items, i => i.Text.StartsWith("Rhythm dispatch: new notices for work you lead.", StringComparison.Ordinal)
                && i.Text.Contains(second.ToString("D"), StringComparison.Ordinal)).Text;
            var hard = (string?)await MemoryRows.Scalar(fixture.Source, "SELECT charter_hard_rules(project_id) FROM memories WHERE id=@i", ("i", second));
            Assert.StartsWith("Rhythm dispatch: new notices for work you lead. Read each ticket before acting.\n" + Dispatcher.RulesBlock(hard)
                + "The owner sets these standing rules", woken);
            Assert.Contains(StandingBlockText, woken);

            await using var tools = await HandoffTools(s);
            var granted = await tools.Ok("verify_grant", new { id = item });
            Assert.Equal(StandingWords, (string?)granted["standing_rules"]);
            // Beside the charter's Hard rules when the project has a charter, which this class's other tests may leave on it.
            Assert.Equal(hard, (string?)granted["hard_rules"]);
            // A ticket in no dispatch is given them too.
            var plain = await Work(s, "Coil the hose.", state: "backlog");
            Assert.Equal(StandingWords, (string?)(await tools.Ok("verify_grant", new { id = plain }))["standing_rules"]);

            var target = await WorkerTarget(s, item);
            Delegate(t3, lead, "t3/bean-lane", target.Instance, target.Model);
            await s.Runtime.ObserveAll(default);
            JsonObject ClaimArgs(int revision) => new()
            {
                ["id"] = item, ["expected_revision"] = revision, ["label"] = Label(grant, "bean-planter", target.Name), ["branch"] = "t3/bean-lane",
            };
            var claimed = await tools.Ok("claim_work", ClaimArgs(await Rev(item)));
            Assert.Equal(StandingWords, (string?)claimed["standing_rules"]);
            Assert.Contains(MemoryTools.StandingRulesWords, (string)claimed["message"]!);
            Assert.Equal("active", await State(item));

            // The owner applies new words; the worker lets the claim go and claims again: the new claim carries the new words.
            await SuggestAndApply(s, StandingChanged);
            await tools.Ok("release_work", new { id = item, claim_id = (string)claimed["claim"]!["id"]! });
            var again = await tools.Ok("claim_work", ClaimArgs(await Rev(item)));
            Assert.Equal(StandingChanged, (string?)again["standing_rules"]);
            Assert.Equal(StandingChanged, (string?)(await tools.Ok("verify_grant", new { id = item }))["standing_rules"]);
        }
        finally { await NoStandingRules(); }
    }

    // A review lists the standing rules by heading; a rule finding naming one (whatever its case) is stored, its alignment
    // notice keeps the rule, and the ticket's lead is told once with the rule's words; the same finding again tells it
    // nothing new. A heading the words don't hold, a rule finding with no rule, a rule on another finding and a rule finding
    // with no standing rules set are refused.
    [PostgresFact] public async Task StandingRules_ARuleFinding_IsStored_AndItsLeadIsToldOnceWithTheRulesWords()
    {
        await Clean();
        await NoStandingRules();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await SupervisedConnection(s, t3);
        try
        {
            await SuggestAndApply(s, StandingWords);
            var (item, _, lead) = await Handed(s, board, "Turn the compost.");
            await s.Store.SetSupervision(await Operator(), c.Id, true, null, null, null, default);
            Finish(t3, FakeT3.Manual);
            t3.Threads[FakeT3.Manual].Provider = t3.Threads[lead].Provider;
            t3.Threads[FakeT3.Manual].Model = t3.Threads[lead].Model;
            await MemoryRows.Run(fixture.Source, "UPDATE agent_actions SET created_at=now()-interval '1 hour' WHERE verb='steer'");
            await Pass(s);
            var asked = Assert.Single(t3.Threads[FakeT3.Manual].Items, x => x.Text.Contains("- supervision:")).Text;
            Assert.Contains("rule breaches", asked);
            Assert.Contains("The standing rules by heading: \"Quick checks in the worker\", \"No paid keys\".", asked);
            long review = await Count("SELECT id FROM dispatch_log WHERE event='supervision' AND told_at IS NOT NULL");
            JsonObject Assessment(string finding, string? rule) => new()
            {
                ["op"] = "assessment", ["project"] = Demo, ["tickets"] = new JsonArray(item.ToString()), ["review"] = review, ["finding"] = finding,
                ["rule"] = rule is null ? null : JsonValue.Create(rule),
            };
            JsonObject Without(JsonObject o) { foreach (var k in o.Where(p => p.Value is null).Select(p => p.Key).ToList()) o.Remove(k); return o; }

            Assert.Contains("No standing rule has that heading. Name one of these, word for word: \"Quick checks in the worker\", \"No paid keys\".",
                await Refused(() => s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, Without(Assessment("rule", "No unpaid keys")), default)));
            Assert.Contains("A rule finding names the standing rule the work breaks",
                await Refused(() => s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, Without(Assessment("rule", null)), default)));
            Assert.Contains("Only a rule finding names a rule.",
                await Refused(() => s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, Without(Assessment("plan", "No paid keys")), default)));
            Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE event='alignment'"));

            var recorded = await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, Without(Assessment("rule", "no paid keys")), default);
            Assert.Equal(("rule", "No paid keys"), ((string?)recorded["finding"], (string?)recorded["rule"]));
            Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='decision' AND event='assessment' AND result->>'rule'='No paid keys'"));
            Assert.Equal(1L, await Count("""
                SELECT count(*) FROM dispatch_log WHERE event='alignment' AND ticket=@i AND detail->>'finding'='rule' AND detail->>'rule'='No paid keys'
                  AND detail->>'ruleWords'=@w
                """, ("i", item), ("w", "## No paid keys:\nDEMO: no agent spends pay-per-use model money.")));
            // The same rule found again keeps one notice, so the lead is told once.
            Assert.Equal("No paid keys", (string?)(await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, Without(Assessment("rule", "No paid keys")), default))["rule"]);
            Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE event='alignment'"));
            await MemoryRows.Run(fixture.Source, "UPDATE agent_actions SET created_at=now()-interval '1 hour' WHERE verb='steer'");
            await Pass(s);
            var told = Assert.Single(t3.Threads[lead].Items, i => i.Text.Contains("- alignment on ticket")).Text;
            Assert.Contains(item.ToString(), told);
            Assert.Contains("breaks the owner's standing rule \"No paid keys\"", told);
            Assert.Contains("--- Standing rule ---\n## No paid keys:\nDEMO: no agent spends pay-per-use model money.\n--- end of Standing rule ---", told);
            Assert.DoesNotContain("Turn the compost.", told);

            await MemoryRows.Run(fixture.Source, "UPDATE agent_actions SET created_at=now()-interval '1 hour' WHERE verb='steer'");
            await Pass(s);
            Assert.Single(t3.Threads[lead].Items, i => i.Text.Contains("- alignment on ticket"));

            // With no standing rules set, no rule finding can be recorded.
            await NoStandingRules();
            Assert.Contains("No standing rules for agents are set, so no rule finding can be recorded",
                await Refused(() => s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, Without(Assessment("rule", "No paid keys")), default)));
        }
        finally { await NoStandingRules(); }
    }
}
