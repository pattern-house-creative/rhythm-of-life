using System.Text.Json.Nodes;
using Knowledge;
using Knowledge.Adapters;
using Knowledge.Cli;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// Dispatch (docs/dev/dispatch.md, migration 106) against an in-process T3 environment: one settings row per T3, approvals
// handed to their project's lead (or the orchestrator asked), a lead's own choice of worker with every claim checked
// against the approval and the ticket's pin, notices told once, the hand-off tool's operations, and the terminal's end and
// hand appointment. Every project, thread and model is made up.
[Collection(SharedStateCollection.Name)]
public sealed partial class DispatchTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>, IDisposable
{
    const string Demo = "agent-demo", Other = "agent-other";
    readonly string root = Path.Combine(Path.GetTempPath(), "rhythm-dispatch-" + Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    sealed record Stack(ConnectorHost Host, Guid App, Guid House, DashboardStore Dashboards)
    {
        public T3Runtime Runtime => Host.Runtime;
        public Dispatcher Dispatch => Host.Dispatch;
        public DispatchStore Store => Host.Dispatch.Store;
    }

    async Task<Stack> Start(FakeT3 t3, Guid? app = null, Guid? house = null, Database? database = null)
    {
        var config = TestSettings.Use();
        var host = new ConnectorHost(new ConnectorClient(), Path.Combine(root, "data"), new T3Client(t3.Handler), new T3SignIn(t3.Handler));
        host.Configure(new(new("connectors", new Dictionary<string, object?>()), config, database ?? fixture.Db, new Archive(Path.Combine(root, "archive"))));
        host.Registry = new AdapterRegistry([host]);
        var principals = new Principals(fixture.Source);
        return new(host, app ?? (await principals.SyncApp(Principals.NewToken(), default))!.Value,
            house ?? await Scoped.Principal(fixture.Source, "dispatch-house-" + Guid.NewGuid().ToString("N")[..6], "harness"), new DashboardStore(fixture.Source));
    }

    async Task Clean()
    {
        await MemoryRows.Run(fixture.Source, """
            DELETE FROM dispatch_log; DELETE FROM work_receipts; DELETE FROM work_lanes; DELETE FROM work_approvals; DELETE FROM dispatch_leads;
            DELETE FROM dispatch_settings; DELETE FROM memory_work_claims;
            -- Earlier tests' tickets are finished, so a test sees only its own open work.
            UPDATE memory_work SET state='cancelled' WHERE state NOT IN ('done','cancelled');
            DELETE FROM model_moves; DELETE FROM model_limits;
            -- A person's own project of the demo slug a test made: no T3 dispatches it.
            DELETE FROM memory_projects p WHERE p.subject_id<>'household' AND p.slug IN ('agent-demo','agent-other')
              AND NOT EXISTS(SELECT 1 FROM memories m WHERE m.project_id=p.id);
            DELETE FROM memories WHERE 't3-model-routing-v1'=ANY(tags);
            DELETE FROM agent_actions; DELETE FROM agent_turns; DELETE FROM agent_threads;
            DELETE FROM connector_requests; DELETE FROM connector_events; DELETE FROM connector_connections;
            """);
    }

    // A connected, operating T3 environment with its demo project mapped to the demo collection (and, when asked, the other
    // project to another collection), the Projects board configured, the manual thread its orchestrator, and dispatch on.
    async Task<(Connection C, Guid Board)> Dispatching(Stack s, FakeT3 t3, bool other = false, string mode = DispatchSettings.On, bool defaultAccounts = true)
    {
        var (id, url, _, _) = await s.Runtime.StartSignIn(FakeT3.Origin, RhythmConfig.Household, "DEMO T3", null, null, default);
        var c = await s.Runtime.FinishSignIn(id, t3.Approve(url), s.App, default);
        await s.Runtime.Map(c.Id, FakeT3.MappedProject, Demo, new HashSet<string> { Demo, Other }, s.App, default);
        if (other) await s.Runtime.Map(c.Id, FakeT3.OtherProject, Other, new HashSet<string> { Demo, Other }, s.App, default);
        await s.Host.SetMode(c.Id, Connection.Operate, s.App, default);
        await s.Runtime.ObserveAll(default);
        var draft = new DashboardDraft("Projects", "", "<p>Projects</p>", [new("sessions", "sessions", null!)], "First version.", []);
        var (board, _) = await s.Dashboards.Save(s.House, null, null, draft, [], "First version.", default);
        await s.Store.Configure(s.App, c.Id, board, null, false, null, default);
        if (defaultAccounts)
        {
            var store = new ModelStore(fixture.Source);
            var (pool,offer) = await store.Pool(s.Runtime,c,default);
            var targets = ModelPool.Auto(offer,[]);
            if (targets.Count > 0) await store.SavePool(s.App,c.Id,targets,[],null,default);
        }
        await s.Store.SetOrchestrator(s.App, c.Id, FakeT3.Manual, default);
        if (mode != DispatchSettings.Off) await s.Store.SetMode(s.App, c.Id, mode, "DEMO", default);
        return ((await s.Host.Store.Connection(c.Id, default))!, board);
    }

    async Task<Guid> Work(Stack s, string words, string project = Demo, string type = "task", string state = "ready", string[]? tags = null) =>
        (await new MemoryStore(fixture.Source).CreateWork(s.House, new(words.StartsWith("Milestone:") ? words + " (DEMO)" : "DEMO: " + words, tags ?? [], Project: project),
            type, state, null, null, MemoryLogins.Mcp, default)).Write.Id;

    // A Projects Good to go as the board writes one: a log entry of t3-work-dispatch (or the old t3-work-pickup), its entry the grant id.
    async Task<Guid> Receipt(Stack s, Guid board, string note, string log = "t3-work-dispatch", string name = "handoffDispatch")
    {
        var entry = Guid.NewGuid();
        await MemoryRows.Run(fixture.Source, """
            INSERT INTO resources(id,subject_id,provider,external_id,kind,scope,title,content,checksum,source_updated_at,status,local_date,timezone,metadata)
            VALUES(@e,'household','log',@log||':'||@e,'log-entry','shared','Good to go log · note','',md5(@n),now(),'current',current_date,'UTC',
              jsonb_build_object('log',@log,'note',@n));
            INSERT INTO dashboard_writes(id,dashboard_id,version,name,kind,target,summary,after,entry,written_by,subject_id,written_at)
            VALUES(gen_random_uuid(),@b,1,@name,'log',jsonb_build_object('log',@log,'subject','household'),'Good to go saved',
              jsonb_build_object('note',@n,'date',install_today()),@e,@p,'household',clock_timestamp())
            """, ("e", entry), ("n", note), ("b", board), ("p", s.App), ("log", log), ("name", name));
        return entry;
    }

    async Task<long> Count(string sql, params (string, object?)[] args) => Convert.ToInt64(await MemoryRows.Scalar(fixture.Source, sql, args));
    async Task<int> Rev(Guid item) => Convert.ToInt32(await MemoryRows.Scalar(fixture.Source, "SELECT revision FROM memories WHERE id=@i", ("i", item)));
    async Task<string> Refused(Func<Task> act) => (await Assert.ThrowsAnyAsync<Exception>(act)).Message;

    // The orchestrator appoints the project's first lead (every approval waiting for one goes to it).
    async Task<JsonObject> Appoint(Stack s, string project, string title = "Garden project lead")
    {
        await s.Dispatch.Tick(default);
        return await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, new JsonObject
        {
            ["project"] = project, ["op"] = "appoint", ["title"] = title, ["baseRef"] = "main", ["reason"] = "One lead coordinates the approved garden repairs.",
        }, default);
    }

    async Task<string?> LeadThread(Guid item) => (string?)await MemoryRows.Scalar(fixture.Source,
        "SELECT l.thread FROM work_approvals a JOIN dispatch_leads l ON l.id=a.lead WHERE a.ticket=@i ORDER BY a.given_at DESC LIMIT 1", ("i", item));

    async Task<Guid?> LeadOf(Guid item) => await MemoryRows.Scalar(fixture.Source,
        "SELECT lead FROM work_approvals WHERE ticket=@i AND withdrawn_at IS NULL", ("i", item)) as Guid?;

    // The lead delegates a worker: a child thread of its own, on its own branch and the target it was given.
    static string Delegate(FakeT3 t3, string lead, string branch, string instance = "acct-a", string model = "model-one", string status = "running")
    {
        var id = $"thread-demo-worker-{Guid.NewGuid():N}";
        var run = $"run-{Guid.NewGuid():N}";
        t3.Threads[id] = new() { Id = id, Project = t3.Threads[lead].Project, Title = "DEMO worker", Status = status, Parent = lead,
            Relationship = "subagent", IsolatedCheckout = true, Created = DateTimeOffset.UtcNow, Updated = DateTimeOffset.UtcNow, Runs = [(run, status, null)],
            Provider = instance, Model = model, Branch = branch };
        t3.RunTargets[run] = (instance, model);
        t3.RunAsked[run] = DateTimeOffset.UtcNow;
        return id;
    }

    static string Label(Guid grant, string worker = "demo-worker", string target = "alpha") => $"T3 dispatch/{grant:D}/{worker} - {target}";

    async Task<MemoryWorkWritten> Claim(Stack s, Guid item, Guid grant, string worker = "demo-worker", string target = "alpha", string? branch = "t3/demo-lane") =>
        await new MemoryStore(fixture.Source).ClaimWork(s.House, item, null, Label(grant, worker, target), await Rev(item), MemoryLogins.Mcp, default, branch);

    static void Finish(FakeT3 t3, string thread)
    {
        var t = t3.Threads[thread];
        t.Runs[^1] = (t.Runs[^1].Id, "completed", t.Model);
        t.Status = "completed"; t.Updated = DateTimeOffset.UtcNow;
    }

    async Task Pass(Stack s) { await s.Runtime.ObserveAll(default); await s.Dispatch.Tick(default); }

    // The notices of a ticket (or of every ticket), oldest first: event, role, told.
    async Task<IReadOnlyList<(string Event, string Role, bool Told, bool Closed)>> Notices(Guid? ticket = null)
    {
        var found = new List<(string, string, bool, bool)>();
        await using var cmd = fixture.Source.CreateCommand("""
            SELECT event,to_role,told_at IS NOT NULL,closed_at IS NOT NULL FROM dispatch_log WHERE kind='notice' AND (@t::uuid IS NULL OR ticket=@t) ORDER BY id
            """);
        cmd.Parameters.Add(new("t", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)ticket ?? DBNull.Value });
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) found.Add((r.GetString(0), r.GetString(1), r.GetBoolean(2), r.GetBoolean(3)));
        return found;
    }

    async Task<(int Code, string Text)> Command(string input, params string[] args)
    {
        var o = new StringWriter();
        return (await DispatchCommand.Run(args, new StringReader(input), o, default, fixture.Source), o.ToString());
    }

    // The T3 stand-in gives exactly what T3 v0.1.11 gives (packages/contracts/src/orchestratorMcp.ts): a thread list item
    // (OrchestratorMcpThreadListItem) has no branch, active run, archived flag, held-request count or checkout; a thread's
    // read (OrchestratorMcpThreadDetail) has them all.
    [Fact] public async Task T3Fakes_GiveOnlyWhatT3Gives()
    {
        var t3 = new FakeT3();
        var listed = (await Tool(t3, "t3_thread_list", new JsonObject { ["allProjects"] = true, ["limit"] = 50 }))["threads"]!.AsArray();
        var item = listed.OfType<JsonObject>().First();
        foreach (var absent in new[] { "branch", "activeRunId", "archived", "pendingRequestCount", "worktreePath" }) Assert.False(item.ContainsKey(absent), absent);
        foreach (var present in new[] { "threadId", "projectId", "parentThreadId", "relationshipToParent", "status", "latestRunId", "providerInstanceId", "model",
            "runtimeMode", "settled", "snoozedUntil", "updatedAt" }) Assert.True(item.ContainsKey(present), present);
        var read = await Tool(t3, "t3_thread_read", new JsonObject { ["threadId"] = FakeT3.Lead, ["runLimit"] = 2 });
        var detail = read["thread"]!.AsObject();
        foreach (var present in new[] { "branch", "worktreePath", "activeRunId", "archived", "pendingRequestCount" }) Assert.True(detail.ContainsKey(present), present);
        foreach (var run in read["recentRuns"]!.AsArray().OfType<JsonObject>())
            foreach (var present in new[] { "runId", "status", "providerInstanceId", "model" }) Assert.True(run.ContainsKey(present), present);
    }

    // One tool call to the stand-in, as T3's MCP server answers it (its structured content).
    static async Task<JsonObject> Tool(FakeT3 t3, string name, JsonObject args)
    {
        using var http = new HttpClient(t3.Handler) { BaseAddress = new Uri(FakeT3.Origin) };
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = name, ["arguments"] = args } }.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new("Bearer", t3.IssueForTests());
        var body = await (await http.SendAsync(request)).Content.ReadAsStringAsync();
        return JsonNode.Parse(body)!["result"]!["structuredContent"]!.AsObject();
    }
}
