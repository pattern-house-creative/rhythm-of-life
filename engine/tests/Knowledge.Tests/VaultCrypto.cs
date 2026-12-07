using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Knowledge.Tests;

// Format 1 of locked things (docs/security.md, Locked things; migration 139), as the app's vault code makes it
// (app/src/vault/crypto.ts, the same code the launcher carries), written again with .NET's own primitives so a test can
// play a person's browser. Nothing here is the engine's: the engine never derives, wraps or opens a key.
// - passphrase: PBKDF2-HMAC-SHA-256 over the NFC passphrase, a 16-byte salt and the vault's iterations, to a 256-bit
//   key-encryption key;
// - wrapped: 1 | IV (12) | AES-256-GCM(kek, vault key (32), aad "rhythm-vault/1/key/<person>") = 61 bytes;
// - check: SHA-256("rhythm-vault/1/check" | vault key) = 32 bytes;
// - recovery: an ECDH P-256 pair; the kit is "RHYTHM-KIT1-" and base32 of d (32) and the first 4 bytes of SHA-256 of the
//   public point, in groups of four; recoveryWrapped: 1 | E (65, uncompressed) | IV (12) | AES-256-GCM(HKDF-SHA-256(
//   ECDH(e, R), salt E, info "rhythm-vault/1/recovery/<person>"), vault key, aad info) = 126 bytes;
// - a recovery's package: 1 | salt (16) | IV (12) | AES-256-GCM(PBKDF2(code, salt, iterations), vault key, aad
//   "rhythm-vault/1/code/<person>") = 77 bytes; the one-time code is 16 random bytes in base32, groups of four;
// - an item: 1 | IV (12) | AES-256-GCM(vault key, envelope, aad "rhythm-vault/1/item/<id>/<kind>"), the envelope a
//   big-endian u32 header length, the header's JSON (its title inside) and the body.
internal static class VaultCrypto
{
    public const int Iterations = 600_000;
    const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
    public static byte[] Random(int count) => RandomNumberGenerator.GetBytes(count);

    public static byte[] Kek(string secret, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Utf8(secret.Normalize(NormalizationForm.FormC)), salt, iterations, HashAlgorithmName.SHA256, 32);

    static byte[] Seal(byte[] key, byte[] plain, string aad, byte[] prefix)
    {
        var iv = Random(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var gcm = new AesGcm(key, 16);
        gcm.Encrypt(iv, plain, cipher, tag, Utf8(aad));
        return [1, .. prefix, .. iv, .. cipher, .. tag];
    }

    static byte[] Open(byte[] key, byte[] sealedBytes, int skip, string aad)
    {
        if (sealedBytes[0] != 1) throw new CryptographicException("not format 1");
        var iv = sealedBytes.AsSpan(1 + skip, 12);
        var body = sealedBytes.AsSpan(13 + skip, sealedBytes.Length - 29 - skip);
        var tag = sealedBytes.AsSpan(sealedBytes.Length - 16);
        var plain = new byte[body.Length];
        using var gcm = new AesGcm(key, 16);
        gcm.Decrypt(iv, body, tag, plain, Utf8(aad));
        return plain;
    }

    public static byte[] Wrap(byte[] kek, byte[] key, string person) => Seal(kek, key, $"rhythm-vault/1/key/{person}", []);
    public static byte[] Unwrap(byte[] kek, byte[] wrapped, string person) => Open(kek, wrapped, 0, $"rhythm-vault/1/key/{person}");
    public static byte[] Check(byte[] key) => SHA256.HashData([.. Utf8("rhythm-vault/1/check"), .. key]);

    // The recovery key pair: its private half (d) and its public JWK.
    public sealed record Kit(byte[] D, byte[] X, byte[] Y, string Text)
    {
        public JsonObject Public => new() { ["kty"] = "EC", ["crv"] = "P-256", ["x"] = Base64Url(X), ["y"] = Base64Url(Y) };
    }

    public static Kit NewKit()
    {
        using var ec = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var p = ec.ExportParameters(true);
        var fingerprint = SHA256.HashData([4, .. p.Q.X!, .. p.Q.Y!])[..4];
        return new(p.D!, p.Q.X!, p.Q.Y!, "RHYTHM-KIT1-" + Groups(Base32([.. p.D!, .. fingerprint])));
    }

    public static byte[] RecoveryWrap(Kit kit, byte[] key, string person)
    {
        using var recipient = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new() { X = kit.X, Y = kit.Y } });
        using var ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var e = ephemeral.ExportParameters(false);
        byte[] point = [4, .. e.Q.X!, .. e.Q.Y!];
        var info = $"rhythm-vault/1/recovery/{person}";
        var secret = ephemeral.DeriveRawSecretAgreement(recipient.PublicKey);
        var aes = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, point, Utf8(info));
        return Seal(aes, key, info, point);
    }

    public static byte[] RecoveryUnwrap(Kit kit, byte[] wrapped, string person)
    {
        using var recipient = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = kit.D, Q = new() { X = kit.X, Y = kit.Y } });
        var point = wrapped.AsSpan(1, 65).ToArray();
        using var ephemeral = ECDiffieHellman.Create(new ECParameters
            { Curve = ECCurve.NamedCurves.nistP256, Q = new() { X = point[1..33], Y = point[33..] } });
        var info = $"rhythm-vault/1/recovery/{person}";
        var aes = HKDF.DeriveKey(HashAlgorithmName.SHA256, recipient.DeriveRawSecretAgreement(ephemeral.PublicKey), 32, point, Utf8(info));
        return Open(aes, wrapped, 65, info);
    }

    // A one-time code as the admin's browser shows it, and its normal form (what the person's browser derives from).
    public static string NewCode() => Groups(Base32(Random(16)));
    public static string Normal(string code) => new([.. code.ToUpperInvariant().Where(c => Alphabet.Contains(c))]);

    public static byte[] CodeWrap(string code, int iterations, byte[] key, string person)
    {
        var salt = Random(16);
        return Seal(Kek(Normal(code), salt, iterations), key, $"rhythm-vault/1/code/{person}", salt);
    }

    public static byte[] CodeUnwrap(string code, int iterations, byte[] package, string person) =>
        Open(Kek(Normal(code), package[1..17], iterations), package, 16, $"rhythm-vault/1/code/{person}");

    public static byte[] Envelope(JsonObject header, byte[] body)
    {
        var head = Utf8(header.ToJsonString());
        var length = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)head.Length);
        return [.. length, .. head, .. body];
    }

    public static (JsonObject Header, byte[] Body) Unseal(byte[] key, Guid id, string kind, byte[] item)
    {
        var plain = Open(key, item, 0, $"rhythm-vault/1/item/{id}/{kind}");
        var length = (int)BinaryPrimitives.ReadUInt32BigEndian(plain);
        return (JsonNode.Parse(plain.AsSpan(4, length))!.AsObject(), plain[(4 + length)..]);
    }

    public static byte[] Lock(byte[] key, Guid id, string kind, JsonObject header, byte[] body) =>
        Seal(key, Envelope(header, body), $"rhythm-vault/1/item/{id}/{kind}", []);

    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Base32(byte[] bytes)
    {
        var text = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = buffer << 8 | b;
            bits += 8;
            while (bits >= 5) { text.Append(Alphabet[buffer >> (bits - 5) & 31]); bits -= 5; }
            buffer &= (1 << bits) - 1;
        }
        if (bits > 0) text.Append(Alphabet[buffer << (5 - bits) & 31]);
        return text.ToString();
    }

    static string Groups(string text) => string.Join('-', text.Chunk(4).Select(c => new string(c)));
}
