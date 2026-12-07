using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Cli;
using Knowledge.Connectors;
using Knowledge.Mcp;
using Npgsql;

namespace Knowledge.Tests;

// Learn at a goal's close (migration 137; docs/dev/goals.md, Learn). Closing a goal whose project has a charter asks "Did
// this move you toward the vision?": yes, partly, no or too soon to tell, with an optional line, kept in the close's own
// transaction. A no or a partly becomes a suggested change of the charter under Needs you, which only the owner's Apply puts
// in; too soon to tell asks again on a later day, twice at most. Only the app's login answers it. A goal whose project has
// no charter, and a ticket in no goal, close as before. Projects shows each goal's done-lines with which are met, and its
// Learn answer; Home does not change. Every test runs with per-person scopes on, and after each change more passes move
// nothing else. Every project, goal and line is made up.
public sealed partial class DispatchTests
{
    const string LearnedLine = "DEMO the beds were in the shade all day.";

    // The goals whose Learn question waits under Needs you on Agent Team (the team feed's learn).
    static Guid[] Asking(JsonObject team) => [.. team["learn"]!.AsArray().Select(l => Guid.Parse((string)l!["work"]!))];

    // Each feed a page read keeps the shape dashboard_data's contract gives its kind, whole.
    static void KeepsTheContract(JsonObject read)
    {
        foreach (var (name, feed) in read["feeds"]!.AsObject())
        {
            var def = (string?)feed!["kind"] switch { "projects" => "projects-payload", "team" => "team-payload", "sessions" => "sessions-payload", "memories" => "memories-payload", var k => throw new InvalidOperationException($"{name}: {k}") };
            Schemas.ValidDef(Schemas.Folder("mcp"), "app_dashboards.output.schema.json", def, feed.DeepClone());
        }
    }

    // A goal of the demo project in Review, its one piece Done: the owner's to close, outside dispatch.
    async Task<Guid> GoalInReview(Stack s, string words = SpringGoal)
    {
        var store = new MemoryStore(fixture.Source);
        var goal = await Work(s, words, type: "feature", state: "backlog");
        var piece = await Work(s, "Dig the beds over.");
        await Depends(s, goal, piece);
        await store.UpdateWork(s.House, piece, null, "done", null, false, "DEMO dug.", await Rev(piece), MemoryLogins.Mcp, default);
        await store.UpdateWork(s.House, goal, null, "review", null, false, null, await Rev(goal), MemoryLogins.Mcp, default);
        return goal;
    }

    // The demo project's charter as Charter writes it, written in the household's shared scope, as a grill writes it once
    // per-person scopes are on.
    async Task<Guid> SharedCharter(Stack s)
    {
        await NoCharter();
        var made = await new MemoryStore(fixture.Source).Create(s.House, new(
            $"DEMO charter of the garden.\n\n## Vision\nThe household grows its own vegetables.\n\n## Hard rules\n{HardRules}\n\n## Tie-breakers\n- Soil over speed.",
            [], "shared", Project: Demo), MemoryLogins.Mcp, default);
        await MemoryRows.Run(fixture.Source, "UPDATE memories SET status='canonical',capsule='project',capsule_slot='charter' WHERE id=@i", ("i", made.Id));
        return made.Id;
    }

    // A ticket of the demo project as Work makes it, in the household's shared scope, as one is filed once per-person scopes
    // are on.
    async Task<Guid> SharedWork(Stack s, string words, string type = "task", string state = "ready") =>
        (await new MemoryStore(fixture.Source).CreateWork(s.House, new(words.StartsWith("Milestone:") ? words + " (DEMO)" : "DEMO: " + words, [], "shared", Project: Demo),
            type, state, null, null, MemoryLogins.Mcp, default)).Write.Id;

    // No charter suggestion waiting for the demo project: one an earlier test left is let go, as Not now lets it go.
    async Task NoSuggestion() => await MemoryRows.Run(fixture.Source, """
        UPDATE charter_suggestions SET state='dismissed',decided_at=clock_timestamp() WHERE state='waiting'
          AND project_id=(SELECT id FROM memory_projects WHERE slug=@p AND subject_id='household')
        """, ("p", Demo));

    // The demo project with no charter: an earlier test's taken out of its slot.
    async Task NoCharter() => await MemoryRows.Run(fixture.Source, """
        UPDATE memories SET capsule=NULL,capsule_slot=NULL WHERE capsule_slot='charter'
          AND project_id=(SELECT id FROM memory_projects WHERE slug=@p AND subject_id='household')
        """, ("p", Demo));

    static JsonNode? GoalOf(JsonObject card) => card["work"]!["goal"];

    static string[] LineStates(JsonObject card) => [.. GoalOf(card)!["lines"]!.AsArray().Select(l => (string)l!["state"]!)];

    // The charter's words with a Learned line put after its Vision, as the suggestion carries them.
    static string WithLearned(string charter, string learned) =>
        charter.Replace("The household grows its own vegetables.\n", "The household grows its own vegetables.\n\n" + learned + "\n", StringComparison.Ordinal);

    // The charter suggestion waiting for the demo project, as Needs you lists it to the owner.
    async Task<JsonNode?> WaitingSuggestion(Stack s) =>
        (await TeamFeed(s))["charters"]!["suggestions"]!.AsArray().SingleOrDefault(w => (string?)w!["project"]!["slug"] == Demo);

    // What Learn must not move: every memory (words, revision, tags, status), the events, every ticket's state, approvals,
    // receipts and dispatch's log.
    async Task<string> LearnRows() => (string)(await MemoryRows.Scalar(fixture.Source, """
        SELECT md5(concat_ws('|',
          (SELECT string_agg(m.id||':'||m.revision||':'||md5(m.content)||':'||array_to_string(m.tags,',')||':'||m.status,',' ORDER BY m.id) FROM memories m),
          (SELECT count(*)::text FROM memory_events), (SELECT string_agg(w.memory_id||':'||w.state,',' ORDER BY w.memory_id) FROM memory_work w),
          (SELECT count(*)::text FROM work_approvals), (SELECT count(*)::text FROM work_receipts), (SELECT count(*)::text FROM dispatch_log)))
        """))!;

    async Task<string> LearnSnapshot() => await LearnRows() + "|" + string.Join("|",
        await Count("SELECT count(*) FROM goal_learnings"), await MemoryRows.Scalar(fixture.Source, "SELECT coalesce(string_agg(state,',' ORDER BY suggested_at),'') FROM charter_suggestions"));

    // A no at Close: the goal is Done and the answer kept in one transaction; the charter is untouched, and a change of it
    // waits under Needs you holding its words with one dated line at the end of its Vision; Apply puts exactly those words
    // in, and its Hard rules read as before. The card shows the goal's done-lines and its answer; a ticket in no goal shows
    // none of it. Refusals (an answer not one of the four, a line too long, an AI client's login, a second answer) move
    // nothing.
    [PostgresFact] public async Task Learn_ANoAtClose_IsASuggestedCharterChange_ApplyPutsItInTheVision_AndNothingElseMoves()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        var charter = await Charter(s);
        var goal = await GoalInReview(s);
        var plain = await Work(s, "Coil the hose.", state: "review");
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        await NoSuggestion();
        await ScopesOn();
        try
        {
            // The card: its project has a charter, so Close asks; nothing waits while it is in Review; its done-lines unchecked.
            var card = await Card(feeds, s, page, goal);
            var learn = GoalOf(card)!["learn"]!;
            Assert.Equal((true, false, null), ((bool)learn["charter"]!, (bool)learn["waits"]!, (string?)learn["answer"]));
            Assert.Equal(["The beds are dug.", "The seeds are sown. (DEMO)"], GoalOf(card)!["lines"]!.AsArray().Select(l => (string)l!["text"]!).ToArray());
            Assert.Equal(["unchecked", "unchecked"], LineStates(card));
            Assert.Null(GoalOf(await Card(feeds, s, page, plain)));
            var (words, revision) = (await WordsOf(charter), await Rev(charter));
            var rest = await States(plain);

            // Refused before anything moves: an answer not one of the four, a line too long, a line with no answer.
            var shut = new { work = goal, revision = await Rev(goal), summary = "DEMO both beds dug and sown." };
            Assert.Equal("learn is yes, partly, no or later (too soon to tell).",
                await CloseRefused(writer, s, page, new { shut.work, shut.revision, shut.summary, learn = "maybe" }));
            Assert.Equal("line is one optional line of at most 280 characters.",
                await CloseRefused(writer, s, page, new { shut.work, shut.revision, shut.summary, learn = "no", line = new string('x', 281) }));
            Assert.StartsWith("learn is the answer to \"Did this move you toward the vision?\"",
                await CloseRefused(writer, s, page, new { shut.work, shut.revision, shut.summary, line = LearnedLine }));
            // An AI client's login: refused whatever it sends, and the goal stays in Review.
            Assert.Equal("A person closes a ticket from the app",
                await TeamRefused(s, "close", new { shut.work, shut.revision, shut.summary, learn = "yes" }, s.House));
            Assert.Equal("review", await State(goal));
            Assert.Equal(0L, await Count("SELECT count(*) FROM goal_learnings WHERE goal=@g", ("g", goal)));

            var answer = await Send(writer, s, page, "close", new { shut.work, shut.revision, shut.summary, learn = "no", line = LearnedLine });
            Assert.Equal(("close", "confirmed"), ((string?)answer["action"]!["verb"], (string?)answer["action"]!["state"]));
            Assert.Equal($"Closed Milestone: the spring beds: Done. Kept: it did not move you toward the vision. A change of the {Demo} charter waits under Needs you on Agent Team: Apply adds your answer to its Vision.",
                (string?)answer["summary"]);
            Assert.Equal("done", await State(goal));
            Assert.Equal(("no", LearnedLine), ((string?)answer["action"]!["learn"]!["answer"], (string?)answer["action"]!["learn"]!["line"]));
            // Kept as the owner's, through the app.
            Assert.Equal("no|t", await MemoryRows.Scalar(fixture.Source,
                "SELECT l.answer||'|'||principal_has_role(l.principal_id,ARRAY['app'])::text::char FROM goal_learnings l WHERE l.goal=@g", ("g", goal)));

            // The charter as it was; the change waits under Needs you, its words the charter's with the Learned line in its Vision.
            Assert.Equal((words, revision), (await WordsOf(charter), await Rev(charter)));
            var learned = $"Learned on {await Today()}, closing the goal “the spring beds”: it did not move this project toward its vision. {LearnedLine}";
            var waiting = (await WaitingSuggestion(s))!;
            Assert.Equal((words, WithLearned(words, learned), true, "words"), ((string?)waiting["before"], (string?)waiting["words"], (bool)waiting["current"]!, (string?)waiting["kind"]));
            // The card: Done, nothing waits, its answer and the change waiting.
            card = await Card(feeds, s, page, goal);
            learn = GoalOf(card)!["learn"]!;
            Assert.Equal((false, "no", LearnedLine, "waiting"), ((bool)learn["waits"]!, (string?)learn["answer"], (string?)learn["line"], (string?)learn["suggestion"]!["state"]));
            Assert.Equal(["unchecked", "unchecked"], LineStates(card));
            // What the page receives keeps the contract's shape (dashboard_data's answer), every feed of it whole: the portfolio
            // with the project's charter and the suggestion waiting, each card, the goal's lines and Learn included.
            var read = await feeds.Read(s.App, StarterWorkspace.Draft("projects").Feeds, false, default, page.Id);
            Assert.NotNull(read["feeds"]!["portfolio"]!["projects"]!.AsArray().Single(p => (string?)p!["slug"] == Demo)!["charter"]!["suggestion"]);
            KeepsTheContract(read);

            // A second answer is refused, through the page and from the database.
            Assert.Equal("You answered it already: no.", await CloseRefused(writer, s, page, new { work = goal, learn = "yes" }));
            Assert.Equal(rest, await States(plain));
            var before = await LearnSnapshot();
            await Pass(s);
            await TwoMorePasses(s, LearnSnapshot);
            Assert.Equal(before, await LearnSnapshot());

            // Apply, the owner's one tap under Needs you: the charter holds the suggested words exactly, its Hard rules as before.
            var applied = await TeamWrite(s, "answer", new { suggestion = Guid.Parse((string)waiting["id"]!), choice = "apply" });
            Assert.Equal("confirmed", (string?)applied["state"]);
            Assert.Equal((WithLearned(words, learned), revision + 1), (await WordsOf(charter), await Rev(charter)));
            Assert.Equal(HardRules, (string?)await MemoryRows.Scalar(fixture.Source,
                "SELECT charter_hard_rules((SELECT id FROM memory_projects WHERE slug=@p AND subject_id='household'))", ("p", Demo)));
            Assert.Null(await WaitingSuggestion(s));
            Assert.Equal("applied", (string?)GoalOf(await Card(feeds, s, page, goal))!["learn"]!["suggestion"]!["state"]);
            await TwoMorePasses(s, LearnSnapshot);
        }
        finally { await Scoped.Mode(fixture.Source, "off"); }
    }

    // Too soon to tell asks again on a later day, twice at most: each time its day comes the question waits on Projects, and
    // the third "too soon" stops it. Answered alone, on a Done goal closed without it (as Agent Team's Close closes one). A
    // partly then replaces the charter suggestion an AI client left waiting. The refusals: a goal not Done, a ticket that is
    // not a goal, an AI client's login, a goal whose project has no charter (its close refused whole, then closed as before).
    [PostgresFact] public async Task Learn_TooSoonAsksAgainTwiceThenStops_PartlyReplacesAWaitingSuggestion_AndTheRefusals()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        await NoCharter();
        var goal = await GoalInReview(s);
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        await NoSuggestion();
        await ScopesOn();
        try
        {
            // No charter: Close does not ask, a Learn answer sent anyway refuses the whole close, and the plain close is as before.
            Assert.Null(GoalOf(await Card(feeds, s, page, goal))!["learn"]);
            Assert.Equal("This project has no charter, so there is no vision to ask about. Grill the project to give it one.",
                await CloseRefused(writer, s, page, new { work = goal, revision = await Rev(goal), summary = "DEMO dug.", learn = "yes" }));
            Assert.Equal("review", await State(goal));
            var charter = await SharedCharter(s);
            var words = await WordsOf(charter);
            // Asked alone before it is Done, and of a ticket that is no goal.
            Assert.Equal("The question is asked when you close the goal.", await CloseRefused(writer, s, page, new { work = goal, learn = "yes" }));
            var hose = await SharedWork(s, "Coil the hose.");
            Assert.Equal("Only a goal (a milestone with two to five done-lines) asks whether it moved you toward the vision.",
                await CloseRefused(writer, s, page, new { work = hose, learn = "yes" }));

            // Nothing waits on Agent Team while the goal is in Review.
            Assert.DoesNotContain(goal, Asking(await TeamFeed(s)));
            // Closed without it, as an earlier page closed one: the question waits on Projects and under Needs you on Agent
            // Team (the team feed's learn), with the goal's title and project.
            await TeamWrite(s, "close", new { work = goal, revision = await Rev(goal), summary = "DEMO dug." });
            Assert.Equal("done", await State(goal));
            var learn = GoalOf(await Card(feeds, s, page, goal))!["learn"]!;
            Assert.Equal((true, true, null), ((bool)learn["charter"]!, (bool)learn["waits"]!, (string?)learn["answer"]));
            var team = await TeamFeed(s);
            Schemas.ValidDef(Schemas.Folder("mcp"), "app_dashboards.output.schema.json", "team-payload", team.DeepClone());
            var asked = team["learn"]!.AsArray().Single(l => (string?)l!["work"] == goal.ToString("D"))!;
            Assert.Equal(("Milestone: the spring beds", Demo, true), ((string?)asked["title"], (string?)asked["project"], (bool)asked["learn"]!["waits"]!));
            // An AI client's login may not answer it, through a page or the database.
            Assert.Equal("Only the owner answers whether a goal moved them toward the vision, on the app: an AI client may not answer it for them",
                await TeamRefused(s, "close", new { work = goal, learn = "yes" }, s.House));
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => MemoryRows.Run(fixture.Source,
                "SELECT goal_learn(@p,@g,'yes',NULL,'mcp')", ("p", s.House), ("g", goal)))).SqlState);
            Assert.Equal(0L, await Count("SELECT count(*) FROM goal_learnings WHERE goal=@g", ("g", goal)));
            var suggestions = await Count("SELECT count(*) FROM charter_suggestions");

            // Too soon to tell: kept, it asks again on a day 90 days on at the decision ledger's hour; the question no longer waits.
            async Task<JsonObject> Later()
            {
                var said = await Send(writer, s, page, "close", new { work = goal, learn = "later" });
                Assert.Equal(("close", "confirmed"), ((string?)said["action"]!["verb"], (string?)said["action"]!["state"]));
                return said;
            }
            Task Due() => MemoryRows.Run(fixture.Source,
                "UPDATE goal_learnings SET ask_at=now()-interval '1 hour' WHERE id=(SELECT id FROM goal_learnings WHERE goal=@g ORDER BY answered_at DESC,id DESC LIMIT 1)", ("g", goal));
            var first = await Later();
            Assert.StartsWith("Kept: too soon to tell. It asks again on ", (string?)first["summary"]);
            Assert.InRange((DateTimeOffset.Parse((string)first["action"]!["learn"]!["askAt"]!, System.Globalization.CultureInfo.InvariantCulture) - DateTimeOffset.UtcNow).TotalDays, 88, 91);
            learn = GoalOf(await Card(feeds, s, page, goal))!["learn"]!;
            Assert.Equal((false, "later", 1), ((bool)learn["waits"]!, (string?)learn["answer"], (int)learn["asks"]!));
            Assert.DoesNotContain(goal, Asking(await TeamFeed(s)));
            // Its day comes: it waits again, on Projects and under Needs you; a second too soon, sent from Agent Team's own page,
            // asks once more; the third stops it, and another is unchanged.
            await Due();
            Assert.True((bool)GoalOf(await Card(feeds, s, page, goal))!["learn"]!["waits"]!);
            Assert.Contains(goal, Asking(await TeamFeed(s)));
            var agents = await Starter(s, "agents");
            var second = await Send(writer, s, agents, "close", new { work = goal, learn = "later" });
            Assert.Equal(("confirmed", 2), ((string?)second["action"]!["state"], (int)second["action"]!["learn"]!["asks"]!));
            Assert.DoesNotContain(goal, Asking(await TeamFeed(s)));
            await Due();
            Assert.Contains(goal, Asking(await TeamFeed(s)));
            Assert.Equal("Kept: too soon to tell, and it won't ask again.", (string?)(await Later())["summary"]);
            learn = GoalOf(await Card(feeds, s, page, goal))!["learn"]!;
            Assert.Equal((false, "later", null), ((bool)learn["waits"]!, (string?)learn["answer"], (string?)learn["askAt"]));
            Assert.DoesNotContain(goal, Asking(await TeamFeed(s)));
            Assert.Equal("unchanged", (string?)(await Send(writer, s, page, "close", new { work = goal, learn = "later" }))["action"]!["state"]);
            Assert.Equal(3L, await Count("SELECT count(*) FROM goal_learnings WHERE goal=@g", ("g", goal)));
            Assert.Equal(suggestions, await Count("SELECT count(*) FROM charter_suggestions"));
            Assert.Equal(words, await WordsOf(charter));

            // An AI client suggests new words for the charter; then the owner says partly: theirs replaces it.
            await using (var chat = await ToolsAs(s.House))
                Assert.True((bool)(await chat.Ok("update", new { id = charter, content = words + "\n\nDEMO a chat's addition.", expected_revision = await Rev(charter) }))["suggested"]!);
            var partly = await Send(writer, s, page, "close", new { work = goal, learn = "partly", line = LearnedLine });
            Assert.EndsWith("Apply adds your answer to its Vision. It replaced the suggestion that was waiting.", (string?)partly["summary"]);
            Assert.Equal((suggestions + 2, "replaced,waiting"), (await Count("SELECT count(*) FROM charter_suggestions"), await MemoryRows.Scalar(fixture.Source,
                "SELECT string_agg(state,',' ORDER BY suggested_at) FROM (SELECT state,suggested_at FROM charter_suggestions ORDER BY suggested_at DESC LIMIT 2) x")));
            Assert.Equal(WithLearned(words, $"Learned on {await Today()}, closing the goal “the spring beds”: it moved this project only partly toward its vision. {LearnedLine}"),
                (string?)(await WaitingSuggestion(s))!["words"]);
            Assert.Equal(words, await WordsOf(charter));
            Assert.Equal("You answered it already: partly.", await CloseRefused(writer, s, page, new { work = goal, learn = "no" }));
            await TwoMorePasses(s, LearnSnapshot);
        }
        finally { await Scoped.Mode(fixture.Source, "off"); }
    }

    // Home does not change: the Learn question, each answer kept and the charter change it suggests add no memory, no event,
    // nothing due, no decision, no loop and nothing to review; the brief the Home card shows reads the same before and after.
    // Only Apply changes a memory, the charter itself.
    [PostgresFact] public async Task Learn_LeavesHomeAsItWas_OnlyApplyChangesTheCharter()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        var charter = await Charter(s);
        var goal = await GoalInReview(s);
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        await NoSuggestion();
        await ScopesOn();
        try
        {
            await TeamWrite(s, "close", new { work = goal, revision = await Rev(goal), summary = "DEMO dug." });
            async Task<string> Home()
            {
                var brief = await new MemoryStore(fixture.Source).Brief(s.App, null, null, new InsightStore(fixture.Source), new MemoryCall("app"), default);
                return JsonSerializer.Serialize(brief with { Changes = brief.Changes with { Since = default } });
            }
            var home = await Home();
            var rows = await LearnRows();
            var memories = await Count("SELECT count(*) FROM memories");
            Assert.True((bool)GoalOf(await Card(feeds, s, page, goal))!["learn"]!["waits"]!);
            await Send(writer, s, page, "close", new { work = goal, learn = "later" });
            Assert.Equal((home, rows), (await Home(), await LearnRows()));
            await MemoryRows.Run(fixture.Source, "UPDATE goal_learnings SET ask_at=now()-interval '1 hour' WHERE goal=@g", ("g", goal));
            Assert.Equal((home, rows), (await Home(), await LearnRows()));
            await Send(writer, s, page, "close", new { work = goal, learn = "no", line = LearnedLine });
            Assert.Equal((home, rows), (await Home(), await LearnRows()));
            await Pass(s);
            Assert.Equal((home, rows), (await Home(), await LearnRows()));

            // Apply: the charter alone changes; no memory is added.
            async Task<object?> Others() => await MemoryRows.Scalar(fixture.Source,
                "SELECT md5(string_agg(m.id||':'||m.revision||':'||md5(m.content),',' ORDER BY m.id)) FROM memories m WHERE m.id<>@c", ("c", charter));
            var (revision, others) = (await Rev(charter), await Others());
            await TeamWrite(s, "answer", new { suggestion = Guid.Parse((string)(await WaitingSuggestion(s))!["id"]!), choice = "apply" });
            Assert.Equal((memories, revision + 1, others), (await Count("SELECT count(*) FROM memories"), await Rev(charter), await Others()));
            await TwoMorePasses(s, LearnSnapshot);
        }
        finally { await Scoped.Mode(fixture.Source, "off"); }
    }

    // Where a Learned line goes in a charter's words: after the last line of its Vision, whatever shape its headings take,
    // so never inside Hard rules or Ask me when; before the first section when there is no Vision; at the end when there is
    // no section. A pure function of the words. And a goal's name in it.
    [PostgresFact] public async Task Learn_LineGoesAtTheEndOfTheVision_NeverInHardRulesOrAskMeWhen()
    {
        const string L = "Learned: DEMO.";
        (string Words, string Expected)[] cases =
        [
            ("## Vision\nGrow food.\n\n## Hard rules\n- One.", "## Vision\nGrow food.\n\nLearned: DEMO.\n\n## Hard rules\n- One."),
            ("Intro.\n\n**Vision:** grow food\nand share it\n**Hard rules:** never at noon", "Intro.\n\n**Vision:** grow food\nand share it\n\nLearned: DEMO.\n**Hard rules:** never at noon"),
            ("Vision: grow food\n\n\nAsk me when: money", "Vision: grow food\n\nLearned: DEMO.\n\n\nAsk me when: money"),
            ("## Vision\nGrow food.\n\n### Notes\nsoil", "## Vision\nGrow food.\n\nLearned: DEMO.\n\n### Notes\nsoil"),
            ("Intro.\n\n## Hard rules\n- One.", "Intro.\n\nLearned: DEMO.\n\n## Hard rules\n- One."),
            ("## Hard rules\n- One.", "Learned: DEMO.\n\n## Hard rules\n- One."),
            ("No sections at all.\n\n", "No sections at all.\n\nLearned: DEMO."),
            ("## Vision\nGrow food.", "## Vision\nGrow food.\n\nLearned: DEMO."),
        ];
        foreach (var (words, expected) in cases)
        {
            var got = (string)(await MemoryRows.Scalar(fixture.Source, "SELECT charter_with_learned(@w,@l)", ("w", words), ("l", L)))!;
            Assert.Equal(expected, got);
            Assert.Equal((string?)await MemoryRows.Scalar(fixture.Source, "SELECT charter_hard_rules_of(@w)", ("w", words)),
                (string?)await MemoryRows.Scalar(fixture.Source, "SELECT charter_hard_rules_of(@w)", ("w", got)));
            Assert.Equal(Dispatcher.CharterSection(words, "ask me when"), Dispatcher.CharterSection(got, "ask me when"));
        }
        Assert.Equal(["the spring beds", "Plant the beds", new string('a', 119) + "…"], new[]
        {
            (string)(await MemoryRows.Scalar(fixture.Source, "SELECT goal_learn_title(@w)", ("w", "## Milestone: the spring beds\n\nDone-lines:\n- One.\n- Two.")))!,
            (string)(await MemoryRows.Scalar(fixture.Source, "SELECT goal_learn_title(@w)", ("w", "\n  Plant the beds  \nmore")))!,
            (string)(await MemoryRows.Scalar(fixture.Source, "SELECT goal_learn_title(@w)", ("w", new string('a', 130))))!,
        });
    }

    // The whole flow on a test install, as the owner would run it: an idea in the ideas inbox, Grill it, and the grill's go
    // (the project's charter and its first goal written first); Good to go on the goal; the checker's first look; the pieces,
    // one the lead wrote; the second look; the lead's close and check; the owner's Close on Agent Team with the Learn
    // answer; the charter change under Needs you; Apply. Beside it, a single ticket in no goal is approved, worked and Done
    // as today, with no look and no Learn. Two more passes after each change move nothing else.
    [PostgresFact] public async Task Learn_TheWholeFlow_IdeaToGoalToLearnToApply_AndATicketInNoGoalAsToday()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, true);
        await IdeasFolder(s, c.Id);
        var idea = await Idea(s, "a vegetable garden.");
        await NoSuggestion();
        await ScopesOn();
        try
        {
            var page = await Starter(s, "projects");
            var (feeds, writer) = await GrillingPages(s);
            // Grill it on the idea: a session in the ideas folder.
            var grilled = await Send(writer, s, page, "grill", new { idea, request = Guid.NewGuid() });
            Assert.Equal("confirmed", (string?)grilled["action"]!["state"]);
            var grillThread = (string)grilled["action"]!["thread"]!;
            // The grill writes the project's charter and its first goal with one piece, then keeps its verdict: go.
            var charter = await SharedCharter(s);
            var goal = await SharedWork(s, SpringGoal, type: "feature", state: "backlog");
            var dig = await SharedWork(s, "Dig the beds over.", state: "backlog");
            await Depends(s, goal, dig);
            var plain = await SharedWork(s, "Coil the hose.", state: "backlog");
            await using (var chat = await ToolsAs(s.House))
                Assert.Equal("go", (string?)(await chat.Ok(MemoryTools.GrillVerdictTool, new { idea, verdict = "go", reason = "DEMO we want our own vegetables.", project = Demo, goal }))["decided"]);
            Finish(t3, grillThread);
            await s.Runtime.ObserveAll(default);
            Assert.Equal(("go", Demo), ((string?)(await IdeaCard(feeds, s, page, idea))["verdicts"]![0]!["decided"], (string?)(await IdeaCard(feeds, s, page, idea))["verdicts"]![0]!["project"]));

            // Good to go on the goal, and on the single ticket in no goal.
            await Receipt(s, board, $"dispatch/1 {Demo} +{goal} +{plain}");
            var goalGrant = await GrantOf(goal);
            Assert.Equal(("waiting", 0L), (await LookState(goal, 1), await Count("SELECT count(*) FROM work_goal_looks WHERE goal=@p", ("p", plain))));
            await Appoint(s, Demo);
            await s.Dispatch.Tick(default);
            var lead = (await LeadOf(goal))!.Value;
            var leadThread = (await LeadThread(goal))!;
            // The lead writes the second piece, for done-line 2; the checker's first look finds nothing.
            var sown = (Guid)(await s.Dispatch.Decide(Guid.NewGuid(), leadThread,
                PieceChoice(lead, goal, "task", "DEMO: Sow the seeds in the dug beds; the packet says April.", 2), default, Filing(s)))["filed"]!;
            await Pass(s);
            Assert.Equal("clear", (string)(await RunLook(s, t3, lead, leadThread, goal, 1))["outcome"]!);
            var checker = (string)(await MemoryRows.Scalar(fixture.Source, "SELECT thread FROM work_goal_looks WHERE goal=@g AND look=1 AND state='done'", ("g", goal)))!;
            // Agent Team's feed reads with the checker's look recorded (its result counts what went to the lead under "lead"),
            // and its timeline names the checker's own session for that decision.
            Assert.Contains((await TeamFeed(s))["timeline"]!.AsArray(), i => (string?)i!["thread"] == checker);
            // The pieces are worked, and the ticket in no goal as today.
            await WorkPiece(s, t3, leadThread, dig, "spring-dig");
            await WorkPiece(s, t3, leadThread, sown, "spring-sow");
            await WorkPiece(s, t3, leadThread, plain, "hose");
            await Pass(s);
            await Pass(s);
            // The second look passes; the lead closes the goal and checks it: it stops at Review for the owner.
            Assert.Equal("passed", (string)(await RunLook(s, t3, lead, leadThread, goal, 2))["outcome"]!);
            var goalTarget = await WorkerTarget(s, goal);
            await Claim(s, goal, goalGrant, worker: "spring-lead", target: goalTarget.Name, branch: "t3/spring-close");
            await WorkReports.Close(fixture.Source, s.House, goal, "DEMO both done-lines met.", "t3/spring-close");
            await Claim(s, goal, goalGrant, worker: "spring-lead", target: goalTarget.Name, branch: "t3/spring-close");
            await WorkReports.Verify(fixture.Source, s.House, goal, "The beds are dug.", "DEMO both beds dug and sown.");
            Assert.Equal("review", await State(goal));

            // Projects: both done-lines met by the second look; Close offered, and it asks the Learn question.
            var card = await Card(feeds, s, page, goal);
            Assert.Equal(["met", "met"], LineStates(card));
            Assert.Equal((true, false), ((bool)GoalOf(card)!["learn"]!["charter"]!, (bool)GoalOf(card)!["learn"]!["waits"]!));
            Assert.Equal(2, GoalOf(card)!["report"]!.AsArray().Count);
            var close = CloseOf(card)!;
            Assert.True((bool)close["ok"]!, (string?)close["reason"]);
            var words = await WordsOf(charter);
            await Pass(s);
            await TwoMorePasses(s, LearnSnapshot);

            // The owner's Close, under Yours to close on Agent Team (where the goal reaches them): its card there carries the
            // same Learn state, so the page asks; Close with No and a line: Done, the answer kept, the charter change under
            // Needs you. The Agent Team page's feeds keep the contract.
            var agents = await Starter(s, "agents");
            var team = await feeds.Read(s.App, StarterWorkspace.Draft("agents").Feeds, false, default, agents.Id);
            KeepsTheContract(team);
            var yours = team["feeds"]!["work"]!["memories"]!.AsArray().Single(m => (string?)m!["id"] == goal.ToString("D"))!;
            Assert.Equal((true, true), ((bool)yours["work"]!["close"]!["ok"]!, (bool)yours["work"]!["goal"]!["learn"]!["charter"]!));
            var closed = await Send(writer, s, agents, "close", new { work = goal, revision = (int)close["revision"]!, summary = "DEMO both beds dug and sown.", learn = "no", line = LearnedLine });
            Assert.Contains("A change of the " + Demo + " charter waits under Needs you on Agent Team", (string?)closed["summary"]);
            Assert.Equal("done", await State(goal));
            Assert.Equal(words, await WordsOf(charter));
            var waiting = (await WaitingSuggestion(s))!;
            var learned = $"Learned on {await Today()}, closing the goal “the spring beds”: it did not move this project toward its vision. {LearnedLine}";
            Assert.Equal(WithLearned(words, learned), (string?)waiting["words"]);
            await Pass(s);
            await TwoMorePasses(s, LearnSnapshot);
            // Apply: the charter holds it; its Hard rules and the checker's reading of them as before.
            await TeamWrite(s, "answer", new { suggestion = Guid.Parse((string)waiting["id"]!), choice = "apply" });
            Assert.Equal(WithLearned(words, learned), await WordsOf(charter));
            Assert.Equal(HardRules, Dispatcher.CharterSection(await WordsOf(charter), "hard rules"));
            Assert.Equal("applied", (string?)GoalOf(await Card(feeds, s, page, goal))!["learn"]!["suggestion"]!["state"]);

            // The ticket in no goal: Done as today, no look, no goal on its card, no Learn.
            Assert.Equal("done", await State(plain));
            Assert.Null(GoalOf(await Card(feeds, s, page, plain)));
            Assert.Equal(0L, await Count("SELECT count(*) FROM work_goal_looks WHERE goal=@p", ("p", plain)));
            Assert.Equal(0L, await Count("SELECT count(*) FROM goal_learnings WHERE goal=@p", ("p", plain)));
            Assert.Equal(1L, await Count("SELECT count(*) FROM goal_learnings WHERE goal=@g", ("g", goal)));
            await Pass(s);
            await TwoMorePasses(s, LearnSnapshot);
        }
        finally
        {
            // The throwaway run's verdict goes, so a later test counts only its own.
            await MemoryRows.Run(fixture.Source, "DELETE FROM grill_verdicts WHERE idea=@i", ("i", idea));
            await IdeasPutAway();
            await Scoped.Mode(fixture.Source, "off");
        }
    }
}

// Migration 137 rehearsed on a database as 136 leaves it: it changes no row (a goal closed before it asks its question under
// Needs you from then on, and no suggestion is made), says what it found, keeps every new function on the schema's search
// path and out of PUBLIC's reach (only goal_learn is a definer, and it checks its caller), and refuses in its own words
// before 136 and when run a second time.
public sealed class GoalLearnMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration137 => Database.Migrations().Single(m => m.Version.EndsWith("_goal_learn.sql", StringComparison.Ordinal));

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
        SELECT md5(coalesce((SELECT string_agg(m.id::text||m.revision||m.content||coalesce(m.capsule_slot,''),'|' ORDER BY m.id) FROM memories m),'')
          ||coalesce((SELECT string_agg(w.memory_id::text||w.state,'|' ORDER BY w.memory_id) FROM memory_work w),'')
          ||coalesce((SELECT string_agg(to_jsonb(s)::text,'|' ORDER BY s.id) FROM charter_suggestions s),'')
          ||coalesce((SELECT string_agg(to_jsonb(a)::text,'|' ORDER BY a.id) FROM work_approvals a),''))
        """);

    [PostgresFact] public async Task Migration137_ChangesNoRow_SaysWhatItFound_AndRefusesASecondRun() => await At("137", async source =>
    {
        await new Principals(source).Install(TestSettings.Use(), default);
        await Scoped.Mode(source, "on");
        var house = await Scoped.Principal(source, "learn-migration-house", "harness");
        var store = new MemoryStore(source);
        var charter = await store.Create(house, new("DEMO charter.\n\n## Vision\nGrow food.", [], "shared", Project: "demo-goal-learn"), MemoryLogins.Mcp, default);
        await MemoryRows.Run(source, "UPDATE memories SET status='canonical',capsule='project',capsule_slot='charter' WHERE id=@i", ("i", charter.Id));
        async Task<Guid> Goal(string words, string project) =>
            (await store.CreateWork(house, new(words, [], "shared", Project: project), "feature", "backlog", null, null, MemoryLogins.Mcp, default)).Write.Id;
        var done = await Goal("Milestone: DEMO the spring beds\n\nDone-lines:\n- The beds are dug.\n- The seeds are sown.", "demo-goal-learn");
        await store.UpdateWork(house, done, null, "done", null, false, "DEMO dug and sown.", await WorkReports.Revision(source, done), MemoryLogins.Mcp, default);
        await Goal("Milestone: DEMO the autumn beds\n\nDone-lines:\n- The leaves are raked.\n- The bulbs are in.", "demo-goal-learn");
        var elsewhere = await Goal("Milestone: DEMO the shed\n\nDone-lines:\n- It stands.\n- It is dry.", "demo-goal-learn-other");
        await store.UpdateWork(house, elsewhere, null, "done", null, false, "DEMO up.", await WorkReports.Revision(source, elsewhere), MemoryLogins.Mcp, default);
        var before = await Rows(source);

        var notices = new List<string>();
        await Apply(source, [Migration137], notices);
        Assert.Equal(["learn: 3 goal(s), 1 of them Done in a project with a charter, whose question waits under Needs you from now on; 0 charter suggestion(s) waiting, left as they are"],
            notices.Where(n => n.StartsWith("learn:", StringComparison.Ordinal)).ToArray());
        Assert.Equal(before, await Rows(source));
        Assert.Equal(0L, Convert.ToInt64(await MemoryRows.Scalar(source, "SELECT count(*) FROM goal_learnings")));
        Assert.True((bool)(await MemoryRows.Scalar(source, "SELECT 'goal_learnings'::regclass=ANY(checked_tables())"))!);
        // The goal closed before it: its question waits; the one in a project with no charter asks nothing.
        Assert.Equal("true|true|null", (string)(await MemoryRows.Scalar(source,
            "SELECT (goal_learn_state(@d)->>'charter')||'|'||(goal_learn_state(@d)->>'waits')||'|'||coalesce(goal_learn_state(@e)::text,'null')", ("d", done), ("e", elsewhere)))!);
        string[] definers = ["goal_learn(uuid,uuid,text,text,text)"];
        foreach (var f in definers.Concat(["charter_with_learned(text,text)", "goal_learn_title(text)", "goal_learn_charter(uuid)", "goal_learn_refusal(uuid)",
            "goal_learn_state(uuid)", "checked_tables()"]))
            Assert.Equal((f, "search_path=pg_catalog, public, pg_temp", false, definers.Contains(f)), (f,
                (string?)await MemoryRows.Scalar(source, "SELECT array_to_string(proconfig,';') FROM pg_proc WHERE oid=to_regprocedure(@f)", ("f", f)),
                (bool)(await MemoryRows.Scalar(source, "SELECT has_function_privilege('public',to_regprocedure(@f),'EXECUTE')", ("f", f)))!,
                (bool)(await MemoryRows.Scalar(source, "SELECT prosecdef FROM pg_proc WHERE oid=to_regprocedure(@f)", ("f", f)))!));
        // An AI client's login is refused by the database.
        Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => MemoryRows.Run(source,
            "SELECT goal_learn(@p,@g,'yes',NULL,'mcp')", ("p", house), ("g", done)))).SqlState);
        Assert.Equal("Migration 137 has run already, or in part: tell the maintainers",
            (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration137]))).MessageText);
        await Scoped.Mode(source, "off");
    });

    [PostgresFact] public async Task Migration137_RefusesBefore136() => await At("136", async source =>
        Assert.Equal("Migration 137 follows 136 (from the ideas inbox): upgrade to it first",
            (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration137]))).MessageText));
}
