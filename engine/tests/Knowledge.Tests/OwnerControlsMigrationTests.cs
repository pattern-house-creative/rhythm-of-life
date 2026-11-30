using Npgsql;

namespace Knowledge.Tests;

// Migrations 112 (the status menu) and 114 (Grill it) on a database as the migrations before them leave it: each refuses
// before 111 and a second run in its own words, changing nothing; 112, 113 and 114 apply in any order after 111, and 114's
// dispatch_ineligible (migration 106's, with a live grill made `grilled`) is in force whichever ran last, pinned and not
// public. Migration 115 (Grill it's ticket lock) refuses before 114 and a second run the same way, and its work_grill_hold
// is a definer, pinned and not public, that the engine's login may call to lock what it may not lock itself. Nothing here
// makes a project or a ticket.
public sealed class OwnerControlsMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Named(string suffix) => Database.Migrations().Single(m => m.Version.EndsWith(suffix, StringComparison.Ordinal));

    static async Task Apply(NpgsqlDataSource source, IEnumerable<(string Version, string Sql)> migrations)
    {
        await using var c = await source.OpenConnectionAsync();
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

    // A database of its own at `before`, dropped afterwards.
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

    static async Task<string> Refused(NpgsqlDataSource s, string suffix) =>
        (await Assert.ThrowsAsync<PostgresException>(() => Apply(s, [Named(suffix)]))).MessageText;

    // What 112 and 114 make or replace: their functions, the bodies they replace, the grill's table and column, and how
    // many migrations ran.
    static async Task<string> Shape(NpgsqlDataSource s) => (string)(await MemoryRows.Scalar(s, """
        SELECT (SELECT count(*) FROM pg_proc WHERE proname LIKE 'work_owner_state%' OR proname IN ('work_grill_refusal','work_grill_live'))::text||'|'||
          (SELECT md5(prosrc) FROM pg_proc WHERE proname='work_open_ship_check')||'|'||
          (SELECT md5(prosrc) FROM pg_proc WHERE proname='dispatch_ineligible')||'|'||
          (to_regclass('work_grills') IS NOT NULL)::text||'|'||
          EXISTS(SELECT 1 FROM pg_attribute WHERE attrelid='dispatch_settings'::regclass AND attname='grill_prompt' AND NOT attisdropped)::text||'|'||
          (SELECT count(*) FROM schema_versions)::text
        """))!;

    // 114's functions and the one it replaces: pinned, not public, and a live grill is `grilled`.
    static async Task Grilled(NpgsqlDataSource s)
    {
        Assert.Contains("WHEN work_grill_live(m.id) THEN 'grilled'", (string?)await MemoryRows.Scalar(s, "SELECT prosrc FROM pg_proc WHERE proname='dispatch_ineligible'"));
        Assert.Equal(0L, Convert.ToInt64(await MemoryRows.Scalar(s, """
            SELECT count(*) FROM pg_proc p WHERE p.proname IN ('dispatch_ineligible','work_grill_refusal','work_grill_live')
              AND (has_function_privilege('public',p.oid,'EXECUTE') OR NOT coalesce(p.proconfig::text ~ 'search_path',false))
            """)));
    }

    [PostgresFact] public async Task Migrations112And114_RefuseBefore111_AndASecondRun_ChangingNothing()
    {
        await At("111", async source =>
        {
            var before = await Shape(source);
            Assert.Equal("Migration 112 follows 111 (the owner's Close): upgrade to it first", await Refused(source, "_owner_status.sql"));
            Assert.Equal("Migration 114 follows 111 (the owner's Close): upgrade to it first", await Refused(source, "_work_grill.sql"));
            Assert.Equal(before, await Shape(source));
        });
        await At("115", async source =>
        {
            var before = await Shape(source);
            Assert.StartsWith("9|", before);
            await Grilled(source);
            Assert.Equal("Migration 112 has run in part: tell the maintainers", await Refused(source, "_owner_status.sql"));
            Assert.Equal("Migration 114 has run in part: tell the maintainers", await Refused(source, "_work_grill.sql"));
            Assert.Equal(before, await Shape(source));
        });
    }

    // 115's function as the catalog keeps it: definer|pinned|public may run it; empty when it isn't there.
    static async Task<string> Hold(NpgsqlDataSource s) => (string?)await MemoryRows.Scalar(s, """
        SELECT p.prosecdef::text||'|'||coalesce(p.proconfig::text ~ 'search_path',false)::text||'|'||has_function_privilege('public',p.oid,'EXECUTE')::text
        FROM pg_proc p WHERE p.oid=to_regprocedure('work_grill_hold(uuid)')
        """) ?? "";

    [PostgresFact] public async Task Migration115_RefusesBefore114_AndASecondRun_ChangingNothing_AndLocksForTheEnginesLogin()
    {
        await At("114", async source =>
        {
            var before = await Shape(source);
            Assert.Equal("Migration 115 follows 114 (Grill it): upgrade to it first", await Refused(source, "_grill_hold.sql"));
            Assert.Equal((before, ""), (await Shape(source), await Hold(source)));
        });
        await At("116", async source =>
        {
            Assert.Equal("true|true|false", await Hold(source));
            var before = await Shape(source);
            Assert.Equal("Migration 115 has run in part: tell the maintainers", await Refused(source, "_grill_hold.sql"));
            Assert.Equal((before, "true|true|false"), (await Shape(source), await Hold(source)));
            // The engine's login, as migrate grants it: a row lock on a memory row of its own is refused; through the
            // function it is taken.
            await using var login = await TestLogin.Make(source, (string)(await MemoryRows.Scalar(source, "SELECT current_database()::text"))!);
            Assert.Equal("42501", await MemoryRows.Fails(login.Source, "SELECT 1 FROM memories WHERE false FOR UPDATE"));
            await MemoryRows.Run(login.Source, "SELECT work_grill_hold(@t)", ("t", Guid.NewGuid()));
        });
    }

    [PostgresFact] public async Task Migrations112To114_InReverseOrderAfter111_LeaveWhatInOrderLeaves()
    {
        string inOrder = "";
        await At("115", async source => inOrder = await Shape(source));
        await At("112", async source =>
        {
            await Apply(source, [Named("_work_grill.sql")]);
            await Grilled(source);
            await Apply(source, [Named("_owner_note.sql")]);
            await Apply(source, [Named("_owner_status.sql")]);
            Assert.Equal(inOrder, await Shape(source));
            await Grilled(source);
        });
    }
}
