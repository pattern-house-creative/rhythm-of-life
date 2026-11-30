using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Knowledge.Mcp;

// POST /work-hook (contracts/README.md section 7; harness/hooks/work-hooks.md): the work hook on a person's computer asks,
// with a work-hook token, for what a session started in one of their folders needs: the project's open lane on the
// session's branch, the session's own live claims (by the tag its label carries) and how many receipts it reported. The
// door (Perimeter) has checked the Origin, the Host, the token and its role; it opens this route only with memory.work on
// beside memory.tools, and off the path is no route at all. Everything it reads is work_hook_view's (migration 108): ids,
// first lines and states, never a ticket's text, a receipt's words or a claim's id. Plain JSON, not JSON-RPC, as capture;
// a refusal has the door's body. Read-only, so no write limit; the log names the role, the route and the status, never
// the body.
public static class WorkHookEndpoint
{
    public const string Route = "/work-hook";
    public const int MaxBody = 4096;
    const string Client = "work-hook";

    public static async Task Handle(HttpContext context, Caller caller, Database db)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;
        var log = RequestLog.Of(context);
        try
        {
            if (await JsonRpc.ReadBody(context, MaxBody, ct, "A work hook's question is one JSON object: {project, session, branch}.") is not { } body)
            { log?.Failed(caller.Role, Client, context.Response.StatusCode, JsonRpc.Code(context.Response.StatusCode)); return; }
            if (Read(body) is not { } ask)
            {
                log?.Failed(caller.Role, Client, 400, "invalid_arguments");
                await JsonRpc.Refuse(context, 400, null, "invalid_arguments",
                    "A work hook's question is exactly {project: a project's slug, session: 8 hex characters, branch: a branch or null}.");
                return;
            }
            await using var cmd = db.Source.CreateCommand("SELECT work_hook_view(@p,@project,@branch,@tag)::text");
            cmd.Parameters.Add(new("p", NpgsqlDbType.Uuid) { Value = caller.Id });
            cmd.Parameters.Add(new("project", NpgsqlDbType.Text) { Value = ask.Project });
            cmd.Parameters.Add(new("branch", NpgsqlDbType.Text) { Value = (object?)ask.Branch ?? DBNull.Value });
            cmd.Parameters.Add(new("tag", NpgsqlDbType.Text) { Value = ask.Session });
            string view;
            try { view = (string)(await cmd.ExecuteScalarAsync(ct))!; }
            catch (PostgresException e) when (e.SqlState is "22023" or "42501")
            {
                var (status, code) = e.SqlState == "42501" ? (403, "forbidden") : (400, "invalid_arguments");
                log?.Failed(caller.Role, Client, status, code);
                await JsonRpc.Refuse(context, status, null, code, e.MessageText);
                return;
            }
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(view, ct);
        }
        catch (Exception e) when (e is NpgsqlException or TimeoutException || e is OperationCanceledException && !context.RequestAborted.IsCancellationRequested)
        {
            log?.Failed(caller.Role, Client, 503, "unavailable", e);
            await JsonRpc.Refuse(context, 503, null, "unavailable", "The database is not answering; retry later.");
        }
    }

    public sealed record Ask(string Project, string Session, string? Branch);

    // The body as work_hook_view takes it: exactly project and session, each a string, and branch, a string or null, if
    // given; or null when it is not that. The database checks each value's shape again.
    public static Ask? Read(JsonElement body)
    {
        if (!JsonRpc.Unique(body) || body.EnumerateObject().Any(m => m.Name is not ("project" or "session" or "branch"))) return null;
        if (!body.TryGetProperty("project", out var project) || project.ValueKind != JsonValueKind.String) return null;
        if (!body.TryGetProperty("session", out var session) || session.ValueKind != JsonValueKind.String) return null;
        var given = body.TryGetProperty("branch", out var b) ? b : default;
        if (given.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String)) return null;
        // Half a surrogate pair cannot be read, and a NUL no text of the database's can hold: the database's own error for
        // either would answer 503, which reads as an outage to retry.
        try
        {
            var ask = new Ask(project.GetString()!, session.GetString()!, given.ValueKind == JsonValueKind.String ? given.GetString() : null);
            return ask.Project.Contains('\0') || ask.Session.Contains('\0') || ask.Branch?.Contains('\0') == true ? null : ask;
        }
        catch (InvalidOperationException) { return null; }
    }
}
