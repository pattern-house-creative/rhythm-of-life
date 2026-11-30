using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Connectors;
using Knowledge.Relationships;

namespace Knowledge.Tests;

// A review of migration 109's branch: a session Agent Team launched is not outside T3 through its lane either; a lead's
// own words for a conflict never reach the team feed; a page changes a project's rules only on a T3 its reader reads;
// and the words for a T3 the reader cannot see and for a project that is held or archived. Every thread, project and
// person is made up.
public sealed partial class AgentTeamDatabaseTests
{
    // A confirmed launch from Agent Team for a ticket, which started `thread` (a thread T3 lists).
    async Task LaunchedFor(Connection c, Stack s, Guid ticket, string thread) => await Scoped.Execute(fixture.Source, """
        INSERT INTO agent_actions(id,connection_id,verb,target,fingerprint,sign_in,principal_id,state,work_id,receipt)
        VALUES(gen_random_uuid(),@c,'launch',@p,repeat('f',64),1,@app,'confirmed',@w,jsonb_build_object('threadId',@t::text))
        """, ("c", c.Id), ("p", FakeT3.MappedProject), ("app", s.App), ("w", ticket), ("t", thread));

    [PostgresFact] public async Task OutsideLanes_ALaunchedSessionsBranch_IsNotOutside_WhileItsThreadIsListed()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        // The launched session claims its ticket with a plain label on a branch.
        var gate = await Work(s, "hang the gate", "ready");
        await LaunchedFor(c, s, gate.Id, FakeT3.TwinA);
        await OutsideClaim(s, gate.Id, "DEMO launched - claude-code", "demo/gate");
        var team = await Team(s);
        Assert.DoesNotContain(team["outside"]!.AsArray(), o => (string?)o!["work"] == gate.Id.ToString("D"));
        Assert.DoesNotContain(team["outsideLanes"]!.AsArray(), l => (string?)l!["branch"] == "demo/gate");
        // A branch with one launched session's claim and another session's plain claim: listed, with the plain claim only.
        var shed = await Work(s, "paint the shed", "ready");
        var door = await Work(s, "oil the shed door", "ready");
        await LaunchedFor(c, s, shed.Id, FakeT3.TwinB);
        await OutsideClaim(s, shed.Id, "DEMO launched two - claude-code", "demo/shed");
        await OutsideClaim(s, door.Id, "DEMO desk - demo-helper", "demo/shed");
        var lane = Assert.Single((await Team(s))["outsideLanes"]!.AsArray(), l => (string?)l!["branch"] == "demo/shed")!;
        Assert.Equal(["DEMO desk - demo-helper"], lane["claims"]!.AsArray().Select(x => (string)x!["label"]!).ToArray());
        Assert.Equal(2, lane["tickets"]!.AsArray().Count);
        // T3 no longer lists the first launched thread: its branch and its claim are outside T3 again.
        await Scoped.Execute(fixture.Source, "UPDATE agent_threads SET gone_at=now() WHERE connection_id=@c AND thread_id=@t", ("c", c.Id), ("t", FakeT3.TwinA));
        team = await Team(s);
        lane = Assert.Single(team["outsideLanes"]!.AsArray(), l => (string?)l!["branch"] == "demo/gate")!;
        Assert.Equal(["DEMO launched - claude-code"], lane["claims"]!.AsArray().Select(x => (string)x!["label"]!).ToArray());
        Assert.Contains(team["outside"]!.AsArray(), o => (string?)o!["work"] == gate.Id.ToString("D"));
    }
}

public sealed partial class DispatchTests
{
    // The words a lead gives for a conflict it raises, and those a project lead settles it with,
    // are nowhere in the team feed; the timeline says each in Rhythm's words.
    [PostgresFact] public async Task Timeline_AConflictsOwnWords_AreNowhereInTheTeamFeed()
    {
        var (s, _, _, l1, l2, l3) = await ThreeLeads();
        const string reason = "DEMO secret reason words never shown on the page.", settled = "DEMO secret settling words never shown either.";
        var escalation = Guid.NewGuid();
        await s.Dispatch.Decide(escalation, l2.Thread, EscalateChoice(l2.Id, "conflict", l3.Id, reason), default);
        await s.Dispatch.Decide(Guid.NewGuid(), l1.Thread, SettleChoice(l1.Id, escalation, settled, l2.Id, l3.Id) .Also(o => o["reason"] = settled), default);
        await Pass(s);
        var feed = await TeamFeed(s);
        var all = feed.ToJsonString();
        Assert.DoesNotContain(reason, all);
        Assert.DoesNotContain(settled, all);
        Assert.Contains(feed["timeline"]!.AsArray(), e => ((string?)e!["text"])!.StartsWith("Raised a conflict", StringComparison.Ordinal));
        Assert.Contains(feed["timeline"]!.AsArray(), e => ((string?)e!["text"])!.StartsWith("Settled a conflict", StringComparison.Ordinal));
    }

    // With scopes on, a Family admin who does not read the T3 that dispatches a project is
    // refused its rules in the words the pool and a limit use, and both feeds say so, so the switch is not drawn; the Models
    // tab says why it shows no pool; an admin who reads that T3 still changes them.
    [PostgresFact] public async Task Rules_AFamilyAdminWhoCannotSeeTheT3_IsRefused_AndTheFeedsSaySo()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        await PageSettings(s, c, true);
        await Work(s, "Rake the leaves.");
        var project = await ProjectId(Demo);
        await Scoped.Mode(fixture.Source, "on");
        try
        {
            await Scoped.Members(fixture.Source, "alex", "sam");
            await MemoryRows.Run(fixture.Source, "UPDATE memberships SET role='admin' WHERE person_id IN ('alex','sam')");
            await MemoryRows.Run(fixture.Source, "UPDATE connector_connections SET subject_id='sam' WHERE id=@c", ("c", c.Id));
            var alex = await Scoped.Principal(fixture.Source, "review-alex-" + Guid.NewGuid().ToString("N")[..6], "app", "alex");
            var sam = await Scoped.Principal(fixture.Source, "review-sam-" + Guid.NewGuid().ToString("N")[..6], "app", "sam");
            var readable = await ConnectorStatus.Readable(fixture.Source, alex, default);
            Assert.DoesNotContain("sam", readable!);
            Assert.Equal(c.Id, await MemoryRows.Scalar(fixture.Source, "SELECT dispatch_connection_of(@p)", ("p", project)));
            async Task<JsonObject> Act(Guid who, IReadOnlySet<string>? r, object change) =>
                await Team(s).Act(who, Guid.NewGuid(), 1, "rules", "rules", JsonSerializer.SerializeToElement(change), r, default);
            var refused = await Assert.ThrowsAsync<DashboardWriteRefused>(() => Act(alex, readable, new { project = Demo, ship = true }));
            Assert.Equal(AgentTeam.Unseen, refused.Message);
            Assert.Null(await MemoryRows.Scalar(fixture.Source, "SELECT dispatch_rule(@p,'ship')", ("p", project)));
            // The team feed and the projects feed (which adds rules the same way) say the same.
            var feed = await Team(s).Feed(alex, readable, default);
            var editable = feed["projects"]!.AsArray().Single(p => (string?)p!["slug"] == Demo)!["rules"]!["editable"]!;
            Assert.Equal((false, AgentTeam.Unseen), ((bool)editable["ok"]!, (string?)editable["reason"]));
            var portfolio = new JsonArray(new JsonObject { ["slug"] = Demo });
            await Team(s).AddRules(portfolio, alex, readable, default);
            Assert.Equal(AgentTeam.Unseen, (string?)portfolio[0]!["rules"]!["editable"]!["reason"]);
            // The Models tab shows no pool for that T3, and says it is one this reader can't see (it is configured).
            Assert.Equal((false, AgentTeam.Unseen), ((bool)feed["models"]!["editable"]!["ok"]!, (string?)feed["models"]!["editable"]!["reason"]));
            // An admin who reads that T3 changes them.
            Assert.Equal("confirmed", (string?)(await Act(sam, await ConnectorStatus.Readable(fixture.Source, sam, default), new { project = Demo, ship = true }))["state"]);
            Assert.Equal("true", (string?)(await MemoryRows.Scalar(fixture.Source, "SELECT dispatch_rule(@p,'ship')::text", ("p", project))));
        }
        finally
        {
            await MemoryRows.Run(fixture.Source, "UPDATE connector_connections SET subject_id='household' WHERE id=@c", ("c", c.Id));
            await Scoped.Mode(fixture.Source, "off");
        }
    }

    // A project held for review, or archived, changes no rule from a page, in words true of it, in the feed and the write.
    [PostgresFact] public async Task Rules_AHeldOrArchivedProject_SaysWhyInItsOwnWords()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        await PageSettings(s, c, true);
        await Work(s, "Rake the leaves.");
        var project = await ProjectId(Demo);
        var note = (await new MemoryStore(fixture.Source).Create(s.House, new("DEMO: the held project's note", Project: Demo), MemoryLogins.Mcp, default)).Id;
        foreach (var (change, words) in new[] { ("held=true,held_for=@n", AgentTeam.HeldProject), ("status='archived'", AgentTeam.ArchivedProject) })
        {
            await MemoryRows.Run(fixture.Source, $"UPDATE memory_projects SET {change} WHERE id=@p", ("p", project), ("n", note));
            var rules = new JsonArray(new JsonObject { ["slug"] = Demo });
            await Team(s).AddRules(rules, s.App, null, default);
            Assert.Equal((false, words), ((bool)rules[0]!["rules"]!["editable"]!["ok"]!, (string?)rules[0]!["rules"]!["editable"]!["reason"]));
            Assert.Equal(words, await TeamRefused(s, "rules", new { project = Demo, ship = true }));
            await MemoryRows.Run(fixture.Source, "UPDATE memory_projects SET held=false,held_for=NULL,status='active' WHERE id=@p", ("p", project));
        }
        Assert.Null(await MemoryRows.Scalar(fixture.Source, "SELECT dispatch_rule(@p,'ship')", ("p", project)));
        // Active again: changed as before.
        Assert.Equal("confirmed", (string?)(await TeamWrite(s, "rules", new { project = Demo, ship = true }))["state"]);
    }
}
