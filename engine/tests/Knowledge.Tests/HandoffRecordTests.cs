using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// Rhythm confirms a dispatch_handoff call from T3's own record of it in the caller's thread (docs/dev/dispatch.md, The
// hand-off tool): a running call by its input, a finished one by Rhythm's answer, in each shape T3 0.1.13 records it
// (T3Fakes.RhythmCall): Claude's {content: [its text block], _meta} for this tool, which returns no structured content,
// and {content: "<text>", _meta, structuredContent} as for a tool that does; Codex's content blocks or structured answer.
// A refused call, a call for another decision or choice, one of an earlier run and another thread's call never confirm.
// Every thread, id and word is made up.
public sealed class HandoffRecordTests
{
    const string Lead = "thread-demo-lead", Other = "thread-demo-other";
    static readonly Guid Decision = Guid.Parse("3c1d5e7f-9a2b-4c4d-8e6f-0a1b2c3d4e5f"), Another = Guid.Parse("7a6b5c4d-3e2f-4a1b-9c8d-7e6f5a4b3c2d"),
        Filed = Guid.Parse("5e4d3c2b-1a09-4f8e-a7d6-c5b4a3928170");
    static readonly JsonObject Choice = new()
    {
        ["project"] = "demo-garden", ["op"] = "file", ["lead"] = "2b3c4d5e-6f70-4a81-92a3-b4c5d6e7f809", ["work_type"] = "bug",
        ["content"] = "DEMO: the pond pump trips its fuse at 07:10; seen twice this morning.",
    };

    static FakeT3 T3()
    {
        var t3 = new FakeT3();
        foreach (var id in new[] { Lead, Other })
            t3.Threads[id] = new() { Id = id, Project = FakeT3.MappedProject, Title = "DEMO lead", Status = "running", Runs = [($"run-{id}-1", "running", null)] };
        return t3;
    }

    static JsonObject Input(Guid decision, JsonObject? choice = null) => new() { ["decisionId"] = decision.ToString("D"), ["choice"] = (choice ?? Choice).DeepClone() };

    // Rhythm's answers as the tool gives them: the decision applied, and the read-only first answer that asks for a retry.
    static JsonObject Applied(Guid decision) => new()
    {
        ["decisionId"] = decision.ToString("D"), ["sourceConfirmed"] = true, ["status"] = "DEMO filed: the bug is approved on its own.",
        ["tickets"] = new JsonArray(new JsonObject { ["ticket"] = Filed.ToString("D"), ["delivery"] = "lead notified", ["grantActive"] = true }),
        ["filed"] = Filed.ToString("D"), ["type"] = "bug", ["state"] = "ready", ["approved"] = true,
    };
    static JsonObject Awaiting(Guid decision) => new()
    {
        ["decisionId"] = decision.ToString("D"), ["sourceConfirmed"] = false, ["status"] = Dispatcher.AwaitingSource,
        ["detail"] = "Repeat the identical call now from the responsible thread in this active run. This response authorizes no work.",
    };

    // The engine's own check, over the stand-in's t3_thread_read as the engine's read reaches it.
    static Task<bool> Called(FakeT3 t3, string thread = Lead, Guid? decision = null) =>
        T3Runtime.CalledHandoff((args, _) => Task.FromResult(t3.Read(args)), thread, decision ?? Decision, (JsonObject)Choice.DeepClone(), default);

    static JsonObject Recorded(JsonObject item) => JsonNode.Parse((string)item["text"]!)!.AsObject();

    // The shapes, read whole: this tool's real one first (no structured content), then the shape of a tool with structured
    // content. Each finished call whose answer applied the decision, or gave the first read-only answer, confirms it.
    [Fact] public async Task A_finished_call_is_confirmed_in_each_clients_shape()
    {
        foreach (var codex in new[] { false, true })
            foreach (var structured in new[] { false, true })
                foreach (var answer in new[] { Applied(Decision), Awaiting(Decision) })
                {
                    var t3 = T3();
                    var item = FakeT3.RhythmCall(t3, Lead, "dispatch_handoff", Input(Decision), answer, codex, structured: structured);
                    var output = Recorded(item)["output"];
                    // The stand-in records what T3 records: Claude's content blocks with no structured content for this tool.
                    if (!codex && !structured) Assert.True(output is JsonObject { Count: 2 } o && o["content"] is JsonArray && o["_meta"] is JsonObject, output?.ToJsonString());
                    if (codex && !structured) Assert.IsType<JsonArray>(output);
                    t3.Threads[Lead].ToolActivity.Add(item);
                    Assert.True(await Called(t3), $"codex {codex}, structured {structured}: {output?.ToJsonString()}");
                }
    }

    // A call still running: T3 records its input and no output yet, from either client; its input confirms it.
    [Fact] public async Task A_running_call_is_confirmed_by_its_input()
    {
        foreach (var codex in new[] { false, true })
        {
            var t3 = T3();
            var item = FakeT3.RhythmCall(t3, Lead, "dispatch_handoff", Input(Decision), Applied(Decision), codex, status: "running", structured: false);
            Assert.False(Recorded(item).ContainsKey("output"));
            t3.Threads[Lead].ToolActivity.Add(item);
            Assert.True(await Called(t3), $"codex {codex}");
        }
    }

    // Nothing else confirms: a refused call (failed, as each client records it, or finished with an error for an answer), an
    // answer for another decision or one missing what an answer has, a call for another decision or choice, a call of an
    // earlier run, and another thread's call, whether in its own thread or shown in this one as a child's or a message's.
    [Fact] public async Task A_refused_call_or_another_threads_call_never_confirms()
    {
        foreach (var codex in new[] { false, true })
        {
            async Task<bool> Only(Func<FakeT3, JsonObject> make, string read = Lead)
            {
                var t3 = T3();
                var item = make(t3);
                t3.Threads[(string)item["sourceThreadId"]! == Other ? Other : Lead].ToolActivity.Add(item);
                return await Called(t3, read);
            }
            JsonObject Finished(FakeT3 t3, JsonObject answer, Guid? decision = null, JsonObject? choice = null, string thread = Lead, bool structured = false) =>
                FakeT3.RhythmCall(t3, thread, "dispatch_handoff", Input(decision ?? Decision, choice), answer, codex, structured: structured);

            Assert.False(await Only(t3 => FakeT3.FailedRhythmCall(t3, Lead, "dispatch_handoff", Input(Decision),
                "This project has 3 agent-filed tickets waiting for a person's review.", codex)), $"codex {codex}: failed");
            foreach (var structured in new[] { false, true })
            {
                Assert.False(await Only(t3 => Finished(t3, new JsonObject { ["error"] = "refused", ["error_code"] = "invalid_request" }, structured: structured)));
                Assert.False(await Only(t3 => Finished(t3, new JsonObject { ["isError"] = true, ["decisionId"] = Decision.ToString("D"), ["sourceConfirmed"] = true,
                    ["status"] = "DEMO", ["tickets"] = new JsonArray() }, structured: structured)));
                Assert.False(await Only(t3 => Finished(t3, Applied(Another), structured: structured)), $"codex {codex}: another decision's answer");
            }
            var noTickets = Applied(Decision);
            noTickets.Remove("tickets");
            Assert.False(await Only(t3 => Finished(t3, noTickets)));
            var otherStatus = Awaiting(Decision);
            otherStatus["status"] = "DEMO something else";
            Assert.False(await Only(t3 => Finished(t3, otherStatus)));
            // Another decision, or another choice, as the call's input.
            Assert.False(await Only(t3 => Finished(t3, Applied(Another), Another)));
            var choice = (JsonObject)Choice.DeepClone();
            choice["work_type"] = "task";
            Assert.False(await Only(t3 => Finished(t3, Applied(Decision), choice: choice)));
            // An earlier run of the thread: the active run is a newer one.
            Assert.False(await Only(t3 =>
            {
                var item = Finished(t3, Applied(Decision));
                t3.Threads[Lead].Runs[0] = (t3.Threads[Lead].Runs[0].Id, "completed", null);
                t3.Threads[Lead].Runs.Add(($"run-{Lead}-2", "running", null));
                return item;
            }));
            // Another thread's call: in its own thread, read for this one; or shown in this thread as a child's or a message
            // another thread sent.
            Assert.False(await Only(t3 => Finished(t3, Applied(Decision), thread: Other)));
            Assert.True(await Only(t3 => Finished(t3, Applied(Decision), thread: Other), read: Other));
            Assert.False(await Only(t3 => { var item = Finished(t3, Applied(Decision)); item["subagentId"] = "subagent-demo-1"; return item; }));
            Assert.False(await Only(t3 => { var item = Finished(t3, Applied(Decision)); item["senderThreadId"] = Other; return item; }));
            Assert.False(await Only(t3 => { var item = Finished(t3, Applied(Decision)); item["sourceThreadId"] = "thread-demo-child"; return item; }));
            // The same call as recorded confirms (the cases above differ from it in one thing each).
            Assert.True(await Only(t3 => Finished(t3, Applied(Decision))));
        }
    }
}
