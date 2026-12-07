using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

public sealed partial class DispatchTests
{
    async Task<(Connection C, Guid Board)> SupervisedConnection(Stack s, FakeT3 t3, bool other = false)
    {
        var setup = await Dispatching(s, t3, other: other);
        var models = s.Dispatch.Models;
        var (pool, _) = await models.Pool(s.Runtime, setup.C, default);
        var routing = JsonNode.Parse("""
            {"defaultPool":"Fixture","pools":{"Fixture":[{"instance":"acct-a","model":"model-one"},{"instance":"acct-b","model":"model-two"}]},
             "orchestrator":{"source":"account:acct-a","mode":"fixed","model":"model-one"}}
            """)!.AsObject();
        await models.SaveRouting(await Operator(), setup.C.Id, null, null, routing, pool.Revision, false, default);
        t3.Threads[FakeT3.Manual].Provider = "acct-a";
        t3.Threads[FakeT3.Manual].Model = "model-one";
        return setup;
    }

    async Task MakeFixturePrivate(Guid item)
    {
        await MemoryRows.Run(fixture.Source, """
            INSERT INTO subjects(id,kind) VALUES('supervision-fixture','person') ON CONFLICT DO NOTHING;
            UPDATE memories SET project_id=NULL,author_id='supervision-fixture' WHERE id=@i;
            UPDATE resources SET subject_id='supervision-fixture',scope='private' WHERE id=@i
            """, ("i", item));
    }

    [PostgresFact] public async Task Supervision_ReviewsHealthyWorkOnCadence_ConfirmsDecision_AndCoalescesRestarts()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await SupervisedConnection(s, t3);
        var (item, _, lead) = await Handed(s, board, "Review the garden plan.");
        var op = await Operator();
        Assert.Contains("host operator", await Refused(() => s.Store.SetSupervision(s.House, c.Id, true, null, null, null, default)));
        Assert.False((bool)(await s.Store.SupervisionStatus(c.Id, default))["enabled"]!);
        await s.Store.SetSupervision(op, c.Id, true, null, null, null, default);
        // Deadline / cooldowns below belong exclusively to this synthetic installation.
        Finish(t3, FakeT3.Manual);
        t3.Threads[FakeT3.Manual].Provider = t3.Threads[lead].Provider;
        t3.Threads[FakeT3.Manual].Model = t3.Threads[lead].Model;
        await MemoryRows.Run(fixture.Source, "UPDATE agent_actions SET created_at=now()-interval '1 hour' WHERE verb='steer'");
        await Pass(s);
        var messages = t3.Threads[FakeT3.Manual].Items.Where(x => x.Text.Contains("- supervision:")).ToArray();
        Assert.Single(messages);
        Assert.Contains(item.ToString(), messages[0].Text);
        Assert.DoesNotContain("Review the garden plan.", messages[0].Text);
        Assert.Contains("busy", messages[0].Text);
        long review = await Count("SELECT id FROM dispatch_log WHERE event='supervision' AND told_at IS NOT NULL");
        var assessment = new JsonObject { ["op"]="assessment", ["project"]=Demo, ["tickets"]=new JsonArray(item.ToString()), ["review"]=review, ["finding"]="healthy" };
        var request = Guid.NewGuid();
        var result = await s.Dispatch.Decide(request, FakeT3.Manual, assessment, default);
        Assert.Equal("healthy", (string?)result["finding"]);
        Assert.True(JsonNode.DeepEquals(result, await s.Dispatch.Decide(request, FakeT3.Manual, assessment, default)));
        await (await Start(t3, s.App, s.House)).Dispatch.Tick(default);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE event='supervision'"));
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE event='alignment'"));
        Assert.Equal("healthy", (string?)(await s.Store.SupervisionStatus(c.Id, default))["finding"]);
        Assert.Equal(1L, await InForce(item));
    }

    // Agent Team's feed once supervision is on: a successful read includes the supervision state.
    [PostgresFact] public async Task Supervision_TeamFeedReadsWithReviewsOn()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await SupervisedConnection(s, t3);
        var off = await new AgentTeam(fixture.Source, s.Runtime).Feed(s.App, null, default);
        // Both off, the row is there all the same: the Orchestrator panel's switches (SupervisionSwitchesTests).
        var none = off["dispatch"]!["supervision"]!;
        Assert.Equal((false, false), ((bool)none["enabled"]!, (bool)none["archive"]!));
        await s.Store.SetSupervision(await Operator(), c.Id, true, null, "all", null, default);
        var team = await new AgentTeam(fixture.Source, s.Runtime).Feed(s.App, null, default);
        Assert.Equal("ok", (string?)team["status"]);
        var shown = team["dispatch"]!["supervision"]!;
        Assert.True((bool)shown["enabled"]! && (bool)shown["archive"]!);
        Assert.Equal((30, 10080), ((int)shown["minutes"]!, (int)shown["grace"]!));
        Assert.Null(shown["archiveOnly"]);
    }

    [PostgresFact] public async Task Supervision_ArchiveRequiresGraceAndAnExactManagedThread_AndUndoSurvivesRestart()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await SupervisedConnection(s, t3);
        var (item, _, lead) = await Handed(s, board, "Retire the completed fixture.");
        await s.Runtime.ObserveAll(default);
        var op = await Operator();
        await s.Store.SetSupervision(op, c.Id, false, null, lead, 1, default);
        await Pass(s);
        Assert.Empty(t3.Organized); // Running with an open approved ticket.
        Finish(t3, lead);
        var target = t3.Threads[lead];
        target.Settled = true;
        await MemoryRows.Run(fixture.Source, "UPDATE dispatch_leads SET created_at=now()-interval '9 days' WHERE thread=@t", ("t", lead));
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work SET state='done' WHERE memory_id=@i", ("i", item));
        await Pass(s);
        Assert.Empty(t3.Organized); // Closed only moments ago.
        var closure = DateTimeOffset.UtcNow.AddDays(-8);
        target.Updated = closure.AddMinutes(-1);
        await MemoryRows.Run(fixture.Source, "UPDATE dispatch_leads SET closed_at=@closed WHERE thread=@t",
            ("closed", closure), ("t", lead));
        await s.Runtime.ObserveAll(default);
        Assert.Equal(1, await Count("SELECT count(*) FROM dispatch_archive_candidates WHERE thread_id=@t", ("t", lead)));
        await MakeFixturePrivate(item);
        Assert.Equal(0, await Count("SELECT count(*) FROM dispatch_archive_candidates WHERE thread_id=@t", ("t", lead)));
        await MemoryRows.Run(fixture.Source, """
            UPDATE resources SET subject_id='household',scope='shared' WHERE id=@i;
            UPDATE memories SET project_id=(SELECT id FROM memory_projects WHERE subject_id='household' AND slug=@slug) WHERE id=@i
            """, ("i", item), ("slug", Demo));
        // A newly opened question that was absent from the cached candidate.
        target.PendingRequests = 1;
        await s.Dispatch.Tick(default);
        Assert.Empty(t3.Organized);
        Assert.Contains("Review manually", (string?)(await s.Store.HygieneHistory(c.Id, default))[0]!["reason"]);
        target.PendingRequests = 0;
        await MemoryRows.Run(fixture.Source, "UPDATE dispatch_hygiene SET checked_at=now()-interval '1 hour'");
        await s.Store.SetMode(op, c.Id, DispatchSettings.Paused, "fixture", default);
        await Pass(s);
        Assert.Empty(t3.Organized);
        await s.Store.SetMode(op, c.Id, DispatchSettings.On, "fixture", default);
        await Pass(s);
        Assert.Equal([(lead,"archive")], t3.Organized);
        var history = Assert.Single((await s.Store.HygieneHistory(c.Id, default)).OfType<JsonObject>());
        Assert.True((bool)history["undo"]!);
        Assert.Equal(1, await Count("SELECT count(*) FROM agent_actions WHERE write_name='managedArchive' AND receipt->>'observed'='archived'"));
        var (_, writer) = await Pages(s);
        var page = await Starter(s, "agents");
        var result = await Send(writer, s, page, "archive", new { connection=c.Id,thread=lead,request=Guid.NewGuid(),undo=true });
        Assert.Equal("confirmed",(string?)result["action"]!["state"]);
        await Pass(s);
        Assert.False(target.Archived);
        Assert.Equal([(lead,"archive"),(lead,"unarchive")],t3.Organized);
        Assert.Equal(1L,await InForce(item));
        Assert.Equal("done",await State(item));
    }

    [PostgresFact] public async Task Supervision_CoordinatesDifferentProjectsAcrossAccountPolicies_AndDropsAFormerLead()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await SupervisedConnection(s, t3, other: true);
        var (first, _, a) = await Handed(s, board, "Check migration 432 and the extractor.");
        var second = await Work(s, "Sequence migration 432 after synthetic research.", Other);
        var projectId = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT project_id FROM memories WHERE id=@i", ("i",second)))!;
        var models = s.Dispatch.Models;
        var (pool, _) = await models.Pool(s.Runtime, c, default);
        var secondPolicy = JsonNode.Parse("""{"source":"account:acct-b","mode":"fixed","model":"model-two"}""")!.AsObject();
        await models.SaveRouting(await Operator(), c.Id, projectId, "lead", secondPolicy, pool.Revision, false, default);
        await Receipt(s, board, $"dispatch/1 {Other} +{second}");
        await Appoint(s, Other);
        await Pass(s);
        var b = (await LeadThread(second))!;
        Assert.Equal(("acct-a", "acct-b"), (t3.Threads[a].Provider,t3.Threads[b].Provider));
        await s.Runtime.ObserveAll(default);
        await s.Store.SetSupervision(await Operator(), c.Id, true, null, null, null, default);
        await MemoryRows.Run(fixture.Source, "UPDATE agent_actions SET created_at=now()-interval '1 hour' WHERE verb='steer'");
        Finish(t3, FakeT3.Manual);
        await Pass(s);
        foreach (var (thread, own, other) in new[] { (a,first,second), (b,second,first) })
        {
            var message = Assert.Single(t3.Threads[thread].Items, i => i.Text.Contains("- alignment on ticket")).Text;
            // Supervision sees across accounts: the related ticket is named although its lead runs on the other account.
            Assert.Contains(own.ToString(),message);
            Assert.Contains($"Related approved ticket {other}",message);
            Assert.DoesNotContain("migration 432",message);
        }
        var review = Assert.Single(t3.Threads[FakeT3.Manual].Items, i => i.Text.Contains("- supervision:")).Text;
        Assert.Contains(first.ToString(),review);
        Assert.Contains(second.ToString(),review);
        Assert.Equal(2, await Count("SELECT count(*) FROM dispatch_log WHERE event='alignment' AND told_at IS NOT NULL"));
        await Pass(s);
        Assert.Equal(2, await Count("SELECT count(*) FROM dispatch_log WHERE event='alignment'"));

        // A contact that waited while its recipient was at capacity cannot follow a closed lead or a withdrawn grant.
        var leadId = (await LeadOf(second))!.Value;
        var pending = await s.Store.NoticeWith(c.Id, "alignment", second, "lead", leadId, await Rev(second),
            "Check the original plan.", $"fixture:{Guid.NewGuid()}", new JsonObject { ["finding"]="plan" }, default);
        await s.Store.EndLead(await Operator(),leadId,"Fixture ownership ended.",default);
        var before=t3.Threads[b].Items.Count;
        await s.Dispatch.Wake(await new Principals(fixture.Source).System(Dispatcher.PrincipalName, default), c, [], default, b);
        Assert.Equal(before,t3.Threads[b].Items.Count);
        Assert.Equal(1,await Count("SELECT count(*) FROM dispatch_log WHERE id=@id AND closed_at IS NOT NULL AND told_at IS NULL",("id",pending)));

        // A lead moved to the other account since its last observation keeps its ticket named, while the
        // orchestrator's own delivery account is still checked: a message prepared for another account waits.
        Finish(t3, FakeT3.Manual);
        await s.Runtime.ObserveAll(default);
        t3.Threads[a].Provider = "acct-b";
        t3.Threads[a].Model = "model-two";
        await MemoryRows.Run(fixture.Source, "UPDATE agent_actions SET created_at=now()-interval '1 hour' WHERE verb='steer'");
        var aggregate = await s.Store.NoticeWith(c.Id, "supervision", null, "orchestrator", null, null, "Review.",
            $"fixture:{Guid.NewGuid()}", new JsonObject { ["thread"]=FakeT3.Manual, ["offset"]=0 }, default);
        var prepared = (await s.Store.Untold(c.Id, default)).Single(n => n.Id == aggregate)
            with { DeliveryAccount = "acct-b", NamedRelatedTickets = [first] };
        var mismatch = await Assert.ThrowsAsync<ConnectorRefused>(() =>
            s.Dispatch.CheckSupervisedSend(c, FakeT3.Manual, [prepared], default));
        Assert.Contains("prepared account", mismatch.Message);
        await s.Dispatch.Wake(await new Principals(fixture.Source).System(Dispatcher.PrincipalName, default), c, [], default, FakeT3.Manual);
        var changed = Assert.Single(t3.Threads[FakeT3.Manual].Items, i => i.Text.Contains($"Review {aggregate}:")).Text;
        Assert.Contains(first.ToString(), changed);
        Assert.DoesNotContain("aggregate-only review", changed);
    }

    [PostgresFact] public async Task Supervision_StoppedLeadGetsOneRecoveryContact_WhileDependencyAndOwnerWaitsStayQuiet()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await SupervisedConnection(s, t3);
        var (item, _, lead) = await Handed(s, board, "Finish a stalled handoff.");
        await s.Store.SetSupervision(await Operator(), c.Id, true, null, null, null, default);
        Finish(t3, lead);
        var stopped = t3.Threads[lead];
        stopped.Status = "interrupted";
        stopped.Runs[^1] = (stopped.Runs[^1].Id, "interrupted", stopped.Model);
        await s.Runtime.ObserveAll(default);
        await MemoryRows.Run(fixture.Source, "UPDATE agent_threads SET asks_owner_since=now() WHERE thread_id=@t", ("t",lead));
        Assert.Equal("human",(string?)await MemoryRows.Scalar(fixture.Source,"SELECT health FROM dispatch_supervision_work WHERE item=@i",("i",item)));
        await MemoryRows.Run(fixture.Source, "UPDATE agent_threads SET asks_owner_since=NULL WHERE thread_id=@t", ("t",lead));
        var dependency = await Work(s, "Prerequisite for the fixture.");
        await new MemoryStore(fixture.Source).Link(s.House, item, dependency, MemoryWork.DependsOn, null, MemoryLogins.Mcp, default, work: true);
        Assert.Equal("dependency",(string?)await MemoryRows.Scalar(fixture.Source,"SELECT health FROM dispatch_supervision_work WHERE item=@i",("i",item)));
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work SET state='done' WHERE memory_id=@i",("i",dependency));
        await MemoryRows.Run(fixture.Source, "UPDATE agent_actions SET created_at=now()-interval '1 hour' WHERE verb='steer'");
        await s.Dispatch.Tick(default);
        await Pass(s);
        var contact = Assert.Single(stopped.Items, i => i.Text.Contains("- alignment on ticket"));
        Assert.Contains("outstanding handoff",contact.Text);
        Assert.Equal(1L,await InForce(item));
        Assert.Equal("ready",await State(item));
        Assert.Empty(t3.Organized);
    }

    [PostgresFact] public async Task Supervision_LimitsAndPrivateOrHeldWorkStayOutsideDispatch()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await SupervisedConnection(s, t3);
        var (item, _, lead) = await Handed(s, board, "A synthetic open handoff.");
        await s.Runtime.ObserveAll(default);
        await s.Store.SetSupervision(await Operator(), c.Id, true, null, null, null, default);
        Finish(t3, FakeT3.Manual);
        await s.Dispatch.Models.Limit(c.Id, "acct-a", "*", null, DateTimeOffset.UtcNow.AddHours(2), "owner", 0, null, null, "owner", s.App, default);
        await Pass(s);
        Assert.DoesNotContain(t3.Threads[FakeT3.Manual].Items, i => i.Text.Contains("- supervision:"));
        Assert.Equal("capacity",(string?)await MemoryRows.Scalar(fixture.Source,"SELECT health FROM dispatch_supervision_work WHERE item=@i",("i",item)));
        await MemoryRows.Run(fixture.Source, "UPDATE memories SET hold='instruction' WHERE id=@i",("i",item));
        Assert.Equal(0,await Count("SELECT count(*) FROM dispatch_supervision_work WHERE item=@i",("i",item)));
        Assert.Equal(0,await Count("SELECT count(*) FROM dispatch_archive_candidates WHERE thread_id=@t",("t",lead)));
        await MemoryRows.Run(fixture.Source, "UPDATE memories SET hold=NULL WHERE id=@i", ("i", item));
        await MakeFixturePrivate(item);
        Assert.Equal(0, await Count("SELECT count(*) FROM dispatch_supervision_work WHERE item=@i", ("i", item)));
    }

    [Fact] public void Supervision_ReviewListsEveryObservedLeadsTickets_AndIdentifiesSharedComponents()
    {
        JsonObject Ticket(string account) => new()
        {
            ["item"]=Guid.NewGuid().ToString(), ["grant_id"]=Guid.NewGuid().ToString(), ["lead"]=Guid.NewGuid(),
            ["project"]="fixture-" + account, ["account"]=account, ["claimed"]=false, ["handoff"]=false,
            ["tags"]=new JsonArray("component:calendar"), ["health"]="busy", ["revision"]=3,
        };
        var mine=Ticket("first");
        var other=Ticket("second");
        Assert.Equal("overlap",Dispatcher.Relation(mine,other));
        // Supervision sees across accounts: both accounts' tickets are listed; an unobserved lead's only counted.
        string review=Dispatcher.ReviewMessage([mine,other],0,43);
        Assert.Contains(mine["item"]!.ToString(),review);
        Assert.Contains($"fixture-second {other["item"]}",review);
        Assert.DoesNotContain("component:calendar",review);
        other["account"]=null;
        Assert.Null(Dispatcher.Relation(mine,other));
        review=Dispatcher.ReviewMessage([mine,other],0,44);
        Assert.DoesNotContain(other["item"]!.ToString(),review);
        Assert.Contains("1 authorized tickets with observed leads on any account, 1 counted only",review);
    }

    [Fact] public void Supervision_ArchiveRequiresCompleteLiveProof()
    {
        var now=DateTimeOffset.UtcNow;
        var t=new JsonObject
        {
            ["threadId"]="thread",["projectId"]="project",["creationSource"]="mcp",["createdBy"]="agent",
            ["status"]="completed",["activeRunId"]=null,["latestRunId"]="run",["updatedAt"]=now.AddDays(-9),
            ["pinned"]=false,["snoozed"]=false,["archived"]=false,["blockedOnThreadWait"]=false,
            ["pendingRequestCount"]=0,["openPullRequestCount"]=0,["pendingBackgroundTasks"]=new JsonArray()
        };
        bool Safe(JsonNode value) => T3Runtime.SettledForArchive(JsonSerializer.SerializeToElement(value),"thread","project","run",now.AddDays(-7));
        Assert.True(Safe(t));
        foreach(var key in t.Select(x=>x.Key).ToArray())
        {
            var unknown=t.DeepClone().AsObject();
            unknown.Remove(key);
            Assert.False(Safe(unknown),key);
        }
        foreach(var (key,value) in new (string,JsonNode?)[] {("pinned",true),("status","running"),("snoozed",true),("blockedOnThreadWait",true),
            ("openPullRequestCount",1),("pendingRequestCount",1),("createdBy","user"),
            ("pendingBackgroundTasks", new JsonArray("job")), ("updatedAt",now.ToString("O")) })
        {
            var changed=t.DeepClone();
            changed[key]=value;
            Assert.False(Safe(changed), key);
        }
    }
}
