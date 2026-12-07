using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Knowledge.Adapters;
using Knowledge.Mcp;
using Knowledge.Relationships;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Knowledge.Tests;

// A fictional training plan as a document adapter reads one (markdown, as Drive exports a Google Doc): an overview, a
// weekly template and principles long enough that its week-by-week schedule starts well past a card's preview cut
// (DashboardFeeds.PreviewText), then 28 weekly rows and dated workout updates at the end. A card that finds today's
// sessions in the weekly rows has nothing to work from in the truncated text. Every word,
// date and number is made up (DEMO); it describes no real person's plan.
internal static class FictionalTrainingPlan
{
    public const int Weeks = 28, UpdateCount = 3;
    public static readonly DateOnly Start = new(2027, 1, 4);
    public static string Markdown { get; } = Build();
    // A weekly row, as a card's parser finds one: a table row whose first cell is a two-digit week.
    public static int WeekRows(string text) => Regex.Matches(text, @"(?m)^\|\s*\d{2}\s*\|").Count;
    public static int Updates(string text) => Regex.Matches(text, @"(?m)^\*\*WORKOUT UPDATE \|").Count;
    public static int FirstWeekRow => Regex.Match(Markdown, @"(?m)^\|\s*01\s*\|").Index;

    static string Build()
    {
        var b = new StringBuilder();
        b.Append("# **DEMO \\| LAKESIDE MIDDLE-DISTANCE TRIATHLON PLAN**\n\n");
        b.Append("28 weeks  ·  January 4 – July 18, 2027  ·  a fictional lakeside race\n\n");
        b.Append("Objective: finish a fictional middle-distance triathlon calmly, keep two strength sessions a week and build ")
            .Append("open-water confidence. DEMO data only: no real athlete, race or schedule.\n\n");
        b.Append("# **Overview**\n\n| Leg | Baseline | Direction |\n| :---- | :---- | :---- |\n");
        b.Append("| Swim 1.9 km | 2 swims a week, about 900 m each | 3 swims a week; technique first |\n");
        b.Append("| Bike 90 km | 2 rides a week, about 20 km each | 2 rides, a third easy ride later |\n");
        b.Append("| Run 21.1 km | 3 runs a week, about 5 km each | 3 runs, one long run building slowly |\n");
        b.Append("| Strength | 2 sessions a week | 2 sessions; no maximal attempts in the build |\n\n");
        b.Append("# **Weekly template**\n\n| Day | Sessions | Purpose |\n| :---- | :---- | :---- |\n");
        string[] days = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
        string[] sessions = ["Swim technique \\+ strength A", "Easy run \\+ easy bike", "Swim intervals", "Long easy run",
            "Swim endurance \\+ strength B", "Long aerobic bike \\+ short brick run", "Rest"];
        for (var i = 0; i < 7; i++)
            b.Append($"| {days[i]} | {sessions[i]} | DEMO purpose {i + 1}: keep it conversational and stop early when tired. |\n");
        b.Append('\n');
        string[] topics = ["Principles", "Swim progression", "Bike progression", "Run progression", "Strength", "Recovery and checkpoints"];
        foreach (var topic in topics)
        {
            b.Append($"## **{topic}**\n\n");
            for (var p = 0; p < 3; p++)
                b.Append($"DEMO {topic.ToLowerInvariant()}, note {p + 1}: build the easy volume before the hard volume, keep most ")
                    .Append("sessions at a pace that allows a sentence, and let a missed day go rather than stacking it onto the next. ")
                    .Append("Hold the week when sleep or mood dips, and move a session within the week instead of skipping it.\n\n");
        }
        b.Append("# **Week by week**\n\n| Week | Dates | Swims | Bike (min) | Run (min) | Gym | Hours |\n");
        b.Append("| :---- | :---- | :---- | :---- | :---- | :---- | :---- |\n");
        for (var w = 1; w <= Weeks; w++)
        {
            var from = Start.AddDays((w - 1) * 7);
            var to = from.AddDays(6);
            var recovery = w % 4 == 0;
            var bike = recovery ? 40 : 40 + w * 3;
            var run = recovery ? 20 : 20 + w;
            b.Append(CultureInfo.InvariantCulture, $"| {w:00} | {from:MMM d} – {to:MMM d} | {(w > 8 ? 3 : 2)} | {bike}, {bike + 30} | ")
                .Append(CultureInfo.InvariantCulture, $"{run * 2}, long {run + 10} | 2 | {(recovery ? 4.5 : 5 + w * 0.2):0.0} h |\n");
        }
        b.Append("\n# **Dated updates**\n\n");
        string[] sports = ["swim", "run", "bike"];
        for (var u = 0; u < UpdateCount; u++)
        {
            var on = Start.AddDays(9 + u * 5);
            b.Append(CultureInfo.InvariantCulture, $"**WORKOUT UPDATE | {on:yyyy-MM-dd} | {sports[u]} | DEMO revised session {u + 1} | 30 min**\n\n");
            b.Append("Main set: DEMO steady effort, easy breathing.\n\nFocus: smooth form over speed.\n\n");
        }
        return b.ToString().TrimEnd();
    }
}

// What a card's preview gives a contents feed (DashboardFeeds.Preview, dashboard visibility): the first 4,000 characters with
// previewOf, as before, unless the feed asks for its whole text with fullText, when it gets the payload as the full read
// gives it. Nothing else changes: other feeds are cut as before, and an unavailable feed stays unavailable.
public sealed class DashboardPreviewTests
{
    static readonly DashboardFeed Plan = new("plan", "contents", "fictional-plans:demo-plan");
    // A contents payload as a document adapter's read gives it (docs/dev/adapters.md), DEMO.
    internal static JsonObject Contents(string text) => new()
    {
        ["kind"] = "contents", ["star"] = new JsonObject { ["graphId"] = Plan.Star, ["title"] = "DEMO training plan" },
        ["status"] = "ok", ["asOf"] = "2026-12-05T12:00:00.000Z", ["title"] = "DEMO training plan", ["url"] = "https://example.invalid/demo-plan",
        ["modifiedAt"] = "2026-11-30T09:00:00.000Z", ["revision"] = "7", ["format"] = "markdown", ["text"] = text, ["truncated"] = false,
    };
    static JsonObject Without(JsonNode node, params string[] names)
    {
        var copy = node.DeepClone().AsObject();
        foreach (var name in names) copy.Remove(name);
        return copy;
    }

    [Fact] public void A_contents_feed_may_ask_for_its_whole_text_and_no_other_star_feed_may()
    {
        Assert.Null((Plan with { FullText = true }).Problem(0));
        Assert.Null((Plan with { FullText = false }).Problem(0));
        // Stored as given, so a saved version reads the same way after the defaults change.
        Assert.Equal(Plan with { FullText = true }, (Plan with { FullText = true }).Normalized());
        foreach (var other in new DashboardFeed[] { new("d", "data", "rhythm:x"), new("l", "links", "rhythm:x"), new("g", "log", null!, Log: "runs") })
            Assert.Equal("feeds[0]: fullText is for memories and contents feeds", (other with { FullText = true }).Problem(0));
        Assert.Equal("feeds[0]: a projects feed takes only name and kind", new DashboardFeed("p", "projects", null!, FullText: true).Problem(0));
    }

    [Fact] public void The_fictional_plan_puts_its_weekly_schedule_and_dated_updates_past_a_cards_cut()
    {
        var text = FictionalTrainingPlan.Markdown;
        Assert.Equal(FictionalTrainingPlan.Weeks, FictionalTrainingPlan.WeekRows(text));
        Assert.Equal(FictionalTrainingPlan.UpdateCount, FictionalTrainingPlan.Updates(text));
        Assert.True(FictionalTrainingPlan.FirstWeekRow > DashboardFeeds.PreviewText, $"first week row at {FictionalTrainingPlan.FirstWeekRow}");
        Assert.InRange(text.Length, 2 * DashboardFeeds.PreviewText, DashboardFeeds.MaxText);
    }

    [Fact] public void A_cards_preview_cuts_a_long_plan_before_its_schedule_unless_its_feed_asks_for_the_whole_text()
    {
        var text = FictionalTrainingPlan.Markdown;
        var full = Contents(text);
        // As before, with no fullText or fullText false: the first 4,000 characters and how many there are, and nothing of
        // the schedule or the dated updates; every other member as the full read has it.
        foreach (var feed in new[] { Plan, Plan with { FullText = false } })
        {
            var cut = DashboardFeeds.Preview(feed, full);
            var kept = (string)cut["text"]!;
            Assert.Equal(text[..DashboardFeeds.PreviewText], kept);
            Assert.Equal(text.Length, (int)cut["previewOf"]!);
            Assert.Equal((0, 0), (FictionalTrainingPlan.WeekRows(kept), FictionalTrainingPlan.Updates(kept)));
            Assert.True(JsonNode.DeepEquals(Without(full, "text"), Without(cut, "text", "previewOf")));
        }
        // Asked for whole: the payload exactly as the full read gives it, every week and every dated update, no previewOf.
        var whole = DashboardFeeds.Preview(Plan with { FullText = true }, full);
        Assert.True(JsonNode.DeepEquals(Contents(text), whole));
        Assert.Null(whole["previewOf"]);
        Assert.Equal((FictionalTrainingPlan.Weeks, FictionalTrainingPlan.UpdateCount),
            (FictionalTrainingPlan.WeekRows((string)whole["text"]!), FictionalTrainingPlan.Updates((string)whole["text"]!)));
        // Cutting never touched the full read's payload.
        Assert.Equal(text, (string)full["text"]!);
    }

    [Fact] public void A_whole_contents_feed_keeps_every_sheet_row_and_every_other_feed_is_cut_as_before()
    {
        JsonArray Tab(int rows) => new([.. Enumerable.Range(0, rows).Select(r => (JsonNode)new JsonArray($"DEMO {r}", r))]);
        JsonObject Sheet() => new()
        {
            ["kind"] = "contents", ["star"] = new JsonObject { ["graphId"] = Plan.Star, ["title"] = "DEMO sheet" }, ["status"] = "ok",
            ["asOf"] = "2026-12-05T12:00:00.000Z", ["format"] = "sheet", ["title"] = "DEMO sheet",
            ["sheets"] = new JsonArray(new JsonObject { ["title"] = "Weeks", ["rows"] = Tab(45) }, new JsonObject { ["title"] = "Notes", ["rows"] = Tab(5) }),
        };
        var whole = DashboardFeeds.Preview(Plan with { FullText = true }, Sheet());
        Assert.True(JsonNode.DeepEquals(Sheet(), whole));
        var cut = DashboardFeeds.Preview(Plan, Sheet());
        Assert.Equal((DashboardFeeds.PreviewSheetRows, 45), (cut["sheets"]![0]!["rows"]!.AsArray().Count, (int)cut["sheets"]![0]!["previewOf"]!));
        Assert.Null(cut["sheets"]![1]!["previewOf"]);

        // A data feed has no fullText: its newest 200 rows, as before.
        var rows = new JsonArray([.. Enumerable.Range(0, 250).Select(i => (JsonNode)new JsonObject
            { ["metric"] = "activity_duration", ["unit"] = "s", ["value"] = i, ["date"] = "2027-01-04", ["record"] = $"r{i}" })]);
        var data = new JsonObject { ["kind"] = "data", ["status"] = "ok", ["asOf"] = "2026-12-05T12:00:00.000Z", ["by"] = "reading", ["rows"] = rows,
            ["records"] = new JsonObject() };
        var newest = DashboardFeeds.Preview(new DashboardFeed("activities", "data", "rhythm:x"), data);
        Assert.Equal((DashboardFeeds.PreviewRows, 250, 50), (newest["rows"]!.AsArray().Count, (int)newest["previewOf"]!, (int)newest["rows"]![0]!["value"]!));

        // An unavailable feed stays as it is, its reason and no text, whether or not it asked for its whole text.
        var unavailable = new JsonObject { ["kind"] = "contents", ["star"] = new JsonObject { ["graphId"] = Plan.Star, ["title"] = null },
            ["status"] = "unavailable", ["asOf"] = "2026-12-05T12:00:00.000Z", ["reason"] = "This star isn't on the map now." };
        foreach (var feed in new[] { Plan, Plan with { FullText = true } })
            Assert.True(JsonNode.DeepEquals(unavailable, DashboardFeeds.Preview(feed, (JsonObject)unavailable.DeepClone())));
    }

    // The opt-in costs a card no extra work: the text was read whole for the cut anyway, and a whole one is handed on
    // as read, with no copy. Its size is the full read's, so the largest text a contents feed carries (MaxText) stays
    // inside one dashboard's budget, which still applies.
    [Fact] public void A_whole_text_preview_is_handed_on_as_read_and_fits_a_dashboards_budget()
    {
        var text = string.Concat(Enumerable.Repeat(FictionalTrainingPlan.Markdown + "\n", DashboardFeeds.MaxText / FictionalTrainingPlan.Markdown.Length + 1))[..DashboardFeeds.MaxText];
        var largest = Contents(text);
        Assert.Same(largest, DashboardFeeds.Preview(Plan with { FullText = true }, largest));
        Assert.InRange(Encoding.UTF8.GetByteCount(largest.ToJsonString()), DashboardFeeds.MaxText, DashboardFeeds.MaxBytes / 4);
    }
}

// The same through the app's own read, as the launcher makes it (app_dashboards {id, version, data: true, preview: true}),
// against a real database: a fictional plan document a document adapter reads, a version whose plan feed asks for its
// whole text beside one that doesn't, a document its source can't read and a star that isn't on the map. The full
// dashboard and the narrow launcher card get every week; the feed that didn't ask is cut as before; each failure is
// unavailable with its reason and no text; and the preview reads the document no more often than the full read.
[Collection(SharedStateCollection.Name)]
public sealed class DashboardPreviewDatabaseTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    static readonly string Mcp = Schemas.Folder("mcp");

    // Fictional plan documents: demo-plan reads as the plan, demo-gone as a document its source can't read now.
    sealed class FictionalPlanDocs : IDocumentSource
    {
        public const string Provider = "fictional-plans";
        public static string Star(string id) => new ResourceKey("household", Provider, Provider, id).GraphId;
        public Dictionary<string, int> Reads { get; } = new(StringComparer.Ordinal);
        public string Name => Provider;
        public IReadOnlyDictionary<string, ProviderPolicy> Providers { get; } =
            new Dictionary<string, ProviderPolicy> { [Provider] = new(SourceAuthority.AuthorizedArchive, "household") };
        public Task<SourceListing> List(SourcePass pass, CancellationToken ct)
        {
            var now = DateTimeOffset.UtcNow;
            DiscoveryRecord Record(string id, string title) =>
                new(new ResourceKey("household", Provider, Provider, id), "shared", "document", title, null, "7", now.AddDays(-5), now, [], ContentRevision: "7");
            return Task.FromResult(new SourceListing([Record("demo-plan", "DEMO training plan"), Record("demo-gone", "DEMO plan gone")], Complete: true));
        }
        public Task<JsonObject?> Contents(DiscoveryRecord record, CancellationToken ct)
        {
            lock (Reads) Reads[record.Key.ExternalId] = Reads.GetValueOrDefault(record.Key.ExternalId) + 1;
            if (record.Key.ExternalId != "demo-plan") return Task.FromResult<JsonObject?>(null);
            return Task.FromResult<JsonObject?>(new JsonObject
            {
                ["format"] = "markdown", ["title"] = record.Title, ["url"] = "https://example.invalid/demo-plan",
                ["modifiedAt"] = "2026-11-30T09:00:00.000Z", ["revision"] = "7", ["text"] = FictionalTrainingPlan.Markdown, ["truncated"] = false,
            });
        }
    }

    [PostgresFact] public async Task A_launcher_card_reads_a_whole_plan_only_where_its_feed_asks_and_each_failure_says_which()
    {
        var config = TestSettings.Use();
        var plans = new FictionalPlanDocs();
        var registry = new AdapterRegistry([plans]);
        var db = new Database(fixture.Source, registry.Policies(config));
        var principals = new Principals(fixture.Source);
        var graph = await principals.System(Principals.GraphName, default);
        var state = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var host = new RelationshipHost(db, () => RelationshipHostConfiguration.From(config, graph, state),
            c => new CatalogRelationshipSource(c, registry, (wanted, ct) => CatalogReader.Inventory(db, c.Principal, wanted, ct)), registry);
        Assert.Equal("complete", await host.Refresh(false, default));
        var app = (await principals.SyncApp(Principals.NewToken(), default))!.Value;
        var harness = await principals.Create("plan-preview-" + Guid.NewGuid().ToString("N")[..8], "harness", null, Path.Combine(state, "harness"), default);
        string plan = FictionalPlanDocs.Star("demo-plan"), gone = FictionalPlanDocs.Star("demo-gone"), never = FictionalPlanDocs.Star("demo-never-listed");
        var store = new DashboardStore(fixture.Source);
        var draft = new DashboardDraft("DEMO training", "", "<meta name=\"rhythm-launcher-preview\" content=\"1\"><p>DEMO</p>",
            [new("plan", "contents", plan, FullText: true), new("cut", "contents", plan), new("gone", "contents", gone, FullText: true),
             new("missing", "contents", never, FullText: true)], "First version.");
        Assert.All(draft.Feeds, f => Assert.Null(f.Problem(0)));
        var (id, version) = await store.Save(harness, null, null, draft,
            [new(plan, "DEMO training plan"), new(gone, "DEMO plan gone"), new(never, "DEMO never listed")], "First version.", default);
        var services = new ServiceCollection().AddSingleton(store).AddSingleton(new DashboardFeeds(db, host, registry)).BuildServiceProvider();
        async Task<JsonNode> Call(object arguments)
        {
            var context = new DefaultHttpContext { RequestServices = services };
            context.Request.Method = "POST";
            context.Request.Body = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id = "p", method = "tools/call",
                @params = new { name = "app_dashboards", arguments } }));
            context.Response.Body = new MemoryStream();
            await AppEndpoint.Handle(context, new Caller(app, "app", "app", null), host, new AppHealth(fixture.Db, config), registry);
            Assert.Equal(200, context.Response.StatusCode);
            var content = JsonNode.Parse(((MemoryStream)context.Response.Body).ToArray())!["result"]!["structuredContent"]!;
            Schemas.Valid(Mcp, "app_dashboards.output.schema.json", content);
            return content;
        }
        int Reads() { lock (plans.Reads) return plans.Reads.Values.Sum(); }
        static JsonObject Without(JsonNode? feed, params string[] names)
        {
            var copy = feed!.DeepClone().AsObject();
            foreach (var name in names) copy.Remove(name);
            return copy;
        }
        var text = FictionalTrainingPlan.Markdown;

        // The version keeps the plan feed's fullText as saved, and the cut feed has none.
        var saved = (await Call(new { id }))["dashboard"]!["feeds"]!.AsArray();
        Assert.Equal<(bool?, bool?)>((true, null), ((bool?)saved[0]!["fullText"], (bool?)saved[1]!["fullText"]));

        // The full dashboard: every week and dated update, in both feeds of the plan.
        var before = Reads();
        var full = await Call(new { id, data = true });
        var fullReads = Reads() - before;
        foreach (var name in new[] { "plan", "cut" })
        {
            var feed = full["feeds"]![name]!;
            Assert.Equal(("ok", "markdown", text, false), ((string?)feed["status"], (string?)feed["format"], (string?)feed["text"], (bool)feed["truncated"]!));
            Assert.Null(feed["previewOf"]);
        }
        // The narrow launcher card: the plan whole, exactly as the full read gave it; the feed that didn't ask, cut before
        // its schedule, saying how much there is.
        before = Reads();
        var card = await Call(new { id, version, data = true, preview = true });
        Assert.Equal(fullReads, Reads() - before);
        Assert.True(JsonNode.DeepEquals(Without(full["feeds"]!["plan"], "asOf"), Without(card["feeds"]!["plan"], "asOf")));
        Assert.Equal((FictionalTrainingPlan.Weeks, FictionalTrainingPlan.UpdateCount),
            (FictionalTrainingPlan.WeekRows((string)card["feeds"]!["plan"]!["text"]!), FictionalTrainingPlan.Updates((string)card["feeds"]!["plan"]!["text"]!)));
        var cut = card["feeds"]!["cut"]!;
        Assert.Equal((DashboardFeeds.PreviewText, text.Length, false, 0),
            (((string)cut["text"]!).Length, (int)cut["previewOf"]!, (bool)cut["truncated"]!, FictionalTrainingPlan.WeekRows((string)cut["text"]!)));
        // Missing or unreadable is unavailable with its reason and no text, in the full read and the card alike: a page
        // tells it from a cut text (previewOf or truncated) and from a whole text it can't parse.
        foreach (var read in new[] { full, card })
        {
            Assert.Equal(("unavailable", "This document's contents can't be read right now."),
                ((string?)read["feeds"]!["gone"]!["status"], (string?)read["feeds"]!["gone"]!["reason"]));
            Assert.Equal(("unavailable", "This star isn't on the map now."),
                ((string?)read["feeds"]!["missing"]!["status"], (string?)read["feeds"]!["missing"]!["reason"]));
            foreach (var name in new[] { "gone", "missing" })
            {
                Assert.Null(read["feeds"]![name]!["text"]);
                Assert.Null(read["feeds"]![name]!["previewOf"]);
            }
        }
        Assert.True(card.ToJsonString().Length < full.ToJsonString().Length);
        Directory.Delete(state, true);
    }
}
