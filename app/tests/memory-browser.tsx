// Vite dev-only harness for SB-P6-02: the memory screens in a real browser at whatever size it is given, over the contract's fictional
// fixtures, with no engine and nothing sent anywhere; not an entry point in the production build. /tests/memory-browser.html shows the
// Memories view; ?screen=home the Home card; ?screen=capture the page a bookmark opens. ?long=1 puts one long unbroken word in every
// row. ?sample=1 puts a made-up install's memories in the list (memorySample.ts; &levels=0 with memory scopes off) and ?bar=48 stands
// for the phone's bar (its height in px as --phone-bar), both for pictures and measurements. ?audit=1 walks every section, each memory
// in the list and what a phone unfolds in place, and writes what it measured into <pre id="audit">: anything wider than its column, any
// control under a finger's size and any field that would make a phone zoom. jsdom has no layout, so this is what checks those.
import { createRoot } from "react-dom/client";
import Explorer from "../src/Explorer";
import MemoriesPlace from "../src/MemoriesPlace";
import PageCapture from "../src/PageCapture";
import { ResurfaceCard } from "../src/ResurfaceCard";
import { emptyGraph } from "../src/liveGraph";
import { cleanMemoryAnswer } from "../src/memories";
import type { MemoryClient, MemoryReply } from "../src/memories";
import { phoneRule } from "../src/openPlaces";
import type { KnowledgeController } from "../src/useKnowledge";
import { sampleClient } from "./memorySample";
import "../src/index.css";
import "../src/App.css";

const params = new URLSearchParams(location.search);
const long = params.has("long");
if (params.has("bar"))
  document.documentElement.style.setProperty(
    "--phone-bar",
    `${Number(params.get("bar"))}px`,
  );
const fixtures = import.meta.glob(
  "../../contracts/fixtures/app_memories.*.json",
  {
    eager: true,
    import: "default",
  },
) as Record<string, Record<string, unknown>>;
const word = `DEMO:${"unbrokenword".repeat(16)}`;
// Each text a row shows gains the long word when asked for.
const stretched = (v: unknown): unknown => {
  if (Array.isArray(v)) return v.map(stretched);
  if (v && typeof v === "object")
    return Object.fromEntries(
      Object.entries(v).map(([k, x]) => [
        k,
        typeof x === "string" &&
        ["preview", "content", "title", "summary"].includes(k)
          ? `${x} ${word}`
          : stretched(x),
      ]),
    );
  return v;
};
const fixture = (name: string) => {
  const found =
    fixtures[`../../contracts/fixtures/app_memories.${name}.example.json`];
  return (long ? stretched(found) : found) as
    Record<string, unknown> | undefined;
};
// Every answer rebuilt from the contract, as the facade does.
const contract: MemoryClient = {
  available: async () => true,
  sharing: async () => false,
  call: (async (request: Record<string, unknown>) => {
    const op = String(request.op);
    const read = fixture(op === "get" ? "held" : op);
    const clean = read && cleanMemoryAnswer(op, read);
    return {
      available: true,
      ...(clean ?? {
        ok: false,
        code: "unavailable",
        reason: "Not in this harness.",
      }),
    } as MemoryReply<never>;
  }) as MemoryClient["call"],
};
const client = params.has("sample")
  ? sampleClient({
      levels: params.get("levels") !== "0",
      rest: (request) => contract.call<never>(request),
    }).client
  : contract;

const page = emptyGraph();
const knowledge = {
  page,
  accept: () => {},
  pins: [],
  togglePin: () => {},
  busy: false,
  error: null,
  refresh: async () => {},
  discoverMore: async () => {},
  lastRefresh: null,
  epoch: 0,
  session: {
    initial: page,
    refresh: async () => page,
    retrieve: async () => ({ ...page, cursors: {} }),
    memories: client,
  },
} as unknown as KnowledgeController;

const screenName = params.get("screen") ?? "view";
createRoot(document.getElementById("root")!).render(
  screenName === "home" ? (
    <main
      style={{ display: "flex", flexDirection: "column", height: "100svh" }}
    >
      <ResurfaceCard client={client} resting={false} />
    </main>
  ) : screenName === "capture" ? (
    <PageCapture
      client={client}
      page={{
        title: "DEMO: the Wendle rota",
        url: "https://example.invalid/wendle",
        text: "DEMO: the Wendle rota changes on Tuesdays.",
        cut: false,
      }}
    />
  ) : matchMedia(phoneRule).matches ? (
    // As a phone has it: a place of its own.
    <MemoriesPlace client={client} onClose={() => {}} />
  ) : (
    <div style={{ position: "fixed", inset: 0 }}>
      <Explorer
        selected={null}
        onSelect={() => {}}
        close={() => {}}
        paused
        state="ready"
        knowledge={knowledge}
      />
    </div>
  ),
);

const settle = (ms = 250) => new Promise((go) => setTimeout(go, ms));
const named = (el: Element) =>
  (el.getAttribute("aria-label") ?? el.textContent ?? "").trim().slice(0, 40) ||
  el.tagName.toLowerCase();
const inSight = (el: Element) => {
  const at = el.getBoundingClientRect();
  return at.width > 0 && at.height > 0;
};
function measure(scope: Element) {
  const phone = innerWidth <= 760 || innerHeight <= 500;
  const box = scope.getBoundingClientRect();
  const wide = [...scope.querySelectorAll("*")].flatMap((el) => {
    // The strip scrolls across, edge to edge, and a field's own contents are meant to run on.
    if (
      el.closest(
        ".memory-strip, .memory-tabs, .back-link, textarea, select, svg",
      )
    )
      return [];
    const at = el.getBoundingClientRect();
    return at.width && (at.right > box.right + 1 || at.left < box.left - 1)
      ? [`${el.className || el.tagName} ${Math.round(at.right - box.right)}px`]
      : [];
  });
  const controls = [
    ...scope.querySelectorAll("button, a, input, select, textarea, summary"),
  ].filter(inSight);
  return {
    wide: wide.slice(0, 4),
    scrollsAcross: scope.scrollWidth > scope.clientWidth + 1,
    small: phone
      ? controls.flatMap((el) => {
          const checkbox = (el as HTMLInputElement).type === "checkbox";
          // A box is tapped by the label round it.
          const target = (checkbox && el.closest("label")) || el;
          const at = target.getBoundingClientRect();
          return at.height < 43.5 || at.width < 43.5
            ? [`${named(el)}: ${Math.round(at.width)}x${Math.round(at.height)}`]
            : [];
        })
      : [],
    zooms: phone
      ? controls.flatMap((el) =>
          el.matches("input:not([type=checkbox]), select, textarea") &&
          parseFloat(getComputedStyle(el).fontSize) < 16
            ? [`${el.id || named(el)}: ${getComputedStyle(el).fontSize}`]
            : [],
        )
      : [],
  };
}
async function audit() {
  await settle(1500);
  const report: Record<string, unknown> = {
    size: [innerWidth, innerHeight],
    page: document.documentElement.scrollWidth > innerWidth + 1,
  };
  if (screenName !== "view") {
    await settle();
    report[screenName] = measure(document.body);
  } else {
    // On a desktop from the explorer's dock; a phone's is open already.
    [...document.querySelectorAll("button")]
      .find((b) => b.getAttribute("aria-label") === "Memories")
      ?.click();
    await settle();
    const view = document.querySelector(".memory-view")!;
    const strip = () =>
      [
        ...view.querySelectorAll<HTMLButtonElement>(".memory-tabs button"),
      ].filter((b) => b.closest("[role=toolbar]"));
    // A phone's lines that unfold in place: measured unfolded, with where focus went and where it came back to.
    const unfold = async (selector: string, at: string) => {
      const line = view.querySelector<HTMLButtonElement>(selector);
      if (!line || line.getAttribute("aria-expanded") !== "false") return;
      line.focus();
      line.click();
      await settle();
      report[`${at} > ${named(line)}`] = {
        ...measure(view),
        focus: named(document.activeElement!),
      };
    };
    const refold = async () => {
      for (const line of view.querySelectorAll<HTMLButtonElement>(
        '[aria-controls^="memory-"][aria-expanded="true"]',
      )) {
        line.click();
        await settle();
      }
    };
    for (const name of strip().map((b) => b.textContent!.trim())) {
      strip()
        .find((b) => b.textContent!.trim() === name)!
        .click();
      await settle();
      const body = view.querySelector(".memory-body")!;
      report[name] = measure(view);
      // Each question or form this section can open: as tall as the rest, and focus in and back out.
      for (const trigger of [...body.querySelectorAll("button")].filter((b) =>
        b.textContent!.trim().endsWith("…"),
      )) {
        const said = trigger.textContent!.trim();
        // A row's words may end so too; only a question's button is one here.
        if (!trigger.isConnected || trigger.closest(".memory-listed")) continue;
        trigger.focus();
        trigger.click();
        await settle();
        const asked = `${name} > ${said}`;
        report[asked] = {
          ...measure(view),
          focus: named(document.activeElement!),
        };
        document.activeElement!.dispatchEvent(
          new KeyboardEvent("keydown", { key: "Escape", bubbles: true }),
        );
        await settle();
        const back = named(document.activeElement!);
        if (back !== said) report[`${asked} back at`] = back;
      }
    }
    strip()[0].click();
    await settle();
    await unfold(".memory-filter-open", "Recent");
    await refold();
    await unfold(".memory-save-open", "Recent");
    await refold();
    const rows = () => [
      ...view.querySelectorAll<HTMLButtonElement>(".memory-listed > button"),
    ];
    for (let n = 0; n < rows().length; n++) {
      const words = named(rows()[n]);
      rows()[n].click();
      await settle();
      report[`opened ${words}`] = measure(view);
      await unfold(
        '.memory-foot-steps > [aria-controls^="memory-more"]',
        `opened ${words}`,
      );
      // Each step it offers, in place of what offered it, and what History and Links show under them.
      const offered = () => [
        ...view.querySelectorAll<HTMLButtonElement>(
          '[role=group][aria-label="More for this memory"] > button, [role=group][aria-label="This memory"] > button, .memory-held > button, .memory-ticket-row button',
        ),
      ];
      for (const said of offered().map((b) => b.textContent!.trim())) {
        const opens = /…$|^(Edit|Add a|Close$|History|Links)/.test(said);
        const trigger = offered().find((b) => b.textContent!.trim() === said);
        if (!opens || !trigger) continue;
        trigger.focus();
        trigger.click();
        await settle();
        const at = `opened ${words} > ${said}`;
        report[at] = {
          ...measure(view),
          focus: named(document.activeElement!),
        };
        if (said === "Links") {
          [...view.querySelectorAll("button")]
            .find((b) => b.textContent!.trim() === "Link it to another memory…")
            ?.click();
          await settle();
          report[`${at} > Link it`] = measure(view);
        }
        if (said === "History") {
          [...view.querySelectorAll(".memory-history button")]
            .find((b): b is HTMLButtonElement => b.textContent === "Read")
            ?.click();
          await settle();
          report[`${at} > Read`] = measure(view);
        }
        if (trigger.isConnected && trigger.getAttribute("aria-expanded"))
          trigger.click();
        else {
          // A ticket's own question is let go by its Cancel: Escape there is the view's, which folds More.
          const cancel = [
            ...view.querySelectorAll<HTMLButtonElement>("form button"),
          ].find((b) => said === "Close" && b.textContent === "Cancel");
          if (cancel) cancel.click();
          else
            document.activeElement!.dispatchEvent(
              new KeyboardEvent("keydown", { key: "Escape", bubbles: true }),
            );
          await settle();
          const back = named(document.activeElement!);
          if (back !== said) report[`${at} back at`] = back;
        }
        await settle();
      }
      view.querySelector<HTMLButtonElement>(".back-link")!.click();
      await settle();
    }
    report.heights = {
      reader: Math.round(view.getBoundingClientRect().height),
      body: Math.round(
        view.querySelector(".memory-body")!.getBoundingClientRect().height,
      ),
    };
  }
  const out = document.createElement("pre");
  out.id = "audit";
  out.textContent = JSON.stringify(report);
  document.body.append(out);
}
if (params.has("audit")) void audit();
