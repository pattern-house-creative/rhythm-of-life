using Knowledge.Cli;
using Npgsql;

namespace Knowledge.Tests;

// Household tickets are team records (migration team_records, 146; docs/security.md, Household tickets are team records;
// docs/dev/memory.md section 5). With per-person scopes on, any login that reads Family changes a Family work item as its
// author could, four ways: its words and tags (update), an addition (append), its work fields (update_work) and links
// from it (link, and the links a save draws); and it removes the ticket's depends_on links, as its work fields (migration
// team_record_unlink, 150). The author stays the person who wrote it, and history names the login, channel and client of
// each change. Everything else keeps its rules, and each refused case is argued below. Fictional
// people only: alex and sam, both Family members and neither an admin, the household view (a login with no person, as the
// Claude connector's is) and the app; every text is DEMO.
public sealed class TeamRecordsTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    NpgsqlDataSource S => fixture.Source;
    MemoryStore Store => new(fixture.Source);
    static readonly MemoryCall Mcp = MemoryLogins.Mcp;
    static readonly MemoryCall App = new("app");
    const string Project = "demo-team-records";
    const string NotAuthor = "Only this memory's author or a Family admin may change it";
    const string NotLinker = "Only the memory's owner, its author or a Family admin may link from it";
    const string NotForTeam = "its project, kind, importance and volatility only its author or a Family admin";
    const string NotRemover = "Only the link's maker, the owner, the source memory's author or a Family admin may remove it";

    async Task<MemoryLogins> On(string tag)
    {
        await Scoped.Mode(S, "on");
        await MemoryLogins.Family(S);
        return await MemoryLogins.Make(S, tag);
    }

    async Task<Guid> Ticket(Guid by, string words, string scope = "shared") =>
        (await Store.CreateWork(by, new(words, [], scope, Project: Project), "task", "ready", null, null, Mcp, default)).Write.Id;

    async Task<Guid> Note(Guid by, string words) => (await Store.Create(by, new(words, Scope: "shared", Project: Project), Mcp, default)).Id;

    async Task<(string Content, string Tags, string? Author, int Revision)> Now(Guid id)
    {
        await using var cmd = S.CreateCommand("SELECT content,array_to_string(tags,','),author_id,revision FROM memories WHERE id=@id");
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync();
        Assert.True(await r.ReadAsync());
        return (r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetInt32(3));
    }

    // A revision's history row: its event, the login's name, the channel and the client.
    async Task<string> History(Guid id, int revision) => (string)(await MemoryRows.Scalar(S, """
        SELECT string_agg(e.event||'|'||p.name||'|'||e.channel||'|'||coalesce(e.client,''),';' ORDER BY e.id)
        FROM memory_events e JOIN principals p ON p.id=e.principal_id WHERE e.memory_id=@id AND e.revision=@r
        """, ("id", id), ("r", revision)))!;

    async Task<string> Name(Guid login) => (string)(await MemoryRows.Scalar(S, "SELECT name FROM principals WHERE id=@id", ("id", login)))!;

    async Task<(string State, string Type, short? Priority, string? Label)> Work(Guid id)
    {
        await using var cmd = S.CreateCommand("SELECT state,work_type,priority,assignee_label FROM memory_work WHERE memory_id=@id");
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync();
        Assert.True(await r.ReadAsync());
        return (r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetInt16(2), r.IsDBNull(3) ? null : r.GetString(3));
    }

    static async Task<MemoryRefused> Refused(Func<Task> act) => await Assert.ThrowsAsync<MemoryRefused>(act);

    // The links a save draws (infer_memory_links): skipped for a memory the login may not link from, else looked for.
    async Task<bool> InferenceSkipped(Guid login, Guid id) => (bool?)(await MemoryRows.Scalar(S, """
        SELECT (infer_memory_links(@p,@id,(SELECT text_revision FROM memories WHERE id=@id),'[1,0,0]','demo-model',0.99,'mcp','DEMO client')->>'skipped')::boolean
        """, ("p", login), ("id", id))) ?? false;

    async Task<MemoryLinked> DependsOn(Guid by, Guid waits, Guid on) => await Store.Link(by, waits, on, MemoryWork.DependsOn, null, Mcp, default, work: true);

    // connections' may_unlink, as this login reads it, for the made link of type between id and other.
    async Task<bool> MayUnlink(Guid login, Guid id, Guid other, string type) =>
        (await Store.Connections(login, id, type, 20, default))!.Items.Single(i => i.Made && i.Memory.Id == other).MayUnlink;

    async Task<long> Active(Guid link) => (long)(await MemoryRows.Scalar(S, "SELECT count(*) FROM made_links WHERE link_id=@l AND lifecycle='active'", ("l", link)))!;

    // 1. A login with no person (the Claude connector's kind) changes a ticket a person wrote in the four ways, the author
    // stays, and each change's history names that login, its channel and its client. The author undoes any of it.
    [PostgresFact] public async Task A_login_with_no_person_changes_a_ticket_a_person_wrote_and_history_names_it()
    {
        var who = await On("team-house");
        var house = await Name(who.House);
        var ticket = await Ticket(who.Alex, "DEMO: mend the shed door before the frost.");
        var key = await Note(who.Alex, "DEMO: the shed key hangs by the back door.");
        var before = await Now(ticket);

        var words = await Store.Update(who.House, ticket, new(Content: "DEMO: mend the shed door and oil its hinges before the frost."), null, Mcp, default);
        Assert.Contains("content", words.Changed);
        Assert.Equal($"updated|{house}|mcp|DEMO client", await History(ticket, words.Revision));
        var tagged = await Store.Update(who.House, ticket, new(Tags: ["shed", "frost"]), words.Revision, Mcp, default);
        Assert.Equal(["tags"], tagged.Changed);
        var added = await Store.Append(who.House, ticket, "DEMO: the hinge oil is on the top shelf.", null, Mcp, default);
        Assert.Equal($"appended|{house}|mcp|DEMO client", await History(ticket, added.Revision));
        var worked = await Store.UpdateWork(who.House, ticket, "bug", "active", 2, false, null, null, Mcp, default, assignee: "DEMO helper - claude-code");
        Assert.Equal(("active", "bug", (short?)2, "DEMO helper - claude-code"), await Work(ticket));
        Assert.Equal($"work_changed|{house}|mcp|DEMO client", await History(ticket, worked.Write.Revision));
        var linked = await Store.Link(who.House, ticket, key, "relates_to", null, Mcp, default);
        Assert.True(linked.Created);
        Assert.Equal(who.House, await MemoryRows.Scalar(S, "SELECT made_by FROM made_links WHERE link_id=@l", ("l", linked.Id)));
        Assert.False(await InferenceSkipped(who.House, ticket));

        var now = await Now(ticket);
        Assert.Equal("alex", now.Author);
        Assert.Equal(["frost", "shed"], now.Tags.Split(',').Order());
        Assert.StartsWith("DEMO: mend the shed door and oil its hinges before the frost.\n\n[Update ", now.Content);

        // Undo is undo's as before: the author puts any of it back. A login with no person never undoes (it has no
        // changes of its own as a person), so it is refused, as it is on any memory today.
        Assert.Equal("forbidden", (await Refused(() => Store.Undo(who.House, ticket, before.Revision, null, Mcp, default))).Code);
        var undone = await Store.Undo(who.Alex, ticket, before.Revision, null, Mcp, default);
        Assert.Equal(before.Revision, undone.To);
        Assert.Equal(("DEMO: mend the shed door before the frost.", "alex"), ((await Now(ticket)).Content, (await Now(ticket)).Author));
    }

    // 2. A person-bound login that is neither the author nor an admin (Sam) changes Alex's ticket the same four ways, and
    // undoes its own change. The app changes it too, recorded as the app's.
    [PostgresFact] public async Task A_member_and_the_app_change_another_persons_ticket_and_the_member_undoes_its_own_change()
    {
        var who = await On("team-sam");
        var sam = await Name(who.Sam);
        var ticket = await Ticket(who.Alex, "DEMO: sweep the fictional yard.");
        var leaves = await Note(who.Alex, "DEMO: the leaf bags are in the garage.");
        var start = (await Now(ticket)).Revision;

        var words = await Store.Update(who.Sam, ticket, new(Content: "DEMO: sweep the fictional yard and bag the leaves."), null, Mcp, default);
        Assert.Equal($"updated|{sam}|mcp|DEMO client", await History(ticket, words.Revision));
        Assert.Equal(start, (await Store.Undo(who.Sam, ticket, start, null, Mcp, default)).To);
        Assert.Equal("DEMO: sweep the fictional yard.", (await Now(ticket)).Content);

        await Store.Append(who.Sam, ticket, "DEMO: the rake is fixed.", null, Mcp, default);
        await Store.UpdateWork(who.Sam, ticket, null, null, 3, false, null, null, Mcp, default);
        Assert.Equal((short?)3, (await Work(ticket)).Priority);
        Assert.True((await Store.Link(who.Sam, ticket, leaves, "relates_to", null, Mcp, default)).Created);
        var fromApp = await Store.Append(who.App, ticket, "DEMO: done by the gate too.", null, App, default);
        Assert.Equal($"appended|{await Name(who.App)}|app|", await History(ticket, fromApp.Revision));
        Assert.Equal("alex", (await Now(ticket)).Author);
    }

    // 3. A ticket no person wrote is changed by every login that reads Family, as before.
    [PostgresFact] public async Task An_authorless_ticket_is_changed_by_every_login_that_reads_Family_as_before()
    {
        var who = await On("team-none");
        var ticket = await Ticket(who.House, "DEMO: water the fictional tomatoes.");
        Assert.Null((await Now(ticket)).Author);
        await Store.Update(who.Sam, ticket, new(Content: "DEMO: water the fictional tomatoes at dusk."), null, Mcp, default);
        await Store.Append(who.Alex, ticket, "DEMO: the can is by the tap.", null, Mcp, default);
        await Store.UpdateWork(who.App, ticket, null, null, 1, false, null, null, App, default);
        await Store.Update(who.House, ticket, new(Tags: ["garden"]), null, Mcp, default);
        Assert.Equal(("garden", (string?)null, (short?)1), ((await Now(ticket)).Tags, (await Now(ticket)).Author, (await Work(ticket)).Priority));
    }

    // 4. What a team record does not open, for a login with no person and for a member who is neither the author nor an
    // admin: a ticket's project, kind, importance and volatility, its status, the trash, a link someone else made; a
    // Family memory that is no work item (and making one a work item); a Private ticket; a ticket held for review. The
    // author keeps every right it had.
    [PostgresFact] public async Task Everything_else_keeps_its_rules_and_the_author_keeps_every_right()
    {
        var who = await On("team-refused");
        var ticket = await Ticket(who.Alex, "DEMO: paint the fictional fence.");
        var note = await Note(who.Alex, "DEMO: the fence paint is green.");
        var mine = await Ticket(who.Alex, "DEMO: Alex's private errand.", "private");
        var link = await Store.Link(who.Alex, ticket, note, "relates_to", null, Mcp, default);
        var start = await Now(ticket);

        foreach (var login in new[] { who.House, who.Sam })
        {
            // The ticket's other fields: refused in words that say what a team record allows, and nothing changes.
            foreach (var change in new MemoryChange[] { new(Project: "demo-elsewhere"), new(Importance: 4), new(Kind: "episodic"),
                new(Volatility: "durable"), new(Content: "DEMO: paint it blue.", Importance: 2), new(Clear: new HashSet<string> { "project" }) })
            {
                var refused = await Refused(() => Store.Update(login, ticket, change, null, Mcp, default));
                Assert.Equal("forbidden", refused.Code);
                Assert.Contains(NotForTeam, refused.Message);
            }
            Assert.Equal(NotAuthor, (await Refused(() => Store.SetStatus(login, ticket, "canonical", null, Mcp, default))).Message);
            Assert.Equal("forbidden", (await Refused(() => Store.Forget(login, ticket, null, Mcp, default))).Code);
            Assert.Equal("forbidden", (await Refused(() => Store.Unlink(login, ticket, note, "relates_to", Mcp, default))).Code);
            // A Family memory that is no work item keeps its author's lock, and becomes a work item only by its author.
            Assert.Equal(NotAuthor, (await Refused(() => Store.Update(login, note, new(Content: "DEMO: the paint is blue."), null, Mcp, default))).Message);
            Assert.Equal(NotAuthor, (await Refused(() => Store.Append(login, note, "DEMO: and a brush.", null, Mcp, default))).Message);
            Assert.Equal(NotLinker, (await Refused(() => Store.Link(login, note, ticket, "caused_by", null, Mcp, default))).Message);
            Assert.True(await InferenceSkipped(login, note));
            Assert.Equal(NotAuthor, (await Refused(() => Store.MakeWork(login, note, "task", "ready", null, null, Mcp, default))).Message);
            // A Private ticket is its owner's alone: unknown to anyone else.
            Assert.Equal("unknown", (await Refused(() => Store.Update(login, mine, new(Content: "DEMO: x"), null, Mcp, default))).Code);
            Assert.Equal("unknown", (await Refused(() => Store.Append(login, mine, "DEMO: x", null, Mcp, default))).Code);
            Assert.Equal("unknown", (await Refused(() => Store.UpdateWork(login, mine, null, null, 1, false, null, null, Mcp, default))).Code);
            Assert.Equal("unknown", (await Refused(() => Store.Link(login, mine, note, "relates_to", null, Mcp, default))).Code);
        }
        Assert.Equal(start, await Now(ticket));
        Assert.Equal(1L, await MemoryRows.Scalar(S, "SELECT count(*) FROM made_links WHERE link_id=@l AND lifecycle='active'", ("l", link.Id)));

        // Held for review: no team record until a person releases it.
        await MemoryRows.Run(S, "UPDATE memories SET hold='instruction' WHERE id=@i", ("i", ticket));
        Assert.Equal(NotAuthor, (await Refused(() => Store.Append(who.House, ticket, "DEMO: x", null, Mcp, default))).Message);
        Assert.Equal(NotAuthor, (await Refused(() => Store.UpdateWork(who.Sam, ticket, null, null, 1, false, null, null, Mcp, default))).Message);
        await MemoryRows.Run(S, "UPDATE memories SET hold=NULL WHERE id=@i", ("i", ticket));
        await Store.Append(who.House, ticket, "DEMO: the first coat is on.", null, Mcp, default);

        // The author, a person-bound login, keeps every right: its project, status and the trash.
        await Store.Update(who.Alex, ticket, new(Project: "demo-elsewhere", Importance: 4), null, Mcp, default);
        await Store.SetStatus(who.Alex, ticket, "canonical", null, Mcp, default);
        await Store.Forget(who.Alex, ticket, null, Mcp, default);
        Assert.Equal("unknown", (await Refused(() => Store.Append(who.House, ticket, "DEMO: x", null, Mcp, default))).Code);
    }

    // 5. A ticket in a capsule slot is no team record: in a project's charter slot, new words from a login not marked as
    // speaking for its person stay a suggestion that changes nothing, and every other change from it is refused.
    [PostgresFact] public async Task A_ticket_in_a_charter_slot_is_no_team_record_and_a_change_of_it_stays_a_suggestion()
    {
        var who = await On("team-charter");
        var charter = await Ticket(who.Alex, "DEMO charter.\n## Vision\nA tidy fictional shed.");
        await Store.SetStatus(who.Alex, charter, "canonical", null, Mcp, default);
        await Store.SetCapsule(await MemoryLogins.AtTerminal(S, who.Alex), charter, "project", "charter", null, new("cli"), default);
        var note = await Note(who.Alex, "DEMO: the shed has two shelves.");
        var start = await Now(charter);
        foreach (var login in new[] { who.House, who.Sam })
        {
            await Assert.ThrowsAsync<CharterSuggested>(() => Store.Update(login, charter, new(Content: "DEMO charter.\n## Vision\nA bigger shed."), null, Mcp, default));
            await Assert.ThrowsAsync<CharterSuggested>(() => Store.Append(login, charter, "DEMO: and a bench.", null, Mcp, default));
            Assert.Equal(NotAuthor, (await Refused(() => Store.Update(login, charter, new(Tags: ["shed"]), null, Mcp, default))).Message);
            Assert.Equal(NotAuthor, (await Refused(() => Store.UpdateWork(login, charter, null, null, 1, false, null, null, Mcp, default))).Message);
            Assert.Equal(NotLinker, (await Refused(() => Store.Link(login, charter, note, "relates_to", null, Mcp, default))).Message);
        }
        Assert.Equal(start, await Now(charter));
    }

    // 6. Scopes off is unchanged: every AI client's and app login changes every memory, as before, and no memory is a team
    // record then.
    [PostgresFact] public async Task With_scopes_off_nothing_changes()
    {
        await Scoped.Mode(S, "off");
        var who = await MemoryLogins.Make(S, "team-off");
        var ticket = await Ticket(who.Alex, "DEMO: fold the fictional tarp.");
        var note = await Note(who.Alex, "DEMO: the tarp is blue.");
        await Store.Update(who.House, note, new(Content: "DEMO: the tarp is blue and torn.", Importance: 2), null, Mcp, default);
        await Store.Update(who.Sam, ticket, new(Project: "demo-elsewhere"), null, Mcp, default);
        Assert.Equal(false, await MemoryRows.Scalar(S, "SELECT memory_team_record(@p,m,false) FROM memories m WHERE m.id=@id", ("p", who.House), ("id", ticket)));
        Assert.Equal(true, await MemoryRows.Scalar(S, "SELECT memory_team_record(@p,m,true) FROM memories m WHERE m.id=@id", ("p", who.House), ("id", ticket)));
    }

    // 7. A depends_on link from a ticket is the ticket's work (team dependency removal, migration 150). Alex's AI client files two
    // tickets and makes one wait on the other; another client removes the link on the owner's word: a login with no person
    // (as the Claude connector's and a T3 lead's are), another member's, a second client of Alex's (as before) and the app.
    // connections says may_unlink true first, from either end, so a client can tell before it tries. Either order of the
    // two ids does. The tickets keep their author, and neither moves a revision (a link changes no memory).
    [PostgresFact] public async Task Another_AI_client_removes_a_depends_on_link_from_a_ticket_and_connections_says_so_first()
    {
        var who = await On("team-unlink");
        var alexAgain = await Scoped.Principal(S, "team-unlink-alex-2", "harness", "alex");
        var build = await Ticket(who.Alex, "DEMO: build the fictional shed.");
        foreach (var (login, call, reversed) in new[] { (who.House, Mcp, false), (who.Sam, Mcp, true), (alexAgain, Mcp, false), (who.App, App, false) })
        {
            var audit = await Ticket(who.Alex, "DEMO: audit the fictional shed.");
            var made = await DependsOn(who.Alex, audit, build);
            Assert.Equal(("inferred", true), (made.Verification, made.Created));
            var revisions = ((await Now(audit)).Revision, (await Now(build)).Revision);
            Assert.True(await MayUnlink(login, audit, build, MemoryWork.DependsOn));
            Assert.True(await MayUnlink(login, build, audit, MemoryWork.DependsOn));
            var removed = reversed
                ? await Store.Unlink(login, build, audit, MemoryWork.DependsOn, call, default)
                : await Store.Unlink(login, audit, build, MemoryWork.DependsOn, call, default);
            Assert.Equal([made.Id], removed.Removed.Select(r => r.Id));
            Assert.Equal(0L, await Active(made.Id));
            Assert.Equal(revisions, ((await Now(audit)).Revision, (await Now(build)).Revision));
            Assert.Equal("alex", (await Now(audit)).Author);
        }
    }

    // 8. A link the login may not remove is still refused, in the same words, and connections says may_unlink false
    // first: another type a member made from her ticket to her own note (drawn_from, relates_to: 052's rule, as test 4
    // shows for a login with no person and another member); a depends_on link from a ticket held for review (no team
    // record until a person releases it); and a depends_on link between two Private tickets, unknown to everyone else.
    // Nothing is removed. Released, the held ticket's link is a team record's again, and the author removes the rest.
    [PostgresFact] public async Task A_link_the_login_may_not_remove_is_still_refused_in_the_same_words()
    {
        var who = await On("team-unlink-refused");
        var ticket = await Ticket(who.Alex, "DEMO: re-felt the fictional shed roof.");
        var felt = await Ticket(who.Alex, "DEMO: buy the fictional roofing felt.");
        var note = await Note(who.Alex, "DEMO: the felt comes in ten-metre rolls.");
        var mine = await Ticket(who.Alex, "DEMO: Alex's private errand.", "private");
        var mineToo = await Ticket(who.Alex, "DEMO: Alex's second private errand.", "private");
        var waits = await DependsOn(who.Alex, ticket, felt);
        var drawn = await Store.Link(who.Alex, ticket, note, "drawn_from", null, Mcp, default);
        var related = await Store.Link(who.Alex, ticket, note, "relates_to", null, Mcp, default);
        var privately = await DependsOn(who.Alex, mine, mineToo);

        await MemoryRows.Run(S, "UPDATE memories SET hold='instruction' WHERE id=@i", ("i", ticket));
        foreach (var login in new[] { who.House, who.Sam })
        {
            foreach (var (type, other) in new[] { ("drawn_from", note), ("relates_to", note), (MemoryWork.DependsOn, felt) })
            {
                Assert.False(await MayUnlink(login, other, ticket, type));
                var refused = await Refused(() => Store.Unlink(login, ticket, other, type, Mcp, default));
                Assert.Equal(("forbidden", NotRemover), (refused.Code, refused.Message));
            }
            Assert.Equal("unknown", (await Refused(() => Store.Unlink(login, mine, mineToo, MemoryWork.DependsOn, Mcp, default))).Code);
        }
        foreach (var link in new[] { waits, drawn, related, privately }) Assert.Equal(1L, await Active(link.Id));

        // Released, the ticket is a team record again: its depends_on link is the household view's to remove, the rest stay
        // Alex's, who removes them as before.
        await MemoryRows.Run(S, "UPDATE memories SET hold=NULL WHERE id=@i", ("i", ticket));
        Assert.True(await MayUnlink(who.House, felt, ticket, MemoryWork.DependsOn));
        Assert.Equal([waits.Id], (await Store.Unlink(who.House, felt, ticket, MemoryWork.DependsOn, Mcp, default)).Removed.Select(r => r.Id));
        var whole = await Refused(() => Store.Unlink(who.House, ticket, note, null, Mcp, default));
        Assert.Equal(("forbidden", NotRemover), (whole.Code, whole.Message));
        Assert.Equal(2, (await Store.Unlink(who.Alex, ticket, note, null, Mcp, default)).Removed.Count);
        Assert.Single((await Store.Unlink(who.Alex, mine, mineToo, MemoryWork.DependsOn, Mcp, default)).Removed);
    }
}
