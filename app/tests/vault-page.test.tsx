import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { createDecipheriv, createECDH, hkdfSync, pbkdf2Sync } from "node:crypto";
import { describe, expect, it, vi } from "vitest";
import { LockControl, LockedRow, LockNoteStep, VaultSection } from "../src/Vault";
import { readSignIn, signOut } from "../src/signInState";
import { closeVault, holdKey, vaultKey, vaultOpenFor } from "../src/vault/session";
import { keyOf, kitPattern, lockItem, newKit, newRawKey, openKey, recoveryWrap, toBase64, wrapUnder } from "../src/vault/crypto";
import type { Kit } from "../src/vault/crypto";
import type { Memory } from "../src/memories";

// Locked things in the browser (docs/security.md, Locked things): Settings > Locked things, Lock… on a note, and a locked
// row in Memories, against a stand-in for /api/vault that keeps what the engine would (only what the browser sends).
// Every request is recorded, and none may carry a passphrase, the recovery kit, a one-time code, a plain key or a word
// of what is locked. Fictional people and words only: alex (a Family admin), sam, DEMO markers.

const slow = 60_000;
const wait = { timeout: 30_000 };
const json = (value: unknown, status = 200) => new Response(JSON.stringify(value), { status, headers: { "content-type": "application/json" } });
const now = "2026-12-04T09:00:00.000Z";

interface Kept {
  iterations: number;
  salt: string;
  wrapped: string;
  check: string;
  recoveryKey: string;
  recoveryWrapped: string;
  revision: number;
}
interface Item {
  id: string;
  person: string;
  kind: "note" | "file";
  ciphertext: string;
}
// The stand-in: what the engine keeps for each person, and every request body the browser sent.
function household() {
  const state = {
    who: "alex" as "alex" | "sam" | null,
    recovery: null as null | { id: string; publicKey: Kit["publicKey"] },
    vaults: {} as Record<string, Kept>,
    items: [] as Item[],
    waiting: {} as Record<string, { iterations: number; package: string }>,
    sent: [] as string[],
    // Notes a connected source keeps in step (the engine's memory_mirrors): never lockable.
    kept: new Set<string>(),
    uploads: [] as { name: string; content: string }[],
  };
  const status = () => {
    const who = state.who!;
    const v = state.vaults[who];
    return {
      available: true,
      ok: true,
      person: who,
      vault: v ? { iterations: v.iterations, salt: v.salt, wrapped: v.wrapped, recoveryKey: v.recoveryKey, revision: v.revision, since: now, changed: now } : null,
      recovery: state.recovery ? { ...state.recovery, since: now } : null,
      mayMakeKit: who === "alex" && !state.recovery,
      mayRecover: who === "alex" && !!state.recovery,
      waiting: state.waiting[who] ? { expires: "2026-12-04T10:00:00.000Z" } : null,
      items: state.items.filter((i) => i.person === who).length,
    };
  };
  const listed = (i: Item) => ({ id: i.id, kind: i.kind, size: Buffer.from(i.ciphertext, "base64").length, created: now, updated: now, locked: now });
  const step = (b: Record<string, unknown>) => {
    const who = state.who!;
    switch (b.op) {
      case "setup":
        if (b.publicKey) state.recovery = { id: String(b.recoveryKey), publicKey: b.publicKey as Kit["publicKey"] };
        state.vaults[who] = { ...(b as unknown as Kept), revision: 1 };
        return status();
      case "list":
        return { available: true, ok: true, items: state.items.filter((i) => i.person === who).map(listed) };
      case "get": {
        const i = state.items.find((x) => x.id === b.id && x.person === who);
        return i ? { available: true, ok: true, item: { ...listed(i), ciphertext: i.ciphertext } } : { available: true, ok: false, code: "unknown", reason: "Nothing of yours is locked with that id." };
      }
      case "lockable":
        return {
          available: true,
          ok: true,
          notes: (b.ids as string[]).map((id) =>
            state.kept.has(id)
              ? { id, lockable: false, reason: "It is kept in step with a connected source, which would bring it back: lock a note of your own instead" }
              : { id, lockable: true, reason: null },
          ),
        };
      case "lock_note":
        if (state.kept.has(String(b.id)))
          return { available: true, ok: false, code: "invalid", reason: "It is kept in step with a connected source, which would bring it back: lock a note of your own instead" };
      // falls through
      case "lock_file": {
        const i: Item = { id: String(b.id), person: who, kind: b.op === "lock_note" ? "note" : "file", ciphertext: String(b.ciphertext) };
        state.items.push(i);
        return { available: true, ok: true, item: listed(i) };
      }
      case "remove":
        state.items = state.items.filter((i) => i.id !== b.id);
        return { available: true, ok: true, id: b.id, kind: "file", removed: true };
      case "recover_people":
        return { available: true, ok: true, people: Object.keys(state.vaults).map((p) => ({ person: p, since: now, waiting: null })) };
      case "recover_start": {
        const v = state.vaults[String(b.person)];
        return { available: true, ok: true, person: b.person, recoveryKey: v.recoveryKey, publicKey: state.recovery!.publicKey, wrapped: v.recoveryWrapped };
      }
      case "recover_issue":
        state.waiting[String(b.person)] = { iterations: Number(b.iterations), package: String(b.package) };
        return { available: true, ok: true, person: b.person, expires: "2026-12-04T10:00:00.000Z" };
      case "recover_take":
        return { available: true, ok: true, recovery: state.waiting[who] ? { ...state.waiting[who], expires: "2026-12-04T10:00:00.000Z" } : null };
      case "recover_finish":
      case "passphrase":
        state.vaults[who] = { ...state.vaults[who], iterations: Number(b.iterations), salt: String(b.salt), wrapped: String(b.wrapped), revision: state.vaults[who].revision + 1 };
        delete state.waiting[who];
        return status();
    }
    return { available: true, ok: false, code: "invalid", reason: "Not this stand-in's." };
  };
  vi.mocked(fetch).mockImplementation(async (url, init) => {
    if (init?.body) state.sent.push(String(init.body));
    if (url === "/api/viewer") {
      if (init?.method === "POST") state.who = null;
      const who = state.who;
      return json({ available: true, required: false, person: who ? { id: who, name: who === "alex" ? "Alex" : "Sam" } : null, screen: null, admin: who === "alex" });
    }
    if (url === "/api/vault") return json(init?.method === "POST" ? step(JSON.parse(String(init.body))) : status());
    if (url === "/api/documents") {
      const b = JSON.parse(String(init!.body));
      state.uploads.push(b);
      return json({ ok: true, document: { graphId: "documents:upload", title: b.name, status: "created", format: "text", pages: 1, characters: 4, scope: "private" } });
    }
    throw new Error(`Unexpected request ${String(url)}`);
  });
  return state;
}

async function as(state: ReturnType<typeof household>, who: "alex" | "sam" | null) {
  state.who = who;
  await act(async () => {
    await readSignIn();
  });
}

// A person's vault made as their browser would, kept by the stand-in: its raw key comes back for checks only.
async function seed(state: ReturnType<typeof household>, who: "alex" | "sam", passphrase: string, kit: Kit) {
  const raw = newRawKey();
  const w = await wrapUnder(passphrase, raw, who);
  state.recovery ??= { id: "3a7c9e1f-2b4d-4f6a-8c0e-1d3f5a7b9c20", publicKey: kit.publicKey };
  state.vaults[who] = {
    iterations: w.iterations,
    salt: toBase64(w.salt),
    wrapped: toBase64(w.wrapped),
    check: toBase64(w.check),
    recoveryKey: state.recovery.id,
    recoveryWrapped: toBase64(await recoveryWrap(kit.publicKey, raw, who)),
    revision: 1,
  };
  return raw;
}

const kitPrivate = (kit: Kit) => {
  const alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
  let bits = "";
  for (const c of kit.text.slice(12).replace(/-/g, "")) bits += alphabet.indexOf(c).toString(2).padStart(5, "0");
  return Buffer.from(bits.match(/.{8}/g)!.slice(0, 32).map((b) => parseInt(b, 2)));
};
// Every form a secret could take in a request: as typed, without its dashes, and a key's bytes in base64, base64url
// and hex.
function expectNothingCarries(sent: string[], secrets: (string | Uint8Array)[]) {
  const all = sent.join("\n");
  for (const secret of secrets) {
    const forms =
      typeof secret === "string"
        ? [secret, secret.replace(/-/g, "")]
        : [Buffer.from(secret).toString("base64"), Buffer.from(secret).toString("base64url"), Buffer.from(secret).toString("hex")];
    for (const form of forms) expect(all.includes(form), `a request carried ${typeof secret === "string" ? "a secret" : "a key"}`).toBe(false);
  }
}
const type = (label: string | RegExp, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } });

describe("locked things in the browser", () => {
  it("sets up the household's first vault: the kit shown once as text and a QR code, and no request carries it", async () => {
    const state = household();
    await as(state, null);
    await as(state, "alex");
    render(<VaultSection />);
    expect(await screen.findByText("Set up your vault")).toBeInTheDocument();
    // The vault says the owner can open any vault.
    expect(screen.getByText(/can open any vault here, yours included/)).toBeInTheDocument();
    const passphrase = "DEMO alex vault passphrase";
    type(/New vault passphrase/, passphrase);
    type("The same again", passphrase);
    fireEvent.click(screen.getByRole("button", { name: "Set up" }));
    const kitBox = await screen.findByRole("group", { name: "The household’s recovery kit" }, wait);
    const kitShown = kitBox.querySelector("code")!.textContent!;
    expect(kitShown).toMatch(kitPattern);
    expect(screen.getByRole("img", { name: "The recovery kit as a QR code" })).toBeInTheDocument();
    // Nothing is sent before the kit has been kept.
    expect(state.vaults.alex).toBeUndefined();
    fireEvent.click(screen.getByRole("button", { name: "I’ve kept it: set up my vault" }));
    expect(await screen.findByText(/Your vault is set up and open/, {}, wait)).toBeInTheDocument();
    expect(screen.queryByText(kitShown)).toBeNull();
    expect(vaultOpenFor()).toBe("alex");

    // What the NAS was given opens with the passphrase, and the kit opens its recovery copy to the same key.
    const v = state.vaults.alex;
    const kek = pbkdf2Sync(passphrase, Buffer.from(v.salt, "base64"), v.iterations, 32, "sha256");
    const wrapped = Buffer.from(v.wrapped, "base64");
    const d = createDecipheriv("aes-256-gcm", kek, wrapped.subarray(1, 13));
    d.setAAD(Buffer.from("rhythm-vault/1/key/alex"));
    d.setAuthTag(wrapped.subarray(45));
    const raw = Buffer.concat([d.update(wrapped.subarray(13, 45)), d.final()]);
    const ecdh = createECDH("prime256v1");
    ecdh.setPrivateKey(kitPrivate({ text: kitShown, publicKey: state.recovery!.publicKey }));
    const copy = Buffer.from(v.recoveryWrapped, "base64");
    const e = copy.subarray(1, 66);
    const r = createDecipheriv("aes-256-gcm", Buffer.from(hkdfSync("sha256", ecdh.computeSecret(e), e, "rhythm-vault/1/recovery/alex", 32)), copy.subarray(66, 78));
    r.setAAD(Buffer.from("rhythm-vault/1/recovery/alex"));
    r.setAuthTag(copy.subarray(110));
    expect(Buffer.concat([r.update(copy.subarray(78, 110)), r.final()])).toEqual(raw);
    expectNothingCarries(state.sent, [passphrase, kitShown, kitPrivate({ text: kitShown, publicKey: state.recovery!.publicKey }), raw]);
  }, slow);

  it("locks a note in place, opens it there with the passphrase, and unlocks a file back as a Private file", async () => {
    const state = household();
    await as(state, null);
    await as(state, "alex");
    const kit = await newKit();
    const passphrase = "DEMO alex vault passphrase";
    const raw = await seed(state, "alex", passphrase, kit);
    const marker = "DEMO-LOCKED-NOTE-7Q4 the spare key is under the blue pot";
    const memory = {
      id: "5f6d1a54-3f0e-4d43-9a3c-6c4f1b2a7e10",
      scope: "private",
      owner: "alex",
      author: "alex",
      content: marker,
      tags: ["demo"],
      kind: "semantic",
      importance: 3,
      revision: 2,
      createdAt: now,
      updatedAt: now,
    } as unknown as Memory;
    const locked = vi.fn();
    const { unmount } = render(<LockNoteStep memory={memory} onLocked={locked} onCancel={() => {}} />);
    // Closed: the passphrase is asked for in place, and a wrong one opens nothing.
    fireEvent.change(await screen.findByLabelText("Vault passphrase", {}, wait), { target: { value: "not the passphrase" } });
    fireEvent.click(screen.getByRole("button", { name: "Open the vault" }));
    expect(await screen.findByText("That passphrase didn’t open your vault.", {}, wait)).toBeInTheDocument();
    type("Vault passphrase", passphrase);
    fireEvent.click(screen.getByRole("button", { name: "Open the vault" }));
    fireEvent.click(await screen.findByRole("button", { name: "Lock it" }, wait));
    await waitFor(() => expect(locked).toHaveBeenCalled(), wait);
    unmount();
    expect(state.items.map((i) => [i.id, i.kind])).toEqual([[memory.id, "note"]]);
    expect(JSON.parse(state.sent.find((s) => s.includes("lock_note"))!)).toEqual({
      op: "lock_note",
      id: memory.id,
      expected: 2,
      ciphertext: state.items[0].ciphertext,
    });

    // In Memories it is a lock mark, its kind and dates; its words show only once the vault opens.
    closeVault();
    const item = { id: memory.id, kind: "note" as const, size: 100, created: now, updated: now, locked: now };
    const noteRow = render(
      <ul className="memory-list">
        <LockedRow item={item} />
      </ul>,
    );
    expect(screen.getByRole("button", { name: /Locked note/ })).toBeInTheDocument();
    expect(screen.queryByText(/DEMO-LOCKED-NOTE/)).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: /Locked note/ }));
    type("Vault passphrase", passphrase);
    fireEvent.click(screen.getByRole("button", { name: "Open" }));
    expect(await screen.findByText(/DEMO-LOCKED-NOTE-7Q4/, {}, wait)).toBeInTheDocument();
    closeVault();
    await waitFor(() => expect(screen.queryByText(/DEMO-LOCKED-NOTE/)).toBeNull());
    noteRow.unmount();

    // A locked file opens in place and Unlock saves it back as a new Private file, then the locked copy goes.
    const key = await keyOf(raw);
    const fileId = "0b8e2f7a-61c4-4d2e-8f3b-1d9a5c7e3b20";
    const fileWords = "DEMO-LOCKED-FILE-2K9 boiler code 4471";
    state.items.push({
      id: fileId,
      person: "alex",
      kind: "file",
      ciphertext: toBase64(await lockItem(key, fileId, { v: 1, kind: "file", name: "DEMO boiler.txt", type: "text/plain; charset=utf-8", bytes: fileWords.length }, new TextEncoder().encode(fileWords))),
    });
    holdKey("alex", await openKey(passphrase, Buffer.from(state.vaults.alex.salt, "base64"), state.vaults.alex.iterations, Buffer.from(state.vaults.alex.wrapped, "base64"), "alex"));
    render(
      <ul className="memory-list">
        <LockedRow item={{ ...item, id: fileId, kind: "file" }} />
      </ul>,
    );
    fireEvent.click(screen.getByRole("button", { name: /Locked file/ }));
    expect(await screen.findByText(/DEMO-LOCKED-FILE-2K9/, {}, wait)).toBeInTheDocument();
    expect(screen.getByText("DEMO boiler.txt")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Unlock…" }));
    fireEvent.click(screen.getByRole("button", { name: "Unlock" }));
    await waitFor(() => expect(state.items.find((i) => i.id === fileId)).toBeUndefined(), wait);
    expect(state.uploads).toEqual([{ name: "DEMO boiler.txt", content: Buffer.from(fileWords).toString("base64"), family: false }]);
    // Only the lock and the unlock's own save-back ever carried words; the lock carried none.
    expectNothingCarries(
      state.sent.filter((s) => !s.includes("DEMO boiler.txt")),
      [passphrase, marker, "DEMO-LOCKED-NOTE", "DEMO-LOCKED-FILE", kit.text, raw],
    );
  }, slow);

  it("draws Lock only where the engine would lock, and says why a note a source keeps in step can't be", async () => {
    const state = household();
    await as(state, null);
    await as(state, "alex");
    const note = (id: string, revision: number) =>
      ({ id, scope: "private", owner: "alex", author: "alex", content: "DEMO-KEPT-NOTE a page a notes app keeps in step", tags: [], revision, createdAt: now, updatedAt: now }) as unknown as Memory;
    const kept = "6a2c4e1f-8b3d-4f5a-9c7e-1d3b5f7a9c21";
    const plain = "6a2c4e1f-8b3d-4f5a-9c7e-1d3b5f7a9c22";
    state.kept.add(kept);
    const onLock = vi.fn();
    const { unmount } = render(<LockControl memory={note(kept, 1)} onLock={onLock} />);
    expect(
      await screen.findByText(/Can’t be locked: It is kept in step with a connected source, which would bring it back/, {}, wait),
    ).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /Lock/ })).toBeNull();
    unmount();
    render(<LockControl memory={note(plain, 3)} onLock={onLock} />);
    fireEvent.click(await screen.findByRole("button", { name: "Lock…" }, wait));
    expect(onLock).toHaveBeenCalledTimes(1);
    // Asking sends only the note's id: no word of it.
    const asked = state.sent.map((b) => JSON.parse(b)).filter((b) => b.op === "lockable");
    expect(asked).toEqual([{ op: "lockable", ids: [kept] }, { op: "lockable", ids: [plain] }]);
    expect(state.sent.join(" ")).not.toContain("DEMO-KEPT-NOTE");
    expect(state.items).toEqual([]);
  });

  it("closes an open vault after five idle minutes and at sign-out, and holds no key for anyone else", async () => {
    const state = household();
    await as(state, null);
    await as(state, "alex");
    const key = await keyOf(newRawKey());
    expect(holdKey("sam", key)).toBe(false);
    vi.useFakeTimers();
    try {
      expect(holdKey("alex", key)).toBe(true);
      vi.advanceTimersByTime(4 * 60_000);
      // A step starts the idle clock again.
      expect(vaultKey("alex")).toBe(key);
      vi.advanceTimersByTime(4 * 60_000);
      expect(vaultKey("alex")).toBe(key);
      vi.advanceTimersByTime(5 * 60_000);
      expect(vaultKey("alex")).toBeNull();
      expect(holdKey("alex", key)).toBe(true);
    } finally {
      vi.useRealTimers();
    }
    await act(async () => {
      await signOut();
    });
    expect(vaultOpenFor()).toBeNull();
    expect(vaultKey("alex")).toBeNull();
    // And when someone else signs in on this browser.
    await as(state, "alex");
    holdKey("alex", key);
    await as(state, "sam");
    expect(vaultOpenFor()).toBeNull();
  });

  it("recovers sam's vault with the kit: no request carries the kit, the code, a passphrase or a plain key", async () => {
    const state = household();
    await as(state, null);
    await as(state, "sam");
    const kit = await newKit();
    const raw = await seed(state, "sam", "DEMO sam forgotten passphrase", kit);

    await as(state, "alex");
    const { unmount } = render(<VaultSection />);
    fireEvent.click(await screen.findByRole("button", { name: "Recover vault…" }));
    fireEvent.change(await screen.findByLabelText("Whose vault"), { target: { value: "sam" } });
    type(/recovery kit/, `${kit.text.toLowerCase()}\n`);
    fireEvent.click(screen.getByRole("button", { name: "Make a one-time code" }));
    const code = (await screen.findByText(/^([A-Z2-7]{4}-){6}[A-Z2-7]{2}$/, {}, wait)).textContent!;
    expect(screen.getByText(/One-time recovery code for sam/)).toBeInTheDocument();
    expect(state.waiting.sam).toBeDefined();
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    expect(screen.queryByText(code)).toBeNull();
    unmount();

    await as(state, "sam");
    render(<VaultSection />);
    fireEvent.click(await screen.findByRole("button", { name: "I have a recovery code…" }, wait));
    const fresh = "DEMO sam new passphrase";
    type("The one-time code", code.toLowerCase());
    type(/New vault passphrase/, fresh);
    type("The same again", fresh);
    fireEvent.click(screen.getByRole("button", { name: "Set my new passphrase" }));
    expect(await screen.findByText(/Your vault is open again/, {}, wait)).toBeInTheDocument();
    expect(vaultOpenFor()).toBe("sam");
    expect(state.waiting.sam).toBeUndefined();
    // The new wrapping holds sam's same key.
    const v = state.vaults.sam;
    const opened = await openKey(fresh, Buffer.from(v.salt, "base64"), v.iterations, Buffer.from(v.wrapped, "base64"), "sam");
    expect(opened.extractable).toBe(false);
    const kek = pbkdf2Sync(fresh, Buffer.from(v.salt, "base64"), v.iterations, 32, "sha256");
    const w = Buffer.from(v.wrapped, "base64");
    const d = createDecipheriv("aes-256-gcm", kek, w.subarray(1, 13));
    d.setAAD(Buffer.from("rhythm-vault/1/key/sam"));
    d.setAuthTag(w.subarray(45));
    expect(Buffer.concat([d.update(w.subarray(13, 45)), d.final()])).toEqual(Buffer.from(raw));
    expectNothingCarries(state.sent, [kit.text, kitPrivate(kit), code, code.replace(/-/g, ""), fresh, "DEMO sam forgotten passphrase", raw]);
  }, slow);
});
