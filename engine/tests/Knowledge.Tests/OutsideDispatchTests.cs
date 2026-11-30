using System.Text.Json.Nodes;
using Knowledge;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// Agents outside T3 beside dispatch as it runs (migration 108; docs/dev/work-layer.md, Outside T3): a lead's plain claim on
// its own ticket is refused in words it can act on, and its dispatch label is accepted; and the person's check of outside
// work is no lead's question: it never counts as a lead asking the owner, never raises a question's tickets behind it, and
// dispatch status never counts it as work behind a question. Every project, thread and model is made up.
public sealed partial class DispatchTests
{
    // G1: in T3 a lead verifies under its own name; after 108 a plain label is refused with words that name its dispatch
    // label, and the dispatch label is accepted.
    [PostgresFact] public async Task Outside_LeadsPlainClaimOnItsReviewTicket_Refused_ItsDispatchLabelAccepted()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (item, grant, lead) = await Handed(s, board, "Hang the gate square.");
        const string branch = "t3/demo-gate";
        Delegate(t3, lead, branch);
        await s.Runtime.ObserveAll(default);
        await Claim(s, item, grant, worker: "hanger", branch: branch);
        await WorkReports.Close(fixture.Source, s.House, item, branch: branch);
        Assert.Equal("review", await State(item));
        var refused = await Assert.ThrowsAsync<MemoryRefused>(() => new MemoryStore(fixture.Source).ClaimWork(s.House, item, null, "DEMO gate lead - claude",
            null, MemoryLogins.Mcp, default));
        Assert.Equal("refused", refused.Code);
        Assert.Equal("Rhythm's dispatch has handed this ticket to a lead in T3, so a claim outside dispatch is refused. If dispatch started you as that lead or "
            + "its worker, claim it with the dispatch label your instructions give. To work it outside dispatch, the owner ends its dispatch first "
            + $"(rhythm dispatch end {item:D} --reason <why>, or Undo its Good to go on Projects), then claim it again", refused.Message);
        var verifier = await Claim(s, item, grant, worker: "gate-lead", branch: branch);
        Assert.NotNull(verifier.Claimed);
        // What dispatch gives a lead names the label: for its workers, for its own verification, in its Review notice.
        Assert.Contains("labelled \"T3 dispatch/<approval>/<a short name for the worker> - <target name>\"", Dispatcher.LeadInstructions);
        Assert.Contains("claim the ticket after its closing report with a dispatch label of your own (\"T3 dispatch/<approval>/<your short name> - ", Dispatcher.LeadInstructions);
        Assert.Contains("claim it with a dispatch label of your own (\"T3 dispatch/<approval>/<your short name> - <target name>\"", Dispatcher.LeadLine("review"));
    }

    // H2: a lead asks the owner a question with one ticket behind it; an outside session closes its own ticket of the same
    // project, which raises the person's check. Needs you lists the check as a person action no lead follows; the lead's
    // question still has exactly its own ticket behind it; dispatch status counts one ticket behind one asking lead; and
    // the outside ticket reads as no lead's in work.dispatch.
    [PostgresFact] public async Task Outside_PersonsCheck_IsNoLeadQuestion_NotBehindAndNotCountedAsAsking()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (_, thread, behind) = await FirstLead(s, board);
        t3.Ask(thread, "request-demo-outside", FakeT3.Item("DEMO which latch for the gate?", ("Brass", null, null), ("Steel", null, null)));
        await s.Runtime.ObserveAll(default);
        await Pass(s);
        // An outside session's own ticket of the same project, no approval: claimed under a work hook's label, closed.
        var outside = await Work(s, "Paint the fence.");
        var store = new MemoryStore(fixture.Source);
        await store.ClaimWork(s.House, outside, null, "Outside/3f9a12c0 - Claude Code", await Rev(outside), MemoryLogins.Mcp, default, "feat-fence");
        var closing = await WorkReports.Close(fixture.Source, s.House, outside, branch: "feat-fence");
        Assert.Equal("owner", (string?)closing["waitingFor"]);
        await Pass(s);
        var feed = await new AgentTeam(fixture.Source, s.Runtime).Feed(s.App, null, default);
        var card = Assert.Single(feed["decisions"]!.AsArray(), d => (string?)d!["work"] == outside.ToString("D"))!;
        Assert.Equal((true, false), ((bool)card["action"]!, (bool)card["lead"]!));
        Assert.DoesNotContain(feed["questions"]!.AsArray(), q => (string?)q!["work"] == outside.ToString("D"));
        var asked = Assert.Single(feed["questions"]!.AsArray(), q => (string?)q!["thread"] == thread)!;
        Assert.Equal(1, (int?)asked["ticketsBehind"]);
        var (_, status) = await Command("", "status");
        Assert.True(status.Contains("1 wait behind a question for the owner (leads asking now: 1;"), status);
        // The outside lane holds no ticket handed to a lead, so it is outside dispatch: dispatch status names it apart, with the
        // check that waits for the owner.
        Assert.Contains($"Outside T3: 1 open lanes outside dispatch ({Demo}:feat-fence); 0 live claims outside T3 (0 labelled Outside/); 1 checks of outside work wait for you under Needs you", status);
        Assert.Empty(await s.Store.Views([outside], default, s.Runtime.Asking()));
        Assert.Equal("person", (string?)(await s.Store.Views([behind], default, s.Runtime.Asking()))[behind]["next"]);
        // Answered by the owner, the outside ticket is Done; the lead's question and its ticket behind are as they were.
        await MemoryRows.Run(fixture.Source, "SELECT work_answer_check(@p,@r,NULL,'A')", ("p", s.App), ("r", Guid.Parse((string)card["key"]!)));
        Assert.Equal("done", await State(outside));
        var after = (await Command("", "status")).Text;
        Assert.True(after.Contains("1 wait behind a question for the owner (leads asking now: 1;"), after);
        Assert.Contains("Outside T3: 0 open lanes outside dispatch; 0 live claims outside T3 (0 labelled Outside/); 0 checks of outside work wait for you under Needs you", after);
        Assert.Empty(await Untold(s, outside));
    }

    // What a pass could move for these tickets: their states, claims, approvals, lanes (and whether each is dispatch's), and how
    // many dispatch log rows and receipts name them. Equal before and after two passes: nothing moved.
    async Task<string> Moved(params Guid[] tickets) => (string)(await MemoryRows.Scalar(fixture.Source, """
        SELECT md5(concat_ws('|',
          (SELECT string_agg(w.memory_id||':'||w.state,',' ORDER BY w.memory_id) FROM memory_work w WHERE w.memory_id=ANY(@t)),
          (SELECT string_agg(c.memory_id||':'||c.claim_id||':'||c.label||':'||(c.expires_at>now()),',' ORDER BY c.memory_id) FROM memory_work_claims c WHERE c.memory_id=ANY(@t)),
          (SELECT string_agg(a.ticket||':'||coalesce(a.lead::text,'-')||':'||coalesce(a.handed_at::text,'-')||':'||coalesce(a.withdrawn_at::text,'-'),',' ORDER BY a.id)
            FROM work_approvals a WHERE a.ticket=ANY(@t)),
          (SELECT string_agg(l.id||':'||l.state||':'||array_to_string(l.tickets,';')||':'||coalesce(l.connection_id::text,'-')||':'||work_lane_dispatched(l.id),',' ORDER BY l.id)
            FROM work_lanes l WHERE l.tickets && @t),
          (SELECT count(*)::text FROM dispatch_log d WHERE d.ticket=ANY(@t)),
          (SELECT count(*)::text FROM work_receipts r WHERE r.ticket=ANY(@t))))
        """, ("t", tickets)))!;

    // A: the owner's own T3 session works on the branch of an outside lane. The pass gives the lane that T3's connection, and
    // the lane stays outside dispatch: another outside claim and a report naming the branch are accepted, dispatch status
    // names the lane, and two more passes move nothing.
    [PostgresFact] public async Task Outside_LaneAnOwnersT3SessionShares_StaysOutsideDispatch_AcrossPasses()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        const string branch = "feat-shared";
        var (a, b) = (await Work(s, "Paint the gate."), await Work(s, "Oil the gate."));
        var store = new MemoryStore(fixture.Source);
        var claim = await store.ClaimWork(s.House, a, null, "Outside/3f9a12c0 - Claude Code", await Rev(a), MemoryLogins.Mcp, default, branch);
        t3.Threads["thread-demo-owner-own"] = new() { Id = "thread-demo-owner-own", Project = FakeT3.MappedProject, Title = "DEMO owner's own session",
            Status = "running", CreatedBy = "user", Source = "app", Branch = branch, Runs = [("run-demo-own-1", "running", null)] };
        await Pass(s);
        Assert.Equal(c.Id, await MemoryRows.Scalar(fixture.Source, "SELECT connection_id FROM work_lanes WHERE tickets @> ARRAY[@t] AND state='open'", ("t", a)));
        await store.ClaimWork(s.House, b, null, "Outside/0badcafe - Codex", await Rev(b), MemoryLogins.Mcp, default, branch);
        await WorkReports.Report(fixture.Source, s.House, a, claim.Claimed!.Id, await Rev(a), "receipt", new JsonObject { ["outcome"] = "DEMO step." }, branch);
        Assert.Contains($"Outside T3: 1 open lanes outside dispatch ({Demo}:{branch}); 2 live claims outside T3 (2 labelled Outside/)", (await Command("", "status")).Text);
        var before = await Moved(a, b);
        await Pass(s);
        await Pass(s);
        Assert.Equal(before, await Moved(a, b));
    }

    // C: an outside claim on an approved ticket never handed (dispatch paused when it was approved). Dispatch on, two passes
    // tell the orchestrator nothing, hand nothing and leave the claim; released, the next pass hands it to the project's lead.
    [PostgresFact] public async Task Outside_ClaimOnAnApprovedTicket_TwoPassesHandNothing_ThenItIsHandedAfterRelease()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (lead, _, _) = await FirstLead(s, board);
        await s.Store.SetMode(s.App, c.Id, DispatchSettings.Paused, "DEMO", default);
        var t = await Work(s, "Mend the fence.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{t}");
        Assert.Null(await LeadOf(t));
        var store = new MemoryStore(fixture.Source);
        var claim = await store.ClaimWork(s.House, t, null, "Outside/3f9a12c0 - Claude Code", await Rev(t), MemoryLogins.Mcp, default, "feat-fence");
        await s.Store.SetMode(s.App, c.Id, DispatchSettings.On, "DEMO", default);
        var before = await Moved(t);
        await Pass(s);
        await Pass(s);
        Assert.Equal(before, await Moved(t));
        Assert.Null(await LeadOf(t));
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND ticket=@t", ("t", t)));
        await store.ReleaseWork(s.House, t, claim.Claimed!.Id, MemoryLogins.Mcp, default);
        await Pass(s);
        Assert.Equal(lead, await LeadOf(t));
    }

    // Item 3 of the second review: the case C accepts, with a branch. The outside session claimed the approved ticket on its
    // branch and released it, so it is Ready in that lane; handed, the lead hears of its arrival and, once, that work on it
    // stopped in its lane, in words that are true though no worker of the lead's touched it. Two more passes add nothing.
    [PostgresFact] public async Task Outside_ApprovedClaimedOnABranch_ReleasedThenHanded_LeadToldItsArrivalAndOnceThatWorkStopped()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (lead, thread, _) = await FirstLead(s, board);
        await s.Store.SetMode(s.App, c.Id, DispatchSettings.Paused, "DEMO", default);
        var t = await Work(s, "Mend the fence.");
        await Receipt(s, board, $"dispatch/1 {Demo} +{t}");
        var store = new MemoryStore(fixture.Source);
        var claim = await store.ClaimWork(s.House, t, null, "Outside/3f9a12c0 - Claude Code", await Rev(t), MemoryLogins.Mcp, default, "feat-fence");
        await s.Store.SetMode(s.App, c.Id, DispatchSettings.On, "DEMO", default);
        await Pass(s);
        await store.ReleaseWork(s.House, t, claim.Claimed!.Id, MemoryLogins.Mcp, default);
        Assert.Equal("ready", await State(t));
        await Pass(s);
        Assert.Equal(lead, await LeadOf(t));
        await Pass(s);
        await Pass(s);
        Assert.Equal([("arrival", "lead"), ("interrupted", "lead")], (await Notices(t)).Select(n => (n.Event, n.Role)).ToList());
        var said = Assert.Single(t3.Threads[thread].Items, m => m.Text.Contains($"- interrupted on ticket {t:D}")).Text;
        Assert.Contains("work on it stopped before a closing report: a claim on it was released in its lane (a worker's, or one from before it was "
            + "handed to you), or it was cancelled. Continue it, give it to another worker, or record why not.", said);
        Assert.DoesNotContain("its worker stopped", said);
        var before = await Moved(t);
        await Pass(s);
        await Pass(s);
        Assert.Equal(before, await Moved(t));
    }

    // D: a milestone the owner appointed a lead to by hand. A work hook's label is refused there; the lead's own plain label is
    // accepted (no dispatch label can take a milestone), and two passes move nothing.
    [PostgresFact] public async Task Outside_LeadsPlainClaimOnItsAppointedMilestone_Accepted_TwoPassesMoveNothing()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        var m = await Work(s, "Milestone: the garden is ready", type: "feature");
        await s.Store.AppointOwner(await Operator(), c.Id, m, await Rev(m), FakeT3.Lead, "DEMO appointed by hand", default);
        await Pass(s);
        var store = new MemoryStore(fixture.Source);
        Assert.StartsWith("Rhythm's dispatch has handed this ticket to a lead in T3",
            await Refused(() => store.ClaimWork(s.House, m, null, "Outside/3f9a12c0 - Claude Code", null, MemoryLogins.Mcp, default)));
        var claim = await store.ClaimWork(s.House, m, null, "DEMO garden lead - claude", null, MemoryLogins.Mcp, default);
        Assert.NotNull(claim.Claimed);
        var before = await Moved(m);
        await Pass(s);
        await Pass(s);
        Assert.Equal(before, await Moved(m));
    }

    async Task<IReadOnlyList<string>> Untold(Stack s, Guid ticket) =>
        [.. (await MemoryRows.Scalar(fixture.Source, "SELECT string_agg(event,',') FROM dispatch_log WHERE kind='notice' AND ticket=@t AND told_at IS NULL", ("t", ticket)) as string ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries)];
}
