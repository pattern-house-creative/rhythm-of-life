using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Adapters;
using Knowledge.Relationships;
using Npgsql;

namespace Knowledge.Mcp;

// POST /share (docs/dev/sharing.md; docs/security.md, The guest door): the share container asks, with its one share-door
// token, for what a guest may read, carrying the guest's Cloudflare Access token in Cf-Access-Jwt-Assertion. The door
// (Perimeter) has checked the Origin, the Host, the token and its role; it opens this route only with sharing.enabled on,
// and off the path is no route at all. Here, on every call: the guest's Access token, checked by the engine itself
// (AccessTokens), gives the email; then the share must name that email now and be live (migration 122's share_door_open);
// then the engine reads only the share's approved version. An adult's share uses that adult's reader when personal scopes
// are enabled. Other shares use the household app login. A guest never names a dashboard, star or feed:
// list (this email's live shares), view (the approved version's page, title, version, controls and the kinds and places
// of its layout's parts) and feeds (what that version's feeds hold now, folded with other guests' reads of the same
// version within five seconds) take at most a share's id. An unknown share and one that does not name the email answer
// the same (404 not_shared); a share that named it and ended, 410 ended; no accepted sign-in, 401 not_signed_in; a guest
// past 240 reads of one share or 600 of all theirs in ten minutes, or a share past 1200, 429 too_many_reads with
// Retry-After (ShareReads), a read counted only once the email is proved on a live share and never one folded. Plain JSON, not
// JSON-RPC; a refusal has the door's body. The log names the role, the route and the status, never the body, the token or
// the email. Every answer is no-store (the door sets it).
//
// write (guest changes, migration 125; docs/dev/sharing.md, Guest changes): {op: write, share, request, name, change}, one of
// the declared writes of the version guests read, which the share's guests may make only while a person has turned its
// changes on in Settings > Sharing and the dashboard's Allow edits covers them, and only a log (not agent work's), sheet or
// doc write. The engine decides all of it, at every write (migration 125's door functions), and makes it through the
// dashboard's own declared-write path with the same reader that serves the share's feeds, recorded as the guest's own login, which the share's
// history names. request is the guest page's id for this one change: asked again, the engine answers what it answered
// first and changes nothing. A guest's writes have their own pace, always on (ShareReads: 60 a guest, 300 a share, in ten
// minutes; 429 too_many_writes), counted once proved, and engine.writeLimit counts the guest's login too when it is on.
// A Sheet or Doc change, once begun, is the engine's own: the guest's request ending stops none of it (ChangeDeadline for
// Google, then RecordDeadline for its record; the share container waits longer than both). The answer is {ok: true,
// write: {name, kind, summary, writtenAt}, replayed?} or {ok: false, code, reason}, the reason one of a few fixed sentences
// (GuestRefused) or the share's own words, never a file's name; code unknown: Google may have made it, and it is listed for
// the owner. Not shared, ended, not signed in and too many answer as a read does.
public static partial class ShareEndpoint
{
    public const string Route = "/share";
    public const string AccessHeader = "Cf-Access-Jwt-Assertion";
    // A read's question is a few dozen bytes; a write carries its change (a Doc's section, a Sheet's cells).
    public const int MaxBody = 64 * 1024;
    const string Client = "share";
    // The engine's own time for a guest's Sheet or Doc change once begun, whatever happens to the request: Google's call
    // (and the start before it), then its record or the note that its outcome is unknown.
    public static readonly TimeSpan ChangeDeadline = TimeSpan.FromSeconds(30), RecordDeadline = TimeSpan.FromSeconds(10);

    public sealed record Ask(string Op, Guid? Share, Guid? Request = null, string? Name = null, JsonElement? Change = null);

    public static async Task Handle(HttpContext context, Caller caller, ShareStore shares, AccessTokens access, DashboardStore dashboards,
        DashboardFeeds feeds, ShareReads reads, DashboardWriter? writer = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var log = RequestLog.Of(context);
        Task Refuse(int status, string code, string message)
        {
            log?.Failed(caller.Role, Client, status, code);
            return JsonRpc.Refuse(context, status, null, code, message);
        }
        Task TooMany(int seconds)
        {
            context.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Refuse(429, "too_many_reads", "Too many reads for now. Try again in a few minutes.");
        }
        try
        {
            if (await JsonRpc.ReadBody(context, MaxBody, ct, "A share door's question is one JSON object: {op, share}.") is not { } body)
            { log?.Failed(caller.Role, Client, context.Response.StatusCode, JsonRpc.Code(context.Response.StatusCode)); return; }
            if (Read(body) is not { } ask || ask.Op == "write" && writer is null)
            { await Refuse(400, "invalid_arguments", "A share door's question is exactly {op: list}, {op: view or feeds, share: a share's id} or {op: write, share, request, name, change}."); return; }
            var headers = context.Request.Headers[AccessHeader];
            var email = headers.Count == 1 ? await access.Email(headers[0], ct) : null;
            if (email is null) { await Refuse(401, "not_signed_in", "Sign in again to open this share."); return; }
            if (ask.Op == "write") { await GuestWrite(context, caller, ask, email, shares, dashboards, writer!, reads, Refuse, log, ct); return; }
            // The guest's pace is checked first and counted only once the email is proved on a live share (ShareReads).
            if (reads.Wait(email, ask.Share) is { } wait) { await TooMany(wait); return; }
            if (ask.Op == "list")
            {
                var listed = await shares.DoorList(caller.Id, email, ct);
                if (listed.Count > 0) reads.Count(email, null);
                await Write(context, new JsonObject { ["email"] = email, ["shares"] = listed }, ct);
                return;
            }
            var opened = await shares.DoorOpen(caller.Id, ask.Share!.Value, email, ask.Op, ct);
            switch ((string?)opened?["state"])
            {
                case null: await Refuse(404, "not_shared", "Nothing is shared with this email at this link."); return;
                case "ended": await Refuse(410, "ended", $"This share has ended. Ask {(string?)opened!["from"]} if you need it again."); return;
                case "live": break;
                default: await Refuse(503, "unavailable", "This share can't be read right now; try again later."); return;
            }
            var dashboard = Guid.Parse((string)opened!["dashboard"]!);
            var version = (int)opened["version"]!;
            var reader = Guid.Parse((string)opened["reader"]!);
            if (ask.Op == "view")
            {
                reads.Count(email, ask.Share);
                if (await dashboards.Get(reader, dashboard, version, true, ct) is not { } found)
                { await Refuse(503, "unavailable", "This share can't be read right now; try again later."); return; }
                using var read = JsonDocument.Parse(found);
                var root = read.RootElement;
                await Write(context, new JsonObject
                {
                    ["share"] = new JsonObject
                    {
                        ["id"] = ask.Share.Value.ToString("D"), ["title"] = (string?)opened["title"], ["from"] = (string?)opened["from"],
                        ["endsAt"] = opened["endsAt"]?.DeepClone(), ["firstVisit"] = (bool)opened["firstVisit"]!,
                        // Whether the page may offer its changes now; every write is checked again.
                        ["changes"] = await shares.DoorChanges(caller.Id, ask.Share.Value, email, ct),
                    },
                    ["page"] = new JsonObject
                    {
                        ["version"] = version, ["title"] = root.GetProperty("title").GetString(), ["html"] = root.GetProperty("html").GetString(),
                        ["controls"] = opened["controls"]?.DeepClone() ?? new JsonArray(),
                        ["layout"] = Layout(root),
                    },
                }, ct);
                return;
            }
            // What the approved version's feeds hold now, read once for every guest of the share asking within five seconds.
            // A read answered from another guest's within those five seconds is not counted.
            var (answer, fresh) = await reads.Feeds(ask.Share.Value, version, async read =>
                await dashboards.Feeds(reader, dashboard, version, read) is { } saved
                    ? GuestFeeds.Strip(await feeds.Read(reader, saved.Feeds, false, read, dashboard))
                    : throw new ShareUnreadable(), ct);
            if (fresh) reads.Count(email, ask.Share);
            answer["version"] = version;
            await Write(context, answer, ct);
        }
        catch (UnauthorizedAccessException) { await Refuse(403, "forbidden", "Not available to this caller."); }
        catch (GuestRefused e) { await Write(context, Refused("refused", e.Message), ct); }
        catch (ShareUnreadable) { await Refuse(503, "unavailable", "This share can't be read right now; try again later."); }
        catch (Exception e) when (e is NpgsqlException or TimeoutException || e is OperationCanceledException && !context.RequestAborted.IsCancellationRequested)
        {
            log?.Failed(caller.Role, Client, 503, "unavailable", e);
            await JsonRpc.Refuse(context, 503, null, "unavailable", "This share can't be read right now; try again later.");
        }
    }

    sealed class ShareUnreadable : Exception;

    static JsonObject Refused(string code, string reason) => new() { ["ok"] = false, ["code"] = code, ["reason"] = reason };

    // A guest's write, step by step: the pace; the check (which kind, whose login, as which reader); the pace taken; then a
    // log written whole, or a Sheet or Doc change begun (named in the share's history before Google is asked), made at
    // Google and recorded against the declaration it began under, or its refusal kept, or its outcome marked unknown. The
    // check and the start each check everything again, so a switch turned off, a person removed or a share ended stops the
    // next write. From its start on, a change is the engine's own, on its own deadline, never the request's: a guest who
    // leaves never leaves a change made and unrecorded, and one whose outcome the engine can't know stays pending, never
    // made again, and listed for the owner.
    static async Task GuestWrite(HttpContext context, Caller caller, Ask ask, string email, ShareStore shares, DashboardStore dashboards,
        DashboardWriter writer, ShareReads reads, Func<int, string, string, Task> refuse, RequestLog? log, CancellationToken ct)
    {
        var share = ask.Share!.Value; var request = ask.Request!.Value; var name = ask.Name!; var change = ask.Change!.Value;
        var asked = Asked(name, change);
        // Answers go out on the request's own token: a change made is answered even when it took past the read deadline.
        var answering = context.RequestAborted;
        Task TooMany(int seconds)
        {
            context.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return refuse(429, "too_many_writes", "Too many changes for now. Try again in a few minutes.");
        }
        // What a door function answered, when it is not a write to go on with: true once answered.
        async Task<bool> Answered(JsonObject? said)
        {
            switch ((string?)said?["state"])
            {
                case null: await refuse(404, "not_shared", "Nothing is shared with this email at this link."); return true;
                case "ended": await refuse(410, "ended", $"This share has ended. Ask {(string?)said!["from"]} if you need it again."); return true;
                case "write": return false;
                case "replayed" or "done":
                {
                    var answer = (JsonObject)said!["answer"]!.DeepClone();
                    if ((string?)said["state"] == "replayed") answer["replayed"] = true;
                    await Write(context, answer, answering); return true;
                }
                case "refused" when said!["answer"] is JsonObject kept: await Write(context, (JsonObject)kept.DeepClone(), answering); return true;
                case "refused": await Write(context, Refused((string?)said!["code"] ?? "refused", (string?)said["reason"] ?? "Nothing was changed."), answering); return true;
                case "pending": await Write(context, Refused("pending", "That change is still being made, or its outcome is unknown. Read the page again before asking again."), answering); return true;
                case "reused": await Write(context, Refused("reused", "That request was another change. Nothing was changed."), answering); return true;
                default: await refuse(503, "unavailable", "This share can't be changed right now; try again later."); return true;
            }
        }
        if (reads.WriteWait(email, share) is { } early) { await TooMany(early); return; }
        var allowed = await shares.DoorWrite(caller.Id, share, email, request, name, asked, ct);
        if (await Answered(allowed)) return;
        var guest = Guid.Parse((string)allowed!["guest"]!);
        var reader = Guid.Parse((string)allowed["reader"]!);
        // Proved: the email is on a live share whose changes are on, and the write is one guests may make. Now it counts.
        if (reads.TakeWrite(email, share) is { } wait) { await TooMany(wait); return; }
        if (WriteLimit.Of(context.RequestServices)?.Take(guest) is { } limited)
        { await refuse(429, WriteLimit.Code, WriteLimit.Message(limited)); return; }
        // Every text in the change, before anything starts: one that can't be read or stored (a lone surrogate such as
        // \ud800, a control character) is refused with nothing written and nothing pending, a log note's as a Sheet's.
        try { DashboardWriter.Clean(change); }
        catch (DashboardWriteRefused) { await Write(context, Refused("refused", GuestRefused.NotTaken), answering); return; }
        var stars = await dashboards.Stars(reader, ct);
        if ((string?)allowed["kind"] == "log")
        {
            JsonObject entry;
            // The entry's own rules, in words about the change alone (a date, a number, a note), never the install's.
            try { entry = DashboardWriter.LogEntry(change); }
            catch (DashboardWriteRefused e) { await Write(context, Refused("refused", e.Message), answering); return; }
            // One transaction: a log entry is written and recorded whole, or not at all.
            await Answered(Made(await shares.DoorWriteLog(caller.Id, share, email, request, name, asked, entry, stars, ct)));
            return;
        }
        using var own = new CancellationTokenSource(ChangeDeadline);
        var started = await shares.DoorWriteStart(caller.Id, share, email, request, name, asked, stars, own.Token);
        if (await Answered(started)) return;
        // Before the adapter (the declaration, its writer, the star): nothing has gone to Google, so any failure here is
        // refused, nothing written, never unknown.
        IDashboardWriter source; WriteRequest asking;
        try
        {
            var declared = started!["declared"].Deserialize<DashboardWrite>(DashboardDraft.Json)!.Normalized();
            (source, asking) = await writer.Ready(reader, guest, Guid.Parse((string)started["dashboard"]!), (int)started["version"]!, declared, change, own.Token);
        }
        catch (DashboardWriteRefused e) { await Failed(GuestRefused.For(e)); return; }
        catch (Exception e) { log?.Failed(caller.Role, Client, 200, "refused", e); await Failed(GuestRefused.NotNow); return; }
        WriteOutcome outcome;
        try { outcome = await source.Write(asking, own.Token); }
        // Sent, and failed or not answered (a 5xx, a timeout, the deadline): Google may have made it.
        catch (DashboardWriteUnknown e) { await Unknown("unknown", GuestRefused.Unknown, e); return; }
        // Refused before it was sent, or by Google itself: nothing was written.
        catch (DashboardWriteRefused e) { await Failed(GuestRefused.For(e)); return; }
        // The adapter makes a cancel after its change was sent DashboardWriteUnknown: this one sent nothing.
        catch (OperationCanceledException) when (own.IsCancellationRequested) { await Failed(GuestRefused.NotNow); return; }
        // Anything else from a writer that doesn't say: whether Google made it can't be told from here.
        catch (Exception e) { await Unknown("unknown", GuestRefused.Unknown, e); return; }
        JsonObject recorded;
        try
        {
            using var recording = new CancellationTokenSource(RecordDeadline);
            recorded = await shares.DoorWriteRecord(caller.Id, share, email, request, outcome, recording.Token);
        }
        catch (Exception e) { await Unknown("unrecorded", GuestRefused.Unrecorded, e); return; }
        await Answered(Made(recorded));

        // A change made: the share's folded feed reads are dropped, so the guest's next read shows it.
        JsonObject? Made(JsonObject? said)
        {
            if ((string?)said?["state"] == "done") reads.Changed(share);
            return said;
        }
        // Google made nothing: the request is refused with why, which a guest asking again is told. Should that note fail,
        // the request stays pending, and Settings > Sharing lists it as unknown.
        async Task Failed(string reason)
        {
            try
            {
                using var noting = new CancellationTokenSource(RecordDeadline);
                await shares.DoorWriteFailed(caller.Id, share, email, request, reason, noting.Token);
            }
            catch (Exception e) when (e is NpgsqlException or TimeoutException or OperationCanceledException or GuestRefused)
            { log?.Failed(caller.Role, Client, 200, "unsettled", e); }
            await Write(context, Refused("refused", reason), answering);
        }
        // Google may have made it and nothing recorded it: kept pending (never made again), marked unknown and listed for the
        // owner in Settings > Sharing, beside the change_begun line its start wrote; the share's folded reads are dropped,
        // so the guest's next read shows the file as it is.
        async Task Unknown(string code, string reason, Exception cause)
        {
            log?.Failed(caller.Role, Client, 200, code, cause);
            try
            {
                using var noting = new CancellationTokenSource(RecordDeadline);
                await shares.DoorWriteUnknown(caller.Id, share, email, request, noting.Token);
            }
            catch (Exception e) when (e is NpgsqlException or TimeoutException or OperationCanceledException or GuestRefused)
            { log?.Failed(caller.Role, Client, 200, "unsettled", e); }
            reads.Changed(share);
            await Write(context, Refused(code, reason), answering);
        }
    }

    // What a write asks, for telling a request asked again from another change under the same id: a SHA-256 of its name
    // and its change as sent.
    public static string Asked(string name, JsonElement change) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name + "\n" + change.GetRawText())));

    // The kinds and places of the version's parts, so the guest page can show each part but the page as not shared: no
    // focus, no other dashboard's id, nothing a part reads. Null for the page alone.
    static JsonNode? Layout(JsonElement version)
    {
        var (layout, _) = DashboardLayout.Of(version);
        if (layout.Parts.Count == 1 && layout.Parts[0].Kind == "page") return null;
        return new JsonObject
        {
            ["parts"] = new JsonArray([.. layout.Parts.Select(p => (JsonNode)new JsonObject
            {
                ["id"] = p.Id, ["kind"] = p.Kind, ["x"] = p.X, ["y"] = p.Y, ["w"] = p.W, ["h"] = p.H,
            })]),
        };
    }

    static async Task Write(HttpContext context, JsonObject answer, CancellationToken ct)
    {
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(answer.ToJsonString(), ct);
    }

    // The body as the door takes it: {op: list}, {op: view|feeds, share: a UUID} or {op: write, share, request: a UUID,
    // name: a declared write's name, change: an object}, nothing more; null when it is not that.
    public static Ask? Read(JsonElement body)
    {
        // A name or text JSON can carry and .NET can't read (a lone surrogate such as \ud800): not that, so a 400.
        try { return ReadAsk(body); }
        catch (InvalidOperationException) { return null; }
    }
    static Ask? ReadAsk(JsonElement body)
    {
        if (!JsonRpc.Unique(body)) return null;
        if (!body.TryGetProperty("op", out var op) || op.ValueKind != JsonValueKind.String) return null;
        var names = body.EnumerateObject().Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        static Guid? Id(JsonElement v) => v.ValueKind == JsonValueKind.String && v.GetString() is { Length: 36 } text
            && Guid.TryParseExact(text, "D", out var id) && id != Guid.Empty ? id : null;
        switch (op.GetString())
        {
            case "list": return names.SetEquals(["op"]) ? new("list", null) : null;
            case "view" or "feeds":
                if (!names.SetEquals(["op", "share"]) || Id(body.GetProperty("share")) is not { } share) return null;
                return new(op.GetString()!, share);
            case "write":
                if (!names.SetEquals(["op", "share", "request", "name", "change"]) || Id(body.GetProperty("share")) is not { } on
                    || Id(body.GetProperty("request")) is not { } request || body.GetProperty("name") is not { ValueKind: JsonValueKind.String } name
                    || !WriteName().IsMatch(name.GetString()!) || body.GetProperty("change") is not { ValueKind: JsonValueKind.Object } change) return null;
                return new("write", on, request, name.GetString(), change.Clone());
            default: return null;
        }
    }
    [System.Text.RegularExpressions.GeneratedRegex("^[a-z][A-Za-z0-9_]{0,39}$")] private static partial System.Text.RegularExpressions.Regex WriteName();
}
