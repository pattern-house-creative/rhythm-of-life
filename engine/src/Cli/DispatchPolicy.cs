using System.Data;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Knowledge.Connectors;
using Npgsql;

namespace Knowledge.Cli;

// `rhythm dispatch policy <project>` (docs/dev/dispatch.md, The operator's commands): one project's delivery policy, for a
// publisher on the engine's host that releases a project's work unattended. It reads, in one read-only snapshot, only:
//   - the project, by its slug: the one project of that slug, the household's and not held;
//   - the one note that fills its Family capsule's decisions slot, as the capsule picks it (PromptCapsules.Build and
//     Capsule.Select): canonical, not held, current, not in the trash, read through the one read predicate
//     (Database.Visible) as dispatch's own login reads, its words whole and the capsule's own checks passed, with no other
//     note in that slot that the capsule would serve or report as invalid;
//   - the destinations of that note's "Private delivery v1:" line, read as the publisher has read them (an "[Update ..]:"
//     prefix taken off, one such line at most, "manual" or no line for none);
//   - the project's live ship rule (dispatch_rule's key 'ship'), kept by one T3 only.
// It prints one JSON line, {project, note, revision, privateDelivery, ship}, only when every one of them is there and
// unambiguous and the ship rule is on. Otherwise it prints one plain reason and no policy, and exits 1. It never prints the
// note's other words, never reads another memory's, writes nothing (its transaction is read only) and makes no login: it
// reads as dispatch's own system login, which the dispatcher made when it first ran, and refuses while there is none. The
// operator's shell on the engine's host is the only one that runs it. A destination is printed as the note names it, a
// lower-case name; which destinations a project may ever have is the publisher's own list, checked there.
public static partial class DispatchPolicy
{
    public const string PrivateDelivery = "Private delivery v1:";

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$")] private static partial Regex Name();
    [GeneratedRegex(@"^\[Update [^\]]{1,32}\]:\s*")] private static partial Regex Update();
    [GeneratedRegex("\r?\n")] private static partial Regex Lines();

    public static async Task<JsonObject> Read(NpgsqlDataSource db, string slug, CancellationToken ct)
    {
        if (!Name().IsMatch(slug)) throw new ConnectorRefused("Name the project by its slug.");
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await Database.Execute(c, tx, "SET TRANSACTION READ ONLY", ct);
        var principal = await Login(c, tx, "the policy", ct);

        var projects = new List<(Guid Id, string Subject, bool Held)>();
        await using (var cmd = Database.Command(c, tx, "SELECT id,subject_id,held FROM memory_projects WHERE slug=@s ORDER BY id", ("s", slug)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) projects.Add((r.GetGuid(0), r.GetString(1), r.GetBoolean(2)));
        var project = projects switch
        {
            [] => throw new ConnectorRefused("No project by that slug."),
            [var one] => one,
            _ => throw new ConnectorRefused($"Two projects share the slug {slug}: its delivery policy is ambiguous."),
        };
        if (project.Subject != RhythmConfig.Household) throw new ConnectorRefused("The project is not the household's: a delivery policy is a shared project's.");
        if (project.Held) throw new ConnectorRefused("The project is held for review.");

        var note = await SlotNote(c, tx, principal, CapsuleSlots.Project, project.Id, "decisions",
            new("the project's decisions slot", "The project's Decisions note", "its delivery policy"), ct)
            ?? throw new ConnectorRefused("No current canonical note fills the project's decisions slot.");
        var delivery = Destinations(note.Content);

        // The live ship rule: the one T3 that keeps this project's rules, and its 'ship' exactly true.
        var rules = new List<string?>();
        await using (var cmd = Database.Command(c, tx, "SELECT jsonb_typeof(s.project_rules->(@p::text)->'ship'),s.project_rules->(@p::text)->>'ship' FROM dispatch_settings s WHERE s.project_rules ? @p::text",
            ("p", project.Id.ToString())))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) rules.Add(r.IsDBNull(0) ? null : r.GetString(0) == "boolean" ? r.GetString(1) : "unreadable");
        await tx.CommitAsync(ct);
        switch (rules)
        {
            case ["true"]: break;
            case []: throw new ConnectorRefused("This project has no rules, so its ship rule is off: nothing is released without the owner.");
            case [_, _, ..]: throw new ConnectorRefused("More than one T3 keeps this project's rules: its ship rule is ambiguous.");
            case ["unreadable"]: throw new ConnectorRefused("This project's ship rule is unreadable.");
            default: throw new ConnectorRefused("This project's ship rule is off: nothing is released without the owner.");
        }
        return new JsonObject
        {
            ["project"] = slug, ["note"] = note.Id.ToString("D"), ["revision"] = note.Revision,
            ["privateDelivery"] = new JsonArray([.. delivery.Select(v => (JsonNode)v)]),
            ["ship"] = true,
        };
    }

    // The destinations a note's "Private delivery v1:" line names, as the publisher reads them (its project-policy.mjs,
    // readValues): each line with an "[Update ..]:" prefix taken off, the lines that start with the label; none, or
    // "manual" alone, for none; more than one refused; each comma-separated value trimmed and a lower-case name other than
    // manual, or the whole line refused; each value once. A refusal never repeats the note's words.
    public static IReadOnlyList<string> Destinations(string text)
    {
        var lines = Lines().Split(text).Select(l => Update().Replace(l, "")).Where(l => l.StartsWith(PrivateDelivery, StringComparison.Ordinal)).ToList();
        if (lines.Count > 1) throw new ConnectorRefused("The project's Decisions note declares its delivery policy more than once.");
        if (lines.Count == 0 || lines[0][PrivateDelivery.Length..].Trim() == "manual") return [];
        var values = lines[0][PrivateDelivery.Length..].Split(',').Select(v => v.Trim()).ToList();
        if (values.Any(v => v == "manual" || !Name().IsMatch(v))) throw new ConnectorRefused("The project's Decisions note names a delivery setting that is not recognized.");
        return [.. values.Distinct(StringComparer.Ordinal)];
    }

    // Dispatch's own system login, which the operator's read-only commands read as: found, never made (Principals.System
    // would make it), so they refuse before dispatch first ran. `what` is what the refusal says it would read.
    internal static async Task<Guid> Login(NpgsqlConnection c, NpgsqlTransaction tx, string what, CancellationToken ct)
    {
        await using var cmd = Database.Command(c, tx, "SELECT id FROM principals WHERE name=@n AND role='system' AND enabled", ("n", Dispatcher.PrincipalName));
        return await cmd.ExecuteScalarAsync(ct) is Guid found ? found
            : throw new ConnectorRefused($"Dispatch has not run on this install yet, so there is no login to read {what} as.");
    }

    // How a refusal about one capsule slot names it: the slot ("the project's decisions slot"), its note ("The project's
    // Decisions note") and what it decides ("its delivery policy").
    internal sealed record SlotWords(string Slot, string Note, string Policy);

    internal sealed record SlotFill(Guid Id, int Revision, string Content);

    // The one note that fills a slot of the household's Family capsule (core, or a project's), as the capsule picks it:
    // PromptCapsules.Build's predicate on the household's own rows (canonical, not held, not past its validity, not in the
    // trash, read through the one read predicate as `principal`) and Capsule.Select, with no other note in that slot that
    // the capsule would serve or report as invalid, and current. Null when no note fills it. A core slot is the
    // household's whatever project its note names, as Build reads it.
    internal static async Task<SlotFill?> SlotNote(NpgsqlConnection c, NpgsqlTransaction tx, Guid principal, string kind, Guid? project,
        string slot, SlotWords words, CancellationToken ct)
    {
        var rows = new List<(Guid Id, int Revision, string Content, string State)>();
        await using (var cmd = Database.Command(c, tx, $"""
            SELECT m.id,m.revision,m.content,memory_validity_state(m.id)
            FROM memories m JOIN resources r ON r.id=m.id AND r.provider='memory' AND r.relationship_snapshot IS NULL AND r.external_id=m.id::text
            WHERE m.subject_id=@subject AND m.scope='shared' AND (@p::uuid IS NULL OR m.project_id=@p) AND m.capsule=@kind AND m.capsule_slot=@slot
              AND m.status='canonical' AND m.hold IS NULL AND (m.valid_until IS NULL OR m.valid_until>now())
              AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id) AND {Database.Visible("r")}
            ORDER BY m.id LIMIT @take
            """, ("principal", principal), ("subject", RhythmConfig.Household), ("kind", kind), ("slot", slot), ("take", CapsuleSlots.MaxCandidates + 1)))
        {
            cmd.Parameters.Add(new NpgsqlParameter("p", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)project ?? DBNull.Value });
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) rows.Add((r.GetGuid(0), r.GetInt32(1), r.GetString(2), r.GetString(3)));
        }
        if (rows.Count > CapsuleSlots.MaxCandidates) throw new ConnectorRefused($"{Upper(words.Slot)} holds too many notes: {words.Policy} is ambiguous.");
        var selection = Capsule.Select(kind, rows.Select(n => new CapsuleCandidate(n.Id, slot, n.Content)));
        if (selection.Invalid.Count > 0) throw new ConnectorRefused($"A note in {words.Slot} is empty or too long for its capsule: {words.Policy} is unreadable.");
        if (selection.Duplicates.Count > 0) throw new ConnectorRefused($"More than one note fills {words.Slot}: {words.Policy} is ambiguous.");
        if (selection.Sections is not [var filled]) return null;
        var note = rows.Single(n => n.Id == filled.Source);
        if (note.State != "current") throw new ConnectorRefused($"{words.Note} is not current.");
        return new(note.Id, note.Revision, note.Content);
    }

    static string Upper(string words) => words.Length == 0 ? words : char.ToUpperInvariant(words[0]) + words[1..];
}
