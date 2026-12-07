using Npgsql;

namespace Knowledge.Tests;

// Migration 124 on a database as the migrations before it leave it, where one of them has written the share history's
// event check again under another name, with an event of its own, in the other form Postgres prints a list in: after 124
// the check takes every event it took and snapshot_made, share_snapshot is a definer with its search path pinned and no
// public execution, its NOTICE says what it found, and it refuses in its own words, changing nothing, before 122 and
// when run a second time.
public sealed class SnapshotMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration124 => Database.Migrations().Single(m => m.Version.EndsWith("_dashboard_snapshots.sql", StringComparison.Ordinal));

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
        (await Assert.ThrowsAsync<PostgresException>(() => Apply(s, [Migration124]))).MessageText;

    // The event checks as the catalog keeps them (name: their events, sorted), and share_snapshot as definer|pinned|public
    // may run it.
    static async Task<string> Shape(NpgsqlDataSource s) => (string)(await MemoryRows.Scalar(s, """
        SELECT coalesce((SELECT string_agg(k.conname||': '||(SELECT string_agg(e,',' ORDER BY e)
              FROM regexp_matches(pg_get_constraintdef(k.oid),'''([^'']+)''','g') x, unnest(string_to_array(btrim(x[1],'{}'),',')) e),'; ' ORDER BY k.conname)
            FROM pg_constraint k WHERE k.conrelid='dashboard_share_history'::regclass AND k.contype='c' AND pg_get_constraintdef(k.oid) ~ '\mevent\M'),'-')||' | '
          ||coalesce((SELECT p.prosecdef::text||'|'||coalesce(p.proconfig::text ~ 'search_path',false)::text||'|'
            ||has_function_privilege('public',p.oid,'EXECUTE')::text
          FROM pg_proc p WHERE p.oid=to_regprocedure('share_snapshot(uuid,uuid,integer,text,text)')),'-')
        """))!;

    const string Events = "end_changed,ended,first_opened,made,opened,person_added,person_removed";
    const string Versions = "version_confirmed,version_held,version_kept";

    [PostgresFact] public async Task Migration124_AddsSnapshotMade_KeepsEveryEventItFinds_AndRefusesASecondRun() => await At("124", async source =>
    {
        await MemoryRows.Run(source, """
            ALTER TABLE dashboard_share_history DROP CONSTRAINT dashboard_share_history_event_check,
              ADD CONSTRAINT demo_events CHECK(event = ANY ('{made,person_added,person_removed,first_opened,opened,end_changed,version_held,version_confirmed,version_kept,ended,demo_changed}'::text[]))
            """);
        Assert.Equal($"demo_events: demo_changed,{Events},{Versions} | -", await Shape(source));

        var notices = new List<string>();
        await Apply(source, [Migration124], notices);
        Assert.Equal($"dashboard_share_history_event_check: demo_changed,{Events},snapshot_made,{Versions} | true|true|false", await Shape(source));
        Assert.Equal("dashboard snapshots: 0 share(s) live or waiting now, none changed; a snapshot saved of a shared dashboard is noted in its share's history as snapshot_made",
            Assert.Single(notices, n => n.StartsWith("dashboard snapshots:", StringComparison.Ordinal)));

        var shape = await Shape(source);
        Assert.Contains("has run in part", await Refused(source));
        Assert.Equal(shape, await Shape(source));
    });

    [PostgresFact] public async Task Migration124_RefusesBefore122() => await At("122", async source =>
    {
        Assert.Contains("needs migration 122", await Refused(source));
        Assert.Equal("-", (string?)await MemoryRows.Scalar(source, "SELECT coalesce(to_regprocedure('share_snapshot(uuid,uuid,integer,text,text)')::text,'-')"));
    });
}
