import { inflateSync, deflateSync, crc32 } from "node:zlib";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, render, waitFor } from "@testing-library/react";
import { PageFrame } from "../src/PageFrame";
import type { DashboardData } from "../src/dashboards";
import { frameDocument, snapshotLimits } from "../src/dashboardFrame";
import {
  cleanPng,
  labelLines,
  pdfOf,
  pngChunkTypes,
  snapshotAnswer,
  snapshotFileName,
  snapshotLabel,
  snapshotWhy,
} from "../src/snapshot";
import {
  cleanReply,
  cleanSharingAnswer,
  historyWords,
  sharingReads,
  sharingRequest,
} from "../src/sharing";

// Still snapshots (docs/dev/screens.md 10.13, docs/dev/sharing.md): what the app takes from a still frame's answer, the
// label and the file's name, the PNG it writes (its image chunks alone), the PDF it writes (one page, one image, nothing
// else), the still frame's own rules, and the app_sharing op that notes a saved snapshot in a share's history.
// Everything is made up.

const dashboard = "abcdabcd-0000-4000-8000-0000000000d1";

describe("the answer a still frame gives", () => {
  const png = () => new Blob([new Uint8Array(64)], { type: "image/png" });
  const ok = { type: "snapshot", id: 4, ok: true, width: 390, height: 900, full: 900, scale: 2 };

  it("is taken only in exactly the shape the bridge sends, for the width asked", () => {
    const image = png();
    expect(snapshotAnswer({ ...ok, image }, { width: 390, scale: 2 })).toEqual({
      ok: true, image, width: 390, height: 900, full: 900, scale: 2,
    });
    // A long page drawn at a smaller scale, and cut: still an answer.
    expect(snapshotAnswer({ ...ok, image, height: 16_000, full: 40_000, scale: 0.8 }, { width: 390, scale: 2 })).toMatchObject({ ok: true, full: 40_000 });
    for (const bad of [
      { ...ok, image, width: 1280 },
      { ...ok, image, scale: 3 },
      { ...ok, image, height: 0 },
      { ...ok, image, height: 16_001 },
      { ...ok, image, full: 10 },
      { ...ok, image: new Blob(["<svg/>"], { type: "image/svg+xml" }) },
      { ...ok, image: "data:image/png;base64,AAAA" },
      { ...ok, type: "written", image },
      { ...ok, ok: "yes", image },
      null,
    ])
      expect(snapshotAnswer(bad, { width: 390, scale: 2 })).toBeNull();
  });

  it("says in words why nothing was made, naming what the page shows that a copy can't draw", () => {
    const refused = (v: unknown) => snapshotAnswer(v, { width: 390, scale: 2 })!;
    expect(snapshotWhy(refused({ type: "snapshot", ok: false, why: "test" }))).toBe(
      "This browser can't make a faithful snapshot: its own check of a copied page didn't come out as drawn. Nothing was made.",
    );
    expect(snapshotWhy(refused({ type: "snapshot", ok: false, why: "copy", notes: ["video", "shadow", "made-up"] }))).toBe(
      "This page shows parts drawn in their own hidden tree (shadow DOM) and a video, which a snapshot can't copy faithfully. Nothing was made.",
    );
    expect(snapshotWhy(refused({ type: "snapshot", ok: false, why: "draw" }))).toMatch(/couldn't draw this page/);
    expect(snapshotWhy("timeout")).toMatch(/didn't finish drawing/);
  });
});

describe("the label and the file's name", () => {
  const at = new Date("2026-12-01T14:05:00Z");

  it("reads 'Snapshot of <title>, <date time>, not live' in the household's time zone", () => {
    expect(snapshotLabel("Race Week", at, "UTC")).toBe("Snapshot of Race Week, 1 Dec 2026, 14:05, not live");
    expect(snapshotLabel("Race Week", at, "America/New_York")).toBe("Snapshot of Race Week, 1 Dec 2026, 09:05, not live");
  });

  it("names the file for every file system, with the date and time", () => {
    expect(snapshotFileName("Race Week", at, "png", "UTC")).toBe("Snapshot of Race Week 2026-12-01 1405.png");
    expect(snapshotFileName('..A/B: "C"?\u0007', at, "pdf", "UTC")).toBe("Snapshot of A B C 2026-12-01 1405.pdf");
    expect(snapshotFileName("///", at, "pdf", "UTC")).toBe("Snapshot of dashboard 2026-12-01 1405.pdf");
  });

  it("wraps the label to the width in at most three lines", () => {
    const measure = (s: string) => s.length * 10;
    expect(labelLines("Snapshot of Race Week, 1 Dec 2026, 14:05, not live", 260, measure)).toEqual([
      "Snapshot of Race Week, 1",
      "Dec 2026, 14:05, not live",
    ]);
    const lines = labelLines(`Snapshot of ${"Long ".repeat(40)}, not live`, 200, measure);
    expect(lines).toHaveLength(3);
    expect(lines[2].endsWith("…")).toBe(true);
    expect(lines.every((l) => measure(l) <= 200)).toBe(true);
  });
});

// A PNG of chunks as given, with true lengths and CRCs.
function pngOf(chunks: [string, Uint8Array][]) {
  const parts: Uint8Array[] = [new Uint8Array([137, 80, 78, 71, 13, 10, 26, 10])];
  for (const [type, data] of chunks) {
    const head = new Uint8Array(8);
    new DataView(head.buffer).setUint32(0, data.length);
    head.set(new TextEncoder().encode(type), 4);
    const typed = new Uint8Array([...head.subarray(4), ...data]);
    const crc = new Uint8Array(4);
    new DataView(crc.buffer).setUint32(0, crc32(typed));
    parts.push(head, data, crc);
  }
  return new Uint8Array(parts.flatMap((p) => [...p]));
}

describe("the PNG the app writes", () => {
  it("keeps only the header, the image data and the end, byte for byte: no id, profile, text or time", () => {
    const header = new Uint8Array([0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0]);
    const image = new Uint8Array(deflateSync(new Uint8Array([0, 255, 0, 0])));
    const browser = pngOf([
      ["IHDR", header],
      ["iCCP", new TextEncoder().encode("Skia\0\0made-up profile")],
      ["sBIT", new Uint8Array([8, 8, 8])],
      ["deBG", new TextEncoder().encode("0123456789abcdef")],
      ["IDAT", image],
      ["tEXt", new TextEncoder().encode("Comment\0https://example.invalid/made-up")],
      ["IEND", new Uint8Array()],
    ]);
    const clean = cleanPng(browser);
    expect(pngChunkTypes(clean)).toEqual(["IHDR", "IDAT", "IEND"]);
    expect(clean).toEqual(pngOf([["IHDR", header], ["IDAT", image], ["IEND", new Uint8Array()]]));
    const text = new TextDecoder("latin1").decode(clean);
    for (const left of ["0123456789abcdef", "Skia", "example.invalid"]) expect(text).not.toContain(left);
  });

  it("throws on anything that isn't a whole PNG", () => {
    expect(() => cleanPng(new TextEncoder().encode("<svg/>"))).toThrow();
    const whole = pngOf([["IHDR", new Uint8Array(13)], ["IDAT", new Uint8Array(2)], ["IEND", new Uint8Array()]]);
    expect(() => cleanPng(whole.subarray(0, whole.length - 6))).toThrow();
    expect(() => cleanPng(pngOf([["IDAT", new Uint8Array(2)], ["IEND", new Uint8Array()]]))).toThrow();
  });
});

describe("the PDF the app writes", () => {
  const compress = (b: Uint8Array) => Promise.resolve(new Uint8Array(deflateSync(b)));

  it("is one page of exactly the image, sized as drawn, that every reader opens offline: no info, id, link, script or font", async () => {
    const width = 3, height = 2;
    const rgb = new Uint8Array(Array.from({ length: width * height * 3 }, (_, i) => (i * 37) % 256));
    const bytes = await pdfOf(rgb, width, height, { width: 292.5, height: 666.75 }, compress);
    const text = new TextDecoder("latin1").decode(bytes);
    expect(text.startsWith("%PDF-1.4\n%âãÏÓ\n")).toBe(true);
    expect(text.endsWith("%%EOF\n")).toBe(true);
    // The cross-reference table points at each object, and startxref at the table.
    const xref = Number(/startxref\n(\d+)\n%%EOF\n$/.exec(text)![1]);
    expect(text.slice(xref, xref + 4)).toBe("xref");
    const offsets = [...text.slice(xref).matchAll(/^(\d{10}) 00000 n $/gm)].map((m) => Number(m[1]));
    expect(offsets).toHaveLength(5);
    offsets.forEach((o, i) => expect(text.slice(o, o + 8)).toBe(`${i + 1} 0 obj\n`));
    expect(text).toContain("/MediaBox [0 0 292.5 666.75]");
    expect(text).toContain("/Width 3 /Height 2 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode");
    expect(text).toContain("trailer\n<< /Size 6 /Root 1 0 R >>");
    for (const never of ["/Info", "/ID", "/URI", "/JS", "/JavaScript", "/OpenAction", "/AA", "/Annots", "/Metadata", "/EmbeddedFile", "/Font", "/Launch", "http"])
      expect(text).not.toContain(never);
    // The image stream is the pixels, exactly.
    const length = Number(/\/FlateDecode \/Length (\d+) >>\nstream\n/.exec(text)![1]);
    const start = text.indexOf("stream\n") + 7;
    expect(new Uint8Array(inflateSync(bytes.subarray(start, start + length)))).toEqual(rgb);
  });

  it("refuses pixels that don't fit the size", async () => {
    await expect(pdfOf(new Uint8Array(5), 3, 2, { width: 1, height: 1 }, compress)).rejects.toThrow();
  });
});

describe("app_sharing's snapshot op", () => {
  const request = { op: "snapshot", dashboard, version: 2, format: "png", width: "phone" };

  it("names the dashboard, version, format and width, and nothing else: never an image or a file", () => {
    expect(sharingRequest(request)).toEqual(request);
    expect(sharingRequest({ ...request, format: "pdf", width: "desktop" })).not.toBeNull();
    for (const bad of [
      { ...request, format: "svg" },
      { ...request, width: "tablet" },
      { ...request, version: 0 },
      { ...request, dashboard: "made-up" },
      { ...request, image: "iVBORw0KGgo=" },
      { op: "snapshot", dashboard, version: 2, format: "png" },
    ])
      expect(sharingRequest(bad)).toBeNull();
    // A write: never sent twice after a lost answer.
    expect(sharingReads).not.toContain("snapshot");
  });

  it("answers whether a share's history noted it", () => {
    expect(cleanReply("snapshot", { enabled: true, ok: true, recorded: true })).toEqual({ enabled: true, ok: true, recorded: true });
    expect(cleanReply("snapshot", { enabled: true, ok: true, recorded: false })).toEqual({ enabled: true, ok: true, recorded: false });
    expect(cleanReply("snapshot", { enabled: true, ok: true })).toBeNull();
    expect(cleanReply("snapshot", { enabled: true, ok: false, reason: "That version is not one of this dashboard's." })).toEqual({
      enabled: true, ok: false, reason: "That version is not one of this dashboard's.",
    });
  });

  it("shows in a share's history as a snapshot saved, with its format, width and version, never more", () => {
    const answer = cleanSharingAnswer("history", {
      ok: true,
      history: [
        {
          at: "2026-12-01T14:05:00Z",
          event: "snapshot_made",
          detail: { title: "Race Week", version: 2, format: "pdf", width: "phone", image: "iVBORw0KGgo=", link: "https://example.invalid" },
        },
      ],
    });
    expect(answer).toEqual({
      ok: true,
      history: [{ at: "2026-12-01T14:05:00Z", event: "snapshot_made", detail: { title: "Race Week", version: 2, format: "pdf", width: "phone" } }],
      // A page of history (guest changes): the cursor for the page after, none here.
      next: null,
    });
    if (!answer?.ok || !("history" in answer)) throw new Error("no history");
    expect(historyWords(answer.history[0])).toBe("Saved a snapshot · PDF · phone width · version 2");
  });
});

// ── the still frame (PageFrame `still`) ──────────────────────────────────────────────────────────────────────────

const channels: MessageChannel[] = [];
const Channel = globalThis.MessageChannel;
beforeEach(() => {
  localStorage.clear();
  vi.stubGlobal("MessageChannel", class extends Channel { constructor() { super(); channels.push(this); } });
  vi.stubGlobal("IntersectionObserver", class {
    constructor(private fn: (es: { isIntersecting: boolean }[]) => void) {}
    observe() { this.fn([{ isIntersecting: true }]); }
    disconnect() {}
  });
});
afterEach(() => vi.unstubAllGlobals());

const page = { id: dashboard, version: 2, title: "Race Week", html: "<p>DEMO</p>" };
const data: DashboardData = {
  asOf: "2026-11-30T12:00:00Z",
  dashboard: { id: dashboard, version: 2 },
  feeds: { team: { kind: "sessions", status: "ok", asOf: "2026-11-30T12:00:00Z", sessions: [{ link: "https://t3.example.invalid/session/made-up" }] } },
};
type Heard = { type: string; id?: number; scale?: number; payload?: Record<string, unknown>; tilt?: unknown };

async function frame(props: { still?: boolean; ask?: { id: number; scale: number } }) {
  const before = channels.length;
  const calls = { open: vi.fn(), snapshot: vi.fn(), write: vi.fn() };
  const element = (ask?: { id: number; scale: number }) => (
    <PageFrame
      dashboard={page}
      data={data}
      edits
      drawn
      hidden={false}
      onDrawn={() => {}}
      onFail={() => {}}
      onStopped={() => {}}
      onOpenStar={calls.open}
      onWrite={calls.write}
      tilt
      still={props.still}
      snapshotAsk={ask}
      onSnapshot={calls.snapshot}
    />
  );
  const view = render(element(props.ask));
  await waitFor(() => expect(channels.length).toBeGreaterThan(before));
  const port = channels.at(-1)!.port2;
  const heard: Heard[] = [];
  port.onmessage = (e) => heard.push(e.data);
  await waitFor(() => expect(heard.some((m) => m.type === "data")).toBe(true));
  const say = (m: unknown) => act(async () => { port.postMessage(m); await new Promise((r) => setTimeout(r, 20)); });
  const ask = (a: { id: number; scale: number }) => act(async () => { view.rerender(element(a)); await new Promise((r) => setTimeout(r, 20)); });
  return { view, heard, calls, say, ask };
}

describe("a still frame", () => {
  it("is asked for its snapshot once per ask, and only its answer to that ask reaches the sheet, once", async () => {
    const f = await frame({ still: true });
    expect(f.heard.filter((m) => m.type === "snapshot")).toEqual([]);
    await f.ask({ id: 3, scale: 2 });
    await waitFor(() => expect(f.heard.filter((m) => m.type === "snapshot")).toEqual([{ type: "snapshot", id: 3, scale: 2 }]));
    await f.say({ type: "snapshot", id: 2, ok: false, why: "test" });
    expect(f.calls.snapshot).not.toHaveBeenCalled();
    await f.say({ type: "snapshot", id: 3, ok: false, why: "test" });
    await f.say({ type: "snapshot", id: 3, ok: false, why: "draw" });
    expect(f.calls.snapshot.mock.calls).toEqual([[{ type: "snapshot", id: 3, ok: false, why: "test" }]]);
  });

  it("draws as the reader does, edits as given, but reaches nothing past the page: no focus, link, tilt or star's focus", async () => {
    const open = vi.spyOn(window, "open").mockImplementation(() => null);
    const f = await frame({ still: true });
    expect(f.heard.find((m) => m.type === "data")!.payload).toMatchObject({ edits: true, focus: null });
    await f.say({ type: "link", url: "https://t3.example.invalid/session/made-up" });
    expect(open).not.toHaveBeenCalled();
    await f.say({ type: "tilt", ask: true });
    await waitFor(() => expect(f.heard.filter((m) => m.type === "tilt").map((m) => m.tilt)).toEqual([{ available: false, on: false }]));
    open.mockRestore();
  });

  it("is the only frame asked: the reader's own frame never is, and never passes on an answer", async () => {
    const f = await frame({ ask: { id: 5, scale: 2 } });
    await f.say({ type: "snapshot", id: 5, ok: false, why: "test" });
    expect(f.heard.filter((m) => m.type === "snapshot")).toEqual([]);
    expect(f.calls.snapshot).not.toHaveBeenCalled();
  });
});

describe("the bridge", () => {
  it("caps a snapshot at 16 million pixels, 16384 a side and 16000 CSS pixels tall", () => {
    expect(snapshotLimits).toEqual({ area: 16_000_000, side: 16_384, height: 16_000 });
  });

  // jsdom draws nothing, so the drawing itself is checked in Edge, Firefox and WebKit (the sweep, screens.md 10.13).
  // These keep what WebKit needs: it leaves a large image inside an SVG image (an image or a background) out of the
  // first drawing, so the copy's images are decoded before drawing, the copy is drawn a second time two frames later,
  // and the browser's own check holds a large picture both ways, so a browser that still leaves it out says so.
  it("draws large images in WebKit too, and a browser that can't says so before drawing the page", () => {
    const doc = frameDocument("<p>Fictional page</p>");
    expect(doc).toContain('img.setAttribute("decoding", "sync")');
    expect(doc).toContain('if (tag === "img") b.setAttribute("decoding", "sync")');
    expect(doc.match(/await drawTwice\(/g)).toHaveLength(2);
    expect(doc).toContain("canvasOf(1024, 512)");
    expect(doc).toContain("near(10, 255, 0, 0) && near(30, 0, 255, 0) && near(50, 0, 255, 0)");
  });
});
