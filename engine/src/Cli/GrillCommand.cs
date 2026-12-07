using Npgsql;

namespace Knowledge.Cli;

// `rhythm grill` (docs/dev/grill.md; migration 130): the operator's view and change of the grill's instructions, the words
// every grill reads (the grill tool, and Projects' Grill it through its prompt). show prints the words in force and where
// they come from; set --file puts a file's words in force and default puts the shipped default back, each with an optional
// reason, and the next grill reads them, with no release; history lists the changes, newest first. No AI client changes
// them: they are instructions every chat follows, so they are the operator's, like the dispatch settings. Only with
// memory.grill on beside memory.tools: off, absent or empty, it answers as a command the engine does not know, before it
// reads its arguments, and help is the list it was.
public static class GrillCommand
{
    public const string Name = "grill", OperatorName = "grill-operator";
    public const string Usage = "grill show | grill set --file <file> [--reason <words>] | grill default [--reason <words>] | grill history [--limit <1-100>]";
    const long MaxFileBytes = 256 * 1024;

    public static bool Offered(RhythmConfig config) => MemorySettings.GrillOn(config);

    public static async Task<int> Run(string[] args, TextWriter o, NpgsqlDataSource? store = null, RhythmConfig? config = null, CancellationToken ct = default)
    {
        if (!Offered(MemoryCommands.Settings(config))) throw new ArgumentException(MemoryCommands.UnknownCommand);
        var verb = args.FirstOrDefault();
        string? file = null, reason = null;
        var limit = 20;
        for (var i = 1; i < args.Length; i++)
            switch (args[i])
            {
                case "--file" when verb == "set" && i + 1 < args.Length && file is null: file = args[++i]; break;
                case "--reason" when verb is "set" or "default" && i + 1 < args.Length && reason is null: reason = args[++i]; break;
                case "--limit" when verb == "history" && i + 1 < args.Length && int.TryParse(args[i + 1], out var n) && n is >= 1 and <= 100:
                    limit = n; i++; break;
                default: throw new ArgumentException(Usage);
            }
        await using var own = store is null ? NpgsqlDataSource.Create(Engine.EngineConnection()) : null;
        var source = store ?? own!;
        var grill = new GrillInstructions(source);
        switch (verb)
        {
            case "show":
            {
                var words = await grill.Current(ct);
                o.WriteLine($"The grill's instructions in force: {Where(words)}, {words.Words.Length} characters.");
                o.WriteLine();
                o.WriteLine(words.Words);
                return 0;
            }
            case "set" when file is not null:
            {
                var path = Path.GetFullPath(file);
                if (!File.Exists(path)) throw new ArgumentException($"No file at {file}.");
                if (new FileInfo(path).Length > MaxFileBytes) throw new ArgumentException($"{file} is longer than the grill's instructions can be ({GrillText.MaxChars} characters).");
                var set = await grill.Set(await new Principals(source).System(OperatorName, ct), await File.ReadAllTextAsync(path, ct), reason, ct);
                o.WriteLine($"The grill's instructions are now revision {set.Revision}, {set.Words.Length} characters; the next grill reads them.");
                return 0;
            }
            case "default" when file is null:
            {
                var set = await grill.Set(await new Principals(source).System(OperatorName, ct), null, reason, ct);
                o.WriteLine($"The grill's instructions are the shipped default again (revision {set.Revision}); the next grill reads them.");
                return 0;
            }
            case "history" when args.Length is 1 or 3:
            {
                var changes = await grill.History(limit, ct);
                if (changes.Count == 0) { o.WriteLine("No change yet: the shipped default is in force."); return 0; }
                foreach (var c in changes)
                    o.WriteLine($"{c.Revision}  {c.ChangedAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC  "
                        + (c.Default ? "the shipped default" : $"{c.Chars} characters") + (c.Reason is null ? "" : $"  {c.Reason}"));
                return 0;
            }
            default: throw new ArgumentException(Usage);
        }
    }

    static string Where(GrillWords words) => words.Revision is null ? "the shipped default (no change stored)"
        : words.Default ? $"the shipped default, put back at revision {words.Revision}"
        : $"revision {words.Revision}, stored {words.ChangedAt!.Value.UtcDateTime:yyyy-MM-dd HH:mm} UTC" + (words.Reason is null ? "" : $" ({words.Reason})");
}
