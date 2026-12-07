// Locked things for the emulator fixture only (fixture-server.mjs; VaultFixtureTest.kt). Two made-up people, alex and
// sam, each with a vault made here by the launcher's own copy of the vault code (assets/vault/crypto.js), a locked
// note, alex a locked file too, and one Private note in plain form to lock from the launcher. The person is the
// fixture's cookie, rhythm-fixture-vault=alex or sam: without it /api/vault says it isn't available, as the household
// view hears. Nothing here is a real person's, and nothing is kept beyond the server's run.
import { keyOf, lockItem, newKit, newRawKey, recoveryWrap, toBase64, wrapUnder } from '../launcher/src/main/assets/vault/crypto.js';

export const passphrases = { alex: 'DEMO alex launcher passphrase', sam: 'DEMO sam launcher passphrase' };
const words = {
  alexNote: 'DEMO-LAUNCHER-NOTE-alex the gate code is 2468',
  alexFile: 'DEMO-LAUNCHER-FILE-alex boiler service on Friday',
  samNote: 'DEMO-LAUNCHER-NOTE-sam the bike lock is 1357',
  alexPlain: 'DEMO-LAUNCHER-PLAIN-alex the spare key is under the blue pot',
  alexKept: 'DEMO-LAUNCHER-KEPT-alex a page a notes app keeps in step',
};
const ids = {
  alexNote: '6b1f0c3e-2a4d-4e8f-9a1b-3c5d7e9f1a20',
  alexFile: '6b1f0c3e-2a4d-4e8f-9a1b-3c5d7e9f1a21',
  samNote: '6b1f0c3e-2a4d-4e8f-9a1b-3c5d7e9f1a22',
  alexPlain: '6b1f0c3e-2a4d-4e8f-9a1b-3c5d7e9f1a23',
  alexKept: '6b1f0c3e-2a4d-4e8f-9a1b-3c5d7e9f1a24',
};
// The engine's words for a note a connected source keeps in step (139's vault_lock_refusal).
const keptReason = 'It is kept in step with a connected source, which would bring it back: lock a note of your own instead';
const day = '2026-12-01T09:00:00.000Z';
const note = { v: 1, kind: 'note', created: day, updated: day, tags: ['demo'], memoryKind: 'semantic', importance: 3 };
const text = (s) => new TextEncoder().encode(s);

export async function vaultFixture() {
  const kit = await newKit();
  const people = {};
  for (const person of ['alex', 'sam']) {
    const raw = newRawKey();
    const w = await wrapUnder(passphrases[person], raw, person);
    people[person] = {
      vault: { iterations: w.iterations, salt: toBase64(w.salt), wrapped: toBase64(w.wrapped), recoveryKey: '3a7c9e1f-2b4d-4f6a-8c0e-1d3f5a7b9c20', revision: 1, since: day, changed: day },
      recoveryWrapped: toBase64(await recoveryWrap(kit.publicKey, raw, person)),
      key: await keyOf(raw),
    };
  }
  let items, plain, locks, asked;
  const seed = async () => {
    items = [
      { id: ids.alexNote, person: 'alex', kind: 'note', ciphertext: toBase64(await lockItem(people.alex.key, ids.alexNote, note, text(words.alexNote))) },
      { id: ids.alexFile, person: 'alex', kind: 'file', ciphertext: toBase64(await lockItem(people.alex.key, ids.alexFile, { v: 1, kind: 'file', name: 'DEMO alex boiler.txt', type: 'text/plain; charset=utf-8', bytes: words.alexFile.length }, text(words.alexFile))) },
      { id: ids.samNote, person: 'sam', kind: 'note', ciphertext: toBase64(await lockItem(people.sam.key, ids.samNote, note, text(words.samNote))) },
    ];
    const memory = (id, content, source) => ({ id, scope: 'private', owner: 'alex', author: 'alex', source, kind: 'semantic', importance: 3, volatility: null, status: 'draft', tags: ['demo'], project: null, content, truncated: false, held: null, validFrom: null, unknownStart: false, validUntil: null, revision: 1, createdAt: day, updatedAt: day, capsule: null, state: 'current', replacedBy: null, retractedSources: [] });
    // The second is one a capture connection keeps in step: the engine would refuse to lock it.
    plain = [memory(ids.alexPlain, words.alexPlain, 'app'), { ...memory(ids.alexKept, words.alexKept, 'notes-app'), kept: true }];
    locks = [];
    asked = [];
  };
  await seed();

  const listed = (i) => ({ id: i.id, kind: i.kind, size: Buffer.from(i.ciphertext, 'base64').length, created: day, updated: day, locked: day });
  const status = (person) => ({
    available: true, ok: true, person, vault: people[person].vault,
    recovery: { id: people[person].vault.recoveryKey, publicKey: kit.publicKey, since: day },
    mayMakeKit: false, mayRecover: person === 'alex', waiting: null, items: items.filter((i) => i.person === person).length,
  });
  const personOf = (req) => /(?:^|;\s*)rhythm-fixture-vault=(alex|sam)(?:;|$)/.exec(req.headers.cookie ?? '')?.[1] ?? null;
  async function body(req) {
    let raw = '';
    for await (const part of req) { raw += part; if (raw.length > 7_500_000) return null; }
    try { return JSON.parse(raw); } catch { return null; }
  }

  return {
    // What the emulator test reads back: each lock made from the launcher, and whether its request carried a word.
    state(reset) {
      if (reset) return seed().then(() => ({ reset: true }));
      return { locks, asked, items: items.map((i) => ({ id: i.id, person: i.person, kind: i.kind })), plain: plain.map((m) => m.id) };
    },
    // Answers /api/vault always, and /api/memories while the fixture's vault cookie names someone, giving true; else undefined.
    async handle(req, path, send, originOk) {
      const json = (data, status) => (send(data, status), true);
      const person = personOf(req);
      if (path === '/api/memories' && !person) return undefined;
      if (path !== '/api/vault' && path !== '/api/memories') return undefined;
      if (req.method === 'POST' && !originOk) return json({}, 403);
      if (!person) return json({ available: false });
      if (path === '/api/vault' && req.method === 'GET') return json(status(person));
      if (req.method !== 'POST') return json({}, 405);
      const b = await body(req);
      if (!b) return json({}, 400);
      if (path === '/api/memories') {
        if (b.op === 'list' && b.scope === 'private') return json({ available: true, ok: true, memories: plain.filter((m) => m.owner === person).map(({ kept, ...m }) => m), next: null });
        if (b.op === 'get') {
          const m = plain.find((x) => x.id === b.id && x.owner === person);
          return json(m ? { available: true, ok: true, memory: (({ kept, ...rest }) => rest)(m) } : { available: true, ok: false, code: 'not_found', reason: 'No such memory.' });
        }
        return json({}, 400);
      }
      if (b.op === 'list') return json({ available: true, ok: true, items: items.filter((i) => i.person === person).map(listed) });
      if (b.op === 'get') {
        const i = items.find((x) => x.id === b.id && x.person === person);
        return json(i ? { available: true, ok: true, item: { ...listed(i), ciphertext: i.ciphertext } } : { available: true, ok: false, code: 'unknown', reason: 'Nothing of yours is locked with that id.' });
      }
      if (b.op === 'lockable') {
        if (!Array.isArray(b.ids)) return json({}, 400);
        asked.push({ keys: Object.keys(b).sort(), ids: b.ids });
        return json({ available: true, ok: true, notes: b.ids.map((id) => {
          const m = plain.find((x) => x.id === id && x.owner === person);
          return { id, lockable: !!m && !m.kept, reason: !m ? 'No memory of yours has that id' : m.kept ? keptReason : null };
        }) });
      }
      if (b.op === 'lock_note') {
        const m = plain.find((x) => x.id === b.id && x.owner === person);
        if (!m) return json({ available: true, ok: false, code: 'unknown', reason: 'No memory of yours has that id' });
        if (m.kept) return json({ available: true, ok: false, code: 'invalid', reason: keptReason });
        if (b.expected !== m.revision) return json({ available: true, ok: false, code: 'conflict', reason: 'It changed meanwhile: open it again before locking it' });
        const sent = JSON.stringify(b);
        const bytes = Buffer.from(String(b.ciphertext), 'base64');
        locks.push({ id: m.id, person, carriedWords: sent.includes('DEMO-LAUNCHER') || bytes.includes(Buffer.from('DEMO-LAUNCHER')), keys: Object.keys(b).sort() });
        items.push({ id: m.id, person, kind: 'note', ciphertext: String(b.ciphertext) });
        plain = plain.filter((x) => x.id !== m.id);
        return json({ available: true, ok: true, item: listed(items.at(-1)) });
      }
      return json({ available: true, ok: false, code: 'invalid', reason: 'The fixture takes list, get, lockable and lock_note.' });
    },
  };
}
