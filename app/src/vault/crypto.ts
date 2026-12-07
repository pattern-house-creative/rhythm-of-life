// Locked things, format 1 (docs/security.md, Locked things; migration 139). Everything that encrypts or decrypts a
// locked thing, its key or the recovery kit is here, on the browser's own WebCrypto: AES-256-GCM, PBKDF2-HMAC-SHA-256,
// ECDH P-256 and HKDF-SHA-256. Nothing here is a cipher of our own, and nothing reaches the network: the engine gets
// only what these functions return (ciphertext and wrapped keys) and never derives, wraps or opens a key. The launcher
// carries this same file, bundled (apps/android-launcher/launcher/src/main/assets/vault/), and the engine's tests play a
// browser with the same format written again in .NET (engine/tests/Knowledge.Tests/VaultCrypto.cs).
//
// PBKDF2 and not a memory-hard function (Argon2, scrypt): it is the only passphrase function WebCrypto has, in every
// browser and Android's WebView, so the passphrase never meets code other than the platform's. Its 600,000 iterations
// of SHA-256 are what OWASP's password storage guidance asks for it. A memory-hard function would need a library of its
// own in the page, which the NAS serves; that is weaker than a slower but platform-made derivation.
//
// - the key-encryption key: PBKDF2(NFC passphrase, salt (16), iterations) to AES-256;
// - wrapped: 1 | IV (12) | AES-GCM(kek, vault key (32), aad "rhythm-vault/1/key/<person>") = 61 bytes;
// - check: SHA-256("rhythm-vault/1/check" | vault key), which lets the engine tell a new wrapping holds the same key;
// - the recovery kit: an ECDH P-256 pair; its text is "RHYTHM-KIT1-" and base32 of d (32) and the first four bytes of
//   SHA-256 of the public point, in groups of four. recoveryWrapped: 1 | E (65) | IV (12) | AES-GCM(HKDF-SHA-256(
//   ECDH(e, R), salt E, info "rhythm-vault/1/recovery/<person>"), vault key, aad info) = 126 bytes;
// - a recovery's package: 1 | salt (16) | IV (12) | AES-GCM(PBKDF2(code), vault key, aad "rhythm-vault/1/code/<person>")
//   = 77 bytes; the one-time code is 16 random bytes in base32, in groups of four;
// - an item: 1 | IV (12) | AES-GCM(vault key, envelope, aad "rhythm-vault/1/item/<id>/<kind>"); the envelope is a
//   big-endian u32 header length, the header's JSON (a note's details or a file's name and type) and the body.
//
// The vault key, once open, is a CryptoKey that can't be exported (session.ts keeps it in memory only). Its raw bytes
// exist only for the moments a key is made, wrapped again under a new passphrase, or recovered.

export const iterations = 600_000;
export const minIterations = 600_000;
export const maxIterations = 10_000_000;
// A file's plain size and a locked item's ciphertext, as the engine takes them (Vault.NoteMax, Vault.FileMax).
export const fileMax = 5 * 1024 * 1024;
export const noteCipherMax = 147_456;
export const fileCipherMax = 5_251_072;
export const kitPattern = /^RHYTHM-KIT1-(?:[A-Z2-7]{4}-){14}[A-Z2-7]{2}$/;

export type Kind = "note" | "file";
export interface PublicKey {
  kty: "EC";
  crv: "P-256";
  x: string;
  y: string;
}
export interface NoteHeader {
  v: 1;
  kind: "note";
  created: string;
  updated: string;
  tags: string[];
  memoryKind: string | null;
  importance: number | null;
}
export interface FileHeader {
  v: 1;
  kind: "file";
  name: string;
  type: string;
  bytes: number;
}
export type Header = NoteHeader | FileHeader;

export class VaultCryptoError extends Error {}

const subtle = () => {
  const s = globalThis.crypto?.subtle;
  if (!s) throw new VaultCryptoError("This browser can't lock things here: it has no WebCrypto (an https page is needed).");
  return s;
};
const utf8 = (text: string) => new TextEncoder().encode(text);
const random = (count: number) => globalThis.crypto.getRandomValues(new Uint8Array(count));
const join = (...parts: Uint8Array[]) => {
  const out = new Uint8Array(parts.reduce((n, p) => n + p.length, 0));
  let at = 0;
  for (const p of parts) {
    out.set(p, at);
    at += p.length;
  }
  return out;
};
// WebCrypto takes a BufferSource; a fresh ArrayBuffer view keeps TypeScript's typed-array generics content.
const buf = (bytes: Uint8Array) => bytes.slice() as Uint8Array<ArrayBuffer>;
export const wipe = (bytes: Uint8Array | null | undefined) => bytes?.fill(0);

const aad = {
  key: (person: string) => `rhythm-vault/1/key/${person}`,
  recovery: (person: string) => `rhythm-vault/1/recovery/${person}`,
  code: (person: string) => `rhythm-vault/1/code/${person}`,
  item: (id: string, kind: Kind) => `rhythm-vault/1/item/${id}/${kind}`,
};

// ---------------------------------------------------------------------------------------------------------------------
// Encodings.

export function toBase64(bytes: Uint8Array): string {
  let binary = "";
  for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  return btoa(binary);
}
export function fromBase64(text: string): Uint8Array {
  const binary = atob(text);
  const out = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) out[i] = binary.charCodeAt(i);
  return out;
}
const toBase64Url = (bytes: Uint8Array) => toBase64(bytes).replace(/=+$/, "").replace(/\+/g, "-").replace(/\//g, "_");
const fromBase64Url = (text: string) => fromBase64(text.replace(/-/g, "+").replace(/_/g, "/") + "=".repeat((4 - (text.length % 4)) % 4));

const alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
export function base32(bytes: Uint8Array): string {
  let text = "";
  let buffer = 0;
  let bits = 0;
  for (const b of bytes) {
    buffer = (buffer << 8) | b;
    bits += 8;
    while (bits >= 5) {
      text += alphabet[(buffer >> (bits - 5)) & 31];
      bits -= 5;
    }
    buffer &= (1 << bits) - 1;
  }
  if (bits > 0) text += alphabet[(buffer << (5 - bits)) & 31];
  return text;
}
function unbase32(text: string, count: number): Uint8Array | null {
  const out = new Uint8Array(count);
  let buffer = 0;
  let bits = 0;
  let at = 0;
  for (const c of text) {
    const v = alphabet.indexOf(c);
    if (v < 0) return null;
    buffer = ((buffer << 5) | v) & 0xffff;
    bits += 5;
    if (bits >= 8) {
      if (at === count) return null;
      out[at++] = (buffer >> (bits - 8)) & 0xff;
      bits -= 8;
    }
  }
  return at === count ? out : null;
}
const groups = (text: string) => text.match(/.{1,4}/g)!.join("-");

// ---------------------------------------------------------------------------------------------------------------------
// Sealing: 1 | prefix | IV | AES-GCM(key, plain, aad).

async function seal(key: CryptoKey, plain: Uint8Array, data: string, prefix = new Uint8Array(0)) {
  const iv = random(12);
  const cipher = new Uint8Array(await subtle().encrypt({ name: "AES-GCM", iv, additionalData: utf8(data) }, key, buf(plain)));
  return join(Uint8Array.of(1), prefix, iv, cipher);
}
async function open(key: CryptoKey, sealed: Uint8Array, skip: number, data: string) {
  if (sealed.length < 29 + skip || sealed[0] !== 1) throw new VaultCryptoError("This was made in a format this app doesn't know.");
  try {
    return new Uint8Array(
      await subtle().decrypt(
        { name: "AES-GCM", iv: buf(sealed.subarray(1 + skip, 13 + skip)), additionalData: utf8(data) },
        key,
        buf(sealed.subarray(13 + skip)),
      ),
    );
  } catch {
    throw new VaultCryptoError("It didn't open.");
  }
}
const aesKey = (raw: Uint8Array, usages: KeyUsage[]) => subtle().importKey("raw", buf(raw), { name: "AES-GCM" }, false, usages);

// ---------------------------------------------------------------------------------------------------------------------
// The passphrase and the vault key.

export async function kek(secret: string, salt: Uint8Array, count: number): Promise<CryptoKey> {
  const base = await subtle().importKey("raw", utf8(secret.normalize("NFC")), "PBKDF2", false, ["deriveKey"]);
  return subtle().deriveKey(
    { name: "PBKDF2", hash: "SHA-256", salt: buf(salt), iterations: count },
    base,
    { name: "AES-GCM", length: 256 },
    false,
    ["encrypt", "decrypt"],
  );
}

export const check = async (raw: Uint8Array) => new Uint8Array(await subtle().digest("SHA-256", buf(join(utf8("rhythm-vault/1/check"), raw))));

// A vault key wrapped under a passphrase, with what the engine keeps beside it.
export interface Wrapping {
  iterations: number;
  salt: Uint8Array;
  wrapped: Uint8Array;
  check: Uint8Array;
}
export async function wrapUnder(passphrase: string, raw: Uint8Array, person: string, count = iterations): Promise<Wrapping> {
  const salt = random(16);
  return { iterations: count, salt, wrapped: await seal(await kek(passphrase, salt, count), raw, aad.key(person)), check: await check(raw) };
}

// The raw key, for a moment: only to wrap it again (a new passphrase). Throws VaultCryptoError for a wrong passphrase.
export async function rawKey(passphrase: string, salt: Uint8Array, count: number, wrapped: Uint8Array, person: string) {
  return open(await kek(passphrase, salt, count), wrapped, 0, aad.key(person));
}

// The vault key as a CryptoKey that can't be exported: what an open vault holds.
export async function openKey(passphrase: string, salt: Uint8Array, count: number, wrapped: Uint8Array, person: string) {
  const raw = await rawKey(passphrase, salt, count, wrapped, person);
  try {
    return await aesKey(raw, ["encrypt", "decrypt"]);
  } finally {
    wipe(raw);
  }
}
export const keyOf = (raw: Uint8Array) => aesKey(raw, ["encrypt", "decrypt"]);
export const newRawKey = () => random(32);

// ---------------------------------------------------------------------------------------------------------------------
// The recovery kit.

export interface Kit {
  text: string;
  publicKey: PublicKey;
}
const point = (key: PublicKey) => join(Uint8Array.of(4), fromBase64Url(key.x), fromBase64Url(key.y));
const fingerprint = async (key: PublicKey) => new Uint8Array(await subtle().digest("SHA-256", buf(point(key)))).subarray(0, 4);

// A new key pair, made here: the kit's text (its private half, shown once) and the public half the NAS keeps.
export async function newKit(): Promise<Kit> {
  const pair = (await subtle().generateKey({ name: "ECDH", namedCurve: "P-256" }, true, ["deriveBits"])) as CryptoKeyPair;
  const jwk = await subtle().exportKey("jwk", pair.privateKey);
  const publicKey: PublicKey = { kty: "EC", crv: "P-256", x: jwk.x!, y: jwk.y! };
  const d = fromBase64Url(jwk.d!);
  const text = "RHYTHM-KIT1-" + groups(base32(join(d, await fingerprint(publicKey))));
  wipe(d);
  return { text, publicKey };
}

// The kit's text as typed or pasted: spaces, line breaks and case don't matter.
export const kitText = (typed: string) => {
  const letters = typed.toUpperCase().replace(/[^A-Z0-9]/g, "");
  if (!letters.startsWith("RHYTHMKIT1")) return null;
  const text = "RHYTHM-KIT1-" + groups(letters.slice(10));
  return kitPattern.test(text) ? text : null;
};

// The kit's private half, checked against the household's public key; null when it isn't that kit.
async function kitKey(text: string, publicKey: PublicKey): Promise<CryptoKey | null> {
  const clean = kitText(text);
  if (!clean) return null;
  const bytes = unbase32(clean.slice(12).replace(/-/g, ""), 36);
  if (!bytes) return null;
  const expected = await fingerprint(publicKey);
  if (expected.some((b, i) => b !== bytes[32 + i])) return null;
  try {
    return await subtle().importKey(
      "jwk",
      { kty: "EC", crv: "P-256", x: publicKey.x, y: publicKey.y, d: toBase64Url(bytes.subarray(0, 32)), ext: false },
      { name: "ECDH", namedCurve: "P-256" },
      false,
      ["deriveBits"],
    );
  } catch {
    return null;
  } finally {
    wipe(bytes);
  }
}
export const kitFits = async (text: string, publicKey: PublicKey) => (await kitKey(text, publicKey)) !== null;

async function recoveryAes(secret: ArrayBuffer, e: Uint8Array, person: string, usage: KeyUsage) {
  const base = await subtle().importKey("raw", secret, "HKDF", false, ["deriveKey"]);
  return subtle().deriveKey(
    { name: "HKDF", hash: "SHA-256", salt: buf(e), info: utf8(aad.recovery(person)) },
    base,
    { name: "AES-GCM", length: 256 },
    false,
    [usage],
  );
}

// The vault key wrapped to the household's recovery key, so the kit can open it later.
export async function recoveryWrap(publicKey: PublicKey, raw: Uint8Array, person: string) {
  const recipient = await subtle().importKey("jwk", { ...publicKey, ext: true }, { name: "ECDH", namedCurve: "P-256" }, false, []);
  const ephemeral = (await subtle().generateKey({ name: "ECDH", namedCurve: "P-256" }, true, ["deriveBits"])) as CryptoKeyPair;
  const e = new Uint8Array(await subtle().exportKey("raw", ephemeral.publicKey));
  const secret = await subtle().deriveBits({ name: "ECDH", public: recipient }, ephemeral.privateKey, 256);
  return seal(await recoveryAes(secret, e, person, "encrypt"), raw, aad.recovery(person), e);
}

// The admin's side of a recovery: the kit opens the person's key, and a one-time code made here wraps it again. The
// key's raw bytes and the kit stay in this function; what leaves is the package, and the code to show once.
export async function recoveryPackage(kit: string, publicKey: PublicKey, recoveryWrapped: Uint8Array, person: string, count = iterations) {
  const key = await kitKey(kit, publicKey);
  if (!key) throw new VaultCryptoError("That isn't this household's recovery kit.");
  if (recoveryWrapped.length !== 126 || recoveryWrapped[0] !== 1) throw new VaultCryptoError("This vault's recovery copy is in a format this app doesn't know.");
  const e = recoveryWrapped.slice(1, 66);
  const ephemeral = await subtle().importKey("raw", buf(e), { name: "ECDH", namedCurve: "P-256" }, false, []);
  const secret = await subtle().deriveBits({ name: "ECDH", public: ephemeral }, key, 256);
  const raw = await open(await recoveryAes(secret, e, person, "decrypt"), recoveryWrapped, 65, aad.recovery(person));
  try {
    const code = groups(base32(random(16)));
    const salt = random(16);
    const pkg = await seal(await kek(normalCode(code), salt, count), raw, aad.code(person), salt);
    return { code, iterations: count, package: pkg };
  } finally {
    wipe(raw);
  }
}

// A one-time code as typed: case, spaces and dashes don't matter.
export const normalCode = (code: string) => code.toUpperCase().replace(/[^A-Z2-7]/g, "");

// The person's side: the code opens the package, and the key is wrapped under their new passphrase.
export async function recoverWith(code: string, count: number, pkg: Uint8Array, person: string, passphrase: string) {
  if (pkg.length !== 77) throw new VaultCryptoError("The waiting recovery is in a format this app doesn't know.");
  let raw: Uint8Array;
  try {
    raw = await open(await kek(normalCode(code), pkg.subarray(1, 17), count), pkg, 16, aad.code(person));
  } catch {
    throw new VaultCryptoError("That code didn't open it. Check it with the admin who gave it.");
  }
  try {
    return { wrapping: await wrapUnder(passphrase, raw, person), key: await keyOf(raw) };
  } finally {
    wipe(raw);
  }
}

// ---------------------------------------------------------------------------------------------------------------------
// Items.

export async function lockItem(key: CryptoKey, id: string, header: Header, body: Uint8Array) {
  const head = utf8(JSON.stringify(header));
  const length = new Uint8Array(4);
  new DataView(length.buffer).setUint32(0, head.length);
  const envelope = join(length, head, body);
  try {
    return await seal(key, envelope, aad.item(id, header.kind));
  } finally {
    wipe(envelope);
  }
}

const text = (v: unknown, max: number) => typeof v === "string" && v.length <= max;
function cleanHeader(v: unknown, kind: Kind): Header {
  const h = (v && typeof v === "object" ? v : {}) as Record<string, unknown>;
  if (h.v !== 1 || h.kind !== kind) throw new VaultCryptoError("This was made in a format this app doesn't know.");
  if (kind === "note")
    return {
      v: 1,
      kind,
      created: text(h.created, 40) ? (h.created as string) : "",
      updated: text(h.updated, 40) ? (h.updated as string) : "",
      tags: Array.isArray(h.tags) ? h.tags.filter((t): t is string => text(t, 200)).slice(0, 64) : [],
      memoryKind: text(h.memoryKind, 64) ? (h.memoryKind as string) : null,
      importance: Number.isInteger(h.importance) ? (h.importance as number) : null,
    };
  return {
    v: 1,
    kind,
    name: text(h.name, 200) && h.name ? (h.name as string) : "file",
    type: text(h.type, 120) && h.type ? (h.type as string) : "application/octet-stream",
    bytes: Number.isSafeInteger(h.bytes) ? (h.bytes as number) : 0,
  };
}

export async function openItem(key: CryptoKey, id: string, kind: Kind, sealed: Uint8Array): Promise<{ header: Header; body: Uint8Array }> {
  const plain = await open(key, sealed, 0, aad.item(id, kind));
  const length = new DataView(plain.buffer, plain.byteOffset).getUint32(0);
  if (length > plain.length - 4) throw new VaultCryptoError("This was made in a format this app doesn't know.");
  let header: unknown;
  try {
    header = JSON.parse(new TextDecoder().decode(plain.subarray(4, 4 + length)));
  } catch {
    throw new VaultCryptoError("This was made in a format this app doesn't know.");
  }
  return { header: cleanHeader(header, kind), body: plain.slice(4 + length) };
}
