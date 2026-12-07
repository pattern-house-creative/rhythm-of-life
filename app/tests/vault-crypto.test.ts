import { createCipheriv, createDecipheriv, createECDH, createHash, hkdfSync, pbkdf2Sync, randomBytes } from "node:crypto";
import { describe, expect, it } from "vitest";
import {
  base32,
  check,
  fileCipherMax,
  fileMax,
  fromBase64,
  keyOf,
  kitFits,
  kitPattern,
  kitText,
  lockItem,
  newKit,
  newRawKey,
  normalCode,
  openItem,
  openKey,
  rawKey,
  recoverWith,
  recoveryPackage,
  recoveryWrap,
  toBase64,
  wrapUnder,
} from "../src/vault/crypto";
import type { FileHeader, NoteHeader } from "../src/vault/crypto";

// Locked things, format 1 (docs/security.md, Locked things; migration 139), as the app's vault code makes it, checked
// against a second implementation written here with Node's own primitives (createCipheriv, pbkdf2Sync, createECDH,
// hkdfSync): what one makes, the other opens, both ways. The engine's tests play a browser with a third
// (engine/tests/Knowledge.Tests/VaultCrypto.cs). A low iteration count keeps most of these quick; one wrapping runs at
// the 600,000 the app uses. Fictional people only: alex and sam.

const few = 1000;
const nodeSeal = (key: Buffer, plain: Uint8Array, aad: string, prefix: Uint8Array = new Uint8Array(0)) => {
  const iv = randomBytes(12);
  const c = createCipheriv("aes-256-gcm", key, iv);
  c.setAAD(Buffer.from(aad));
  const body = Buffer.concat([c.update(plain), c.final()]);
  return Buffer.concat([Buffer.from([1]), prefix, iv, body, c.getAuthTag()]);
};
const nodeOpen = (key: Buffer, sealed: Uint8Array, skip: number, aad: string) => {
  const s = Buffer.from(sealed);
  expect(s[0]).toBe(1);
  const d = createDecipheriv("aes-256-gcm", key, s.subarray(1 + skip, 13 + skip));
  d.setAAD(Buffer.from(aad));
  d.setAuthTag(s.subarray(s.length - 16));
  return Buffer.concat([d.update(s.subarray(13 + skip, s.length - 16)), d.final()]);
};
const nodeKek = (secret: string, salt: Uint8Array, count: number) => pbkdf2Sync(Buffer.from(secret.normalize("NFC")), salt, count, 32, "sha256");
const nodeCheck = (raw: Uint8Array) => createHash("sha256").update("rhythm-vault/1/check").update(raw).digest();
const unbase32 = (text: string) => {
  const alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
  let bits = "";
  for (const c of text) bits += alphabet.indexOf(c).toString(2).padStart(5, "0");
  return Buffer.from(bits.match(/.{8}/g)!.map((b) => parseInt(b, 2)));
};
const fromUrl = (s: string) => Buffer.from(s, "base64url");

describe("locked things, format 1", () => {
  it("wraps a vault key under a passphrase as Node opens it, and opens Node's wrapping", async () => {
    const raw = newRawKey();
    // NFC: the same passphrase typed composed or decomposed is the same passphrase.
    const w = await wrapUnder("Café alex 2026 example", raw, "alex", few);
    expect([w.salt.length, w.wrapped.length, w.check.length]).toEqual([16, 61, 32]);
    expect(nodeOpen(nodeKek("Café alex 2026 example", w.salt, few), w.wrapped, 0, "rhythm-vault/1/key/alex")).toEqual(Buffer.from(raw));
    expect(Buffer.from(w.check)).toEqual(nodeCheck(raw));
    // The base64 forms the engine's contract takes (contracts/mcp/app_vault.output.schema.json).
    expect(toBase64(w.salt)).toMatch(/^[A-Za-z0-9+/]{22}==$/);
    expect(toBase64(w.wrapped)).toMatch(/^[A-Za-z0-9+/]{82}==$/);

    const salt = randomBytes(16);
    const other = randomBytes(32);
    const wrapped = nodeSeal(nodeKek("sam's example passphrase", salt, few), other, "rhythm-vault/1/key/sam");
    expect(Buffer.from(await rawKey("sam's example passphrase", salt, few, wrapped, "sam"))).toEqual(other);
    // A key opened from Node's wrapping locks an item Node opens with the raw key.
    const key = await openKey("sam's example passphrase", salt, few, wrapped, "sam");
    const header: NoteHeader = { v: 1, kind: "note", created: "2026-12-01T09:00:00Z", updated: "2026-12-01T09:00:00Z", tags: ["demo"], memoryKind: "semantic", importance: 3 };
    const id = "5f6d1a54-3f0e-4d43-9a3c-6c4f1b2a7e10";
    const sealed = await lockItem(key, id, header, new TextEncoder().encode("DEMO a locked note for sam."));
    const plain = nodeOpen(other, sealed, 0, `rhythm-vault/1/item/${id}/note`);
    const length = plain.readUInt32BE(0);
    expect(JSON.parse(plain.subarray(4, 4 + length).toString())).toEqual(header);
    expect(plain.subarray(4 + length).toString()).toBe("DEMO a locked note for sam.");
  });

  it("refuses a wrong passphrase, another person's wrapping, another item's id or kind, and a changed byte", async () => {
    const raw = newRawKey();
    const w = await wrapUnder("alex example passphrase", raw, "alex", few);
    await expect(rawKey("not the passphrase", w.salt, few, w.wrapped, "alex")).rejects.toThrow("It didn't open.");
    await expect(rawKey("alex example passphrase", w.salt, few, w.wrapped, "sam")).rejects.toThrow("It didn't open.");
    const key = await keyOf(raw);
    const id = "0b8e2f7a-61c4-4d2e-8f3b-1d9a5c7e3b20";
    const header: FileHeader = { v: 1, kind: "file", name: "DEMO plan.txt", type: "text/plain; charset=utf-8", bytes: 4 };
    const sealed = await lockItem(key, id, header, new TextEncoder().encode("DEMO"));
    expect((await openItem(key, id, "file", sealed)).header).toEqual(header);
    await expect(openItem(key, "0b8e2f7a-61c4-4d2e-8f3b-1d9a5c7e3b21", "file", sealed)).rejects.toThrow("It didn't open.");
    await expect(openItem(key, id, "note", sealed)).rejects.toThrow("It didn't open.");
    const changed = sealed.slice();
    changed[20] ^= 1;
    await expect(openItem(key, id, "file", changed)).rejects.toThrow("It didn't open.");
    const later = sealed.slice();
    later[0] = 2;
    await expect(openItem(key, id, "file", later)).rejects.toThrow("format this app doesn't know");
  });

  it("makes a kit whose private half Node reads, and recovers a key through it with a one-time code", async () => {
    const kit = await newKit();
    expect(kit.text).toMatch(kitPattern);
    const bytes = unbase32(kit.text.slice(12).replace(/-/g, "")).subarray(0, 36);
    const ecdh = createECDH("prime256v1");
    ecdh.setPrivateKey(bytes.subarray(0, 32));
    const point = Buffer.concat([Buffer.from([4]), fromUrl(kit.publicKey.x), fromUrl(kit.publicKey.y)]);
    expect(ecdh.getPublicKey()).toEqual(point);
    expect(bytes.subarray(32)).toEqual(createHash("sha256").update(point).digest().subarray(0, 4));
    // Typed with spaces, line breaks and lower case, it is the same kit; another household's isn't.
    expect(kitText(` ${kit.text.toLowerCase().replace(/-/g, " ")}\n`)).toBe(kit.text);
    expect(await kitFits(kit.text, kit.publicKey)).toBe(true);
    expect(await kitFits(kit.text, (await newKit()).publicKey)).toBe(false);
    expect(kitText("RHYTHM-KIT1-ABCD")).toBeNull();

    // The browser's recovery copy opens with the kit in Node: ECDH, then HKDF salted with the ephemeral point.
    const raw = newRawKey();
    const wrapped = await recoveryWrap(kit.publicKey, raw, "sam");
    expect(wrapped.length).toBe(126);
    expect(toBase64(wrapped)).toMatch(/^[A-Za-z0-9+/]{168}$/);
    const e = Buffer.from(wrapped.subarray(1, 66));
    const aes = Buffer.from(hkdfSync("sha256", ecdh.computeSecret(e), e, "rhythm-vault/1/recovery/sam", 32));
    expect(nodeOpen(aes, wrapped, 65, "rhythm-vault/1/recovery/sam")).toEqual(Buffer.from(raw));

    // Node's recovery copy, as the engine's tests make one, opens in the admin's browser with the kit, and the key
    // leaves it only wrapped to a fresh one-time code: Node opens that package with the code, and the person's browser
    // sets a new passphrase with it.
    const other = randomBytes(32);
    const ephemeral = createECDH("prime256v1");
    ephemeral.generateKeys();
    const ep = ephemeral.getPublicKey();
    const secret = ephemeral.computeSecret(point);
    const copy = nodeSeal(Buffer.from(hkdfSync("sha256", secret, ep, "rhythm-vault/1/recovery/alex", 32)), other, "rhythm-vault/1/recovery/alex", ep);
    const made = await recoveryPackage(kit.text, kit.publicKey, copy, "alex", few);
    expect(made.code).toMatch(/^([A-Z2-7]{4}-){6}[A-Z2-7]{2}$/);
    expect(made.package.length).toBe(77);
    expect(toBase64(made.package)).toMatch(/^[A-Za-z0-9+/]{103}=$/);
    const pkg = Buffer.from(made.package);
    expect(nodeOpen(nodeKek(normalCode(made.code), pkg.subarray(1, 17), few), pkg, 16, "rhythm-vault/1/code/alex")).toEqual(other);
    const recovered = await recoverWith(made.code.toLowerCase().replace(/-/g, " "), few, made.package, "alex", "alex new example passphrase");
    expect(Buffer.from(recovered.wrapping.check)).toEqual(nodeCheck(other));
    expect(nodeOpen(nodeKek("alex new example passphrase", recovered.wrapping.salt, recovered.wrapping.iterations), recovered.wrapping.wrapped, 0, "rhythm-vault/1/key/alex")).toEqual(other);
    await expect(recoverWith("AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AA", few, made.package, "alex", "x".repeat(12))).rejects.toThrow("That code didn't open it.");
    await expect(recoveryPackage(kit.text, (await newKit()).publicKey, copy, "alex", few)).rejects.toThrow("That isn't this household's recovery kit.");
  });

  // Two real PBKDF2 runs at 600,000 iterations (the app's under jsdom and Node's to check it) and a 5 MiB lock take
  // about 10 seconds on a busy host, past the local 10-second default. This one test gets 60 seconds
  // of its own, under either runner; the iteration count it checks stays the engine's.
  it("wraps at the 600,000 iterations the engine requires, and a 5 MiB file fits the engine's ciphertext limit", { timeout: 60_000 }, async () => {
    const raw = newRawKey();
    const w = await wrapUnder("alex example passphrase", raw, "alex");
    expect(w.iterations).toBe(600_000);
    expect(nodeOpen(nodeKek("alex example passphrase", w.salt, 600_000), w.wrapped, 0, "rhythm-vault/1/key/alex")).toEqual(Buffer.from(raw));
    expect(Buffer.from(await check(raw))).toEqual(nodeCheck(raw));
    const key = await keyOf(raw);
    const header: FileHeader = { v: 1, kind: "file", name: `${"DEMO ".repeat(39)}scan.pdf`, type: "application/pdf", bytes: fileMax };
    const sealed = await lockItem(key, "7c1e9d2b-4a6f-4b8e-9c3d-2e5f7a1b9c40", header, new Uint8Array(fileMax));
    expect(sealed.length).toBeLessThanOrEqual(fileCipherMax);
    expect(fromBase64(toBase64(sealed))).toEqual(sealed);
    expect(base32(Uint8Array.of(0xff, 0x00))).toBe("74AA");
  });
});
