// Still snapshots of a dashboard (docs/dev/screens.md 10.13; the Dashboard Sharing design, 6.7). A frame the app makes
// only for a snapshot (PageFrame `still`) draws the page at phone or desktop width, and its bridge answers with a PNG
// (dashboardFrame.ts, snapshotRoutine). Here the app takes that answer as pixels alone: it checks the answer's shape,
// decodes the image, draws it under a label of its own on the reader's background, and writes the files itself: a PNG
// with only its image chunks, and a PDF of the same image, so neither holds code, ids, links or data beyond what is
// drawn (a browser's PNG encoder may add its own chunks: Firefox a 16-digit id, WebKit a colour profile). Nothing here
// makes a request. The pure parts (the answer, the label, the name, the PNG and the PDF) are tested without a browser.

export type SnapshotWidth = "phone" | "desktop";
// The frame's size at each width: the width the page is laid out at, and the viewport its vh units and media queries
// measure (the copy itself is as tall as the page).
export const snapshotViewports: Record<SnapshotWidth, { width: number; height: number }> = {
  phone: { width: 390, height: 844 },
  desktop: { width: 1280, height: 800 },
};
// Device pixels per CSS pixel asked of the page: sharp on a phone's screen; the bridge asks less of a long page.
export const snapshotScale = 2;
// Waiting for the page: its own drawing (PageFrame says when it is drawn, or fails after 8 s), then a moment to settle,
// then its answer.
export const snapshotSettleMs = 700;
export const snapshotAnswerMs = 20_000;
export type SnapshotFormat = "png" | "pdf";

export type SnapshotAnswer =
  | { ok: true; image: Blob; width: number; height: number; full: number; scale: number }
  | { ok: false; why: "test" | "draw" | "copy"; notes: SnapshotNote[] };
export const snapshotNotes = ["shadow", "scrolled", "video", "audio", "iframe", "object", "embed", "canvas", "image", "style"] as const;
export type SnapshotNote = (typeof snapshotNotes)[number];

const whole = (v: unknown, min: number, max: number): v is number =>
  typeof v === "number" && Number.isInteger(v) && v >= min && v <= max;
const record = (v: unknown): v is Record<string, unknown> =>
  typeof v === "object" && v !== null && !Array.isArray(v);
// The largest PNG an answer may carry: 16 million pixels compress far below this.
const maxImageBytes = 96 * 1024 * 1024;

// The bridge's answer, as the app takes it: exactly the shape the routine sends for the width asked, else null (a page
// can reach the channel, so nothing in it is trusted but its shape; the image is decoded and drawn anew, never kept).
export function snapshotAnswer(v: unknown, asked: { width: number; scale: number }): SnapshotAnswer | null {
  if (!record(v) || v.type !== "snapshot") return null;
  if (v.ok === false) {
    if (v.why !== "test" && v.why !== "draw" && v.why !== "copy") return null;
    const notes = Array.isArray(v.notes)
      ? snapshotNotes.filter((n) => (v.notes as unknown[]).includes(n))
      : [];
    return { ok: false, why: v.why, notes };
  }
  if (v.ok !== true) return null;
  const { image, width, height, full, scale } = v;
  if (
    !(typeof Blob === "function" && image instanceof Blob) ||
    image.type !== "image/png" ||
    image.size < 8 ||
    image.size > maxImageBytes ||
    width !== asked.width ||
    !whole(height, 1, 16_000) ||
    !whole(full, height, 10_000_000) ||
    typeof scale !== "number" ||
    !(scale > 0 && scale <= asked.scale)
  )
    return null;
  return { ok: true, image, width, height, full, scale };
}

// Why no snapshot was made, in plain words: the browser can't, or the page shows something a copy can't draw.
const noteWords: Record<SnapshotNote, string> = {
  shadow: "parts drawn in their own hidden tree (shadow DOM)",
  scrolled: "a box scrolled away from its top",
  video: "a video",
  audio: "an audio player",
  iframe: "a frame of its own",
  object: "an embedded object",
  embed: "an embedded object",
  canvas: "a drawing it won't let be read",
  image: "an image it won't let be read",
  style: "a style sheet it won't let be read",
};
export function snapshotWhy(answer: SnapshotAnswer | "timeout" | "unreadable" | "failed", reason?: string) {
  if (answer === "timeout") return "The page didn't finish drawing its snapshot. Nothing was made.";
  if (answer === "unreadable") return "The page's answer wasn't an image of the size asked, so nothing was made.";
  if (answer === "failed") return `The page didn't draw, so nothing was made${reason ? `: ${reason}` : "."}`;
  if (answer.ok) return "";
  if (answer.why === "test")
    return "This browser can't make a faithful snapshot: its own check of a copied page didn't come out as drawn. Nothing was made.";
  if (answer.why === "draw") return "This browser couldn't draw this page to an image. Nothing was made.";
  const what = [...new Set(answer.notes.map((n) => noteWords[n]))];
  return what.length
    ? `This page shows ${what.join(" and ")}, which a snapshot can't copy faithfully. Nothing was made.`
    : "This page shows something a snapshot can't copy faithfully. Nothing was made.";
}

// "1 Dec 2026, 14:05", in the household's time zone.
export function snapshotWhen(at: Date, timeZone?: string) {
  return new Intl.DateTimeFormat("en-GB", {
    day: "numeric",
    month: "short",
    year: "numeric",
    hour: "2-digit",
    minute: "2-digit",
    hourCycle: "h23",
    timeZone,
  }).format(at);
}
export const snapshotLabel = (title: string, at: Date, timeZone?: string) =>
  `Snapshot of ${title}, ${snapshotWhen(at, timeZone)}, not live`;

// The file's name: the title, kept to what every file system takes, and when.
export function snapshotFileName(title: string, at: Date, format: SnapshotFormat, timeZone?: string) {
  const name =
    [...title]
      .map((c) => (c.charCodeAt(0) < 32 || c.charCodeAt(0) === 127 || '\\/:*?"<>|'.includes(c) ? " " : c))
      .join("")
      .replace(/\s+/g, " ")
      .trim()
      .replace(/^\.+/, "")
      .slice(0, 80)
      .trim() || "dashboard";
  const parts = Object.fromEntries(
    new Intl.DateTimeFormat("en-GB", {
      year: "numeric",
      month: "2-digit",
      day: "2-digit",
      hour: "2-digit",
      minute: "2-digit",
      hourCycle: "h23",
      timeZone,
    })
      .formatToParts(at)
      .map((p) => [p.type, p.value]),
  );
  return `Snapshot of ${name} ${parts.year}-${parts.month}-${parts.day} ${parts.hour}${parts.minute}.${format}`;
}

// The label's lines: words wrapped to the width, at most three lines (the last cut with an ellipsis).
export function labelLines(text: string, width: number, measure: (s: string) => number, most = 3) {
  const lines: string[] = [];
  let line = "";
  for (const word of text.split(" ")) {
    const next = line ? `${line} ${word}` : word;
    if (measure(next) <= width || !line) line = next;
    else {
      lines.push(line);
      line = word;
    }
  }
  if (line) lines.push(line);
  if (lines.length <= most) return lines;
  const kept = lines.slice(0, most);
  let last = `${kept[most - 1]} ${lines.slice(most).join(" ")}`;
  while (last.length > 1 && measure(`${last}…`) > width) last = last.slice(0, -1).trimEnd();
  kept[most - 1] = `${last}…`;
  return kept;
}

// ── PNG ──────────────────────────────────────────────────────────────────────────────────────────────────────────

const signature = [137, 80, 78, 71, 13, 10, 26, 10];
const kinds = new Set(["IHDR", "IDAT", "IEND"]);
// A PNG with only its header, image data and end: any other chunk the browser's encoder added (text, time, a colour
// profile, an id) left out. The image chunks are kept byte for byte. Throws on anything that isn't a whole PNG.
export function cleanPng(bytes: Uint8Array): Uint8Array {
  if (bytes.length < 8 || signature.some((b, i) => bytes[i] !== b)) throw new Error("Not a PNG");
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  const keep: Uint8Array[] = [bytes.subarray(0, 8)];
  let at = 8,
    first = true,
    ended = false;
  while (at < bytes.length) {
    if (at + 12 > bytes.length) throw new Error("A PNG chunk runs past the end");
    const length = view.getUint32(at);
    const type = String.fromCharCode(...bytes.subarray(at + 4, at + 8));
    const end = at + 12 + length;
    if (end > bytes.length) throw new Error("A PNG chunk runs past the end");
    if (first && type !== "IHDR") throw new Error("A PNG starts with its header");
    first = false;
    if (kinds.has(type)) keep.push(bytes.subarray(at, end));
    at = end;
    if (type === "IEND") {
      ended = true;
      break;
    }
  }
  if (!ended) throw new Error("A PNG ends with IEND");
  const out = new Uint8Array(keep.reduce((n, k) => n + k.length, 0));
  let o = 0;
  for (const k of keep) {
    out.set(k, o);
    o += k.length;
  }
  return out;
}
export function pngChunkTypes(bytes: Uint8Array): string[] {
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  const types: string[] = [];
  for (let at = 8; at + 12 <= bytes.length; ) {
    types.push(String.fromCharCode(...bytes.subarray(at + 4, at + 8)));
    at += 12 + view.getUint32(at);
  }
  return types;
}

// ── PDF ──────────────────────────────────────────────────────────────────────────────────────────────────────────

// zlib's format, which a PDF's FlateDecode reads, from the browser's own compressor.
export async function deflate(bytes: Uint8Array): Promise<Uint8Array> {
  const stream = new Blob([bytes as BlobPart]).stream().pipeThrough(new CompressionStream("deflate"));
  return new Uint8Array(await new Response(stream).arrayBuffer());
}
export const canMakePdf = () => typeof CompressionStream === "function";

// A PDF of one page holding one image, written here: the page is the image's size (CSS pixels at 0.75 point each),
// the image is RGB, 8 bits, compressed. It has no info dictionary, no id, no fonts, no links, no scripts and no
// metadata: it opens offline, anywhere, and holds what is drawn and nothing else.
export async function pdfOf(
  rgb: Uint8Array,
  width: number,
  height: number,
  page: { width: number; height: number },
  compress: (b: Uint8Array) => Promise<Uint8Array> = deflate,
): Promise<Uint8Array> {
  if (rgb.length !== width * height * 3) throw new Error("The pixels don't fit the size");
  const image = await compress(rgb);
  const enc = new TextEncoder();
  const w = +page.width.toFixed(2),
    h = +page.height.toFixed(2);
  const draw = enc.encode(`q ${w} 0 0 ${h} 0 0 cm /Im0 Do Q\n`);
  const parts: Uint8Array[] = [];
  const offsets: number[] = [];
  let length = 0;
  const add = (p: Uint8Array | string) => {
    const b = typeof p === "string" ? enc.encode(p) : p;
    parts.push(b);
    length += b.length;
  };
  // The header, then a comment of four bytes over 127 that marks the file as binary.
  add("%PDF-1.4\n");
  add(new Uint8Array([0x25, 0xe2, 0xe3, 0xcf, 0xd3, 0x0a]));
  const object = (n: number, body: string, stream?: Uint8Array) => {
    offsets[n] = length;
    add(`${n} 0 obj\n${body}\n`);
    if (stream) {
      add("stream\n");
      add(stream);
      add("\nendstream\n");
    }
    add("endobj\n");
  };
  object(1, "<< /Type /Catalog /Pages 2 0 R >>");
  object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
  object(3, `<< /Type /Page /Parent 2 0 R /MediaBox [0 0 ${w} ${h}] /Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>`);
  object(4, `<< /Type /XObject /Subtype /Image /Width ${width} /Height ${height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length ${image.length} >>`, image);
  object(5, `<< /Length ${draw.length} >>`, draw);
  const xref = length;
  add(`xref\n0 6\n0000000000 65535 f \n${offsets.slice(1).map((o) => `${String(o).padStart(10, "0")} 00000 n \n`).join("")}`);
  add(`trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n${xref}\n%%EOF\n`);
  const out = new Uint8Array(length);
  let o = 0;
  for (const p of parts) {
    out.set(p, o);
    o += p.length;
  }
  return out;
}

// ── In the browser ───────────────────────────────────────────────────────────────────────────────────────────────

export interface MadeSnapshot {
  png: Blob;
  // The composed picture's pixels, for the PDF.
  rgb: Uint8Array;
  pixels: { width: number; height: number };
  // Its size in CSS pixels (the page's, with the label's band above it).
  css: { width: number; height: number };
  label: string;
  cut: boolean;
}

// The answer's image, decoded and checked against the size the page said it drew, drawn under the label on the
// reader's background (the page's own background is transparent, as in the reader), and written anew.
export async function composeSnapshot(
  answer: Extract<SnapshotAnswer, { ok: true }>,
  label: string,
  background: string,
): Promise<MadeSnapshot | null> {
  let bitmap: ImageBitmap;
  try {
    bitmap = await createImageBitmap(answer.image);
  } catch {
    return null;
  }
  const s = answer.scale;
  if (
    Math.abs(bitmap.width - Math.round(answer.width * s)) > 1 ||
    Math.abs(bitmap.height - Math.round(answer.height * s)) > 1
  ) {
    bitmap.close();
    return null;
  }
  await document.fonts?.load(`500 13px "DM Sans Variable"`).catch(() => undefined);
  const canvas = document.createElement("canvas");
  const g = canvas.getContext("2d");
  if (!g) return null;
  const pad = 16,
    size = 13,
    leading = 18;
  const font = `500 ${size * s}px "DM Sans Variable", system-ui, sans-serif`;
  g.font = font;
  const lines = labelLines(label, (answer.width - 2 * pad) * s, (t) => g.measureText(t).width);
  const band = Math.round((pad * 2 - (leading - size) + lines.length * leading) * s);
  canvas.width = bitmap.width;
  canvas.height = band + bitmap.height;
  g.fillStyle = background;
  g.fillRect(0, 0, canvas.width, canvas.height);
  g.font = font;
  g.textBaseline = "top";
  g.fillStyle = "#b8c8cc";
  lines.forEach((line, i) => g.fillText(line, pad * s, (pad + i * leading) * s));
  g.fillStyle = "rgba(143, 169, 183, 0.25)";
  g.fillRect(0, band - Math.max(1, Math.round(s)), canvas.width, Math.max(1, Math.round(s)));
  g.drawImage(bitmap, 0, band);
  bitmap.close();
  const encoded = await new Promise<Blob | null>((ok) => canvas.toBlob(ok, "image/png"));
  if (!encoded) return null;
  const png = new Blob([cleanPng(new Uint8Array(await encoded.arrayBuffer())) as BlobPart], { type: "image/png" });
  const data = g.getImageData(0, 0, canvas.width, canvas.height).data;
  const rgb = new Uint8Array(canvas.width * canvas.height * 3);
  for (let i = 0, j = 0; i < data.length; i += 4, j += 3) {
    rgb[j] = data[i];
    rgb[j + 1] = data[i + 1];
    rgb[j + 2] = data[i + 2];
  }
  return {
    png,
    rgb,
    pixels: { width: canvas.width, height: canvas.height },
    css: { width: answer.width, height: answer.height + band / s },
    label,
    cut: answer.full > answer.height,
  };
}

export async function snapshotPdf(made: MadeSnapshot) {
  const pdf = await pdfOf(made.rgb, made.pixels.width, made.pixels.height, {
    width: made.css.width * 0.75,
    height: made.css.height * 0.75,
  });
  return new Blob([pdf as BlobPart], { type: "application/pdf" });
}

// The file saved to the device, from memory: nothing is uploaded.
export function saveSnapshot(file: Blob, name: string) {
  const url = URL.createObjectURL(file);
  const a = document.createElement("a");
  a.href = url;
  a.download = name;
  a.rel = "noopener";
  a.style.display = "none";
  document.body.append(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 60_000);
}
