using System.Globalization;
using Npgsql;

namespace Knowledge.Cli;

// `rhythm token` and `rhythm person`: the operator's tokens and people, on the host, straight against the database with
// the engine's login (cli/README.md). Like the other install commands they do not read rhythm.yaml, so they work while it
// is broken: revoking every token after a leak must never wait for a settings fix. A token is written once to its file
// and printed nowhere; the database keeps its SHA-256 (Principals).
public static class TokenCommand
{
    public const string TokenUsage =
        "token create <name> [--person <id> | --shared-account] [--out <file>] [--role harness|ingest|reader|work-hook|share-door] [--plugin <name>] [--project <shared collection UUID> | --read-as <harness name>] [--expires-at <UTC timestamp>] | token list | token revoke <name> | token revoke --all | token mark <login> [--client <label>] | token unmark <login>";
    public const string MarkUsage = "token mark <login> [--client <label>]: an AI client's login bound to one person, or a shared account's login for one adult (<token>/<person>)";
    public const string PersonUsage = "person list | person suspend <id> | person unsuspend <id> | person offboard <id>";

    internal static DateTimeOffset Expiry(string? value) =>
        DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) && at > DateTimeOffset.UtcNow ? at
            : throw new ArgumentException("--expires-at takes a future UTC timestamp in yyyy-MM-ddTHH:mm:ssZ format");

    public static async Task<int> Token(DeployFolder deploy, string[] args, TextWriter o, Principals? store = null, CancellationToken ct = default)
    {
        await using var source = store is null ? NpgsqlDataSource.Create(Engine.EngineConnection()) : null;
        var principals = store ?? new Principals(source!);
        string? Option(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        switch (args.FirstOrDefault())
        {
            case "create":
            {
                var role = Option("--role") ?? "harness";
                var readAs = Option("--read-as");
                if (args.Contains("--read-as") && (string.IsNullOrWhiteSpace(readAs) || readAs.StartsWith("--", StringComparison.Ordinal)))
                    throw new ArgumentException("--read-as requires the approved harness credential name");
                Guid? readProject = null;
                if (args.Contains("--project"))
                    readProject = Guid.TryParseExact(Option("--project"), "D", out var project) && project != Guid.Empty ? project
                        : throw new ArgumentException("--project needs the approved shared collection's UUID");
                var plugin = Option("--plugin");
                var person = Option("--person");
                DateTimeOffset? expires = args.Contains("--expires-at") ? Expiry(Option("--expires-at")) : null;
                if (Array.IndexOf(args, "--person") >= 0 && person is null or "" || person?.StartsWith("--", StringComparison.Ordinal) == true)
                    throw new ArgumentException("--person names a person id from people in rhythm.yaml");
                // An ingest token may leave out its name: it is plugin:<plugin> (contracts/README.md 4.1).
                var who = args.Length >= 2 && !args[1].StartsWith("--", StringComparison.Ordinal) && args[1] != "-" ? args[1]
                    : role == "ingest" && plugin is not null ? $"plugin:{plugin}"
                    : throw new ArgumentException(TokenUsage);
                // By default the token goes to the install's secrets folder, where `rhythm up` and the docs look for it.
                // The share container's token is secrets/share-door_token, the file its compose service reads (docs/dev/sharing.md).
                var output = Path.GetFullPath(Option("--out") ?? deploy.Secret(role == "ingest" ? $"plugin_{plugin}_token"
                    : role == "share-door" && who == "share-door" ? "share-door_token" : $"{role}_{who}_token"));
                // --shared-account: the household's one shared AI account, which acts per call for the adult it names (SharedAccount).
                var shared = args.Contains("--shared-account");
                await principals.Create(who, role, plugin, person, output, ct, expires, readProject, readAs, shared);
                // The person reads a harness token to give it to their client; a plugin's container reads its own.
                Owners.Apply(output, Owners.Token(deploy, output));
                if (role == "share-door")
                    o.WriteLine($"Share door token written to {deploy.Shown(output)}; it is shown to no one. Only the share container reads it, and it reads "
                        + "shared dashboards for guests with POST /share, while sharing.enabled is on, and nothing else (docs/dev/sharing.md).");
                else if (role == "work-hook")
                    o.WriteLine($"Work hook token for {who} ({(person is null ? "household view" : $"reads as {person}")}) written to {deploy.Shown(output)}; it is shown to no one. "
                        + "It reads one project's open lane and one session's own claims with POST /work-hook, and nothing else (harness/hooks/work-hooks.md).");
                else if (shared)
                    o.WriteLine($"Shared-account token for {who} written to {deploy.Shown(output)}; it is shown to no one. Each call acts for the adult "
                        + "it names (speaker), the owner when it names none: that adult's Private and the Household. A convenience, not protection "
                        + "(docs/security.md, The shared AI account).");
                else
                    o.WriteLine($"Token for {who} ({role}{(person is null ? role == "harness" ? ", household view" : "" : $", speaks for {person}")}) "
                        + $"written to {deploy.Shown(output)}; it is shown to no one.");
                return 0;
            }
            case "list":
                foreach (var t in await principals.List(ct))
                    o.WriteLine($"{t.Name}\t{t.Role}\t{Who(t)}\t{t.Created:yyyy-MM-dd}\tid={t.Id}"
                        + $"\tlast-used={Stamp(t.LastUsedAt, "unknown")}\texpires={Stamp(t.ExpiresAt, "never")}"
                        + (t.ExpiresAt <= DateTimeOffset.UtcNow ? " (expired: refused)" : ""));
                // The logins marked as speaking for their person (migration 132), only when there are any, so an install
                // that marked none lists what it listed.
                foreach (var m in await principals.Marks(ct))
                    o.WriteLine($"marked\t{m.Name}\tspeaks for {m.Person}\t{(m.Client is null ? "any client label" : $"client label {m.Client} only")}\tsince={Stamp(m.At, "")}");
                return 0;
            // A login marked as speaking for its person in a conversation (migration 132): its change of a project's charter
            // lands, and its grill sets a project's ship rule and permission mode (docs/security.md, A project's charter).
            case "mark" when args.Length is 2 or 4 && !args[1].StartsWith("--", StringComparison.Ordinal):
            {
                if (args.Length == 4 && args[2] != "--client") throw new ArgumentException(MarkUsage);
                var mark = await principals.SetMark(args[1], args.Length == 4 ? args[3] : null, ct);
                o.WriteLine($"Marked {mark.Name} as speaking for {mark.Person}"
                    + (mark.Client is null ? "" : $", for calls whose client label is {mark.Client}")
                    + ". Its change of a project's charter now lands, with a notice under Needs you and Undo, and its grill may set a project's ship rule and permission mode. "
                    + "Every AI client using this login is believed: a client's label is its own word (docs/security.md, A project's charter). ./rhythm token unmark "
                    + $"{mark.Name} takes it off.");
                return 0;
            }
            case "mark": throw new ArgumentException(MarkUsage);
            case "unmark" when args.Length == 2:
                o.WriteLine(await principals.Unmark(args[1], ct) == 1
                    ? $"Unmarked {args[1]}: its change of a project's charter is a suggestion again."
                    : $"{args[1]} was not marked.");
                return 0;
            case "revoke" when args.Length == 2 && args[1] == "--all":
            {
                // Capture and work-hook tokens are named only on an install that has some, so one that never made either says what it said.
                var capture = await principals.AnyCapture(ct);
                var hook = await principals.AnyWorkHook(ct);
                var door = await principals.AnyShareDoor(ct);
                var revoked = await principals.RevokeAll(ct);
                string[] kinds = ["harness", "reader", "plugin", .. capture ? ["capture"] : Array.Empty<string>(), .. hook ? ["work-hook"] : Array.Empty<string>(),
                    .. door ? ["share-door"] : Array.Empty<string>()];
                o.WriteLine($"Revoked {revoked} token(s): every {string.Join(", ", kinds[..^1])} and {kinds[^1]} token and every viewer credential. Nothing turns them on again.");
                o.WriteLine("Make new ones with ./rhythm token create <name> (delete the old token files first: a file is never overwritten)"
                    + (capture ? "; capture tokens with ./rhythm capture connect <name>, which keeps that connection's mirrors." : ".")
                    + (door ? " Guests read no share until the share container has a new token (./rhythm token create share-door --role share-door, then restart it)." : ""));
                o.WriteLine($"The app's own token ({deploy.Shown(deploy.Secret("app_token"))}) is not one of them: the engine takes it from its file. "
                    + "If it leaked too, replace that file with a new random token of 32 to 512 characters, then ./rhythm up.");
                return 0;
            }
            case "revoke":
                if (args.Length != 2 || args[1].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException("token revoke <name> | token revoke --all");
                o.WriteLine($"Revoked {await principals.Revoke(args[1], ct)} token(s).");
                return 0;
            default: throw new ArgumentException(TokenUsage);
        }
    }

    static string Stamp(DateTimeOffset? at, string missing) =>
        at?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) ?? missing;

    // Whom a listed token speaks for: its person, the household view (no person: once scopes are on it reads Family and
    // DEMO only, docs/dev/memory.md section 3) or its plugin; and why it is refused when its person is not current.
    static string Who(Principals.Token t) => (t.Person, t.Role) switch
    {
        ({ } person, _) when t.PersonStatus == "current" && !t.Lapsed => person,
        // A viewer session past its 30 days: refused at the door; viewer list or invite disables it.
        ({ } person, _) when t.PersonStatus == "current" => $"{person} (lapsed: refused)",
        ({ } person, _) => $"{person} ({t.PersonStatus}: refused)",
        (null, "ingest") => $"plugin {t.Plugin}",
        (null, "capture") => "writes into Family",
        (null, "work-hook") => "reads work briefs",
        (null, "share-door") => "reads shared dashboards for guests",
        (null, "reader") when t.ReadAs is { } original => $"reads as {original}",
        (null, "reader") => t.ReadProject is { } project ? $"reads collection {project:D}" : "read source removed",
        _ => "household view",
    };

    public static async Task<int> Person(string[] args, TextWriter o, Principals? store = null, CancellationToken ct = default)
    {
        await using var source = store is null ? NpgsqlDataSource.Create(Engine.EngineConnection()) : null;
        var principals = store ?? new Principals(source!);
        var id = args.Length == 2 ? args[1] : null;
        switch (args.FirstOrDefault())
        {
            case "list" when args.Length == 1:
            {
                // An offboarding (SB-P7-13) adds a column to its own person's line only: every other line is as it was.
                var offboarded = await principals.Offboardings.All(ct);
                foreach (var (person, status, family, tokens) in await principals.People(ct))
                    o.WriteLine($"{person}\t{status}\t{family switch { "admin" => "Family admin", "member" => "Family member", _ => "not in Family" }}\t{tokens} token(s)"
                        + offboarded.GetValueOrDefault(person) switch
                        {
                            null => "",
                            { FinishedAt: { } done } => $"\toffboarded {done:yyyy-MM-dd}",
                            { } going when status == "current" => $"\toffboarding since {going.StartedAt:yyyy-MM-dd}, waiting while they are current",
                            // Brought back and suspended or former again since: it waits for the operator all the same.
                            { ReturnedAt: not null } going => $"\toffboarding since {going.StartedAt:yyyy-MM-dd}, waiting since they were brought back",
                            { } going => $"\toffboarding since {going.StartedAt:yyyy-MM-dd}",
                        });
                return 0;
            }
            case "suspend" when id is not null:
            {
                var (was, tokens) = await principals.Suspend(id, ct);
                if (was == "former")
                {
                    // Someone taken out of people stays former: a suspension would let unsuspend make them current again.
                    o.WriteLine($"{id} is no longer in people (rhythm.yaml), so they stay former; {tokens} token(s) bound to them disabled.");
                    return 0;
                }
                o.WriteLine(was == "current" ? $"Suspended {id}: {tokens} token(s) disabled." : $"{id} was already suspended; {tokens} more token(s) disabled.");
                o.WriteLine($"Their records stay, and with memory scopes on nobody reads them meanwhile. ./rhythm person unsuspend {id} lifts it; "
                    + "their old tokens stay disabled.");
                // Brought back part way through an offboarding (SB-P7-13): a suspension does not take it up again.
                if ((await principals.Offboardings.All(ct)).GetValueOrDefault(id) is { FinishedAt: null, ReturnedAt: not null })
                    o.WriteLine($"{id}'s offboarding still waits, since they were brought back: ./rhythm person offboard {id} goes on with it, "
                        + "after showing what it does and asking again.");
                return 0;
            }
            case "unsuspend" when id is not null:
            {
                var lifted = await principals.Unsuspend(id, ct);
                o.WriteLine(lifted switch
                {
                    "current" => $"{id} is no longer suspended. Their old tokens stay disabled: ./rhythm token create <name> --person {id} makes a new one.",
                    // Taken out of people while suspended: lifting it never makes them current while they are not listed.
                    "former" => $"{id} is no longer suspended, but the engine's last start did not find them in people (rhythm.yaml), so they are "
                        + "former: no token can be made for them. List them in people and run ./rhythm up first; their old tokens stay disabled.",
                    _ => $"{id} was not suspended.",
                });
                // Brought back part way through an offboarding (SB-P7-13): it waits from now on, even once they are suspended
                // again, until the operator runs it again (072's returned_at).
                var offboarding = lifted == "current" ? (await principals.Offboardings.All(ct)).GetValueOrDefault(id) : null;
                if (offboarding is { FinishedAt: null } going)
                    o.WriteLine($"{id}'s offboarding, started {going.StartedAt:yyyy-MM-dd}, waits while they are current and after, even if they "
                        + $"are suspended again: what it moved to the trash stays there for the trash's retention, from where {id} restores "
                        + $"what they want with a new token; ./rhythm person offboard {id} goes on with it, after showing what it does and asking again.");
                // An offboarding, under way or finished, ended their Family membership and source shares, and lifting the
                // suspension gives back neither; nor does the first start with memory scopes on, which leaves anyone
                // offboarded out of Family. Said only while they are still out of Family.
                if (offboarding is not null && (await principals.People(ct)).FirstOrDefault(x => x.Id == id) is { Family: null })
                    o.WriteLine($"{id} is out of Family since their offboarding, and nothing puts them back, the first start with memory scopes on "
                        + $"included, until ./rhythm family add {id}; the source shares it ended stay ended until ./rhythm share add {id} <provider> "
                        + "(./rhythm share list shows what is shared now).");
                return 0;
            }
            default: throw new ArgumentException(PersonUsage);
        }
    }
}
