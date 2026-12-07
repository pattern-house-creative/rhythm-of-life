using Knowledge;
using Npgsql;

namespace Knowledge.Tests;

// Migration 110 (docs/dev/agent-team.md, Checks on Needs you) on a database as migration 109 leaves it: a check that names a
// person, open before the upgrade, is refused to the household's shared app login before it and answered by it after; the
// NOTICE counts it; the function keeps its pinned search path and no public execute; and 110 refuses, changing nothing, on a
// database 109 has not reached. Every person, login and ticket is made up.
public sealed class SharedLoginMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration110 => Database.Migrations().Single(m => m.Version.EndsWith("_shared_login_checks.sql", StringComparison.Ordinal));

    static async Task Apply(NpgsqlDataSource source, IEnumerable<(string Version, string Sql)> migrations, List<string>? notices = null)
    {
        await using var c = await source.OpenConnectionAsync();
        // The migrations' own NOTICE lines, not the harness's (its schema_versions table already exists).
        if (notices is not null) c.Notice += (_, n) => { if (!n.Notice.MessageText.Contains("schema_versions", StringComparison.Ordinal)) notices.Add(n.Notice.MessageText); };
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

    static async Task<T> At<T>(string before, Func<NpgsqlDataSource, Task<T>> test)
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            await Apply(source, Before(before));
            return await test(source);
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }

    // A Ready ticket and an open check on it for alex, as a lead reports one; the household's shared app login.
    static async Task<(Guid App, Guid Check, int Revision)> Seed(NpgsqlDataSource source)
    {
        var config = TestSettings.Use();
        await new Principals(source).Install(config, default);
        var house = await Scoped.Principal(source, "shared-house", "harness");
        // The household's app login as SyncApp makes one, written directly: this database stops before migration 126,
        // whose screen column today's SyncApp reads.
        var app = Guid.NewGuid();
        await MemoryRows.Run(source, "INSERT INTO principals(id,name,token_hash,role) VALUES(@id,'app',@h,'app')",
            ("id", app), ("h", Hashing.Hash(Principals.NewToken())));
        var ticket = (await new MemoryStore(source).CreateWork(house, new("DEMO: try it on a phone", Project: "demo-app"), "task", "ready", null, null,
            MemoryLogins.Mcp, default)).Write;
        var check = Guid.NewGuid();
        await MemoryRows.Run(source, """
            INSERT INTO work_receipts(id,report,ticket,kind,outcome,detail,for_person,revision,principal_id,channel,client,source)
            SELECT @r,@r,@t,'check','DEMO needs a phone.','{"kind":"person","owner":"alex","action":"Open the page on a phone.","reason":"No phone here."}',
              'alex',m.revision,@h,'mcp','demo','agent'
            FROM memories m WHERE m.id=@t
            """, ("r", check), ("t", ticket.Id), ("h", house));
        return (app, check, ticket.Revision);
    }

    static Task<object?> Answer(NpgsqlDataSource source, Guid app, Guid check, int revision, string choice) =>
        MemoryRows.Scalar(source, "SELECT work_answer_check(@p,@q,@r,@c)", ("p", app), ("q", check), ("r", revision), ("c", choice));

    [PostgresFact] public async Task Migration110_ACheckOpenBeforeIt_IsTheHouseholdsAfterIt() => await At("110", async source =>
    {
        var (app, check, revision) = await Seed(source);
        // At 109 the household's shared login may not answer a check that names alex.
        var refused = await Assert.ThrowsAsync<PostgresException>(() => Answer(source, app, check, revision, "B"));
        Assert.Equal("Sign in as the person named on this request", refused.MessageText);
        var notices = new List<string>();
        await Apply(source, [Migration110], notices);
        Assert.Equal(["shared login checks: 1 open check(s) name a person; memory scopes are off, so the household's app login answers them"], notices);
        Assert.Equal(revision, (int)(await Answer(source, app, check, revision, "B"))!);
        Assert.Equal(("B", app), ((string?)await MemoryRows.Scalar(source, "SELECT answer FROM work_receipts WHERE id=@q", ("q", check)),
            (Guid?)await MemoryRows.Scalar(source, "SELECT answered_by FROM work_receipts WHERE id=@q", ("q", check))));
        // The definer keeps its pinned search path, and no one but its grantees runs it.
        var schema = (string)(await MemoryRows.Scalar(source, "SELECT current_schema()"))!;
        Assert.Equal(($"search_path=pg_catalog, {schema}, pg_temp", false), ((string?)await MemoryRows.Scalar(source,
            "SELECT array_to_string(proconfig,',') FROM pg_proc WHERE oid=to_regprocedure('work_answer_check(uuid,uuid,integer,text)')"),
            (bool?)await MemoryRows.Scalar(source, "SELECT has_function_privilege('public',to_regprocedure('work_answer_check(uuid,uuid,integer,text)'),'EXECUTE')")));
        return true;
    });

    [PostgresFact] public async Task Migration110_With_ScopesOn_KeepsThePersonsRule() => await At("110", async source =>
    {
        var (app, check, revision) = await Seed(source);
        await MemoryRows.Run(source, "UPDATE install_settings SET value='on' WHERE key='memory.scopes'");
        var notices = new List<string>();
        await Apply(source, [Migration110], notices);
        Assert.Equal(["shared login checks: 1 open check(s) name a person; memory scopes are on, so only that person's own app login answers each"], notices);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => Answer(source, app, check, revision, "A"));
        Assert.Equal("This check is for alex: only their own sign-in answers it", refused.MessageText);
        Assert.Null(await MemoryRows.Scalar(source, "SELECT answer FROM work_receipts WHERE id=@q", ("q", check)));
        return true;
    });

    [PostgresFact] public async Task Migration110_On108_RefusesAndChangesNothing() => await At("109", async source =>
    {
        var body = await MemoryRows.Scalar(source, "SELECT prosrc FROM pg_proc WHERE oid=to_regprocedure('work_answer_check(uuid,uuid,integer,text)')");
        var refused = await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration110]));
        Assert.Equal("Migration 110 follows 109 (finish): upgrade to it first", refused.MessageText);
        Assert.Equal(body, await MemoryRows.Scalar(source, "SELECT prosrc FROM pg_proc WHERE oid=to_regprocedure('work_answer_check(uuid,uuid,integer,text)')"));
        Assert.Null(await MemoryRows.Scalar(source, "SELECT version FROM schema_versions WHERE version LIKE '%110%'"));
        return true;
    });
}
