// The reference board: a small store of cards per account, kept in one JSON file. It exists to exercise Rhythm's
// connector protocol (contracts/connectors/README.md) from a provider that is packaged and deployed apart from the
// engine. Every account holds its own cards, so two accounts may use the same card id. A rename is the one write; each
// request id is applied at most once, and its outcome can be read back later.
import { createHash, randomBytes, timingSafeEqual } from "node:crypto";
import { chmodSync, existsSync, mkdirSync, readFileSync, renameSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";

export const RequestId = /^[A-Za-z0-9._:-]{8,200}$/;
export const CardId = /^[a-z0-9][a-z0-9-]{0,63}$/;
export const MaxTitle = 200;

const digest = (text) => createHash("sha256").update(text, "utf8").digest();
const now = () => new Date().toISOString();

// Fictional cards for a new account. Both demo accounts start with card-1, so their ids collide on purpose.
const starter = {
  "board-alex": [
    ["card-1", "Restock the pantry", "Rice, oats and tinned tomatoes. DEMO data."],
    ["card-2", "Book the bike service", "The front brake squeaks. DEMO data."],
  ],
  "board-sam": [
    ["card-1", "Plan the garden beds", "Beans along the fence this year. DEMO data."],
    ["card-3", "Return the library books", "Due back on Saturday. DEMO data."],
  ],
};

// The accounts this board serves, each with its own key. Made on first start with two fictional accounts and random
// keys, in the provider's own data folder (mode 0600), so installing the provider needs no setup of its own.
export function loadAccounts(path) {
  if (!existsSync(path)) {
    mkdirSync(dirname(path), { recursive: true });
    const accounts = Object.keys(starter).map((id) => ({
      id,
      label: id === "board-alex" ? "Alex's board (DEMO)" : "Sam's board (DEMO)",
      key: "rb_" + randomBytes(24).toString("base64url"),
    }));
    writeFileSync(path, JSON.stringify(accounts, null, 2) + "\n", { mode: 0o600 });
    chmodSync(path, 0o600);
  }
  const accounts = JSON.parse(readFileSync(path, "utf8"));
  if (!Array.isArray(accounts) || accounts.some((a) => !a || !CardId.test(a.id ?? "") || typeof a.key !== "string" || a.key.length < 16))
    throw new Error("the accounts file lists objects with an id and a key of at least 16 characters");
  return accounts;
}

export class Board {
  constructor(file, accounts) {
    this.file = file;
    this.accounts = accounts;
    this.data = existsSync(file) ? JSON.parse(readFileSync(file, "utf8")) : { version: 1, accounts: {} };
    let changed = false;
    for (const account of accounts) {
      if (this.data.accounts[account.id]) continue;
      const cards = {};
      for (const [id, title, text] of starter[account.id] ?? [["card-1", "First card", "DEMO data."]])
        cards[id] = { title, text, revision: 1, modifiedAt: now() };
      this.data.accounts[account.id] = { cards, requests: {}, receipts: 0, changes: 0 };
      changed = true;
    }
    if (changed) this.save();
  }

  save() {
    mkdirSync(dirname(this.file), { recursive: true });
    const temporary = join(dirname(this.file), `.board-${process.pid}.tmp`);
    writeFileSync(temporary, JSON.stringify(this.data), { mode: 0o600 });
    renameSync(temporary, this.file);
  }

  // The account a credential opens, or null. Keys are compared by their digests, in constant time.
  account(credential) {
    if (typeof credential !== "string" || credential.length < 16 || credential.length > 512) return null;
    const given = digest(credential);
    const found = this.accounts.find((a) => timingSafeEqual(digest(a.key), given));
    return found ? { id: found.id, label: found.label ?? found.id } : null;
  }

  cards(account) {
    return this.data.accounts[account.id].cards;
  }

  // Changes so far: a checkpoint the host keeps and passes back, so an unchanged board answers without a listing.
  checkpoint(account) {
    return `c${this.data.accounts[account.id].changes}`;
  }

  // One page of cards in id order, after `after`.
  list(account, after, limit) {
    const ids = Object.keys(this.cards(account)).sort();
    const start = after ? ids.findIndex((id) => id > after) : 0;
    const page = start < 0 ? [] : ids.slice(start, start + limit);
    const more = start >= 0 && start + limit < ids.length;
    return {
      resources: page.map((id) => this.resource(account, id)),
      next: more ? page.at(-1) : null,
    };
  }

  resource(account, id) {
    const card = this.cards(account)[id];
    return {
      type: "card",
      externalId: id,
      title: card.title,
      revision: `r${card.revision}`,
      modifiedAt: card.modifiedAt,
      overview: card.text.slice(0, 200),
    };
  }

  read(account, id) {
    const card = this.cards(account)[id];
    if (!card) return null;
    return { ...this.resource(account, id), format: "markdown", text: `# ${card.title}\n\n${card.text}\n` };
  }

  // Applies one action once. The same request id with the same payload answers the first outcome again (replayed);
  // with another payload it is a conflict. A refused action is kept as that request's outcome too.
  invoke(account, request) {
    const store = this.data.accounts[account.id];
    const fingerprint = digest(JSON.stringify([request.action, request.target, request.input, request.expectedRevision ?? null])).toString("hex");
    const earlier = store.requests[request.requestId];
    if (earlier) {
      if (earlier.fingerprint !== fingerprint) return { conflict: true };
      return { outcome: { ...earlier.outcome, replayed: true } };
    }
    const outcome = this.apply(account, request);
    store.requests[request.requestId] = { fingerprint, outcome };
    this.save();
    return { outcome: { ...outcome, replayed: false } };
  }

  apply(account, { requestId, target, input, expectedRevision }) {
    const store = this.data.accounts[account.id];
    const card = store.cards[target.externalId];
    const refused = (code, reason) => ({ requestId, status: "rejected", code, reason, at: now() });
    if (!card) return refused("not_found", "That card is not on this board.");
    if (expectedRevision != null && expectedRevision !== `r${card.revision}`)
      return refused("revision_conflict", "The card changed since it was read.");
    const before = { title: card.title, revision: `r${card.revision}` };
    card.title = input.title;
    card.revision += 1;
    card.modifiedAt = now();
    store.changes += 1;
    store.receipts += 1;
    const after = { title: card.title, revision: `r${card.revision}` };
    return {
      requestId,
      status: "applied",
      receipt: { id: `rcpt-${store.receipts}`, at: card.modifiedAt, revision: after.revision },
      target: { type: "card", externalId: target.externalId },
      before,
      after,
    };
  }

  outcome(account, requestId) {
    return this.data.accounts[account.id].requests[requestId]?.outcome ?? null;
  }
}
