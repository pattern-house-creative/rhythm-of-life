using System.Globalization;
using System.Text.Json.Nodes;
using Npgsql;

namespace Knowledge;

// An idea in the ideas inbox and what its grills ended on (docs/dev/grill.md, An idea; migration 136). An idea is a memory
// that is no work item, in the project project-ideas or tagged project-idea (idea-stage, portfolio-idea and
// third-party-project too, as the Projects starter's inbox reads them): work_idea. Each verdict a grill kept on it
// (grill_verdict) is a decision of the ledger beside a grill_verdicts row; its review date is the look-back, and its outcome
// the person's answer. The engine judges none of it: it reads what was kept and says it back.

// One verdict as Projects and the grill read it: the decision that keeps it (its revision, which an answer names), the
// grill's verdict and what the person decided, the reason and the bring-it-back line, the test task and its due date (test
// first), the project and goal (go), whether a newer verdict settled it, its ledger outcome and review date now, and Due:
// its look-back has come and waits for the person.
public sealed record IdeaVerdict(Guid Idea, Guid Decision, int Revision, string Verdict, string Decided, string Reason, string? BringBackIf, Guid? Test,
    DateTimeOffset? TestDue, string? Project, Guid? Goal, bool Settled, string? Outcome, DateTimeOffset? ReviewAt, bool Due, DateTimeOffset GivenAt)
{
    public bool Overruled => Verdict != Decided;

    // How the look-back is answered from the idea's card: a go by how it turned out; test first by grilling it again (the
    // grill asks what the test showed), or not yet; a park or a drop by grilling it again, leaving it, or not yet.
    public IReadOnlyList<string> Answers => Decided switch
    {
        "go" => ["right", "wrong", "unknown"],
        "test_first" => ["grill", "unknown"],
        _ => ["grill", "right", "unknown"],
    };
}

// The grill's record over the look-backs the person answered on a go (S4): right (a go that worked, or an overruled
// verdict whose go failed), too harsh (the grill said other than go, the person went ahead, and it worked) and too soft
// (the grill said go and it failed). An accepted drop teaches nothing, so it is not counted.
public sealed record GrillRecord(int Counted, int Right, int TooHarsh, int TooSoft)
{
    public string Line => Counted == 0 ? "No look-back answered yet: the grill's record starts with the first go you look back on."
        : $"The grill's calls you looked back on: {Counted}. It was right {Right}, too harsh {TooHarsh}, too soft {TooSoft}.";
}

public static class GrillIdeas
{
    public static readonly IReadOnlyList<string> Kinds = ["go", "test_first", "park", "drop"];

    // The verdict's name in words.
    public static string Name(string verdict) => verdict switch { "test_first" => "test first", _ => verdict };

    // Which of these memories are ideas the reader reads (not held, not in the trash).
    public static async Task<IReadOnlySet<Guid>> Ideas(NpgsqlDataSource source, Guid principal, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var found = new HashSet<Guid>();
        if (ids.Count == 0) return found;
        await using var cmd = source.CreateCommand("""
            SELECT m.id FROM memories m WHERE m.id=ANY(@ids) AND work_idea(m.id) AND reads_subject(@p,m.subject_id) AND m.hold IS NULL
              AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id)
            """);
        cmd.Parameters.AddWithValue("ids", ids.ToArray()); cmd.Parameters.AddWithValue("p", principal);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) found.Add(r.GetGuid(0));
        return found;
    }

    // Each idea's verdicts, newest first, as grill_verdicts_of reads them.
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<IdeaVerdict>>> Verdicts(NpgsqlDataSource source, IReadOnlyCollection<Guid> ideas,
        CancellationToken ct)
    {
        var found = new Dictionary<Guid, List<IdeaVerdict>>();
        if (ideas.Count == 0) return found.ToDictionary(x => x.Key, x => (IReadOnlyList<IdeaVerdict>)x.Value);
        await using var cmd = source.CreateCommand("SELECT * FROM grill_verdicts_of(@ids)");
        cmd.Parameters.AddWithValue("ids", ideas.ToArray());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            string? Text(int i) => r.IsDBNull(i) ? null : r.GetString(i);
            DateTimeOffset? At(int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateTimeOffset>(i);
            Guid? Id(int i) => r.IsDBNull(i) ? null : r.GetGuid(i);
            var v = new IdeaVerdict(r.GetGuid(0), r.GetGuid(1), r.GetInt32(2), r.GetString(3), r.GetString(4), r.GetString(5), Text(6), Id(7), At(8), Text(9),
                Id(10), r.GetBoolean(11), Text(12), At(13), r.GetBoolean(14), r.GetFieldValue<DateTimeOffset>(15));
            if (!found.TryGetValue(v.Idea, out var list)) found[v.Idea] = list = [];
            list.Add(v);
        }
        return found.ToDictionary(x => x.Key, x => (IReadOnlyList<IdeaVerdict>)x.Value);
    }

    // The grill's record over the verdicts the reader reads.
    public static async Task<GrillRecord> Record(NpgsqlDataSource source, Guid principal, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT count(*) FILTER (WHERE s.outcome IN ('right','wrong')),
              count(*) FILTER (WHERE v.verdict='go' AND s.outcome='right' OR v.verdict<>'go' AND s.outcome='wrong'),
              count(*) FILTER (WHERE v.verdict<>'go' AND s.outcome='right'),
              count(*) FILTER (WHERE v.verdict='go' AND s.outcome='wrong')
            FROM grill_verdicts v JOIN memories m ON m.id=v.decision CROSS JOIN LATERAL memory_decision_at(m.id,m.revision) s
            WHERE v.decided='go' AND reads_subject(@p,m.subject_id) AND m.hold IS NULL AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id)
            """);
        cmd.Parameters.AddWithValue("p", principal);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return new((int)r.GetInt64(0), (int)r.GetInt64(1), (int)r.GetInt64(2), (int)r.GetInt64(3));
    }

    // One verdict as the memories feed gives it (idea.verdicts[]).
    public static JsonObject Json(IdeaVerdict v) => new()
    {
        ["decision"] = v.Decision.ToString("D"), ["revision"] = v.Revision, ["verdict"] = v.Verdict, ["decided"] = v.Decided, ["overruled"] = v.Overruled,
        ["reason"] = v.Reason, ["bringBackIf"] = v.BringBackIf,
        ["test"] = v.Test is { } t ? new JsonObject { ["id"] = t.ToString("D"), ["due"] = v.TestDue?.ToString("O", CultureInfo.InvariantCulture) } : null,
        ["project"] = v.Project, ["goal"] = v.Goal?.ToString("D"), ["settled"] = v.Settled, ["outcome"] = v.Outcome,
        ["reviewAt"] = v.ReviewAt?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        ["due"] = v.Due, ["answers"] = v.Due ? new JsonArray([.. v.Answers.Select(a => (JsonNode)a)]) : new JsonArray(),
        ["givenAt"] = v.GivenAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
    };
}
