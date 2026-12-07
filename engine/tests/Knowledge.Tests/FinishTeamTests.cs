using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Connectors;
using Knowledge.Relationships;
using Npgsql;

namespace Knowledge.Tests;

// Finish (docs/dev/agent-team.md, version 9): the team feed's models, leadership and outside lanes; the pool, limit and
// rules writes with their refusals and the page-settings rule; a check answered Didn't work; the timeline's words for
// every dispatch event; the replace answer, the orchestrator's settle, page settings on the host, and the rule that the
// engine's only check is the ship check. Every write that changes something the dispatcher's pass reads is followed by
// two more passes with a fresh observation that move nothing else. Every project, thread and model is made up.
public sealed partial class DispatchTests
{
    AgentTeam Team(Stack s) => new(fixture.Source, s.Runtime);

    async Task<JsonObject> TeamFeed(Stack s, Guid? reader = null) => await Team(s).Feed(reader ?? s.App, null, default);

    // A team write as the page sends it, through the engine's own team-write path.
    async Task<JsonObject> TeamWrite(Stack s, string verb, object change, Guid? principal = null) =>
        await Team(s).Act(principal ?? s.App, Guid.NewGuid(), 1, verb, verb, JsonSerializer.SerializeToElement(change), null, default);

    async Task<string> TeamRefused(Stack s, string verb, object change, Guid? principal = null) =>
        (await Assert.ThrowsAsync<DashboardWriteRefused>(() => TeamWrite(s, verb, change, principal))).Message;

    async Task PageSettings(Stack s, Connection c, bool on) =>
        await s.Store.Configure(await Operator(), c.Id, null, null, false, null, default, pageSettings: on);

    // What a pass may move that a write here must not: moves recorded, by why; notices; the orchestrator's model.
    async Task<(long Owner, long Pin, long Moves, long Notices)> Moved() => (
        await Count("SELECT count(*) FROM model_moves WHERE why='owner'"), await Count("SELECT count(*) FROM model_moves WHERE why='pin'"),
        await Count("SELECT count(*) FROM model_moves"), await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice'"));

    // Two more passes, each with a fresh observation, after a change of state; nothing else moves.
    async Task TwoMorePasses(Stack s, (long Owner, long Pin, long Moves, long Notices) expected)
    {
        for (var i = 0; i < 2; i++)
        {
            await s.Runtime.ObserveAll(default);
            await s.Dispatch.Tick(default);
            Assert.Equal(expected, await Moved());
        }
    }

    [PostgresFact] public async Task Models_ListsPoolLimitsOfferAndEditable()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        await new ModelStore(fixture.Source).Limit(c.Id, "acct-b", "model-two", null, DateTimeOffset.UtcNow.AddHours(1), "owner", 0, null, null, "owner", s.App, default);
        var models = (await TeamFeed(s))["models"]!.AsObject();
        Assert.Equal(c.Id.ToString("D"), (string?)models["connection"]);
        Assert.False((bool)models["auto"]!);
        Assert.NotNull((string?)models["revision"]);
        var targets = models["targets"]!.AsArray();
        Assert.Equal(["alpha", "beta", "spare", "lite"], targets.Select(t => (string)t!["name"]!).ToArray());
        var alpha = targets[0]!;
        Assert.Equal(("acct-a", "DEMO acct-a", "model-one", "DEMO model-one", "high", true),
            ((string?)alpha["instance"], (string?)alpha["instanceLabel"], (string?)alpha["model"], (string?)alpha["modelLabel"], (string?)alpha["effort"], (bool?)alpha["offered"]));
        Assert.NotEmpty(alpha["efforts"]!.AsArray());
        Assert.Equal((true, false), ((bool)targets[2]!["reserve"]!, (bool)targets[2]!["pinOnly"]!));
        Assert.True((bool)targets[3]!["pinOnly"]!);
        Assert.Equal("owner", (string?)targets[1]!["limit"]!["from"]);
        Assert.Null(targets[0]!["limit"]);
        Assert.Equal("lite", (string?)models["orchestrator"]);
        Assert.Equal(["acct-a", "acct-b", "acct-c"], models["offer"]!.AsArray().Select(o => (string)o!["instance"]!).ToArray());
        Assert.Equal("DEMO model-one", (string?)models["offer"]![0]!["models"]![0]!["label"]);
        var limit = Assert.Single(models["limits"]!.AsArray())!;
        Assert.Equal(("beta", "acct-b", "model-two", "owner", "owner"), ((string?)limit["target"], (string?)limit["instance"], (string?)limit["model"],
            (string?)limit["from"], (string?)limit["setBy"]));
        Assert.Contains(":", (string?)limit["untilText"]);
        Assert.Null(models["waitsUntil"]);
        // Page settings off, as on every install until the operator turns them on: not editable, and why.
        Assert.Equal((false, "Changing these from a page is off for this T3. On the engine's host: rhythm dispatch configure --page-settings on"),
            ((bool)models["editable"]!["ok"]!, (string?)models["editable"]!["reason"]));
        await PageSettings(s, c, true);
        Assert.True((bool)(await TeamFeed(s))["models"]!["editable"]!["ok"]!);
        // Every target out of usage: work waits, and the feed says until when.
        var models2 = new ModelStore(fixture.Source);
        foreach (var i in new[] { "acct-a", "acct-c" })
            await models2.Limit(c.Id, i, "*", null, DateTimeOffset.UtcNow.AddHours(2), "owner", 0, null, null, "owner", s.App, default);
        Assert.NotNull((string?)(await TeamFeed(s))["models"]!["waitsUntil"]);
    }

    [PostgresFact] public async Task Pool_Write_SavesAndRefusesStaleRevision()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3, alignOrchestrator: false);
        await PageSettings(s, c, true);
        // The orchestrator, between turns, aligns to its pin once for the operator's save.
        Finish(t3, FakeT3.Manual);
        await Pass(s);
        await Pass(s);
        Assert.Equal(1L, (await Moved()).Pin);
        var revision = (string?)(await TeamFeed(s))["models"]!["revision"];
        var pool = JsonNode.Parse("""
            {"targets":[{"name":"alpha","instance":"acct-a","model":"model-one","effort":"high"},
              {"name":"spare","instance":"acct-c","model":"model-one","effort":"high","reserve":true},
              {"name":"beta","instance":"acct-b","model":"model-two","effort":"high"},
              {"name":"lite","instance":"acct-a","model":"model-three","pinOnly":true}],
             "orchestrator":"alpha"}
            """)!;
        var before = await Moved();
        var saved = await TeamWrite(s, "pool", new { connection = c.Id, revision, pool });
        Assert.Equal(("confirmed", "Pool saved: 4 targets, spare kept for last."), ((string?)saved["state"], (string?)saved["summary"]));
        Assert.Equal(["alpha", "spare", "beta", "lite"], (await Kept()).Pool.Targets.Select(t => t.Name).ToArray());
        Assert.Equal("page", await MemoryRows.Scalar(fixture.Source, "SELECT detail->>'by' FROM dispatch_log WHERE event='configured' ORDER BY id DESC LIMIT 1"));
        // A page that read the pool before this save is refused, and nothing changes.
        Assert.Equal(AgentTeam.StalePool, await TeamRefused(s, "pool", new { connection = c.Id, revision, pool }));
        Assert.Equal(["alpha", "spare", "beta", "lite"], (await Kept()).Pool.Targets.Select(t => t.Name).ToArray());
        // A pool that does not parse, in pool set's own words.
        Assert.StartsWith("Nothing was saved: ", await TeamRefused(s, "pool", new { connection = c.Id, revision = (string?)saved["revision"], pool = new { targets = Array.Empty<object>() } }));
        // The next passes align the orchestrator to its new pin once, record no move by hand and write no notice.
        await Pass(s);
        var after = await Moved();
        Assert.Equal(before.Owner, after.Owner);
        Assert.Equal(before.Pin + 1, after.Pin);
        Assert.Equal(before.Moves + 1, after.Moves);
        Assert.Equal(before.Notices, after.Notices);
        await TwoMorePasses(s, after);
    }

    [PostgresFact] public async Task Pool_Write_RefusedWithPageSettingsOff_WithWords()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        await Work(s, "Rake the leaves.");
        var feed = await TeamFeed(s);
        var was = (await Kept()).Pool.Targets.Select(t => t.Name).ToArray();
        Assert.Equal("Changing these from a page is off for this T3. On the engine's host: rhythm dispatch configure --page-settings on",
            await TeamRefused(s, "pool", new { connection = c.Id, revision = (string?)feed["models"]!["revision"], pool = new { reserveInstances = new[] { "acct-a" } } }));
        Assert.Equal(was, (await Kept()).Pool.Targets.Select(t => t.Name).ToArray());
        // The same words for a ship rule or a lead pin.
        Assert.Equal("Changing these from a page is off for this T3. On the engine's host: rhythm dispatch configure --page-settings on",
            await TeamRefused(s, "rules", new { project = Demo, ship = true }));
        // A login that is no person's app login is refused by the database's own check.
        Assert.Equal("Changing dispatch settings is not available to this login",
            await TeamRefused(s, "rules", new { project = Demo, ship = true }, s.House));
    }

    [PostgresFact] public async Task Pool_Write_RefusedForNonAdminWithScopesOn()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        await PageSettings(s, c, true);
        var feed = await TeamFeed(s);
        await Scoped.Mode(fixture.Source, "on");
        try
        {
            await Scoped.Members(fixture.Source, "alex", "sam");
            await MemoryRows.Run(fixture.Source, "UPDATE memberships SET role=CASE WHEN person_id='alex' THEN 'admin' ELSE 'member' END WHERE person_id IN ('alex','sam')");
            var sam = await Scoped.Principal(fixture.Source, "finish-sam-" + Guid.NewGuid().ToString("N")[..6], "app", "sam");
            var alex = await Scoped.Principal(fixture.Source, "finish-alex-" + Guid.NewGuid().ToString("N")[..6], "app", "alex");
            var words = "Only a Family admin changes these here (the operator makes one with rhythm family admin <id>)";
            var change = new { connection = c.Id, revision = (string?)feed["models"]!["revision"], pool = new { reserveInstances = new[] { "acct-a" } } };
            Assert.Equal(words, await TeamRefused(s, "pool", change, sam));
            // The household's shared app login speaks for nobody: refused too.
            Assert.Equal(words, await TeamRefused(s, "pool", change, s.App));
            Assert.Equal(words, await TeamRefused(s, "rules", new { project = Demo, ship = true }, sam));
            Assert.False((bool)(await TeamFeed(s, sam))["models"]!["editable"]!["ok"]!);
            // A household admin may.
            Assert.Equal("confirmed", (string?)(await TeamWrite(s, "pool", change, alex))["state"]);
        }
        finally { await Scoped.Mode(fixture.Source, "off"); }
    }

    [PostgresFact] public async Task Limit_Write_MarksAndClears()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        // The orchestrator, between turns, is on its pin lite: a limit marked on lite gives a pass something to move.
        Finish(t3, FakeT3.Manual);
        await Pass(s);
        await Pass(s);
        Assert.Equal(("acct-a", "model-three"), (t3.Threads[FakeT3.Manual].Provider, t3.Threads[FakeT3.Manual].Model));
        var pinned = await Moved();
        var lite = await TeamWrite(s, "limit", new { connection = c.Id, target = "lite", until = DateTimeOffset.UtcNow.AddHours(3).ToString("O") });
        Assert.StartsWith("lite marked out until ", (string?)lite["summary"]);
        // The next pass moves the orchestrator off lite, once, and records nothing else.
        await Pass(s);
        var off = await Moved();
        var moves = await MovesOf(FakeT3.Manual);
        Assert.True(off.Moves == pinned.Moves + 1, string.Join("; ", moves.Select(m => $"{m.Why}/{m.State}/{m.ToTarget}")));
        Assert.NotEqual("model-three", t3.Threads[FakeT3.Manual].Model);
        Assert.Equal((pinned.Owner, pinned.Notices), (off.Owner, off.Notices));
        await TwoMorePasses(s, off);
        // Cleared from the page: the next pass brings it back to its pin, once, and nothing else.
        Assert.Equal("lite's limit cleared.", (string?)(await TeamWrite(s, "limit", new { connection = c.Id, target = "lite", clear = true }))["summary"]);
        Finish(t3, FakeT3.Manual);
        await Pass(s);
        var back = await Moved();
        Assert.True(back.Moves == off.Moves + 1, string.Join("; ", (await MovesOf(FakeT3.Manual)).Select(m => $"{m.Why}/{m.State}/{m.ToTarget}")));
        Assert.Equal(("acct-a", "model-three"), (t3.Threads[FakeT3.Manual].Provider, t3.Threads[FakeT3.Manual].Model));
        Assert.Equal(off.Owner, back.Owner);
        await TwoMorePasses(s, back);
        // Allow edits is enough: page settings stay off.
        var until = DateTimeOffset.UtcNow.AddHours(3);
        var before = await Moved();
        var marked = await TeamWrite(s, "limit", new { connection = c.Id, target = "beta", until = until.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") });
        Assert.StartsWith("beta marked out until ", (string?)marked["summary"]);
        Assert.Equal(("owner", "owner"), ((string, string))(await MemoryRows.Scalar(fixture.Source,
            "SELECT until_from||'|'||set_by FROM model_limits WHERE instance='acct-b' AND model='model-two' AND until>now()") is string w ? (w.Split('|')[0], w.Split('|')[1]) : default));
        Assert.Equal("beta", (string?)Assert.Single((await TeamFeed(s))["models"]!["limits"]!.AsArray())!["target"]);
        await TwoMorePasses(s, before);
        Assert.Equal(("confirmed", "beta's limit cleared."), ((string?)(await TeamWrite(s, "limit", new { connection = c.Id, target = "beta", clear = true }))["state"],
            (string?)(await TeamWrite(s, "limit", new { target = "alpha", clear = true }))["summary"] is var none && none == "alpha has no limit to clear." ? "beta's limit cleared." : none));
        Assert.Empty((await TeamFeed(s))["models"]!["limits"]!.AsArray());
        await TwoMorePasses(s, before);
        // By instance and model; the refusals.
        Assert.Equal("acct-c:* marked out until", ((string?)(await TeamWrite(s, "limit", new { instance = "acct-c", model = "*", until = until.ToString("O") }))["summary"])![..25]);
        Assert.Equal("until is a time with its offset, such as 2026-12-01T15:00+01:00.", await TeamRefused(s, "limit", new { target = "beta", until = "2026-12-01T15:00" }));
        Assert.Equal("until is in the future.", await TeamRefused(s, "limit", new { target = "beta", until = DateTimeOffset.UtcNow.AddHours(-1).ToString("O") }));
        Assert.Equal("until is at most 14 days away.", await TeamRefused(s, "limit", new { target = "beta", until = DateTimeOffset.UtcNow.AddDays(15).ToString("O") }));
        Assert.StartsWith("target is one of the pool's targets: alpha, beta, spare, lite", await TeamRefused(s, "limit", new { target = "gamma", clear = true }));
        Assert.StartsWith("Give until", await TeamRefused(s, "limit", new { target = "beta" }));
    }

    [PostgresFact] public async Task Rules_Write_ShipAndLeadPin()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        await PageSettings(s, c, true);
        var (item, _, _) = await Handed(s, board, "Paint the gate.");
        await Pass(s);
        await Pass(s);
        var before = await Moved();
        Assert.Equal($"{Demo}: its lead may now merge and deploy without asking.", (string?)(await TeamWrite(s, "rules", new { project = Demo, ship = true }))["summary"]);
        Assert.Equal($"{Demo}: its leads run on beta, falling back.", (string?)(await TeamWrite(s, "rules", new { project = Demo, lead = "model:beta" }))["summary"]);
        var rules = (await TeamFeed(s))["projects"]!.AsArray().Single(p => (string?)p!["slug"] == Demo)!["rules"]!;
        Assert.Equal((true, "model:beta", true), ((bool)rules["ship"]!, (string?)rules["lead"], (bool)rules["editable"]!["ok"]!));
        Assert.Contains("beta", rules["targets"]!.AsArray().Select(t => (string?)t));
        Assert.Equal("page", await MemoryRows.Scalar(fixture.Source, "SELECT detail->>'by' FROM dispatch_log WHERE event='rules' ORDER BY id DESC LIMIT 1"));
        // The running lead is not moved by a pin change; nothing else moves.
        await TwoMorePasses(s, before);
        Assert.Equal($"{Demo}: its leads run on beta only, and wait for it.", (string?)(await TeamWrite(s, "rules", new { project = Demo, lead = "model-require:beta" }))["summary"]);
        Assert.Equal($"{Demo}: you merge and deploy; its lead asks you. {Demo}: its leads run on the pool's order.",
            (string?)(await TeamWrite(s, "rules", new { project = Demo, ship = false, lead = "" }))["summary"]);
        await TwoMorePasses(s, before);
        Assert.Equal("gamma names no target or family of the pool.", await TeamRefused(s, "rules", new { project = Demo, lead = "model:gamma" }));
        Assert.Equal("Change ship, lead or worker.", await TeamRefused(s, "rules", new { project = Demo }));
        Assert.Equal("confirmed", (string?)(await TeamWrite(s, "rules", new { project = Demo, worker = "model-require:spare" }))["state"]);
        Assert.Contains("worker pin model-require:spare", (await Command("", "rules", Demo)).Text);
        Assert.Equal("gamma names no target or family of the pool.", await TeamRefused(s, "rules", new { project = Demo, worker = "model:gamma" }));
        await TeamWrite(s, "rules", new { project = Demo, worker = "" });
        Assert.DoesNotContain("worker pin", (await Command("", "rules", Demo)).Text);
        Assert.Equal("That project isn't here.", await TeamRefused(s, "rules", new { project = "no-such-demo", ship = true }));
        Assert.NotEqual(Guid.Empty, item);
    }

    [PostgresFact] public async Task Rules_Write_RefusesAutoApproveAndMode()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        await PageSettings(s, c, true);
        var project = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT id FROM memory_projects WHERE slug=@s AND subject_id='household'", ("s", Demo)))!;
        foreach (var call in new[] { "SELECT dispatch_set_rules(@p,@c,@project,NULL,ARRAY['task'],NULL,NULL)", "SELECT dispatch_set_rules(@p,@c,@project,NULL,NULL,NULL,'auto')" })
        {
            var e = await Assert.ThrowsAsync<PostgresException>(() => MemoryRows.Run(fixture.Source, call, ("p", s.App), ("c", c.Id), ("project", project)));
            Assert.Equal(("42501", "Auto-approval and the permission mode are set on the engine's host: rhythm dispatch rules <project>"), (e.SqlState, e.MessageText));
        }
        // The page's write takes neither.
        Assert.Contains("auto", (await TeamRefused(s, "rules", new { project = Demo, autoApprove = new[] { "task" } })).ToLowerInvariant());
    }

    [PostgresFact] public async Task Leadership_ProjectLeadReportsToEscalations_NoReasonWords()
    {
        var (s, t3, _, l1, l2, l3) = await ThreeLeads();
        var escalation = Guid.NewGuid();
        const string reason = "DEMO secret reason words never shown on the page.";
        await s.Dispatch.Decide(escalation, l2.Thread, EscalateChoice(l2.Id, "conflict", l3.Id, reason), default);
        await Pass(s);
        var feed = await TeamFeed(s);
        var p = feed["leadership"]!.AsArray().Single(x => (string?)x!["project"] == Demo)!;
        var leads = p["leads"]!.AsArray();
        Assert.Equal(l1.Id.ToString("D"), (string?)leads[0]!["id"]);
        Assert.True((bool)leads[0]!["projectLead"]!);
        Assert.All(leads.Skip(1), l => Assert.Equal(l1.Id.ToString("D"), (string?)l!["reportsTo"]));
        var e = Assert.Single(p["escalations"]!.AsArray())!;
        Assert.Equal((escalation.ToString("D"), "conflict", "with the project lead", "open"), ((string?)e["id"], (string?)e["about"], (string?)e["with"], (string?)e["state"]));
        Assert.DoesNotContain(reason, p.ToJsonString());
        // Settled by the project lead: its state, and how many leads were told.
        await s.Dispatch.Decide(Guid.NewGuid(), l1.Thread, SettleChoice(l1.Id, escalation, "DEMO lead two goes first.", l2.Id, l3.Id), default);
        await ElapseWakeInterval(l3.Thread);
        await Pass(s);
        e = (await TeamFeed(s))["leadership"]!.AsArray().Single(x => (string?)x!["project"] == Demo)!["escalations"]![0]!;
        Assert.Equal(("settled", "project_lead", 2L), ((string?)e["state"], (string?)e["settledBy"], (long)e["told"]!));
        Assert.NotEmpty(t3.Threads);
    }

    [PostgresFact] public async Task OutsideLanes_TicketsClaimsReceiptsRanOut()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var store = new MemoryStore(fixture.Source);
        var (a, b) = (await Work(s, "Cache pages offline."), await Work(s, "Word the banner."));
        var label = "Outside/3f9a12c0 - Claude Code";
        var claim = await store.ClaimWork(s.House, a, null, label, await Rev(a), MemoryLogins.Mcp, default, "feat-offline");
        await WorkReports.Report(fixture.Source, s.House, a, claim.Claimed!.Id, await Rev(a), "receipt", new JsonObject { ["outcome"] = "DEMO cached the first page." }, "feat-offline");
        await store.ClaimWork(s.House, b, null, label, await Rev(b), MemoryLogins.Mcp, default, "feat-offline");
        await WorkReports.Close(fixture.Source, s.House, b, branch: "feat-offline");
        // A dispatched lane is not outside.
        await Handed(s, board, "Paint the gate.");
        var lanes = (await TeamFeed(s))["outsideLanes"]!.AsArray();
        var lane = Assert.Single(lanes)!;
        Assert.Equal(("feat-offline", Demo, 2L), ((string?)lane["branch"], (string?)lane["project"], (long)lane["receipts"]!));
        var tickets = lane["tickets"]!.AsArray();
        Assert.Equal([a.ToString("D"), b.ToString("D")], tickets.Select(t => (string)t!["work"]!).ToArray());
        Assert.Equal(("active", (string?)null), ((string?)tickets[0]!["state"], (string?)tickets[0]!["check"]));
        Assert.Equal(("review", "open"), ((string?)tickets[1]!["state"], (string?)tickets[1]!["check"]));
        var held = Assert.Single(lane["claims"]!.AsArray())!;
        Assert.Equal((label, "Outside/3f9a12c0", "Claude Code", true), ((string?)held["label"], (string?)held["session"], (string?)held["agent"], (bool)held["hooked"]!));
        // Its claim runs out with the ticket Active.
        await MemoryRows.Run(fixture.Source, """
            UPDATE memory_work_claims SET claimed_at=now()-interval '3 hours',renewed_at=now()-interval '2 hours',expires_at=now()-interval '1 minute' WHERE memory_id=@a;
            UPDATE memory_work_states SET recorded_at=now()-interval '3 hours' WHERE memory_id=@a
            """, ("a", a));
        lane = Assert.Single((await TeamFeed(s))["outsideLanes"]!.AsArray())!;
        Assert.Equal(a.ToString("D"), (string?)Assert.Single(lane["ranOut"]!.AsArray())!["work"]);
        Assert.Empty(lane["claims"]!.AsArray());
    }

    [PostgresFact] public async Task Decisions_CheckOffersCompletedAndDidntWork_NoCarriedOptions()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, _, _) = await Handed(s, board, "Try it on a phone.");
        await PersonCheck(s, item);
        var d = Assert.Single((await TeamFeed(s))["decisions"]!.AsArray())!;
        Assert.True((bool)d["action"]!);
        Assert.Equal(["A Completed", "B Didn't work"], d["options"]!.AsArray().Select(o => $"{o!["letter"]} {o["text"]}").ToArray());
        // Neither C nor anything else.
        Assert.Equal("Choose A (Completed) or B (Didn't work)", await TeamRefused(s, "answer",
            new { work = item, decision = (string)d["key"]!, choice = "C", revision = (int)d["revision"]! }));
    }

    // The exact write the page sends for Didn't work: recorded, its lead told, and no ticket moves.
    [PostgresFact] public async Task Answer_Check_B_IsSentAndMovesNothing()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, _, _) = await Handed(s, board, "Try it on a phone.");
        await PersonCheck(s, item);
        var d = Assert.Single((await TeamFeed(s))["decisions"]!.AsArray())!;
        var state = await MemoryRows.Scalar(fixture.Source, "SELECT state FROM memory_work WHERE memory_id=@i", ("i", item));
        var before = await Moved();
        var answered = await TeamWrite(s, "answer", new { work = item.ToString("D"), decision = (string)d["key"]!, choice = "B", revision = (int)d["revision"]! });
        Assert.Equal("confirmed", (string?)answered["state"]);
        Assert.Equal("B", await MemoryRows.Scalar(fixture.Source, "SELECT answer FROM work_receipts WHERE id=@q", ("q", Guid.Parse((string)d["key"]!))));
        Assert.Equal(state, await MemoryRows.Scalar(fixture.Source, "SELECT state FROM memory_work WHERE memory_id=@i", ("i", item)));
        Assert.Equal("Didn't work", await MemoryRows.Scalar(fixture.Source, "SELECT summary FROM dispatch_log WHERE event='owner_answer' AND ticket=@i", ("i", item)));
        Assert.Empty((await TeamFeed(s))["decisions"]!.AsArray());
        await TwoMorePasses(s, await Moved());
        Assert.Equal(before.Owner, (await Moved()).Owner);
    }

    // A check a person must run on a handed ticket, as its lead reports one: addressed to the household, or to a person.
    async Task PersonCheck(Stack s, Guid item, string owner = "household")
    {
        var grant = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT grant_id FROM work_approvals WHERE ticket=@i AND withdrawn_at IS NULL", ("i", item)))!;
        var claim = await Claim(s, item, grant, worker: "phone-tester", target: "alpha", branch: $"t3/demo-{item:N}"[..20]);
        await WorkReports.Report(fixture.Source, s.House, item, claim.Claimed!.Id, await Rev(item), "check", new JsonObject
        {
            ["outcome"] = "DEMO needs a phone.",
            ["check"] = new JsonObject { ["owner"] = owner, ["action"] = "Open the page on a phone.", ["reason"] = "No phone here.", ["resumes"] = "The lead verifies." },
        }, $"t3/demo-{item:N}"[..20]);
    }

    [PostgresFact] public async Task Act_PickupVerb_IsAnUnknownVerbNow()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        Assert.Equal("A team write's verb is answer, dispatch, handoff, pool, limit, rules, close, status, note, grill, charter, package.", await TeamRefused(s, "pickup", new { mode = "paused" }));
    }

    [PostgresFact] public async Task Configure_PageSettings_OnAndOff_Logged()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        Assert.False((await s.Store.Settings(c.Id, default))!.PageSettings);
        // On while dispatch is on: page settings change no board or brief, so no pause is needed.
        await PageSettings(s, c, true);
        Assert.True((await s.Store.Settings(c.Id, default))!.PageSettings);
        Assert.Equal("true", await MemoryRows.Scalar(fixture.Source, "SELECT detail->>'pageSettings' FROM dispatch_log WHERE event='configured' ORDER BY id DESC LIMIT 1"));
        await PageSettings(s, c, false);
        Assert.False((await s.Store.Settings(c.Id, default))!.PageSettings);
        Assert.Equal("false", await MemoryRows.Scalar(fixture.Source, "SELECT detail->>'pageSettings' FROM dispatch_log WHERE event='configured' ORDER BY id DESC LIMIT 1"));
        // Its board still needs a pause.
        Assert.Contains("Pause dispatch", await Refused(() => s.Store.Configure(s.App, c.Id, Guid.NewGuid(), null, false, null, default)));
    }

    // The command the NOTICE and the refusal name, exactly as they write it, with and without --connection, while
    // dispatch is on: it turns page settings on or off and changes nothing else of the T3's row (board, writes, brief,
    // orchestrator, mode, rules, pool).
    [PostgresFact] public async Task Configure_PageSettingsCommand_ChangesNothingElse()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        await s.Store.SetMode(await Operator(), c.Id, DispatchSettings.Paused, "DEMO", default);
        var brief = Path.Combine(root, "brief.txt");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(brief, "DEMO: keep the garden tidy.");
        Assert.Equal(0, (await Command("", "configure", "--connection", c.Id.ToString("D"), "--brief-file", brief, "--writes", "setDispatch,handoffDispatch")).Code);
        await s.Store.SetMode(await Operator(), c.Id, DispatchSettings.On, "DEMO", default);
        const string Row = "SELECT jsonb_build_object('board',board,'writes',grant_writes,'brief',brief,'orchestrator',orchestrator,'mode',mode,'rules',project_rules,'pool',model_pool)::text FROM dispatch_settings WHERE connection_id=@c";
        var before = await MemoryRows.Scalar(fixture.Source, Row, ("c", c.Id));
        var on = await Command("", "configure", "--page-settings", "on");
        Assert.True(on.Code == 0, on.Text);
        Assert.True((await s.Store.Settings(c.Id, default))!.PageSettings);
        Assert.Equal(before, await MemoryRows.Scalar(fixture.Source, Row, ("c", c.Id)));
        var off = await Command("", "configure", "--connection", c.Id.ToString("D"), "--page-settings", "off");
        Assert.True(off.Code == 0, off.Text);
        Assert.False((await s.Store.Settings(c.Id, default))!.PageSettings);
        Assert.Equal(before, await MemoryRows.Scalar(fixture.Source, Row, ("c", c.Id)));
        Assert.Equal((1, "--page-settings is on or off."), ((await Command("", "configure", "--page-settings", "yes")).Code,
            (await Command("", "configure", "--page-settings", "yes")).Text.Trim()));
        // The board and the brief still need a T3 named and dispatch paused.
        Assert.Contains("Name the T3: --connection <id>.", (await Command("", "configure", "--board", Guid.NewGuid().ToString("D"))).Text);
    }

    // The replace's answer lists each escalation it moved, beside the count.
    [PostgresFact, Trait("Dispatch", "ProjectLead")] public async Task Replace_AnswerListsEachEscalationItMoved()
    {
        var (s, _, _, l1, l2, l3) = await ThreeLeads();
        var escalation = Guid.NewGuid();
        await s.Dispatch.Decide(escalation, l2.Thread, EscalateChoice(l2.Id, "conflict", l3.Id, "DEMO the same migration number."), default);
        await Pass(s);
        var replaced = await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, new JsonObject
        {
            ["project"] = Demo, ["op"] = "appoint", ["replaces"] = l1.Id.ToString("D"), ["title"] = "DEMO lead four", ["baseRef"] = "main", ["reason"] = "DEMO gone.",
        }, default);
        Assert.Equal(1, (int?)replaced["escalationsMoved"]);
        Assert.Equal([escalation.ToString("D")], replaced["escalations"]!.AsArray().Select(e => (string)e!).ToArray());
    }

    // The orchestrator's settle of a conflict across projects tells the leads it names, the other project's included, and
    // wakes no lead it does not name.
    [PostgresFact, Trait("Dispatch", "ProjectLead")] public async Task OrchestratorSettle_WakesOnlyTheLeadsItNames()
    {
        var (s, t3, _, l1, l2, l3) = await ThreeLeads(other: true);
        t3.Threads[FakeT3.Unmapped].Model = "model-one";
        await s.Runtime.ObserveAll(default);
        var (code, text, _) = await HandAppoint(s, FakeT3.Unmapped, project: Other);
        Assert.True(code == 0, text);
        var lo = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT id FROM dispatch_leads WHERE thread=@t", ("t", FakeT3.Unmapped)))!;
        var decision = Guid.NewGuid();
        await s.Dispatch.Decide(decision, l2.Thread, EscalateChoice(l2.Id, "conflict", lo, "DEMO both projects change the shared schema."), default);
        await Pass(s);
        var before = (l1: t3.Threads[l1.Thread].Items.Count, l3: t3.Threads[l3.Thread].Items.Count);
        await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, SettleChoice(null, decision, "DEMO the agent-demo change lands first.", l2.Id, lo), default);
        var settled = (await Escalations()).Where(e => e.Event == "settled").ToArray();
        Assert.Equal(new Guid?[] { l2.Id, lo }.Order(), settled.Select(e => e.Lead).Order());
        await ElapseWakeInterval(FakeT3.Unmapped);
        await Pass(s);
        Assert.Contains(t3.Threads[FakeT3.Unmapped].Items, m => m.Text.Contains("settled", StringComparison.OrdinalIgnoreCase));
        Assert.Equal((before.l1, before.l3), (t3.Threads[l1.Thread].Items.Count, t3.Threads[l3.Thread].Items.Count));
    }

    // Every engine check (a receipt of source engine) is the ship check: in the migrated schema the only function whose
    // source inserts one is work_report, and that check's action begins "Merge and deploy" (docs/dev/work-layer.md). A
    // person's change on Projects (migration 112) writes an engine receipt too, of kind receipt: it supersedes the checks
    // open on its ticket and is no check itself; and it raises a closed ship check again, copied with the closed check's own
    // source and words, on another ticket of its lane, which is still the ship check.
    [PostgresFact] public async Task EngineChecks_AreOnlyShipChecks()
    {
        var writers = new List<(string Name, string Source)>();
        await using (var cmd = fixture.Source.CreateCommand("""
            SELECT proname::text,prosrc FROM pg_proc WHERE pronamespace=current_schema()::regnamespace AND prosrc ~* 'insert\s+into\s+work_receipts'
            """))
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync()) writers.Add((r.GetString(0), r.GetString(1)));
        var engine = writers.Where(w => System.Text.RegularExpressions.Regex.IsMatch(w.Source, @"'engine'")).Select(w => w.Name).ToArray();
        Assert.Equal(["work_owner_state_end", "work_report"], engine.Order(StringComparer.Ordinal).ToArray());
        Assert.Matches(@"VALUES\(gen_random_uuid\(\),p_ticket,'receipt',", writers.Single(w => w.Name == "work_owner_state_end").Source);
        Assert.Contains("q.claimed_at,p_principal,'app',p_client,q.source", writers.Single(w => w.Name == "work_owner_state_end").Source);
        var body = writers.Single(w => w.Name == "work_report").Source;
        Assert.Contains("'Merge and deploy", body);
        // No other function writes an engine receipt: the outside check took its own source (108).
        Assert.Contains(writers, w => w.Name == "work_outside_closing" && w.Source.Contains("'outside')"));
    }

    // Every dispatch event name the log's check allows has Rhythm's own words on the timeline, as an event, a decision
    // and a notice; none is shown by its raw name.
    [PostgresFact] public async Task Timeline_EveryEventTheLogAllows_HasRhythmsWords()
    {
        var check = (string)(await MemoryRows.Scalar(fixture.Source,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check'"))!;
        var names = System.Text.RegularExpressions.Regex.Matches(check, "'([a-z_]+)'").Select(m => m.Groups[1].Value).Distinct().ToArray();
        Assert.Contains("project_lead", names);
        Assert.True(names.Length > 40, string.Join(",", names));
        foreach (var name in names)
            foreach (var text in new[] { AgentTeam.EventWords(name, "paused", null).Text, AgentTeam.DecisionWords(name), AgentTeam.NoticeWords(name, "lead").Text,
                AgentTeam.NoticeWords(name, "orchestrator").Text })
            {
                Assert.NotEqual(name, text);
                if (name.Contains('_')) Assert.DoesNotContain(name, text);
                Assert.NotEqual("A dispatch event", text);
            }
        // Through the feed: a project lead appointed shows in Rhythm's words.
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        await MemoryRows.Run(fixture.Source, "INSERT INTO dispatch_log(event,mode,connection_id) VALUES('project_lead','on',@c)", ("c", c.Id));
        var timeline = (await TeamFeed(s))["timeline"]!.AsArray();
        Assert.Contains(timeline, e => (string?)e!["text"] == "A project lead appointed");
        Assert.DoesNotContain(timeline, e => ((string?)e!["text"])!.Contains("project_lead"));
    }

    // The rename message of 106 is never sent now: one left, to a thread still there or gone, is closed by the next pass.
    [PostgresFact] public async Task UpgradeNotice_IsNeverSentNow_AndIsClosed()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, _, lead) = await Handed(s, board, "Fix the shed roof.");
        var leadId = (await LeadOf(item))!.Value;
        var notice = (await s.Store.Notice(c.Id, "upgrade", null, "lead", leadId, null, null, $"upgrade:106:{leadId}", default))!.Value;
        var said = t3.Threads[lead].Items.Count;
        await Pass(s);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE id=@n AND closed_at IS NOT NULL AND told_at IS NULL", ("n", notice)));
        Assert.DoesNotContain(t3.Threads[lead].Items.Skip(said), m => m.Text.Contains("dispatch changed"));
    }
}
