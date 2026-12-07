// Locked things on this phone (docs/security.md, Locked things; VaultActivity.kt). The APK's own page: it opens and locks
// with crypto.js, the launcher's copy of the web app's vault code, and reaches the household only through the
// activity's bridge (RhythmVaultBridge), which takes /api/vault and the reads of /api/memories it needs. The vault key
// lives in this page's memory as a CryptoKey that can't be exported; it goes after 5 idle minutes, when Close is
// pressed, and with the page when the activity is left. Nothing is kept in storage: this page has none.
import { fromBase64, lockItem, openItem, openKey, toBase64, VaultCryptoError } from "./crypto.js";

const idleMinutes = 5;
const $ = (id) => document.getElementById(id);
let status = null;
let key = null;
let idle = 0;

// The bridge: one request, answered by the activity through rhythmVaultAnswer.
let next = 1;
const waiting = new Map();
window.rhythmVaultAnswer = (id, code, text) => {
  const done = waiting.get(id);
  waiting.delete(id);
  done?.({ code, text });
};
async function call(path, body) {
  const id = next++;
  const answer = await new Promise((resolve) => {
    waiting.set(id, resolve);
    window.RhythmVaultBridge.send(id, path, body ? JSON.stringify(body) : "");
  });
  if (answer.code !== 200) return { available: answer.code === 400, ok: false, reason: "No answer came back. Nothing was changed." };
  try {
    return JSON.parse(answer.text);
  } catch {
    return { available: true, ok: false, reason: "The answer couldn't be read." };
  }
}
const vault = (body) => call("/api/vault", body);

const say = (text, alert = false) => {
  $("said").textContent = text;
  $("said").className = alert ? "alert" : "";
};
const day = (iso) => {
  const at = new Date(iso);
  return Number.isNaN(at.getTime()) ? "" : at.toLocaleDateString(undefined, { dateStyle: "medium" });
};

function close(why) {
  key = null;
  clearTimeout(idle);
  $("open-vault").hidden = true;
  $("opened").replaceChildren();
  $("opened").hidden = true;
  $("locked").replaceChildren();
  $("notes").replaceChildren();
  $("open-form").hidden = !status?.vault;
  if (why) say(why);
}
const touch = () => {
  clearTimeout(idle);
  idle = setTimeout(() => close("Closed after 5 idle minutes. Your passphrase opens it again."), idleMinutes * 60_000);
};

function row(main, sub, action) {
  const li = document.createElement("li");
  const text = document.createElement("span");
  text.textContent = main;
  const small = document.createElement("small");
  small.textContent = sub;
  text.append(small);
  li.append(text);
  if (action) li.append(action);
  return li;
}
function button(label, run) {
  const b = document.createElement("button");
  b.type = "button";
  b.textContent = label;
  b.addEventListener("click", () => void run(b));
  return b;
}

async function showLocked() {
  const answer = await vault({ op: "list" });
  if (!answer.ok) return say(answer.reason ?? "Your locked things can't be read now.", true);
  $("locked").replaceChildren(
    ...answer.items.map((item) => {
      const li = row(item.kind === "note" ? "🔒 Locked note" : "🔒 Locked file", `Private · locked ${day(item.locked)} · made ${day(item.created)}`, button("Open", () => openOne(item)));
      li.dataset.id = item.id;
      return li;
    }),
  );
  if (!answer.items.length) $("locked").append(row("Nothing locked yet.", ""));
}

async function openOne(item) {
  if (!key) return close("Your vault closed. Your passphrase opens it again.");
  touch();
  const answer = await vault({ op: "get", id: item.id });
  if (!answer.ok) return say(answer.reason ?? "It can't be read now.", true);
  try {
    const { header, body } = await openItem(key, item.id, item.kind, fromBase64(answer.item.ciphertext));
    const title = document.createElement("strong");
    const pre = document.createElement("pre");
    if (header.kind === "note") {
      title.textContent = "Locked note";
      pre.textContent = new TextDecoder().decode(body);
    } else {
      title.textContent = `${header.name} · ${Math.max(1, Math.round(header.bytes / 1024))} KiB`;
      pre.textContent = header.type.startsWith("text/") ? new TextDecoder().decode(body) : "A PDF: open it in the Rhythm app to see its pages or save a copy.";
    }
    $("opened").replaceChildren(title, pre);
    $("opened").dataset.id = item.id;
    $("opened").hidden = false;
  } catch (error) {
    say(error instanceof VaultCryptoError ? error.message : "This phone couldn't open it.", true);
  }
}

// The person's own Private notes: not held, not a work item, in no capsule. Lock is drawn only where the engine says it
// would lock (lockable); a note it would refuse, one a connected source keeps in step for one, shows why instead.
async function showNotes() {
  const answer = await call("/api/memories", { op: "list", scope: "private" });
  const items = answer.ok && Array.isArray(answer.memories) ? answer.memories : [];
  const mine = items
    .filter((m) => m && m.owner === status.person && m.scope === "private" && !m.held && !m.work && !m.capsule && typeof m.content === "string")
    .slice(0, 100);
  const checked = mine.length ? await vault({ op: "lockable", ids: mine.map((m) => m.id) }) : { ok: true, notes: [] };
  const verdict = new Map((checked.ok && Array.isArray(checked.notes) ? checked.notes : []).map((n) => [n.id, n]));
  $("notes").replaceChildren(
    ...mine.map((m) => {
      const v = verdict.get(m.id);
      const sub = v && !v.lockable && typeof v.reason === "string" ? `Can’t be locked: ${v.reason}` : `Private · ${day(m.updatedAt)}`;
      const li = row(m.content.split("\n")[0].slice(0, 80), sub, v?.lockable === true ? button("Lock", (b) => lockNote(m.id, b)) : null);
      li.dataset.id = m.id;
      return li;
    }),
  );
  if (!mine.length) $("notes").append(row("No Private note to lock here.", ""));
}

async function lockNote(id, b) {
  if (!key) return close("Your vault closed. Your passphrase opens it again.");
  touch();
  b.disabled = true;
  const read = await call("/api/memories", { op: "get", id });
  const m = read.ok ? read.memory : null;
  if (!m || typeof m.content !== "string" || !Number.isInteger(m.revision)) {
    b.disabled = false;
    return say("That note couldn't be read whole, so nothing was locked.", true);
  }
  const header = { v: 1, kind: "note", created: m.createdAt ?? "", updated: m.updatedAt ?? "", tags: m.tags ?? [], memoryKind: m.kind ?? null, importance: m.importance ?? null };
  const ciphertext = await lockItem(key, id, header, new TextEncoder().encode(m.content));
  const answer = await vault({ op: "lock_note", id, expected: m.revision, ciphertext: toBase64(ciphertext) });
  if (!answer.ok) {
    b.disabled = false;
    return say(answer.reason ?? "It wasn't locked.", true);
  }
  say("Locked. It stays in your list as a locked note.");
  await Promise.all([showLocked(), showNotes()]);
}

async function open(passphrase) {
  const v = status.vault;
  try {
    key = await openKey(passphrase, fromBase64(v.salt), v.iterations, fromBase64(v.wrapped), status.person);
  } catch (error) {
    return say(error instanceof VaultCryptoError ? "That passphrase didn’t open your vault." : "This phone couldn't open it.", true);
  }
  $("open-form").hidden = true;
  $("open-vault").hidden = false;
  say("Open.");
  touch();
  await Promise.all([showLocked(), showNotes()]);
}

async function start() {
  const answer = await call("/api/vault");
  if (!answer.available || answer.ok === false || !answer.person) {
    status = null;
    return say(answer.reason ?? "Locked things open only in your own signed-in session: sign in from Home's Settings > Household.");
  }
  status = answer;
  if (!status.vault) return say("Set up your vault first, in the Rhythm app: Settings > Locked things.");
  say(status.items === 1 ? "1 locked thing." : `${status.items} locked things.`);
  $("open-form").hidden = false;
}

$("open-form").addEventListener("submit", (event) => {
  event.preventDefault();
  const typed = $("passphrase").value;
  $("passphrase").value = "";
  if (typed) void open(typed);
});
$("close").addEventListener("click", () => close("Closed. Your passphrase opens it again."));
void start();
