using System.Text.Json.Nodes;
using Knowledge.Cli;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// One way to trash a ticket (docs/dev/agent-team.md, One way to trash a ticket; MemoryTicketTrash.cs): a ticket something
// still works on (an approval in force, a live claim, a check open under Needs you) goes to the trash only through the
// Projects card's Delete, which ends that work first. A person's bulk Forget in Memories (forget_all) sends such a ticket
// through Delete itself; every other way refuses it, in words that point to Delete: the app's single forget and Mark
// wrong (as the duplicates queue's Forget this one…, the contradictions queue's Forget the other and Mark the other wrong,
// and the Memory status menu send them), an AI client's forget and set_status deprecated, and the terminal's. A ticket
// with nothing to end keeps the plain way. After each change, two more passes move nothing else. Every project, ticket
// and person is made up.
public sealed partial class DispatchTests
{
    const string AppForgetWords = "This ticket has work going on: open it and choose Forget…, which deletes it as Projects does and ends that work first";
    const string AppWrongWords = "This ticket has work going on: Delete it, or set it Cancelled, from its own view or on Projects, which ends that work first. Then mark it wrong if it still is";
    const string AiForgetWords = "This ticket has work going on (an approval in force, a live claim or an open check): only a person moves it to the trash, with Delete on Projects or Forget… on the ticket's view in Memories, which ends that work first";
    const string AiWrongWords = "This ticket has work going on (an approval in force, a live claim or an open check): only a person ends that work, with Delete or Cancelled on Projects or on the ticket's view in Memories, and then marks it wrong";
    const string CliForgetWords = "This ticket has work going on (an approval in force, a live claim or an open check): Delete it in the app (on Projects, or Forget… on the ticket's view in Memories), which ends that work first";
    const string CliWrongWords = "This ticket has work going on (an approval in force, a live claim or an open check): Delete it, or set it Cancelled, in the app (on Projects or the ticket's view in Memories), which ends that work first. Then mark it wrong if it still is";

    async Task<long> Trashed(Guid item) => await Count("SELECT count(*) FROM memory_trash WHERE memory_id=@i", ("i", item));
    async Task<string> MemoryStatus(Guid item) => (string)(await MemoryRows.Scalar(fixture.Source, "SELECT status FROM memories WHERE id=@i", ("i", item)))!;

    // What a plain way must leave as it was: the ticket out of the trash, its status, state and revision, its approval, its
    // claim and its checks.
    async Task<string> AsItWas(params Guid[] items)
    {
        var said = new List<string>();
        foreach (var item in items)
            said.Add($"{await Trashed(item)}|{await MemoryStatus(item)}|{await States(item)}|{await InForce(item)}|{await Claims(item)}|{await OpenChecks(item)}");
        return string.Join(",", said);
    }

    // A person's bulk Forget in Memories, at the revisions shown: a ticket a lead holds goes through the card's Delete (its
    // lead's work ended first, the lead told once at the next pass, the dispatched claim ended, the ticket cancelled, then in
    // the trash, in the card's own words in dispatch's log and history); a ticket nothing works on and a plain memory go the
    // plain way (the ticket keeps its state); a ticket marked wrong whose claim still holds, which Delete won't take, stays
    // where it is (working); one changed since stays too (conflict), nothing ended. Undo brings the lead's ticket back
    // cancelled, its work still ended, and nothing relaunches.
    [PostgresFact] public async Task Trash_ForgetOfSeveral_SendsATicketALeadHoldsThroughDelete_TellsTheLeadOnce_AndNothingElseMoves()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (led, _, _, _) = await Working(s, t3, board, "Lay the flagstones.");
        await MemoryRows.Run(fixture.Source, "UPDATE dispatch_leads SET created_at=created_at-interval '30 minutes'");
        var store = new MemoryStore(fixture.Source);
        var plain = await Work(s, "Coil the hose.");
        var note = (await store.Create(s.House, new("DEMO: the shed key is under the blue pot."), MemoryLogins.Mcp, default)).Id;
        var wrong = await Work(s, "Sharpen the hoe.");
        await store.ClaimWork(s.House, wrong, null, "DEMO shed helper - claude-code", await Rev(wrong), MemoryLogins.Mcp, default);
        await MemoryRows.Run(fixture.Source, "UPDATE memories SET status='deprecated' WHERE id=@i", ("i", wrong));
        Assert.Equal("active", await State(led));
        var launches = t3.Launches.Count;
        var notices = (await Notices(led)).Count;
        try
        {
            // Changed since the person read it: the plain forget's own conflict comes first, and nothing is ended.
            var stale = await Ticketed(s, new { op = "forget_all", memories = new[] { new { id = led, expected = await Rev(led) - 1 } } });
            Assert.Equal(("conflict", await Rev(led)), ((string?)stale["results"]![0]!["result"], (int?)stale["results"]![0]!["revision"]));
            Assert.Equal(("active", 1L, 1L, 0L), (await State(led), await InForce(led), await Claims(led), await Trashed(led)));

            var answer = await Ticketed(s, new
            {
                op = "forget_all",
                memories = new object[]
                {
                    new { id = led, expected = await Rev(led) }, new { id = plain, expected = await Rev(plain) },
                    new { id = note, expected = await Rev(note) }, new { id = wrong, expected = await Rev(wrong) },
                },
            });
            Assert.True((bool)answer["ok"]!, answer.ToJsonString());
            var results = answer["results"]!.AsArray();
            JsonNode Of(Guid id) => results.Single(r => (string?)r!["id"] == id.ToString())!;
            Assert.Equal(("forgotten", "forgotten", "forgotten", "working"),
                ((string?)Of(led)["result"], (string?)Of(plain)["result"], (string?)Of(note)["result"], (string?)Of(wrong)["result"]));
            Assert.Equal((await Rev(led), 14), ((int)Of(led)["revision"]!, (int)Of(led)["days"]!));
            Assert.Null((string?)Of(wrong)["nonce"]);

            // Through the card's Delete: the lead's work ended first, the claim ended, cancelled, in the trash, by the app's login.
            Assert.Equal(("cancelled", 0L, 0L, 1L), (await State(led), await InForce(led), await Claims(led), await Trashed(led)));
            Assert.Equal("owner", await MemoryRows.Scalar(fixture.Source, "SELECT withdrawn_how FROM work_approvals WHERE ticket=@i ORDER BY given_at DESC LIMIT 1", ("i", led)));
            Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE event='ended' AND ticket=@i AND reason='Deleted on Projects.' AND principal_id=@p",
                ("i", led), ("p", s.App)));
            Assert.Equal("app|Projects status|Deleted from Projects", await History(led, "work_changed", "summary"));
            Assert.Equal("forget|app", await MemoryRows.Scalar(fixture.Source, "SELECT reason||'|'||channel FROM memory_trash WHERE memory_id=@i", ("i", led)));
            Assert.Single(await Notices(led), n => n.Event == "withdrawn" && n.Role == "lead" && !n.Told);
            // The plain way: in the trash, the ticket's state kept, nothing ended because nothing was there.
            Assert.Equal(("ready", 1L, 1L), (await State(plain), await Trashed(plain), await Trashed(note)));
            Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE ticket=@i", ("i", plain)));
            // Delete won't take a ticket marked wrong: it stays, its claim still live, nothing else changed.
            Assert.Equal("0|deprecated|active/" + await Rev(wrong) + "|0|1|0", await AsItWas(wrong));

            // The lead is told once, at the next pass; two more passes move nothing else.
            await Pass(s);
            Assert.Single(await Notices(led), n => n.Event == "withdrawn" && n.Told);
            await TwoMorePasses(s, await Moved());
            Assert.Single(await Notices(led), n => n.Event == "withdrawn");
            Assert.Equal(notices + 1, (await Notices(led)).Count);
            Assert.Equal(launches, t3.Launches.Count);

            // Undo: back from the trash cancelled, its work still ended, and nothing relaunches.
            var back = await Ticketed(s, new { op = "restore_all", memories = new[] { new { id = led, nonce = (string)Of(led)["nonce"]! } } });
            Assert.Equal("restored", (string?)back["results"]![0]!["result"]);
            Assert.Equal(("cancelled", 0L, 0L, 0L), (await State(led), await InForce(led), await Claims(led), await Trashed(led)));
            await TwoMorePasses(s, await Moved());
            Assert.Equal(launches, t3.Launches.Count);
            Assert.Equal(notices + 1, (await Notices(led)).Count);
        }
        finally { await Ordinary(wrong); }
    }

    // Every other way refuses a ticket something works on, in words that point to Delete, and changes nothing: a ticket a lead
    // holds, one a session's claim holds, one waiting on the person's check under Needs you, and one approved and not yet
    // handed. The app's single forget and Mark wrong (refused, as the queues and the Memory status menu send them), an AI
    // client's forget and set_status deprecated (needs_person, through the tools as a client sends them), and the
    // terminal's forget and set-status. A ticket with nothing to end goes the plain way through each. Two more passes move
    // nothing, and no lead is told anything.
    [PostgresFact] public async Task Trash_EveryOtherWay_RefusesATicketSomethingWorksOn_InWordsThatPointToDelete()
    {
        await Clean();
        await Scoped.Mode(fixture.Source, "off");
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var store = new MemoryStore(fixture.Source);
        var (led, _, _, _) = await Working(s, t3, board, "Prune the roses.");
        var claimed = await Work(s, "Paint the bench.");
        await store.ClaimWork(s.House, claimed, null, "DEMO bench helper - claude-code", await Rev(claimed), MemoryLogins.Mcp, default);
        var reviewed = await Work(s, "Fix the trellis.");
        await store.ClaimWork(s.House, reviewed, null, "Outside/5b2e81d0 - Claude Code", await Rev(reviewed), MemoryLogins.Mcp, default, "fix-trellis");
        await WorkReports.Close(fixture.Source, s.House, reviewed);
        Assert.Equal((0L, 1L), (await Claims(reviewed), await OpenChecks(reviewed)));
        // Dispatch settles first, so what the passes below would move is only what these ways did.
        await Pass(s);

        await using var ai = await HandoffTools(s);
        Assert.NotEqual(Guid.Empty, await MemoryLogins.Terminal(fixture.Source, "alex"));
        static async Task<(int Code, string Said)> Terminal(Func<TextWriter, Task<int>> run)
        {
            var o = new StringWriter();
            var code = await run(o);
            return (code, o.ToString().Trim());
        }
        async Task EachWayRefuses(Guid item)
        {
            var rev = await Rev(item);
            // The app, as the duplicates queue's Forget this one… and the contradictions queue's Forget the other send it.
            Assert.Equal(AppForgetWords, await TicketRefused(s, new { op = "forget", id = item, expected = rev }));
            // As Mark the other wrong and the Memory status menu send it.
            Assert.Equal(AppWrongWords, await TicketRefused(s, new { op = "status", id = item, status = "deprecated", expected = rev }));
            // An AI client: only a person ends that work.
            var forget = await ai.Refused("forget", new { id = item, expected_revision = rev });
            Assert.Equal(("needs_person", AiForgetWords), ((string?)forget["code"], (string?)forget["error"]));
            var wrong = await ai.Refused("set_status", new { id = item, status = "deprecated" });
            Assert.Equal(("needs_person", AiWrongWords), ((string?)wrong["code"], (string?)wrong["error"]));
            // The terminal, a person's own: pointed to the app.
            Assert.Equal((1, $"Nothing forgotten: {CliForgetWords}"),
                await Terminal(o => MemoryCommands.Forget(["--person", "alex", item.ToString()], o, fixture.Source, TicketsOn)));
            Assert.Equal((1, $"Nothing changed: {CliWrongWords}"),
                await Terminal(o => MemoryCommands.SetStatus(["--person", "alex", item.ToString(), "deprecated"], o, fixture.Source, TicketsOn)));
        }
        Guid[] working = [led, claimed, reviewed];
        var before = await AsItWas(working);
        var launches = t3.Launches.Count;
        var notices = (await Notices()).Count;
        foreach (var item in working) await EachWayRefuses(item);
        Assert.Equal(before, await AsItWas(working));
        await TwoMorePasses(s, await Moved());
        Assert.Equal(before, await AsItWas(working));
        Assert.Equal((notices, launches), ((await Notices()).Count, t3.Launches.Count));

        // An approval never handed (no pass since its Good to go): the same, and it stays in force.
        var approved = await Work(s, "Net the pond.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{approved}");
        Assert.Equal(1L, await InForce(approved));
        var waiting = await AsItWas(approved);
        await EachWayRefuses(approved);
        Assert.Equal(waiting, await AsItWas(approved));

        // A ticket nothing works on goes the plain way through each, as any memory does.
        Guid[] free = [await Work(s, "Sweep the path."), await Work(s, "Rake the gravel."), await Work(s, "Stack the pots.")];
        var marked = await Ticketed(s, new { op = "status", id = free[0], status = "deprecated", expected = await Rev(free[0]) });
        Assert.True((bool)marked["ok"]!, marked.ToJsonString());
        var forgotten = await Ticketed(s, new { op = "forget", id = free[0], expected = await Rev(free[0]) });
        Assert.True((bool)forgotten["ok"]!, forgotten.ToJsonString());
        await ai.Ok("set_status", new { id = free[1], status = "deprecated" });
        await ai.Ok("forget", new { id = free[1] });
        var (code, said) = await Terminal(o => MemoryCommands.Forget(["--person", "alex", free[2].ToString()], o, fixture.Source, TicketsOn));
        Assert.True(code == 0, said);
        foreach (var f in free) Assert.Equal(1L, await Trashed(f));
        Assert.Equal(("deprecated", "deprecated", "draft", "ready"),
            (await MemoryStatus(free[0]), await MemoryStatus(free[1]), await MemoryStatus(free[2]), await State(free[2])));
        Assert.Equal(before, await AsItWas(working));
    }

    // Marked wrong from the ticket's own view in Memories, once its work is ended there (Cancelled from its status menu),
    // goes through: nothing is left to end. The view's own read says so (forget true once it is marked wrong).
    [PostgresFact] public async Task Trash_MarkWrongAfterCancelled_GoesThrough_AndTheViewsForgetIsThePlainOne()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (led, _, _, _) = await Working(s, t3, board, "Clear the gutters.");
        await MemoryRows.Run(fixture.Source, "UPDATE dispatch_leads SET created_at=created_at-interval '30 minutes'");
        Assert.Equal(AppWrongWords, await TicketRefused(s, new { op = "status", id = led, status = "deprecated", expected = await Rev(led) }));
        try
        {
            var cancelled = await TicketDone(s, new { op = "ticket_status", id = led, expected = await Rev(led), state = "cancelled", summary = "DEMO the gutters were clear." });
            Assert.Equal("confirmed", (string?)cancelled["state"]);
            Assert.Equal((0L, 0L, 0L), (await InForce(led), await Claims(led), await OpenChecks(led)));
            var marked = await Ticketed(s, new { op = "status", id = led, status = "deprecated", expected = await Rev(led) });
            Assert.True((bool)marked["ok"]!, marked.ToJsonString());
            Assert.Equal("deprecated", await MemoryStatus(led));
            Assert.True((bool)(await Controls(s, led))["forget"]!);
            await Pass(s);
            await TwoMorePasses(s, await Moved());
            Assert.Single(await Notices(led), n => n.Event == "withdrawn");
        }
        finally { await Ordinary(led); }
    }

    const string AiEndWords = "This ticket has work going on (an approval in force, a live claim or an open check): only a person ends that work, with Delete or Cancelled on Projects or on the ticket's view in Memories, and then ends or replaces it";
    async Task<object?> ValidUntil(Guid item) => await MemoryRows.Scalar(fixture.Source, "SELECT valid_until FROM memories WHERE id=@i", ("i", item));

    // An AI client's update with valid_until, through the tool as a client sends it, would end a ticket and so take it out of
    // dispatch's sight: on a ticket a lead holds and on one a session's claim holds it is refused needs_person, and nothing
    // changes; a ticket with nothing to end is ended as any memory is. Two more passes move nothing, no lead is told.
    [PostgresFact] public async Task Trash_AnAIClientsValidUntilOnATicketSomethingWorksOn_IsRefused()
    {
        await Clean();
        await Scoped.Mode(fixture.Source, "off");
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (led, _, _, _) = await Working(s, t3, board, "Re-point the wall.");
        var claimed = await Work(s, "Clean the gutter guard.");
        await new MemoryStore(fixture.Source).ClaimWork(s.House, claimed, null, "DEMO wall helper - claude-code", await Rev(claimed), MemoryLogins.Mcp, default);
        var free = await Work(s, "Wash the wall down.");
        await Pass(s);
        await using var ai = await HandoffTools(s);
        Guid[] working = [led, claimed];
        var before = await AsItWas(working);
        var (notices, launches) = ((await Notices()).Count, t3.Launches.Count);

        foreach (var item in working)
        {
            var until = await MemoryLogins.Now(fixture.Source);
            var refused = await ai.Refused("update", new { id = item, valid_until = until, expected_revision = await Rev(item) });
            Assert.Equal(("needs_person", AiEndWords), ((string?)refused["code"], (string?)refused["error"]));
            Assert.Null(await ValidUntil(item));
        }
        Assert.Equal(before, await AsItWas(working));
        await TwoMorePasses(s, await Moved());
        Assert.Equal(before, await AsItWas(working));
        Assert.Equal((notices, launches), ((await Notices()).Count, t3.Launches.Count));

        // Nothing to end: ended, as any memory.
        var ended = await ai.Ok("update", new { id = free, valid_until = await MemoryLogins.Now(fixture.Source) });
        Assert.Equal(free.ToString(), (string?)ended["id"]);
        Assert.NotNull(await ValidUntil(free));
    }

    // An AI client's supersede, through the tool as a client sends it, would replace a ticket and so take it out of
    // dispatch's sight: its plan is refused needs_person on a ticket a lead holds and on one a session's claim holds, so no
    // confirmation is handed out; a plan made while a ticket was free and applied once its Good to go is in force is refused
    // too, and nothing changes. A ticket with nothing to end is replaced as any memory is.
    [PostgresFact] public async Task Trash_AnAIClientsSupersedeOfATicketSomethingWorksOn_IsRefused_PlanAndApplied()
    {
        await Clean();
        await Scoped.Mode(fixture.Source, "off");
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var store = new MemoryStore(fixture.Source);
        var (led, _, _, _) = await Working(s, t3, board, "Re-hang the shed door.");
        var claimed = await Work(s, "Oil the shed door hinges.");
        await store.ClaimWork(s.House, claimed, null, "DEMO door helper - claude-code", await Rev(claimed), MemoryLogins.Mcp, default);
        var approved = await Work(s, "Paint the shed door.");
        var plain = await Work(s, "Sand the shed door.");
        await Pass(s);
        // The newer memory began after each ticket, so it may replace any of them.
        await MemoryRows.SetCreationOrder(fixture.Source, led, claimed, approved, plain);
        var newer = (await store.Create(s.House, new("DEMO: the shed door was replaced with a new one."), MemoryLogins.Mcp, default)).Id;
        await using var ai = await HandoffTools(s);
        Guid[] working = [led, claimed];
        var before = await AsItWas(working);
        var (notices, launches) = ((await Notices()).Count, t3.Launches.Count);

        foreach (var item in working)
        {
            var refused = await ai.Refused("supersede", new { id = newer, replaces = item });
            Assert.Equal(("needs_person", AiEndWords), ((string?)refused["code"], (string?)refused["error"]));
            Assert.Null(await ValidUntil(item));
        }
        Assert.Equal(before, await AsItWas(working));
        await TwoMorePasses(s, await Moved());
        Assert.Equal(before, await AsItWas(working));
        Assert.Equal((notices, launches), ((await Notices()).Count, t3.Launches.Count));

        // Planned while nothing worked on it; its Good to go given since (its revision unchanged, so the plan still holds):
        // the plan's confirmation is refused all the same, and nothing changes.
        var plan = await ai.Ok("supersede", new { id = newer, replaces = approved });
        Assert.Equal("plan", (string?)plan["action"]);
        var rev = await Rev(approved);
        await Receipt(s, board, $"dispatch/1 {Demo} +{approved}");
        Assert.Equal((1L, rev), (await InForce(approved), await Rev(approved)));
        var applied = await ai.Refused("supersede", new { id = newer, replaces = approved, confirmation = (string)plan["confirmation"]! });
        Assert.Equal(("needs_person", AiEndWords), ((string?)applied["code"], (string?)applied["error"]));
        Assert.Equal(((object?)null, rev, 1L), (await ValidUntil(approved), await Rev(approved), await InForce(approved)));
        Assert.Equal(0L, await Count("SELECT count(*) FROM made_links WHERE source_id=@n AND target_id=@a AND type='supersedes'", ("n", newer), ("a", approved)));

        // Nothing to end: replaced, as any memory.
        var planned = await ai.Ok("supersede", new { id = newer, replaces = plain });
        var done = await ai.Ok("supersede", new { id = newer, replaces = plain, confirmation = (string)planned["confirmation"]! });
        Assert.Equal("superseded", (string?)done["action"]);
        Assert.NotNull(await ValidUntil(plain));
    }
}
