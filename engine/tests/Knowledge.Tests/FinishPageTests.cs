using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Cli;
using Knowledge.Connectors;
using Knowledge.Relationships;

namespace Knowledge.Tests;

// The two starter pages over one install with every part they draw (docs/dev/agent-team.md, version 16; Projects, version
// 5): the feeds they read, as the engine's own feed code gives them, are the fixtures the starter page tests run
// the pages on (engine/tests/fixtures/team-feed-v16.json and projects-feed-v5.json; RHYTHM_WRITE_FIXTURES=1 writes them,
// else the files are checked against the feeds' shape); and every control's change, exactly as the page sends it (the
// script test checks the page sends these), goes through the page's declared write with Allow edits on, then two more
// passes with a fresh observation move nothing else. Every project, thread, model and person is made up.
public sealed partial class DispatchTests
{
    static string Fixtures => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures"));

    // The app's feed reader and dashboard writer over this stack; on another login's data source when one is given.
    async Task<(DashboardFeeds Feeds, DashboardWriter Writer)> Pages(Stack s, Npgsql.NpgsqlDataSource? source = null)
    {
        var config = TestSettings.Use();
        var registry = s.Host.Registry!;
        var db = new Database(source ?? fixture.Source, registry.Policies(config));
        var graph = await new Principals(source ?? fixture.Source).System(Principals.GraphName, default);
        var map = new RelationshipHost(db, () => RelationshipHostConfiguration.From(config, graph, Path.Combine(root, "state")),
            c => new CatalogRelationshipSource(c, registry, (wanted, ct) => CatalogReader.Inventory(db, c.Principal, wanted, ct)), registry);
        return (new DashboardFeeds(db, map, registry, MemoryToolSettings.With("tools: on, work: on")), new DashboardWriter(map, s.Dashboards, registry));
    }

    // A starter page saved as the starter saves it, Allow edits on.
    async Task<(Guid Id, int Version)> Starter(Stack s, string page)
    {
        var draft = StarterWorkspace.Draft(page);
        var saved = await s.Dashboards.Save(s.House, null, null, draft, [], draft.Note, default);
        await s.Dashboards.AllowEdits(s.App, saved.Id, saved.Version, true, default);
        return saved;
    }

    // The scenario's pool: the owner's, beta naming its effort option, and acct-c (spare's account) kept for last.
    const string PagePool = """
        {"targets":[{"name":"alpha","instance":"acct-a","model":"model-one","effort":"high"},
          {"name":"beta","instance":"acct-b","model":"model-two","effort":"high","option":"reasoningEffort"},
          {"name":"spare","instance":"acct-c","model":"model-one","effort":"high","reserve":true},
          {"name":"lite","instance":"acct-a","model":"model-three","pinOnly":true}],
         "reserveInstances":["acct-c"],"orchestrator":"lite"}
        """;

    async Task<JsonNode> SavedPool(Guid connection) =>
        JsonNode.Parse((string)(await MemoryRows.Scalar(fixture.Source, "SELECT model_pool::text FROM dispatch_settings WHERE connection_id=@c", ("c", connection)))!)!;

    // Every member pool set reads (ModelPool.Parse), of each target by its name and of the pool, as one text to compare.
    static string Parsed(JsonNode pool)
    {
        string[] keys = ["name", "instance", "model", "effort", "option", "reserve", "pinOnly"];
        var targets = pool["targets"]!.AsArray().OfType<JsonObject>().OrderBy(t => (string)t["name"]!, StringComparer.Ordinal)
            .Select(t => string.Join(",", keys.Select(k => $"\"{k}\":{t[k]?.ToJsonString() ?? "null"}")));
        return $"{{{string.Join(";", targets)}}} reserveInstances {pool["reserveInstances"]?.ToJsonString() ?? "[]"} orchestrator {pool["orchestrator"]?.ToJsonString() ?? "null"}";
    }

    sealed record Scenario(Stack S, FakeT3 T3, Connection C, (Guid Id, int Version) Agents, (Guid Id, int Version) Projects, (Guid Id, string Thread) Lead,
        (Guid Id, string Thread) Second, Guid[] Checks, Guid Prerequisite, Guid Waits, Guid Approved);

    // Three leads of one project (the project lead and two that answer to it) on the owner's pool, page settings on, the
    // Projects page dispatch's board; a limit, two checks for a person, a question of three parts on the project lead's
    // thread, Ready work, a Backlog ticket with its prerequisite, a milestone, an approved ticket not started, and two
    // branches outside T3, one whose claim ran out with its ticket Active.
    async Task<Scenario> PageScenario()
    {
        var (s, t3, _, l1, l2, _) = await ThreeLeads();
        // The pool as the operator saves it with pool set: beta names its effort option, and acct-c is kept for last.
        var (set, said) = await Command(PagePool, "pool", "set");
        Assert.True(set == 0, said);
        var c = (await s.Host.Store.Connection((await s.Store.Only(null, default)).Connection, default))!;
        await PageSettings(s, c, true);
        var agents = await Starter(s, "agents");
        var projects = await Starter(s, "projects");
        await s.Store.SetMode(s.App, c.Id, DispatchSettings.Paused, "DEMO", default);
        await s.Store.Configure(await Operator(), c.Id, projects.Id, null, false, ["setDispatch", "handoffDispatch"], default);
        await s.Store.SetMode(s.App, c.Id, DispatchSettings.On, "DEMO", default);
        await new ModelStore(fixture.Source).Limit(c.Id, "acct-b", "model-two", null, DateTimeOffset.UtcNow.AddHours(2), "owner", 0, null, null, "owner", s.App, default);
        // Two checks for a person, on tickets the leads were handed: the household's, and one that names alex (with memory
        // scopes off the household's shared login answers it too: migration 110).
        var checks = new List<Guid>();
        await using (var cmd = fixture.Source.CreateCommand("SELECT ticket FROM work_approvals WHERE withdrawn_at IS NULL AND lead IS NOT NULL ORDER BY given_at,ticket LIMIT 2"))
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync()) checks.Add(r.GetGuid(0));
        Assert.Equal(2, checks.Count);
        await PersonCheck(s, checks[0]);
        await PersonCheck(s, checks[1], "alex");
        var several = FakeT3.Item("DEMO which browsers?", ("Chrome", null, null), ("Firefox", null, null), ("Safari", null, null));
        several["multiSelect"] = true;
        t3.Ask(l1.Thread, "req-demo-three", FakeT3.Item("DEMO which test account?", ("Sandbox A (Recommended)", "The one the last release used", "sandbox-a"),
            ("Sandbox B", "Has the new card types", null)), several, FakeT3.Item("DEMO anything else before it ships?"));
        // The other lead waits on a key card it opened in its thread (T3's request_secret): Needs you lists it with Open in T3.
        t3.OpenCard(l2.Thread, "DEMO deploy token", "DEMO the release needs it", "Token");
        await Work(s, "Add a sitemap.");
        var prerequisite = await Work(s, "Sand the boards.", state: "backlog");
        var waits = await Work(s, "Paint the boards.", state: "backlog");
        var links = new MemoryStore(fixture.Source);
        await links.Link(s.House, waits, prerequisite, "depends_on", null, MemoryLogins.Mcp, default, work: true);
        var milestone = await Work(s, "Milestone: the spring tidy", type: "feature");
        await links.Link(s.House, milestone, waits, "depends_on", null, MemoryLogins.Mcp, default, work: true);
        var approved = await Work(s, "Oil the hinges.");
        await Receipt(s, projects.Id, $"dispatch/1 {Demo} +{approved:D}", name: "setDispatch");
        var store = new MemoryStore(fixture.Source);
        var cached = await Work(s, "Cache pages offline.");
        await store.ClaimWork(s.House, cached, null, "Outside/3f9a12c0 - Claude Code", await Rev(cached), MemoryLogins.Mcp, default, "feat-offline");
        var typos = await Work(s, "Fix the typos.");
        await store.ClaimWork(s.House, typos, null, "Outside/9c1e77d2 - Codex", await Rev(typos), MemoryLogins.Mcp, default, "fix-typos");
        await MemoryRows.Run(fixture.Source, """
            UPDATE memory_work_claims SET claimed_at=now()-interval '3 hours',renewed_at=now()-interval '2 hours',expires_at=now()-interval '1 minute' WHERE memory_id=@t;
            UPDATE memory_work_states SET recorded_at=now()-interval '3 hours' WHERE memory_id=@t
            """, ("t", typos));
        await MemoryRows.Run(fixture.Source, "UPDATE memory_projects SET show_in_projects=true WHERE slug=@s", ("s", Demo));
        // Recent moves, true to where each thread runs: a lead switched by hand, the project lead launched on alpha in place
        // of its first target beta, and a move given up.
        await MemoryRows.Run(fixture.Source, """
            INSERT INTO model_moves(connection_id,thread,role,why,from_instance,from_model,from_target,to_instance,to_model,to_target,state,reason,source_run,key,created_at,updated_at) VALUES
              (@c,@l2,'lead','owner',NULL,NULL,NULL,'acct-c','model-one','spare','done',NULL,NULL,'owner:demo-page-moves',now()-interval '3 minutes',now()-interval '3 minutes'),
              (@c,@l1,'lead','launch','acct-b','model-two','beta','acct-a','model-one','alpha','done',NULL,NULL,'launch:demo-page-moves',now()-interval '40 minutes',now()-interval '40 minutes'),
              (@c,@l1,'lead','limit','acct-b','model-two','beta',NULL,NULL,NULL,'gave_up','DEMO no target could take the thread','run-demo-gave-up','limit:demo-page-moves',now()-interval '20 minutes',now()-interval '20 minutes')
            """, ("c", c.Id), ("l1", l1.Thread), ("l2", l2.Thread));
        await s.Runtime.ObserveAll(default);
        return new(s, t3, c, agents, projects, l1, l2, [.. checks], prerequisite, waits, approved);
    }

    // A project's ship rule set straight in its T3's settings, as the scenario needs it for one filing (migration 117).
    async Task ShipFor(string slug, bool on) => await MemoryRows.Run(fixture.Source, """
        UPDATE dispatch_settings s SET project_rules=coalesce(s.project_rules,'{}')||jsonb_build_object(p.id::text,coalesce(s.project_rules->(p.id::text),'{}')||jsonb_build_object('ship',@on))
        FROM memory_projects p WHERE p.slug=@s AND p.subject_id='household'
        """, ("s", slug), ("on", on));

    // Every member a JSON value holds, at every depth, an array's items as [*].
    static SortedSet<string> Shape(JsonNode? node, string at = "$")
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o) { found.Add($"{at}.{k}"); found.UnionWith(Shape(v, $"{at}.{k}")); }
                break;
            case JsonArray a:
                foreach (var v in a) found.UnionWith(Shape(v, $"{at}[*]"));
                break;
        }
        return found;
    }

    // The fixture written, or held to the live feeds' shape: every member it holds is one the engine gives, and each feed's
    // own members are all there.
    static void Fixture(string name, JsonObject live)
    {
        var path = Path.Combine(Fixtures, name);
        if (Environment.GetEnvironmentVariable("RHYTHM_WRITE_FIXTURES") == "1")
        {
            Directory.CreateDirectory(Fixtures);
            File.WriteAllText(path, live.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            return;
        }
        var kept = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var have = Shape(live);
        Assert.DoesNotContain(Shape(kept), p => !have.Contains(p));
        foreach (var (feed, value) in live["feeds"]!.AsObject())
            Assert.Equal((feed, string.Join(",", value!.AsObject().Select(x => x.Key).Order(StringComparer.Ordinal))),
                (feed, string.Join(",", kept["feeds"]![feed]!.AsObject().Select(x => x.Key).Order(StringComparer.Ordinal))));
    }

    async Task<JsonObject> Send(DashboardWriter writer, Stack s, (Guid Id, int Version) page, string write, object change) =>
        JsonNode.Parse(await writer.Write(s.App, page.Id, page.Version, write, JsonSerializer.SerializeToElement(change), default))!.AsObject();
    async Task Confirmed(DashboardWriter writer, Stack s, (Guid Id, int Version) page, string write, object change) =>
        Assert.Equal((write, "confirmed"), (write, (string?)(await Send(writer, s, page, write, change))["action"]!["state"]));

    [PostgresFact] public async Task AgentTeam_FeedsAreTheFixture_AndEveryControlsChangeGoesThroughItsWrite()
    {
        var x = await PageScenario();
        var s = x.S;
        // A session in T3 claims a ticket under the shared instructions' label, its own title and agent: the ticket is that
        // session's work, and nothing of it is under Outside T3 (docs/dev/agent-team.md, A claim of a session in T3).
        var notes = await Work(s, "Write the release notes.");
        await new MemoryStore(fixture.Source).ClaimWork(s.House, notes, null, "DEMO project lead - claude-code", await Rev(notes), MemoryLogins.Mcp, default);
        // A ticket in Review that waits only for the owner to close it: Needs you lists it, with Close (version 16).
        var shed = await Work(s, "Tidy the shed.", state: "review");
        var store = new ModelStore(fixture.Source);
        var target = new PickedTarget("spare", "acct-c", "drivera", "model-one", "high", "effort", (await Kept()).Pool.Revision);
        await store.PassOver(x.C.Id, target, default);
        var (feeds, writer) = await Pages(s);
        // Agent Team's views as the starter records them (docs/dev/agent-team.md, The View row): the Sky over this page, the
        // Tower and the Planets pages of their own. The Tower reads every feed the Sky and the Planets do and the milestones,
        // so the fixture is its feeds.
        var tower = await Starter(s, "tower");
        var planets = await Starter(s, "planets");
        await MemoryRows.Run(fixture.Source, "INSERT INTO install_settings(key,value) VALUES(@a,'1'),(@t,'1'),(@p,'1') ON CONFLICT DO NOTHING",
            ("a", $"starter.agents.{StarterWorkspace.AgentsVersion}.{x.Agents.Id:D}"), ("t", $"starter.tower.{StarterWorkspace.AgentsVersion}.{tower.Id:D}"),
            ("p", $"starter.planets.{StarterWorkspace.AgentsVersion}.{planets.Id:D}"));
        // A charter's change by a marked login and a suggestion waiting (migration 132): Needs you shows both, with their words.
        var (charter, suggestion) = await CharterScene(Demo);
        var team = await feeds.Read(s.App, StarterWorkspace.Draft("tower").Feeds, false, default, x.Agents.Id);
        var charters = team["feeds"]!["team"]!["charters"]!;
        Assert.Equal((suggestion.ToString("D"), true), ((string?)charters["suggestions"]![0]!["id"], (bool)charters["suggestions"]![0]!["current"]!));
        Assert.Equal((charter.ToString("D"), true), ((string?)charters["notices"]![0]!["memory"], (bool)charters["notices"]![0]!["canUndo"]!));
        Assert.Equal([("sky", x.Agents.Id.ToString("D"), "Agents · Sky"), ("tower", tower.Id.ToString("D"), "Agents · Tower"), ("planets", planets.Id.ToString("D"), "Agents · Planets")],
            team["feeds"]!["team"]!["views"]!.AsArray().Select(v => ((string)v!["view"]!, (string)v["id"]!, (string)v["title"]!)).ToArray());
        // The scenario holds what the page draws.
        var t = team["feeds"]!["team"]!;
        var claimed = team["feeds"]!["sessions"]!["sessions"]!.AsArray().Single(e => (string?)e!["thread"] == FakeT3.Lead)!["work"]!.AsArray();
        Assert.Equal([(notes.ToString("D"), "claim", "Claimed as DEMO project lead - claude-code")],
            claimed.Select(w => ((string)w!["id"]!, (string?)w["source"], (string?)w["evidence"])).ToArray());
        Assert.DoesNotContain(t["outside"]!.AsArray(), o => (string?)o!["work"] == notes.ToString("D"));
        Assert.Equal(2, t["decisions"]!.AsArray().Count);
        Assert.Equal(["alex", "household"], t["decisions"]!.AsArray().Select(d => (string)d!["owner"]!).Order(StringComparer.Ordinal).ToArray());
        Assert.All(t["decisions"]!.AsArray(), d => Assert.Equal((true, (string?)null), ((bool)d!["canAnswer"]!, (string?)d["whoAnswers"])));
        var question = t["questions"]!.AsArray().Single(q => (string?)q!["thread"] == x.Lead.Thread)!;
        Assert.Equal(3, question["items"]!.AsArray().Count);
        Assert.True((bool)question["answerable"]!);
        var card = t["cards"]!.AsArray().Single()!;
        Assert.Equal((x.Second.Thread, "lead", "DEMO deploy token"), ((string?)card["thread"], (string?)card["role"], (string?)card["label"]));
        Assert.True((bool)t["models"]!["editable"]!["ok"]!);
        Assert.Contains("effort high", (string?)t["models"]!["targets"]![2]!["passedOver"]!["why"]);
        Assert.Equal(2, t["outsideLanes"]!.AsArray().Count);
        Assert.Equal(3, t["models"]!["moves"]!.AsArray().Count);
        var shut = team["feeds"]!["work"]!["memories"]!.AsArray().Single(m => (string?)m!["id"] == shed.ToString("D"))!["work"]!["close"]!;
        Assert.Equal((true, (string?)null, await Rev(shed)), ((bool)shut["ok"]!, (string?)shut["reason"], (int)shut["revision"]!));
        Assert.NotNull((string?)shut["since"]);
        // The pool as pool set saved it, beside the feeds: the page test checks a save from the page against it.
        team["poolAsSaved"] = await SavedPool(x.C.Id);
        Fixture("team-feed-v16.json", team);

        var decisions = t["decisions"]!.AsArray();
        var models = t["models"]!;
        // Mark completed, and Didn't work.
        await Confirmed(writer, s, x.Agents, "answer", new { work = (string)decisions[0]!["work"]!, decision = (string)decisions[0]!["key"]!, choice = "A", revision = (int)decisions[0]!["revision"]! });
        await Confirmed(writer, s, x.Agents, "answer", new { work = (string)decisions[1]!["work"]!, decision = (string)decisions[1]!["key"]!, choice = "B", revision = (int)decisions[1]!["revision"]! });
        // A question of three parts: one choice, several, words of one's own.
        await Confirmed(writer, s, x.Agents, "answer", new { connection = (string)question["connection"]!, thread = x.Lead.Thread, question = (string)question["request"]!,
            answers = new object[] { new { choice = 1 }, new { choices = new[] { 0, 2 } }, new { text = "Check the receipt e-mail on a phone too." } }, request = Guid.NewGuid() });
        // Save the pool with its first two targets the other way round, as the page's ↓ and Save send it: each target's
        // members from the feed (its option and its own reserve flag too).
        var targets = models["targets"]!.AsArray().Select(m => new JsonObject
        {
            ["name"] = (string)m!["name"]!, ["instance"] = (string)m["instance"]!, ["model"] = (string)m["model"]!,
        }.Also(o =>
        {
            if ((string?)m["effort"] is { } e) o["effort"] = e;
            if ((string?)m["option"] is { } option) o["option"] = option;
            if ((bool)m["ownReserve"]!) o["reserve"] = true;
            if ((bool)m["pinOnly"]!) o["pinOnly"] = true;
        })).ToList();
        (targets[0], targets[1]) = (targets[1], targets[0]);
        var before = Parsed(await SavedPool(x.C.Id));
        await Confirmed(writer, s, x.Agents, "pool", new { connection = (string)models["connection"]!, revision = (string?)models["revision"],
            pool = new JsonObject { ["targets"] = new JsonArray([.. targets]), ["reserveInstances"] = models["reserveInstances"]!.DeepClone(), ["orchestrator"] = models["orchestrator"]?.DeepClone() } });
        Assert.Equal(["beta", "alpha", "spare", "lite"], (await Kept()).Pool.Targets.Select(p => p.Name).ToArray());
        // Nothing pool set keeps is lost by the save: every member it reads, of each target and of the pool, as it was.
        Assert.Equal(before, Parsed(await SavedPool(x.C.Id)));
        Assert.Contains("\"option\":\"reasoningEffort\"", before);
        // Clear a limit; mark one out until a time with its offset.
        await Confirmed(writer, s, x.Agents, "limit", new { connection = (string)models["connection"]!, target = "beta", clear = true });
        await Confirmed(writer, s, x.Agents, "limit", new { connection = (string)models["connection"]!, target = "alpha", until = DateTimeOffset.Now.AddHours(3).ToString("yyyy-MM-dd'T'HH:mmzzz") });
        // Close a ticket in Review that is yours to close, under Needs you, with its one line.
        await Confirmed(writer, s, x.Agents, "close", new { work = shed, revision = (int)shut["revision"]!, summary = "DEMO the shed is tidy." });
        Assert.Equal("done", await State(shed));
        // The ship switch and the lead pin, from a project's view.
        await Confirmed(writer, s, x.Agents, "rules", new { project = Demo, ship = true });
        await Confirmed(writer, s, x.Agents, "rules", new { project = Demo, lead = "model:beta" });
        // Switch model on a lead that answers to the project lead.
        await Confirmed(writer, s, x.Agents, "model", new { connection = x.C.Id.ToString("D"), thread = x.Second.Thread, target = "spare", request = Guid.NewGuid() });
        // The switch by hand is recorded as one move of its own when it is made; the first pass after it records no other
        // (no second "by hand" for it, no move of the thread back), and writes no notice.
        var made = await Moved();
        Assert.Equal(1, (await MovesOf(x.Second.Thread)).Count(m => m.Why == "owner" && m.ToTarget == "spare" && m.Key != "owner:demo-page-moves"));
        var movesBefore = (await new ModelStore(fixture.Source).Moves(null, false, 200, default)).Select(m => m.Id).ToHashSet();
        var noticesBefore = await Count("SELECT coalesce(max(id),0) FROM dispatch_log WHERE kind='notice'");
        await Pass(s);
        var moved = (await new ModelStore(fixture.Source).Moves(null, false, 200, default)).Where(m => !movesBefore.Contains(m.Id)).ToArray();
        var told = await MemoryRows.Scalar(fixture.Source, "SELECT string_agg(event||'/'||coalesce(to_role,''),',' ORDER BY id) FROM dispatch_log WHERE kind='notice' AND id>@n", ("n", noticesBefore));
        // It moves no thread (no "by hand" record above all), and its one notice asks the orchestrator for a lead for the
        // ticket the scenario approved.
        Assert.Empty(moved);
        Assert.Equal("request/orchestrator", told);
        Assert.Equal((made.Owner, made.Pin, made.Moves), ((await Moved()).Owner, (await Moved()).Pin, (await Moved()).Moves));
        // Two more passes, each with a fresh observation, move nothing else.
        await TwoMorePasses(s, await Moved());
    }

    [PostgresFact] public async Task Projects_FeedsAreTheFixture_AndEveryControlsChangeGoesThroughItsWrite()
    {
        // Projects 17 reads up to 1000 tickets, so its work feed also shows tickets earlier tests of this class left; the
        // checks on every card are of this scenario's own tickets, those made from here on.
        var started = (DateTime)(await MemoryRows.Scalar(fixture.Source, "SELECT clock_timestamp()"))!;
        var x = await PageScenario();
        var s = x.S;
        // Version 3's Close, on three cards in Review: a milestone whose every piece is Done or Cancelled, one with a piece
        // still open, and a ticket a session worked in a lane, whose status moves by evidence.
        var closable = await Milestone(s, "the fence repair", ("Paint the fence.", "done"), ("Oil the gate.", "cancelled"));
        var waiting = await Milestone(s, "the shed", ("Build the shed.", "done"), ("Roof the shed.", "ready"));
        var laned = await Work(s, "Mend the hinge.");
        await new MemoryStore(fixture.Source).ClaimWork(s.House, laned, null, "DEMO session - claude-code", await Rev(laned), MemoryLogins.Mcp, default, "demo-hinge");
        await WorkReports.Close(fixture.Source, s.House, laned);
        var (feeds, writer) = await Pages(s);
        // Grill it (migration 114): the install's prompt saved on the host, and one Ready ticket already grilled from the page,
        // its session running; the other Backlog and Ready cards offer it, or say why not.
        await SetGrill(GrillWords);
        var sitemap = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT id FROM memories WHERE content='DEMO: Add a sitemap.' ORDER BY created_at DESC LIMIT 1"))!;
        await Confirmed(writer, s, x.Projects, "grill", new { work = sitemap, request = Guid.NewGuid() });
        // Tickets agents filed (migration 117): a feature and a task the orchestrator filed, waiting for the owner's review,
        // and a bug a lead filed while the project shipped on its own, approved on its own (the rule set back after).
        var filedFeature = (Guid)(await OrchestratorFiles(s, "feature", "DEMO: The fence needs a gate stop; found closing it by hand."))["filed"]!;
        var filedTask = (Guid)(await OrchestratorFiles(s, "task", "DEMO: Label the paint tins; two were mixed up."))["filed"]!;
        await ShipFor(Demo, true);
        var filedBug = (Guid)(await s.Dispatch.Decide(Guid.NewGuid(), x.Lead.Thread,
            FileChoice("bug", "DEMO: The tap drips after it is shut, seen at 06:30.", x.Lead.Id), default, Filing(s)))["filed"]!;
        await ShipFor(Demo, false);
        await s.Runtime.ObserveAll(default);
        // A charter with its versions and a suggestion waiting (migration 132), for the Charter view.
        var (charter, suggestion) = await CharterScene(Demo);
        var portfolio = await feeds.Read(s.App, StarterWorkspace.Draft("projects").Feeds, false, default, x.Projects.Id);
        var page = portfolio["feeds"]!["portfolio"]!["projects"]!.AsArray().Single(p => (string?)p!["slug"] == Demo)!["charter"]!;
        // Its versions: written, confirmed, put in the charter box, then the marked chat's words.
        Assert.Equal((charter.ToString("D"), suggestion.ToString("D"), 4), ((string?)page["memory"], (string?)page["suggestion"]!["id"], page["versions"]!.AsArray().Count));
        var go = portfolio["feeds"]!["portfolio"]!["goodToGo"]!;
        Assert.True((bool)go["ok"]!);
        var cards = portfolio["feeds"]!["work"]!["memories"]!.AsArray().ToDictionary(m => (string)m!["id"]!, m => m!["work"]!["close"]);
        Assert.Equal((true, false, false), ((bool)cards[closable.ToString()]!["ok"]!, (bool)cards[waiting.ToString()]!["ok"]!, (bool)cards[laned.ToString()]!["ok"]!));
        // The status menu (migration 112): every card says whether a change is the reader's to make and what it would end:
        // a lead's work and its check, a session outside T3's claim, an approval never handed, nothing.
        var memories = portfolio["feeds"]!["work"]!["memories"]!.AsArray().Select(m => m!.AsObject()).ToArray();
        Guid IdOf(string title) => Guid.Parse((string)memories.Single(m => (string?)m["work"]!["state"] != "cancelled" && ((string)m["preview"]!).Split('\n')[0] == title)["id"]!);
        JsonNode StatusById(Guid id) => memories.Single(m => (string?)m["id"] == id.ToString())["work"]!["status"]!;
        string EndsOf(Guid id) => string.Join(",", StatusById(id)["ends"]!.AsArray().Select(e => (string)e!));
        // The sitemap ticket is the one grilled above.
        var offline = IdOf("DEMO: Cache pages offline.");
        Assert.Equal(("claim", "approval", "", "lead,check"), (EndsOf(offline), EndsOf(x.Approved), EndsOf(sitemap), EndsOf(x.Checks[0])));
        var made = ((string[])(await MemoryRows.Scalar(fixture.Source, "SELECT coalesce(array_agg(id::text),'{}') FROM memories WHERE created_at>=@t", ("t", started)))!).ToHashSet();
        var own = memories.Where(m => made.Contains((string)m["id"]!)).ToArray();
        Assert.True(own.Length >= 10, $"the feed shows {own.Length} of this scenario's tickets");
        Assert.All(own, m => Assert.True((bool)m["work"]!["status"]!["ok"]!, (string?)m["work"]!["status"]!["reason"]));
        // A note (migration 113) on every work item, saying whom it tells: a handed ticket's lead, nobody outside T3, and
        // the lead an approved ticket waits for.
        var notes = portfolio["feeds"]!["work"]!["memories"]!.AsArray().ToDictionary(m => (string)m!["id"]!, m => m!["work"]!["note"]!);
        // The scenario's ticket a session outside T3 works, by its live claim (an earlier test's ticket of the same words is
        // cancelled, with no claim).
        var cached = (string)portfolio["feeds"]!["work"]!["memories"]!.AsArray()
            .Single(m => (string?)m!["work"]!["claim"]?["label"] == "Outside/3f9a12c0 - Claude Code")!["id"]!;
        Assert.Equal(("Its lead is told to read it again at its next wake.", "Approved and waiting for a lead: the lead reads the note with the ticket."),
            ((string?)notes[x.Checks[0].ToString()]["tells"], (string?)notes[x.Approved.ToString()]["tells"]));
        Assert.StartsWith("A session outside T3 is working this ticket (Outside/", (string?)notes[cached]["tells"]);
        var grills = portfolio["feeds"]!["work"]!["memories"]!.AsArray().ToDictionary(m => (string)m!["id"]!, m => m!["work"]!["grill"]);
        Assert.True((bool)portfolio["feeds"]!["portfolio"]!["grill"]!["ok"]!);
        Assert.Equal("running", (string?)grills[sitemap.ToString()]!["session"]!["state"]);
        Assert.True((bool)grills[x.Prerequisite.ToString()]!["ok"]!);
        // Approved and not yet handed to a lead: Grill waits for its Good to go to be undone (below).
        Assert.Equal((false, "This ticket is approved for dispatch: Undo its Good to go to grill it first."),
            ((bool)grills[x.Approved.ToString()]!["ok"]!, (string?)grills[x.Approved.ToString()]!["reason"]));
        Assert.Contains(grills.Values, g => (string?)g?["reason"] == "Dispatch handed this ticket to a lead: Grill is for a ticket no agent works.");
        Assert.Null(grills[laned.ToString()]);
        // Each card an agent filed says so, who filed it and whether it waits for the owner's review; the rest say nothing.
        var filings = portfolio["feeds"]!["work"]!["memories"]!.AsArray().ToDictionary(m => (string)m!["id"]!, m => m!["work"]!["filed"]);
        Assert.Equal(("orchestrator", false, true), ((string?)filings[filedFeature.ToString()]!["by"], (bool)filings[filedFeature.ToString()]!["approved"]!,
            (bool)filings[filedFeature.ToString()]!["waiting"]!));
        Assert.Equal(("lead", true, true, false), ((string?)filings[filedBug.ToString()]!["by"], (bool)filings[filedBug.ToString()]!["approved"]!,
            (bool)filings[filedBug.ToString()]!["auto"]!, (bool)filings[filedBug.ToString()]!["waiting"]!));
        // The engine counts the project's waiting ones for the page: the feature and the task.
        Assert.Equal(2, (int)filings[filedFeature.ToString()]!["projectWaiting"]!);
        Assert.Null(filings[x.Approved.ToString()]);
        Fixture("projects-feed-v5.json", portfolio);
        // The ship switch.
        await Confirmed(writer, s, x.Projects, "rules", new { project = Demo, ship = true });
        // Good to go with its prerequisite, then Undo before it starts.
        await Send(writer, s, x.Projects, "setDispatch", new { date = (string)go["today"]!, note = $"dispatch/1 {Demo} +{x.Waits:D} +{x.Prerequisite:D}" });
        Assert.Equal(2L, await Count("SELECT count(*) FROM work_approvals WHERE ticket=ANY(@t) AND withdrawn_at IS NULL", ("t", new[] { x.Waits, x.Prerequisite })));
        await Send(writer, s, x.Projects, "setDispatch", new { date = (string)go["today"]!, note = $"dispatch/1 {Demo} -{x.Waits:D} -{x.Prerequisite:D}" });
        Assert.Equal(0L, await Count("SELECT count(*) FROM work_approvals WHERE ticket=ANY(@t) AND withdrawn_at IS NULL", ("t", new[] { x.Waits, x.Prerequisite })));
        // Undo of an approved ticket not started: its approval withdrawn.
        await Send(writer, s, x.Projects, "setDispatch", new { date = (string)go["today"]!, note = $"dispatch/1 {Demo} -{x.Approved:D}" });
        Assert.Equal(0L, await Count("SELECT count(*) FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL", ("t", x.Approved)));
        // Undone, it may be grilled.
        Assert.True((bool)(await feeds.Read(s.App, StarterWorkspace.Draft("projects").Feeds, false, default, x.Projects.Id))["feeds"]!["work"]!["memories"]!
            .AsArray().Single(m => (string?)m!["id"] == x.Approved.ToString())!["work"]!["grill"]!["ok"]!);
        // Close the milestone whose every piece is done, with its line, at the revision its card gave.
        await Confirmed(writer, s, x.Projects, "close", new { work = closable, revision = (int)cards[closable.ToString()]!["revision"]!, summary = "DEMO the fence stands straight." });
        Assert.Equal(("done", "review", "review"), (await State(closable), await State(waiting), await State(laned)));
        // Add a note to a handed ticket, at the revision its card gave: the ticket gains it, and its lead gets one notice.
        var noted = x.Checks[0];
        await Confirmed(writer, s, x.Projects, "note", new { work = noted, revision = (int)notes[noted.ToString()]["revision"]!, text = "DEMO try it on the small phone too." });
        Assert.EndsWith("]: DEMO try it on the small phone too.", await Content(noted));
        Assert.Equal([("note", "lead", false, false)], (await Notices(noted)).Where(n => n.Event == "note").ToArray());
        // The status menu, each at the revision its card gave: Not needed on the ticket a session outside T3 holds (its
        // claim ends), Backlog on the ticket a lead works with a check under Needs you, just noted (its dispatch and the
        // check end; its revision is the note's), and Delete on a plain one (into the trash).
        int RevisionOf(Guid id) => (int)StatusById(id)["revision"]!;
        await Confirmed(writer, s, x.Projects, "status", new { work = offline, revision = RevisionOf(offline), state = "cancelled", summary = "DEMO not needed: pages load fast enough." });
        await Confirmed(writer, s, x.Projects, "status", new { work = x.Checks[0], revision = await Rev(x.Checks[0]), state = "backlog" });
        await Confirmed(writer, s, x.Projects, "status", new { work = sitemap, revision = RevisionOf(sitemap), delete = true });
        Assert.Equal(("cancelled", "backlog"), (await State(offline), await State(x.Checks[0])));
        Assert.Equal(0L, await Count("SELECT count(*) FROM work_owner_state_checks(@t)", ("t", x.Checks[0])));
        Assert.Equal(1L, await Count("SELECT count(*) FROM memory_trash WHERE memory_id=@t", ("t", sitemap)));
        // Grill it on a Backlog card: one launch, its ticket unchanged.
        var sanding = await States(x.Prerequisite);
        await Confirmed(writer, s, x.Projects, "grill", new { work = x.Prerequisite, request = Guid.NewGuid() });
        Assert.Equal(sanding, await States(x.Prerequisite));
        Assert.Equal(2L, await Count("SELECT count(*) FROM work_grills"));
        // Filed by agents: Good to go on the filed feature and Drop (Not needed) on the filed task, as the page sends them, at
        // the revision their cards gave; each frees its place under the project's limit.
        Assert.Equal(2L, await Waiting());
        await Send(writer, s, x.Projects, "setDispatch", new { date = (string)go["today"]!, note = $"dispatch/1 {Demo} +{filedFeature:D}" });
        Assert.Equal(1L, await Count("SELECT count(*) FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL AND source='board'", ("t", filedFeature)));
        await Confirmed(writer, s, x.Projects, "status", new { work = filedTask, revision = RevisionOf(filedTask), state = "cancelled", summary = "DEMO not needed: the tins are labelled." });
        Assert.Equal("cancelled", await State(filedTask));
        Assert.Equal(0L, await Waiting());
        // Two more passes, each with a fresh observation, move nothing else.
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        Assert.Equal(2L, await Count("SELECT count(*) FROM agent_actions a JOIN work_grills g ON g.request=a.id WHERE a.verb='launch' AND a.state='confirmed'"));
    }
}

static class JsonObjectAlso
{
    public static JsonObject Also(this JsonObject o, Action<JsonObject> change) { change(o); return o; }
}
