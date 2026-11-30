using System.Net;
using System.Text.Json;
using Knowledge.Cli;
using Knowledge.Mcp;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Knowledge.Tests;

[Collection(SharedStateCollection.Name)]
public sealed class ReadOnlyHarnessTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    [PostgresFact] public Task Same_records_with_scopes_off() => CheckParity("off");
    [PostgresFact] public Task Same_records_with_scopes_on() => CheckParity("on");

    static async Task<string> Read(McpClient client, string tool, Dictionary<string, object?> args)
    {
        var reply = await client.CallToolAsync(tool, args);
        Assert.False(reply.IsError == true, string.Join(" ", reply.Content.OfType<TextContentBlock>().Select(t => t.Text)));
        return reply.StructuredContent?.GetRawText() ?? Assert.Single(reply.Content.OfType<TextContentBlock>()).Text;
    }

    static async Task<string> Resource(McpClient client, string uri) =>
        Assert.IsType<TextResourceContents>(Assert.Single((await client.ReadResourceAsync(uri)).Contents)).Text;

    async Task CheckParity(string scopes)
    {
        var db = fixture.Db;
        var source = fixture.Source;
        await Scoped.Mode(source, scopes);
        await MemoryLogins.Family(source);
        var people = await MemoryLogins.Make(source, "parity-" + scopes);
        var store = new MemoryStore(source);
        var config = RhythmConfig.Parse(TestSettings.Yaml.Replace("legacySearch: false", "legacySearch: false, recall: on, recallLog: on")
            + $"\nmemory: {{ scopes: {scopes}, tools: on, capsules: on, work: on }}\n");
        var validation = new StandInValidation();
        await using var engine = await McpEngine.Start(config, db, Engine.Door(db, config),
            more: services => services.AddSingleton(new Retrieval(db, validation)).AddSingleton<RecallFactory>((options, log) => new Recall(db, null, options: options, log: log)));
        var folder = Directory.CreateTempSubdirectory("rhythm-read-parity-");
        var credentials = new Principals(source);
        try
        {
            var workPath = Path.Combine(folder.FullName, "work");
            var personalPath = Path.Combine(folder.FullName, "personal");
            var ownerId = await credentials.Create("personal", "harness", null, "alex", personalPath, default);
            Assert.Equal(0, await TokenCommand.Token(new DeployFolder(folder.FullName),
                ["create", "work-reader", "--role", "reader", "--read-as", "personal", "--out", workPath], TextWriter.Null, credentials));
            var workAuth = "Bearer " + await File.ReadAllTextAsync(workPath);
            await using var reader = await McpEngine.Connect(engine.Handler(), workAuth);
            await using var personal = await McpEngine.Connect(engine.Handler(), "Bearer " + await File.ReadAllTextAsync(personalPath));
            Assert.Equal(ReadOnlyHarness.Instructions, reader.ServerInstructions);
            Assert.Equal(MemoryInstructions.For(config), personal.ServerInstructions);
            Assert.Equal(ownerId.ToString(), await Scoped.Scalar(source,
                "SELECT detail->>'readAs' FROM admin_events WHERE event='token_made' AND detail->>'name'='work-reader' ORDER BY id DESC LIMIT 1"));

            var readTools = (await reader.ListToolsAsync()).Select(t => t.Name).ToArray();
            Assert.Contains("get", readTools);
            Assert.Contains("search_resources", readTools);
            Assert.Contains("list_work", readTools);
            Assert.Contains(await personal.ListToolsAsync(), t => t.Name == "remember");
            var example = "parity" + scopes;
            var memoryIds = new List<Guid>();
            foreach (var collection in new[] { "left", "right" })
            {
                var project = $"{example}-{collection}";
                var id = (await store.Create(ownerId, new($"DEMO {example} {collection}", Scope: "shared", Project: project), MemoryLogins.Mcp, default)).Id;
                memoryIds.Add(id);
                await store.SetStatus(ownerId, id, "canonical", null, MemoryLogins.Mcp, default);
                await store.SetCapsule(ownerId, id, "project", "current-state", null, MemoryLogins.Mcp, default, clients: true);
                var direct = await Read(reader, "get", new() { ["id"] = id });
                Assert.Equal(await Read(personal, "get", new() { ["id"] = id }), direct);
                Assert.Contains($"DEMO {example} {collection}", direct);
                var uri = $"rhythm://capsules/shared/projects/{project}";
                var capsule = await Resource(reader, uri);
                Assert.Equal(await Resource(personal, uri), capsule);
                Assert.Contains($"DEMO {example} {collection}", capsule);
            }
            foreach (var uri in new[] { CapsuleResources.CoreUri, "rhythm://capsules/shared/core", ToolText.DashboardGuideUri })
                Assert.Equal(await Resource(personal, uri), await Resource(reader, uri));
            Assert.Equal((await personal.ListResourcesAsync()).Select(r => r.Uri).Order(), (await reader.ListResourcesAsync()).Select(r => r.Uri).Order());
            Assert.Equal((await personal.ListResourceTemplatesAsync()).Select(r => r.UriTemplate).Order(), (await reader.ListResourceTemplatesAsync()).Select(r => r.UriTemplate).Order());

            await CheckCatalog(personal, reader, validation, scopes, example);
            if (scopes == "on")
            {
                var privateId = (await store.Create(people.Sam, new("DEMO private sample", Scope: "private"), MemoryLogins.Mcp, default)).Id;
                foreach (var client in new[] { personal, reader })
                    Assert.True((await client.CallToolAsync("get", new Dictionary<string, object?> { ["id"] = privateId })).IsError);
            }
            var beforeRecall = await MemoryLogins.Count(source, "recall_log");
            var recalled = await Read(reader, "recall", new() { ["query"] = example });
            Assert.Contains(example, recalled);
            Assert.Equal(beforeRecall, await MemoryLogins.Count(source, "recall_log"));
            Assert.Equal(recalled, await Read(personal, "recall", new() { ["query"] = example }));
            Assert.Equal(beforeRecall + 1, await MemoryLogins.Count(source, "recall_log"));
            async Task<object?> Followed() => await Scoped.Scalar(source, "SELECT coalesce(sum(cardinality(followed)),0) FROM recall_log");
            var beforeGet = await Followed();
            foreach (var id in memoryIds) await Read(reader, "get", new() { ["id"] = id });
            Assert.Equal(beforeGet, await Followed());

            var item = (await store.CreateWork(ownerId, new("DEMO sample work", Scope: "shared", Project: example + "-left"), "task", "ready", null, null, MemoryLogins.Mcp, default)).Write.Id;
            await CheckRefusals(engine, workAuth, readTools, item);
            async Task<HttpStatusCode> Probe()
            {
                var response = await engine.Send("POST", "/mcp", """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", workAuth);
                response.Response.Dispose();
                return response.Status;
            }
            if (scopes == "off")
            {
                Assert.Equal(1, await credentials.Revoke("work-reader", default));
                Assert.Equal(HttpStatusCode.Unauthorized, await Probe());
                await Read(personal, "remember", new() { ["content"] = "DEMO personal client still writes", ["workspace"] = "shared" });
                Assert.Equal(1, await credentials.Revoke("personal", default));
            }
            else
            {
                Assert.Equal(1, await credentials.Revoke("personal", default));
                await credentials.Create("personal", "harness", null, "sam", Path.Combine(folder.FullName, "replacement"), default);
                Assert.Equal(HttpStatusCode.Unauthorized, await Probe());
                Assert.Equal(1, await credentials.Revoke("work-reader", default));
                Assert.Equal(1, await credentials.Revoke("personal", default));
            }
        }
        finally
        {
            await credentials.Revoke("work-reader", default);
            await credentials.Revoke("personal", default);
            folder.Delete(true);
        }
    }

    async Task CheckCatalog(McpClient personal, McpClient reader, StandInValidation validation, string scopes, string example)
    {
        var source = fixture.Source;
        var shared = await Scoped.Row(source, "household", "documents", "shared", example + "-shared");
        var mine = await Scoped.Row(source, "alex", "documents", "private", example + "-mine");
        var other = await Scoped.Row(source, "sam", "documents", "private", example + "-other");
        var deleted = await Scoped.Row(source, "household", "documents", "shared", example + "-deleted", status: "deleted");
        var unconfirmed = await Scoped.Row(source, "household", "unconfirmed-source", "shared", example + "-source");
        await Scoped.Execute(source, "UPDATE resources SET title=@q WHERE id=ANY(@rows)", ("q", example), ("rows", new[] { shared, mine, other, deleted, unconfirmed }));
        var expected = scopes == "on" ? new[] { shared, mine } : new[] { shared, mine, other };
        foreach (var tool in new[] { "search_resources", "search_knowledge" })
        {
            var search = await Read(reader, tool, new() { ["query"] = example });
            Assert.Equal(await Read(personal, tool, new() { ["query"] = example }), search);
            Assert.Equal(expected.Order(), JsonDocument.Parse(search).RootElement.EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).Order());
        }
        foreach (var id in new[] { shared, mine, other, deleted, unconfirmed })
        {
            var direct = await Read(reader, "get_resource", new() { ["resourceId"] = id });
            Assert.Equal(await Read(personal, "get_resource", new() { ["resourceId"] = id }), direct);
            Assert.Equal(expected.Contains(id), direct.Contains(id.ToString()));
        }

        validation.Held.Add(("unconfirmed-source", example + "-source", null));
        foreach (var client in new[] { personal, reader })
        {
            Assert.Contains(unconfirmed.ToString(), await Read(client, "search_resources", new() { ["query"] = example }));
            Assert.Contains(unconfirmed.ToString(), await Read(client, "get_resource", new() { ["resourceId"] = unconfirmed }));
        }
        validation.Held.Clear();
        Assert.Equal("[]", await Read(reader, "get_resource", new() { ["resourceId"] = unconfirmed }));
    }

    async Task CheckRefusals(McpEngine engine, string workAuth, string[] readTools, Guid item)
    {
        var source = fixture.Source;
        async Task<object?> State() => await Scoped.Scalar(source, """
            SELECT jsonb_build_array((SELECT count(*) FROM memories),(SELECT count(*) FROM resources),
                (SELECT count(*) FROM dashboards),(SELECT count(*) FROM screen_commands),
                (SELECT state FROM memory_work WHERE memory_id=@item))::text
            """, ("item", item));
        var before = await State();
        var denied = new Dictionary<string, object>
        {
            ["remember"] = new { content = "DEMO refused" },
            ["update_work"] = new { id = item, state = "active" },
            ["save_dashboard"] = new { title = "DEMO refused", html = "<p>DEMO</p>", note = "DEMO", feeds = Array.Empty<object>() },
            ["control_screen"] = new { action = "home", screen = "demo-screen" },
            ["discover_dashboard_controls"] = new { screen = "demo-screen", dashboardId = Guid.NewGuid(), version = 1 },
            ["save_household_document"] = new { fileId = "demo", title = "DEMO", content = "DEMO", modifiedAt = DateTimeOffset.UtcNow },
            ["future_tool"] = new { }
        };
        foreach (var (name, arguments) in denied)
        {
            Assert.DoesNotContain(name, readTools);
            var refusal = await engine.Send("POST", "/mcp", JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name, arguments } }), workAuth);
            refusal.Response.Dispose();
            Assert.Equal(HttpStatusCode.Forbidden, refusal.Status);
        }
        Assert.Equal(before, await State());
    }
}
