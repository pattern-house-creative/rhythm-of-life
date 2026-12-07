using System.Text.Json.Nodes;
using Knowledge;
using Knowledge.Connectors;
using Npgsql;

namespace Knowledge.Tests;

// Good to go on a goal (migration 134, docs/dev/dispatch.md, Goals). A goal is a milestone with two to five done-lines; one
// Good to go on it covers its pieces, the listed ones and those its lead writes naming the done-line each serves, each with
// an approval of its own (source goal) that names the goal; an ask-me piece (owner-decision) waits for the owner while the
// rest goes on; a goal filing that names no done-line is not started and waits under Filed by agents, held to today's
// limit; stopping the goal withdraws its pieces not started; the charter's Hard rules ride word for word in the lead's
// brief and wakes and in a worker's claim and grant; a ticket in no goal is approved and worked as before. Every test runs
// with per-person scopes on. Every project, thread and ticket is made up.
public sealed partial class DispatchTests
{
    const string HardRules = "- Never water the beds at noon, because the leaves scorch.\n  The morning is fine.\n- Keep the compost lid shut, because of the foxes.";
    const string SpringGoal = "Milestone: the spring beds\n\nThe beds get ready for the season.\n\nDone-lines:\n- The beds are dug.\n- The seeds are sown.";

    // The demo project's charter, canonical in its capsule's charter slot (any other taken out of it first), with its
    // Hard rules between its Vision and its Tie-breakers, and its Ask me when lines last when given.
    async Task<Guid> Charter(Stack s, string? askMe = null)
    {
        await MemoryRows.Run(fixture.Source, """
            UPDATE memories SET capsule=NULL,capsule_slot=NULL WHERE capsule_slot='charter'
              AND project_id=(SELECT id FROM memory_projects WHERE slug=@p AND subject_id='household')
            """, ("p", Demo));
        var made = await new MemoryStore(fixture.Source).Create(s.House, new(
            $"DEMO charter of the garden.\n\n## Vision\nThe household grows its own vegetables.\n\n## Hard rules\n{HardRules}\n\n## Tie-breakers\n- Soil over speed."
              + (askMe is null ? "" : $"\n\n## Ask me when\n{askMe}"),
            Project: Demo), MemoryLogins.Mcp, default);
        await MemoryRows.Run(fixture.Source, "UPDATE memories SET status='canonical',capsule='project',capsule_slot='charter' WHERE id=@i", ("i", made.Id));
        return made.Id;
    }

    async Task Depends(Stack s, Guid goal, Guid piece) =>
        await new MemoryStore(fixture.Source).Link(s.House, goal, piece, "depends_on", null, MemoryLogins.Mcp, default, work: true);

    static JsonObject PieceChoice(Guid lead, Guid goal, string type, string content, int? line, params string[] tags)
    {
        var choice = FileChoice(type, content, lead);
        choice["goal"] = goal.ToString("D");
        if (line is { } l) choice["done_line"] = l;
        if (tags.Length > 0) choice["tags"] = new JsonArray([.. tags.Select(t => (JsonNode)t)]);
        return choice;
    }

    async Task<Guid> GrantOf(Guid ticket) => (Guid)(await MemoryRows.Scalar(fixture.Source,
        "SELECT grant_id FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL", ("t", ticket)))!;

    async Task<string?> SourceOf(Guid ticket) => (string?)await MemoryRows.Scalar(fixture.Source,
        "SELECT source||coalesce(':'||goal::text,'') FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL", ("t", ticket));

    async Task<Guid?> GoalLeadOf(Guid goal) => await LeadOf(goal);

    // A ticket's words, for a lead's check that quotes them.
    async Task<string> WordsOf(Guid ticket) => (string)(await MemoryRows.Scalar(fixture.Source, "SELECT content FROM memories WHERE id=@t", ("t", ticket)))!;

    async Task ScopesOn()
    {
        await Scoped.Members(fixture.Source, "alex", "sam");
        await Scoped.Mode(fixture.Source, "on");
    }

    // A worker the lead delegated, on the target named for its piece, claims it, sends its closing report, and the lead
    // verifies it: Done, where the project ships on its own.
    async Task WorkPiece(Stack s, FakeT3 t3, string leadThread, Guid piece, string name)
    {
        var target = await WorkerTarget(s, piece);
        var branch = $"t3/{name}";
        Delegate(t3, leadThread, branch, target.Instance, target.Model);
        await s.Runtime.ObserveAll(default);
        var grant = await GrantOf(piece);
        var claim = await Claim(s, piece, grant, worker: name, target: target.Name, branch: branch);
        Assert.Equal("active", await State(piece));
        await WorkReports.Report(fixture.Source, s.House, piece, claim.Claimed!.Id, await Rev(piece), "closing", new JsonObject { ["outcome"] = $"DEMO {name} done." });
        Assert.Equal("review", await State(piece));
        var verifying = await Claim(s, piece, grant, worker: "spring-lead", target: target.Name, branch: branch);
        var verified = await WorkReports.Report(fixture.Source, s.House, piece, verifying.Claimed!.Id, await Rev(piece), "receipt", new JsonObject
        {
            ["outcome"] = $"DEMO checked {name}.",
            ["verified"] = new JsonObject { ["criterion"] = await WordsOf(piece), ["evidence"] = $"DEMO checked {name}." },
        });
        Assert.Equal("done", (string?)verified["tickets"]![0]!["state"]);
    }

    // One goal from Good to go to Review: its listed piece is approved with it and its lead writes the other, each with an
    // approval of its own naming the goal and none approved by hand; both go to the goal's lead; the charter's Hard rules
    // are in the lead's brief, in its wake and in what a worker is given (claim_work and verify_grant), word for word;
    // once both pieces are Done the lead is told the goal can close, claims it and sends its closing report, and the goal
    // stops at Review for the owner. Two more passes move nothing else.
    [PostgresFact] public async Task Goal_RunsFromGoodToGoToReview_OnPiecesItsLeadWrote_HardRulesWordForWord()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, true);
        await Charter(s);
        var goal = await Work(s, SpringGoal, type: "feature", state: "backlog");
        var dig = await Work(s, "Dig the beds over.", state: "backlog");
        await Depends(s, goal, dig);
        var plain = await Work(s, "Coil the hose.", state: "backlog");
        await ScopesOn();
        try
        {
            Assert.Equal(HardRules, (string?)await MemoryRows.Scalar(fixture.Source,
                "SELECT charter_hard_rules((SELECT id FROM memory_projects WHERE slug=@p AND subject_id='household'))", ("p", Demo)));
            var goalGrant = await Receipt(s, board, $"dispatch/1 {Demo} +{goal}");
            Assert.Equal("board", await SourceOf(goal));
            Assert.Equal("ready", await State(goal));
            // The listed piece: approved with it, on a record of its own naming the goal, moved to Ready.
            Assert.Equal($"goal:{goal}", await SourceOf(dig));
            Assert.Equal("ready", await State(dig));
            Assert.NotEqual(goalGrant, await GrantOf(dig));

            await Appoint(s, Demo);
            await s.Dispatch.Tick(default);
            var lead = (await GoalLeadOf(goal))!.Value;
            Assert.Equal(lead, await LeadOf(dig));
            var leadThread = (await LeadThread(goal))!;
            var brief = (string)t3.Launches[^1]["message"]!;
            Assert.Contains("--- Hard rules ---\n" + HardRules + "\n--- end of Hard rules ---", brief);
            Assert.Contains($"Goals you lead (read each with get; its done-lines are in its words): {goal:D} (2 done-lines).", brief);
            Assert.Contains(Dispatcher.GoalInstructions, brief);

            // The lead writes the second piece, naming its done-line: approved by the goal, linked to it, no limit counted.
            var sow = await s.Dispatch.Decide(Guid.NewGuid(), leadThread,
                PieceChoice(lead, goal, "task", "DEMO: Sow the seeds in the dug beds; the packet says April.", 2), default, Filing(s));
            var sown = (Guid)sow["filed"]!;
            Assert.Equal((true, "goal", 2, goal.ToString("D")), ((bool)sow["approved"]!, (string)sow["source"]!, (int)sow["done_line"]!, (string)sow["goal"]!));
            Assert.Equal("ready", await State(sown));
            Assert.Equal($"goal:{goal}", await SourceOf(sown));
            Assert.Equal("The seeds are sown. (DEMO)", (string?)await MemoryRows.Scalar(fixture.Source, "SELECT serves FROM work_agent_filings WHERE ticket=@t", ("t", sown)));
            Assert.Equal(1L, await Count("SELECT count(*) FROM made_links WHERE source_id=@g AND target_id=@t AND type='depends_on' AND lifecycle='active'", ("g", goal), ("t", sown)));
            Assert.Equal(0L, await Waiting());
            Assert.StartsWith($"Filed under goal {goal:D} for its done-line 2 and approved by the goal's Good to go", FiledWordsOf(sow));
            await Pass(s);
            Assert.Equal(lead, await LeadOf(sown));
            await Pass(s);
            var woken = t3.Threads[leadThread].Items[^1].Text;
            Assert.StartsWith("Rhythm dispatch: new notices for work you lead. Read each ticket before acting.\nThis project's charter sets these Hard rules.", woken);
            Assert.Contains("--- Hard rules ---\n" + HardRules + "\n--- end of Hard rules ---", woken);
            // The checker's first look, with nothing found: the pieces may start (migration 135, CheckerTests).
            Assert.Equal("clear", (string)(await RunLook(s, t3, lead, leadThread, goal, 1))["outcome"]!);

            // What a worker is given: verify_grant names the goal and carries the Hard rules; so does its claim.
            await using (var tools = await HandoffTools(s))
            {
                var checkedGrant = await tools.Ok("verify_grant", new { id = sown });
                Assert.Equal(("goal", goal.ToString("D"), HardRules), ((string?)checkedGrant["source"], (string?)checkedGrant["goal"], (string?)checkedGrant["hard_rules"]));
                var target = await WorkerTarget(s, sown);
                Delegate(t3, leadThread, "t3/spring-sow", target.Instance, target.Model);
                await s.Runtime.ObserveAll(default);
                var claimed = await tools.Ok("claim_work", new JsonObject
                {
                    ["id"] = sown, ["expected_revision"] = await Rev(sown), ["label"] = Label(await GrantOf(sown), "sower", target.Name), ["branch"] = "t3/spring-sow",
                });
                Assert.Equal("active", await State(sown));
                Assert.Equal(HardRules, (string?)claimed["hard_rules"]);
                Assert.Contains("hard_rules holds the Hard rules of this project's charter, word for word from Rhythm", (string)claimed["message"]!);
                await WorkReports.Close(fixture.Source, s.House, sown, "DEMO the seeds are in.", "t3/spring-sow");
                var verifying = await Claim(s, sown, await GrantOf(sown), worker: "spring-lead", target: target.Name, branch: "t3/spring-sow");
                await WorkReports.Report(fixture.Source, s.House, sown, verifying.Claimed!.Id, await Rev(sown), "receipt", new JsonObject
                {
                    ["outcome"] = "DEMO rows checked.", ["verified"] = new JsonObject { ["criterion"] = await WordsOf(sown), ["evidence"] = "DEMO rows checked." },
                });
                Assert.Equal("done", await State(sown));
                // A ticket in no goal carries no goal; with no grant in force, no Hard rules.
                var none = await tools.Ok("verify_grant", new { id = plain });
                Assert.False(none.ContainsKey("goal"));
                Assert.False(none.ContainsKey("hard_rules"));
            }
            await WorkPiece(s, t3, leadThread, dig, "spring-dig");

            // Every piece finished: the lead is told the goal can close, claims it, and its closing report stops at Review.
            await Pass(s);
            await Pass(s);
            Assert.Contains(t3.Threads[leadThread].Items, i => i.Text.Contains("every piece of this goal is finished", StringComparison.Ordinal));
            // The checker's second look, with nothing found: the goal has passed and its lead may claim it.
            Assert.Equal("passed", (string)(await RunLook(s, t3, lead, leadThread, goal, 2))["outcome"]!);
            var goalTarget = await WorkerTarget(s, goal);
            await Claim(s, goal, goalGrant, worker: "spring-lead", target: goalTarget.Name, branch: "t3/spring-close");
            var closing = await WorkReports.Close(fixture.Source, s.House, goal, "DEMO both done-lines met.", "t3/spring-close");
            Assert.Equal(("review", "lead"), (await State(goal), (string?)closing["waitingFor"]));
            // The lead's check of it keeps it at Review: a goal, as any milestone, is closed by the owner.
            await Claim(s, goal, goalGrant, worker: "spring-lead", target: goalTarget.Name, branch: "t3/spring-close");
            await WorkReports.Verify(fixture.Source, s.House, goal, "The beds are dug.", "DEMO both beds dug and sown.");
            Assert.Equal("review", await State(goal));
            // None approved by hand: the goal's own Good to go is the only person's approval.
            Assert.Equal(1L, await Count("SELECT count(*) FROM work_approvals WHERE source IN ('board','owner','standing','filed')"));
            Assert.Equal(2L, await Count("SELECT count(*) FROM work_approvals WHERE source='goal' AND goal=@g AND withdrawn_at IS NULL", ("g", goal)));
            await TwoMorePasses(s, Snapshot);
        }
        finally { await Scoped.Mode(fixture.Source, "off"); }
    }

    static string FiledWordsOf(JsonObject decision) => (string)typeof(Dispatcher).GetMethod("FiledWords",
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [decision])!;

    // An ask-me piece, listed or written, waits for the owner while the rest goes on; a goal filing naming no done-line is
    // not started and waits under Filed by agents, held to the limit; a done-line the goal lacks, a goal of another lead or
    // none at all is refused; when the owner stops the goal, its pieces not started are withdrawn and put back in Backlog
    // and are not worked, while the started one finishes; then the lead is held to today's filing rules.
    [PostgresFact] public async Task Goal_AskMeWaits_NoDoneLineIsFiledByAgents_StopWithdrawsUnstarted_OutsideTodaysRules()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, true);
        var goal = await Work(s, SpringGoal, type: "feature", state: "backlog");
        var dig = await Work(s, "Dig the beds over.", state: "backlog");
        var ask = await Work(s, "Choose which beds go to the neighbours.", state: "backlog", tags: ["owner-decision"]);
        await Depends(s, goal, dig);
        await Depends(s, goal, ask);
        var plainMilestone = await Work(s, "Milestone: the autumn beds", type: "feature", state: "backlog");
        var mulch = await Work(s, "Mulch the beds.", state: "backlog");
        await Depends(s, plainMilestone, mulch);
        await ScopesOn();
        try
        {
            // A milestone with no done-lines is refused as before: alone, for its unapproved piece; with it, as a milestone.
            Assert.Contains("Approve every unfinished prerequisite first", await Refused(() => Receipt(s, board, $"dispatch/1 {Demo} +{plainMilestone}")));
            Assert.Contains("can no longer be handed off", await Refused(() => Receipt(s, board, $"dispatch/1 {Demo} +{mulch} +{plainMilestone}")));
            Assert.Null(await SourceOf(mulch));
            await Receipt(s, board, $"dispatch/1 {Demo} +{goal}");
            Assert.Equal($"goal:{goal}", await SourceOf(dig));
            Assert.Null(await SourceOf(ask));
            Assert.Equal("backlog", await State(ask));
            await Appoint(s, Demo);
            await s.Dispatch.Tick(default);
            var lead = (await LeadOf(goal))!.Value;
            var leadThread = (await LeadThread(goal))!;
            Assert.Equal(lead, await LeadOf(dig));

            // An ask-me piece the lead writes: linked to the goal, not approved, in Backlog for the owner.
            var asked = await s.Dispatch.Decide(Guid.NewGuid(), leadThread,
                PieceChoice(lead, goal, "task", "DEMO: Ask whether the fence may move half a metre.", 1, "owner-decision"), default, Filing(s));
            var askedTicket = (Guid)asked["filed"]!;
            Assert.False((bool)asked["approved"]!);
            Assert.Equal("backlog", await State(askedTicket));
            Assert.Null(await SourceOf(askedTicket));
            Assert.Contains("It asks the owner (owner-decision)", FiledWordsOf(asked));
            Assert.Equal(1L, await Count("SELECT count(*) FROM made_links WHERE source_id=@g AND target_id=@t AND type='depends_on'", ("g", goal), ("t", askedTicket)));
            Assert.Equal(0L, await Waiting());

            // A filing under the goal naming no done-line: not started, counted toward the limit, shown under Filed by agents.
            var loose = await s.Dispatch.Decide(Guid.NewGuid(), leadThread,
                PieceChoice(lead, goal, "improvement", "DEMO: Paint the shed while the beds rest.", null), default, Filing(s));
            var looseTicket = (Guid)loose["filed"]!;
            Assert.False((bool)loose["approved"]!);
            Assert.Equal("backlog", await State(looseTicket));
            Assert.Contains("naming none of its done-lines", FiledWordsOf(loose));
            Assert.Equal(1L, await Waiting());
            Assert.Equal(0L, await Count("SELECT count(*) FROM made_links WHERE source_id=@g AND target_id=@t", ("g", goal), ("t", looseTicket)));
            var shown = (await Dispatcher.Filings(fixture.Source, [looseTicket, askedTicket], default));
            Assert.Equal((true, false, goal.ToString("D")), ((bool)shown[looseTicket]["waiting"]!, (bool)shown[looseTicket]["doneLine"]!, (string?)shown[looseTicket]["goal"]));
            Assert.Equal((false, true), ((bool)shown[askedTicket]["waiting"]!, (bool)shown[askedTicket]["doneLine"]!));

            // Refused: a done-line the goal lacks, a goal from the orchestrator, a ticket that is no goal.
            Assert.Contains("That goal has 2 done-lines", await Refused(() => s.Dispatch.Decide(Guid.NewGuid(), leadThread,
                PieceChoice(lead, goal, "task", "DEMO: Edge the paths.", 3), default, Filing(s))));
            var fromOrchestrator = PieceChoice(lead, goal, "task", "DEMO: Edge the lawn.", 1);
            fromOrchestrator.Remove("lead");
            Assert.Contains("Only the lead a goal is handed to writes its pieces", await Refused(() =>
                s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, fromOrchestrator, default, Filing(s))));
            Assert.Contains("That is no goal of this project", await Refused(() => s.Dispatch.Decide(Guid.NewGuid(), leadThread,
                PieceChoice(lead, plainMilestone, "task", "DEMO: Rake the leaves.", 1), default, Filing(s))));

            // A third piece the lead writes, approved and handed; the listed one is started by its worker.
            var third = (Guid)(await s.Dispatch.Decide(Guid.NewGuid(), leadThread,
                PieceChoice(lead, goal, "task", "DEMO: Net the brassicas against the pigeons.", 2), default, Filing(s)))["filed"]!;
            await Pass(s);
            Assert.Equal(lead, await LeadOf(third));
            await Pass(s);
            Assert.Contains(await Notices(third), n => n.Event == "arrival" && n.Told);
            Assert.Equal("clear", (string)(await RunLook(s, t3, lead, leadThread, goal, 1))["outcome"]!);
            var target = await WorkerTarget(s, dig);
            Delegate(t3, leadThread, "t3/stop-dig", target.Instance, target.Model);
            await s.Runtime.ObserveAll(default);
            await Claim(s, dig, await GrantOf(dig), worker: "digger", target: target.Name, branch: "t3/stop-dig");
            Assert.Equal("active", await State(dig));

            // The owner stops the goal on Projects: its unstarted piece is withdrawn (how goal) and back in Backlog; the
            // started one keeps its approval; the ask-me pieces never had one.
            await Receipt(s, board, $"dispatch/1 {Demo} -{goal}");
            Assert.Null(await SourceOf(goal));
            Assert.Null(await SourceOf(third));
            Assert.Equal("backlog", await State(third));
            Assert.Equal("goal", (string?)await MemoryRows.Scalar(fixture.Source, "SELECT withdrawn_how FROM work_approvals WHERE ticket=@t", ("t", third)));
            Assert.Equal($"goal:{goal}", await SourceOf(dig));
            Assert.Equal("active", await State(dig));
            await Pass(s);
            await Pass(s);
            Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_candidates(@c) WHERE ticket=@t", ("c", await FilingConnection()), ("t", third)));
            Assert.Equal("backlog", await State(third));
            Assert.Contains(await Notices(third), n => n.Event == "withdrawn" && n.Role == "lead");
            await TwoMorePasses(s, Snapshot);

            // Outside an approved goal: a piece naming the stopped goal is refused, and filings are held to the limit of 3.
            Assert.Contains("no Good to go in force now", await Refused(() => s.Dispatch.Decide(Guid.NewGuid(), leadThread,
                PieceChoice(lead, goal, "task", "DEMO: Water the seedlings.", 1), default, Filing(s))));
            await s.Dispatch.Decide(Guid.NewGuid(), leadThread, FileChoice("task", "DEMO: The rain gauge is cracked; seen at 08:00.", lead), default, Filing(s));
            await s.Dispatch.Decide(Guid.NewGuid(), leadThread, FileChoice("task", "DEMO: The trellis leans after the wind.", lead), default, Filing(s));
            Assert.Equal(3L, await Waiting());
            Assert.Contains("waiting for a person's review", await Refused(() => s.Dispatch.Decide(Guid.NewGuid(), leadThread,
                FileChoice("task", "DEMO: The bird bath is empty.", lead), default, Filing(s))));
        }
        finally { await Scoped.Mode(fixture.Source, "off"); }
    }

    // A ticket in no goal, with scopes on: its Good to go is the board's, with no goal named; it is handed, claimed, closed
    // and verified as before; the lead's brief has no goal line; the goal triggers leave it alone when its approval goes.
    [PostgresFact] public async Task Goal_ATicketInNoGoal_IsApprovedAndWorkedAsBefore()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, true);
        var gate = await Work(s, "Mend the garden gate.");
        var later = await Work(s, "Oil the gate hinge.", state: "backlog");
        await ScopesOn();
        try
        {
            var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{gate}");
            Assert.Equal("board", await SourceOf(gate));
            Assert.Null(await MemoryRows.Scalar(fixture.Source, "SELECT goal FROM work_approvals WHERE ticket=@t", ("t", gate)));
            // A ticket in no goal gets no checker (migration 135).
            Assert.Equal(0L, await Count("SELECT count(*) FROM work_goal_looks"));
            await Appoint(s, Demo);
            await s.Dispatch.Tick(default);
            var leadThread = (await LeadThread(gate))!;
            Assert.DoesNotContain("Goals you lead", (string)t3.Launches[^1]["message"]!);
            await WorkPiece(s, t3, leadThread, gate, "gate-fixer");
            Assert.Equal(grant, (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT grant_id FROM work_approvals WHERE ticket=@t", ("t", gate)))!);
            // Good to go and its Undo on another plain ticket: Ready, then Backlog again, as before.
            var entry = await Receipt(s, board, $"dispatch/1 {Demo} +{later}");
            Assert.Equal(("ready", "board"), (await State(later), await SourceOf(later)));
            await MemoryRows.Run(fixture.Source, "UPDATE dashboard_writes SET undone_at=clock_timestamp(),undone_by=@p WHERE entry=@e", ("p", s.App), ("e", entry));
            Assert.Equal("backlog", await State(later));
            Assert.Equal("undo", (string?)await MemoryRows.Scalar(fixture.Source, "SELECT withdrawn_how FROM work_approvals WHERE ticket=@t", ("t", later)));
            await TwoMorePasses(s, Snapshot);
        }
        finally { await Scoped.Mode(fixture.Source, "off"); }
    }
}

// Migration 134 rehearsed on a database as 133 leaves it: it reads the goals and approvals there and says so, changes no
// approval or filing, keeps every new function on the schema's search path and out of PUBLIC's reach, and refuses in its
// own words before 133 and when run a second time.
public sealed class GoalMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration134 => Database.Migrations().Single(m => m.Version.EndsWith("_goal_good_to_go.sql", StringComparison.Ordinal));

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
        SELECT md5(coalesce((SELECT string_agg((to_jsonb(a)-'goal')::text,'|' ORDER BY a.id) FROM work_approvals a),'')
          ||coalesce((SELECT string_agg((to_jsonb(f)-'goal'-'serves')::text,'|' ORDER BY f.ticket) FROM work_agent_filings f),'')
          ||coalesce((SELECT string_agg(w.memory_id::text||w.state,'|' ORDER BY w.memory_id) FROM memory_work w),''))
        """);

    [PostgresFact] public async Task Migration134_ChangesNoApproval_SaysWhatItFound_AndRefusesASecondRun() => await At("134", async source =>
    {
        await new Principals(source).Install(TestSettings.Use(), default);
        await Scoped.Mode(source, "on");
        var house = await Scoped.Principal(source, "goal-migration-house", "harness");
        var store = new MemoryStore(source);
        async Task<Guid> Ticket(string words, string type = "task") =>
            (await store.CreateWork(house, new(words, [], "shared", Project: "demo-goal-plan"), type, "backlog", null, null, MemoryLogins.Mcp, default)).Write.Id;
        var goal = await Ticket("Milestone: DEMO the spring beds\n\nDone-lines:\n- The beds are dug.\n- The seeds are sown.", "feature");
        var plain = await Ticket("Milestone: DEMO the autumn beds", "feature");
        var piece = await Ticket("DEMO: Dig the beds.");
        await MemoryRows.Run(source, """
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_at)
            SELECT m.id,m.project_id,gen_random_uuid(),'standing',m.revision,now() FROM memories m WHERE m.id=@t
            """, ("t", piece));
        var before = await Rows(source);

        var notices = new List<string>();
        await Apply(source, [Migration134], notices);
        Assert.Equal(["goals: 1 open milestone(s) are goals (two to five done-lines), 1 are not, 0 goal(s) approved already; approvals in force: standing 1; 0 project(s) have a charter with hard rules"],
            notices.Where(n => n.StartsWith("goals:", StringComparison.Ordinal)).ToArray());
        Assert.Equal(before, await Rows(source));
        Assert.Equal("true|false", (string)(await MemoryRows.Scalar(source,
            "SELECT work_goal_item(@g)::text||'|'||work_goal_item(@p)::text", ("g", goal), ("p", plain)))!);
        // Every function it adds or replaces is on the schema's search path and not PUBLIC's to call; only the filing is a
        // definer, and it checks its caller.
        foreach (var f in new[] { "work_done_lines(text)", "work_goal(text,text[],text)", "work_goal_item(uuid)", "charter_hard_rules_of(text)",
            "charter_hard_rules(uuid)", "work_goal_cover(uuid)", "work_goal_stop(uuid,uuid)", "work_goal_approval()", "work_goal_finished()",
            "work_agent_file(uuid,uuid,uuid,uuid,text,uuid,text,jsonb,uuid,integer)", "work_agent_filed_waiting(uuid)", "dispatch_ineligible(uuid)",
            "dispatch_claim_guard()", "work_board_choice()" })
            Assert.Equal((f, "search_path=pg_catalog, public, pg_temp", false, f.StartsWith("work_agent_file(", StringComparison.Ordinal)), (f,
                (string?)await MemoryRows.Scalar(source, "SELECT array_to_string(proconfig,';') FROM pg_proc WHERE oid=to_regprocedure(@f)", ("f", f)),
                (bool)(await MemoryRows.Scalar(source, "SELECT has_function_privilege('public',to_regprocedure(@f),'EXECUTE')", ("f", f)))!,
                (bool)(await MemoryRows.Scalar(source, "SELECT prosecdef FROM pg_proc WHERE oid=to_regprocedure(@f)", ("f", f)))!));
        Assert.Null(await MemoryRows.Scalar(source, "SELECT to_regprocedure('work_agent_file(uuid,uuid,uuid,uuid,text,uuid,text,jsonb)')::text"));
        Assert.Equal("Migration 134 has run already, or in part: tell the maintainers",
            (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration134]))).MessageText);
        await Scoped.Mode(source, "off");
    });

    [PostgresFact] public async Task Migration134_RefusesBefore133() => await At("133", async source =>
        Assert.Equal("Migration 134 follows 133 (a reader suggests): upgrade to it first",
            (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration134]))).MessageText));
}
