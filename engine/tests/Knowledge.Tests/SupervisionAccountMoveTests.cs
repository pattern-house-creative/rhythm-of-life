using System.Text.Json.Nodes;
using Knowledge.Connectors;
using Npgsql;

namespace Knowledge.Tests;

// A review interrupted by an account move (migration 148; docs/dev/dispatch.md, Proactive supervision). A told
// review is bound to the account its orchestrator ran on. When the orchestrator's thread is observed on another account
// after the review was told, the minute pass closes the review, logs why (supervision_retired) and, while its sampled
// tickets are not all assessed, queues one fresh review for the account the thread runs on now, without the tickets
// already assessed. The retired review stays refused on every account, the old one's too.
public sealed partial class DispatchTests
{
    // The orchestrator's role allows both fixture accounts (its pool), as a usage-limit move to another provider needs.
    async Task OrchestratorOnEitherAccount(Stack s, Connection c)
    {
        var (pool, _) = await s.Dispatch.Models.Pool(s.Runtime, c, default);
        var routing = pool.Routing!.DeepClone().AsObject();
        routing["orchestrator"] = JsonNode.Parse("""{"source":"pool:Fixture","mode":"auto"}""");
        await s.Dispatch.Models.SaveRouting(await Operator(), c.Id, null, null, routing, pool.Revision, false, default);
    }

    // The orchestrator's thread moves to another account between turns, by the owner's move (dispatch move), and the pass
    // makes it. A usage-limit move, a move between turns or a switch by hand change the same observation.
    async Task MoveOrchestrator(Stack s, Connection c, FakeT3 t3, string account, string model)
    {
        Finish(t3, FakeT3.Manual);
        var models = s.Dispatch.Models;
        // The fixture's own alignment, queued before the orchestrator's model was set, settles first between turns.
        foreach (var waiting in await models.Moves(c.Id, true, 50, default, FakeT3.Manual)) await Due(waiting.Id);
        if ((await models.Moves(c.Id, true, 50, default, FakeT3.Manual)).Count > 0) await Pass(s);
        var (all, offer) = await models.Pool(s.Runtime, c, default);
        var (pool, _) = await models.ForThread(all, offer, c.Id, FakeT3.Manual, default);
        var target = pool.Targets.First(t => t.Instance == account && t.Model == model);
        var thread = await new AgentStore(fixture.Source).Thread(c.Id, FakeT3.Manual, default);
        // Nothing else in flight, or the owner's move is refused ("a move of that thread is in flight already").
        var open = await models.Moves(c.Id, true, 50, default, FakeT3.Manual);
        Assert.True(open.Count == 0, string.Join(" | ", open.Select(m => $"{m.Why}/{m.State}/{m.ToInstance}/{m.ToModel}/{m.Reason}")));
        Assert.NotNull(await models.AddMove(c.Id, FakeT3.Manual, "orchestrator", "owner", (thread?.Provider, thread?.Model, null),
            (target.Instance, target.Model, target.Effort, target.Name), null, ModelMove.Waiting, $"owner:{Guid.NewGuid():D}", default,
            reason: "Asked by the operator.", principal: await Operator()));
        await Pass(s);
        Assert.Equal((account, model), (t3.Threads[FakeT3.Manual].Provider, t3.Threads[FakeT3.Manual].Model));
    }

    Task<JsonObject> Assess(Stack s, long review, string project, Guid ticket) => s.Dispatch.Decide(Guid.NewGuid(), FakeT3.Manual, new JsonObject
        { ["op"]="assessment", ["project"]=project, ["tickets"]=new JsonArray(ticket.ToString()), ["review"]=review, ["finding"]="healthy" }, default);

    async Task<long> NewestReview() => await Count("SELECT max(id) FROM dispatch_log WHERE kind='notice' AND event='supervision'");

    async Task<JsonObject> ReviewRow(long id) => (JsonObject)JsonNode.Parse((string)(await MemoryRows.Scalar(fixture.Source, """
        SELECT jsonb_build_object('detail',detail,'told',told_at IS NOT NULL,'closed',closed_at IS NOT NULL,'reason',reason)::text
        FROM dispatch_log WHERE id=@id
        """, ("id", id)))!)!;

    static string[] Sampled(JsonObject row) => [.. (row["detail"]!["sample"] as JsonObject ?? []).Select(p => p.Key).Order(StringComparer.Ordinal)];

    [PostgresFact] public async Task SupervisionMove_AnInterruptedReviewIsRetired_AndAFreshOneGoesToTheNewAccount_AndBack()
    {
        var (s, t3, c, _, first, _, second, _) = await AcrossAccounts("Tidy the herb shelf.", "Paint the shed door.");
        await OrchestratorOnEitherAccount(s, c);
        await ReviewOn(s, t3, c);
        await Pass(s);
        var r1 = await NewestReview();
        var one = await ReviewRow(r1);
        Assert.True((bool)one["told"]!);
        Assert.Equal("acct-a", (string?)one["detail"]!["account"]);
        Assert.Equal(new[] { first.ToString(), second.ToString() }.Order(StringComparer.Ordinal), Sampled(one));
        var grant = await GrantNow(first);

        // On acct-a the orchestrator records the first ticket; then its turn stops and its thread continues on acct-b.
        Assert.Equal("healthy", (string?)(await Assess(s, r1, Demo, first))["finding"]);
        await MoveOrchestrator(s, c, t3, "acct-b", "model-two");

        // The next pass retires it, says why, and queues one fresh review at once: Agent Team shows it pending.
        await Pass(s);
        one = await ReviewRow(r1);
        Assert.True((bool)one["closed"]!);
        var r2 = await NewestReview();
        Assert.NotEqual(r1, r2);
        Assert.Equal(r2, (long?)one["detail"]!["retired"]!["fresh"]);
        Assert.Equal("acct-b", (string?)one["detail"]!["retired"]!["to"]);
        var why = (string)(await MemoryRows.Scalar(fixture.Source, "SELECT reason FROM dispatch_log WHERE kind='event' AND event='supervision_retired'"))!;
        Assert.Equal(why, (string?)one["reason"]);
        Assert.StartsWith($"Review {r1} retired: the orchestrator's thread moved from acct-a to acct-b before its assessments were all in.", why);
        Assert.Contains("A fresh review goes to acct-b; the 1 ticket(s) already assessed stand.", why);
        Assert.Equal(("wait", why), AgentTeam.EventWords("supervision_retired", "on", why));
        var two = await ReviewRow(r2);
        Assert.False((bool)two["told"]! || (bool)two["closed"]!);
        Assert.Equal(r1, (long?)two["detail"]!["replaces"]);
        Assert.Equal(grant, (Guid?)two["detail"]!["done"]![first.ToString()]);
        Assert.True((bool)(await s.Store.SupervisionStatus(c.Id, default))["pending"]!);
        // The retired review stays refused, saying what follows it.
        Assert.Equal(Dispatcher.RetiredWords(r1, r2), await Refused(() => Assess(s, r1, Other, second)));

        // A second pass in a row retires nothing again and queues nothing more; the wake cooldown still holds the fresh one.
        await Pass(s);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE event='supervision_retired'"));
        Assert.Equal(2L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='supervision'"));
        Assert.False((bool)(await ReviewRow(r2))["told"]!);

        // Once the cooldown passes it goes to acct-b, without the ticket already assessed, and its assessment is accepted.
        Finish(t3, FakeT3.Manual);
        await NoWakeCooldown();
        await Pass(s);
        two = await ReviewRow(r2);
        Assert.True((bool)two["told"]!);
        Assert.Equal("acct-b", (string?)two["detail"]!["account"]);
        Assert.Equal(new[] { second.ToString() }, Sampled(two));
        var message = Assert.Single(t3.Threads[FakeT3.Manual].Items, i => i.Text.Contains($"Review {r2}:")).Text;
        Assert.Contains($"{Other} {second}", message);
        Assert.DoesNotContain(first.ToString(), message);
        Assert.Contains($"This review replaces review {r1}, retired when this thread moved to another account", message);
        // The ticket assessed under the retired review is not assessed again under the fresh one.
        Assert.Contains("no longer current", await Refused(() => Assess(s, r2, Demo, first)));

        // Back to acct-a before the fresh review is answered: it is retired in turn, and a third goes to acct-a.
        await MoveOrchestrator(s, c, t3, "acct-a", "model-one");
        await Pass(s);
        Assert.True((bool)(await ReviewRow(r2))["closed"]!);
        var r3 = await NewestReview();
        Assert.NotEqual(r2, r3);
        Assert.Equal(grant, (Guid?)(await ReviewRow(r3))["detail"]!["done"]![first.ToString()]);
        Finish(t3, FakeT3.Manual);
        await NoWakeCooldown();
        await Pass(s);
        var three = await ReviewRow(r3);
        Assert.True((bool)three["told"]!);
        Assert.Equal("acct-a", (string?)three["detail"]!["account"]);
        Assert.Equal(new[] { second.ToString() }, Sampled(three));
        Assert.Equal("healthy", (string?)(await Assess(s, r3, Other, second))["finding"]);

        // Back on acct-a, the first review, told to acct-a, is still refused, and so is the second.
        Assert.Equal(Dispatcher.RetiredWords(r1, r2), await Refused(() => Assess(s, r1, Other, second)));
        Assert.Equal(Dispatcher.RetiredWords(r2, r3), await Refused(() => Assess(s, r2, Other, second)));
        Assert.Contains("no longer current", await Refused(() => Assess(s, r3, Demo, first)));
        // Each ticket has exactly one accepted assessment across the three reviews.
        foreach (var ticket in new[] { first, second })
            Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='decision' AND event='assessment' AND EXISTS(SELECT FROM jsonb_array_elements_text(result->'tickets') x WHERE x=@t)",
                ("t", ticket.ToString())));
        Assert.Equal(2L, await Count("SELECT count(*) FROM dispatch_log WHERE event='supervision_retired'"));
    }

    [PostgresFact] public async Task SupervisionMove_NoMoveOrAnOlderObservationRetiresNothing_AndAFinishedReviewGetsNoFreshOne()
    {
        var (s, t3, c, _, first, _, second, _) = await AcrossAccounts("Sweep the porch.", "Oil the hinges.");
        await OrchestratorOnEitherAccount(s, c);
        await ReviewOn(s, t3, c);
        await Pass(s);
        var r1 = await NewestReview();
        Assert.True((bool)(await ReviewRow(r1))["told"]!);

        // With no account change a pass leaves the review as it was, and it is answered as before.
        Finish(t3, FakeT3.Manual);
        await Pass(s);
        Assert.False((bool)(await ReviewRow(r1))["closed"]!);
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE event='supervision_retired'"));

        // An observation from before the delivery that names another account never retires it.
        await MemoryRows.Run(fixture.Source, """
            UPDATE agent_threads SET provider='acct-b',model='model-two',
              observed_at=(SELECT told_at FROM dispatch_log WHERE id=@id)-interval '1 second' WHERE thread_id=@t
            """, ("id", r1), ("t", FakeT3.Manual));
        await s.Dispatch.Supervise(c, default);
        Assert.Equal(1L, await Count("""
            SELECT count(*) FROM agent_threads t,dispatch_log n WHERE t.thread_id=@t AND t.provider='acct-b' AND n.id=@id AND t.observed_at<n.told_at
            """, ("t", FakeT3.Manual), ("id", r1)));
        Assert.False((bool)(await ReviewRow(r1))["closed"]!);
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE event='supervision_retired'"));
        await s.Runtime.ObserveAll(default);
        Assert.Equal("healthy", (string?)(await Assess(s, r1, Demo, first))["finding"]);
        Assert.Equal("healthy", (string?)(await Assess(s, r1, Other, second))["finding"]);

        // Every sampled ticket answered, then a move: the review is retired with no fresh one, and only once.
        await MoveOrchestrator(s, c, t3, "acct-b", "model-two");
        await Pass(s);
        var one = await ReviewRow(r1);
        Assert.True((bool)one["closed"]!);
        Assert.Null(one["detail"]!["retired"]!["fresh"]);
        Assert.Equal($"Review {r1} retired: the orchestrator's thread moved from acct-a to acct-b after its assessments were all in, so no fresh review is needed.",
            (string?)one["reason"]);
        Assert.Equal(r1, await NewestReview());
        Assert.False((bool)(await s.Store.SupervisionStatus(c.Id, default))["pending"]!);
        await Pass(s);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE event='supervision_retired'"));
        Assert.Equal(r1, await NewestReview());
        Assert.Equal(Dispatcher.RetiredWords(r1, null), await Refused(() => Assess(s, r1, Demo, first)));
    }
}

// Migration 148 rehearsed on a database as 147 leaves it: it adds supervision_retired to the dispatch log's event check and
// nothing else, raises no notice, and refuses in its own words before 147 and when run a second time.
public sealed class SupervisionRetiredMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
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

    [PostgresFact] public async Task Migration148_AddsTheEventName_RaisesNoNotice_AndRefusesBeforeAndTwice()
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            var retired = Migration("_supervision_retired.sql");
            await Apply(source, Before("147"));
            Assert.Equal("Migration 148 follows 147 (star record): upgrade to it first",
                (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [retired]))).MessageText);
            await Apply(source, [Migration("_star_record.sql")]);
            const string Check = "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid='dispatch_log'::regclass AND conname='dispatch_log_event_check'";
            var before = (string)(await MemoryRows.Scalar(source, Check))!;
            var notices = new List<string>();
            await Apply(source, [retired], notices);
            // Only this helper's own "schema_versions already exists" note: the migration itself says nothing.
            Assert.DoesNotContain(notices, n => !n.Contains("schema_versions", StringComparison.Ordinal));
            var after = (string)(await MemoryRows.Scalar(source, Check))!;
            Assert.Contains("'supervision_retired'", after);
            var allowed = System.Text.RegularExpressions.Regex.Matches(before, "'([a-z_]+)'").Select(m => m.Groups[1].Value).Distinct().ToArray();
            Assert.True(allowed.Length > 40, before);
            Assert.All(allowed, n => Assert.Contains($"'{n}'", after));
            await MemoryRows.Run(source, "INSERT INTO dispatch_log(event,reason) VALUES('supervision_retired','Review 1 retired.')");
            Assert.Equal("Migration 148 has run already: tell the maintainers",
                (await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [retired]))).MessageText);
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }
}
