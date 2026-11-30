using Knowledge.Connectors;

namespace Knowledge.Tests;

// Outside T3 after migration 109: with the session links gone, a session Agent Team launched for a ticket that
// claims it with a plain label, as the shared instructions tell it to, is in T3 and not outside it, while T3 lists its
// thread; once T3 no longer lists it, the claim is outside T3 again. A plain claim with no launch is listed as before.
// Every name is made up.
public sealed partial class AgentTeamDatabaseTests
{
    [PostgresFact] public async Task Outside_LaunchedSessionsPlainClaim_IsNotOutsideWhileItsThreadIsListed()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var launched = await Work(s, "hang the gate", "ready");
        // A launch from Agent Team, confirmed, that started a thread T3 lists.
        var thread = FakeT3.TwinA;
        await Scoped.Execute(fixture.Source, """
            INSERT INTO agent_actions(id,connection_id,verb,target,fingerprint,sign_in,principal_id,state,work_id,receipt)
            VALUES(gen_random_uuid(),@c,'launch',@p,repeat('e',64),1,@app,'confirmed',@w,jsonb_build_object('threadId',@t::text))
            """, ("c", c.Id), ("p", FakeT3.MappedProject), ("app", s.App), ("w", launched.Id), ("t", thread));
        Assert.Equal(1L, await Count("SELECT count(*) FROM agent_threads WHERE connection_id=@c AND thread_id=@t AND gone_at IS NULL", ("c", c.Id), ("t", thread)));
        await OutsideClaim(s, launched.Id, "DEMO launched - claude-code", null);
        var plain = await Work(s, "oil the hinge", "ready");
        await OutsideClaim(s, plain.Id, "DEMO desk - demo-helper", null);
        var outside = (await Team(s))["outside"]!.AsArray();
        Assert.DoesNotContain(outside, o => (string?)o!["work"] == launched.Id.ToString("D"));
        Assert.Contains(outside, o => (string?)o!["work"] == plain.Id.ToString("D") && (string?)o["label"] == "DEMO desk - demo-helper");
        // T3 no longer lists the launched thread: the claim is outside T3 again.
        await Scoped.Execute(fixture.Source, "UPDATE agent_threads SET gone_at=now() WHERE connection_id=@c AND thread_id=@t", ("c", c.Id), ("t", thread));
        outside = (await Team(s))["outside"]!.AsArray();
        Assert.Contains(outside, o => (string?)o!["work"] == launched.Id.ToString("D") && (string?)o["label"] == "DEMO launched - claude-code");
        Assert.Contains(outside, o => (string?)o!["work"] == plain.Id.ToString("D"));
    }
}
