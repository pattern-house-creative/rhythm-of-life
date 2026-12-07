using Npgsql;

namespace Knowledge.Tests;

// Migration 120 on a database as the migrations before it leave it: a saved version of 300,000 characters, the page check
// under another name than 013 gave it (it is found by what it says). Before it a page of 300,001 is refused; after it one
// of 2,000,000 saves and one of 2,000,001 is refused by dashboard_versions_html_check, the saved version is as it was,
// studio_change keeps its definer, its pinned search path and no public execution with its new bound, its NOTICE says
// what it found, and it refuses in its own words, changing nothing, before 075 and when run a second time.
public sealed class PageLimitMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration120 => Database.Migrations().Single(m => m.Version.EndsWith("_page_limit.sql", StringComparison.Ordinal));

    static async Task Apply(NpgsqlDataSource source, IEnumerable<(string Version, string Sql)> migrations, List<string>? notices = null)
    {
        await using var c = await source.OpenConnectionAsync();
        if (notices is not null) c.Notice += (_, n) => notices.Add(n.Notice.MessageText);
        await using var tx = await c.BeginTransactionAsync();
        await Database.Execute(c, tx, "CREATE TABLE IF NOT EXISTS schema_versions(version text PRIMARY KEY, checksum text NOT NULL, applied_at timestamptz NOT NULL DEFAULT now())", default);
        foreach (var (name, sql) in migrations)
        {
            await Database.Execute(c, tx, sql, default);
            await using var insert = Database.Command(c, tx, "INSERT INTO schema_versions VALUES (@v,@h,now())", ("v", name), ("h", Hashing.Hash(sql)));
            await insert.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
    }

    static async Task At(string before, Func<NpgsqlDataSource, Task> test)
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            await Apply(source, Before(before));
            await test(source);
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }

    static async Task<string> Refused(NpgsqlDataSource s) =>
        (await Assert.ThrowsAsync<PostgresException>(() => Apply(s, [Migration120]))).MessageText;

    // The page checks as the catalog keeps them (name: definition), and studio_change as definer|pinned|public may run
    // it|its bound on a draft is 120's.
    static async Task<string> Shape(NpgsqlDataSource s) => (string)(await MemoryRows.Scalar(s, """
        SELECT coalesce((SELECT string_agg(conname||': '||pg_get_constraintdef(oid),'; ' ORDER BY conname) FROM pg_constraint
            WHERE conrelid='dashboard_versions'::regclass AND contype='c' AND pg_get_constraintdef(oid) ~ 'html'),'-')||' | '
          ||coalesce((SELECT p.prosecdef::text||'|'||coalesce(p.proconfig::text ~ 'search_path',false)::text||'|'
            ||has_function_privilege('public',p.oid,'EXECUTE')::text||'|'||(p.prosrc ~ '2000000')::text
          FROM pg_proc p WHERE p.oid=to_regprocedure('studio_change(uuid,uuid,text,text,uuid,integer,jsonb,text[])')),'-')
        """))!;

    // Every saved version as one text to compare: its dashboard, number, length and the digest of its page.
    static async Task<string> Rows(NpgsqlDataSource s) => (string)(await MemoryRows.Scalar(s,
        "SELECT coalesce(string_agg(dashboard_id::text||':'||version||':'||length(html)||':'||md5(html),',' ORDER BY dashboard_id,version),'') FROM dashboard_versions"))!;

    // A version whose page is exactly `length` characters.
    static DashboardDraft Draft(int length) =>
        new("DEMO page", "DEMO", "<p>" + new string('x', length - 7) + "</p>", [new("projects", "projects", null!)], "A version.");

    [PostgresFact] public async Task Migration120_TakesAPageOf2000000_RefusesOneMore_KeepsEveryVersion_AndRefusesASecondRun() => await At("120", async source =>
    {
        var config = TestSettings.Use();
        await new Principals(source).Install(config, default);
        var house = await Scoped.Principal(source, "page-limit-house", "harness");
        var store = new DashboardStore(source);
        var (dashboard, _) = await store.Save(house, null, null, Draft(300_000), [], "A version.", default);
        // Before: 013's check, under another name than it gave it, refuses 300,001.
        await MemoryRows.Run(source, "ALTER TABLE dashboard_versions RENAME CONSTRAINT dashboard_versions_html_check TO demo_page_length");
        Assert.Equal("23514", (await Assert.ThrowsAsync<PostgresException>(() => store.Save(house, dashboard, null, Draft(300_001), [], "A version.", default))).SqlState);
        Assert.Equal("demo_page_length: CHECK (((length(html) >= 1) AND (length(html) <= 300000))) | true|true|false|false", await Shape(source));
        var rows = await Rows(source);

        var notices = new List<string>();
        await Apply(source, [Migration120], notices);
        Assert.Equal("dashboard_versions_html_check: CHECK (((length(html) >= 1) AND (length(html) <= 2000000))) | true|true|false|true", await Shape(source));
        Assert.Equal(["page limit: a dashboard page may hold 2000000 characters now; 1 saved version(s), the longest 300000 characters, none changed; 0 open Studio draft(s)"],
            notices.Where(n => n.StartsWith("page limit:", StringComparison.Ordinal)).ToArray());
        Assert.Equal(rows, await Rows(source));
        // After: 2,000,000 saves as the next version; 2,000,001 is refused by the check, and nothing else moved.
        Assert.Equal(2, (await store.Save(house, dashboard, null, Draft(2_000_000), [], "A version.", default)).Version);
        Assert.Equal("23514", (await Assert.ThrowsAsync<PostgresException>(() => store.Save(house, dashboard, null, Draft(2_000_001), [], "A version.", default))).SqlState);
        Assert.Equal(rows, ((string)(await MemoryRows.Scalar(source,
            "SELECT string_agg(dashboard_id::text||':'||version||':'||length(html)||':'||md5(html),',' ORDER BY dashboard_id,version) FROM dashboard_versions WHERE version=1"))!));
        Assert.Equal(2L, await MemoryRows.Scalar(source, "SELECT count(*) FROM dashboard_versions"));
        // A second run is refused in its own words and changes nothing.
        var after = await Shape(source);
        var saved = await Rows(source);
        Assert.Equal("dashboard_versions' page check is not 013's (300000): migration 120 has run, tell the maintainers", await Refused(source));
        Assert.Equal(after, await Shape(source));
        Assert.Equal(saved, await Rows(source));
    });

    [PostgresFact] public async Task Migration120_RefusesBefore075_ChangingNothing() => await At("075", async source =>
    {
        var before = await Shape(source);
        Assert.Equal("Migration 120 follows 075 (Studio): upgrade to it first", await Refused(source));
        Assert.Equal(before, await Shape(source));
    });
}
