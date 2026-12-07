using System.Text.RegularExpressions;

namespace Knowledge;

// The standing rules for agents (migration 145; docs/security.md, The standing rules for agents; docs/dev/dispatch.md,
// Standing rules): the owner's rules for every agent's work, whatever the project, held once in Rhythm as the one canonical
// Family memory in the core capsule's agent-rules slot, and changed only on the owner's word (145's guard: an AI client's
// change through a login not marked as speaking for them is a suggestion the owner applies with one tap). The engine
// gives them word for word, never a summary: with every claim and grant (standing_rules beside a charter's hard_rules), in
// a lead's brief and wakes, and to a supervision review, which may record that work breaks one (finding rule, naming it by
// its heading). The words are sections, each starting with a heading line (# Name); words before the first heading are
// no rule. Nothing here judges what a rule says.
public static partial class StandingRules
{
    // The most a brief or a wake carries whole: longer words are pointed to instead (the core capsule, and each claim),
    // so what a lead is given is always every rule, never part of them.
    public const int MaxCarried = 6000;
    // The longest heading a finding names.
    public const int MaxHeading = 200;

    public sealed record Rule(string Heading, string Words);

    // Each rule in the words, in their order: a heading line (# to ######, then its name) and the lines after it up to the
    // next heading line, with the blank lines at its end left out. Heading is the name as written (Name).
    public static IReadOnlyList<Rule> Sections(string? words)
    {
        var rules = new List<Rule>();
        string? heading = null;
        var kept = new List<string>();
        void Close()
        {
            if (heading is not null) rules.Add(new(heading, string.Join('\n', kept).TrimEnd('\n', ' ')));
        }
        foreach (var line in (words ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (HeadingLine().Match(line) is { Success: true } h && Name(h.Groups[1].Value) is { Length: > 0 } name)
            {
                Close();
                heading = name;
                kept = [line.TrimEnd()];
                continue;
            }
            if (heading is not null) kept.Add(line.TrimEnd());
        }
        Close();
        return rules;
    }

    // One rule by the heading a finding names: compared without case, its # marks, bold marks or a closing colon, and with
    // its spaces made one; null when the words hold no such heading.
    public static Rule? Find(string? words, string? heading)
    {
        var wanted = Key(heading);
        return wanted.Length == 0 ? null : Sections(words).FirstOrDefault(r => Key(r.Heading) == wanted);
    }

    // The headings, each quoted, for a line that lists them.
    public static string Headings(string? words) => string.Join(", ", Sections(words).Select(r => $"\"{r.Heading}\""));

    // A heading's name: its words without the # marks before it, any closing # marks, bold marks around it or a colon
    // after it, with its spaces made one.
    static string Name(string value)
    {
        var name = Spaces().Replace(value.Trim(), " ");
        name = TrailingHashes().Replace(name, "").Trim().TrimEnd(':').Trim();
        if (name.Length > 4 && (name.StartsWith("**", StringComparison.Ordinal) && name.EndsWith("**", StringComparison.Ordinal)
            || name.StartsWith("__", StringComparison.Ordinal) && name.EndsWith("__", StringComparison.Ordinal))) name = name[2..^2].Trim();
        return name.TrimEnd(':').Trim();
    }

    static string Key(string? heading)
    {
        var value = (heading ?? "").Trim();
        if (HeadingLine().Match(value) is { Success: true } h) value = h.Groups[1].Value;
        return Name(value).ToLowerInvariant();
    }

    [GeneratedRegex(@"^\s{0,3}#{1,6}\s+(\S.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex HeadingLine();
    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();
    [GeneratedRegex(@"\s+#+$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingHashes();
}
