using System.IO.Pipelines;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Connectors;
using Knowledge.Mcp;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Knowledge.Tests;

// The hand-off tool's choice is an object. A client given no type for an argument sends an object as its JSON text
// (Claude Code does), and T3 records the call's input as it was sent: the engine lists the argument as an object, reads
// such text as the object, and matches T3's record of the call the same way. Fictional data only.
public sealed class HandoffArgumentTests
{
    [Fact] public void The_handoff_tool_lists_its_choice_as_an_object()
    {
        // The tool descriptions name the settings' people: settings loaded, whichever test ran before.
        TestSettings.Use();
        var tool = HarnessTools.Create(MemoryToolSettings.With("tools: on, work: on"), []).Single(t => t.ProtocolTool.Name == T3Runtime.HandoffTool);
        var choice = tool.ProtocolTool.InputSchema.GetProperty("properties").GetProperty("choice");
        Assert.Equal(JsonValueKind.Object, choice.ValueKind);
        Assert.Equal("object", choice.GetProperty("type").GetString());
        Assert.Contains("choice", tool.ProtocolTool.InputSchema.GetProperty("required").EnumerateArray().Select(r => r.GetString()));
    }

    [Fact] public async Task An_object_sent_as_json_text_is_read_as_the_object()
    {
        var made = McpServerTool.Create((JsonElement choice) => $"{choice.ValueKind} {(choice.ValueKind == JsonValueKind.Object ? choice.GetProperty("op").GetString() : "")}",
            new McpServerToolCreateOptions { Name = "echo_choice" });
        // As the SDK lists it, an opaque argument takes anything: text stays text.
        var untyped = new CheckedTool(McpServerTool.Create((JsonElement choice) => choice.ValueKind.ToString(), new McpServerToolCreateOptions { Name = "echo_any" }));
        made.ProtocolTool.InputSchema = ToolArguments.WithObjectArgument(made.ProtocolTool.InputSchema, "choice", "DEMO choice");
        var typed = new CheckedTool(made);
        var toServer = new Pipe(); var toClient = new Pipe();
        var database = new Database(Npgsql.NpgsqlDataSource.Create("Host=example.invalid;Database=none"));
        var services = new ServiceCollection().AddSingleton<IHttpContextAccessor>(new HarnessLogin(Guid.NewGuid()))
            .AddSingleton(database).AddSingleton(new Retrieval(database)).BuildServiceProvider();
        await using var server = McpServer.Create(new StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream()),
            new McpServerOptions { ToolCollection = [typed, untyped] }, null, services);
        var running = server.RunAsync();
        await using var client = await McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()));
        async Task<(bool Refused, string Text)> Call(string tool, object? choice)
        {
            var result = await client.CallToolAsync(tool, new Dictionary<string, object?> { ["choice"] = choice });
            return (result.IsError == true, string.Join(" ", result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
        }
        var routing = new JsonObject { ["op"] = "worker", ["reason"] = "DEMO reason" };
        // The object itself, and the same object as JSON text (with space before it too): both reach the tool as the object.
        Assert.Equal((false, "Object worker"), await Call("echo_choice", routing));
        Assert.Equal((false, "Object worker"), await Call("echo_choice", routing.ToJsonString()));
        Assert.Equal((false, "Object worker"), await Call("echo_choice", "  " + routing.ToJsonString()));
        // Text that is no JSON object is still refused, named, and never echoed.
        foreach (var wrong in new[] { "worker", "[1,2]", "{not json", "\"" + routing.ToJsonString() })
        {
            var (refused, text) = await Call("echo_choice", wrong);
            Assert.True(refused);
            Assert.Contains("choice must be", text);
            Assert.DoesNotContain("DEMO reason", text);
        }
        // An argument listed as taking anything is left as it was sent.
        Assert.Equal((false, "String"), await Call("echo_any", routing.ToJsonString()));
        await server.DisposeAsync();
        await running;
    }

    [Fact] public void A_choice_T3_recorded_as_json_text_is_the_choice_submitted()
    {
        var choice = new JsonObject { ["op"] = "worker", ["assignments"] = new JsonArray("DEMO-1"), ["reason"] = "DEMO reason" };
        Assert.True(T3Runtime.SameChoice(choice.DeepClone(), choice));
        Assert.True(T3Runtime.SameChoice(JsonValue.Create(choice.ToJsonString()), choice));
        Assert.True(T3Runtime.SameChoice(JsonValue.Create(choice.ToJsonString(new JsonSerializerOptions { WriteIndented = true })), choice));
        var other = choice.DeepClone().AsObject();
        other["reason"] = "Another reason";
        Assert.False(T3Runtime.SameChoice(other, choice));
        Assert.False(T3Runtime.SameChoice(JsonValue.Create(other.ToJsonString()), choice));
        Assert.False(T3Runtime.SameChoice(JsonValue.Create("worker"), choice));
        Assert.False(T3Runtime.SameChoice(null, choice));
    }
}
