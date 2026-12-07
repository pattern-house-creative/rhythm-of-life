using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;

namespace Knowledge.Mcp;

// The harness's body limit at /mcp (docs/dev/engine.md, The door). Every call fits in 512 KiB (MaxBody, Kestrel's limit for
// every request, Engine.Limits) except one that carries a whole dashboard page: save_dashboard, and studio_dashboard,
// whose update carries Studio's candidate. Those may take PageBody: the largest page (DashboardDraft.MaxHtml characters)
// at six bytes a character, the most JSON can spend on one (an escape such as \u003C; a character outside the Basic
// Multilingual Plane is two characters of the page and twelve bytes, or four as UTF-8), plus the 512 KiB any call gets
// for everything else in it. /mcp is one endpoint, so the size is known before the tool is: the door lifts this request's
// limit to PageBody, reads the body counting, and refuses a body over 512 KiB that is not one tools/call of those tools
// with 413 too_large before any tool runs, as it was refused before. The MCP SDK then reads the same bytes, and the tool's
// own bounds (DashboardDraft.Problem) answer a page that is too long in words that name the limit. A door in front of it
// may change the body it read before the SDK reads it (`rewrite`; SharedAccount takes its speaker out), or answer the
// call itself (null).
public static class HarnessDoor
{
    public const int MaxBody = IngestEndpoint.MaxBody;
    public const int PageBody = DashboardDraft.MaxHtml * 6 + MaxBody;
    static readonly HashSet<string> PageTools = new(StringComparer.Ordinal) { "save_dashboard", "studio_dashboard" };

    public static async Task Forward(HttpContext context, RequestDelegate next, RequestLog? log, Func<byte[], Task<byte[]?>>? rewrite = null)
    {
        if (!HttpMethods.IsPost(context.Request.Method)) { await next(context); return; }
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = PageBody;
        if (context.Request.ContentLength > PageBody) { await TooLarge(context, log); return; }
        byte[] body;
        try { body = await Read(context.Request.Body, context.RequestAborted); }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge) { await TooLarge(context, log); return; }
        if (body.Length > PageBody || body.Length > MaxBody && !CarriesPage(body)) { await TooLarge(context, log); return; }
        if (rewrite is not null)
        {
            if (await rewrite(body) is not { } changed) return;
            body = changed;
        }
        var original = context.Request.Body;
        var originalLength = context.Request.ContentLength;
        using var buffered = new MemoryStream(body, writable: false);
        context.Request.Body = buffered;
        context.Request.ContentLength = body.Length;
        try { await next(context); }
        finally
        {
            context.Request.Body = original;
            context.Request.ContentLength = originalLength;
        }
    }

    // The body, read to its end or to one byte past PageBody, whichever comes first.
    static async Task<byte[]> Read(Stream body, CancellationToken ct)
    {
        using var read = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = await body.ReadAsync(buffer, ct)) > 0)
        {
            read.Write(buffer, 0, count);
            if (read.Length > PageBody) break;
        }
        return read.ToArray();
    }

    // One JSON-RPC tools/call of save_dashboard or studio_dashboard, each member named once (so the SDK reads the same
    // call); anything else over 512 KiB is refused.
    static bool CarriesPage(byte[] body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            return JsonRpc.Unique(root)
                && root.TryGetProperty("method", out var method) && method.ValueKind == JsonValueKind.String && method.GetString() == "tools/call"
                && root.TryGetProperty("params", out var parameters) && JsonRpc.Unique(parameters)
                && parameters.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && PageTools.Contains(name.GetString()!);
        }
        catch (JsonException) { return false; }
    }

    static Task TooLarge(HttpContext context, RequestLog? log)
    {
        log?.Refused(413, "too_large", "harness");
        return JsonRpc.Refuse(context, 413, null, "too_large", "Request body over the limit.");
    }
}
