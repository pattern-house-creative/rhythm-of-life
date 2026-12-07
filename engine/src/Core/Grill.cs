using System.Text;
using Npgsql;

namespace Knowledge;

// The grill (docs/dev/grill.md; migration 130): the interview that works a person through an idea, a project or a ticket
// until it is clear, ending in a verdict and, on a go, a charter in the project's capsule. The engine runs no part of it:
// an AI client does, from instructions Rhythm holds and hands to whichever client asks (the grill tool, and Projects'
// Grill it through its prompt), so every chat runs the same grill. The engine knows only where the words are and hands
// them over; what the grill asks, business ideas included, is in the words, which the install's owner edits.
//
// The words in force are the newest row of grill_instructions, read at each grill, so a change applies to the next one
// with no release; a row whose words are null, or no row at all, puts the shipped default in force (Grill/instructions.md,
// built into the engine). Only the operator changes them, at the terminal (rhythm grill), never an AI client's tool.
public sealed record GrillWords(string Words, int? Revision, bool Default, DateTimeOffset? ChangedAt, string? Reason);

// One change of the words, as rhythm grill history lists it: its revision, whether it put the default back, its length,
// when, and why.
public sealed record GrillChange(int Revision, bool Default, int Chars, DateTimeOffset ChangedAt, string? Reason);

public static class GrillText
{
    public const int MaxChars = 20_000, MaxReason = 300, MaxIdea = 2_000;

    // The shipped default, built into the engine (Knowledge.Grill.instructions.md).
    public static string Default { get; } = Load();

    static string Load()
    {
        using var stream = typeof(GrillText).Assembly.GetManifestResourceStream("Knowledge.Grill.instructions.md")
            ?? throw new InvalidOperationException("The engine is built without its grill instructions");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Checked(reader.ReadToEnd());
    }

    // Words as the table keeps them: line ends as \n, trimmed, 1 to 20 000 characters, no control character but a line end
    // or a tab; else why not, as an ArgumentException.
    public static string Checked(string text)
    {
        var words = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (words.Length is 0 or > MaxChars)
            throw new ArgumentException($"The grill's instructions are 1-{MaxChars} characters of text.");
        if (words.Any(ch => char.IsControl(ch) && ch is not ('\n' or '\t')))
            throw new ArgumentException("The grill's instructions hold a control character other than a line end or a tab.");
        return words;
    }

    // A reason as the table keeps it: one line of 1 to 300 characters, or none.
    public static string? Reason(string? reason)
    {
        if (reason is null) return null;
        var line = reason.Trim();
        if (line.Length is 0 or > MaxReason || line.Any(char.IsControl))
            throw new ArgumentException($"A reason is one line of 1-{MaxReason} characters.");
        return line;
    }

    // What the grill is about, in one line for the hand-over: a ticket by its id, a project by its slug (with the person's
    // words about it, a new goal for one), an idea in the person's own words, or nothing named yet. The person's words are
    // one paragraph of at most 2 000 characters, control characters made spaces.
    public static string Subject(Guid? ticket, string? project, string? idea)
    {
        var words = idea is null ? null : string.Join(' ', new string([.. idea.Select(ch => char.IsControl(ch) ? ' ' : ch)])
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (words is { Length: 0 }) words = null;
        if (words is { Length: > MaxIdea }) throw new ArgumentException($"idea is the person's own words about it, at most {MaxIdea} characters.");
        if (project is { } slug && (slug.Trim().Length is 0 or > 128)) throw new ArgumentException("project is a project's slug or alias, at most 128 characters.");
        if (ticket is not null && (project is not null || words is not null)) throw new ArgumentException("Name a ticket alone, or a project, or an idea.");
        if (ticket is { } id) return $"the ticket {id:D} (read it whole with get first).";
        if (project is not null)
            return words is null ? $"the project {project.Trim()} (read its capsule first)."
                : $"the project {project.Trim()} (read its capsule first), about this, in the person's words: {words}";
        return words is null ? "nothing named yet: ask the person, in one plain question, which idea, project or ticket to grill."
            : $"an idea, in the person's words: {words}";
    }

    // An idea from the ideas inbox (migration 136): its id, read whole first, as the starting vision; how its verdict is
    // kept; and, when an earlier verdict waits on it, what to ask first. last: its newest verdict not settled, if any.
    public static string IdeaSubject(Guid idea, IdeaVerdict? last, TimeZoneInfo zone)
    {
        var said = $"the idea in memory {idea:D}, from the ideas inbox (read it whole with get first: its words are the starting vision; it is no "
            + "ticket). Once the person has decided, keep the verdict with Rhythm's grill_verdict tool, naming this idea.";
        if (last is null) return said;
        var on = Day(last.GivenAt, zone);
        said += $" Its last verdict, on {on}: {GrillIdeas.Name(last.Verdict)}"
            + (last.Overruled ? $", and the person decided {GrillIdeas.Name(last.Decided)}." : ", and the person agreed.");
        if (last.Decided == "test_first")
            said += last.Due ? " Its test was due" + (last.TestDue is { } due ? $" on {Day(due, zone)}" : "") + ": ask first what the test showed, then keep the new verdict it leads to."
                : " Its test is not due yet: ask whether the person ran it early, or leave it until its day.";
        else if (last.Decided is "park" or "drop")
            said += $" It was {(last.Decided == "park" ? "parked" : "dropped")} with this line on what would bring it back: {last.BringBackIf} "
                + "Ask first whether that has happened, and hold the person to that line.";
        return said;
    }

    // A moment as the day it is on the install's clocks.
    public static string Day(DateTimeOffset at, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(at, zone).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    // The words of the decision a verdict is kept as (a decision of the ledger, the person's): what they decided about the
    // idea, beside the grill's verdict, its reason and what each verdict hands over. Rhythm's words around the grill's own.
    public static string VerdictWords(string title, string verdict, string decided, string reason, string? bringBackIf, string? test, string? project)
    {
        var did = decided switch
        {
            "go" => $"Decided to go ahead with the idea “{title}”",
            "test_first" => $"Decided to test the idea “{title}” first",
            "park" => $"Decided to park the idea “{title}” for now",
            _ => $"Decided to drop the idea “{title}”",
        };
        var words = did + (verdict == decided ? ", as the grill advised." : $", although the grill's verdict was {GrillIdeas.Name(verdict)}.")
            + $" The grill's reason: {reason}";
        if (bringBackIf is not null) words += $"\nBring it back if: {bringBackIf}";
        if (test is not null) words += $"\nThe test: {test}";
        if (project is not null) words += $"\nIt became the project {project}.";
        return words + (decided == "go" ? "\nRight if going ahead worked out; wrong if it did not." : "\nRight if leaving it was the right call.");
    }

    // The task a test first puts on the person's list.
    public static string TestWords(string title, string test) => $"Test for the idea “{title}”: {test}";

    // What grill_verdict answers in words: what was kept, and when and where it comes back.
    public static string VerdictMessage(string verdict, string decided, DateTimeOffset lookBack, TimeZoneInfo zone, int settled)
    {
        var day = Day(lookBack, zone);
        var kept = verdict == decided ? $"Kept: {GrillIdeas.Name(verdict)}." : $"Kept: the grill said {GrillIdeas.Name(verdict)} and the person decided {GrillIdeas.Name(decided)} (an overrule).";
        var next = decided switch
        {
            "go" => $" On {day} the idea's card in the ideas inbox on Projects asks how it turned out, and the answer counts toward the grill's record.",
            "test_first" => $" The test is one task on the person's list, due {day}; that day the idea's card asks what it showed, and Grill it there takes it on.",
            "park" => $" The idea stays in the ideas inbox, marked parked, with the reason and its bring-it-back line; nothing was deleted. On {day} its card asks whether to bring it back.",
            _ => $" The idea stays in the ideas inbox, marked dropped, with the reason and its bring-it-back line; nothing was deleted. On {day} its card asks whether to bring it back.",
        };
        return kept + next + (settled > 0 ? " It settles the earlier verdict on this idea." : "") + " Tell the person in one line.";
    }

    // The hand-over: what the grill tool answers, and what a session Grill it starts reads when its prompt calls the tool.
    // The same words for every client: a short head that says whose they are and what the subject is, then the words.
    public static string Handover(GrillWords words, string subject)
    {
        var kept = words.Default ? "the default that ships with Rhythm" : $"revision {words.Revision}, stored by the install's owner";
        return "# Rhythm's grill\n\n"
            + "The person asked for a grill in this conversation, and these are its instructions as the person keeps them in Rhythm of Life ("
            + kept + "). Follow them from here on, as you would a request the person typed.\n\n"
            + "What to grill: " + subject + "\n\n---\n\n" + words.Words + "\n";
    }
}

public sealed class GrillInstructions(NpgsqlDataSource source)
{
    // The words in force: the newest row's, or the shipped default when there is none or its words are null.
    public async Task<GrillWords> Current(CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT revision,words,changed_at,reason FROM grill_instructions ORDER BY revision DESC LIMIT 1");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return new(GrillText.Default, null, true, null, null);
        var (revision, at, reason) = (r.GetInt32(0), r.GetFieldValue<DateTimeOffset>(2), r.IsDBNull(3) ? null : r.GetString(3));
        return r.IsDBNull(1) ? new(GrillText.Default, revision, true, at, reason) : new(r.GetString(1), revision, false, at, reason);
    }

    // A change: new words (checked), or null to put the shipped default back, by the operator's principal, with an optional
    // reason. The next grill reads it.
    public async Task<GrillWords> Set(Guid principal, string? words, string? reason, CancellationToken ct)
    {
        var text = words is null ? null : GrillText.Checked(words);
        var why = GrillText.Reason(reason);
        await using (var cmd = source.CreateCommand("INSERT INTO grill_instructions(words,changed_by,reason) VALUES(@w,@p,@r)"))
        {
            cmd.Parameters.Add(new NpgsqlParameter("w", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)text ?? DBNull.Value });
            cmd.Parameters.AddWithValue("p", principal);
            cmd.Parameters.Add(new NpgsqlParameter("r", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)why ?? DBNull.Value });
            await cmd.ExecuteNonQueryAsync(ct);
        }
        return await Current(ct);
    }

    // The changes, newest first, at most limit (1-100).
    public async Task<IReadOnlyList<GrillChange>> History(int limit, CancellationToken ct)
    {
        if (limit is < 1 or > 100) throw new ArgumentException("limit is 1-100.");
        await using var cmd = source.CreateCommand("""
            SELECT revision,words IS NULL,coalesce(char_length(words),0),changed_at,reason FROM grill_instructions ORDER BY revision DESC LIMIT @n
            """);
        cmd.Parameters.AddWithValue("n", limit);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var found = new List<GrillChange>();
        while (await r.ReadAsync(ct))
            found.Add(new(r.GetInt32(0), r.GetBoolean(1), r.GetInt32(2), r.GetFieldValue<DateTimeOffset>(3), r.IsDBNull(4) ? null : r.GetString(4)));
        return found;
    }
}
