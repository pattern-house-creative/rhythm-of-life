using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Relationships;
using Npgsql;

namespace Knowledge.Cli;

// Two Projects dashboards made one (docs/dev/agent-team.md, One Projects dashboard; harness/starter-workspace.md). An
// install that has two, the board dispatch uses and a second the starter installed, keeps the first:
//
//   starter projects consolidate <Projects id> <duplicate id> [--dry-run] [--replace] [--retire]
//
// in one transaction under the starter's lock: starter version ProjectsVersion goes over the Projects board (--replace
// over a page changed since the starter installed it; its versions kept), the duplicate's receipts are renamed
// starter.projects-merged.<n>.<id> so no install finds it as Projects again, and what names the duplicate moves to
// Projects: the corner cards, the screens' Home, the Sky's pins and other dashboards' cards. Its shares stay where they
// are (a share is its owner's to make) and are counted; dispatch is never changed here, only named. --retire saves the
// duplicate's next version as a notice that links to Projects (no writes, so Allow edits covers nothing; one inert feed,
// since a version reads at least one), refused while a guest share of it is open. Nothing is deleted; `starter projects
// unmerge <duplicate id>` restores the version before the notice and the receipts. --dry-run does all of it, prints it
// and rolls it back. A second run changes nothing it changed before.
public static partial class StarterWorkspace
{
    // The notice's note, which unmerge finds it by.
    const string NoticeNote = "Merged into Projects (";
    // The notice's one feed: memories with a tag no install gives, so it reads nothing, and the notice never shows it.
    const string InertTag = "rhythm-merged-notice";

    internal static async Task Consolidate(NpgsqlDataSource db, RhythmConfig config, Guid canonical, Guid duplicate, bool replace, bool retire, bool dry,
        TextWriter output, CancellationToken ct, RelationshipHost? map = null)
    {
        if (canonical == duplicate) throw new ArgumentException("Name two dashboards: the Projects board to keep, then the duplicate.");
        await using var s = await Locked.Open(db, config, map, ct);
        var lines = new List<string>();
        var titles = new Dictionary<Guid, string>();
        foreach (var id in new[] { canonical, duplicate })
            titles[id] = await s.Query("""
                SELECT v.title FROM dashboards d
                JOIN LATERAL (SELECT title FROM dashboard_versions WHERE dashboard_id=d.id ORDER BY version DESC LIMIT 1) v ON true
                WHERE d.id=@d AND d.subject_id='household' AND NOT d.test
                """, ("d", id)) as string ?? throw new ArgumentException($"No shared dashboard has the id {id:D}.");

        // Dispatch: named, never changed here. The board it uses must be the one kept, taking the write the template sends.
        foreach (var row in await s.Rows("SELECT k.connection_id::text,k.board,k.grant_writes FROM dispatch_settings k ORDER BY 1"))
        {
            var (connection, board, writes) = ((string)row[0]!, row[1] as Guid?, (string[])row[2]!);
            var configure = $"with dispatch off, rhythm dispatch configure --connection {connection} --board {canonical:D} --writes "
                + string.Join(",", writes.Prepend("setDispatch").Distinct());
            if (board == duplicate || board is { } other && other != canonical)
                throw new ArgumentException($"Dispatch takes Good to go from {board:D}, not {canonical:D}: {configure}; then run this again");
            if (board == canonical && !writes.Contains("setDispatch"))
                throw new ArgumentException($"Dispatch takes Good to go from Projects' {string.Join(", ", writes)} write, and starter version {ProjectsVersion} "
                    + $"sends setDispatch: {configure}; then run this again");
        }

        // Projects at this release's starter version.
        if (await Received(s, canonical))
            lines.Add($"Projects \"{titles[canonical]}\" ({canonical:D}) has starter version {ProjectsVersion} already.");
        else
        {
            var (_, kept) = await Over(s, "projects", canonical, replace);
            await Receipt(s, "projects", canonical);
            lines.Add($"Installs starter version {ProjectsVersion} over \"{titles[canonical]}\" ({canonical:D}) as its next version, its earlier versions kept"
                + (kept.Length == 0 ? "." : $", with its own source feed{(kept.Length == 1 ? "" : "s")} {string.Join(", ", kept)}.")
                + " Its declared writes change, so Allow edits on it is off until someone selects it again.");
        }

        // The duplicate's receipts: no install finds it as Projects again.
        var renamed = (await s.Rows("""
            UPDATE install_settings i SET key='starter.projects-merged.'||split_part(i.key,'.',3)||'.'||split_part(i.key,'.',4)
            WHERE split_part(i.key,'.',1)='starter' AND split_part(i.key,'.',2)='projects' AND split_part(i.key,'.',3) ~ '^[0-9]+$'
              AND split_part(i.key,'.',4)=@d AND NOT EXISTS(SELECT 1 FROM install_settings m
                WHERE m.key='starter.projects-merged.'||split_part(i.key,'.',3)||'.'||split_part(i.key,'.',4))
            RETURNING split_part(i.key,'.',3)::int
            """, ("d", duplicate.ToString("D")))).Select(r => (int)r[0]!).Order().ToArray();
        lines.Add(renamed.Length == 0 ? "The duplicate has no Projects receipt left."
            : $"Renames the duplicate's receipt{(renamed.Length == 1 ? "" : "s")} of starter version {string.Join(", ", renamed)} to starter.projects-merged.<version>.{duplicate:D}.");

        // What names the duplicate, moved to Projects.
        var corners = (await s.Rows("UPDATE ambient_cards SET dashboard_id=@c WHERE dashboard_id=@d RETURNING subject_id||' '||corner",
            ("c", canonical), ("d", duplicate))).Select(r => (string)r[0]!).Order(StringComparer.Ordinal).ToArray();
        lines.Add(corners.Length == 0 ? "No corner card shows the duplicate." : $"Moves {corners.Length} corner card{(corners.Length == 1 ? "" : "s")} to Projects: {string.Join(", ", corners)}.");
        var homes = (await s.Rows("""
            UPDATE screens SET settings=jsonb_set(settings,'{home}',jsonb_build_object('dashboard',@c)) WHERE settings->'home'->>'dashboard'=@d RETURNING name
            """, ("c", canonical.ToString("D")), ("d", duplicate.ToString("D")))).Select(r => (string)r[0]!).Order(StringComparer.Ordinal).ToArray();
        lines.Add(homes.Length == 0 ? "No screen has the duplicate as its Home." : $"Moves {homes.Length} screen Home{(homes.Length == 1 ? "" : "s")} to Projects: {string.Join(", ", homes)}.");
        var (keptStar, dupStar) = ($"{CatalogStars.Provider}:dashboard:{canonical:D}", $"{CatalogStars.Provider}:dashboard:{duplicate:D}");
        var twice = (long)(await s.Query("""
            WITH gone AS (DELETE FROM sky_pins p WHERE p.graph_id=@d AND EXISTS(SELECT 1 FROM sky_pins q WHERE q.subject_id=p.subject_id AND q.graph_id=@c) RETURNING 1)
            SELECT count(*) FROM gone
            """, ("c", keptStar), ("d", dupStar)))!;
        var pins = (long)(await s.Query("WITH moved AS (UPDATE sky_pins SET graph_id=@c WHERE graph_id=@d RETURNING 1) SELECT count(*) FROM moved", ("c", keptStar), ("d", dupStar)))!;
        lines.Add(pins + twice == 0 ? "No Sky pin names the duplicate."
            : $"Moves {pins} Sky pin{(pins == 1 ? "" : "s")} to Projects" + (twice == 0 ? "." : $", and takes off {twice} where Projects was pinned already."));
        lines.AddRange(await Cards(s, canonical, duplicate));

        // Shares stay on the duplicate: counted, never moved.
        var guests = (long)(await s.Query("SELECT count(*) FROM dashboard_shares WHERE dashboard_id=@d AND ended_at IS NULL AND ends_at>now()", ("d", duplicate)))!;
        var household = (long)(await s.Query("SELECT count(*) FROM dashboard_household_shares WHERE dashboard_id=@d", ("d", duplicate)))!;
        lines.Add(guests + household == 0 ? "The duplicate has no open share."
            : $"Leaves the duplicate's {guests} open guest share{(guests == 1 ? "" : "s")} and {household} Household share{(household == 1 ? "" : "s")} as they are: "
                + "a share is its owner's to make, so share Projects with whoever should keep reading.");
        lines.Add("Not moved, as each device keeps them: a launcher's or a browser's own Home card that names the duplicate, until someone picks Projects there.");

        if (retire)
        {
            if (guests > 0)
                throw new ArgumentException($"A guest still reads the duplicate through {guests} open share{(guests == 1 ? "" : "s")}: end {(guests == 1 ? "it" : "them")} "
                    + "from its Share menu first, or run this without --retire and leave the duplicate as it is");
            var (number, note, stars) = await NewestOf(s, duplicate);
            if (note.StartsWith(NoticeNote, StringComparison.Ordinal))
                lines.Add($"The duplicate is retired already: its version {number} is the notice.");
            else
            {
                var (readable, _) = await s.Citing(stars, []);
                var notice = Notice(canonical);
                var version = JsonSerializer.Serialize(new { notice.Title, notice.Description, notice.Html, notice.Note,
                    feeds = notice.Feeds.Select(f => f.Normalized()), writes = Array.Empty<DashboardWrite>(), stars = Array.Empty<DashboardStar>() }, DashboardDraft.Json);
                await s.Query("SELECT save_dashboard(@p,@d,NULL,@v::jsonb,@s::text[])", ("p", s.Person), ("d", duplicate), ("v", version), ("s", readable ?? Array.Empty<string>()));
                lines.Add($"Retires the duplicate: its version {number + 1} is a notice, \"{notice.Title}\", that links to Projects. It declares no writes, so Allow "
                    + $"edits covers nothing on it, and stays in the Household; it carries one inert feed, \"{notice.Feeds[0].Name}\" (memories tagged {InertTag}, "
                    + $"limit 1), which reads nothing and is never shown. Undo: rhythm starter projects unmerge {duplicate:D} (restores version {number}).");
            }
        }

        // Read back, in the same transaction.
        lines.Add("Read back: " + await ReadBack(s, canonical, duplicate, retire));
        if (dry) await s.Rollback(); else await s.Commit();
        output.WriteLine(dry ? $"Dry run: nothing is changed. Consolidating \"{titles[duplicate]}\" ({duplicate:D}) into Projects \"{titles[canonical]}\" ({canonical:D}) would do this:"
            : $"Consolidated \"{titles[duplicate]}\" ({duplicate:D}) into Projects \"{titles[canonical]}\" ({canonical:D}):");
        foreach (var line in lines) output.WriteLine("  " + line);
        if (!retire) output.WriteLine($"The duplicate keeps its page. Add --retire to save its notice (undone by rhythm starter projects unmerge {duplicate:D}).");
    }

    // Other dashboards' cards of the duplicate, as each is arranged now: each its newest version's arrangement with the card
    // showing Projects instead (Projects' own card of the duplicate taken off), saved by save_dashboard_layout like any
    // arrangement. One the terminal can't arrange (a person's own, with scopes on) is counted and left.
    static async Task<IEnumerable<string>> Cards(Locked s, Guid canonical, Guid duplicate)
    {
        var card = new JsonArray(new JsonObject { ["kind"] = "card", ["dashboard"] = duplicate.ToString("D") }).ToJsonString();
        var found = await s.Rows("""
            SELECT d.id,v.version,a.layout::text,dashboard_version_stars(d.id,v.version),
              (NOT scopes_on() OR reads_subject(@p,d.subject_id)) AND may_change(@p,d.subject_id,d.created_by)
            FROM dashboards d
            JOIN LATERAL (SELECT version FROM dashboard_versions WHERE dashboard_id=d.id ORDER BY version DESC LIMIT 1) v ON true
            JOIN LATERAL dashboard_layout(d.id,v.version) a ON true
            WHERE d.id<>@d AND a.layout->'parts' @> @card::jsonb ORDER BY d.id
            """, ("p", s.Person), ("d", duplicate), ("card", card));
        var (moved, left) = (0, 0);
        foreach (var row in found)
        {
            var (board, number, layout, stars, mine) = ((Guid)row[0]!, (int)row[1]!, JsonNode.Parse((string)row[2]!)!.AsObject(), (string[]?)row[3] ?? Array.Empty<string>(), (bool)row[4]!);
            var (readable, _) = await s.Citing(stars, []);
            if (!mine || readable is not null && !(bool)(await s.Query("SELECT dashboard_readable(@p,@b,@s::text[])", ("p", s.Person), ("b", board), ("s", readable)))!)
            {
                left++;
                continue;
            }
            var parts = layout["parts"]!.AsArray();
            foreach (var part in parts.ToArray())
                if ((string?)part?["kind"] == "card" && (string?)part["dashboard"] == duplicate.ToString("D"))
                    if (board == canonical) parts.Remove(part); else part!["dashboard"] = canonical.ToString("D");
            await s.Query("SELECT save_dashboard_layout(@p,@b,@v,NULL,@l::jsonb,@n,@s::text[],NULL)", ("p", s.Person), ("b", board), ("v", number),
                ("l", layout.ToJsonString()), ("n", "Its card of a merged Projects shows Projects (starter projects consolidate)."), ("s", readable ?? Array.Empty<string>()));
            moved++;
        }
        return [moved + left == 0 ? "No other dashboard has a card of the duplicate."
            : $"Moves the card{(moved == 1 ? "" : "s")} of the duplicate on {moved} dashboard{(moved == 1 ? "" : "s")} to Projects"
                + (left == 0 ? "." : $", and leaves {left} the terminal can't arrange (a person's own): its owner moves that card.")];
    }

    // A dashboard's newest version: its number, its note and the stars it names.
    static async Task<(int Number, string Note, string[] Stars)> NewestOf(Locked s, Guid board)
    {
        var row = (await s.Rows("""
            SELECT version,note,ARRAY(SELECT x->>'graphId' FROM jsonb_array_elements(stars) x) FROM dashboard_versions
            WHERE dashboard_id=@d ORDER BY version DESC LIMIT 1
            """, ("d", board))).Single();
        return ((int)row[0]!, (string)row[1]!, (string[])row[2]!);
    }

    // The duplicate's notice: a plain page in the starter's own style that says it was merged and opens Projects.
    internal static DashboardDraft Notice(Guid canonical)
    {
        var star = $"{CatalogStars.Provider}:dashboard:{canonical:D}";
        var html = Asset("style.html") + $$"""
            <main class="notice">
              <h1>Merged into Projects</h1>
              <p>This page was a second Projects board. Its work, ideas and settings are on the Projects board now, which is the one to use.</p>
              <p><button id="open" class="primary">Open Projects</button></p>
              <p class="meta">Its earlier versions are kept in this dashboard's history.</p>
            </main>
            <script>
            document.getElementById("open").onclick = () => window.rhythm.openStar({{JsonSerializer.Serialize(star)}});
            </script>
            """;
        var draft = new DashboardDraft("Projects (merged)", "Merged into the Projects board; open it from here.", html,
            [new("none", "memories", null!, Limit: 1, Where: new MemoryWhere(Tag: JsonSerializer.SerializeToElement(new[] { InertTag })))],
            $"{NoticeNote}{canonical:D}) by starter projects consolidate --retire.", []);
        return draft.Problem() is { } problem ? throw new ConfigException("Invalid notice: " + problem) : draft;
    }

    static async Task<string> ReadBack(Locked s, Guid canonical, Guid duplicate, bool retire)
    {
        var (number, note, _) = await NewestOf(s, canonical);
        var (dupNumber, dupNote, _) = await NewestOf(s, duplicate);
        var left = (long)(await s.Query("""
            SELECT (SELECT count(*) FROM ambient_cards WHERE dashboard_id=@d)
              +(SELECT count(*) FROM screens WHERE settings->'home'->>'dashboard'=@ds)
              +(SELECT count(*) FROM sky_pins WHERE graph_id=@dg)
              +(SELECT count(*) FROM install_settings WHERE split_part(key,'.',1)='starter' AND split_part(key,'.',2)='projects' AND split_part(key,'.',4)=@ds)
            """, ("d", duplicate), ("ds", duplicate.ToString("D")), ("dg", $"{CatalogStars.Provider}:dashboard:{duplicate:D}")))!;
        return $"Projects is at version {number} (\"{note}\"), receipt of starter version {ProjectsVersion} "
            + (await Received(s, canonical) ? "present" : "missing") + $"; {left} corner, Home, pin or receipt still names the duplicate"
            + (retire ? $"; the duplicate's newest version is {dupNumber} (\"{dupNote}\")." : ".");
    }

    // The duplicate back as it was before its notice: the version before the notice restored as its next version (its
    // history kept) and its receipts renamed back. What moved to Projects stays there.
    internal static async Task Unmerge(NpgsqlDataSource db, RhythmConfig config, Guid duplicate, bool dry, TextWriter output, CancellationToken ct,
        RelationshipHost? map = null)
    {
        await using var s = await Locked.Open(db, config, map, ct);
        if (await s.Query("SELECT 1 FROM dashboards WHERE id=@d AND subject_id='household'", ("d", duplicate)) is null)
            throw new ArgumentException($"No shared dashboard has the id {duplicate:D}.");
        var lines = new List<string>();
        var (number, note, _) = await NewestOf(s, duplicate);
        if (!note.StartsWith(NoticeNote, StringComparison.Ordinal) || number < 2)
            lines.Add($"Its newest version ({number}) is not the merged notice: no version is restored.");
        else
        {
            var stars = (string[])(await s.Query("SELECT ARRAY(SELECT x->>'graphId' FROM dashboard_versions v,jsonb_array_elements(v.stars) x WHERE v.dashboard_id=@d AND v.version=@n)",
                ("d", duplicate), ("n", number - 1)))!;
            var (readable, _) = await s.Citing(stars, []);
            await s.Query("SELECT save_dashboard(@p,@d,@r,@v::jsonb,@s::text[])", ("p", s.Person), ("d", duplicate), ("r", number - 1),
                ("v", new JsonObject { ["note"] = $"Unmerged: version {number - 1} back, as it was before the merged notice (starter projects unmerge)." }.ToJsonString()),
                ("s", readable ?? Array.Empty<string>()));
            lines.Add($"Restores version {number - 1} as its version {number + 1}, its history kept; Allow edits is as it was before the notice.");
        }
        var back = (await s.Rows("""
            UPDATE install_settings i SET key='starter.projects.'||split_part(i.key,'.',3)||'.'||split_part(i.key,'.',4)
            WHERE split_part(i.key,'.',1)='starter' AND split_part(i.key,'.',2)='projects-merged' AND split_part(i.key,'.',4)=@d
              AND NOT EXISTS(SELECT 1 FROM install_settings m WHERE m.key='starter.projects.'||split_part(i.key,'.',3)||'.'||split_part(i.key,'.',4))
            RETURNING split_part(i.key,'.',3)::int
            """, ("d", duplicate.ToString("D")))).Select(r => (int)r[0]!).Order().ToArray();
        lines.Add(back.Length == 0 ? "No merged receipt of it is left to rename." : $"Renames its receipt{(back.Length == 1 ? "" : "s")} of starter version {string.Join(", ", back)} back.");
        lines.Add("What moved to Projects (corner cards, screen Homes, Sky pins, cards) stays there; dispatch is unchanged.");
        if (dry) await s.Rollback(); else await s.Commit();
        output.WriteLine(dry ? $"Dry run: nothing is changed. Unmerging {duplicate:D} would do this:" : $"Unmerged {duplicate:D}:");
        foreach (var line in lines) output.WriteLine("  " + line);
    }
}
