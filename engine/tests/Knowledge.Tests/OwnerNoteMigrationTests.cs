using Npgsql;

namespace Knowledge.Tests;

// Migration 113 (a note on a ticket from Projects) on a database as the migrations before it leave it: the dispatch log's
// event check keeps every name it took and gains note, its NOTICE says what it found, and each refusal is in its own words
// and changes nothing: before 111, run a second time, and over an event check it does not know or one that takes note
// already. Every project, ticket and login is made up.
public sealed class OwnerNoteMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration113 => Database.Migrations().Single(m => m.Version.EndsWith("_owner_note.sql", StringComparison.Ordinal));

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

    // The names the dispatch log's event check takes, in its order.
    static async Task<string[]> Events(NpgsqlDataSource s)
    {
        var check = (string)(await MemoryRows.Scalar(s,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check'"))!;
        return [.. System.Text.RegularExpressions.Regex.Matches(check, "'([a-z_]+)'").Select(m => m.Groups[1].Value)];
    }

    // How many of 113's functions exist.
    static async Task<long> Functions(NpgsqlDataSource s) => Convert.ToInt64(await MemoryRows.Scalar(s, """
        SELECT count(*) FROM unnest(ARRAY['work_owner_note(uuid,uuid,integer,text)','work_owner_note_lead(uuid)','work_owner_note_tells(uuid)']) f
        WHERE to_regprocedure(f) IS NOT NULL
        """));

    static async Task<string> Refused(NpgsqlDataSource s) =>
        (await Assert.ThrowsAsync<PostgresException>(() => Apply(s, [Migration113]))).MessageText;

    [PostgresFact] public async Task Migration113_AddsNoteToTheEventCheck_KeepsEveryName_SaysWhatItFound_AndRefusesASecondRun() => await At("113", async source =>
    {
        // Three open tickets: one no agent works, one a session outside T3 works, one handed to a running lead on a T3 whose
        // dispatch is on; and one finished.
        var config = TestSettings.Use();
        await new Principals(source).Install(config, default);
        var house = await Scoped.Principal(source, "note-migration-house", "harness");
        var app = (await new Principals(source).SyncApp(Principals.NewToken(), default))!.Value;
        var store = new MemoryStore(source);
        async Task<Guid> Ticket(string words) =>
            (await store.CreateWork(house, new("DEMO: " + words, [], Project: "demo-app"), "task", "ready", null, null, MemoryLogins.Mcp, default)).Write.Id;
        async Task<int> Rev(Guid t) => Convert.ToInt32(await MemoryRows.Scalar(source, "SELECT revision FROM memories WHERE id=@i", ("i", t)));
        await Ticket("Paint the fence.");
        var outside = await Ticket("Cache pages offline.");
        var handed = await Ticket("Mend the gate.");
        var done = await Ticket("Sweep the path.");
        await store.UpdateWork(house, done, null, "done", null, false, "DEMO: swept.", null, MemoryLogins.Mcp, default);
        await store.ClaimWork(house, outside, null, "Outside/3f9a12c0 - Claude Code", await Rev(outside), MemoryLogins.Mcp, default, "feat-offline");
        var project = (Guid)(await MemoryRows.Scalar(source, "SELECT project_id FROM memories WHERE id=@i", ("i", handed)))!;
        await MemoryRows.Run(source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,account,credential_ref,managed_by,mode,health_state,settings,projects)
              VALUES(@c,'t3','runtime','household','DEMO T3','env-demo','connection:'||@c::text,'rhythm','operate','ok',
                '{"address":"https://t3.example.invalid/mcp","access":"operate","signIn":1,"projects":{"proj-demo":{"collection":"demo-app"}}}','{demo-app}');
            INSERT INTO dispatch_settings(connection_id,mode,orchestrator) VALUES(@c,'on','thread-demo-orchestrator');
            INSERT INTO dispatch_leads(id,connection_id,project_id,title,thread,state,source,project_lead)
              VALUES(@l,@c,@p,'DEMO project lead','thread-demo-lead','running','orchestrator',true);
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_by,lead,handed_at)
              SELECT @handed,@p,gen_random_uuid(),'board',revision,@app,@l,now() FROM memories WHERE id=@handed;
            """, ("c", Guid.NewGuid()), ("p", project), ("l", Guid.NewGuid()), ("app", app), ("handed", handed));
        var before = await Events(source);
        Assert.DoesNotContain("note", before);
        var notices = new List<string>();
        await Apply(source, [Migration113], notices);
        var after = await Events(source);
        Assert.Equal([.. before, "note"], after);
        Assert.Equal(3L, await Functions(source));
        Assert.Equal($"owner note: 3 open ticket(s): a note tells a lead on 1 (1 where dispatch is on), and nobody on 1 a session Rhythm can't reach holds; the dispatch log takes {after.Length} event names, note among them",
            Assert.Single(notices, n => n.StartsWith("owner note:", StringComparison.Ordinal)));
        // The card's words for each, as the projects feed gives them.
        Assert.Equal("Its lead is told to read it again at its next wake.", await MemoryRows.Scalar(source, "SELECT work_owner_note_tells(@t)", ("t", handed)));
        Assert.StartsWith("A session outside T3 is working this ticket (Outside/3f9a12c0 - Claude Code)",
            (string?)await MemoryRows.Scalar(source, "SELECT work_owner_note_tells(@t)", ("t", outside)));
        // Its functions are the definer's alone, with the search path pinned.
        Assert.Equal(0L, Convert.ToInt64(await MemoryRows.Scalar(source, """
            SELECT count(*) FROM pg_proc p WHERE p.proname IN ('work_owner_note','work_owner_note_lead','work_owner_note_tells')
              AND (has_function_privilege('public',p.oid,'EXECUTE') OR NOT coalesce(p.proconfig::text ~ 'search_path',false))
            """)));
        // A second run: refused in its own words, changing nothing.
        Assert.Equal("Migration 113 has run in part: tell the maintainers", await Refused(source));
        Assert.Equal(after, await Events(source));
    });

    [PostgresFact] public async Task Migration113_RefusesBefore111_AndOverAnEventCheckItDoesNotKnow_ChangingNothing()
    {
        await At("111", async source =>
        {
            Assert.Equal("Migration 113 follows 111 (the owner's Close): upgrade to it first", await Refused(source));
            Assert.Equal(0L, await Functions(source));
        });
        await At("113", async source =>
        {
            // An event check another change rewrote to names this migration does not know.
            await MemoryRows.Run(source, "ALTER TABLE dispatch_log DROP CONSTRAINT dispatch_log_event_check, ADD CONSTRAINT dispatch_log_event_check CHECK(event IN ('configured','mode'))");
            Assert.Equal("The dispatch log's event check is not one this migration knows (2 names): tell the maintainers", await Refused(source));
            Assert.Equal(["configured", "mode"], await Events(source));
            Assert.Equal(0L, await Functions(source));
            // One that takes note already.
            await MemoryRows.Run(source, "ALTER TABLE dispatch_log DROP CONSTRAINT dispatch_log_event_check, ADD CONSTRAINT dispatch_log_event_check CHECK(event IN ('configured','mode','note'))");
            Assert.Equal("The dispatch log takes note already: migration 113 has run in part, tell the maintainers", await Refused(source));
            Assert.Equal(["configured", "mode", "note"], await Events(source));
            Assert.Equal(0L, await Functions(source));
        });
    }
}
