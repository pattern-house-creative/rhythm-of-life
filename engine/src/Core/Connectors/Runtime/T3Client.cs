using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Adapters;

namespace Knowledge.Connectors;

// Why a call to an agent runtime failed, in Rhythm's own words (never the runtime's text, which is untrusted):
// unreachable (no answer, or a lost one), unauthorized (the sign-in expired or was revoked), denied (the sign-in may only
// read, or the runtime refused this caller), refused (the runtime said no to this request: its code is kept), invalid (an
// answer outside what Rhythm reads), transport (an address that is not https and not this machine).
public sealed class RuntimeCallFailed(string kind, string message, string? code = null, string? said = null) : Exception(message)
{
    public string Kind { get; } = kind;
    public string? Code { get; } = code;
    // A tool's refusal in T3's own words (its message, bounded, one line), read only to tell refusals apart that share a
    // code (a question already answered, or no longer pending); never kept.
    public string? Said { get; } = said;
    public const string Unreachable = "unreachable", Unauthorized = "unauthorized", Denied = "denied", Refused = "refused",
        Invalid = "invalid", Transport = "transport";
}

// One MCP session with a T3 environment: the address, the bearer token the sign-in gave, and what initialize answered.
public sealed record T3Session(Uri Endpoint, string Token, string? SessionId, string ProtocolVersion, string? ServerName, string? ServerVersion);

// The MCP client for T3 Code's orchestrator server (docs/dev/agent-sessions.md): JSON-RPC 2.0 over MCP's streamable
// HTTP transport to `<environment>/mcp`, a bearer token from T3's own OAuth sign-in, an answer as JSON or as one
// server-sent event. Only https, or plain http to this machine (loopback), never another transport: a failure is
// reported, never retried another way.
public sealed class T3Client(HttpMessageHandler? handler = null)
{
    public const string McpProtocol = "2025-06-18";
    public const int MaxAnswer = 2 * 1024 * 1024;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    readonly HttpClient http = AdapterHttp.Client(handler, Timeout);
    int next;

    // The environment's MCP address from the address a person gave: https, or http on localhost, with /mcp added when it
    // is missing. Anything else is refused before any call.
    public static Uri Endpoint(string address)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0
            || !(uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            throw new RuntimeCallFailed(RuntimeCallFailed.Transport,
                "The T3 address is https, or http on this machine only, such as https://t3.example.invalid.");
        var path = uri.AbsolutePath.TrimEnd('/');
        if (!path.EndsWith("/mcp", StringComparison.Ordinal)) path += "/mcp";
        return new UriBuilder(uri) { Path = path, Query = "" }.Uri;
    }

    public async Task<T3Session> Open(Uri endpoint, string token, CancellationToken ct)
    {
        var (result, session) = await Rpc(new T3Session(endpoint, token, null, McpProtocol, null, null), "initialize", new JsonObject
        {
            ["protocolVersion"] = McpProtocol,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "rhythm-of-life", ["version"] = ModelStatus.Version },
        }, ct);
        var protocol = Text(result, "protocolVersion") ?? McpProtocol;
        var info = result.TryGetProperty("serverInfo", out var s) && s.ValueKind == JsonValueKind.Object ? s : default;
        var opened = new T3Session(endpoint, token, session, protocol,
            info.ValueKind == JsonValueKind.Object ? Bounded(Text(info, "name"), 80) : null,
            info.ValueKind == JsonValueKind.Object ? Bounded(Text(info, "version"), 40) : null);
        await Notify(opened, "notifications/initialized", ct);
        return opened;
    }

    // Every tool the server lists, by name, across its pages.
    public async Task<IReadOnlySet<string>> Tools(T3Session session, CancellationToken ct)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        for (var page = 0; page < 20; page++)
        {
            var (result, _) = await Rpc(session, "tools/list", cursor is null ? new JsonObject() : new JsonObject { ["cursor"] = cursor }, ct);
            if (!result.TryGetProperty("tools", out var tools) || tools.ValueKind != JsonValueKind.Array) throw Invalid("tools/list lists tools");
            foreach (var tool in tools.EnumerateArray())
                if (Text(tool, "name") is { Length: > 0 and <= 100 } name) names.Add(name);
            cursor = Text(result, "nextCursor");
            if (cursor is null) break;
        }
        return names;
    }

    // T3's code for a mode above the caller's: a launch that asks for one, or a message, interrupt, model or answer to a
    // session that runs in one.
    public const string ModeRefused = "runtime_mode_escalation_denied";
    // T3's refusal of a write from a sign-in approved Read only, in Rhythm's words.
    public const string ReadOnlyDenied = "T3 says this sign-in may not do that: it is read only. Sign in again and choose Full access.";

    // A mode refusal in Rhythm's words, naming the level it needs by T3's own name for it: for a launch, the mode it asked
    // for ("Child runtime mode <mode> is broader than parent mode <level>."); for a session, the mode it runs in ("Thread
    // "<id>" runs in <mode>/<interaction>, above this caller's ..."). Only a mode T3 names is named; T3's words are not kept.
    public static string ModeWords(string tool, JsonObject arguments, string? said)
    {
        if (tool == "t3_thread_launch")
        {
            var asked = (string?)arguments["runtimeMode"] is { } mode ? mode
                : said is not null && System.Text.RegularExpressions.Regex.Match(said, "^Child runtime mode ([a-z-]{1,40}) is broader") is { Success: true } m ? m.Groups[1].Value : null;
            return T3Runtime.ModeLabel(asked) is { } level
                ? $"T3 refused the launch: it asks for {level}, above Rhythm's T3 sign-in. It needs {A(level)} {level} sign-in: sign in again in Settings → Connections and choose {level}."
                : "T3 refused the launch: it asks for a mode above Rhythm's T3 sign-in. Sign in again in Settings → Connections and choose a higher level.";
        }
        var runs = said is not null && System.Text.RegularExpressions.Regex.Match(said, @"runs in ([a-z-]{1,40})/") is { Success: true } r ? r.Groups[1].Value : null;
        return T3Runtime.ModeLabel(runs) is { } needed
            ? $"T3 refused it: this session runs at {needed}, above Rhythm's T3 sign-in. It needs {A(needed)} {needed} sign-in: sign in again in Settings → Connections and choose {needed}."
            : "T3 refused it: this session runs in a mode above Rhythm's T3 sign-in. Sign in again in Settings → Connections and choose a higher level.";
        static string A(string label) => label[0] is 'A' or 'E' or 'I' or 'O' or 'U' ? "an" : "a";
    }

    // One tool call. The answer is the tool's structured content, or its first text block read as JSON. A tool's own
    // refusal (isError) is RuntimeCallFailed Refused with T3's code when it gives one (thread_not_found, capability_denied).
    public async Task<JsonElement> Call(T3Session session, string tool, JsonObject arguments, CancellationToken ct)
    {
        var (result, _) = await Rpc(session, "tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments }, ct);
        var error = result.TryGetProperty("isError", out var e) && e.ValueKind == JsonValueKind.True;
        JsonElement? body = result.TryGetProperty("structuredContent", out var structured) && structured.ValueKind == JsonValueKind.Object ? structured : null;
        if (body is null && result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            foreach (var block in content.EnumerateArray())
                if (Text(block, "type") == "text" && Text(block, "text") is { } text)
                {
                    try { body = JsonDocument.Parse(text).RootElement.Clone(); }
                    catch (JsonException) { if (!error) throw Invalid($"{tool} answers JSON"); }
                    break;
                }
        if (error)
        {
            var code = body is { ValueKind: JsonValueKind.Object } b ? Text(b, "code") ?? (b.TryGetProperty("error", out var inner) ? Text(inner, "code") : null) : null;
            code = code is not null && System.Text.RegularExpressions.Regex.IsMatch(code, "^[a-z][a-z0-9_]{0,63}$") ? code : "refused";
            var said = body is { ValueKind: JsonValueKind.Object } m ? Text(m, "message") ?? (m.TryGetProperty("error", out var em) && em.ValueKind == JsonValueKind.Object ? Text(em, "message") : null) : null;
            said = Bounded(said, 300);
            throw code switch
            {
                // T3's refusal of a read-only client's write (refuseReadOnlyClient) names the level; its other refusals with
                // this code (a credential that can't control threads) say less, and so does Rhythm.
                "capability_denied" or "permission_denied" or "forbidden" => new RuntimeCallFailed(RuntimeCallFailed.Denied,
                    said?.Contains("approved for read-only access", StringComparison.Ordinal) == true
                        ? ReadOnlyDenied : "T3 says this sign-in may not do that (read only, or a sign-in that can't control sessions).", code, said),
                // A mode above the sign-in's level (T3 v0.1.13 resolveRuntimeMode, assertTargetWithinLimits), in Rhythm's words
                // naming the level it needs; the refusal of an option that sets the agent's own mode keeps its own handling
                // (T3Runtime.OptionWords).
                ModeRefused when said?.StartsWith("Option ", StringComparison.Ordinal) != true => new RuntimeCallFailed(RuntimeCallFailed.Refused,
                    ModeWords(tool, arguments, said), code, said),
                "project_not_found" => new RuntimeCallFailed(RuntimeCallFailed.Refused, "T3 could not find this project. Check its mapping in Connections.", code, said),
                "invalid_request" when tool == "t3_thread_launch" => new RuntimeCallFailed(RuntimeCallFailed.Refused,
                    arguments["modelSelection"] is null ? "T3 rejected the launch settings. Check the project's default model in T3."
                    : "T3 rejected the selected model or launch settings. Check the project's settings in T3.", code, said),
                _ => new RuntimeCallFailed(RuntimeCallFailed.Refused, $"T3 refused it ({code}).", code, said),
            };
        }
        return body is { ValueKind: JsonValueKind.Object } answer ? answer : throw Invalid($"{tool} answers an object");
    }

    async Task Notify(T3Session session, string method, CancellationToken ct)
    {
        using var request = Request(session, new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method });
        using var response = await Send(request, ct);
        if ((int)response.StatusCode is >= 400) Throw(response.StatusCode);
    }

    async Task<(JsonElement Result, string? Session)> Rpc(T3Session session, string method, JsonObject parameters, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref next);
        using var request = Request(session, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
        using var response = await Send(request, ct);
        if (!response.IsSuccessStatusCode) Throw(response.StatusCode);
        byte[] bytes;
        try { bytes = await AdapterHttp.Read(response, MaxAnswer, ct); }
        catch (ResponseTooLargeException) { throw Invalid("an answer is at most 2 MiB"); }
        catch (Exception x) when (x is HttpRequestException or IOException || x is TaskCanceledException && !ct.IsCancellationRequested)
        { throw new RuntimeCallFailed(RuntimeCallFailed.Unreachable, "T3's answer was cut off."); }
        var message = response.Content.Headers.ContentType?.MediaType == "text/event-stream" ? FromEvents(bytes, id) : Parse(bytes);
        if (message.TryGetProperty("error", out var rpcError) && rpcError.ValueKind == JsonValueKind.Object)
            throw new RuntimeCallFailed(RuntimeCallFailed.Refused, "T3 refused the call.", "rpc_error");
        if (!message.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object) throw Invalid("an answer has a result");
        var sessionId = response.Headers.TryGetValues("Mcp-Session-Id", out var values) ? values.FirstOrDefault() : null;
        return (result.Clone(), sessionId is { Length: > 0 and <= 200 } ? sessionId : session.SessionId);
    }

    HttpRequestMessage Request(T3Session session, JsonObject body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, session.Endpoint) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Add("MCP-Protocol-Version", session.ProtocolVersion);
        if (session.SessionId is { } id) request.Headers.Add("Mcp-Session-Id", id);
        return request;
    }

    async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
    {
        try { return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (Exception e) when (e is HttpRequestException or IOException || e is TaskCanceledException && !ct.IsCancellationRequested)
        { throw new RuntimeCallFailed(RuntimeCallFailed.Unreachable, "T3 did not answer."); }
    }

    static void Throw(HttpStatusCode status) => throw status switch
    {
        HttpStatusCode.Unauthorized => new RuntimeCallFailed(RuntimeCallFailed.Unauthorized,
            "T3 no longer accepts Rhythm's sign-in (it expired or was revoked). Sign in again in Connections."),
        HttpStatusCode.Forbidden => new RuntimeCallFailed(RuntimeCallFailed.Denied, "T3 refused this sign-in for that call."),
        HttpStatusCode.NotFound => new RuntimeCallFailed(RuntimeCallFailed.Refused, "T3 has no MCP server at that address.", "not_found"),
        _ when (int)status >= 500 => new RuntimeCallFailed(RuntimeCallFailed.Unreachable, "T3 failed to answer."),
        _ => new RuntimeCallFailed(RuntimeCallFailed.Refused, "T3 refused the call.", "http_" + (int)status),
    };

    // The JSON-RPC answer carried by a server-sent event stream: the `data` of the event whose message answers `id`.
    static JsonElement FromEvents(byte[] bytes, int id)
    {
        var data = new StringBuilder();
        foreach (var raw in Encoding.UTF8.GetString(bytes).Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("data:", StringComparison.Ordinal)) { data.Append(line.AsSpan(5).TrimStart()); continue; }
            if (line.Length == 0 && data.Length > 0)
            {
                var message = Parse(Encoding.UTF8.GetBytes(data.ToString()));
                data.Clear();
                if (message.TryGetProperty("id", out var answered) && answered.ValueKind == JsonValueKind.Number && answered.GetInt32() == id) return message;
            }
        }
        if (data.Length > 0)
        {
            var last = Parse(Encoding.UTF8.GetBytes(data.ToString()));
            if (last.TryGetProperty("id", out var answered) && answered.ValueKind == JsonValueKind.Number && answered.GetInt32() == id) return last;
        }
        throw Invalid("the event stream answers the call");
    }

    static JsonElement Parse(byte[] bytes)
    {
        try { var root = JsonDocument.Parse(bytes).RootElement; return root.ValueKind == JsonValueKind.Object ? root.Clone() : throw Invalid("an answer is an object"); }
        catch (JsonException) { throw Invalid("an answer is JSON"); }
    }

    internal static RuntimeCallFailed Invalid(string what) => new(RuntimeCallFailed.Invalid, $"T3's answer is not what Rhythm reads: {what}.");
    internal static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    internal static string? Bounded(string? text, int max) =>
        text is null ? null : new string([.. text.Where(c => !char.IsControl(c)).Take(max)]).Trim() is { Length: > 0 } t ? t : null;
}
