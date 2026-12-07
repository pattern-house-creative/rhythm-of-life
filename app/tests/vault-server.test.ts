import { beforeEach, describe, expect, it, vi } from "vitest";
import { allAppTools, called, engineUrl, rpc, withEngine } from "./engine";

// /api/vault at the app's server (docs/security.md, Locked things; app/server/vault.ts): asked for only by a person's
// own session, every request checked against the engine's shapes before it is sent, answers passed on in the engine's
// own words, and nothing of a body or an answer in the server's log. Fictional people and values only: alex and sam,
// DEMO markers, random bytes.
vi.mock("../server/viewerGate", () => ({ viewersAccepted: true }));

let routes: (typeof import("../server/routes"))["routes"];
let bodyLimit: (typeof import("../server/routes"))["bodyLimit"];
let engine: typeof import("../server/engine");
let config: typeof import("../server/config");
let vault: typeof import("../server/vault");
beforeEach(async () => {
  vi.resetModules();
  ({ routes, bodyLimit } = await import("../server/routes"));
  engine = await import("../server/engine");
  config = await import("../server/config");
  vault = await import("../server/vault");
});

const origin = "http://rhythm.example.invalid";
const tools = [...allAppTools, "app_viewer", "app_vault"];
const start = () => {
  withEngine({ tools, extra: "app:\n  viewers: on" });
  config.resetSettings();
  engine.resetEngine(tools);
};
const post = (body: unknown, cookie?: string) =>
  routes["/api/vault"](
    new Request(`${origin}/api/vault`, {
      method: "POST",
      headers: { "Content-Type": "application/json", ...(cookie ? { Cookie: cookie } : {}) },
      body: typeof body === "string" ? body : JSON.stringify(body),
    }),
  );
const get = (cookie?: string) => routes["/api/vault"](new Request(`${origin}/api/vault`, { headers: cookie ? { Cookie: cookie } : {} }));
async function signIn(person: string) {
  vi.mocked(fetch).mockResolvedValueOnce(rpc({ person, screen: null }));
  const response = await routes["/api/viewer"](
    new Request(`${origin}/api/viewer`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ op: "enrol", code: "ABCD-EFGH-JKMN" }),
    }),
  );
  const credential = String(called(vi.mocked(fetch).mock.calls.at(-1)?.[1]).arguments.credential);
  return { cookie: (response.headers.get("set-cookie") ?? "").split(";")[0], credential };
}
const b64 = (bytes: number) => Buffer.alloc(bytes, 7).toString("base64");
const status = {
  ok: true,
  person: "alex",
  vault: null,
  recovery: null,
  mayMakeKit: true,
  mayRecover: false,
  waiting: null,
  items: 0,
};

describe("/api/vault", () => {
  it("asks nothing for the household view, a screen or anyone without a session", async () => {
    start();
    const calls = vi.mocked(fetch).mock.calls.length;
    expect(await (await get()).json()).toEqual({ available: false });
    expect(await (await post({ op: "list" })).json()).toEqual({ available: false });
    expect(await (await post({ op: "recover_start", person: "sam" })).json()).toEqual({ available: false });
    expect(vi.mocked(fetch).mock.calls.length).toBe(calls);
  });

  it("asks with the person's own session, passes refusals on in the engine's words, and reads a 403 as not available", async () => {
    start();
    const { cookie, credential } = await signIn("alex");
    vi.mocked(fetch).mockResolvedValueOnce(rpc(status));
    expect(await (await get(cookie)).json()).toEqual({ available: true, ...status });
    const last = vi.mocked(fetch).mock.calls.at(-1)!;
    expect(String(last[0]).startsWith(engineUrl)).toBe(true);
    expect((last[1]!.headers as Record<string, string>).Authorization).toBe(`Bearer ${credential}`);
    expect(called(last[1])).toEqual({ name: "app_vault", arguments: { op: "status" } });

    vi.mocked(fetch).mockResolvedValueOnce(rpc({ ok: false, code: "unknown", reason: "Nothing of yours is locked with that id." }));
    const id = "5f6d1a54-3f0e-4d43-9a3c-6c4f1b2a7e10";
    expect(await (await post({ op: "get", id }, cookie)).json()).toEqual({
      available: true,
      ok: false,
      code: "unknown",
      reason: "Nothing of yours is locked with that id.",
    });
    expect(called(vi.mocked(fetch).mock.calls.at(-1)?.[1]).arguments).toEqual({ op: "get", id });

    vi.mocked(fetch).mockResolvedValueOnce(rpc({ error: { code: "forbidden", message: "Not available to this caller." } }, true));
    expect(await (await get(cookie)).json()).toEqual({ available: false });
  });

  it("takes a 5 MiB file's ciphertext, and refuses every other shape before the engine is asked", async () => {
    start();
    const { cookie } = await signIn("sam");
    const id = "0b8e2f7a-61c4-4d2e-8f3b-1d9a5c7e3b20";
    const big = b64(5_251_072);
    expect(bodyLimit("/api/vault")).toBe(vault.maxVaultBody);
    expect(JSON.stringify({ op: "lock_file", id, ciphertext: big }).length).toBeLessThanOrEqual(vault.maxVaultBody);
    vi.mocked(fetch).mockResolvedValueOnce(
      rpc({ ok: true, item: { id, kind: "file", size: 5_251_072, created: "2026-12-01T09:00:00Z", updated: "2026-12-01T09:00:00Z", locked: "2026-12-04T09:00:00Z" }, originals: 1 }),
    );
    expect(await (await post({ op: "lock_file", id, ciphertext: big }, cookie)).json()).toMatchObject({ available: true, ok: true, originals: 1 });

    const calls = vi.mocked(fetch).mock.calls.length;
    const key = { kty: "EC", crv: "P-256", x: "A".repeat(43), y: "B".repeat(43) };
    const setup = { op: "setup", iterations: 600_000, salt: b64(16), wrapped: b64(61), check: b64(32), recoveryKey: id, recoveryWrapped: b64(126) };
    expect(vault.vaultRequest(setup)).toEqual(setup);
    expect(vault.vaultRequest({ ...setup, publicKey: key })).toEqual({ ...setup, publicKey: key });
    expect(vault.vaultRequest({ op: "lockable", ids: [id] })).toEqual({ op: "lockable", ids: [id] });
    for (const body of [
      { op: "lockable", ids: [] },
      { op: "lockable", ids: id },
      { op: "lockable", ids: [id, "not-an-id"] },
      { op: "lockable", ids: Array.from({ length: 101 }, () => id) },
      { op: "lockable", id },
      {},
      ["status"],
      { op: "open" },
      { op: "list", id },
      { op: "get" },
      { op: "get", id: "not-an-id" },
      { op: "lock_note", id, ciphertext: b64(64) },
      { op: "lock_note", id, expected: 0, ciphertext: b64(64) },
      { op: "lock_note", id, expected: 1, ciphertext: b64(147_457) },
      { op: "lock_file", id, ciphertext: b64(5_251_073) },
      { op: "lock_file", id, ciphertext: "not base64!" },
      { op: "remove", id },
      { ...setup, salt: b64(17) },
      { ...setup, wrapped: b64(60) },
      { ...setup, iterations: 599_999 },
      { ...setup, publicKey: { ...key, d: "C".repeat(43) } },
      { ...setup, publicKey: { ...key, crv: "P-384" } },
      { ...setup, passphrase: "DEMO alex example passphrase" },
      { op: "passphrase", revision: 1, iterations: 600_000, salt: b64(16), wrapped: b64(61) },
      { op: "recover_start", person: "Sam" },
      { op: "recover_issue", person: "sam", iterations: 600_000, package: b64(77), minutes: 4 },
      { op: "recover_issue", person: "sam", iterations: 600_000, package: b64(76), minutes: 60 },
      { op: "recover_issue", person: "sam", iterations: 600_000, package: b64(77), minutes: 60, kit: "RHYTHM-KIT1-AAAA" },
      { op: "recover_finish", iterations: 600_000, salt: b64(16), wrapped: b64(61), check: b64(32), code: "ABCD" },
    ]) {
      const response = await post(body, cookie);
      expect([body, response.status]).toEqual([body, 400]);
    }
    expect((await post("{", cookie)).status).toBe(400);
    expect(vi.mocked(fetch).mock.calls.length).toBe(calls);
  });

  it("logs a failed call by the tool's name alone: no ciphertext, id or wrapped key", async () => {
    start();
    const { cookie } = await signIn("alex");
    const warn = vi.spyOn(console, "warn").mockImplementation(() => {});
    const error = vi.spyOn(console, "error").mockImplementation(() => {});
    const log = vi.spyOn(console, "log").mockImplementation(() => {});
    const id = "7c1e9d2b-4a6f-4b8e-9c3d-2e5f7a1b9c40";
    const ciphertext = Buffer.from("DEMO-VAULT-MARKER ".repeat(8)).toString("base64");
    vi.mocked(fetch).mockResolvedValueOnce(new Response("upstream trouble", { status: 500 }));
    const response = await post({ op: "lock_note", id, expected: 3, ciphertext }, cookie);
    expect(response.status).toBe(502);
    const lines = [...warn.mock.calls, ...error.mock.calls, ...log.mock.calls].map((c) => c.map((v) => (typeof v === "string" ? v : JSON.stringify(v))).join(" ")).join("\n");
    expect(lines).toContain("app_vault");
    for (const secret of [ciphertext.slice(0, 40), id, "DEMO-VAULT-MARKER"]) expect(lines).not.toContain(secret);
  });
});
