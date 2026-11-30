import { request as httpRequest } from "node:http";
import type { IncomingHttpHeaders } from "node:http";
import type { AddressInfo } from "node:net";
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { brotliDecompressSync, gunzipSync } from "node:zlib";
import { afterEach, expect, it, vi } from "vitest";
import { chosenEncoding, createAppServer } from "../server/node";
import { withEngine } from "./engine";

// The Node server compresses its text answers when the browser offers it, and changes nothing
// else about them: the same JSON, the same status, no-store on API answers, no-cache on the page
// and immutable on hashed assets. Fictional files and demo data only.
afterEach(() => {
  vi.restoreAllMocks();
});

type Answer = { status: number; headers: IncomingHttpHeaders; raw: Buffer };
const decoded = (answer: Answer) =>
  answer.headers["content-encoding"] === "br"
    ? brotliDecompressSync(answer.raw)
    : answer.headers["content-encoding"] === "gzip"
      ? gunzipSync(answer.raw)
      : answer.raw;

async function serving(dir: string, run: (port: number) => Promise<void>) {
  const server = createAppServer(dir);
  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  try {
    await run((server.address() as AddressInfo).port);
  } finally {
    server.close();
  }
}
const call = (
  port: number,
  path: string,
  { encoding, method = "GET", body }: { encoding?: string; method?: string; body?: unknown } = {},
) =>
  new Promise<Answer>((resolve, reject) => {
    const host = `127.0.0.1:${port}`;
    const req = httpRequest(
      {
        host: "127.0.0.1",
        port,
        path,
        method,
        agent: false,
        headers: {
          host,
          ...(encoding === undefined ? {} : { "accept-encoding": encoding }),
          ...(body === undefined
            ? {}
            : { origin: `http://${host}`, "content-type": "application/json" }),
        },
      },
      (res) => {
        const chunks: Buffer[] = [];
        res.on("data", (c: Buffer) => chunks.push(c));
        res.on("end", () =>
          resolve({ status: res.statusCode ?? 0, headers: res.headers, raw: Buffer.concat(chunks) }),
        );
      },
    );
    req.on("error", reject);
    req.end(body === undefined ? undefined : JSON.stringify(body));
  });

function site() {
  const dir = mkdtempSync(join(tmpdir(), "rhythm-packed-"));
  mkdirSync(join(dir, "assets"));
  writeFileSync(
    join(dir, "index.html"),
    `<!doctype html><title>Fictional</title><div id="root"></div><!-- ${"page ".repeat(400)} -->`,
  );
  const script = `export const stars = ${JSON.stringify(
    Array.from({ length: 300 }, (_, i) => ({ id: `rhythm:memory:alex-${i}`, title: `Garden note ${i}` })),
  )};\n`;
  writeFileSync(join(dir, "assets", "index-fictional.js"), script);
  writeFileSync(join(dir, "assets", "tiny-fictional.js"), "export const a = 1;\n");
  writeFileSync(join(dir, "assets", "style-fictional.css"), `.star{color:#8dd7c0}\n`.repeat(200));
  writeFileSync(join(dir, "assets", "glyph-fictional.png"), Buffer.alloc(4096, 7));
  return { dir, script };
}

it("chooses brotli, then gzip, from what the browser offers, and honours q=0", () => {
  expect(chosenEncoding(undefined)).toBeNull();
  expect(chosenEncoding("")).toBeNull();
  expect(chosenEncoding("identity")).toBeNull();
  // What Chromium, Android System WebView and Edge send over HTTPS, and over plain HTTP.
  expect(chosenEncoding("gzip, deflate, br, zstd")).toBe("br");
  expect(chosenEncoding("gzip, deflate")).toBe("gzip");
  expect(chosenEncoding("BR")).toBe("br");
  expect(chosenEncoding("br;q=0, gzip")).toBe("gzip");
  expect(chosenEncoding("br;q=0.5, gzip;q=0.8")).toBe("gzip");
  expect(chosenEncoding("deflate, gzip;q=1.0, *;q=0.5")).toBe("gzip");
  expect(chosenEncoding("*")).toBe("br");
  expect(chosenEncoding("*;q=0")).toBeNull();
  expect(chosenEncoding("gzip;q=0, br;q=0, *")).toBeNull();
  expect(chosenEncoding("gzip;q=0.001")).toBe("gzip");
});

it("compresses an API answer when asked, and it decodes to the same JSON with no-store kept", async () => {
  const { dir } = site();
  try {
    await serving(dir, async (port) => {
      // The demo's map: the largest answer the demo gives.
      const map = (encoding?: string) =>
        call(port, "/api/graph", { method: "POST", encoding, body: { operation: "discover" } });
      const plain = await map();
      expect(plain.status).toBe(200);
      expect(plain.headers["content-encoding"]).toBeUndefined();
      expect(plain.raw.length).toBeGreaterThan(20_000);
      const json = JSON.parse(plain.raw.toString("utf8"));
      for (const [offered, sent] of [
        ["gzip, deflate, br, zstd", "br"],
        ["gzip, deflate", "gzip"],
        ["identity", undefined],
        ["br;q=0, gzip;q=0", undefined],
      ] as const) {
        const answer = await map(offered);
        expect(answer.status, offered).toBe(200);
        expect(answer.headers["content-encoding"], offered).toBe(sent);
        expect(answer.headers["cache-control"], offered).toBe("private, no-store, max-age=0");
        expect(answer.headers["content-type"], offered).toBe("application/json; charset=utf-8");
        expect(answer.headers.vary, offered).toBe("Accept-Encoding");
        expect(answer.headers["x-content-type-options"], offered).toBe("nosniff");
        if (sent) {
          expect(answer.headers["content-length"], offered).toBeUndefined();
          expect(answer.raw.length, offered).toBeLessThan(plain.raw.length / 4);
        }
        expect(JSON.parse(decoded(answer).toString("utf8")), offered).toEqual(json);
      }
      // A small answer and a refusal are JSON as well, and compressed the same way.
      const health = await call(port, "/api/health", { encoding: "br" });
      expect(health.headers["content-encoding"]).toBe("br");
      expect(JSON.parse(decoded(health).toString("utf8"))).toEqual({ status: "ok", mode: "demo" });
      const refused = await call(port, "/api/graph", { encoding: "gzip" });
      expect(refused.status).toBe(405);
      expect(refused.headers["content-encoding"]).toBe("gzip");
      expect(JSON.parse(decoded(refused).toString("utf8"))).toEqual({ error: "Method not allowed" });
      // Nothing moved: the same map answers again, the same way.
      expect(JSON.parse(decoded(await map("br")).toString("utf8"))).toEqual(json);
    });
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

it("sends a document's original as it is, with its own length, even when compression is offered", async () => {
  const { dir } = site();
  withEngine();
  const text = "Fictional boiler notes. ".repeat(400);
  vi.mocked(fetch).mockResolvedValue(
    new Response(text, {
      headers: {
        "content-type": "text/plain; charset=utf-8",
        "content-length": String(text.length),
        "content-disposition": "inline; filename=\"Boiler notes.txt\"",
      },
    }),
  );
  try {
    await serving(dir, async (port) => {
      const answer = await call(port, "/api/document-file?id=3f2b8c1e-4d5a-4b6c-9e7f-0a1b2c3d4e5f", {
        encoding: "gzip, deflate, br",
      });
      expect(answer.status).toBe(200);
      expect(answer.headers["content-encoding"]).toBeUndefined();
      expect(answer.headers.vary).toBeUndefined();
      expect(answer.headers["content-length"]).toBe(String(text.length));
      expect(answer.raw.toString("utf8")).toBe(text);
    });
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

it("compresses the page's text files when asked, keeping their caching, and leaves the rest as they are", async () => {
  const { dir, script } = site();
  try {
    await serving(dir, async (port) => {
      for (const [offered, sent] of [
        ["gzip, deflate, br, zstd", "br"],
        ["gzip", "gzip"],
        [undefined, undefined],
      ] as const) {
        const asset = await call(port, "/assets/index-fictional.js", { encoding: offered });
        expect(asset.status, offered).toBe(200);
        expect(asset.headers["content-encoding"], offered).toBe(sent);
        expect(asset.headers["cache-control"], offered).toBe("public, max-age=31536000, immutable");
        expect(asset.headers["content-type"], offered).toBe("text/javascript; charset=utf-8");
        expect(asset.headers.vary, offered).toBe("Accept-Encoding");
        expect(asset.headers["x-frame-options"], offered).toBe("DENY");
        expect(asset.headers["content-length"], offered).toBe(String(asset.raw.length));
        expect(decoded(asset).toString("utf8"), offered).toBe(script);
        if (sent) expect(asset.raw.length, offered).toBeLessThan(script.length / 4);
        // The page, at its own address and at a route the app draws itself: no-cache stays.
        for (const path of ["/", "/dashboards/fictional"]) {
          const page = await call(port, path, { encoding: offered });
          expect(page.headers["content-encoding"], path).toBe(sent);
          expect(page.headers["cache-control"], path).toBe("no-cache");
          expect(decoded(page).toString("utf8"), path).toContain('<div id="root"></div>');
        }
        const style = await call(port, "/assets/style-fictional.css", { encoding: offered });
        expect(style.headers["content-encoding"], offered).toBe(sent);
        expect(decoded(style).toString("utf8")).toContain(".star{color:#8dd7c0}");
      }
      // Too small to gain, not text, or only headers: sent as they are.
      const tiny = await call(port, "/assets/tiny-fictional.js", { encoding: "br" });
      expect(tiny.headers["content-encoding"]).toBeUndefined();
      expect(tiny.headers.vary).toBe("Accept-Encoding");
      expect(tiny.raw.toString("utf8")).toBe("export const a = 1;\n");
      const glyph = await call(port, "/assets/glyph-fictional.png", { encoding: "br" });
      expect(glyph.headers["content-encoding"]).toBeUndefined();
      expect(glyph.headers.vary).toBeUndefined();
      expect(glyph.headers["content-length"]).toBe("4096");
      const head = await call(port, "/assets/index-fictional.js", { encoding: "br", method: "HEAD" });
      expect(head.headers["content-encoding"]).toBeUndefined();
      expect(head.headers["content-length"]).toBe(String(Buffer.byteLength(script)));
      expect(head.raw.length).toBe(0);
      expect((await call(port, "/assets/missing-fictional.js", { encoding: "br" })).status).toBe(404);
      // A file rebuilt in place is compressed anew, never answered from the copy kept for the old one.
      const rebuilt = script.replace("Garden note", "Kitchen note") + "// rebuilt\n";
      writeFileSync(join(dir, "assets", "index-fictional.js"), rebuilt);
      const again = await call(port, "/assets/index-fictional.js", { encoding: "br" });
      expect(decoded(again).toString("utf8")).toBe(rebuilt);
    });
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});
