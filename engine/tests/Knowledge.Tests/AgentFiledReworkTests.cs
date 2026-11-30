using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge;
using Knowledge.Connectors;
using Knowledge.Mcp;

namespace Knowledge.Tests;

// Agent-filed work, the review's findings (migration 117, docs/dev/dispatch.md, Filing what an agent finds): a bug its
// lead gives back goes to the orchestrator, while a later one goes to the lead at once (migration 119: together, no
// queue); a refusal after the save leaves no ticket; a retype by an AI frees no place; "approved on its own" is the
// approval in force; the project-lead fallback, every waiting bug a candidate at once and the database's own limit each
// proven; the auto-approval rule's approval is no review; only a
// person's own change of the ticket is one; a person's ticket is never recorded as filed; no lead-scope tag; a long
// finding sent as JSON text is confirmed and a too long one refused before it is looked for. Every name is made up.
public sealed partial class DispatchTests
{
    async Task<Guid> FilingConnection() => (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT connection_id FROM dispatch_settings LIMIT 1"))!;
    async Task<long> Candidates(Guid? ticket = null) => await Count(
        "SELECT count(*) FROM dispatch_candidates(@c) WHERE (@t::uuid IS NULL OR ticket=@t)", ("c", await FilingConnection()), ("t", ticket));

    // M1. A lead gives back a bug that was approved on its own: the orchestrator's request stays open and is told, the views
    // name the orchestrator, and a second filed bug goes to the lead at the next pass, not behind the one given back
    // (migration 119: together, no queue); two more passes move nothing.
    [PostgresFact] public async Task File_ALeadGivesBackAFiledBug_TheOrchestratorIsAsked_AndTheNextGoesToTheLeadAtOnce()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, true);
        var (_, _, leadThread) = await Handed(s, board, "Mend the trellis.");
        var lead = (await LeadOf((Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT ticket FROM work_approvals WHERE lead IS NOT NULL LIMIT 1"))!))!.Value;
        var bug1 = (Guid)(await s.Dispatch.Decide(Guid.NewGuid(), leadThread, FileChoice("bug", "DEMO: The trellis bolt sheared; seen at 08:00.", lead),
            default, Filing(s)))["filed"]!;
        await Pass(s);
        Assert.Equal(lead, await LeadOf(bug1));
        // The lead gives it back: not its to fix.
        await s.Dispatch.Decide(Guid.NewGuid(), leadThread, new JsonObject
        {
            ["project"] = Demo, ["op"] = "propose", ["lead"] = lead.ToString("D"), ["tickets"] = new JsonArray(bug1.ToString("D")),
            ["reason"] = "DEMO the bolt belongs to the fencing work.",
        }, default);
        await Pass(s);
        // The give-back's own request (the one before the lead was appointed is closed): open, and told to the orchestrator.
        var open = (await Notices()).Where(n => n.Event == "request" && !n.Closed).ToArray();
        Assert.Equal([("orchestrator", true)], open.Select(n => (n.Role, n.Told)).ToArray());
        var view = (await s.Store.Views([bug1], default))[bug1];
        Assert.Equal(("waiting", "orchestrator", "agent"), ((string?)view["state"], (string?)view["next"], (string?)view["filed"]));
        Assert.False((bool)(await Dispatcher.Filings(fixture.Source, [bug1], default))[bug1]["auto"]!);
        // A second filed bug goes to the lead at the next pass, while the one given back waits for the orchestrator.
        var bug2 = (Guid)(await s.Dispatch.Decide(Guid.NewGuid(), leadThread, FileChoice("bug", "DEMO: The gate latch rusted through.", lead),
            default, Filing(s)))["filed"]!;
        Assert.Equal(1L, await Candidates(bug2));
        await Pass(s);
        Assert.Equal(lead, await LeadOf(bug2));
        Assert.Equal(1L, await Arrivals(bug2));
        Assert.Null(await LeadOf(bug1));
        await TwoMorePasses(s, Snapshot);
        Assert.Contains(await Notices(), n => n.Event == "request" && !n.Closed);
        // The orchestrator routes the first back: both are the lead's.
        await s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, new JsonObject
        {
            ["project"] = Demo, ["op"] = "route", ["lead"] = lead.ToString("D"), ["tickets"] = new JsonArray(bug1.ToString("D")), ["reason"] = "DEMO yours after all.",
        }, default);
        await Pass(s);
        Assert.Equal(lead, await LeadOf(bug1));
        Assert.Equal(lead, await LeadOf(bug2));
        await TwoMorePasses(s, Snapshot);
    }

    // S1. A refusal after the ticket was saved (the record refused by the database) leaves no ticket, is recorded like any
    // refused decision, and a retry of the same decision answers the same refusal.
    [PostgresFact] public async Task File_ARefusalAfterTheSave_LeavesNoTicket_IsRecorded_AndARetryAnswersTheSame()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        await Work(s, "Prune the hedge.");
        var id = Guid.NewGuid();
        var choice = FileChoice("task", "DEMO: The hedge trimmer cable is nicked; found while pruning.");
        Dispatcher.FileFault.Value = "record";
        string refused;
        try { refused = await Refused(() => s.Dispatch.Decide(id, FakeT3.Manual, choice, default, Filing(s))); }
        finally { Dispatcher.FileFault.Value = null; }
        Assert.Equal("This filing was refused: A stand-in refusal of the record. Nothing was filed.", refused);
        Assert.Equal(0L, await AgentFiled());
        Assert.Equal(0L, await Count("SELECT count(*) FROM memories WHERE content LIKE 'DEMO: The hedge trimmer cable%'"));
        Assert.Equal(refused, (string?)await MemoryRows.Scalar(fixture.Source,
            "SELECT result->>'error' FROM dispatch_log WHERE kind='decision' AND event='refused' AND decision=@d", ("d", id)));
        Assert.Equal(refused, await Refused(() => s.Dispatch.Decide(id, FakeT3.Manual, choice.DeepClone().AsObject(), default, Filing(s))));
        Assert.Equal(0L, await AgentFiled());
    }

    // S2. An AI client's retype of a filed feature to a bug frees no place; a person's retype is a review and does.
    [PostgresFact] public async Task File_Limit_AnAgentsRetypeToBugFreesNothing()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        await Work(s, "Water the ferns.");
        var feature = (Guid)(await OrchestratorFiles(s, "feature", "DEMO: The pond needs a net; found leaves in it."))["filed"]!;
        await OrchestratorFiles(s, "improvement", "DEMO: The shed light timer drifts.");
        await OrchestratorFiles(s, "task", "DEMO: Sort the plant labels.");
        var store = new MemoryStore(fixture.Source);
        await store.UpdateWork(s.House, feature, "bug", null, null, false, null, await Rev(feature), MemoryLogins.Mcp, default);
        Assert.Equal(3L, await Waiting());
        Assert.Contains("waiting for a person's review", await Refused(() => OrchestratorFiles(s, "task", "DEMO: Wash the pots.")));
        await store.UpdateWork(s.App, feature, "feature", null, null, false, null, await Rev(feature), AppCall, default);
        Assert.Equal(2L, await Waiting());
    }

    // S3. "Approved on its own" is the approval in force: Undo leaves the record (approved) but not auto, and a Good to go
    // after it is the orchestrator's like any other.
    [PostgresFact] public async Task File_ApprovedOnItsOwn_IsTheApprovalInForce_NotTheRecord()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, true);
        var bug = (Guid)(await OrchestratorFiles(s, "bug", "DEMO: The water pump hums at night."))["filed"]!;
        Assert.Equal((true, true), ((bool)(await Dispatcher.Filings(fixture.Source, [bug], default))[bug]["approved"]!,
            (bool)(await Dispatcher.Filings(fixture.Source, [bug], default))[bug]["auto"]!));
        Assert.Equal("auto", (string?)(await s.Store.Views([bug], default))[bug]["filed"]);
        // Undo: back in Backlog, still approved when filed, no longer approved on its own.
        await Receipt(s, board, $"dispatch/1 {Demo} -{bug}");
        Assert.Equal("backlog", await State(bug));
        var after = (await Dispatcher.Filings(fixture.Source, [bug], default))[bug];
        Assert.Equal((true, false), ((bool)after["approved"]!, (bool)after["auto"]!));
        // Good to go: an approval of the board, waiting for a lead, the orchestrator's next action.
        await Receipt(s, board, $"dispatch/1 {Demo} +{bug}");
        var view = (await s.Store.Views([bug], default))[bug];
        Assert.Equal(("waiting", "orchestrator", "agent"), ((string?)view["state"], (string?)view["next"], (string?)view["filed"]));
        Assert.Null(view["reason"]);
        await Pass(s);
        Assert.Contains(await Notices(), n => n.Event == "request" && n.Role == "orchestrator" && !n.Closed);
    }

    // S4. With several leads and none that fits by itself, an agent-filed bug goes to the project lead.
    [PostgresFact] public async Task File_SeveralLeads_TheFiledBugGoesToTheProjectLead()
    {
        var (s, _, _, l1, _, _) = await ThreeLeads();
        await WorkReports.Rules(fixture.Source, Demo, true);
        Assert.True((bool)(await MemoryRows.Scalar(fixture.Source, "SELECT project_lead FROM dispatch_leads WHERE id=@l", ("l", l1.Id)))!);
        var bug = (Guid)(await OrchestratorFiles(s, "bug", "DEMO: The checkout button double charges once in ten."))["filed"]!;
        await Pass(s);
        Assert.Equal(l1.Id, await LeadOf(bug));
        Assert.Equal(1L, await Arrivals(bug));
        await TwoMorePasses(s, Snapshot);
    }

    // S4, as migration 119 changed it: with two agent-filed bugs waiting and no lead, both are candidates at
    // once, dispatch status counts both waiting for a lead, and an appointment that takes every waiting ticket takes both.
    [PostgresFact] public async Task File_TwoWaiting_BothAreCandidates_AnAppointmentTakesBoth()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, true);
        var older = (Guid)(await OrchestratorFiles(s, "bug", "DEMO: The sensor reads 0 at dawn."))["filed"]!;
        var newer = (Guid)(await OrchestratorFiles(s, "bug", "DEMO: The valve sticks half open."))["filed"]!;
        Assert.Equal((2L, 1L, 1L), (await Candidates(), await Candidates(older), await Candidates(newer)));
        var (_, status) = await Command("", "status");
        Assert.Contains("2 wait for a lead", status);
        await Appoint(s, Demo, "Sensor lead");
        var lead = await LeadOf(older);
        Assert.NotNull(lead);
        Assert.Equal(lead, await LeadOf(newer));
    }

    // S4. The database's own limit: a 4th filing that is not a bug is refused by work_agent_file itself, the 3 ids its hint.
    // N4. A ticket not saved for this filing (a person's own) is never recorded as filed, whoever calls.
    [PostgresFact] public async Task File_TheDatabasesOwnLimit_AndOnlyTheTicketSavedForTheFiling()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        var open = new List<Guid>();
        foreach (var words in new[] { "DEMO: Bench slats loose.", "DEMO: Gate hinge squeaks.", "DEMO: Path light flickers." })
            open.Add((Guid)(await OrchestratorFiles(s, "task", words))["filed"]!);
        var principal = await new Principals(fixture.Source).System(Dispatcher.PrincipalName, default);
        var connection = await FilingConnection();
        async Task<Npgsql.PostgresException> Record(Guid ticket, Guid decision) => await Assert.ThrowsAsync<Npgsql.PostgresException>(() => MemoryRows.Run(fixture.Source,
            "SELECT work_agent_file(@p,@t,@d,@c,'orchestrator',NULL,@th,'[]')", ("p", principal), ("t", ticket), ("d", decision), ("c", connection),
            ("th", FakeT3.Manual)));
        // A ticket saved as the engine saves a filing, past the C# check: the database refuses it at the limit.
        var decision = Guid.NewGuid();
        var saved = (await new MemoryStore(fixture.Source).CreateWork(s.House, new("DEMO: Mower blade chipped.", [Dispatcher.AgentFiledTag], "shared", Project: Demo,
            Source: "dispatch"), "task", "backlog", null, null, new MemoryCall("mcp", "DEMO client", $"dispatch-file:{decision:N}"), default)).Write.Id;
        var limit = await Record(saved, decision);
        Assert.Equal(("22023", "This project has 3 agent-filed tickets waiting for a person's review: nothing was filed"), (limit.SqlState, limit.MessageText));
        Assert.Equal(open.Order(), limit.Hint!.Split(',').Select(Guid.Parse).Order());
        // A person's own Backlog bug, under any decision: refused, so never approved by this rule.
        var own = await Work(s, "My own bug: the hose leaks.", type: "bug", state: "backlog");
        var other = await Record(own, Guid.NewGuid());
        Assert.Equal("Only the ticket saved for this filing is filed for an agent", other.MessageText);
        Assert.Equal(0L, await Count("SELECT count(*) FROM work_agent_filings WHERE ticket=ANY(@t)", ("t", new[] { own, saved })));
    }

    // S5. The auto-approval rule's approval of a filed feature an AI moved to Ready is no review: it still counts.
    [PostgresFact] public async Task File_TheAutoApprovalRulesApproval_IsNoReview()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        await WorkReports.Rules(fixture.Source, Demo, false, "feature");
        var feature = (Guid)(await OrchestratorFiles(s, "feature", "DEMO: The greenhouse needs a second vent."))["filed"]!;
        await new MemoryStore(fixture.Source).UpdateWork(s.House, feature, null, "ready", null, false, null, await Rev(feature), MemoryLogins.Mcp, default);
        await Pass(s);
        Assert.Equal("standing", (string?)await MemoryRows.Scalar(fixture.Source, "SELECT source FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL", ("t", feature)));
        Assert.Equal(1L, await Waiting());
    }

    // N1. Only a person's own change of the ticket is a review: an event a change elsewhere wrote on it (a copy flag taken
    // off) is not.
    [PostgresFact] public async Task File_OnlyAPersonsOwnChangeOfTheTicket_IsAReview()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        var task = (Guid)(await OrchestratorFiles(s, "task", "DEMO: Re-hang the tool rack."))["filed"]!;
        async Task Event(string name) => await MemoryRows.Run(fixture.Source, """
            INSERT INTO memory_events(memory_id,subject_id,revision,event,principal_id,channel,client,detail)
            SELECT m.id,m.subject_id,m.revision,@e,@p,'app','DEMO app','{}' FROM memories m WHERE m.id=@t
            """, ("e", name), ("p", s.App), ("t", task));
        await Event("unflagged");
        await Event("duplicate_flagged");
        Assert.Equal(1L, await Waiting());
        await Event("updated");
        Assert.Equal(0L, await Waiting());
    }

    // N5. A filing takes no lead-scope tag: an agent-filed bug goes to the project's lead.
    [PostgresFact] public async Task File_ALeadScopeTag_IsRefused()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        var choice = FileChoice("bug", "DEMO: The billing page shows two totals.");
        choice["tags"] = new JsonArray("lead-scope:billing");
        Assert.Contains("no lead-scope tag", await Refused(() => s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, choice, default, Filing(s))));
        Assert.Equal(0L, await AgentFiled());
    }

    // N8, and S4's remember: a long finding full of quotes and new lines, sent as JSON text, recorded as T3 records the call
    // (pretty-printed, escaped once more, at most 16,000 characters an item read whole), is confirmed and filed; one too long
    // for that record is refused before it is looked for; remember with the tag is refused.
    [PostgresFact] public async Task File_ALongFindingAsJsonText_IsConfirmed_ATooLongOneIsRefused_AndRememberRefusesTheTag()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Pooled(s, t3);
        await Work(s, "Keep the beds weeded.");
        await using var tools = await HandoffTools(s);
        var line = "DEMO: the log said \"timeout\" at 07:10; then \"retry\" twice\\n and \"gave up\".\n";
        var content = string.Concat(Enumerable.Repeat(line, Dispatcher.MaxFiledChars / line.Length + 1))[..(Dispatcher.MaxFiledChars - 10)].TrimEnd();
        var choice = FileChoice("task", content);
        choice["differs"] = new JsonArray(new JsonObject { ["ticket"] = Guid.NewGuid().ToString("D"), ["why"] = "DEMO: a \"different\" thing." });
        var text = choice.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        Assert.True(text.Length <= Dispatcher.MaxFiledChoiceChars, $"{text.Length}");
        var decision = Guid.NewGuid();
        // As T3 records the call: its tool name, the input as sent, pretty-printed by JSON.stringify(value, null, 2).
        var recorded = JsonSerializer.Serialize(new JsonObject { ["toolName"] = "mcp__demo_server__dispatch_handoff",
            ["input"] = new JsonObject { ["decisionId"] = decision.ToString("D"), ["choice"] = text }, ["output"] = null },
            new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        Assert.True(recorded.Length < 16000 - 2000, $"{recorded.Length}: room for Rhythm's answer beside it");
        Assert.Equal(false, (bool?)(await Handoff(tools, decision, text))["sourceConfirmed"]);
        t3.Threads[FakeT3.Manual].ToolActivity.Add(new JsonObject
        {
            ["sourceThreadId"] = FakeT3.Manual, ["runId"] = t3.Threads[FakeT3.Manual].Runs[^1].Id, ["type"] = "dynamic_tool", ["visibility"] = "local",
            ["status"] = "running", ["text"] = recorded,
        });
        var answer = await Handoff(tools, decision, text);
        Assert.Equal(true, (bool?)answer["sourceConfirmed"]);
        Assert.Equal(1L, await AgentFiled());
        // Too long as sent: refused in words that say why, never left unconfirmable.
        var huge = FileChoice("task", string.Concat(Enumerable.Repeat("DEMO plain evidence line. ", 200))[..Dispatcher.MaxFiledChars]);
        huge["differs"] = new JsonArray([.. Enumerable.Range(0, 8).Select(_ => (JsonNode)new JsonObject { ["ticket"] = Guid.NewGuid().ToString("D"),
            ["why"] = string.Concat(Enumerable.Repeat("DEMO why. ", 25)).Trim() })]);
        var hugeText = huge.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        Assert.InRange(hugeText.Length, Dispatcher.MaxFiledChoiceChars + 1, Dispatcher.MaxChoiceChars);
        var refused = await tools.Raw("dispatch_handoff", new Dictionary<string, object?> { ["decisionId"] = Guid.NewGuid().ToString("D"), ["choice"] = hugeText });
        Assert.True(refused.IsError, MemoryToolClient.Text(refused));
        Assert.Contains($"A filing is at most {Dispatcher.MaxFiledChoiceChars} characters as sent", MemoryToolClient.Text(refused));
        Assert.Equal(1L, await AgentFiled());
        // remember with the tag, through the tool: refused, nothing saved.
        var remembered = await tools.Raw("remember", new Dictionary<string, object?> { ["content"] = "DEMO: a note.", ["tags"] = new[] { "agent-filed" } });
        Assert.True(remembered.IsError);
        Assert.Contains("the orchestrator or a lead files with dispatch_handoff op file", MemoryToolClient.Text(remembered));
        Assert.Equal(0L, await Count("SELECT count(*) FROM memories WHERE content='DEMO: a note.'"));
    }
}
