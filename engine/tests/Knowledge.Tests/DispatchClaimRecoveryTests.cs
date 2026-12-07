using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// Recovering a claim (migration 138; docs/dev/dispatch.md, Recovering a claim), scopes on throughout. The case it was built
// for: a lead's own thread claims its Household ticket under its own name before any worker was bound to it, on its first
// provider through that provider's Rhythm login. The thread then runs on another provider, through another login, and no
// longer holds the claim's id; dispatch renews the claim while the lead runs, so it never lapses, the lead's claim is
// refused and nobody can report. The lead ends it in its own name (dispatch_handoff op recover, checked in T3 as its own
// call), binds itself and claims and reports again. A claim a live worker holds is never ended this way. Each test sets up
// household memberships and an engine login of its own, so the class has its own database.
[Collection(SharedStateCollection.Name)]
public sealed class DispatchClaimRecoveryTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    [PostgresFact]
    public async Task Recovery_TheLeadEndsItsOwnEarlierSessionsClaimAfterAProviderChange_ThenClaimsAndReports()
    {
        using var dispatch = new DispatchTests(fixture);
        await dispatch.CheckClaimRecovery();
    }

    [PostgresFact]
    public async Task Recovery_NeverEndsAClaimALiveWorkerMayHold_AndEndsOneOnlyOnceNothingWorksIt()
    {
        using var dispatch = new DispatchTests(fixture);
        await dispatch.CheckLiveClaimKept();
    }
}

public sealed partial class DispatchTests
{
    // A dispatched Household ticket by a person, handed to the demo project's lead, with scopes on: the stack, the engine's
    // own login, the ticket, its grant, the lead's thread and the lead's id.
    async Task<(Stack S, TestLogin Login, Database Database, Guid Ticket, Guid Grant, string Lead, Guid LeadId, Connection C)> Recoverable(FakeT3 t3, string words)
    {
        await Clean();
        var login = await TestLogin.Make(fixture.Source, fixture.Name);
        var database = new Database(login.Source);
        var s = await Start(t3, database: database);
        var (c, board) = await Pooled(s, t3);
        var author = await Scoped.Principal(fixture.Source, "recovery-author-" + Guid.NewGuid().ToString("N")[..6], "harness", "alex");
        var ticket = await Work(s with { House = author }, words);
        var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{ticket}");
        await Appoint(s, Demo);
        await s.Dispatch.Tick(default);
        await Scoped.Members(fixture.Source, "alex", "sam");
        await Scoped.Mode(fixture.Source, "on");
        return (s, login, database, ticket, grant, (await LeadThread(ticket))!, (await LeadOf(ticket))!.Value, c);
    }

    static JsonObject ClaimArgs(Guid ticket, int revision, string label, string branch) => new()
    {
        ["id"] = ticket, ["expected_revision"] = revision, ["label"] = label, ["branch"] = branch,
    };

    // T3 shows `thread`'s own claim_work call with Rhythm's answer, and the next pass finds the claim's thread.
    async Task Shows(Stack s, FakeT3 t3, string thread, JsonObject args, JsonObject answer, bool codex = false)
    {
        t3.Threads[thread].ToolActivity.Add(FakeT3.RhythmCall(t3, thread, "claim_work", args, answer, codex));
        t3.Threads[thread].Updated = DateTimeOffset.UtcNow;
        await Pass(s);
    }

    // The lead's op recover through dispatch_handoff: first unconfirmed (nothing moves), then from its own thread.
    static async Task<JsonObject> Recover(MemoryToolClient tools, FakeT3 t3, string lead, Guid leadId, Guid ticket, Guid grant, string reason)
    {
        var decision = Guid.NewGuid();
        var choice = new JsonObject
        {
            ["op"] = "recover", ["project"] = Demo, ["lead"] = leadId, ["tickets"] = new JsonArray(ticket), ["grant"] = grant, ["reason"] = reason,
        }.ToJsonString();
        Assert.Equal(false, (bool?)(await Handoff(tools, decision, choice))["sourceConfirmed"]);
        t3.Threads[lead].ToolActivity.Add(RecordedCall(t3, lead, decision, choice));
        return await Handoff(tools, decision, choice);
    }

    static async Task<string> RecoverRefused(MemoryToolClient tools, FakeT3 t3, string lead, Guid leadId, Guid ticket, Guid grant, string reason)
    {
        var decision = Guid.NewGuid();
        var choice = new JsonObject
        {
            ["op"] = "recover", ["project"] = Demo, ["lead"] = leadId, ["tickets"] = new JsonArray(ticket), ["grant"] = grant, ["reason"] = reason,
        }.ToJsonString();
        t3.Threads[lead].ToolActivity.Add(RecordedCall(t3, lead, decision, choice));
        var r = await tools.Raw("dispatch_handoff", new Dictionary<string, object?> { ["decisionId"] = decision.ToString("D"), ["choice"] = choice });
        Assert.True(r.IsError == true, MemoryToolClient.Text(r));
        return MemoryToolClient.Text(r);
    }

    // What a ticket's work and claim are now: revision, state, assignee, the live claim's label (none: empty), its events.
    async Task<string> Snapshot(Guid ticket) => (string)(await MemoryRows.Scalar(fixture.Source, """
        SELECT m.revision||'|'||w.state||'|'||coalesce(w.assignee_label,'')||'|'||coalesce((SELECT c.label||'@'||c.claim_id FROM memory_work_claims c
          WHERE c.memory_id=m.id AND c.expires_at>now()),'')||'|'||(SELECT count(*) FROM memory_events e WHERE e.memory_id=m.id)
        FROM memories m JOIN memory_work w ON w.memory_id=m.id WHERE m.id=@t
        """, ("t", ticket)))!;

    internal async Task CheckClaimRecovery()
    {
        var t3 = new FakeT3();
        var (s, login, database, ticket, grant, lead, leadId, c) = await Recoverable(t3, "Run the family drill.");
        await using var owned = login;
        try
        {
            const string branch = "t3/family-drill";
            // Before any binding, on its first provider through its first login (one speaking for the ticket's author, so it
            // may change the ticket without an assignment): the lead claims under its own name.
            var firstLogin = await Scoped.Principal(fixture.Source, "recovery-first-" + Guid.NewGuid().ToString("N")[..6], "harness", "alex");
            await using var first = await HandoffTools(s with { House = firstLogin }, database);
            var oldLabel = Label(grant, "drill-lead", "alpha");
            var oldArgs = ClaimArgs(ticket, await Rev(ticket), oldLabel, branch);
            var taken = await first.Ok("claim_work", oldArgs);
            var oldClaim = (Guid)taken["claim"]!["id"]!;
            await Shows(s, t3, lead, oldArgs, taken, codex: true);
            Assert.Equal(lead, await MemoryRows.Scalar(fixture.Source, "SELECT thread FROM dispatch_claim_threads WHERE claim_id=@c", ("c", oldClaim)));
            Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_work_bindings"));

            // The thread runs on another provider now, through another Rhythm login, and holds no claim id.
            var moved = $"run-{Guid.NewGuid():N}";
            var thread = t3.Threads[lead];
            thread.Provider = "acct-b"; thread.Model = "model-two"; thread.Status = "running"; thread.Updated = DateTimeOffset.UtcNow;
            thread.Runs.Add((moved, "running", null));
            t3.RunTargets[moved] = ("acct-b", "model-two");
            // The original provider reached its limit. The new run can take the ticket on
            // the second eligible account, including at the later source-confirmed rebind.
            await s.Dispatch.Models.Limit(c.Id, "acct-a", "model-one", null, DateTimeOffset.UtcNow.AddHours(2),
                "owner", 0, null, null, "owner", s.App, default);
            var second = await Scoped.Principal(fixture.Source, "recovery-second-" + Guid.NewGuid().ToString("N")[..6], "harness", "alex");
            await using var tools = await HandoffTools(s with { House = second }, database);

            // The fault: while the lead runs, every pass renews the claim it can no longer use.
            await MemoryRows.Run(fixture.Source, "UPDATE memory_work_claims SET expires_at=now()+interval '10 minutes' WHERE memory_id=@t", ("t", ticket));
            await Pass(s);
            Assert.Equal(1L, await Count("SELECT count(*) FROM memory_work_claims WHERE memory_id=@t AND claim_id=@c AND expires_at>now()+interval '60 minutes'",
                ("t", ticket), ("c", oldClaim)));

            // Its claim refuses the lead's own new claim; under the grant in force the refusal says how the lead recovers it.
            var newLabel = Label(grant, "drill-lead", "beta");
            var refused = await tools.Refused("claim_work", ClaimArgs(ticket, await Rev(ticket), newLabel, branch));
            Assert.Equal("claimed", (string?)refused["code"]);
            var words = (string)refused["error"]!;
            Assert.Contains($"This work item is claimed by {oldLabel} until ", words);
            Assert.Contains("the lead's own thread took that claim in an earlier session", words);
            Assert.Contains("dispatch_handoff op recover (project, lead, tickets: [this ticket], grant, reason)", words);
            // Any other caller gets today's words: another label, or none.
            foreach (var other in new JsonObject[]
            {
                ClaimArgs(ticket, await Rev(ticket), Label(Guid.NewGuid(), "drill-lead", "beta"), branch),
                ClaimArgs(ticket, await Rev(ticket), "DEMO session - agent", branch),
                new() { ["id"] = ticket, ["expected_revision"] = await Rev(ticket) },
            })
            {
                var plain = (string)(await tools.Refused("claim_work", other))["error"]!;
                Assert.Contains("pick another, or ask its holder; a person can release the claim from the app", plain);
                Assert.DoesNotContain("recover", plain);
            }

            // Through a household login that may change the ticket only under an assignment, the claim is forbidden and the
            // lead is to assign; the assignment, refused while the claim lives, names the op that ends it.
            await using var household = await HandoffTools(s, database);
            var forbidden = await household.Refused("claim_work", ClaimArgs(ticket, await Rev(ticket), newLabel, branch));
            Assert.Equal("forbidden", (string?)forbidden["code"]);
            Assert.Contains("assign your thread with dispatch_handoff op assign", (string)forbidden["error"]!);
            var early = Guid.NewGuid();
            var assignEarly = new JsonObject
            {
                ["op"] = "assign", ["project"] = Demo, ["lead"] = leadId, ["tickets"] = new JsonArray(ticket), ["grant"] = grant, ["thread"] = lead, ["target"] = "beta",
            }.ToJsonString();
            t3.Threads[lead].ToolActivity.Add(RecordedCall(t3, lead, early, assignEarly));
            var notYet = await tools.Raw("dispatch_handoff", new Dictionary<string, object?> { ["decisionId"] = early.ToString("D"), ["choice"] = assignEarly });
            Assert.True(notYet.IsError == true, MemoryToolClient.Text(notYet));
            Assert.Contains("A claim no live thread can use holds it: end it first with op recover", MemoryToolClient.Text(notYet));

            // Recovery: unconfirmed, nothing moves; confirmed from the lead's own thread, the claim ends in its name.
            var before = await Snapshot(ticket);
            const string reason = "DEMO my earlier session took this claim; I run on another provider now.";
            var recovered = await Recover(tools, t3, lead, leadId, ticket, grant, reason);
            Assert.Equal(true, (bool?)recovered["sourceConfirmed"]);
            Assert.Equal(Dispatcher.RecoveredWords, (string?)recovered["status"]);
            var ended = recovered["ended"]!.AsObject();
            Assert.Equal((oldLabel, "lead", lead), ((string?)ended["label"], (string?)ended["how"], (string?)ended["holder"]));
            Assert.DoesNotContain(oldClaim.ToString(), recovered.ToJsonString());
            // No claim; still Active in its lane under the same approval and lead; the ended worker's name is off it.
            Assert.Equal(0L, await Count("SELECT count(*) FROM memory_work_claims WHERE memory_id=@t", ("t", ticket)));
            Assert.Equal("active|", (string)(await MemoryRows.Scalar(fixture.Source,
                "SELECT state||'|'||coalesce(assignee_label,'') FROM memory_work WHERE memory_id=@t", ("t", ticket)))!);
            Assert.Equal((grant, leadId), ((Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT grant_id FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL", ("t", ticket)))!,
                (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT lead FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL", ("t", ticket)))!));
            Assert.Equal(1L, await Count("SELECT count(*) FROM work_lanes WHERE state='open' AND branch=@b AND @t=ANY(tickets)", ("b", branch), ("t", ticket)));
            Assert.Equal(int.Parse(before.Split('|')[0]) + 1, await Rev(ticket));
            // History: who, when, why and the claim it ended, as the dispatch job, and the worker's name taken off.
            Assert.Equal(1L, await Count("""
                SELECT count(*) FROM memory_events WHERE memory_id=@t AND event='work_released' AND channel='system' AND job='dispatch' AND principal_id IS NULL
                  AND detail->>'cause'='recovered' AND detail->>'label'=@l AND detail->>'lead'=@lead AND detail->>'thread'=@thread AND detail->>'how'='lead'
                  AND detail->>'reason'=@r AND detail ? 'claimedAt' AND NOT detail::text LIKE '%'||@c||'%'
                """, ("t", ticket), ("l", oldLabel), ("lead", leadId.ToString()), ("thread", lead), ("r", reason), ("c", oldClaim.ToString())));
            Assert.Equal(1L, await Count("""
                SELECT count(*) FROM memory_events WHERE memory_id=@t AND event='work_changed' AND detail->>'action'='recover'
                  AND detail->'from'->'assignee'->>'name'='drill-lead' AND NOT detail->'to' ? 'assignee' AND detail->'fields'=jsonb_build_array('assignee')
                """, ("t", ticket)));
            // Dispatch's log: the lead's decision, its reason and the claim it ended, never the claim's id.
            Assert.Equal(1L, await Count("""
                SELECT count(*) FROM dispatch_log WHERE kind='decision' AND event='recover' AND actor=@lead AND choice->>'reason'=@r
                  AND result->'ended'->>'label'=@l AND NOT result::text LIKE '%'||@c||'%'
                """, ("lead", lead), ("r", reason), ("l", oldLabel), ("c", oldClaim.ToString())));

            // One more pass: nothing else moves, and nothing is told the lead (it ended the claim itself).
            var after = await Snapshot(ticket);
            var notices = await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND ticket=@t", ("t", ticket));
            await Pass(s);
            Assert.Equal(after, await Snapshot(ticket));
            Assert.Equal(notices, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND ticket=@t", ("t", ticket)));

            // The binding takes over: the lead binds itself, claims with its proof under its own new name, and reports.
            var decision = Guid.NewGuid();
            var assign = new JsonObject
            {
                ["op"] = "assign", ["project"] = Demo, ["lead"] = leadId, ["tickets"] = new JsonArray(ticket), ["grant"] = grant, ["thread"] = lead, ["target"] = "beta",
            }.ToJsonString();
            t3.Threads[lead].ToolActivity.Add(RecordedCall(t3, lead, decision, assign));
            Assert.Equal(true, (bool?)(await Handoff(tools, decision, assign))["sourceConfirmed"]);
            async Task<JsonObject> Confirm(string tool, JsonObject args)
            {
                var asked = await tools.Ok(tool, args);
                Assert.Equal("confirm_work", (string?)asked["status"]);
                var confirm = (JsonObject)args.DeepClone();
                confirm["dispatch_proof"] = asked["dispatch_proof"]!.DeepClone();
                var pending = await tools.Ok(tool, confirm);
                Assert.Equal("awaiting_source", (string?)pending["status"]);
                t3.Threads[lead].ToolActivity.Add(FakeT3.RhythmCall(t3, lead, tool, confirm, pending));
                return await tools.Ok(tool, confirm);
            }
            var claimed = await Confirm("claim_work", ClaimArgs(ticket, await Rev(ticket), Label(grant, "drill-lead-2", "beta"), branch));
            var claim = (Guid)claimed["claim"]!["id"]!;
            Assert.NotEqual(oldClaim, claim);
            Assert.Equal(second, await MemoryRows.Scalar(fixture.Source, "SELECT claimed_by FROM memory_work_claims WHERE claim_id=@c", ("c", claim)));
            var receipt = await Confirm("report_work", new JsonObject
            {
                ["report_id"] = Guid.NewGuid(), ["ticket"] = ticket, ["claim_id"] = claim, ["expected_revision"] = (int)claimed["revision"]!,
                ["kind"] = "receipt", ["outcome"] = "DEMO the drill's readback is recorded.",
            });
            Assert.Equal(second, await MemoryRows.Scalar(fixture.Source, "SELECT principal_id FROM work_receipts WHERE report=@r", ("r", (Guid)receipt["report_id"]!)));
            // The ended claim's id holds nothing any more.
            Assert.Equal(0L, await Count("SELECT count(*) FROM memory_work_claims WHERE claim_id=@c", ("c", oldClaim)));
        }
        finally { await Scoped.Mode(fixture.Source, "off"); }
    }

    internal async Task CheckLiveClaimKept()
    {
        var t3 = new FakeT3();
        var (s, login, database, ticket, grant, lead, leadId, _) = await Recoverable(t3, "Mend the fence.");
        await using var owned = login;
        try
        {
            const string branch = "t3/fence";
            var person = await Scoped.Principal(fixture.Source, "recovery-fence-" + Guid.NewGuid().ToString("N")[..6], "harness", "alex");
            await using var tools = await HandoffTools(s with { House = person }, database);
            // A worker the lead started, still running, claims the ticket under its own name; the engine finds its thread.
            var worker = Delegate(t3, lead, branch);
            await s.Runtime.ObserveAll(default);
            var label = Label(grant, "fence-worker", "alpha");
            var args = ClaimArgs(ticket, await Rev(ticket), label, branch);
            var taken = await tools.Ok("claim_work", args);
            var claim = (Guid)taken["claim"]!["id"]!;
            await Shows(s, t3, worker, args, taken);
            Assert.Equal(worker, await MemoryRows.Scalar(fixture.Source, "SELECT thread FROM dispatch_claim_threads WHERE claim_id=@c", ("c", claim)));

            // The lead may not end it, in T3's confirmed call or otherwise: nothing moves, and the refusal is recorded.
            var held = await Snapshot(ticket);
            var refused = await RecoverRefused(tools, t3, lead, leadId, ticket, grant, "DEMO I want this ticket back.");
            Assert.Contains($"Thread {worker} holds this claim and may still be working: it is not taken over", refused);
            Assert.Equal(held, await Snapshot(ticket));
            Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='decision' AND event='refused' AND actor=@l AND choice->>'op'='recover'", ("l", lead)));
            // A caller under the grant is told nothing of recovery while the worker may still be working.
            var plain = (string)(await tools.Refused("claim_work", ClaimArgs(ticket, await Rev(ticket), Label(grant, "fence-lead", "alpha"), branch)))["error"]!;
            Assert.DoesNotContain("recover", plain);
            // Waiting on a usage-limit move, a stopped worker still counts as working.
            Finish(t3, worker);
            await s.Runtime.ObserveAll(default);
            await MemoryRows.Run(fixture.Source, """
                INSERT INTO model_moves(connection_id,thread,role,why,from_instance,from_model,source_run,state,key)
                SELECT connection_id,@w,'worker','limit','acct-a','model-one',@run,'waiting','demo-move-'||@w FROM dispatch_settings LIMIT 1
                """, ("w", worker), ("run", t3.Threads[worker].Runs[^1].Id));
            Assert.Contains("not taken over", await RecoverRefused(tools, t3, lead, leadId, ticket, grant, "DEMO it stopped."));
            Assert.Equal(held, await Snapshot(ticket));

            // Once it no longer works (no move waits), the lead may end it, and the worker's name comes off the ticket.
            await MemoryRows.Run(fixture.Source, "UPDATE model_moves SET state='gave_up' WHERE thread=@w", ("w", worker));
            var hint = (string)(await tools.Refused("claim_work", ClaimArgs(ticket, await Rev(ticket), Label(grant, "fence-lead", "alpha"), branch)))["error"]!;
            Assert.Contains("the thread that took that claim has stopped", hint);
            var recovered = await Recover(tools, t3, lead, leadId, ticket, grant, "DEMO its worker stopped mid-way.");
            Assert.Equal(("stopped", worker), ((string?)recovered["ended"]!["how"], (string?)recovered["ended"]!["holder"]));
            Assert.Equal("active|", (string)(await MemoryRows.Scalar(fixture.Source,
                "SELECT state||'|'||coalesce(assignee_label,'') FROM memory_work WHERE memory_id=@t", ("t", ticket)))!);

            // A claim whose thread Rhythm never finds: refused until Rhythm has looked, then while a worker of the lead runs.
            var unknown = await tools.Ok("claim_work", ClaimArgs(ticket, await Rev(ticket), Label(grant, "fence-other", "alpha"), branch));
            var unknownClaim = (Guid)unknown["claim"]!["id"]!;
            Assert.Contains("has not looked yet", await RecoverRefused(tools, t3, lead, leadId, ticket, grant, "DEMO whose is it?"));
            var helper = Delegate(t3, lead, "t3/fence-helper");
            await Pass(s);
            Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_claim_threads WHERE claim_id=@c AND thread IS NULL AND tries>=1", ("c", unknownClaim)));
            var kept = await Snapshot(ticket);
            Assert.Contains("a thread of its lane or a worker you started may still be working",
                await RecoverRefused(tools, t3, lead, leadId, ticket, grant, "DEMO whose is it?"));
            Assert.Equal(kept, await Snapshot(ticket));
            // Its helper done, nothing of the lane but the lead runs: the lead may end it.
            Finish(t3, helper);
            await s.Runtime.ObserveAll(default);
            var unseen = await Recover(tools, t3, lead, leadId, ticket, grant, "DEMO no thread holds it.");
            Assert.Equal("unseen", (string?)unseen["ended"]!["how"]);
            Assert.Null(unseen["ended"]!["holder"]);
            Assert.Equal(0L, await Count("SELECT count(*) FROM memory_work_claims WHERE memory_id=@t", ("t", ticket)));
            // A second recovery has nothing to end.
            Assert.Contains("there is nothing to recover", await RecoverRefused(tools, t3, lead, leadId, ticket, grant, "DEMO again."));
            // Only the ticket's own lead, under its grant in force: another approval's id is refused.
            await tools.Ok("claim_work", ClaimArgs(ticket, await Rev(ticket), Label(grant, "fence-last", "alpha"), branch));
            Assert.Contains("check verify_grant", await RecoverRefused(tools, t3, lead, leadId, ticket, Guid.NewGuid(), "DEMO wrong grant."));
        }
        finally { await Scoped.Mode(fixture.Source, "off"); }
    }
}
