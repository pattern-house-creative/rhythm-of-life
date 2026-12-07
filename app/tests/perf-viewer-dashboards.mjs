// Run with Node after building app/. Exercise the shipped HTTP facade and its ordinary sign-in
// against a loopback-only, fictional engine. Only counts, times, sizes and success rates leave it.
import assert from "node:assert/strict";
import { randomBytes } from "node:crypto";
import { createServer } from "node:http";
import { spawn } from "node:child_process";
import { fileURLToPath, pathToFileURL } from "node:url";
import { mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { setTimeout as pause } from "node:timers/promises";

const { dashboard } = JSON.parse(
  await readFile(
    new URL(
      "../../contracts/fixtures/app_dashboards.dashboard.example.json",
      import.meta.url,
    ),
  ),
);
dashboard.feeds = [
  { name: "garden", kind: "log", subject: "household", log: "garden" },
];
Object.assign(dashboard, {
  layout: null,
  layoutRevision: 0,
  layoutNote: null,
  layoutSavedAt: null,
  title: "DEMO garden",
  writes: [],
});
dashboard.html =
  '<p id="total"></p><script>rhythm.onData(d => { document.getElementById("total").textContent = d.feeds.garden.entries.length; });</script>';
const ids = [1, 2, 3].map((n) => "00000000-0000-4000-8000-00000000000" + n);
const key = randomBytes(32).toString("base64url");
const sessions = new Map();
const codes = new Map(
  ["alex", "sam"].map((name) => [randomBytes(8).toString("hex"), name]),
);
const counts = { identity: 0, listing: 0, dashboard: 0 };
const engine = createServer(async (req, res) => {
  const chunks = [];
  for await (const chunk of req) chunks.push(chunk);
  const { id, method, params } = JSON.parse(Buffer.concat(chunks));
  const bearer = req.headers.authorization?.slice(7);
  const person = sessions.get(bearer);
  const answer = (result, status = 200) => {
    res.writeHead(status, { "Content-Type": "application/json" });
    res.end(JSON.stringify({ jsonrpc: "2.0", id, result }));
  };
  await pause(25); // Controlled per-RPC delay, not an estimate of a production query.
  if (bearer !== key && !person) return answer({}, 401);
  if (method === "tools/list") {
    counts.listing++;
    return answer({
      tools: ["app_viewer", "app_dashboards"].map((name) => ({
        name,
        inputSchema: {
          type: "object",
          properties: { preview: { type: "boolean" } },
        },
      })),
    });
  }
  let body;
  const a = params.arguments;
  if (
    params.name === "app_viewer" &&
    a.op === "enrol" &&
    bearer === key &&
    codes.has(a.code)
  ) {
    body = { person: codes.get(a.code) };
    sessions.set(a.credential, body.person);
    codes.delete(a.code);
  } else if (params.name === "app_viewer" && a.op === "whoami" && person) {
    counts.identity++;
    body = { person };
  } else if (params.name === "app_viewer" && a.op === "end" && person) {
    sessions.delete(bearer);
    body = { ended: true };
  } else if (params.name === "app_dashboards" && !a.id) {
    if (a.cards) body = { cards: {} };
    else if (a.pins) body = { pins: [] };
    else
      body = {
        dashboards: ids
          .filter((id) => person !== "sam" || id !== ids[0])
          .map((id) => ({ ...dashboard, id })),
      };
  } else if (params.name === "app_dashboards" && ids.includes(a.id)) {
    counts.dashboard++;
    if (person === "sam" && a.id === ids[0])
      return answer({
        isError: true,
        structuredContent: {
          error: { code: "not_found", message: "Unavailable" },
        },
      });
    body = a.data
      ? {
          asOf: dashboard.savedAt,
          dashboard: { id: a.id, version: dashboard.version },
          feeds: {
            garden: {
              kind: "log",
              log: "garden",
              asOf: dashboard.savedAt,
              status: "ok",
              entries: [{ note: "DEMO garden" }],
            },
          },
        }
      : { dashboard: { ...dashboard, id: a.id } };
  } else return answer({}, 400);
  answer({ structuredContent: body, content: [] });
});
const listen = async (server) => {
  await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
  return "http://127.0.0.1:" + server.address().port;
};
const dir = await mkdtemp(join(tmpdir(), "rhythm-preview-"));
let app;
const legacyArg = process.argv.indexOf("--legacy-app");
const legacy = legacyArg !== -1;
const appArg = legacy ? legacyArg : process.argv.indexOf("--app");
try {
  const upstream = await listen(engine);
  process.env.RHYTHM_ENGINE_URL = upstream;
  process.env.RHYTHM_CONFIG_YAML =
    "version: 1\ninstance: {name: DEMO}\ntimezone: UTC\npeople: [{id: alex, name: Alex}, {id: sam, name: Sam}]\nengine: {url: '" +
    upstream +
    "'}" +
    (legacy ? "" : "\napp: {viewers: required}");
  process.env.RHYTHM_APP_TOKEN_FILE = join(dir, "app_token");
  await writeFile(process.env.RHYTHM_APP_TOKEN_FILE, key);
  const built = appArg !== -1
    ? pathToFileURL(
        resolve(process.argv[appArg + 1], "build/server/node.js"),
      )
    : new URL("../build/server/node.js", import.meta.url);
  const { createAppServer } = await import(built.href);
  app = createAppServer(legacy ? dir : undefined);
  const base = await listen(app);
  if (process.argv.includes("--browser")) {
    const codesFor = (name) =>
      Array.from({ length: 20 }, () => {
        const code = randomBytes(8).toString("hex");
        codes.set(code, name);
        return code;
      });
    const browser = spawn(
      "python",
      [fileURLToPath(new URL("./perf-viewer-pages.py", import.meta.url))],
      { stdio: ["pipe", "inherit", "inherit"] },
    );
    browser.stdin.end(
      JSON.stringify({
        base,
        ids,
        alex: codesFor("alex"),
        sam: codesFor("sam"),
        baseline: process.argv.includes("--baseline"),
        functionalOnly: process.argv.includes("--functional-only"),
        webReaders: process.argv.includes("--web-readers"),
      }),
    );
    const code = await new Promise((resolve, reject) => {
      browser.once("error", reject);
      browser.once("exit", resolve);
    });
    assert.equal(code, 0, "Browser fixture failed");
  } else {
    const viewer = (body, cookie) =>
      fetch(base + "/api/viewer", {
        method: "POST",
        headers: {
          "Content-Type": "application/json",
          Origin: base,
          ...(cookie ? { Cookie: cookie } : {}),
        },
        body: JSON.stringify(body),
      });
    async function enrol(code) {
      const res = await viewer({ op: "enrol", code });
      assert.equal(res.status, 200);
      await res.arrayBuffer();
      return res.headers.get("set-cookie").split(";")[0];
    }
    const [alex, sam] = legacy
      ? []
      : await Promise.all([...codes.keys()].map(enrol));
    const get = async (path, cookie) => {
      const response = await fetch(base + path, {
        headers: cookie ? { Cookie: cookie } : {},
      });
      const bytes = (await response.arrayBuffer()).byteLength;
      return { status: response.status, bytes };
    };
    const route = (id) => "/api/dashboards?id=" + id;
    const percentile = (xs, p) =>
      xs.slice().sort((a, b) => a - b)[Math.ceil(xs.length * p) - 1];
    async function measure(sizes, cold) {
      const times = [];
      let ok = 0,
        bytes = 0;
      const before = { ...counts };
      for (let i = 0; i < 9; i++) {
        let cookie = alex;
        if (cold) {
          const code = randomBytes(8).toString("hex");
          codes.set(code, "alex");
          cookie = await enrol(code);
        }
        const start = performance.now();
        const answers = await Promise.all(
          sizes.map(async (size, index) => {
            const id = ids[index];
            const [instance, reads] = await Promise.all([
              get("/api/instance", cookie),
              (async () => {
                const version = await get(route(id), cookie);
                const data = await get(
                  route(id) +
                    "&version=" +
                    dashboard.version +
                    "&data=1" +
                    size,
                  cookie,
                );
                return [version, data];
              })(),
            ]);
            return [instance, ...reads];
          }),
        );
        times.push(Math.round(performance.now() - start));
        for (const page of answers) {
          if (page.every((r) => r.status === 200)) ok++;
          for (const r of page) bytes += r.bytes;
        }
      }
      assert.equal(ok, times.length * sizes.length);
      return {
        rounds: times.length,
        successes: ok,
        pages: times.length * sizes.length,
        bytes,
        p50_ms: percentile(times, 0.5),
        p95_ms: percentile(times, 0.95),
        engine_calls: Object.fromEntries(
          Object.keys(counts).map((k) => [k, counts[k] - before[k]]),
        ),
      };
    }
    for (const cold of legacy ? [false] : [true, false]) {
      for (const [surface, sizes] of [
        ["cards", ids.map(() => "&preview=1")],
        ["reader", [""]],
      ]) {
        console.log(
          JSON.stringify({
            surface,
            session: legacy ? "legacy household" : cold ? "fresh" : "warm",
            ...(await measure(sizes, cold)),
          }),
        );
      }
    }
    if (!legacy) {
      const [allowed, denied] = await Promise.all([
        get(route(ids[0]), alex),
        get(route(ids[0]), sam),
      ]);
      assert.equal(allowed.status, 200);
      assert.ok(denied.status >= 400);
      assert.equal((await get("/api/instance")).status, 401);
      assert.equal((await viewer({ op: "end" }, sam)).status, 200);
      assert.equal((await get("/api/instance", sam)).status, 401);
      console.log("Two viewers, signed-out and ended sessions verified.");
    }
  }
} finally {
  app?.closeAllConnections();
  app?.close();
  engine.closeAllConnections();
  engine.close();
  await rm(dir, { recursive: true, force: true });
}
