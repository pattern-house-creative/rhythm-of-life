using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Cli;
using Knowledge.Connectors;
using Knowledge.Relationships;

namespace Knowledge.Tests;

// Projects' Grill it (docs/dev/agent-team.md, Projects; migration 114), through the starter page's declared write with
// Allow edits on, as the page sends it: a ticket no agent works and nobody approved gets a T3 session in the project
// mapped to its project, whose first message is the install's prompt with the ticket's id put in, on the model a lead of
// that project would get, tied to the ticket (the sessions feed shows it on the ticket, Needs you shows its question with
// the ticket); a second press answers with that session; a lost answer is retried once under the same request id and
// never launches twice; a ticket an agent works or that is approved for dispatch (until its Good to go is undone), a login
// that is not the app's, an install without a prompt and a pool out of usage are refused in the words the card shows.
// After each change two more passes with a fresh observation move nothing else. Every project, ticket, prompt and model
// is made up.
public sealed partial class DispatchTests
{
    const string GrillWords = "DEMO grill: read ticket {ticket} with get, then ask me about it one question at a time with your question tool.";

    static string Prompted(Guid ticket) => GrillWords.Replace("{ticket}", ticket.ToString("D"));

    static JsonObject? GrillOf(JsonObject card) => card["work"]!["grill"] as JsonObject;

    async Task<JsonObject> Portfolio(DashboardFeeds feeds, Stack s, (Guid Id, int Version) page) =>
        (await feeds.Read(s.App, StarterWorkspace.Draft("projects").Feeds, false, default, page.Id))["feeds"]!["portfolio"]!.AsObject();

    async Task<string> GrillRefused(DashboardWriter writer, Stack s, (Guid Id, int Version) page, object change) =>
        (await Assert.ThrowsAsync<DashboardWriteRefused>(() => Send(writer, s, page, "grill", change))).Message;

    async Task SetGrill(string? prompt)
    {
        var (code, text) = prompt is null ? await Command("", "configure", "--no-grill-prompt") : await Command("", "configure", "--grill-prompt", prompt);
        Assert.True(code == 0, text);
    }

    // What a grill must not move: the ticket (its state and revision), approvals, claims, dispatch's log and leads.
    async Task<string> Untouched(Guid ticket) => $"{await States(ticket)} " + string.Join(",", await Count("SELECT count(*) FROM work_approvals"),
        await Count("SELECT count(*) FROM memory_work_claims WHERE expires_at>now()"), await Count("SELECT count(*) FROM dispatch_log"),
        await Count("SELECT count(*) FROM dispatch_leads"), await Count("SELECT count(*) FROM memory_events WHERE memory_id=@t", ("t", ticket)));

    [PostgresFact] public async Task Grill_StartsASessionOnTheTicket_WithTheInstallsPrompt_OnALeadsModel_AndNothingElseMoves()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        var ticket = await Work(s, "Plan the garden path.");
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");

        // No prompt saved: the projects feed says why, no card offers Grill, and the write is refused in the same words.
        var setUp = (await Portfolio(feeds, s, page))["grill"]!;
        Assert.Equal((false, "Grill isn't set up on this install: rhythm dispatch configure --grill-prompt \"<text with {ticket}>\""),
            ((bool)setUp["ok"]!, (string?)setUp["reason"]));
        Assert.Null(GrillOf(await Card(feeds, s, page, ticket)));
        Assert.Equal((string?)setUp["reason"], await GrillRefused(writer, s, page, new { work = ticket, request = Guid.NewGuid() }));
        Assert.Empty(t3.Launches);

        // The operator saves the prompt on the host: Grill is offered on the Ready card.
        await SetGrill(GrillWords);
        Assert.True((bool)(await Portfolio(feeds, s, page))["grill"]!["ok"]!);
        var grill = GrillOf(await Card(feeds, s, page, ticket))!;
        Assert.True((bool)grill["ok"]!);
        Assert.Null(grill["reason"]);
        Assert.Null(grill["session"]);
        var before = await Untouched(ticket);
        var moved = await Moved();

        var request = Guid.NewGuid();
        var answer = await Send(writer, s, page, "grill", new { work = ticket, request });
        Assert.Equal(("grill", "confirmed"), ((string?)answer["action"]!["verb"], (string?)answer["action"]!["state"]));
        Assert.Equal("Grill started in T3 on alpha: its questions show under Needs you on Agent Team.", (string?)answer["summary"]);
        // One launch, in the mapped project, its first message the prompt with the ticket's id, on the pool's first target
        // a lead may use (alpha, at its own effort) and at the mode a lead of the project asks for.
        var launched = Assert.Single(t3.Launches);
        Assert.Equal((FakeT3.MappedProject, Prompted(ticket), "Grill: DEMO: Plan the garden path.", request.ToString("D"), "full-access"),
            ((string)launched["projectId"]!, (string)launched["message"]!, (string)launched["title"]!, (string)launched["clientRequestId"]!, (string?)launched["runtimeMode"]));
        Assert.Equal(("acct-a", "model-one"), ((string)launched["modelSelection"]!["instanceId"]!, (string)launched["modelSelection"]!["model"]!));
        // In a new worktree of its own, from the project checkout's HEAD (no lead of the project names a base yet).
        Assert.Equal("""{"type":"worktree","baseRef":"HEAD","startFromOrigin":false}""", launched["workspaceStrategy"]!.ToJsonString());
        var thread = (string)answer["action"]!["thread"]!;
        // Recorded as a person's launch from this page, with the ticket as its work item, and as the ticket's grill.
        Assert.Equal($"launch|{ticket:D}|{page.Id:D}|confirmed", await MemoryRows.Scalar(fixture.Source,
            "SELECT verb||'|'||work_id||'|'||dashboard_id||'|'||state FROM agent_actions WHERE id=@r", ("r", request)));
        Assert.Equal(ticket, await MemoryRows.Scalar(fixture.Source, "SELECT ticket FROM work_grills WHERE request=@r", ("r", request)));

        // Once observed, the sessions feed shows the session on the ticket, and the card says a grill is running.
        await s.Runtime.ObserveAll(default);
        var sessions = (await feeds.Read(s.App, [new DashboardFeed("sessions", "sessions", null!)], false, default))["feeds"]!["sessions"]!["sessions"]!.AsArray();
        var session = sessions.Single(x => (string?)x!["thread"] == thread)!;
        Assert.Equal((ticket.ToString(), "launch"), ((string?)session["work"]![0]!["id"], (string?)session["work"]![0]!["source"]));
        grill = GrillOf(await Card(feeds, s, page, ticket))!;
        Assert.Equal((false, "A grill session is running on this ticket: its questions show under Needs you on Agent Team.", "running", thread),
            ((bool)grill["ok"]!, (string?)grill["reason"], (string?)grill["session"]!["state"], (string?)grill["session"]!["thread"]));
        // An AI client's login reads the same session, with the words its own press is refused with.
        var asAgent = (await feeds.Read(s.House, StarterWorkspace.Draft("projects").Feeds, false, default, page.Id))["feeds"]!["work"]!["memories"]!.AsArray()
            .Single(m => (string?)m!["id"] == ticket.ToString())!["work"]!["grill"]!;
        Assert.Equal((false, AgentTeam.GrillAppOnly, "running", thread),
            ((bool)asAgent["ok"]!, (string?)asAgent["reason"], (string?)asAgent["session"]!["state"], (string?)asAgent["session"]!["thread"]));

        // A second press, a new request id: answered with that session, nothing launched. The same request again: from its record.
        var second = await Send(writer, s, page, "grill", new { work = ticket, request = Guid.NewGuid() });
        Assert.Equal(("unchanged", request.ToString("D"), thread), ((string?)second["action"]!["state"], (string?)second["action"]!["request"], (string?)second["action"]!["thread"]));
        Assert.Equal("A grill session is running on this ticket: its questions show under Needs you on Agent Team.", (string?)second["summary"]);
        Assert.Equal("confirmed", (string?)(await Send(writer, s, page, "grill", new { work = ticket, request }))["action"]!["state"]);
        Assert.Single(t3.Launches);

        // Its question: listed under Needs you with its ticket and project, and answered from there.
        t3.Ask(thread, "req-demo-grill", FakeT3.Item("DEMO which side of the lawn?", ("The sunny side", null, null), ("The shady side", null, null)));
        await s.Runtime.ObserveAll(default);
        var question = (await TeamFeed(s))["questions"]!.AsArray().Single(q => (string?)q!["thread"] == thread)!;
        Assert.Equal(("session", ticket.ToString("D"), Demo, true, 1), ((string?)question["role"], (string?)question["work"], (string?)question["project"],
            (bool)question["answerable"]!, question["items"]!.AsArray().Count));
        Assert.Equal("running", (string?)GrillOf(await Card(feeds, s, page, ticket))!["session"]!["state"]);
        // Answered from Agent Team's own page, through its declared answer write.
        var agents = await Starter(s, "agents");
        await Confirmed(writer, s, agents, "answer", new { connection = c.Id.ToString("D"), thread, question = "req-demo-grill",
            answers = new object[] { new { choice = 0 } }, request = Guid.NewGuid() });

        // Nothing else moved: the ticket, its approvals and claims, dispatch's log and leads; and two more passes move
        // nothing either (no notice, no relaunch, no move).
        Assert.Equal(before, await Untouched(ticket));
        await TwoMorePasses(s, moved);
        Assert.Equal(before, await Untouched(ticket));
        Assert.Single(t3.Launches);

        // Its session ends: Grill is offered again.
        Finish(t3, thread);
        await s.Runtime.ObserveAll(default);
        Assert.True((bool)GrillOf(await Card(feeds, s, page, ticket))!["ok"]!);
    }

    [PostgresFact] public async Task Grill_OnATicketAnAgentWorks_OrOutOfUsage_IsRefusedInTheCardsWords_AndOnlyTheAppsLoginGrills()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        await SetGrill(GrillWords);
        var store = new MemoryStore(fixture.Source);
        // Handed to its lead: approved, and the project's lead took it.
        var handed = await Work(s, "Lay the stepping stones.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{handed}");
        await Appoint(s, Demo);
        await s.Dispatch.Tick(default);
        Assert.NotNull(await LeadOf(handed));
        // Active, under a session's claim.
        var active = await Work(s, "Edge the lawn.");
        await store.ClaimWork(s.House, active, null, "DEMO session - claude-code", await Rev(active), MemoryLogins.Mcp, default, "demo-edge");
        // A live claim on a ticket still in Backlog (a person moved it back by hand).
        var claimed = await Work(s, "Trim the hedge.");
        await store.ClaimWork(s.House, claimed, null, "Outside/3f9a12c0 - Claude Code", await Rev(claimed), MemoryLogins.Mcp, default, "demo-hedge");
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work SET state='backlog' WHERE memory_id=@t", ("t", claimed));
        // A Backlog ticket no agent works.
        var free = await Work(s, "Plant the bulbs.", state: "backlog");
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var words = new Dictionary<Guid, string>
        {
            [handed] = "Dispatch handed this ticket to a lead: Grill is for a ticket no agent works.",
            [active] = "Grill is for a ticket in Backlog or Ready, and this one is Active.",
            [claimed] = "Outside/3f9a12c0 - Claude Code holds this ticket now: Grill is for a ticket no agent works.",
        };
        // A card in Backlog or Ready says why; one in Active says nothing of Grill; the write is refused in the same words.
        Assert.Equal((false, words[handed]), ((bool)GrillOf(await Card(feeds, s, page, handed))!["ok"]!, (string?)GrillOf(await Card(feeds, s, page, handed))!["reason"]));
        Assert.Equal((false, words[claimed]), ((bool)GrillOf(await Card(feeds, s, page, claimed))!["ok"]!, (string?)GrillOf(await Card(feeds, s, page, claimed))!["reason"]));
        Assert.Null(GrillOf(await Card(feeds, s, page, active)));
        Assert.True((bool)GrillOf(await Card(feeds, s, page, free))!["ok"]!);
        var all = new[] { handed, active, claimed, free };
        var before = await States(all);
        var moved = await Moved();
        var launches = t3.Launches.Count;
        foreach (var (item, why) in words)
            Assert.Equal(why, await GrillRefused(writer, s, page, new { work = item, request = Guid.NewGuid() }));
        // A login that is not the app's (an AI client's), through the same write: refused, whatever the ticket. Its read of
        // the page says so too: the projects feed's grill and every Backlog or Ready card, in the write's words.
        Assert.Equal("A person starts a grill session from the app.",
            await TeamRefused(s, "grill", new { work = free, request = Guid.NewGuid() }, s.House));
        var read = await feeds.Read(s.House, StarterWorkspace.Draft("projects").Feeds, false, default, page.Id);
        Assert.Equal((false, AgentTeam.GrillAppOnly), ((bool)read["feeds"]!["portfolio"]!["grill"]!["ok"]!, (string?)read["feeds"]!["portfolio"]!["grill"]!["reason"]));
        var cards = read["feeds"]!["work"]!["memories"]!.AsArray().ToDictionary(m => Guid.Parse((string)m!["id"]!), m => m!["work"]!["grill"] as JsonObject);
        foreach (var item in new[] { handed, claimed, free })
            Assert.Equal((item, false, AgentTeam.GrillAppOnly, (JsonNode?)null), (item, (bool)cards[item]!["ok"]!, (string?)cards[item]!["reason"], cards[item]!["session"]));
        Assert.Null(cards[active]);
        // No request id: refused before anything is read.
        Assert.StartsWith("request is this action's own id", await GrillRefused(writer, s, page, new { work = free }));

        // Nothing launched, nothing recorded, nothing moved; and two more passes move nothing else.
        Assert.Equal(launches, t3.Launches.Count);
        Assert.Equal(0L, await Count("SELECT count(*) FROM work_grills"));
        Assert.Equal(before, await States(all));
        await TwoMorePasses(s, moved);
        Assert.Equal(before, await States(all));
        Assert.Equal(launches, t3.Launches.Count);

        // Every model a lead of the project may use is out of usage: the card says until when, and the write waits too.
        var models = new ModelStore(fixture.Source);
        var until = DateTimeOffset.UtcNow.AddHours(2);
        foreach (var (instance, model) in new[] { ("acct-a", "model-one"), ("acct-b", "model-two"), ("acct-c", "model-one") })
            await models.Limit(c.Id, instance, model, null, until, "owner", 0, null, null, "owner", s.App, default);
        var limited = (string?)GrillOf(await Card(feeds, s, page, free))!["reason"];
        Assert.StartsWith("Every model a lead of this project may use is out of usage until ", limited);
        Assert.EndsWith(": Grill waits for one.", limited);
        Assert.Equal(limited, await GrillRefused(writer, s, page, new { work = free, request = Guid.NewGuid() }));
        Assert.Equal(launches, t3.Launches.Count);
        Assert.Equal(0L, await Count("SELECT count(*) FROM work_grills"));
        Assert.Equal(before, await States(all));
    }

    [PostgresFact] public async Task Grill_WhoseAnswerWasLost_AnswersWithItsLaunch_AndIsRetriedOnce_NeverStartingTwo()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        await SetGrill(GrillWords);
        var ticket = await Work(s, "Mend the gate.");
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var before = await Untouched(ticket);
        var moved = await Moved();
        // T3 starts the session, and its answer is lost.
        t3.DropNextAnswer = true;
        var request = Guid.NewGuid();
        var lost = await Send(writer, s, page, "grill", new { work = ticket, request });
        Assert.Equal("unknown", (string?)lost["action"]!["state"]);
        Assert.Equal(1, t3.Count("t3_thread_launch"));
        var grill = GrillOf(await Card(feeds, s, page, ticket))!;
        Assert.Equal((false, "unknown", request.ToString("D")), ((bool)grill["ok"]!, (string?)grill["session"]!["state"], (string?)grill["session"]!["request"]));
        Assert.StartsWith("T3's answer to this ticket's grill was lost", (string?)grill["reason"]);
        // Another press: answered with that launch; nothing sent.
        var other = await Send(writer, s, page, "grill", new { work = ticket, request = Guid.NewGuid() });
        Assert.Equal(("unchanged", request.ToString("D")), ((string?)other["action"]!["state"], (string?)other["action"]!["request"]));
        Assert.Equal(1, t3.Count("t3_thread_launch"));
        // The page's retry: the same request id, under the same sign-in, exactly as sent; T3 answers with the session it
        // started, and nothing starts twice.
        var retried = await Send(writer, s, page, "grill", new { work = ticket, request, retry = true });
        Assert.Equal("confirmed", (string?)retried["action"]!["state"]);
        Assert.Equal(1, t3.Count("t3_thread_launch"));
        Assert.Single(t3.Launches);
        Assert.Equal((string)t3.Launches[0]["clientRequestId"]!, request.ToString("D"));
        await s.Runtime.ObserveAll(default);
        Assert.Equal("running", (string?)GrillOf(await Card(feeds, s, page, ticket))!["session"]!["state"]);
        Assert.Equal(before, await Untouched(ticket));
        await TwoMorePasses(s, moved);
        Assert.Equal(before, await Untouched(ticket));
        Assert.Equal(1, t3.Count("t3_thread_launch"));
    }

    // An approval in force not yet handed to a lead (dispatch paused) stops Grill too: the ticket is about to be worked. Undo
    // its Good to go, and Grill starts.
    [PostgresFact] public async Task Grill_OnAnApprovedTicket_WaitsForItsGoodToGoToBeUndone_ThenStarts()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3, mode: DispatchSettings.Paused);
        await SetGrill(GrillWords);
        var ticket = await Work(s, "Prune the roses.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{ticket}");
        Assert.Equal(1L, await Count("SELECT count(*) FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL AND handed_at IS NULL", ("t", ticket)));
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        const string Approved = "This ticket is approved for dispatch: Undo its Good to go to grill it first.";
        var grill = GrillOf(await Card(feeds, s, page, ticket))!;
        Assert.Equal((false, Approved), ((bool)grill["ok"]!, (string?)grill["reason"]));
        var before = await Untouched(ticket);
        var moved = await Moved();
        Assert.Equal(Approved, await GrillRefused(writer, s, page, new { work = ticket, request = Guid.NewGuid() }));
        Assert.Empty(t3.Launches);
        Assert.Equal(0L, await Count("SELECT count(*) FROM work_grills"));
        Assert.Equal(before, await Untouched(ticket));
        await TwoMorePasses(s, moved);
        Assert.Equal(before, await Untouched(ticket));
        Assert.Empty(t3.Launches);

        // Undo its Good to go: Grill is offered, and starts.
        await Receipt(s, board, $"dispatch/1 {Demo} -{ticket}");
        Assert.Equal(0L, await Count("SELECT count(*) FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL", ("t", ticket)));
        Assert.True((bool)GrillOf(await Card(feeds, s, page, ticket))!["ok"]!);
        Assert.Equal("confirmed", (string?)(await Send(writer, s, page, "grill", new { work = ticket, request = Guid.NewGuid() }))["action"]!["state"]);
        Assert.Single(t3.Launches);
        Assert.Equal(Prompted(ticket), (string)t3.Launches[0]["message"]!);
        moved = await Moved();
        var after = await Untouched(ticket);
        await TwoMorePasses(s, moved);
        Assert.Equal(after, await Untouched(ticket));
        Assert.Single(t3.Launches);
    }

    // The operator's command, with and without --connection, while dispatch is on: the prompt alone changes nothing else of
    // the T3's row; it names the ticket with {ticket}; the log records that one is set, never its words.
    [PostgresFact] public async Task Configure_GrillPrompt_SetFromTheHost_ChangesNothingElse()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        const string Row = "SELECT jsonb_build_object('board',board,'writes',grant_writes,'brief',brief,'orchestrator',orchestrator,'mode',mode,'rules',project_rules,'pool',model_pool,'page',page_settings)::text FROM dispatch_settings WHERE connection_id=@c";
        var before = await MemoryRows.Scalar(fixture.Source, Row, ("c", c.Id));
        var set = await Command("", "configure", "--grill-prompt", GrillWords);
        Assert.True(set.Code == 0, set.Text);
        Assert.Contains("grill prompt set", set.Text);
        Assert.Equal(GrillWords, (await s.Store.Settings(c.Id, default))!.GrillPrompt);
        Assert.Equal(before, await MemoryRows.Scalar(fixture.Source, Row, ("c", c.Id)));
        var logged = (string)(await MemoryRows.Scalar(fixture.Source, "SELECT detail::text FROM dispatch_log WHERE event='configured' ORDER BY id DESC LIMIT 1"))!;
        Assert.Contains("\"grillPrompt\": true", logged);
        Assert.DoesNotContain("DEMO grill", logged);
        // From a file, its line ends kept as \n.
        var file = Path.Combine(root, "grill.txt");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(file, "DEMO first line about {ticket}.\r\nDEMO second line.\r\n");
        Assert.Equal(0, (await Command("", "configure", "--connection", c.Id.ToString("D"), "--grill-prompt-file", file)).Code);
        Assert.Equal("DEMO first line about {ticket}.\nDEMO second line.", (await s.Store.Settings(c.Id, default))!.GrillPrompt);
        // Without {ticket}, or too long: refused, and nothing changes.
        Assert.Equal((1, "A grill prompt names the ticket with {ticket}, where its id goes."),
            ((await Command("", "configure", "--grill-prompt", "DEMO ask me things.")).Code, (await Command("", "configure", "--grill-prompt", "DEMO ask me things.")).Text.Trim()));
        Assert.Contains("A grill prompt is 1-4000 characters of text.", (await Command("", "configure", "--grill-prompt", "{ticket}" + new string('x', 4000))).Text);
        Assert.Equal("DEMO first line about {ticket}.\nDEMO second line.", (await s.Store.Settings(c.Id, default))!.GrillPrompt);
        // Cleared.
        var off = await Command("", "configure", "--no-grill-prompt");
        Assert.True(off.Code == 0, off.Text);
        Assert.Null((await s.Store.Settings(c.Id, default))!.GrillPrompt);
        Assert.Contains("grill prompt none", off.Text);
        Assert.Equal("false", await MemoryRows.Scalar(fixture.Source, "SELECT detail->>'grillPrompt' FROM dispatch_log WHERE event='configured' ORDER BY id DESC LIMIT 1"));
        Assert.Equal(before, await MemoryRows.Scalar(fixture.Source, Row, ("c", c.Id)));
        // The column refuses a prompt that names no ticket, whoever writes it.
        await Assert.ThrowsAnyAsync<Exception>(() => MemoryRows.Run(fixture.Source,
            "UPDATE dispatch_settings SET grill_prompt='DEMO no ticket here' WHERE connection_id=@c", ("c", c.Id)));
    }

    // A Good to go given while a grill of the ticket runs (from a stale page, or the board itself): recorded, but dispatch
    // leaves the ticket alone until the grill ends (dispatch_ineligible: grilled), and the card still shows the grill
    // running; once its session ends, the next pass hands the ticket to the project's lead.
    [PostgresFact] public async Task Grill_Live_KeepsAGoodToGoWaiting_AndDispatchLeavesTheTicketAlone_UntilItEnds()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await SetGrill(GrillWords);
        // The project's lead, working another ticket.
        var other = await Work(s, "Edge the lawn.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{other}");
        await Appoint(s, Demo);
        await s.Dispatch.Tick(default);
        Assert.NotNull(await LeadOf(other));
        var ticket = await Work(s, "Plan the garden path.");
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var answer = await Send(writer, s, page, "grill", new { work = ticket, request = Guid.NewGuid() });
        var thread = (string)answer["action"]!["thread"]!;
        await s.Runtime.ObserveAll(default);
        await Receipt(s, board, $"dispatch/1 {Demo} +{ticket}");
        Assert.Equal(1L, await InForce(ticket));
        Assert.Equal("grilled", await MemoryRows.Scalar(fixture.Source, "SELECT dispatch_ineligible(@i)", ("i", ticket)));
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        Assert.Null(await LeadOf(ticket));
        // The grill running is what the card shows, approved or not.
        Assert.Equal("running", (string?)GrillOf(await Card(feeds, s, page, ticket))!["session"]!["state"]);
        // The grill ends: the next pass hands it to the lead.
        Finish(t3, thread);
        await Pass(s);
        Assert.NotNull(await LeadOf(ticket));
    }

    // A Ready ticket of a type the project approves in advance is not auto-approved while a grill of it runs; once the grill
    // ends, it is.
    [PostgresFact] public async Task Grill_Live_KeepsAutoApprovalOffTheTicket_UntilItEnds()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        await SetGrill(GrillWords);
        await WorkReports.Rules(fixture.Source, Demo, false, "task");
        var ticket = await Work(s, "Plan the garden path.");
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var answer = await Send(writer, s, page, "grill", new { work = ticket, request = Guid.NewGuid() });
        var thread = (string)answer["action"]!["thread"]!;
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        Assert.Equal(0L, await InForce(ticket));
        Finish(t3, thread);
        await Pass(s);
        Assert.Equal(1L, await InForce(ticket));
    }

    // The grill reads its refusal again with the ticket locked, in the same step that records it with its launch: an
    // approval that lands while the person presses Grill it (here, while the grill waits on the ticket's lock) wins, the
    // grill is refused in the card's words, and nothing is recorded, so no open launch is left to block a later grill: once
    // the approval is withdrawn, Grill it starts at once. The grill waits inside work_grill_hold (migration 115), the
    // checked function that takes the lock.
    [PostgresFact] public async Task Grill_ReadsItsRefusalAgainUnderTheTicketsLock_AndLeavesNoLaunchWhenRefused()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        await SetGrill(GrillWords);
        var ticket = await Work(s, "Plan the garden path.");
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        await using var c = await fixture.Source.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        await using (var hold = new Npgsql.NpgsqlCommand("SELECT 1 FROM memories WHERE id=@t FOR UPDATE", c, tx))
        {
            hold.Parameters.AddWithValue("t", ticket);
            await hold.ExecuteScalarAsync();
        }
        var request = Guid.NewGuid();
        var pressed = Send(writer, s, page, "grill", new { work = ticket, request });
        const string Waiting = "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type='Lock' AND query LIKE '%work_grill_hold($1)%'";
        for (var i = 0; i < 200 && await Count(Waiting) == 0; i++) await Task.Delay(50);
        Assert.Equal(1L, await Count(Waiting));
        await using (var approve = new Npgsql.NpgsqlCommand("""
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_at)
            SELECT m.id,m.project_id,gen_random_uuid(),'standing',m.revision,clock_timestamp() FROM memories m WHERE m.id=@t
            """, c, tx))
        {
            approve.Parameters.AddWithValue("t", ticket);
            await approve.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
        Assert.Equal("This ticket is approved for dispatch: Undo its Good to go to grill it first.",
            (await Assert.ThrowsAsync<DashboardWriteRefused>(() => pressed)).Message);
        Assert.Equal((0L, 0L), (await Count("SELECT count(*) FROM agent_actions WHERE id=@r", ("r", request)), await Count("SELECT count(*) FROM work_grills")));
        Assert.Empty(t3.Launches);
        await MemoryRows.Run(fixture.Source, "UPDATE work_approvals SET withdrawn_at=clock_timestamp(),withdrawn_how='rule' WHERE ticket=@t", ("t", ticket));
        Assert.Equal("confirmed", (string?)(await Send(writer, s, page, "grill", new { work = ticket, request = Guid.NewGuid() }))["action"]!["state"]);
        Assert.Single(t3.Launches);
    }
}
