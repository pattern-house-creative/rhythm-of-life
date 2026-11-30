using System.Text.Json;
using System.Text.Json.Nodes;

namespace Knowledge.Mcp;

// A separate, closed MCP surface for project-bound readers. No general harness tool or adapter is registered here.
public static class CollectionReaderEndpoint
{
    const string Search = "search_records", Read = "read_record", UriPrefix = "rhythm://records/";
    const int SearchLimit = 20;
    static readonly object[] Tools =
    [
        Tool(Search, "Find current shared records in the approved collection by a literal phrase. Returns up to 20 record IDs and previews.", "query"),
        Tool(Read, "Read a current shared record from the approved collection by its ID.", "id")
    ];

    static object Tool(string name, string description, string field) => new
    {
        name, description, annotations = new { readOnlyHint = true, destructiveHint = false, openWorldHint = false },
        inputSchema = new { type = "object", properties = new Dictionary<string, object> { [field] = new { type = "string" } },
            required = new[] { field }, additionalProperties = false }
    };

    // Membership is checked in the query that returns the text, including for a directly named ID or URI.
    // Restrict both subjects even when the install's ordinary harnesses have household-wide visibility.
    static readonly string Records = $"""
        FROM memories m
        JOIN resources r ON r.id=m.id AND r.provider='memory' AND r.relationship_snapshot IS NULL AND r.external_id=m.id::text
        WHERE {Database.VisibleToCollectionReader()}
          AND m.hold IS NULL AND m.status<>'deprecated'
          AND (m.valid_from IS NULL OR m.valid_from<=now()) AND (m.valid_until IS NULL OR m.valid_until>now())
          AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id)
        """;

    public static async Task Handle(HttpContext context, Caller caller)
    {
        var ct = context.RequestAborted;
        if (!MemorySettings.ToolsOn(context.RequestServices.GetRequiredService<RhythmConfig>()))
        {
            await JsonRpc.Refuse(context, 403, null, "forbidden", "Memory tools are disabled."); return;
        }
        if (await JsonRpc.ReadBody(context, 64 * 1024, ct) is not { } request) return;
        if (!JsonRpc.Envelope(request, out var method, out var name, out var args, resources: true))
        {
            await JsonRpc.Refuse(context, 400, request, "invalid_request", "This method is unavailable to a collection reader.");
            return;
        }
        if (method == "notifications/initialized") { context.Response.StatusCode = 202; return; }
        object result;
        switch (method)
        {
            case "initialize":
                result = new { protocolVersion = JsonRpc.ProtocolVersion, capabilities = new { tools = new { }, resources = new { } },
                    serverInfo = new { name = "rhythm-collection-reader", version = typeof(JsonRpc).Assembly.GetName().Version?.ToString(3) } };
                break;
            case "ping": result = new { }; break;
            case "tools/list": result = new { tools = Tools }; break;
            case "resources/list": result = new { resources = Array.Empty<object>() }; break;
            case "resources/templates/list":
                result = new { resourceTemplates = new[] { new { uriTemplate = UriPrefix + "{id}", name = "Approved record", mimeType = "text/plain" } } };
                break;
            case "resources/read":
            case "tools/call":
                if (method == "tools/call" && name is not (Search or Read))
                {
                    await JsonRpc.Refuse(context, 403, request, "forbidden", "This tool is unavailable to a collection reader.");
                    return;
                }
                var db = context.RequestServices.GetRequiredService<Database>();
                try { result = await ReadResult(db, caller.Id, method, name, args, ct); }
                catch (ArgumentException)
                {
                    await JsonRpc.Refuse(context, 400, request, "invalid_arguments", JsonRpc.Message(400)); return;
                }
                catch (KeyNotFoundException)
                {
                    await JsonRpc.Refuse(context, 404, request, "not_found", "Unknown record."); return;
                }
                catch (Exception e) when (e is Npgsql.NpgsqlException or TimeoutException)
                {
                    await JsonRpc.Refuse(context, 503, request, "unavailable", JsonRpc.Message(503)); return;
                }
                break;
            default: await JsonRpc.Refuse(context, 403, request, "forbidden", JsonRpc.Message(403)); return;
        }
        await JsonRpc.Write(context, request, result, ct);
    }

    static async Task<object> ReadResult(Database db, Guid principal, string method, string? tool, JsonElement args, CancellationToken ct)
    {
        var resource = method == "resources/read";
        var field = resource ? "uri" : tool == Search ? "query" : "id";
        if (args.EnumerateObject().Count() != 1 || !args.TryGetProperty(field, out var argument) || argument.ValueKind != JsonValueKind.String)
            throw new ArgumentException();
        var value = argument.GetString()!;
        if (tool == Search)
        {
            if (value.Length > MemoryStore.QueryMax || value.Contains('\0')) throw new ArgumentException();
            var rows = await db.Read(principal, $"""
                SELECT m.id,left(m.content,200) AS preview {Records}
                  AND strpos(lower(m.content),lower(@query))>0 ORDER BY m.updated_at DESC,m.id LIMIT {SearchLimit}
                """, ct, ("query", value));
            return JsonRpc.Result(new { records = JsonNode.Parse(rows) }, rows);
        }
        if (resource && !value.StartsWith(UriPrefix, StringComparison.Ordinal)) throw new KeyNotFoundException();
        if (!Guid.TryParseExact(resource ? value[UriPrefix.Length..] : value, "D", out var id)) throw new KeyNotFoundException();
        var found = await db.Read(principal, $"SELECT m.id,m.content {Records} AND m.id=@id", ct, ("id", id));
        var row = JsonNode.Parse(found)!.AsArray().SingleOrDefault() ?? throw new KeyNotFoundException();
        var text = (string)row["content"]!;
        return resource ? new { contents = new[] { new { uri = UriPrefix + id, mimeType = "text/plain", text } } } : JsonRpc.Result(row, text);
    }
}
