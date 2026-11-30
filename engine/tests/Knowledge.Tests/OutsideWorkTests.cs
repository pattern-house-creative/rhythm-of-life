using System.Text.Json.Nodes;
using Knowledge;
using Npgsql;

namespace Knowledge.Tests;

// Agents outside T3 (docs/dev/work-layer.md, Outside T3; migration 108) on a real database: a plain claim through an AI
// client needs no approval and is refused only where it would collide with dispatch, each case of the rule by its own
// test; and the person's check a closing report under a work hook's label raises, what its answer moves and what it never
// is (a ship check, a lead's). Dispatch is seeded as rows, as release B leaves them. Every project, thread and label is
// made up.
[Collection(SharedStateCollection.Name)]
public sealed class OutsideWorkTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    NpgsqlDataSource S => fixture.Source;
    const string Hooked = "Outside/3f9a12c0 - Claude Code", Branch = "feat-x", DispatchBranch = "t3/ow-lane";
    static readonly MemoryCall App = new("app", "DEMO app");

    sealed record Env(Guid House, Guid App, Guid Connection, Guid Lead, Guid Project, string Slug, MemoryStore Store);

    // A household, a T3 that dispatches one fresh project (paused, so nothing moves by itself) and that project's running lead.
    async Task<Env> Setup(string mode = "paused")
    {
        TestSettings.Use();
        var app = (await new Principals(S).SyncApp(Principals.NewToken(), default))!.Value;
        var tag = Guid.NewGuid().ToString("N")[..8];
        var house = await Scoped.Principal(S, "ow-house-" + tag, "harness");
        var slug = "ow-" + tag;
        var (project, connection, lead) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await MemoryRows.Run(S, """
            INSERT INTO memory_projects(id,subject_id,slug,name) VALUES(@p,'household',@s,'DEMO outside project');
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,managed_by,mode,account,settings)
              VALUES(@c,'t3','runtime','household','DEMO T3','rhythm','operate','env-'||@s,jsonb_build_object('projects',jsonb_build_object('proj-ow',jsonb_build_object('collection',@s))));
            INSERT INTO dispatch_settings(connection_id,mode) VALUES(@c,@mode);
            INSERT INTO dispatch_leads(id,connection_id,project_id,t3_project,title,thread,state,source)
              VALUES(@l,@c,@p,'proj-ow','DEMO lead','thread-ow-'||@s,'running','orchestrator');
            """, ("p", project), ("s", slug), ("c", connection), ("l", lead), ("mode", mode));
        return new(house, app, connection, lead, project, slug, new MemoryStore(S));
    }

    async Task<Guid> Work(Env e, string words, string type = "task", string state = "ready") =>
        (await e.Store.CreateWork(e.House, new((words.StartsWith("Milestone:") ? "" : "DEMO: ") + words, Project: e.Slug), type, state, null, null,
            MemoryLogins.Mcp, default)).Write.Id;

    // An approval in force as dispatch keeps it: never handed, handed to a lead, or handed and given back.
    async Task<Guid> Approve(Guid ticket, Guid? lead = null, bool handed = false, bool givenBack = false)
    {
        var grant = Guid.NewGuid();
        await MemoryRows.Run(S, """
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_at,lead,handed_at,given_back_at)
            SELECT m.id,m.project_id,@g,'board',m.revision,now()-interval '1 hour',@l,CASE WHEN @h THEN now()-interval '50 minutes' END,CASE WHEN @b THEN now() END
            FROM memories m WHERE m.id=@t
            """, ("g", grant), ("l", lead), ("h", handed || lead is not null || givenBack), ("b", givenBack), ("t", ticket));
        return grant;
    }

    Task<int> Rev(Guid id) => WorkReports.Revision(S, id);
    async Task<string> State(Guid id) => (string)(await MemoryRows.Scalar(S, "SELECT state FROM memory_work WHERE memory_id=@i", ("i", id)))!;
    async Task<long> Count(string sql, params (string, object?)[] args) => Convert.ToInt64(await MemoryRows.Scalar(S, sql, args));
    async Task<string?> Lane(Guid id) => await MemoryRows.Scalar(S, "SELECT branch FROM work_lanes WHERE state='open' AND tickets @> ARRAY[@i]", ("i", id)) as string;

    async Task<MemoryWorkWritten> Plain(Env e, Guid id, string label = Hooked, string? branch = null, Guid? principal = null, MemoryCall? call = null) =>
        await e.Store.ClaimWork(principal ?? e.House, id, null, label, await Rev(id), call ?? MemoryLogins.Mcp, default, branch);

    async Task<MemoryWorkWritten> Dispatched(Env e, Guid id, Guid grant, string worker = "demo-worker", string branch = DispatchBranch) =>
        await e.Store.ClaimWork(e.House, id, null, $"T3 dispatch/{grant:D}/{worker} - alpha", await Rev(id), MemoryLogins.Mcp, default, branch);

    static async Task<MemoryRefused> Refusal(Func<Task> act) => await Assert.ThrowsAsync<MemoryRefused>(act);

    static string HandedWords(Guid ticket) =>
        "Rhythm's dispatch has handed this ticket to a lead in T3, so a claim outside dispatch is refused. If dispatch started you as that lead or its worker, "
        + "claim it with the dispatch label your instructions give. To work it outside dispatch, the owner ends its dispatch first (rhythm dispatch end "
        + $"{ticket:D} --reason <why>, or Undo its Good to go on Projects), then claim it again";

    static string LaneWords(string branch) => $"Branch {branch} is a lane Rhythm's dispatch works in T3: claim this ticket on a branch of your own";

    async Task<JsonObject> Close(Env e, Guid ticket, string? branch = Branch, Guid? report = null, IReadOnlyList<WorkReportItem>? also = null) =>
        await WorkReports.Report(S, e.House, ticket, await WorkReports.LiveClaim(S, ticket), await Rev(ticket), "closing",
            new JsonObject { ["outcome"] = "DEMO work done." }, branch, report, also);

    async Task<Guid?> Check(Guid ticket) => await MemoryRows.Scalar(S,
        "SELECT id FROM work_receipts WHERE source='outside' AND kind='check' AND ticket=@t ORDER BY sequence DESC LIMIT 1", ("t", ticket)) as Guid?;

    Task Answer(Env e, Guid check, string choice) => MemoryRows.Run(S, "SELECT work_answer_check(@p,@r,NULL,@c)", ("p", e.App), ("r", check), ("c", choice));

    // ---- the claim (section 3.2, case by case) ----

    // Case 1: no approval, accepted as today.
    [PostgresFact] public async Task PlainClaim_NoApproval_Accepted()
    {
        var e = await Setup();
        var t = await Work(e, "add the export button");
        var claim = await Plain(e, t, branch: Branch);
        Assert.Equal(Hooked, claim.Claimed!.Label);
        Assert.Equal(("active", Branch), (await State(t), await Lane(t)));
        Assert.Null(await MemoryRows.Scalar(S, "SELECT connection_id FROM work_lanes WHERE tickets @> ARRAY[@t]", ("t", t)));
    }

    // Case 2: approved, never handed: accepted, the approval stays; dispatch skips it while it is claimed, and once it is
    // released it is a candidate again (the hand itself, with dispatch on: OutsideDispatchTests).
    [PostgresFact] public async Task PlainClaim_ApprovedNotHanded_Accepted_DispatchSkipsItWhileHeld_ACandidateAgainAfterRelease()
    {
        var e = await Setup();
        var t = await Work(e, "fix the empty state");
        await Approve(t);
        var claim = await Plain(e, t);
        Assert.Equal("active", await State(t));
        // Dispatch skips it: claimed, it is Active, not Ready.
        Assert.Equal("not_ready", await MemoryRows.Scalar(S, "SELECT dispatch_ineligible(@t)", ("t", t)));
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_candidates(@c) WHERE ticket=@t", ("c", e.Connection), ("t", t)));
        await e.Store.ReleaseWork(e.House, t, claim.Claimed!.Id, MemoryLogins.Mcp, default);
        Assert.Equal("ready", await State(t));
        Assert.Equal(1L, await Count("SELECT count(*) FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL", ("t", t)));
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_candidates(@c) WHERE ticket=@t", ("c", e.Connection), ("t", t)));
    }

    // Case 3: handed to a running lead: refused in words an outside session and a dispatch agent can each act on; nothing
    // changes.
    [PostgresFact] public async Task PlainClaim_HandedToLead_Refused_WithWords()
    {
        var e = await Setup();
        var t = await Work(e, "write the release notes");
        await Approve(t, e.Lead);
        var before = await Rev(t);
        var refused = await Refusal(() => Plain(e, t, branch: Branch));
        Assert.Equal(("refused", HandedWords(t)), (refused.Code, refused.Message));
        Assert.Equal(("ready", before), (await State(t), await Rev(t)));
        Assert.Equal(0L, await Count("SELECT count(*) FROM memory_work_claims WHERE memory_id=@t", ("t", t)));
        Assert.Null(await Lane(t));
        // An unlabelled claim (the client's name) is a plain claim too.
        Assert.Equal("refused", (await Refusal(() => e.Store.ClaimWork(e.House, t, null, null, before, MemoryLogins.Mcp, default))).Code);
    }

    // A handed ticket moved to another project has no approval in force there, as dispatch reads it (work_current_grant): no
    // dispatch label can claim it, so a plain claim is accepted, and the lane its lead's worker opened is no longer dispatch's.
    // Moved back, the approval is in force again: the lane is dispatch's again and a plain claim is refused again.
    [PostgresFact] public async Task PlainClaim_HandedTicketMovedToAnotherProject_Accepted_MovedBack_RefusedAgain()
    {
        var e = await Setup();
        var (t, grant) = await DispatchLane(e);
        var lane = (Guid)(await MemoryRows.Scalar(S, "SELECT id FROM work_lanes WHERE tickets @> ARRAY[@t] AND state='open'", ("t", t)))!;
        var claimed = await WorkReports.LiveClaim(S, t);
        await e.Store.ReleaseWork(e.House, t, claimed, MemoryLogins.Mcp, default);
        Assert.Equal((object)true, await MemoryRows.Scalar(S, "SELECT work_lane_dispatched(@l)", ("l", lane)));
        var other = "ow-other-" + Guid.NewGuid().ToString("N")[..6];
        Task Move(string? slug) => MemoryRows.Run(S, "UPDATE memories SET project_id=(SELECT id FROM memory_projects WHERE slug=@s) WHERE id=@t", ("s", slug), ("t", t));
        await MemoryRows.Run(S, "INSERT INTO memory_projects(id,subject_id,slug,name) VALUES(gen_random_uuid(),'household',@s,'DEMO other project')", ("s", other));
        await Move(other);
        Assert.Null(await MemoryRows.Scalar(S, "SELECT work_current_grant(@t)", ("t", t)));
        Assert.Equal("This approval is not in force: check verify_grant and ask your lead", (await Refusal(() => Dispatched(e, t, grant, branch: "t3/ow-moved"))).Message);
        Assert.Equal((object)false, await MemoryRows.Scalar(S, "SELECT work_lane_dispatched(@l)", ("l", lane)));
        var claim = await Plain(e, t);
        Assert.Equal(("active", Hooked), (await State(t), claim.Claimed!.Label));
        await e.Store.ReleaseWork(e.House, t, claim.Claimed.Id, MemoryLogins.Mcp, default);
        await Move(e.Slug);
        Assert.Equal(grant, await MemoryRows.Scalar(S, "SELECT work_current_grant(@t)", ("t", t)));
        Assert.Equal((object)true, await MemoryRows.Scalar(S, "SELECT work_lane_dispatched(@l)", ("l", lane)));
        Assert.Equal(HandedWords(t), (await Refusal(() => Plain(e, t))).Message);
    }

    // Case 3, its lead gone: a closed lead still on the approval, or started work, is still dispatch's.
    [PostgresFact] public async Task PlainClaim_HandedLeadClosedStarted_Refused()
    {
        var e = await Setup();
        var closed = Guid.NewGuid();
        await MemoryRows.Run(S, """
            INSERT INTO dispatch_leads(id,connection_id,project_id,t3_project,title,thread,state,source,closed_at)
            VALUES(@l,@c,@p,'proj-ow','DEMO old lead','thread-ow-old','closed','orchestrator',now())
            """, ("l", closed), ("c", e.Connection), ("p", e.Project));
        var t = await Work(e, "port the settings", state: "active");
        await Approve(t, closed);
        Assert.Equal(HandedWords(t), (await Refusal(() => Plain(e, t))).Message);
        // Handed, its lead taken off, and started: dispatch's gap view hands it to the orchestrator, so it stays dispatch's.
        var started = await Work(e, "port the export", state: "active");
        await Approve(started, handed: true);
        Assert.Equal(HandedWords(started), (await Refusal(() => Plain(e, started))).Message);
        // Still Ready, but inside an open lane: started too.
        var laned = await Work(e, "port the import");
        await e.Store.ClaimWork(e.House, laned, null, "DEMO desk - demo-agent", await Rev(laned), MemoryLogins.Mcp, default, "feat-old");
        var claim = (Guid)(await MemoryRows.Scalar(S, "SELECT claim_id FROM memory_work_claims WHERE memory_id=@t", ("t", laned)))!;
        await e.Store.ReleaseWork(e.House, laned, claim, MemoryLogins.Mcp, default);
        await Approve(laned, handed: true);
        Assert.Equal(HandedWords(laned), (await Refusal(() => Plain(e, laned))).Message);
    }

    // A milestone handed to a lead by hand: dispatch's claim check refuses every dispatch label there, so its lead keeps its
    // plain claim (else it could not claim it at all); a work hook's label is never that lead's, and is refused.
    [PostgresFact] public async Task PlainClaim_HandedMilestone_LeadsPlainLabelAccepted_HookedLabelRefused()
    {
        var e = await Setup();
        var m = await Work(e, "Milestone: the export release (DEMO)", type: "feature");
        var grant = await Approve(m, e.Lead);
        Assert.Contains("is a milestone", (await Refusal(() => Dispatched(e, m, grant))).Message);
        Assert.Equal(HandedWords(m), (await Refusal(() => Plain(e, m))).Message);
        Assert.Equal(0L, await Count("SELECT count(*) FROM memory_work_claims WHERE memory_id=@t", ("t", m)));
        await Plain(e, m, label: "DEMO lead - claude");
        Assert.Equal("active", await State(m));
    }

    // P3: a ticket handed the ordinary way, worked in dispatch's lane, that comes to wait on other work after its worker's
    // claim lapsed, is still dispatch's: an outside claim on it, on dispatch's own branch, is refused.
    [PostgresFact] public async Task PlainClaim_HandedTicketThatCameToWait_Refused()
    {
        var e = await Setup();
        var t = await Work(e, "build the export job");
        var grant = await Approve(t, e.Lead);
        await Dispatched(e, t, grant);
        await MemoryRows.Run(S, "UPDATE memory_work_claims SET claimed_at=now()-interval '3 hours',renewed_at=now()-interval '3 hours',expires_at=now()-interval '1 minute' WHERE memory_id=@t", ("t", t));
        var first = await Work(e, "lay the schema");
        await e.Store.Link(e.House, t, first, MemoryWork.DependsOn, null, MemoryLogins.Mcp, default, work: true);
        Assert.Equal(HandedWords(t), (await Refusal(() => Plain(e, t, branch: DispatchBranch))).Message);
        Assert.Equal(HandedWords(t), (await Refusal(() => Plain(e, t, label: "DEMO lead - claude"))).Message);
        Assert.Equal(0L, await Count("SELECT count(*) FROM memory_work_claims WHERE memory_id=@t AND expires_at>now()", ("t", t)));
    }

    // Case 4 (P2): handed and given back before it started is refused too: made Active by the claim it would be started work
    // without a lead, which the next pass routes to a lead under the outside claim, two agents on one ticket.
    [PostgresFact] public async Task PlainClaim_GivenBackUnstarted_Refused()
    {
        var e = await Setup();
        var t = await Work(e, "tidy the footer");
        await Approve(t, givenBack: true);
        Assert.Equal(HandedWords(t), (await Refusal(() => Plain(e, t, branch: Branch))).Message);
        Assert.Equal("ready", await State(t));
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_owner_gaps WHERE item=@t", ("t", t)));
        Assert.Null(await Lane(t));
    }

    // Case 5: an outside lane takes another outside ticket on its branch.
    [PostgresFact] public async Task PlainClaim_OutsideLane_Joins()
    {
        var e = await Setup();
        var (a, b) = (await Work(e, "add the export button"), await Work(e, "add the import button"));
        await Plain(e, a, branch: Branch);
        await Plain(e, b, label: "Outside/0badcafe - Codex", branch: Branch);
        Assert.Equal(1L, await Count("SELECT count(*) FROM work_lanes WHERE state='open' AND tickets @> ARRAY[@a,@b] AND connection_id IS NULL", ("a", a), ("b", b)));
        // A ticket already in a lane names that lane's branch, as today.
        Assert.Contains("already works in lane on branch feat-x", (await Refusal(async () =>
        {
            var claim = (Guid)(await MemoryRows.Scalar(S, "SELECT claim_id FROM memory_work_claims WHERE memory_id=@t", ("t", a)))!;
            await e.Store.ReleaseWork(e.House, a, claim, MemoryLogins.Mcp, default);
            await Plain(e, a, branch: "feat-other");
        })).Message);
    }

    // A T3 lane: a dispatched worker's claim opened it on its branch.
    async Task<(Guid Ticket, Guid Grant)> DispatchLane(Env e)
    {
        var d = await Work(e, "build the export job");
        var grant = await Approve(d, e.Lead);
        await Dispatched(e, d, grant);
        Assert.Equal(e.Connection, await MemoryRows.Scalar(S, "SELECT connection_id FROM work_lanes WHERE branch=@b AND state='open' AND project_id=@p",
            ("b", DispatchBranch), ("p", e.Project)));
        return (d, grant);
    }

    // Case 6: naming the branch of a lane dispatch works is refused, whatever the ticket; nothing changes.
    [PostgresFact] public async Task PlainClaim_DispatchedLaneBranch_Refused()
    {
        var e = await Setup();
        await DispatchLane(e);
        var t = await Work(e, "polish the export");
        var refused = await Refusal(() => Plain(e, t, branch: DispatchBranch));
        Assert.Equal(("refused", LaneWords(DispatchBranch)), (refused.Code, refused.Message));
        Assert.Equal("ready", await State(t));
        Assert.Equal(0L, await Count("SELECT count(*) FROM memory_work_claims WHERE memory_id=@t", ("t", t)));
        // An approved ticket not handed is no lead's either.
        var approved = await Work(e, "polish the import");
        await Approve(approved);
        Assert.Equal(LaneWords(DispatchBranch), (await Refusal(() => Plain(e, approved, branch: DispatchBranch))).Message);
    }

    // Case 6 by report: report_work naming that branch is refused the same way, and writes nothing.
    [PostgresFact] public async Task PlainReport_DispatchedLaneBranch_Refused()
    {
        var e = await Setup();
        await DispatchLane(e);
        var t = await Work(e, "polish the export");
        var claim = await Plain(e, t);
        var refused = await Refusal(() => WorkReports.Report(S, e.House, t, claim.Claimed!.Id, claim.Write.Revision, "receipt",
            new JsonObject { ["outcome"] = "DEMO step." }, DispatchBranch));
        Assert.Equal(("refused", LaneWords(DispatchBranch)), (refused.Code, refused.Message));
        Assert.Equal(0L, await Count("SELECT count(*) FROM work_receipts WHERE ticket=@t", ("t", t)));
    }

    // Case 7: a milestone is claimed as today, stops at Review, and the person's check closes it.
    [PostgresFact] public async Task PlainClaim_Milestone_Accepted()
    {
        var e = await Setup();
        var m = await Work(e, "Milestone: the export release (DEMO)", type: "feature");
        await Plain(e, m, branch: Branch);
        Assert.Equal("active", await State(m));
        await Close(e, m);
        Assert.Equal("review", await State(m));
        await Answer(e, (await Check(m))!.Value, "A");
        Assert.Equal("done", await State(m));
    }

    // Case 8: a ticket that waits on open work is claimed as today.
    [PostgresFact] public async Task PlainClaim_Blocked_Accepted()
    {
        var e = await Setup();
        var (first, then) = (await Work(e, "lay the schema"), await Work(e, "fill the schema"));
        await e.Store.Link(e.House, then, first, MemoryWork.DependsOn, null, MemoryLogins.Mcp, default, work: true);
        await Plain(e, then, branch: Branch);
        Assert.Equal("active", await State(then));
    }

    // A person's claim (the app, the terminal) is never refused by the rule: the owner can always override.
    [PostgresFact] public async Task PersonClaim_HandedToLead_NotRefused()
    {
        var e = await Setup();
        var t = await Work(e, "check the copy");
        await Approve(t, e.Lead);
        var claim = await Plain(e, t, label: "DEMO owner", principal: e.App, call: App);
        Assert.NotNull(claim.Claimed);
        Assert.Equal("active", await State(t));
    }

    // Lesson 3: the rule reads the new claim's own approval and lane, never the row it overwrites.
    [PostgresFact] public async Task ExpiredDispatchedRow_DoesNotDecide_NewClaimChecked()
    {
        var e = await Setup();
        // A dispatched claim that ran out, its approval withdrawn since: the new plain claim is accepted.
        var (d, _) = await DispatchLane(e);
        await MemoryRows.Run(S, """
            UPDATE memory_work_claims SET claimed_at=now()-interval '3 hours',renewed_at=now()-interval '3 hours',expires_at=now()-interval '1 minute' WHERE memory_id=@t;
            UPDATE work_approvals SET withdrawn_at=now(),withdrawn_how='owner' WHERE ticket=@t;
            """, ("t", d));
        await Plain(e, d);
        Assert.Equal(Hooked, await MemoryRows.Scalar(S, "SELECT label FROM memory_work_claims WHERE memory_id=@t AND expires_at>now()", ("t", d)));
        // A plain claim that ran out on a ticket handed to a lead since: the new plain claim is refused.
        var t = await Work(e, "wire the export");
        await Plain(e, t);
        await MemoryRows.Run(S, """
            UPDATE memory_work_claims SET claimed_at=now()-interval '3 hours',renewed_at=now()-interval '3 hours',expires_at=now()-interval '1 minute' WHERE memory_id=@t
            """, ("t", t));
        await Approve(t, e.Lead);
        Assert.Equal(HandedWords(t), (await Refusal(() => Plain(e, t))).Message);
    }

    // A renewal is never checked again: a claim made before the ticket was handed runs until it ends.
    [PostgresFact] public async Task Renewal_NotRechecked()
    {
        var e = await Setup();
        var t = await Work(e, "rename the export");
        await Approve(t);
        var claim = await Plain(e, t);
        await MemoryRows.Run(S, "UPDATE work_approvals SET lead=@l,handed_at=now() WHERE ticket=@t AND withdrawn_at IS NULL", ("l", e.Lead), ("t", t));
        var renewed = await e.Store.ClaimWork(e.House, t, claim.Claimed!.Id, Hooked, await Rev(t), MemoryLogins.Mcp, default);
        Assert.True(renewed.Claimed!.Renewed);
    }

    // Good to go on a ticket an outside session holds is refused as today.
    [PostgresFact] public async Task GoodToGo_OnOutsideClaim_Refused()
    {
        var e = await Setup();
        var draft = new DashboardDraft("Projects", "", "<p>Projects</p>", [new("sessions", "sessions", null!)], "First version.", []);
        var (board, _) = await new DashboardStore(S).Save(e.House, null, null, draft, [], "First version.", default);
        await MemoryRows.Run(S, "UPDATE dispatch_settings SET board=@b WHERE connection_id=@c", ("b", board), ("c", e.Connection));
        var t = await Work(e, "localise the export");
        await Plain(e, t, branch: Branch);
        var entry = Guid.NewGuid();
        var note = $"dispatch/1 {e.Slug} +{t}";
        var failed = await Assert.ThrowsAsync<PostgresException>(() => MemoryRows.Run(S, """
            INSERT INTO resources(id,subject_id,provider,external_id,kind,scope,title,content,checksum,source_updated_at,status,local_date,timezone,metadata)
            VALUES(@e,'household','log','t3-work-dispatch:'||@e,'log-entry','shared','Work log · note','',md5(@n),now(),'current',current_date,'UTC',
              jsonb_build_object('log','t3-work-dispatch','note',@n));
            INSERT INTO dashboard_writes(id,dashboard_id,version,name,kind,target,summary,after,entry,written_by,subject_id,written_at)
            VALUES(gen_random_uuid(),@b,1,'handoffDispatch','log',jsonb_build_object('log','t3-work-dispatch','subject','household'),'Work log saved',
              jsonb_build_object('note',@n,'date',install_today()),@e,@p,'household',clock_timestamp())
            """, ("e", entry), ("n", note), ("b", board), ("p", e.App)));
        Assert.Contains("This task can no longer be handed off. Refresh Projects", failed.MessageText);
        Assert.Equal(0L, await Count("SELECT count(*) FROM work_approvals WHERE ticket=@t", ("t", t)));
    }

    // A ticket released from a lane outside dispatch and handed to a lead since: its dispatched claim on that branch gives the
    // lane its T3, so dispatch renews the claim while the lead's thread works the lane, and the pin check applies to the next
    // join.
    [PostgresFact] public async Task DispatchedClaim_InOutsideLane_SetsLaneT3_AndIsRenewed()
    {
        var e = await Setup();
        var t = await Work(e, "add the share sheet");
        var claim = await Plain(e, t, branch: Branch);
        await e.Store.ReleaseWork(e.House, t, claim.Claimed!.Id, MemoryLogins.Mcp, default);
        Assert.Equal(("ready", Branch), (await State(t), await Lane(t)));
        var grant = await Approve(t, e.Lead);
        await Dispatched(e, t, grant, branch: Branch);
        Assert.Equal(e.Connection, await MemoryRows.Scalar(S, "SELECT connection_id FROM work_lanes WHERE tickets @> ARRAY[@t] AND state='open'", ("t", t)));
        var system = await new Principals(S).System("dispatch", default);
        // Not "no_lane": the lane is this T3's now. With no thread of it running, the claim is not renewed.
        Assert.Equal("idle", await MemoryRows.Scalar(S, "SELECT dispatch_renew(@p,@c,@t)", ("p", system), ("c", e.Connection), ("t", t)));
        // The lead's thread runs on the lane and the claim has under 75 minutes left: renewed for its two hours again.
        await MemoryRows.Run(S, """
            INSERT INTO agent_threads(connection_id,thread_id,project_id,collection,status,branch,first_seen_at,observed_at)
              SELECT @c,l.thread,'proj-ow',@s,'running',@b,now(),now() FROM dispatch_leads l WHERE l.id=@l;
            UPDATE work_lanes SET threads=threads||(SELECT thread FROM dispatch_leads WHERE id=@l) WHERE tickets @> ARRAY[@t] AND state='open';
            UPDATE memory_work_claims SET expires_at=now()+interval '30 minutes' WHERE memory_id=@t;
            """, ("c", e.Connection), ("s", e.Slug), ("b", Branch), ("l", e.Lead), ("t", t));
        Assert.Equal("renewed", await MemoryRows.Scalar(S, "SELECT dispatch_renew(@p,@c,@t)", ("p", system), ("c", e.Connection), ("t", t)));
        Assert.True(Convert.ToBoolean(await MemoryRows.Scalar(S, "SELECT expires_at>now()+interval '110 minutes' FROM memory_work_claims WHERE memory_id=@t", ("t", t))));
        // The lane is dispatch's now: another outside ticket naming its branch is refused.
        var other = await Work(e, "add the share icon");
        Assert.Equal(LaneWords(Branch), (await Refusal(() => Plain(e, other, branch: Branch))).Message);
    }

    // P1: a lane's T3 connection alone never makes it dispatch's. Any fresh T3 thread of the project on the branch gives a lane
    // its connection at each observation, whoever started it (the owner's own, here); while the lane holds no ticket handed to
    // a lead it stays outside dispatch: another outside claim and a report naming its branch are accepted, observed again or not.
    [PostgresFact] public async Task Lane_GivenATBySomeonesThread_StaysOutsideDispatch()
    {
        var e = await Setup();
        var (a, b) = (await Work(e, "add the export button"), await Work(e, "add the import button"));
        var claim = await Plain(e, a, branch: Branch);
        await MemoryRows.Run(S, """
            INSERT INTO agent_threads(connection_id,thread_id,project_id,collection,status,branch,first_seen_at,observed_at)
            VALUES(@c,'thread-owner-own-'||@s,'proj-ow',@s,'idle',@b,now(),now())
            """, ("c", e.Connection), ("s", e.Slug), ("b", Branch));
        await MemoryRows.Scalar(S, "SELECT work_lane_observe(@c)", ("c", e.Connection));
        var lane = (Guid)(await MemoryRows.Scalar(S, "SELECT id FROM work_lanes WHERE tickets @> ARRAY[@t] AND state='open'", ("t", a)))!;
        Assert.Equal(e.Connection, await MemoryRows.Scalar(S, "SELECT connection_id FROM work_lanes WHERE id=@l", ("l", lane)));
        Assert.Equal(false, await MemoryRows.Scalar(S, "SELECT work_lane_dispatched(@l)", ("l", lane)));
        await Plain(e, b, label: "Outside/0badcafe - Codex", branch: Branch);
        await WorkReports.Report(S, e.House, a, claim.Claimed!.Id, await Rev(a), "receipt", new JsonObject { ["outcome"] = "DEMO step." }, Branch);
        Assert.Equal(1L, await Count("SELECT count(*) FROM work_lanes WHERE id=@l AND tickets @> ARRAY[@a,@b]", ("l", lane), ("a", a), ("b", b)));
        foreach (var _ in new[] { 1, 2 }) await MemoryRows.Scalar(S, "SELECT work_lane_observe(@c)", ("c", e.Connection));
        Assert.Equal(false, await MemoryRows.Scalar(S, "SELECT work_lane_dispatched(@l)", ("l", lane)));
        var c = await Work(e, "add the print button");
        await Plain(e, c, branch: Branch);
        Assert.Equal(Branch, await Lane(c));
    }

    // Its mirror: a lane that holds a ticket handed to a lead is dispatch's, and refuses an outside ticket on its branch.
    [PostgresFact] public async Task Lane_HoldingALeadsTicket_RefusesAnOutsideTicket()
    {
        var e = await Setup();
        var (d, _) = await DispatchLane(e);
        var lane = (Guid)(await MemoryRows.Scalar(S, "SELECT id FROM work_lanes WHERE tickets @> ARRAY[@t] AND state='open'", ("t", d)))!;
        Assert.Equal(true, await MemoryRows.Scalar(S, "SELECT work_lane_dispatched(@l)", ("l", lane)));
        var t = await Work(e, "polish the export");
        Assert.Equal(LaneWords(DispatchBranch), (await Refusal(() => Plain(e, t, branch: DispatchBranch))).Message);
        // Its approval withdrawn, the lane holds no lead's ticket: it is outside dispatch, connection or not.
        await MemoryRows.Run(S, "UPDATE work_approvals SET withdrawn_at=now(),withdrawn_how='owner' WHERE ticket=@t", ("t", d));
        Assert.Equal(false, await MemoryRows.Scalar(S, "SELECT work_lane_dispatched(@l)", ("l", lane)));
        await Plain(e, t, branch: DispatchBranch);
        Assert.Equal(DispatchBranch, await Lane(t));
    }

    // P4: a lead taking back the Active ticket of a worker whose dispatched claim ran out. Its plain claim is refused, and its
    // dispatch label too while the ticket names that worker; clearing the assignee, as its missing_outcome and interrupted
    // notices now tell it, lets its dispatch label through.
    [PostgresFact] public async Task Lead_RecoversItsStoppedWorkersTicket_ByClearingTheAssignee()
    {
        var e = await Setup();
        var t = await Work(e, "wire the export job");
        var grant = await Approve(t, e.Lead);
        await Dispatched(e, t, grant);
        await MemoryRows.Run(S, "UPDATE memory_work_claims SET claimed_at=now()-interval '3 hours',renewed_at=now()-interval '3 hours',expires_at=now()-interval '1 minute' WHERE memory_id=@t", ("t", t));
        Assert.Equal("active", await State(t));
        Assert.Equal(HandedWords(t), (await Refusal(() => Plain(e, t, label: "DEMO lead - claude"))).Message);
        var own = await Refusal(() => e.Store.ClaimWork(e.House, t, null, $"T3 dispatch/{grant:D}/demo-lead - alpha", null, MemoryLogins.Mcp, default, DispatchBranch));
        Assert.Contains("Another worker (demo-worker) has this ticket in progress", own.Message);
        foreach (var kind in new[] { "missing_outcome", "interrupted" })
            Assert.Contains("Once that claim has ended, if your claim on it is refused as another worker's, clear its assignee with update_work (clear [\"assignee\"], "
                + "at the revision you read), then claim it under your dispatch label.", Connectors.Dispatcher.LeadLine(kind));
        await e.Store.UpdateWork(e.House, t, null, null, null, false, null, await Rev(t), MemoryLogins.Mcp, default, noAssignee: true);
        var after = await e.Store.ClaimWork(e.House, t, null, $"T3 dispatch/{grant:D}/demo-lead - alpha", null, MemoryLogins.Mcp, default, DispatchBranch);
        Assert.NotNull(after.Claimed);
        await WorkReports.Close(S, e.House, t, branch: DispatchBranch);
        Assert.Equal("review", await State(t));
    }

    // ---- the person's check (section 4) ----

    // One check a closing report under a hooked label, on its first ticket, with the words; the report's answer names it.
    [PostgresFact] public async Task OutsideClosing_RaisesOneCheckPerReport()
    {
        var e = await Setup();
        var (a, b) = (await Work(e, "add the export button"), await Work(e, "add the import button"));
        await Plain(e, a, branch: Branch);
        await Plain(e, b, branch: Branch);
        var report = Guid.NewGuid();
        var first = a.CompareTo(b) < 0 ? a : b;
        var other = first == a ? b : a;
        var answer = await Close(e, first, report: report, also: [new(other, await WorkReports.LiveClaim(S, other), await Rev(other))]);
        Assert.Equal(("review", "review"), (await State(a), await State(b)));
        Assert.Equal(1L, await Count("SELECT count(*) FROM work_receipts WHERE source='outside'"
            + " AND detail->'outside'->>'closing'=@r", ("r", report.ToString("D"))));
        var check = (await Check(first))!.Value;
        Assert.Null(await Check(other));
        await using (var c = await S.OpenConnectionAsync())
        await using (var cmd = Database.Command(c, null, "SELECT detail::text,for_person,outcome,claim_label,kind FROM work_receipts WHERE id=@i", ("i", check)))
        await using (var r = await cmd.ExecuteReaderAsync())
        {
            Assert.True(await r.ReadAsync());
            var detail = JsonNode.Parse(r.GetString(0))!;
            Assert.Equal("Check the work on branch feat-x, merge it if that is still to do, then mark this completed.", (string?)detail["action"]);
            Assert.Equal($"A session outside T3 ({Hooked}) finished it. Outside work has no lead, so you check it.", (string?)detail["reason"]);
            Assert.Equal("The tickets its closing report names become Done.", (string?)detail["resumes"]);
            Assert.Equal(("person", "household"), ((string?)detail["kind"], (string?)detail["owner"]));
            Assert.Equal((report.ToString("D"), Hooked), ((string?)detail["outside"]!["closing"], (string?)detail["outside"]!["label"]));
            Assert.Null(detail["options"]);
            Assert.Equal(("household", "check", Hooked), (r.GetString(1), r.GetString(4), r.GetString(3)));
        }
        Assert.Equal("owner", (string?)answer["waitingFor"]);
        Assert.Contains(check.ToString("D"), answer["checks"]!.AsArray().Select(x => (string?)x));
        // A closing report without a branch: the words name none.
        var plain = await Work(e, "write the help page");
        await Plain(e, plain);
        await Close(e, plain, branch: null);
        Assert.Equal("Check this work, merge it if that is still to do, then mark this completed.",
            await MemoryRows.Scalar(S, "SELECT detail->>'action' FROM work_receipts WHERE id=@i", ("i", (await Check(plain))!.Value)));
    }

    // The report's answer says the owner is next and names the check (WorkStore.Report); the same report again raises none.
    [PostgresFact] public async Task ReportAnswer_SaysOwnerAfterOutsideClosing()
    {
        var e = await Setup();
        var t = await Work(e, "add the export button");
        var claim = await Plain(e, t, branch: Branch);
        var report = Guid.NewGuid();
        var body = new JsonObject { ["outcome"] = "DEMO work done." };
        var answer = await WorkReports.Report(S, e.House, t, claim.Claimed!.Id, claim.Write.Revision, "closing", body, Branch, report);
        Assert.Equal("owner", (string?)answer["waitingFor"]);
        Assert.Equal([(await Check(t))!.Value.ToString("D")], answer["checks"]!.AsArray().Select(x => (string)x!).ToArray());
        var again = await WorkReports.Report(S, e.House, t, claim.Claimed!.Id, claim.Write.Revision, "closing", body.DeepClone().AsObject(), Branch, report);
        Assert.True((bool)again["replayed"]!);
        Assert.Equal(1L, await Count("SELECT count(*) FROM work_receipts WHERE source='outside' AND ticket=@t", ("t", t)));
    }

    // Mark completed: every ticket the report closed that is still in Review becomes Done, a milestone too.
    [PostgresFact] public async Task OutsideCheck_A_MovesReportTicketsToDone_MilestoneToo()
    {
        var e = await Setup();
        var t = await Work(e, "add the export button");
        var m = await Work(e, "Milestone: the export release (DEMO)", type: "feature");
        await Plain(e, t, branch: Branch);
        await Plain(e, m, branch: Branch);
        var (first, other) = t.CompareTo(m) < 0 ? (t, m) : (m, t);
        await Close(e, first, also: [new(other, await WorkReports.LiveClaim(S, other), await Rev(other))]);
        await Answer(e, (await Check(first))!.Value, "A");
        Assert.Equal(("done", "done"), (await State(t), await State(m)));
        Assert.Equal(2L, await Count("""
            SELECT count(*) FROM memory_events WHERE memory_id IN (@a,@b) AND event='work_changed' AND detail->>'cause'='owner' AND detail->'to'->>'state'='done'
            """, ("a", t), ("b", m)));
    }

    // The lane's other tickets, and one closed again since, are left alone.
    [PostgresFact] public async Task OutsideCheck_A_LeavesOtherLaneTicketsAndReclosedTicketsAlone()
    {
        var e = await Setup();
        var ids = new[] { await Work(e, "one"), await Work(e, "two"), await Work(e, "three") }.Order().ToArray();
        foreach (var id in ids) await Plain(e, id, branch: Branch);
        var (a, b, c) = (ids[0], ids[1], ids[2]);
        await Close(e, a, also: [new(b, await WorkReports.LiveClaim(S, b), await Rev(b))]);
        var check = (await Check(a))!.Value;
        // b is reworked and closed again on its own.
        await Plain(e, b);
        await Close(e, b);
        await Answer(e, check, "A");
        Assert.Equal(("done", "review", "active"), (await State(a), await State(b), await State(c)));
    }

    // P5: another session closes the ticket again under a label no hook gave (which raises nothing); Mark completed on the
    // older check moves nothing. What the answer and the timeline say then: AgentTeamOutsideTests, MarkCompleted_SaysWhatMoved.
    [PostgresFact] public async Task OutsideCheck_A_AfterAnUnhookedReclose_MovesNothing()
    {
        var e = await Setup();
        var t = await Work(e, "add the export button");
        await Plain(e, t, branch: Branch);
        await Close(e, t);
        var check = (await Check(t))!.Value;
        await Plain(e, t, label: "DEMO owner session - claude-code");
        await Close(e, t);
        Assert.Equal(1L, await Count("SELECT count(*) FROM work_receipts WHERE source='outside' AND ticket=@t", ("t", t)));
        await Answer(e, check, "A");
        Assert.Equal("review", await State(t));
        Assert.Equal(0L, await Count("SELECT count(*) FROM memory_events WHERE event='work_changed' AND detail->>'receipt'=@r", ("r", check.ToString())));
    }

    // Didn't work moves nothing: the ticket stays in Review for rework in the same lane.
    [PostgresFact] public async Task OutsideCheck_B_MovesNothing()
    {
        var e = await Setup();
        var t = await Work(e, "add the export button");
        await Plain(e, t, branch: Branch);
        await Close(e, t);
        await Answer(e, (await Check(t))!.Value, "B");
        Assert.Equal(("review", Branch), (await State(t), await Lane(t)));
    }

    // A rework's closing report raises a new check that supersedes the old one, which can no longer be answered.
    [PostgresFact] public async Task ReworkClosing_SupersedesOlderCheck()
    {
        var e = await Setup();
        var t = await Work(e, "add the export button");
        await Plain(e, t, branch: Branch);
        await Close(e, t);
        var old = (await Check(t))!.Value;
        await Plain(e, t);
        await Close(e, t);
        var fresh = (await Check(t))!.Value;
        Assert.NotEqual(old, fresh);
        Assert.Equal(1L, await Count("SELECT count(*) FROM work_receipts WHERE id=@n AND detail->'supersedes' ? @o", ("n", fresh), ("o", old.ToString())));
        var stale = await Assert.ThrowsAsync<PostgresException>(() => Answer(e, old, "A"));
        Assert.Contains("This request is no longer current", stale.MessageText);
        await Answer(e, fresh, "A");
        Assert.Equal("done", await State(t));
    }

    // It is no ship check: work_open_ship_check never finds it, a merge report's auto-answer leaves it, and answering it
    // never merges the lane.
    [PostgresFact] public async Task OutsideCheck_IsNoShipCheck()
    {
        var e = await Setup();
        await WorkReports.Rules(S, e.Slug, true);
        var t = await Work(e, "add the export button");
        await Plain(e, t, branch: Branch);
        await Close(e, t);
        var check = (await Check(t))!.Value;
        var lane = (Guid)(await MemoryRows.Scalar(S, "SELECT id FROM work_lanes WHERE tickets @> ARRAY[@t] AND state='open'", ("t", t)))!;
        Assert.Null(await MemoryRows.Scalar(S, "SELECT (work_open_ship_check(@l,@t)).id", ("l", lane), ("t", t)));
        // The session reports the branch merged where the project may ship: the lane is merged, the check stays open.
        var claim = await Plain(e, t);
        await WorkReports.Report(S, e.House, t, claim.Claimed!.Id, claim.Write.Revision, "receipt",
            new JsonObject { ["outcome"] = "DEMO merged.", ["merged"] = new JsonObject { ["into"] = "main", ["commit"] = "abc1234" } }, Branch);
        Assert.Null(await MemoryRows.Scalar(S, "SELECT answer FROM work_receipts WHERE id=@i", ("i", check)));
        Assert.Equal("review", await State(t));
        await Answer(e, check, "A");
        Assert.Equal("done", await State(t));
        // Answered on an open lane: the lane is not merged by it (no ship branch).
        var u = await Work(e, "add the import button");
        await Plain(e, u, branch: "feat-y");
        await Close(e, u, branch: "feat-y");
        await Answer(e, (await Check(u))!.Value, "A");
        Assert.Equal("finished", await MemoryRows.Scalar(S, "SELECT state FROM work_lanes WHERE tickets @> ARRAY[@t]", ("t", u)));
    }

    // While it waits, nobody verifies past the person: a verification, a next step or another check is refused, and a new
    // closing report is not.
    [PostgresFact] public async Task OutsideCheck_BlocksAgentVerificationUntilAnswered()
    {
        var e = await Setup();
        var t = await Work(e, "add the export button");
        await Plain(e, t, branch: Branch);
        await Close(e, t);
        var check = (await Check(t))!.Value;
        var claim = await Plain(e, t);
        var refused = await Refusal(() => WorkReports.Report(S, e.House, t, claim.Claimed!.Id, claim.Write.Revision, "receipt", new JsonObject
        {
            ["outcome"] = "DEMO verified.", ["verified"] = new JsonObject { ["criterion"] = "DEMO", ["evidence"] = "DEMO" },
        }));
        Assert.Contains($"A check a person must run is outstanding on this ticket (check {check:D})", refused.Message);
        await Close(e, t);
        Assert.NotEqual(check, (await Check(t))!.Value);
    }

    // Lesson 4: a closing under a label no work hook gave raises nothing; the answer still says lead.
    [PostgresFact] public async Task UnhookedPlainClosing_RaisesNothing()
    {
        var e = await Setup();
        var t = await Work(e, "add the export button");
        await Plain(e, t, label: "DEMO desk - demo-agent", branch: Branch);
        var answer = await Close(e, t);
        Assert.Null(await Check(t));
        Assert.Equal("lead", (string?)answer["waitingFor"]);
        Assert.Equal(0L, await Count("SELECT count(*) FROM work_receipts WHERE source='outside' AND ticket=@t", ("t", t)));
    }

    // A dispatched worker's closing raises nothing either: its lead verifies.
    [PostgresFact] public async Task DispatchedClosing_RaisesNothing()
    {
        var e = await Setup();
        var (d, _) = await DispatchLane(e);
        var answer = await Close(e, d, branch: DispatchBranch);
        Assert.Null(await Check(d));
        Assert.Equal("lead", (string?)answer["waitingFor"]);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='review' AND ticket=@t", ("t", d)));
    }
}
