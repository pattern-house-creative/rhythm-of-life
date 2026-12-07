using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Knowledge.Connectors;

// A background task T3 lists on a thread (pendingBackgroundTasks: taskId, kind and, when T3 has one, description; a
// command only if T3 ever sends one), each part without control characters and cut to 200 characters.
public sealed record BackgroundTask(string TaskId, string Kind, string? Description, string? Command)
{
    // How a person and a lead read it: its description (else its command), then its kind and T3's id.
    public string Named => $"{Description ?? Command ?? "a task"} ({Kind} {TaskId})";
}

// Which T3 thread made a dispatched claim (docs/dev/dispatch.md, The claim guard; migration 116). An outside MCP connection
// does not identify its caller's thread, so after the call Rhythm asks T3 for a thread's recent tool activity, as it does
// for the hand-off tool (CalledHandoff): a scan of the newest items with short text (each Rhythm call's tool name and the
// start of its input), then each Rhythm call that may concern a wanted claim read whole by its item id. A thread holds a
// claim when its own successful call proves it: a claim_work whose answer names the claim and its ticket, or a claim_work,
// report_work or release_work whose input carries the claim's id. Only the answer to "which thread" is kept; never a word
// of the activity.
public sealed partial class T3Runtime
{
    public const int BackgroundNamed = 5;
    // The scan: at most ClaimScanPages pages of ClaimScanLimit items, each item's text cut to ClaimScanChars; then at most
    // ClaimItemReads calls read whole (T3's largest maxCharsPerItem).
    public const int ClaimScanPages = 3, ClaimScanLimit = 100, ClaimScanChars = 400, ClaimItemReads = 6, ClaimItemChars = 20000;
    static readonly string[] ClaimTools = ["claim_work", "report_work", "release_work"];

    // A claim the engine looks for: its id and its ticket.
    public sealed record WantedClaim(Guid Claim, Guid Ticket);

    // What one thread's search found: the wanted claims its own calls prove (each with how), the reads of T3 it took, and
    // whether it covered the thread: it read back to `since` (an item older, or no earlier page) and read whole every call
    // that may concern a wanted claim, or proved them all. A search that did not is no answer for the claims it missed.
    public sealed record ClaimSearch(IReadOnlyList<(Guid Claim, string How)> Held, int Reads, bool Covered);

    static IReadOnlyList<BackgroundTask> BackgroundTasks(JsonElement thread)
    {
        if (!thread.TryGetProperty("pendingBackgroundTasks", out var list) || list.ValueKind != JsonValueKind.Array) return [];
        var found = new List<BackgroundTask>();
        foreach (var task in list.EnumerateArray())
        {
            if (found.Count == BackgroundNamed) break;
            if (T3Client.Bounded(T3Client.Text(task, "taskId"), 200) is not { } id) continue;
            found.Add(new(id, T3Client.Bounded(T3Client.Text(task, "kind"), 40) ?? "task", T3Client.Bounded(T3Client.Text(task, "description"), 200),
                T3Client.Bounded(T3Client.Text(task, "command"), 200)));
        }
        return found;
    }

    // The wanted claims this thread's own successful Rhythm calls prove it holds, each with how (claimed: its claim_work
    // answer names it; named: a call's input carries its claim_id), from the activity it shows since `since`; how many
    // reads of T3 that took, never more than `budget`; and whether that covered the thread (ClaimSearch).
    internal async Task<ClaimSearch> ClaimProofs(Connection connection, string thread, IReadOnlyList<WantedClaim> wanted, DateTimeOffset since,
        int budget, CancellationToken ct)
    {
        if (wanted.Count == 0 || budget <= 0) return new([], 0, wanted.Count == 0);
        var session = await Session(connection, ct);
        return await ClaimProofs((arguments, token) => t3.Call(session, "t3_thread_read", arguments, token), thread, wanted, since, budget, ct);
    }

    // The search itself, over any reader of t3_thread_read's answer. The scan reads newest first: pages of the tail, each
    // page (T3 gives it oldest first) from its newest item, until an item older than `since`, no earlier page, the page
    // limit or the budget. The calls that may concern a wanted claim are then read whole, those whose shortened text names a
    // wanted claim's id first, then those naming its ticket, then the rest, each group newest first, until every wanted
    // claim is proved, ClaimItemReads calls are read or the budget is spent.
    internal static async Task<ClaimSearch> ClaimProofs(Func<JsonObject, CancellationToken, Task<JsonElement>> read, string thread,
        IReadOnlyList<WantedClaim> wanted, DateTimeOffset since, int budget, CancellationToken ct)
    {
        var held = new List<(Guid Claim, string How)>();
        if (wanted.Count == 0 || budget <= 0) return new(held, 0, wanted.Count == 0);
        var reads = 0;
        var calls = new List<(string Id, int Rank)>();
        var reachedBack = false;
        // T3's largest safe integer position: the tail, newest first, as an outside client must ask for it.
        long before = 9_007_199_254_740_991L;
        for (var page = 0; page < ClaimScanPages && reads < budget; page++)
        {
            var answer = await read(new JsonObject
            {
                ["threadId"] = thread, ["view"] = "activity", ["beforePosition"] = before, ["limit"] = ClaimScanLimit,
                ["maxCharsPerItem"] = ClaimScanChars, ["runLimit"] = 1,
            }, ct);
            reads++;
            if (!answer.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) break;
            var older = false;
            foreach (var item in items.EnumerateArray().Reverse())
            {
                if (At(T3Client.Text(item, "updatedAt")) is { } at && at < since) { older = true; continue; }
                if (!OwnCall(item, thread) || T3Client.Text(item, "itemId") is not { Length: > 0 and <= 400 } id || T3Client.Text(item, "text") is not { } text) continue;
                if (ClaimTool(ToolNameOf(text)) is null || Concern(text, wanted) is not { } rank) continue;
                if (calls.All(c => c.Id != id)) calls.Add((id, rank));
            }
            if (older) { reachedBack = true; break; }
            // No earlier page: the scan has seen the whole thread.
            if (!answer.TryGetProperty("earlierPosition", out var earlier) || earlier.ValueKind == JsonValueKind.Null) { reachedBack = true; break; }
            if (earlier.ValueKind != JsonValueKind.Number || !earlier.TryGetInt64(out before)) break;
        }
        var readAll = true;
        var itemReads = 0;
        foreach (var (id, _) in calls.OrderBy(c => c.Rank))
        {
            if (held.Count == wanted.Count) break;
            if (itemReads == ClaimItemReads || reads >= budget) { readAll = false; break; }
            var answer = await read(new JsonObject
            {
                ["threadId"] = thread, ["view"] = "activity", ["itemId"] = id, ["limit"] = 1, ["maxCharsPerItem"] = ClaimItemChars, ["runLimit"] = 1,
            }, ct);
            reads++;
            itemReads++;
            if (!answer.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in items.EnumerateArray())
            {
                if (T3Client.Text(item, "itemId") != id || !OwnCall(item, thread) || item.TryGetProperty("textTruncated", out var cut) && cut.ValueKind == JsonValueKind.True
                    || T3Client.Text(item, "text") is not { } text) continue;
                foreach (var proof in Proofs(text, wanted))
                    if (held.All(h => h.Claim != proof.Claim)) held.Add(proof);
            }
        }
        return new(held, reads, held.Count == wanted.Count || reachedBack && readAll);
    }

    // A completed tool call the thread itself made: not a child's, not a message another thread sent.
    static bool OwnCall(JsonElement item, string thread) =>
        T3Client.Text(item, "type") == "dynamic_tool" && T3Client.Text(item, "visibility") == "local" && T3Client.Text(item, "sourceThreadId") == thread
        && T3Client.Text(item, "senderThreadId") is null && T3Client.Text(item, "subagentId") is null && T3Client.Text(item, "status") == "completed";

    // T3 writes a tool item's text as {"toolName": ..., "input": ..., "output": ...}: its tool name is the first field, so a
    // text cut short still shows it.
    static string? ToolNameOf(string text) => ToolNamePattern().Match(text) is { Success: true } m ? m.Groups[1].Value : null;

    // A Rhythm tool that carries a claim, by its own name: T3 names an MCP tool "<prefix><server><separator><tool>"
    // ("mcp__<server>__claim_work" from Claude, "<server>.claim_work" from Codex), the server being whatever the agent's
    // client calls its Rhythm connector, so only the tool's own name counts.
    internal static string? ClaimTool(string? name)
    {
        if (name is null) return null;
        foreach (var tool in ClaimTools)
            if (name == tool || name.EndsWith("__" + tool, StringComparison.Ordinal) || name.EndsWith("." + tool, StringComparison.Ordinal)) return tool;
        return null;
    }

    // Whether a call's shortened text may concern a wanted claim, and how likely it proves one (lower first): 0 it names a
    // wanted claim's id, 1 a wanted claim's ticket, 2 it names no ticket in what it shows (its input may go on past the
    // cut); null it names another ticket only.
    static int? Concern(string text, IReadOnlyList<WantedClaim> wanted)
    {
        if (wanted.Any(w => text.Contains(w.Claim.ToString("D"), StringComparison.OrdinalIgnoreCase))) return 0;
        if (wanted.Any(w => text.Contains(w.Ticket.ToString("D"), StringComparison.OrdinalIgnoreCase))) return 1;
        return NamedTicketPattern().IsMatch(text) ? null : 2;
    }

    // What a call read whole proves: its answer is a success, and either its claim_work answer names a wanted claim and its
    // ticket, or its input (an object, or its JSON text) carries a wanted claim's id, at the top or in report_work's also.
    internal static IEnumerable<(Guid Claim, string How)> Proofs(string text, IReadOnlyList<WantedClaim> wanted)
    {
        JsonObject? call;
        try { call = JsonNode.Parse(text) as JsonObject; }
        catch (JsonException) { yield break; }
        if (call is null || ClaimTool((string?)(call["toolName"] as JsonValue)) is not { } tool || Answer(call["output"]) is not { } answer) yield break;
        if ((string?)(answer["status"] as JsonValue) is "confirm_work" or "awaiting_source") yield break;
        if (tool == "claim_work" && answer["claim"] is JsonObject claim && Guid.TryParse((string?)(claim["id"] as JsonValue), out var id)
            && Guid.TryParse((string?)(answer["id"] as JsonValue), out var ticket) && wanted.FirstOrDefault(w => w.Claim == id && w.Ticket == ticket) is { } claimed)
            yield return (claimed.Claim, "claimed");
        var input = call["input"] is JsonValue raw && raw.TryGetValue<string>(out var json) ? Parsed(json) : call["input"] as JsonObject;
        if (input is null) yield break;
        var named = new List<string?> { (string?)(input["claim_id"] as JsonValue) };
        var also = input["also"] is JsonValue alsoText && alsoText.TryGetValue<string>(out var alsoJson) ? ParsedArray(alsoJson) : input["also"] as JsonArray;
        foreach (var more in also ?? []) named.Add((string?)(more?["claim_id"] as JsonValue));
        foreach (var w in wanted)
            if (named.Any(n => Guid.TryParse(n, out var g) && g == w.Claim)) yield return (w.Claim, "named");
    }

    // Rhythm's answer as T3 recorded it, or null when the call failed: Claude's adapter keeps {content: "<the answer's
    // JSON text>", structuredContent: <the answer>, _meta}, or {content: [its text block], _meta} for a tool that returns
    // no structured content (dispatch_handoff); Codex's keeps the structured answer itself ({error} when the call failed)
    // or, for a tool with none, a list of content blocks; an older shape is the text alone. An answer that is an error is
    // none.
    internal static JsonObject? Answer(JsonNode? output)
    {
        JsonObject? answer = null;
        if (output is JsonObject o)
        {
            if (o["isError"] is JsonValue e && e.TryGetValue<bool>(out var failed) && failed) return null;
            answer = o["structuredContent"] as JsonObject
                ?? (o["content"] is JsonValue c && c.TryGetValue<string>(out var text) ? Parsed(text) : o["content"] is JsonArray blocks ? FromBlocks(blocks) : o);
        }
        else if (output is JsonArray blocks) answer = FromBlocks(blocks);
        else if (output is JsonValue v && v.TryGetValue<string>(out var text)) answer = Parsed(text);
        if (answer is null || answer.ContainsKey("error") || answer.ContainsKey("error_code")) return null;
        if (answer["ok"] is JsonValue ok && ok.TryGetValue<bool>(out var good) && !good) return null;
        if (answer["isError"] is JsonValue ie && ie.TryGetValue<bool>(out var isError) && isError) return null;
        return answer;
    }

    static JsonObject? FromBlocks(JsonArray blocks) =>
        blocks.OfType<JsonObject>().FirstOrDefault(b => (string?)(b["type"] as JsonValue) == "text")?["text"] is JsonValue t && t.TryGetValue<string>(out var text) ? Parsed(text) : null;

    static JsonObject? Parsed(string json)
    {
        try { return JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return null; }
    }

    static JsonArray? ParsedArray(string json)
    {
        try { return JsonNode.Parse(json) as JsonArray; }
        catch (JsonException) { return null; }
    }

    [GeneratedRegex("""^\{\s*"toolName"\s*:\s*"([^"\\]{1,200})"\s*[,}]""")] private static partial Regex ToolNamePattern();
    [GeneratedRegex("""\\?"(?:id|ticket)\\?"\s*:\s*\\?"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}""")]
    private static partial Regex NamedTicketPattern();
}
