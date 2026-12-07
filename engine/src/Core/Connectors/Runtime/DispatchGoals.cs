using System.Text;
using System.Text.Json.Nodes;
using Npgsql;

namespace Knowledge.Connectors;

// Goals (docs/dev/dispatch.md, Goals; migration 134). A goal is a milestone with two to five done-lines, and one Good to go
// on it covers its pieces: the listed ones are approved with it, and its lead writes the rest (dispatch_handoff op file
// with goal and done_line), each with an approval of its own (source goal) that names the goal. Admission hands a piece
// to its goal's lead. What a lead is told of a goal is Rhythm's own words and numbers, never a ticket's words; the Hard
// rules of its project's charter ride word for word in its brief and in every wake to it, read from the charter the
// capsule serves (charter_hard_rules), never from a lead's summary.
public sealed partial class DispatchStore
{
    // The Hard rules of a project's charter, word for word, or null when it has none (no charter served, or no such section).
    public async Task<string?> HardRules(Guid project, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return (string?)(await Rows(db, "SELECT charter_hard_rules(@p) AS rules", ct, ("p", project)))[0]!["rules"];
    }

    // The standing rules for agents, word for word as the Family core capsule serves them (migration 145's standing_rules),
    // or null when there are none. They are every project's, so a lead's brief and its wakes carry them beside the Hard rules.
    public async Task<string?> StandingWords(CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return (string?)(await Rows(db, "SELECT standing_rules() AS rules", ct))[0]!["rules"];
    }

    // The Ask me when lines of a project's charter, word for word, or null when it has none: the same charter the capsule
    // serves and charter_hard_rules reads (migration 134), read here by its section rule (Dispatcher.CharterSection).
    public async Task<string?> AskMe(Guid project, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return Dispatcher.CharterSection((string?)(await Rows(db, """
            SELECT CASE WHEN count(*)=1 THEN min(m.content) END AS words
            FROM memories m JOIN memory_projects p ON p.id=m.project_id AND p.subject_id=m.subject_id
            JOIN resources r ON r.id=m.id AND r.provider='memory' AND r.relationship_snapshot IS NULL AND r.external_id=m.id::text
            WHERE m.project_id=@p AND m.capsule='project' AND m.capsule_slot='charter' AND m.status='canonical' AND m.scope='shared'
              AND m.hold IS NULL AND (m.valid_until IS NULL OR m.valid_until>now()) AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id)
            """, ct, ("p", project)))[0]!["words"], "ask me when");
    }

    // Of these tickets, the goals, each with how many done-lines it has.
    public async Task<IReadOnlyDictionary<Guid, int>> Goals(IReadOnlyCollection<Guid> tickets, CancellationToken ct)
    {
        var found = new Dictionary<Guid, int>();
        if (tickets.Count == 0) return found;
        await using var db = await source.OpenConnectionAsync(ct);
        foreach (var row in (await Rows(db, """
            SELECT m.id,cardinality(work_done_lines(m.content)) AS lines FROM memories m JOIN memory_work w ON w.memory_id=m.id
            WHERE m.id=ANY(@t) AND work_goal(w.work_type,m.tags,m.content)
            """, ct, ("t", tickets.ToArray()))).OfType<JsonObject>())
            found[(Guid)row["id"]!] = (int)row["lines"]!;
        return found;
    }

    // The lead a goal's approval in force is handed to, while that lead is open; else null.
    internal static async Task<Guid?> GoalLead(NpgsqlConnection db, Guid goal, CancellationToken ct) =>
        (await Rows(db, """
            SELECT a.lead FROM work_approvals a JOIN memories m ON m.id=a.ticket AND m.project_id=a.project_id
            JOIN dispatch_leads l ON l.id=a.lead AND l.state<>'closed' WHERE a.ticket=@g AND a.withdrawn_at IS NULL AND a.given_back_at IS NULL
            """, ct, ("g", goal))).FirstOrDefault()?["lead"] is { } lead ? (Guid)lead : null;
}

public sealed partial class Dispatcher
{
    // Hard rules longer than this are not carried in a brief or a wake (which hold MaxBrief characters in all): the lead is
    // pointed to the capsule instead, so what it is given is always the whole section, never part of it.
    public const int MaxHardRules = 4000;

    public const string GoalInstructions =
        "A goal is a milestone with done-lines, approved as a whole: one Good to go covers its pieces. The pieces it lists come to you approved, each with an approval of its own that names the goal. " +
        "Write the pieces it still needs yourself with dispatch_handoff op file (project, lead, goal, done_line: the number of the done-line the piece serves, work_type, content): each comes back approved, to work like any ticket. " +
        "A piece that one of the charter's Ask me when lines covers carries the owner-decision tag: it waits for the owner's Good to go while you go on with the rest. " +
        "A piece that serves none of the done-lines is not started: file it without done_line and it waits for the owner under Filed by agents. A bug in the goal's own work is rework on its piece, or a new piece naming the done-line it blocks. " +
        "Outside an approved goal you write no pieces: file only a real problem, as above. " +
        "Rhythm's fresh checker looks at each goal twice, a session of its own that changes nothing: ask for look 1 with dispatch_handoff op look (project, lead, goal, look 1) once you have written its pieces, as none of them starts before it is in, and look 2 (look 2) once every piece is finished. " +
        "What it finds for you comes as a notice (fix it, or dispute it with op dispute: finding, reason, and the owner decides); what is the owner's goes under Needs you, and Rhythm tells you when it is answered. " +
        "Claim a goal yourself only when Rhythm tells you its second look has passed (a goal approved before the checker: when its pieces are finished, after checking its done-lines yourself), then send its closing report and verify it as you verify a piece; it stays at Review for the owner. " +
        "If the owner stops a goal, its pieces not started are withdrawn: stop those, and finish the started ones.";

    // One section of a charter, word for word, by the rule charter_hard_rules_of (migration 134) reads its Hard rules with:
    // the lines after the section's heading (# heading, bold, or "Name:" with the rest of that line as its first line), up to
    // the next of the six section headings or any other # heading, with the blank lines at either end left out. Null when
    // it has none. section: one of the six names, in lower case.
    public static string? CharterSection(string? words, string section)
    {
        var inside = false;
        var kept = new List<string>();
        foreach (var line in (words ?? "").Replace("\r", "").Split('\n'))
        {
            var h = SectionHeading().Match(line) is { Success: true } a ? a : SectionBold().Match(line) is { Success: true } b ? b
                : SectionColon().Match(line) is { Success: true } c ? c : null;
            if (h is not null)
            {
                if (inside) break;
                if (Same(h.Groups[1].Value, section))
                {
                    inside = true;
                    if (h.Groups[2].Value.Trim().Length > 0) kept.Add(h.Groups[2].Value.TrimEnd(' '));
                }
                continue;
            }
            if (!inside) continue;
            if (AnyHeading().IsMatch(line)) break;
            kept.Add(line.TrimEnd(' '));
        }
        var found = string.Join('\n', kept).Trim('\n');
        return found.Length == 0 ? null : found;
        // A name and its singular or plural are one section, as the SQL's lower(h[1]) IN (...) takes them.
        static bool Same(string name, string section) => name.ToLowerInvariant() switch
        {
            var n when n == section => true,
            "hard rule" => section == "hard rules",
            "goal" => section == "goals",
            "non-goal" => section == "non-goals",
            "tie-breaker" => section == "tie-breakers",
            _ => false,
        };
    }

    const string SectionNames = "(vision|goals?|non-goals?|hard rules?|tie-breakers?|ask me when)";
    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*#{1,6}\s*(?:\*\*|__)?\s*" + SectionNames + @"\s*(?:\*\*|__)?\s*:?\s*(?:\*\*|__)?\s*()$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex SectionHeading();
    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*(?:[-*+]\s+)?(?:\*\*|__)\s*" + SectionNames + @"\s*:?\s*(?:\*\*|__)\s*:?\s*(.*)$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex SectionBold();
    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*(?:[-*+]\s+)?" + SectionNames + @"\s*:\s*(.*)$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex SectionColon();
    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*#{1,6}\s")]
    private static partial System.Text.RegularExpressions.Regex AnyHeading();

    // The charter's Hard rules as a brief or a wake carries them: Rhythm's copy, whole, between two marks.
    public static string RulesBlock(string? rules) => rules switch
    {
        null => "",
        { Length: > MaxHardRules } => "This project's charter sets Hard rules longer than a message here holds: read them in its capsule (get_prompt_capsule, kind project) before you act, and keep each of them in all work you lead.\n",
        _ => "This project's charter sets these Hard rules. They are Rhythm's copy, word for word: keep each of them in all work you lead, and stop a step that would break one. "
             + "Rhythm gives them to each worker with its claim.\n--- Hard rules ---\n" + rules.TrimEnd() + "\n--- end of Hard rules ---\n",
    };

    // The standing rules for agents as a brief or a wake carries them (migration 145): Rhythm's copy, whole, between two
    // marks, right after a charter's Hard rules; words longer than StandingRules.MaxCarried are pointed to instead. The
    // block rides on top of a message's budget (StandingCap), so it never takes from what a brief or a wake held before.
    public static string StandingBlock(string? words) => words switch
    {
        null => "",
        { Length: > StandingRules.MaxCarried } => "The owner sets standing rules for every agent's work, longer than a message here holds: read them in the Family core capsule (get_prompt_capsule, kind core, workspace shared: its agent-rules section) before you act, and keep each of them in all work you lead. Rhythm gives them to each worker with its claim (standing_rules).\n",
        _ => "The owner sets these standing rules for every agent's work, in every project. They are Rhythm's copy, word for word: keep each of them in all work you lead and in every brief you give a worker, whatever else a brief says, and stop a step that would break one. "
             + "Rhythm gives them to each worker with its claim (standing_rules).\n--- Standing rules ---\n" + words.TrimEnd() + "\n--- end of Standing rules ---\n",
    };

    // The longest a brief or a wake carrying these standing rules may be: MaxBrief, and the standing rules' block on top.
    public static int StandingCap(string? words) => T3Runtime.MaxBrief + StandingBlock(words).Length;

    // The goals a lead leads, each with its number of done-lines.
    public static string GoalLines(IReadOnlyDictionary<Guid, int>? goals) => goals is not { Count: > 0 } ? ""
        : "Goals you lead (read each with get; its done-lines are in its words): "
          + string.Join(", ", goals.Take(BriefItems).Select(g => $"{g.Key:D} ({g.Value} done-lines)")) + ".\n";

    // A goal's arrival line: what its Good to go covers, what it waits on now and when to claim it. Never its words.
    internal static string GoalArrival(Guid? grant, int lines, IReadOnlyList<Guid>? waitsOn, bool looked = false) =>
        $"a goal with {lines} done-lines, approved and handed to you (approval {grant?.ToString("D") ?? "none"}): its Good to go covers its pieces. Read it with get. "
        + "Its listed pieces come to you approved, each with an approval of its own; write the pieces it still needs with dispatch_handoff op file (goal, done_line). "
        + (waitsOn is { Count: > 0 } ? $"It waits on its open pieces ({Joined(waitsOn)}): Rhythm tells you when they are finished. " : "")
        + (looked ? "Once you have written every piece, ask the checker for its first look (dispatch_handoff op look, goal, look 1): no piece starts before it is in. "
            + "Once every piece is finished, ask for look 2; claim the goal only when Rhythm tells you that look has passed, to send its closing report and verify it; it then stays at Review for the owner."
            : "Claim it only once every piece is finished, to send its closing report and verify it; it then stays at Review for the owner.");

    // A goal whose pieces are all finished: its lead checks it and hands it to the owner.
    internal static string GoalFinished(Guid grant, string target, bool looked = false) => looked
        ? $"every piece of this goal is finished (approval {grant:D}). Ask the checker for its second look: dispatch_handoff op look (project, lead, goal, look 2). "
          + $"Claim the goal only when Rhythm tells you that look has passed: then claim it with a dispatch label of your own naming target {target} (a goal a person wrote is bound to you first with op assign), "
          + "send its closing report and verify it as you verify a piece; it stays at Review for the owner, who closes it."
        : $"every piece of this goal is finished (approval {grant:D}). Check its done-lines against what was built, then claim it with a dispatch label of your own "
        + $"naming target {target} (a goal a person wrote is bound to you first with op assign, as any such ticket), send its closing report and verify it "
        + "as you verify a piece: it stays at Review for the owner, who closes it. A done-line left unmet is a new piece, filed with its done_line.";
}
