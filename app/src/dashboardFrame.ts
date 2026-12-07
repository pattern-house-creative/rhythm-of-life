// The documents a dashboard's page runs in. The page sits in an iframe with
// sandbox="allow-scripts allow-forms" and no allow-same-origin, so it has no
// origin of its own: it can't reach the app, its logins, cookies or storage.
// Its content policy, parsed before the page, blocks every request (no fetch,
// images, fonts or scripts from anywhere). Its forms run the page's own submit
// handlers, but none is ever sent: the bridge cancels each submission and the
// policy sends form data nowhere. That frame sits inside a second, equally
// sandboxed one that the app writes, whose own policy lets no frame load
// anything: the page can't navigate itself away with data in the address,
// whatever the app's frames elsewhere (Google's viewer) need.
// A content policy doesn't cover WebRTC: a peer connection's STUN and TURN
// lookups reach any address, with data in the name. Both policies say
// webrtc 'block', which Chromium doesn't enforce yet (it logs the directive
// as unrecognized), so the bridge also removes the page's own peer
// connections before the page runs; see the bridge for what that can't stop.
// Everything the page draws with comes in here: the app's look, and a small
// bridge, window.rhythm, that hands it data through a private message channel.
import { keptBytes } from "./kept";

export const framePolicy = [
  "default-src 'none'",
  "script-src 'unsafe-inline'",
  "style-src 'unsafe-inline'",
  "img-src data: blob:",
  "font-src data:",
  "media-src data: blob:",
  "connect-src 'none'",
  "form-action 'none'",
  "base-uri 'none'",
  "webrtc 'block'",
].join("; ");

// Rhythm of Life's palette and type, named for the page (the app's design
// language: calm and dark, teal for health, ice blue for knowledge, purple for
// memory, amber for stale, red only for real attention).
export const frameTokens: Record<string, string> = {
  "--rhythm-text": "#e4eef0",
  "--rhythm-muted": "#8fa9b7",
  "--rhythm-faint": "#718993",
  "--rhythm-line": "rgba(143, 169, 183, 0.18)",
  "--rhythm-surface": "rgba(20, 31, 39, 0.55)",
  "--rhythm-health": "#75d8b9",
  "--rhythm-knowledge": "#9ccfe0",
  "--rhythm-memory": "#b6a6cc",
  "--rhythm-caution": "#c1a66d",
  "--rhythm-alert": "#e08a97",
  "--rhythm-font": '"DM Sans Variable", system-ui, sans-serif',
  "--rhythm-display":
    '"Manrope Variable", "DM Sans Variable", system-ui, sans-serif',
};

function starter(fonts: { body?: string; display?: string }) {
  const face = (family: string, url?: string) =>
    url
      ? `@font-face{font-family:"${family}";font-style:normal;font-display:swap;font-weight:200 800;src:url(${url}) format("woff2")}`
      : "";
  return [
    face("DM Sans Variable", fonts.body),
    face("Manrope Variable", fonts.display),
    `:root{${Object.entries(frameTokens)
      .map(([k, v]) => `${k}:${v}`)
      .join(";")};color-scheme:dark}`,
    "*{box-sizing:border-box}",
    "html,body{margin:0;background:transparent}",
    "body{font-family:var(--rhythm-font);color:var(--rhythm-text);font-size:15px;line-height:1.45;padding:0;-webkit-font-smoothing:antialiased}",
    "h1,h2,h3{font-family:var(--rhythm-display);font-weight:600;letter-spacing:0.01em;margin:0 0 .5em}",
    "svg{overflow:visible}",
    // A page that draws only a compact card sits centred in the tall slot. The
    // rule weighs no more than `body`, so the page's own body rules still win.
    ':where(html[data-shape="tall"]) body{min-height:100vh;display:flex;flex-direction:column;justify-content:center}',
    "@media (prefers-reduced-motion:reduce){*,*::before,*::after{animation:none!important;transition:none!important}}",
  ].join("\n");
}

// The bridge: onData callbacks run on every delivery; the app hears "ready"
// once a delivery drew without throwing, "error" when it didn't, "open" when
// the page asks for a star (with a focus: one thing on the dashboard it opens to open at), "link" when it asks to open a
// session link its
// sessions feed gave (the app opens only those), "write" when it asks to apply one of its
// declared writes, which the app answers on the same channel, and "tilt" when it asks for the
// device's tilt (onTilt) or the person flips its switch on the page (setTilt); the app answers a
// page that asked with "tilt" messages of its own (docs/dev/screens.md 10.9). For a page that asked,
// the bridge itself also says, once each tap or focus change in the page settles, whether the page
// keeps its focus ("tilt" with `typing`): true while a field that takes typing holds it, and
// whenever the page's last input was not a pointer's press (the keyboard; a click with no press
// before it, as a screen reader's may be). The
// browser reads the phone for the app only while the app's document holds the focus, so the app
// takes it back otherwise. "keep" is a small plain value the page asks the app to keep for it on this
// device (rhythm.keep, as JSON text of at most 4 KB; null forgets it), which comes back as `kept` with
// each delivery to the open full page (kept.ts). "place" is, the same way, where the person is in the page (rhythm.place:
// its tab, its open item), which comes back as `place` only when the launcher brought the page back (pagePlace.ts). In that
// reader alone (a delivery with `scroll`, a number or null) the bridge also says how far the document is scrolled once a
// scroll comes to rest, and on a return it puts the document back there once the first delivery has drawn: at the end of a
// page that grew shorter, waiting at most two seconds for one still growing, and no longer than until the person touches
// the page. In a frame the app makes only for a snapshot, the app also
// sends "snapshot" and the bridge answers it with the page drawn as an image (below; 10.13);
// the page itself hears nothing of it. Only the app's
// first message, from the parent window, can hand it the channel. A form
// never sends: its submit handlers run, but the submission is cancelled and
// submit() does nothing (the blocked request would swap the page for the
// browser's error page), except in a method="dialog" form, which only closes
// its dialog. The page's own peer connection (WebRTC), which would reach the
// network past the content policy, is removed: a best effort, since a frame
// the page draws itself gets a fresh one (docs/security.md).
// Each uncaught error and unhandled rejection is an "error", except the
// browser's own ResizeObserver loop notice (resizeLoopNotice): an error event
// with no error object that only says some size changes wait for the next
// frame, never that the page failed (docs/dev/screens.md 10.9).
export const resizeLoopNotice =
  /^ResizeObserver loop (?:completed with undelivered notifications|limit exceeded)\.?$/;

// A still snapshot (docs/dev/screens.md 10.13): asked by the app with {type: "snapshot", id, scale}, the bridge draws
// the page as it is drawn now into a PNG and answers {type: "snapshot", id, ok: true, image, width, height, full,
// scale}, or {ok: false, why} (test: this browser's own check failed; copy: the page holds something a copy can't draw,
// named in `notes`; draw: drawing failed). The app asks only a frame it made for a snapshot, and takes the answer as
// pixels alone (snapshot.ts). How: the bridge, which runs before the page, keeps the browser's own functions; then it
// checks once per ask that this browser draws a small known copy as it should (a red block, then a large green picture
// as an image and as a background, read back from a canvas that the browser hasn't tainted: WebKit leaves a large image
// inside an SVG image undrawn on the first drawing); then it copies the document as drawn now: each canvas becomes an
// image of its pixels, each blob: image a data: one, each field's state an attribute; each style sheet is written anew
// from the page's own rules as this frame applies them (an @media block kept when it matches here and dropped when it
// doesn't, viewport units turned into this frame's pixels), since the copy is drawn in an SVG image whose viewport and
// colour scheme are not the frame's; an animation running now is held at its current values and every other animation
// and transition is stopped; scripts, metas and templates are left out; each image is decoded before it is drawn. The
// copy is drawn through an SVG foreignObject onto a canvas at the scale asked, smaller when the page is long (at most
// 16 million pixels, 16384 on a side, and 16000 CSS pixels tall: `full` says how tall the page is), twice, two frames
// apart, so that images the browser decodes only once asked are in the second drawing. Nothing is fetched: every part
// of the copy is already in the frame, and the frame's policies stay as they are.
export const snapshotLimits = { area: 16_000_000, side: 16_384, height: 16_000 };
const snapshotRoutine = String.raw`
  const own = (C, name) => (typeof C === "function" && C.prototype && typeof C.prototype[name] === "function" ? C.prototype[name] : null);
  const kept = {
    clone: own(window.Node, "cloneNode"), all: own(window.Element, "querySelectorAll"),
    create: own(window.Document, "createElementNS"), serialize: own(window.XMLSerializer, "serializeToString"),
    toBlob: own(window.HTMLCanvasElement, "toBlob"), toDataURL: own(window.HTMLCanvasElement, "toDataURL"),
    getContext: own(window.HTMLCanvasElement, "getContext"), drawImage: own(window.CanvasRenderingContext2D, "drawImage"),
    getImageData: own(window.CanvasRenderingContext2D, "getImageData"), clear: own(window.CanvasRenderingContext2D, "clearRect"),
    Image: window.Image,
    XMLSerializer: window.XMLSerializer, style: window.getComputedStyle, media: window.matchMedia,
  };
  const XHTML = "http://www.w3.org/1999/xhtml";
  const element = (name) => kept.create.call(document, XHTML, name);
  const canvasOf = (w, h) => { const c = element("canvas"); c.width = w; c.height = h; return c; };
  const svgImage = (width, height, xml) => new Promise((ok, fail) => {
    const img = new kept.Image();
    img.onload = () => ok(img);
    img.onerror = () => fail(new Error("not drawn"));
    img.src = "data:image/svg+xml;charset=utf-8," + encodeURIComponent('<svg xmlns="http://www.w3.org/2000/svg" width="' + width +
      '" height="' + height + '"><foreignObject x="0" y="0" width="' + width + '" height="' + height + '">' + xml + "</foreignObject></svg>");
  });
  const frames = () => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r)));
  // An SVG image onto a canvas, twice, two frames apart: WebKit begins decoding a large image inside it (an image or a
  // background) only when it is first drawn, and leaves it out of that drawing.
  const drawTwice = async (img, canvas) => {
    const ctx = kept.getContext.call(canvas, "2d");
    kept.drawImage.call(ctx, img, 0, 0, canvas.width, canvas.height);
    await frames();
    kept.clear.call(ctx, 0, 0, canvas.width, canvas.height);
    kept.drawImage.call(ctx, img, 0, 0, canvas.width, canvas.height);
    return ctx;
  };
  // This browser's own check: a red block, then a large green picture as an image and as a background, copied and
  // drawn the same way, must come back as drawn.
  const selfTest = async () => {
    const big = canvasOf(1024, 512), d = kept.getContext.call(big, "2d");
    d.fillStyle = "#00ff00"; d.fillRect(0, 0, 1024, 512);
    const url = kept.toDataURL.call(big, "image/png");
    const img = await svgImage(60, 20, '<div xmlns="' + XHTML + '" style="display:flex;width:60px;height:20px;margin:0">' +
      '<div style="width:20px;height:20px;background:#ff0000"></div><img decoding="sync" style="display:block;width:20px;height:20px" src="' +
      url + '"/><div style="width:20px;height:20px;background:url(' + url + ') 0 0/100% 100%"></div></div>');
    const x = await drawTwice(img, canvasOf(60, 20));
    const px = kept.getImageData.call(x, 0, 0, 60, 20).data;
    const near = (X, r, g, b) => { const i = (10 * 60 + X) * 4; return Math.abs(px[i] - r) < 24 && Math.abs(px[i + 1] - g) < 24 && Math.abs(px[i + 2] - b) < 24 && px[i + 3] > 230; };
    return near(10, 255, 0, 0) && near(30, 0, 255, 0) && near(50, 0, 255, 0);
  };
  const matches = (text) => !text || text === "all" || kept.media.call(window, text).matches;
  const units = (text) => {
    const w = innerWidth / 100, h = innerHeight / 100;
    const size = { vw: w, vi: w, vh: h, vb: h, vmin: Math.min(w, h), vmax: Math.max(w, h) };
    return text.replace(/(^|[^\w.#-])(-?(?:\d+\.?\d*|\.\d+)(?:e[+-]?\d+)?)[sld]?(vw|vh|vi|vb|vmin|vmax)\b/gi,
      (m, pre, n, u) => pre + +(+n * size[u.toLowerCase()]).toFixed(3) + "px");
  };
  const rules = (list) => {
    let out = "";
    for (const r of list) {
      if (r.type === 4) { if (matches(r.media.mediaText)) out += rules(r.cssRules); continue; }
      if (r.type === 3) continue;
      const text = r.cssText;
      if (r.cssRules && r.cssRules.length && /@media/i.test(text))
        out += (r.type === 1 ? r.selectorText + "{" + r.style.cssText : text.slice(0, text.indexOf("{") + 1)) + rules(r.cssRules) + "}";
      else out += text;
      out += "\n";
    }
    return out;
  };
  const held = ["opacity", "transform", "translate", "rotate", "scale", "filter", "color", "background-color", "fill", "stroke",
    "width", "height", "left", "top", "right", "bottom", "visibility", "clip-path", "stroke-dashoffset", "offset-distance"];
  const draw = async (asked) => {
    if (document.fonts && document.fonts.ready) await document.fonts.ready;
    await frames();
    const root = document.documentElement;
    const width = root.clientWidth || innerWidth;
    const full = Math.ceil(Math.max(root.scrollHeight, document.body ? document.body.scrollHeight : 0, innerHeight));
    const height = Math.min(${snapshotLimits.height}, full);
    const notes = [];
    const copy = kept.clone.call(root, true);
    const from = [root, ...kept.all.call(root, "*")], to = [copy, ...kept.all.call(copy, "*")];
    const swaps = [];
    for (let i = 0; i < from.length; i++) {
      const a = from[i], b = to[i], tag = a.localName;
      if (["script", "noscript", "meta", "link", "base", "template"].includes(tag)) { swaps.push([b, null]); continue; }
      if (tag === "style") {
        let list = null;
        try { list = a.sheet && a.sheet.cssRules; } catch { notes.push("style"); }
        b.textContent = list && !a.sheet.disabled && matches(a.sheet.media.mediaText) ? units(rules(list)) : "";
        b.removeAttribute("media");
        continue;
      }
      if (a.shadowRoot) notes.push("shadow");
      if ((a.scrollTop || a.scrollLeft) && a !== root && a !== document.body) notes.push("scrolled");
      if (["video", "audio", "iframe", "object", "embed"].includes(tag)) notes.push(tag);
      const inline = b.getAttribute("style");
      if (inline && /\d[sld]?(vw|vh|vi|vb|vmin|vmax)/i.test(inline)) b.setAttribute("style", units(inline));
      if (a.getAnimations && a.getAnimations().length) {
        const cs = kept.style.call(window, a);
        for (const p of held) b.style.setProperty(p, cs.getPropertyValue(p), "important");
      }
      if (tag === "canvas") {
        let url = "";
        try { if (a.width && a.height) url = kept.toDataURL.call(a, "image/png"); } catch { notes.push("canvas"); }
        // A canvas with no pixels draws nothing: an empty box of its size, never a broken image.
        const img = element(url ? "img" : "span");
        for (const at of a.attributes) if (at.name !== "width" && at.name !== "height") img.setAttribute(at.name, at.value);
        const cs = kept.style.call(window, a);
        if (url) { img.setAttribute("src", url); img.setAttribute("decoding", "sync"); }
        img.style.width = cs.width; img.style.height = cs.height;
        img.style.display = cs.display === "inline" ? "inline-block" : cs.display;
        swaps.push([b, img]);
        continue;
      }
      if (tag === "img") b.setAttribute("decoding", "sync");
      if (tag === "img" && a.currentSrc && !a.currentSrc.startsWith("data:")) {
        try {
          const c = canvasOf(a.naturalWidth, a.naturalHeight);
          kept.drawImage.call(kept.getContext.call(c, "2d"), a, 0, 0);
          b.setAttribute("src", kept.toDataURL.call(c, "image/png"));
          b.removeAttribute("srcset");
        } catch { notes.push("image"); }
      }
      if (tag === "input") {
        const t = String(a.type).toLowerCase();
        if (t === "checkbox" || t === "radio") a.checked ? b.setAttribute("checked", "") : b.removeAttribute("checked");
        else if (t !== "file") b.setAttribute("value", a.value);
      } else if (tag === "textarea") b.textContent = a.value;
      else if (tag === "select")
        for (let j = 0; j < a.options.length; j++) a.options[j].selected ? b.options[j].setAttribute("selected", "") : b.options[j].removeAttribute("selected");
    }
    if (notes.length) return { notes: [...new Set(notes)] };
    for (const [b, n] of swaps) n ? b.replaceWith(n) : b.remove();
    const still = element("style");
    still.textContent = "*,*::before,*::after{animation:none!important;transition:none!important;caret-color:transparent!important}";
    (copy.querySelector("head") || copy).append(still);
    copy.style.width = width + "px";
    const img = await svgImage(width, height, kept.serialize.call(new kept.XMLSerializer(), copy));
    const scale = Math.min(asked, Math.sqrt(${snapshotLimits.area} / (width * height)), ${snapshotLimits.side} / width, ${snapshotLimits.side} / height);
    const canvas = canvasOf(Math.round(width * scale), Math.round(height * scale));
    const ctx = await drawTwice(img, canvas);
    kept.getImageData.call(ctx, 0, 0, 1, 1);
    const image = await new Promise((ok, fail) => kept.toBlob.call(canvas, (b) => (b ? ok(b) : fail(new Error("no image"))), "image/png"));
    return { image, width, height, full, scale };
  };
  const snapshot = async (ask) => {
    let answer;
    try {
      if (Object.values(kept).some((f) => !f) || !(await selfTest())) answer = { ok: false, why: "test" };
      else {
        const r = await draw(ask.scale);
        answer = r.notes ? { ok: false, why: "copy", notes: r.notes } : { ok: true, ...r };
      }
    } catch { answer = { ok: false, why: "draw" }; }
    send({ type: "snapshot", id: ask.id, ...answer });
  };
`;
// How long a scroll has rested before the bridge says where, and how long a return waits for the page to be tall enough.
const restMs = 200;
const returnMs = 2000;
const bridge = `(() => {
  for (const name of ["RTCPeerConnection", "webkitRTCPeerConnection", "mozRTCPeerConnection"]) delete window[name];
  let port = null, handlers = [], last = null, next = 1, tilts = [];
  const asks = new Map();
  const send = (m) => { if (port) port.postMessage(m); };
  const fail = (e) => send({ type: "error", message: String((e && e.message) || e || "Unknown error").slice(0, 300) });
  const run = (fn, data) => {
    try {
      const r = fn(data);
      if (r && typeof r.then === "function") r.catch(fail);
      return true;
    } catch (e) { fail(e); return false; }
  };
  const hand = (type, value) => {
    let text;
    try { text = JSON.stringify(value); } catch { return; }
    if (typeof text === "string" && text.length <= ${keptBytes}) send({ type, value: text });
  };
  const deliver = async () => {
    if (!last) return;
    const delivery = last;
    try {
      await Promise.all(handlers.map(fn => fn(delivery)));
      if (handlers.length) goBack();
      send({ type: handlers.length ? "ready" : "idle", selectionRevision: delivery.selection && delivery.selection.revision });
    } catch (e) { fail(e); }
  };
  Object.defineProperty(window, "rhythm", { value: Object.freeze({
    onData(fn) { if (typeof fn === "function") { handlers.push(fn); if (last) run(fn, last); } },
    openStar(graphId, focus) { if (typeof graphId === "string" && graphId.length <= 1000) send(typeof focus === "string" && focus.length <= 200 ? { type: "open", star: graphId, focus } : focus && typeof focus === "object" && typeof focus.beside === "string" && focus.beside.length <= 1000 ? { type: "open", star: graphId, beside: focus.beside } : { type: "open", star: graphId }); },
    openLink(url) { if (typeof url === "string" && url.length <= 2000 && url.startsWith("https://")) send({ type: "link", url }); },
    onTilt(fn) { if (typeof fn !== "function") return; tilts.push(fn); if (tilts.length === 1) send({ type: "tilt", ask: true }); },
    setTilt(on) { if (tilts.length && typeof on === "boolean") send({ type: "tilt", on }); },
    keep(value) { hand("keep", value); },
    place(value) { hand("place", value); },
    write(name, change) {
      return new Promise((resolve) => {
        if (!port) return resolve({ ok: false, reason: "The dashboard isn't connected yet." });
        if (typeof name !== "string" || !change || typeof change !== "object") return resolve({ ok: false, reason: "A write names a declared write and a change." });
        if (asks.size >= 4) return resolve({ ok: false, reason: "Earlier changes are still being written." });
        const id = next++;
        asks.set(id, resolve);
        try { port.postMessage({ type: "write", id, name, change }); }
        catch { asks.delete(id); resolve({ ok: false, reason: "A change holds only text, numbers, true or false, and lists or objects of them." }); }
      });
    },
  }) });
${snapshotRoutine}
  const later = window.setTimeout.bind(window);
  let following = false, goal = 0, going = false, now = 0, said = -1, resting = 0;
  const say = () => {
    clearTimeout(resting);
    resting = 0;
    if (!going && now !== said) send({ type: "scroll", top: (said = now) });
  };
  const stay = () => { going = false; for (const name of touches) window.removeEventListener(name, stay, true); };
  const touches = ["pointerdown", "touchstart", "wheel", "keydown"];
  const goBack = () => {
    const top = goal, until = performance.now() + ${returnMs};
    goal = 0;
    if (!top) return;
    said = top;
    going = true;
    for (const name of touches) window.addEventListener(name, stay, { capture: true, passive: true });
    const step = () => {
      if (!going) return;
      const root = document.scrollingElement || document.documentElement, end = root.scrollHeight - root.clientHeight;
      window.scrollTo({ top: Math.min(top, end), behavior: "instant" });
      if (end >= top || performance.now() > until) stay();
      else requestAnimationFrame(step);
    };
    step();
  };
  document.addEventListener("scroll", () => {
    if (!following || going || !innerHeight) return;
    now = Math.round(window.scrollY);
    clearTimeout(resting);
    resting = later(say, ${restMs});
  }, { passive: true });
  document.addEventListener("visibilitychange", () => { if (document.hidden && resting) say(); });
  let settling = 0, tapped = false;
  const typing = () => {
    if (!tapped) return true;
    let a = document.activeElement;
    while (a && a.shadowRoot && a.shadowRoot.activeElement) a = a.shadowRoot.activeElement;
    return !!a && (a.isContentEditable || a.tagName === "TEXTAREA" || a.tagName === "SELECT" || (a.tagName === "INPUT" && !/^(button|submit|reset|checkbox|radio|image)$/i.test(a.type)));
  };
  const settle = () => { if (tilts.length && !settling) settling = later(() => { settling = 0; send({ type: "tilt", typing: typing() }); }, 0); };
  for (const name of ["focus", "focusin", "focusout", "click"]) window.addEventListener(name, settle, true);
  window.addEventListener("pointerdown", () => { tapped = true; }, true);
  window.addEventListener("keydown", () => { tapped = false; }, true);
  window.addEventListener("error", (e) => { if (!e.error && ${resizeLoopNotice}.test(String(e.message))) return; fail(e.error || e.message); });
  window.addEventListener("unhandledrejection", (e) => fail(e.reason));
  const dialog = (form, button) => String((button && button.getAttribute("formmethod")) || (form && form.getAttribute && form.getAttribute("method"))).toLowerCase() === "dialog";
  window.addEventListener("submit", (e) => { if (!dialog(e.target, e.submitter)) e.preventDefault(); }, true);
  const submit = HTMLFormElement.prototype.submit;
  HTMLFormElement.prototype.submit = function () { if (dialog(this)) submit.call(this); };
  window.addEventListener("message", (e) => {
    if (port || e.source !== window.parent || !e.ports || !e.ports[0] || !e.data || e.data.type !== "rhythm:init") return;
    port = e.ports[0];
    port.onmessage = (m) => {
      if (m.data && m.data.type === "data") {
        if (m.data.scroll !== undefined && !following) { following = true; goal = Number(m.data.scroll) || 0; }
        last = m.data.payload;
        deliver();
      }
      else if (m.data && m.data.type === "written" && asks.has(m.data.id)) { asks.get(m.data.id)(m.data.answer); asks.delete(m.data.id); }
      else if (m.data && m.data.type === "tilt" && m.data.tilt && typeof m.data.tilt === "object") for (const fn of tilts) run(fn, { ...m.data.tilt });
      else if (m.data && m.data.type === "snapshot" && Number.isInteger(m.data.id) && typeof m.data.scale === "number" && m.data.scale > 0 && m.data.scale <= 4) snapshot(m.data);
    };
    if (tilts.length) send({ type: "tilt", ask: true });
  });
})();`;

// The wrapper around it: no network and no frame navigation at all. It hands
// the app's channel to the page once, when both are ready. The page, written
// in place, inherits this policy on top of its own, so it allows the page's
// in-document images and the app's fonts too.
export const wrapperPolicy = [
  "default-src 'none'",
  "script-src 'unsafe-inline'",
  "style-src 'unsafe-inline'",
  "img-src data: blob:",
  "font-src data:",
  "media-src data: blob:",
  "frame-src 'none'",
  "child-src 'none'",
  "form-action 'none'",
  "base-uri 'none'",
  "webrtc 'block'",
].join("; ");
const relay = (page: string, title: string) => `(() => {
  const inner = document.createElement("iframe");
  inner.setAttribute("sandbox", "allow-scripts allow-forms");
  inner.setAttribute("referrerpolicy", "no-referrer");
  inner.setAttribute("allow", "");
  inner.setAttribute("title", ${script(title)});
  inner.srcdoc = ${script(page)};
  let loaded = false, port = null, sent = false;
  const hand = () => {
    if (sent || !loaded || !port) return;
    sent = true;
    inner.contentWindow.postMessage({ type: "rhythm:init" }, "*", [port]);
  };
  inner.addEventListener("load", () => { if (!loaded) { loaded = true; hand(); } });
  window.addEventListener("message", (e) => {
    if (port || e.source !== window.parent || !e.ports || !e.ports[0] || !e.data || e.data.type !== "rhythm:init") return;
    port = e.ports[0];
    hand();
  });
  document.body.append(inner);
})();`;
// A string as a script literal that can't close the script element around it.
const script = (text: string) =>
  JSON.stringify(text)
    .replace(/</g, "\\u003c")
    .replace(/\u2028/g, "\\u2028")
    .replace(/\u2029/g, "\\u2029");

// Where a page draws: the whole dashboard, or its card on the ambient screen,
// compact in a corner or tall in the main slot.
export type DashboardMode = "full" | "card";
export type CardShape = "compact" | "tall" | "launcher";

// The document the app's iframe holds: the wrapper, carrying the page's own.
export function sandboxDocument(
  html: string,
  title: string,
  fonts: { body?: string; display?: string } = {},
  mode: DashboardMode = "full",
  shape: CardShape = "compact",
) {
  return (
    "<!doctype html><html><head>" +
    `<meta http-equiv="Content-Security-Policy" content="${wrapperPolicy}">` +
    '<meta charset="utf-8"><meta name="color-scheme" content="dark">' +
    "<style>html,body{margin:0;height:100%;overflow:hidden;background:transparent}" +
    "iframe{display:block;width:100%;height:100%;border:0;color-scheme:dark}</style>" +
    `</head><body><script>${relay(frameDocument(html, fonts, mode, shape), title)}</script></body></html>`
  );
}

export function frameDocument(
  html: string,
  fonts: { body?: string; display?: string } = {},
  mode: DashboardMode = "full",
  shape: CardShape = "compact",
) {
  const card = mode === "card" ? ` data-shape="${shape}"` : "";
  return (
    `<!doctype html><html data-mode="${mode}"${card}><head>` +
    `<meta http-equiv="Content-Security-Policy" content="${framePolicy}">` +
    '<meta charset="utf-8"><meta name="color-scheme" content="dark">' +
    '<meta name="viewport" content="width=device-width, initial-scale=1">' +
    `<style>${starter(fonts)}</style><script>${bridge}</script>` +
    `</head><body>${html}</body></html>`
  );
}
