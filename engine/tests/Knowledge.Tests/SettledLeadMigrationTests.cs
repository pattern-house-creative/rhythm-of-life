using Npgsql;

namespace Knowledge.Tests;

// Migration 123 (a lead whose T3 thread is settled takes work while it holds an unfinished ticket: dispatch_routable_leads
// made again) on a database as the migrations before it leave it, with live-shaped rows: a T3 dispatching a project, a
// running lead seen in it, one whose thread is settled holding an open ticket, one whose thread is settled holding only a
// done ticket, and one whose thread is archived holding an open ticket. Only the settled lead with the open ticket joins
// the leads that take work; no row changes; it says what it found; it refuses in its own words, changing nothing, before
// 106 and when run a second time. Every project, thread, ticket and login is made up.
public sealed class SettledLeadMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration123 => Database.Migrations().Single(m => m.Version.EndsWith("_settled_lead.sql", StringComparison.Ordinal));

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
        (await Assert.ThrowsAsync<PostgresException>(() => Apply(s, [Migration123]))).MessageText;

    // The leads that take work now, by title.
    static async Task<string> Routable(NpgsqlDataSource s) => (string)(await MemoryRows.Scalar(s,
        "SELECT coalesce(string_agg(title,',' ORDER BY title),'') FROM dispatch_routable_leads"))!;

    // The rows the migration must leave as they were, as one text to compare.
    static async Task<string> Rows(NpgsqlDataSource s) => (string)(await MemoryRows.Scalar(s, """
        SELECT coalesce((SELECT string_agg(ticket::text||':'||coalesce(lead::text,'-'),',' ORDER BY ticket) FROM work_approvals),'')||' '
          ||coalesce((SELECT string_agg(id::text||':'||state,',' ORDER BY id) FROM dispatch_leads),'')||' '
          ||coalesce((SELECT string_agg(thread_id||':'||settled::text||':'||archived::text,',' ORDER BY thread_id) FROM agent_threads),'')||' '
          ||coalesce((SELECT string_agg(memory_id::text||':'||state,',' ORDER BY memory_id) FROM memory_work),'')||' '
          ||(SELECT count(*) FROM dispatch_log)::text
        """))!;

    [PostgresFact] public async Task Migration123_KeepsASettledLeadHoldingAnOpenTicket_OnlyThat_ChangesNoRow_AndRefusesASecondRun() => await At("123", async source =>
    {
        var config = TestSettings.Use();
        await new Principals(source).Install(config, default);
        var house = await Scoped.Principal(source, "settled-lead-house", "harness");
        var store = new MemoryStore(source);
        async Task<Guid> Ticket(string words) =>
            (await store.CreateWork(house, new(words, [], Project: "demo-app"), "task", "ready", null, null, MemoryLogins.Mcp, default)).Write.Id;
        var fence = await Ticket("DEMO: Mend the fence.");
        var gutter = await Ticket("DEMO: Clear the gutters.");
        var gate = await Ticket("DEMO: Oil the gate.");
        var shed = await Ticket("DEMO: Paint the shed.");
        await MemoryRows.Run(source, "UPDATE memory_work SET state='done' WHERE memory_id=@i", ("i", gutter));
        var project = (Guid)(await MemoryRows.Scalar(source, "SELECT project_id FROM memories WHERE id=@i", ("i", fence)))!;
        var connection = Guid.NewGuid();
        var (seen, settled, done, archived) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await MemoryRows.Run(source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,account,credential_ref,managed_by,mode,health_state,settings,projects)
              VALUES(@c,'t3','runtime','household','DEMO T3','env-demo','connection:'||@c::text,'rhythm','operate','ok',
                '{"address":"https://t3.example.invalid/mcp","access":"operate","signIn":1,"projects":{"proj-demo":{"collection":"demo-app"}}}','{demo-app}');
            INSERT INTO dispatch_settings(connection_id,mode,orchestrator) VALUES(@c,'on','thread-demo-orchestrator');
            INSERT INTO dispatch_leads(id,connection_id,project_id,title,thread,state,source) VALUES
              (@seen,@c,@p,'DEMO seen','thread-demo-seen','running','owner'),
              (@settled,@c,@p,'DEMO settled with open work','thread-demo-settled','running','owner'),
              (@done,@c,@p,'DEMO settled with done work','thread-demo-done','running','owner'),
              (@archived,@c,@p,'DEMO archived','thread-demo-archived','running','owner');
            INSERT INTO agent_threads(connection_id,thread_id,project_id,collection,title,status,settled,archived) VALUES
              (@c,'thread-demo-seen','proj-demo','demo-app','DEMO seen','completed',false,false),
              (@c,'thread-demo-settled','proj-demo','demo-app','DEMO settled','completed',true,false),
              (@c,'thread-demo-done','proj-demo','demo-app','DEMO done','completed',true,false),
              (@c,'thread-demo-archived','proj-demo','demo-app','DEMO archived','completed',false,true);
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_at,lead,handed_at)
              SELECT id,@p,gen_random_uuid(),'owner',revision,now(),CASE id WHEN @f THEN @settled WHEN @g THEN @done WHEN @t THEN @archived ELSE @seen END,now()
              FROM memories WHERE id IN (@f,@g,@t,@s);
            """, ("c", connection), ("p", project), ("seen", seen), ("settled", settled), ("done", done), ("archived", archived),
            ("f", fence), ("g", gutter), ("t", gate), ("s", shed));
        Assert.Equal("DEMO seen", await Routable(source));
        var rows = await Rows(source);

        var notices = new List<string>();
        await Apply(source, [Migration123], notices);
        Assert.Equal("DEMO seen,DEMO settled with open work", await Routable(source));
        Assert.Equal(["settled leads: 1 running lead(s) whose T3 thread is settled hold an unfinished ticket and take work again; 1 hold none and stay out"],
            notices.Where(n => n.StartsWith("settled leads:", StringComparison.Ordinal)).ToArray());
        Assert.Equal(rows, await Rows(source));
        // The engine reads it by these columns, and the later ones of dispatch_leads come with it.
        Assert.Equal(1L, Convert.ToInt64(await MemoryRows.Scalar(source, """
            SELECT count(*) FROM dispatch_routable_leads WHERE id=@l AND accepts AND observed_status='completed' AND observed_mode IS NULL
              AND NOT project_lead AND picked_target IS NULL
            """, ("l", settled))));

        // Its open ticket done, the settled lead takes no new work; unsettled, it does again.
        await MemoryRows.Run(source, "UPDATE memory_work SET state='done' WHERE memory_id=@i", ("i", fence));
        Assert.Equal("DEMO seen", await Routable(source));
        await MemoryRows.Run(source, "UPDATE agent_threads SET settled=false WHERE thread_id='thread-demo-settled'");
        Assert.Equal("DEMO seen,DEMO settled with open work", await Routable(source));
        // Not seen for five minutes, or cancelled: out, settled or not.
        await MemoryRows.Run(source, "UPDATE memory_work SET state='ready' WHERE memory_id=@i", ("i", fence));
        await MemoryRows.Run(source, "UPDATE agent_threads SET settled=true,observed_at=now()-interval '6 minutes' WHERE thread_id='thread-demo-settled'");
        Assert.Equal("DEMO seen", await Routable(source));
        await MemoryRows.Run(source, "UPDATE agent_threads SET observed_at=now(),status='cancelled' WHERE thread_id='thread-demo-settled'");
        Assert.Equal("DEMO seen", await Routable(source));

        // A second run is refused in its own words and changes nothing.
        var after = await Rows(source);
        Assert.Equal("dispatch_routable_leads keeps a settled lead with open tickets already: migration 123 has run, tell the maintainers", await Refused(source));
        Assert.Equal(after, await Rows(source));
    });

    [PostgresFact] public async Task Migration123_RefusesBefore106_ChangingNothing() => await At("106", async source =>
    {
        Assert.Equal("Migration 123 follows 106 (dispatch_routable_leads): upgrade to it first", await Refused(source));
        Assert.True((bool)(await MemoryRows.Scalar(source, "SELECT to_regclass('dispatch_routable_leads') IS NULL"))!);
    });
}
