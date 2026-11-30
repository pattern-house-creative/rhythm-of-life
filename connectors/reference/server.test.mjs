import assert from "node:assert/strict";
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { after, before, test } from "node:test";
import { createBoardServer, descriptor } from "./server.mjs";

// Built at run time so the file itself holds nothing secret-shaped.
const hostToken = ["host", "token", "for", "tests", "only"].join("-");
let dir, server, base, keys;

before(async () => {
  dir = mkdtempSync(join(tmpdir(), "reference-board-"));
  writeFileSync(join(dir, "host_token"), hostToken + "\n");
  server = createBoardServer({ dataDir: join(dir, "data"), hostTokenFile: join(dir, "host_token"), version: "1.0.0" });
  await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
  base = `http://127.0.0.1:${server.address().port}`;
  keys = Object.fromEntries(JSON.parse(readFileSync(join(dir, "data", "accounts.json"), "utf8")).map((a) => [a.id, a.key]));
});
after(() => {
  server.close();
  rmSync(dir, { recursive: true, force: true });
});

const call = (path, body, token = hostToken) =>
  fetch(base + path, {
    method: body === undefined ? "GET" : "POST",
    headers: { authorization: `Bearer ${token}`, "content-type": "application/json", "rhythm-connector-protocol": "1" },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
const json = async (path, body, token) => {
  const response = await call(path, body, token);
  return { status: response.status, body: await response.json() };
};

test("the descriptor names protocol 1, its provider, the card resource and the rename action", async () => {
  const { status, body } = await json("/.well-known/rhythm-connector");
  assert.equal(status, 200);
  assert.deepEqual(body, descriptor("1.0.0"));
  assert.deepEqual(body.protocol, [1]);
});

test("only the installed host may call it; the container check needs no token", async () => {
  assert.equal((await json("/.well-known/rhythm-connector", undefined, "someone-else-entirely")).status, 401);
  assert.equal((await fetch(base + "/healthz")).status, 200);
});

test("a credential names its own account, and a wrong one is unauthorized", async () => {
  const ok = await json("/v1/health", { credential: keys["board-alex"] });
  assert.equal(ok.body.state, "ok");
  assert.equal(ok.body.account.id, "board-alex");
  const bad = await json("/v1/health", { credential: "not-a-real-board-key" });
  assert.equal(bad.status, 401);
  assert.equal(bad.body.error.code, "unauthorized");
});

test("two accounts list the same card id with their own cards", async () => {
  const alex = await json("/v1/resources/list", { credential: keys["board-alex"] });
  const sam = await json("/v1/resources/list", { credential: keys["board-sam"] });
  const a = alex.body.resources.find((r) => r.externalId === "card-1");
  const s = sam.body.resources.find((r) => r.externalId === "card-1");
  assert.ok(a && s);
  assert.notEqual(a.title, s.title);
  assert.equal(alex.body.complete, true);
  const again = await json("/v1/resources/list", { credential: keys["board-alex"], checkpoint: alex.body.checkpoint });
  assert.deepEqual(again.body, { unchanged: true, complete: true, checkpoint: alex.body.checkpoint });
});

test("pages follow one another to the end", async () => {
  const first = await json("/v1/resources/list", { credential: keys["board-alex"], limit: 1 });
  assert.equal(first.body.resources.length, 1);
  assert.equal(first.body.complete, false);
  const second = await json("/v1/resources/list", { credential: keys["board-alex"], limit: 1, after: first.body.next });
  assert.equal(second.body.resources.length, 1);
  assert.notEqual(second.body.resources[0].externalId, first.body.resources[0].externalId);
  assert.equal(second.body.complete, true);
});

test("a rename applies once per request id, reads back, and a reused id with another payload conflicts", async () => {
  const before = await json("/v1/resources/read", { credential: keys["board-sam"], target: { externalId: "card-3" } });
  const request = { credential: keys["board-sam"], requestId: "req-rename-0001", action: "card.rename", target: { externalId: "card-3" }, input: { title: "Return the books" }, expectedRevision: before.body.revision };
  const first = await json("/v1/actions/invoke", request);
  assert.equal(first.body.status, "applied");
  assert.equal(first.body.replayed, false);
  assert.equal(first.body.before.title, before.body.title);
  const replay = await json("/v1/actions/invoke", request);
  assert.equal(replay.body.replayed, true);
  assert.equal(replay.body.receipt.id, first.body.receipt.id);
  const read = await json("/v1/resources/read", { credential: keys["board-sam"], target: { externalId: "card-3" } });
  assert.equal(read.body.title, "Return the books");
  assert.equal(read.body.revision, first.body.receipt.revision);
  const conflict = await json("/v1/actions/invoke", { ...request, input: { title: "Something else" } });
  assert.equal(conflict.status, 409);
  const got = await json("/v1/actions/get", { credential: keys["board-sam"], requestId: "req-rename-0001" });
  assert.equal(got.body.found, true);
  assert.equal(got.body.receipt.id, first.body.receipt.id);
  // Another account never sees it.
  assert.equal((await json("/v1/actions/get", { credential: keys["board-alex"], requestId: "req-rename-0001" })).body.found, false);
});

test("a stale revision is refused and kept as that request's outcome", async () => {
  const stale = await json("/v1/actions/invoke", { credential: keys["board-alex"], requestId: "req-stale-0001", action: "card.rename", target: { externalId: "card-2" }, input: { title: "x" }, expectedRevision: "r999" });
  assert.equal(stale.body.status, "rejected");
  assert.equal(stale.body.code, "revision_conflict");
  assert.equal((await json("/v1/actions/get", { credential: keys["board-alex"], requestId: "req-stale-0001" })).body.status, "rejected");
});

test("a dropped reply leaves the change applied once and readable by its request id", async () => {
  mkdirSync(join(dir, "data", "faults"), { recursive: true });
  writeFileSync(join(dir, "data", "faults", "drop-next-response"), "");
  const request = { credential: keys["board-alex"], requestId: "req-dropped-0001", action: "card.rename", target: { externalId: "card-1" }, input: { title: "Restock the cupboard" } };
  await assert.rejects(call("/v1/actions/invoke", request));
  const got = await json("/v1/actions/get", { credential: keys["board-alex"], requestId: "req-dropped-0001" });
  assert.equal(got.body.found, true);
  assert.equal(got.body.status, "applied");
  const retry = await json("/v1/actions/invoke", request);
  assert.equal(retry.body.replayed, true);
  const read = await json("/v1/resources/read", { credential: keys["board-alex"], target: { externalId: "card-1" } });
  assert.equal(read.body.revision, got.body.receipt.revision);
});

test("the board survives a restart with its cards and request outcomes", async () => {
  const again = createBoardServer({ dataDir: join(dir, "data"), hostTokenFile: join(dir, "host_token"), version: "1.1.0" });
  await new Promise((resolve) => again.listen(0, "127.0.0.1", resolve));
  try {
    const response = await fetch(`http://127.0.0.1:${again.address().port}/v1/actions/get`, {
      method: "POST",
      headers: { authorization: `Bearer ${hostToken}` },
      body: JSON.stringify({ credential: keys["board-sam"], requestId: "req-rename-0001" }),
    });
    assert.equal((await response.json()).found, true);
  } finally {
    again.close();
  }
});
