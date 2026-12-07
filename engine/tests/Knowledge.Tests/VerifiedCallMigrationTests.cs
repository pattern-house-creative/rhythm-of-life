using Knowledge;
using Npgsql;

namespace Knowledge.Tests;

// Migration 151 (verified_call_revision, verification revision) rehearsed on a database as 150 leaves it: it replaces one statement of
// work_report and keeps the rest of it as it was, counts the verifications their own call put out of date in one NOTICE,
// changes no row, and refuses in its own words before 150 and when run a second time.
public sealed class VerifiedCallMigrationTests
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

    const string Body = "SELECT prosrc FROM pg_proc WHERE oid='work_report(uuid,uuid,jsonb,text,jsonb,text,text,text)'::regprocedure";
    const string Rights = """
        SELECT concat_ws('|',prosecdef,proconfig,proacl,proowner) FROM pg_proc WHERE oid='work_report(uuid,uuid,jsonb,text,jsonb,text,text,text)'::regprocedure
        """;

    [PostgresFact] public async Task Migration151_GivesTheReceiptTheRevisionItsCallLeaves_AndRefusesBeforeAndTwice()
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            var verified = Migration("_verified_call_revision.sql");
            await Apply(source, Between("000", "150"));
            Assert.Equal("Migration 151 follows 150 (team record unlink): upgrade to it first",
                (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [verified]))).MessageText);
            await Apply(source, Between("150", "151"));
            var before = (string)(await MemoryRows.Scalar(source, Body))!;
            var rights = (string)(await MemoryRows.Scalar(source, Rights))!;
            var notices = new List<string>();
            await Apply(source, [verified], notices);
            Assert.Contains("verified call: 0 ticket(s) in Review whose verification its own public release call put out of date, for the lead to verify once more; no row changed",
                notices);
            // One statement of 149's replaced, every other line as it was, and who may run it too.
            const string Set = "release_call_set(p_principal,item,release_call_word(detail->'checks'->>'public-release'),detail->'checks'->>'public-release',channel,p_client);";
            var (removed, added) = LineDiff.Of(before, (string)(await MemoryRows.Scalar(source, Body))!);
            Assert.Equal(["PERFORM " + Set], removed.Select(l => l.Trim()));
            Assert.Equal(["rev:=" + Set, "UPDATE work_receipts SET revision=rev WHERE id=receipt;"], added.Select(l => l.Trim()));
            Assert.Equal(rights, (string)(await MemoryRows.Scalar(source, Rights))!);
            Assert.Equal("Migration 151 has run already: tell the maintainers",
                (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [verified]))).MessageText);
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }
}
