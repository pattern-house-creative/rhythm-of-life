using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Connectors;
using Npgsql;

namespace Knowledge.Tests;

// Automatic archive of finished lead sessions shaped like the live ones (migration 143; docs/dev/dispatch.md, Proactive
// supervision): a closed, dispatch-launched lead whose thread T3 never settled and that was touched after it closed, with
// finished workers it delegated (one bound by a claim, one not, one a worker started in turn). Its workers are archived
// first and the lead last, each after the grace, and Undo restores each. A finished session the records cannot prove safe
// is listed under Session hygiene with its reason and never archived. Every thread, project and model is made up.
public sealed partial class DispatchTests
{
    // An approved ticket's lead closed by dispatch the way the pass closes one: the ticket Done, the lead older than its
    // two-minute floor, one pass. The connection-wide switch with a day of grace.
    async Task<(Connection C, Guid Item, Guid Grant, string Lead)> ClosedLead(Stack s, FakeT3 t3, string words, Func<string, string[]> workers)
    {
        var (c, board) = await SupervisedConnection(s, t3);
        var (item, grant, lead) = await Handed(s, board, words);
        // Each worker runs at its lead's level, as T3 starts a delegated session.
        foreach (var w in workers(lead)) t3.Threads[w].RuntimeMode = t3.Threads[lead].RuntimeMode;
        await s.Runtime.ObserveAll(default);
        await s.Store.SetSupervision(await Operator(), c.Id, false, null, "all", 1440, default);
        Finish(t3, lead);
        await MemoryRows.Run(fixture.Source, "UPDATE dispatch_leads SET created_at=now()-interval '9 days' WHERE thread=@t", ("t", lead));
        await MemoryRows.Run(fixture.Source, "UPDATE memory_work SET state='done' WHERE memory_id=@i", ("i", item));
        await Pass(s);
        Assert.Equal("closed", (string?)await MemoryRows.Scalar(fixture.Source, "SELECT state FROM dispatch_leads WHERE thread=@t", ("t", lead)));
        return (c, item, grant, lead);
    }

    // The lead closed three days ago and touched by T3 two hours after it closed; each other session last active an hour
    // before the close. None is settled.
    async Task AgeTree(FakeT3 t3, string lead, params string[] others)
    {
        var closure = DateTimeOffset.UtcNow.AddDays(-3);
        await MemoryRows.Run(fixture.Source, "UPDATE dispatch_leads SET closed_at=@c WHERE thread=@t", ("c", closure), ("t", lead));
        t3.Threads[lead].Updated = closure.AddHours(2);
        foreach (var x in others) t3.Threads[x].Updated = closure.AddHours(-1);
        foreach (var x in others.Append(lead)) Assert.False(t3.Threads[x].Settled);
    }

    async Task<Dictionary<string, (string? Hold, string? Reason)>> Holds(Guid connection)
    {
        var found = new Dictionary<string, (string?, string?)>();
        await using var cmd = fixture.Source.CreateCommand("SELECT thread_id,hold,reason FROM dispatch_archive_sessions WHERE connection_id=@c");
        cmd.Parameters.AddWithValue("c", connection);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) found[r.GetString(0)] = (r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2));
        return found;
    }

    static async Task<Dictionary<string, JsonObject>> Hygiene(Stack s, Guid connection) =>
        (await s.Store.HygieneHistory(connection, default)).OfType<JsonObject>().ToDictionary(h => (string)h["thread"]!);

    [PostgresFact] public async Task SupervisionArchive_LiveShapedLead_ArchivesItsWorkersFirstThenTheLead_AfterTheGrace_AndUndoRestoresEach()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        string bound = "", reviewer = "", nested = "";
        var (c, item, grant, lead) = await ClosedLead(s, t3, "Retire the finished fixture lead.", lead =>
        {
            bound = Delegate(t3, lead, "t3/demo-lane", status: "completed");
            reviewer = Delegate(t3, lead, "t3/demo-review", status: "completed");
            nested = Delegate(t3, bound, "t3/demo-nested", status: "completed");
            return [bound, reviewer, nested];
        });
        // The bound worker's claim provenance, as the checked claim writer records it.
        await MemoryRows.Run(fixture.Source, """
            INSERT INTO dispatch_work_actions(nonce,transaction_id,ticket,binding,grant_id,worker,worker_run,principal_id,operation,
              revision_before,revision_after,request_hash)
            VALUES(gen_random_uuid(),pg_current_xact_id(),@i,gen_random_uuid(),@g,@w,'run-demo',@p,'claim_work',1,2,sha256('demo'::bytea))
            """, ("i", item), ("g", grant), ("w", bound), ("p", s.House));
        string[] tree = [lead, bound, reviewer, nested];

        // Just closed and just active: every session waits for the grace, and nothing is archived or listed.
        await Pass(s);
        var holds = await Holds(c.Id);
        foreach (var x in tree) Assert.Equal((x, "waiting", "It has been idle for less than the grace."), (x, holds[x].Hold, holds[x].Reason));
        Assert.Empty(t3.Organized);
        Assert.Empty(await Hygiene(s, c.Id));

        // Shaped like the live leads: unsettled, the lead touched after its close, finished workers left unarchived. The
        // leaves go first; a session whose workers are still there waits for them.
        await AgeTree(t3, lead, bound, reviewer, nested);
        await s.Runtime.ObserveAll(default);
        holds = await Holds(c.Id);
        Assert.Equal(("waiting", "Its workers are archived first."), holds[lead]);
        Assert.Equal(("waiting", "Its workers are archived first."), holds[bound]);
        Assert.Equal((null, null), holds[reviewer]);
        Assert.Equal((null, null), holds[nested]);
        for (var i = 0; i < 8 && !t3.Threads[lead].Archived; i++) await Pass(s);
        var order = t3.Organized.Select(o => o.Thread).ToList();
        Assert.Equal(tree.Order(StringComparer.Ordinal), order.Order(StringComparer.Ordinal));
        Assert.All(t3.Organized, o => Assert.Equal("archive", o.Action));
        Assert.True(order.IndexOf(nested) < order.IndexOf(bound));
        Assert.Equal(lead, order[^1]);
        Assert.All(tree, x => Assert.True(t3.Threads[x].Archived, x));
        var hygiene = await Hygiene(s, c.Id);
        Assert.All(tree, x =>
        {
            Assert.Equal("confirmed", (string?)hygiene[x]["state"]);
            Assert.True((bool)hygiene[x]["undo"]!, x);
            Assert.Equal("Idle and unused for at least 1440 minutes; its managed work is finished.", (string?)hygiene[x]["reason"]);
        });

        // Undo, lead first, restores each one, and automatic archive leaves restored sessions alone from then on.
        var (_, writer) = await Pages(s);
        var page = await Starter(s, "agents");
        foreach (var x in order.AsEnumerable().Reverse())
        {
            var undone = await Send(writer, s, page, "archive", new { connection = c.Id, thread = x, request = Guid.NewGuid(), undo = true });
            Assert.Equal("confirmed", (string?)undone["action"]!["state"]);
        }
        await Pass(s);
        await Pass(s);
        Assert.All(tree, x => Assert.False(t3.Threads[x].Archived, x));
        Assert.Equal((4, 4), (t3.Organized.Count(o => o.Action == "archive"), t3.Organized.Count(o => o.Action == "unarchive")));
        holds = await Holds(c.Id);
        Assert.All(tree, x => Assert.Equal(("protected", "It was brought back from the archive, so automatic archive leaves it."), holds[x]));
        Assert.All((await Hygiene(s, c.Id)).Values, h => Assert.Equal("restored", (string?)h["state"]));
        Assert.Equal((1L, "done"), (await InForce(item), await State(item)));
    }

    [PostgresFact] public async Task SupervisionArchive_AFinishedSessionThatCannotBeProvenSafe_IsListedWithItsReason_AndNeverArchived()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        string stopped = "", running = "", mine = "";
        var (c, item, _, lead) = await ClosedLead(s, t3, "Leave the unprovable sessions to a person.", lead =>
        {
            // A worker whose last run was interrupted, one still running a turn, and one a person started under the lead.
            stopped = Delegate(t3, lead, "t3/demo-stopped", status: "interrupted");
            running = Delegate(t3, lead, "t3/demo-running");
            mine = Delegate(t3, lead, "t3/demo-mine", status: "completed");
            t3.Threads[mine].CreatedBy = "user";
            t3.Threads[mine].Source = "app";
            return [stopped, running, mine];
        });
        await AgeTree(t3, lead, stopped, running, mine);
        await Pass(s);
        await Pass(s);
        // The interrupted worker is listed with its reason. The running one is protected and not listed; the lead waits for
        // its workers; the person's own session is not dispatch's and is never in the tree.
        var holds = await Holds(c.Id);
        Assert.Equal(("review", "Review manually: its last run ended interrupted."), holds[stopped]);
        Assert.Equal(("protected", "It is running a turn."), holds[running]);
        Assert.Equal(("waiting", "Its workers are archived first."), holds[lead]);
        Assert.False(holds.ContainsKey(mine));
        var hygiene = await Hygiene(s, c.Id);
        Assert.Equal(new[] { stopped }, hygiene.Keys);
        Assert.Equal("Review manually: its last run ended interrupted.", (string?)hygiene[stopped]["reason"]);
        Assert.Null(hygiene[stopped]["state"]);
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_archive_candidates WHERE connection_id=@c", ("c", c.Id)));
        Assert.Empty(t3.Organized);

        // Its turn over and idle for the grace, the running worker is archived; the listed one stays listed, not archived.
        Finish(t3, running);
        t3.Threads[running].Updated = DateTimeOffset.UtcNow.AddDays(-2);
        await Pass(s);
        Assert.Equal(new[] { (running, "archive") }, t3.Organized);
        Assert.Equal("Review manually: its last run ended interrupted.", (string?)(await Hygiene(s, c.Id))[stopped]["reason"]);

        // Once its last run completes, the listed worker qualifies and is archived at once. Then only the person's session
        // stands between the lead and the archive: the lead is listed with that reason, and neither is archived.
        Finish(t3, stopped);
        t3.Threads[stopped].Updated = DateTimeOffset.UtcNow.AddDays(-2);
        await Pass(s);
        await Pass(s);
        await Pass(s);
        Assert.Equal(new[] { (running, "archive"), (stopped, "archive") }, t3.Organized);
        hygiene = await Hygiene(s, c.Id);
        Assert.Equal("confirmed", (string?)hygiene[stopped]["state"]);
        Assert.Equal("Review manually: a session under it was not started by dispatch's lead or its workers. Archive that one by hand first.",
            (string?)hygiene[lead]["reason"]);
        Assert.Null(hygiene[lead]["state"]);
        Assert.False(hygiene.ContainsKey(mine));
        Assert.False(t3.Threads[lead].Archived);
        Assert.False(t3.Threads[mine].Archived);
        Assert.Equal((1L, "done"), (await InForce(item), await State(item)));
    }

    // Migration 144: a session tied to a ticket that was forgotten after its lead closed is listed for a person with that
    // reason, never archived and never hidden as protected; one whose ticket still exists but is private stays protected.
    [PostgresFact] public async Task SupervisionArchive_ASessionTiedToAForgottenTicket_IsListedForReview_ButAPrivateTicketStaysProtected()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        string worker = "";
        var (c, item, _, lead) = await ClosedLead(s, t3, "Retire the lead whose ticket was forgotten.", lead =>
        {
            worker = Delegate(t3, lead, "t3/demo-forgotten", status: "completed");
            return [worker];
        });
        await AgeTree(t3, lead, worker);
        // Forgotten the way forget leaves a ticket: in the trash, its record deleted.
        await MemoryRows.Run(fixture.Source, """
            INSERT INTO memory_trash(memory_id,reason,trashed_by,channel,purge_after) VALUES(@i,'forget',@p,'mcp',now()+interval '14 days');
            UPDATE resources SET status='deleted' WHERE id=@i;
            """, ("i", item), ("p", s.House));
        await Pass(s);
        await Pass(s);
        const string Gone = "Review manually: a ticket it worked on was deleted or ended, so its work cannot be checked.";
        var holds = await Holds(c.Id);
        Assert.Equal(("review", Gone), holds[worker]);
        Assert.Equal(("waiting", "Its workers are archived first."), holds[lead]);
        var hygiene = await Hygiene(s, c.Id);
        Assert.Equal(new[] { worker }, hygiene.Keys);
        Assert.Equal(Gone, (string?)hygiene[worker]["reason"]);
        Assert.Null(hygiene[worker]["state"]);

        // A person archives the worker by hand: its listing is taken off and the lead is listed with the same reason.
        t3.Threads[worker].Archived = true;
        await Pass(s);
        await Pass(s);
        holds = await Holds(c.Id);
        Assert.Equal(("review", Gone), holds[lead]);
        Assert.False(holds.ContainsKey(worker));
        hygiene = await Hygiene(s, c.Id);
        Assert.Equal(new[] { lead }, hygiene.Keys);
        Assert.Equal(Gone, (string?)hygiene[lead]["reason"]);

        // The same ticket made private (and still in the trash): its privacy is read first, so the lead is protected and its
        // listing taken off. Nothing was archived automatically at any point.
        await MakeFixturePrivate(item);
        await Pass(s);
        Assert.Equal(("protected", "Its work is held, private or in another project."), (await Holds(c.Id))[lead]);
        Assert.Empty(await Hygiene(s, c.Id));
        Assert.Empty(t3.Organized);
        Assert.False(t3.Threads[lead].Archived);
    }

    // T3's own settled flag is not needed; everything else the read proves still is, the grace included.
    [Fact] public void SupervisionArchive_LiveProofNeedsNoSettledFlag_ButStillTheGrace()
    {
        var now = DateTimeOffset.UtcNow;
        var t = new JsonObject
        {
            ["threadId"] = "thread", ["projectId"] = "project", ["creationSource"] = "mcp", ["createdBy"] = "agent",
            ["status"] = "completed", ["activeRunId"] = null, ["latestRunId"] = "run", ["settled"] = false, ["settledAt"] = null,
            ["updatedAt"] = now.AddDays(-2), ["pinned"] = false, ["snoozed"] = false, ["archived"] = false, ["blockedOnThreadWait"] = false,
            ["pendingRequestCount"] = 0, ["openPullRequestCount"] = 0, ["pendingBackgroundTasks"] = new JsonArray()
        };
        bool Safe(JsonNode value) => T3Runtime.SettledForArchive(JsonSerializer.SerializeToElement(value), "thread", "project", "run", now.AddDays(-1));
        Assert.True(Safe(t));
        var touched = t.DeepClone();
        touched["updatedAt"] = now.AddHours(-2);
        Assert.False(Safe(touched));
    }
}

// Migration 143 rehearsed on a database as 142 leaves it: the hygiene rows already there are read rows, the candidates view
// keeps its columns and adds parent_thread, it says what it found, and it refuses in its own words before 142 and when run a
// second time.
public sealed class ArchiveFinishedLeadsMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration143 => Database.Migrations().Single(m => m.Version.EndsWith("_archive_finished_leads.sql", StringComparison.Ordinal));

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

    [PostgresFact] public async Task Migration143_KeepsHygieneRowsAsRead_SaysWhatItFound_AndRefusesBeforeAndTwice()
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            await Apply(source, Before("142"));
            Assert.Equal("Migration 143 follows 142 (dispatch supervision): upgrade to it first",
                (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration143]))).MessageText);
            await Apply(source, [Database.Migrations().Single(m => m.Version.EndsWith("_dispatch_supervision.sql", StringComparison.Ordinal))]);
            await MemoryRows.Run(source, """
                INSERT INTO connector_connections(id,connector,origin,subject_id,label,account,credential_ref,managed_by,mode,health_state,settings,projects)
                  VALUES('00000000-0000-4000-8000-0000000000c3','t3','runtime','household','DEMO T3','env-demo',
                    'connection:00000000-0000-4000-8000-0000000000c3','rhythm','operate','ok',
                    '{"address":"https://t3.example.invalid/mcp","access":"operate","signIn":1,"projects":{"proj-demo":{"collection":"demo"}}}','{demo}');
                INSERT INTO agent_threads(connection_id,thread_id,project_id,collection,title,status)
                  VALUES('00000000-0000-4000-8000-0000000000c3','thread-demo','proj-demo','demo','DEMO session','completed');
                INSERT INTO dispatch_hygiene(connection_id,thread_id,checked_at,reason)
                  VALUES('00000000-0000-4000-8000-0000000000c3','thread-demo',now(),'Review manually: DEMO.');
                """);
            var notices = new List<string>();
            await Apply(source, [Migration143], notices);
            Assert.Equal(["session hygiene: 0 session(s) of closed leads eligible for automatic archive, 0 for a person to review, 0 waiting and 0 protected; none is archived or listed now"],
                notices.Where(n => n.StartsWith("session hygiene:", StringComparison.Ordinal)).ToArray());
            Assert.Equal("read", (string?)await MemoryRows.Scalar(source, "SELECT kind FROM dispatch_hygiene WHERE thread_id='thread-demo'"));
            Assert.Equal("connection_id,thread_id,project_id,lead_thread,latest_run_id,provider,model,archive_minutes,last_activity,parent_thread",
                (string?)await MemoryRows.Scalar(source, """
                    SELECT string_agg(attname,',' ORDER BY attnum) FROM pg_attribute WHERE attrelid='dispatch_archive_candidates'::regclass AND attnum>0
                    """));
            Assert.Equal("Migration 143 has run already, or in part: tell the maintainers",
                (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration143]))).MessageText);
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }

    static (string Version, string Sql) Migration144 => Database.Migrations().Single(m => m.Version.EndsWith("_archive_gone_tickets.sql", StringComparison.Ordinal));

    // Migration 144 remakes the view in place: the candidates view over it keeps its columns, it says what it found, and it
    // refuses in its own words before 143 and when run a second time.
    [PostgresFact] public async Task Migration144_KeepsTheCandidatesView_SaysWhatItFound_AndRefusesBeforeAndTwice()
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            await Apply(source, Before("143"));
            Assert.Equal("Migration 144 follows 143 (archive finished leads): upgrade to it first",
                (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration144]))).MessageText);
            await Apply(source, [Migration143]);
            var notices = new List<string>();
            await Apply(source, [Migration144], notices);
            Assert.Equal(["session hygiene: 0 session(s) of closed leads eligible for automatic archive, 0 for a person to review (0 tied to a deleted or ended ticket), 0 waiting and 0 protected; none is archived or listed now"],
                notices.Where(n => n.StartsWith("session hygiene:", StringComparison.Ordinal)).ToArray());
            Assert.Equal("connection_id,thread_id,project_id,lead_thread,latest_run_id,provider,model,archive_minutes,last_activity,parent_thread",
                (string?)await MemoryRows.Scalar(source, """
                    SELECT string_agg(attname,',' ORDER BY attnum) FROM pg_attribute WHERE attrelid='dispatch_archive_candidates'::regclass AND attnum>0
                    """));
            Assert.Equal("Migration 144 has run already: tell the maintainers",
                (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration144]))).MessageText);
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }
}
