using Npgsql;

namespace Knowledge.Tests;

// Migration 116 (dispatch follows a stopped worker) on a database as the migrations before it leave it: it adds the table
// of claims' threads and the rebase function, replaces work_lane_observe keeping its search path and grants, says in its
// NOTICE what it found, and refuses in its own words, changing nothing, before 115 and when run a second time. A thread
// whose checkout left its lane's branch leaves the lane at the next observation unless a live claim or an open worker
// move keeps it. Every project, thread and login is made up.
public sealed class FollowWorkerMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration116 => Database.Migrations().Single(m => m.Version.EndsWith("_follow_worker.sql", StringComparison.Ordinal));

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

    // 116's objects as the catalog keeps them: the table, and each function as definer|pinned|public may run it.
    static async Task<string> Shape(NpgsqlDataSource s) => (string)(await MemoryRows.Scalar(s, """
        SELECT coalesce(to_regclass('dispatch_claim_threads')::text,'-')||' '||coalesce((SELECT string_agg(
            p.prosecdef::text||'|'||coalesce(p.proconfig::text ~ 'search_path',false)::text||'|'||has_function_privilege('public',p.oid,'EXECUTE')::text,' ' ORDER BY f)
          FROM unnest(ARRAY['model_move_rebase(uuid,uuid,text,text)','work_lane_observe(uuid)']) f JOIN pg_proc p ON p.oid=to_regprocedure(f)),'-')
          ||' '||(SELECT md5(prosrc) FROM pg_proc WHERE oid=to_regprocedure('work_lane_observe(uuid)'))
        """))!;

    static async Task<string> Refused(NpgsqlDataSource s) =>
        (await Assert.ThrowsAsync<PostgresException>(() => Apply(s, [Migration116]))).MessageText;

    [PostgresFact] public async Task Migration116_AddsItsObjects_SaysWhatItFound_AndRefusesASecondRun() => await At("116", async source =>
    {
        // An open lane of a T3 listing two threads: one whose checkout is still on its branch, one whose checkout left it.
        await MemoryRows.Run(source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,account,credential_ref,managed_by,mode,health_state,settings,projects)
            VALUES('00000000-0000-4000-8000-0000000001a1','t3','runtime','household','DEMO T3','env-demo','connection:00000000-0000-4000-8000-0000000001a1','rhythm','operate','ok',
              '{"address":"https://t3.example.invalid/mcp","access":"operate","signIn":1,"projects":{"proj-demo":{"collection":"demo-pond"}}}','{demo-pond}');
            INSERT INTO memory_projects(id,subject_id,slug,name) VALUES('00000000-0000-4000-8000-0000000001b1','household','demo-pond','DEMO pond');
            INSERT INTO work_lanes(project_id,branch,threads,connection_id) VALUES('00000000-0000-4000-8000-0000000001b1','t3/demo-pond',
              ARRAY['thread-demo-stays','thread-demo-left'],'00000000-0000-4000-8000-0000000001a1');
            INSERT INTO agent_threads(connection_id,thread_id,project_id,collection,title,status,branch)
            VALUES('00000000-0000-4000-8000-0000000001a1','thread-demo-stays','proj-demo','demo-pond','DEMO stays','idle','t3/demo-pond'),
                  ('00000000-0000-4000-8000-0000000001a1','thread-demo-left','proj-demo','demo-pond','DEMO left','idle','main');
            """);
        var before = await Shape(source);
        var notices = new List<string>();
        await Apply(source, [Migration116], notices);
        Assert.Equal(["follow worker: 1 open lane(s) list 1 thread(s) whose checkout is on another branch now; 0 live dispatched claim(s) wait for the engine to read their thread from T3."],
            notices.Where(n => n.StartsWith("follow worker:", StringComparison.Ordinal)).ToArray());
        var after = await Shape(source);
        Assert.StartsWith("dispatch_claim_threads true|true|false true|true|false ", after);
        Assert.NotEqual(before.Split(' ')[^1], after.Split(' ')[^1]);
        // The lanes change at the engine's next pass, not in the migration: then the thread that left goes.
        Assert.Equal(new[] { "thread-demo-left", "thread-demo-stays" }, ((string[])(await MemoryRows.Scalar(source, "SELECT threads FROM work_lanes"))!).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(1, Convert.ToInt32(await MemoryRows.Scalar(source, "SELECT work_lane_observe('00000000-0000-4000-8000-0000000001a1')")));
        Assert.Equal(new[] { "thread-demo-stays" }, (string[])(await MemoryRows.Scalar(source, "SELECT threads FROM work_lanes"))!);
        // A second run is refused in its own words and changes nothing.
        Assert.Equal("Migration 116 has run in part: tell the maintainers", await Refused(source));
        Assert.Equal(after, await Shape(source));
    });

    [PostgresFact] public async Task Migration116_RefusesBefore115_ChangingNothing() => await At("115", async source =>
    {
        var before = await Shape(source);
        Assert.Equal("Migration 116 follows 115 (Grill it's ticket lock): upgrade to it first", await Refused(source));
        Assert.Equal(before, await Shape(source));
        Assert.StartsWith("- ", before);
    });
}
