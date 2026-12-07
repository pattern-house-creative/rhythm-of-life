using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

namespace Knowledge;

// Locked things (migration 139; docs/security.md, Locked things; docs/dev/family-accounts.md section 7, locked vault). A
// person's own browser, or the launcher's own copy of the same code, encrypts a Private note or a small Private file with
// their vault key and hands the engine only ciphertext. The engine keeps it with the owner, kind, size and dates, and
// removes the plain copy with everything made from it. It never sees a passphrase, a plain vault key or the recovery kit,
// and it decrypts nothing: every key argument here is already wrapped, and every check is of shapes and sizes. Each step
// is one checked function of 139, in a transaction that names the calling login for the setup audit.
public sealed class VaultRefused(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed partial class Vault(NpgsqlDataSource source, Archive? archive = null)
{
    // The largest ciphertext of each kind (139's checks): a note of today's 128 KiB with its title and tags, and a file of
    // 5 MiB with its name. The format's own overhead (version, IV, tag) is inside both.
    public const int NoteMax = 147456, FileMax = 5251072;
    // PBKDF2's iterations the engine takes: never fewer than OWASP's 600 000 for PBKDF2-HMAC-SHA-256.
    public const int MinIterations = 600_000, MaxIterations = 10_000_000;

    static string Code(string state) => state switch
    {
        "P0002" => "unknown", "40001" => "conflict", "23505" => "exists", _ => "invalid",
    };

    // One checked function, its answer as JSON (null for SQL null). A refusal a person can act on is VaultRefused, with
    // the function's own words; a login that may not is UnauthorizedAccessException, answered 403 like any other.
    async Task<JsonNode?> Call(Guid principal, string sql, CancellationToken ct, params (string Name, object? Value, NpgsqlDbType Type)[] args)
    {
        await using var c = await source.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await AdminAudit.As(c, tx, AdminActor.App(principal), ct);
        object? result;
        try
        {
            await using var cmd = new NpgsqlCommand(sql, c, tx);
            cmd.Parameters.Add(new NpgsqlParameter("principal", NpgsqlDbType.Uuid) { Value = principal });
            foreach (var (name, value, type) in args) cmd.Parameters.Add(new NpgsqlParameter(name, type) { Value = value ?? DBNull.Value });
            result = await cmd.ExecuteScalarAsync(ct);
        }
        catch (PostgresException e) when (e.SqlState == "42501") { throw new UnauthorizedAccessException(e.MessageText); }
        catch (PostgresException e) when (e.SqlState is "22023" or "P0002" or "40001" or "23505") { throw new VaultRefused(Code(e.SqlState), e.MessageText); }
        await tx.CommitAsync(ct);
        return result is string text ? JsonNode.Parse(text) : null;
    }

    static (string, object?, NpgsqlDbType) Bytes(string name, byte[]? value) => (name, value, NpgsqlDbType.Bytea);
    static (string, object?, NpgsqlDbType) Int(string name, int? value) => (name, value, NpgsqlDbType.Integer);
    static (string, object?, NpgsqlDbType) Id(string name, Guid? value) => (name, value, NpgsqlDbType.Uuid);
    static (string, object?, NpgsqlDbType) Text(string name, string? value) => (name, value, NpgsqlDbType.Text);

    public Task<JsonNode?> Status(Guid principal, CancellationToken ct) => Call(principal, "SELECT vault_status(@principal)::text", ct);

    // The public half of a new recovery key pair, exactly {kty: EC, crv: P-256, x, y}, or null for none.
    public static string? PublicKey(JsonObject? key)
    {
        if (key is null) return null;
        if (key.Count != 4 || key["kty"]?.GetValue<string>() != "EC" || key["crv"]?.GetValue<string>() != "P-256"
            || key["x"]?.GetValue<string>() is not { } x || key["y"]?.GetValue<string>() is not { } y
            || !Coordinate().IsMatch(x) || !Coordinate().IsMatch(y))
            throw new VaultRefused("invalid", "The recovery key's public half isn't a P-256 key");
        return new JsonObject { ["kty"] = "EC", ["crv"] = "P-256", ["x"] = x, ["y"] = y }.ToJsonString();
    }
    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")] private static partial Regex Coordinate();

    public Task<JsonNode?> Setup(Guid principal, int iterations, byte[] salt, byte[] wrapped, byte[] check, Guid recoveryKey,
        byte[] recoveryWrapped, JsonObject? publicKey, CancellationToken ct) =>
        Call(principal, "SELECT vault_setup(@principal,@iterations,@salt,@wrapped,@check,@key,@recovery,@public::jsonb)::text", ct,
            Int("iterations", iterations), Bytes("salt", salt), Bytes("wrapped", wrapped), Bytes("check", check), Id("key", recoveryKey),
            Bytes("recovery", recoveryWrapped), Text("public", PublicKey(publicKey)));

    public Task<JsonNode?> Passphrase(Guid principal, int revision, int iterations, byte[] salt, byte[] wrapped, byte[] check, CancellationToken ct) =>
        Call(principal, "SELECT vault_passphrase(@principal,@revision,@iterations,@salt,@wrapped,@check)::text", ct,
            Int("revision", revision), Int("iterations", iterations), Bytes("salt", salt), Bytes("wrapped", wrapped), Bytes("check", check));

    public Task<JsonNode?> List(Guid principal, CancellationToken ct) => Call(principal, "SELECT vault_list(@principal)::text", ct);

    public Task<JsonNode?> Item(Guid principal, Guid id, CancellationToken ct) =>
        Call(principal, "SELECT vault_item(@principal,@id)::text", ct, Id("id", id));

    // Whether each note could be locked now, and why not (139's vault_lock_refusal, the same words a lock would answer).
    public Task<JsonNode?> Lockable(Guid principal, Guid[] ids, CancellationToken ct) =>
        Call(principal, "SELECT vault_lockable(@principal,@ids)::text", ct, ("ids", ids, NpgsqlDbType.Array | NpgsqlDbType.Uuid));

    public Task<JsonNode?> LockMemory(Guid principal, Guid memory, int expected, byte[] ciphertext, CancellationToken ct) =>
        Call(principal, "SELECT vault_lock_memory(@principal,@id,@expected,@cipher)::text", ct,
            Id("id", memory), Int("expected", expected), Bytes("cipher", ciphertext));

    // A file: once the rows are gone, each archived original they named that no record names now is removed from the
    // archive too, so a backup made after the lock holds no plain copy. One a record still names (the same file kept by
    // someone else) stays: it is theirs.
    public async Task<JsonNode?> LockDocument(Guid principal, Guid document, byte[] ciphertext, CancellationToken ct)
    {
        var answer = await Call(principal, "SELECT vault_lock_document(@principal,@id,@cipher)::text", ct, Id("id", document), Bytes("cipher", ciphertext));
        var removed = 0;
        foreach (var path in answer?["paths"]?.AsArray().Select(p => p?.GetValue<string>()) ?? [])
            if (path is not null && await Forget(path, ct)) removed++;
        return new JsonObject { ["item"] = answer?["item"]?.DeepClone(), ["originals"] = removed };
    }

    async Task<bool> Forget(string relative, CancellationToken ct)
    {
        if (archive is null || !ArchivePath().IsMatch(relative)) return false;
        await using (var named = source.CreateCommand("SELECT vault_original_named(@p)"))
        {
            named.Parameters.AddWithValue("p", relative);
            if (await named.ExecuteScalarAsync(ct) is not false) return false;
        }
        var full = Path.GetFullPath(Path.Combine(archive.Root, relative));
        if (!full.StartsWith(archive.Root + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(full)) return false;
        File.Delete(full);
        return true;
    }
    [GeneratedRegex("\\A[0-9a-f]{2}/[0-9a-f]{64}\\z")] private static partial Regex ArchivePath();

    public Task<JsonNode?> Remove(Guid principal, Guid id, string confirm, CancellationToken ct) =>
        Call(principal, "SELECT vault_remove(@principal,@id,@confirm)::text", ct, Id("id", id), Text("confirm", confirm));

    public Task<JsonNode?> RecoverPeople(Guid principal, CancellationToken ct) => Call(principal, "SELECT vault_recover_people(@principal)::text", ct);

    public Task<JsonNode?> RecoverStart(Guid principal, string person, CancellationToken ct) =>
        Call(principal, "SELECT vault_recover_start(@principal,@person)::text", ct, Text("person", person));

    public Task<JsonNode?> RecoverIssue(Guid principal, string person, int iterations, byte[] package, int minutes, CancellationToken ct) =>
        Call(principal, "SELECT vault_recover_issue(@principal,@person,@iterations,@package,@minutes)::text", ct,
            Text("person", person), Int("iterations", iterations), Bytes("package", package), Int("minutes", minutes));

    public Task<JsonNode?> RecoverTake(Guid principal, CancellationToken ct) => Call(principal, "SELECT vault_recover_take(@principal)::text", ct);

    public Task<JsonNode?> RecoverFinish(Guid principal, int iterations, byte[] salt, byte[] wrapped, byte[] check, CancellationToken ct) =>
        Call(principal, "SELECT vault_recover_finish(@principal,@iterations,@salt,@wrapped,@check)::text", ct,
            Int("iterations", iterations), Bytes("salt", salt), Bytes("wrapped", wrapped), Bytes("check", check));
}
