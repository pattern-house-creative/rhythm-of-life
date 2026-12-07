using System.ComponentModel;
using System.Text.Json.Serialization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;

namespace Knowledge.Mcp;

// grill_verdict (migration 136; docs/dev/grill.md, Keeping a verdict): what an idea's grill ends on, kept so Rhythm can
// bring it back. The AI client running the grill says the grill's verdict (go, test_first, park or drop) and what the person
// decided (an overrule when it differs), with the reason and, for a park or a drop, what would bring it back. Rhythm writes
// one decision of the ledger (remember's decision: its review date is the look-back), for test first one dated task on the
// person's list, and keeps the verdict beside them (grill_verdict_keep). A go names the project it made, whose charter is
// saved or suggested already, and its first goal. The idea itself is never changed or deleted: a parked or dropped idea
// stays in the ideas inbox as it was, and Projects shows the verdict on it. The engine judges nothing: it checks only what
// each verdict hands over. Made only with memory.grill on beside memory.tools, as the grill tool is.
public sealed partial class MemoryTools
{
    public const string GrillVerdictTool = "grill_verdict";
    public const int VerdictReasonMax = 600, BringBackMax = 300, TestMax = 600;

    [McpServerTool(Name = GrillVerdictTool, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    public Task<CallToolResult> GrillVerdict(IServiceProvider services,
        [Description("The idea's id: a memory in the ideas inbox, the one the grill was about.")] Guid idea,
        [Description("The grill's verdict: go, test_first, park or drop.")] GrillVerdictArg verdict,
        [Description("One line on why: for a drop, the one assumption that failed; for a park, why not now; for test first, the guess the test settles; for go, why now. At most 600 characters.")] string reason,
        [Description("What the person decided, when it differs from the verdict (they overruled it): go, test_first, park or drop. Left out, they agreed.")] GrillVerdictArg? decided = null,
        [Description("What would bring the idea back, one line of at most 300 characters. Required when the person parks or drops it.")] string? bring_back_if = null,
        [Description("When to look back, a date (YYYY-MM-DD): for test first the day to look at the test's result (required); otherwise when to ask how it turned out (default 90 days on).")] string? look_back = null,
        [Description("For test first only, and required there: the cheapest test, one line the person runs themselves. It goes on their list as one task due on look_back.")] string? test = null,
        [Description("For go only, and required there: the slug of the project it made (from list_projects), whose charter is saved or suggested already.")] string? project = null,
        [Description("For go only, and required there: the id of that project's first goal (a milestone with two to five done-lines).")] Guid? goal = null,
        [Description("8 to 200 of letters, digits . _ : - : the same key and request keep it once, so a retry is safe.")] string? idempotency_key = null,
        CancellationToken cancellationToken = default) =>
        Run(services, GrillVerdictTool, async (principal, store) =>
        {
            if (!GrillOn(services)) throw new MemoryRefused("off", "grill_verdict is off in this install (memory.grill)");
            var said = Word(verdict)!;
            var chose = Word(decided) ?? said;
            var why = Line(reason, "reason", VerdictReasonMax)!;
            var back = Line(bring_back_if, "bring_back_if", BringBackMax);
            var trial = Line(test, "test", TestMax);
            var when = look_back?.Trim();
            if (when is { Length: 0 }) when = null;
            if (when is not null && !DateOnly.TryParseExact(when, "yyyy-MM-dd", out _))
                throw new MemoryRefused("invalid", "look_back is a date, YYYY-MM-DD: nothing was kept");
            if (chose == "test_first" && (trial is null || when is null))
                throw new MemoryRefused("invalid", "Test first hands over the cheapest test and the day to look at it: name test and look_back. Nothing was kept");
            if (chose != "test_first" && trial is not null)
                throw new MemoryRefused("invalid", "Only test first hands over a test: nothing was kept");
            var key = idempotency_key?.Trim();
            if (key is { Length: > 190 }) throw new MemoryRefused("invalid", "idempotency_key is 8 to 190 characters here: nothing was kept");

            // What the idea is, and the project a go names, read as this login reads them.
            var source = services.GetRequiredService<Database>().Source;
            var (ideaScope, ideaWords) = await Idea(source, principal, idea, cancellationToken)
                ?? throw new MemoryRefused("invalid", "That idea isn't here: name a memory in the ideas inbox by its id. Nothing was kept");
            Guid? projectId = null;
            string? projectScope = null;
            if (chose == "go")
            {
                var slug = project?.Trim();
                if (slug is not { Length: > 0 }) throw new MemoryRefused("invalid", "A go names the project it made: its slug, from list_projects. Nothing was kept");
                (projectId, projectScope) = await Project(source, principal, slug, cancellationToken)
                    ?? throw new MemoryRefused("invalid", $"No project {slug} that you read: a go names the project it made. Nothing was kept");
            }
            else if (project is not null || goal is not null)
                throw new MemoryRefused("invalid", "Only a go names a project and a goal: nothing was kept");
            // Refused before anything is written, in the database's own words; a retry under the same key of a verdict kept
            // already is answered again (grill_verdict_keep), so a go's retry is not refused as an idea that went ahead.
            var replay = key is not null && await Replayed(source, principal, key + ":decision", cancellationToken);
            if (!replay)
            await using (var cmd = source.CreateCommand("SELECT grill_verdict_refusal(@p,@i,@v,@d,@b,@project,@goal)"))
            {
                cmd.Parameters.AddWithValue("p", principal); cmd.Parameters.AddWithValue("i", idea);
                cmd.Parameters.AddWithValue("v", said); cmd.Parameters.AddWithValue("d", chose);
                cmd.Parameters.Add(new("b", NpgsqlDbType.Text) { Value = (object?)back ?? DBNull.Value });
                cmd.Parameters.Add(new("project", NpgsqlDbType.Uuid) { Value = (object?)projectId ?? DBNull.Value });
                cmd.Parameters.Add(new("goal", NpgsqlDbType.Uuid) { Value = (object?)goal ?? DBNull.Value });
                if (await cmd.ExecuteScalarAsync(cancellationToken) is string refused) throw new MemoryRefused("invalid", refused + ": nothing was kept");
            }

            // The decision of the ledger: in the project a go made, else beside the idea in its scope.
            var title = FirstLine(ideaWords, 120);
            var words = GrillText.VerdictWords(title, said, chose, why, back, trial, chose == "go" ? project!.Trim() : null);
            var scope = chose == "go" ? projectScope : ideaScope == "shared" ? "shared" : null;
            var call = Call(services, key is null ? null : key + ":decision");
            var decision = await store.Decide(principal, new MemoryDraft(words, ["grill-verdict"], scope, Project: chose == "go" ? project!.Trim() : null),
                new(null, null, when), call, cancellationToken);
            MemoryRemembered? task = null;
            if (chose == "test_first")
                task = await store.Remember(principal, new MemoryDraft(GrillText.TestWords(title, trial!), ["task"], scope), when, "due", null, null,
                    Call(services, key is null ? null : key + ":test"), cancellationToken);

            System.Text.Json.Nodes.JsonObject kept;
            await using (var cmd = source.CreateCommand("SELECT grill_verdict_keep(@p,@decision,@i,@v,@d,@r,@b,@test,@project,@goal)::text"))
            {
                cmd.Parameters.AddWithValue("p", principal); cmd.Parameters.AddWithValue("decision", decision.Write.Id); cmd.Parameters.AddWithValue("i", idea);
                cmd.Parameters.AddWithValue("v", said); cmd.Parameters.AddWithValue("d", chose); cmd.Parameters.AddWithValue("r", why);
                cmd.Parameters.Add(new("b", NpgsqlDbType.Text) { Value = (object?)back ?? DBNull.Value });
                cmd.Parameters.Add(new("test", NpgsqlDbType.Uuid) { Value = (object?)task?.Write.Id ?? DBNull.Value });
                cmd.Parameters.Add(new("project", NpgsqlDbType.Uuid) { Value = (object?)projectId ?? DBNull.Value });
                cmd.Parameters.Add(new("goal", NpgsqlDbType.Uuid) { Value = (object?)goal ?? DBNull.Value });
                try { kept = System.Text.Json.Nodes.JsonNode.Parse((string)(await cmd.ExecuteScalarAsync(cancellationToken))!)!.AsObject(); }
                catch (PostgresException e) when (MemoryStore.Refusal(e) is { } refused) { throw refused; }
            }
            var settled = kept["settled"]!.AsArray().Select(x => Guid.Parse((string)x!)).ToArray();
            var reviewAt = decision.ReviewAt;
            return new MemoryToolVerdict(true, idea, decision.Write.Id, said, chose, said != chose, reviewAt,
                task is null ? null : new MemoryToolVerdictTest(task.Write.Id, task.Due?.At), settled, (bool)kept["replayed"]!,
                GrillText.VerdictMessage(said, chose, reviewAt, await store.InstallZone(cancellationToken), settled.Length));
        });

    // Whether this login kept a verdict under this key already: its decision was saved under it and keeps a verdict.
    static async Task<bool> Replayed(NpgsqlDataSource source, Guid principal, string key, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT EXISTS(SELECT 1 FROM memory_requests r JOIN grill_verdicts v ON v.decision=r.memory_id WHERE r.principal_id=@p AND r.idempotency_key=@k)
            """);
        cmd.Parameters.AddWithValue("p", principal); cmd.Parameters.AddWithValue("k", key);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    // A line of words as a verdict keeps it: trimmed, one line, 1 to max characters; null when left out or blank.
    static string? Line(string? text, string name, int max)
    {
        var line = text?.Trim();
        if (line is null or { Length: 0 }) return name == "reason" ? throw new MemoryRefused("invalid", "reason is one line on why: nothing was kept") : null;
        if (line.Length > max || line.Any(char.IsControl)) throw new MemoryRefused("invalid", $"{name} is one line of at most {max} characters: nothing was kept");
        return line;
    }

    static string FirstLine(string words, int max)
    {
        var line = words.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        line = line.TrimStart('#', ' ').Trim();
        if (line.Length == 0) line = "an idea";
        return line.Length <= max ? line : line[..(max - 1)] + "…";
    }

    // The idea as this login reads it: its scope and words; null when it is no idea here (the database says why next).
    static async Task<(string Scope, string Words)?> Idea(NpgsqlDataSource source, Guid principal, Guid idea, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT m.scope,m.content FROM memories m WHERE m.id=@i AND reads_subject(@p,m.subject_id) AND m.hold IS NULL
              AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id)
            """);
        cmd.Parameters.AddWithValue("i", idea); cmd.Parameters.AddWithValue("p", principal);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? (r.GetString(0), r.GetString(1)) : null;
    }

    // A project by its slug, among those this login reads: its id and its memories' scope (shared for the household's).
    static async Task<(Guid Id, string Scope)?> Project(NpgsqlDataSource source, Guid principal, string slug, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT p.id,CASE WHEN p.subject_id='household' THEN 'shared' ELSE 'private' END FROM memory_projects p
            WHERE p.slug=@s AND reads_subject(@p,p.subject_id) ORDER BY p.subject_id='household' DESC LIMIT 1
            """);
        cmd.Parameters.AddWithValue("s", slug); cmd.Parameters.AddWithValue("p", principal);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? (r.GetGuid(0), r.GetString(1)) : null;
    }

    static string? Word(GrillVerdictArg? arg) => arg switch
    {
        GrillVerdictArg.Go => "go", GrillVerdictArg.TestFirst => "test_first", GrillVerdictArg.Park => "park", GrillVerdictArg.Drop => "drop", _ => null,
    };
}

// The four verdicts a grill ends on (G26: the engine knows only these).
[JsonConverter(typeof(JsonStringEnumConverter<GrillVerdictArg>))]
public enum GrillVerdictArg
{
    [JsonStringEnumMemberName("go")] Go, [JsonStringEnumMemberName("test_first")] TestFirst,
    [JsonStringEnumMemberName("park")] Park, [JsonStringEnumMemberName("drop")] Drop,
}

// grill_verdict's answer: the idea, the decision kept for it (its review date is the look-back), the verdict and what the
// person decided, whether that overruled it, the test task for test first, the earlier verdicts on the idea it settled,
// whether it answered a retry, and what happens next in words.
public sealed record MemoryToolVerdict(bool Ok, Guid Idea, Guid Decision, string Verdict, string Decided, bool Overruled, DateTimeOffset LookBack,
    MemoryToolVerdictTest? Test, IReadOnlyList<Guid> Settled, bool Replayed, string Message);

public sealed record MemoryToolVerdictTest(Guid Id, DateTimeOffset? Due);
