using System.Text.Json.Nodes;
using Knowledge.Cli;
using Knowledge.Mcp;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace Knowledge.Tests;

// The grill and the charter's own box (docs/dev/grill.md, migration 130): a project capsule's fourth slot, the charter,
// with a budget of its own, so the other three keep their whole 12 000 characters and a project with no charter answers
// exactly as before; and the grill's instructions, held by Rhythm (the shipped default until the operator stores others),
// handed to an AI client by the grill tool, behind memory.grill. Fictional people only; every text is DEMO.
public sealed class GrillCharterTests
{
    static readonly RhythmConfig Tools = MemoryToolSettings.With("tools: on, capsules: on, capsuleWrites: on");
    static readonly RhythmConfig Grill = MemoryToolSettings.With("tools: on, capsules: on, capsuleWrites: on, grill: on");
    static Guid Id(int n) => new($"6d3c2a10-0000-4000-8000-{n:000000000000}");
    static CapsuleSection S(string slot, string content, int n) => new(slot, Id(n), content);

    // The charter is a slot of the project capsule only, first in its order, and neither shares the budget of the three
    // nor is ever missing; the core keeps its four, after its own box, the standing rules for agents (migration 145).
    [Fact] public void The_charter_is_a_project_slot_of_its_own()
    {
        Assert.Equal(["charter", "current-state", "decisions", "open-questions"], CapsuleSlots.All(CapsuleSlots.Project));
        Assert.Equal([CapsuleSlots.AgentRules, .. CapsuleSlots.CoreSlots], CapsuleSlots.All(CapsuleSlots.Core));
        Assert.Equal(["current-state", "decisions", "open-questions"], CapsuleSlots.For(CapsuleSlots.Project));
        Assert.Throws<ArgumentException>(() => Capsule.Serialize(CapsuleSlots.Core, [S("charter", "DEMO: a core charter", 1)]));
        var sql = Database.Migrations().ToDictionary(m => m.Version, m => m.Sql)["Knowledge.Migrations.130_grill_charter.sql"];
        Assert.Contains("capsule_slot IN ('current-state','decisions','open-questions','charter')", sql);
        Assert.Contains("p_slot IN ('current-state','decisions','open-questions','charter')", sql);
    }

    // A project with no charter: the same text, payload and ETag the capsule had before the charter existed, with no
    // charter_max_chars, and charter never listed as missing.
    [Fact] public void A_project_with_no_charter_answers_as_before()
    {
        var three = Capsule.Select(CapsuleSlots.Project, [new(Id(1), "current-state", "DEMO: a"), new(Id(2), "decisions", "DEMO: b")]);
        var built = Capsule.Answer(CapsuleSlots.Project, "canal-walks", "shared", three);
        Assert.Equal("{\n  \"schema\": \"prompt-capsule.v1\",\n  \"kind\": \"project\",\n  \"sections\": [\n    {\n      \"slot\": \"current-state\",\n"
            + "      \"content\": \"DEMO: a\"\n    },\n    {\n      \"slot\": \"decisions\",\n      \"content\": \"DEMO: b\"\n    }\n  ]\n}",
            built.Payload["text"]!.GetValue<string>());
        Assert.Null(built.Payload["charter_max_chars"]);
        Assert.Equal(["open-questions"], built.Payload["missing_slots"]!.AsArray().Select(x => (string)x!));
        string[] fields = ["ok", "schema", "kind", "scope", "workspace", "project_id", "prompt_hash", "text", "sections", "omitted_slots", "missing_slots",
            "complete", "populated", "invalid_entries", "duplicate_slots", "char_count", "max_chars"];
        Assert.Equal(fields.Order(), built.Payload.Select(p => p.Key).Order());
        Assert.DoesNotContain("charter", built.Body);
        var empty = Capsule.Answer(CapsuleSlots.Project, "canal-walks", "shared", Capsule.Select(CapsuleSlots.Project, [])).Payload;
        Assert.Equal(3, empty["missing_slots"]!.AsArray().Count);
        Schemas.Valid(Schemas.Folder("mcp"), "get_prompt_capsule.output.schema.json",
            new JsonObject { ["ok"] = true, ["schema"] = CapsuleSlots.McpSchema, ["etag"] = built.Etag, ["capsule"] = built.Payload.DeepClone() });
    }

    // With a charter: it comes first, measured against its own 8 000 characters, and the three after it are fitted to the
    // whole 12 000 as if it were not there, so the text can pass max_chars. A charter too long for its box is reported and
    // leaves the three alone; two charters are both left out, as any slot's two are.
    [Fact] public void The_charter_has_its_own_box_and_the_three_keep_their_whole_budget()
    {
        var state = "DEMO: " + new string('s', 5_000);
        var decided = "DEMO: " + new string('d', 6_500);
        var threeAlone = Capsule.Serialize(CapsuleSlots.Project, [S("current-state", state, 2), S("decisions", decided, 3)]);
        Assert.Equal(2, threeAlone.Sections.Count);
        Assert.InRange(threeAlone.Text.Length, 11_000, CapsuleSlots.MaxChars);
        var charter = "DEMO: ## Vision\nCanal walks for the household.\n## Goals\n" + new string('g', 7_000);
        var selection = Capsule.Select(CapsuleSlots.Project, [new(Id(1), "charter", charter), new(Id(2), "current-state", state), new(Id(3), "decisions", decided)]);
        var built = Capsule.Answer(CapsuleSlots.Project, "canal-walks", "shared", selection);
        var p = built.Payload;
        Assert.Equal(["charter", "current-state", "decisions"], p["sections"]!.AsArray().Select(x => (string)x!["slot"]!));
        Assert.Empty(p["omitted_slots"]!.AsArray());
        Assert.True(p["char_count"]!.GetValue<int>() > CapsuleSlots.MaxChars);
        Assert.Equal(p["text"]!.GetValue<string>().Length, p["char_count"]!.GetValue<int>());
        Assert.Equal((12_000, 8_000), (p["max_chars"]!.GetValue<int>(), p["charter_max_chars"]!.GetValue<int>()));
        Assert.Equal(["open-questions"], p["missing_slots"]!.AsArray().Select(x => (string)x!));
        Schemas.Valid(Schemas.Folder("mcp"), "get_prompt_capsule.output.schema.json",
            new JsonObject { ["ok"] = true, ["schema"] = CapsuleSlots.McpSchema, ["etag"] = built.Etag, ["capsule"] = p.DeepClone() });
        // The three are cut by their budget alone: a smaller one leaves the charter in.
        var cut = Capsule.Serialize(CapsuleSlots.Project, [S("charter", charter, 1), S("current-state", state, 2), S("decisions", decided, 3)], 6_000);
        Assert.Equal(["charter", "current-state"], cut.Sections.Select(s => s.Slot));
        Assert.Equal(["decisions"], cut.Omitted);

        var tooLong = Capsule.Select(CapsuleSlots.Project, [new(Id(1), "charter", "DEMO: " + new string('c', CapsuleSlots.CharterMaxChars)),
            new(Id(2), "current-state", state)]);
        Assert.Equal([(Id(1), "charter", "content-too-large")], tooLong.Invalid.Select(i => (i.Entry, i.Slot, i.Reason)));
        var answered = Capsule.Answer(CapsuleSlots.Project, "canal-walks", "shared", tooLong).Payload;
        Assert.Equal(["current-state"], answered["sections"]!.AsArray().Select(x => (string)x!["slot"]!));
        Assert.Equal(8_000, answered["charter_max_chars"]!.GetValue<int>());
        Assert.False(answered["complete"]!.GetValue<bool>());

        var two = Capsule.Select(CapsuleSlots.Project, [new(Id(1), "charter", "DEMO: one"), new(Id(4), "charter", "DEMO: two")]);
        Assert.Equal([("charter", 2)], two.Duplicates.Select(d => (d.Slot, d.Entries.Count)));
        Assert.Empty(two.Sections);
        Assert.Equal(8_000, Capsule.Answer(CapsuleSlots.Project, "canal-walks", "shared", two).Payload["charter_max_chars"]!.GetValue<int>());
    }

    // memory.grill: off unless the settings say on beside memory.tools. On, it makes and lists one tool more, a read, and
    // adds the charter to get_prompt_capsule's description and nothing else; the terminal's help gains its line only then.
    [Fact] public void The_grill_is_made_and_listed_only_with_memory_grill_on()
    {
        static string[] Made(RhythmConfig config) => [.. HarnessTools.Create(config, []).Select(t => t.ProtocolTool.Name)];
        foreach (var config in new[] { TestSettings.Use(), Tools, MemoryToolSettings.With("grill: on"), MemoryToolSettings.With("capsules: on, grill: on"),
            MemoryToolSettings.With("tools: on, grill: off"), MemoryToolSettings.With("tools: on, grill: null") })
        {
            Assert.False(MemorySettings.GrillOn(config));
            Assert.DoesNotContain(HarnessTools.GrillTool, Made(config));
            Assert.DoesNotContain(MemoryTools.ProjectRulesTool, Made(config));
            Assert.DoesNotContain(MemoryTools.GrillVerdictTool, Made(config));
            Assert.False(GrillCommand.Offered(config));
        }
        Assert.True(MemorySettings.GrillOn(MemoryToolSettings.With("tools: on, grill: on")));
        // With it, the grill, the two switches it sets on its owner's go (set_project_rules, migration 132) and the verdict it
        // keeps on an idea (grill_verdict, migration 136).
        Assert.Equal(Made(Tools).Append(HarnessTools.GrillTool).Append(MemoryTools.ProjectRulesTool).Append(MemoryTools.GrillVerdictTool).Order(), Made(Grill).Order());
        foreach (var wrong in new[] { "grill: yes", "grill: true", "grill: On" })
            Assert.Contains("memory.grill is off or on", Assert.Throws<ConfigException>(() => MemoryToolSettings.With(wrong)).Message);

        var before = HarnessTools.Create(Tools, []).ToDictionary(t => t.ProtocolTool.Name, t => t.ProtocolTool);
        var all = HarnessTools.Create(Grill, []).ToDictionary(t => t.ProtocolTool.Name, t => t.ProtocolTool);
        // get_prompt_capsule adds the charter; append, update and set_capsule add who may change one (migration 132).
        string[] added = [HarnessTools.CapsuleTool, "append", "update", MemoryTools.CapsuleWriteTool];
        foreach (var (name, tool) in before.Where(t => !added.Contains(t.Key)))
            Assert.Equal(tool.Description, all[name].Description);
        foreach (var name in added.Where(before.ContainsKey))
            Assert.StartsWith(before[name].Description!, all[name].Description);
        Assert.Contains("unless this login is marked as speaking for the person", all["update"].Description);
        Assert.DoesNotContain("marked", before["update"].Description);
        Assert.Contains("charter_max_chars", all[HarnessTools.CapsuleTool].Description);
        Assert.DoesNotContain("charter", ToolText.Describe(HarnessTools.CapsuleTool, Tools));
        var grill = all[HarnessTools.GrillTool];
        Assert.Contains("Test install", grill.Description);
        Assert.Contains("only when the person asks for one in this conversation", grill.Description);
        Assert.Equal((true, false, false), (grill.Annotations!.ReadOnlyHint, grill.Annotations.DestructiveHint, grill.Annotations.OpenWorldHint));
        Assert.Equal(["idea", "idea_id", "project", "ticket"], grill.InputSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
        Assert.DoesNotContain(HarnessTools.GrillTool, MemoryTools.Names);
        var verdict = all[MemoryTools.GrillVerdictTool];
        Assert.Contains("only at the end of that grill", verdict.Description);
        Assert.Equal((false, false, false), (verdict.Annotations!.ReadOnlyHint, verdict.Annotations.DestructiveHint, verdict.Annotations.OpenWorldHint));
        Assert.Equal(["bring_back_if", "decided", "goal", "idea", "idempotency_key", "look_back", "project", "reason", "test", "verdict"],
            verdict.InputSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(["idea", "reason", "verdict"], verdict.InputSchema.GetProperty("required").EnumerateArray().Select(p => p.GetString()!).Order());

        var made = new ListToolsResult { Tools = [.. HarnessTools.Create(Grill, []).Select(t => t.ProtocolTool)] };
        var services = new ServiceCollection().BuildServiceProvider();
        Assert.Contains(HarnessTools.Filter(new() { Tools = [.. made.Tools] }, services, Grill).Tools, t => t.Name == HarnessTools.GrillTool);
        Assert.DoesNotContain(HarnessTools.Filter(new() { Tools = [.. made.Tools] }, services, Tools).Tools, t => t.Name == HarnessTools.GrillTool);
        Assert.Contains(HarnessTools.Filter(new() { Tools = [.. made.Tools] }, services, Grill).Tools, t => t.Name == MemoryTools.GrillVerdictTool);
        Assert.DoesNotContain(HarnessTools.Filter(new() { Tools = [.. made.Tools] }, services, Tools).Tools, t => t.Name == MemoryTools.GrillVerdictTool);

        Assert.Contains(GrillCommand.Name, CliCommands.Names);
        Assert.Equal(CliCommands.Help(false), CliCommands.Help(false, grill: false));
        Assert.Contains("  grill show | grill set --file <file>", CliCommands.Help(false, grill: true));
        Assert.Equal(CliCommands.Help(false).Split('\n').Length + 2, CliCommands.Help(false, grill: true).Split('\n').Length);
    }

    // The shipped default is built into the engine and is the grill the plan decided: one question at a time with a
    // recommended option, a verdict of go, test first, park or drop, the charter's six sections with nothing pre-filled,
    // and the save on a go (a suggestion through a login not marked, migration 132), then the project's two switches. It is
    // words, all of it: the engine reads none of them.
    [Fact] public void The_shipped_default_holds_the_grill()
    {
        var words = GrillText.Default;
        Assert.Equal(words, GrillText.Checked(words));
        Assert.InRange(words.Length, 1_000, GrillText.MaxChars);
        foreach (var said in new[] { "One question at a time", "(Recommended)", "own words", "**go**", "**test first**", "**park**", "**drop**",
            "Worth doing?", "What is it for?", "How may agents work?", "**Vision**", "**Goals**", "**Non-goals**", "**Hard rules**",
            "**Tie-breakers**", "**Ask me when**", "Nothing is pre-filled", "set_capsule with capsule project and slot charter",
            "get_prompt_capsule", "Save this charter (Recommended)", "That's everything", "held for review", "A charter is protected",
            "the answer says suggested", "## The project's two switches", "set_project_rules", "## Keeping an idea's verdict", "grill_verdict",
            "project-ideas", "bring_back_if", "look_back" })
            Assert.Contains(said, words);
        var headings = new[] { "**Vision**", "**Goals**", "**Non-goals**", "**Hard rules**", "**Tie-breakers**", "**Ask me when**" }.Select(h => words.IndexOf(h, StringComparison.Ordinal)).ToArray();
        Assert.Equal(headings.Order(), headings);
    }

    // What the tool hands over: a short head that says whose words they are and what to grill, then the words. A subject is
    // a ticket alone, a project (with the person's words about a goal), an idea, or nothing yet; the person's words are one
    // paragraph of at most 2 000 characters.
    [Fact] public void The_hand_over_names_the_subject_and_whose_words_they_are()
    {
        var ticket = Guid.Parse("7a1c0000-0000-4000-8000-000000000001");
        Assert.Equal($"the ticket {ticket} (read it whole with get first).", GrillText.Subject(ticket, null, null));
        Assert.Equal("the project canal-walks (read its capsule first).", GrillText.Subject(null, " canal-walks ", null));
        Assert.Equal("the project canal-walks (read its capsule first), about this, in the person's words: DEMO: a winter route",
            GrillText.Subject(null, "canal-walks", "DEMO: a winter\n route"));
        Assert.Equal("an idea, in the person's words: DEMO: a map of quiet benches", GrillText.Subject(null, null, " DEMO: a map\tof quiet benches "));
        Assert.StartsWith("nothing named yet", GrillText.Subject(null, null, null));
        Assert.StartsWith("nothing named yet", GrillText.Subject(null, null, " \n "));
        Assert.Throws<ArgumentException>(() => GrillText.Subject(ticket, "canal-walks", null));
        Assert.Throws<ArgumentException>(() => GrillText.Subject(ticket, null, "DEMO: and an idea"));
        Assert.Throws<ArgumentException>(() => GrillText.Subject(null, null, new string('i', GrillText.MaxIdea + 1)));
        Assert.Throws<ArgumentException>(() => GrillText.Subject(null, new string('p', 129), null));
        // An idea from the ideas inbox: its id, how its verdict is kept, and what to ask first when a verdict waits on it.
        var idea = Guid.Parse("7a1c0000-0000-4000-8000-000000000002");
        var fresh = GrillText.IdeaSubject(idea, null, TimeZoneInfo.Utc);
        Assert.StartsWith($"the idea in memory {idea}, from the ideas inbox (read it whole with get first", fresh);
        Assert.EndsWith("keep the verdict with Rhythm's grill_verdict tool, naming this idea.", fresh);
        var on = new DateTimeOffset(2026, 3, 2, 23, 30, 0, TimeSpan.Zero);
        IdeaVerdict Kept(string verdict, string decided, bool due, string? back = null) =>
            new(idea, Guid.NewGuid(), 1, verdict, decided, "DEMO why", back, null, decided == "test_first" ? on.AddDays(14) : null, null, null, false, null, on.AddDays(14), due, on);
        Assert.EndsWith("Its last verdict, on 2026-03-02: test first, and the person agreed. Its test was due on 2026-03-16: ask first what the test showed, then keep the new verdict it leads to.",
            GrillText.IdeaSubject(idea, Kept("test_first", "test_first", true), TimeZoneInfo.Utc));
        Assert.Contains("Its test is not due yet", GrillText.IdeaSubject(idea, Kept("test_first", "test_first", false), TimeZoneInfo.Utc));
        Assert.EndsWith("Its last verdict, on 2026-03-02: go, and the person decided park. It was parked with this line on what would bring it back: DEMO the pond is cleared. Ask first whether that has happened, and hold the person to that line.",
            GrillText.IdeaSubject(idea, Kept("go", "park", true, "DEMO the pond is cleared."), TimeZoneInfo.Utc));
        // On the install's clocks: late on the 2nd in UTC is the 3rd an hour east.
        Assert.Contains("on 2026-03-03", GrillText.IdeaSubject(idea, Kept("drop", "drop", false, "DEMO."), TimeZoneInfo.CreateCustomTimeZone("demo+1", TimeSpan.FromHours(1), "demo", "demo")));

        var shipped = GrillText.Handover(new(GrillText.Default, null, true, null, null), "an idea, in the person's words: DEMO");
        Assert.StartsWith("# Rhythm's grill\n\n", shipped);
        Assert.Contains("(the default that ships with Rhythm)", shipped);
        Assert.Contains("What to grill: an idea, in the person's words: DEMO\n\n---\n\n" + GrillText.Default + "\n", shipped);
        var stored = GrillText.Handover(new("DEMO: ask about benches.", 4, false, DateTimeOffset.UnixEpoch, null), "nothing named yet.");
        Assert.Contains("(revision 4, stored by the install's owner)", stored);
        Assert.EndsWith("---\n\nDEMO: ask about benches.\n", stored);
    }

    // The words as the table keeps them: line ends made \n, trimmed, 1-20 000 characters, no control character but a line
    // end or a tab; a reason one line of at most 300.
    [Fact] public void Stored_words_are_checked_before_they_are_kept()
    {
        Assert.Equal("DEMO: one\n\ttwo", GrillText.Checked("\r\n  DEMO: one\r\n\ttwo \n"));
        Assert.Throws<ArgumentException>(() => GrillText.Checked(" \n "));
        Assert.Throws<ArgumentException>(() => GrillText.Checked(new string('w', GrillText.MaxChars + 1)));
        Assert.Throws<ArgumentException>(() => GrillText.Checked("DEMO: a \u0007 bell"));
        Assert.Null(GrillText.Reason(null));
        Assert.Equal("DEMO: shorter", GrillText.Reason(" DEMO: shorter "));
        Assert.Throws<ArgumentException>(() => GrillText.Reason("DEMO: two\nlines"));
        Assert.Throws<ArgumentException>(() => GrillText.Reason(new string('r', GrillText.MaxReason + 1)));
    }
}

// Against the database: migration 130's slot and table, a charter saved by an AI client through the tools the grill names
// and read back first in its project's capsule, the capsule unchanged once it is taken out, and a change of the stored
// words reaching the next grill, through the tool and the terminal.
public sealed class GrillCharterDatabaseTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    static readonly RhythmConfig Grill = MemoryToolSettings.With("tools: on, capsules: on, capsuleWrites: on, grill: on");
    static readonly MemoryCall Mcp = MemoryLogins.Mcp;
    static readonly MemoryCall Cli = new("cli", "DEMO terminal");
    MemoryStore Store => new(fixture.Source);
    PromptCapsules Capsules => new(fixture.Source);

    async Task<MemoryToolClient> As(Guid login, RhythmConfig config, string name = "DEMO client")
    {
        TestSettings.Use();
        var services = new ServiceCollection().AddSingleton<IHttpContextAccessor>(new HarnessLogin(login)).AddSingleton(fixture.Db)
            .AddSingleton(config).AddSingleton(new Retrieval(fixture.Db)).BuildServiceProvider();
        return await MemoryToolClient.Start(services, config, name);
    }

    static JsonObject Json(CallToolResult r) => JsonNode.Parse(MemoryToolClient.Text(r))!.AsObject();

    // A person fills a project's charter slot from the terminal as any other; never a core one, never a memory in no
    // project. The capsule serves it first; taken out, the capsule is the one it was, byte for byte, ETag and all.
    [PostgresFact] public async Task A_charter_is_served_first_and_taking_it_out_gives_the_capsule_back_unchanged()
    {
        var s = fixture.Source;
        await Scoped.Mode(s, "off");
        var who = await MemoryLogins.Make(s, "charter-slot");
        var at = await MemoryLogins.Terminals(s);
        var canal = (await Store.CreateProject(who.Alex, new("DEMO Charter canal"), Mcp, default)).Project;
        async Task<Guid> Confirmed(string text, string? project)
        {
            var made = await Store.Create(who.Alex, new(text, Project: project), Mcp, default);
            await Store.SetStatus(who.Alex, made.Id, "canonical", null, Mcp, default);
            return made.Id;
        }
        var state = await Confirmed("DEMO: The towpath map is half done.", canal.Slug);
        await Store.SetCapsule(at.Alex, state, "project", "current-state", null, Cli, default);
        var before = await Capsules.Build(who.Sam, new("project", canal.Slug), default);

        var charter = await Confirmed("DEMO charter.\n## Vision\nThe household walks the canal in every season.\n## Non-goals\nThe project does not sell routes.", canal.Slug);
        Assert.Equal(["capsule"], (await Store.SetCapsule(at.Alex, charter, "project", "charter", null, Cli, default)).Changed);
        var with = await Capsules.Build(who.Sam, new("project", canal.Slug), default);
        Assert.Equal([$"charter={charter}", $"current-state={state}"], with.Payload["sections"]!.AsArray().Select(x => $"{x!["slot"]}={x["source_entry_id"]}"));
        Assert.Equal(8_000, with.Payload["charter_max_chars"]!.GetValue<int>());
        Assert.NotEqual(before.Etag, with.Etag);
        // The terminal shows it first, with its own box; the app's status lists it first too.
        async Task<string> Terminal()
        {
            var o = new StringWriter();
            Assert.Equal(0, await MemoryCommands.Capsule(["--person", "sam", "--project", canal.Slug], o, s, MemoryToolSettings.With("tools: on")));
            return o.ToString();
        }
        var shown = await Terminal();
        Assert.Contains("the charter in a box of its own of 8000, the other slots within 12000.", shown);
        Assert.True(shown.IndexOf("charter:", StringComparison.Ordinal) < shown.IndexOf("current-state:", StringComparison.Ordinal), shown);

        Assert.Equal("invalid", await MemoryLogins.Refused(() => Store.SetCapsule(at.Alex, charter, "core", "charter", null, Cli, default)));
        var loose = await Confirmed("DEMO: a charter for no project.", null);
        Assert.Equal("invalid", await MemoryLogins.Refused(() => Store.SetCapsule(at.Alex, loose, "project", "charter", null, Cli, default)));
        // The table's own check says the same, whatever writes the row.
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Scoped.Execute(s, $"UPDATE memories SET capsule='core',capsule_slot='charter' WHERE id='{loose}'"));

        await Store.SetCapsule(at.Alex, charter, null, null, null, Cli, default);
        var after = await Capsules.Build(who.Sam, new("project", canal.Slug), default);
        Assert.Equal((before.Body, before.Etag), (after.Body, after.Etag));
        Assert.Null(after.Payload["charter_max_chars"]);
    }

    // A grill's save, as a hosted chat makes it: the grill tool hands over the words, and the client saves the charter with
    // remember, set_status and set_capsule and reads it back with get_prompt_capsule, nothing copied by hand. Off, the tool
    // is unknown; a ticket named with an idea is refused.
    [PostgresFact] public async Task An_AI_client_runs_the_grill_and_saves_its_charter_into_the_projects_own_box()
    {
        var s = fixture.Source;
        await Scoped.Mode(s, "off");
        var who = await MemoryLogins.Make(s, "charter-tool");
        await new GrillInstructions(s).Set(await new Principals(s).System(GrillCommand.OperatorName, default), null, null, default);
        await using var client = await As(who.Alex, Grill);

        var handed = await client.Raw(HarnessTools.GrillTool, new { idea = "DEMO: a map of quiet benches by the canal" });
        Assert.True(handed.IsError != true, MemoryToolClient.Text(handed));
        var text = MemoryToolClient.Text(handed);
        Assert.StartsWith("# Rhythm's grill", text);
        Assert.Contains("What to grill: an idea, in the person's words: DEMO: a map of quiet benches by the canal", text);
        Assert.Contains("(the default that ships with Rhythm)", text);
        Assert.EndsWith(GrillText.Default + "\n", text);
        Assert.True((await client.Raw(HarnessTools.GrillTool, new { ticket = Guid.NewGuid(), idea = "DEMO" })).IsError);
        Assert.True((await client.Raw(HarnessTools.GrillTool, new { ticket = "not-an-id" })).IsError);

        var charter = "DEMO charter.\n## Vision\nQuiet benches along the canal, found in a minute.\n## Goals\n- A map of the benches: each bench has a photo.\n"
            + "## Non-goals\nThe project does not rate benches.\n## Hard rules\nA bench's place is checked on foot before it is listed, because a wrong pin wastes a walk.\n"
            + "## Tie-breakers\nAccuracy over coverage.\n## Ask me when\nA change to who can add a bench waits for the owner.";
        var saved = await client.Ok("remember", new { content = charter, project = "charter-benches" });
        Assert.Null(saved["held"]);
        var id = Guid.Parse((string)saved["id"]!);
        await client.Ok("set_status", new { id, status = "canonical" });
        // This login is not marked as speaking for its person (migration 132), so the slot is offered as a suggestion, which
        // the person applies with one tap.
        var offered = await client.Ok("set_capsule", new { id, capsule = "project", slot = "charter" });
        Assert.True((bool)offered["suggested"]!);
        Assert.Equal("fill", (string)offered["kind"]!);
        Assert.Empty(Json(await client.Raw(HarnessTools.CapsuleTool, new { kind = "project", project_id = "charter-benches" }))["capsule"]!["sections"]!.AsArray());
        await new Charters(s).Apply(who.App, Guid.Parse((string)offered["suggestion"]!), "app", null, default);
        var read = await client.Raw(HarnessTools.CapsuleTool, new { kind = "project", project_id = "charter-benches" });
        var capsule = Json(read)["capsule"]!;
        Schemas.Valid(Schemas.Folder("mcp"), "get_prompt_capsule.output.schema.json", Json(read));
        Assert.Equal(["charter"], capsule["sections"]!.AsArray().Select(x => (string)x!["slot"]!));
        Assert.Contains("Quiet benches along the canal", (string)capsule["text"]!);
        Assert.Equal(["current-state", "decisions", "open-questions"], capsule["missing_slots"]!.AsArray().Select(x => (string)x!));

        // Off, the tool is not there: a call naming it is refused.
        await using var off = await As(who.Alex, MemoryToolSettings.With("tools: on, capsules: on"));
        Assert.Contains("Unknown tool", (await Assert.ThrowsAsync<ModelContextProtocol.McpProtocolException>(() => off.Raw(HarnessTools.GrillTool, new { idea = "DEMO" }))).Message);
    }

    // The stored words: none stored is the shipped default; a change is a row, read by the next grill with no release;
    // default puts the shipped words back; history lists the changes, newest first. The table refuses what Checked does.
    [PostgresFact] public async Task A_change_of_the_stored_words_is_what_the_next_grill_reads()
    {
        var s = fixture.Source;
        await Scoped.Mode(s, "off");
        var who = await MemoryLogins.Make(s, "grill-words");
        var store = new GrillInstructions(s);
        var owner = await new Principals(s).System(GrillCommand.OperatorName, default);
        await store.Set(owner, null, "DEMO: start clean", default);
        Assert.True((await store.Current(default)).Default);
        await using var client = await As(who.Sam, Grill);

        var changed = await store.Set(owner, "\r\nDEMO: Ask about the benches first.\r\n", "DEMO: shorter grill", default);
        Assert.Equal(("DEMO: Ask about the benches first.", false), (changed.Words, changed.Default));
        var next = MemoryToolClient.Text(await client.Raw(HarnessTools.GrillTool, new { project = "charter-benches" }));
        Assert.Contains($"(revision {changed.Revision}, stored by the install's owner)", next);
        Assert.Contains("What to grill: the project charter-benches (read its capsule first).", next);
        Assert.EndsWith("---\n\nDEMO: Ask about the benches first.\n", next);

        var back = await store.Set(owner, null, null, default);
        Assert.True(back.Default);
        Assert.True(back.Revision > changed.Revision);
        Assert.EndsWith(GrillText.Default + "\n", MemoryToolClient.Text(await client.Raw(HarnessTools.GrillTool, new { })));
        var history = await store.History(3, default);
        Assert.Equal([(back.Revision!.Value, true, 0), (changed.Revision!.Value, false, changed.Words.Length)], history.Take(2).Select(h => (h.Revision, h.Default, h.Chars)));
        Assert.Equal("DEMO: shorter grill", history[1].Reason);
        await Assert.ThrowsAsync<ArgumentException>(() => store.Set(owner, " ", null, default));
        await Assert.ThrowsAsync<ArgumentException>(() => store.History(0, default));
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Scoped.Execute(s,
            $"INSERT INTO grill_instructions(words,changed_by) VALUES(' DEMO: untrimmed','{owner}')"));
    }

    // rhythm grill: show, set --file, default and history, the operator's; off, a command the engine does not know.
    [PostgresFact] public async Task The_operator_shows_and_changes_the_words_at_the_terminal()
    {
        var s = fixture.Source;
        async Task<string> Run(RhythmConfig config, params string[] args)
        {
            var o = new StringWriter();
            Assert.Equal(0, await GrillCommand.Run(args, o, s, config));
            return o.ToString();
        }
        Assert.Equal(MemoryCommands.UnknownCommand, (await Assert.ThrowsAsync<ArgumentException>(() =>
            GrillCommand.Run(["show"], new StringWriter(), s, MemoryToolSettings.With("tools: on")))).Message);
        await Run(Grill, "default", "--reason", "DEMO: start clean");
        Assert.Contains("the shipped default", await Run(Grill, "show"));
        var file = Path.Combine(Path.GetTempPath(), $"grill-{Guid.NewGuid():N}.md");
        try
        {
            await File.WriteAllTextAsync(file, "DEMO: Ask one question about the canal.\n");
            Assert.Contains("the next grill reads them", await Run(Grill, "set", "--file", file, "--reason", "DEMO: canal only"));
            var shown = await Run(Grill, "show");
            Assert.Contains("(DEMO: canal only)", shown);
            Assert.EndsWith("DEMO: Ask one question about the canal." + Environment.NewLine, shown);
            Assert.Contains("DEMO: canal only", await Run(Grill, "history", "--limit", "2"));
        }
        finally { File.Delete(file); }
        Assert.Contains("shipped default again", await Run(Grill, "default"));
        Assert.Equal(GrillCommand.Usage, (await Assert.ThrowsAsync<ArgumentException>(() => GrillCommand.Run(["set"], new StringWriter(), s, Grill))).Message);
        Assert.Equal(GrillCommand.Usage, (await Assert.ThrowsAsync<ArgumentException>(() => GrillCommand.Run(["history", "--limit", "0"], new StringWriter(), s, Grill))).Message);
    }
}

// Migration 130 rehearsed on a database as 129 leaves it, with a project capsule in use: it says what it found, keeps
// every slot as it was, takes a charter after, and refuses in its own words, changing nothing, before 078 and when run a
// second time.
public sealed class GrillCharterMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration130 => Database.Migrations().Single(m => m.Version.EndsWith("_grill_charter.sql", StringComparison.Ordinal));

    static async Task Apply(Npgsql.NpgsqlDataSource source, IEnumerable<(string Version, string Sql)> migrations, List<string>? notices = null)
    {
        await using var c = await source.OpenConnectionAsync();
        if (notices is not null) c.Notice += (_, n) => notices.Add(n.Notice.MessageText);
        await using var tx = await c.BeginTransactionAsync();
        await Database.Execute(c, tx, "CREATE TABLE IF NOT EXISTS schema_versions(version text PRIMARY KEY, checksum text NOT NULL, applied_at timestamptz NOT NULL DEFAULT now())", default);
        foreach (var (name, sql) in migrations)
        {
            await Database.Execute(c, tx, sql, default);
            await using var insert = Database.Command(c, tx, "INSERT INTO schema_versions VALUES (@v,@h,now())", ("v", name), ("h", Hashing.Hash(sql)));
            await insert.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
    }

    static async Task At(string before, Func<Npgsql.NpgsqlDataSource, Task> test)
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            await Apply(source, Before(before));
            await test(source);
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }

    static async Task<string> Refused(Npgsql.NpgsqlDataSource s) =>
        (await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Apply(s, [Migration130]))).MessageText;

    [PostgresFact] public async Task Migration130_KeepsEverySlot_SaysWhatItFound_AndRefusesASecondRun() => await At("130", async source =>
    {
        await new Principals(source).Install(TestSettings.Use(), default);
        await Scoped.Mode(source, "off");
        var who = await MemoryLogins.Make(source, "charter-migration");
        var at = await MemoryLogins.Terminals(source);
        var store = new MemoryStore(source);
        var cli = new MemoryCall("cli", "DEMO terminal");
        var plan = (await store.CreateProject(who.Alex, new("DEMO Migration plan"), MemoryLogins.Mcp, default)).Project;
        var state = await store.Create(who.Alex, new("DEMO: The plan is in its second week.", Project: plan.Slug), MemoryLogins.Mcp, default);
        await store.SetStatus(who.Alex, state.Id, "canonical", null, MemoryLogins.Mcp, default);
        await store.SetCapsule(at.Alex, state.Id, "project", "current-state", null, cli, default);
        var charter = await store.Create(who.Alex, new("DEMO charter: the plan ends in spring.", Project: plan.Slug), MemoryLogins.Mcp, default);
        await store.SetStatus(who.Alex, charter.Id, "canonical", null, MemoryLogins.Mcp, default);
        Assert.Equal("invalid", await MemoryLogins.Refused(() => store.SetCapsule(at.Alex, charter.Id, "project", "charter", null, cli, default)));
        var before = await new PromptCapsules(source).Build(who.Sam, new("project", plan.Slug), default);

        var notices = new List<string>();
        await Apply(source, [Migration130], notices);
        Assert.Equal(["grill and charter: 1 project capsule(s) with a slot filled, none with a charter yet; no grill instructions stored, so the shipped default is in force"],
            notices.Where(n => n.StartsWith("grill and charter:", StringComparison.Ordinal)).ToArray());
        var after = await new PromptCapsules(source).Build(who.Sam, new("project", plan.Slug), default);
        Assert.Equal((before.Body, before.Etag), (after.Body, after.Etag));
        Assert.Equal("memories_project_slot true|true|false 0", (string)(await MemoryRows.Scalar(source, """
            SELECT (SELECT string_agg(conname,',') FROM pg_constraint WHERE conrelid='memories'::regclass AND pg_get_constraintdef(oid) LIKE '%open-questions%')
              ||' '||(SELECT p.prosecdef::text||'|'||coalesce(p.proconfig::text ~ 'search_path',false)::text||'|'||has_function_privilege('public',p.oid,'EXECUTE')::text
                FROM pg_proc p WHERE p.oid=to_regprocedure('set_memory_capsule(uuid,uuid,text,text,integer,text,text,boolean)'))
              ||' '||(SELECT count(*) FROM grill_instructions)
            """))!);
        Assert.Equal(["capsule"], (await store.SetCapsule(at.Alex, charter.Id, "project", "charter", null, cli, default)).Changed);
        Assert.Equal("Migration 130 has run in part: tell the maintainers", await Refused(source));
    });

    [PostgresFact] public async Task Migration130_RefusesBefore078() => await At("078", async source =>
        Assert.Equal("Migration 130 follows 078 (capsule slots set by AI clients): upgrade to it first", await Refused(source)));
}
