using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

public sealed partial class DispatchTests
{
    [PostgresFact] public async Task Fresh_default_waits_until_accounts_are_selected_and_hidden_role_models_survive_catalog_refresh()
    {
        await Clean();
        var t3 = new FakeT3();
        var second = t3.Instances.Single(i => i.Id == "acct-c");
        t3.Instances.Remove(second);
        var s = await Start(t3);
        var (c,_) = await Dispatching(s,t3,defaultAccounts:false);
        var models = new ModelStore(fixture.Source);
        var (pool,offer) = await models.Pool(s.Runtime,c,default);
        var empty = ModelPool.Pick(AccountRouting.Scope(pool,offer,null,"orchestrator"),offer,[],"orchestrator",null,DateTimeOffset.UtcNow);
        Assert.Null(empty.Target);
        Assert.Contains("Select an account",empty.Reason);
        var cfg = pool.Routing!.DeepClone().AsObject();
        cfg["pools"]!["Default"] = JsonNode.Parse("""[{"instance":"acct-b","model":"model-two"}]""");
        Assert.Equal(0,(await Command(cfg.ToJsonString(),"routing","set")).Code);
        Assert.Null(offer.Instance("acct-b")!.Model("model-hidden"));
        var output = new StringWriter();
        Assert.Equal(0,await Knowledge.Cli.DispatchCommand.Run(["routing","catalog","hidden"],TextReader.Null,output,default,fixture.Source,s.Runtime));
        Assert.Contains("model-hidden",output.ToString());
        var (before,catalog,_) = await models.KeptPool(c.Id,default);
        Assert.NotNull(catalog.Instance("acct-b")!.Model("model-hidden"));
        var row = """{"source":"default","mode":"fixed","model":"model-hidden","effort":"xhigh"}""";
        Assert.Equal(0,(await Command(row,"routing",Demo,"lead","set")).Code);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(row), JsonNode.Parse((await Command("","routing",Demo,"lead")).Text)));
        t3.Instances.Add(second);
        s.Runtime.ForgetOffer(c.Id);
        (pool,offer) = await models.Pool(s.Runtime,c,default);
        var project = (Guid)(await MemoryRows.Scalar(fixture.Source,"SELECT id FROM memory_projects WHERE slug=@slug AND subject_id='household'",("slug",Demo)))!;
        var lead = AccountRouting.Scope(pool,offer,project,"lead");
        var fixedTarget = Assert.Single(lead.Targets);
        Assert.Equal(("acct-b","model-hidden","xhigh"),(fixedTarget.Instance,fixedTarget.Model,fixedTarget.Effort));
        Assert.All(AccountRouting.Scope(pool,offer,project,"worker").Targets,t => Assert.Equal("acct-b",t.Instance));
        Assert.NotNull(offer.Instance(second.Id));
        var bootstrap = await Command("","routing","orchestrator");
        Assert.Equal("acct-b",(string?)JsonNode.Parse(bootstrap.Text)!["target"]!["providerInstanceId"]);
    }

    [PostgresFact] public async Task Page_and_operator_share_role_settings_and_reject_edits_from_a_stale_page()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (connection, _) = await Dispatching(s, t3, defaultAccounts: false);
        await Work(s, "Set the project role policy.");
        await s.Dispatch.Models.Pool(s.Runtime, connection, default);
        var config = JsonNode.Parse("""
            {"defaultPool":"Default","pools":{"Default":[{"instance":"acct-b","model":"model-two"}]},
             "orchestrator":{"source":"default","mode":"prefer","model":"model-two"}}
            """)!;
        var change = new { connection = connection.Id, revision = (string?)null, pool = config };
        Assert.Contains("page", await TeamRefused(s, "pool", change), StringComparison.OrdinalIgnoreCase);
        await PageSettings(s, connection, true);
        Assert.Equal("confirmed", (string?)(await TeamWrite(s, "pool", change))["state"]);
        Assert.True(JsonNode.DeepEquals(config, JsonNode.Parse((await Command("", "routing")).Text)));
        var feed = await TeamFeed(s);
        var revision = (string)feed["models"]!["revision"]!;
        var policy = JsonNode.Parse("""{"source":"account:acct-b","mode":"fixed","model":"model-two","effort":"xhigh"}""")!;
        var role = new { project = Demo, role = "worker", policy, revision };
        Assert.Equal("confirmed", (string?)(await TeamWrite(s, "rules", role))["state"]);
        Assert.Equal(AgentTeam.StalePool, await TeamRefused(s, "rules", role));
        Assert.Equal(AgentTeam.StalePool, await TeamRefused(s, "pool", change));
        Assert.True(JsonNode.DeepEquals(policy, JsonNode.Parse((await Command("", "routing", Demo, "worker")).Text)));
        feed = await TeamFeed(s);
        var rules = feed["projects"]!.AsArray().Single(p => (string?)p!["slug"] == Demo)!["rules"]!;
        Assert.True(JsonNode.DeepEquals(config, feed["models"]!["routing"]));
        Assert.True(JsonNode.DeepEquals(policy, rules["workerRoute"]));
        Assert.True(JsonNode.DeepEquals(AccountRouting.DefaultRow(), rules["leadRoute"]));
        Assert.False((bool)rules["ship"]!);
        var bootstrap = """{"source":"account:acct-b","mode":"fixed","model":"model-two"}""";
        Assert.Equal(0, (await Command(bootstrap, "routing", "orchestrator", "set")).Code);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(bootstrap), (await TeamFeed(s))["models"]!["routing"]!["orchestrator"]));
        Assert.True(JsonNode.DeepEquals(policy, JsonNode.Parse((await Command("", "routing", Demo, "worker")).Text)));
    }

    [PostgresFact] public async Task Confirmed_orchestrator_choice_launches_the_lead_on_its_account_with_its_recorded_effort()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var ticket = await Work(s, "Review the garden plan.");
        var row = """{"source":"account:acct-b","mode":"auto"}""";
        Assert.Equal(0, (await Command(row, "routing", Demo, "lead", "set")).Code);
        await Receipt(s, board, $"dispatch/1 {Demo} +{ticket}");
        await s.Dispatch.Tick(default);
        await using var tools = await HandoffTools(s);
        var choice = new JsonObject { ["project"] = Demo, ["op"] = "appoint", ["title"] = "Garden lead", ["baseRef"] = "main",
            ["tickets"] = new JsonArray(ticket), ["reason"] = "Coordinate the garden plan.",
            ["selection"] = new JsonObject { ["instance"] = "acct-b", ["model"] = "model-hidden", ["effort"] = "low", ["reason"] = "Short plan review." } };
        var id = Guid.NewGuid();
        var input = choice.ToJsonString();
        Assert.False((bool)(await Handoff(tools, id, input))["sourceConfirmed"]!);
        t3.Threads[FakeT3.Manual].ToolActivity.Add(RecordedCall(t3, FakeT3.Manual, id, input));
        Assert.True((bool)(await Handoff(tools, id, input))["sourceConfirmed"]!);
        var thread = t3.Threads[(await LeadThread(ticket))!];
        Assert.Equal(("acct-b","model-hidden"), (thread.Provider, thread.Model));
        var saved = await s.Dispatch.Models.Choice((await LeadOf(ticket))!.Value, false, default);
        Assert.True(JsonNode.DeepEquals(choice["selection"], saved));
        var launch = Assert.Single(t3.Launches, args => (string?)args["modelSelection"]?["model"] == "model-hidden");
        Assert.Contains(launch["modelSelection"]!["options"]!.AsArray(), o => (string?)o?["id"] == "reasoningEffort" && (string?)o?["value"] == "low");
    }

    [PostgresFact] public async Task Migrated_auto_family_and_ambiguous_preference_keep_their_original_account_snapshot()
    {
        await Clean();
        var t3 = new FakeT3();
        var added = t3.Instances.Single(i => i.Id == "acct-c");
        t3.Instances.Remove(added);
        var s = await Start(t3);
        var (c,_) = await Dispatching(s,t3,defaultAccounts:false);
        await UpgradeBuiltPool(s,c);
        var models = new ModelStore(fixture.Source);
        var project = Guid.NewGuid();
        await MemoryRows.Run(fixture.Source,"""
            UPDATE dispatch_settings SET project_rules=jsonb_build_object(@p::text,jsonb_build_object(
              'leadRoute',dispatch_migrate_role(model_pool,'model-require:drivera'),
              'workerRoute',dispatch_migrate_role(model_pool,'model:drivera'))) WHERE connection_id=@c
            """,("c",c.Id),("p",project));
        t3.Instances.Add(added);
        s.Runtime.ForgetOffer(c.Id);
        var (pool,offer) = await models.Pool(s.Runtime,c,default);
        Assert.NotNull(offer.Instance(added.Id));
        foreach (var role in new[] {"lead","worker"})
        {
            Assert.Equal("legacy",(string?)AccountRouting.Row(pool,project,role)["source"]);
            var permitted = AccountRouting.Scope(pool,offer,project,role).Targets;
            Assert.NotEmpty(permitted);
            Assert.DoesNotContain(permitted,t => t.Instance == added.Id);
        }
        Assert.DoesNotContain((await models.KeptPool(c.Id,default)).Pool.Targets,t => t.Instance == added.Id);
    }

    [PostgresFact] public async Task Stale_owner_move_and_wake_respect_all_tickets_bound_to_one_worker()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c,board) = await Pooled(s,t3);
        var first = await Work(s,"one job",tags:["model-require:drivera"]);
        var second = await Work(s,"another job");
        var grant = await Receipt(s,board,$"dispatch/1 {Demo} +{first} +{second}");
        await Appoint(s,Demo);
        await s.Dispatch.Tick(default);
        var lead = (await LeadThread(first))!;
        var worker = Delegate(t3,lead,"t3/role-intersection");
        await s.Runtime.ObserveAll(default);
        await using var tools = await HandoffTools(s);
        foreach (var ticket in new[]{first,second})
        {
            var id = Guid.NewGuid();
            var decision = new JsonObject { ["op"]="assign",["project"]=Demo,["lead"]=await LeadOf(ticket),
                ["tickets"]=new JsonArray(ticket),["grant"]=grant,["thread"]=worker,["target"]="alpha" }.ToJsonString();
            t3.Threads[lead].ToolActivity.Add(RecordedCall(t3,lead,id,decision));
            Assert.True((bool)(await Handoff(tools,id,decision))["sourceConfirmed"]!);
        }
        Assert.Equal(0,(await Command("","move",worker,"alpha")).Code);
        var pending = Assert.Single(await MovesOf(worker),m => m.Why == "owner" && m.Open);
        var fixedRow = """{"source":"account:acct-b","mode":"fixed","model":"model-two","effort":"xhigh"}""";
        Assert.Equal(0,(await Command(fixedRow,"routing",Demo,"worker","set")).Code);
        var (pool,offer) = await s.Dispatch.Models.Pool(s.Runtime,c,default);
        var (allowed,role) = await s.Dispatch.Models.ForThread(pool,offer,c.Id,worker,default);
        Assert.Equal("worker",role);
        Assert.Empty(allowed.Targets);
        Assert.Contains("no common",allowed.WaitReason);
        // The sessions feed asks for every routed session of a T3 in one read. Each thread's answer is the one a read of
        // its own gives, in whatever order they are asked, and the worker's narrowing reaches no other thread.
        static string Shape((Pool Pool, string? Role) r) => string.Join("|",r.Role,
            string.Join(",",r.Pool.Targets.Select(t => $"{t.Name}:{t.Instance}:{t.Model}:{t.Effort}:{t.Reserve}")),r.Pool.FixedEffort,r.Pool.WaitReason,
            string.Join(",",(r.Pool.AutomaticTargets ?? new HashSet<string>()).Order()),r.Pool.LastSelection?.ToJsonString());
        const string nobody = "thread-nobody-routes";
        foreach (var asked in new[] { new[]{worker,lead,FakeT3.Manual,nobody}, new[]{nobody,FakeT3.Manual,lead,worker} })
        {
            var together = await s.Dispatch.Models.ForThreads(pool,offer,c.Id,asked,default);
            Assert.Equal(asked.Length,together.Count);
            foreach (var thread in asked)
                Assert.Equal(Shape(await s.Dispatch.Models.ForThread(pool,offer,c.Id,thread,default)),Shape(together[thread]));
            Assert.Equal(("worker","lead","orchestrator",null),
                (together[worker].Role,together[lead].Role,together[FakeT3.Manual].Role,together[nobody].Role));
            Assert.Empty(together[worker].Pool.Targets);
            Assert.NotEmpty(together[lead].Pool.Targets);
            Assert.Same(pool,together[nobody].Pool);
            var newest = await s.Dispatch.Models.LatestMoves(c.Id,asked,default);
            foreach (var thread in asked)
                Assert.Equal((await s.Dispatch.Models.Moves(c.Id,false,1,default,thread)).FirstOrDefault()?.Id,newest.GetValueOrDefault(thread)?.Id);
            Assert.Equal(pending.Id,newest[worker].Id);
        }
        Assert.Empty(await s.Dispatch.Models.ForThreads(pool,offer,c.Id,[],default));
        Assert.Empty(await s.Dispatch.Models.LatestMoves(c.Id,[],default));
        Finish(t3,worker);
        await Assert.ThrowsAsync<ConnectorRefused>(() => s.Runtime.CheckRoleTarget(c,worker,default));
        await Pass(s);
        Assert.Equal(ModelMove.Superseded,(await MovesOf(worker)).Single(m => m.Id==pending.Id).State);
        Assert.DoesNotContain(t3.Configured,x => x.Thread == worker);
        Assert.Equal("acct-a",t3.Threads[worker].Provider);
    }

    // The sessions feed reads every routed session's role, models and newest move once for a T3 (ModelStore.ForThreads,
    // LatestMoves), not once a session. Each session still shows its own route, and a session nobody routes shows none.
    [PostgresFact] public async Task The_sessions_feed_shows_each_routed_session_its_own_route_and_newest_move()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_,board) = await Pooled(s,t3);
        var (_,_,lead,worker) = await Working(s,t3,board,"Plan the garden beds.");
        var (code,text) = await Command("","move",worker,"beta");
        Assert.True(code == 0,text);
        var pending = Assert.Single(await MovesOf(worker),m => m.Why == "owner" && m.Open);
        // What each session shows of its route: account, effort, reason and wait, or nothing when nobody routes it.
        async Task<Dictionary<string,(string? Account,string? Effort,string? Reason,string? Wait)?>> Routes() =>
            (await s.Runtime.Feed(null,default))["sessions"]!.AsArray().OfType<JsonObject>().ToDictionary(x => (string)x["thread"]!,
                x => x["routing"] is JsonObject r ? ((string?)r["account"],(string?)r["effort"],(string?)r["reason"],(string?)r["wait"]) : ((string?,string?,string?,string?)?)null);
        var routed = new[] { worker,lead,FakeT3.Manual };
        var shown = await Routes();
        Assert.Equal(("DEMO acct-a","high","using the saved effort",null),shown[lead]);
        Assert.Equal(("DEMO acct-a",null,"Observed in the allowed accounts.",null),shown[FakeT3.Manual]);
        // The worker's newest move is the one that waits, so its row says why it waits.
        Assert.Equal(("DEMO acct-a",null,"Observed in the allowed accounts.",pending.Reason),shown[worker]);
        Assert.Equal("Asked by the operator.",pending.Reason);
        Assert.All(shown.Where(x => !routed.Contains(x.Key)),x => Assert.Null(x.Value));
        Assert.True(shown.Count > routed.Length);
        // Moved: the worker's row gives the move's account, effort and reason, and every other row is as it was.
        Finish(t3,worker);
        await Pass(s);
        await s.Runtime.ObserveAll(default);
        var after = await Routes();
        Assert.Equal(("DEMO acct-b","high","Switched by hand to beta.",null),after[worker]);
        Assert.Equal(shown.Where(x => x.Key != worker).OrderBy(x => x.Key,StringComparer.Ordinal),after.Where(x => x.Key != worker).OrderBy(x => x.Key,StringComparer.Ordinal));
    }

    [PostgresFact] public async Task Legacy_pool_import_on_a_fresh_connection_preserves_new_role_rows_after_stale_edits()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c,_) = await Pooled(s,t3);
        var models = new ModelStore(fixture.Source);
        var (pool,_,_) = await models.KeptPool(c.Id,default);
        Assert.NotNull(pool.Routing);
        var edited = pool.Routing!.DeepClone().AsObject();
        edited["orchestrator"] = new JsonObject { ["source"]="account:acct-b", ["mode"]="fixed", ["model"]="model-two" };
        await models.SaveRouting(s.App,c.Id,null,null,edited,pool.Revision,false,default);
        var source = await models.Column(c.Id,default);
        Assert.Equal(AgentTeam.StalePool,(await Assert.ThrowsAsync<ConnectorRefused>(() =>
            models.SavePool(s.App,c.Id,pool.Targets,[],null,default,expected:(true,pool.Revision)))).Message);
        var (code, text) = await Command(OwnerPool,"pool","set");
        Assert.NotEqual(0,code);
        Assert.Contains("saved role account policies",text);
        Assert.True(JsonNode.DeepEquals(source,await models.Column(c.Id,default)));
    }
}
