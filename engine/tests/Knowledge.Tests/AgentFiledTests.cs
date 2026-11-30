using System.Text.Json.Nodes;
using Knowledge;
using Knowledge.Connectors;
using Knowledge.Mcp;

namespace Knowledge.Tests;

// Agents file the work they find, with limits (migration 117, docs/dev/dispatch.md, Filing what an agent finds): the
// orchestrator and a lead file with dispatch_handoff op file; close open tickets are named and nothing is saved until the
// agent says why its problem differs; a project holds at most 3 agent-filed tickets that are not bugs and that no person
// reviewed; an agent-filed bug of a project that ships on its own is approved on its own and goes to the project's running
// lead together with every other one waiting (migration 119), never launching a lead or asking the orchestrator, and the
// lead stays open while one waits. Every project, thread and ticket is made up.
public sealed partial class DispatchTests
{
    static readonly MemoryCall AppCall = new("app", "DEMO app");

    // The memory tools' store as a filing uses it: its copies check same words only (no model), or the model given.
    Filer Filing(Stack s, IEmbedder? model = null) =>
        new(new MemoryStore(fixture.Source) { Check = new DuplicateCheck(model, model is null ? 1 : 0.85) }, s.House, "DEMO client");

    static JsonObject FileChoice(string type, string content, Guid? lead = null, JsonArray? differs = null)
    {
        var choice = new JsonObject { ["project"] = Demo, ["op"] = "file", ["work_type"] = type, ["content"] = content };
        if (lead is { } l) choice["lead"] = l.ToString("D");
        if (differs is not null) choice["differs"] = differs;
        return choice;
    }

    // The orchestrator files (the manual thread is the orchestrator in these tests).
    async Task<JsonObject> OrchestratorFiles(Stack s, string type, string content, JsonArray? differs = null, IEmbedder? model = null) =>
        await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, FileChoice(type, content, differs: differs), default, Filing(s, model));

    async Task<long> AgentFiled() => await Count("SELECT count(*) FROM memories WHERE @t=ANY(tags) AND id IN (SELECT memory_id FROM memory_work WHERE state NOT IN ('done','cancelled'))",
        ("t", Dispatcher.AgentFiledTag));

    async Task<long> Waiting(string project = Demo) => await Count(
        "SELECT count(*) FROM work_agent_filed_waiting((SELECT id FROM memory_projects WHERE slug=@p AND subject_id='household'))", ("p", project));

    async Task<long> Leads() => await Count("SELECT count(*) FROM dispatch_leads");
    async Task<long> Requests() => await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='request'");
    async Task<long> Arrivals(Guid ticket) => await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='arrival' AND ticket=@t", ("t", ticket));

    // Two more passes after a change of state: nothing else moves.
    async Task TwoMorePasses(Stack s, Func<Task<string>> state)
    {
        var before = await state();
        await Pass(s);
        await Pass(s);
        Assert.Equal(before, await state());
    }

    async Task<string> Snapshot() => string.Join("|",
        await Leads(), await Requests(), await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice'"),
        await Count("SELECT count(*) FROM work_approvals WHERE withdrawn_at IS NULL"),
        await Count("SELECT count(*) FROM work_approvals WHERE lead IS NOT NULL AND withdrawn_at IS NULL"),
        await MemoryRows.Scalar(fixture.Source, "SELECT string_agg(memory_id::text||'='||state,',' ORDER BY memory_id) FROM memory_work WHERE state<>'cancelled'"));

    // An agent-filed ticket with a close open match is not saved and names the match; the agent's append lands on that
    // ticket; a filing again that names why it differs is saved with that reason, marked agent-filed, in Backlog.
    [PostgresFact] public async Task File_CloseOpenTicket_NamedAndNotSaved_AppendLands_RefilingWithWhyIsSaved()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, false);
        var model = new WordModel().Word("gate", 1).Word("sticks", 2).Word("jams", 2, 0.95, 4).Word("rains", 3).Word("wet", 3, 0.95, 5);
        var gate = await Work(s, "The garden gate sticks when it rains.", type: "bug", state: "backlog");
        var shed = await Work(s, "Paint the shed.", state: "backlog");
        var finding = "DEMO: The gate jams in wet weather. Seen on the path at 07:10, twice.";
        var refused = await Refused(() => OrchestratorFiles(s, "bug", finding, model: model));
        Assert.Contains(gate.ToString("D"), refused);
        Assert.Contains("DEMO: The garden gate sticks when it rains.", refused);
        Assert.DoesNotContain(shed.ToString("D"), refused);
        Assert.Contains("Nothing was filed", refused);
        Assert.Equal(0L, await AgentFiled());
        // The refusal is kept in dispatch's log with the tickets it named.
        Assert.Equal(gate.ToString("D"), (string?)await MemoryRows.Scalar(fixture.Source,
            "SELECT detail->'near'->>0 FROM dispatch_log WHERE kind='decision' AND event='refused' AND choice->>'op'='file'"));
        // Same problem: the agent appends its evidence to that ticket.
        var store = new MemoryStore(fixture.Source);
        await store.Append(s.House, gate, "DEMO: also jams in wet weather, seen at 07:10.", await Rev(gate), MemoryLogins.Mcp, default);
        Assert.Contains("also jams in wet weather", (string)(await MemoryRows.Scalar(fixture.Source, "SELECT content FROM memories WHERE id=@i", ("i", gate)))!);
        // A different problem: filed again naming the match and why, saved with that reason.
        var differs = new JsonArray(new JsonObject { ["ticket"] = gate.ToString("D"), ["why"] = "DEMO: this is the latch, not the hinge." });
        var filed = await OrchestratorFiles(s, "bug", finding, differs, model);
        var ticket = (Guid)filed["filed"]!;
        var words = (string)(await MemoryRows.Scalar(fixture.Source, "SELECT content FROM memories WHERE id=@i", ("i", ticket)))!;
        Assert.Contains($"Differs from {gate:D}: DEMO: this is the latch, not the hinge.", words);
        Assert.Equal("backlog", await State(ticket));
        Assert.Contains(Dispatcher.AgentFiledTag, (string[])(await MemoryRows.Scalar(fixture.Source, "SELECT tags FROM memories WHERE id=@i", ("i", ticket)))!);
        Assert.Equal(gate.ToString("D"), (string?)await MemoryRows.Scalar(fixture.Source,
            "SELECT differs->0->>'ticket' FROM work_agent_filings WHERE ticket=@t", ("t", ticket)));
        Assert.Equal("orchestrator", (string?)await MemoryRows.Scalar(fixture.Source, "SELECT filed_by FROM work_agent_filings WHERE ticket=@t", ("t", ticket)));
        Assert.False((bool)filed["approved"]!);
        // A retry of the same decision answers the same filing and saves nothing more.
        var id = Guid.NewGuid();
        var choice = FileChoice("task", "DEMO: The compost bin lid is cracked; found while weeding.");
        var first = await s.Dispatch.Decide(id, FakeT3.Manual, choice, default, Filing(s));
        var again = await s.Dispatch.Decide(id, FakeT3.Manual, choice.DeepClone().AsObject(), default, Filing(s));
        Assert.True(JsonNode.DeepEquals(first, again), $"{first} / {again}");
        Assert.Equal(2L, await AgentFiled());
        await TwoMorePasses(s, Snapshot);
    }

    // A 4th unreviewed agent-filed feature, improvement or task is refused, naming the 3 open ones; agent-filed bugs never
    // count, in a project that ships on its own and one that does not; the refusal is in Agent Team's log with its finding.
    [PostgresFact] public async Task File_Limit_ThreeUnreviewed_BugsNeverCount_RefusalKeptInTheLog()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, false);
        var feature = (Guid)(await OrchestratorFiles(s, "feature", "DEMO: Gate needs a self-closing spring; found closing it by hand."))["filed"]!;
        var improvement = (Guid)(await OrchestratorFiles(s, "improvement", "DEMO: Hose reel squeaks on every turn."))["filed"]!;
        var task = (Guid)(await OrchestratorFiles(s, "task", "DEMO: Label the seed drawers; three were mixed up."))["filed"]!;
        Assert.Equal(3L, await Waiting());
        // Bugs, ship off: filed, never approved, never counted.
        var bugOff = await OrchestratorFiles(s, "bug", "DEMO: Tap drips after it is shut, seen at 06:30.");
        Assert.False((bool)bugOff["approved"]!);
        Assert.Equal("backlog", await State((Guid)bugOff["filed"]!));
        Assert.Equal(3L, await Waiting());
        // Bugs, ship on: filed and approved on their own, never counted.
        await WorkReports.Rules(fixture.Source, Demo, true);
        var bugOn = await OrchestratorFiles(s, "bug", "DEMO: Pump trips its fuse when the tank is low.");
        Assert.True((bool)bugOn["approved"]!);
        Assert.Equal(3L, await Waiting());
        // The 4th that is not a bug is refused, naming the 3, and nothing is saved.
        var finding = "DEMO: Shed door hinge is loose; noticed fetching the rake.";
        var refused = await Refused(() => OrchestratorFiles(s, "task", finding));
        foreach (var open in new[] { feature, improvement, task }) Assert.Contains(open.ToString("D"), refused);
        Assert.Contains("report_work receipt", refused);
        Assert.Equal(5L, await AgentFiled());
        // dispatch's log keeps the finding, the project and the 3 it named; Agent Team's log shows it.
        await using var db = await fixture.Source.OpenConnectionAsync();
        var row = (await DispatchStore.Rows(db, """
            SELECT choice->>'content' AS content,detail->>'project' AS project,detail->'limit' AS open FROM dispatch_log
            WHERE kind='decision' AND event='refused' AND choice->>'op'='file'
            """, default))[0]!;
        Assert.Equal(finding, (string?)row["content"]);
        Assert.Equal(Demo, (string?)row["project"]);
        Assert.Equal(3, row["open"]!.AsArray().Count);
        var team = await new AgentTeam(fixture.Source, s.Runtime).Feed(s.App, null, default);
        Assert.Contains(team["timeline"]!.AsArray(), e => ((string?)e!["text"])!.StartsWith($"A finding was not filed · {finding}"));
        Assert.Contains(team["timeline"]!.AsArray(), e => ((string?)e!["text"])!.StartsWith("Filed a bug it found · approved on its own")
            && (string?)e["work"] == ((Guid)bugOn["filed"]!).ToString("D"));
        // A bug is still filed at the limit.
        Assert.True((bool)(await OrchestratorFiles(s, "bug", "DEMO: Sprinkler head cracked by the frost."))["approved"]!);
        Assert.Equal(3L, await Waiting());
    }

    // A person's Good to go, Drop (the status menu's Not needed), a note or an edit frees a slot; an AI client's rewrite of
    // the ticket (a grill session's) does not.
    [PostgresFact] public async Task File_Limit_APersonsReviewFreesASlot_AnAgentsRewriteDoesNot()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, false);
        var a = (Guid)(await OrchestratorFiles(s, "feature", "DEMO: Gate needs a latch guard."))["filed"]!;
        var b = (Guid)(await OrchestratorFiles(s, "improvement", "DEMO: Path lights come on too late."))["filed"]!;
        var c = (Guid)(await OrchestratorFiles(s, "task", "DEMO: Re-pot the lemon tree."))["filed"]!;
        Assert.Equal(3L, await Waiting());
        // An AI client rewrites one (as a grill session would): still unreviewed.
        await new MemoryStore(fixture.Source).Update(s.House, c, new(Content: "DEMO: Re-pot the lemon tree into the blue pot."), await Rev(c), MemoryLogins.Mcp, default);
        Assert.Equal(3L, await Waiting());
        Assert.Contains("waiting for a person's review", await Refused(() => OrchestratorFiles(s, "task", "DEMO: Oil the mower.")));
        // Good to go frees one.
        await Receipt(s, board, $"dispatch/1 {Demo} +{a}");
        Assert.Equal(2L, await Waiting());
        var d = (Guid)(await OrchestratorFiles(s, "task", "DEMO: Oil the mower."))["filed"]!;
        // Drop (Not needed) frees one.
        await MemoryRows.Run(fixture.Source, "SELECT work_owner_state(@p,@t,@r,'cancelled','DEMO not needed')", ("p", s.App), ("t", b), ("r", await Rev(b)));
        Assert.Equal(2L, await Waiting());
        var e = (Guid)(await OrchestratorFiles(s, "task", "DEMO: Clear the gutter."))["filed"]!;
        // A note frees one.
        await MemoryRows.Run(fixture.Source, "SELECT work_owner_note(@p,@t,@r,'DEMO: do this after the rain.')", ("p", s.App), ("t", d), ("r", await Rev(d)));
        Assert.Equal(2L, await Waiting());
        var f = (Guid)(await OrchestratorFiles(s, "task", "DEMO: Sharpen the shears."))["filed"]!;
        // An edit by a person frees one.
        await new MemoryStore(fixture.Source).Update(s.App, e, new(Content: "DEMO: Clear the gutter on the north side."), await Rev(e), AppCall, default);
        Assert.Equal(2L, await Waiting());
        await using var db = await fixture.Source.OpenConnectionAsync();
        Assert.Equal(new[] { c, f }.Order(), (await DispatchStore.Rows(db,
            "SELECT ticket FROM work_agent_filed_waiting((SELECT id FROM memory_projects WHERE slug=@p AND subject_id='household'))", default, ("p", Demo)))
            .Select(r => (Guid)r!["ticket"]!).Order());
        // The limit never limits a person's own Good to go.
        await Receipt(s, board, $"dispatch/1 {Demo} +{c} +{f}");
        Assert.Equal(0L, await Waiting());
    }

    // An agent-filed bug in a project that ships on its own is approved and handed to its running lead, with no new lead and
    // no request to the orchestrator; two more filed while it is open go to the same lead together at the next pass, and the
    // lead stays open until every one of them is finished.
    [PostgresFact] public async Task File_BugShipOn_ApprovedAndHandedToTheRunningLead_TheRestTogether()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, true);
        var (item, _, leadThread) = await Handed(s, board, "Prune the roses.");
        var lead = (await LeadOf(item))!.Value;
        var leads = await Leads();
        var requests = await Requests();
        var first = await s.Dispatch.Decide(Guid.NewGuid(), leadThread,
            FileChoice("bug", "DEMO: The rose arch wobbles; found while pruning.", lead), default, Filing(s));
        var bug1 = (Guid)first["filed"]!;
        Assert.True((bool)first["approved"]!);
        Assert.Equal("ready", await State(bug1));
        Assert.Equal("filed", (string?)await MemoryRows.Scalar(fixture.Source, "SELECT source FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL", ("t", bug1)));
        Assert.Equal("lead", (string?)await MemoryRows.Scalar(fixture.Source, "SELECT filed_by FROM work_agent_filings WHERE ticket=@t", ("t", bug1)));
        await Pass(s);
        Assert.Equal(lead, await LeadOf(bug1));
        Assert.Equal(1L, await Arrivals(bug1));
        Assert.Equal(leads, await Leads());
        Assert.Equal(requests, await Requests());
        Assert.Equal("auto", (string?)(await s.Store.Views([bug1], default))[bug1]["filed"]);
        await TwoMorePasses(s, Snapshot);
        // Two more bugs while the first is open: both wait approved, both candidates at once.
        var bug2 = (Guid)(await s.Dispatch.Decide(Guid.NewGuid(), leadThread,
            FileChoice("bug", "DEMO: The water butt overflows onto the path.", lead), default, Filing(s)))["filed"]!;
        var bug3 = (Guid)(await s.Dispatch.Decide(Guid.NewGuid(), leadThread,
            FileChoice("bug", "DEMO: The shed door drags on the step since the rain.", lead), default, Filing(s)))["filed"]!;
        Assert.Equal(2L, await Count("SELECT count(*) FROM dispatch_candidates(@c)", ("c", await FilingConnection())));
        foreach (var bug in new[] { bug2, bug3 })
        {
            var view = (await s.Store.Views([bug], default))[bug];
            Assert.Equal(("waiting", "lead"), ((string?)view["state"], (string?)view["next"]));
        }
        // The next pass hands both to the same lead, while the first is still open: each told once, no new lead, no request.
        await Pass(s);
        Assert.Equal("ready", await State(bug1));
        foreach (var bug in new[] { bug2, bug3 })
        {
            Assert.Equal(lead, await LeadOf(bug));
            Assert.Equal(1L, await Arrivals(bug));
        }
        Assert.Equal(leads, await Leads());
        Assert.Equal(requests, await Requests());
        await TwoMorePasses(s, Snapshot);
        // The lead's own ticket and the first bug are done: the lead stays open while the other two are not finished.
        await MemoryRows.Run(fixture.Source, "UPDATE dispatch_leads SET created_at=created_at-interval '30 minutes'");
        var store = new MemoryStore(fixture.Source);
        await store.UpdateWork(s.App, item, null, "done", null, false, "DEMO: the roses are pruned.", null, AppCall, default);
        await store.UpdateWork(s.App, bug1, null, "done", null, false, "DEMO: the arch is braced.", null, AppCall, default);
        await Heard(lead);
        await Pass(s);
        Assert.Equal("running", await LeadState(lead));
        await store.UpdateWork(s.App, bug2, null, "done", null, false, "DEMO: the overflow is piped away.", null, AppCall, default);
        await Heard(lead);
        await Pass(s);
        Assert.Equal("running", await LeadState(lead));
        await TwoMorePasses(s, Snapshot);
        // The last one is done: with nothing waiting, the lead, told of every change, closes as it always did, and nothing
        // else moves.
        await store.UpdateWork(s.App, bug3, null, "done", null, false, "DEMO: the door is planed.", null, AppCall, default);
        await Heard(lead);
        await Pass(s);
        Assert.Equal("closed", await LeadState(lead));
        Assert.Equal("Every ticket it led is finished or withdrawn.", (string?)await MemoryRows.Scalar(fixture.Source, "SELECT reason FROM dispatch_leads WHERE id=@l", ("l", lead)));
        Assert.Equal(leads, await Leads());
        Assert.Equal(requests, await Requests());
        await TwoMorePasses(s, Snapshot);
    }

    async Task<string> LeadState(Guid lead) => (string)(await MemoryRows.Scalar(fixture.Source, "SELECT state FROM dispatch_leads WHERE id=@l", ("l", lead)))!;

    // The lead has been told every notice it had (the stand-in's lead stays mid-turn, so no wake reaches it): an untold
    // notice keeps a lead open for half an hour on its own, which is not what these tests look at.
    async Task Heard(Guid lead) => await MemoryRows.Run(fixture.Source,
        "UPDATE dispatch_log SET told_at=now() WHERE kind='notice' AND lead=@l AND told_at IS NULL AND closed_at IS NULL", ("l", lead));
    // The lead's last ticket is done in the same pass that would first see a bug filed meanwhile (the case that stranded two
    // bugs): the lead is not closed for having nothing left, the bug goes to it in that pass, and once the bug is done too
    // the lead closes as it always did.
    [PostgresFact] public async Task File_BugShipOn_TheLeadStaysOpenWhileAFiledBugWaits_ThenClosesAsBefore()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, true);
        var (item, _, leadThread) = await Handed(s, board, "Weed the borders.");
        var lead = (await LeadOf(item))!.Value;
        await MemoryRows.Run(fixture.Source, "UPDATE dispatch_leads SET created_at=created_at-interval '30 minutes'");
        var leads = await Leads();
        var requests = await Requests();
        var bug = (Guid)(await s.Dispatch.Decide(Guid.NewGuid(), leadThread,
            FileChoice("bug", "DEMO: The border edging lifts where the roots run; found while weeding.", lead), default, Filing(s)))["filed"]!;
        // Its own ticket is done as its verification makes it done: nothing to tell it.
        async Task Done(Guid ticket) => await MemoryRows.Run(fixture.Source, "UPDATE memory_work SET state='done' WHERE memory_id=@i", ("i", ticket));
        await Done(item);
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND lead=@l AND told_at IS NULL AND closed_at IS NULL", ("l", lead)));
        await Pass(s);
        Assert.Equal("running", await LeadState(lead));
        Assert.Equal(lead, await LeadOf(bug));
        Assert.Equal(1L, await Arrivals(bug));
        Assert.Equal(leads, await Leads());
        Assert.Equal(requests, await Requests());
        await TwoMorePasses(s, Snapshot);
        // The bug is done too and nothing waits: the lead, told of its arrival, closes at the next pass as it always did.
        await Done(bug);
        await Heard(lead);
        await Pass(s);
        Assert.Equal("closed", await LeadState(lead));
        Assert.Equal("Every ticket it led is finished or withdrawn.", (string?)await MemoryRows.Scalar(fixture.Source, "SELECT reason FROM dispatch_leads WHERE id=@l", ("l", lead)));
        await TwoMorePasses(s, Snapshot);
    }

    // A lead that could not take the bug is not kept open for it: its T3 thread settled, admission hands it nothing, so it
    // closes as it always did, and the bug waits approved for the next lead, with no lead launched and no request.
    [PostgresFact] public async Task File_BugShipOn_ALeadThatCannotTakeTheBug_ClosesAsBefore()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, true);
        var (item, _, leadThread) = await Handed(s, board, "Clear the gutters.");
        var lead = (await LeadOf(item))!.Value;
        await MemoryRows.Run(fixture.Source, "UPDATE dispatch_leads SET created_at=created_at-interval '30 minutes'");
        var leads = await Leads();
        var requests = await Requests();
        var bug = (Guid)(await s.Dispatch.Decide(Guid.NewGuid(), leadThread,
            FileChoice("bug", "DEMO: The downpipe bracket is loose; found while clearing.", lead), default, Filing(s)))["filed"]!;
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work SET state='done' WHERE memory_id=@i", ("i", item));
        t3.Threads[leadThread].Settled = true;
        await Heard(lead);
        await Pass(s);
        Assert.Equal("closed", await LeadState(lead));
        Assert.Null(await LeadOf(bug));
        Assert.Equal(0L, await Arrivals(bug));
        Assert.Equal("ready", await State(bug));
        Assert.Equal((leads, requests), (await Leads(), await Requests()));
        await TwoMorePasses(s, Snapshot);
    }

    // With no lead running agent-filed bugs stay approved and waiting, no lead is launched and the orchestrator is not
    // asked; the next lead the project gets takes all three in one pass.
    [PostgresFact] public async Task File_BugShipOn_NoLead_ThreeWait_TheNextLeadTakesAllThreeInOnePass()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, true);
        var bugs = new List<Guid>();
        foreach (var words in new[] { "DEMO: The greenhouse vent sticks shut; seen at noon.", "DEMO: The rain gauge cracked in the frost.",
            "DEMO: The potting bench light flickers when the heater runs." })
        {
            var filed = await OrchestratorFiles(s, "bug", words);
            Assert.True((bool)filed["approved"]!);
            bugs.Add((Guid)filed["filed"]!);
        }
        await Pass(s);
        await Pass(s);
        await Pass(s);
        Assert.Equal(0L, await Leads());
        Assert.Equal(0L, await Requests());
        foreach (var bug in bugs)
        {
            Assert.Null(await LeadOf(bug));
            var view = (await s.Store.Views([bug], default))[bug];
            Assert.Equal("waiting", (string?)view["state"]);
            Assert.Equal(DispatchStore.FiledWaits, (string?)view["reason"]);
        }
        // Another ticket's Good to go asks the orchestrator, which appoints a lead for that ticket; the bugs go to it too.
        var other = await Work(s, "Fix the cold frame lid.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{other}");
        await Pass(s);
        Assert.Equal(1L, await Requests());
        await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, new JsonObject
        {
            ["project"] = Demo, ["op"] = "appoint", ["title"] = "Greenhouse lead", ["baseRef"] = "main", ["reason"] = "DEMO one lead for the greenhouse.",
            ["tickets"] = new JsonArray(other.ToString("D")),
        }, default);
        await Pass(s);
        var lead = (await LeadOf(other))!.Value;
        foreach (var bug in bugs)
        {
            Assert.Equal(lead, await LeadOf(bug));
            Assert.Equal(1L, await Arrivals(bug));
        }
        Assert.Equal(1L, await Leads());
        Assert.Equal(1L, await Requests());
        await TwoMorePasses(s, Snapshot);
    }

    // The same bug in a project that does not ship on its own, and an agent-filed feature, wait for Good to go; a person's
    // own bug is not approved by this rule, even tagged agent-filed by a person.
    [PostgresFact] public async Task File_ShipOff_AFeature_AndAPersonsOwnBug_WaitForGoodToGo()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, false);
        var bugOff = (Guid)(await OrchestratorFiles(s, "bug", "DEMO: The bird bath leaks."))["filed"]!;
        await WorkReports.Rules(fixture.Source, Demo, true);
        var feature = (Guid)(await OrchestratorFiles(s, "feature", "DEMO: The path needs edging; found mowing."))["filed"]!;
        var own = await Work(s, "My own bug: the bench is wobbly.", type: "bug", state: "backlog");
        var tagged = (await new MemoryStore(fixture.Source).CreateWork(s.App, new("DEMO: A person's bug, tagged by them.", [Dispatcher.AgentFiledTag], Project: Demo),
            "bug", "backlog", null, null, AppCall, default)).Write.Id;
        await Pass(s);
        await Pass(s);
        foreach (var t in new[] { bugOff, feature, own, tagged })
        {
            Assert.Equal("backlog", await State(t));
            Assert.Equal(0L, await Count("SELECT count(*) FROM work_approvals WHERE ticket=@t", ("t", t)));
        }
        Assert.Equal(0L, await Count("SELECT count(*) FROM work_agent_filings WHERE ticket=ANY(@t)", ("t", new[] { own, tagged })));
        Assert.Equal("orchestrator", (string?)(await Dispatcher.Filings(fixture.Source, [feature], default))[feature]["by"]);
        await TwoMorePasses(s, Snapshot);
    }

    // A filing from anyone but the orchestrator or a lead of the project is not agent-filed: a lead of another thread's
    // call, a lead id that is no lead, a worker naming its lead, and create_work with the tag. Through the tool as a client
    // sends it (choice as JSON text, recorded so by T3), the orchestrator's filing is confirmed and saved.
    [PostgresFact] public async Task File_OnlyTheOrchestratorOrALead_TheToolAsClientsSendIt()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, false);
        var (item, _, leadThread) = await Handed(s, board, "Weed the beds.");
        var lead = (await LeadOf(item))!.Value;
        // Decide trusts its actor, so the check of who files is the decision's own too: a thread that is not the lead's.
        Assert.Contains(Dispatcher.NotYoursToFile, await Refused(() => s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Child,
            FileChoice("bug", "DEMO: Bed edging is lifting.", lead), default, Filing(s))));
        Assert.Contains(Dispatcher.NotYoursToFile, await Refused(() => s.Dispatch.Decide(Guid.NewGuid(), leadThread,
            FileChoice("bug", "DEMO: Bed edging is lifting."), default, Filing(s))));
        Assert.Equal(0L, await AgentFiled());

        await using var tools = await HandoffTools(s);
        // A lead id that is no lead: refused in the worker's words.
        var stranger = await tools.Raw("dispatch_handoff", new Dictionary<string, object?> { ["decisionId"] = Guid.NewGuid().ToString("D"),
            ["choice"] = FileChoice("bug", "DEMO: Bed edging is lifting.", Guid.NewGuid()).ToJsonString() });
        Assert.True(stranger.IsError);
        Assert.Contains("A worker tells its lead", MemoryToolClient.Text(stranger));
        // A worker names its lead, but the call is in the worker's own thread: never confirmed, nothing filed.
        var worker = Delegate(t3, leadThread, "t3/demo-beds");
        var asWorker = FileChoice("bug", "DEMO: Bed edging is lifting.", lead).ToJsonString();
        var decision = Guid.NewGuid();
        t3.Threads[worker].ToolActivity.Add(RecordedCall(t3, worker, decision, asWorker));
        var unconfirmed = await Handoff(tools, decision, asWorker);
        Assert.Equal(false, (bool?)unconfirmed["sourceConfirmed"]);
        // The first answer says what to do without reading as a refusal: the orchestrator or the lead repeats it (N2).
        Assert.Contains("If you are the orchestrator or this project's lead, repeat the identical call from your own thread; a worker tells its lead instead.",
            (string?)unconfirmed["detail"]);
        Assert.Equal(0L, await AgentFiled());
        // create_work with the tag, through the tool: refused, nothing saved.
        var tagged = await tools.Raw("create_work", new Dictionary<string, object?> { ["work_type"] = "bug", ["content"] = "DEMO: Bed edging is lifting.",
            ["project"] = Demo, ["tags"] = new[] { "agent-filed" } });
        Assert.True(tagged.IsError);
        Assert.Contains("refused", MemoryToolClient.Text(tagged));
        Assert.Contains("the orchestrator or a lead files with dispatch_handoff op file", MemoryToolClient.Text(tagged));
        Assert.Equal(0L, await AgentFiled());
        // The orchestrator files through the tool, choice as JSON text, recorded so in its own active run: confirmed and saved.
        var asOrchestrator = FileChoice("task", "DEMO: Bed labels have faded; seen while weeding.").ToJsonString();
        var filing = Guid.NewGuid();
        Assert.Equal(false, (bool?)(await Handoff(tools, filing, asOrchestrator))["sourceConfirmed"]);
        t3.Threads[FakeT3.Manual].ToolActivity.Add(RecordedCall(t3, FakeT3.Manual, filing, asOrchestrator));
        var answer = await Handoff(tools, filing, asOrchestrator);
        Assert.Equal(true, (bool?)answer["sourceConfirmed"]);
        var ticket = Guid.Parse((string)answer["filed"]!);
        Assert.Equal("backlog", (string?)answer["state"]);
        Assert.StartsWith("Filed: ticket", (string?)answer["status"]);
        Assert.Equal("in Backlog, waiting for the owner's Good to go", (string?)answer["tickets"]![0]!["delivery"]);
        Assert.Equal(1L, await AgentFiled());
        // The lead files through the tool from its own thread: confirmed and saved as the lead's.
        var asLead = FileChoice("improvement", "DEMO: The bed path floods; seen after rain.", lead).ToJsonString();
        var leadFiling = Guid.NewGuid();
        t3.Threads[leadThread].ToolActivity.Add(RecordedCall(t3, leadThread, leadFiling, asLead));
        var byLead = await Handoff(tools, leadFiling, asLead);
        Assert.Equal(true, (bool?)byLead["sourceConfirmed"]);
        Assert.Equal("lead", (string?)await MemoryRows.Scalar(fixture.Source, "SELECT filed_by FROM work_agent_filings WHERE ticket=@t",
            ("t", Guid.Parse((string)byLead["filed"]!))));
        // An update that keeps the mark a filed ticket has is accepted; adding it to another memory is not.
        var keep = await tools.Raw("update", new Dictionary<string, object?> { ["id"] = ticket.ToString("D"), ["tags"] = new[] { "agent-filed", "garden" } });
        Assert.True(keep.IsError != true, MemoryToolClient.Text(keep));
        var add = await tools.Raw("update", new Dictionary<string, object?> { ["id"] = item.ToString("D"), ["tags"] = new[] { "agent-filed" } });
        Assert.True(add.IsError);
    }
}
