using System.Text.Json.Nodes;
using Knowledge.Connectors;
using Knowledge.Mcp;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Knowledge.Tests;

// The standing rules for agents (migration 145; docs/security.md, The standing rules for agents; StandingRules.cs): the
// owner's rules for every agent's work, held once as the Family memory in the core capsule's agent-rules slot, given word
// for word in a lead's brief and wakes and to a supervision review, split into rules by their heading lines. Every rule
// here is made up (DEMO).
public sealed class StandingRulesTextTests
{
    internal const string Words = "# Quick checks in the worker\nDEMO: a worker runs the quick checks of what it changed; its lead runs the long check once per batch.\n\n"
        + "## No paid keys:\nDEMO: no agent spends pay-per-use model money.";

    static CapsuleSection S(string slot, string content, int n = 1) => new(slot, new Guid($"7d3c2a10-0000-4000-8000-{n:000000000000}"), content);

    // Each rule is its heading line and the lines after it; words before the first heading are no rule, a hashtag is no
    // heading, and a finding names a rule by its heading whatever its case, # marks, bold marks or closing colon.
    [Fact] public void The_words_are_rules_by_their_heading_lines_and_a_finding_names_one_by_its_heading()
    {
        var rules = StandingRules.Sections(Words);
        Assert.Equal(["Quick checks in the worker", "No paid keys"], rules.Select(r => r.Heading));
        Assert.Equal("# Quick checks in the worker\nDEMO: a worker runs the quick checks of what it changed; its lead runs the long check once per batch.", rules[0].Words);
        Assert.Equal("## No paid keys:\nDEMO: no agent spends pay-per-use model money.", rules[1].Words);
        Assert.Equal("\"Quick checks in the worker\", \"No paid keys\"", StandingRules.Headings(Words));

        Assert.Equal("No paid keys", StandingRules.Find(Words, "no paid keys")!.Heading);
        Assert.Equal("No paid keys", StandingRules.Find(Words, "## **No paid keys**:")!.Heading);
        Assert.Equal("Quick checks in the worker", StandingRules.Find(Words, "  Quick   checks in the WORKER ")!.Heading);
        Assert.Null(StandingRules.Find(Words, "No unpaid keys"));
        Assert.Null(StandingRules.Find(Words, ""));
        Assert.Null(StandingRules.Find(null, "No paid keys"));

        Assert.Equal(["Only rule"], StandingRules.Sections("DEMO: words before any heading.\n#Hashtag is not a heading\n# Only rule\nDEMO words.").Select(r => r.Heading));
        Assert.Empty(StandingRules.Sections("DEMO: no heading at all."));
        Assert.Empty(StandingRules.Sections(null));
    }

    // A lead's wake carries them whole, right after its charter's Hard rules, on top of the message's budget; the
    // orchestrator's never; words longer than a message carries are pointed to instead, never cut.
    [Fact] public void A_leads_wake_carries_the_rules_whole_beside_the_Hard_rules_and_the_orchestrators_does_not()
    {
        var block = "--- Standing rules ---\n" + Words + "\n--- end of Standing rules ---\n";
        Assert.Equal("", Dispatcher.StandingBlock(null));
        Assert.Contains(block, Dispatcher.StandingBlock(Words));
        Assert.Contains("keep each of them in all work you lead and in every brief you give a worker", Dispatcher.StandingBlock(Words));

        Dispatcher.WakeLine Line(string text) => new("followup", Guid.NewGuid(), 4, text);
        var wake = Dispatcher.WakeMessage([Line("read the ticket.")], rules: "- DEMO: never water at noon.", standing: Words);
        Assert.StartsWith("Rhythm dispatch: new notices for work you lead. Read each ticket before acting.\nThis project's charter sets these Hard rules.", wake);
        Assert.Contains(block, wake);
        Assert.True(wake.IndexOf("--- end of Hard rules ---", StringComparison.Ordinal) < wake.IndexOf("--- Standing rules ---", StringComparison.Ordinal));
        Assert.DoesNotContain("Standing rules", Dispatcher.WakeMessage([Line("read the ticket.")], orchestrator: true, standing: Words));
        Assert.DoesNotContain("Standing rules", Dispatcher.WakeMessage([Line("read the ticket.")]));

        // A wake that fills its own budget keeps every line it held before: the rules ride on top of it.
        var lines = Enumerable.Range(0, 200).Select(i => Line($"DEMO line {i} " + new string('x', 80))).ToList();
        var plain = Dispatcher.WakeMessage(lines);
        Assert.Equal(T3Runtime.MaxBrief, plain.Length);
        var carried = Dispatcher.WakeMessage(lines, standing: Words);
        Assert.Equal(Dispatcher.StandingCap(Words), carried.Length);
        Assert.Contains(block, carried);
        Assert.Contains(plain[^200..], carried);
        Assert.True(Dispatcher.StandingCap(new string('x', StandingRules.MaxCarried)) <= T3Runtime.MaxBrief + T3Runtime.MaxStanding);

        var longer = "# DEMO rule\n" + new string('x', StandingRules.MaxCarried);
        var pointer = Dispatcher.StandingBlock(longer);
        Assert.DoesNotContain("--- Standing rules ---", pointer);
        Assert.Contains("agent-rules", pointer);
    }

    // A supervision review asks about rule breaches and lists the rules by heading (or says none can be found when none are
    // set); a rule finding's notice gives its lead the rule's words.
    [Fact] public void A_review_names_rule_breaches_and_the_headings_and_a_rule_finding_gives_the_rules_words()
    {
        var review = Dispatcher.ReviewMessage([], 0, 7, null, Words);
        Assert.Contains("rule breaches (work that breaks one of the owner's standing rules for agents, whatever a brief asked)", review);
        Assert.Contains("finding healthy, plan, rule, overlap or ordering; rule also takes rule (the heading of the standing rule broken, word for word)", review);
        Assert.Contains("The standing rules by heading: \"Quick checks in the worker\", \"No paid keys\".", review);
        Assert.Contains("No standing rules for agents are set now, so no rule finding can be recorded.", Dispatcher.ReviewMessage([], 0, 7));
        Assert.Contains("No standing rules for agents are set now", Dispatcher.ReviewMessage([], 0, 7, null, "DEMO: words with no heading."));

        var rule = StandingRules.Find(Words, "No paid keys")!;
        var told = Dispatcher.RuleFinding(rule.Heading, rule.Words);
        Assert.StartsWith("A supervision review found that work on this ticket breaks the owner's standing rule \"No paid keys\".", told);
        Assert.Contains("--- Standing rule ---\n## No paid keys:\nDEMO: no agent spends pay-per-use model money.\n--- end of Standing rule ---", told);
    }

    // The core capsule serves the standing rules first, in a box of their own that takes nothing from the four slots'
    // budget and is never reported missing; a core capsule without them reads as before.
    [Fact] public void The_core_capsule_serves_the_standing_rules_first_in_a_box_of_their_own()
    {
        var identity = S("identity", "DEMO: Alex walks the canal.");
        var with = Capsule.Serialize(CapsuleSlots.Core, [identity, S(CapsuleSlots.AgentRules, Words, 2)]);
        Assert.Equal([CapsuleSlots.AgentRules, "identity"], with.Sections.Select(s => s.Slot));
        Assert.Empty(with.Omitted);
        // The four keep their whole budget: identity fits exactly, and the rules do not push it out.
        var budget = Capsule.Serialize(CapsuleSlots.Core, [identity]).Text.Length;
        Assert.Equal([CapsuleSlots.AgentRules, "identity"], Capsule.Serialize(CapsuleSlots.Core, [identity, S(CapsuleSlots.AgentRules, Words, 2)], budget).Sections.Select(s => s.Slot));
        // Words longer than their box are left out alone.
        var tooLong = Capsule.Serialize(CapsuleSlots.Core, [identity, S(CapsuleSlots.AgentRules, "# DEMO\n" + new string('x', CapsuleSlots.AgentRulesMaxChars), 2)]);
        Assert.Equal(["identity"], tooLong.Sections.Select(s => s.Slot));
        Assert.Equal([CapsuleSlots.AgentRules], tooLong.Omitted);
        // Never missing; and a capsule without them is answered without agent_rules_max_chars.
        var none = Capsule.Select(CapsuleSlots.Core, [new(Guid.NewGuid(), "identity", "DEMO: Alex.")]);
        Assert.DoesNotContain(CapsuleSlots.AgentRules, none.Missing);
        Assert.Null(Capsule.Answer(CapsuleSlots.Core, null, "shared", none).Payload["agent_rules_max_chars"]);
        var some = Capsule.Select(CapsuleSlots.Core, [new(Guid.NewGuid(), CapsuleSlots.AgentRules, Words)]);
        Assert.Equal(CapsuleSlots.AgentRulesMaxChars, (int)Capsule.Answer(CapsuleSlots.Core, null, "shared", some).Payload["agent_rules_max_chars"]!);
        Assert.Throws<ArgumentException>(() => Capsule.Serialize(CapsuleSlots.Project, [S(CapsuleSlots.AgentRules, Words)]));
    }
}

// The words change only on the owner's word (migration 145): an AI client's change through a login not marked as speaking
// for its person, the first words included, is stored as a suggestion that changes nothing, which a person applies with
// one tap under Needs you (or lets go); every other change of them from such a login is refused by the database. A marked
// login's change lands. Fictional people only; every text is DEMO.
public sealed class StandingRulesDatabaseTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    static readonly RhythmConfig Tools = MemoryToolSettings.With("tools: on, capsules: on, capsuleWrites: on");
    static readonly MemoryCall App = new("app");
    static readonly MemoryCall Cli = new("cli", "DEMO terminal");
    const string Words = StandingRulesTextTests.Words;
    const string Changed = "# Quick checks in the worker\nDEMO: a worker runs the quick checks only.\n\n## No paid keys\nDEMO: no agent spends pay-per-use model money.";
    NpgsqlDataSource S => fixture.Source;
    MemoryStore Store => new(fixture.Source);
    Charters Charters => new(fixture.Source);

    async Task<MemoryToolClient> As(Guid login)
    {
        TestSettings.Use();
        var services = new ServiceCollection().AddSingleton<IHttpContextAccessor>(new HarnessLogin(login)).AddSingleton(fixture.Db)
            .AddSingleton(Tools).AddSingleton(new Retrieval(fixture.Db)).BuildServiceProvider();
        return await MemoryToolClient.Start(services, Tools, "DEMO client");
    }

    // Each test starts with the slot empty and no suggestion for it waiting.
    async Task Empty()
    {
        await Scoped.Mode(S, "off");
        await MemoryRows.Run(S, """
            UPDATE memories SET capsule=NULL,capsule_slot=NULL WHERE capsule_slot='agent-rules';
            UPDATE charter_suggestions SET state='dismissed',decided_at=clock_timestamp() WHERE slot='agent-rules' AND state='waiting';
            """);
    }

    async Task<string?> Standing() => (string?)await MemoryRows.Scalar(S, "SELECT standing_rules()");

    async Task<(string Words, int Revision, string? Slot)> Now(Guid id)
    {
        await using var cmd = S.CreateCommand("SELECT content,revision,capsule_slot FROM memories WHERE id=@id");
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync();
        Assert.True(await r.ReadAsync());
        return (r.GetString(0), r.GetInt32(1), r.IsDBNull(2) ? null : r.GetString(2));
    }

    // The rules a person put in the slot at the terminal: a Family memory, confirmed, in the core capsule's agent-rules slot.
    async Task<Guid> Rules(MemoryLogins who, string words)
    {
        var terminal = await MemoryLogins.AtTerminal(S, who.Alex);
        var made = await Store.Create(terminal, new(words), Cli, default);
        var w = await Store.SetStatus(terminal, made.Id, "canonical", null, Cli, default);
        await Store.SetCapsule(terminal, made.Id, CapsuleSlots.Core, CapsuleSlots.AgentRules, w.Revision, Cli, default);
        Assert.Equal(words, await Standing());
        return made.Id;
    }

    JsonNode Waiting(JsonArray all, string id) => Assert.Single(all, w => (string?)w!["id"] == id)!;

    // The first words: an unmarked AI client's set_capsule of a Family memory into the empty slot is a suggestion that
    // changes nothing; the person sees its words under Needs you, an AI client can't apply it, one tap fills the slot and
    // the core capsule serves the words first. Only a Family memory is offered, and only for an empty slot.
    [PostgresFact] public async Task An_unmarked_AI_logins_set_of_the_empty_slot_is_a_suggestion_and_one_tap_fills_it()
    {
        await Empty();
        var who = await MemoryLogins.Make(S, "rules-fill");
        var made = await Store.Create(who.Alex, new(Words), MemoryLogins.Mcp, default);
        var was = await Now(made.Id);
        await using var client = await As(who.Alex);

        var offered = await client.Ok("set_capsule", new { id = made.Id, capsule = "core", slot = "agent-rules" });
        Assert.Equal((true, "fill", "agent-rules"), ((bool)offered["suggested"]!, (string)offered["kind"]!, (string)offered["slot"]!));
        Assert.Null(offered["project"]);
        Assert.Contains("standing rules for agents", (string)offered["message"]!);
        Assert.Contains("Needs you", (string)offered["message"]!);
        Assert.Equal(was, await Now(made.Id));
        Assert.Null(await Standing());

        var suggestion = (string)offered["suggestion"]!;
        var waiting = Waiting(await Charters.Waiting(who.App, true, default), suggestion);
        Assert.Equal(("agent-rules", "fill", Words, true, true), ((string)waiting["slot"]!, (string)waiting["kind"]!, (string)waiting["words"]!,
            (bool)waiting["current"]!, (bool)waiting["mayApply"]!));
        Assert.Null(waiting["project"]);
        // A reader that is not a person is served no words; no project's page lists it.
        Assert.Null(Waiting(await Charters.Waiting(who.Alex, false, default), suggestion)["words"]);
        var project = (await Store.CreateProject(who.Alex, new("DEMO Rules garden"), MemoryLogins.Mcp, default)).Project;
        Assert.Empty(await Charters.Waiting(who.App, true, default, project.Id));

        // The AI client can't apply it; a person on the app can, and the slot holds exactly those words.
        Assert.Equal("forbidden", await MemoryLogins.Refused(() => Charters.Apply(who.Alex, Guid.Parse(suggestion), "mcp", "DEMO client", default)));
        var applied = await Charters.Apply(who.App, Guid.Parse(suggestion), "app", null, default);
        Assert.Equal("agent-rules", applied.GetProperty("slot").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, applied.GetProperty("project").ValueKind);
        Assert.Equal(Words, await Standing());
        Assert.Equal(("canonical", "agent-rules"), ((string)(await MemoryRows.Scalar(S, "SELECT status FROM memories WHERE id=@i", ("i", made.Id)))!, (await Now(made.Id)).Slot));
        Assert.DoesNotContain(await Charters.Waiting(who.App, true, default), w => (string?)w!["id"] == suggestion);
        var capsule = await new PromptCapsules(S).Build(who.Sam, new(CapsuleSlots.Core), default);
        Assert.Equal($"agent-rules={made.Id}", capsule.Payload["sections"]!.AsArray().Select(x => $"{x!["slot"]}={x["source_entry_id"]}").First());
        Assert.Equal(CapsuleSlots.AgentRulesMaxChars, (int)capsule.Payload["agent_rules_max_chars"]!);

        // A filled slot takes no other memory from such a login, and a private memory is never offered.
        var other = await Store.Create(who.Alex, new("# DEMO other rule\nDEMO words."), MemoryLogins.Mcp, default);
        var refused = await client.Refused("set_capsule", new { id = other.Id, capsule = "core", slot = "agent-rules" });
        Assert.Equal("invalid", (string)refused["code"]!);
        Assert.Contains($"The standing rules for agents are memory {made.Id}", (string)refused["error"]!);
        await Scoped.Members(S, "alex", "sam");
        await Scoped.Mode(S, "on");
        try
        {
            var mine = await Store.Create(who.Alex, new("# DEMO private rule\nDEMO words.", Scope: "private"), MemoryLogins.Mcp, default);
            await MemoryRows.Run(S, "UPDATE memories SET capsule=NULL,capsule_slot=NULL WHERE capsule_slot='agent-rules'");
            var privately = await client.Refused("set_capsule", new { id = mine.Id, capsule = "core", slot = "agent-rules" });
            Assert.Contains("never a private one", (string)privately["error"]!);
            // Nor does a person put one there.
            var terminal = await MemoryLogins.AtTerminal(S, who.Alex);
            await Store.SetStatus(terminal, mine.Id, "canonical", null, Cli, default);
            Assert.Equal("invalid", await MemoryLogins.Refused(() => Store.SetCapsule(terminal, mine.Id, CapsuleSlots.Core, CapsuleSlots.AgentRules, null, Cli, default)));
        }
        finally { await Scoped.Mode(S, "off"); }
    }

    // New words from an unmarked login are a suggestion beside the words before, a newer one replaces it, the person lets one
    // go or applies one word for word, and one read before the words changed can't land. Words that start with no heading are
    // not suggested. Every other change of the memory in the slot is refused by the database; a marked login's change lands.
    [PostgresFact] public async Task An_unmarked_logins_new_words_are_a_suggestion_and_every_other_change_is_refused()
    {
        await Empty();
        var who = await MemoryLogins.Make(S, "rules-words");
        var id = await Rules(who, Words);
        var was = await Now(id);
        await using var client = await As(who.Alex);

        var first = await client.Ok("update", new { id, content = Changed });
        Assert.Equal((true, "words", "agent-rules"), ((bool)first["suggested"]!, (string)first["kind"]!, (string)first["slot"]!));
        Assert.Equal(was, await Now(id));
        var second = await client.Ok("append", new { id, addition = "DEMO: and the checks are named in the closing report." });
        Assert.Equal((string)first["suggestion"]!, (string)second["replaced"]!);
        var waiting = Waiting(await Charters.Waiting(who.App, true, default), (string)second["suggestion"]!);
        Assert.Equal(Words, (string)waiting["before"]!);
        Assert.StartsWith(Words + "\n\n[Update ", (string)waiting["words"]!);
        Assert.Equal(Words, await Standing());

        // Let go: nothing changes.
        await Charters.Dismiss(who.App, Guid.Parse((string)second["suggestion"]!), "app", null, default);
        Assert.Equal(was, await Now(id));
        // Words with no heading first are not suggested.
        var headless = await client.Refused("update", new { id, content = "DEMO: one rule with no heading." });
        Assert.Equal("invalid", (string)headless["code"]!);
        Assert.Contains("heading line", (string)headless["error"]!);

        // A suggestion read before a person changed the words can't land; a fresh one lands word for word.
        var stale = await client.Ok("update", new { id, content = Changed });
        await Store.Update(await MemoryLogins.AtTerminal(S, who.Alex), id, new(Words + "\nDEMO: a person's own line."), null, Cli, default);
        Assert.Equal("conflict", await MemoryLogins.Refused(() => Charters.Apply(who.App, Guid.Parse((string)stale["suggestion"]!), "app", null, default)));
        var fresh = await client.Ok("update", new { id, content = Changed });
        await Charters.Apply(who.App, Guid.Parse((string)fresh["suggestion"]!), "app", null, default);
        Assert.Equal(Changed, await Standing());
        was = await Now(id);

        foreach (var (tool, args) in new (string, object)[]
        {
            ("set_status", new { id, status = "draft" }),
            ("set_capsule", new { id }),
            ("set_capsule", new { id, capsule = "core", slot = "identity" }),
            ("update", new { id, tags = new[] { "demo" } }),
            ("update", new { id, importance = 5 }),
            ("update", new { id, content = Words, tags = new[] { "demo" } }),
            ("undo", new { id }),
            ("forget", new { id }),
        })
        {
            var refused = await client.Refused(tool, args);
            Assert.True((string)refused["code"]! == "forbidden", $"{tool} {args}: {refused}");
        }
        Assert.Equal(was, await Now(id));
        // The database's own guard, not the tools: the writer itself refuses an unmarked AI client's channel.
        var e = await Assert.ThrowsAsync<PostgresException>(() => MemoryRows.Scalar(S,
            "SELECT update_memory(@p,@id,'{\"content\":\"# DEMO\\nrewritten\"}'::jsonb,NULL,'mcp','DEMO client',NULL)", ("p", who.Alex), ("id", id)));
        Assert.Equal("42501", e.SqlState);
        Assert.Contains("only on the owner's word", e.MessageText);
        Assert.Equal(was, await Now(id));
        // A confirmation changes nothing served and passes.
        await client.Ok("still_true", new { id });
        Assert.Equal(Changed, await Standing());

        // A marked login speaks for its person: its change lands at once, and is not held although rules read like instructions.
        var principals = new Principals(S);
        var login = (string)(await MemoryRows.Scalar(S, "SELECT name FROM principals WHERE id=@id", ("id", who.Alex)))!;
        await principals.SetMark(login, null, default);
        try
        {
            var written = await client.Ok("update", new { id, content = Words });
            Assert.Null(written["suggested"]);
            Assert.Null(written["held"]);
            Assert.Equal(Words, await Standing());
        }
        finally { await principals.Unmark(login, default); }
        Assert.True((bool)(await client.Ok("update", new { id, content = Changed }))["suggested"]!);
    }
}
