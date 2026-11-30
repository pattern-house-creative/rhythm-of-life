namespace Knowledge.Relationships;

// What the household asks its sky to keep (docs/dev/sky-selection.md, P1): its pinned stars, oldest first, and the stars
// its dashboards read, as the app's login or a harness reads them (read_sky_pins, read_dashboards). Graph ids only; the
// overview keeps a place only for one this reader is served.
public sealed record SkyAsks(IReadOnlyList<string> Pins, IReadOnlyList<string> Dashboards)
{
    public static SkyAsks None { get; } = new([], []);
}

// The bounded overview's order (docs/dev/sky-selection.md, rules 4, P1 and P2). Before the ranking fills the overview,
// some stars keep a place of their own, so a dense sky of memories still shows what the household looks for: its pinned
// stars, its projects with open work, every data star, the stars its dashboards read and the memories saved in the last
// day that no rebuild has linked yet, in that order when the share is full, each group in the ranking's own order. At
// most Share(limit) places are kept, so the best-connected memories still fill the rest. It reorders only stars this
// reader is served, on a provider the map shows; the same snapshot and asks give the same overview.
public static class SkyPlaces
{
    // Kept places: 80 of the default 300 places, and never more than half of a smaller overview.
    public const int MaxKept = 80;
    public static readonly TimeSpan Recent = TimeSpan.FromDays(1);
    public static int Share(int limit) => Math.Min(MaxKept, Math.Max(0, limit) / 2);

    // A work item still to do: any state but done or cancelled (migration 079).
    public static bool Open(MemoryWorkProps? work) => work is { State: not ("done" or "cancelled") };

    // `ranked` is every readable star in the ranking's order (RelationshipEngine.ReadSnapshot, rule 4). The answer is the
    // overview's order, the kept stars first, and how many were kept.
    public static (IReadOnlyList<DiscoveryRecord> Order, int Kept) Overview(IReadOnlyList<DiscoveryRecord> ranked,
        IReadOnlyList<DiscoveredLink> links, SkyAsks asks, int limit, DateTimeOffset now, Func<string, bool> shows)
    {
        var share = Share(limit);
        if (share == 0 || ranked.Count <= limit) return (ranked, 0);
        var linked = links.SelectMany(l => new[] { l.Source, l.Target }).ToHashSet();
        var records = new Dictionary<ResourceKey, DiscoveryRecord>();
        foreach (var r in ranked) records.TryAdd(r.Key, r);
        // A project with open work: a member (its in_project link) that is a work item still to do.
        var working = links.Where(l => l.Type == "in_project" && records.TryGetValue(l.Source, out var member) && Open(member.Work))
            .Select(l => l.Target).ToHashSet();
        var pins = asks.Pins.ToHashSet(StringComparer.Ordinal);
        var read = asks.Dashboards.ToHashSet(StringComparer.Ordinal);
        var cutoff = now - Recent;
        // Each group in the ranking's order; a star in more than one keeps its first.
        var groups = new Func<DiscoveryRecord, bool>[]
        {
            r => pins.Contains(r.Key.GraphId),
            r => r.Kind == "project" && working.Contains(r.Key),
            r => CatalogStars.IsData(r.Key),
            r => read.Contains(r.Key.GraphId),
            r => r.Kind is "memory" or "note" && r.ReplacedBy is null && (r.CreatedAt ?? r.ModifiedAt) >= cutoff && !linked.Contains(r.Key),
        };
        var kept = new List<DiscoveryRecord>();
        var taken = new HashSet<ResourceKey>();
        foreach (var group in groups)
            foreach (var r in ranked)
            {
                if (kept.Count == share) break;
                if (shows(r.Key.Provider) && group(r) && taken.Add(r.Key)) kept.Add(r);
            }
        if (kept.Count == 0) return (ranked, 0);
        return ([.. kept, .. ranked.Where(r => !taken.Contains(r.Key))], kept.Count);
    }
}
