using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Adapters;
using Knowledge.Adapters.Documents;
using Knowledge.Mcp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Npgsql;

namespace Knowledge.Tests;

// Locked things (migration 139, Core/Vault.cs, app_vault; docs/security.md, Locked things; docs/dev/family-accounts.md
// section 7, locked vault), through the app's door as the web app and the launcher reach it, with memory scopes on in every
// test. The browser's part is played by VaultCrypto, format 1 written again with .NET's own primitives. Every person,
// passphrase, kit, code and record is fictional: alex (the Family admin) and sam.

// The app's door with what a lock needs: viewer sessions, the documents adapter's uploads, the archive, the map's
// refresh queue and the engine's request log. It keeps every request's body and every log line, to be searched.
internal sealed class VaultDoor : IAsyncDisposable
{
    WebApplication app = null!;
    HttpClient client = null!;
    public readonly ConcurrentQueue<string> Requests = new();
    public readonly LogSink Logs = new();

    public sealed class LogSink : ILoggerProvider, ILogger
    {
        public readonly ConcurrentQueue<string> Lines = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Enqueue(formatter(state, exception) + (exception is null ? "" : " " + exception));
        public void Dispose() { }
    }

    sealed class Recorder(HttpMessageHandler inner, ConcurrentQueue<string> requests) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            requests.Enqueue(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            return await base.SendAsync(request, cancellationToken);
        }
    }

    public static async Task<VaultDoor> Open(Database db, AdapterRegistry registry, Archive archive, RhythmConfig config, bool viewers = true)
    {
        var door = new VaultDoor();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Trace);
        builder.Logging.AddProvider(door.Logs);
        if (viewers) builder.Services.AddSingleton(new ViewerSessions(db.Source));
        builder.Services.AddSingleton(config).AddSingleton(db).AddSingleton(archive).AddSingleton(new RefreshRequests(db.Source));
        builder.Services.AddSingleton(sp => new RequestLog(sp.GetRequiredService<ILogger<RequestLog>>()));
        var app = builder.Build();
        var health = new AppHealth(db, config);
        app.Use(new Perimeter(["engine"], () => true, (t, c) => db.Authenticate(t, viewers, c), new(
            App: (c, caller) => AppEndpoint.Handle(c, caller, null!, health, registry),
            Ingest: (c, _) => c.Response.WriteAsync("ingest"), Document: (c, _, _) => c.Response.WriteAsync("document")),
            app.Services.GetRequiredService<RequestLog>()).Handle);
        await app.StartAsync();
        door.app = app;
        door.client = new HttpClient(new Recorder(app.GetTestServer().CreateHandler(), door.Requests));
        return door;
    }

    public async Task<(HttpStatusCode Status, JsonNode? Content)> Call(string token, string tool, object arguments)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://engine/mcp")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "v", method = "tools/call", @params = new { name = tool, arguments } }),
                Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var content = text.Length == 0 ? null : JsonNode.Parse(text)?["result"]?["structuredContent"];
        return (response.StatusCode, content);
    }

    public async Task<string[]> Tools(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://engine/mcp")
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":"v","method":"tools/list","params":{}}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        using var response = await client.SendAsync(request);
        var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        return [.. answer["result"]!["tools"]!.AsArray().Select(t => (string)t!["name"]!)];
    }

    public async ValueTask DisposeAsync() { client.Dispose(); await app.DisposeAsync(); }
}

// One household for a test class's database: alex a Family admin, sam a member, memory scopes on, a signed-in session
// for each, and their vaults (set up once per database; the keys a test's "browser" holds are kept here for the next).
internal sealed class VaultHousehold : IAsyncDisposable
{
    public sealed record Person(string Id, string Token, Guid Login);
    public sealed class Keys
    {
        public required string Person { get; init; }
        public required string Passphrase { get; set; }
        public required byte[] Key { get; init; }
    }

    static readonly ConcurrentDictionary<string, Keys> Vaults = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<string, VaultCrypto.Kit> Kits = new(StringComparer.Ordinal);

    public required NpgsqlDataSource Source { get; init; }
    public required string Name { get; init; }
    public required Database Db { get; init; }
    public required VaultDoor Door { get; init; }
    public required Archive Archive { get; init; }
    public required string Folder { get; init; }
    public required Guid App { get; init; }
    public required string Shared { get; init; }
    public required Person Alex { get; init; }
    public required Person Sam { get; init; }
    public VaultCrypto.Kit? Kit => Kits.GetValueOrDefault(Name);
    public MemoryStore Memories => new(Source);
    public static readonly MemoryCall AppCall = new("app", "DEMO app");

    public static async Task<VaultHousehold> Open(DatabaseFixture fixture, bool viewers = true)
    {
        var s = fixture.Source;
        var config = MemoryToolSettings.On;
        await Scoped.Members(s, "alex", "sam");
        await Scoped.Execute(s, "UPDATE memberships SET role=CASE WHEN person_id='alex' THEN 'admin' ELSE 'member' END WHERE person_id IN ('alex','sam')");
        await Scoped.Mode(s, "on");
        var archive = new Archive(Path.Combine(Path.GetTempPath(), "rhythm-vault-archive-" + fixture.Name));
        var folder = Path.Combine(Path.GetTempPath(), "rhythm-vault-folder-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var documents = new DocumentsAdapter();
        var registry = new AdapterRegistry([documents]);
        var db = new Database(s, registry.Policies(config));
        documents.Configure(new(new AdapterSettings("documents", new Dictionary<string, object?> { ["enabled"] = "true", ["path"] = folder, ["owner"] = "sam" }),
            config, db, archive));
        var shared = Principals.NewToken();
        var app = (await new Principals(s).SyncApp(shared, default))!.Value;
        async Task<Person> Session(string person)
        {
            var sessions = new ViewerSessions(s);
            var (code, _) = await sessions.Invite(person, 15, default);
            var credential = Principals.NewToken();
            Assert.Equal(person, await sessions.Enrol(app, code, credential, default));
            return new(person, credential, (await db.Authenticate(credential, true, default))!.Id);
        }
        return new()
        {
            Source = s, Name = fixture.Name, Db = db, Door = await VaultDoor.Open(db, registry, archive, config, viewers), Archive = archive, Folder = folder,
            App = app, Shared = shared, Alex = await Session("alex"), Sam = await Session("sam"),
        };
    }

    public static string B64(byte[] bytes) => Convert.ToBase64String(bytes);
    public static byte[] Bytes(JsonNode? node) => Convert.FromBase64String((string)node!);

    public Task<(HttpStatusCode Status, JsonNode? Content)> Vault(Person who, object arguments) => Door.Call(who.Token, AppVault.Name, arguments);
    public Task<(HttpStatusCode Status, JsonNode? Content)> Vault(string token, object arguments) => Door.Call(token, AppVault.Name, arguments);

    // An answer that went through: ok true.
    public async Task<JsonNode> Ok(Person who, object arguments)
    {
        var (status, answer) = await Vault(who, arguments);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True((bool?)answer?["ok"] == true, answer?.ToJsonString());
        Schemas.Valid(Schemas.Folder("mcp"), "app_vault.output.schema.json", answer!);
        return answer!;
    }

    // A refusal a person can act on: ok false, its code.
    public async Task<string> Refused(Person who, object arguments)
    {
        var (status, answer) = await Vault(who, arguments);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False((bool)answer!["ok"]!, answer.ToJsonString());
        Assert.False(string.IsNullOrWhiteSpace((string?)answer["reason"]));
        Schemas.Valid(Schemas.Folder("mcp"), "app_vault.output.schema.json", answer);
        return (string)answer["code"]!;
    }

    // The person's vault, set up from their browser once per database. The household admin's first one makes the kit.
    public async Task<Keys> SetUp(Person who)
    {
        if (Vaults.TryGetValue(Name + "/" + who.Id, out var known)) return known;
        var status = await Ok(who, new { op = "status" });
        Assert.Null(status["vault"]);
        var passphrase = $"DEMO {who.Id} passphrase {Guid.NewGuid():N}";
        var key = VaultCrypto.Random(32);
        var salt = VaultCrypto.Random(16);
        var wrapped = VaultCrypto.Wrap(VaultCrypto.Kek(passphrase, salt, VaultCrypto.Iterations), key, who.Id);
        JsonNode answer;
        if (status["recovery"] is null)
        {
            Assert.True((bool)status["mayMakeKit"]!);
            var kit = VaultCrypto.NewKit();
            var id = Guid.NewGuid();
            answer = await Ok(who, new
            {
                op = "setup", iterations = VaultCrypto.Iterations, salt = B64(salt), wrapped = B64(wrapped), check = B64(VaultCrypto.Check(key)),
                recoveryKey = id.ToString(), recoveryWrapped = B64(VaultCrypto.RecoveryWrap(kit, key, who.Id)), publicKey = kit.Public,
            });
            Kits[Name] = kit;
        }
        else
        {
            // Every later vault is wrapped to the household's recovery key, which the browser reads from status.
            var kit = Kit!;
            Assert.Equal(VaultCrypto.Base64Url(kit.X), (string)status["recovery"]!["publicKey"]!["x"]!);
            var published = new VaultCrypto.Kit([], Convert.FromBase64String(Pad((string)status["recovery"]!["publicKey"]!["x"]!)),
                Convert.FromBase64String(Pad((string)status["recovery"]!["publicKey"]!["y"]!)), "");
            answer = await Ok(who, new
            {
                op = "setup", iterations = VaultCrypto.Iterations, salt = B64(salt), wrapped = B64(wrapped), check = B64(VaultCrypto.Check(key)),
                recoveryKey = (string)status["recovery"]!["id"]!, recoveryWrapped = B64(VaultCrypto.RecoveryWrap(published, key, who.Id)),
            });
        }
        Assert.Equal(1, (int)answer["vault"]!["revision"]!);
        var keys = new Keys { Person = who.Id, Passphrase = passphrase, Key = key };
        Vaults[Name + "/" + who.Id] = keys;
        return keys;
    }

    static string Pad(string url)
    {
        var text = url.Replace('-', '+').Replace('_', '/');
        return text + new string('=', (4 - text.Length % 4) % 4);
    }

    // What the browser does to open the vault: its passphrase, the wrapped key from status, the key.
    public async Task<byte[]> Unlock(Person who, string passphrase)
    {
        var vault = (await Ok(who, new { op = "status" }))["vault"]!;
        return VaultCrypto.Unwrap(VaultCrypto.Kek(passphrase, Bytes(vault["salt"]), (int)vault["iterations"]!), Bytes(vault["wrapped"]), who.Id);
    }

    // A Private note of the person's, written from their session as the app writes one.
    public async Task<Guid> Note(Person who, string text, string[]? tags = null) =>
        (await Memories.Create(who.Login, new MemoryDraft(text, tags ?? ["demo"], Scope: "private", Kind: "semantic", Importance: 3), AppCall, default)).Id;

    // A note's ciphertext as the browser makes it from what it read.
    public async Task<(int Revision, string Cipher)> NoteCipher(Person who, byte[] key, Guid id)
    {
        var memory = (await Memories.Get(who.Login, id, default))!;
        var header = new JsonObject
        {
            ["v"] = 1, ["kind"] = "note", ["title"] = memory.Content!.Split('\n')[0], ["created"] = memory.CreatedAt.ToString("O"),
            ["tags"] = new JsonArray([.. memory.Tags.Select(t => (JsonNode)t)]), ["memoryKind"] = memory.Kind, ["importance"] = memory.Importance,
        };
        return (memory.Revision, B64(VaultCrypto.Lock(key, id, "note", header, Encoding.UTF8.GetBytes(memory.Content!))));
    }

    // A small Private file of the person's, added from their session: its document id.
    public async Task<Guid> Upload(Person who, string name, byte[] bytes)
    {
        var (status, answer) = await Door.Call(who.Token, AppEndpoint.Upload, new { name, content = B64(bytes) });
        Assert.True(status == HttpStatusCode.OK, $"{status}: {string.Join(" / ", Door.Logs.Lines.Where(l => l.Contains("failed", StringComparison.OrdinalIgnoreCase)))}");
        Assert.True((bool)answer!["ok"]!, answer.ToJsonString());
        return Guid.Parse((string)answer["document"]!["resourceId"]!);
    }

    public static string FileCipher(byte[] key, Guid id, string name, byte[] bytes) =>
        B64(VaultCrypto.Lock(key, id, "file", new JsonObject { ["v"] = 1, ["kind"] = "file", ["name"] = name, ["type"] = "text/plain", ["bytes"] = bytes.Length }, bytes));

    public async ValueTask DisposeAsync()
    {
        await Door.DisposeAsync();
        try { Directory.Delete(Folder, true); } catch (IOException) { }
    }
}

// What a scan looks for, and where. Each needle is searched case-blind as text, and the marker as hex too (a bytea column
// shows as hex in a row's text).
internal static class VaultScan
{
    public static string[] KeyNeedles(params byte[][] keys) =>
        [.. keys.SelectMany(k => new[] { Convert.ToHexStringLower(k), Convert.ToBase64String(k), VaultCrypto.Base64Url(k) })];

    public static string[] Needles(string marker, IEnumerable<string> secrets) =>
        [.. new[] { marker, Convert.ToHexStringLower(Encoding.UTF8.GetBytes(marker)) }.Concat(secrets).Select(n => n.ToLowerInvariant()).Distinct()];

    // Every table of the schema, each row as text: the needles found, with the table.
    public static async Task<string[]> Database(NpgsqlDataSource s, string[] needles)
    {
        var found = new List<string>();
        foreach (var table in await Tables(s))
        {
            await using var cmd = s.CreateCommand($"SELECT n FROM unnest(@n::text[]) n WHERE EXISTS(SELECT 1 FROM {table} x WHERE strpos(lower(x::text),n)>0)");
            cmd.Parameters.AddWithValue("n", needles);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync()) found.Add($"{table}: {reader.GetString(0)}");
        }
        return [.. found];
    }

    public static async Task<string[]> Tables(NpgsqlDataSource s)
    {
        var tables = new List<string>();
        await using var cmd = s.CreateCommand("""
            SELECT format('%I',c.relname) FROM pg_class c WHERE c.relnamespace=current_schema()::regnamespace AND c.relkind IN ('r','p') ORDER BY 1
            """);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        return [.. tables];
    }

    // Every table's row count, for the diff a change of state must match exactly.
    public static async Task<Dictionary<string, long>> Counts(NpgsqlDataSource s)
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in await Tables(s))
            counts[table] = (long)(await Scoped.Scalar(s, $"SELECT count(*) FROM {table}"))!;
        return counts;
    }

    public static Dictionary<string, long> Moved(Dictionary<string, long> before, Dictionary<string, long> after) =>
        after.Where(a => before.GetValueOrDefault(a.Key) != a.Value).ToDictionary(a => a.Key, a => a.Value - before.GetValueOrDefault(a.Key), StringComparer.Ordinal);

    public static string[] Text(IEnumerable<string> texts, string[] needles) =>
        [.. texts.SelectMany(t => needles.Where(n => t.Contains(n, StringComparison.OrdinalIgnoreCase)))];

    // Every file under a folder that holds the marker's bytes.
    public static string[] Files(string folder, string marker)
    {
        if (!Directory.Exists(folder)) return [];
        var bytes = Encoding.UTF8.GetBytes(marker);
        return [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => File.ReadAllBytes(f).AsSpan().IndexOf(bytes) >= 0)];
    }
}

// Each adult sets a passphrase, locks a Private note and a small Private file, and opens them again; the plain copies
// are gone from the database, the archive, the search index and every answer, and no key is anywhere.
public sealed class VaultLockTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    NpgsqlDataSource S => fixture.Source;

    [PostgresFact] public async Task Each_adult_locks_a_note_and_a_file_in_place_and_opens_them_and_nothing_plain_or_usable_is_left()
    {
        await using var h = await VaultHousehold.Open(fixture);
        foreach (var who in new[] { h.Alex, h.Sam })
        {
            var keys = await h.SetUp(who);
            var marker = $"DEMOVAULTMARK{Guid.NewGuid():N}";
            var probe = $"zqprobe{Guid.NewGuid():N}"[..20];
            // A note with a version behind it, a passage and its vector, a star, a link made to it; a file of two parts.
            var note = await h.Note(who, $"{marker} DEMO {who.Id}'s fictional spare-key spot, near the {probe} pot.");
            var other = await h.Note(who, "DEMO an unlocked neighbour note.");
            var changed = await h.Memories.Update(who.Login, note, new MemoryChange(Content: $"{marker} DEMO {who.Id}'s fictional spare-key spot, under the {probe} pot."),
                1, VaultHousehold.AppCall, default);
            Assert.Equal(2, changed.Revision);
            await MemoryRows.Run(S, """
                INSERT INTO resource_chunks(resource_id,ordinal,source_revision,content_hash,model,text_content,embedding)
                VALUES(@id,0,'2','demo-hash','all-minilm-l6-v2',@t,array_fill(0.05::real,ARRAY[384])::vector)
                """, ("id", note), ("t", marker + " DEMO passage"));
            await MemoryRows.Run(S, """
                INSERT INTO resources(id,subject_id,provider,external_id,kind,scope,title,status,relationship_snapshot)
                VALUES(gen_random_uuid(),@s,'memory',memory_star_external(@m),'memory','private',@t,'current',jsonb_build_object('Title',@t::text))
                """, ("s", who.Id), ("m", note), ("t", marker + " star"));
            await MemoryRows.Run(S, "INSERT INTO made_links(link_id,source_id,target_id,type,verification,evidence,made_by) VALUES(gen_random_uuid(),@a,@b,'relates_to','verified','DEMO link',@by)",
                ("a", other), ("b", note), ("by", who.Login));
            var fileName = $"DEMO {who.Id} locked.txt";
            var fileBytes = Encoding.UTF8.GetBytes($"{marker} DEMO {who.Id}'s fictional file about the {probe} pot.\n");
            var file = await h.Upload(who, fileName, fileBytes);
            var original = (string)(await Scoped.Scalar(S, "SELECT raw_path FROM resources WHERE id=@id", ("id", file)))!;
            Assert.True(File.Exists(Path.Combine(h.Archive.Root, original)));

            var secrets = VaultScan.KeyNeedles(keys.Key).Append(keys.Passphrase).Append(h.Kit!.Text).Append(h.Kit.Text.Replace("-", ""))
                .Concat(VaultScan.KeyNeedles(h.Kit.D)).ToArray();
            var needles = VaultScan.Needles(marker, secrets);
            // Before the lock the scan finds the plain copies, so finding none after means something.
            Assert.Contains(await VaultScan.Database(S, needles), f => f.StartsWith("memories:", StringComparison.Ordinal));
            Assert.Contains(await VaultScan.Database(S, needles), f => f.StartsWith("resource_chunks:", StringComparison.Ordinal));
            Assert.NotEmpty(VaultScan.Files(h.Archive.Root, marker));

            // The browser locks the note at the revision it read; one more pass of the same lock moves nothing.
            var before = await VaultScan.Counts(S);
            var (revision, cipher) = await h.NoteCipher(who, keys.Key, note);
            var locked = await h.Ok(who, new { op = "lock_note", id = note.ToString(), expected = revision, ciphertext = cipher });
            Assert.Equal(("note", note.ToString()), ((string)locked["item"]!["kind"]!, (string)locked["item"]!["id"]!));
            var after = await VaultScan.Counts(S);
            var moved = VaultScan.Moved(before, after);
            Assert.Equal(-1, moved["memories"]);
            Assert.Equal(-2, moved["resources"]);
            Assert.Equal(-1, moved["resource_chunks"]);
            Assert.Equal(-1, moved["made_links"]);
            Assert.Equal(1, moved["vault_items"]);
            Assert.Equal(1, moved["memory_events"]);
            Assert.True(moved["memory_versions"] < 0);
            Assert.Empty(moved.Keys.Except(["memories", "resources", "resource_chunks", "made_links", "vault_items", "memory_events", "memory_versions",
                "memory_holds", "relationship_refresh_requests", "memory_duplicate_flags", "memory_contradictions", "memory_link_suggestions"]));
            Assert.Equal("locked|app|{\"links\": 1, \"versions\": " + (-moved["memory_versions"]) + "}", await Scoped.Scalar(S,
                "SELECT event||'|'||channel||'|'||detail::text FROM memory_events WHERE memory_id=@id ORDER BY id DESC LIMIT 1", ("id", note)));
            Assert.Equal("unknown", await h.Refused(who, new { op = "lock_note", id = note.ToString(), expected = revision, ciphertext = cipher }));
            Assert.Empty(VaultScan.Moved(after, await VaultScan.Counts(S)));

            // The file: its original goes from the archive with its rows.
            before = await VaultScan.Counts(S);
            var lockedFile = await h.Ok(who, new { op = "lock_file", id = file.ToString(), ciphertext = VaultHousehold.FileCipher(keys.Key, file, fileName, fileBytes) });
            Assert.Equal(1, (int)lockedFile["originals"]!);
            Assert.False(File.Exists(Path.Combine(h.Archive.Root, original)));
            after = await VaultScan.Counts(S);
            moved = VaultScan.Moved(before, after);
            Assert.Equal(1, moved["vault_items"]);
            Assert.True(moved["resources"] < 0);
            Assert.Empty(moved.Keys.Except(["resources", "resource_versions", "resource_chunks", "relationships", "vault_items", "relationship_refresh_requests"]));
            Assert.Equal("unknown", await h.Refused(who, new { op = "lock_file", id = file.ToString(), ciphertext = VaultHousehold.FileCipher(keys.Key, file, fileName, fileBytes) }));
            Assert.Empty(VaultScan.Moved(after, await VaultScan.Counts(S)));

            // Listed where it was, as a locked item: kind, size and dates, no title.
            var items = (await h.Ok(who, new { op = "list" }))["items"]!.AsArray();
            var listed = items.Select(i => (string)i!["id"]!).ToHashSet();
            Assert.Contains(note.ToString(), listed);
            Assert.Contains(file.ToString(), listed);
            foreach (var item in items)
                Assert.Equal(["created", "id", "kind", "locked", "size", "updated"], item!.AsObject().Select(p => p.Key).Order().ToArray());

            // Opened again with the passphrase alone: the browser unwraps the key, fetches the ciphertext and decrypts.
            var key = await h.Unlock(who, keys.Passphrase);
            var (noteHeader, noteBody) = VaultCrypto.Unseal(key, note, "note", VaultHousehold.Bytes((await h.Ok(who, new { op = "get", id = note.ToString() }))["item"]!["ciphertext"]));
            Assert.StartsWith(marker, Encoding.UTF8.GetString(noteBody));
            Assert.Equal("note", (string)noteHeader["kind"]!);
            var (_, fileBody) = VaultCrypto.Unseal(key, file, "file", VaultHousehold.Bytes((await h.Ok(who, new { op = "get", id = file.ToString() }))["item"]!["ciphertext"]));
            Assert.Equal(fileBytes, fileBody);
            // A wrong passphrase opens nothing.
            Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => h.Unlock(who, keys.Passphrase + "x").GetAwaiter().GetResult());

            // Now the scans: the database (search index and vectors with it), the archive, the engine's log, every request.
            Assert.Empty(await VaultScan.Database(S, needles));
            Assert.Empty(VaultScan.Files(h.Archive.Root, marker));
            Assert.Empty(VaultScan.Text(h.Door.Logs.Lines, needles));
            Assert.Empty(VaultScan.Text(h.Door.Requests, VaultScan.Needles("not-a-marker-" + Guid.NewGuid(), secrets)));
            Assert.Equal(0L, await Scoped.Scalar(S, "SELECT count(*) FROM resource_chunks WHERE resource_id=ANY(@ids)", ("ids", new[] { note, file })));

            // Unlock saves it back as a new Private thing (the browser's part: capture), then takes it out of the vault.
            var back = await h.Note(who, Encoding.UTF8.GetString(noteBody), ["demo"]);
            Assert.Equal("private", (await h.Memories.Get(who.Login, back, default))!.Scope);
            Assert.Equal("invalid", await h.Refused(who, new { op = "remove", id = note.ToString(), confirm = "yes" }));
            Assert.True((bool)(await h.Ok(who, new { op = "remove", id = note.ToString(), confirm = note.ToString() }))["removed"]!);
            Assert.Equal("unknown", await h.Refused(who, new { op = "get", id = note.ToString() }));
        }
    }

    // A backup made after a lock (engine/backup's pg_dump, uncompressed here so a plain copy would show, and the archive's
    // copy) holds neither the plain copy nor a usable key.
    [RestoreFact] public async Task A_backup_made_after_a_lock_holds_no_plain_copy_and_no_key()
    {
        await using var h = await VaultHousehold.Open(fixture);
        var keys = await h.SetUp(h.Alex);
        var marker = $"DEMOVAULTMARK{Guid.NewGuid():N}";
        var note = await h.Note(h.Alex, $"{marker} DEMO a fictional note locked before the backup.");
        var bytes = Encoding.UTF8.GetBytes($"{marker} DEMO a fictional file locked before the backup.\n");
        var file = await h.Upload(h.Alex, "DEMO backup.txt", bytes);
        var (revision, cipher) = await h.NoteCipher(h.Alex, keys.Key, note);
        await h.Ok(h.Alex, new { op = "lock_note", id = note.ToString(), expected = revision, ciphertext = cipher });
        await h.Ok(h.Alex, new { op = "lock_file", id = file.ToString(), ciphertext = VaultHousehold.FileCipher(keys.Key, file, "DEMO backup.txt", bytes) });

        var container = Environment.GetEnvironmentVariable("RHYTHM_TEST_DB_CONTAINER")!;
        var start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "exec", container, "pg_dump", "-U", "postgres", "--format=custom", "--compress=0", "--no-owner", "--no-acl", fixture.Name })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        using var dump = new MemoryStream();
        var copy = process.StandardOutput.BaseStream.CopyToAsync(dump);
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        await copy;
        Assert.True(process.ExitCode == 0, await error);
        var text = Encoding.Latin1.GetString(dump.ToArray());
        Assert.Contains("vault_items", text);
        var secrets = VaultScan.KeyNeedles(keys.Key).Append(keys.Passphrase).Append(h.Kit!.Text).Append(h.Kit.Text.Replace("-", "")).Concat(VaultScan.KeyNeedles(h.Kit.D));
        Assert.Empty(VaultScan.Text([text], VaultScan.Needles(marker, secrets)));
        // A binary dump keeps bytea as bytes: the marker's own bytes and the key's raw bytes are not there either.
        Assert.Equal(-1, dump.ToArray().AsSpan().IndexOf(Encoding.UTF8.GetBytes(marker)));
        Assert.Equal(-1, dump.ToArray().AsSpan().IndexOf(keys.Key));
        Assert.Empty(VaultScan.Files(h.Archive.Root, marker));
    }
}

// Every MCP tool an AI client has, called as alex's own AI client and as the shared AI account for alex, after alex locked
// a note and a file: no answer carries a word of them or a key, and no AI token has the vault tool at all.
public sealed class VaultAnswerTests(DatabaseFixture fixture, Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<DatabaseFixture>
{
    NpgsqlDataSource S => fixture.Source;

    async Task<string> Token(string name, string? person = null, bool shared = false)
    {
        var file = Path.Combine(Path.GetTempPath(), "rhythm-vault-" + Guid.NewGuid().ToString("N"), "token");
        await new Principals(S).Create(name, "harness", null, person, file, default, sharedAccount: shared);
        var token = await File.ReadAllTextAsync(file);
        Directory.Delete(Path.GetDirectoryName(file)!, true);
        return token;
    }

    static readonly string[] Ids = ["id", "memory", "memory_id", "resource_id", "resourceId", "source", "target", "from", "to", "replaces", "star",
        "graph_id", "graphId", "dashboard_id", "dashboardId", "item", "parent", "document"];
    static readonly string[] Queries = ["query", "q", "text", "question", "topic", "search", "about"];

    // Arguments for a tool from its schema: the locked id wherever an id goes, the probe wherever a query goes, and the
    // least the schema takes elsewhere (a read only; a write is called only when it names the locked id).
    static bool Has(JsonElement e, string name, out JsonElement value)
    {
        value = default;
        return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out value);
    }

    static Dictionary<string, object?> Fill(JsonElement schema, string id, string probe, bool read)
    {
        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (!Has(schema, "properties", out var properties) || properties.ValueKind != JsonValueKind.Object) return args;
        var required = Has(schema, "required", out var r) && r.ValueKind == JsonValueKind.Array ? r.EnumerateArray().Select(x => x.GetString()!).ToHashSet() : [];
        foreach (var p in properties.EnumerateObject())
        {
            var spec = p.Value;
            var type = Has(spec, "type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            object? value = null;
            if (Ids.Contains(p.Name) || p.Name.EndsWith("_id", StringComparison.Ordinal))
                value = type == "array" ? new[] { id } : type is "string" or null ? id : null;
            else if (read && Queries.Contains(p.Name) && type is "string" or null) value = probe;
            if (value is null && !required.Contains(p.Name)) continue;
            value ??= type switch
            {
                "integer" => Has(spec, "minimum", out var min) && min.ValueKind == JsonValueKind.Number ? (int)min.GetDouble() : 1,
                "number" => Has(spec, "minimum", out var min) && min.ValueKind == JsonValueKind.Number ? min.GetDouble() : 1,
                "boolean" => false,
                "array" => Array.Empty<string>(),
                "object" => new Dictionary<string, object?>(),
                _ when Has(spec, "enum", out var e) && e.ValueKind == JsonValueKind.Array && e.GetArrayLength() > 0 => e[0].ValueKind == JsonValueKind.String ? e[0].GetString() : null,
                _ when Has(spec, "format", out var f) && f.GetString() == "uuid" => id,
                _ when Has(spec, "format", out var f) && f.GetString() == "date" => "2026-12-01",
                _ when Has(spec, "format", out var f) && f.GetString() == "date-time" => "2026-12-01T09:00:00Z",
                _ => read ? probe : "DEMO",
            };
            args[p.Name] = value;
        }
        return args;
    }

    static string Text(CallToolResult result) =>
        string.Join(" ", result.Content.OfType<TextContentBlock>().Select(c => c.Text)) + " " + result.StructuredContent?.ToString();

    [PostgresFact] public async Task No_tool_of_any_AI_token_answers_a_word_of_a_locked_thing_or_reaches_the_vault()
    {
        await using var h = await VaultHousehold.Open(fixture);
        var keys = await h.SetUp(h.Alex);
        var marker = $"DEMOVAULTMARK{Guid.NewGuid():N}";
        var probe = $"zqprobe{Guid.NewGuid():N}"[..20];
        var note = await h.Note(h.Alex, $"{marker} DEMO alex's fictional {probe} note.");
        var bytes = Encoding.UTF8.GetBytes($"{marker} DEMO alex's fictional {probe} file.\n");
        var file = await h.Upload(h.Alex, "DEMO answers.txt", bytes);
        var config = MemoryToolSettings.On;
        await using var engine = await McpEngine.Start(config, fixture.Db, Engine.Door(fixture.Db, config));
        var alexToken = await Token("vault-ai-alex", "alex");
        await using var ai = await McpEngine.Connect(engine.Handler(), "Bearer " + alexToken);
        // Before the lock alex's AI client reads the note: the scan below would see it.
        Assert.Contains(marker, Text(await ai.CallToolAsync("get", new Dictionary<string, object?> { ["id"] = note.ToString() })));

        var (revision, cipher) = await h.NoteCipher(h.Alex, keys.Key, note);
        await h.Ok(h.Alex, new { op = "lock_note", id = note.ToString(), expected = revision, ciphertext = cipher });
        await h.Ok(h.Alex, new { op = "lock_file", id = file.ToString(), ciphertext = VaultHousehold.FileCipher(keys.Key, file, "DEMO answers.txt", bytes) });
        var needles = VaultScan.Needles(marker, VaultScan.KeyNeedles(keys.Key).Append(keys.Passphrase).Append(h.Kit!.Text));

        var shared = await Token("vault-ai-family", shared: true);
        await using var family = await McpEngine.Connect(engine.Handler(), "Bearer " + shared);
        var sam = await Token("vault-ai-sam", "sam");
        await using var samAi = await McpEngine.Connect(engine.Handler(), "Bearer " + sam);
        var house = await Token("vault-ai-house");
        await using var houseAi = await McpEngine.Connect(engine.Handler(), "Bearer " + house);
        var called = new List<string>();
        foreach (var (client, who) in new[] { (ai, "alex"), (family, "family"), (samAi, "sam"), (houseAi, "house") })
        {
            var tools = await client.ListToolsAsync();
            Assert.DoesNotContain(tools, t => t.Name == AppVault.Name);
            await Assert.ThrowsAnyAsync<Exception>(async () =>
            {
                var refused = await client.CallToolAsync(AppVault.Name, new Dictionary<string, object?> { ["op"] = "list" });
                if (refused.IsError == true) throw new InvalidOperationException(Text(refused));
            });
            foreach (var tool in tools)
            {
                var read = tool.ProtocolTool.Annotations?.ReadOnlyHint == true;
                foreach (var id in new[] { note.ToString(), file.ToString() })
                {
                    var args = Fill(tool.ProtocolTool.InputSchema, id, probe, read);
                    if (who == "family") args["person"] = "alex";
                    if (!read && !args.Values.Any(v => v is string s && s == id || v is string[] a && a.Contains(id))) continue;
                    string answer;
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    try { answer = Text(await client.CallToolAsync(tool.Name, args, cancellationToken: timeout.Token)); }
                    catch (Exception e) when (e is not OperationCanceledException) { answer = e.Message; }
                    Assert.True(VaultScan.Text([answer], needles).Length == 0, $"{who} {tool.Name}: {answer}");
                    called.Add($"{who}:{tool.Name}");
                }
            }
        }
        Assert.True(called.Count(c => c.StartsWith("alex:", StringComparison.Ordinal)) >= 40, string.Join(", ", called));
        output.WriteLine($"{called.Count} calls, each tool with the note's and the file's id: {string.Join(", ", called.Distinct())}");
        // The app's own reads of alex's session say nothing of them either: its memories, their history, and search.
        foreach (var args in new object[] { new { op = "list", query = probe }, new { op = "get", id = note.ToString() }, new { op = "history", id = note.ToString() } })
        {
            var (_, answer) = await h.Door.Call(h.Alex.Token, AppEndpoint.Memories, args);
            Assert.Empty(VaultScan.Text([answer?.ToJsonString() ?? ""], needles));
        }
        Assert.Empty(await VaultScan.Database(S, needles.Where(n => n != marker.ToLowerInvariant()).ToArray()));
    }
}

// Who is refused: the other adult (answered as if nothing were there), the household view, a screen, a session signed
// out or revoked, and memory scopes off. Nothing moves for any of them.
public sealed class VaultRefusalTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    NpgsqlDataSource S => fixture.Source;

    [PostgresFact] public async Task Only_the_owners_own_session_reaches_a_locked_thing()
    {
        await using var h = await VaultHousehold.Open(fixture);
        // sam can't make the household's kit, nor set up a vault before the admin has.
        var samKey = VaultCrypto.Random(32);
        var salt = VaultCrypto.Random(16);
        var wrapped = VaultHousehold.B64(VaultCrypto.Wrap(VaultCrypto.Kek("DEMO sam early", salt, VaultCrypto.Iterations), samKey, "sam"));
        var early = VaultCrypto.NewKit();
        Assert.False((bool)(await h.Ok(h.Sam, new { op = "status" }))["mayMakeKit"]!);
        Assert.Equal("invalid", await h.Refused(h.Sam, new
        {
            op = "setup", iterations = VaultCrypto.Iterations, salt = VaultHousehold.B64(salt), wrapped, check = VaultHousehold.B64(VaultCrypto.Check(samKey)),
            recoveryKey = Guid.NewGuid().ToString(), recoveryWrapped = VaultHousehold.B64(VaultCrypto.RecoveryWrap(early, samKey, "sam")),
        }));
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Vault(h.Sam, new
        {
            op = "setup", iterations = VaultCrypto.Iterations, salt = VaultHousehold.B64(salt), wrapped, check = VaultHousehold.B64(VaultCrypto.Check(samKey)),
            recoveryKey = Guid.NewGuid().ToString(), recoveryWrapped = VaultHousehold.B64(VaultCrypto.RecoveryWrap(early, samKey, "sam")), publicKey = early.Public,
        })).Status);
        Assert.Equal(0L, await Scoped.Scalar(S, "SELECT count(*) FROM vault_recovery_keys"));

        var alex = await h.SetUp(h.Alex);
        await h.SetUp(h.Sam);
        var note = await h.Note(h.Alex, "DEMO alex's fictional locked note for refusals.");
        var (revision, cipher) = await h.NoteCipher(h.Alex, alex.Key, note);
        // sam can't lock alex's note: it is no memory of sam's.
        Assert.Equal("unknown", await h.Refused(h.Sam, new { op = "lock_note", id = note.ToString(), expected = revision, ciphertext = cipher }));
        await h.Ok(h.Alex, new { op = "lock_note", id = note.ToString(), expected = revision, ciphertext = cipher });
        var before = await VaultScan.Counts(S);

        // sam: as if nothing were there.
        Assert.Equal("unknown", await h.Refused(h.Sam, new { op = "get", id = note.ToString() }));
        Assert.Equal("unknown", await h.Refused(h.Sam, new { op = "remove", id = note.ToString(), confirm = note.ToString() }));
        Assert.DoesNotContain((await h.Ok(h.Sam, new { op = "list" }))["items"]!.AsArray(), i => (string)i!["id"]! == note.ToString());
        Assert.Equal("sam", (string)(await h.Ok(h.Sam, new { op = "status" }))["person"]!);
        // Recovery is the admin's: sam is refused every step of it.
        foreach (var step in new object[] { new { op = "recover_people" }, new { op = "recover_start", person = "alex" } })
            Assert.Equal(HttpStatusCode.Forbidden, (await h.Vault(h.Sam, step)).Status);

        // The household view, and a screen: refused, whatever they ask.
        var (screenCode, _) = await new ViewerSessions(S).InviteScreen("kitchen", 15, default);
        var screen = Principals.NewToken();
        Assert.Equal("kitchen", (await new ViewerSessions(S).Open(h.App, screenCode, screen, default)).Screen);
        foreach (var token in new[] { h.Shared, screen })
            foreach (var args in new object[] { new { op = "status" }, new { op = "list" }, new { op = "get", id = note.ToString() }, new { op = "recover_people" } })
                Assert.Equal(HttpStatusCode.Forbidden, (await h.Vault(token, args)).Status);
        // Listed to every app login while sessions are on, as the Members page is; answered to none of these.
        Assert.Contains(AppVault.Name, await h.Door.Tools(h.Shared));

        // Scopes off: nothing is Private, so nothing opens.
        await Scoped.Mode(S, "off");
        Assert.Equal("invalid", await h.Refused(h.Alex, new { op = "list" }));
        await Scoped.Mode(S, "on");

        // A session past its 30 days, then one signed out, then one revoked: none opens it.
        await Scoped.Execute(S, "UPDATE principals SET created_at=now()-interval '31 days' WHERE id=@id", ("id", h.Alex.Login));
        Assert.True((await h.Vault(h.Alex, new { op = "get", id = note.ToString() })).Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized);
        await Scoped.Execute(S, "UPDATE principals SET created_at=now() WHERE id=@id", ("id", h.Alex.Login));
        Assert.True((bool)(await h.Ok(h.Alex, new { op = "get", id = note.ToString() }))["ok"]!);
        Assert.True(await new ViewerSessions(S).End(h.Alex.Login, default));
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.Vault(h.Alex, new { op = "get", id = note.ToString() })).Status);
        var (code, _) = await new ViewerSessions(S).Invite("alex", 15, default);
        var again = Principals.NewToken();
        Assert.Equal("alex", await new ViewerSessions(S).Enrol(h.App, code, again, default));
        Assert.True((bool)(await h.Vault(again, new { op = "get", id = note.ToString() })).Content!["ok"]!);
        Assert.Equal(1, (await new ViewerSessions(S).Revoke(null, "alex", default)).Sessions);
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.Vault(again, new { op = "get", id = note.ToString() })).Status);
        // The database refuses each of these logins itself, whatever the door does.
        foreach (var login in new[] { h.App, h.Alex.Login })
            Assert.Equal("42501", await Scoped.Refused(() => Scoped.Scalar(S, "SELECT vault_item(@p,@i)", ("p", login), ("i", note))));
        var client = await Scoped.Principal(S, "vault-refusal-ai", "harness", "alex");
        Assert.Equal("42501", await Scoped.Refused(() => Scoped.Scalar(S, "SELECT vault_list(@p)", ("p", client))));
        // The engine's own login reads no vault table but through these functions: no grant to PUBLIC.
        Assert.Equal(false, await Scoped.Scalar(S, "SELECT has_table_privilege('public','vault_items','SELECT')"));

        // Nothing moved for any of them but the sessions themselves.
        Assert.Empty(VaultScan.Moved(before, await VaultScan.Counts(S)).Keys.Except(["principals", "viewer_codes", "admin_events", "install_settings"]));
        Assert.Equal(1L, await Scoped.Scalar(S, "SELECT count(*) FROM vault_items WHERE id=@id", ("id", note)));
    }

}

// What can't be locked is refused before anything is written, in a database of its own (its vault is set up first).
public sealed class VaultLockRefusalTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    NpgsqlDataSource S => fixture.Source;

    // What can't be locked is refused before anything is written: Family's, another person's, held, in the trash, a
    // ticket, in a capsule, kept in step by a connected source, a stale revision, too large, a folder's file, a file over
    // 5 MiB, and before a vault is set up. lockable says the same of each note beforehand, in the same words.
    [PostgresFact] public async Task What_cannot_be_locked_is_refused_and_nothing_moves()
    {
        await using var h = await VaultHousehold.Open(fixture);
        var tiny = VaultHousehold.B64(VaultCrypto.Lock(VaultCrypto.Random(32), Guid.NewGuid(), "note", new JsonObject { ["v"] = 1 }, [1]));
        var mine = await h.Note(h.Alex, "DEMO a note alex will try to lock before her vault.");
        if (!await AlexHasVault()) Assert.Equal("invalid", await h.Refused(h.Alex, new { op = "lock_note", id = mine.ToString(), expected = 1, ciphertext = tiny }));
        var keys = await h.SetUp(h.Alex);
        var before = await VaultScan.Counts(S);
        var family = (await h.Memories.Create(h.Alex.Login, new MemoryDraft("DEMO a Family note.", Scope: "shared"), VaultHousehold.AppCall, default)).Id;
        var trashed = await h.Note(h.Alex, "DEMO a note in the trash.");
        await h.Memories.Forget(h.Alex.Login, trashed, 1, VaultHousehold.AppCall, default);
        var capsule = await h.Note(h.Alex, "DEMO a note in a capsule slot.");
        await MemoryRows.Run(S, "UPDATE memories SET capsule='core',capsule_slot='identity' WHERE id=@id", ("id", capsule));
        var held = await h.Note(h.Alex, "DEMO a held note.");
        await MemoryRows.Run(S, "UPDATE memories SET hold='review' WHERE id=@id", ("id", held));
        var samNote = await h.Note(h.Sam, "DEMO sam's own note.");
        // A capture connection keeps this one in step with an outside page (067's mirror): locked, it would come back plain
        // as a new memory at the connection's next sync.
        var mirrored = await h.Note(h.Alex, "DEMO a page a notes app keeps in step.");
        await MemoryRows.Run(S, "INSERT INTO memory_mirrors(memory_id,connection,external_id) VALUES(@id,'demo-notes','page/1')", ("id", mirrored));
        var unknown = Guid.NewGuid();
        before = await VaultScan.Counts(S);
        const string kept = "It is kept in step with a connected source, which would bring it back: lock a note of your own instead";
        var asked = new[] { mine, mirrored, trashed, capsule, held, family, samNote, unknown };
        for (var pass = 0; pass < 2; pass++)
        {
            var notes = (await h.Ok(h.Alex, new { op = "lockable", ids = asked.Select(x => x.ToString()).ToArray() }))["notes"]!.AsArray();
            Assert.Equal(asked, notes.Select(n => Guid.Parse((string)n!["id"]!)).ToArray());
            Assert.Equal([true, false, false, false, false, false, false, false], notes.Select(n => (bool)n!["lockable"]!).ToArray());
            Assert.Equal((IEnumerable<string?>)[null, kept, "It is in the trash: bring it back first",
                "It is in a capsule slot, which AI clients read: take it out of the capsule first", "It is held for review: release it first",
                "No memory of yours has that id", "No memory of yours has that id", "No memory of yours has that id"],
                notes.Select(n => (string?)n!["reason"]));
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await h.Vault(h.Alex, new { op = "lockable", ids = Array.Empty<string>() })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.Vault(h.Alex, new { op = "lockable", ids = Enumerable.Range(0, 101).Select(_ => Guid.NewGuid().ToString()).ToArray() })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.Vault(h.Alex, new { op = "lockable", ids = new[] { "not an id" } })).Status);
        foreach (var (id, expected, code) in new[] { (family, 1, "unknown"), (samNote, 1, "unknown"), (trashed, 1, "invalid"), (capsule, 1, "invalid"),
            (held, 1, "invalid"), (mirrored, 1, "invalid"), (mine, 9, "conflict"), (unknown, 1, "unknown") })
            Assert.Equal((id, code), (id, await h.Refused(h.Alex, new { op = "lock_note", id = id.ToString(), expected, ciphertext = tiny })));
        var (status, said) = await h.Vault(h.Alex, new { op = "lock_note", id = mirrored.ToString(), expected = 1, ciphertext = tiny });
        Assert.Equal((HttpStatusCode.OK, kept), (status, (string?)said!["reason"]));
        // Nothing moved for any of these, in any table: the mirrored note and its mirror are both still there.
        Assert.Empty(VaultScan.Moved(before, await VaultScan.Counts(S)));
        Assert.Equal(1L, await Scoped.Scalar(S, "SELECT count(*) FROM memory_mirrors x JOIN memories m ON m.id=x.memory_id WHERE x.memory_id=@id", ("id", mirrored)));
        // Too large, or not this version's format, is refused at the door before the database sees it.
        var big = new byte[Vault.NoteMax + 1]; big[0] = 1;
        Assert.Equal(HttpStatusCode.BadRequest, (await h.Vault(h.Alex, new { op = "lock_note", id = mine.ToString(), expected = 1, ciphertext = VaultHousehold.B64(big) })).Status);
        var version2 = Convert.FromBase64String(tiny); version2[0] = 2;
        Assert.Equal("invalid", await h.Refused(h.Alex, new { op = "lock_note", id = mine.ToString(), expected = 1, ciphertext = VaultHousehold.B64(version2) }));
        Assert.Equal(HttpStatusCode.BadRequest, (await h.Vault(h.Alex, new { op = "lock_note", id = mine.ToString(), expected = 1, ciphertext = tiny, title = "x" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.Vault(h.Alex, new { op = "setup", iterations = 1000, salt = "AA==", wrapped = "AA==", check = "AA==", recoveryKey = Guid.NewGuid().ToString(), recoveryWrapped = "AA==" })).Status);
        // A folder's file and a Family upload are not lockable; nor is a file over 5 MiB.
        var folderFile = await Scoped.Row(S, "alex", "documents", "private", "folder-file.txt");
        var familyFile = await Scoped.Row(S, "household", "documents", "shared", "upload:" + new string('a', 32));
        var largeFile = await Scoped.Row(S, "alex", "documents", "private", "upload:own:" + new string('b', 32));
        await MemoryRows.Run(S, "UPDATE resources SET metadata=jsonb_build_object('bytes',6000000) WHERE id=@id", ("id", largeFile));
        var fileCipher = VaultHousehold.FileCipher(keys.Key, Guid.NewGuid(), "x.txt", [1, 2, 3]);
        before = await VaultScan.Counts(S);
        Assert.Equal("unknown", await h.Refused(h.Alex, new { op = "lock_file", id = folderFile.ToString(), ciphertext = fileCipher }));
        Assert.Equal("unknown", await h.Refused(h.Alex, new { op = "lock_file", id = familyFile.ToString(), ciphertext = fileCipher }));
        Assert.Equal("invalid", await h.Refused(h.Alex, new { op = "lock_file", id = largeFile.ToString(), ciphertext = fileCipher }));
        Assert.Equal("unknown", await h.Refused(h.Alex, new { op = "lock_file", id = mine.ToString(), ciphertext = fileCipher }));
        Assert.Empty(VaultScan.Moved(before, await VaultScan.Counts(S)));
        // One more pass after a lock that went through: the same lock again moves nothing.
        var (revision, cipher) = await h.NoteCipher(h.Alex, keys.Key, mine);
        await h.Ok(h.Alex, new { op = "lock_note", id = mine.ToString(), expected = revision, ciphertext = cipher });
        var after = await VaultScan.Counts(S);
        Assert.Equal("unknown", await h.Refused(h.Alex, new { op = "lock_note", id = mine.ToString(), expected = revision, ciphertext = cipher }));
        Assert.Empty(VaultScan.Moved(after, await VaultScan.Counts(S)));

        async Task<bool> AlexHasVault() => await Scoped.Scalar(S, "SELECT count(*) FROM vault_keys WHERE person_id='alex'") is 1L;
    }
}

// A lost passphrase recovered with the kit: the admin's browser unwraps that vault's key with the kit and wraps it to a
// one-time code; the person types the code and sets a new passphrase. No request carries the kit, a plain key, the
// code or a passphrase; the setup audit records each step; the old passphrase opens nothing after.
public sealed class VaultRecoveryTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    NpgsqlDataSource S => fixture.Source;

    [PostgresFact] public async Task A_lost_passphrase_is_recovered_with_the_kit_and_no_request_carries_it()
    {
        await using var h = await VaultHousehold.Open(fixture);
        await h.SetUp(h.Alex);
        var sam = await h.SetUp(h.Sam);
        var note = await h.Note(h.Sam, "DEMO sam's fictional note, locked before the passphrase was lost.");
        var (revision, cipher) = await h.NoteCipher(h.Sam, sam.Key, note);
        await h.Ok(h.Sam, new { op = "lock_note", id = note.ToString(), expected = revision, ciphertext = cipher });
        var audit = (long)(await Scoped.Scalar(S, "SELECT coalesce(max(id),0) FROM admin_events"))!;
        var requests = h.Door.Requests.Count;

        // The admin: Recover vault, sam. The browser checks the kit against the household's public key and unwraps.
        var people = (await h.Ok(h.Alex, new { op = "recover_people" }))["people"]!.AsArray();
        Assert.Equal(["alex", "sam"], people.Select(p => (string)p!["person"]!).ToArray());
        var start = await h.Ok(h.Alex, new { op = "recover_start", person = "sam" });
        Assert.Equal(VaultCrypto.Base64Url(h.Kit!.X), (string)start["publicKey"]!["x"]!);
        var key = VaultCrypto.RecoveryUnwrap(h.Kit, VaultHousehold.Bytes(start["wrapped"]), "sam");
        Assert.Equal(sam.Key, key);
        // Another person's wrapping doesn't open as sam's: the person is bound into it.
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => VaultCrypto.RecoveryUnwrap(h.Kit, VaultHousehold.Bytes(start["wrapped"]), "alex"));
        var code = VaultCrypto.NewCode();
        var issued = await h.Ok(h.Alex, new
        {
            op = "recover_issue", person = "sam", iterations = VaultCrypto.Iterations,
            package = VaultHousehold.B64(VaultCrypto.CodeWrap(code, VaultCrypto.Iterations, key, "sam")), minutes = 60,
        });
        Assert.Equal("sam", (string)issued["person"]!);
        Assert.NotNull((await h.Ok(h.Sam, new { op = "status" }))["waiting"]);

        // sam: I have a recovery code. The browser opens the package with the code and sets a new passphrase.
        var waiting = (await h.Ok(h.Sam, new { op = "recover_take" }))["recovery"]!;
        var back = VaultCrypto.CodeUnwrap(code.ToLowerInvariant().Replace("-", " "), (int)waiting["iterations"]!, VaultHousehold.Bytes(waiting["package"]), "sam");
        Assert.Equal(sam.Key, back);
        var passphrase = $"DEMO sam new passphrase {Guid.NewGuid():N}";
        var salt = VaultCrypto.Random(16);
        // A key that isn't the vault's is refused: the check must match.
        var wrong = VaultCrypto.Random(32);
        Assert.Equal("invalid", await h.Refused(h.Sam, new
        {
            op = "recover_finish", iterations = VaultCrypto.Iterations, salt = VaultHousehold.B64(salt),
            wrapped = VaultHousehold.B64(VaultCrypto.Wrap(VaultCrypto.Kek(passphrase, salt, VaultCrypto.Iterations), wrong, "sam")), check = VaultHousehold.B64(VaultCrypto.Check(wrong)),
        }));
        var finished = await h.Ok(h.Sam, new
        {
            op = "recover_finish", iterations = VaultCrypto.Iterations, salt = VaultHousehold.B64(salt),
            wrapped = VaultHousehold.B64(VaultCrypto.Wrap(VaultCrypto.Kek(passphrase, salt, VaultCrypto.Iterations), back, "sam")), check = VaultHousehold.B64(VaultCrypto.Check(back)),
        });
        Assert.Null(finished["waiting"]);
        Assert.Equal(2, (int)finished["vault"]!["revision"]!);
        var oldPassphrase = sam.Passphrase;
        sam.Passphrase = passphrase;
        // The new passphrase opens the locked note; the old one opens nothing; the code is spent.
        var opened = await h.Unlock(h.Sam, passphrase);
        var (_, body) = VaultCrypto.Unseal(opened, note, "note", VaultHousehold.Bytes((await h.Ok(h.Sam, new { op = "get", id = note.ToString() }))["item"]!["ciphertext"]));
        Assert.StartsWith("DEMO sam's fictional note", Encoding.UTF8.GetString(body));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => h.Unlock(h.Sam, oldPassphrase).GetAwaiter().GetResult());
        Assert.Null((await h.Ok(h.Sam, new { op = "recover_take" }))["recovery"]);
        var after = await VaultScan.Counts(S);
        Assert.Equal("unknown", await h.Refused(h.Sam, new
        {
            op = "recover_finish", iterations = VaultCrypto.Iterations, salt = VaultHousehold.B64(salt),
            wrapped = VaultHousehold.B64(VaultCrypto.Wrap(VaultCrypto.Kek(passphrase, salt, VaultCrypto.Iterations), back, "sam")), check = VaultHousehold.B64(VaultCrypto.Check(back)),
        }));
        Assert.Empty(VaultScan.Moved(after, await VaultScan.Counts(S)));

        // No request to the engine carried the kit, a plain key, the code or either passphrase.
        var secrets = VaultScan.KeyNeedles(sam.Key, h.Kit.D).Concat([h.Kit.Text, h.Kit.Text.Replace("-", ""), code, VaultCrypto.Normal(code), oldPassphrase, passphrase]);
        var sent = h.Door.Requests.Skip(requests).ToArray();
        Assert.True(sent.Length >= 6);
        Assert.Empty(VaultScan.Text(sent, VaultScan.Needles("not-a-marker-" + Guid.NewGuid(), secrets)));
        Assert.Empty(await VaultScan.Database(S, VaultScan.Needles("not-a-marker-" + Guid.NewGuid(), secrets)));
        Assert.Empty(VaultScan.Text(h.Door.Logs.Lines, VaultScan.Needles("not-a-marker-" + Guid.NewGuid(), secrets)));

        // The setup audit: the recovery issued, sam's passphrase set by it, the recovery ended; never a key or a code.
        Assert.Equal(["vault_recovery_issued|sam", "vault_passphrase_set|sam|recovery", "vault_recovery_ended|sam|recovered"], await Events(audit));
        // Recovery opens only a vault of a current person, and the admin may not issue one that waits past a day.
        Assert.Equal("unknown", await h.Refused(h.Alex, new { op = "recover_start", person = "pat" }));
        Assert.Equal(HttpStatusCode.BadRequest, (await h.Vault(h.Alex, new
        {
            op = "recover_issue", person = "sam", iterations = VaultCrypto.Iterations,
            package = VaultHousehold.B64(VaultCrypto.CodeWrap(code, VaultCrypto.Iterations, key, "sam")), minutes = 1441,
        })).Status);
    }

    async Task<string[]> Events(long after)
    {
        var events = new List<string>();
        await using var cmd = S.CreateCommand("""
            SELECT event||'|'||coalesce(person_id,'-')||coalesce('|'||(detail->>'step'),'') FROM admin_events WHERE event LIKE 'vault%' AND id>@n ORDER BY id
            """);
        cmd.Parameters.AddWithValue("n", after);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) events.Add(reader.GetString(0));
        return [.. events];
    }
}

// The tool's shape alone (no database): exactly the members each op takes, each of its type and size.
public sealed class AppVaultArgumentTests
{
    static bool Allowed(string json) => AppVault.Allowed(JsonDocument.Parse(json).RootElement);

    [Fact] public void Each_op_takes_exactly_its_members_each_of_its_type_and_size()
    {
        var salt = Convert.ToBase64String(new byte[16]);
        var wrapped = Convert.ToBase64String(new byte[61]);
        var check = Convert.ToBase64String(new byte[32]);
        var id = Guid.NewGuid();
        Assert.True(Allowed("""{"op":"status"}"""));
        Assert.True(Allowed("""{"op":"list"}"""));
        Assert.False(Allowed("""{"op":"list","person":"alex"}"""));
        Assert.False(Allowed("""{"op":"open"}"""));
        Assert.False(Allowed("""{"op":"status","op":"list"}"""));
        Assert.True(Allowed($$"""{"op":"get","id":"{{id}}"}"""));
        Assert.False(Allowed("""{"op":"get","id":"not-a-uuid"}"""));
        Assert.True(Allowed($$"""{"op":"lockable","ids":["{{id}}","{{Guid.NewGuid()}}"]}"""));
        Assert.False(Allowed("""{"op":"lockable","ids":[]}"""));
        Assert.False(Allowed($$"""{"op":"lockable","ids":"{{id}}"}"""));
        Assert.False(Allowed($$"""{"op":"lockable","ids":["{{id}}",1]}"""));
        Assert.False(Allowed($$"""{"op":"lockable","id":"{{id}}"}"""));
        Assert.False(Allowed("""{"op":"lockable","ids":[""" + string.Join(",", Enumerable.Range(0, 101).Select(_ => $"\"{Guid.NewGuid()}\"")) + "]}"));
        Assert.True(Allowed($$"""{"op":"passphrase","revision":1,"iterations":600000,"salt":"{{salt}}","wrapped":"{{wrapped}}","check":"{{check}}"}"""));
        Assert.False(Allowed($$"""{"op":"passphrase","revision":1,"iterations":599999,"salt":"{{salt}}","wrapped":"{{wrapped}}","check":"{{check}}"}"""));
        Assert.False(Allowed($$"""{"op":"passphrase","revision":1,"iterations":600000,"salt":"{{check}}","wrapped":"{{wrapped}}","check":"{{check}}"}"""));
        Assert.False(Allowed($$"""{"op":"passphrase","revision":1,"iterations":600000,"salt":"{{salt}}","wrapped":"{{wrapped}}","check":"{{check}}","passphrase":"x"}"""));
        var note = Convert.ToBase64String(new byte[Vault.NoteMax]);
        Assert.True(Allowed($$"""{"op":"lock_note","id":"{{id}}","expected":1,"ciphertext":"{{note}}"}"""));
        Assert.False(Allowed($$"""{"op":"lock_note","id":"{{id}}","expected":1,"ciphertext":"{{Convert.ToBase64String(new byte[Vault.NoteMax + 1])}}"}"""));
        Assert.True(Allowed($$"""{"op":"lock_file","id":"{{id}}","ciphertext":"{{Convert.ToBase64String(new byte[Vault.NoteMax + 1])}}"}"""));
        Assert.False(Allowed($$"""{"op":"lock_file","id":"{{id}}","ciphertext":"{{Convert.ToBase64String(new byte[Vault.FileMax + 1])}}"}"""));
        Assert.False(Allowed($$"""{"op":"lock_file","id":"{{id}}","ciphertext":"not base64!"}"""));
        Assert.True(Allowed("""{"op":"recover_start","person":"sam"}"""));
        Assert.False(Allowed("""{"op":"recover_start","person":"Sam Smith"}"""));
        var key = VaultCrypto.NewKit().Public.ToJsonString();
        Assert.True(Allowed($$"""{"op":"setup","iterations":600000,"salt":"{{salt}}","wrapped":"{{wrapped}}","check":"{{check}}","recoveryKey":"{{id}}","recoveryWrapped":"{{Convert.ToBase64String(new byte[126])}}","publicKey":{{key}}}"""));
        var setup = $$"""{"op":"setup","iterations":600000,"salt":"{{salt}}","wrapped":"{{wrapped}}","check":"{{check}}","recoveryKey":"{{id}}","recoveryWrapped":"{{Convert.ToBase64String(new byte[126])}}","publicKey":""";
        Assert.False(Allowed(setup + """{"kty":"EC","crv":"P-256","x":"a","y":"b"}""" + "}"));
        var a = new string('A', 43);
        Assert.False(Allowed(setup + $$"""{"kty":"EC","crv":"P-256","x":"{{a}}","y":"{{a}}","d":"{{a}}"}""" + "}"));
        Assert.True(Allowed(setup + $$"""{"kty":"EC","crv":"P-256","x":"{{a}}","y":"{{a}}"}""" + "}"));
        Assert.True(Allowed($$"""{"op":"recover_issue","person":"sam","iterations":600000,"package":"{{Convert.ToBase64String(new byte[77])}}","minutes":5}"""));
        Assert.False(Allowed($$"""{"op":"recover_issue","person":"sam","iterations":600000,"package":"{{Convert.ToBase64String(new byte[77])}}","minutes":4}"""));
    }

    // The test's own copy of format 1 opens what it sealed and nothing else: a different id, kind or person fails.
    [Fact] public void Format_one_binds_each_item_to_its_id_and_kind_and_each_key_to_its_person()
    {
        var key = VaultCrypto.Random(32);
        var id = Guid.NewGuid();
        var item = VaultCrypto.Lock(key, id, "note", new JsonObject { ["v"] = 1, ["title"] = "DEMO" }, Encoding.UTF8.GetBytes("DEMO body"));
        Assert.Equal("DEMO body", Encoding.UTF8.GetString(VaultCrypto.Unseal(key, id, "note", item).Body));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => VaultCrypto.Unseal(key, Guid.NewGuid(), "note", item));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => VaultCrypto.Unseal(key, id, "file", item));
        var salt = VaultCrypto.Random(16);
        var kek = VaultCrypto.Kek("DEMO pass", salt, VaultCrypto.Iterations);
        var wrapped = VaultCrypto.Wrap(kek, key, "alex");
        Assert.Equal(61, wrapped.Length);
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => VaultCrypto.Unwrap(kek, wrapped, "sam"));
        var kit = VaultCrypto.NewKit();
        Assert.Matches("^RHYTHM-KIT1-([A-Z2-7]{4}-){14}[A-Z2-7]{2}$", kit.Text);
        Assert.Equal(126, VaultCrypto.RecoveryWrap(kit, key, "alex").Length);
        Assert.Equal(77, VaultCrypto.CodeWrap(VaultCrypto.NewCode(), VaultCrypto.Iterations, key, "alex").Length);
        Assert.Matches("^([A-Z2-7]{4}-){6}[A-Z2-7]{2}$", VaultCrypto.NewCode());
    }
}
