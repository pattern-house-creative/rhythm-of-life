using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// Public release calls (docs/dev/work-layer.md, Public release calls; docs/dev/dispatch.md, Release calls backstop;
// migration 149): a project opts in with one line of its one Decisions note; there a code ticket (its own
// Completion checks v1 lines name private-main) needs exactly one call (a tag: ready, private or pending; shipped counts)
// before it is Done. An agent's Done waits for the tag, a lead's verification carries the call in its checks and sets it, the
// owner picks it inline from Projects, and supervision raises a missed one with the project lead a batch at a time. Every
// other ticket, and every project that has not opted in, is untouched. Every project, ticket and thread is made up.
public sealed partial class DispatchTests
{
    const string CodeLine = "\nCompletion checks v1: private-main";
    const string OptedIn = "DEMO decisions of the garden.\nPublic release calls v1: on";

    // A Household project of its own, so no other test's tickets or notes are in it.
    async Task<string> CallsProject()
    {
        var slug = "calls-" + Guid.NewGuid().ToString("N")[..8];
        await MemoryRows.Run(fixture.Source, "INSERT INTO memory_projects(id,subject_id,slug,name) VALUES(gen_random_uuid(),'household',@s,@s)", ("s", slug));
        return slug;
    }

    // The project's Decisions slot emptied, then one note canonical in it.
    async Task<Guid> CallsNote(Stack s, string words, string project = Demo)
    {
        await NoCallsNote(project);
        return await MoreCallsNote(s, words, project);
    }

    // A note put in the slot beside whatever is there.
    async Task<Guid> MoreCallsNote(Stack s, string words, string project = Demo)
    {
        var made = await new MemoryStore(fixture.Source).Create(s.House, new(words, Project: project), MemoryLogins.Mcp, default);
        await MemoryRows.Run(fixture.Source, "UPDATE memories SET status='canonical',capsule='project',capsule_slot='decisions' WHERE id=@i", ("i", made.Id));
        return made.Id;
    }

    async Task NoCallsNote(string project = Demo) => await MemoryRows.Run(fixture.Source, """
        UPDATE memories SET capsule=NULL,capsule_slot=NULL WHERE capsule_slot='decisions'
          AND project_id=(SELECT id FROM memory_projects WHERE slug=@p AND subject_id='household')
        """, ("p", project));

    async Task<bool> CallsOn(string project) => (bool)(await MemoryRows.Scalar(fixture.Source,
        "SELECT release_calls_on(id) FROM memory_projects WHERE slug=@p AND subject_id='household'", ("p", project)))!;

    async Task<string?> CallOf(Guid item) =>
        await MemoryRows.Scalar(fixture.Source, "SELECT release_call(tags) FROM memories WHERE id=@i", ("i", item)) as string;

    async Task<string[]> CallTags(Guid item) => (string[])(await MemoryRows.Scalar(fixture.Source,
        "SELECT ARRAY(SELECT t FROM unnest(tags) t WHERE t LIKE 'public-release%' ORDER BY t) FROM memories WHERE id=@i", ("i", item)))!;

    // An agent's update of a ticket's tags: the tags given replace them.
    async Task Retag(Stack s, Guid item, params string[] tags) =>
        await new MemoryStore(fixture.Source).Update(s.House, item, new MemoryChange(Tags: tags), await Rev(item), MemoryLogins.Mcp, default);

    // An agent's update_work to Done with its summary.
    async Task AgentDone(Stack s, Guid item, string summary) =>
        await new MemoryStore(fixture.Source).UpdateWork(s.House, item, null, "done", null, false, summary, await Rev(item), MemoryLogins.Mcp, default);

    // The newest call kept in a ticket's history: the call and its reason.
    async Task<(string? Call, string? Reason, string? Channel)> KeptCall(Guid item)
    {
        await using var cmd = fixture.Source.CreateCommand("""
            SELECT detail->'releaseCall'->>'call',detail->'releaseCall'->>'reason',channel FROM memory_events
            WHERE memory_id=@i AND event='updated' AND detail ? 'releaseCall' ORDER BY id DESC LIMIT 1
            """);
        cmd.Parameters.AddWithValue("i", item);
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync() ? (r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2)) : (null, null, null);
    }

    // ---- the readers ----

    [PostgresFact] public async Task ReleaseCalls_OptInIsOneLineOfTheOneDecisionsNote_AndCallsReadAsWritten()
    {
        await Clean();
        var s = await Start(new FakeT3());
        var project = await CallsProject();
        Assert.False(await CallsOn(project));
        await CallsNote(s, OptedIn, project);
        Assert.True(await CallsOn(project));
        foreach (var (words, on) in new[]
        {
            ("DEMO decisions.\n[Update 2026-12-05]: Public release calls v1: on", true),
            ("DEMO decisions.\r\nPublic release calls v1:   on  \r\nDEMO more.", true),
            ("DEMO decisions.\nPublic release calls v1: off", false),
            ("DEMO decisions.\nPublic release calls v1: On", false),
            ("DEMO decisions.\nPublic release calls v1: on, mostly", false),
            ("DEMO decisions.\nPublic release calls v1: on\nPublic release calls v1: on", false),
            ("DEMO decisions.\n  Public release calls v1: on", false),
            ("DEMO decisions. Public release calls v1: on", false),
            ("DEMO decisions.", false),
        })
        {
            await CallsNote(s, words, project);
            Assert.True(on == await CallsOn(project), words);
        }
        // A draft in the slot fills nothing; a second note in it leaves no one note to read.
        var note = await CallsNote(s, OptedIn, project);
        await MemoryRows.Run(fixture.Source, "UPDATE memories SET status='draft' WHERE id=@i", ("i", note));
        Assert.False(await CallsOn(project));
        await MemoryRows.Run(fixture.Source, "UPDATE memories SET status='canonical' WHERE id=@i", ("i", note));
        Assert.True(await CallsOn(project));
        await MoreCallsNote(s, "DEMO older decisions.", project);
        Assert.False(await CallsOn(project));

        // A code ticket's own Completion checks v1 lines name private-main, as work_report reads them.
        async Task<bool> Code(string words) => (bool)(await MemoryRows.Scalar(fixture.Source, "SELECT release_code_ticket(@w)", ("w", words)))!;
        Assert.True(await Code("DEMO: Fit the gate.\nCompletion checks v1: private-main"));
        Assert.True(await Code("DEMO: Fit the gate.\r\nCompletion checks v1: nas,  private-main"));
        Assert.True(await Code("DEMO: Fit the gate.\n[Update 2026-12-04]: Completion checks v1: private-main"));
        Assert.False(await Code("DEMO: Fit the gate.\nCompletion checks v1: nas"));
        Assert.False(await Code("DEMO: Fit the gate.\n  Completion checks v1: private-main"));
        Assert.False(await Code("DEMO: Fit the gate, private-main."));

        // The call a ticket's tags carry: shipped wins, else exactly one of the three.
        async Task<string?> Called(params string[] tags) => await MemoryRows.Scalar(fixture.Source, "SELECT release_call(@t)", ("t", tags)) as string;
        Assert.Equal("ready", await Called("demo", "public-release-ready"));
        Assert.Equal("private", await Called("public-release-private"));
        Assert.Equal("pending", await Called("public-release-pending"));
        Assert.Equal("shipped", await Called("public-release-private", "public-release-shipped"));
        Assert.Null(await Called("public-release-ready", "public-release-pending"));
        Assert.Null(await Called("public-release"));

        // A call's evidence, or a done summary, read for the call it starts with.
        async Task<string?> Word(string words) => await MemoryRows.Scalar(fixture.Source, "SELECT release_call_word(@w)", ("w", words)) as string;
        foreach (var ready in new[] { "ready", "Ready: scrubbed, nothing private in it", "ready, scrubbed", "  ready." })
            Assert.Equal("ready", await Word(ready));
        Assert.Equal("private", await Word("private: DEMO names the neighbour's address"));
        Assert.Equal("pending", await Word("Pending: DEMO is the shed colour public?; the owner; ask at the next batch"));
        foreach (var none in new[] { "readying it", "ready-made", "private", "private:  ", "pending: DEMO is it public?; the owner",
            "pending: ; the owner; ask", "DEMO ready", "looks fine" })
            Assert.Null(await Word(none));
    }

    // ---- an agent's Done ----

    [PostgresFact] public async Task ReleaseCalls_AnAgentsDone_WaitsForTheTag_AndAPrivateOrPendingSummarySaysWhy()
    {
        await Clean();
        var s = await Start(new FakeT3());
        var project = await CallsProject();
        var gate = await Work(s, "Fit the gate." + CodeLine, project, state: "active");
        var latch = await Work(s, "Oil the latch.", project, state: "active");

        // Not opted in: a code ticket is Done with no call, as before.
        var before = await Work(s, "Paint the fence." + CodeLine, project, state: "active");
        await AgentDone(s, before, "DEMO painted.");
        Assert.Equal(("done", (string?)null), (await State(before), await CallOf(before)));

        await CallsNote(s, OptedIn, project);
        var said = await Refused(() => AgentDone(s, gate, "DEMO fitted."));
        Assert.StartsWith("This code ticket needs its public release call before Done: tag it public-release-ready, public-release-private or public-release-pending (update its tags), then repeat this update_work.", said);
        Assert.Contains("start the done summary with \"private: <one-line reason>\" or \"pending: <the open question>; <who settles it>; <next step>\"", said);
        Assert.Equal("active", await State(gate));
        // A ticket that is not a code ticket needs none: not applicable, with nobody marking it.
        await AgentDone(s, latch, "DEMO oiled.");
        Assert.Equal(("done", 0), (await State(latch), (await CallTags(latch)).Length));

        // Called private, its summary says so first, with the reason.
        await Retag(s, gate, "public-release-private");
        Assert.Equal("This ticket's public release call is private: start the done summary with \"private: <one-line reason>\", then repeat this update_work. Nothing was changed.",
            await Refused(() => AgentDone(s, gate, "DEMO fitted.")));
        Assert.StartsWith("This ticket's public release call is private",
            await Refused(() => AgentDone(s, gate, "pending: DEMO is it public?; the owner; ask at the next batch")));
        await AgentDone(s, gate, "private: DEMO names the neighbour's address.");
        Assert.Equal(("done", "private"), (await State(gate), await CallOf(gate)));

        // Pending: the open question, who settles it, the next step.
        var shed = await Work(s, "Paint the shed." + CodeLine, project, state: "active");
        await Retag(s, shed, "public-release-pending");
        Assert.StartsWith("This ticket's public release call is pending: start the done summary with \"pending: <the open question>; <who settles it>; <next step>\"",
            await Refused(() => AgentDone(s, shed, "pending: DEMO is the colour public?")));
        await AgentDone(s, shed, "pending: DEMO is the colour public?; the project lead; check at the next batch");
        Assert.Equal("pending", await CallOf(shed));

        // Ready needs no words of its own; a later call replaces the one before (one call tag at a time, whoever sets it).
        var path = await Work(s, "Sweep the path." + CodeLine, project, state: "active");
        await Retag(s, path, "demo", "public-release-pending");
        await Retag(s, path, "demo", "public-release-pending", "public-release-ready");
        Assert.Equal(["public-release-ready"], await CallTags(path));
        await AgentDone(s, path, "DEMO swept.");
        Assert.Equal(("done", "ready"), (await State(path), await CallOf(path)));
        // Two calls at once from the start are no call: Done waits until one is chosen.
        var pond = await Work(s, "Clear the pond." + CodeLine, project, state: "active", tags: ["public-release-ready", "public-release-private"]);
        Assert.StartsWith("This code ticket needs its public release call before Done", await Refused(() => AgentDone(s, pond, "DEMO cleared.")));

        // Shipped counts as called: the coordinator's step is never blocked.
        var hedge = await Work(s, "Trim the hedge." + CodeLine, project, state: "active", tags: ["public-release-shipped"]);
        await AgentDone(s, hedge, "DEMO trimmed.");
        Assert.Equal(("done", "shipped"), (await State(hedge), await CallOf(hedge)));

        // A person on the app is asked to pick one, in plain words.
        var door = await Work(s, "Hang the door." + CodeLine, project, state: "active");
        Assert.Equal("Pick its public release call first: Ready, Keep private or Pending. Nothing was changed.",
            await Refused(() => new MemoryStore(fixture.Source).UpdateWork(s.App, door, null, "done", null, false, "DEMO hung.", null,
                new MemoryCall("app", "DEMO app"), default)));
    }

    // ---- the lead's verification ----

    [PostgresFact] public async Task ReleaseCalls_TheLeadsVerification_CarriesTheCallInItsChecks_AndSetsTheTag()
    {
        await Clean();
        var s = await Start(new FakeT3());
        var project = await CallsProject();
        await CallsNote(s, OptedIn, project);
        var store = new MemoryStore(fixture.Source);
        async Task Reviewed(Guid item)
        {
            await store.ClaimWork(s.House, item, null, "DEMO worker", await Rev(item), MemoryLogins.Mcp, default, "feature/demo-gate");
            await WorkReports.Close(fixture.Source, s.House, item);
            await store.ClaimWork(s.House, item, null, "DEMO lead", await Rev(item), MemoryLogins.Mcp, default);
        }
        async Task<long> Verified(Guid item) => await Count("SELECT count(*) FROM work_receipts WHERE ticket=@i AND detail->>'kind'='verified'", ("i", item));
        async Task<JsonObject> Verify(Guid item, string? call) => await WorkReports.Verify(fixture.Source, s.House, item,
            (await MemoryRows.Scalar(fixture.Source, "SELECT split_part(content,chr(10),1) FROM memories WHERE id=@i", ("i", item)) as string)!, "DEMO it is done.",
            call is null ? new JsonObject { ["private-main"] = "DEMO merged as abc1234" }
                : new JsonObject { ["private-main"] = "DEMO merged as abc1234", ["public-release"] = call });

        var gate = await Work(s, "Fit the gate." + CodeLine, project);
        await Reviewed(gate);
        const string How = "This code ticket needs its public release call: add \"public-release\" to verified.checks, its evidence starting with ready, private: <one-line reason>, or pending: <the open question>; <who settles it>; <next step>. Nothing was recorded";
        Assert.StartsWith(How, await Refused(() => Verify(gate, null)));
        Assert.StartsWith(How, await Refused(() => Verify(gate, "DEMO looks fine")));
        Assert.StartsWith(How, await Refused(() => Verify(gate, "pending: DEMO is it public?")));
        Assert.Equal((0L, (string?)null), (await Verified(gate), await CallOf(gate)));
        // In the same transaction: the receipt, and the tag with its reason kept in the history.
        await Verify(gate, "private: DEMO names the neighbour's address.");
        Assert.Equal((1L, "private"), (await Verified(gate), await CallOf(gate)));
        Assert.Equal(("private", "private: DEMO names the neighbour's address.", "mcp"), await KeptCall(gate));

        // Ready replaces a call made before; a shipped ticket needs no entry; a ticket that is no code ticket needs none.
        var path = await Work(s, "Sweep the path." + CodeLine, project, tags: ["public-release-pending"]);
        await Reviewed(path);
        await Verify(path, "ready: DEMO scrubbed, nothing private");
        Assert.Equal(["public-release-ready"], await CallTags(path));
        var hedge = await Work(s, "Trim the hedge." + CodeLine, project, tags: ["public-release-shipped"]);
        await Reviewed(hedge);
        await Verify(hedge, null);
        Assert.Equal("shipped", await CallOf(hedge));
        var latch = await Work(s, "Oil the latch.", project);
        await Reviewed(latch);
        await Verify(latch, null);
        Assert.Equal((1L, 0), (await Verified(latch), (await CallTags(latch)).Length));
    }

    // A goal stops at Review for the owner. Its lead's verification sets the call, which raises the ticket's revision, and is
    // still its current one (migration 151): the owner is offered Close. A change made after it puts it out of date, and the
    // lead verifies once more.
    [PostgresFact] public async Task ReleaseCalls_AVerifiedMilestone_IsTheOwnersToClose_ThoughItsCallChangedIt()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, true);
        var store = new MemoryStore(fixture.Source);
        try
        {
            await CallsNote(s, OptedIn);
            var feature = await Work(s, "Build the shed." + CodeLine, type: "feature");
            var footing = await Work(s, "Pour the footing.");
            await store.Link(s.House, feature, footing, "depends_on", null, MemoryLogins.Mcp, default, work: true);
            await store.UpdateWork(s.House, footing, null, "done", null, false, "DEMO poured.", await Rev(footing), MemoryLogins.Mcp, default);
            var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{feature}");
            await Appoint(s, Demo);
            await s.Dispatch.Tick(default);
            var lead = (await LeadThread(feature))!;
            var target = await WorkerTarget(s, feature);
            var branch = "t3/demo-shed-call";
            Delegate(t3, lead, branch, target.Instance, target.Model);
            await s.Runtime.ObserveAll(default);
            var claim = await Claim(s, feature, grant, worker: "shed-builder", target: target.Name, branch: branch);
            await WorkReports.Report(fixture.Source, s.House, feature, claim.Claimed!.Id, await Rev(feature), "closing", new JsonObject { ["outcome"] = "DEMO the shed stands." });
            var (feeds, writer) = await Pages(s);
            var page = await Starter(s, "projects");
            // The lead's claim (it may change the assignee), then its verification: the revision it verified at.
            async Task<int> Verify()
            {
                var mine = await Claim(s, feature, grant, worker: "shed-lead", target: "beta", branch: branch);
                var held = await Rev(feature);
                await WorkReports.Report(fixture.Source, s.House, feature, mine.Claimed!.Id, held, "receipt", new JsonObject
                {
                    ["outcome"] = "DEMO walked round it.",
                    ["verified"] = new JsonObject
                    {
                        ["criterion"] = "DEMO: Build the shed.", ["evidence"] = "DEMO walked round it.",
                        ["checks"] = new JsonObject { ["private-main"] = "DEMO merged as abc1234", ["public-release"] = "ready: DEMO nothing private" },
                    },
                });
                return held;
            }
            async Task<int> ReceiptRevision() => (int)(await MemoryRows.Scalar(fixture.Source,
                "SELECT revision FROM work_receipts WHERE ticket=@t AND outcome_kind='verified' ORDER BY sequence DESC LIMIT 1", ("t", feature)))!;

            var at = await Verify();
            // The tag is set and the ticket moved on by that one change; the verification is of the ticket as it is now.
            Assert.Equal(("review", "ready", at + 1), (await State(feature), await CallOf(feature), await Rev(feature)));
            Assert.Equal(at + 1, await ReceiptRevision());
            var close = CloseOf(await Card(feeds, s, page, feature))!;
            Assert.True((bool)close["ok"]!, (string?)close["reason"]);

            // Its words changed since: its lead verifies it again. The tag is there by then, so nothing else moves.
            await store.Update(s.House, feature, new MemoryChange(Content: "DEMO: Build the shed. With a window." + CodeLine), await Rev(feature), MemoryLogins.Mcp, default);
            Assert.Equal("Its lead verifies it first: then it is yours to close here.", (string?)CloseOf(await Card(feeds, s, page, feature))!["reason"]);
            var again = await Verify();
            Assert.Equal((again, again), (await Rev(feature), await ReceiptRevision()));
            close = CloseOf(await Card(feeds, s, page, feature))!;
            Assert.True((bool)close["ok"]!, (string?)close["reason"]);
            await Send(writer, s, page, "close", new { work = feature, revision = (int)close["revision"]!, summary = "DEMO the shed is up and dry." });
            Assert.Equal(("done", "ready"), (await State(feature), await CallOf(feature)));
        }
        finally { await NoCallsNote(); }
    }

    // ---- the owner's Done and Close ----

    [PostgresFact] public async Task ReleaseCalls_TheOwnersDoneAndClose_TakeTheCallPickedInline()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        try
        {
            await CallsNote(s, OptedIn);
            var gate = await Work(s, "Fit the gate." + CodeLine);
            var latch = await Work(s, "Oil the latch.");
            var (feeds, writer) = await Pages(s);
            var page = await Starter(s, "projects");
            var status = StatusOf(await Card(feeds, s, page, gate));
            Assert.True((bool)status["releaseCall"]!);
            Assert.False((bool)StatusOf(await Card(feeds, s, page, latch))["releaseCall"]!);

            object Change(Guid item, string state, string? summary, string? call) => call is null
                ? new { work = item, revision = (int)status["revision"]!, state, summary }
                : new { work = item, revision = (int)status["revision"]!, state, summary, call };
            Assert.Equal("Pick its public release call first: Ready, Keep private or Pending. Nothing was changed",
                await StatusRefused(writer, s, page, Change(gate, "done", "DEMO fitted.", null)));
            Assert.Equal("A public release call goes with Done only.", await StatusRefused(writer, s, page, Change(gate, "review", null, "ready")));
            Assert.Equal("call is ready, private or pending: the ticket's public release call.",
                await StatusRefused(writer, s, page, Change(gate, "done", "DEMO fitted.", "maybe")));
            Assert.Equal(("ready", (string?)null), (await State(gate), await CallOf(gate)));

            var answer = await Send(writer, s, page, "status", Change(gate, "done", "DEMO fitted.", "pending"));
            Assert.Equal("Set to Done: DEMO: Fit the gate. Its public release call: pending, for the project lead to settle at its next batch.", (string?)answer["summary"]);
            Assert.Equal(("done", "pending"), (await State(gate), await CallOf(gate)));
            Assert.Equal(("pending", "The owner left it pending; the project lead settles it at the next batch.", "app"), await KeptCall(gate));
            Assert.False((bool)StatusOf(await Card(feeds, s, page, gate))["releaseCall"]!);

            // A ticket that needs none takes none.
            status = StatusOf(await Card(feeds, s, page, latch));
            Assert.Equal("A public release call goes with Done on a code ticket that has none: nothing was changed",
                await StatusRefused(writer, s, page, Change(latch, "done", "DEMO oiled.", "ready")));
            await Confirmed(writer, s, page, "status", Change(latch, "done", "DEMO oiled.", null));

            // Close in Review: the same three, inline.
            var shed = await Work(s, "Paint the shed." + CodeLine);
            await new MemoryStore(fixture.Source).UpdateWork(s.House, shed, null, "review", null, false, null, await Rev(shed), MemoryLogins.Mcp, default);
            var close = CloseOf(await Card(feeds, s, page, shed))!;
            Assert.Equal((true, true), ((bool)close["ok"]!, (bool)close["releaseCall"]!));
            Assert.Equal("Pick its public release call first: Ready, Keep private or Pending. Nothing was changed",
                await CloseRefused(writer, s, page, new { work = shed, revision = (int)close["revision"]!, summary = "DEMO painted." }));
            var closed = await Send(writer, s, page, "close", new { work = shed, revision = (int)close["revision"]!, summary = "DEMO painted.", call = "private" });
            Assert.Equal("Closed DEMO: Paint the shed.: Done. Its public release call: keep private.", (string?)closed["summary"]);
            Assert.Equal(("done", "private"), (await State(shed), await CallOf(shed)));
            Assert.Equal(("private", "The owner's call from the app.", "app"), await KeptCall(shed));
        }
        finally { await NoCallsNote(); }
    }

    // ---- the supervision backstop ----

    [PostgresFact] public async Task ReleaseCalls_TheBackstop_RaisesOneFollowUpATicketWithTheProjectLead_ABatchAtATime_AndRetiresItOnceSettled()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        try
        {
            await NoCallsNote();
            // Earlier tests' Done code tickets of the demo project are not this test's.
            await MemoryRows.Run(fixture.Source, """
                UPDATE memory_work w SET state='cancelled' FROM memories m
                WHERE m.id=w.memory_id AND w.state='done' AND m.project_id=(SELECT id FROM memory_projects WHERE slug=@p AND subject_id='household')
                """, ("p", Demo));
            var (lead, thread, _) = await FirstLead(s, board);
            // The backlog: Done before the project opted in, so nothing stopped them.
            var made = new List<Guid>();
            foreach (var words in new[] { "Fit the gate.", "Paint the fence.", "Sweep the path." })
            {
                var item = await Work(s, words + CodeLine, state: "active");
                await AgentDone(s, item, "DEMO done.");
                made.Add(item);
            }
            var (gate, fence, path) = (made[0], made[1], made[2]);
            var shed = await Work(s, "Paint the shed." + CodeLine, state: "active", tags: ["public-release-pending"]);
            await AgentDone(s, shed, "pending: DEMO is the colour public?; the project lead; check at the next batch");
            var kept = await Work(s, "Mend the hose." + CodeLine, state: "active", tags: ["public-release-private"]);
            await AgentDone(s, kept, "private: DEMO names the neighbour's address.");
            var latch = await Work(s, "Oil the latch.", state: "active");
            await AgentDone(s, latch, "DEMO oiled.");
            async Task<JsonObject> Run(int batch) => JsonNode.Parse((string)(await MemoryRows.Scalar(fixture.Source,
                "SELECT dispatch_release_calls(@c,@n)::text", ("c", c.Id), ("n", batch)))!)!.AsObject();
            async Task<long> Raised(Guid item) => await Count(
                "SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='followup' AND key LIKE 'release-call:%' AND ticket=@i", ("i", item));

            // Not opted in yet: nothing.
            Assert.Equal(0, (int)(await Run(2))["raised"]!);
            await CallsNote(s, OptedIn);
            // Two at a time for the lead, the oldest Done first; called private and not a code ticket: never.
            Assert.Equal(2, (int)(await Run(2))["raised"]!);
            Assert.Equal((1L, 1L, 0L), (await Raised(gate), await Raised(fence), await Raised(path)));
            Assert.Equal(0, (int)(await Run(2))["raised"]!);
            Assert.Equal((0L, 0L), (await Raised(kept), await Raised(latch)));
            var notice = Assert.Single(await Notices(gate), n => n.Event == "followup");
            Assert.Equal(("lead", false), (notice.Role, notice.Told));
            Assert.Equal((lead, "missing"), ((Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT lead FROM dispatch_log WHERE ticket=@i AND event='followup'", ("i", gate)))!,
                (string?)await MemoryRows.Scalar(fixture.Source, "SELECT detail->>'releaseCall' FROM dispatch_log WHERE ticket=@i AND event='followup'", ("i", gate))));

            // The minute pass raises the rest (its own batch) and tells the project lead, once a ticket.
            await ElapseWakeInterval(thread);
            await Pass(s);
            Assert.Equal((1L, 1L, 1L, 1L), (await Raised(gate), await Raised(fence), await Raised(path), await Raised(shed)));
            Assert.All(new[] { gate, fence, path, shed }, item => Assert.Contains(Notices(item).Result, n => n.Event == "followup" && n.Told));
            var told = string.Join("\n", t3.Threads[thread].Items.Select(x => x.Text));
            Assert.Contains("it is Done with no public release call: make one.", told);
            Assert.Contains("its public release call is pending: settle it at your next batch", told);
            Assert.Contains("\"Release call v1: <ready|private|pending>: <reason or evidence>\"", told);
            Assert.DoesNotContain(kept.ToString("D"), told);
            await ElapseWakeInterval(thread);
            await Pass(s);
            Assert.Equal((1L, 1L), (await Raised(gate), await Raised(shed)));

            // Settled: the lead tags it (ready, private or shipped). A follow-up still waiting closes once its ticket needs none;
            // a told one is never raised again.
            await Retag(s, gate, "public-release-ready");
            await Retag(s, shed, "public-release-private");
            var retired = await Run(10);
            Assert.Equal(0, (int)retired["raised"]!);
            Assert.Equal((1L, 1L), (await Raised(gate), await Raised(shed)));
            // One raised and closed untold before it is told (settled, then left pending again) is raised again.
            var hedge = await Work(s, "Trim the hedge." + CodeLine, state: "active", tags: ["public-release-ready"]);
            await AgentDone(s, hedge, "DEMO trimmed.");
            await Retag(s, hedge, "public-release-pending");
            Assert.Equal(1, (int)(await Run(10))["raised"]!);
            await Retag(s, hedge, "public-release-ready");
            Assert.Equal(1, (int)(await Run(10))["retired"]!);
            Assert.Single(await Notices(hedge), n => n.Event == "followup" && n.Closed && !n.Told);
            await Retag(s, hedge, "public-release-pending");
            Assert.Equal(1, (int)(await Run(10))["raised"]!);
            Assert.Equal(2L, await Raised(hedge));
        }
        finally { await NoCallsNote(); }
    }

    [Fact] public void ReleaseCalls_TheFollowUpTellsTheLeadWhatToDo_AndSendsTheOwnerOnlyTheirDecision()
    {
        var missing = Dispatcher.WakeMessage([new("followup", Guid.NewGuid(), 4, Dispatcher.ReleaseCallLine("missing"))]);
        Assert.Contains("it is Done with no public release call: make one.", missing);
        Assert.Contains("public-release-ready (public-safe), public-release-private (it stays private) or public-release-pending (unclear)", missing);
        Assert.Contains("goes to the owner as a decision under Needs you", missing);
        Assert.StartsWith("its public release call is pending: settle it at your next batch", Dispatcher.ReleaseCallLine("pending"));
    }
}
