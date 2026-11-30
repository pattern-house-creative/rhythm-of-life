using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Cli;
using Knowledge.Connectors;
using Knowledge.Relationships;

namespace Knowledge.Tests;

// The owner's Close on Projects (docs/dev/agent-team.md, Projects; migration 111), through the starter page's declared write
// with Allow edits on, as the page sends it: a milestone whose every piece is Done or Cancelled closes with its one line kept
// as its summary; one with a piece still open, a ticket whose status moves by evidence (worked in a lane, approved for
// dispatch), a stop-at-review feature its lead has not verified, a stale page and a login that is not the app's are refused
// in the words the projects feed gives the card. Agent Team's own work feed gives the same close, with when each ticket
// entered Review, and its own close write closes it from Needs you. After each change one more read, and passes, move
// nothing else. Every project, ticket and person is made up.
public sealed partial class DispatchTests
{
    // Each ticket's state and revision, in order, as one text to compare.
    async Task<string> States(params Guid[] items) => (string)(await MemoryRows.Scalar(fixture.Source, """
        SELECT string_agg(w.state||'/'||m.revision,',' ORDER BY x.o) FROM unnest(@i::uuid[]) WITH ORDINALITY x(id,o)
        JOIN memory_work w ON w.memory_id=x.id JOIN memories m ON m.id=x.id
        """, ("i", items)))!;

    // The card the projects feed gives a ticket, read as the page reads it.
    async Task<JsonObject> Card(DashboardFeeds feeds, Stack s, (Guid Id, int Version) page, Guid item)
    {
        var read = await feeds.Read(s.App, StarterWorkspace.Draft("projects").Feeds, false, default, page.Id);
        return read["feeds"]!["work"]!["memories"]!.AsArray().Single(m => (string?)m!["id"] == item.ToString())!.AsObject();
    }

    static JsonObject? CloseOf(JsonObject card) => card["work"]!["close"] as JsonObject;

    async Task<string> CloseRefused(DashboardWriter writer, Stack s, (Guid Id, int Version) page, object change) =>
        (await Assert.ThrowsAsync<DashboardWriteRefused>(() => Send(writer, s, page, "close", change))).Message;

    async Task<Guid> Milestone(Stack s, string words, params (string Words, string State)[] pieces)
    {
        var store = new MemoryStore(fixture.Source);
        var milestone = await Work(s, "Milestone: " + words, type: "feature");
        foreach (var (piece, state) in pieces)
        {
            var id = await Work(s, piece);
            await store.Link(s.House, milestone, id, "depends_on", null, MemoryLogins.Mcp, default, work: true);
            if (state != "ready")
                await store.UpdateWork(s.House, id, null, state, null, false, state is "done" or "cancelled" ? "DEMO " + state + "." : null, await Rev(id), MemoryLogins.Mcp, default);
        }
        await store.UpdateWork(s.House, milestone, null, "review", null, false, null, await Rev(milestone), MemoryLogins.Mcp, default);
        return milestone;
    }

    async Task<Guid[]> Pieces(Guid milestone) =>
        [.. (await MemoryRows.Scalar(fixture.Source, "SELECT array_agg(target_id ORDER BY target_id) FROM made_links WHERE source_id=@m AND type='depends_on'", ("m", milestone)) as Guid[])!];

    [PostgresFact] public async Task Close_MilestoneWithEveryPieceDoneOrCancelled_IsDoneWithItsLine_AndNothingElseMoves()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        var milestone = await Milestone(s, "the fence repair", ("Paint the fence.", "done"), ("Oil the gate.", "cancelled"));
        var other = await Milestone(s, "the shed", ("Build the shed.", "active"));
        var latch = await Work(s, "Fix the latch.");
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        // The card offers Close, at the ticket's revision now.
        var close = CloseOf(await Card(feeds, s, page, milestone))!;
        Assert.True((bool)close["ok"]!);
        Assert.Null((string?)close["reason"]);
        Assert.Equal(await Rev(milestone), (int)close["revision"]!);
        // A card not in Review says nothing of Close.
        Assert.Null(CloseOf(await Card(feeds, s, page, latch)));
        var rest = (await Pieces(milestone)).Concat(await Pieces(other)).Append(other).Append(latch).ToArray();
        var before = await States(rest);
        var line = "DEMO the fence stands straight and the gate latches.";
        var answer = await Send(writer, s, page, "close", new { work = milestone, revision = (int)close["revision"]!, summary = line });
        Assert.Equal(("close", "confirmed"), ((string?)answer["action"]!["verb"], (string?)answer["action"]!["state"]));
        Assert.Equal("Closed Milestone: the fence repair (DEMO): Done.", (string?)answer["summary"]);
        Assert.Equal("done", await State(milestone));
        // Its one line is its summary, said by a person through the app.
        Assert.Equal($"app|Projects Close|{line}", await MemoryRows.Scalar(fixture.Source,
            "SELECT channel||'|'||client||'|'||(detail->>'summary') FROM memory_events WHERE memory_id=@m AND event='work_changed' ORDER BY id DESC LIMIT 1", ("m", milestone)));
        // One more read after it: the card is out of Review, and nothing else moved.
        var after = await Card(feeds, s, page, milestone);
        Assert.Equal("done", (string?)after["work"]!["state"]);
        Assert.Null(CloseOf(after));
        Assert.Equal(before, await States(rest));
        // Passes, each with a fresh observation, move nothing either.
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        Assert.Equal(before, await States(rest));
        Assert.Equal("done", await State(milestone));
        // A second Close of the same ticket is refused: it is Done now.
        Assert.Equal("Close is for a ticket in Review, and this one is Done.",
            await CloseRefused(writer, s, page, new { work = milestone, revision = await Rev(milestone), summary = line }));
    }

    [PostgresFact] public async Task Close_MilestoneWithAPieceOpen_SaysHowManyAreDone_AndIsRefusedInThoseWords()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        var milestone = await Milestone(s, "the spring tidy", ("Sweep the path.", "done"), ("Rake the leaves.", "cancelled"), ("Prune the hedge.", "ready"),
            ("Wash the windows.", "active"));
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var words = "1 of 3 pieces done. Close is offered once every piece is Done or Cancelled.";
        var close = CloseOf(await Card(feeds, s, page, milestone))!;
        Assert.Equal((false, words), ((bool)close["ok"]!, (string?)close["reason"]));
        var rest = (await Pieces(milestone)).Append(milestone).ToArray();
        var before = await States(rest);
        // Sent anyway (a stale page): refused in the card's own words, and nothing moves.
        Assert.Equal(words, await CloseRefused(writer, s, page, new { work = milestone, revision = (int)close["revision"]!, summary = "DEMO all tidy." }));
        Assert.Equal(before, await States(rest));
        Assert.Equal(words, (string?)CloseOf(await Card(feeds, s, page, milestone))!["reason"]);
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        Assert.Equal(before, await States(rest));
    }

    [PostgresFact] public async Task Close_TicketThatMovesByEvidence_IsRefusedInTheBoardsWords_AndOnlyTheAppsLoginCloses()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var store = new MemoryStore(fixture.Source);
        // Worked in a lane: a session's closing report moved it to Review, and the lane is open.
        var laned = await Work(s, "Mend the hinge.");
        await store.ClaimWork(s.House, laned, null, "DEMO session - claude-code", await Rev(laned), MemoryLogins.Mcp, default, "demo-hinge");
        await WorkReports.Close(fixture.Source, s.House, laned);
        Assert.Equal("review", await State(laned));
        // Approved for dispatch, and in Review.
        var approved = await Work(s, "Fit the bolt.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{approved}");
        await store.UpdateWork(s.App, approved, null, "review", null, false, null, await Rev(approved), new("app", "DEMO app"), default);
        // And one that waits in Review for the owner, outside the work layer: the app's login may close it, no other.
        var waiting = await Work(s, "Check the paint.");
        await store.UpdateWork(s.House, waiting, null, "review", null, false, null, await Rev(waiting), MemoryLogins.Mcp, default);
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var words = "This ticket's status moves by evidence: its lead's check or your Mark completed under Needs you closes it.";
        foreach (var item in new[] { laned, approved })
            Assert.Equal((false, words), ((bool)CloseOf(await Card(feeds, s, page, item))!["ok"]!, (string?)CloseOf(await Card(feeds, s, page, item))!["reason"]));
        Assert.True((bool)CloseOf(await Card(feeds, s, page, waiting))!["ok"]!);
        var all = new[] { laned, approved, waiting };
        var before = await States(all);
        var lanes = await Count("SELECT count(*) FROM work_lanes WHERE state='open'");
        var approvals = await Count("SELECT count(*) FROM work_approvals WHERE withdrawn_at IS NULL");
        foreach (var item in new[] { laned, approved })
            Assert.Equal(words, await CloseRefused(writer, s, page, new { work = item, revision = await Rev(item), summary = "DEMO done by hand." }));
        // A login that is not the app's (an AI client's), through the same write: refused, whatever the ticket.
        var current = await Rev(waiting);
        Assert.Equal("A person closes a ticket from the app", (await Assert.ThrowsAsync<DashboardWriteRefused>(() =>
            TeamWrite(s, "close", new { work = waiting, revision = current, summary = "DEMO checked." }, s.House))).Message);
        // A stale page: refused with the revision now.
        Assert.Equal($"The ticket changed since this page read it (revision {await Rev(waiting)} now). Reload, then close it again",
            await CloseRefused(writer, s, page, new { work = waiting, revision = await Rev(waiting) - 1, summary = "DEMO checked." }));
        // No line: refused before anything is read.
        Assert.StartsWith("summary is one line on what it delivered", await CloseRefused(writer, s, page, new { work = waiting, revision = await Rev(waiting), summary = "  " }));
        // One more read: nothing moved, the lane is open and the approval in force.
        Assert.Equal(before, await States(all));
        Assert.Equal(lanes, await Count("SELECT count(*) FROM work_lanes WHERE state='open'"));
        Assert.Equal(approvals, await Count("SELECT count(*) FROM work_approvals WHERE withdrawn_at IS NULL"));
        Assert.Equal(words, (string?)CloseOf(await Card(feeds, s, page, laned))!["reason"]);
        // The app's login closes the one that waits for the owner.
        await Send(writer, s, page, "close", new { work = waiting, revision = await Rev(waiting), summary = "DEMO the paint is even." });
        Assert.Equal("done", await State(waiting));
        Assert.Equal(before.Split(',')[..2], (await States(all)).Split(',')[..2]);
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        Assert.Equal(before.Split(',')[..2], (await States(all)).Split(',')[..2]);
    }

    // A feature that waits on other work stops at Review, even approved and worked in a dispatch lane: no evidence closes it.
    // Close waits for its lead's verification, and is offered once it is there; a check under Needs you and a live claim each
    // keep Close off the card too.
    [PostgresFact] public async Task Close_ApprovedFeatureThatStopsAtReview_WaitsForItsLeadsVerification_ThenTheOwnerClosesIt()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, true);
        var store = new MemoryStore(fixture.Source);
        var feature = await Work(s, "Build the shed.", type: "feature");
        var footing = await Work(s, "Pour the footing.");
        await store.Link(s.House, feature, footing, "depends_on", null, MemoryLogins.Mcp, default, work: true);
        await store.UpdateWork(s.House, footing, null, "done", null, false, "DEMO poured.", await Rev(footing), MemoryLogins.Mcp, default);
        var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{feature}");
        await Appoint(s, Demo);
        await s.Dispatch.Tick(default);
        var lead = (await LeadThread(feature))!;
        var target = await WorkerTarget(s, feature);
        var branch = "t3/demo-shed-lane";
        Delegate(t3, lead, branch, target.Instance, target.Model);
        await s.Runtime.ObserveAll(default);
        var claim = await Claim(s, feature, grant, worker: "shed-builder", target: target.Name, branch: branch);
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        await WorkReports.Report(fixture.Source, s.House, feature, claim.Claimed!.Id, await Rev(feature), "closing", new JsonObject { ["outcome"] = "DEMO the shed stands." });
        Assert.Equal("review", await State(feature));
        Assert.Equal("Its lead verifies it first: then it is yours to close here.", (string?)CloseOf(await Card(feeds, s, page, feature))!["reason"]);
        // Its lead's verifying claim: while it holds, Close waits for it.
        var verifying = await Claim(s, feature, grant, worker: "shed-lead", target: "beta", branch: branch);
        Assert.Equal($"{Label(grant, "shed-lead", "beta")} holds this ticket now: Close waits until it releases it or closes its work.",
            (string?)CloseOf(await Card(feeds, s, page, feature))!["reason"]);
        // A check it raised for a person: Mark completed closes it, so no Close.
        await WorkReports.Report(fixture.Source, s.House, feature, verifying.Claimed!.Id, await Rev(feature), "check", new JsonObject
        {
            ["outcome"] = "DEMO needs a look at the door.",
            ["check"] = new JsonObject { ["owner"] = "household", ["action"] = "Open the shed door.", ["reason"] = "No camera here.", ["resumes"] = "The lead verifies." },
        }, branch);
        Assert.Equal("It waits for your check under Needs you: Mark completed there closes it.", (string?)CloseOf(await Card(feeds, s, page, feature))!["reason"]);
        var check = (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT id FROM work_receipts WHERE ticket=@t AND kind='check' ORDER BY sequence DESC LIMIT 1", ("t", feature)))!;
        await TeamWrite(s, "answer", new { work = feature, decision = check, choice = "A", revision = await Rev(feature) });
        // The lead verifies: where the project may ship an ordinary ticket would be Done; this one stops at Review for the owner.
        var live = await MemoryRows.Scalar(fixture.Source, "SELECT claim_id FROM memory_work_claims WHERE memory_id=@i AND expires_at>now()", ("i", feature)) as Guid?
            ?? (await Claim(s, feature, grant, worker: "shed-lead", target: "beta", branch: branch)).Claimed!.Id;
        await WorkReports.Report(fixture.Source, s.House, feature, live, await Rev(feature), "receipt", new JsonObject
        {
            ["outcome"] = "DEMO walked round it.",
            ["verified"] = new JsonObject { ["criterion"] = "DEMO: Build the shed.", ["evidence"] = "DEMO walked round it." },
        });
        Assert.Equal("review", await State(feature));
        var close = CloseOf(await Card(feeds, s, page, feature))!;
        Assert.True((bool)close["ok"]!, (string?)close["reason"]);
        var others = await States(footing);
        await Send(writer, s, page, "close", new { work = feature, revision = (int)close["revision"]!, summary = "DEMO the shed is up and dry." });
        Assert.Equal("done", await State(feature));
        // One more read and passes: nothing else moved.
        Assert.Null(CloseOf(await Card(feeds, s, page, feature)));
        Assert.Equal(others, await States(footing));
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        Assert.Equal("done", await State(feature));
        Assert.Equal(others, await States(footing));
    }

    // The same Close under Needs you on Agent Team (docs/dev/agent-team.md, version 16): the page's own work feed gives each
    // ticket in Review the card's close, with since, when it entered Review this time. A ticket that waits only for the owner
    // and a milestone whose every piece is done are the owner's to close; a milestone with a piece still open is not. A
    // priority set while it waits leaves since as it was; leaving Review and coming back starts it afresh. Close through the
    // Agents page's own write closes the plain ticket; one more read has it out of the feed, and passes move nothing else.
    [PostgresFact] public async Task NeedsYou_AgentTeamsWorkFeedGivesCloseAndSince_AndItsOwnCloseWriteClosesTheTicket()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        var store = new MemoryStore(fixture.Source);
        var plain = await Work(s, "Sweep the yard.", state: "review");
        var whole = await Milestone(s, "the fence repair", ("Paint the fence.", "done"), ("Oil the gate.", "cancelled"));
        var part = await Milestone(s, "the spring tidy", ("Prune the hedge.", "ready"));
        var again = await Work(s, "Wash the van.", state: "review");
        // Each entered Review an hour ago, as recorded.
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work_states SET recorded_at=now()-interval '1 hour' WHERE memory_id=ANY(@t)",
            ("t", new[] { plain, whole, part, again }));
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "agents");
        async Task<JsonObject?> Shut(Guid item) =>
            (await feeds.Read(s.App, StarterWorkspace.Draft("agents").Feeds, false, default, page.Id))["feeds"]!["work"]!["memories"]!.AsArray()
                .SingleOrDefault(m => (string?)m!["id"] == item.ToString())?["work"]?["close"] as JsonObject;
        async Task<DateTimeOffset> Since(Guid item) => DateTimeOffset.Parse((string)(await Shut(item))!["since"]!, System.Globalization.CultureInfo.InvariantCulture);
        foreach (var item in new[] { plain, whole })
        {
            var close = (await Shut(item))!;
            Assert.Equal((true, (string?)null, await Rev(item)), ((bool)close["ok"]!, (string?)close["reason"], (int)close["revision"]!));
            Assert.InRange(DateTimeOffset.UtcNow - await Since(item), TimeSpan.FromMinutes(55), TimeSpan.FromMinutes(65));
        }
        Assert.Equal((false, "0 of 1 pieces done. Close is offered once every piece is Done or Cancelled."),
            ((bool)(await Shut(part))!["ok"]!, (string?)(await Shut(part))!["reason"]));
        // A priority set while it waits: since stays when it entered Review.
        var entered = await Since(plain);
        await store.UpdateWork(s.House, plain, null, null, 2, false, null, await Rev(plain), MemoryLogins.Mcp, default);
        Assert.Equal(entered, await Since(plain));
        // Out of Review and back: since is its return.
        await store.UpdateWork(s.House, again, null, "ready", null, false, null, await Rev(again), MemoryLogins.Mcp, default);
        await store.UpdateWork(s.House, again, null, "review", null, false, null, await Rev(again), MemoryLogins.Mcp, default);
        Assert.InRange(DateTimeOffset.UtcNow - await Since(again), TimeSpan.FromMinutes(-5), TimeSpan.FromMinutes(5));
        // Close from Needs you, through the Agents page's own write, at the revision its feed gave.
        var rest = new[] { whole, part, again };
        var before = await States(rest);
        await Confirmed(writer, s, page, "close", new { work = plain, revision = (int)(await Shut(plain))!["revision"]!, summary = "DEMO the yard is swept." });
        Assert.Equal("done", await State(plain));
        // One more read: out of the feed (it reads Ready, Active and Review), the others as they were.
        Assert.Null(await Shut(plain));
        Assert.True((bool)(await Shut(whole))!["ok"]!);
        Assert.Equal(before, await States(rest));
        await Pass(s);
        await TwoMorePasses(s, await Moved());
        Assert.Equal(before, await States(rest));
        Assert.Equal("done", await State(plain));
    }
}
