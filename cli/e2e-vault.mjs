// cli/e2e-vault.mjs: cli/e2e.sh's locked-things step. Alex's browser, played with the app's own vault code
// (app/src/vault/crypto.ts, on Node's WebCrypto) against the app server's /api/vault, and the scan that looks for what
// a lock must leave nowhere (docs/security.md, Locked things). Fictional data only. It prints counts and the engine's
// own refusals, never a passphrase, a key, the kit or the sign-in code.
//
//   setup <app> <folder>     signs in with the one-time code in <folder>/code, sets up Alex's vault with a new recovery
//                            kit (she is Family's admin) and adds her Private file through /api/documents
//   lock <app> <folder> <note id> <revision> <file id>
//                            opens her vault with the passphrase, locks the note and the file (the file's bytes read
//                            through /api/document-file, as the reader does) and opens each back
//   scan <folder> <before|after> <where> [note] [file] < what was found there
//                            counts each marker and each form of key material in its input. Before the lock each
//                            marker named must be there: the positive control, so a scan that cannot see one fails.
//                            After it no marker may be. Key material never may.
//   end <app> <folder> <seconds>
//                            signs out and prints the step's one line of counts
//
// <folder> is the run's own, which cli/e2e.sh removes: the session's cookie, the passphrase, the kit and a copy of the
// vault key the scan looks for. Nothing else keeps them.
import { appendFileSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { randomBytes, randomUUID } from "node:crypto";
import * as vault from "../app/src/vault/crypto.ts";

const [command, ...args] = process.argv.slice(2);
const person = "alex";
const fail = (why) => {
  console.error(`cli/e2e-vault.mjs: ${why}`);
  process.exit(1);
};
const at = (folder, name) => join(folder, name);
const keep = (folder, name, value) => writeFileSync(at(folder, name), value, { mode: 0o600 });
const read = (folder, name) => readFileSync(at(folder, name), "utf8").trim();

async function request(app, path, body, cookie) {
  const headers = { Accept: "application/json" };
  if (body !== undefined) headers["Content-Type"] = "application/json";
  if (cookie) headers.Cookie = cookie;
  return fetch(app + path, { method: body === undefined ? "GET" : "POST", headers, body: body === undefined ? undefined : JSON.stringify(body) });
}

// One vault step through /api/vault, as src/vault/api.ts sends it; a refusal stops the run in the engine's words.
async function step(app, cookie, body) {
  const response = await request(app, "/api/vault", body, cookie);
  const answer = await response.json().catch(() => null);
  if (!response.ok || !answer || answer.available !== true || answer.ok !== true)
    fail(`${body?.op ?? "status"} was not done: ${response.status} ${answer?.code ?? ""} ${answer?.reason ?? answer?.error ?? ""}`.trim());
  return answer;
}

// Base32 (RFC 4648), as the kit's text holds its private half.
function unbase32(text) {
  const alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
  let bits = 0, value = 0;
  const out = [];
  for (const c of text) {
    value = (value << 5) | alphabet.indexOf(c);
    bits += 5;
    if (bits >= 8) {
      out.push((value >>> (bits - 8)) & 255);
      bits -= 8;
    }
  }
  return Uint8Array.from(out);
}

async function setup(app, folder) {
  // Signing in as the sign-in page does: the operator's one-time code for this browser's session cookie.
  const enrol = await request(app, "/api/viewer", { op: "enrol", code: read(folder, "code") });
  const cookie = enrol.headers.getSetCookie().map((c) => c.split(";")[0]).find((c) => /=./.test(c));
  if (!enrol.ok || !cookie) fail(`Alex could not sign in: ${enrol.status}`);
  keep(folder, "cookie", cookie);
  const status = await step(app, cookie);
  if (status.person !== person || status.vault !== null || status.recovery !== null || status.mayMakeKit !== true)
    fail("Alex's vault status is not a new vault she may make the household's kit for");

  // Settings > Locked things: a new key, wrapped under her passphrase and to a new kit's public half.
  const passphrase = `DEMO vault passphrase ${randomBytes(12).toString("hex")}`;
  const kit = await vault.newKit();
  const raw = vault.newRawKey();
  const wrapping = await vault.wrapUnder(passphrase, raw, person);
  const recoveryWrapped = await vault.recoveryWrap(kit.publicKey, raw, person);
  const made = await step(app, cookie, {
    op: "setup",
    iterations: wrapping.iterations,
    salt: vault.toBase64(wrapping.salt),
    wrapped: vault.toBase64(wrapping.wrapped),
    check: vault.toBase64(wrapping.check),
    recoveryKey: randomUUID(),
    recoveryWrapped: vault.toBase64(recoveryWrapped),
    publicKey: kit.publicKey,
  });
  if (!made.vault || made.vault.iterations !== vault.iterations) fail("the vault set up is not the one asked for");

  // What the scan looks for: the two markers, and every form of the key material.
  const marker = (what) => `vault${what}${randomBytes(8).toString("hex")}`;
  const note = marker("note"), file = marker("file");
  const d = unbase32(kit.text.slice(12).replace(/-/g, "")).subarray(0, 32);
  keep(folder, "needles.json", JSON.stringify({ note, file, passphrase, kit: kit.text, key: vault.toBase64(raw), d: vault.toBase64(d) }));
  vault.wipe(raw);
  keep(folder, "note.txt", `DEMO: the Medlar Lane shed key is under the blue pot, ${note}.`);
  keep(folder, "note-marker", `${note}\n`);
  keep(folder, "file-marker", `${file}\n`);

  // Her Private file, added in the app as Add a document does.
  const text = `DEMO boiler service notes. The engineer comes on Friday, ${file}.\n`;
  const added = await request(app, "/api/documents", { name: "DEMO vault boiler.txt", content: Buffer.from(text).toString("base64"), family: false }, cookie);
  const answer = await added.json().catch(() => null);
  if (!added.ok || answer?.ok !== true || answer.document?.scope !== "private") fail(`Alex's Private file was not added: ${added.status} ${answer?.reason ?? ""}`);
}

async function lock(app, folder, noteId, revision, fileId) {
  const cookie = read(folder, "cookie");
  const needles = JSON.parse(read(folder, "needles.json"));
  const status = await step(app, cookie);
  const s = status.vault;
  const key = await vault.openKey(needles.passphrase, vault.fromBase64(s.salt), s.iterations, vault.fromBase64(s.wrapped), person);

  // Lock… on the note's page: its words and details sealed here, only ciphertext sent.
  const now = new Date().toISOString();
  const words = new TextEncoder().encode(read(folder, "note.txt"));
  const header = { v: 1, kind: "note", created: now, updated: now, tags: [], memoryKind: null, importance: null };
  const note = await step(app, cookie, { op: "lock_note", id: noteId, expected: Number(revision), ciphertext: vault.toBase64(await vault.lockItem(key, noteId, header, words)) });
  vault.wipe(words);

  // Lock… in the reader: the original file's bytes, read as the reader reads them.
  const original = await request(app, `/api/document-file?id=${fileId}`, undefined, cookie);
  if (!original.ok) fail(`the reader could not read Alex's file: ${original.status}`);
  const bytes = new Uint8Array(await original.arrayBuffer());
  if (!Buffer.from(bytes).includes(needles.file)) fail("the file the reader read is not the one added");
  const fileHeader = { v: 1, kind: "file", name: "DEMO vault boiler.txt", type: "text/plain; charset=utf-8", bytes: bytes.length };
  const file = await step(app, cookie, { op: "lock_file", id: fileId, ciphertext: vault.toBase64(await vault.lockItem(key, fileId, fileHeader, bytes)) });
  if (note.item?.kind !== "note" || file.item?.kind !== "file") fail("a lock answered no locked item");

  // Both are listed locked and open back with her key, whole.
  const listed = await step(app, cookie, { op: "list" });
  if (listed.items?.length !== 2) fail(`Alex's vault lists ${listed.items?.length} locked things, not 2`);
  for (const [id, kind, marker] of [[noteId, "note", needles.note], [fileId, "file", needles.file]]) {
    const got = await step(app, cookie, { op: "get", id });
    const opened = await vault.openItem(key, id, kind, vault.fromBase64(got.item.ciphertext));
    if (!Buffer.from(opened.body).includes(marker)) fail(`the locked ${kind} does not open back to its words`);
  }
  // The note's page now has no Lock: the engine knows no plain note by that id.
  const asked = await step(app, cookie, { op: "lockable", ids: [noteId] });
  if (asked.notes?.[0]?.lockable !== false) fail("the locked note is still offered to lock");
}

async function scan(folder, phase, where, wanted) {
  const needles = JSON.parse(read(folder, "needles.json"));
  const chunks = [];
  for await (const chunk of process.stdin) chunks.push(chunk);
  const data = Buffer.concat(chunks);
  const lower = Buffer.from(data);
  for (let i = 0; i < lower.length; i++) if (lower[i] >= 65 && lower[i] <= 90) lower[i] += 32;
  const count = (haystack, needle) => {
    let n = 0;
    for (let i = haystack.indexOf(needle); i !== -1; i = haystack.indexOf(needle, i + needle.length)) n++;
    return n;
  };
  const text = (value) => count(lower, Buffer.from(value.toLowerCase()));
  // A key's raw bytes, and each way a file or a log could spell them.
  const bytes = (b64) => {
    const raw = Buffer.from(b64, "base64");
    const plain = b64.replace(/=+$/, ""), url = raw.toString("base64url");
    return count(data, raw) + text(raw.toString("hex")) + count(data, Buffer.from(plain)) + (url === plain ? 0 : count(data, Buffer.from(url)));
  };
  const found = {
    note: text(needles.note),
    file: text(needles.file),
    keys: text(needles.passphrase) + text(needles.kit) + text(needles.kit.replace(/-/g, "")) + bytes(needles.key) + bytes(needles.d),
  };
  appendFileSync(at(folder, "counts"), `${phase} ${where} ${data.length} ${found.note} ${found.file} ${found.keys}\n`);
  if (data.length === 0) fail(`nothing came from ${where} to scan`);
  if (found.keys > 0) fail(`${where} holds the vault's key material (${found.keys} times) ${phase} the lock`);
  for (const marker of ["note", "file"]) {
    if (phase === "before" && wanted.includes(marker) && found[marker] === 0)
      fail(`the positive control: the scan of ${where} does not find the ${marker}'s marker before the lock`);
    if (phase === "after" && found[marker] > 0) fail(`${where} still holds the locked ${marker}'s words (${found[marker]} times)`);
  }
}

async function end(app, folder, seconds) {
  const response = await request(app, "/api/viewer", { op: "end" }, read(folder, "cookie"));
  const answer = await response.json().catch(() => null);
  if (!response.ok || answer?.ended !== true) fail(`Alex's session did not end: ${response.status}`);
  const rows = readFileSync(at(folder, "counts"), "utf8").trim().split("\n").map((line) => line.split(" "));
  const size = (n) => (Number(n) >= 1048576 ? `${(Number(n) / 1048576).toFixed(1)} MB` : `${Math.ceil(Number(n) / 1024)} KB`);
  const before = rows.filter((r) => r[0] === "before").map((r) => `${r[1]} ${r[3]}+${r[4]}`).join(", ");
  const after = rows.filter((r) => r[0] === "after").map((r) => `${r[1]} ${Number(r[3]) + Number(r[4])} in ${size(r[2])}`).join(", ");
  const keys = rows.reduce((n, r) => n + Number(r[5]), 0);
  console.log(`Locked a note and a file in ${seconds} s. Markers (note+file) before the lock: ${before}. After it: ${after}. ` +
    `Key material: ${keys} in ${rows.length} scans.`);
}

try {
  if (command === "setup" && args.length === 2) await setup(...args);
  else if (command === "lock" && args.length === 5) await lock(...args);
  else if (command === "scan" && args.length >= 3) await scan(args[0], args[1], args[2], args.slice(3));
  else if (command === "end" && args.length === 3) await end(...args);
  else fail("usage: setup <app> <folder> | lock <app> <folder> <note> <revision> <file> | scan <folder> <before|after> <where> [note] [file] | end <app> <folder> <seconds>");
} catch (error) {
  fail(error instanceof Error ? error.message : String(error));
}
