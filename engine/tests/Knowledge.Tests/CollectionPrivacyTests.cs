using System.Text.Json.Nodes;
using Knowledge.Cli;
using Knowledge.Mcp;

namespace Knowledge.Tests;

public sealed class CollectionPrivacyTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    MemoryStore Store => new(fixture.Source);
    static readonly MemoryCall Mcp = MemoryLogins.Mcp;

    async Task<MemoryLogins> Adults(string tag)
    {
        await Scoped.Mode(fixture.Source, "on");
        await MemoryLogins.Family(fixture.Source);
        return await MemoryLogins.Make(fixture.Source, tag);
    }

    Task<JsonObject> Preview(Guid who, Guid id, string scope) => Store.CollectionPrivacy(who, id, scope, null, null, Mcp, default);
    Task<JsonObject> Confirm(Guid who, JsonObject plan, params Guid[] selected) => Store.CollectionPrivacy(who,
        Guid.Parse((string)plan["id"]!), (string)plan["scope"]!, (string)plan["basis"]!, selected, Mcp, default);

    [PostgresFact]
    public async Task App_and_connected_agent_each_confirm_their_own_preview_and_only_explicitly_selected_members()
    {
        var who = await Adults("privacy-api");
        var app = await Scoped.Principal(fixture.Source, "privacy-api-app", "app", "alex");
        var services = AppMemoryCalls.Services(MemoryToolSettings.With("scopes: on, tools: on, share: on"), fixture.Db);
        var tools = new HarnessTools(new Retrieval(fixture.Db), new HarnessLogin(who.Alex));
        var p = (await Store.CreateProject(who.Alex, new("DEMO private API shelf"), Mcp, default)).Project;
        var note = await Store.Create(who.Alex, new("DEMO selected card", Project: p.Slug), Mcp, default);
        var left = await Store.Create(who.Alex, new("DEMO unselected card", Project: p.Slug), Mcp, default);
        var preview = JsonNode.Parse(await tools.ShareWithHousehold(services, "collection", p.Id))!;
        Assert.Equal(2, preview["items"]!.AsArray().Count);
        async Task<JsonNode> App(object args)
        {
            var (status, answer) = await AppMemoryCalls.Call(services, app, AppMemoryCalls.Body("app_memories", args));
            Assert.Equal(200, status);
            Assert.True((bool?)answer?["ok"] == true, answer?.ToJsonString());
            return answer!;
        }
        var cross = await AppMemoryCalls.Call(services, app, AppMemoryCalls.Body("app_memories", new {
            op = "project_privacy_confirm", id = p.Id, scope = "shared", basis = (string)preview["basis"]!, selected = new[] { note.Id }
        }));
        Assert.Equal("conflict", (string?)cross.Content!["code"]);
        await tools.ShareWithHousehold(services, "collection", p.Id, basis: (string)preview["basis"]!, selected: [note.Id]);
        Assert.NotNull(await Store.Get(who.Sam, note.Id, default));
        Assert.Null(await Store.Get(who.Sam, left.Id, default));
        var back = await App(new { op = "project_privacy_preview", id = p.Id, scope = "private" });
        Assert.Single(back["items"]!.AsArray());
        await App(new { op = "project_privacy_confirm", id = p.Id, scope = "private", basis = (string)back["basis"]!, selected = Array.Empty<Guid>() });
        Assert.Null(await Store.Get(who.Sam, note.Id, default));
    }

    [PostgresFact]
    public async Task Returning_an_empty_name_leaves_a_private_item_with_a_household_alias_out_of_both_collections()
    {
        var who = await Adults("privacy-names");
        var shelf = (await Store.CreateProject(who.Alex, new("DEMO new shelf"), Mcp, default)).Project;
        var tagged = (await Store.CreateProject(who.Sam, new("DEMO labelled", Scope: "shared", Aliases: ["demo-label"]), Mcp, default)).Project;
        var item = await Store.Create(who.Alex, new("DEMO labelled note", ["demo-label"], Project: shelf.Slug), Mcp, default);
        var plan = await Preview(who.Alex, shelf.Id, "shared");
        Assert.Contains(tagged.Name, (string?)Assert.Single(plan["items"]!.AsArray())!["reason"]);
        Assert.Equal("invalid", await MemoryLogins.Refused(() => Confirm(who.Alex, plan, item.Id)));
        await Confirm(who.Alex, plan);
        Assert.Empty((await Store.List(who.Sam, new(Project: tagged.Slug), default)).Items);
        Assert.Empty((await Store.List(who.Sam, new(Project: shelf.Slug), default)).Items);
        Assert.Null((await Store.Get(who.Alex, item.Id, default))!.Project);
    }

    [PostgresFact]
    public async Task Another_author_or_alias_blocks_every_change_and_alias_links_never_move_their_targets()
    {
        var who = await Adults("privacy-block");
        var p = (await Store.CreateProject(who.Alex, new("DEMO blocking", Scope: "shared", Aliases: ["tag-block"]), Mcp, default)).Project;
        var other = (await Store.CreateProject(who.Sam, new("DEMO other shelf", Scope: "shared", Aliases: ["tag-other"]), Mcp, default)).Project;
        var owned = await Store.Create(who.Alex, new("DEMO own", ["tag-other"], Scope: "shared", Project: p.Slug), Mcp, default);
        var theirs = await Store.Create(who.Sam, new("DEMO by Sam", Scope: "shared", Project: p.Slug), Mcp, default);
        var claim = await Store.Create(who.House, new("DEMO unclaimed", Scope: "shared", Project: p.Slug), Mcp, default);
        var alias = await Store.Create(who.Alex, new("DEMO alias only", ["tag-block"], Scope: "shared"), Mcp, default);
        var plan = await Preview(who.Alex, p.Id, "private");
        var items = plan["items"]!.AsArray().ToDictionary(i => (string)i!["id"]!);
        Assert.Contains(other.Name, (string?)items[owned.Id.ToString()]!["reason"]);
        Assert.Contains("Another adult", (string?)items[theirs.Id.ToString()]!["reason"]);
        Assert.False((bool)items[alias.Id.ToString()]!["direct"]!);
        Assert.True((bool)items[claim.Id.ToString()]!["claim"]!);
        Assert.Equal("invalid", await MemoryLogins.Refused(() => Confirm(who.Alex, plan, claim.Id)));
        Assert.Null((await Store.Get(who.Sam, claim.Id, default))!.Author);
        Assert.Equal("forbidden", await MemoryLogins.Refused(() => Preview(who.Sam, p.Id, "private")));
        Assert.Equal("forbidden", await MemoryLogins.Refused(() => Preview(who.House, p.Id, "private")));
    }

    [PostgresFact]
    public async Task Claims_notices_and_scope_changes_are_atomic_and_household_gets_exactly_the_selection()
    {
        var who = await Adults("privacy-moves");
        foreach (var shareCount in new[] { 0, 1, 4 })
        {
            var p = (await Store.CreateProject(who.Alex, new($"DEMO shelf {shareCount}", Scope: "shared",
                Description: "DEMO collection description", Aliases: [$"other-name-{shareCount}"]), Mcp, default)).Project;
            var draft = new MemoryDraft($"DEMO claim {shareCount}", Scope: "shared", Project: p.Slug);
            var key = MemoryLogins.Key($"DEMO-claim-{shareCount}");
            var claim = await Store.Create(who.House, draft, key, default);
            var second = await Store.Create(who.House, new($"DEMO second {shareCount}", Scope: "shared", Project: p.Slug), Mcp, default);
            var plan = await Preview(who.Alex, p.Id, "private");
            Assert.Empty(plan["blockers"]!.AsArray());
            Assert.Equal("invalid", await MemoryLogins.Refused(() => Confirm(who.Alex, plan, second.Id)));
            var task = await Store.CreateWork(who.Alex, new($"DEMO work {shareCount}", Scope: "shared", Project: p.Slug),
                "task", "ready", null, null, Mcp, default);
            Assert.Equal("conflict", await MemoryLogins.Refused(() => Confirm(who.Alex, plan, claim.Id, second.Id)));
            Assert.Null((await Store.Get(who.Alex, second.Id, default))!.Author);
            await Confirm(who.Alex, await Preview(who.Alex, p.Id, "private"), claim.Id, second.Id);
            Assert.Equal("unknown", await MemoryLogins.Refused(() => Store.Create(who.House, draft, key, default)));
            Guid[] ids = [claim.Id, second.Id, task.Write.Id];
            foreach (var id in ids)
            {
                var record = await Store.Get(who.Alex, id, default);
                Assert.Equal(("private", "alex", p.Id), (record!.Scope, record.Author, record.Project!.Id));
                Assert.Null(await Store.Get(who.Sam, id, default));
            }
            Assert.DoesNotContain(await Store.Projects(who.Sam, new(), default), project => project.Id == p.Id);
            Assert.Equal("unknown", await MemoryLogins.Refused(() => Preview(who.Sam, p.Id, "shared")));
            Assert.Equal("conflict", await MemoryLogins.Refused(() => Store.Create(who.Sam,
                new("DEMO stale destination", Scope: "shared", Project: p.Slug, ProjectId: p.Id), Mcp, default)));
            foreach (var claimed in new[] { claim.Id, second.Id })
            {
                Assert.Equal(1L, await MemoryLogins.Scalar(fixture.Source,
                    "SELECT count(*) FROM memory_events WHERE memory_id=@id AND event='unshared' AND detail->>'madeMine'='true'", ("id", claimed)));
                Assert.Equal(1L, await MemoryLogins.Scalar(fixture.Source,
                    "SELECT count(*) FROM private_moves WHERE memory_id=@id AND person_id='alex'", ("id", claimed)));
                Assert.Equal(1L, await MemoryLogins.Scalar(fixture.Source,
                    "SELECT count(*) FROM admin_events WHERE event='made_private' AND detail->>'id'=@id AND detail->>'how'='mine'", ("id", claimed.ToString())));
            }
            var notices = (string)(await MemoryLogins.Scalar(fixture.Source, "SELECT private_move_notices(@p)::text", ("p", who.Sam)))!;
            Assert.Contains($"DEMO claim {shareCount}", notices);
            Assert.DoesNotContain(p.Name, notices);
            Assert.DoesNotContain(claim.Id.ToString(), notices);
            using var export = new StringWriter();
            await new MemoryArchive(fixture.Source).Export("sam", export, default);
            Assert.DoesNotContain(p.Id.ToString(), export.ToString());
            Assert.DoesNotContain(claim.Id.ToString(), export.ToString());
            var outsider = await Store.Create(who.Sam, new("DEMO unchanged item", Scope: "shared"), Mcp, default);
            Assert.Equal("conflict", await MemoryLogins.Refused(() => Store.Update(who.Sam, outsider.Id,
                new(Project: p.Slug, ProjectId: p.Id), null, Mcp, default)));
            Assert.Null((await Store.Get(who.Sam, outsider.Id, default))!.Project);
            var newPrivate = await Store.Create(who.Alex, new("DEMO added in private", Project: p.Slug), Mcp, default);
            Assert.Equal("private", newPrivate.Scope);
            Assert.Null(await Store.Get(who.Sam, newPrivate.Id, default));
            var sharing = await Preview(who.Alex, p.Id, "shared");
            var selected = ids.Append(newPrivate.Id).Take(shareCount).ToArray();
            await Confirm(who.Alex, sharing, selected);
            var listed = Assert.Single(await Store.Projects(who.Sam, new(Name: p.Slug), default));
            Assert.Equal(p.Id, listed.Id);
            Assert.Empty(listed.Aliases);
            Assert.Empty(listed.Description);
            using var ownerExport = new StringWriter();
            using var sharedExport = new StringWriter();
            await new MemoryArchive(fixture.Source).Export("alex", ownerExport, default);
            await new MemoryArchive(fixture.Source).Export("sam", sharedExport, default);
            Assert.Contains($"other-name-{shareCount}", ownerExport.ToString());
            Assert.DoesNotContain($"other-name-{shareCount}", sharedExport.ToString());
            Assert.Equal(selected.Order(), (await Store.List(who.Sam, new(Project: p.Slug), default)).Items.Select(x => x.Id).Order());
            foreach (var id in ids.Append(newPrivate.Id).Except(selected))
            {
                Assert.Null(await Store.Get(who.Sam, id, default));
                Assert.Null((await Store.Get(who.Alex, id, default))!.Project);
            }
            await Scoped.Execute(fixture.Source, "UPDATE private_moves SET at=now()-interval '15 days' WHERE memory_id=@m", ("m", claim.Id));
            Assert.DoesNotContain($"DEMO claim {shareCount}", (string)(await MemoryLogins.Scalar(fixture.Source,
                "SELECT private_move_notices(@p)::text", ("p", who.Sam)))!);
        }
    }
}
