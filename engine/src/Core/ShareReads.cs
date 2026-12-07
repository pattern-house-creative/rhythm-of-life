using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Knowledge;

// The engine's own pace for guests' reads on POST /share (docs/dev/sharing.md), behind the share container's, which keys on
// an email it can't check: here each key is a verified email, a verified email on one share, or a live share. A guest may
// make 240 reads of one share in ten minutes and 600 across all their shares; a share, 1200 among all its people. A
// dashboard with an Agent Team or sessions feed open in one tab reads about 45 times in ten minutes (its feeds every 15
// seconds, its version checked every two minutes), so a guest with it open in a few tabs and devices stays well under.
// Past any of them, the read is refused (429, too_many_reads) with how long to wait.
//
// What counts: a read the engine answers for an email it has proved is on a live share (a view or a feeds read of that
// share, a list that names at least one share), counted once it has been proved, so a read refused (not shared, ended, too
// many) costs nothing; and a feeds read only when the engine read the feeds for it, never one answered from another
// guest's read of the same version within five seconds. The keys are kept in memory, at most 10,000: when that many are
// live, a new one is refused rather than an old one dropped, so a flood of new keys can never reset a guest's count. A
// restart forgets every count.
//
// Guests' writes (docs/dev/sharing.md, Guest changes) have their own pace, always on, whatever engine.writeLimit says: 60
// writes a verified email in ten minutes, all their shares together, and 300 a share among all its people. A write is
// counted once the engine has proved the email is on a live share whose changes are on and the write is one guests may
// make, before it is made; a refused one (not shared, ended, changes off, too many) and a request asked again (answered as
// it was the first time) cost nothing. The same table and its 10,000 keys hold them, keyed apart from reads.
//
// It also folds together identical feed reads: what one share's approved version's feeds hold is read once and handed to
// every guest of that share who asks within five seconds, in the engine's memory only (a copy each). Nothing is kept
// anywhere else, and nothing past five seconds.
public sealed class ShareReads(TimeProvider? clock = null)
{
    public const int PerGuestShare = 240, PerGuest = 600, PerShare = 1200, MaxKeys = 10_000;
    public const int WritesPerGuest = 60, WritesPerShare = 300;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10), Folded = TimeSpan.FromSeconds(5);
    readonly TimeProvider time = clock ?? TimeProvider.System;
    readonly Dictionary<string, Queue<DateTimeOffset>> counted = new(StringComparer.Ordinal);
    readonly object gate = new();
    readonly ConcurrentDictionary<(Guid Share, int Version), (DateTimeOffset At, Lazy<Task<JsonObject>> Read)> recent = new();

    static string GuestKey(string email) => "guest:" + email;
    static string PairKey(string email, Guid share) => "guest:" + email + "|share:" + share.ToString("D");
    static string ShareKey(Guid share) => "share:" + share.ToString("D");

    // The limits a read for this email (and this share, when it names one) falls under.
    static IEnumerable<(string Key, int Limit)> Limits(string email, Guid? share) => share is { } s
        ? [(GuestKey(email), PerGuest), (PairKey(email, s), PerGuestShare), (ShareKey(s), PerShare)]
        : [(GuestKey(email), PerGuest)];

    // The limits a guest's write on this share falls under.
    static IEnumerable<(string Key, int Limit)> WriteLimits(string email, Guid share) =>
        [("write:" + GuestKey(email), WritesPerGuest), ("write:" + ShareKey(share), WritesPerShare)];

    // Null when a read may go ahead, else the whole seconds until it may: it counts nothing.
    public int? Wait(string email, Guid? share) => Wait(Limits(email, share));
    // The same for a guest's write.
    public int? WriteWait(string email, Guid share) => Wait(WriteLimits(email, share));
    // Takes one write the engine is about to make for this email on this share, once it has proved it may: counted and
    // null when there is room, else the seconds to wait, counting nothing. Checked and counted at once, so two writes asked
    // together never both take the last place.
    public int? TakeWrite(string email, Guid share)
    {
        lock (gate)
        {
            var limits = WriteLimits(email, share).ToList();
            if (Wait(limits) is { } wait) return wait;
            Count(limits);
            return null;
        }
    }

    int? Wait(IEnumerable<(string Key, int Limit)> limits)
    {
        lock (gate)
        {
            var now = time.GetUtcNow();
            int? wait = null;
            foreach (var (key, limit) in limits)
            {
                if (!counted.TryGetValue(key, out var reads))
                {
                    if (counted.Count >= MaxKeys && !Room(now)) return (int)Math.Ceiling(Window.TotalSeconds);
                    continue;
                }
                Drop(reads, now);
                if (reads.Count >= limit)
                    wait = Math.Max(wait ?? 0, Math.Max(1, (int)Math.Ceiling((reads.Peek() + Window - now).TotalSeconds)));
            }
            return wait;
        }
    }

    // Counts one read the engine answered, for this email (and this share): once it has proved the email is on a live share.
    // A key it can't keep (the table is full of live ones) is not counted, and the next Wait refuses it.
    public void Count(string email, Guid? share) => Count(Limits(email, share));

    void Count(IEnumerable<(string Key, int Limit)> limits)
    {
        lock (gate)
        {
            var now = time.GetUtcNow();
            foreach (var (key, _) in limits)
            {
                if (!counted.TryGetValue(key, out var reads))
                {
                    if (counted.Count >= MaxKeys && !Room(now)) continue;
                    counted[key] = reads = new();
                }
                Drop(reads, now);
                reads.Enqueue(now);
            }
        }
    }

    // Whether a key can be added: the table is under its size once the keys whose windows have ended are dropped.
    bool Room(DateTimeOffset now)
    {
        foreach (var gone in counted.Where(c => c.Value.Count == 0 || c.Value.Last() <= now - Window).Select(c => c.Key).ToList())
            counted.Remove(gone);
        return counted.Count < MaxKeys;
    }

    static void Drop(Queue<DateTimeOffset> reads, DateTimeOffset now)
    {
        while (reads.Count > 0 && reads.Peek() <= now - Window) reads.Dequeue();
    }

    // What `read` gives for this share's version, read at most once in five seconds: each caller gets its own copy, and
    // whether it was read for this caller (Fresh) or answered from another's read. A read that failed is not kept. The read
    // runs on its own time (30 seconds), not one caller's, so a guest who leaves does not cancel it for the others.
    public async Task<(JsonObject Read, bool Fresh)> Feeds(Guid share, int version, Func<CancellationToken, Task<JsonObject>> read, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        foreach (var old in recent.Where(r => r.Value.At <= now - Folded).Select(r => r.Key).ToList()) recent.TryRemove(old, out _);
        var started = false;
        var entry = recent.AddOrUpdate((share, version),
            _ => { started = true; return (now, Start(read)); },
            (_, kept) =>
            {
                if (kept.At > now - Folded && !(kept.Read.IsValueCreated && kept.Read.Value.IsFaulted)) return kept;
                started = true;
                return (now, Start(read));
            });
        try { return ((JsonObject)(await entry.Read.Value.WaitAsync(ct)).DeepClone(), started); }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            recent.TryRemove(new KeyValuePair<(Guid, int), (DateTimeOffset, Lazy<Task<JsonObject>>)>((share, version), entry));
            throw;
        }
    }

    // A guest changed something on this share: its folded reads are dropped, so the next read, the guest's own included,
    // sees the change rather than a read from before it.
    public void Changed(Guid share)
    {
        foreach (var key in recent.Keys.Where(k => k.Share == share).ToList()) recent.TryRemove(key, out _);
    }

    static Lazy<Task<JsonObject>> Start(Func<CancellationToken, Task<JsonObject>> read) => new(async () =>
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return await read(deadline.Token);
    });
}
