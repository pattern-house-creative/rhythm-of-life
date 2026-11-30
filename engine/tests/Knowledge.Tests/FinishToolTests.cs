using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Mcp;
using Knowledge.Relationships;
using ModelContextProtocol.Client;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace Knowledge.Tests;

// Two tools an agent calls, through the real tool path (an MCP client over the engine's endpoint, the door checking a real
// token), each argument sent both ways a client sends an object: as a JSON value, and as the JSON text Claude Code sends
// for an argument with no type. invoke_dashboard_action's value takes a week and a date range either way;
// report_work refuses verified.checks in any shape but the one work_report takes, before the database is asked, in words
// that name it. Every dashboard, screen and ticket is made up.
[Collection(SharedStateCollection.Name)]
public sealed class FinishToolTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    async Task<(McpEngine Engine, McpClient Client, Guid Principal, DirectoryInfo Folder)> Boot(string settings = "tools: on, work: on")
    {
        var config = MemoryToolSettings.With(settings);
        var folder = Directory.CreateTempSubdirectory("rhythm-finish-tools-");
        // The dashboard tools' stores, as the engine registers them (Program.cs): the map, the feeds, the screens, Studio.
        var registry = new Knowledge.Adapters.AdapterRegistry([]);
        var graph = await new Principals(fixture.Source).System(Principals.GraphName, default);
        var map = new Knowledge.Relationships.RelationshipHost(fixture.Db, () => Knowledge.Relationships.RelationshipHostConfiguration.From(config, graph, Path.Combine(folder.FullName, "state")),
            c => new Knowledge.Relationships.CatalogRelationshipSource(c, registry, (wanted, ct) => Knowledge.Relationships.CatalogReader.Inventory(fixture.Db, c.Principal, wanted, ct)), registry);
        var engine = await McpEngine.Start(config, fixture.Db, Engine.Door(fixture.Db, config), more: services => services
            .AddSingleton(fixture.Source).AddSingleton(registry).AddSingleton(map).AddSingleton<DashboardStore>().AddSingleton<DashboardFeeds>()
            .AddSingleton<ScreenWaits>().AddSingleton<ScreenStore>().AddSingleton<StudioStore>());
        var token = Path.Combine(folder.FullName, "token");
        var principal = await new Principals(fixture.Source).Create("finish-tools-" + Guid.NewGuid().ToString("N")[..8], "harness", null, token, default);
        var client = await McpEngine.Connect(engine.Handler(), "Bearer " + await File.ReadAllTextAsync(token));
        return (engine, client, principal, folder);
    }

    static string Text(CallToolResult r) => string.Join(" ", r.Content.OfType<TextContentBlock>().Select(c => c.Text));

    [PostgresFact] public async Task InvokeDashboardAction_WeekAsNumberOrAsText() => await Invoke("week", JsonValue.Create(3)!, "3", "number");

    [PostgresFact] public async Task InvokeDashboardAction_DateRangeAsObjectOrAsText()
    {
        var range = new JsonObject { ["from"] = "2026-11-02", ["to"] = "2026-11-08" };
        await Invoke("date_range", range, range.ToJsonString(), "object");
    }

    // A saved dashboard with one control of the kind, a screen showing it, and the action asked with the value as a JSON
    // value and as its text: both are taken, and the command the screen receives carries the typed value.
    async Task Invoke(string kind, JsonNode value, string asText, string typed)
    {
        var (engine, client, principal, folder) = await Boot();
        try
        {
            var draft = new DashboardDraft("Week view", "DEMO", "<p>DEMO</p>", [new("projects", "projects", null!)], "First version.");
            var (dashboard, version) = await new DashboardStore(fixture.Source).Save(principal, null, null, draft, [], "First version.", default);
            var initial = kind == "week" ? "0" : """{"from":"2026-11-01","to":"2026-11-07"}""";
            await MemoryRows.Run(fixture.Source, $$"""
                INSERT INTO dashboard_controls VALUES(@d,@v,'[{"id":"pick","label":"Pick","kind":"{{kind}}","initial":{{initial}}}]'::jsonb)
                """, ("d", dashboard), ("v", version));
            var app = (await new Principals(fixture.Source).SyncApp(Principals.NewToken(), default))!.Value;
            var screen = "finish-" + Guid.NewGuid().ToString("N")[..12];
            await new ScreenStore(fixture.Source, new ScreenWaits()).Listen(app, screen, "DEMO screen", TimeSpan.Zero, null, null, default);
            foreach (var sent in new object?[] { value, asText })
            {
                var result = await client.CallToolAsync("invoke_dashboard_action", new Dictionary<string, object?>
                {
                    ["screen"] = screen, ["dashboardId"] = dashboard, ["version"] = version, ["selectionRevision"] = 0, ["control"] = "pick", ["value"] = sent,
                });
                Assert.False(result.IsError == true, Text(result));
                Assert.Equal(typed, await MemoryRows.Scalar(fixture.Source,
                    "SELECT jsonb_typeof(args->'value') FROM screen_commands WHERE screen_id=@s ORDER BY sent_at DESC LIMIT 1", ("s", screen)));
                var got = (string?)await MemoryRows.Scalar(fixture.Source,
                    "SELECT (args->'value')::text FROM screen_commands WHERE screen_id=@s ORDER BY sent_at DESC LIMIT 1", ("s", screen));
                Assert.True(JsonNode.DeepEquals(value, JsonNode.Parse(got!)), got);
            }
            // Text that holds no value of the control's kind is still refused.
            var wrong = await client.CallToolAsync("invoke_dashboard_action", new Dictionary<string, object?>
            {
                ["screen"] = screen, ["dashboardId"] = dashboard, ["version"] = version, ["selectionRevision"] = 0, ["control"] = "pick", ["value"] = "next week",
            });
            Assert.True(wrong.IsError);
            Assert.Contains("typed value is unavailable", Text(wrong));
        }
        finally { await client.DisposeAsync(); await engine.DisposeAsync(); folder.Delete(true); }
    }

    // report_work refuses verified.checks as a text line, as a list and as nested objects, in words that give the one
    // shape it takes, before the database is asked (nothing is reported, the ticket's revision stays); verified sent as its
    // JSON text is read as the object and checked the same way; the one shape passes this check.
    [PostgresFact] public async Task ReportWork_VerifiedChecks_RefusedInWordsThatNameTheShape_EitherWayItArrives()
    {
        var (engine, client, principal, folder) = await Boot();
        try
        {
            var store = new MemoryStore(fixture.Source);
            var ticket = (await store.CreateWork(principal, new("DEMO: mend the fence", Project: "finish-tools"), "task", "ready", null, null, MemoryLogins.Mcp, default)).Write.Id;
            var claim = (await store.ClaimWork(principal, ticket, null, "DEMO desk - claude-code", null, MemoryLogins.Mcp, default)).Claimed!.Id;
            var revision = await WorkReports.Revision(fixture.Source, ticket);
            async Task<CallToolResult> Report(object? verified) => await client.CallToolAsync(MemoryTools.ReportWorkTool, new Dictionary<string, object?>
            {
                ["report_id"] = Guid.NewGuid(), ["ticket"] = ticket, ["claim_id"] = claim, ["expected_revision"] = revision, ["kind"] = "receipt",
                ["outcome"] = "DEMO checked the fence.", ["verified"] = verified,
            });
            JsonObject Verified(JsonNode checks) => new() { ["criterion"] = "DEMO the fence stands.", ["evidence"] = "DEMO it stands.", ["checks"] = checks.DeepClone() };
            foreach (var checks in new JsonNode[]
            {
                JsonValue.Create("private-main: merged as 1a2b3c4")!,
                new JsonArray(new JsonObject { ["name"] = "private-main", ["evidence"] = "merged as 1a2b3c4" }),
                new JsonObject { ["private-main"] = new JsonObject { ["evidence"] = "merged as 1a2b3c4" } },
            })
                foreach (var sent in new object[] { Verified(checks), Verified(checks).ToJsonString() })
                {
                    var refused = await Report(sent);
                    Assert.True(refused.IsError == true || refused.StructuredContent is { } sc && sc.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False, Text(refused));
                    Assert.Equal(MemoryTools.ChecksWords, (string?)JsonNode.Parse(Text(refused))?["error"] ?? Text(refused));
                    Assert.Equal(revision, await WorkReports.Revision(fixture.Source, ticket));
                    Assert.Equal(0L, Convert.ToInt64(await MemoryRows.Scalar(fixture.Source, "SELECT count(*) FROM work_receipts WHERE ticket=@t", ("t", ticket))));
                }
            // The one shape passes this check (work_report then answers for itself: here the ticket is not in Review).
            var flat = await Report(Verified(new JsonObject { ["private-main"] = "merged as 1a2b3c4" }).ToJsonString());
            Assert.DoesNotContain("verified.checks is one flat object", Text(flat));
            // The tool's own words give the shape.
            var listed = (await client.ListToolsAsync()).Single(t => t.Name == MemoryTools.ReportWorkTool);
            Assert.Contains("checks: {\"private-main\": \"merged as 1a2b3c4\"}", listed.Description);
            Assert.Contains("checks: {\"private-main\": \"merged as 1a2b3c4\"}", listed.JsonSchema.GetProperty("properties").GetProperty("verified").GetProperty("description").GetString());
        }
        finally { await client.DisposeAsync(); await engine.DisposeAsync(); folder.Delete(true); }
    }
}
