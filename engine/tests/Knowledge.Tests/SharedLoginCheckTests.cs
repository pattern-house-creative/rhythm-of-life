using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// A check that names a person on an install whose household uses one shared app login (docs/dev/agent-team.md, Checks on
// Needs you; migration 110). With memory scopes off the household's login answers it, Mark completed and Didn't work alike,
// from the page's write and through work_answer_check itself; with scopes on only that person's own app login does, and the
// feed says who can. Each answer is followed by two more passes with a fresh observation that move nothing else. Every
// person, thread and model is made up.
public sealed partial class DispatchTests
{
    static object CheckAnswer(JsonNode d, string choice) =>
        new { work = (string)d["work"]!, decision = (string)d["key"]!, choice, revision = (int)d["revision"]! };

    [PostgresFact] public async Task Check_NamingAPerson_IsTheHouseholds_WhileScopesAreOff()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (first, _, _) = await Handed(s, board, "Try it on a phone.");
        var (second, _, _) = await Handed(s, board, "Try it on a tablet.");
        await PersonCheck(s, first, "alex");
        await PersonCheck(s, second, "sam");
        var decisions = (await TeamFeed(s))["decisions"]!.AsArray();
        Assert.Equal(2, decisions.Count);
        // The household's shared login answers both, whoever each names; the feed gives no words of who can.
        foreach (var d in decisions)
        {
            Assert.True((bool)d!["canAnswer"]!, (string?)d["owner"]);
            Assert.Null(d["whoAnswers"]);
        }
        Assert.Equal(["alex", "sam"], decisions.Select(d => (string)d!["owner"]!).Order(StringComparer.Ordinal).ToArray());
        // A reader that is no app login (an AI client reading the feed through Rhythm's tools) may not: a person marks it.
        var ai = (await TeamFeed(s, s.House))["decisions"]!.AsArray();
        Assert.All(ai, d => Assert.Equal((false, "A person marks it on Agent Team."), ((bool)d!["canAnswer"]!, (string?)d["whoAnswers"])));

        // Mark completed on alex's check, as the page sends it.
        var alexs = decisions.Single(d => (string?)d!["owner"] == "alex")!;
        var done = await TeamWrite(s, "answer", CheckAnswer(alexs, "A"));
        Assert.Equal("confirmed", (string?)done["state"]);
        var key = Guid.Parse((string)alexs["key"]!);
        Assert.Equal(("A", s.App), ((string?)await MemoryRows.Scalar(fixture.Source, "SELECT answer FROM work_receipts WHERE id=@q", ("q", key)),
            (Guid?)await MemoryRows.Scalar(fixture.Source, "SELECT answered_by FROM work_receipts WHERE id=@q", ("q", key))));
        Assert.Equal("Completed", await MemoryRows.Scalar(fixture.Source, "SELECT summary FROM dispatch_log WHERE event='owner_answer' AND ticket=@i", ("i", first)));
        await TwoMorePasses(s, await Moved());

        // Didn't work on sam's check, through the database function itself, as the household's app login.
        var sams = decisions.Single(d => (string?)d!["owner"] == "sam")!;
        var revision = await MemoryRows.Scalar(fixture.Source, "SELECT work_answer_check(@p,@q,@r,'B')",
            ("p", s.App), ("q", Guid.Parse((string)sams["key"]!)), ("r", (int)sams["revision"]!));
        Assert.Equal((int)sams["revision"]!, (int)revision!);
        Assert.Equal("Didn't work", await MemoryRows.Scalar(fixture.Source, "SELECT summary FROM dispatch_log WHERE event='owner_answer' AND ticket=@i", ("i", second)));
        // The same answer again is the same answer; nothing else is written.
        await MemoryRows.Scalar(fixture.Source, "SELECT work_answer_check(@p,@q,@r,'B')",
            ("p", s.App), ("q", Guid.Parse((string)sams["key"]!)), ("r", (int)sams["revision"]!));
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE event='owner_answer' AND ticket=@i", ("i", second)));
        Assert.Empty((await TeamFeed(s))["decisions"]!.AsArray());
        await TwoMorePasses(s, await Moved());
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE event='owner_answer' AND ticket=@i", ("i", first)));
    }

    [PostgresFact] public async Task Check_NamingAPerson_OnlyThatPersonsOwnLoginAnswers_WithScopesOn()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, _, _) = await Handed(s, board, "Try it on a phone.");
        var (shared, _, _) = await Handed(s, board, "Try it on a tablet.");
        await PersonCheck(s, item, "alex");
        await PersonCheck(s, shared);
        await Scoped.Mode(fixture.Source, "on");
        try
        {
            await Scoped.Members(fixture.Source, "alex", "sam");
            var sam = await Scoped.Principal(fixture.Source, "checks-sam-" + Guid.NewGuid().ToString("N")[..6], "app", "sam");
            var alex = await Scoped.Principal(fixture.Source, "checks-alex-" + Guid.NewGuid().ToString("N")[..6], "app", "alex");
            var who = $"Only {RhythmConfig.Current.DisplayName("alex")} can mark this check, signed in as themselves.";
            JsonNode Of(JsonObject feed, Guid ticket) => feed["decisions"]!.AsArray().Single(d => (string?)d!["work"] == ticket.ToString("D"))!;
            // The household's shared login speaks for no person now, nor does sam's: alex's check says who can, and is refused.
            foreach (var reader in new[] { s.App, sam })
            {
                var d = Of(await TeamFeed(s, reader), item);
                Assert.Equal((false, who), ((bool)d["canAnswer"]!, (string?)d["whoAnswers"]));
                Assert.Equal("This check is for alex: only their own sign-in answers it", await TeamRefused(s, "answer", CheckAnswer(d, "A"), reader));
            }
            // A household check stays any app login's.
            var house = Of(await TeamFeed(s), shared);
            Assert.Equal((true, (string?)null), ((bool)house["canAnswer"]!, (string?)house["whoAnswers"]));
            // alex's own login answers it: Didn't work, then two more passes that move nothing else.
            var mine = Of(await TeamFeed(s, alex), item);
            Assert.Equal((true, (string?)null), ((bool)mine["canAnswer"]!, (string?)mine["whoAnswers"]));
            Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE event='owner_answer' AND ticket=@i", ("i", item)));
            Assert.Equal("confirmed", (string?)(await TeamWrite(s, "answer", CheckAnswer(mine, "B"), alex))["state"]);
            Assert.Equal("Didn't work", await MemoryRows.Scalar(fixture.Source, "SELECT summary FROM dispatch_log WHERE event='owner_answer' AND ticket=@i", ("i", item)));
            Assert.Equal((Guid?)alex, (Guid?)await MemoryRows.Scalar(fixture.Source, "SELECT answered_by FROM work_receipts WHERE id=@q", ("q", Guid.Parse((string)mine["key"]!))));
            await TwoMorePasses(s, await Moved());
            Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE event='owner_answer' AND ticket=@i", ("i", item)));
        }
        finally { await Scoped.Mode(fixture.Source, "off"); }
    }
}
