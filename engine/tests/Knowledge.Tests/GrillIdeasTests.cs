using System.Text.Json.Nodes;
using Knowledge.Cli;
using Knowledge.Connectors;
using Knowledge.Mcp;
using Knowledge.Relationships;
using Npgsql;

namespace Knowledge.Tests;

// From the ideas inbox (migration 136; docs/dev/grill.md, An idea; docs/dev/dispatch.md, A bug a person reports). Grill it
// on an idea starts a T3 session in the ideas folder (the T3 project mapped to project-ideas) at its root, whose questions
// wait under Needs you; the grill's verdict is kept with grill_verdict and each verdict hands over what it should: go a
// project with its charter and first goal, test first one dated task, park and drop the idea left in the inbox with its
// reason and bring-it-back line, nothing deleted; each comes back on its look-back date, and the answers count toward the
// grill's record. A bug the person reports from the app or a marked login is approved by the report; one tagged
// owner-decision waits, and any other is handled as today. Every test runs with per-person scopes on, and after each change
// two more passes move nothing else. Every idea, project, ticket and model is made up.
public sealed partial class DispatchTests
{
    const string Ideas = AgentTeam.IdeasProject;
    static readonly RhythmConfig GrillPages = MemoryToolSettings.With("tools: on, work: on, grill: on");

    // The app's feed reader and dashboard writer with memory.grill on, so an idea's Grill it hands the session the grill tool.
    async Task<(DashboardFeeds Feeds, DashboardWriter Writer)> GrillingPages(Stack s)
    {
        var config = TestSettings.Use();
        var registry = s.Host.Registry!;
        var db = new Database(fixture.Source, registry.Policies(config));
        var graph = await new Principals(fixture.Source).System(Principals.GraphName, default);
        var map = new RelationshipHost(db, () => RelationshipHostConfiguration.From(config, graph, Path.Combine(root, "state")),
            c => new CatalogRelationshipSource(c, registry, (wanted, ct) => CatalogReader.Inventory(db, c.Principal, wanted, ct)), registry);
        return (new DashboardFeeds(db, map, registry, GrillPages), new DashboardWriter(map, s.Dashboards, registry, GrillPages));
    }

    // An idea jotted by an AI client: in project-ideas, or with project null tagged project-idea instead.
    async Task<Guid> Idea(Stack s, string words, bool tagged = false) =>
        (await new MemoryStore(fixture.Source).Create(s.House, new("DEMO idea: " + words, tagged ? ["project-idea"] : [], "shared", Project: tagged ? null : Ideas),
            MemoryLogins.Mcp, default)).Id;

    // The ideas folder: the T3's other project, mapped to project-ideas.
    async Task IdeasFolder(Stack s, Guid connection) =>
        await s.Runtime.Map(connection, FakeT3.OtherProject, Ideas, new HashSet<string> { Demo, Other, Ideas }, s.App, default);

    // An idea's card as Projects reads it (its inbox feed, or the tagged ideas'), for the reader.
    async Task<JsonObject> IdeaCard(DashboardFeeds feeds, Stack s, (Guid Id, int Version) page, Guid idea, Guid? reader = null)
    {
        var read = (await feeds.Read(reader ?? s.App, StarterWorkspace.Draft("projects").Feeds, false, default, page.Id))["feeds"]!;
        return read["inbox"]!["memories"]!.AsArray().Concat(read["ideas"]!["memories"]!.AsArray())
            .First(m => (string?)m!["id"] == idea.ToString())!["idea"]!.AsObject();
    }

    // What an idea's grill must not move: the ideas (words, revision, tags, events), the trash, work items, approvals and
    // dispatch's log.
    async Task<string> IdeaRows(params Guid[] ideas) => (string)(await MemoryRows.Scalar(fixture.Source, """
        SELECT md5(concat_ws('|',
          (SELECT string_agg(m.id||':'||m.revision||':'||md5(m.content)||':'||array_to_string(m.tags,','),',' ORDER BY m.id) FROM memories m WHERE m.id=ANY(@i)),
          (SELECT count(*)::text FROM memory_events e WHERE e.memory_id=ANY(@i)),
          (SELECT count(*)::text FROM memory_trash), (SELECT count(*)::text FROM memory_work),
          (SELECT count(*)::text FROM work_approvals), (SELECT count(*)::text FROM dispatch_log)))
        """, ("i", ideas)))!;

    // The verdicts as kept, and the ledger's state of each.
    async Task<string> VerdictRows() => (string)(await MemoryRows.Scalar(fixture.Source, """
        SELECT coalesce(md5(string_agg(v.decision||':'||v.decided||':'||coalesce(v.settled_by::text,'-')||':'||coalesce(s.outcome,'-')||':'||coalesce(s.review_at::text,'-'),
          ',' ORDER BY v.decision)),'none')
        FROM grill_verdicts v CROSS JOIN LATERAL memory_decision_at(v.decision,(SELECT revision FROM memories WHERE id=v.decision)) s
        """))!;

    // The ideas inbox put out of the way once a test is done: its project renamed, so a later test's Projects board finds no
    // project-ideas, as the board's fixture has it (FinishPageTests). Nothing is deleted.
    async Task IdeasPutAway() => await MemoryRows.Run(fixture.Source,
        "UPDATE memory_projects SET slug='demo-ideas-'||left(md5(id::text),8) WHERE slug=@s", ("s", Ideas));

    async Task LookBackDue(Guid decision) => await MemoryRows.Run(fixture.Source, """
        UPDATE memory_decision_states SET review_at=now()-interval '1 hour' WHERE memory_id=@d AND revision=(SELECT revision FROM memories WHERE id=@d)
        """, ("d", decision));

    [PostgresFact] public async Task GrillIt_OnAnIdea_StartsInTheIdeasFolderAtItsRoot_ItsQuestionsUnderNeedsYou_AndNothingElseMoves()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        var idea = await Idea(s, "a seed swap box at the gate.");
        await ScopesOn();
        try
        {
            var page = await Starter(s, "projects");
            // memory.grill off: the card says why, and the write is refused in the same words.
            var (plain, plainWriter) = await Pages(s);
            var off = (await IdeaCard(plain, s, page, idea))["grill"]!;
            Assert.Equal((false, AgentTeam.IdeaGrillOff), ((bool)off["ok"]!, (string?)off["reason"]));
            Assert.Equal(AgentTeam.IdeaGrillOff, await GrillRefused(plainWriter, s, page, new { idea, request = Guid.NewGuid() }));
            // On, but no T3 project is mapped to project-ideas yet: the card says where Grill starts.
            var (feeds, writer) = await GrillingPages(s);
            Assert.Equal($"Grill starts in the T3 project mapped to {Ideas}, and no T3 that dispatches maps it: map it in Settings → Connections.",
                (string?)(await IdeaCard(feeds, s, page, idea))["grill"]!["reason"]);
            await IdeasFolder(s, c.Id);
            var card = await IdeaCard(feeds, s, page, idea);
            Assert.True((bool)card["grill"]!["ok"]!);
            Assert.Empty(card["verdicts"]!.AsArray());
            // An AI client's login reads the card with the write's refusal of it.
            Assert.Equal(AgentTeam.GrillAppOnly, (string?)(await IdeaCard(feeds, s, page, idea, s.House))["grill"]!["reason"]);
            var before = await IdeaRows(idea);

            var request = Guid.NewGuid();
            var answer = await Send(writer, s, page, "grill", new { idea, request });
            Assert.Equal(("grill", "confirmed", idea.ToString("D")), ((string?)answer["action"]!["verb"], (string?)answer["action"]!["state"], (string?)answer["action"]!["idea"]));
            Assert.Equal("Grill started in T3 on alpha: its questions show under Needs you on Agent Team.", (string?)answer["summary"]);
            // One launch in the ideas folder, its first message Rhythm's own pointing at the grill tool with the idea's id, on
            // the pool's first target a lead may use; at the folder's root: no worktree.
            var launched = Assert.Single(t3.Launches);
            Assert.Equal((FakeT3.OtherProject, AgentTeam.IdeaGrillMessage(idea), "Grill: DEMO idea: a seed swap box at the gate.", request.ToString("D")),
                ((string)launched["projectId"]!, (string)launched["message"]!, (string)launched["title"]!, (string)launched["clientRequestId"]!));
            Assert.Contains($"grill tool with idea_id {idea:D}", (string)launched["message"]!);
            Assert.Null(launched["workspaceStrategy"]);
            Assert.Equal(("acct-a", "model-one"), ((string)launched["modelSelection"]!["instanceId"]!, (string)launched["modelSelection"]!["model"]!));
            // Recorded as a person's launch from this page with no work item, and as the idea's grill.
            Assert.Equal($"launch|-|{page.Id:D}|confirmed", await MemoryRows.Scalar(fixture.Source,
                "SELECT verb||'|'||coalesce(work_id::text,'-')||'|'||dashboard_id||'|'||state FROM agent_actions WHERE id=@r", ("r", request)));
            Assert.Equal($"{idea:D}|t", await MemoryRows.Scalar(fixture.Source,
                "SELECT ticket::text||'|'||(workspace IS NULL)::text::char FROM work_grills WHERE request=@r", ("r", request)));
            var thread = (string)answer["action"]!["thread"]!;

            await s.Runtime.ObserveAll(default);
            var grill = (await IdeaCard(feeds, s, page, idea))["grill"]!;
            Assert.Equal((false, "A grill session is running on this idea: its questions show under Needs you on Agent Team.", "running", thread),
                ((bool)grill["ok"]!, (string?)grill["reason"], (string?)grill["session"]!["state"], (string?)grill["session"]!["thread"]));
            // A second press answers with that session; the same request again from its record.
            var second = await Send(writer, s, page, "grill", new { idea, request = Guid.NewGuid() });
            Assert.Equal(("unchanged", request.ToString("D"), thread), ((string?)second["action"]!["state"], (string?)second["action"]!["request"], (string?)second["action"]!["thread"]));
            Assert.Equal("confirmed", (string?)(await Send(writer, s, page, "grill", new { idea, request }))["action"]!["state"]);
            Assert.Single(t3.Launches);

            // Its question waits under Needs you, answerable there.
            t3.Ask(thread, "req-demo-idea", FakeT3.Item("DEMO who fills the box?", ("Neighbours", null, null), ("Only us", null, null)));
            await s.Runtime.ObserveAll(default);
            var question = (await TeamFeed(s))["questions"]!.AsArray().Single(q => (string?)q!["thread"] == thread)!;
            Assert.Equal(("session", true, 1), ((string?)question["role"], (bool)question["answerable"]!, question["items"]!.AsArray().Count));
            Assert.Null(question["work"]);
            var agents = await Starter(s, "agents");
            await Confirmed(writer, s, agents, "answer", new { connection = c.Id.ToString("D"), thread, question = "req-demo-idea",
                answers = new object[] { new { choice = 0 } }, request = Guid.NewGuid() });

            // Nothing else moved: the idea, the trash, work items, approvals, dispatch's log; nor in two more passes.
            Assert.Equal(before, await IdeaRows(idea));
            await TwoMorePasses(s, () => IdeaRows(idea));
            Assert.Single(t3.Launches);
            // Its session ends: Grill is offered again.
            Finish(t3, thread);
            await s.Runtime.ObserveAll(default);
            Assert.True((bool)(await IdeaCard(feeds, s, page, idea))["grill"]!["ok"]!);
        }
        finally { await IdeasPutAway(); await Scoped.Mode(fixture.Source, "off"); }
    }

    // Park, drop and test first: each kept with its decision and nothing else changed on the idea; test first one dated task
    // whose day brings the idea back (the grill asks what the test showed), and its answer a new verdict that settles it; a
    // park answered on its day from the card.
    [PostgresFact] public async Task Verdicts_ParkDropAndTestFirst_LeaveTheIdea_AndComeBackOnTheirDay()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        await IdeasFolder(s, c.Id);
        var parked = await Idea(s, "a bench by the pond.");
        var dropped = await Idea(s, "a hedge maze.", tagged: true);
        var tested = await Idea(s, "an honesty box for eggs.");
        await ScopesOn();
        try
        {
            var page = await Starter(s, "projects");
            var (feeds, writer) = await GrillingPages(s);
            var before = await IdeaRows(parked, dropped, tested);
            await using var chat = await ToolsAs(s.House);
            // The grill tool names the idea and how its verdict is kept.
            var handed = MemoryToolClient.Text(await chat.Raw(HarnessTools.GrillTool, new { idea_id = parked }));
            Assert.Contains($"What to grill: the idea in memory {parked:D}, from the ideas inbox", handed);
            Assert.Contains("keep the verdict with Rhythm's grill_verdict tool", handed);
            Assert.True((await chat.Raw(HarnessTools.GrillTool, new { idea_id = parked, ticket = parked })).IsError == true);

            // A park keeps its bring-back line, or nothing is kept.
            var refused = await chat.Refused(MemoryTools.GrillVerdictTool, new { idea = parked, verdict = "park", reason = "DEMO not this summer." });
            Assert.Equal("invalid", (string)refused["code"]!);
            Assert.Contains("bring it back", (string)refused["error"]!);
            Assert.Equal(0L, await Count("SELECT count(*) FROM grill_verdicts WHERE idea=@i", ("i", parked)));
            var park = await chat.Ok(MemoryTools.GrillVerdictTool, new { idea = parked, verdict = "park", reason = "DEMO not this summer.", bring_back_if = "DEMO the pond is cleared." });
            Assert.Equal(("park", "park", false, false), ((string)park["verdict"]!, (string)park["decided"]!, (bool)park["overruled"]!, (bool)park["replayed"]!));
            Assert.Contains("marked parked, with the reason and its bring-it-back line; nothing was deleted", (string)park["message"]!);
            var parkDecision = Guid.Parse((string)park["decision"]!);
            Assert.Equal("shared|grill-verdict|t", await MemoryRows.Scalar(fixture.Source, """
                SELECT m.scope||'|'||array_to_string(m.tags,',')||'|'||(m.content LIKE 'Decided to park the idea “DEMO idea: a bench by the pond.” for now, as the grill advised.%')::text::char
                FROM memories m JOIN memory_decisions d ON d.memory_id=m.id WHERE m.id=@d
                """, ("d", parkDecision)));
            // A drop, overruled into a park? No: agreed, on the tagged idea, keeping its bring-back line.
            var drop = await chat.Ok(MemoryTools.GrillVerdictTool, new { idea = dropped, verdict = "drop", reason = "DEMO it takes ten years to grow.", bring_back_if = "DEMO we buy the field." });
            Assert.Contains("marked dropped", (string)drop["message"]!);
            // Test first hands over its test and its day, or nothing is kept.
            Assert.Equal("invalid", (string)(await chat.Refused(MemoryTools.GrillVerdictTool, new { idea = tested, verdict = "test_first", reason = "DEMO do people stop?" }))["code"]!);
            var day = DateTime.UtcNow.AddDays(14).ToString("yyyy-MM-dd");
            var test = await chat.Ok(MemoryTools.GrillVerdictTool, new
            {
                idea = tested, verdict = "test_first", reason = "DEMO do people stop?", test = "DEMO put six eggs out on Saturday.", look_back = day,
                idempotency_key = "demo-test-first-eggs",
            });
            var task = Guid.Parse((string)test["test"]!["id"]!);
            var testDecision = Guid.Parse((string)test["decision"]!);
            // One task on the list, due that day; a retry under the same key keeps nothing twice.
            Assert.Equal($"task|{day}|Test for the idea “DEMO idea: an honesty box for eggs.”: DEMO put six eggs out on Saturday.", await MemoryRows.Scalar(fixture.Source,
                "SELECT array_to_string(tags,',')||'|'||to_char(due_at AT TIME ZONE install_timezone(),'YYYY-MM-DD')||'|'||content FROM memories WHERE id=@t", ("t", task)));
            var again = await chat.Ok(MemoryTools.GrillVerdictTool, new
            {
                idea = tested, verdict = "test_first", reason = "DEMO do people stop?", test = "DEMO put six eggs out on Saturday.", look_back = day,
                idempotency_key = "demo-test-first-eggs",
            });
            Assert.Equal((testDecision.ToString("D"), true), ((string)again["decision"]!, (bool)again["replayed"]!));
            Assert.Equal(3L, await Count("SELECT count(*) FROM grill_verdicts"));
            Assert.Equal(1L, await Count("SELECT count(*) FROM memories WHERE 'task'=ANY(tags) AND content LIKE 'Test for the idea%'"));

            // The ideas are as they were, none deleted; each card shows its verdict, none due yet.
            Assert.Equal(before, await IdeaRows(parked, dropped, tested));
            var v = (await IdeaCard(feeds, s, page, parked))["verdicts"]!.AsArray().Single()!;
            Assert.Equal(("park", "park", "DEMO not this summer.", "DEMO the pond is cleared.", false), ((string?)v["verdict"], (string?)v["decided"],
                (string?)v["reason"], (string?)v["bringBackIf"], (bool)v["due"]!));
            Assert.Equal("drop", (string?)(await IdeaCard(feeds, s, page, dropped))["verdicts"]![0]!["decided"]);
            Assert.Contains("Its test is not due yet", MemoryToolClient.Text(await chat.Raw(HarnessTools.GrillTool, new { idea_id = tested })));

            // The test's day comes: its card asks, and the grill asks first what the test showed.
            await LookBackDue(testDecision);
            v = (await IdeaCard(feeds, s, page, tested))["verdicts"]![0]!;
            Assert.Equal((true, """["grill","unknown"]"""), ((bool)v["due"]!, v["answers"]!.ToJsonString()));
            Assert.Contains("Its test was due", MemoryToolClient.Text(await chat.Raw(HarnessTools.GrillTool, new { idea_id = tested })));
            Assert.Contains("answered by grilling the idea again", await GrillRefused(writer, s, page, new { decision = testDecision, revision = (int)v["revision"]!, answer = "right" }));
            // The answer turns it into a park, which settles the test's verdict.
            var after = await chat.Ok(MemoryTools.GrillVerdictTool, new { idea = tested, verdict = "park", reason = "DEMO two people stopped.", bring_back_if = "DEMO the lane gets busier." });
            Assert.Equal(testDecision.ToString("D"), (string?)after["settled"]!.AsArray().Single());
            var both = (await IdeaCard(feeds, s, page, tested))["verdicts"]!.AsArray();
            Assert.Equal(("park", false, "test_first", true, false), ((string?)both[0]!["decided"], (bool)both[0]!["settled"]!, (string?)both[1]!["decided"],
                (bool)both[1]!["settled"]!, (bool)both[1]!["due"]!));

            // The park's day comes: the grill holds the person to its line, and the card answers it: leaving it was right.
            await LookBackDue(parkDecision);
            v = (await IdeaCard(feeds, s, page, parked))["verdicts"]![0]!;
            Assert.Equal((true, """["grill","right","unknown"]"""), ((bool)v["due"]!, v["answers"]!.ToJsonString()));
            Assert.Contains("parked with this line on what would bring it back: DEMO the pond is cleared.", MemoryToolClient.Text(await chat.Raw(HarnessTools.GrillTool, new { idea_id = parked })));
            Assert.Equal("A parked or dropped idea's look-back is answered by grilling it again (Grill it), right (leave it) or unknown (not yet).",
                await GrillRefused(writer, s, page, new { decision = parkDecision, revision = (int)v["revision"]!, answer = "wrong" }));
            var moved = await VerdictRows();
            var answered = await Send(writer, s, page, "grill", new { decision = parkDecision, revision = (int)v["revision"]!, answer = "right" });
            Assert.Equal(("confirmed", "Kept: leaving it was right. The idea stays as it is."), ((string?)answered["action"]!["state"], (string?)answered["summary"]));
            Assert.NotEqual(moved, await VerdictRows());
            v = (await IdeaCard(feeds, s, page, parked))["verdicts"]![0]!;
            Assert.Equal(("right", false), ((string?)v["outcome"], (bool)v["due"]!));
            // An AI client's login is refused the answer.
            Assert.Equal(AgentTeam.LookBackAppOnly, (await Assert.ThrowsAsync<DashboardWriteRefused>(() =>
                Team(s).Act(s.House, page.Id, page.Version, "grill", "grill", System.Text.Json.JsonSerializer.SerializeToElement(new { decision = parkDecision, revision = 1, answer = "right" }), null, default))).Message);

            // Nothing else moved, nor in two more passes; nothing deleted.
            Assert.Equal(before, await IdeaRows(parked, dropped, tested));
            await TwoMorePasses(s, async () => await VerdictRows() + await IdeaRows(parked, dropped, tested));
        }
        finally { await IdeasPutAway(); await Scoped.Mode(fixture.Source, "off"); }
    }

    // A project with its charter in its box and a first goal, as a go's grill leaves it.
    async Task<Guid> Launched(Stack s, string project, Guid? goal = null)
    {
        var charter = await new MemoryStore(fixture.Source).Create(s.House, new($"DEMO charter of {project}.\n\n## Vision\nA small thing done well.", [], "shared", Project: project),
            MemoryLogins.Mcp, default);
        await MemoryRows.Run(fixture.Source, "UPDATE memories SET status='canonical',capsule='project',capsule_slot='charter' WHERE id=@i", ("i", charter.Id));
        return goal ?? await FirstGoal(s, project);
    }

    // A project's first goal, in the household's scope: a milestone with two done-lines.
    async Task<Guid> FirstGoal(Stack s, string project) =>
        (await new MemoryStore(fixture.Source).CreateWork(s.House, new("Milestone: the first season (DEMO)\n\nDone-lines:\n- The first thing is up.\n- Ten people used it.", [], "shared",
            Project: project), "feature", "backlog", null, null, MemoryLogins.Mcp, default)).Write.Id;

    // Go makes the project with its charter and first goal; the idea is grilled as that project from then on. Each go's
    // look-back, answered on its day, counts toward the grill's record in four cases: a go that worked (right), an
    // overruled drop that worked (too harsh), an overruled drop that failed (right), and a go that failed (too soft); an
    // accepted drop teaches nothing and is not counted. An unknown asks again later.
    [PostgresFact] public async Task Go_MakesTheProjectWithItsCharterAndGoal_AndLookBacksCountTowardTheGrillsRecord()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        await IdeasFolder(s, c.Id);
        var swap = await Idea(s, "a seed swap box at the gate.");
        var maze = await Idea(s, "a willow maze.");
        var pond = await Idea(s, "a wildlife pond.");
        var bees = await Idea(s, "two beehives.");
        var stall = await Idea(s, "a plant stall.");
        await ScopesOn();
        try
        {
            var page = await Starter(s, "projects");
            var (feeds, writer) = await GrillingPages(s);
            await using var chat = await ToolsAs(s.House);
            Assert.Equal("No look-back answered yet: the grill's record starts with the first go you look back on.",
                (string?)(await Portfolio(feeds, s, page))["grillRecord"]!["line"]);

            // A go saves the charter and names the first goal first.
            var goal = await FirstGoal(s, "demo-seed-swap");
            var refused = await chat.Refused(MemoryTools.GrillVerdictTool, new { idea = swap, verdict = "go", reason = "DEMO neighbours asked.", project = "demo-seed-swap", goal });
            Assert.Contains("saves the project's charter first", (string)refused["error"]!);
            Assert.Contains("names the project it made", (string)(await chat.Refused(MemoryTools.GrillVerdictTool, new { idea = swap, verdict = "go", reason = "DEMO neighbours asked." }))["error"]!);
            Assert.Equal(goal, await Launched(s, "demo-seed-swap", goal));
            var go = await chat.Ok(MemoryTools.GrillVerdictTool, new { idea = swap, verdict = "go", reason = "DEMO neighbours asked.", project = "demo-seed-swap", goal,
                idempotency_key = "demo-go-seed-swap" });
            var swapDecision = Guid.Parse((string)go["decision"]!);
            // A retry under the same key is answered again, not refused as an idea that went ahead.
            var retried = await chat.Ok(MemoryTools.GrillVerdictTool, new { idea = swap, verdict = "go", reason = "DEMO neighbours asked.", project = "demo-seed-swap", goal,
                idempotency_key = "demo-go-seed-swap" });
            Assert.Equal((swapDecision.ToString("D"), true), ((string)retried["decision"]!, (bool)retried["replayed"]!));
            Assert.Equal("demo-seed-swap", await MemoryRows.Scalar(fixture.Source,
                "SELECT p.slug FROM memories m JOIN memory_projects p ON p.id=m.project_id WHERE m.id=@d", ("d", swapDecision)));
            var v = (await IdeaCard(feeds, s, page, swap))["verdicts"]![0]!;
            Assert.Equal(("go", "demo-seed-swap", goal.ToString("D")), ((string?)v["decided"], (string?)v["project"], (string?)v["goal"]));
            // From then on it is grilled as its project, never again as an idea.
            const string went = "This idea went ahead as the project demo-seed-swap: grill that project instead.";
            Assert.Equal(went, (string?)(await IdeaCard(feeds, s, page, swap))["grill"]!["reason"]);
            Assert.Equal(went, await GrillRefused(writer, s, page, new { idea = swap, request = Guid.NewGuid() }));
            Assert.Contains("went ahead as the project demo-seed-swap", MemoryToolClient.Text(await chat.Raw(HarnessTools.GrillTool, new { idea_id = swap })));
            Assert.Contains("went ahead as the project demo-seed-swap",
                (string)(await chat.Refused(MemoryTools.GrillVerdictTool, new { idea = swap, verdict = "drop", reason = "DEMO.", bring_back_if = "DEMO." }))["error"]!);

            // The grill said drop and the person went ahead anyway: an overrule, on two ideas.
            var mazeGoal = await Launched(s, "demo-maze");
            var overruled = await chat.Ok(MemoryTools.GrillVerdictTool, new { idea = maze, verdict = "drop", decided = "go", reason = "DEMO willow needs water we lack.", project = "demo-maze", goal = mazeGoal });
            Assert.True((bool)overruled["overruled"]!);
            Assert.StartsWith("Kept: the grill said drop and the person decided go (an overrule).", (string)overruled["message"]!);
            Assert.Contains("although the grill's verdict was drop", (string)(await MemoryRows.Scalar(fixture.Source, "SELECT content FROM memories WHERE id=@d", ("d", Guid.Parse((string)overruled["decision"]!))))!);
            var pondGoal = await Launched(s, "demo-pond");
            var pondKept = await chat.Ok(MemoryTools.GrillVerdictTool, new { idea = pond, verdict = "drop", decided = "go", reason = "DEMO the clay leaks.", project = "demo-pond", goal = pondGoal });
            var beesGoal = await Launched(s, "demo-bees");
            var beesKept = await chat.Ok(MemoryTools.GrillVerdictTool, new { idea = bees, verdict = "go", reason = "DEMO the orchard needs them.", project = "demo-bees", goal = beesGoal });
            var stallKept = await chat.Ok(MemoryTools.GrillVerdictTool, new { idea = stall, verdict = "drop", reason = "DEMO nobody walks past.", bring_back_if = "DEMO the footpath opens." });

            // Their days come; each card asks, and the answers are kept as the ledger's outcomes.
            var decisions = new[] { swapDecision, Guid.Parse((string)overruled["decision"]!), Guid.Parse((string)pondKept["decision"]!),
                Guid.Parse((string)beesKept["decision"]!), Guid.Parse((string)stallKept["decision"]!) };
            foreach (var d in decisions) await LookBackDue(d);
            async Task<JsonObject> Answer(Guid idea, string answer)
            {
                var due = (await IdeaCard(feeds, s, page, idea))["verdicts"]![0]!;
                Assert.True((bool)due["due"]!);
                return await Send(writer, s, page, "grill", new { decision = Guid.Parse((string)due["decision"]!), revision = (int)due["revision"]!, answer });
            }
            Assert.Equal("""["right","wrong","unknown"]""", (await IdeaCard(feeds, s, page, swap))["verdicts"]![0]!["answers"]!.ToJsonString());
            Assert.Equal("Kept: going ahead worked out. It counts toward the grill's record.", (string?)(await Answer(swap, "right"))["summary"]);
            await Answer(maze, "right");
            Assert.Equal("Kept: going ahead did not work out. It counts toward the grill's record.", (string?)(await Answer(pond, "wrong"))["summary"]);
            // Not yet: asked again later.
            var later = await Answer(bees, "unknown");
            Assert.StartsWith("Kept: not yet. It asks again on ", (string?)later["summary"]);
            Assert.False((bool)(await IdeaCard(feeds, s, page, bees))["verdicts"]![0]!["due"]!);
            await LookBackDue(decisions[3]);
            await Answer(bees, "wrong");
            await Answer(stall, "right");

            // The record: four go's looked back on (the accepted drop is not counted): right 2, too harsh 1, too soft 1.
            var record = (await Portfolio(feeds, s, page))["grillRecord"]!;
            Assert.Equal((4, 2, 1, 1, "The grill's calls you looked back on: 4. It was right 2, too harsh 1, too soft 1."),
                ((int)record["counted"]!, (int)record["right"]!, (int)record["tooHarsh"]!, (int)record["tooSoft"]!, (string?)record["line"]));
            // A stale revision is refused, as the ledger refuses it.
            await Assert.ThrowsAsync<DashboardWriteRefused>(() => Send(writer, s, page, "grill", new { decision = swapDecision, revision = 1, answer = "wrong" }));

            // Nothing else moved, nor in two more passes; no idea deleted.
            Assert.Equal(0L, await Count("SELECT count(*) FROM memory_trash t WHERE t.memory_id=ANY(@i)", ("i", new[] { swap, maze, pond, bees, stall })));
            await TwoMorePasses(s, async () => await VerdictRows() + await IdeaRows(swap, maze, pond, bees, stall));
        }
        finally { await IdeasPutAway(); await Scoped.Mode(fixture.Source, "off"); }
    }

    // A bug the person reports from the app or a login marked as speaking for them, in a project a T3 dispatches, is
    // approved by the report and handed on with no Good to go; one tagged owner-decision waits; one from a login not
    // marked, another person's, a task, or in a project no T3 dispatches is handled as today.
    [PostgresFact] public async Task OwnersBugReport_IsApprovedByTheReport_OwnerDecisionWaits_AndAnyOtherIsAsToday()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Dispatching(s, t3);
        await ScopesOn();
        await Scoped.Execute(fixture.Source, "UPDATE memberships SET role=CASE WHEN person_id='alex' THEN 'admin' ELSE 'member' END WHERE person_id IN ('alex','sam')");
        try
        {
            var tag = Guid.NewGuid().ToString("N")[..6];
            var alexApp = await Scoped.Principal(fixture.Source, "bug-app-alex-" + tag, "app", "alex");
            var samApp = await Scoped.Principal(fixture.Source, "bug-app-sam-" + tag, "app", "sam");
            var marked = await Scoped.Principal(fixture.Source, "bug-chat-alex-" + tag, "harness", "alex");
            var plain = await Scoped.Principal(fixture.Source, "bug-plain-alex-" + tag, "harness", "alex");
            await new Principals(fixture.Source).SetMark("bug-chat-alex-" + tag, null, default);
            var store = new MemoryStore(fixture.Source);
            async Task<Guid> Report(Guid who, string words, string channel, string type = "bug", string project = Demo, string[]? tags = null) =>
                (await store.CreateWork(who, new("DEMO: " + words, tags ?? [], "shared", Project: project), type, "backlog", null, null,
                    new MemoryCall(channel, channel == "mcp" ? "DEMO client" : null), default)).Write.Id;
            var before = await Count("SELECT count(*) FROM work_approvals");

            // From the app, by the Family admin: Ready, approved by the report.
            var fromApp = await Report(alexApp, "The gate latch broke after the repaint: it no longer closes.", "app");
            Assert.Equal(("ready", "reported"), (await State(fromApp), await SourceOf(fromApp)));
            // Moved by the engine, remembered so a withdrawal puts it back, and given by the person's own login.
            Assert.Equal("backlog|t", await MemoryRows.Scalar(fixture.Source,
                "SELECT a.restore->>'state'||'|'||(a.given_by=@p)::text::char FROM work_approvals a WHERE a.ticket=@t AND a.withdrawn_at IS NULL",
                ("t", fromApp), ("p", alexApp)));
            // From a login marked as speaking for them: the same.
            var fromChat = await Report(marked, "The path lights stopped after the timer change: they stay off.", "mcp");
            Assert.Equal(("ready", "reported"), (await State(fromChat), await SourceOf(fromChat)));
            await using (var chat = await ToolsAs(marked))
            {
                Assert.Equal("reported", (string?)(await chat.Ok(MemoryTools.VerifyGrantTool, new { id = fromChat }))["source"]);
                // Through create_work, its answer says the report approved it, at its state now.
                var filed = await chat.Ok(MemoryTools.CreateWorkTool, new { content = "DEMO: The pump stopped after the filter change: no water reaches the beds.",
                    project = Demo, work_type = "bug", workspace = "shared" });
                Assert.Equal(("ready", 2), ((string?)filed["work"]!["state"], (int)filed["revision"]!));
                Assert.Contains("Your report approved it", (string)filed["message"]!);
                var other = await chat.Ok(MemoryTools.CreateWorkTool, new { content = "DEMO: Paint the pump house.", project = Demo, work_type = "task", workspace = "shared" });
                Assert.DoesNotContain("Your report approved it", (string)other["message"]!);
            }
            // Tagged owner-decision: it waits for a Good to go.
            var held = await Report(alexApp, "The shed alarm broke: it beeps all night.", "app", tags: ["owner-decision"]);
            // As today: a login not marked, another person's report, a task, a project no T3 dispatches.
            var unmarked = await Report(plain, "The tap drips since the washer change.", "mcp");
            var bySam = await Report(samApp, "The hose reel jams since it was oiled.", "app");
            var task = await Report(alexApp, "Paint the gate.", "app", type: "task");
            var elsewhere = await Report(alexApp, "The kettle broke after descaling.", "app", project: "demo-unmapped");
            foreach (var waits in new[] { held, unmarked, bySam, task, elsewhere })
                Assert.Equal(("backlog", (string?)null), (await State(waits), await SourceOf(waits)));
            Assert.Equal(before + 3, await Count("SELECT count(*) FROM work_approvals"));

            // Dispatch hands the reported bugs to the project's lead, as any approved ticket; the rest stay where they are.
            await Appoint(s, Demo);
            await s.Dispatch.Tick(default);
            Assert.NotNull(await LeadOf(fromApp));
            Assert.NotNull(await LeadOf(fromChat));
            foreach (var waits in new[] { held, unmarked, bySam, task, elsewhere }) Assert.Null(await LeadOf(waits));
            async Task<string> Snapshot() => string.Join("|", await Count("SELECT count(*) FROM work_approvals WHERE withdrawn_at IS NULL"),
                await MemoryRows.Scalar(fixture.Source, "SELECT string_agg(memory_id::text||'='||state,',' ORDER BY memory_id) FROM memory_work"),
                await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice'"));
            await TwoMorePasses(s, Snapshot);
        }
        finally { await Scoped.Mode(fixture.Source, "off"); }
    }
}

// Migration 136 rehearsed on a database as 135 leaves it: it approves no bug filed before it, changes no approval, ticket
// or notice, says what it found, keeps every new function on the schema's search path and out of PUBLIC's reach, and
// refuses in its own words before 135 and when run a second time.
public sealed class GrillIdeasMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration136 => Database.Migrations().Single(m => m.Version.EndsWith("_grill_ideas.sql", StringComparison.Ordinal));

    static async Task Apply(NpgsqlDataSource source, IEnumerable<(string Version, string Sql)> migrations, List<string>? notices = null)
    {
        await using var c = await source.OpenConnectionAsync();
        if (notices is not null) c.Notice += (_, n) => notices.Add(n.Notice.MessageText);
        await using var tx = await c.BeginTransactionAsync();
        await Database.Execute(c, tx, "CREATE TABLE IF NOT EXISTS schema_versions(version text PRIMARY KEY, checksum text NOT NULL, applied_at timestamptz NOT NULL DEFAULT now())", default);
        foreach (var (name, sql) in migrations)
        {
            await Database.Execute(c, tx, sql, default);
            await using var insert = Database.Command(c, tx, "INSERT INTO schema_versions VALUES (@v,@h,now())", ("v", name), ("h", Hashing.Hash(sql)));
            await insert.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
    }

    static async Task At(string before, Func<NpgsqlDataSource, Task> test)
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            await Apply(source, Before(before));
            await test(source);
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }

    static Task<object?> Rows(NpgsqlDataSource source) => MemoryRows.Scalar(source, """
        SELECT md5(coalesce((SELECT string_agg(to_jsonb(a)::text,'|' ORDER BY a.id) FROM work_approvals a),'')
          ||coalesce((SELECT string_agg(to_jsonb(n)::text,'|' ORDER BY n.id) FROM dispatch_log n),'')
          ||coalesce((SELECT string_agg(m.id::text||m.revision||m.content,'|' ORDER BY m.id) FROM memories m),'')
          ||coalesce((SELECT string_agg(w.memory_id::text||w.state,'|' ORDER BY w.memory_id) FROM memory_work w),''))
        """);

    [PostgresFact] public async Task Migration136_ApprovesNoBugFiledBefore_ChangesNoRow_SaysWhatItFound_AndRefusesASecondRun() => await At("136", async source =>
    {
        await new Principals(source).Install(TestSettings.Use(), default);
        await Scoped.Mode(source, "on");
        var house = await Scoped.Principal(source, "ideas-migration-house", "harness");
        var store = new MemoryStore(source);
        await store.Create(house, new("DEMO idea: a rain barrel.", [], "shared", Project: "project-ideas"), MemoryLogins.Mcp, default);
        await store.Create(house, new("DEMO idea: a cold frame.", ["project-idea"], "shared"), MemoryLogins.Mcp, default);
        await store.CreateWork(house, new("DEMO: the gate latch broke after the repaint.", [], "shared", Project: "demo-grill-ideas"), "bug", "backlog", null, null, MemoryLogins.Mcp, default);
        var before = await Rows(source);

        var notices = new List<string>();
        await Apply(source, [Migration136], notices);
        Assert.Equal(["ideas inbox: 2 idea(s), no verdict kept yet; 0 open bug(s) in dispatched projects, left as they are; 0 login(s) marked, whose bug reports approve themselves from now on"],
            notices.Where(n => n.StartsWith("ideas inbox:", StringComparison.Ordinal)).ToArray());
        Assert.Equal(before, await Rows(source));
        Assert.Equal(0L, Convert.ToInt64(await MemoryRows.Scalar(source, "SELECT count(*) FROM grill_verdicts")));
        Assert.True((bool)(await MemoryRows.Scalar(source, "SELECT 'grill_verdicts'::regclass=ANY(checked_tables())"))!);
        Assert.Equal(["board", "standing", "owner", "filed", "goal", "reported"], await Names(source));
        string[] definers = ["grill_verdict_refusal(uuid,uuid,text,text,text,uuid,uuid)", "grill_verdict_keep(uuid,uuid,uuid,text,text,text,text,uuid,uuid,uuid)"];
        foreach (var f in definers.Concat(["work_idea_of(text,text[])", "work_idea(uuid)", "grill_verdicts_of(uuid[])", "idea_grill_refusal(uuid)",
            "work_reported_by(uuid,text,text)", "work_owner_report()", "checked_tables()"]))
            Assert.Equal((f, "search_path=pg_catalog, public, pg_temp", false, definers.Contains(f)), (f,
                (string?)await MemoryRows.Scalar(source, "SELECT array_to_string(proconfig,';') FROM pg_proc WHERE oid=to_regprocedure(@f)", ("f", f)),
                (bool)(await MemoryRows.Scalar(source, "SELECT has_function_privilege('public',to_regprocedure(@f),'EXECUTE')", ("f", f)))!,
                (bool)(await MemoryRows.Scalar(source, "SELECT prosecdef FROM pg_proc WHERE oid=to_regprocedure(@f)", ("f", f)))!));
        // A verdict asked by a login that is neither an AI client's nor the app's is refused in words.
        var system = await Scoped.Principal(source, "ideas-migration-system", "system");
        Assert.Equal("Keeping a grill's verdict is not available to this login", (string?)await MemoryRows.Scalar(source,
            "SELECT grill_verdict_refusal(@p,gen_random_uuid(),'go','go',NULL,NULL,NULL)", ("p", system)));
        Assert.Equal("Migration 136 has run already, or in part: tell the maintainers",
            (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration136]))).MessageText);
        await Scoped.Mode(source, "off");
    });

    static async Task<string[]> Names(NpgsqlDataSource s)
    {
        var def = (string)(await MemoryRows.Scalar(s, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid='work_approvals'::regclass AND conname='work_approvals_source_check'"))!;
        return [.. System.Text.RegularExpressions.Regex.Matches(def, "'([a-z_]+)'").Select(m => m.Groups[1].Value)];
    }

    [PostgresFact] public async Task Migration136_RefusesBefore135() => await At("135", async source =>
        Assert.Equal("Migration 136 follows 135 (the fresh checker): upgrade to it first",
            (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration136]))).MessageText));
}
