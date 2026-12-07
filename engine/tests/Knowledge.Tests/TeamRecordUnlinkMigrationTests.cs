using Knowledge;
using Npgsql;

namespace Knowledge.Tests;

// Migration 150 (team_record_unlink) rehearsed on a database as 148 leaves it: it adds memory_team_unlink,
// replaces one line of memory_link_may_remove and keeps the rest of it as it was, counts the depends_on links from a
// Family work item in one NOTICE, changes no row, and refuses in its own words before 148 and when run a second time.
public sealed class TeamRecordUnlinkMigrationTests
{
    static (string Version, string Sql)[] Between(string from, string to) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + from) >= 0
            && string.CompareOrdinal(m.Version, "Knowledge.Migrations." + to) < 0)];
    static (string Version, string Sql) Migration(string suffix) => Database.Migrations().Single(m => m.Version.EndsWith(suffix, StringComparison.Ordinal));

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

    const string Body = "SELECT prosrc FROM pg_proc WHERE oid='memory_link_may_remove(uuid,made_links,boolean)'::regprocedure";

    [PostgresFact] public async Task Migration150_OpensADependsOnLinkFromATeamRecord_CountsThem_AndRefusesBeforeAndTwice()
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            var unlink = Migration("_team_record_unlink.sql");
            await Apply(source, Between("000", "148"));
            Assert.Equal("Migration 150 follows 148 (supervision retired): upgrade to it first",
                (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [unlink]))).MessageText);
            // 148, and 149 when it is here: everything before 150.
            await Apply(source, Between("148", "150"));
            var before = (string)(await MemoryRows.Scalar(source, Body))!;
            var notices = new List<string>();
            await Apply(source, [unlink], notices);
            Assert.Contains("team record unlink: 0 depends_on link(s) from a Family work item may be removed by any login that reads Family once per-person scopes are on, as its work fields are changed; no row changed",
                notices);
            // One line added, every other line of 062's body as it was.
            var (removed, added) = LineDiff.Of(before, (string)(await MemoryRows.Scalar(source, Body))!);
            Assert.Equal(["       AND memory_may_change(p_principal,m.subject_id,m.author_id,true)) END"], removed);
            Assert.Equal(["       AND memory_may_change(p_principal,m.subject_id,m.author_id,true))", "     OR memory_team_unlink(p_principal,l,true) END"], added);
            // Its search path pinned, and PUBLIC may run neither.
            Assert.Equal(2L, await MemoryRows.Scalar(source, """
                SELECT count(*) FROM pg_proc WHERE oid IN ('memory_team_unlink(uuid,made_links,boolean)'::regprocedure,'memory_link_may_remove(uuid,made_links,boolean)'::regprocedure)
                  AND EXISTS(SELECT 1 FROM unnest(proconfig) c WHERE c LIKE 'search_path=%') AND NOT has_function_privilege('public',oid,'EXECUTE')
                """));
            Assert.Equal("Migration 150 has run already, or in part: tell the maintainers",
                (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [unlink]))).MessageText);
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }
}
