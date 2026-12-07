using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Adapters;
using Knowledge.Mcp;
using Knowledge.Relationships;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Knowledge.Tests;

// A dashboard page may hold 2,000,000 characters, up from 300,000, and a page of that size gets through every hop the engine
// has: the door at /mcp on a real Kestrel server with the engine's own limits (Engine.Limits, 512 KiB for every request,
// which the in-memory test server does not keep), the tool's own bounds, the database's check, and the app's read of it.
// Each page is heavy in < > & and ', which System.Text.Json writes as six-byte escapes, so a call that carries one is as
// large as JSON can make it. Every dashboard, title and login is made up.
static class Pages
{
    // A page of exactly `length` characters: a line, then a comment made of < > & ' until the length is reached.
    public static string Heavy(int length)
    {
        const string head = "<p>DEMO page</p><!--", tail = "-->";
        var fill = new StringBuilder(length);
        fill.Append(head);
        while (fill.Length < length - tail.Length) fill.Append("<>&'");
        fill.Length = length - tail.Length;
        return fill.Append(tail).ToString();
    }

    // A page of exactly `length` characters the engine's answers write at six bytes each: control characters, which JSON
    // writes as escapes (the engine's HTTP answers write < > & ' and other characters outside ASCII as they are, one to
    // three bytes each). Not a page anyone would write, but the most a page can weigh in an answer.
    public static string Weightiest(int length)
    {
        const string head = "<p>DEMO page</p><!--", tail = "-->";
        return head + new string((char)1, length - head.Length - tail.Length) + tail;
    }

    // A JSON-RPC call as System.Text.Json writes it with its default encoder, which escapes < > & ' as six bytes each.
    public static byte[] Call(string tool, object arguments, int id = 1) =>
        JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id, method = "tools/call", @params = new { name = tool, arguments } });

    // One POST to /mcp on `engine`, with or without a length (chunked), and Expect: 100-continue so a body refused by its
    // length is never sent.
    public static async Task<(HttpStatusCode Status, JsonNode? Body)> Post(McpEngine engine, byte[] body, string token = McpEngine.Assistant, bool chunked = false)
    {
        using var http = new HttpClient(engine.Handler()) { Timeout = TimeSpan.FromMinutes(2) };
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://engine/mcp");
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.TryAddWithoutValidation("Accept", McpEngine.Both);
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        request.Headers.ExpectContinue = true;
        if (chunked) { request.Headers.TransferEncodingChunked = true; request.Content.Headers.ContentLength = null; }
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            text = text.Split('\n').Where(l => l.StartsWith("data: ", StringComparison.Ordinal)).Select(l => l[6..]).FirstOrDefault() ?? "";
        return (response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    public static string? Code(JsonNode? body) => (string?)body?["result"]?["structuredContent"]?["error"]?["code"];
    public static string Text(JsonNode? body) =>
        string.Join(" ", (body?["result"]?["content"]?.AsArray() ?? []).Select(c => (string?)c?["text"] ?? ""));
}

public sealed class PageLimitDoorTests
{
    // A body of exactly `size` bytes: a tools/call of `tool` whose one argument is padded with x's (no escapes).
    static byte[] Sized(string tool, string argument, int size)
    {
        var bare = Pages.Call(tool, new Dictionary<string, string> { [argument] = "" }).Length;
        var body = Pages.Call(tool, new Dictionary<string, string> { [argument] = new string('x', size - bare) });
        Assert.Equal(size, body.Length);
        return body;
    }

    [Fact] public void The_allowance_is_the_largest_page_at_six_bytes_a_character_and_512_KiB_for_the_rest()
    {
        Assert.Equal(2_000_000, DashboardDraft.MaxHtml);
        Assert.Equal(512 * 1024, HarnessDoor.MaxBody);
        Assert.Equal(12_524_288, HarnessDoor.PageBody);
        // The heaviest page this test sends, as a client writes it, fits with room for the rest of the call.
        var page = Pages.Call("save_dashboard", new { title = "DEMO", note = "DEMO", html = Pages.Heavy(DashboardDraft.MaxHtml) });
        Assert.InRange(page.Length, 6 * DashboardDraft.MaxHtml - 6 * 20, HarnessDoor.PageBody - 400 * 1024);
        // Every place that states the limit says the same: save_dashboard's description and the app's contract.
        var limit = DashboardDraft.MaxHtml.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        var described = HarnessTools.Create(TestSettings.Use(), []).Single(t => t.ProtocolTool.Name == "save_dashboard").ProtocolTool.Description!;
        Assert.Contains($"The page is a body fragment, at most {limit} characters", described);
        var schema = JsonNode.Parse(File.ReadAllText(Path.Combine(Schemas.Folder("mcp"), "app_dashboards.output.schema.json")))!;
        static IEnumerable<JsonNode> Html(JsonNode? node) => node switch
        {
            JsonObject o => o.SelectMany(p => p.Key == "html" && p.Value is JsonObject h ? [h, .. Html(p.Value)] : Html(p.Value)),
            JsonArray a => a.SelectMany(Html),
            _ => [],
        };
        Assert.Equal([DashboardDraft.MaxHtml], Html(schema).Select(h => (int)h["maxLength"]!).Distinct());
    }

    [Fact] public async Task A_call_other_than_a_dashboard_save_over_512_KiB_is_still_refused_before_any_tool_runs()
    {
        await using var engine = await McpEngine.Start(TestSettings.Use(), kestrel: true);
        int Harness() => engine.Reached.Count(r => r == "harness");

        // At 512 KiB a call passes the door and reaches the MCP SDK, whatever the tool answers.
        var (status, _) = await Pages.Post(engine, Sized("search_knowledge", "query", HarnessDoor.MaxBody));
        Assert.NotEqual(HttpStatusCode.RequestEntityTooLarge, status);
        Assert.Equal(1, Harness());

        // One byte more is refused at the door with the contract's too_large, with or without a length, and the SDK never
        // sees it: a tool call, a dashboard read, and a tools/list padded with spaces.
        var over = Sized("search_knowledge", "query", HarnessDoor.MaxBody + 1);
        foreach (var chunked in new[] { false, true })
        {
            var refused = await Pages.Post(engine, over, chunked: chunked);
            Assert.Equal((HttpStatusCode.RequestEntityTooLarge, "too_large"), (refused.Status, Pages.Code(refused.Body)));
        }
        var read = await Pages.Post(engine, Sized("dashboard_history", "dashboardId", HarnessDoor.MaxBody + 1));
        Assert.Equal((HttpStatusCode.RequestEntityTooLarge, "too_large"), (read.Status, Pages.Code(read.Body)));
        var listing = Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""" + new string(' ', HarnessDoor.MaxBody));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Pages.Post(engine, listing)).Status);
        // A body that names save_dashboard twice, or names it outside a tools/call, is not a dashboard save.
        var twice = Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"save_dashboard\",\"name\":\"search_knowledge\",\"arguments\":{\"query\":\""
            + new string('x', HarnessDoor.MaxBody) + "\"}}}");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Pages.Post(engine, twice)).Status);
        var notCall = Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\",\"params\":{\"name\":\"save_dashboard\",\"pad\":\""
            + new string('x', HarnessDoor.MaxBody) + "\"}}");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Pages.Post(engine, notCall)).Status);
        // A dashboard save over its own allowance is refused too, by its length or, without one, as it is read.
        var huge = Sized("save_dashboard", "html", HarnessDoor.PageBody + 1);
        foreach (var chunked in new[] { false, true })
        {
            var refused = await Pages.Post(engine, huge, chunked: chunked);
            Assert.Equal((HttpStatusCode.RequestEntityTooLarge, "too_large"), (refused.Status, Pages.Code(refused.Body)));
        }
        Assert.Equal(1, Harness());

        // One more pass: the door keeps nothing from a refusal, and the next ordinary call answers.
        var after = await Pages.Post(engine, Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}"""));
        Assert.Equal(HttpStatusCode.OK, after.Status);
        Assert.Contains("save_dashboard", after.Body!["result"]!["tools"]!.AsArray().Select(t => (string?)t!["name"]));
        Assert.Equal(2, Harness());
    }

    [Fact] public async Task A_page_of_2000000_characters_passes_the_door_and_one_of_2000001_is_refused_in_words_that_name_the_limit()
    {
        await using var engine = await McpEngine.Start(TestSettings.Use(), kestrel: true);
        var limit = $"html is the page, at most {DashboardDraft.MaxHtml:N0} characters";

        // 2,000,001 characters, as heavy as JSON makes them (about 12 MB): through the door, then refused by the tool,
        // which names the limit. Nothing is saved: the tool refuses before it reads anything.
        var over = Pages.Call("save_dashboard", new { title = "DEMO page", note = "First version.", html = Pages.Heavy(DashboardDraft.MaxHtml + 1) });
        Assert.True(over.Length > 6 * DashboardDraft.MaxHtml, $"{over.Length} bytes");
        var refused = await Pages.Post(engine, over);
        Assert.Equal(HttpStatusCode.OK, refused.Status);
        Assert.True((bool?)refused.Body!["result"]!["isError"] == true);
        Assert.Contains(limit, Pages.Text(refused.Body));

        // 2,000,000: the page is taken, and the call stops only at what else it lacks (here, its feeds).
        var page = Pages.Call("save_dashboard", new { title = "DEMO page", note = "First version.", html = Pages.Heavy(DashboardDraft.MaxHtml) });
        var taken = await Pages.Post(engine, page);
        Assert.Equal(HttpStatusCode.OK, taken.Status);
        Assert.DoesNotContain("html is the page", Pages.Text(taken.Body));
        Assert.Contains("feeds holds 1", Pages.Text(taken.Body));

        // The same through studio_dashboard's update, which carries a candidate page: through the door, and its refusal
        // is the tool's own, not the door's.
        var studio = Pages.Call("studio_dashboard", new { op = "update", sessionId = Guid.NewGuid(), requestId = Guid.NewGuid(), revision = 0,
            draft = new { title = "DEMO page", note = "First version.", html = Pages.Heavy(DashboardDraft.MaxHtml + 1), feeds = Array.Empty<object>() } });
        var drafted = await Pages.Post(engine, studio);
        Assert.Equal(HttpStatusCode.OK, drafted.Status);
        Assert.NotEqual("too_large", Pages.Code(drafted.Body));
    }
}

// The whole way on a real database: a page of 2,000,000 characters saved through save_dashboard over /mcp (real Kestrel,
// a real harness token), read back by the app exactly as the engine answers app_dashboards, whole and within the app's
// cap (app/server/engine.ts: six bytes a character and 1,800,000 for the rest), the heaviest page an answer can carry
// included; one of 2,000,001 refused naming the limit, with nothing saved.
[Collection(SharedStateCollection.Name)]
public sealed class PageLimitDatabaseTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    const int AppDashboardsCap = 6 * 2_000_000 + 1_800_000;

    [PostgresFact] public async Task A_page_of_2000000_characters_saves_over_mcp_comes_back_whole_and_one_more_is_refused()
    {
        var config = MemoryToolSettings.With("tools: on, work: on");
        var folder = Directory.CreateTempSubdirectory("rhythm-page-limit-");
        try
        {
            // The dashboard tools' stores, as the engine registers them (Program.cs).
            var registry = new AdapterRegistry([]);
            var graph = await new Principals(fixture.Source).System(Principals.GraphName, default);
            var map = new RelationshipHost(fixture.Db, () => RelationshipHostConfiguration.From(config, graph, Path.Combine(folder.FullName, "state")),
                c => new CatalogRelationshipSource(c, registry, (wanted, ct) => CatalogReader.Inventory(fixture.Db, c.Principal, wanted, ct)), registry);
            await using var engine = await McpEngine.Start(config, fixture.Db, Engine.Door(fixture.Db, config), kestrel: true, more: services => services
                .AddSingleton(fixture.Source).AddSingleton(registry).AddSingleton(map).AddSingleton<DashboardStore>().AddSingleton<DashboardFeeds>()
                .AddSingleton<ScreenWaits>().AddSingleton<ScreenStore>().AddSingleton<StudioStore>());
            var file = Path.Combine(folder.FullName, "token");
            await new Principals(fixture.Source).Create("page-limit-" + Guid.NewGuid().ToString("N")[..8], "harness", null, file, default);
            var token = await File.ReadAllTextAsync(file);
            var app = (await new Principals(fixture.Source).SyncApp(Principals.NewToken(), default))!.Value;
            var title = "DEMO big page " + Guid.NewGuid().ToString("N")[..8];
            object Arguments(string html) => new { title, note = "First version.", html, feeds = new[] { new { name = "projects", kind = "projects", star = (string?)null } } };
            async Task<long> Versions() => (long)(await MemoryRows.Scalar(fixture.Source,
                "SELECT count(*) FROM dashboard_versions WHERE title=@t", ("t", title)))!;

            var page = Pages.Heavy(DashboardDraft.MaxHtml);
            var body = Pages.Call("save_dashboard", Arguments(page));
            Assert.True(body.Length > 6 * DashboardDraft.MaxHtml, $"{body.Length} bytes");
            var (status, saved) = await Pages.Post(engine, body, token);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.True((bool?)saved!["result"]!["isError"] != true, Pages.Text(saved));
            using var ids = JsonDocument.Parse(Pages.Text(saved));
            var id = ids.RootElement.GetProperty("id").GetGuid();
            Assert.Equal(1, ids.RootElement.GetProperty("version").GetInt32());

            // The app reads it as the engine answers app_dashboards: whole, and valid by the contract. The engine's HTTP
            // answers write < > & ' as they are, so this one is about 2 MB.
            var store = new DashboardStore(fixture.Source);
            var services = new ServiceCollection().AddSingleton(store).AddSingleton(new DashboardFeeds(fixture.Db, map, AdapterRegistry.Empty)).BuildServiceProvider();
            async Task<(int Status, byte[] Answer)> Read(int version)
            {
                var context = new DefaultHttpContext { RequestServices = services };
                context.Request.Method = "POST";
                context.Request.Body = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id = "d", method = "tools/call",
                    @params = new { name = "app_dashboards", arguments = new { id, version } } }));
                context.Response.Body = new MemoryStream();
                await AppEndpoint.Handle(context, new Caller(app, "app", "app", null), map, new AppHealth(fixture.Db, config), AdapterRegistry.Empty);
                return (context.Response.StatusCode, ((MemoryStream)context.Response.Body).ToArray());
            }
            JsonNode Opened(byte[] answer)
            {
                var dashboard = JsonNode.Parse(answer)!["result"]!["structuredContent"]!;
                Schemas.Valid(Schemas.Folder("mcp"), "app_dashboards.output.schema.json", dashboard);
                return dashboard;
            }
            var (read, answer) = await Read(1);
            Assert.Equal(200, read);
            Assert.InRange(answer.Length, DashboardDraft.MaxHtml, 3_600_000);
            Assert.Equal(page, (string?)Opened(answer)["dashboard"]!["html"]);

            // The heaviest page an answer can carry, each character a six-byte escape, as the next version: it saves, and
            // its answer is over the app's old cap of 3,600,000 bytes and within the new one.
            var weightiest = Pages.Weightiest(DashboardDraft.MaxHtml);
            var (heavy, second) = await Pages.Post(engine, Pages.Call("save_dashboard", new { dashboardId = id, title, note = "Second version.", html = weightiest,
                feeds = new[] { new { name = "projects", kind = "projects", star = (string?)null } } }), token);
            Assert.Equal(HttpStatusCode.OK, heavy);
            Assert.True((bool?)second!["result"]!["isError"] != true, Pages.Text(second));
            var (readHeavy, heaviest) = await Read(2);
            Assert.Equal(200, readHeavy);
            Assert.InRange(heaviest.Length, 6 * DashboardDraft.MaxHtml - 6 * 20, AppDashboardsCap);
            Assert.Equal(weightiest, (string?)Opened(heaviest)["dashboard"]!["html"]);

            // 2,000,001 characters: refused in words that name the limit, and nothing is saved.
            var (over, refused) = await Pages.Post(engine, Pages.Call("save_dashboard", Arguments(Pages.Heavy(DashboardDraft.MaxHtml + 1))), token);
            Assert.Equal(HttpStatusCode.OK, over);
            Assert.True((bool?)refused!["result"]!["isError"] == true);
            Assert.Contains($"at most {DashboardDraft.MaxHtml:N0} characters", Pages.Text(refused));
            Assert.Equal(2, await Versions());

            // One more pass: the saved pages read as they did, and a small next version still saves beside them.
            var (again, same) = await Read(1);
            Assert.Equal(200, again);
            Assert.Equal(page, (string?)Opened(same)["dashboard"]!["html"]);
            var (next, third) = await Pages.Post(engine, Pages.Call("save_dashboard", new { dashboardId = id, title, note = "Third version.",
                html = "<p>DEMO small</p>", feeds = new[] { new { name = "projects", kind = "projects", star = (string?)null } } }), token);
            Assert.Equal(HttpStatusCode.OK, next);
            Assert.True((bool?)third!["result"]!["isError"] != true, Pages.Text(third));
            Assert.Equal(3, await Versions());
            Assert.Equal(weightiest, (string?)Opened((await Read(2)).Answer)["dashboard"]!["html"]);
        }
        finally { folder.Delete(true); }
    }
}
