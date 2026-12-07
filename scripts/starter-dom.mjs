// A small document for the starter pages' tests (scripts/starter-pages.test.mjs): enough of the DOM the packaged pages
// use (elements, text, attributes, classes, data-*, simple selectors, events, a select's value, Option, markup read and
// written as innerHTML, boxes with no size unless a test says them, since nothing is laid out, a canvas whose 2D context records what is drawn,
// and Element.animate finishing on the test's clock), a page loaded as the starter saves it (starter-page.mjs: a view of
// Agent Team put into the shared core, its launcher marker, style.html, then the page),
// the app's rhythm bridge as a stand-in that records every write and the page's asks for tilt, timers and animation
// frames the test advances by hand, and ResizeObservers called when the test says the page resized. It runs nothing from
// outside the page and opens nothing.
import { starterPage } from "./starter-page.mjs";

const VOID = new Set(["meta", "input", "br", "img", "link", "hr", "source"]);
const ENTITIES = { amp: "&", lt: "<", gt: ">", quot: '"', "#39": "'", nbsp: " " };
const decode = (s) => s.replace(/&(amp|lt|gt|quot|#39|nbsp);/g, (_, e) => ENTITIES[e]);
// Markup as a browser writes it back: text and attribute values escaped, every element but a void one closed.
const escape = (s, attr) => s.replace(attr ? /[&"]/g : /[&<>]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" })[c]);

class Node {
  constructor(document) {
    this.ownerDocument = document;
    this.childNodes = [];
    this.parentNode = null;
  }
  get parentElement() {
    return this.parentNode instanceof Element ? this.parentNode : null;
  }
  remove() {
    this.parentNode?.removeChild(this);
  }
  // In the document, through its parents.
  get isConnected() {
    let n = this;
    while (n.parentNode) n = n.parentNode;
    return n === this.ownerDocument.documentElement;
  }
}

class Text extends Node {
  constructor(document, data) {
    super(document);
    this.nodeType = 3;
    this.data = String(data);
  }
  get textContent() {
    return this.data;
  }
  set textContent(v) {
    this.data = String(v);
  }
}

class ClassList {
  constructor(el) {
    this.el = el;
  }
  #list() {
    return (this.el.getAttribute("class") || "").split(/\s+/).filter(Boolean);
  }
  #set(list) {
    this.el.setAttribute("class", list.join(" "));
  }
  contains(c) {
    return this.#list().includes(c);
  }
  add(...cs) {
    this.#set([...new Set([...this.#list(), ...cs])]);
  }
  remove(...cs) {
    this.#set(this.#list().filter((c) => !cs.includes(c)));
  }
  toggle(c, force) {
    const on = force === undefined ? !this.contains(c) : !!force;
    if (on) this.add(c);
    else this.remove(c);
    return on;
  }
}

// A selector of one compound part: tag, #id, .class and [attr] or [attr="value"], in any mix.
function matches(el, selector) {
  const parts = selector.match(/^([a-zA-Z][\w-]*)?((?:#[\w-]+|\.[\w-]+|\[[\w-]+(?:="[^"]*")?\])*)$/);
  if (!parts) throw new Error(`The test document takes simple selectors only: ${selector}`);
  if (parts[1] && el.localName !== parts[1].toLowerCase()) return false;
  for (const [, kind, name, value] of parts[2].matchAll(/([#.]|\[)([\w-]+)(?:="([^"]*)")?\]?/g)) {
    if (kind === "#" && el.getAttribute("id") !== name) return false;
    if (kind === "." && !el.classList.contains(name)) return false;
    if (kind === "[" && (!el.hasAttribute(name) || (value !== undefined && el.getAttribute(name) !== value))) return false;
  }
  return true;
}

// A list of elements as a browser gives it (an element's children, a select's options, what querySelectorAll finds): its
// length, each by its index, item() and an iterator, and forEach for what querySelectorAll finds. Never an array: a page
// line that calls an array method on one throws in a browser, so it must throw here.
function collection(nodes, each = false) {
  const list = { length: nodes.length, item: (i) => nodes[i] ?? null, [Symbol.iterator]: () => nodes[Symbol.iterator]() };
  nodes.forEach((n, i) => {
    list[i] = n;
  });
  if (each) list.forEach = (fn, self) => nodes.forEach((n, i) => fn.call(self, n, i, list));
  return list;
}

// A canvas's 2D context as a browser gives one, drawing nothing: it counts each call (counts) and keeps the first calls'
// names (calls); its styles are plain properties.
class Context2D {
  constructor(canvas) {
    this.canvas = canvas;
    this.calls = [];
    this.counts = {};
    this.globalAlpha = 1;
    this.fillStyle = this.strokeStyle = this.shadowColor = "#000";
    this.lineWidth = 1;
    this.shadowBlur = 0;
  }
  createLinearGradient() {
    return { addColorStop() {} };
  }
  createRadialGradient() {
    return { addColorStop() {} };
  }
}
for (const m of ["setTransform", "resetTransform", "clearRect", "fillRect", "strokeRect", "save", "restore", "beginPath", "closePath", "moveTo", "lineTo", "arc",
  "ellipse", "rect", "roundRect", "clip", "fill", "stroke", "translate", "scale", "rotate", "drawImage", "fillText", "quadraticCurveTo", "bezierCurveTo"])
  Context2D.prototype[m] = function () {
    this.counts[m] = (this.counts[m] || 0) + 1;
    if (this.calls.length < 5000) this.calls.push(m);
  };

class Element extends Node {
  constructor(document, tag, ns = null) {
    super(document);
    this.nodeType = 1;
    this.localName = ns ? tag : tag.toLowerCase();
    this.tagName = this.localName.toUpperCase();
    this.namespaceURI = ns;
    this.attrs = new Map();
    this.listeners = {};
    this.style = { setProperty(k, v) { this[k] = String(v); }, getPropertyValue(k) { return this[k] ?? ""; }, removeProperty(k) { delete this[k]; } };
    this.classList = new ClassList(this);
    this.disabled = false;
    this.selectionStart = this.selectionEnd = 0;
    this.dataset = new Proxy({}, {
      get: (_, k) => (typeof k === "string" ? this.getAttribute("data-" + k.replace(/[A-Z]/g, (c) => "-" + c.toLowerCase())) ?? undefined : undefined),
      set: (_, k, v) => { this.setAttribute("data-" + String(k).replace(/[A-Z]/g, (c) => "-" + c.toLowerCase()), v); return true; },
    });
  }
  get children() {
    return collection(this.childNodes.filter((n) => n instanceof Element));
  }
  appendChild(n) {
    if (n.parentNode) n.parentNode.removeChild(n);
    n.parentNode = this;
    this.childNodes.push(n);
    return n;
  }
  removeChild(n) {
    const i = this.childNodes.indexOf(n);
    if (i >= 0) this.childNodes.splice(i, 1);
    n.parentNode = null;
    return n;
  }
  append(...nodes) {
    for (const n of nodes) this.appendChild(n instanceof Node ? n : new Text(this.ownerDocument, n));
  }
  replaceChildren(...nodes) {
    for (const c of this.childNodes) c.parentNode = null;
    this.childNodes = [];
    this.append(...nodes);
  }
  setAttribute(k, v) {
    this.attrs.set(k, String(v));
  }
  getAttribute(k) {
    return this.attrs.has(k) ? this.attrs.get(k) : null;
  }
  hasAttribute(k) {
    return this.attrs.has(k);
  }
  removeAttribute(k) {
    this.attrs.delete(k);
  }
  get id() {
    return this.getAttribute("id") || "";
  }
  set id(v) {
    this.setAttribute("id", v);
  }
  get className() {
    return this.getAttribute("class") || "";
  }
  set className(v) {
    this.setAttribute("class", v);
  }
  get hidden() {
    return this.hasAttribute("hidden");
  }
  set hidden(v) {
    if (v) this.setAttribute("hidden", "");
    else this.removeAttribute("hidden");
  }
  get textContent() {
    return this.childNodes.map((n) => n.textContent).join("");
  }
  set textContent(v) {
    this.replaceChildren(...(v === "" || v === null || v === undefined ? [] : [String(v)]));
  }
  // A select's value is its chosen option's; an option's is its own, else its text.
  get options() {
    return collection(this.descendants().filter((n) => n.localName === "option"));
  }
  get value() {
    if (this.localName === "select") {
      const o = [...this.options];
      return (o.find((x) => x.selected) || o[0])?.value ?? "";
    }
    if (this.localName === "option") return this._value ?? this.getAttribute("value") ?? this.textContent;
    return this._value ?? this.getAttribute("value") ?? "";
  }
  set value(v) {
    if (this.localName === "select") {
      for (const o of this.options) o.selected = o.value === String(v);
      return;
    }
    this._value = String(v);
  }
  descendants() {
    const out = [];
    const walk = (n) => {
      for (const c of n.children) {
        out.push(c);
        walk(c);
      }
    };
    walk(this);
    return out;
  }
  querySelectorAll(selector) {
    return collection(this.descendants().filter((n) => matches(n, selector)), true);
  }
  querySelector(selector) {
    return this.querySelectorAll(selector)[0] ?? null;
  }
  closest(selector) {
    for (let n = this; n instanceof Element; n = n.parentNode) if (matches(n, selector)) return n;
    return null;
  }
  contains(node) {
    for (let n = node; n; n = n.parentNode) if (n === this) return true;
    return false;
  }
  // Markup in and out: written markup is parsed into this element (SVG inside an SVG element), as a browser parses it.
  get innerHTML() {
    return this.childNodes.map((n) => (n instanceof Element ? n.outerHTML : escape(n.data))).join("");
  }
  set innerHTML(html) {
    this.replaceChildren();
    parse(this.ownerDocument, String(html), this);
  }
  get outerHTML() {
    const attrs = [...this.attrs].map(([k, v]) => ` ${k}="${escape(v, true)}"`).join("");
    return VOID.has(this.localName) && !this.namespaceURI ? `<${this.localName}${attrs}>` : `<${this.localName}${attrs}>${this.innerHTML}</${this.localName}>`;
  }
  // Nothing is laid out: every box is empty, at the top left, as a browser gives one for an element it doesn't show; a test
  // that needs boxes says them (document.boxOf: an element's {x, y, width, height}, or nothing).
  getBoundingClientRect() {
    const { x, y, width, height } = this.ownerDocument.boxOf?.(this) || { x: 0, y: 0, width: 0, height: 0 };
    return { x, y, left: x, top: y, right: x + width, bottom: y + height, width, height };
  }
  // The document keeps which element has which pointer.
  setPointerCapture(id) {
    this.ownerDocument.captured = [this, id];
  }
  // Nothing scrolls: the document keeps the element last brought into view.
  scrollIntoView() {
    this.ownerDocument.scrolledTo = this;
  }
  addEventListener(type, fn) {
    (this.listeners[type] ||= []).push(fn);
  }
  dispatch(type, extra = {}) {
    const event = { type, target: this, defaultPrevented: false, preventDefault() { this.defaultPrevented = true; }, ...extra };
    for (const fn of [...(this.listeners[type] || [])]) fn.call(this, event);
    this["on" + type]?.call(this, event);
    return event;
  }
  // A person's click: nothing on a disabled control; a submit button submits its form.
  click() {
    if (this.disabled) return;
    this.dispatch("click");
    if (this.localName === "button" && this.type === "submit") this.closest("form")?.dispatch("submit");
  }
  focus() {
    this.ownerDocument.activeElement = this;
  }
  select() {}
  setSelectionRange(a, b) {
    this.selectionStart = a;
    this.selectionEnd = b;
  }
  get clientWidth() {
    return this.ownerDocument.width;
  }
  get clientHeight() {
    return 600;
  }
  // A canvas has a 2D context (the same one each time) and an empty picture; nothing else has a context.
  getContext(type) {
    return this.localName === "canvas" && type === "2d" ? (this.context2d ||= new Context2D(this)) : null;
  }
  toDataURL() {
    return "data:image/png;base64,";
  }
  // An animation that runs for its duration on the test's clock (tick()) and then finishes, as Element.animate does.
  animate(keyframes, options = {}) {
    const ms = typeof options === "number" ? options : options.duration || 0, doc = this.ownerDocument;
    let done;
    const finished = new Promise((r) => (done = r));
    const a = {
      playState: "running", finished, keyframes,
      effect: { getComputedTiming: () => ({ progress: a.playState === "finished" ? 1 : 0 }), getTiming: () => ({ duration: ms }) },
      cancel() { a.playState = "idle"; },
      finish() { a.playState = "finished"; done(a); },
    };
    doc.animated = (doc.animated || 0) + 1;
    (doc.setTimeout || ((fn) => fn()))(() => { if (a.playState === "running") a.finish(); }, ms);
    return a;
  }
}

class Document {
  constructor(width) {
    this.width = width;
    this.documentElement = new Element(this, "html");
    this.head = new Element(this, "head");
    this.body = new Element(this, "body");
    this.documentElement.append(this.head, this.body);
    this.activeElement = this.body;
    this.hidden = false;
    this.listeners = {};
  }
  createElement(tag) {
    return new Element(this, tag);
  }
  createElementNS(ns, tag) {
    return new Element(this, tag, ns);
  }
  createTextNode(text) {
    return new Text(this, text);
  }
  querySelector(s) {
    return this.documentElement.querySelector(s);
  }
  querySelectorAll(s) {
    return this.documentElement.querySelectorAll(s);
  }
  getElementById(id) {
    return this.querySelector("#" + id);
  }
  addEventListener(type, fn) {
    (this.listeners[type] ||= []).push(fn);
  }
  // An event heard by the document's own listeners (a key pressed anywhere on the page), aimed at the focused element.
  dispatch(type, extra = {}) {
    const event = { type, target: this.activeElement, defaultPrevented: false, preventDefault() { this.defaultPrevented = true; }, ...extra };
    for (const fn of [...(this.listeners[type] || [])]) fn.call(this, event);
    return event;
  }
}

// Markup into the body, or into an element (style and script blocks are kept aside: the scripts run, the styles are
// returned as text).
function parse(document, html, root = document.body) {
  const scripts = [], styles = [];
  const stack = [root];
  const re = /<!--[\s\S]*?-->|<(script|style)\b[^>]*>([\s\S]*?)<\/\1\s*>|<\/([a-zA-Z][\w-]*)\s*>|<([a-zA-Z][\w-]*)((?:[^>"']|"[^"]*"|'[^']*')*)>|([^<]+)/g;
  for (const m of html.matchAll(re)) {
    const top = stack[stack.length - 1];
    if (m[1] === "script") scripts.push(m[2]);
    else if (m[1] === "style") styles.push(m[2]);
    else if (m[3]) {
      const i = stack.map((e) => e.localName.toLowerCase()).lastIndexOf(m[3].toLowerCase());
      if (i > 0) stack.length = i;
    } else if (m[4]) {
      const el = m[4].toLowerCase() === "svg" || top.namespaceURI ? document.createElementNS("http://www.w3.org/2000/svg", m[4]) : document.createElement(m[4]);
      for (const [, k, a, b, c] of m[5].matchAll(/([^\s=/]+)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+)))?/g))
        el.setAttribute(k, decode(a ?? b ?? c ?? ""));
      if (el.localName === "meta" && el.getAttribute("name")) document.head.append(el);
      else top.append(el);
      if (!VOID.has(el.localName) && !/\/\s*$/.test(m[5])) stack.push(el);
    } else if (m[6] && m[6].trim()) top.append(document.createTextNode(decode(m[6])));
  }
  return { scripts, styles };
}

// A starter page as the starter saves it, in a document `width` wide (which answers the page's width queries): the app's
// bridge records each write and answers it with `reply(name, change)`; timers and animation frames (every 16 ms) wait
// for tick(); the light or dark appearance
// is asked for by `light`, and reduced motion always, unless `motion` (the page's still() then keeps the sky and the
// tower from animating, as reduced motion asks); `pointer` is the pointer matchMedia reports ("coarse", a phone's, by
// default); `patch` changes the page's source first; `tilt: false` is an app whose bridge has no tilt, `keep: false` one
// whose bridge keeps nothing for the page (rhythm.keep, rhythm.place).
export function load(page, { width = 900, light = false, card = false, motion = false, pointer = "coarse", reply, patch, tilt = true, keep = true } = {}) {
  const document = new Document(width);
  if (card) document.documentElement.dataset.mode = "card";
  const html = starterPage(page, patch);
  const { scripts, styles } = parse(document, html);
  let now = 0, seq = 0;
  const timers = [];
  const setTimeout = (fn, ms = 0) => { const id = ++seq; timers.push({ id, at: now + ms, fn }); return id; };
  const clearTimeout = (id) => { const t = timers.find((x) => x.id === id); if (t) t.fn = null; };
  document.setTimeout = setTimeout;
  const writes = [], opened = [], tilts = [], switched = [], kept = [], places = [];
  let onData = null;
  const rhythm = {
    onData: (fn) => { onData = fn; },
    write: async (name, change) => {
      writes.push({ name, change: structuredClone(change) });
      return (reply && (await reply(name, change))) || { ok: true, summary: "Done", action: { state: "confirmed" } };
    },
    // A star opened, with the focus the page named on the dashboard it opens when it named one.
    openStar: (id, focus) => opened.push(focus === undefined ? ["star", id] : ["star", id, focus]),
    openLink: (url) => opened.push(["link", url]),
    ...(tilt ? { onTilt: (fn) => tilts.push(fn), setTilt: (on) => switched.push(on) } : {}),
    // What the page asks the app to keep on this device, and where it says the person is, each as the app stores it (JSON).
    ...(keep ? { keep: (value) => kept.push(JSON.parse(JSON.stringify(value))), place: (value) => places.push(JSON.parse(JSON.stringify(value))) } : {}),
  };
  // The page's ResizeObservers, each called only when the test says the elements it watches resized (resized()), as a
  // browser calls one after laying the page out.
  const observers = [];
  class ResizeObserver {
    constructor(fn) { this.fn = fn; this.watched = []; observers.push(this); }
    observe(el) { this.watched.push(el); }
    unobserve(el) { this.watched = this.watched.filter((e) => e !== el); }
    disconnect() { this.watched = []; }
  }
  // The page scrolls only where it says: scrollTo moves scrollX and scrollY, which a test may set as a person's scrolling.
  const window = {
    document, rhythm, addEventListener() {}, devicePixelRatio: 1, innerWidth: width, innerHeight: 800, ResizeObserver,
    requestAnimationFrame: (fn) => setTimeout(() => fn(now), 16), cancelAnimationFrame: (id) => clearTimeout(id),
    scrollX: 0, scrollY: 0, scrollTo(x, y) { this.scrollX = x; this.scrollY = y; },
  };
  // A width query is answered for the document's own width, as a page's own frame answers it.
  const fits = (q) => [...q.matchAll(/\((min|max)-width:\s*([\d.]+)px\)/g)].every(([, k, n]) => (k === "min" ? width >= Number(n) : width <= Number(n)));
  const matchMedia = (q) => ({ matches: q.includes("reduced-motion") ? !motion : q.includes("prefers-color-scheme: light") ? light
    : q.includes("pointer:") ? q.includes(pointer) : /-width:/.test(q) ? fits(q) : false });
  const navigator = { clipboard: { writeText: async () => {} } };
  class Option extends Element {
    constructor(text = "", value) {
      super(document, "option");
      if (text) this.append(String(text));
      if (value !== undefined) this.value = value;
    }
  }
  const run = new Function("window", "document", "rhythm", "setTimeout", "clearTimeout", "matchMedia", "navigator", "Option", "innerWidth", "innerHeight",
    "devicePixelRatio", "ResizeObserver", scripts.join("\n;\n"));
  run(window, document, rhythm, setTimeout, clearTimeout, matchMedia, navigator, Option, width, 800, 1, ResizeObserver);
  const settle = () => new Promise((r) => setImmediate(r));
  return {
    document, window, writes, opened, switched, kept, places, styles: styles.join("\n"),
    // How many times the page asked for tilt (rhythm.onTilt), and the app's tilt message to it, as the bridge hands it over.
    asked: () => tilts.length,
    async tilt(t) {
      for (const fn of tilts) fn({ ...t });
      await settle();
    },
    // The app hands the page its feeds (and, as the app does, the dashboard it is: {id, version, title}, the focus another
    // page named when it opened this one, how many focuses it has handed this page, what the page kept on this device, and on a
    // return, where the person was in it);
    // then every promise the page awaits settles.
    async data(feeds, { edits = true, mode = "page", dashboard, focus, focusAsked, kept, returning = false, place = null } = {}) {
      onData({
        feeds,
        edits,
        mode,
        asOf: new Date().toISOString(),
        shape: "page",
        ...(dashboard ? { dashboard } : {}),
        ...(focus !== undefined ? { focus } : {}),
        ...(focusAsked !== undefined ? { focusAsked } : {}),
        ...(kept !== undefined ? { kept } : {}),
        returning,
        place,
      });
      await settle();
    },
    // The page's clock moves on by `ms`: each timer runs at its own time, in order (so a frame asks for the next one 16 ms
    // later, as a browser's do), and what it awaits settles.
    async tick(ms) {
      const end = now + ms;
      for (let due; (due = timers.filter((t) => t.fn && t.at <= end).sort((a, b) => a.at - b.at || a.id - b.id)[0]); ) {
        const fn = due.fn;
        due.fn = null;
        now = Math.max(now, due.at);
        fn();
        await settle();
        if (timers.length > 500) timers.splice(0, timers.length, ...timers.filter((t) => t.fn));
      }
      now = end;
      await settle();
    },
    // The timers and animation frames still to come.
    pending: () => timers.filter((t) => t.fn).length,
    // The page's elements resized: each ResizeObserver that watches one is called, with an entry for each, as a browser
    // calls it after a layout. Answers how many were called.
    resized() {
      let called = 0;
      for (const o of observers) if (o.watched.length) { called++; o.fn(o.watched.map((target) => ({ target })), o); }
      return called;
    },
    settle,
    $: (s) => document.querySelector(s),
    $$: (s) => [...document.querySelectorAll(s)],
    // Every visible word under an element, spaces between.
    words: (el) => (el ? el.descendants().length || el.textContent ? el.textContent.replace(/\s+/g, " ").trim() : "" : ""),
  };
}

// The buttons (and links drawn as buttons) under `root` whose words are `label`.
export const buttons = (root, label) => [...root.querySelectorAll("button")].filter((b) => b.textContent.trim() === label);
