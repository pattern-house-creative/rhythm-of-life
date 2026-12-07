using System.Text.Json.Nodes;
using Knowledge.Cli;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// Household tickets are team records (migration team_records, 146), and Good to go and an approved ticket's status keep
// their rules; a depends_on link removed as a team record's frees the ticket that waited (migration team_record_unlink,
// 150). It turns per-person scopes on and adds Family members: give it its own database, so other dispatch tests see only
// their own projects.
[Collection(SharedStateCollection.Name)]
public sealed class TeamRecordsDispatchTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    [PostgresFact]
    public async Task TeamRecords_GoodToGo_and_an_approved_tickets_status_keep_their_rules()
    {
        using var dispatch = new DispatchTests(fixture);
        await dispatch.CheckTeamRecordsKeepDispatchRules();
    }

    [PostgresFact]
    public async Task TeamRecords_a_depends_on_link_another_client_removes_starts_the_waiting_ticket_under_its_approval()
    {
        using var dispatch = new DispatchTests(fixture);
        await dispatch.CheckTeamRecordUnlinkStartsTheWaitingTicket();
    }
}

public sealed partial class DispatchTests
{
    // With scopes on, a login with no person (the household view, as the Claude connector's) and a member who is neither
    // the ticket's author nor an admin (Sam) may change a ticket Alex wrote. Neither gives it Good to go: the Projects
    // board's write is a person's at the app, and only who may change the ticket under the author lock gives it (106's
    // work_board_choice, unchanged). Neither moves an approved ticket's status: it moves by evidence alone; its priority
    // stays free to change.
    internal async Task CheckTeamRecordsKeepDispatchRules()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var alex = await Scoped.Principal(fixture.Source, "team-gate-alex", "harness", "alex");
        var approved = await Work(s with { House = alex }, "Rehang the fictional gate.");
        var waiting = await Work(s with { House = alex }, "Oil the fictional latch.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{approved}");
        Assert.Equal(1L, await InForce(approved));
        await Scoped.Members(fixture.Source, "alex", "sam");
        await Scoped.Mode(fixture.Source, "on");
        try
        {
            var sam = await Scoped.Principal(fixture.Source, "team-gate-sam", "harness", "sam");
            var samApp = await Scoped.Principal(fixture.Source, "team-gate-sam-app", "app", "sam");
            var store = new MemoryStore(fixture.Source);

            Assert.Contains("The Projects editor is required",
                await Refused(() => Receipt(s with { App = s.House }, board, $"dispatch/1 {Demo} +{waiting}")));
            Assert.Contains("Only this memory's author or a Family admin may change it",
                await Refused(() => Receipt(s with { App = samApp }, board, $"dispatch/1 {Demo} +{waiting}")));
            Assert.Equal(0L, await InForce(waiting));
            // Both may change its words, though.
            await store.Append(s.House, waiting, "DEMO: the latch sticks in the rain.", null, MemoryLogins.Mcp, default);
            await store.Append(samApp, waiting, "DEMO: use the light oil.", null, new("app"), default);
            Assert.Equal("alex", await MemoryRows.Scalar(fixture.Source, "SELECT author_id FROM memories WHERE id=@i", ("i", waiting)));

            foreach (var login in new[] { s.House, sam })
                Assert.Equal("evidence", (await Assert.ThrowsAsync<MemoryRefused>(() =>
                    store.UpdateWork(login, approved, null, "active", null, false, null, null, MemoryLogins.Mcp, default))).Code);
            await store.UpdateWork(s.House, approved, null, null, 2, false, null, null, MemoryLogins.Mcp, default);
            Assert.Equal(("ready", 1L), (await State(approved), await InForce(approved)));
            Assert.Equal((short)2, await MemoryRows.Scalar(fixture.Source, "SELECT priority FROM memory_work WHERE memory_id=@i", ("i", approved)));
        }
        finally { await Scoped.Mode(fixture.Source, "off"); }
    }

    // One synthetic client files two tickets and makes the second wait
    // on the first; both are approved in one Good to go, the lead appointed for the first is handed the second too, and a
    // claim on the second is refused while it waits. On the owner's word another client removes the link with scopes on: a
    // login with no person, as the orchestrator's and the lead's are. In the next pass dispatch stops holding the ticket:
    // its lead is woken that it can start, under the approval it already had, and its claim is taken. No new Good to go.
    internal async Task CheckTeamRecordUnlinkStartsTheWaitingTicket()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var alex = await Scoped.Principal(fixture.Source, "team-unlink-dispatch-alex", "harness", "alex");
        var store = new MemoryStore(fixture.Source);
        var build = await Work(s with { House = alex }, "Build the fictional potting bench.");
        var audit = await Work(s with { House = alex }, "Audit the fictional potting bench.");
        var link = await store.Link(alex, audit, build, MemoryWork.DependsOn, null, MemoryLogins.Mcp, default, work: true);
        var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{build} +{audit}");
        await Pass(s);
        var lead = (Guid)(await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, new JsonObject
        {
            ["project"] = Demo, ["op"] = "appoint", ["title"] = "Potting bench lead", ["baseRef"] = "main", ["reason"] = "DEMO one lead for the bench.",
            ["tickets"] = new JsonArray(build.ToString("D")),
        }, default))["lead"]!;
        await Pass(s);
        var leadThread = (await LeadThread(build))!;
        foreach (var t in new[] { build, audit }) Assert.Equal(((Guid?)lead, (Guid?)grant), (await LeadOf(t), await s.Store.CurrentGrant(t, default)));
        Assert.Contains($"- Ticket {audit:D}, approval {grant:D}: waits on {build:D}.", (string)t3.Launches[^1]["message"]!);
        Assert.Contains("waits on other work", await Refused(() => Claim(s, audit, grant, branch: "t3/demo-audit")));

        await Scoped.Members(fixture.Source, "alex", "sam");
        await Scoped.Mode(fixture.Source, "on");
        try
        {
            var seen = (await store.Connections(s.House, audit, MemoryWork.DependsOn, 20, default))!.Items.Single();
            Assert.Equal((link.Id, false, true), (seen.LinkId, seen.Mine, seen.MayUnlink));
            var removed = await store.Unlink(s.House, audit, build, MemoryWork.DependsOn, MemoryLogins.Mcp, default);
            Assert.Equal([link.Id], removed.Removed.Select(r => r.Id));
        }
        finally { await Scoped.Mode(fixture.Source, "off"); }

        Finish(t3, leadThread);
        var said = t3.Threads[leadThread].Items.Count;
        await Pass(s);
        var unblocked = Assert.Single(await NoticesOf(audit, "unblocked"));
        Assert.True(unblocked.Told && unblocked.Role == "lead");
        Assert.True(t3.Threads[leadThread].Items.Count > said, "the lead was not woken");
        Assert.Contains($"- unblocked on ticket {audit:D} at revision {await Rev(audit)}:", t3.Threads[leadThread].Items[^1].Text);
        Assert.Contains($"(approval {grant:D})", t3.Threads[leadThread].Items[^1].Text);
        // The approval it already had: still in force, still its lead's, and the only one it ever had.
        Assert.Equal(((Guid?)lead, (Guid?)grant), (await LeadOf(audit), await s.Store.CurrentGrant(audit, default)));
        Assert.Equal(1L, await Count("SELECT count(*) FROM work_approvals WHERE ticket=@t", ("t", audit)));
        var target = await WorkerTarget(s, audit);
        await Claim(s, audit, grant, worker: "auditor", target: target.Name, branch: "t3/demo-audit");
        Assert.Equal("active", await State(audit));
    }
}
