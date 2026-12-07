using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// This test sets up household memberships and a person's private project with the same slug as the
// shared project. Give it its own database, so other dispatch tests see only their own projects.
[Collection(SharedStateCollection.Name)]
public sealed class DispatchWorkBindingTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    [PostgresFact]
    public async Task WorkBinding_AuthenticatedWorkerCanClaimAndReportOnlyItsCurrentHouseholdAssignment()
    {
        using var dispatch = new DispatchTests(fixture);
        await dispatch.CheckWorkBinding();
    }
}

public sealed partial class DispatchTests
{
    internal async Task CheckWorkBinding()
    {
        var t3 = new FakeT3();
        await using var login = await TestLogin.Make(fixture.Source, fixture.Name);
        var database = new Database(login.Source);
        var s = await Start(t3, database: database);
        var (_, board) = await Pooled(s, t3);
        var author = await Scoped.Principal(fixture.Source, "gate-author", "harness", "alex");
        var ticket = await Work(s with { House = author }, "Repair the garden gate.");
        var authorless = await Work(s, "Unpainted gate.");
        var unapproved = await Work(s with { House = author }, "A gate without approval.");
        var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{ticket} +{authorless}");
        await Appoint(s, Demo);
        await s.Dispatch.Tick(default);
        var lead = (await LeadThread(ticket))!;
        var branch = "t3/garden-gate";
        var worker = Delegate(t3, lead, branch);
        var sibling = Delegate(t3, lead, "t3/other-worker");
        await Scoped.Members(fixture.Source, "alex", "sam");
        await Scoped.Mode(fixture.Source, "on");
        try
        {
            var privateTicket = (await new MemoryStore(fixture.Source).CreateWork(author,
                new("DEMO private gate", [], "private", Project: Demo), "task", "ready", null, null, MemoryLogins.Mcp, default)).Write.Id;
            await using var tools = await HandoffTools(s, database);
            JsonObject ClaimArgs(Guid t, int revision) => new()
            {
                ["id"] = t,
                ["expected_revision"] = revision,
                ["label"] = Label(grant),
                ["branch"] = branch
            };
            var claim = ClaimArgs(ticket, await Rev(ticket));
            var unassigned = await tools.Refused("claim_work", claim);
            Assert.Equal("forbidden", (string?)unassigned["code"]);
            Assert.Contains("assign your thread", (string)unassigned["error"]!);
            Assert.Equal("forbidden", (string?)(await tools.Refused("claim_work", ClaimArgs(unapproved, 1)))["code"]);
            Assert.Equal("unknown", (string?)(await tools.Refused("claim_work", ClaimArgs(privateTicket, 1)))["code"]);

            async Task Bind(Guid t)
            {
                var decision = Guid.NewGuid();
                var choice = new JsonObject
                {
                    ["op"] = "assign",
                    ["project"] = Demo,
                    ["lead"] = await LeadOf(t),
                    ["tickets"] = new JsonArray(t),
                    ["grant"] = grant,
                    ["thread"] = worker,
                    ["target"] = "alpha"
                }.ToJsonString();
                t3.Threads[sibling].ToolActivity.Add(RecordedCall(t3, sibling, decision, choice));
                Assert.Equal(false, (bool?)(await Handoff(tools, decision, choice))["sourceConfirmed"]);
                t3.Threads[lead].ToolActivity.Add(RecordedCall(t3, lead, decision, choice));
                Assert.Equal(true, (bool?)(await Handoff(tools, decision, choice))["sourceConfirmed"]);
            }
            // The source-confirmed lead records a model and rationale through the restricted engine login.
            var selectionId = Guid.NewGuid();
            var selection = new JsonObject
            {
                ["op"]="select", ["project"]=Demo, ["lead"]=await LeadOf(ticket), ["grant"]=grant, ["tickets"]=new JsonArray(ticket),
                ["selection"]=new JsonObject { ["instance"]="acct-a", ["model"]="model-one", ["effort"]="high", ["reason"]="A small gate repair." }
            }.ToJsonString();
            t3.Threads[lead].ToolActivity.Add(RecordedCall(t3,lead,selectionId,selection));
            var chosen = await Handoff(tools,selectionId,selection);
            Assert.Equal("alpha",(string?)chosen["name"]);
            Assert.Equal("A small gate repair.",(string?)chosen["reason"]);
            var mismatch = Guid.NewGuid();
            var assign = new JsonObject { ["op"]="assign", ["project"]=Demo, ["lead"]=await LeadOf(ticket), ["tickets"]=new JsonArray(ticket),
                ["grant"]=grant, ["thread"]=worker, ["target"]="alpha" }.ToJsonString();
            t3.Selections.Add((worker,JsonNode.Parse("""{"instanceId":"acct-a","model":"model-one","options":[{"id":"effort","value":"low"}]}""")!.AsObject()));
            t3.Threads[lead].ToolActivity.Add(RecordedCall(t3,lead,mismatch,assign));
            var refused = await tools.Raw("dispatch_handoff",new Dictionary<string,object?> { ["decisionId"]=mismatch.ToString("D"), ["choice"]=assign });
            Assert.True(refused.IsError);
            Assert.Contains("actual account, model and effort",MemoryToolClient.Text(refused));
            t3.Selections.RemoveAll(x => x.Thread == worker);
            await Bind(ticket);
            async Task<(JsonObject Confirm, JsonObject Event)> Prepare(string tool, JsonObject args)
            {
                var first = await tools.Ok(tool, args);
                Assert.Equal("confirm_work", (string?)first["status"]);
                var confirm = (JsonObject)args.DeepClone();
                confirm["dispatch_proof"] = first["dispatch_proof"]!.DeepClone();
                var pending = await tools.Ok(tool, confirm);
                Assert.Equal("awaiting_source", (string?)pending["status"]);
                return (confirm, FakeT3.RhythmCall(t3, worker, tool, confirm, pending));
            }
            async Task<JsonObject> Confirm(string tool, JsonObject args)
            {
                var (confirmed, activity) = await Prepare(tool, args);
                t3.Threads[worker].ToolActivity.Add(activity);
                return await tools.Ok(tool, confirmed);
            }
            var (request, recorded) = await Prepare("claim_work", claim);
            var privateRequest = (JsonObject)request.DeepClone();
            privateRequest["id"] = privateTicket;
            Assert.Equal("forbidden", (string?)(await tools.Refused("claim_work", privateRequest))["code"]);
            var elsewhere = (JsonObject)recorded.DeepClone();
            elsewhere["sourceThreadId"] = sibling;
            elsewhere["runId"] = t3.Threads[sibling].Runs[^1].Id;
            t3.Threads[sibling].ToolActivity.Add(elsewhere);
            t3.Threads[worker].ToolActivity.Add((JsonObject)elsewhere.DeepClone());
            Assert.Equal("awaiting_source", (string?)(await tools.Ok("claim_work", request))["status"]);
            Assert.Equal(0L, await Count("SELECT count(*) FROM memory_work_claims WHERE memory_id=@t", ("t", ticket)));
            t3.Threads[worker].ToolActivity.Add(recorded);
            var activeRun = t3.Threads[worker].Runs[^1].Id;
            t3.RunTargets[activeRun] = ("acct-b", "model-two");
            Assert.Equal("pinned", (string?)(await tools.Refused("claim_work", request))["code"]);
            t3.RunTargets[activeRun] = ("acct-a", "model-one");
            var otherBranch = (JsonObject)request.DeepClone();
            otherBranch["branch"] = "other";
            Assert.Equal("forbidden", (string?)(await tools.Refused("claim_work", otherBranch))["code"]);
            var claimed = await tools.Ok("claim_work", request);
            var claimId = (Guid)claimed["claim"]!["id"]!;
            Assert.Equal(claimId, (Guid)(await tools.Ok("claim_work", request))["claim"]!["id"]!);
            // The binding opens only the work writers. The ticket's words are a team record's (migration 146: any login that
            // reads Family may change them); its status keeps the author lock.
            Assert.Equal("forbidden", (string?)(await tools.Refused("set_status", new { id = ticket, status = "canonical" }))["code"]);
            JsonObject Report(string kind) => new()
            {
                ["report_id"] = Guid.NewGuid(),
                ["ticket"] = ticket,
                ["claim_id"] = claimId,
                ["expected_revision"] = (int)claimed["revision"]!,
                ["kind"] = kind,
                ["outcome"] = "DEMO repaired the gate."
            };
            Assert.Equal("alex", await MemoryRows.Scalar(fixture.Source, "SELECT author_id FROM memories WHERE id=@i", ("i", ticket)));
            Assert.Equal(s.House, await MemoryRows.Scalar(fixture.Source, "SELECT claimed_by FROM memory_work_claims WHERE claim_id=@i", ("i", claimId)));
            Assert.Equal(worker, await MemoryRows.Scalar(fixture.Source, "SELECT thread FROM dispatch_claim_threads WHERE claim_id=@i", ("i", claimId)));
            var (report, reportEvent) = await Prepare("report_work", Report("receipt"));
            var otherReport = (JsonObject)reportEvent.DeepClone();
            otherReport["sourceThreadId"] = sibling;
            otherReport["runId"] = t3.Threads[sibling].Runs[^1].Id;
            t3.Threads[sibling].ToolActivity.Add(otherReport);
            Assert.Equal("awaiting_source", (string?)(await tools.Ok("report_work", report))["status"]);
            t3.Threads[worker].ToolActivity.Add(reportEvent);
            var receipt = await tools.Ok("report_work", report);
            Assert.Equal(s.House, await MemoryRows.Scalar(fixture.Source, "SELECT principal_id FROM work_receipts WHERE report=@i", ("i", (Guid)receipt["report_id"]!)));
            // The binding remains usable after the engine moves this already-claimed worker on a usage stop.
            var models = s.Dispatch.Models;
            var connection = await Conn();
            await models.AddMove(connection,worker,"worker","limit",("acct-a","model-one","alpha"),("acct-b","model-two","high","beta"),
                activeRun,ModelMove.Done,"demo-proof-move-" + Guid.NewGuid().ToString("N"),default);
            t3.RunTargets[activeRun] = ("acct-b","model-two");
            t3.Threads[worker].Provider = "acct-b"; t3.Threads[worker].Model = "model-two";
            var closing = await Confirm("report_work", Report("closing"));
            t3.RunTargets[activeRun] = ("acct-a","model-one");
            t3.Threads[worker].Provider = "acct-a"; t3.Threads[worker].Model = "model-one";
            Assert.Equal("review", (string?)closing["tickets"]![0]!["state"]);
            Assert.Equal(3L, await Count("SELECT count(*) FROM dispatch_work_actions WHERE ticket=@t AND worker=@w AND principal_id=@p",
                ("t", ticket), ("w", worker), ("p", s.House)));

            await Bind(authorless);
            var opened = await Confirm("claim_work", ClaimArgs(authorless, await Rev(authorless)));
            var held = (Guid)opened["claim"]!["id"]!;
            var renew = new JsonObject { ["id"] = authorless, ["claim_id"] = held };
            Assert.True((bool)(await Confirm("claim_work", renew))["claim"]!["renewed"]!);
            await Confirm("release_work", renew);
            var reclaimed = await Confirm("claim_work", ClaimArgs(authorless, await Rev(authorless)));
            held = (Guid)reclaimed["claim"]!["id"]!;
            renew["claim_id"] = held;
            var step = Report("receipt");
            step["ticket"] = authorless; step["claim_id"] = held; step["expected_revision"] = await Rev(authorless);
            var (stale, observed) = await Prepare("report_work", step);
            t3.Threads[worker].ToolActivity.Add(observed);
            var (renewRequest, renewEvent) = await Prepare("claim_work", renew);
            t3.Threads[worker].ToolActivity.Add(renewEvent);
            var operatorId = await new Principals(login.Source).System(Dispatcher.OperatorName, default);
            var ended = await s.Store.EndTicket(operatorId, authorless, "DEMO owner withdrew the work.", default);
            Assert.True((bool)ended["withdrawn"]!);
            Assert.Equal("forbidden", (string?)(await tools.Refused("claim_work", renewRequest))["code"]);
            Assert.Equal("forbidden", (string?)(await tools.Refused("report_work", stale))["code"]);
            Assert.Equal("forbidden", (string?)(await tools.Refused("report_work", step))["code"]);
            Assert.Equal(0L, await Count("SELECT count(*) FROM work_receipts WHERE report=@r", ("r", (Guid)step["report_id"]!)));
        }
        finally { await Scoped.Mode(fixture.Source, "off"); }
    }
}
