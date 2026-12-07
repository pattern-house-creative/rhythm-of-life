using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge;
using Knowledge.Adapters;
using Knowledge.Connectors;
using Knowledge.Mcp;
using Knowledge.Relationships;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;

namespace Knowledge.Tests;

// Agent Team's contract without a database (docs/dev/agent-team.md): the page's declarations, and the one way to ask the
// lead's brief and wake give.
public sealed class AgentTeamProtocolTests
{
    [Fact] public void Team_writes_and_the_team_feed_are_declared_like_any_other()
    {
        DashboardDraft Draft(DashboardFeed[] feeds, DashboardWrite[] writes) => new("Agents", "", "<p>Agents</p>", feeds, "First version.", writes);
        var team = new DashboardFeed("team", "team", null!);
        // Every team verb but Package these (Projects' own), and a session write: the twelve a page may declare.
        Assert.Null(Draft([team], [.. AgentTeam.Verbs.Where(v => v != "package").Select(v => new DashboardWrite(v, "team", Verb: v)), new("model", "session", Verb: "model")]).Problem());
        Assert.Null(DashboardDraft.Unanchored([team], []));
        Assert.Contains("verb is one of answer, dispatch, handoff", Draft([team], [new("x", "team", Verb: "steer")]).Problem());
        Assert.Contains("a team write takes only verb", Draft([team], [new("x", "team", Log: "a-log", Verb: "answer")]).Problem());
        Assert.Contains("a team feed takes only name and kind", Draft([team with { Limit = 3 }], []).Problem());
    }

    [Fact] public void The_lead_asks_in_its_own_thread_with_its_question_tool_and_never_on_a_ticket()
    {
        var k = new DispatchSettings(Guid.NewGuid(), DispatchSettings.On, null, ["setDispatch"], null, null, [], null, null, DateTimeOffset.UtcNow, null);
        var lead = new DispatchLead(Guid.NewGuid(), k.Connection, Guid.NewGuid(), "demo", null, null, "lead", null, DispatchLead.Running, "orchestrator", null, true,
            null, false, null, null, null, null, null, null, null, null, DateTimeOffset.UtcNow);
        var brief = Dispatcher.Brief(k, lead, [], null, false, TimeZoneInfo.Utc, DateTimeOffset.UtcNow);
        Assert.DoesNotContain("Decision v1", brief);
        Assert.DoesNotContain("Decision answer", brief);
        Assert.Contains("asks one question at a time with their question tool", brief);
        Assert.Contains("never on a ticket or in a report", brief);
        Assert.Contains("with no question tool, end the turn with the question as the last line", brief);
        Assert.Contains("answer it in the worker's thread (t3_pending_request)", brief);
        Assert.Contains("full approved scope through completion", brief);
        // LeadScope: ask the owner in its own thread, and nothing of a decision's answer.
        var wake = Dispatcher.WakeMessage([new("owner_answer", Guid.NewGuid(), 4, "the owner answered.")]);
        Assert.Contains("in your own thread with your question tool, then end your turn", wake);
        Assert.Contains("Never write a question on a ticket", wake);
        Assert.Contains("Continue every eligible ticket you lead", wake);
        Assert.DoesNotContain("decision it resolves", wake);
        Assert.Contains("Routine steps need no new approval or Rhythm entry", wake);
        // A notice of a kind with no words of its own reads the ticket, with no scope of its own.
        var stray = Dispatcher.WakeMessage([new("followup", Guid.NewGuid(), 4, "read the ticket.")]);
        Assert.Contains("read the ticket.", stray);
        Assert.DoesNotContain("Decision answer", stray);
        Assert.Contains("ask the owner in your own thread with your question tool", Dispatcher.OrchestratorInstructions);
    }

    // Switch model offers the pool's targets T3 lists now, in the pool's order, pin-only ones too; a page draws label (the
    // target's name, T3's model label and its effort), which tells a main and a reserve account on one model apart, and model
    // is T3's label for the model alone (its id when T3 gives none).
    [Fact] public void Switch_model_offers_the_pools_targets()
    {
        var pool = new Pool([new("alpha", "acct-a", "drivera", "model-one", "high"), new("beta", "acct-b", "driverb", "model-two"),
            new("spare", "acct-c", "drivera", "model-one", "high", Reserve: true), new("gone", "acct-x", null, "model-one")], null, [], false, "none");
        using var doc = System.Text.Json.JsonDocument.Parse("""
            {"providers":[{"providerInstanceId":"acct-a","driverKind":"drivera","models":[{"id":"model-one","label":"Model One","options":[{"id":"effort","values":["high","max"],"default":"high"}]}],"canRunChildTask":true,"constraints":[]},
            {"providerInstanceId":"acct-b","driverKind":"driverb","models":[{"id":"model-two","options":[{"id":"reasoningEffort","values":["low","high"],"default":"low"}]}],"canRunChildTask":true,"constraints":[]},
            {"providerInstanceId":"acct-c","driverKind":"drivera","models":[{"id":"model-one","label":"Model One"}],"canRunChildTask":true,"constraints":[]}]}
            """);
        var limits = new[] { new ModelLimit("acct-a", "model-one", null, DateTimeOffset.UtcNow.AddHours(1), "owner", 0, "owner") };
        var choices = ModelPool.SwitchChoices(pool, ModelOffer.From(doc.RootElement), limits, DateTimeOffset.UtcNow);
        Assert.Equal(["alpha", "beta", "spare"], choices.Select(m => (string)m!["target"]!).ToArray());
        Assert.Equal(("alpha · Model One · high", "Model One", "model-one", "acct-a", "high"),
            ((string?)choices[0]!["label"], (string?)choices[0]!["model"], (string?)choices[0]!["modelId"], (string?)choices[0]!["provider"], (string?)choices[0]!["effort"]));
        Assert.NotNull((string?)choices[0]!["limitedUntil"]);
        // No effort on the target: the model's own default, and the label names none.
        Assert.Equal(("beta · model-two", "model-two", "low"), ((string?)choices[1]!["label"], (string?)choices[1]!["model"], (string?)choices[1]!["effort"]));
        Assert.Equal(("spare · Model One · high", true), ((string?)choices[2]!["label"], (bool)choices[2]!["reserve"]!));
    }
}

// Agent Team through the engine's own paths, on a real database and the fake T3: a decision answered on the ticket as the
// person and its lead woken; dispatch paused and resumed; a hand-off continued once in a personal T3
// session; a session's model switched in the same thread; Outside T3 read from claims; and every write's refusals (a
// stale page, edits off, the wrong target, a hand-off already taken).
[Collection(SharedStateCollection.Name)]
public sealed partial class AgentTeamDatabaseTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>, IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "rhythm-team-" + Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    sealed record Stack(ConnectorHost Host, AdapterRegistry Registry, Database Db, RelationshipHost Map, DashboardStore Dashboards, Guid App, Guid House)
    {
        public T3Runtime Runtime => Host.Runtime;
        public DashboardWriter Writer => new(Map, Dashboards, Registry);
    }

    async Task<Stack> Start(FakeT3 t3)
    {
        var config = TestSettings.Use();
        var host = new ConnectorHost(new ConnectorClient(), Path.Combine(root, "data"), new T3Client(t3.Handler), new T3SignIn(t3.Handler));
        host.Configure(new(new("connectors", new Dictionary<string, object?>()), config, fixture.Db, new Archive(Path.Combine(root, "archive"))));
        var registry = new AdapterRegistry([host]);
        host.Registry = registry;
        var db = new Database(fixture.Source, registry.Policies(config));
        var principals = new Principals(fixture.Source);
        var graph = await principals.System(Principals.GraphName, default);
        var map = new RelationshipHost(db, () => RelationshipHostConfiguration.From(config, graph, Path.Combine(root, "state")),
            c => new CatalogRelationshipSource(c, registry, (wanted, ct) => CatalogReader.Inventory(db, c.Principal, wanted, ct)), registry);
        return new(host, registry, db, map, new DashboardStore(fixture.Source), (await principals.SyncApp(Principals.NewToken(), default))!.Value,
            await Scoped.Principal(fixture.Source, "team-house-" + Guid.NewGuid().ToString("N")[..6], "harness"));
    }

    async Task Clean() => await Scoped.Execute(fixture.Source, """
        DELETE FROM handoff_pickups; DELETE FROM dispatch_log; DELETE FROM memory_work_claims;
        DELETE FROM work_receipts; DELETE FROM work_lanes; DELETE FROM work_approvals; DELETE FROM dispatch_leads; DELETE FROM dispatch_settings;
        DELETE FROM agent_actions; DELETE FROM agent_turns; DELETE FROM agent_threads;
        DELETE FROM connector_requests; DELETE FROM connector_events; DELETE FROM connector_connections;
        """);

    static async Task<Connection> Connect(Stack s, FakeT3 t3)
    {
        var (id, url, _, _) = await s.Runtime.StartSignIn(FakeT3.Origin, RhythmConfig.Household, "DEMO T3", null, null, default);
        var c = await s.Runtime.FinishSignIn(id, t3.Approve(url), s.App, default);
        await s.Runtime.Map(c.Id, FakeT3.MappedProject, "agent-demo", new HashSet<string> { "agent-demo", AgentTeam.Handoffs }, s.App, default);
        // The personal project: the T3 project mapped to agent-handoffs.
        await s.Runtime.Map(c.Id, FakeT3.OtherProject, AgentTeam.Handoffs, new HashSet<string> { "agent-demo", AgentTeam.Handoffs }, s.App, default);
        await s.Host.SetMode(c.Id, Connection.Operate, s.App, default);
        await s.Runtime.ObserveAll(default);
        return (await s.Host.Store.Connection(c.Id, default))!;
    }

    // An Agents dashboard: every team write but Projects' own (close, status, note, grill, package), within the twelve a page
    // may declare, and the session writes its tests send.
    async Task<(Guid Id, int Version)> Dashboard(Stack s, bool edits = true)
    {
        var draft = new DashboardDraft("Agents", "", "<p>Agents</p>", [new("team", "team", null!), new("sessions", "sessions", null!)], "First version.",
            [.. AgentTeam.Verbs.Where(v => v is not ("close" or "status" or "note" or "grill" or "package")).Select(v => new DashboardWrite(v, "team", Verb: v)), new("model", "session", Verb: "model"), new("steer", "session", Verb: "steer"), new("interrupt", "session", Verb: "interrupt")]);
        Assert.Null(draft.Problem());
        var (id, version) = await s.Dashboards.Save(s.House, null, null, draft, [], "First version.", default);
        if (edits) await s.Dashboards.AllowEdits(s.App, id, version, true, default);
        return (id, version);
    }

    static async Task<JsonObject> Act(Stack s, (Guid Id, int Version) d, string write, object change) =>
        JsonNode.Parse(await s.Writer.Write(s.App, d.Id, d.Version, write, JsonSerializer.SerializeToElement(change), default))!["action"]!.AsObject();

    static async Task<string> Refused(Stack s, (Guid Id, int Version) d, string write, object change)
    {
        var e = await Record.ExceptionAsync(() => s.Writer.Write(s.App, d.Id, d.Version, write, JsonSerializer.SerializeToElement(change), default));
        return Assert.IsAssignableFrom<Exception>(e).Message;
    }

    async Task<JsonObject> Team(Stack s) =>
        (await new DashboardFeeds(s.Db, s.Map, s.Registry, MemoryToolSettings.With("tools: on, work: on")).Read(s.App, [new("team", "team", null!)], false, default))["feeds"]!["team"]!.AsObject();

    async Task<(Guid Id, int Revision)> Work(Stack s, string words, string state = "active")
    {
        var w = (await new MemoryStore(fixture.Source).CreateWork(s.House, new("DEMO: " + words, Project: "agent-demo"), "task", state, null, null,
            MemoryLogins.Mcp, default)).Write;
        return (w.Id, w.Revision);
    }

    async Task<(Guid Id, int Revision)> Note(Stack s, string words, params string[] tags)
    {
        var w = await new MemoryStore(fixture.Source).Create(s.House, new(words, Tags: tags, Project: AgentTeam.Handoffs), MemoryLogins.Mcp, default);
        return (w.Id, w.Revision);
    }

    async Task<long> Count(string sql, params (string, object?)[] args) => Convert.ToInt64(await Scoped.Scalar(fixture.Source, sql, args));

    // This T3 dispatches (paused unless asked), the manual thread its orchestrator.
    async Task Dispatching(Connection c, string mode = DispatchSettings.Paused, bool ship = false) => await Scoped.Execute(fixture.Source, """
        INSERT INTO dispatch_settings(connection_id,mode,orchestrator,project_rules)
          SELECT @c,@m,@t,CASE WHEN @ship THEN jsonb_build_object(p.id::text,'{"ship":true}'::jsonb) ELSE '{}'::jsonb END
          FROM (SELECT (SELECT id FROM memory_projects WHERE slug='agent-demo' LIMIT 1) AS id) p
        ON CONFLICT(connection_id) DO UPDATE SET mode=excluded.mode,project_rules=excluded.project_rules
        """, ("c", c.Id), ("m", mode), ("t", FakeT3.Manual), ("ship", ship));

    async Task SelectDemoAccount(Stack s, Connection connection)
    {
        var models = new ModelStore(fixture.Source);
        await models.Pool(s.Runtime, connection, default);
        await models.SavePool(s.App, connection.Id, [new("acct-a", "acct-a", "drivera", "model-one")], [], null, default);
    }

    // The owner appoints the lead thread by hand for a ticket (dispatch appoint): its lead's id.
    async Task<Guid> Appoint(Connection c, Guid ticket, string reference = "DEMO appointment in its own chat") =>
        await new DispatchStore(fixture.Source).AppointOwner(await new Principals(fixture.Source).System(Dispatcher.OperatorName, default), c.Id, ticket,
            Convert.ToInt32(await Scoped.Scalar(fixture.Source, "SELECT revision FROM memories WHERE id=@i", ("i", ticket))), FakeT3.Lead, reference, default);

    // The grant of a ticket's approval in force, which a dispatch label names.
    async Task<Guid> Grant(Guid ticket) => (Guid)(await Scoped.Scalar(fixture.Source,"SELECT grant_id FROM work_approvals WHERE ticket=@i AND withdrawn_at IS NULL",("i",ticket)))!;

    // A ticket's notices not told yet: event, the thread its role resolves to, id.
    async Task<IReadOnlyList<(string Event, string? Thread, long Id)>> Untold(Connection c, Guid ticket) =>
        [.. (await new DispatchStore(fixture.Source).Untold(c.Id, default)).Where(n => n.Ticket == ticket).Select(n => (n.Event, n.Thread, n.Id))];

    [PostgresFact] public async Task A_lead_appointed_by_hand_keeps_the_claim_and_is_told_when_its_run_ends_with_the_work_open()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s,t3);
        var work = await Work(s,"Verify the demo report at the requested destination.","ready");
        await Dispatching(c);
        var memories = new MemoryStore(fixture.Source);
        var claim = await memories.ClaimWork(s.House,work.Id,null,"DEMO appointed lead",work.Revision,MemoryLogins.Mcp,default);
        var lead = await Appoint(c,work.Id);
        // A repeat with the same thread answers the same lead.
        Assert.Equal(lead,await Appoint(c,work.Id));
        Assert.Equal(FakeT3.Lead,(string?)(await memories.WorkAccountability(s.House,work.Id,default))!["lead"]);
        var renewed = await memories.ClaimWork(s.House,work.Id,claim.Claimed!.Id,null,claim.Write.Revision,MemoryLogins.Mcp,default);
        Assert.True(renewed.Claimed!.Renewed);
        // With no approval in force the owner's own is made, handed to that lead.
        Assert.Equal("owner",await Scoped.Scalar(fixture.Source,"SELECT source FROM work_approvals WHERE ticket=@i AND withdrawn_at IS NULL",("i",work.Id)));
        var store = new DispatchStore(fixture.Source);
        await Scoped.Execute(fixture.Source,"UPDATE agent_threads SET status='completed',active_run_id=NULL,updated_at=now()-interval '5 minutes' WHERE thread_id=@t",("t",FakeT3.Lead));
        await Task.WhenAll(store.CheckAcceptedWork(c.Id,default),store.CheckAcceptedWork(c.Id,default));
        var wake = Assert.Single(await Untold(c,work.Id),n=>n.Event=="missing_outcome");
        Assert.Equal(FakeT3.Lead,wake.Thread);
        Assert.Contains("older tickets without a Completion checks v1",Dispatcher.WakeMessage([new("missing_outcome",work.Id,1,"recover it.")]));
        // The project lets its lead ship: the closing report hands it over, and the lead's verification under a later claim makes it Done.
        await Dispatching(c,ship:true);
        var closing = await WorkReports.Report(fixture.Source,s.House,work.Id,claim.Claimed.Id,claim.Write.Revision,"closing",
            new JsonObject { ["outcome"]="The demo report is published." });
        Assert.Equal("review",(string?)closing["tickets"]![0]!["state"]);
        Assert.Contains(await Untold(c,work.Id),n=>n.Event=="review" && n.Thread==FakeT3.Lead);
        // The lead verifies under its own dispatch label: a plain claim on a ticket handed to a lead is refused (migration 108).
        var verifier = await memories.ClaimWork(s.House,work.Id,null,$"T3 dispatch/{await Grant(work.Id):D}/demo-lead - alpha",(int)closing["tickets"]![0]!["revision"]!,
            MemoryLogins.Mcp,default,"t3/demo-report");
        var verified = await WorkReports.Report(fixture.Source,s.House,work.Id,verifier.Claimed!.Id,await WorkReports.Revision(fixture.Source,work.Id),"receipt",new JsonObject
        {
            ["outcome"]="Read back revision 7.",
            ["verified"]=new JsonObject { ["criterion"]="Verify the demo report at the requested destination.",
                ["evidence"]="Revision 7 passed the destination readback.", ["checks"]=new JsonObject { ["private-main"]="Revision 7 read from the approved branch." } },
        });
        Assert.Equal("done",(string?)verified["tickets"]![0]!["state"]);
        Assert.Empty(t3.Launches);
    }

    [PostgresFact] public async Task A_persons_answer_to_a_leads_check_wakes_the_lead_appointed_by_hand()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s,t3);
        var d = await Dashboard(s);
        var ticket = await Work(s,"Demo call service deployed and checked. An owner must sign in and exercise a real call.","active");
        await Dispatching(c,DispatchSettings.On);
        await SelectDemoAccount(s, c);
        t3.Threads[FakeT3.Lead].Model = "model-one";
        await s.Runtime.ObserveAll(default);
        var memories = new MemoryStore(fixture.Source);
        var claim = await memories.ClaimWork(s.House,ticket.Id,null,"DEMO appointed lead",ticket.Revision,MemoryLogins.Mcp,default);
        await Appoint(c,ticket.Id);
        // The lead asks a person to run something: a check under Needs you. With memory scopes off the household's shared
        // login answers it too, though it names alex (migration 110; scopes on: SharedLoginCheckTests).
        var check = await WorkReports.Report(fixture.Source,s.House,ticket.Id,claim.Claimed!.Id,claim.Write.Revision,"check",new JsonObject
        {
            ["outcome"]="A live call needs the owner.",
            ["check"]=new JsonObject { ["owner"]="alex", ["action"]="Sign in and run one live call.", ["reason"]="The test requires the owner's account.",
                ["resumes"]="The same lead records the result and verifies the release." },
        });
        var key = (Guid)(await Scoped.Scalar(fixture.Source,"SELECT id FROM work_receipts WHERE ticket=@i AND kind='check' ORDER BY sequence DESC LIMIT 1",("i",ticket.Id)))!;
        await memories.ReleaseWork(s.House,ticket.Id,claim.Claimed.Id,MemoryLogins.Mcp,default);
        var card = Assert.Single((await Team(s))["decisions"]!.AsArray(),x=>(string?)x!["work"] == ticket.Id.ToString("D"))!;
        Assert.Equal(key.ToString("D"),(string?)card["key"]);
        Assert.True((bool)card["canAnswer"]!);
        Assert.Null(card["whoAnswers"]);
        var change = new { work=ticket.Id, decision=key, choice="B", revision=(int)card["revision"]! };
        var person = await Scoped.Principal(fixture.Source,"demo-personal-test","app","alex");
        var team = new AgentTeam(fixture.Source,s.Runtime);
        var body = JsonSerializer.SerializeToElement(change);
        await Task.WhenAll(team.Act(person,d.Id,d.Version,"answer","answer",body,null,default),team.Act(person,d.Id,d.Version,"answer","answer",body,null,default));
        Assert.DoesNotContain((await Team(s))["decisions"]!.AsArray(),x=>(string?)x!["work"] == ticket.Id.ToString("D"));
        var told = Assert.Single(await Untold(c,ticket.Id),n=>n.Event=="owner_answer");
        Assert.Equal(FakeT3.Lead,told.Thread);
        Assert.Equal("B",(string?)(await memories.WorkAccountability(s.House,ticket.Id,default))!["answer"]);
        await s.Host.Dispatch.Tick(default);
        await s.Host.Dispatch.Tick(default);
        Assert.Single(t3.Threads[FakeT3.Lead].Items,m=>m.Text.Contains("owner_answer on ticket "+ticket.Id));
        await Scoped.Execute(fixture.Source,"""
            UPDATE agent_threads SET latest_run_id='demo-after-answer',active_run_id=NULL,status='completed',updated_at=now()-interval '4 minutes' WHERE thread_id=@lead;
            UPDATE agent_actions SET created_at=now()-interval '12 minutes' WHERE target=@lead;
            UPDATE work_receipts SET written_at=now()-interval '5 minutes' WHERE ticket=@i;
            INSERT INTO agent_turns(connection_id,thread_id,run_id,status,started_at,completed_at) VALUES(@c,@lead,'demo-after-answer','completed',now(),now())
            """,("c",c.Id),("lead",FakeT3.Lead),("i",ticket.Id));
        await new DispatchStore(fixture.Source).CheckAcceptedWork(c.Id,default);
        Assert.Single(await Untold(c,ticket.Id),n=>n.Event=="missing_outcome" && n.Thread==FakeT3.Lead);
        Assert.Empty(t3.Launches);
    }

    [PostgresFact] public async Task An_evidence_ticket_finishes_against_its_own_criterion_while_the_milestone_keeps_team_QA()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s,t3);
        var memories = new MemoryStore(fixture.Source);
        var store = new DispatchStore(fixture.Source);
        var child = await Work(s,"Publish the evidence report with observed blockers.\nCompletion checks v1: private-main, test-device","review");
        var parent = (await memories.CreateWork(s.House,new("Milestone: complete physical QA (DEMO)",Project:"agent-demo"),"feature","review",null,null,MemoryLogins.Mcp,default)).Write;
        await memories.Link(s.House,parent.Id,child.Id,MemoryWork.DependsOn,null,MemoryLogins.Mcp,default,work:true);
        await Dispatching(c,DispatchSettings.On,ship:true);
        await Appoint(c,parent.Id);
        await Appoint(c,child.Id);
        // The lead's team action with its timed check, reported under a claim on each.
        var team = new JsonObject { ["owner"]="device QA", ["action"]="Inspect the device when it arrives.",
            ["trigger"]="Equipment desk confirms arrival.", ["check_at"]=DateTimeOffset.UtcNow.AddHours(3).ToString("O") };
        // The milestone takes no dispatch label, so its lead claims it under a plain one; the child, handed to the lead, takes
        // only its dispatch label (migration 108).
        foreach (var id in new[] { parent.Id, child.Id })
        {
            var held = id == parent.Id ? await memories.ClaimWork(s.House,id,null,"DEMO lead",null,MemoryLogins.Mcp,default)
                : await memories.ClaimWork(s.House,id,null,$"T3 dispatch/{await Grant(id):D}/demo-lead - alpha",null,MemoryLogins.Mcp,default,"t3/demo-qa");
            await WorkReports.Report(fixture.Source,s.House,id,held.Claimed!.Id,await WorkReports.Revision(fixture.Source,id),"receipt",new JsonObject { ["outcome"]="QA planned.", ["next"]=team.DeepClone() });
            await memories.ReleaseWork(s.House,id,held.Claimed.Id,MemoryLogins.Mcp,default);
        }
        var claim = await memories.ClaimWork(s.House,child.Id,null,$"T3 dispatch/{await Grant(child.Id):D}/demo-verifier - alpha",null,MemoryLogins.Mcp,default,"t3/demo-qa");
        var proof = new JsonObject { ["criterion"]="Publish the evidence report with observed blockers.",
            ["evidence"]="Report revision 12 documents the unavailable physical test and its owner.", ["checks"]=new JsonObject { ["private-main"]="Report revision 12 read back." } };
        Task<JsonObject> Finish(JsonObject? verified) => WorkReports.Report(fixture.Source,s.House,child.Id,claim.Claimed!.Id,WorkReports.Revision(fixture.Source,child.Id).GetAwaiter().GetResult(),"receipt",
            new JsonObject { ["outcome"]="Evidence verified.", ["verified"]=verified?.DeepClone() });
        // Its status moves only by evidence: done through update_work is refused.
        Assert.Equal("evidence", (await Assert.ThrowsAsync<MemoryRefused>(async ()=>await memories.UpdateWork(s.House,child.Id,null,"done",null,false,"Evidence verified.",
            await WorkReports.Revision(fixture.Source,child.Id),MemoryLogins.Mcp,default,claim:claim.Claimed!.Id))).Code);
        Assert.Contains("test-device", (await Assert.ThrowsAsync<MemoryRefused>(()=>Finish(proof))).Message);
        proof["checks"]!["test-device"]="Report read back on the test device; physical QA remains on the milestone.";
        Assert.Equal("done",(string?)(await Finish(proof))["tickets"]![0]!["state"]);
        Assert.Equal("verified",(string?)(await memories.WorkAccountability(s.House,child.Id,default))!["outcome"]!["kind"]);
        Assert.Equal("review",(await memories.Get(s.House,parent.Id,default))!.Work!.State);
        Assert.Equal("device QA",(string?)(await store.Views([parent.Id],default))[parent.Id]["next"]);
        Assert.DoesNotContain((await Team(s))["decisions"]!.AsArray(),x=>(string?)x!["work"] == parent.Id.ToString("D"));
        Assert.DoesNotContain(await Untold(c,parent.Id),n=>n.Event is "team_check" or "lead_escalation");
        // Time passes and the lead receives one check, even across concurrent passes.
        await Scoped.Execute(fixture.Source,"""
            UPDATE work_receipts SET detail=jsonb_set(detail,'{checkAt}',to_jsonb((now()-interval '1 minute')::text)),written_at=now()-interval '10 minutes' WHERE ticket=@i;
            UPDATE agent_threads SET status='completed',active_run_id=NULL,updated_at=now()-interval '3 minutes' WHERE thread_id=@lead
            """,("i",parent.Id),("lead",FakeT3.Lead));
        await Task.WhenAll(store.CheckAcceptedWork(c.Id,default),store.CheckAcceptedWork(c.Id,default));
        var check = Assert.Single(await Untold(c,parent.Id),n=>n.Event=="team_check");
        Assert.Equal(FakeT3.Lead,check.Thread);
        await store.Told([check.Id],default);
        await store.CheckAcceptedWork(c.Id,default);
        Assert.DoesNotContain(await Untold(c,parent.Id),n=>n.Event is "team_check" or "lead_escalation");
        await Scoped.Execute(fixture.Source,"""
            UPDATE agent_threads SET latest_run_id='demo-followup' WHERE thread_id=@lead;
            INSERT INTO agent_turns(connection_id,thread_id,run_id,status,started_at,completed_at) VALUES(@c,@lead,'demo-followup','completed',now(),now())
            """,("c",c.Id),("lead",FakeT3.Lead));
        await Task.WhenAll(store.CheckAcceptedWork(c.Id,default),store.CheckAcceptedWork(c.Id,default));
        var escalated = Assert.Single(await Untold(c,parent.Id),n=>n.Event=="lead_escalation");
        Assert.Equal(FakeT3.Manual,escalated.Thread);
        var parentClaim = await memories.ClaimWork(s.House,parent.Id,null,"DEMO QA lead",null,MemoryLogins.Mcp,default);
        var finalProof = new JsonObject { ["criterion"]="complete physical QA", ["evidence"]="The team subsequently tested the physical device." };
        await Assert.ThrowsAsync<MemoryRefused>(()=>memories.UpdateWork(s.House,parent.Id,null,"done",null,false,"Physical QA passed.",
            parentClaim.Write.Revision,MemoryLogins.Mcp,default,claim:parentClaim.Claimed!.Id));
        // The milestone's verification keeps it in Review for the owner, and ends the claim.
        var milestone = await WorkReports.Report(fixture.Source,s.House,parent.Id,parentClaim.Claimed!.Id,parentClaim.Write.Revision,"receipt",
            new JsonObject { ["outcome"]="Physical QA passed.", ["verified"]=finalProof });
        Assert.Equal(("review",true),((string?)milestone["tickets"]![0]!["state"],(bool)milestone["tickets"]![0]!["claimEnded"]!));
        Assert.True((await memories.ReleaseWork(s.House,parent.Id,parentClaim.Claimed.Id,MemoryLogins.Mcp,default)).Write.Unchanged);
        Assert.Equal("person",(string?)(await store.Views([parent.Id],default))[parent.Id]["next"]);
        var close = await memories.UpdateWork(s.App,parent.Id,null,"done",null,false,"Physical QA verified and accepted.",
            (await memories.Get(s.House,parent.Id,default))!.Revision,new MemoryCall("app","DEMO app"),default);
        Assert.Equal("done",close.Work.State);
        Assert.Empty(t3.Launches);
    }

    // The work layer on Agent Team: a lane's ship check is a person action under Needs you, Mark completed makes the lane's
    // verified tickets Done, the latest delivery is the verified receipt, and the timeline says what was reported.
    [PostgresFact] public async Task A_ship_check_waits_under_needs_you_and_mark_completed_finishes_the_lane()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Connect(s, t3);
        var d = await Dashboard(s);
        var work = await Work(s, "Fit the shed door.", "ready");
        var memories = new MemoryStore(fixture.Source);
        await memories.ClaimWork(s.House, work.Id, null, "DEMO worker", work.Revision, MemoryLogins.Mcp, default, "feature/shed-door");
        await WorkReports.Close(fixture.Source, s.House, work.Id, "Door hung and latched.");
        await memories.ClaimWork(s.House, work.Id, null, "DEMO lead", await WorkReports.Revision(fixture.Source, work.Id), MemoryLogins.Mcp, default);
        var verified = await WorkReports.Verify(fixture.Source, s.House, work.Id, "Fit the shed door.", "The door closes flush and latches.",
            new JsonObject { ["site"] = "Checked on site." });
        Assert.Equal("owner", (string?)verified["waitingFor"]);
        var check = Guid.Parse((string)verified["checks"]![0]!);
        var feed = await Team(s);
        var card = Assert.Single(feed["decisions"]!.AsArray(), x => (string?)x!["work"] == work.Id.ToString("D"))!;
        Assert.Equal((check.ToString("D"), true, true, "household"), ((string?)card["key"], (bool)card["action"]!, (bool)card["canAnswer"]!, (string?)card["owner"]));
        Assert.Equal(["Completed", "Didn't work"], card["options"]!.AsArray().Select(o => (string)o!["text"]!));
        Assert.Contains("feature/shed-door", (string)card["question"]!);
        Assert.Contains(feed["timeline"]!.AsArray(), x => ((string?)x!["text"])!.StartsWith("Closing report on feature/shed-door"));
        // Mark completed: answered once, the ticket is Done and its lane merged; nothing is appended to the ticket.
        await Act(s, d, "answer", new { work = work.Id, decision = check, choice = "A", revision = (int)card["revision"]! });
        Assert.Equal("done", (await memories.Get(s.House, work.Id, default))!.Work!.State);
        Assert.DoesNotContain("Work outcome answer", (await memories.Get(s.House, work.Id, default))!.Content);
        feed = await Team(s);
        Assert.DoesNotContain(feed["decisions"]!.AsArray(), x => (string?)x!["work"] == work.Id.ToString("D"));
        var delivery = feed["projects"]!.AsArray().Select(p => p!["delivery"]).OfType<JsonObject>().Single();
        Assert.Equal(("The door closes flush and latches.", "site"), ((string?)delivery["evidence"], (string?)delivery["checks"]![0]));
    }

    // One way to ask (docs/dev/agent-team.md#questions-in-a-thread): a Decision v1 line on a ticket is history. It is not
    // shown under Needs you, a key of one is no check to answer, and it holds no verification up.
    [PostgresFact] public async Task A_decision_line_on_a_ticket_is_history_and_its_key_answers_nothing()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Connect(s, t3);
        var d = await Dashboard(s);
        var work = await Work(s, "notify the host\nDecision v1: Notify the host before joining? | A: Notify first | B: Join silently | recommended: A");
        Assert.Empty((await Team(s))["decisions"]!.AsArray());
        Assert.Equal("decision is the check's id, as the feed gives it.",
            await Refused(s, d, "answer", new { work = work.Id, decision = "0a1b2c3d", choice = "A", revision = work.Revision }));
        Assert.Equal(work.Revision, Convert.ToInt32(await Scoped.Scalar(fixture.Source, "SELECT revision FROM memories WHERE id=@i", ("i", work.Id))));
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE ticket=@i", ("i", work.Id)));
    }

    [PostgresFact] public async Task Dispatch_is_paused_and_resumed_from_the_page_with_no_generation()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var off = await Dashboard(s, edits: false);
        var d = await Dashboard(s);
        // An install with no T3 dispatching, or dispatch off: the operator turns it on, not a page.
        Assert.False((bool)(await Team(s))["dispatch"]!["pause"]!["ok"]!);
        Assert.Contains("Dispatch is not configured", await Refused(s, d, "dispatch", new { mode = "paused" }));
        await Scoped.Execute(fixture.Source, "INSERT INTO dispatch_settings(connection_id,mode,board) VALUES(@c,'off',(SELECT id FROM dashboards LIMIT 1))", ("c", c.Id));
        Assert.Contains("Dispatch is off. An operator turns it on with rhythm dispatch resume.", await Refused(s, d, "dispatch", new { mode = "paused" }));
        await Scoped.Execute(fixture.Source, "UPDATE dispatch_settings SET mode='on'");
        Assert.True((bool)(await Team(s))["dispatch"]!["pause"]!["ok"]!);
        Assert.Contains("edits", (await Refused(s, off, "dispatch", new { mode = "paused" })).ToLowerInvariant());
        Assert.Contains("mode is paused or on", await Refused(s, d, "dispatch", new { mode = "off" }));
        // A generation is no field of it any more.
        Assert.Contains("generation", await Refused(s, d, "dispatch", new { mode = "paused", generation = 2 }));

        Assert.Equal("confirmed", (string?)(await Act(s, d, "dispatch", new { mode = "paused" }))["state"]);
        Assert.Equal(("paused", c.Id.ToString("D")), ((string?)(await Team(s))["dispatch"]!["mode"], (string?)(await Team(s))["dispatch"]!["connection"]));
        Assert.Equal("unchanged", (string?)(await Act(s, d, "dispatch", new { mode = "paused", connection = c.Id }))["state"]);
        Assert.Equal("confirmed", (string?)(await Act(s, d, "dispatch", new { mode = "on" }))["state"]);
        Assert.Equal(2L, await Count("SELECT count(*) FROM dispatch_log WHERE event='mode' AND reason LIKE '%from Agent Team.'"));
        Assert.Contains((await Team(s))["timeline"]!.AsArray(), e => (string?)e!["text"] == "Dispatch paused · running work continues, no new launches" && (string?)e["kind"] == "dispatch");
        // The old verb is a verb like any other the team write doesn't take: refused with the verbs it does.
        var old = await new AgentTeam(fixture.Source, s.Runtime).Act(s.App, d.Id, d.Version, "pickup", "pickup", JsonSerializer.SerializeToElement(new { mode = "paused" }), null, default)
            .ContinueWith(x => x.Exception?.InnerException?.Message);
        Assert.Equal("A team write's verb is answer, dispatch, handoff, pool, limit, rules, close, status, note, grill, charter, package.", old);
        // Off is the operator's: a page can't turn it on.
        await Scoped.Execute(fixture.Source, "UPDATE dispatch_settings SET mode='off'");
        Assert.Contains("Dispatch is off", await Refused(s, d, "dispatch", new { mode = "on" }));
    }

    [PostgresFact] public async Task A_hand_off_is_continued_once_in_a_personal_t3_session()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var off = await Dashboard(s, edits: false);
        var d = await Dashboard(s);
        var note = await Note(s, "OPEN hand-off from DEMO desk - demo-agent: DEMO brainstorm the widgets\nWhere: a fictional notebook.", "handoff", "agent:demo-agent");
        var copied = await Note(s, "OPEN hand-off from DEMO desk - demo-helper: DEMO practice questions", "handoff");
        var work = await Work(s, "not a hand-off");
        var bare = await Note(s, "OPEN handoff: DEMO shed list", "handoff");
        var listed = (await Team(s))["handoffs"]!.AsArray().Select(h => h!.AsObject()).ToArray();
        // The subject alone, with or without "from <who>", "hand-off" or "handoff".
        var shed = listed.Single(h => (string?)h["id"] == bare.Id.ToString("D"));
        Assert.Equal(("DEMO shed list", (string?)null), ((string?)shed["title"], (string?)shed["from"]));
        var brainstorm = listed.Single(h => (string?)h["id"] == note.Id.ToString("D"));
        Assert.Equal(("open", "DEMO brainstorm the widgets", "DEMO desk - demo-agent"), ((string?)brainstorm["state"], (string?)brainstorm["title"], (string?)brainstorm["from"]));
        Assert.True((bool)(await Team(s))["personal"]!["ok"]!);

        var request = Guid.NewGuid();
        Assert.Contains("edits", (await Refused(s, off, "handoff", new { note = note.Id, revision = note.Revision, how = "t3", request })).ToLowerInvariant());
        Assert.Contains("changed since this page read it", await Refused(s, d, "handoff", new { note = note.Id, revision = note.Revision + 1, how = "t3", request }));
        Assert.Equal("That isn't a hand-off here.", await Refused(s, d, "handoff", new { note = work.Id, revision = work.Revision, how = "copy" }));
        Assert.Contains("request is this action's own id", await Refused(s, d, "handoff", new { note = note.Id, revision = note.Revision, how = "t3" }));

        var started = await Act(s, d, "handoff", new { note = note.Id, revision = note.Revision, how = "t3", request });
        Assert.NotNull((string?)started["thread"]);
        var launch = Assert.Single(t3.Launches);
        // In the personal project, at full access, on the first target of the model pool that can run (no pin), told to read
        // the note itself: none of its words travel.
        Assert.Equal((FakeT3.OtherProject, "full-access"), ((string?)launch["projectId"], (string?)launch["runtimeMode"]));
        Assert.Equal(("acct-a", "model-one"), ((string?)launch["modelSelection"]?["instanceId"], (string?)launch["modelSelection"]?["model"]));
        Assert.Contains(note.Id.ToString("D"), (string)launch["message"]!);
        Assert.DoesNotContain("fictional notebook", (string)launch["message"]!);
        // The same click again is the same action; a second pickup, by any way, is refused.
        Assert.Equal((string?)started["thread"], (string?)(await Act(s, d, "handoff", new { note = note.Id, revision = note.Revision, how = "t3", request }))["thread"]);
        Assert.Single(t3.Launches);
        Assert.Contains("a hand-off is continued once", await Refused(s, d, "handoff", new { note = note.Id, revision = note.Revision, how = "copy" }));
        Assert.Contains("a hand-off is continued once", await Refused(s, d, "handoff", new { note = note.Id, revision = note.Revision, how = "t3", request = Guid.NewGuid() }));
        var picked = (await Team(s))["handoffs"]!.AsArray().Single(h => (string?)h!["id"] == note.Id.ToString("D"))!;
        Assert.Equal(("picked_up", "t3", (string?)started["thread"]), ((string?)picked["state"], (string?)picked["how"], (string?)picked["thread"]));
        // Picked up by the session, by its label; a person's pickup by a name, never "a person".
        Assert.Equal("Hand-off: DEMO brainstorm the widgets - acct-a", (string?)picked["by"]);

        // Copied for another app: picked up by the person; then done, and done stays done.
        Assert.Equal("confirmed", (string?)(await Act(s, d, "handoff", new { note = copied.Id, revision = copied.Revision, how = "copy" }))["state"]);
        Assert.Contains("picked it up already", await Refused(s, d, "handoff", new { note = copied.Id, revision = copied.Revision, how = "copy" }));
        var by = (string?)(await Team(s))["handoffs"]!.AsArray().Single(h => (string?)h!["id"] == copied.Id.ToString("D"))!["by"];
        Assert.False(string.IsNullOrEmpty(by));
        Assert.NotEqual("a person", by);
        Assert.Equal("confirmed", (string?)(await Act(s, d, "handoff", new { note = copied.Id, revision = copied.Revision, how = "done" }))["state"]);
        Assert.Equal("That hand-off is done.", await Refused(s, d, "handoff", new { note = copied.Id, revision = copied.Revision, how = "copy" }));
        Assert.Equal("done", (string?)(await Team(s))["handoffs"]!.AsArray().Single(h => (string?)h!["id"] == copied.Id.ToString("D"))!["state"]);
        Assert.Contains((await Team(s))["timeline"]!.AsArray(), e => (string?)e!["kind"] == "handoff");

        // Without a personal project, Continue in T3 says how to get one.
        await s.Runtime.Map(c.Id, FakeT3.OtherProject, null, new HashSet<string>(), s.App, default);
        var fresh = await Note(s, "OPEN hand-off from DEMO desk - demo-helper: DEMO another", "handoff");
        Assert.Contains("Map a T3 project to the agent-handoffs collection", await Refused(s, d, "handoff", new { note = fresh.Id, revision = fresh.Revision, how = "t3", request = Guid.NewGuid() }));
        Assert.Equal(0L, await Count("SELECT count(*) FROM handoff_pickups WHERE memory_id=@n", ("n", fresh.Id)));
    }

    [PostgresFact] public async Task A_model_is_switched_in_the_same_thread_and_a_workers_own_claim_leaves_its_controls_to_a_person()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var off = await Dashboard(s, edits: false);
        var d = await Dashboard(s);
        Assert.Contains("edits", (await Refused(s, off, "model", new { connection = c.Id, thread = FakeT3.Manual, target = "acct-b", request = Guid.NewGuid() })).ToLowerInvariant());
        Assert.Contains("target is one of acct-a, acct-b, acct-c", await Refused(s, d, "model", new { connection = c.Id, thread = FakeT3.Manual, target = "acct-b@high", request = Guid.NewGuid() }));
        Assert.Contains("isn't one Rhythm observes", await Refused(s, d, "model", new { connection = c.Id, thread = "thread-demo-none", target = "acct-b", request = Guid.NewGuid() }));
        // The choices are the pool's targets (with no pool saved, one per instance T3 lists).
        Assert.Equal(["acct-a", "acct-b", "acct-c"], (await s.Runtime.Feed(null, default))["models"]!.AsArray().Select(m => (string)m!["target"]!).ToArray());

        var switched = await Act(s, d, "model", new { connection = c.Id, thread = FakeT3.Manual, target = "acct-b", request = Guid.NewGuid() });
        Assert.Equal("confirmed", (string?)switched["state"]);
        Assert.Contains((FakeT3.Manual, "model-two"), t3.Configured);
        Assert.Equal(0, t3.Count("t3_thread_launch"));
        // A session that holds a question for a person is not switched: T3 would end the question.
        t3.Ask(FakeT3.Manual, "DEMO which colour?", FakeT3.Item("DEMO which colour?", ("Red", null, null), ("Blue", null, null)));
        await s.Runtime.ObserveAll(default);
        Assert.Equal("Answer its question first.", await Refused(s, d, "model", new { connection = c.Id, thread = FakeT3.Manual, target = "acct-a", request = Guid.NewGuid() }));

        // A dispatched worker's own claim, in the lane it works in, makes no other owner of it: a person may still message it.
        // Another session in the same lane (not one dispatch started) stays with the claim's holder.
        var work = await Work(s, "a worker's own claim", "ready");
        await Dispatching(c);
        await SelectDemoAccount(s, c);
        t3.Threads[FakeT3.Child].Model = "model-one";
        await s.Runtime.ObserveAll(default);
        await Appoint(c, work.Id);
        var grant = (Guid)(await Scoped.Scalar(fixture.Source, "SELECT grant_id FROM work_approvals WHERE ticket=@i AND withdrawn_at IS NULL", ("i", work.Id)))!;
        await new MemoryStore(fixture.Source).ClaimWork(s.House, work.Id, null, $"T3 dispatch/{grant:D}/demo-worker - acct-a",
            Convert.ToInt32(await Scoped.Scalar(fixture.Source, "SELECT revision FROM memories WHERE id=@i", ("i", work.Id))), MemoryLogins.Mcp, default, "t3/demo-own");
        await Scoped.Execute(fixture.Source, "UPDATE work_lanes SET threads=ARRAY[@t,@u] WHERE tickets @> ARRAY[@i]", ("i", work.Id), ("t", FakeT3.Child),
            ("u", FakeT3.TwinB));
        var sessions = (await new DashboardFeeds(s.Db, s.Map, s.Registry, MemoryToolSettings.With("tools: on, work: on"))
            .Read(s.App, [new("sessions", "sessions", null!)], false, default))["feeds"]!["sessions"]!["sessions"]!.AsArray();
        Assert.True((bool)sessions.Single(x => (string?)x!["thread"] == FakeT3.Child)!["controls"]!["steer"]!["ok"]!);
        Assert.Contains("holds the work this session works on", (string?)sessions.Single(x => (string?)x!["thread"] == FakeT3.TwinB)!["controls"]!["steer"]!["reason"]);
        Assert.Equal("confirmed", (string?)(await Act(s, d, "steer", new { connection = c.Id, thread = FakeT3.Child, message = "DEMO: carry on", request = Guid.NewGuid() }))["state"]);
    }

    [PostgresFact] public async Task Continue_in_t3_waits_with_its_reason_when_no_model_can_run()
    {
        await Clean();
        var t3 = new FakeT3();
        // T3 lists every instance with a constraint: no target of the pool can run.
        foreach (var i in t3.ProviderEnabled.Keys.ToArray()) t3.ProviderEnabled[i] = false;
        var s = await Start(t3);
        await Connect(s, t3);
        var d = await Dashboard(s);
        var note = await Note(s, "OPEN hand-off from DEMO desk - demo-agent: DEMO waits for a model", "handoff");
        var personal = (await Team(s))["personal"]!;
        Assert.Equal((false, "not_ready"), ((bool)personal["ok"]!, (string?)personal["state"]));
        Assert.StartsWith("Not ready: no model can run a hand-off session now", (string?)personal["reason"]);
        Assert.Contains("Not ready", await Refused(s, d, "handoff", new { note = note.Id, revision = note.Revision, how = "t3", request = Guid.NewGuid() }));
        Assert.Empty(t3.Launches);
        Assert.Equal(0L, await Count("SELECT count(*) FROM handoff_pickups WHERE memory_id=@n", ("n", note.Id)));
    }

    [PostgresFact] public async Task An_interrupt_is_confirmed_within_seconds_and_a_session_says_what_it_waits_on()
    {
        await Clean();
        var t3 = new FakeT3 { InterruptLag = 2 };
        t3.Threads[FakeT3.Lead].PendingRequests = 1;
        t3.Threads[FakeT3.Lead].BackgroundTasks = 2;
        t3.Threads[FakeT3.Lead].BlockedOnWait = true;
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        // What each session waits on, as T3 lists it: requests held for approval, background tasks, a thread it waits on.
        var sessions = (await new DashboardFeeds(s.Db, s.Map, s.Registry, MemoryToolSettings.With("tools: on, work: on"))
            .Read(s.App, [new("sessions", "sessions", null!)], false, default))["feeds"]!["sessions"]!["sessions"]!.AsArray();
        var lead = sessions.Single(x => (string?)x!["thread"] == FakeT3.Lead)!;
        Assert.Equal((1, 2, true), ((int)lead["pendingRequests"]!, (int)lead["backgroundTasks"]!, (bool)lead["blockedOnThreadWait"]!));
        var manual = sessions.Single(x => (string?)x!["thread"] == FakeT3.Manual)!;
        Assert.Equal((0, 0, false), ((int)manual["pendingRequests"]!, (int)manual["backgroundTasks"]!, (bool)manual["blockedOnThreadWait"]!));

        // T3 stops the run a moment after it answers: the run is read again at once, so the interrupt confirms in seconds.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var stop = await Act(s, d, "interrupt", new { connection = c.Id, thread = FakeT3.Manual, run = "run-manual-2", request = Guid.NewGuid() });
        Assert.Equal("confirmed", (string?)stop["state"]);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(T3Runtime.InterruptChecks + 2));
        Assert.Equal(1, t3.Count("t3_thread_interrupt"));
        Assert.Equal("interrupted", (string?)await Scoped.Scalar(fixture.Source, "SELECT status FROM agent_turns WHERE run_id='run-manual-2'"));
        Assert.Equal("interrupted", (string?)await Scoped.Scalar(fixture.Source, "SELECT status FROM agent_threads WHERE thread_id=@t", ("t", FakeT3.Manual)));
    }

    // A session that runs a turn with a follow-up queued behind it (a lead's or a person's message in T3): T3 lists the queued
    // run as its latest, and from 0.1.13 cancels a queued run that an interrupt names. Interrupt names the turn in progress,
    // and T3 then starts the follow-up, as it does after any interrupt.
    [PostgresFact] public async Task Interrupt_stops_the_turn_in_progress_not_the_follow_up_queued_behind_it()
    {
        await Clean();
        var t3 = new FakeT3();
        t3.Threads[FakeT3.Manual].Runs = [("run-manual-1", "completed", "model-demo"), ("run-manual-2", "running", null), ("run-manual-3", "queued", null)];
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        async Task<JsonObject> Controls() => (await new DashboardFeeds(s.Db, s.Map, s.Registry, MemoryToolSettings.With("tools: on, work: on"))
            .Read(s.App, [new("sessions", "sessions", null!)], false, default))["feeds"]!["sessions"]!["sessions"]!.AsArray()
            .Single(x => (string?)x!["thread"] == FakeT3.Manual)!["controls"]!.AsObject();
        string Status(string run) => t3.Threads[FakeT3.Manual].Runs.Single(r => r.Id == run).Status;

        // The control names the turn in progress, though T3 lists the queued follow-up as the session's latest run.
        var interrupt = (await Controls())["interrupt"]!;
        Assert.Equal((true, "run-manual-2"), ((bool)interrupt["ok"]!, (string?)interrupt["run"]));

        // A write that names the queued run is refused before T3 is asked, and nothing is cancelled.
        Assert.Contains("queued behind the turn in progress",
            await Refused(s, d, "interrupt", new { connection = c.Id, thread = FakeT3.Manual, run = "run-manual-3", request = Guid.NewGuid() }));
        Assert.Equal(0, t3.Count("t3_thread_interrupt"));
        Assert.Equal(("running", "queued"), (Status("run-manual-2"), Status("run-manual-3")));

        // The page sends what the control gives: the turn in progress stops, and the follow-up was not cancelled: T3 starts it.
        var stop = await Act(s, d, "interrupt", new { connection = c.Id, thread = FakeT3.Manual, run = (string)interrupt["run"]!, request = Guid.NewGuid() });
        Assert.Equal("confirmed", (string?)stop["state"]);
        Assert.Equal(1, t3.Count("t3_thread_interrupt"));
        Assert.Equal(("interrupted", "running"), (Status("run-manual-2"), Status("run-manual-3")));
        Assert.Equal("interrupted", (string?)await Scoped.Scalar(fixture.Source, "SELECT status FROM agent_turns WHERE run_id='run-manual-2'"));

        // One more pass: nothing else is sent, and the follow-up runs on.
        await s.Runtime.ObserveAll(default);
        await s.Runtime.Reconcile(default);
        Assert.Equal(1, t3.Count("t3_thread_interrupt"));
        Assert.Equal(("interrupted", "running"), (Status("run-manual-2"), Status("run-manual-3")));
        // The control now names the follow-up, the turn in progress.
        Assert.Equal("run-manual-3", (string?)(await Controls())["interrupt"]!["run"]);
    }

    // A follow-up queued with nothing running (T3 holds its queue after a Stop, or the session is between turns): no run is
    // named, so nothing queued is cancelled; T3 says nothing was running.
    [PostgresFact] public async Task Interrupt_with_only_a_queued_follow_up_cancels_nothing()
    {
        await Clean();
        var t3 = new FakeT3();
        t3.Threads[FakeT3.Manual].Status = "completed";
        t3.Threads[FakeT3.Manual].Runs = [("run-manual-1", "completed", "model-demo"), ("run-manual-2", "queued", null)];
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        var interrupt = (await new DashboardFeeds(s.Db, s.Map, s.Registry, MemoryToolSettings.With("tools: on, work: on"))
            .Read(s.App, [new("sessions", "sessions", null!)], false, default))["feeds"]!["sessions"]!["sessions"]!.AsArray()
            .Single(x => (string?)x!["thread"] == FakeT3.Manual)!["controls"]!["interrupt"]!;
        Assert.Equal((true, null), ((bool)interrupt["ok"]!, (string?)interrupt["run"]));
        var stop = await Act(s, d, "interrupt", new { connection = c.Id, thread = FakeT3.Manual, request = Guid.NewGuid() });
        Assert.Equal(("refused", "no_active_run"), ((string?)stop["state"], (string?)stop["code"]));
        Assert.Equal("queued", t3.Threads[FakeT3.Manual].Runs[1].Status);
    }

    // No run named (Rhythm knew of none in progress) and T3's answer lost: there is no run to read back, so the interrupt ends
    // as failed and the session's controls are free again, never held by an action that can not settle.
    [PostgresFact] public async Task A_lost_answer_to_an_interrupt_that_named_no_run_ends_as_failed_and_frees_the_session()
    {
        await Clean();
        var t3 = new FakeT3();
        t3.Threads[FakeT3.Manual].Status = "completed";
        t3.Threads[FakeT3.Manual].Runs = [("run-manual-1", "completed", "model-demo"), ("run-manual-2", "queued", null)];
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        async Task<JsonObject> Controls() => (await new DashboardFeeds(s.Db, s.Map, s.Registry, MemoryToolSettings.With("tools: on, work: on"))
            .Read(s.App, [new("sessions", "sessions", null!)], false, default))["feeds"]!["sessions"]!["sessions"]!.AsArray()
            .Single(x => (string?)x!["thread"] == FakeT3.Manual)!["controls"]!.AsObject();
        Assert.Null((string?)(await Controls())["interrupt"]!["run"]);

        // T3 starts the follow-up before Rhythm observes again; the person interrupts it and T3's answer is lost.
        t3.Threads[FakeT3.Manual].Runs[1] = ("run-manual-2", "running", null);
        t3.Threads[FakeT3.Manual].Status = "running";
        t3.DropNextAnswer = true;
        var request = Guid.NewGuid();
        Assert.Equal("unknown", (string?)(await Act(s, d, "interrupt", new { connection = c.Id, thread = FakeT3.Manual, request }))["state"]);
        Assert.Equal("interrupted", t3.Threads[FakeT3.Manual].Runs[1].Status);

        await using (var age = fixture.Source.CreateCommand("UPDATE agent_actions SET created_at=created_at-interval '3 minutes'")) await age.ExecuteNonQueryAsync();
        await s.Runtime.ObserveAll(default);
        await s.Runtime.Reconcile(default);
        var settled = (await s.Runtime.Agents.Action(request, default))!;
        Assert.Equal((AgentAction.Failed, "no_answer"), (settled.State, settled.Code));
        Assert.Equal(1, t3.Count("t3_thread_interrupt"));
        var after = await Controls();
        Assert.True((bool)after["steer"]!["ok"]!);
        Assert.True((bool)after["model"]!["ok"]!);
    }

    // T3 lists the session as running while the latest run Rhythm holds has ended (a new turn started since the last read):
    // no run is named, and T3 interrupts the turn in progress.
    [PostgresFact] public async Task Interrupt_names_no_run_when_the_run_Rhythm_holds_has_ended_and_T3_stops_the_turn_in_progress()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        // As Rhythm last read it: its turn ended and no run is active. T3 has since started run-manual-2 again.
        await Scoped.Execute(fixture.Source, "UPDATE agent_turns SET status='completed' WHERE run_id='run-manual-2'; UPDATE agent_threads SET active_run_id=NULL WHERE thread_id=@t",
            ("t", FakeT3.Manual));
        var interrupt = (await new DashboardFeeds(s.Db, s.Map, s.Registry, MemoryToolSettings.With("tools: on, work: on"))
            .Read(s.App, [new("sessions", "sessions", null!)], false, default))["feeds"]!["sessions"]!["sessions"]!.AsArray()
            .Single(x => (string?)x!["thread"] == FakeT3.Manual)!["controls"]!["interrupt"]!;
        Assert.Equal((true, null), ((bool)interrupt["ok"]!, (string?)interrupt["run"]));
        var stop = await Act(s, d, "interrupt", new { connection = c.Id, thread = FakeT3.Manual, request = Guid.NewGuid() });
        Assert.Equal(("confirmed", "run-manual-2"), ((string?)stop["state"], (string?)stop["run"]));
        Assert.Equal("interrupted", t3.Threads[FakeT3.Manual].Runs.Single(r => r.Id == "run-manual-2").Status);
    }

    // The stand-in answers an interrupt as T3 0.1.13 does, so a fault of this kind cannot hide in it.
    [PostgresFact] public async Task The_stand_in_answers_an_interrupt_as_T3_does()
    {
        await Clean();
        var t3 = new FakeT3();
        t3.Threads[FakeT3.Manual].Runs = [("run-manual-1", "completed", "model-demo"), ("run-manual-2", "running", null), ("run-manual-3", "queued", null)];
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        string Status(string run) => t3.Threads[FakeT3.Manual].Runs.Single(r => r.Id == run).Status;
        // A run that ended answers its status: nothing is interrupted.
        var ended = await Act(s, d, "interrupt", new { connection = c.Id, thread = FakeT3.Manual, run = "run-manual-1", request = Guid.NewGuid() });
        Assert.Equal(("refused", "run_ended"), ((string?)ended["state"], (string?)ended["code"]));
        Assert.Equal(("running", "queued"), (Status("run-manual-2"), Status("run-manual-3")));
        // No run named: the turn in progress is the one interrupted, and the follow-up then starts (an interrupt does not hold
        // T3's queue).
        var plain = await Act(s, d, "interrupt", new { connection = c.Id, thread = FakeT3.Manual, request = Guid.NewGuid() });
        Assert.Equal(("confirmed", "run-manual-2"), ((string?)plain["state"], (string?)plain["run"]));
        Assert.Equal(("interrupted", "running"), (Status("run-manual-2"), Status("run-manual-3")));
    }

    [PostgresFact] public async Task Interrupt_reaches_the_run_a_message_started_before_the_next_listing()
    {
        await Clean();
        var t3 = new FakeT3();
        // A stopped session: nothing runs until a message starts a new turn.
        t3.Threads[FakeT3.Manual].Status = "completed";
        t3.Threads[FakeT3.Manual].Runs = [("run-manual-1", "completed", "model-demo")];
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        async Task<JsonObject> Controls() => (await new DashboardFeeds(s.Db, s.Map, s.Registry, MemoryToolSettings.With("tools: on, work: on"))
            .Read(s.App, [new("sessions", "sessions", null!)], false, default))["feeds"]!["sessions"]!["sessions"]!.AsArray()
            .Single(x => (string?)x!["thread"] == FakeT3.Manual)!["controls"]!.AsObject();
        Assert.Equal("Nothing is running in this session.", (string?)(await Controls())["interrupt"]!["reason"]);

        var sent = await Act(s, d, "steer", new { connection = c.Id, thread = FakeT3.Manual, message = "DEMO: start again", request = Guid.NewGuid() });
        Assert.Equal(("confirmed", "started"), ((string?)sent["state"], (string?)sent["delivery"]));
        // No listing since: the message's readback kept the run it started, so Interrupt offers that run straight away.
        var interrupt = (await Controls())["interrupt"]!;
        Assert.Equal((true, "run-thread-demo-manual-2"), ((bool)interrupt["ok"]!, (string?)interrupt["run"]));
        var stop = await Act(s, d, "interrupt", new { connection = c.Id, thread = FakeT3.Manual, run = (string)interrupt["run"]!, request = Guid.NewGuid() });
        Assert.Equal("confirmed", (string?)stop["state"]);
    }

    [PostgresFact] public async Task Outside_t3_is_the_claims_no_t3_session_holds_and_the_agents_activity()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Connect(s, t3);
        var outside = await Work(s, "a desk app's ticket");
        await Scoped.Execute(fixture.Source,
            "INSERT INTO memory_work_claims(memory_id,claim_id,label,claimed_by,channel,claimed_at,expires_at) VALUES(@i,gen_random_uuid(),'DEMO desk - demo-helper',@p,'mcp',now(),now()+interval '1 hour')",
            ("i", outside.Id), ("p", s.House));
        await Note(s, "DEMO desk - demo-helper | demo-repo | Moved a list behind a toggle (work 1234abcd)", "agent-activity");
        var team = await Team(s);
        var held = team["outside"]!.AsArray().Single()!;
        Assert.Equal(("demo-helper", "DEMO desk", outside.Id.ToString("D")), ((string?)held["agent"], (string?)held["session"], (string?)held["work"]));
        var line = team["activity"]!.AsArray().Single()!;
        Assert.Equal(("demo-helper", "demo-repo", "1234abcd"), ((string?)line["agent"], (string?)line["repo"], (string?)line["work"]));
        Assert.Contains(team["timeline"]!.AsArray(), e => (string?)e!["kind"] == "activity");
        Assert.Contains(team["projects"]!.AsArray(), p => (string?)p!["slug"] == "agent-demo");
    }

    // The Agents page saved over MCP as the starter's manifest declares it: team, sessions and memories feeds, which name
    // no star, and session and team writes, which name none either (DashboardWrite.NamesStar). A write that names a star
    // the saver can't read is still refused.
    [PostgresFact] public async Task Save_dashboard_over_mcp_takes_team_and_session_writes_that_name_no_star()
    {
        var s = await Start(new FakeT3());
        var config = MemoryToolSettings.With("tools: on, work: on");
        var services = new ServiceCollection().AddSingleton(s.Dashboards).AddSingleton(new DashboardFeeds(s.Db, s.Map, s.Registry, config))
            .AddSingleton(config).BuildServiceProvider();
        var tools = new HarnessTools(new Retrieval(fixture.Db), new HarnessLogin(s.House));
        DashboardFeed[] feeds = [new("team", "team", null!), new("sessions", "sessions", null!),
            new("work", "memories", null!, Limit: 200, Where: JsonSerializer.Deserialize<MemoryWhere>("""{"work":true,"state":["ready","active","review"]}""", DashboardDraft.Json))];
        // Projects declares Close, status, note, Grill, its charter and Package these on its own dashboard. Exercise the session verbs and the other team
        // verbs on this one, within the twelve declarations a single page can save (Archive and Start fresh, which Agent Team
        // declares too, have tests of their own: ArchiveTests.cs).
        DashboardWrite[] writes = [.. T3Runtime.Verbs.Where(v => v is not ("archive" or "fresh")).Select(v => new DashboardWrite(v, "session", Verb: v)),
            .. AgentTeam.Verbs.Where(v => v is not ("close" or "status" or "note" or "grill" or "charter" or "package")).Select(v => new DashboardWrite(v, "team", Verb: v))];

        Guid id;
        using (var saved = JsonDocument.Parse(await tools.SaveDashboard(services, "First version.", title: "DEMO Agents", html: "<p>DEMO</p>", feeds: feeds, writes: writes)))
            id = saved.RootElement.GetProperty("id").GetGuid();
        // A new version of it, as `./rhythm starter agents` or a harness saves the next page.
        using (var next = JsonDocument.Parse(await tools.SaveDashboard(services, "Second version.", title: "DEMO Agents", html: "<p>DEMO 2</p>", feeds: feeds,
            writes: writes, dashboardId: id)))
            Assert.Equal(2, next.RootElement.GetProperty("version").GetInt32());
        var listed = JsonNode.Parse(await tools.ListDashboards(services, dashboardId: id))!;
        Assert.Empty(listed["stars"]!.AsArray());
        Assert.Equal(writes.Length, listed["writes"]!.AsArray().Count);

        var projects = Knowledge.Cli.StarterWorkspace.Draft("projects");
        using var savedProjects = JsonDocument.Parse(await tools.SaveDashboard(services, "Review controls.", title: "DEMO Projects",
            html: "<p>DEMO Projects</p>", feeds: [feeds[2]], writes: projects.Writes!.ToArray()));
        var projectPage = JsonNode.Parse(await tools.ListDashboards(services, dashboardId: savedProjects.RootElement.GetProperty("id").GetGuid()))!;
        Assert.Contains(projectPage["writes"]!.AsArray(), w => (string?)w!["name"] == "close" && (string?)w["kind"] == "team" && (string?)w["verb"] == "close");
        Assert.Contains(projectPage["writes"]!.AsArray(), w => (string?)w!["name"] == "grill" && (string?)w["kind"] == "team" && (string?)w["verb"] == "grill");

        // A doc write in place of the last names a star this saver can't read (the twelve verbs fill the twelve writes):
        // refused, and nothing saved.
        var e = await Assert.ThrowsAsync<McpException>(() => tools.SaveDashboard(services, "With a doc.", title: "DEMO Agents", html: "<p>DEMO 3</p>", feeds: feeds,
            writes: [.. writes[..^1], new("notes", "doc", Star: "gdrive:doc:DEMO-nowhere", Append: true)], dashboardId: id));
        Assert.Equal($"writes[{writes.Length - 1}].star is not a star you can read; find the document with explore_graph", e.Message);
        Assert.Equal(2, (int)JsonNode.Parse(await tools.ListDashboards(services, dashboardId: id))!["version"]!);
    }
}
