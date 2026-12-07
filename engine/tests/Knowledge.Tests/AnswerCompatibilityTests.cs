using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge;
using Knowledge.Mcp;
using ModelContextProtocol.Server;

namespace Knowledge.Tests;

// The answers' schemas as tools/list lists them, pinned (contracts/fixtures/harness_tools.answers.json): every tool that
// lists an outputSchema, with every memory setting on. A session keeps the schemas it loaded until it restarts, so a newer
// engine's answers must fit the pinned ones (AnswerSchemas.Misfits): a change that would make an older session refuse an
// answer fails here, naming the tool and where. A change that fits fails too, until the snapshot is written again on
// purpose, as a reviewed change: with RHYTHM_TOOL_ANSWERS_WRITE set to its path, the test writes it instead of comparing,
// and refuses to while a tool misfits, unless RHYTHM_TOOL_ANSWERS_BREAK names that tool (a break made on purpose: every
// running session must restart, and the CHANGELOG says so). contracts/README.md 2.1, Answers across an update.
public class AnswerCompatibilityTests
{
    const string AnswersFile = "harness_tools.answers.json";
    internal static readonly RhythmConfig Everything =
        MemoryToolSettings.With("tools: on, work: on, capsules: on, capsuleWrites: on, share: on, scopes: on, grill: on");

    // Every tool's listed answer schema, by name.
    internal static SortedDictionary<string, JsonObject> Listed()
    {
        TestSettings.Use();
        var listed = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var tool in HarnessTools.Create(Everything, Array.Empty<McpServerTool>()))
            if (tool.ProtocolTool.OutputSchema is { } schema) listed[tool.ProtocolTool.Name] = JsonNode.Parse(schema.GetRawText())!.AsObject();
        return listed;
    }

    [Fact] public void Every_answer_schema_stays_open()
    {
        var listed = Listed();
        Assert.NotEmpty(listed);
        foreach (var (tool, schema) in listed) Assert.True(AnswerSchemas.Closed(schema).Count == 0, $"{tool}: {string.Join("; ", AnswerSchemas.Closed(schema))}");
    }

    [Fact] public void Todays_answers_fit_the_pinned_answer_schemas()
    {
        var listed = Listed();
        var write = Environment.GetEnvironmentVariable("RHYTHM_TOOL_ANSWERS_WRITE");
        var pinned = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", AnswersFile)))!["answers"]!.AsObject();
        var breaks = (Environment.GetEnvironmentVariable("RHYTHM_TOOL_ANSWERS_BREAK") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var misfits = new List<string>();
        foreach (var (tool, was) in pinned)
        {
            if (breaks.Contains(tool)) continue;
            if (!listed.TryGetValue(tool, out var now)) { misfits.Add($"{tool}: no longer lists an answer schema; a session that loaded one still checks its answers against it"); continue; }
            misfits.AddRange(AnswerSchemas.Misfits(now, was!.AsObject()).Select(m => $"{tool} {m}"));
        }
        Assert.True(misfits.Count == 0, "An answer a session loaded before this change would refuse (contracts/README.md 2.1, Answers across an update):\n"
            + string.Join("\n", misfits));
        var answers = new JsonObject();
        foreach (var (tool, schema) in listed) answers[tool] = schema.DeepClone();
        if (write is { Length: > 0 })
        {
            var written = new JsonObject
            {
                ["description"] = "The engine's answer schemas as tools/list lists them (each tool's outputSchema), with every memory setting on, "
                    + "by tool name. A running session keeps the schemas it loaded, so a newer engine's answers must fit these: "
                    + "pinned by AnswerCompatibilityTests (contracts/README.md 2.1, Answers across an update). Written again only on purpose.",
                ["answers"] = answers,
            };
            File.WriteAllText(write, written.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" }) + "\n");
            return;
        }
        var changed = listed.Keys.Union(pinned.Select(p => p.Key)).Where(t => !JsonNode.DeepEquals(answers[t], pinned[t])).ToArray();
        Assert.True(changed.Length == 0, $"These answer schemas changed and still fit the pinned ones: {string.Join(", ", changed)}. "
            + $"Write contracts/fixtures/{AnswersFile} again on purpose (RHYTHM_TOOL_ANSWERS_WRITE set to its path) and review the change.");
    }

    // After migration 145, a session that loaded its tools before it refused set_capsule's
    // standing-rules suggestion, which has no project, though the suggestion was stored. The schemas on either side are
    // pinned (engine/tests/fixtures/answers-across-145.json, captured before and after migration 145). Every kind of
    // suggestion now carries a write's members too, so it fits the write's answer: each fits the schema listed before 145,
    // the one listed with it, and today's, for every tool that may answer one. And the comparison finds that old misfit.
    static string Fixtures => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures"));

    [Fact] public void A_suggestion_answer_fits_the_schemas_sessions_loaded_before()
    {
        var across = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "answers-across-145.json")))!;
        var listed = Listed();
        var project = new MemoryProjectRef(Guid.Parse("6f1d0c3e-2b7a-4c55-9a0e-1d2c3b4a5f60"), "allotment");
        var suggestions = new[]
        {
            new CharterSuggestion(Guid.NewGuid(), Guid.NewGuid(), 3, "household", "shared", "canonical", "on", null, "words", null, false, CapsuleSlots.AgentRules),
            new CharterSuggestion(Guid.NewGuid(), Guid.NewGuid(), 1, "household", "shared", "draft", "on", null, "fill", Guid.NewGuid(), true, CapsuleSlots.AgentRules),
            new CharterSuggestion(Guid.NewGuid(), Guid.NewGuid(), 7, "household", "shared", "canonical", "on", project, "words", Guid.NewGuid(), false),
            new CharterSuggestion(Guid.NewGuid(), Guid.NewGuid(), 2, "alex", "private", "draft", "on", project, "fill", null, false),
        };
        foreach (var tool in new[] { "set_capsule", "append", "update" })
            foreach (var s in suggestions)
            {
                var answer = JsonSerializer.SerializeToNode(MemoryTools.Suggested(s), MemoryTools.Json)!;
                Assert.Empty(Schemas.Check(Schemas.Folder("mcp"), $"{tool}.output.schema.json", answer));
                // The write's answer alone takes it (remember lists it so), so a session that loaded the three with no
                // suggestion in their schema (before migration 132) takes it too.
                Assert.Empty(Schemas.Listed(listed["remember"], answer));
                foreach (var (when, schema) in new[] { ("beforeMigration145", across["beforeMigration145"]![tool]!), ("withMigration145", across["withMigration145"]![tool]!), ("today", listed[tool]) })
                {
                    var refused = Schemas.Listed(schema, answer);
                    Assert.True(refused.Count == 0, $"{tool} {s.Slot} {s.Kind} under {when}'s schema: {string.Join("; ", refused)}");
                }
            }
        // The initial standing-rules suggestion allowed a null project. Verify that the historical
        // schemas expose that difference and that the current replies fit both.
        var misfits = AnswerSchemas.Misfits(across["withMigration145"]!["set_capsule"]!.AsObject(), across["beforeMigration145"]!["set_capsule"]!.AsObject());
        Assert.Equal(["/project: may be null"], misfits.Select(m => m.Split(';')[0]).Distinct());
        foreach (var tool in new[] { "set_capsule", "append", "update" })
        {
            Assert.Empty(AnswerSchemas.Misfits(listed[tool], across["beforeMigration145"]![tool]!.AsObject()));
            Assert.Empty(AnswerSchemas.Misfits(listed[tool], across["withMigration145"]![tool]!.AsObject()));
        }
    }

    // The comparison itself, on small schemas: what an older session would refuse is caught, and what only grew is not.
    [Theory]
    // Fits: a member, a required member and a variant's member added; a type narrowed; an integer where a number was.
    [InlineData("""{"type":"object","properties":{"a":{"type":"string"},"b":{"type":"integer"}},"required":["a","b"]}""",
        """{"type":"object","properties":{"a":{"type":"string"}},"required":["a"]}""", "")]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string"}}}""", """{"type":"object","properties":{"a":{"type":["string","null"]}}}""", "")]
    [InlineData("""{"type":"object","properties":{"n":{"type":"integer"}}}""", """{"type":"object","properties":{"n":{"type":"number"}}}""", "")]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string"}},"anyOf":[{"required":["a"]},{"properties":{"b":{"type":"boolean"}},"required":["b"]}]}""",
        """{"type":"object","properties":{"a":{"type":["string","null"]}},"anyOf":[{"required":["a"]},{"required":["b"]}]}""", "")]
    // Misfits: null allowed where it was not (set_capsule's suggestion, migration 145); a required member left optional; a
    // format no longer promised; a nested item's type wider; a new variant; a required member's schema no longer named.
    [InlineData("""{"type":"object","properties":{"project":{"type":["object","null"]}},"required":["project"]}""",
        """{"type":"object","properties":{"project":{"type":"object"}},"required":["project"]}""", "/project: may be null")]
    [InlineData("""{"type":"object","properties":{"changed":{"type":"array"}}}""",
        """{"type":"object","properties":{"changed":{"type":"array"}},"required":["changed"]}""", "/: changed may be left out")]
    [InlineData("""{"type":"object","properties":{"id":{"type":"string"}}}""", """{"type":"object","properties":{"id":{"type":"string","format":"uuid"}}}""",
        "/id: the older schema checks format uuid")]
    [InlineData("""{"type":"array","items":{"type":"object","properties":{"at":{"$ref":"#/$defs/t"}}},"$defs":{"t":{"type":["string","number"]}}}""",
        """{"type":"array","items":{"type":"object","properties":{"at":{"type":"string"}}}}""", "/items/at: may be number")]
    [InlineData("""{"type":"object","anyOf":[{"properties":{"a":{"type":"string"}},"required":["a"]},{"properties":{"b":{"type":"string"}},"required":["b"]}]}""",
        """{"type":"object","properties":{"a":{"type":"string"}},"required":["a"]}""", "/: a may be left out")]
    [InlineData("""{"type":"object","required":["a"]}""", """{"type":"object","properties":{"a":{"type":"string"}},"required":["a"]}""", "/a: may be any type")]
    public void Misfits_names_what_an_older_session_would_refuse(string newer, string older, string expected)
    {
        var misfits = AnswerSchemas.Misfits(JsonNode.Parse(newer)!.AsObject(), JsonNode.Parse(older)!.AsObject());
        if (expected.Length == 0) Assert.Empty(misfits);
        else Assert.Contains(misfits, m => m.StartsWith(expected, StringComparison.Ordinal));
    }

    [Fact] public void Misfits_refuses_a_keyword_it_does_not_compare()
    {
        var open = JsonNode.Parse("""{"type":"object"}""")!.AsObject();
        foreach (var closed in new[] { """{"type":"object","additionalProperties":false}""", """{"type":"array","maxItems":4}""", """{"enum":["a"]}""" })
        {
            Assert.NotEmpty(AnswerSchemas.Closed(JsonNode.Parse(closed)!));
            Assert.Throws<InvalidOperationException>(() => AnswerSchemas.Misfits(open, JsonNode.Parse(closed)!.AsObject()));
        }
    }
}
