using System.Data;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Knowledge.Connectors;
using Npgsql;

namespace Knowledge.Cli;

// `rhythm dispatch completion <ticket>` (docs/dev/dispatch.md, The operator's commands): what one ticket's completion
// checks ask and what is verified of them, for the completion check a lead runs on the engine's host. It reads, in one
// read-only snapshot, as dispatch's own system login (found, never made), only:
//   - the ticket: a work item of the household's, shared, read through the one read predicate, not in the trash, not held,
//     not marked wrong and current, in a household project not held; its revision and its work state;
//   - its completion checks: the names on the "Completion checks v1:" lines of the note that fills the household's core
//     Principles slot, of the note that fills its project's Decisions slot (each as the capsule picks it; none when nothing
//     fills the slot) and of the ticket itself;
//   - what is verified: the names the ticket's "Verified checks v1: <names> | <evidence>" lines leave standing after its
//     later "Failed checks v1:" lines, and the names its standing verification gives evidence for (the newest
//     report_work verification since its newest closing report: its checks' names).
// It prints one JSON line, {ticket, project, revision, state, checks, verified}: names only, never a note's, the ticket's or
// a receipt's other words. Anything missing, ambiguous or unreadable prints one plain reason and exit 1. It writes nothing
// (its transaction is read only) and makes no login. The baseline checks a lead's completion check adds (acceptance and
// tests), and which names it knows, are that script's own, checked there.
public static partial class DispatchCompletion
{
    public const string Checks = "Completion checks v1:", Verified = "Verified checks v1:", Failed = "Failed checks v1:";

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$")] private static partial Regex Name();
    [GeneratedRegex(@"^\[Update [^\]]{1,32}\]:\s*")] private static partial Regex Update();
    [GeneratedRegex("\r?\n")] private static partial Regex Lines();

    static readonly DispatchPolicy.SlotWords Principles = new("the core principles slot", "The core Principles note", "the completion policy");
    static readonly DispatchPolicy.SlotWords Decisions = new("the project's decisions slot", "The project's Decisions note", "its completion policy");

    public static async Task<JsonObject> Read(NpgsqlDataSource db, string id, CancellationToken ct)
    {
        if (!Guid.TryParseExact(id, "D", out var ticket)) throw new ConnectorRefused("Name the ticket by its id.");
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await Database.Execute(c, tx, "SET TRANSACTION READ ONLY", ct);
        var principal = await DispatchPolicy.Login(c, tx, "the ticket", ct);

        // The ticket, as dispatch's login reads it: the household's shared work item, its project the household's.
        (int Revision, string Content, string State, string Status, bool Held, string Validity, Guid? Project, string? Slug, string? Owner, bool ProjectHeld)? found = null;
        await using (var cmd = Database.Command(c, tx, $"""
            SELECT m.revision,m.content,w.state,m.status,m.hold IS NOT NULL,memory_validity_state(m.id),p.id,p.slug,p.subject_id,coalesce(p.held,false)
            FROM memories m JOIN resources r ON r.id=m.id AND r.provider='memory' AND r.relationship_snapshot IS NULL AND r.external_id=m.id::text
            JOIN memory_work w ON w.memory_id=m.id
            LEFT JOIN memory_projects p ON p.id=m.project_id
            WHERE m.id=@id AND m.subject_id=@subject AND m.scope='shared'
              AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id) AND {Database.Visible("r")}
            """, ("principal", principal), ("id", ticket), ("subject", RhythmConfig.Household)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            if (await r.ReadAsync(ct))
                found = (r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetBoolean(4), r.GetString(5),
                    r.IsDBNull(6) ? null : r.GetGuid(6), r.IsDBNull(7) ? null : r.GetString(7), r.IsDBNull(8) ? null : r.GetString(8), r.GetBoolean(9));
        if (found is not { } t) throw new ConnectorRefused("No shared work item by that id.");
        if (t.Held) throw new ConnectorRefused("The ticket is held for review.");
        if (t.Status == "deprecated") throw new ConnectorRefused("The ticket is marked wrong.");
        if (t.Validity != "current") throw new ConnectorRefused("The ticket is not current.");
        if (t.Project is not { } project || t.Slug is null) throw new ConnectorRefused("The ticket has no project.");
        if (t.Owner != RhythmConfig.Household) throw new ConnectorRefused("The ticket's project is not the household's.");
        if (t.ProjectHeld) throw new ConnectorRefused("The ticket's project is held for review.");

        var principles = await DispatchPolicy.SlotNote(c, tx, principal, CapsuleSlots.Core, null, "principles", Principles, ct);
        var decisions = await DispatchPolicy.SlotNote(c, tx, principal, CapsuleSlots.Project, project, "decisions", Decisions, ct);

        // Its standing verification: the newest since its newest closing report (a rework's closing report voids an older one).
        var evidenced = new List<string>();
        await using (var cmd = Database.Command(c, tx, """
            SELECT e.key FROM (SELECT v.detail FROM work_receipts v WHERE v.ticket=@id AND v.kind='receipt' AND v.outcome_kind='verified'
              AND v.sequence>coalesce((SELECT max(k.sequence) FROM work_receipts k WHERE k.ticket=@id AND k.kind='closing'),0)
              ORDER BY v.sequence DESC LIMIT 1) s
            CROSS JOIN LATERAL jsonb_each(CASE WHEN jsonb_typeof(s.detail->'checks')='object' THEN s.detail->'checks' ELSE '{}'::jsonb END) e
            WHERE jsonb_typeof(e.value)='string' AND btrim(e.value#>>'{}')<>''
            ORDER BY e.key
            """, ("id", ticket)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) evidenced.Add(r.GetString(0));
        await tx.CommitAsync(ct);

        var checks = new List<string>();
        foreach (var (text, where) in new[] { (principles?.Content, "The core Principles note"), (decisions?.Content, "The project's Decisions note"), (t.Content, "The ticket") })
            if (text is not null)
                foreach (var name in Required(text, where)) if (!checks.Contains(name)) checks.Add(name);
        // A verification's names that are not a check's name can be no check's evidence, and are left out.
        var verified = Standing(t.Content).Concat(evidenced.Where(n => Name().IsMatch(n))).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        return new JsonObject
        {
            ["ticket"] = ticket.ToString("D"), ["project"] = t.Slug, ["revision"] = t.Revision, ["state"] = t.State,
            ["checks"] = new JsonArray([.. checks.Select(v => (JsonNode)v)]),
            ["verified"] = new JsonArray([.. verified.Select(v => (JsonNode)v)]),
        };
    }

    // The names a text's "Completion checks v1:" lines ask for, in order, once each: each line with an "[Update ..]:"
    // prefix taken off, its comma-separated values trimmed, each a lower-case name, or the whole read refused in words that
    // never repeat the text's.
    public static IReadOnlyList<string> Required(string text, string where = "The ticket")
    {
        var names = new List<string>();
        foreach (var line in Unprefixed(text).Where(l => l.StartsWith(Checks, StringComparison.Ordinal)))
            foreach (var name in Names(line[Checks.Length..], where)) if (!names.Contains(name)) names.Add(name);
        return names;
    }

    // The names a ticket's own lines leave verified, read as the completion check has read them: each "Verified checks v1:
    // <names> | <evidence>" line (evidence after the bar, else the line is passed over) sets its names, and each later
    // "Failed checks v1: <names> | <failure>" takes them back until a newer verified line.
    public static IReadOnlyList<string> Standing(string text)
    {
        var verified = new List<string>();
        foreach (var line in Unprefixed(text))
        {
            var failed = line.StartsWith(Failed, StringComparison.Ordinal);
            if (!failed && !line.StartsWith(Verified, StringComparison.Ordinal)) continue;
            var cut = line.IndexOf('|');
            if (cut < 0 || line[(cut + 1)..].Trim().Length == 0) continue;
            foreach (var name in Names(line[(failed ? Failed : Verified).Length..cut], "The ticket"))
            {
                verified.Remove(name);
                if (!failed) verified.Add(name);
            }
        }
        return verified;
    }

    static IEnumerable<string> Unprefixed(string text) => Lines().Split(text).Select(l => Update().Replace(l, ""));

    static IEnumerable<string> Names(string values, string where)
    {
        var names = values.Split(',').Select(v => v.Trim()).ToList();
        if (names.Any(v => !Name().IsMatch(v))) throw new ConnectorRefused($"{where} names a completion check that is not recognized.");
        return names;
    }
}
