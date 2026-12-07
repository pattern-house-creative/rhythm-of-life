using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Cli;
using Knowledge.Mcp;
using ModelContextProtocol.Protocol;

namespace Knowledge.Tests;

[Collection(SharedStateCollection.Name)]
public class CollectionReaderTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    [PostgresFact]
    public Task Collection_reader_stays_scoped_when_household_scoping_is_off() => CheckReader("off");

    [PostgresFact]
    public Task Collection_reader_stays_scoped_when_household_scoping_is_on() => CheckReader("on");

    async Task CheckReader(string scopes)
    {
        var source = fixture.Source;
        await Scoped.Mode(source, scopes);
        await MemoryLogins.Family(source);
        var people = await MemoryLogins.Make(source, "reader-" + scopes);
        var memories = new MemoryStore(source);
        var call = MemoryLogins.Mcp;
        var slug = "reader-samples-" + scopes;
        var project = (await memories.CreateProject(people.Alex, new(slug, Scope: "shared"), call, default)).Project;
        var included = (await memories.Create(people.Alex, new("DEMO blue test card", Scope: "shared", Project: slug), call, default)).Id;
        var excluded = (await memories.Create(people.Alex, new("DEMO green test card", Scope: "shared", Project: "reader-other-" + scopes), call, default)).Id;
        var workItem = (await memories.CreateWork(people.Alex, new("DEMO check a sample", Scope: "shared", Project: slug),
            "task", "ready", null, null, call, default)).Write.Id;
        var credentials = new Principals(source);
        var config = MemoryToolSettings.With("tools: on, work: on, capsules: on");
        await using var engine = await McpEngine.Start(config, fixture.Db, Engine.Door(fixture.Db, config));
        var folder = Directory.CreateTempSubdirectory("rhythm-reader-");
        try
        {
            var work = Path.Combine(folder.FullName, "work");
            var personal = Path.Combine(folder.FullName, "personal");
            var workName = "reader-test-" + scopes;
            await Assert.ThrowsAsync<ArgumentException>(() => credentials.Create(workName, "reader", null, null, work, default, readProject: Guid.NewGuid()));
            var deploy = new DeployFolder(folder.FullName);
            Assert.Equal(0, await TokenCommand.Token(deploy, ["create", workName, "--role", "reader", "--project", project.Id.ToString(), "--out", work],
                TextWriter.Null, credentials));
            await credentials.Create("personal-test-" + scopes, "harness", null, personal, default);
            var auth = "Bearer " + await File.ReadAllTextAsync(work);
            await using var reader = await McpEngine.Connect(engine.Handler(), auth);
            await using var owner = await McpEngine.Connect(engine.Handler(), "Bearer " + await File.ReadAllTextAsync(personal));
            Assert.Equal(new[] { "read_record", "search_records" }, (await reader.ListToolsAsync()).Select(t => t.Name).Order());
            var search = await reader.CallToolAsync("search_records", new Dictionary<string, object?> { ["query"] = "test card" });
            var record = Assert.Single(search.StructuredContent!.Value.GetProperty("records").EnumerateArray());
            Assert.Equal(included, record.GetProperty("id").GetGuid());
            var direct = await reader.CallToolAsync("read_record", new Dictionary<string, object?> { ["id"] = included });
            Assert.Equal("DEMO blue test card", Assert.Single(direct.Content.OfType<TextContentBlock>()).Text);
            Assert.Empty(await reader.ListResourcesAsync());
            Assert.Equal("rhythm://records/{id}", Assert.Single(await reader.ListResourceTemplatesAsync()).UriTemplate);
            var contents = await reader.ReadResourceAsync($"rhythm://records/{included}");
            Assert.Equal("DEMO blue test card", Assert.IsType<TextResourceContents>(Assert.Single(contents.Contents)).Text);

            async Task<(HttpStatusCode Status, JsonNode? Body)> Send(string method, object args)
            {
                var reply = await engine.Send("POST", "/mcp", JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = args }), auth);
                reply.Response.Dispose();
                return (reply.Status, reply.Body);
            }
            Assert.Equal(HttpStatusCode.NotFound, (await Send("resources/read", new { uri = $"rhythm://records/{excluded}" })).Status);
            Assert.Equal(HttpStatusCode.NotFound, (await Send("resources/read", new { uri = "rhythm://capsules/core" })).Status);
            Assert.Equal(HttpStatusCode.NotFound, (await Send("tools/call", new { name = "read_record", arguments = new { id = excluded } })).Status);
            async Task<object?> State() => await MemoryLogins.Scalar(source, """
                SELECT jsonb_build_array((SELECT count(*) FROM memories),(SELECT count(*) FROM resources),
                    (SELECT count(*) FROM dashboards),(SELECT count(*) FROM screen_commands),
                    (SELECT state FROM memory_work WHERE memory_id=@id))::text
                """, ("id", workItem));
            var before = await State();
            var denied = new Dictionary<string, object>
            {
                ["remember"] = new { content = "DEMO blocked write" },
                ["update_work"] = new { id = workItem, state = "active" },
                ["save_dashboard"] = new { title = "DEMO sample", note = "First version.", html = "<p>DEMO</p>", feeds = Array.Empty<object>() },
                ["control_screen"] = new { action = "home", screen = "demo-screen" },
                ["save_household_document"] = new { fileId = "demo", title = "DEMO document", content = "DEMO", modifiedAt = DateTimeOffset.UtcNow },
                ["get"] = new { id = excluded },
                ["recall"] = new { query = "test card" },
                ["future_tool"] = new { }
            };
            foreach (var (name, arguments) in denied)
                Assert.Equal(HttpStatusCode.Forbidden, (await Send("tools/call", new { name, arguments })).Status);
            Assert.Equal(before, await State());
            if (scopes == "on")
            {
                async Task Move(string scope, params Guid[] selected)
                {
                    var plan = await memories.CollectionPrivacy(people.Alex, project.Id, scope, null, null, call, default);
                    await memories.CollectionPrivacy(people.Alex, project.Id, scope, (string)plan["basis"]!, selected, call, default);
                }
                await Move("private");
                Assert.Equal(HttpStatusCode.NotFound, (await Send("resources/read", new { uri = $"rhythm://records/{included}" })).Status);
                Assert.Equal(HttpStatusCode.NotFound, (await Send("tools/call", new { name = "read_record", arguments = new { id = workItem } })).Status);
                var hidden = await reader.CallToolAsync("search_records", new Dictionary<string, object?> { ["query"] = "test card" });
                Assert.Empty(hidden.StructuredContent!.Value.GetProperty("records").EnumerateArray());
                var signedOut = await engine.Send("POST", "/mcp", """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", null);
                using (signedOut.Response) Assert.Equal(HttpStatusCode.Unauthorized, signedOut.Status);
                await Move("shared", included);
                Assert.Equal(HttpStatusCode.OK, (await Send("resources/read", new { uri = $"rhythm://records/{included}" })).Status);
                Assert.Equal(HttpStatusCode.NotFound, (await Send("resources/read", new { uri = $"rhythm://records/{workItem}" })).Status);
            }
            await memories.UpdateProject(people.Alex, project.Id, new(Status: "archived"), null, call, default);
            Assert.Equal(HttpStatusCode.NotFound, (await Send("resources/read", new { uri = $"rhythm://records/{included}" })).Status);
            Assert.Contains(await owner.ListToolsAsync(), t => t.Name == "remember");
            Assert.Equal(1, await credentials.Revoke(workName, default));
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send("tools/list", new { })).Status);
            Assert.Contains(await owner.ListToolsAsync(), t => t.Name == "save_dashboard");
            var saved = await owner.CallToolAsync("remember", new Dictionary<string, object?> { ["content"] = "DEMO personal client write", ["workspace"] = "shared" });
            Assert.True(saved.IsError != true, string.Join(" ", saved.Content.OfType<TextContentBlock>().Select(c => c.Text)));
        }
        finally { folder.Delete(true); }
    }
}
