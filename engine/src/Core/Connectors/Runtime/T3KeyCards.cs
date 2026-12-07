using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Knowledge.Connectors;

// A key card T3 holds open in an observed thread, as the pass that read it found it: a short fingerprint of T3's id for
// it (Card), the card's label as T3 titles it, and since when (T3's time for the card, kept from the pass that first saw it).
// Never a value: T3 keeps the key, and Rhythm never reads one.
public sealed record HeldCard(Guid Connection, string Thread, string Card, string Label, DateTimeOffset Since);

// Key cards under Needs you (docs/dev/agent-team.md#key-cards-in-a-thread). An agent that needs a key from the owner asks
// with T3's request_secret: T3 opens a private card in the thread and the agent's turn waits on it until it is filled,
// declined or timed out. T3 (0.1.13) counts no card in a thread's pendingRequestCount and lists none with
// t3_pending_request; the card is a turn item of type secret_request, status waiting while it is open, titled with its
// label, seen only in the thread's activity view and only on a live run. So the pass's own read of a running thread takes
// the newest CardScan items of its activity, each item's text cut to one character (the request_secret call's input can
// hold a pasted value: Rhythm reads none of it), instead of one message: no call more. A thread that runs no turn holds no
// card, so it is read as before. While someone watches Agent Team, a quick pass also reads a running thread that went
// quiet (its listed item count the same as at the previous listing) with items new since Rhythm last read it: an agent
// waiting on a card adds no item. A thread holding a card is read every pass until the card closes. The result is a
// snapshot in memory only, replaced at each read and rebuilt from T3 after a restart, as for questions.
public sealed partial class T3Runtime
{
    // CardScan: the newest activity items a running thread's read takes; a card is among the last few while its agent waits.
    // MaxCardLabel: a card's label as Needs you shows it.
    public const int CardScan = 8, MaxCardLabel = 120;
    // A card T3 gives no title: Needs you names it so.
    const string AKey = "A key";

    // The cards each observed thread holds open, from its last read; and each listed thread's item count (T3's itemCount)
    // at the last listing, at the one before it, and at the listing when the thread was last read. Memory only.
    readonly ConcurrentDictionary<(Guid Connection, string Thread), IReadOnlyList<HeldCard>> cards = new();
    readonly ConcurrentDictionary<(Guid Connection, string Thread), (int? Listed, int? Before, int? Read)> counts = new();

    bool HoldsCard(Guid connection, string thread) => cards.ContainsKey((connection, thread));

    // A thread's item count at this pass's listing (T3's list item itemCount; null when it gives none).
    void Listed(Guid connection, string thread, JsonElement item)
    {
        int? count = item.TryGetProperty("itemCount", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var v) && v >= 0 ? v : null;
        var key = (connection, thread);
        counts[key] = counts.TryGetValue(key, out var was) ? (count, was.Listed, was.Read) : (count, null, null);
    }

    // A running thread that went quiet since a change Rhythm has not read: its count the same at this listing and the one
    // before, and not the count it had when last read. Never one this engine has not read since it started (the minute's
    // pass reads those).
    bool Quiet(Guid connection, AgentThread t) =>
        Running.Contains(t.Status) && counts.TryGetValue((connection, t.Thread), out var n)
        && n.Listed is { } now && n.Before == now && n.Read is { } read && read != now;

    // The pass's read of one thread: a running one's newest activity, else one message, as before.
    static JsonObject DetailRead(AgentThread t) => Running.Contains(t.Status)
        ? new JsonObject { ["threadId"] = t.Thread, ["view"] = "activity", ["beforePosition"] = int.MaxValue, ["limit"] = CardScan, ["maxCharsPerItem"] = 1, ["runLimit"] = 5 }
        : new JsonObject { ["threadId"] = t.Thread, ["limit"] = 1, ["maxCharsPerItem"] = 1, ["runLimit"] = 5 };

    // The cards one read found: each item of type secret_request, status waiting, on a run that is live in the same read
    // (the active run, or a recent run that is preparing, starting, running or waiting), as T3's own page counts one. Only
    // the item's type, status, title, run, id and time are read, never its text.
    void ReadCards(Guid connection, AgentThread t, JsonElement read)
    {
        var key = (connection, t.Thread);
        if (counts.TryGetValue(key, out var n)) counts[key] = n with { Read = n.Listed };
        var live = new HashSet<string>(StringComparer.Ordinal);
        if (read.TryGetProperty("thread", out var detail) && Id(T3Client.Text(detail, "activeRunId")) is { } active) live.Add(active);
        if (read.TryGetProperty("recentRuns", out var runs) && runs.ValueKind == JsonValueKind.Array)
            foreach (var r in runs.EnumerateArray())
                if (Id(T3Client.Text(r, "runId")) is { } run && Running.Contains(T3Client.Text(r, "status") ?? "")) live.Add(run);
        var before = cards.GetValueOrDefault(key) ?? [];
        var found = new List<HeldCard>();
        if (live.Count > 0 && read.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var item in items.EnumerateArray())
            {
                if (T3Client.Text(item, "type") != "secret_request" || T3Client.Text(item, "status") != "waiting"
                    || T3Client.Text(item, "runId") is not { } run || !live.Contains(run) || T3Client.Text(item, "itemId") is not { Length: > 0 } id) continue;
                var card = Hash(id)[..16];
                if (found.Any(c => c.Card == card)) continue;
                var since = before.FirstOrDefault(c => c.Card == card)?.Since ?? At(T3Client.Text(item, "updatedAt")) ?? t.UpdatedAt ?? Now;
                found.Add(new(connection, t.Thread, card, T3Client.Bounded(T3Client.Text(item, "title"), MaxCardLabel) ?? AKey, since));
            }
        Cards(key, found);
    }

    void Cards((Guid Connection, string Thread) key, IReadOnlyList<HeldCard> found)
    {
        if (found.Count == 0) cards.TryRemove(key, out _);
        else cards[key] = found;
    }

    // After a listing: a thread that runs no turn now holds no card (no call), and one the listing no longer names leaves
    // when the listing was whole, as its item counts do.
    void PruneCards(Guid connection, IReadOnlyList<AgentThread> threads, bool whole)
    {
        var listed = threads.ToDictionary(t => t.Thread, StringComparer.Ordinal);
        foreach (var key in cards.Keys.Where(k => k.Connection == connection).ToArray())
            if (listed.TryGetValue(key.Thread, out var t) ? !Running.Contains(t.Status) : whole) Cards(key, []);
        if (whole)
            foreach (var key in counts.Keys.Where(k => k.Connection == connection && !listed.ContainsKey(k.Thread)).ToArray()) counts.TryRemove(key, out _);
    }

    void ForgetCards(Guid connection)
    {
        foreach (var key in cards.Keys.Where(k => k.Connection == connection).ToArray()) Cards(key, []);
        foreach (var key in counts.Keys.Where(k => k.Connection == connection).ToArray()) counts.TryRemove(key, out _);
    }

    // The key cards T3 holds open in this connection's observed threads, as the last pass read them.
    public IReadOnlyList<HeldCard> HeldCards(Guid connection) => [.. cards.Where(c => c.Key.Connection == connection).SelectMany(c => c.Value)];
}
