using Npgsql;

namespace Knowledge.Tests;

// Migration 139 rehearsed on a database as 138 leaves it: it changes no row, says what it did, adds four checked tables
// the engine's login reaches only through their functions, keeps every new function on the schema's search path and out
// of PUBLIC's reach, and refuses in its own words before 138 and when run a second time.
public sealed class VaultMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration139 => Database.Migrations().Single(m => m.Version.EndsWith("_locked_vault.sql", StringComparison.Ordinal));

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

    // Every row of the tables a lock touches, and every table's count.
    static Task<object?> Rows(NpgsqlDataSource source) => MemoryRows.Scalar(source, """
        SELECT md5(coalesce((SELECT string_agg(m.id::text||m.revision||m.content,'|' ORDER BY m.id) FROM memories m),'')
          ||coalesce((SELECT string_agg(r.id::text||r.status||coalesce(r.content,''),'|' ORDER BY r.id) FROM resources r),'')
          ||coalesce((SELECT count(*)::text FROM memory_events),'')||coalesce((SELECT count(*)::text FROM admin_events),'')
          ||coalesce((SELECT count(*)::text FROM made_links),'')||coalesce((SELECT count(*)::text FROM memory_versions),''))
        """);

    [PostgresFact] public async Task Migration139_ChangesNoRow_AddsCheckedTables_AndRefusesASecondRun() => await At("139", async source =>
    {
        await new Principals(source).Install(TestSettings.Use(), default);
        await Scoped.Members(source, "alex", "sam");
        await Scoped.Mode(source, "on");
        var alex = await Scoped.Principal(source, "vault-migration-alex", "harness", "alex");
        await new MemoryStore(source).Create(alex, new MemoryDraft("DEMO a private note before 139.", Scope: "private"), MemoryLogins.Mcp, default);
        var before = await Rows(source);

        var notices = new List<string>();
        await Apply(source, [Migration139], notices);
        Assert.Equal(["locked vault: tables for locked things added, empty; nothing is locked until a person locks something from their own session."],
            notices.Where(n => n.StartsWith("locked vault:", StringComparison.Ordinal)).ToArray());
        Assert.Equal(before, await Rows(source));
        foreach (var table in new[] { "vault_recovery_keys", "vault_keys", "vault_items", "vault_recoveries" })
        {
            Assert.Equal(0L, await MemoryRows.Scalar(source, $"SELECT count(*) FROM {table}"));
            Assert.Equal(true, await MemoryRows.Scalar(source, "SELECT @t::regclass=ANY(checked_tables())", ("t", table)));
            Assert.Equal(false, await MemoryRows.Scalar(source, "SELECT has_table_privilege('public',@t,'SELECT')", ("t", table)));
        }
        string[] definers = ["vault_audit()", "vault_status(uuid)", "vault_setup(uuid,integer,bytea,bytea,bytea,uuid,bytea,jsonb)",
            "vault_passphrase(uuid,integer,integer,bytea,bytea,bytea)", "vault_list(uuid)", "vault_item(uuid,uuid)", "vault_lockable(uuid,uuid[])",
            "vault_lock_memory(uuid,uuid,integer,bytea)", "vault_lock_document(uuid,uuid,bytea)", "vault_original_named(text)",
            "vault_remove(uuid,uuid,text)", "vault_recover_people(uuid)", "vault_recover_start(uuid,text)",
            "vault_recover_issue(uuid,text,integer,bytea,integer)", "vault_recover_take(uuid)", "vault_recover_finish(uuid,integer,bytea,bytea,bytea)"];
        foreach (var f in definers.Concat(["vault_b64(bytea)", "vault_person(uuid)", "vault_admin(text)", "vault_expire(text)",
            "vault_check_wrap(integer,bytea,bytea,bytea)", "vault_check_item(text,bytea)", "vault_lock_refusal(memories)"]))
            Assert.Equal((f, "search_path=pg_catalog, public, pg_temp", false, definers.Contains(f)), (f,
                (string?)await MemoryRows.Scalar(source, "SELECT array_to_string(proconfig,';') FROM pg_proc WHERE oid=to_regprocedure(@f)", ("f", f)),
                (bool)(await MemoryRows.Scalar(source, "SELECT has_function_privilege('public',to_regprocedure(@f),'EXECUTE')", ("f", f)))!,
                (bool)(await MemoryRows.Scalar(source, "SELECT prosecdef FROM pg_proc WHERE oid=to_regprocedure(@f)", ("f", f)))!));
        // An AI client's login is refused by the database itself, before anything is read.
        Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => MemoryRows.Run(source, "SELECT vault_status(@p)", ("p", alex)))).SqlState);
        Assert.Equal("Migration 139 has run already, or in part: tell the maintainers",
            (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration139]))).MessageText);
    });

    [PostgresFact] public async Task Migration139_RefusesBefore138() => await At("138", async source =>
        Assert.Equal("Migration 139 follows 138 (claim recovery): upgrade to it first",
            (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration139]))).MessageText));
}
