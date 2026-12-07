import { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState } from "react";
import {
  Activity,
  ArrowLeft,
  ArrowRight,
  Brain,
  Crosshair,
  FileText,
  Folder,
  GitBranch,
  Hash,
  FilePlus,
  Image as ImageIcon,
  Info,
  Layers,
  Lightbulb,
  Pin,
  PinOff,
  Sparkle,
  Search,
  SlidersHorizontal,
  Sparkles,
  StickyNote,
  X,
  ExternalLink,
  LayoutDashboard,
  Download,
} from "lucide-react";
import type { LucideIcon } from "lucide-react";
import type { DemoState } from "./model";
import { filterNodes } from "./model";
import type { KnowledgeController } from "./useKnowledge";
import {
  graphWindow,
  rankNodes,
  clusterColor,
  sourceName,
  canonicalView,
  autoLinked,
  topicLinked,
  pluginLinked,
  similarLinked,
  shownLink,
  isFolder,
  isProjectStar,
  primaryGroup,
  viewLimit,
  skyLimit,
  linkLabel,
  replacedBy,
  replacements,
  workLabel,
  workOf,
  offSkyReason,
} from "./graphView";
import { Constellation } from "./Constellation";
import { useMapPartShown } from "./parts/mapParts";
import { DataView } from "./DataView";
import { displayTitle } from "./graph";

import {
  drivePreviewUrl,
  healthPanel,
  identityKey,
  isDataStar,
  isSavedRecord,
  memoryText,
  neighborhood,
  noteLinks,
  readable as servedStar,
  safeSourceUrl,
  starSource,
  tracePath,
} from "./knowledge";
import type { GraphEdge, GraphNode } from "./knowledge";
import type { GraphSession } from "./liveGraph";
import {
  dashboardIdOf,
  dashboardOf,
  dashboardStar as boardStar,
  drawsOn,
  isDashboardStar,
  markLeadsTo,
} from "./dashboards";
import type { DashboardSummary } from "./dashboards";
import { Markdown } from "./markdown";
import { originalPath, uploadAccept, uploadable } from "./documents";
import type { DocumentOriginal } from "./documents";
import DocumentView from "./DocumentView";
import { LockFile } from "./Vault";
import { useSignIn } from "./signInState";
import { ShowOn } from "./ShowOn";
import type { ShowOnScreens } from "./ShowOn";
import { DashboardSizeButton } from "./DashboardActions";
import { StarSheet, ViewSheet } from "./SkySheet";
import type { StarPart } from "./SkySheet";
import { starAbout } from "./starAbout";
import MemoryView, {
  nativeMemoryId,
  nativeProjectId,
  useMemoriesServed,
} from "./MemoryView";
import type { BriefTarget } from "./memoryScreen";
import { DismissedList } from "./Dismissals";
import { useKeptDismissals } from "./keptDismissals";
import type { DashboardScreen } from "./DashboardActions";
import type { DashboardParts } from "./DashboardView";
import { recallReason } from "./recall";
import type { Recalled, RecallResult } from "./recall";

// A dashboard's page, its frame and the app's fonts load only when one opens.
const DashboardView = lazy(() => import("./DashboardView"));
import "./Explorer.css";

// What a record is, in plain words, and the icon that marks it in lists.
const kinds: Record<string, [string, LucideIcon]> = {
  document: ["Document", FileText],
  memory: ["Memory", Brain],
  project: ["Project", Layers],
  theme: ["Topic", Hash],
  decision: ["Decision", Lightbulb],
  note: ["Note", StickyNote],
  record: ["File", ImageIcon],
};
const folder = (n: GraphNode) => isFolder(n) && !n.provenance.demo;
const kindName = (n: GraphNode) =>
  isDashboardStar(n)
    ? "Dashboard"
    : folder(n)
      ? "Folder"
      : isDataStar(n)
        ? "Readings"
        : (kinds[n.type]?.[0] ?? n.type);
function KindIcon({ node }: { node: GraphNode }) {
  const Icon = isDashboardStar(node)
    ? LayoutDashboard
    : folder(node)
      ? Folder
      : isProjectStar(node)
        ? Sparkle
        : isDataStar(node)
          ? Activity
          : (kinds[node.type]?.[1] ?? FileText);
  return (
    <Icon
      size={15}
      aria-hidden="true"
      className="kind-icon"
      style={{ color: clusterColor(primaryGroup(node)?.id) }}
    />
  );
}
// The combined search's stars in the search panel, best first, each saying why it was found
// and what matched, then what was found that has no star here yet (counted, never named), or
// that the search did not answer this time (the title matches still show).
function RecallList({
  answer,
  stars,
  onChoose,
}: {
  answer: Recalled | "failed";
  stars: { result: RecallResult; star: GraphNode }[];
  onChoose: (id: string) => void;
}) {
  if (answer === "failed")
    return (
      <p className="recall-status" role="status">
        Search by words and meaning is unavailable right now; the title matches
        are below.
      </p>
    );
  return (
    <section className="recall-results" aria-label="Found by words and meaning">
      <span className="eyebrow">BY WORDS AND MEANING</span>
      {answer.notices.map((n) => (
        <p key={n} className="recall-status" role="status">
          {n}
        </p>
      ))}
      {stars.length ? (
        <ul className="item-rows" aria-label="Found by words and meaning">
          {stars.map(({ result, star }) => (
            <li key={star.id}>
              <button className="row-main" onClick={() => onChoose(star.id)}>
                <KindIcon node={star} />
                <span className="row-title">{displayTitle(star.title)}</span>
                <small className="row-relation">
                  {recallReason(result.why)}
                </small>
              </button>
              {result.excerpt && (
                <p className="recall-excerpt">
                  {result.excerpt}
                  {result.truncated ? "…" : ""}
                </p>
              )}
            </li>
          ))}
        </ul>
      ) : (
        <p className="recall-status">
          Nothing on the map was found by words or meaning.
        </p>
      )}
      {answer.offMap > 0 && (
        <p className="recall-status">
          {answer.offMap === 1
            ? "1 more found has no star on the map yet."
            : `${answer.offMap} more found have no star on the map yet.`}
        </p>
      )}
    </section>
  );
}
// Search beyond the sky: the sky holds a bounded part of the map (the
// engine's overview, about 300 stars, and what was opened since), so a search also asks the
// engine's own, which reaches every star this person can read, a moment after the words stop
// changing. The engine accepts 1–200 characters.
const beyondPause = 300;
const beyondLongest = 200;
// One page of the engine's search (app_graph search: titles, then overviews, exact titles first,
// over every star the reader is served, RelationshipEngine.Searched), the stars the app may show.
// A read the app's server could not answer comes back empty with its issue
// (server/relationshipGraph.ts), so that is a failure here, never "nothing found".
async function searchPage(
  session: GraphSession,
  words: string,
  cursors: Record<string, string | null> | undefined,
  signal: AbortSignal,
) {
  const result = await session.retrieve("search", words, cursors, signal);
  const nodes = result.nodes.filter(servedStar);
  if (!nodes.length && result.issues.length) throw new Error("Unanswered");
  return { nodes, cursors: result.cursors };
}
const morePages = (cursors: Record<string, string | null>) =>
  Object.values(cursors).some(Boolean);
// Closest first, as the engine's search orders them: the title itself, then a title that starts
// with the words, then one that holds them, then the rest (a match in its overview), each group in
// the order given. Without words, the order given.
function closest<N extends { title: string }>(nodes: N[], words: string): N[] {
  const wanted = words.trim().toLowerCase();
  if (!wanted) return nodes;
  const rank = (n: N) => {
    const title = n.title.trim().toLowerCase();
    return title === wanted
      ? 0
      : title.startsWith(wanted)
        ? 1
        : title.includes(wanted)
          ? 2
          : 3;
  };
  return nodes
    .map((n, i) => ({ n, i, r: rank(n) }))
    .sort((a, b) => a.r - b.r || a.i - b.i)
    .map((x) => x.n);
}
// A link's type on screen: its plain words only while the engine serves the
// memories (SB-P4-11), so an install with every setting off reads as before.
const linkWordsFor = (type: string, words: boolean, fromSource = true) =>
  words ? linkLabel(type, fromSource) : type.replaceAll("_", " ");
// A membership link reads from the side you are on: a file's folder or a
// folder's file, a memory's project or a project's memory. Links Second Brain
// made itself say so, as do stars found alike in meaning and other suggestions.
// While the engine serves the memories (its memory.tools on, `words`), upstream's
// link types read in their plain words from the side you are on ("replaces",
// "replaced by"; SB-P4-11, linkLabel); otherwise, and Rhythm's own always, as
// before: the type with spaces for underscores.
const relationName = (e: GraphEdge, from: GraphNode, words: boolean) =>
  drawsOn(e)
    ? e.source === from.id
      ? "reads"
      : "dashboard"
    : e.type === "in_folder"
      ? e.source === from.id
        ? "folder"
        : "in this folder"
      : e.type === "in_project"
        ? e.source === from.id
          ? "project"
          : "in this project"
        : similarLinked(e)
          ? "similar in meaning"
          : `${linkWordsFor(e.type, words, e.source === from.id)}${autoLinked(e) ? " · auto" : e.verification !== "verified" ? " · suggested" : ""}`;
// What the explorer follows and draws outside Discover: every link nobody
// disputed, the unconfirmed ones dashed. Trace follows confirmed links only.
const linkable = (e: GraphEdge) => shownLink(e);
// A plugin's own link (SB-P4-13) names the plugin as the source's name reads.
const autoBy = (e: GraphEdge) =>
  topicLinked(e)
    ? "Linked automatically by topic"
    : pluginLinked(e)
      ? `Suggested by the ${sourceName(pluginLinked(e)!)} plugin`
      : "Linked automatically by Second Brain";
// A memory's truth on its star (SB-P4-11): a fact a newer memory replaced says
// it is no longer true and leads to what replaced it (or says that one is not
// on the map yet); the newer memory names what it replaced. Nothing for any
// other star, so a map without replaced facts reads as before.
function Truth({
  node,
  nodes,
  choose,
}: {
  node: GraphNode;
  nodes: GraphNode[];
  choose: (id: string) => void;
}) {
  const by = replacedBy(node);
  const newer = by ? nodes.find((n) => n.id === by) : undefined;
  const replaced = replacements(nodes).get(node.id) ?? [];
  if (!by && !replaced.length) return null;
  return (
    <div className="star-truth" role="note">
      {by && (
        <p className="caution replaced-note">
          No longer true: a newer memory replaced it. It stays on the map,
          faded, so you can see what changed.
        </p>
      )}
      {by &&
        (newer ? (
          <button className="secondary-action" onClick={() => choose(newer.id)}>
            Replaced by: {newer.title}{" "}
            <ArrowRight size={14} aria-hidden="true" />
          </button>
        ) : (
          <p className="quiet-note">What replaced it is not on the map yet.</p>
        ))}
      {replaced.map((old) => (
        <button
          key={old.id}
          className="secondary-action"
          onClick={() => choose(old.id)}
        >
          Replaces: {old.title} <ArrowRight size={14} aria-hidden="true" />
        </button>
      ))}
    </div>
  );
}
// How to look at the sky.
const skyModes = [
  ["focus", Crosshair, "Focus"],
  ["trace", GitBranch, "Trace"],
  ["discover", Sparkles, "Discover"],
] as const;
// The phone's sheet at rest is one line ("low"), so the stars have the screen;
// it opens with what there is to say about them, and can be pulled further up.
type Sheet = "low" | "peek" | "half" | "full";
// How far up the screen each reaches, as a share of it. One line is in pixels.
const sheetLine = 52;
const sheetHeights: Record<Exclude<Sheet, "low">, number> = {
  peek: 0.36,
  half: 0.6,
  full: 0.9,
};
const uprightPhone = "(max-width: 760px) and (min-height: 501px)";
const phoneWide = "(max-width: 760px)";
// Whether the sky is an upright phone's: its width and height say so, and it
// stays one while its search is typed in. In Rhythm OS the page ends where the
// keyboard begins, and is then too short to count as upright.
function usePhone() {
  const [phone, setPhone] = useState(
    () => window.matchMedia?.(uprightPhone).matches ?? false,
  );
  useEffect(() => {
    const upright = window.matchMedia?.(uprightPhone),
      narrow = window.matchMedia?.(phoneWide);
    if (!upright || !narrow) return;
    const update = () =>
      setPhone(
        (was) =>
          upright.matches ||
          (was &&
            narrow.matches &&
            !!document.activeElement?.matches(".explorer-dock input")),
      );
    // The keyboard folds a moment after the field loses focus.
    let keyboardTimer: number | undefined;
    const left = () => {
      window.clearTimeout(keyboardTimer);
      keyboardTimer = window.setTimeout(update, 500);
    };
    upright.addEventListener?.("change", update);
    narrow.addEventListener?.("change", update);
    window.addEventListener("focusout", left);
    return () => {
      upright.removeEventListener?.("change", update);
      narrow.removeEventListener?.("change", update);
      window.removeEventListener("focusout", left);
      window.clearTimeout(keyboardTimer);
    };
  }, []);
  return phone;
}
const panelNames = {
  glucose: "Glucose",
  training: "Training",
  recovery: "Recovery",
} as const;
type HealthPanel = keyof typeof panelNames;
// Stars lit together until one is chosen: an insight's trail, or a map part's.
export interface Trail {
  title: string;
  stars: { id: string; title: string }[];
  map?: boolean;
}

export default function Explorer({
  knowledge,
  selected: requestedSelected,
  onSelect,
  close,
  paused,
  state,
  onOpenPanel,
  trail: initialTrail,
  reader,
  onRebuild,
  request,
  onState,
  showOn,
  dashboardScreen,
  dashboardParts,
  behind = false,
  nativeReader = false,
  onOpenOriginal,
  automaticLinks = true,
  workItems = true,
  dashboards,
  keepStar,
  keepDashboard,
  onDashboard,
  onMemories,
}: {
  knowledge: KnowledgeController;
  selected: string | null;
  onSelect: (id: string | null) => void;
  close: () => void;
  paused: boolean;
  state: DemoState;
  // Opens a health tile's panel; a matching data star leads there.
  onOpenPanel?: (panel: HealthPanel) => void;
  // An insight's trail: its stars, lit and framed together until one is
  // chosen; clearing the choice comes back to them. A map part's Explore
  // lights its stars the same way (`map`).
  trail?: Trail | null;
  // A star to open in the reader straight away, as a corner card's dashboard.
  reader?: string | null;
  // Reads the map again and asks the engine to rebuild it (after a document is added).
  onRebuild?: () => void;
  // A command for this screen (LiveScreen.tsx), new each time its nonce is: a star in Focus,
  // clearing any search so its panel shows; a dashboard in the reader; or a search, filled in.
  // A dashboard's map part asks the same way for its stars, lit as a trail. The Memories view may be asked
  // for at one of the brief's lists (memories), and leaving that list goes back to Home (Home draws no brief
  // since 2026-11-09, D-257, so no screen asks this now), or as it opens by itself (memories: true). A search a
  // person asked to type themselves (typing) has the search field focused, its words kept.
  request?: {
    nonce: number;
    star?: string;
    reader?: string;
    search?: string;
    typing?: boolean;
    trail?: Trail;
    memories?: BriefTarget | true;
  } | null;
  // What the explorer shows now: its star, its reader and the active search.
  onState?: (state: {
    selected: string | null;
    reader: string | null;
    query: string;
  }) => void;
  // The other open screens, and showing a star on one of them.
  showOn?: ShowOnScreens;
  // A dashboard in the reader full screen, or as this screen's Home.
  dashboardScreen?: DashboardScreen;
  // A dashboard's native parts in the reader: its map, tiles and cards (App.tsx).
  dashboardParts?: DashboardParts;
  // A full screen covers the explorer: its keys are the full screen's.
  behind?: boolean;
  // Whether the sky draws the dashed links ("Automatic links on the sky", Sources & settings).
  // Off, the star in focus still draws all of its own, Discover (which reviews them) draws them
  // all, and the panel lists them whatever it says.
  nativeReader?: boolean;
  onOpenOriginal?: (id: string) => void;
  automaticLinks?: boolean;
  // Whether the sky draws work items' stars ("Work items on the sky", Sources & settings).
  workItems?: boolean;
  // Every saved dashboard (App.tsx useDashboards), so a search finds one the sky does not show:
  // the sky has one only beside a star it reads (withDashboards). And keeping on the sky, until
  // Home, a star or a dashboard a search found off it, once it is opened (App.tsx keptStar and
  // keptDashboard), so a refresh that brings back only the overview leaves it there. Without
  // keepDashboard a dashboard off the sky is not listed, since it could not be opened.
  dashboards?: DashboardSummary[];
  keepStar?: (id: string) => void;
  keepDashboard?: (id: string) => void;
  // A phone, where a dashboard and Memories are places of their own (App.tsx, "One place per thing on a phone"): both
  // open there, not over this sky, Memories at the memory or project chosen here.
  onDashboard?: (dashboard: string) => void;
  onMemories?: (at: { start: string | null; project: string | null }) => void;
}) {
  const { page, accept, session } = knowledge;
  // The Memories view (SB-P3-13, MemoryView.tsx): only while the engine serves it (its memory.tools on). It opens where
  // the reader does, at the native memory chosen on the map if there is one; a reader opened meanwhile sits over it.
  // While it is served, links read in their plain words too (SB-P4-11, relationName).
  const memoryClient = session?.memories;
  const memoriesServed = useMemoriesServed(memoryClient);
  const selected = page.nodes.some((n) => n.id === requestedSelected)
    ? requestedSelected
    : null;
  const [browseCount, setBrowseCount] = useState(50);
  // A dashboard’s map part in the reader rests this sky behind it, as Home’s
  // sky rests under the explorer (parts/mapParts.ts).
  const partShown = useMapPartShown();
  const [mode, setMode] = useState<"focus" | "trace" | "discover">("focus");
  const [depth, setDepth] = useState(1),
    [query, setQuery] = useState(""),
    [source, setSource] = useState("all"),
    [type, setType] = useState("all");
  const [target, setTarget] = useState(""),
    [explainId, setExplainId] = useState<string | null>(null),
    [documentId, setDocument] = useState<string | null>(reader ?? null);
  const setDocumentId = useCallback(
    (id: string | null) => {
      const dashboard = id && onDashboard ? dashboardIdOf(id) : null;
      if (dashboard) onDashboard!(dashboard);
      else setDocument(id);
    },
    [onDashboard],
  );
  // On phones the details are a sheet over the sky's foot. What it holds (`place`, below) says how
  // far it opens; `level` is how far it was then raised or lowered, for that place only.
  const phone = usePhone();
  const [level, setLevel] = useState<{ place: string; at: Sheet } | null>(null);
  // View unfolded in the sheet's place, where it holds the sky's controls, and the part of a
  // chosen star that is unfolded.
  const [viewOpen, setViewOpen] = useState(false);
  const [skyControls, setSkyControls] = useState<HTMLElement | null>(null);
  const [unfolded, setUnfolded] = useState<{
    star: string;
    part: StarPart;
  } | null>(null);
  const viewButton = useRef<HTMLButtonElement>(null),
    handle = useRef<HTMLButtonElement>(null),
    sheetTitle = useRef<HTMLHeadingElement>(null);
  const [searchOpen, setSearchOpen] = useState(false);
  // DashboardView mounts the gear beside the host navigation.
  const [actionSlot, setActionSlot] = useState<HTMLElement | null>(null);
  const searchInput = useRef<HTMLInputElement>(null),
    searchToggle = useRef<HTMLButtonElement>(null),
    readerHeading = useRef<HTMLHeadingElement>(null);
  // A pull on the sheet's grip: where it started and whether it moved.
  const pull = useRef<{
    id: number;
    y: number;
    h: number;
    moved: boolean;
  } | null>(null);
  const pulled = useRef(false);
  const [memory, setMemory] = useState<{
    id: string;
    status: "loading" | "ready" | "unavailable";
    text?: string;
    modifiedAt?: string | null;
    // A document added as a file: its original, which the reader shows instead of the text.
    original?: DocumentOriginal | null;
  } | null>(null);
  const knownIds = useMemo(
    () => new Set(page.nodes.map((n) => n.id)),
    [page.nodes],
  );
  const explain = page.edges.find(
    (e) =>
      e.id === explainId && knownIds.has(e.source) && knownIds.has(e.target),
  );
  const setExplain = (edge: GraphEdge | null) => setExplainId(edge?.id ?? null);
  const [busy, setBusy] = useState(false),
    [notice, setNotice] = useState(""),
    [failure, setFailure] = useState(false);
  const [cursors, setCursors] = useState<
    Record<string, Record<string, string | null>>
  >({});
  const [dismissed, setDismissed] = useState<string[]>([]);
  // Discover's Dismiss kept on the engine while it serves the memories (SB-P4-05, keptDismissals.ts):
  // a dismissed suggestion then stays off the map after a reload and a rebuild, and Discover lists
  // what was dismissed with a way to show it again. Otherwise null, and Dismiss is this screen's.
  const kept = useKeptDismissals(
    memoriesServed ? memoryClient : undefined,
    mode === "discover",
    () => void knowledge.refresh(),
  );
  const [searchPages, setSearchPages] = useState<
    Record<string, Record<string, string | null>>
  >({});
  // The combined search (SB-P2-10, recall.ts): the last question's stars found by words and
  // meaning, with why, while the engine serves it. Once it says it doesn't, this session asks no
  // more, and the search is the title search it always was. An answer that could not say
  // (retry) shows nothing and asks again next time, unless this session has seen it on: only
  // then does a search it could not answer say so.
  const [recalled, setRecalled] = useState<{
    query: string;
    answer: Recalled | "failed";
  } | null>(null);
  const recallOff = useRef(false);
  const recallSeen = useRef(false);
  const abort = useRef<AbortController | null>(null),
    panel = useRef<HTMLElement>(null),
    heading = useRef<HTMLHeadingElement>(null);
  // The preview states are the demo's: a live install's sky always shows (the app
  // marks its own state "error" while it is cleared, offline or signed out).
  const blocked =
    !!session?.demo && ["empty", "error", "loading"].includes(state);
  const node = page.nodes.find((n) => n.id === selected);
  const path = useMemo(
    () =>
      selected && target
        ? tracePath(selected, target, page.edges, page.nodes)
        : null,
    [selected, target, page],
  );
  const distances = useMemo(
    () =>
      selected ? neighborhood(selected, page.edges, depth, linkable) : null,
    [selected, page.edges, depth],
  );
  const reach = useMemo(
    () => (selected ? neighborhood(selected, page.edges, 2, linkable) : null),
    [selected, page.edges],
  );
  // A source is the provider a star's records came from: CSV readings and added documents
  // filter as CSV and Documents, though the engine keeps their stars.
  // Closest titles first, so a search that names a star lists it first.
  const filtered = useMemo(
    () =>
      closest(
        (filterNodes(page.nodes, query.trim(), "all", type) as GraphNode[]).filter(
          (n) => source === "all" || starSource(n) === source,
        ),
        query,
      ),
    [page.nodes, query, source, type],
  );
  const filteredView = Boolean(query || source !== "all" || type !== "all");
  // The search beyond the sky (beyondPause above): the engine's answer for the words shown, a page
  // at a time, kept here and never drawn. Its stars the sky does not hold, and the saved dashboards
  // it does not show, are listed apart (`elsewhere`), under the same source and type filters, and
  // join the sky only once one is opened (openFound).
  const asked = query.trim();
  const [beyond, setBeyond] = useState<{
    session: GraphSession;
    query: string;
    state: "searching" | "ready" | "failed";
    nodes: GraphNode[];
    cursors: Record<string, string | null>;
  } | null>(null);
  const beyondMore = useRef<AbortController | null>(null);
  useEffect(() => {
    if (!session || !asked || asked.length > beyondLongest) return;
    const controller = new AbortController();
    const timer = setTimeout(() => {
      beyondMore.current?.abort();
      const searching = { session, query: asked, state: "searching" as const };
      // A refresh keeps the current list in place until its replacement arrives.
      setBeyond((now) =>
        now?.session === session && now.query === asked
          ? { ...now, ...searching }
          : { ...searching, nodes: [], cursors: {} },
      );
      searchPage(session, asked, undefined, controller.signal).then(
        (found) => {
          if (!controller.signal.aborted)
            setBeyond({ session, query: asked, state: "ready", ...found });
        },
        () => {
          if (!controller.signal.aborted)
            setBeyond({
              session,
              query: asked,
              state: "failed",
              nodes: [],
              cursors: {},
            });
        },
      );
    }, beyondPause);
    return () => {
      clearTimeout(timer);
      controller.abort();
      beyondMore.current?.abort();
    };
    // A refresh (its epoch) asks again: what was revoked since leaves the list.
  }, [session, asked, knowledge.epoch]);
  const shownBeyond =
    beyond?.session === session && beyond?.query === asked ? beyond : null;
  const hasNextPage = !!shownBeyond && morePages(shownBeyond.cursors);
  const searchingBeyond = shownBeyond?.state === "searching" ||
    (!shownBeyond && !!session && !!asked && asked.length <= beyondLongest);
  const incomplete =
    asked.length > beyondLongest ||
    hasNextPage ||
    searchingBeyond ||
    shownBeyond?.state === "failed";
  const offSky = useMemo(() => {
    if (!asked) return [];
    const boards = keepDashboard
      ? (dashboards ?? [])
          .map((d) => boardStar(d, !!session?.demo))
          .filter((n) => filterNodes([n], asked, "all", "all").length)
      : [];
    const found = new Map<string, GraphNode>();
    for (const n of [...boards, ...(shownBeyond?.nodes ?? [])]) {
      if (!knownIds.has(n.id) && !found.has(n.id) && (!isDashboardStar(n) || keepDashboard))
        found.set(n.id, n);
    }
    return closest([...found.values()], asked);
  }, [asked, knownIds, keepDashboard, dashboards, session?.demo, shownBeyond?.nodes]);
  const elsewhere = useMemo(
    () => offSky.filter((n) =>
      (source === "all" || starSource(n) === source) &&
      (type === "all" || n.type === type),
    ),
    [offSky, source, type],
  );
  const [elsewhereCount, setElsewhereCount] = useState(50);
  // The next page of the engine's matches, once every one read so far is listed.
  const moreBeyond = () => {
    if (!session || !shownBeyond || shownBeyond.state === "searching") return;
    const { query: words, nodes, cursors } = shownBeyond;
    if (!morePages(cursors)) return;
    beyondMore.current?.abort();
    const controller = new AbortController();
    beyondMore.current = controller;
    setBeyond({ ...shownBeyond, state: "searching" });
    searchPage(session, words, cursors, controller.signal).then(
      (found) => {
        if (controller.signal.aborted) return;
        const had = new Set(nodes.map((n) => n.id));
        setBeyond({
          session,
          query: words,
          state: "ready",
          nodes: [...nodes, ...found.nodes.filter((n) => !had.has(n.id))],
          cursors: found.cursors,
        });
      },
      () => {
        if (!controller.signal.aborted)
          setBeyond({ ...shownBeyond, state: "failed" });
      },
    );
  };
  // The combined search's answer for the search shown now: its stars still on the map, best
  // first, under the same source and type filters as the title matches.
  const shownRecall =
    recalled && filteredView && recalled.query === query.trim()
      ? recalled.answer
      : null;
  const recallStars = useMemo(
    () =>
      shownRecall && shownRecall !== "failed"
        ? shownRecall.results.flatMap((result) => {
            const star = page.nodes.find((n) => n.id === result.id);
            return star &&
              (source === "all" || starSource(star) === source) &&
              filterNodes([star], "", "all", type).length
              ? [{ result, star }]
              : [];
          })
        : [],
    [shownRecall, page.nodes, source, type],
  );
  // A provider can appear first in the search results. Keep it selectable across pages.
  const providers = useMemo(
    () =>
      [...new Set([...page.nodes.map(starSource), ...offSky.map(starSource),
        ...(source === "all" ? [] : [source])])]
        .map((id) => [id, sourceName(id)] as const)
        .sort((a, b) => a[1].localeCompare(b[1])),
    [page.nodes, offSky, source],
  );
  const [trail, setTrail] = useState(initialTrail ?? null);
  const trailIds = useMemo(
    () =>
      (trail?.stars ?? []).map((s) => s.id).filter((id) => knownIds.has(id)),
    [trail, knownIds],
  );
  const trailView = !!trail && !filteredView && mode === "focus" && !selected;
  // The whole sky stays in place while focusing or searching: a selection or
  // a search brightens what matches and the camera moves to it, so nothing is
  // re-laid out by a tap or a keystroke.
  const eligible = useMemo(
    () => (blocked ? [] : page.nodes),
    [blocked, page.nodes],
  );
  const sky = useMemo(
    () =>
      graphWindow(
        { nodes: eligible, edges: page.edges },
        skyLimit({ nodes: eligible }),
        knowledge.pins,
      ),
    [eligible, page.edges, knowledge.pins],
  );
  // What a search lights: the combined search's stars first, when it has any, then the title
  // matches, each once.
  const matched = useMemo(
    () =>
      recallStars.length
        ? [
            ...new Set([
              ...recallStars.map((s) => s.star.id),
              ...filtered.map((n) => n.id),
            ]),
          ]
        : filtered.map((n) => n.id),
    [recallStars, filtered],
  );
  const required = useMemo(
    () =>
      filteredView
        ? matched.slice(0, viewLimit)
        : mode === "trace" && path
          ? path
          : selected
            ? [selected]
            : trailView
              ? trailIds
              : [],
    [filteredView, matched, mode, path, selected, trailView, trailIds],
  );
  // Only a very large loaded graph can leave the subject out of the sky; then
  // it is windowed around the subject instead.
  const windowed = useMemo(
    () =>
      required.every((id) => sky.nodes.some((n) => n.id === id))
        ? sky
        : graphWindow(
            { nodes: eligible, edges: page.edges },
            skyLimit({ nodes: eligible }),
            knowledge.pins,
            required,
          ),
    [sky, required, eligible, page.edges, knowledge.pins],
  );
  const visible = windowed.nodes;
  // Automatic (dashed) links on this sky: as Sources & settings says, but always in Discover,
  // which is where they are reviewed.
  const automaticDrawn = automaticLinks || mode === "discover";
  const graphEdges = useMemo(
    () =>
      windowed.edges.filter(
        (e) =>
          !dismissed.includes(e.id) && (mode === "discover" || linkable(e)),
      ),
    [windowed.edges, mode, dismissed],
  );
  const highlighted = useMemo(
    () =>
      filteredView
        ? matched
        : mode === "trace" && path
          ? path
          : selected
            ? [...(distances?.keys() ?? [])]
            : trailView && trailIds.length
              ? trailIds
              : undefined,
    [
      filteredView,
      matched,
      mode,
      path,
      selected,
      distances,
      trailView,
      trailIds,
    ],
  );
  const matchKey = filteredView ? (highlighted ?? []).join("|") : "";
  const copies = useMemo(() => canonicalView(page.nodes).copies, [page.nodes]);
  const suggestions = page.edges.filter(
    (e) =>
      ["suggested", "inferred", "unverified"].includes(e.verification) &&
      !dismissed.includes(e.id) &&
      knownIds.has(e.source) &&
      knownIds.has(e.target),
  );
  // One row per neighbour: two notes that link each other are listed once, by a confirmed link
  // when there is one, with each way they are related.
  const connected = useMemo(() => {
    const rows = new Map<
      string,
      { edge: GraphEdge; next: GraphNode; relations: string[] }
    >();
    if (!node) return [];
    for (const e of page.edges) {
      if (!linkable(e) || (e.source !== node.id && e.target !== node.id))
        continue;
      const id = e.source === node.id ? e.target : e.source;
      const next = page.nodes.find((n) => n.id === id);
      if (!next) continue;
      const relation = relationName(e, node, memoriesServed);
      const row = rows.get(id);
      if (!row) rows.set(id, { edge: e, next, relations: [relation] });
      else {
        if (!row.relations.includes(relation)) row.relations.push(relation);
        if (
          row.edge.verification !== "verified" &&
          e.verification === "verified"
        )
          row.edge = e;
      }
    }
    return [...rows.values()];
  }, [node, page.edges, page.nodes, memoriesServed]);
  const sourceDocument = page.nodes.find((n) => n.id === documentId);
  const drivePreview = sourceDocument ? drivePreviewUrl(sourceDocument) : null;
  const preview = nativeReader ? null : drivePreview;
  const originalLink = sourceDocument ? safeSourceUrl(sourceDocument) : null;
  const externalDriveFile = nativeReader && !!drivePreview && !!originalLink;
  const canOpenInBrowser =
    externalDriveFile &&
    new URLSearchParams(window.location.search).get("openOriginal") === "1";
  // A memory or a record saved on the engine has no original to embed, so its current text is read
  // from the source while it is open, held only in this state and dropped when it closes.
  const readText = session?.text;
  // Only memories, notes and saved records have text to read; a project has none.
  const readable =
    sourceDocument &&
    (memoryText(sourceDocument) || isSavedRecord(sourceDocument));
  const reading =
    sourceDocument && readable && !sourceDocument.provenance.demo && readText
      ? sourceDocument.id
      : null;
  const fromEngine = !!sourceDocument && isSavedRecord(sourceDocument);
  // Where a memory's or note's text is read from, and what to call it.
  const origin =
    sourceDocument?.provenance.sourceId === "notes"
      ? "the notes folder"
      : sourceName(sourceDocument?.provenance.sourceId ?? "");
  const textKind = sourceDocument?.type === "note" ? "note" : "memory";
  // A dashboard opens in the reader too: its page, fed what its feeds hold now.
  const dashboardStar =
    sourceDocument && isDashboardStar(sourceDocument) ? sourceDocument : null;
  const dataStar =
    sourceDocument &&
    isDataStar(sourceDocument) &&
    !sourceDocument.provenance.demo
      ? sourceDocument
      : null;
  useEffect(() => {
    if (!reading || !readText) return;
    const controller = new AbortController();
    readText(reading, controller.signal).then(
      (read) =>
        setMemory(
          read
            ? { id: reading, status: "ready", ...read }
            : { id: reading, status: "unavailable" },
        ),
      () => {
        if (!controller.signal.aborted)
          setMemory({ id: reading, status: "unavailable" });
      },
    );
    return () => {
      controller.abort();
      setMemory(null);
    };
  }, [reading, readText]);
  const opened = !reading
    ? null
    : memory?.id === reading
      ? memory
      : { id: reading, status: "loading" as const };
  const me = useSignIn().person?.id ?? null;
  // A document added as a file opens as that file (its pages, rendered Markdown or text).
  const original =
    opened?.status === "ready" && opened.original && session?.original
      ? opened.original
      : null;
  // A note's text, once read (or the demo's own), reads as Markdown, its links leading to stars.
  const noteText =
    sourceDocument?.type !== "note"
      ? null
      : opened
        ? opened.status === "ready"
          ? (opened.text ?? null)
          : null
        : sourceDocument.resource.content;
  const noteLink = useMemo(
    () =>
      sourceDocument && noteText !== null
        ? noteLinks(sourceDocument, page.nodes, page.edges)
        : undefined,
    [sourceDocument, noteText, page.nodes, page.edges],
  );
  // What the phone's sheet holds. A new face opens the sheet as far as that face needs: one line
  // while there is only the sky to look at, and no lower than it is while a link is explained.
  const viewing = phone && viewOpen;
  const starPart =
    unfolded && unfolded.star === selected ? unfolded.part : null;
  const face = viewing
    ? "view"
    : explain
      ? "explain"
      : filteredView
        ? "search"
        : mode !== "focus"
          ? mode
          : node
            ? "star"
            : trailView
              ? "trail"
              : "start";
  const place =
    face === "star"
      ? `star ${selected}`
      : face === "explain"
        ? `link ${explain!.id}`
        : face;
  const sheet: Sheet =
    level?.place === place
      ? level.at
      : !phone
        ? "peek"
        : face === "start"
          ? "low"
          : face === "star" && starPart
            ? "half"
            : face === "explain" && level && level.at !== "low"
              ? level.at
              : "peek";
  const setSheet = (at: Sheet) => setLevel({ place, at });
  // A star's sheet is as tall as what is unfolded in it: raised without anything unfolded it shows
  // its connections, and lowered it folds them.
  const raiseTo = (next: Sheet) => {
    setSheet(next);
    if (face !== "star" || !selected) return;
    if (next === "half" || next === "full")
      setUnfolded((now) =>
        now?.star === selected ? now : { star: selected, part: "links" },
      );
    else setUnfolded(null);
  };
  const unfold = (part: StarPart | null) => {
    if (selected) setUnfolded(part && { star: selected, part });
    setSheet(!part ? "peek" : sheet === "full" ? sheet : "half");
  };
  const foldView = () => {
    setViewOpen(false);
    viewButton.current?.focus({ preventScroll: true });
  };
  const choose = (id: string) => {
    setLevel(null);
    setViewOpen(false);
    setUnfolded(null);
    setSearchOpen(false);
    abort.current?.abort();
    setBusy(false);
    onSelect(id);
    setExplain(null);
    setDocumentId(null);
    setNotice("");
    setQuery("");
    setSource("all");
    setType("all");
  };
  // A note's link opens the star it names, and a linked note in the reader.
  const follow = (id: string) => {
    if (!knownIds.has(id)) return;
    choose(id);
    if (page.nodes.find((n) => n.id === id)?.type === "note") setDocumentId(id);
  };
  // What a search found off the sky, opened. A dashboard joins the sky, kept there until Home, and
  // opens in the reader beside its star. Re-read a star with its links before opening it: its
  // access may have changed since the search. Keep the chosen star until Home. The
  // sky's own filters stay as they were: "Work items on the sky" off still shows a chosen one.
  const openFound = async (n: GraphNode) => {
    if (isDashboardStar(n) && !n.catalogOnly) {
      keepDashboard?.(dashboardOf(n)!);
      choose(n.id);
      setDocumentId(n.id);
      return;
    }
    if (!session) return;
    abort.current?.abort();
    const controller = new AbortController();
    abort.current = controller;
    setBusy(true);
    setNotice("");
    const near = await session
      .retrieve("neighbors", n.id, undefined, controller.signal)
      .catch(() => null);
    if (controller.signal.aborted) return;
    setBusy(false);
    if (!near || !near.nodes.some((x) => x.id === n.id && servedStar(x))) {
      if (near && !near.issues.length) {
        setBeyond((now) =>
          now && { ...now, nodes: now.nodes.filter((x) => x.id !== n.id) },
        );
        setNotice("This item is no longer available.");
      } else {
        setNotice("Couldn’t open this item right now. Try again in a moment.");
      }
      return;
    }
    accept(near, [n.id]);
    choose(n.id);
    if (isDashboardStar(n)) {
      keepDashboard?.(dashboardOf(n)!);
      setDocumentId(n.id);
    } else keepStar?.(n.id);
  };
  // The sheet's one line and a star's sheet are headed by the line itself.
  const toHeading = () =>
    (sheetTitle.current ?? heading.current)?.focus({ preventScroll: true });
  useEffect(() => {
    if (panel.current) panel.current.scrollTop = 0;
    // The Memories view keeps the focus it holds: a count on Home opens it with its list's heading focused in this same first
    // render, which the panel's heading would otherwise take back (SB-P6-02). Without the view nothing here changes.
    if (document.activeElement?.closest(".memory-view")) return;
    toHeading();
  }, [selected, mode, explain]);
  // Adding a document: whether the engine takes them, then one file at a time. Its star
  // joins the map at the rebuild the engine queues, and opens in the reader once it does.
  // family: the person chooses where a file lands, their Private or the Household (memory scopes on, in a person's own
  // session; family-accounts.md section 7).
  const [uploads, setUploads] = useState<{
    maxBytes: number;
    family?: boolean;
  } | null>(null);
  const [upload, setUpload] = useState<{
    state: "choosing" | "sending" | "waiting" | "ready" | "failed";
    text: string;
    id?: string;
    file?: File;
  } | null>(null);
  const fileInput = useRef<HTMLInputElement>(null);
  const [memories, setMemories] = useState<{
    start: string | null;
    // A native project's star opens the view at that project (SB-P6-01).
    project?: string | null;
    // Opened at one of the brief's lists, and leaving it goes back to Home.
    brief?: BriefTarget;
    nonce: number;
  } | null>(null);
  const leaveMemories = () => {
    const home = memories?.brief !== undefined;
    setMemories(null);
    if (home) close();
    else memoriesLeft.current = true;
  };
  const memoryBack = useRef<(() => boolean) | null>(null);
  // Closing the Memories view leaves focus where it came from: a star's Open in Memories while it is still there, else the
  // dock's button (SB-P6-02). The pressed button itself is kept, since a browser may give a tapped button no focus.
  const memoriesDock = useRef<HTMLButtonElement>(null);
  const memoriesFrom = useRef<HTMLElement | null>(null);
  const memoriesLeft = useRef(false);
  useEffect(() => {
    if (!session?.uploads) return;
    const controller = new AbortController();
    session.uploads(controller.signal).then(
      (u) => !controller.signal.aborted && setUploads(u.available ? u : null),
      () => {},
    );
    return () => controller.abort();
  }, [session]);
  const addDocument = async (file: File, family?: boolean) => {
    if (!session?.upload || !uploads || upload?.state === "sending") return;
    if (!uploadable(file.name) || file.size === 0)
      return setUpload({
        state: "failed",
        text: "Only PDF, .txt and .md files can be added.",
      });
    if (file.size > uploads.maxBytes)
      return setUpload({
        state: "failed",
        text: `Files up to ${Math.floor(uploads.maxBytes / 1024 / 1024)} MiB can be added.`,
      });
    // Where it lands, asked first when the person chooses: Private unless they say the Household.
    if (uploads.family && family === undefined)
      return setUpload({
        state: "choosing",
        file,
        text: `Add ${file.name} to your Private, or to the Household for everyone at home?`,
      });
    setUpload({ state: "sending", text: `Adding ${file.name}…` });
    try {
      const answer =
        family === undefined
          ? await session.upload(file)
          : await session.upload(file, undefined, family);
      if (!answer.ok)
        return setUpload({ state: "failed", text: answer.reason });
      const { graphId: id, title } = answer.document;
      setUpload({
        state: "waiting",
        id,
        text: `Added ${title}. It joins the map within a couple of minutes and opens here.`,
      });
      onRebuild?.();
    } catch {
      setUpload({
        state: "failed",
        text: "The document could not be added right now. Try again later.",
      });
    }
  };
  useEffect(() => {
    if (upload?.state !== "waiting" || !upload.id || !knownIds.has(upload.id))
      return;
    const title = page.nodes.find((n) => n.id === upload.id)?.title ?? "It";
    // eslint-disable-next-line react/set-state-in-effect
    setUpload({
      state: "ready",
      id: upload.id,
      text: `${title} is on the map.`,
    });
    // Opened straight away unless something else is being read.
    if (!documentId) {
      onSelect(upload.id);
      setDocumentId(upload.id);
    }
  }, [upload, knownIds, page.nodes, documentId, onSelect, setDocumentId]);
  useEffect(() => {
    if (
      !upload ||
      upload.state === "sending" ||
      upload.state === "waiting" ||
      upload.state === "choosing"
    )
      return;
    const timer = setTimeout(() => setUpload(null), 12_000);
    return () => clearTimeout(timer);
  }, [upload]);
  // A command's request, applied once per nonce, whether the explorer opened for it or was
  // open already: back to Focus, with nothing else in the way of what it asked for. Applied
  // while rendering, so the first view drawn (and reported) is already the one asked for.
  const nonce = request?.nonce;
  const [answered, setAnswered] = useState<number | undefined>(undefined);
  if (request && nonce !== answered) {
    setAnswered(nonce);
    setBusy(false);
    setNotice("");
    setMode("focus");
    setExplain(null);
    setTrail(request.trail ?? null);
    setLevel(null);
    setViewOpen(false);
    setUnfolded(null);
    setSource("all");
    setType("all");
    setQuery(request.search ?? "");
    setSearchOpen(request.search !== undefined);
    setDocument(request.reader ?? null);
    if (request.memories)
      setMemories({
        start: null,
        brief: request.memories === true ? undefined : request.memories,
        nonce: (memories?.nonce ?? 0) + 1,
      });
  }
  // A search or neighbours on their way are for what was shown before.
  useEffect(() => {
    if (nonce !== undefined) abort.current?.abort();
  }, [nonce]);
  // A search a person is to type themselves: its field is ready. One asked for without words is too.
  const typing = request?.typing === true || request?.search === "";
  useEffect(() => {
    if (typing) searchInput.current?.focus({ preventScroll: true });
  }, [typing, nonce]);
  const shownQuery = filteredView ? query.trim() : "";
  useEffect(() => {
    onState?.({ selected, reader: documentId, query: shownQuery });
  }, [onState, selected, documentId, shownQuery]);
  const readerOpen = Boolean(documentId);
  const readerWasOpen = useRef(false);
  useEffect(() => {
    if (readerOpen) readerHeading.current?.focus({ preventScroll: true });
    else if (readerWasOpen.current) toHeading();
    readerWasOpen.current = readerOpen;
  }, [readerOpen]);
  useEffect(() => () => abort.current?.abort(), []);
  useEffect(() => {
    abort.current?.abort();
    // Cancel an in-flight external query and its continuation when a refresh completes.
    // eslint-disable-next-line react/set-state-in-effect
    setBusy(false);
    setCursors({});
    setSearchPages({});
    setRecalled(null);
  }, [knowledge.epoch]);
  const load = async () => {
    if (!selected || !session) return;
    abort.current?.abort();
    const controller = new AbortController();
    abort.current = controller;
    const id = selected;
    setBusy(true);
    setNotice("Looking for source-linked neighbors…");
    try {
      const result = await session.retrieve(
        "neighbors",
        id,
        cursors[id],
        controller.signal,
      );
      accept(result);
      setCursors((c) => ({ ...c, [id]: result.cursors }));
      setNotice(
        result.issues.length
          ? "A source returned incomplete or unavailable results. Other source results are retained. Retry when ready."
          : result.completeness === "partial"
            ? Object.values(result.cursors).some(Boolean)
              ? "More connections are available. Load the next page to continue."
              : "Partial neighborhood; no continuation cursor. Refresh or search to explore further."
            : session.demo
              ? "All available neighbors for this item have been retrieved from the sample adapters."
              : "Available neighbors within the authorized source view have been retrieved.",
      );
    } catch (e) {
      if (!(e instanceof DOMException && e.name === "AbortError"))
        setNotice(
          "Could not load connections. Your current graph is still available.",
        );
    } finally {
      if (!controller.signal.aborted) setBusy(false);
    }
  };
  const reset = () => {
    setQuery("");
    setSource("all");
    setType("all");
  };
  const searchSources = async () => {
    if (!query.trim() || !session) return;
    abort.current?.abort();
    const controller = new AbortController();
    abort.current = controller;
    const q = query.trim();
    setBusy(true);
    // The combined search runs beside the title search, while the engine serves it.
    const recalling =
      session.recall && !recallOff.current
        ? session.recall(q, controller.signal).catch(() => null)
        : null;
    try {
      try {
        const result = await session.retrieve(
          "search",
          q,
          searchPages[q],
          controller.signal,
        );
        accept(result);
        setSearchPages((p) => ({ ...p, [q]: result.cursors }));
        onSelect(null);
        setNotice(
          result.issues.length
            ? session.demo
              ? "One sample source is unavailable; available results are shown."
              : "Some sources couldn’t be searched, so matches may be missing."
            : result.completeness === "partial"
              ? Object.values(result.cursors).some(Boolean)
                ? "There are more matches. Search again for the next ones."
                : "These are the first matches; there may be more."
              : `${result.nodes.length} ${result.nodes.length === 1 ? "match" : "matches"} in the ${session.demo ? "sample sources" : "sources you can read"}.`,
        );
      } catch (e) {
        if (!(e instanceof DOMException && e.name === "AbortError"))
          setNotice("Source search failed. Loaded items are still available.");
      }
      // Its stars join the sky and are listed with why, after the title search's.
      const answer = recalling && (await recalling);
      if (answer && !controller.signal.aborted) {
        if (!answer.available) {
          if (!answer.retry) recallOff.current = true;
          else if (recallSeen.current)
            setRecalled({ query: q, answer: "failed" });
        } else if (answer.failed) {
          recallSeen.current = true;
          setRecalled({ query: q, answer: "failed" });
        } else {
          recallSeen.current = true;
          accept(
            answer.page,
            answer.recall.results.map((r) => r.id),
          );
          setRecalled({ query: q, answer: answer.recall });
        }
      }
    } finally {
      if (!controller.signal.aborted) setBusy(false);
    }
  };
  const edgeName = (e: GraphEdge) =>
    `${page.nodes.find((n) => n.id === e.source)?.title ?? "Unavailable item"} ${e.directed ? "→" : "↔"} ${page.nodes.find((n) => n.id === e.target)?.title ?? "Unavailable item"}`;
  const done =
    selected &&
    cursors[selected] &&
    Object.values(cursors[selected]).length > 0 &&
    Object.values(cursors[selected]).every((c) => c === null);
  // Steps back one layer: a source, an explanation, a search, the selection.
  const clear = () => {
    if (documentId) setDocumentId(null);
    else if (memories) {
      if (!memoryBack.current?.()) leaveMemories();
    } else if (viewing) foldView();
    else if (explain) setExplain(null);
    // A phone's search field is always there, so without words there is nothing to step back from.
    else if (filteredView || (searchOpen && !phone)) {
      reset();
      setSearchOpen(false);
      if (document.activeElement === searchInput.current)
        setTimeout(() => {
          if (searchToggle.current?.offsetParent) searchToggle.current.focus();
        });
    } else if (phone && starPart) unfold(null);
    else if (selected) onSelect(null);
    else if (phone && sheet !== "low") setSheet("low");
    else return false;
    return true;
  };
  const pinned = Boolean(node && knowledge.pins.includes(node.id));
  // On phones the reader covers everything; what it covers is set aside.
  // A request for one of the brief's lists comes from what knows the engine serves them, so its list shows at once.
  const memoriesShown = Boolean(
    memories &&
    memoryClient &&
    (memoriesServed || memories.brief) &&
    !sourceDocument,
  );
  const covered = phone && (readerOpen || memoriesShown);
  useEffect(() => {
    if (memoriesShown || !memoriesLeft.current) return;
    memoriesLeft.current = false;
    const from = memoriesFrom.current;
    memoriesFrom.current = null;
    if (from?.isConnected) from.focus({ preventScroll: true });
    if (!from || document.activeElement !== from)
      (memoriesDock.current ?? viewButton.current)?.focus({
        preventScroll: true,
      });
  }, [memoriesShown]);
  const nodeView = !explain && !filteredView && mode === "focus" && !!node;
  const secondDegree = page.nodes.filter((n) => reach?.get(n.id) === 2);
  const opensAt = safeSourceUrl;
  // The parts a phone and a wider screen both show, each in its own place: the dock's in the bar
  // over the sky or behind View, a star's in the panel's order or under Connections and More.
  const modeButtons = skyModes.map(([id, Icon, label]) => (
    <button
      key={id}
      aria-pressed={mode === id}
      onClick={() => {
        setMode(id);
        setExplain(null);
        setDocumentId(null);
        if (!viewing) return;
        setLevel(null);
        if (mode === id) foldView();
        else setViewOpen(false);
      }}
    >
      <Icon size={14} />
      {label}
    </button>
  ));
  const filterFields = (
    <>
      <select
        aria-label="Filter by source"
        value={source}
        onChange={(e) => setSource(e.target.value)}
      >
        <option value="all">All sources</option>
        {providers.map(([id, name]) => (
          <option key={id} value={id}>
            {name}
          </option>
        ))}
      </select>
      <select
        aria-label="Filter by type"
        value={type}
        onChange={(e) => setType(e.target.value)}
      >
        <option value="all">All types</option>
        {[
          "theme",
          "project",
          "decision",
          "document",
          "memory",
          "note",
          "record",
        ].map((t) => (
          <option key={t}>{t}</option>
        ))}
      </select>
    </>
  );
  const matchesSaid = filtered.length
    ? elsewhere.length
      ? `${filtered.length} on the sky · ${elsewhere.length} more`
      : `${filtered.length} ${filtered.length === 1 ? "match" : "matches"}`
    : recallStars.length
      ? `${recallStars.length} found by words and meaning`
      : elsewhere.length
        ? `${elsewhere.length} ${elsewhere.length === 1 ? "match" : "matches"} not on the sky now`
        : incomplete
          ? "No stars on the sky match"
          : "No stars match your search";
  const showMemories = () => {
    const start = nativeMemoryId(sourceDocument ?? node);
    const project = nativeProjectId(sourceDocument ?? node);
    setDocumentId(null);
    if (onMemories) return onMemories({ start, project });
    memoriesFrom.current = null;
    setMemories((now) =>
      now && memoriesShown
        ? null
        : { start, project, nonce: (now?.nonce ?? 0) + 1 },
    );
  };
  const pickFile = () => {
    // A phone leaves the page for its file picker; the app must not reload into a new version
    // meanwhile (appUpdates.ts), or the chosen file is lost. Back in the page, picked or not, it may.
    const root = document.documentElement;
    const back = () => {
      root.removeAttribute("data-picking-file");
      window.removeEventListener("focus", back);
    };
    root.setAttribute("data-picking-file", "");
    window.addEventListener("focus", back);
    fileInput.current?.click();
  };
  const fileField = (
    <input
      ref={fileInput}
      type="file"
      accept={uploadAccept}
      hidden
      aria-hidden="true"
      tabIndex={-1}
      onChange={(e) => {
        document.documentElement.removeAttribute("data-picking-file");
        const file = e.target.files?.[0];
        e.target.value = "";
        if (!file) return;
        // How it went shows over the sky, so a phone's View folds for it.
        setViewOpen(false);
        void addDocument(file);
      }}
    />
  );
  const readWords = (n: GraphNode) =>
    n.provenance.demo
      ? "Read sample source"
      : drivePreviewUrl(n)
        ? nativeReader
          ? "View original file link"
          : "Preview original"
        : memoryText(n) && session?.text
          ? n.type === "note"
            ? "Read note"
            : "Read full memory"
          : isSavedRecord(n) && session?.text
            ? n.resource.identity.account === "documents"
              ? "Open document"
              : "Read saved text"
            : "View source record";
  // A chosen star's parts, in the order the panel shows them.
  const star = nodeView ? node : undefined;
  const starNotes = star && (
    <>
      {star.catalogOnly && (
        <p className="quiet-note">
          Pinning and screen placement need a mapped star.
        </p>
      )}
      {/* A replaced fact (SB-P4-11) says so before anything else, and leads to what replaced it. */}
      <Truth node={star} nodes={page.nodes} choose={choose} />
      {/* A work item (migration 079) says what it is and where it stands. */}
      {workOf(star) && (
        <p className="quiet-note star-work" role="note">
          Work item: {workLabel(workOf(star)!)}
          {workOf(star)!.priority ? `, priority ${workOf(star)!.priority}` : ""}
        </p>
      )}
    </>
  );
  const starMemories = star &&
    memoriesServed &&
    (nativeMemoryId(star) || nativeProjectId(star)) && (
      <button
        className="secondary-action"
        onClick={(e) => {
          setDocumentId(null);
          if (onMemories)
            return onMemories({
              start: nativeMemoryId(star),
              project: nativeProjectId(star),
            });
          memoriesFrom.current = e.currentTarget;
          setMemories((now) => ({
            start: nativeMemoryId(star),
            project: nativeProjectId(star),
            nonce: (now?.nonce ?? 0) + 1,
          }));
        }}
      >
        Open in Memories
      </button>
    );
  const starAtSource = star &&
    opensAt(star) &&
    !(nativeReader && drivePreviewUrl(star)) && (
      <a
        className="secondary-action"
        href={opensAt(star)!}
        target="_blank"
        rel="noopener noreferrer"
      >
        Open in {sourceName(star.provenance.sourceId)}{" "}
        <ExternalLink size={14} />
      </a>
    );
  const starBoards = star && (
    <>
      {/* The dashboards that read this star, one tap from it. */}
      {page.edges
        .filter((e) => drawsOn(e) && e.target === star.id)
        .map((e) => page.nodes.find((n) => n.id === e.source))
        .filter((d): d is GraphNode => Boolean(d))
        .map((d) => (
          <button
            key={d.id}
            className="secondary-action dashboard-action"
            onClick={() => setDocumentId(d.id)}
          >
            <LayoutDashboard size={14} aria-hidden="true" /> {d.title}{" "}
            <ArrowRight size={14} aria-hidden="true" />
          </button>
        ))}
    </>
  );
  const starWords = star && (
    <>
      {star.overview && <p className="item-summary">{star.overview}</p>}
      {copies.get(star.id)?.map((copy) => (
        <button
          className="secondary-action"
          key={copy.id}
          onClick={() => choose(copy.id)}
        >
          Saved copy · {sourceName(copy.provenance.sourceId)} ·{" "}
          {copy.resource.sourceModifiedAt?.slice(0, 10)}
        </button>
      ))}
      {/* A data star's readings are read when opened, never kept. */}
      {star.resource.representation &&
        star.resource.representation !== "original" &&
        !isDataStar(star) && (
          <p className="caution">
            {star.resource.representation === "archive"
              ? "Archived copy"
              : "Indexed copy"}{" "}
            · retained separately from its canonical source.
          </p>
        )}
    </>
  );
  const starLinks = star && (
    <>
      <h3>
        Connected <span>{connected.length}</span>
      </h3>
      {connected.length ? (
        <ul className="item-rows" aria-label="Connected items">
          {connected
            .slice(0, browseCount)
            .map(({ edge: e, next, relations }) => {
              const relation = relations.join(" · ");
              return (
                <li key={next.id}>
                  <button className="row-main" onClick={() => choose(next.id)}>
                    <KindIcon node={next} />
                    <span className="row-title">{next.title}</span>
                    <small className="row-relation" aria-hidden="true">
                      {relation}
                    </small>
                  </button>
                  <button
                    className="row-why icon-button"
                    aria-label={`Why connected: ${next.title} (${relation})`}
                    title="Why connected?"
                    onClick={() => setExplain(e)}
                  >
                    <Info size={15} />
                  </button>
                </li>
              );
            })}
        </ul>
      ) : (
        <p className="quiet-note">
          No linked records yet. Explore more connections to look in the
          sources.
        </p>
      )}
      {connected.length > browseCount && (
        <button
          className="text-button"
          onClick={() => setBrowseCount((n) => n + 50)}
        >
          Show more connected items
        </button>
      )}
      {(secondDegree.length > 0 || depth === 2) && (
        <button
          className="depth-switch"
          aria-pressed={depth === 2}
          onClick={() => setDepth(depth === 2 ? 1 : 2)}
        >
          <span aria-hidden="true" />
          Include one step further ({secondDegree.length})
        </button>
      )}
      {depth === 2 && (
        <ul className="item-rows" aria-label="One step further">
          {secondDegree.slice(0, browseCount).map((n) => (
            <li key={n.id}>
              <button className="row-main" onClick={() => choose(n.id)}>
                <KindIcon node={n} />
                <span className="row-title">{n.title}</span>
              </button>
            </li>
          ))}
        </ul>
      )}
      {depth === 2 && secondDegree.length > browseCount && (
        <button
          className="text-button"
          onClick={() => setBrowseCount((n) => n + 50)}
        >
          Show more second-degree items
        </button>
      )}
    </>
  );
  const loadMore = node && mode !== "discover" && !isDashboardStar(node) && (
    <div className="progressive-load">
      <button
        className="load-connections"
        onClick={load}
        disabled={busy || Boolean(done)}
      >
        {busy
          ? "Exploring…"
          : done
            ? "Neighbors loaded"
            : cursors[node.id]
              ? "Load more connections"
              : "Explore more connections"}
      </button>
      <p role="status">
        {notice ||
          (session?.demo
            ? "Retrieve a bounded page from each synthetic source. No background indexing."
            : "Explore relationships within the authorized source subset.")}
      </p>
      {session?.demo && (
        <label className="failure-toggle">
          <input
            type="checkbox"
            checked={failure}
            onChange={(e) => {
              setFailure(e.target.checked);
              session?.demo?.setUnavailable(e.target.checked);
              setCursors({});
              setSearchPages({});
              setNotice("");
            }}
          />{" "}
          Simulate Drive unavailable
        </label>
      )}
    </div>
  );
  const sourceDetails = star && (
    <details className="source-details">
      <summary>Source details</summary>
      <div className="source-meta">
        <span
          className={star.resource.availability === "stale" ? "caution" : ""}
        >
          {star.resource.availability === "stale"
            ? "Saved revision · may be stale"
            : star.provenance.demo
              ? "Synthetic source record"
              : "Authorized source record"}
        </span>
        <br />
        Modified {star.resource.sourceModifiedAt?.slice(0, 10) ?? "unknown"} ·
        retrieved {star.resource.retrievedAt.slice(0, 10)}
        <p>
          {identityKey(star.resource.identity)}
          <br />
          {star.resource.owner} · {star.resource.access.scope}
          <br />
          Revision {star.resource.revision}
        </p>
      </div>
    </details>
  );
  // On a phone the star's own sheet takes the place of the panel's long list (SkySheet.tsx).
  const starSheet = phone && star;
  const starPanel = star && healthPanel(star);
  const starReads =
    star &&
    !isDashboardStar(star) &&
    !isProjectStar(star) &&
    !(folder(star) && opensAt(star)) &&
    !(isDataStar(star) && !star.provenance.demo);
  const starOpens = !star
    ? null
    : isDashboardStar(star)
      ? { words: "Open dashboard", run: () => setDocumentId(star.id) }
      : isProjectStar(star)
        ? null
        : folder(star) && opensAt(star)
          ? {
              words: `Open folder in ${sourceName(star.provenance.sourceId)}`,
              href: opensAt(star)!,
            }
          : starReads
            ? { words: readWords(star), run: () => setDocumentId(star.id) }
            : starPanel && onOpenPanel
              ? {
                  words: `Open ${panelNames[starPanel]} panel`,
                  run: () => onOpenPanel(starPanel),
                }
              : { words: "Show readings", run: () => setDocumentId(star.id) };
  const starMore = starSheet && (
    <>
      <span className="eyebrow item-kind">
        <KindIcon node={star} /> {kindName(star)} ·{" "}
        {sourceName(star.provenance.sourceId)}
      </span>
      {starWords}
      <div className="item-actions">
        {starOpens && !starReads && starPanel && onOpenPanel && (
          <button
            className="secondary-action"
            onClick={() => setDocumentId(star.id)}
          >
            Show readings <ArrowRight size={15} aria-hidden="true" />
          </button>
        )}
        {starReads && starMemories}
        {starReads && starAtSource}
        {!star.catalogOnly && (
          <button
            className="secondary-action"
            aria-pressed={pinned}
            onClick={() => knowledge.togglePin(star.id)}
          >
            {pinned ? (
              <PinOff size={15} aria-hidden="true" />
            ) : (
              <Pin size={15} aria-hidden="true" />
            )}{" "}
            {pinned ? "Unpin from overview" : "Pin to overview"}
          </button>
        )}
        <button className="secondary-action" onClick={() => setMode("trace")}>
          <GitBranch size={15} aria-hidden="true" /> Trace from here
        </button>
        {showOn && !star.catalogOnly && (
          <ShowOn key={star.id} star={star} screens={showOn} />
        )}
        <button className="secondary-action" onClick={() => onSelect(null)}>
          <X size={15} aria-hidden="true" /> Clear focus
        </button>
      </div>
      {starBoards}
      {sourceDetails}
    </>
  );
  // The sheet's line: what it holds, and what to do while it holds nothing.
  const lineSaid =
    face === "view"
      ? "How to look"
      : face === "explain"
        ? "Why connected"
        : face === "search"
          ? sheet === "low"
            ? matchesSaid
            : "Search"
          : face === "trace"
            ? "Trace a connection"
            : face === "discover"
              ? "Discover"
              : face === "star"
                ? node!.title
                : face === "trail"
                  ? trail?.map
                    ? "From a map"
                    : "Insight trail"
                  : sheet === "low" && visible.length
                    ? "Tap a star"
                    : "Start exploring";
  // Dragging the grip follows the finger, then settles at the nearest height. The lowest is one
  // line: leaving the sky is the system's Back or the list of places, never a pull too far.
  const barHeight = () =>
    panel.current ? parseFloat(getComputedStyle(panel.current).bottom) || 0 : 0;
  const settle = (cancelled: boolean) => {
    const start = pull.current,
      sheetEl = panel.current;
    pull.current = null;
    if (!start?.moved || !sheetEl) return;
    const h = sheetEl.getBoundingClientRect().height;
    sheetEl.classList.remove("dragging");
    sheetEl.style.height = "";
    pulled.current = true;
    setTimeout(() => (pulled.current = false));
    if (cancelled) return;
    const bar = barHeight();
    const height = (at: Sheet) =>
      at === "low"
        ? sheetLine
        : innerHeight * sheetHeights[at] - (at === "peek" ? 0 : bar);
    const nearest = (["low", "peek", "half", "full"] as const).reduce((a, b) =>
      Math.abs(height(b) - h) < Math.abs(height(a) - h) ? b : a,
    );
    if (nearest === "low" && viewing) foldView();
    else raiseTo(nearest);
  };
  // The pull is followed on the window, so it keeps going when the finger or
  // pointer leaves the grip, and taps on the grip's buttons still land.
  const grip = {
    onClickCapture: (e: React.MouseEvent) => {
      if (!pulled.current) return;
      e.stopPropagation();
      e.preventDefault();
    },
    onPointerDown: (e: React.PointerEvent) => {
      if (!phone || !panel.current || pull.current) return;
      pull.current = {
        id: e.pointerId,
        y: e.clientY,
        h: panel.current.getBoundingClientRect().height,
        moved: false,
      };
      const move = (event: PointerEvent) => {
        const begun = pull.current,
          sheetEl = panel.current;
        if (!begun || !sheetEl || event.pointerId !== begun.id) return;
        const dy = event.clientY - begun.y;
        if (!begun.moved && Math.abs(dy) > 8) {
          begun.moved = true;
          sheetEl.classList.add("dragging");
        }
        if (begun.moved)
          sheetEl.style.height = `${Math.max(sheetLine, Math.min(innerHeight * 0.9 - barHeight(), begun.h - dy))}px`;
      };
      const end = (event: PointerEvent) => {
        if (event.pointerId !== pull.current?.id) return;
        window.removeEventListener("pointermove", move);
        window.removeEventListener("pointerup", end);
        window.removeEventListener("pointercancel", end);
        settle(event.type === "pointercancel");
      };
      window.addEventListener("pointermove", move);
      window.addEventListener("pointerup", end);
      window.addEventListener("pointercancel", end);
    },
  };
  // Lowered to its line, the sheet gives up the focus it held to that line; raised from it by its
  // handle, focus goes into what it shows.
  const sheetWas = useRef(sheet);
  useEffect(() => {
    const from = sheetWas.current,
      at = document.activeElement;
    sheetWas.current = sheet;
    if (!phone || from === sheet) return;
    if (sheet === "low") {
      if (panel.current) panel.current.scrollTop = 0;
      if (
        at &&
        panel.current?.contains(at) &&
        !handle.current?.parentElement?.contains(at)
      )
        sheetTitle.current?.focus({ preventScroll: true });
    } else if (from === "low" && at === handle.current)
      (sheetTitle.current ?? heading.current)?.focus({ preventScroll: true });
  }, [sheet, phone]);
  // What takes the place of something that held the focus takes the focus too.
  useEffect(() => {
    if (phone && document.activeElement === document.body) toHeading();
  }, [phone, place]);
  // Empty sky folds a phone's sheet to its line, with nothing chosen. A trace or Discover stays as
  // it is under the line, so a tap beside a star costs nothing. It never leaves the sky.
  const foldSheet = () => {
    if (viewing) return foldView();
    if (filteredView) return void clear();
    setExplain(null);
    if (mode === "focus" && selected) onSelect(null);
    setLevel({
      place: mode !== "focus" ? mode : trail ? "trail" : "start",
      at: "low",
    });
  };
  const clearRef = useRef(clear),
    behindRef = useRef(behind);
  useEffect(() => {
    clearRef.current = clear;
    behindRef.current = behind;
  });
  // Escape steps back a layer at a time before leaving for the ambient sky,
  // wherever focus is (even on the page after a click on plain text), unless
  // a full screen covers it or a dashboard's part is held, which Escape puts
  // back (PartsGrid.tsx).
  useEffect(() => {
    const key = (e: KeyboardEvent) => {
      if (
        e.key === "Escape" &&
        !behindRef.current &&
        !(
          e.target instanceof Element &&
          e.target.closest("[data-settings-open]")
        ) &&
        !document.documentElement.hasAttribute("data-arranging") &&
        clearRef.current()
      )
        e.stopPropagation();
    };
    window.addEventListener("keydown", key, true);
    return () => window.removeEventListener("keydown", key, true);
  }, []);
  return (
    <section
      className={`explorer${phone ? " phone" : ""}${dashboardStar ? " dashboard-open" : ""}`}
      aria-label="Knowledge explorer"
      data-sheet={sheet}
      data-face={phone ? face : undefined}
      // A heading that takes the focus by itself shows its ring once keys are in use (Explorer.css).
      onKeyDownCapture={(e) => (e.currentTarget.dataset.keys = "")}
    >
      <div className="explorer-sky" inert={covered}>
        <div className="exploration-context" aria-live="polite">
          <span>
            {filteredView
              ? query.trim()
                ? `Search: ${query.trim()}`
                : "Filtered sky"
              : mode === "trace"
                ? "Follow a thread"
                : mode === "discover"
                  ? "Possible connections"
                  : node
                    ? displayTitle(node.title)
                    : trailView
                      ? trail?.map
                        ? "Stars from a map"
                        : "Insight trail"
                      : "Choose a starting point"}
          </span>
          <small>
            {blocked
              ? "Sample unavailable"
              : filteredView
                ? `${filtered.length} ${filtered.length === 1 ? "match" : "matches"} lit${elsewhere.length ? ` · ${elsewhere.length} more not on the sky` : ""} · select one to explore`
                : mode === "trace"
                  ? "Verified links in the loaded graph · traversed in either direction"
                  : mode === "discover"
                    ? "Dashed lines are unverified suggestions"
                    : node
                      ? `${depth === 1 ? "Direct" : "Direct + second-degree"} connections · ${Math.max(0, (distances?.size ?? 1) - 1)} linked`
                      : trailView
                        ? `${trailIds.length} ${trailIds.length === 1 ? "star" : "stars"} lit · select one to explore`
                        : `${visible.length} ${visible.length === 1 ? "star" : "stars"} · select one or browse the list`}
          </small>
        </div>
        <Constellation
          pinned={knowledge.pins}
          // Nothing read: a read that never succeeded failed; one that did
          // found no stars this person can view.
          emptyMessage={
            !session?.demo && !page.nodes.length
              ? knowledge.lastRefresh
                ? "Rhythm found no records you can view."
                : "Rhythm couldn’t load these records."
              : undefined
          }
          emptyTitle={
            !session?.demo && !page.nodes.length && knowledge.lastRefresh
              ? "No stars to show"
              : undefined
          }
          loading={!session?.demo && !knowledge.lastRefresh && !knowledge.error}
          cameraKey={
            mode +
            ":" +
            (selected ?? "") +
            ":" +
            target +
            ":" +
            depth +
            ":" +
            matchKey +
            (trailView ? ":trail" : "")
          }
          nodes={visible}
          edges={graphEdges}
          automaticLinks={automaticDrawn}
          workItems={workItems}
          // Focus is calm, as Home's sky is. Trace keeps every line (a thread
          // can run through a folder) and Discover reviews them all.
          calm={mode === "focus"}
          selected={selected}
          onSelect={choose}
          // On phones, moving around the sky lowers the sheet out of the way (View stays, for its
          // zoom), the camera keeps to the sky above it, and View holds the sky's controls.
          onPanStart={
            phone && !viewing ? () => setSheet("low") : undefined
          }
          under={phone ? panel : undefined}
          controlsIn={phone ? skyControls : undefined}
          interactive
          healthFocus={false}
          paused={paused || partShown}
          highlightedIds={highlighted}
          focusIds={highlighted}
          path={
            mode === "trace" && !filteredView ? (path ?? undefined) : undefined
          }
          onExplain={(e) => {
            setViewOpen(false);
            if (sheet === "low") setLevel(null);
            setExplain(e as GraphEdge);
            setDocumentId(null);
          }}
          onBackground={() => {
            if (phone) return foldSheet();
            // Empty sky steps back: first the selection, then to the ambient view.
            if (!clear() && mode === "focus") close();
          }}
        />
        <div className="sky-legend">
          <span>
            <i />{" "}
            {session?.demo
              ? "Explicit sample link"
              : "Source-backed relationship"}
          </span>
          {mode === "discover" && (
            <span className="suggestion-legend">┄ Suggested association</span>
          )}
          {!automaticDrawn && (
            <span>Automatic links hidden · a chosen star shows its own</span>
          )}
          {!workItems && visible.some((n) => workOf(n)) && (
            <span>Work items hidden · a chosen one still shows</span>
          )}
          <span>
            {session?.demo ? "Synthetic sources" : "Authorized source subset"} ·{" "}
            {visible.length} shown / {page.nodes.length} loaded ·{" "}
            {page.completeness === "partial"
              ? "partial coverage"
              : session?.demo
                ? "current sample"
                : "loaded source view"}
          </span>
        </div>
      </div>
      {phone ? (
        // Search and View are all that is over a phone's stars; the rest of the dock is behind View.
        <header inert={covered} className="explorer-dock">
          <div className="search-field">
            <Search size={17} aria-hidden="true" />
            <input
              ref={searchInput}
              aria-label="Search the sky"
              placeholder="Search the sky"
              enterKeyHint="search"
              value={query}
              onChange={(e) => {
                setViewOpen(false);
                setLevel(null);
                setQuery(e.target.value);
              }}
              // The keyboard covers the sheet in a browser: its search key folds it and goes to the results.
              onKeyDown={(e) => {
                if (e.key === "Enter" && filteredView) toHeading();
              }}
            />
            {query && (
              <button
                aria-label="Clear search"
                onClick={() => {
                  setQuery("");
                  searchInput.current?.focus({ preventScroll: true });
                }}
              >
                <X size={17} />
              </button>
            )}
          </div>
          <button
            ref={viewButton}
            className="view-button"
            aria-expanded={viewing}
            aria-controls={viewing ? "sky-view" : undefined}
            onClick={() => (viewing ? foldView() : setViewOpen(true))}
          >
            View
          </button>
          {uploads && fileField}
        </header>
      ) : (
        <header
          inert={covered}
          className={`explorer-dock${searchOpen || filteredView ? " searching" : ""}`}
        >
          <button
            className="icon-button"
            onClick={close}
            aria-label="Back to Home"
            title="Back to Home (Esc)"
          >
            <X size={18} />
          </button>
          <div className="explorer-modes" aria-label="Graph exploration mode">
            {modeButtons}
          </div>
          <div className="dock-search">
            <button
              ref={searchToggle}
              className="icon-button dock-search-toggle"
              aria-label="Search"
              aria-expanded={searchOpen || filteredView}
              onClick={() => {
                setSearchOpen((open) => !open);
                setTimeout(() => searchInput.current?.focus());
              }}
            >
              <Search size={17} />
            </button>
            <div className="search-field">
              <Search size={15} />
              <input
                ref={searchInput}
                aria-label="Search the sky"
                placeholder="Search the sky…"
                value={query}
                onChange={(e) => setQuery(e.target.value)}
              />
              {query && (
                <button aria-label="Clear search" onClick={() => setQuery("")}>
                  <X size={15} />
                </button>
              )}
            </div>
            <details className="explorer-filters">
              <summary aria-label="Filters" title="Filter by source or type">
                <SlidersHorizontal size={15} />
              </summary>
              <div>
                {filterFields}
              </div>
            </details>
            {memoriesServed && (
              <button
                ref={memoriesDock}
                className="icon-button dock-memories"
                aria-label="Memories"
                title="Memories: save one, read, edit and tidy"
                aria-pressed={memoriesShown}
                onClick={showMemories}
              >
                <Brain size={16} />
              </button>
            )}
            {uploads && (
              <>
                <button
                  className="icon-button dock-upload"
                  aria-label="Add a document"
                  title="Add a document: PDF, text or Markdown"
                  disabled={upload?.state === "sending"}
                  onClick={pickFile}
                >
                  <FilePlus size={16} />
                </button>
                {fileField}
              </>
            )}
          </div>
        </header>
      )}
      {upload && (
        <p
          className={`upload-status${upload.state === "failed" ? " failed" : ""}`}
          role="status"
          // The view stays open while the document is on its way to the map.
          data-keep-open={
            upload.state === "sending" ||
            upload.state === "waiting" ||
            upload.state === "choosing" ||
            undefined
          }
          inert={covered}
        >
          <span>{upload.text}</span>
          {upload.state === "choosing" && upload.file && (
            <>
              <button onClick={() => void addDocument(upload.file!, false)}>
                Private
              </button>
              <button onClick={() => void addDocument(upload.file!, true)}>
                Household
              </button>
            </>
          )}
          {upload.state === "ready" &&
            upload.id &&
            documentId !== upload.id && (
              <button
                onClick={() => {
                  choose(upload.id!);
                  setDocumentId(upload.id!);
                }}
              >
                Open
              </button>
            )}
          {upload.state !== "sending" && (
            <button aria-label="Dismiss" onClick={() => setUpload(null)}>
              <X size={13} />
            </button>
          )}
        </p>
      )}
      <aside
        // An open dashboard takes the full width; the drawer steps aside.
        inert={covered || Boolean(dashboardStar)}
        ref={panel}
        className="explorer-panel"
        aria-label="Selected knowledge details"
      >
        {/* On phones the sheet's top is its line and its grip: tap or drag it between heights. */}
        <div className="sheet-grip" {...grip}>
          <button
            ref={handle}
            className="panel-handle"
            aria-label={
              viewing || sheet === "full" ? "Lower details" : "Raise details"
            }
            onClick={() => {
              if (pulled.current) return;
              if (viewing) return foldView();
              raiseTo(
                sheet === "low"
                  ? "peek"
                  : sheet === "peek"
                    ? "half"
                    : sheet === "half"
                      ? "full"
                      : "low",
              );
            }}
          >
            <i />
          </button>
          {phone &&
            (sheet === "low" || face === "star" ? (
              <h2 ref={sheetTitle} tabIndex={-1} className="sheet-title">
                {lineSaid}
              </h2>
            ) : (
              <span className="sheet-title">{lineSaid}</span>
            ))}
          {!phone && nodeView && node && (
            <div className="detail-top">
              <span className="eyebrow item-kind">
                <KindIcon node={node} /> {kindName(node)} ·{" "}
                {sourceName(node.provenance.sourceId)}
              </span>
              <span className="detail-actions">
                {!node.catalogOnly && (
                  <button
                    className="icon-button"
                    aria-pressed={pinned}
                    aria-label={pinned ? "Unpin from overview" : "Pin to overview"}
                    title={pinned ? "Unpin from overview" : "Pin to overview"}
                    onClick={() => knowledge.togglePin(node.id)}
                  >
                    {pinned ? <PinOff size={16} /> : <Pin size={16} />}
                  </button>
                )}
                <button
                  className="icon-button"
                  aria-label="Clear focus"
                  title="Clear focus"
                  onClick={() => {
                    setDocumentId(null);
                    onSelect(null);
                  }}
                >
                  <X size={17} />
                </button>
              </span>
            </div>
          )}
        </div>
        {viewing ? (
          <ViewSheet
            id="sky-view"
            modes={modeButtons}
            controls={setSkyControls}
            filters={filterFields}
            matches={
              filteredView
                ? {
                    text: `Show the list: ${matchesSaid}`,
                    list: () => {
                      setLevel(null);
                      setViewOpen(false);
                    },
                  }
                : null
            }
            memoriesButton={memoriesDock}
            // The web app's bar has both in its list; the launcher's page has no such bar.
            onMemories={
              memoriesServed && !onMemories ? showMemories : undefined
            }
            upload={
              uploads
                ? { busy: upload?.state === "sending", pick: pickFile }
                : null
            }
            onHome={onMemories ? undefined : close}
          />
        ) : explain ? (
          <>
            <button className="back-link" onClick={() => setExplain(null)}>
              <ArrowLeft size={14} /> Back to connections
            </button>
            <span className={`verification ${explain.verification}`}>
              {explain.verification === "verified"
                ? session?.demo
                  ? "Explicit sample relationship"
                  : "Verified source relationship"
                : explain.verification === "disputed"
                  ? "Disputed relationship"
                  : autoLinked(explain)
                    ? autoBy(explain)
                    : "Unverified suggestion"}
            </span>
            <h2 ref={heading} tabIndex={-1} className="edge-heading">
              {edgeName(explain)}
            </h2>
            <span className="relation-type">
              {linkWordsFor(explain.type, memoriesServed)} ·{" "}
              {explain.verification} ·{" "}
              {explain.directed ? "directed" : "undirected"}
            </span>
            <p>{explain.relationship}</p>
            <h3>Evidence</h3>
            {explain.evidence.map((e, i) => (
              <blockquote key={i}>
                <p>{e.excerpt}</p>
                <cite>{e.locator}</cite>
                <button onClick={() => setDocumentId(e.resourceId)}>
                  {session?.demo ? "Read sample source" : "View source record"}{" "}
                  <ArrowRight size={13} aria-hidden="true" />
                </button>
              </blockquote>
            ))}
            <p className="source-meta">
              Retrieved {explain.retrievedAt.slice(0, 10)} ·{" "}
              {session?.demo ? "fictional evidence" : "source evidence"}.{" "}
              {topicLinked(explain)
                ? "Linked because the record names this data's topic; nobody confirmed the link."
                : pluginLinked(explain) && autoLinked(explain)
                  ? `The ${sourceName(pluginLinked(explain)!)} plugin linked these records on its own; nobody confirmed the link.`
                  : autoLinked(explain)
                    ? "Second Brain linked these on its own; nobody confirmed the link."
                    : explain.verification !== "verified"
                      ? "Thematic overlap is a reason to investigate, not proof of a relationship."
                      : session?.demo
                        ? "“Explicit” describes the synthetic relationship register, not a verified personal fact."
                        : "The relationship is backed by the cited source and its recorded verification."}
            </p>
          </>
        ) : filteredView ? (
          <>
            <span className="eyebrow">SEARCH</span>
            <h2 ref={heading} tabIndex={-1}>
              {matchesSaid}
            </h2>
            {!filtered.length &&
              !recallStars.length &&
              !elsewhere.length &&
              !incomplete && (
                <p>
                  Try another word, or clear the filters to see the whole sky.
                </p>
              )}
            <div className="result-actions">
              <button className="text-button" onClick={reset}>
                Reset filters
              </button>
            </div>
            {query.trim() && (
              <div className="source-search-action">
                <button disabled={busy || asked.length > beyondLongest} onClick={searchSources}>
                  {busy
                    ? "Searching…"
                    : session?.demo
                      ? "Search sample sources"
                      : "Search connected sources"}
                </button>
                <span role="status">
                  {asked.length > beyondLongest
                    ? `Use up to ${beyondLongest} characters to search beyond the sky.`
                    : notice ||
                    (session?.demo
                      ? "Look for more matches in the sample sources."
                      : "Look for more matches in the sources you can read.")}
                </span>
              </div>
            )}
            {shownRecall && (
              <RecallList
                answer={shownRecall}
                stars={recallStars}
                onChoose={choose}
              />
            )}
            {shownRecall && filtered.length > 0 && (
              <span className="eyebrow recall-eyebrow">BY TITLE</span>
            )}
            <ul className="item-rows" aria-label="Matching items">
              {filtered.slice(0, browseCount).map((n) => (
                <li key={n.id}>
                  <button className="row-main" onClick={() => choose(n.id)}>
                    <KindIcon node={n} />
                    <span className="row-title">{displayTitle(n.title)}</span>
                    <small className="row-relation">{kindName(n)}</small>
                  </button>
                </li>
              ))}
            </ul>
            {filtered.length > browseCount && (
              <button
                className="text-button"
                onClick={() => setBrowseCount((n) => n + 50)}
              >
                Show 50 more matches
              </button>
            )}
            {(elsewhere.length > 0 ||
              hasNextPage ||
              searchingBeyond ||
              shownBeyond?.state === "failed") && (
              <section
                className="beyond-results"
                aria-label="Not on the sky now"
                aria-busy={searchingBeyond || undefined}
              >
                <span className="eyebrow recall-eyebrow">
                  NOT ON THE SKY NOW
                </span>
                {searchingBeyond && (
                  <p className="recall-status" role="status">
                    Looking through everything you can read…
                  </p>
                )}
                {shownBeyond?.state === "failed" && (
                  <p className="recall-status" role="status">
                    {shownBeyond.nodes.length
                      ? "More matches couldn’t be read right now. Try again in a moment."
                      : "Rhythm couldn’t search beyond the sky right now. Loaded stars and saved dashboards are still searchable."}
                  </p>
                )}
                {elsewhere.length > 0 && (
                  <ul className="item-rows" aria-label="Not on the sky now">
                    {elsewhere.slice(0, elsewhereCount).map((n) => (
                      <li key={n.id}>
                        <button
                          className="row-main"
                          disabled={busy}
                          onClick={() => void openFound(n)}
                        >
                          <KindIcon node={n} />
                          <span className="row-title">
                            {displayTitle(n.title)}
                          </span>
                          <small
                            className="row-relation"
                            title={offSkyReason(n) ?? undefined}
                          >
                            {workOf(n) ? "Work item" : kindName(n)}
                            {n.place && ` · ranked ${n.place.rank} of ${n.place.of}`}
                          </small>
                        </button>
                      </li>
                    ))}
                  </ul>
                )}
                {elsewhere.length > elsewhereCount ? (
                  <button
                    className="text-button"
                    onClick={() => setElsewhereCount((n) => n + 50)}
                  >
                    Show 50 more
                  </button>
                ) : (
                  shownBeyond &&
                  shownBeyond.state !== "searching" &&
                  morePages(shownBeyond.cursors) && (
                    <button className="text-button" onClick={moreBeyond}>
                      Look for more
                    </button>
                  )
                )}
              </section>
            )}
          </>
        ) : (
          <>
            {mode === "trace" && (
              <div className="trace-controls">
                <span className="eyebrow">TRACE A CONNECTION</span>
                <h2 ref={heading} tabIndex={-1}>
                  From one idea to another
                </h2>
                <label>
                  From
                  <select
                    aria-label="Trace from"
                    value={selected ?? ""}
                    onChange={(e) => choose(e.target.value)}
                  >
                    <option value="">Choose a starting item</option>
                    {page.nodes.map((n) => (
                      <option key={n.id} value={n.id}>
                        {n.title}
                      </option>
                    ))}
                  </select>
                </label>
                <label>
                  To
                  <select
                    aria-label="Trace to"
                    value={target}
                    onChange={(e) => {
                      setTarget(e.target.value);
                      // The route, or that there is none, is under the two choices.
                      if (phone && selected && e.target.value) setSheet("half");
                    }}
                  >
                    <option value="">Choose a destination</option>
                    {page.nodes.map((n) => (
                      <option key={n.id} value={n.id}>
                        {n.title}
                      </option>
                    ))}
                  </select>
                </label>
                {selected &&
                  target &&
                  (path ? (
                    <div className="trace-route" aria-label="Connection path">
                      <p>
                        {path.length - 1} {path.length === 2 ? "link" : "links"}{" "}
                        · shortest loaded path
                      </p>
                      {path.slice(0, browseCount).map((id, i) => (
                        <div key={id}>
                          <button onClick={() => choose(id)}>
                            {page.nodes.find((n) => n.id === id)?.title}
                          </button>
                          {i < path.length - 1 && (
                            <button
                              className="path-step"
                              onClick={() =>
                                setExplain(
                                  page.edges.find(
                                    (e) =>
                                      e.verification === "verified" &&
                                      ((e.source === id &&
                                        e.target === path[i + 1]) ||
                                        (e.target === id &&
                                          e.source === path[i + 1])),
                                  )!,
                                )
                              }
                            >
                              Explain this link <ArrowRight size={13} />
                            </button>
                          )}
                        </div>
                      ))}
                      {path.length > browseCount && (
                        <button onClick={() => setBrowseCount((n) => n + 50)}>
                          Show next path steps
                        </button>
                      )}
                    </div>
                  ) : (
                    <p role="status">
                      No verified path in the loaded graph. Load more
                      connections from either endpoint; this does not mean no
                      relationship exists.
                    </p>
                  ))}
              </div>
            )}
            {mode === "discover" && (
              <>
                <span className="eyebrow">DISCOVER</span>
                <h2 ref={heading} tabIndex={-1}>
                  Worth a closer look
                </h2>
                <p>
                  {session?.demo
                    ? "Shared ideas across sources. These sample suggestions are kept separate from explicit links and excluded from traces."
                    : "Stars alike in meaning, and data stars linked by topic. These suggestions are kept separate from explicit links and excluded from traces."}
                </p>
                {suggestions.slice(0, browseCount).map((e) => (
                  <article className="suggestion" key={e.id}>
                    <span className="verification suggested">
                      {autoLinked(e) ? autoBy(e) : "Unverified suggestion"}
                    </span>
                    <h3>{edgeName(e)}</h3>
                    <p>{e.relationship}</p>
                    <div>
                      <button onClick={() => setExplain(e)}>
                        Inspect evidence <ArrowRight size={14} />
                      </button>
                      <button
                        onClick={() => {
                          setDismissed([...dismissed, e.id]);
                          kept?.dismiss(e);
                        }}
                      >
                        Dismiss
                      </button>
                    </div>
                  </article>
                ))}
                {suggestions.length > browseCount && (
                  <button onClick={() => setBrowseCount((n) => n + 50)}>
                    Show more suggestions
                  </button>
                )}
                {!suggestions.length && (
                  <p>No suggestions left in the loaded graph.</p>
                )}
                {kept?.note && (
                  <p className="quiet-note" role="status">
                    {kept.note}
                  </p>
                )}
                {kept && (
                  <DismissedList
                    kept={kept}
                    words={(type) =>
                      type === "similar_to"
                        ? "similar in meaning"
                        : linkWordsFor(type, memoriesServed)
                    }
                    onShown={(ids) =>
                      setDismissed((d) => d.filter((id) => !ids.includes(id)))
                    }
                  />
                )}
              </>
            )}
            {mode === "focus" &&
              (starSheet ? (
                <StarSheet
                  key={star.id}
                  about={starAbout(
                    kindName(star),
                    connected.length,
                    star.resource.sourceModifiedAt,
                  )}
                  notes={starNotes}
                  open={starOpens}
                  part={starPart}
                  onPart={unfold}
                  links={
                    <>
                      {starLinks}
                      {loadMore}
                    </>
                  }
                  more={starMore}
                />
              ) : node ? (
                <>
                  <h2 ref={heading} tabIndex={-1}>
                    {node.title}
                  </h2>
                  {starNotes}
                  {/* One clear way to the thing itself, right under its name. */}
                  <div className="item-actions">
                    {isDashboardStar(node) ? (
                      <button
                        className="primary-action"
                        onClick={() => setDocumentId(node.id)}
                      >
                        Open dashboard{" "}
                        <ArrowRight size={15} aria-hidden="true" />
                      </button>
                    ) : isProjectStar(node) ? null : folder(node) &&
                      opensAt(node) ? (
                      <a
                        className="primary-action"
                        href={opensAt(node)!}
                        target="_blank"
                        rel="noopener noreferrer"
                      >
                        Open folder in {sourceName(node.provenance.sourceId)}{" "}
                        <ExternalLink size={15} />
                      </a>
                    ) : isDataStar(node) && !node.provenance.demo ? (
                      // A data star leads to its health panel when there is one, and
                      // always to its readings.
                      <>
                        {healthPanel(node) && onOpenPanel ? (
                          <button
                            className="primary-action"
                            onClick={() => onOpenPanel(healthPanel(node)!)}
                          >
                            Open {panelNames[healthPanel(node)!]} panel{" "}
                            <ArrowRight size={15} aria-hidden="true" />
                          </button>
                        ) : null}
                        <button
                          className={
                            healthPanel(node) && onOpenPanel
                              ? "secondary-action"
                              : "primary-action"
                          }
                          onClick={() => setDocumentId(node.id)}
                        >
                          Show readings{" "}
                          <ArrowRight size={15} aria-hidden="true" />
                        </button>
                      </>
                    ) : (
                      <>
                        <button
                          className="primary-action"
                          onClick={() => setDocumentId(node.id)}
                        >
                          {readWords(node)}{" "}
                          <ArrowRight size={15} aria-hidden="true" />
                        </button>
                        {starMemories}
                        {starAtSource}
                      </>
                    )}
                    {showOn && !node.catalogOnly && (
                      <ShowOn key={node.id} star={node} screens={showOn} />
                    )}
                  </div>
                  {starBoards}
                  {starWords}
                  {starLinks}
                </>
              ) : trailView && trail ? (
                <>
                  <span className="eyebrow">
                    {trail.map ? "FROM A MAP" : "INSIGHT TRAIL"}
                  </span>
                  <h2 ref={heading} tabIndex={-1}>
                    {trail.title}
                  </h2>
                  <p>
                    {trail.map
                      ? "The stars this map shows. Tap one to explore it."
                      : "The stars this insight draws on. Tap one to explore it."}
                  </p>
                  <ul
                    className="item-rows"
                    aria-label={
                      trail.map ? "Stars from a map" : "Insight trail"
                    }
                  >
                    {trail.stars.map((s) => {
                      const n = page.nodes.find((x) => x.id === s.id);
                      return (
                        <li key={s.id} className={n ? "" : "trail-missing"}>
                          <button
                            className="row-main"
                            disabled={!n}
                            onClick={() => n && choose(n.id)}
                          >
                            {n && <KindIcon node={n} />}
                            <span className="row-title">
                              {n ? displayTitle(n.title) : s.title}
                            </span>
                            <small className="row-relation">
                              {n ? kindName(n) : "not in the loaded sky"}
                            </small>
                          </button>
                        </li>
                      );
                    })}
                  </ul>
                  <button
                    className="text-button"
                    onClick={() => setTrail(null)}
                  >
                    See the whole sky
                  </button>
                </>
              ) : (
                <>
                  <span className="eyebrow">START EXPLORING</span>
                  <h2 ref={heading} tabIndex={-1}>
                    Find the thread
                  </h2>
                  <p>
                    Tap a star, or start from one of these. Search finds
                    anything in the sky.
                  </p>
                  <ul className="item-rows starting-points">
                    {rankNodes(page.nodes, page.edges, knowledge.pins)
                      .filter((n) => n.type !== "theme")
                      .slice(0, 4)
                      .map((n) => (
                        <li key={n.id}>
                          <button
                            className="row-main"
                            onClick={() => choose(n.id)}
                          >
                            <KindIcon node={n} />
                            <span className="row-title">{n.title}</span>
                          </button>
                        </li>
                      ))}
                  </ul>
                  <details className="knowledge-list">
                    <summary>Browse all {filtered.length} items</summary>
                    {filtered.length > browseCount && (
                      <button onClick={() => setBrowseCount((n) => n + 50)}>
                        Show 50 more items
                      </button>
                    )}
                    <div aria-label="Accessible knowledge list">
                      {filtered.slice(0, browseCount).map((n) => (
                        <button key={n.id} onClick={() => choose(n.id)}>
                          {n.title}
                          <small>
                            {sourceName(n.provenance.sourceId)} · {kindName(n)}
                          </small>
                        </button>
                      ))}
                    </div>
                  </details>
                  <div className="graph-refresh">
                    <button
                      disabled={knowledge.busy || busy}
                      onClick={() => void knowledge.refresh()}
                    >
                      {" "}
                      {knowledge.busy ? "Refreshing…" : "Refresh sources"}
                    </button>
                    {Object.values(page.discoveryCursors ?? {}).some(
                      Boolean,
                    ) && (
                      <button
                        disabled={knowledge.busy || busy}
                        onClick={() => void knowledge.discoverMore()}
                      >
                        Discover more
                      </button>
                    )}
                    {session?.demo && (
                      <button
                        disabled={knowledge.busy || busy}
                        onClick={() => {
                          session.demo!.advance();
                          void knowledge.refresh();
                        }}
                      >
                        Add sample records
                      </button>
                    )}
                    <span role="status">
                      {knowledge.error ||
                        (knowledge.lastRefresh
                          ? "Checked " +
                            new Date(knowledge.lastRefresh).toLocaleTimeString(
                              [],
                              {
                                hour: "2-digit",
                                minute: "2-digit",
                              },
                            ) +
                            (page.completeness === "partial"
                              ? " · partial source coverage"
                              : " · loaded sources checked")
                          : "Discovering source records…")}
                    </span>
                    <span className="source-key">
                      {[
                        ...new Set(visible.map((n) => n.provenance.sourceId)),
                      ].map((s) => (
                        <span key={s}>{sourceName(s)}</span>
                      ))}
                    </span>
                  </div>
                </>
              ))}
            {!starSheet && loadMore}
            {!phone && sourceDetails}
          </>
        )}
      </aside>
      {/* Documents and memories open in a reader with room to read, beside
          the panel, instead of inside it. */}
      {sourceDocument && (
        <section
          className={`explorer-reader${preview || dashboardStar ? " framed" : ""}${!preview && !reading && !dataStar && !dashboardStar && !sourceDocument.resource.content ? " bare" : ""}`}
          aria-label="Source reader"
        >
          {/* One slim row, so the document below gets the height. */}
          <header className="reader-bar">
            <button
              className="back-link"
              onClick={() => setDocumentId(null)}
              aria-label="Close the reader"
            >
              <ArrowLeft size={15} /> <span className="reader-label">Back</span>
            </button>
            <div className="reader-title">
              <span className="eyebrow">
                {dashboardStar
                  ? sourceDocument.provenance.demo
                    ? "SAMPLE DASHBOARD"
                    : "DASHBOARD"
                  : `${
                      dataStar || fromEngine
                        ? (sourceDocument.groups?.[0]?.label ??
                          sourceName(sourceDocument.provenance.sourceId))
                        : sourceName(sourceDocument.provenance.sourceId)
                    } · ${
                      sourceDocument.provenance.demo
                        ? "SAMPLE SOURCE"
                        : dataStar
                          ? "READINGS"
                          : "SOURCE RECORD"
                    }`}
              </span>
              <h2
                ref={readerHeading}
                tabIndex={-1}
                title={sourceDocument.title}
              >
                {sourceDocument.title}
              </h2>
            </div>
            {originalLink && !externalDriveFile && (
              <a
                className="secondary-action reader-open"
                href={originalLink}
                target="_blank"
                rel="noopener noreferrer"
              >
                <span className="reader-label">Open original</span>{" "}
                <ExternalLink size={14} aria-hidden="true" />
              </a>
            )}
            {original && (
              <a
                className="secondary-action reader-open"
                href={originalPath(original.id, true)}
                download={original.name}
                title={`Download ${original.name}`}
              >
                <span className="reader-label">Download</span>{" "}
                <Download size={14} aria-hidden="true" />
              </a>
            )}
            {dashboardStar && (
              <div className="reader-actions">
                {dashboardScreen && (
                  <DashboardSizeButton
                    onClick={() =>
                      dashboardScreen.fullScreen(
                        dashboardStar.resource.identity.externalId,
                      )
                    }
                  />
                )}
                <div ref={setActionSlot} />
              </div>
            )}
          </header>
          {dashboardStar && session?.dashboard ? (
            <Suspense
              fallback={
                <p className="source-content" aria-busy="true">
                  Opening this dashboard…
                </p>
              }
            >
              <DashboardView
                id={dashboardStar.resource.identity.externalId}
                session={session}
                {...dashboardParts}
                toolbar={{
                  slot: actionSlot,
                  screen: dashboardScreen,
                }}
                onOpenStar={(id) => {
                  // A mark on the page leads back into the sky, to a star on the map;
                  // one that names a saved dashboard opens that dashboard full screen.
                  const to = markLeadsTo(
                    id,
                    (d) => dashboardScreen?.saved?.(d) ?? false,
                    (star) => knownIds.has(star),
                  );
                  if (!to) return;
                  if ("dashboard" in to) dashboardScreen?.fullScreen(to.dashboard);
                  else choose(to.star);
                }}
              />
            </Suspense>
          ) : externalDriveFile ? (
            <div className="reader-text google-file-original">
              {canOpenInBrowser ? (
                <>
                  <a
                    className="secondary-action"
                    href={originalLink}
                    rel="noreferrer"
                    onClick={() => onOpenOriginal?.(sourceDocument.id)}
                  >
                    Open original <ExternalLink size={14} aria-hidden="true" />
                  </a>
                  <p>Use your Google account in the browser to access this file.</p>
                </>
              ) : <p>Google Drive previews require another site. Copy this file link into a browser signed in to Google.</p>}
              <label>
                Original file link
                <input type="url" readOnly value={originalLink} onFocus={(event) => event.currentTarget.select()} />
              </label>
            </div>
          ) : preview ? (
            <iframe
              className="source-preview"
              src={preview}
              title={`${sourceDocument.title} in Google Drive`}
              referrerPolicy="no-referrer"
              sandbox="allow-scripts allow-same-origin allow-popups allow-popups-to-escape-sandbox allow-forms allow-downloads"
            />
          ) : dataStar ? (
            <div className="reader-text">
              <DataView id={dataStar.id} read={session?.data} />
            </div>
          ) : original && session?.original ? (
            <DocumentView
              original={original}
              text={opened?.text ?? ""}
              read={session.original}
              title={sourceDocument.title}
            />
          ) : noteText !== null ? (
            <div className="reader-text">
              <Markdown
                className="source-content"
                text={noteText}
                link={noteLink}
                open={follow}
              />
            </div>
          ) : (
            <div className="reader-text">
              <p
                className="source-content"
                aria-busy={opened?.status === "loading"}
              >
                {opened?.status === "ready"
                  ? opened.text
                  : opened?.status === "loading"
                    ? fromEngine
                      ? "Reading this record from the Rhythm engine…"
                      : `Reading this ${textKind} from ${origin}…`
                    : opened
                      ? fromEngine
                        ? "This record's text is unavailable right now. Try again later."
                        : `This ${textKind}'s text is unavailable right now. Try again later.`
                      : (sourceDocument.resource.content ??
                        (sourceDocument.provenance.demo
                          ? "Source unavailable."
                          : "This graph retains citation metadata, not the document body."))}
              </p>
            </div>
          )}
          {!dashboardStar && !externalDriveFile && (
            <p className="source-meta">
              {sourceDocument.provenance.demo
                ? "Fictional records have no original file or source link."
                : preview
                  ? "Google Drive controls this preview. If it stays blank or asks for sign-in or access, use Open original."
                  : dataStar
                    ? "Read from the Rhythm engine just now: each measurement's latest reading and daily lows, averages and highs for the last 90 days. Not saved by the app."
                    : original
                      ? `The file as it was added, from the Rhythm engine's archive${opened?.modifiedAt ? ` · last changed ${opened.modifiedAt.slice(0, 10)}` : ""}. Not saved by the app.`
                      : opened?.status === "ready"
                        ? `Read from ${fromEngine ? "the Rhythm engine" : origin} just now${opened.modifiedAt ? ` · last ${fromEngine ? "changed" : "edited"} ${opened.modifiedAt.slice(0, 10)}` : ""}. Not saved by the app.`
                        : "The original source controls access to its contents."}
            </p>
          )}
          {/* Lock… for the person's own Private upload (docs/security.md, Locked things); the engine takes no other. */}
          {original &&
            session?.original &&
            me &&
            sourceDocument.resource.owner === me &&
            sourceDocument.resource.access.scope === "private" &&
            sourceDocument.resource.identity.externalId.startsWith("upload:") &&
            !sourceDocument.resource.identity.externalId.includes("#part:") && (
              <LockFile
                id={original.id}
                name={original.name}
                format={original.format}
                bytes={original.bytes}
                read={session.original}
              />
            )}
        </section>
      )}
      {memoriesShown && memories && memoryClient && (
        <MemoryView
          key={memories.nonce}
          client={memoryClient}
          start={memories.start}
          startProject={memories.project}
          startBrief={memories.brief}
          back={memoryBack}
          onClose={leaveMemories}
          onSaved={onRebuild}
        />
      )}
    </section>
  );
}
