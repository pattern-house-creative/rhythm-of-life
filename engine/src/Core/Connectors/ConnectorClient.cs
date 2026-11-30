using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Adapters;

namespace Knowledge.Connectors;

// Where and how the host reaches one provider for one connection: its address, the host token the install made, the
// protocol version chosen, and the connection (id and bound account) the call is made for.
public sealed record ConnectorTarget(string Endpoint, string HostToken, int Protocol, Guid Connection, string? Account)
{
    // The connection's own configuration, sent as connection.settings (an object, never a secret).
    public JsonObject? Settings { get; init; }
}

// Why a call failed, in the host's own words: never a provider's message, which is untrusted and could carry anything.
public sealed class ConnectorCallFailed(string kind, string message, string? code = null) : Exception(message)
{
    // unreachable (no answer, or a lost one), unauthorized (the credential opens no account), host (the provider refuses
    // this host: its token), incompatible (protocol), not_found, conflict, refused (another refusal), failed (the
    // provider's own failure), invalid (an answer outside the contract).
    public string Kind { get; } = kind;
    public string? Code { get; } = code;
    public const string Unreachable = "unreachable", Unauthorized = "unauthorized", Host = "host", Incompatible = "incompatible",
        NotFound = "not_found", Conflict = "conflict", Refused = "refused", Failed = "failed", Invalid = "invalid";
}

public sealed record HealthAnswer(string Account, string? AccountLabel);
public sealed record ConnectorResource(string Type, string ExternalId, string Title, string? Revision, DateTimeOffset? ModifiedAt,
    string? Overview, string? Url);
public sealed record ListPage(IReadOnlyList<ConnectorResource> Resources, string? Next, bool Complete, bool Unchanged, string? Checkpoint);
public sealed record ActionCall(string RequestId, string Action, string Target, JsonObject Input, string? ExpectedRevision);
// A provider's outcome for one request: applied (a receipt, what it replaced and what it made) or rejected (a code and a
// reason to show).
public sealed record ActionOutcome(string RequestId, string Status, JsonObject? Receipt, JsonNode? Before, JsonNode? After,
    string? Code, string? Reason, bool Replayed)
{
    public const string Applied = "applied", Rejected = "rejected";
}

// Protocol 1 over HTTP (contracts/connectors/README.md): JSON both ways, the host token in a header, a connection's
// credential only in the body of a call made for it, no redirects, bounded answers, 30 seconds a call.
public sealed class ConnectorClient(HttpMessageHandler? handler = null)
{
    public const int MaxRequest = 64 * 1024, MaxAnswer = 1024 * 1024, MaxText = 200_000;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    readonly HttpClient http = AdapterHttp.Client(handler, Timeout);

    public async Task<JsonElement> Descriptor(string endpoint, string hostToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint.TrimEnd('/') + "/.well-known/rhythm-connector");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", hostToken);
        return await Send(request, ct);
    }

    public async Task<HealthAnswer> Health(ConnectorTarget target, string credential, CancellationToken ct)
    {
        var answer = await Post(target, "/v1/health", credential, [], ct);
        if (Text(answer, "state") != "ok" || !answer.TryGetProperty("account", out var account) || account.ValueKind != JsonValueKind.Object
            || Text(account, "id") is not { } id || !ConnectorProtocol.Words(id, 500))
            throw Invalid("a health answer names the account its credential opens");
        var label = Text(account, "label") is { } l && ConnectorProtocol.Words(l, 200) ? l.Trim() : null;
        return new(id, label);
    }

    public async Task<ListPage> List(ConnectorTarget target, string credential, string? checkpoint, string? after, CancellationToken ct)
    {
        var body = new JsonObject { ["limit"] = 200 };
        if (checkpoint is not null && after is null) body["checkpoint"] = checkpoint;
        if (after is not null) body["after"] = after;
        var answer = await Post(target, "/v1/resources/list", credential, body, ct);
        var point = Text(answer, "checkpoint") is { } c ? c.Length <= 200 && !c.Any(char.IsControl) ? c : throw Invalid("a checkpoint is at most 200 characters") : null;
        if (answer.TryGetProperty("unchanged", out var unchanged) && unchanged.ValueKind == JsonValueKind.True)
            return new([], null, true, true, point);
        if (!answer.TryGetProperty("resources", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 500)
            throw Invalid("a listing has at most 500 resources a page");
        var resources = list.EnumerateArray().Select(Resource).ToArray();
        var next = Text(answer, "next") is { } n ? ConnectorProtocol.ExternalId().IsMatch(n) ? n : throw Invalid("next is a resource id") : null;
        var complete = answer.TryGetProperty("complete", out var whole) && whole.ValueKind == JsonValueKind.True;
        if (complete && next is not null) throw Invalid("a complete listing has no next page");
        return new(resources, next, complete, false, point);
    }

    public async Task<JsonObject> Read(ConnectorTarget target, string credential, string externalId, CancellationToken ct)
    {
        var answer = await Post(target, "/v1/resources/read", credential, new JsonObject { ["target"] = new JsonObject { ["externalId"] = externalId } }, ct);
        var text = Text(answer, "text") ?? throw Invalid("a read answers the resource's text");
        if (text.Length > MaxText) throw Invalid("a resource's text is at most 200,000 characters");
        var format = Text(answer, "format") is "markdown" ? "markdown" : "text";
        var title = Text(answer, "title") is { } t && ConnectorProtocol.Words(t, 200) ? t.Trim() : null;
        var revision = Text(answer, "revision") is { } r && r.Length <= 200 && !r.Any(char.IsControl) ? r : null;
        return new JsonObject { ["format"] = format, ["title"] = title, ["text"] = text, ["revision"] = revision };
    }

    public async Task<ActionOutcome> Invoke(ConnectorTarget target, string credential, ActionCall call, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["requestId"] = call.RequestId, ["action"] = call.Action, ["target"] = new JsonObject { ["externalId"] = call.Target },
            ["input"] = call.Input.DeepClone(), ["expectedRevision"] = call.ExpectedRevision,
        };
        return Outcome(await Post(target, "/v1/actions/invoke", credential, body, ct), call.RequestId);
    }

    // The outcome a provider holds for a request id, or null when it never received it.
    public async Task<ActionOutcome?> Get(ConnectorTarget target, string credential, string requestId, CancellationToken ct)
    {
        var answer = await Post(target, "/v1/actions/get", credential, new JsonObject { ["requestId"] = requestId }, ct);
        if (!answer.TryGetProperty("found", out var found) || found.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw Invalid("a read-back says whether the request was found");
        return found.ValueKind == JsonValueKind.True ? Outcome(answer, requestId) : null;
    }

    static ActionOutcome Outcome(JsonElement answer, string requestId)
    {
        if (Text(answer, "requestId") != requestId) throw Invalid("an outcome names its request id");
        var status = Text(answer, "status");
        if (status is not (ActionOutcome.Applied or ActionOutcome.Rejected)) throw Invalid("an outcome is applied or rejected");
        JsonNode? Small(string name)
        {
            if (!answer.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
            if (v.ValueKind != JsonValueKind.Object || Encoding.UTF8.GetByteCount(v.GetRawText()) > 4096) throw Invalid($"{name} is an object of at most 4 KiB");
            return JsonNode.Parse(v.GetRawText());
        }
        var receipt = Small("receipt") as JsonObject;
        if (status == ActionOutcome.Applied && (receipt is null || Small("after") is null)) throw Invalid("an applied outcome has a receipt and what it made");
        var code = Text(answer, "code") is { } c ? System.Text.RegularExpressions.Regex.IsMatch(c, "^[a-z][a-z0-9_]{0,63}$") ? c : "refused" : null;
        var reason = Text(answer, "reason") is { } r && ConnectorProtocol.Words(r, 300) ? r.Trim() : null;
        var replayed = answer.TryGetProperty("replayed", out var again) && again.ValueKind == JsonValueKind.True;
        return new(requestId, status, receipt, Small("before"), Small("after"), status == ActionOutcome.Rejected ? code ?? "refused" : null, reason, replayed);
    }

    static ConnectorResource Resource(JsonElement r)
    {
        if (r.ValueKind != JsonValueKind.Object) throw Invalid("a resource is an object");
        var type = Text(r, "type") is { } t && ConnectorProtocol.ResourceType().IsMatch(t) ? t : throw Invalid("a resource has a type");
        var id = Text(r, "externalId") is { } i && ConnectorProtocol.ExternalId().IsMatch(i) ? i : throw Invalid("a resource's externalId is 1-200 of A-Z a-z 0-9 . _ : -");
        var title = Text(r, "title") is { } ti && ConnectorProtocol.Words(ti, 200) ? ti.Trim() : throw Invalid("a resource's title is 1-200 characters");
        var revision = Text(r, "revision") is { } rv ? rv.Length <= 200 && !rv.Any(char.IsControl) ? rv : throw Invalid("a revision is at most 200 characters") : null;
        DateTimeOffset? modified = Text(r, "modifiedAt") is { } m ? DateTimeOffset.TryParse(m, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var at) ? at : throw Invalid("modifiedAt is a time") : null;
        var overview = Text(r, "overview") is { } o ? new string([.. o.Take(500).Select(ch => char.IsControl(ch) ? ' ' : ch)]).Trim() : null;
        var url = Text(r, "url") is { } u ? Uri.TryCreate(u, UriKind.Absolute, out var link) && link.Scheme == Uri.UriSchemeHttps && u.Length <= 1000 ? u : null : null;
        return new(type, id, title, revision, modified, string.IsNullOrEmpty(overview) ? null : overview, url);
    }

    async Task<JsonElement> Post(ConnectorTarget target, string path, string credential, JsonObject body, CancellationToken ct)
    {
        body["connection"] = new JsonObject { ["id"] = target.Connection.ToString("D"), ["account"] = target.Account,
            ["settings"] = target.Settings?.DeepClone() ?? new JsonObject() };
        body["credential"] = credential;
        var bytes = Encoding.UTF8.GetBytes(body.ToJsonString());
        if (bytes.Length > MaxRequest) throw new ConnectorCallFailed(ConnectorCallFailed.Refused, "The request is larger than the protocol allows.");
        using var request = new HttpRequestMessage(HttpMethod.Post, target.Endpoint.TrimEnd('/') + path) { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", target.HostToken);
        request.Headers.Add("Rhythm-Connector-Protocol", target.Protocol.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return await Send(request, ct);
    }

    async Task<JsonElement> Send(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (Exception e) when (e is HttpRequestException or IOException || e is TaskCanceledException && !ct.IsCancellationRequested)
        { throw new ConnectorCallFailed(ConnectorCallFailed.Unreachable, "The provider did not answer."); }
        using (response)
        {
            byte[] bytes;
            try { bytes = await AdapterHttp.Read(response, MaxAnswer, ct); }
            catch (ResponseTooLargeException) { throw Invalid("an answer is at most 1 MiB"); }
            catch (Exception e) when (e is HttpRequestException or IOException || e is TaskCanceledException && !ct.IsCancellationRequested)
            { throw new ConnectorCallFailed(ConnectorCallFailed.Unreachable, "The provider's answer was cut off."); }
            JsonElement json;
            try { json = JsonDocument.Parse(bytes).RootElement.Clone(); }
            catch (JsonException) { throw Invalid("an answer is JSON"); }
            if (response.IsSuccessStatusCode)
                return json.ValueKind == JsonValueKind.Object ? json : throw Invalid("an answer is an object");
            var code = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
                ? Text(error, "code") : null;
            throw (response.StatusCode, code) switch
            {
                (HttpStatusCode.Unauthorized, "unauthorized") => new ConnectorCallFailed(ConnectorCallFailed.Unauthorized, "The provider refused the credential.", code),
                (HttpStatusCode.Unauthorized, _) or (HttpStatusCode.ServiceUnavailable, "not_configured") =>
                    new ConnectorCallFailed(ConnectorCallFailed.Host, "The provider refused this Rhythm: its host token does not match.", code),
                (HttpStatusCode.BadRequest, "protocol_unsupported") => new ConnectorCallFailed(ConnectorCallFailed.Incompatible, "The provider does not speak the chosen protocol version.", code),
                (HttpStatusCode.NotFound, _) => new ConnectorCallFailed(ConnectorCallFailed.NotFound, "The provider has no such resource.", code),
                (HttpStatusCode.Conflict, _) => new ConnectorCallFailed(ConnectorCallFailed.Conflict, "The provider holds that request id for a different action.", code),
                (_, _) when (int)response.StatusCode >= 500 => new ConnectorCallFailed(ConnectorCallFailed.Failed, "The provider failed to answer.", code),
                _ => new ConnectorCallFailed(ConnectorCallFailed.Refused, "The provider refused the request.", code),
            };
        }
    }

    static ConnectorCallFailed Invalid(string what) => new(ConnectorCallFailed.Invalid, $"The provider's answer is outside the protocol: {what}.");
    static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
