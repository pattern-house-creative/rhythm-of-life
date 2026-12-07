using Npgsql;

namespace Knowledge.Tests;

// Migration 138 rehearsed on a database as 137 leaves it: it changes no row, says what it found, keeps every new function
// on the schema's search path and out of PUBLIC's reach (only dispatch_recover_claim is a definer, and it checks its caller),
// lets dispatch's log take event recover, and refuses in its own words before 137 and when run a second time.
public sealed class ClaimRecoveryMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration138 => Database.Migrations().Single(m => m.Version.EndsWith("_claim_recovery.sql", StringComparison.Ordinal));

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

    static Task<object?> Rows(NpgsqlDataSource source) => MemoryRows.Scalar(source, """
        SELECT md5(coalesce((SELECT string_agg(m.id::text||m.revision,'|' ORDER BY m.id) FROM memories m),'')
          ||coalesce((SELECT string_agg(w.memory_id::text||w.state||coalesce(w.assignee_label,''),'|' ORDER BY w.memory_id) FROM memory_work w),'')
          ||coalesce((SELECT string_agg(c.claim_id::text||c.expires_at,'|' ORDER BY c.claim_id) FROM memory_work_claims c),'')
          ||coalesce((SELECT count(*)::text FROM memory_events),'')||coalesce((SELECT count(*)::text FROM dispatch_log),''))
        """);

    [PostgresFact] public async Task Migration138_ChangesNoRow_SaysWhatItFound_AndRefusesASecondRun() => await At("138", async source =>
    {
        await new Principals(source).Install(TestSettings.Use(), default);
        await Scoped.Mode(source, "on");
        var house = await Scoped.Principal(source, "recovery-migration-house", "harness");
        var store = new MemoryStore(source);
        var item = (await store.CreateWork(house, new("DEMO an undispatched task", [], "shared", Project: "demo-recovery"), "task", "ready", null, null, MemoryLogins.Mcp, default)).Write.Id;
        await store.ClaimWork(house, item, null, "DEMO session - agent", await WorkReports.Revision(source, item), MemoryLogins.Mcp, default);
        var before = await Rows(source);

        var notices = new List<string>();
        await Apply(source, [Migration138], notices);
        Assert.Equal(["claim recovery: 0 live dispatched claim(s); 0 taken by their lead's own thread, 0 by a thread that has stopped and 0 by a thread not found while nothing else of its lane works, which their leads may now end (dispatch_handoff op recover); none is ended now."],
            notices.Where(n => n.StartsWith("claim recovery:", StringComparison.Ordinal)).ToArray());
        Assert.Equal(before, await Rows(source));
        // A ticket no approval dispatches has nothing to recover.
        Assert.Null(await MemoryRows.Scalar(source, "SELECT dispatch_claim_recovery(@i)", ("i", item)));
        Assert.Contains("'recover'", (string)(await MemoryRows.Scalar(source,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check'"))!);
        string[] definers = ["dispatch_recover_claim(uuid,uuid,uuid,uuid,text,uuid,uuid,text)"];
        foreach (var f in definers.Concat(["dispatch_thread_live(uuid,text)", "dispatch_claim_recovery(uuid)"]))
            Assert.Equal((f, "search_path=pg_catalog, public, pg_temp", false, definers.Contains(f)), (f,
                (string?)await MemoryRows.Scalar(source, "SELECT array_to_string(proconfig,';') FROM pg_proc WHERE oid=to_regprocedure(@f)", ("f", f)),
                (bool)(await MemoryRows.Scalar(source, "SELECT has_function_privilege('public',to_regprocedure(@f),'EXECUTE')", ("f", f)))!,
                (bool)(await MemoryRows.Scalar(source, "SELECT prosecdef FROM pg_proc WHERE oid=to_regprocedure(@f)", ("f", f)))!));
        // Only dispatch's own login recovers a claim: an AI client's login is refused by the database.
        Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => MemoryRows.Run(source,
            "SELECT dispatch_recover_claim(@p,gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),'thread-demo-lead',@i,gen_random_uuid(),'DEMO')",
            ("p", house), ("i", item)))).SqlState);
        Assert.Equal("Migration 138 has run already, or in part: tell the maintainers",
            (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration138]))).MessageText);
        await Scoped.Mode(source, "off");
    });

    [PostgresFact] public async Task Migration138_RefusesBefore137() => await At("137", async source =>
        Assert.Equal("Migration 138 follows 137 (the Learn question): upgrade to it first",
            (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration138]))).MessageText));
}
