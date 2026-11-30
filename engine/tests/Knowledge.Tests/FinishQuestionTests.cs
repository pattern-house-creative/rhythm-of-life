using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// A question with several parts answered from Agent Team (docs/dev/agent-team.md#questions-in-a-thread, version 9): one
// answer per part, in order, each one choice, several choices or words of one's own; sent once as T3 takes it (a record of
// part id to an option's value, a list of them, or the words); refused part by part in words that name the part; and no
// answer's words kept. Every thread, question and option is fictional.
public sealed partial class QuestionTests
{
    // Three parts: one choice (with a value of its own on one option), several choices, words of one's own.
    static JsonObject[] ThreeParts()
    {
        var several = FakeT3.Item("DEMO which browsers?", ("Chrome", null, null), ("Firefox", null, null), ("Safari", null, null));
        several["multiSelect"] = true;
        return [FakeT3.Item("DEMO which account?", ("Sandbox A (Recommended)", "The one the last release used", "sandbox-a"), ("Sandbox B", null, null)),
            several, FakeT3.Item("DEMO anything else?")];
    }

    static object Answers(Connection c, string thread, string question, object answers, Guid? request = null) =>
        new { connection = c.Id, thread, question, answers, request = request ?? Guid.NewGuid() };

    [PostgresFact] public async Task Answer_SeveralItems_ChoiceChoicesText_SentAsT3Takes()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        var asked = t3.Ask(FakeT3.Lead, "req-three", ThreeParts());
        await s.Runtime.ObserveAll(default);
        var q = await Asked(s, FakeT3.Lead);
        Assert.True((bool)q["answerable"]!, (string?)q["reason"]);
        Assert.Equal([false, true, false], q["items"]!.AsArray().Select(i => (bool)i!["multiSelect"]!).ToArray());
        Assert.True((bool)q["items"]![2]!["allowsText"]!);
        var answered = await Act(s, d, Answers(c, FakeT3.Lead, "req-three", new object[] { new { choice = 0 }, new { choices = new[] { 0, 2 } }, new { text = "Check the receipt e-mail on a phone too." } }));
        Assert.Equal("confirmed", (string?)answered["state"]);
        // T3's answers record: an option's value (else its label), a list of them for several choices, the words.
        Assert.Equal("""{"DEMO which account?":"sandbox-a","DEMO which browsers?":["Chrome","Safari"],"DEMO anything else?":"Check the receipt e-mail on a phone too."}""",
            asked.Answers!.ToJsonString());
        Assert.Equal(1, Responds(t3, FakeT3.Lead));
        // Two more passes with a fresh observation: nothing is sent again and no other action is made.
        var actions = await Count("SELECT count(*) FROM agent_actions");
        for (var i = 0; i < 2; i++) await s.Runtime.ObserveAll(default);
        Assert.Equal((1, actions), (Responds(t3, FakeT3.Lead), await Count("SELECT count(*) FROM agent_actions")));
        Assert.DoesNotContain(await Questions(s), x => (string?)x!["thread"] == FakeT3.Lead);
        // The same answers sent as their JSON text (as a client sends an untyped argument) are taken the same way.
        var again = t3.Ask(FakeT3.Child, "req-three-text", ThreeParts());
        await s.Runtime.ObserveAll(default);
        var text = JsonSerializer.Serialize(new object[] { new { choice = 1 }, new { choices = new[] { 1 } }, new { text = "DEMO nothing else." } });
        Assert.Equal("confirmed", (string?)(await Act(s, d, Answers(c, FakeT3.Child, "req-three-text", text)))["state"]);
        Assert.Equal("""{"DEMO which account?":"Sandbox B","DEMO which browsers?":["Firefox"],"DEMO anything else?":"DEMO nothing else."}""", again.Answers!.ToJsonString());
    }

    // The page of version 8 sends choice for a question of one part: still taken.
    [PostgresFact] public async Task Answer_LegacyChoice_StillWorksForOneItem()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        var asked = t3.Ask(FakeT3.Manual, "req-one", Two("DEMO which colour?"));
        await s.Runtime.ObserveAll(default);
        Assert.Equal("confirmed", (string?)(await Act(s, d, Answer(c, FakeT3.Manual, "req-one", 1)))["state"]);
        Assert.Equal("""{"DEMO which colour?":"Amber"}""", asked.Answers!.ToJsonString());
    }

    [PostgresFact] public async Task Answer_WrongShape_RefusedPerPart_WithWords()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        var parts = ThreeParts();
        var closed = FakeT3.Item("DEMO pick one?", ("Yes", null, null), ("No", null, null));
        closed["allowCustomAnswer"] = false;
        t3.Ask(FakeT3.Lead, "req-three", [.. parts, closed]);
        await s.Runtime.ObserveAll(default);
        var choice = new { choice = 0 };
        var choices = new { choices = new[] { 0 } };
        var words = new { text = "DEMO words." };
        foreach (var (answers, said) in new (object, string)[]
        {
            (new object[] { choice, choices, words }, "answers gives one answer for each of the question's 4 parts, in order."),
            (new object[] { choices, choices, words, choice }, "Part 1 takes one of its choices (choice)."),
            (new object[] { choice, choice, words, choice }, "Part 2 takes one or more of its choices (choices)."),
            (new object[] { choice, choices, words, words }, "Part 4 takes no answer in words: choose one of its options."),
            (new object[] { choice, choices, new { text = new string('x', 2001) }, choice }, "An answer in words is at most 2,000 characters."),
            (new object[] { choice, choices, words, new { choice = 5 } }, "Part 4 has 2 choices: choose one of them."),
            (new object[] { choice, choices, words, new { pick = 0 } }, "Part 4 is one of {choice}, {choices} or {text}."),
        })
            Assert.Equal(said, await Refused(s, d, Answers(c, FakeT3.Lead, "req-three", answers)));
        Assert.Equal("answers gives one answer for each of the question's 4 parts, in order.", await Refused(s, d, Answer(c, FakeT3.Lead, "req-three", 0)));
        Assert.StartsWith("Give answers", await Refused(s, d, new { connection = c.Id, thread = FakeT3.Lead, question = "req-three", choice = 0, answers = new[] { choice }, request = Guid.NewGuid() }));
        // Nothing was sent or recorded.
        Assert.Equal(0, Responds(t3, FakeT3.Lead));
        Assert.Equal(0L, await Count("SELECT count(*) FROM agent_actions WHERE verb='answer'"));
    }

    // An answer in words is sent to T3 and never kept: the action's row holds its fingerprint (each text's own hash), and a
    // second click with the same request id is the same action.
    [PostgresFact] public async Task Answer_TextNeverStored()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        t3.Ask(FakeT3.Lead, "req-words", FakeT3.Item("DEMO what else?"));
        await s.Runtime.ObserveAll(default);
        const string words = "DEMO private words 7f3a2c";
        var request = Guid.NewGuid();
        var change = Answers(c, FakeT3.Lead, "req-words", new object[] { new { text = words } }, request);
        Assert.Equal("confirmed", (string?)(await Act(s, d, change))["state"]);
        Assert.Equal("confirmed", (string?)(await Act(s, d, change))["state"]);
        Assert.Equal(1, Responds(t3, FakeT3.Lead));
        Assert.Equal(0L, await Count("SELECT count(*) FROM agent_actions WHERE row_to_json(agent_actions)::text LIKE '%'||@w||'%'", ("w", words)));
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE row_to_json(dispatch_log)::text LIKE '%'||@w||'%'", ("w", words)));
    }

    // Up to four parts of up to eight options each are answered here; five parts, or nine options, are answered in T3.
    [PostgresFact] public async Task Shape_FourItemsEightOptions_Answerable_FiveItems_OpenInT3()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Connect(s, t3);
        JsonObject Eight(int n) => FakeT3.Item($"DEMO part {n}?", [.. Enumerable.Range(1, 8).Select(i => ($"Option {i}", (string?)null, (string?)null))]);
        t3.Ask(FakeT3.Lead, "req-four", [.. Enumerable.Range(1, 4).Select(Eight)]);
        t3.Ask(FakeT3.Child, "req-five", [.. Enumerable.Range(1, 5).Select(Eight)]);
        await s.Runtime.ObserveAll(default);
        var four = await Asked(s, FakeT3.Lead);
        Assert.True((bool)four["answerable"]!, (string?)four["reason"]);
        Assert.Equal(4, four["items"]!.AsArray().Count);
        Assert.All(four["items"]!.AsArray(), i => Assert.Equal(8, i!["options"]!.AsArray().Count));
        var five = await Asked(s, FakeT3.Child);
        Assert.Equal((false, "It asks 5 questions at once: answer them in T3."), ((bool)five["answerable"]!, (string?)five["reason"]));
    }
}
