import {
  useCallback,
  useEffect,
  useId,
  useLayoutEffect,
  useRef,
  useState,
} from "react";
import type { KeyboardEvent } from "react";
import { Camera, Download, FileText } from "lucide-react";
import type { Dashboard, DashboardData } from "./dashboards";
import { SelectionFields } from "./dashboardControls";
import { instanceTimeZone } from "./instance";
import { PageFrame } from "./PageFrame";
import { snapshotLimits } from "./dashboardFrame";
import {
  canMakePdf,
  composeSnapshot,
  saveSnapshot,
  snapshotAnswer,
  snapshotAnswerMs,
  snapshotFileName,
  snapshotLabel,
  snapshotPdf,
  snapshotScale,
  snapshotSettleMs,
  snapshotViewports,
  snapshotWhy,
} from "./snapshot";
import type { SnapshotFormat, SnapshotWidth } from "./snapshot";
import { shareOp } from "./sharingStore";
import type { SharingState } from "./sharingStore";
import type { Control } from "./studioProtocol";
import "./Sharing.css";
import "./Snapshot.css";

type Values = Record<string, unknown>;
const widthWords: Record<SnapshotWidth, string> = {
  phone: "Phone",
  desktop: "Desktop",
};
const refused = "A snapshot changes nothing.";
const fallbackBackground = "#101a22";

// A snapshot made, kept in memory while this page is open: the files, never sent anywhere.
interface Made {
  png: Blob;
  pdf: Blob | null;
  label: string;
  at: number;
  width: SnapshotWidth;
  cut: boolean;
}
// The sheet as it was left on a dashboard's version, kept in memory only, as the Share sheet's is (sharingStore.ts): the
// settings menu closes when the window loses focus (a browser's own download prompt can take it), so opening it again
// finds the sheet and the snapshot as they were. Gone after Done, a reload, or 15 minutes.
interface Kept {
  open: boolean;
  width: SnapshotWidth;
  values: Values | null;
  made: Made | null;
  keptAt: number;
}
const kept = new Map<string, Kept>();
const keptMs = 15 * 60_000;
function keptSheet(key: string) {
  const k = kept.get(key);
  if (k && Date.now() - k.keptAt > keptMs) kept.delete(key);
  return kept.get(key) ?? null;
}
let asks = 0;
type Outcome =
  | { kind: "answer"; answer: unknown }
  | { kind: "timeout" }
  | { kind: "failed"; reason: string };

// The still frame, at the width chosen, drawn small in the sheet while it draws (docs/dev/screens.md 10.13). It is
// inert: nothing in it takes a pointer or the focus, so the menu stays open, and the page reaches nothing past itself
// (PageFrame `still`). Drawn, it settles a moment, then is asked once for its snapshot; the first outcome is the only.
function SnapshotStage({
  dashboard,
  data,
  edits,
  values,
  width,
  onOutcome,
}: {
  dashboard: Dashboard;
  data: DashboardData;
  edits: boolean;
  values: Values | null;
  width: SnapshotWidth;
  onOutcome: (outcome: Outcome) => void;
}) {
  const view = snapshotViewports[width];
  const box = useRef<HTMLDivElement>(null);
  const [room, setRoom] = useState(0);
  const [drawn, setDrawn] = useState(false);
  const [ask, setAsk] = useState<{ id: number; scale: number }>();
  const [selection] = useState(() =>
    values ? { revision: 1, values } : undefined,
  );
  const told = useRef(onOutcome);
  useLayoutEffect(() => {
    told.current = onOutcome;
  });
  // The first outcome is the only one.
  const [finish] = useState(() => {
    let done = false;
    return (outcome: Outcome) => {
      if (done) return;
      done = true;
      told.current(outcome);
    };
  });
  // Small enough to show whole, and in sight: a frame scrolled out of sight may not be drawn at all.
  useLayoutEffect(() => {
    setRoom(box.current?.clientWidth ?? 0);
    box.current?.scrollIntoView({ block: "nearest" });
  }, []);
  const fit = room ? Math.min(1, room / view.width, 240 / view.height) : 0.25;
  useEffect(() => {
    if (!drawn) return;
    const settle = setTimeout(
      () => setAsk({ id: ++asks, scale: snapshotScale }),
      snapshotSettleMs,
    );
    return () => clearTimeout(settle);
  }, [drawn]);
  useEffect(() => {
    if (!ask) return;
    const late = setTimeout(
      () => finish({ kind: "timeout" }),
      snapshotAnswerMs,
    );
    return () => clearTimeout(late);
  }, [ask, finish]);
  return (
    <div
      ref={box}
      className="snapshot-stage"
      style={{ height: Math.ceil(view.height * fit) }}
      inert
      aria-hidden="true"
    >
      <div
        className="snapshot-stage-frame"
        style={{
          width: view.width,
          height: view.height,
          left: Math.max(0, (room - view.width * fit) / 2),
          transform: `scale(${fit})`,
        }}
      >
        <PageFrame
          still
          dashboard={dashboard}
          data={data}
          edits={edits}
          drawn={drawn}
          hidden={false}
          onDrawn={() => setDrawn(true)}
          onFail={(reason) => finish({ kind: "failed", reason })}
          onStopped={(reason) => finish({ kind: "failed", reason })}
          onOpenStar={() => undefined}
          onWrite={(_name, _change, reply) =>
            reply({ ok: false, reason: refused })
          }
          selection={selection}
          snapshotAsk={ask}
          onSnapshot={(answer) => finish({ kind: "answer", answer })}
        />
      </div>
    </div>
  );
}

// The made snapshot as the person will save it, from memory: its address lasts as long as its image is shown.
function Preview({ made }: { made: Made }) {
  const { png } = made;
  const show = useCallback(
    (img: HTMLImageElement | null) => {
      if (!img) return;
      const url = URL.createObjectURL(png);
      img.src = url;
      return () => URL.revokeObjectURL(url);
    },
    [png],
  );
  return (
    <div className="snapshot-preview">
      <img ref={show} alt={made.label} />
    </div>
  );
}

// Snapshot, in a dashboard's settings menu beside Share, where the host offers Share (never the launcher's reader,
// never Studio), whether or not sharing is on (design 6.7). It opens in place in the menu: a width, the page's own
// controls (a tab, a filter) as the reader has them, then a still image of the page made in this browser from a frame
// of its own, shown before it is saved as a PNG or a PDF of the same image, labelled "Snapshot of <title>, <date time>,
// not live". Nothing is uploaded and no access is made; while drawing, nothing is asked of any server. Saving notes in
// the dashboard's share, if it has one now, that a snapshot was saved (its title, time and format), never the image.
export function SnapshotItem({
  dashboard,
  data,
  edits,
  controls,
  values,
  sharing,
}: {
  dashboard: Dashboard;
  // What the reader has read, drawn as it is: a snapshot reads nothing again.
  data: DashboardData | null;
  edits: boolean;
  controls: Control[];
  values: Values;
  sharing: SharingState;
}) {
  const key = `${dashboard.id}:${dashboard.version}`;
  const before = keptSheet(key);
  const [open, setOpen] = useState(before?.open ?? false);
  const [width, setWidth] = useState<SnapshotWidth>(before?.width ?? "phone");
  const [chosen, setChosen] = useState<Values | null>(before?.values ?? null);
  const [made, setMade] = useState<Made | null>(before?.made ?? null);
  // While drawing: what is drawn, as it was when Make snapshot was pressed.
  const [drawing, setDrawing] = useState<{
    data: DashboardData;
    edits: boolean;
    values: Values | null;
    width: SnapshotWidth;
  } | null>(null);
  // Between the page's answer and the image: decoding, labelling, writing the files.
  const [composing, setComposing] = useState(false);
  const [note, setNote] = useState("");
  const [failed, setFailed] = useState("");
  const sheetId = useId();
  const widthName = useId();
  const trigger = useRef<HTMLButtonElement>(null);
  const first = useRef<HTMLInputElement>(null);
  const shown = useRef<HTMLDivElement>(null);
  useEffect(() => {
    kept.set(key, {
      open,
      width,
      values: chosen,
      made,
      keptAt: Date.now(),
    });
    if (!open && !made) kept.delete(key);
  }, [key, open, width, chosen, made]);
  const choosing = open && !made && !drawing && !composing;
  useEffect(() => {
    if (choosing) first.current?.focus({ preventScroll: true });
  }, [choosing]);
  const madeAt = made?.at;
  useEffect(() => {
    if (madeAt) shown.current?.focus({ preventScroll: true });
  }, [madeAt]);

  const timeZone = instanceTimeZone();
  // The page's controls as the reader has them, unless chosen here.
  const current = chosen ?? values;
  const share =
    sharing.phase === "on"
      ? sharing.shares.find(
          (s) => s.dashboard === dashboard.id && s.state !== "ended",
        )
      : undefined;

  const make = () => {
    if (!data) return;
    setFailed("");
    setNote("");
    setDrawing({
      data,
      edits,
      values: controls.length ? current : null,
      width,
    });
  };
  const drew = async (outcome: Outcome) => {
    const w = drawing?.width ?? width;
    const at = drawing ? Date.parse(drawing.data.asOf) : NaN;
    setDrawing(null);
    if (outcome.kind === "timeout") return setFailed(snapshotWhy("timeout"));
    if (outcome.kind === "failed")
      return setFailed(snapshotWhy("failed", outcome.reason));
    const answer = snapshotAnswer(outcome.answer, {
      width: snapshotViewports[w].width,
      scale: snapshotScale,
    });
    if (!answer) return setFailed(snapshotWhy("unreadable"));
    if (!answer.ok) return setFailed(snapshotWhy(answer));
    // The time the data it shows was read, which is the time it shows.
    const when = Number.isFinite(at) ? at : Date.now();
    const label = snapshotLabel(dashboard.title, new Date(when), timeZone);
    const background =
      getComputedStyle(document.documentElement)
        .getPropertyValue("--ui-night")
        .trim() || fallbackBackground;
    setComposing(true);
    const composed = await composeSnapshot(answer, label, background).catch(
      () => null,
    );
    const pdf =
      composed && canMakePdf()
        ? await snapshotPdf(composed).catch(() => null)
        : null;
    setComposing(false);
    if (!composed) return setFailed(snapshotWhy("unreadable"));
    setMade({
      png: composed.png,
      pdf,
      label,
      at: when,
      width: w,
      cut: composed.cut,
    });
  };
  const save = async (format: SnapshotFormat) => {
    if (!made) return;
    const file = format === "png" ? made.png : made.pdf;
    if (!file) return;
    saveSnapshot(
      file,
      snapshotFileName(dashboard.title, new Date(made.at), format, timeZone),
    );
    const saved = `Saved the ${format.toUpperCase()} to this device.`;
    setNote(saved);
    // Only a dashboard shared now has a history to note it in: for any other, nothing is asked of any server.
    if (!share) return;
    const reply = await shareOp({
      op: "snapshot",
      dashboard: dashboard.id,
      version: dashboard.version,
      format,
      width: made.width,
    });
    if (reply?.enabled && reply.ok && "recorded" in reply)
      setNote(reply.recorded ? `${saved} Its share’s history notes it.` : saved);
    else
      setNote(
        `${saved} Its share’s history couldn’t note it${reply?.enabled && !reply.ok ? `: ${reply.reason}` : "."}`,
      );
  };
  // Escape closes the sheet, not the whole menu, and focus goes back to Snapshot.
  const escape = (e: KeyboardEvent) => {
    if (e.key !== "Escape") return;
    e.preventDefault();
    e.stopPropagation();
    setDrawing(null);
    setOpen(false);
    setNote("");
    trigger.current?.focus({ preventScroll: true });
  };

  if (made)
    return (
      <section
        className="dashboard-edit-sheet share-sheet snapshot-sheet"
        aria-label={`Snapshot of ${dashboard.title}`}
      >
        <div ref={shown} tabIndex={-1} className="snapshot-made">
          <h3 className="share-heading">
            Snapshot, {widthWords[made.width].toLowerCase()} width
          </h3>
          <Preview made={made} />
        </div>
        {made.cut && (
          <p className="edit-scope">
            The page is longer than a snapshot holds: it is cut{" "}
            {snapshotLimits.height.toLocaleString("en-GB")} pixels down.
          </p>
        )}
        <div className="share-buttons">
          <button type="button" onClick={() => void save("png")}>
            <Download size={15} aria-hidden="true" /> Save PNG
          </button>
          {made.pdf && (
            <button type="button" onClick={() => void save("pdf")}>
              <FileText size={15} aria-hidden="true" /> Save PDF
            </button>
          )}
        </div>
        {!made.pdf && (
          <p className="edit-scope">
            This browser can’t write a PDF here, so only the PNG is offered.
          </p>
        )}
        <p className="edit-scope">
          Made in this browser and saved only to this device. Nothing is
          uploaded and no one gets access.
        </p>
        <small role="status">{note}</small>
        <div className="share-buttons">
          <button
            type="button"
            onClick={() => {
              setMade(null);
              setNote("");
            }}
          >
            Make another
          </button>
          <button
            type="button"
            onClick={() => {
              setMade(null);
              setOpen(false);
              setNote("");
              trigger.current?.focus({ preventScroll: true });
            }}
          >
            Done
          </button>
        </div>
      </section>
    );

  return (
    <>
      <button
        ref={trigger}
        type="button"
        aria-expanded={open}
        aria-controls={open ? sheetId : undefined}
        onClick={() => {
          setOpen(!open);
          setDrawing(null);
          setFailed("");
          setNote("");
        }}
      >
        <Camera size={16} aria-hidden="true" />
        Snapshot
      </button>
      {open && (
        <section
          id={sheetId}
          className="dashboard-edit-sheet share-sheet snapshot-sheet"
          aria-label="Snapshot of this dashboard"
          onKeyDown={escape}
        >
          {drawing ? (
            <>
              <p role="status">
                Drawing {dashboard.title} at{" "}
                {widthWords[drawing.width].toLowerCase()} width…
              </p>
              <SnapshotStage
                dashboard={dashboard}
                data={drawing.data}
                edits={drawing.edits}
                values={drawing.values}
                width={drawing.width}
                onOutcome={(o) => void drew(o)}
              />
              <button type="button" onClick={() => setDrawing(null)}>
                Stop
              </button>
            </>
          ) : composing ? (
            <p role="status">Making the image…</p>
          ) : (
            <>
              <fieldset className="snapshot-widths">
                <legend>Width</legend>
                {(["phone", "desktop"] as const).map((w, i) => (
                  <label key={w}>
                    <input
                      ref={i === 0 ? first : undefined}
                      type="radio"
                      name={widthName}
                      value={w}
                      checked={width === w}
                      onChange={() => setWidth(w)}
                    />
                    <span>
                      {widthWords[w]}{" "}
                      <small>{snapshotViewports[w].width} px</small>
                    </span>
                  </label>
                ))}
              </fieldset>
              {controls.length > 0 && (
                <div className="share-form snapshot-controls">
                  <SelectionFields
                    controls={controls}
                    values={current}
                    choose={(c, v) => setChosen({ ...current, [c.id]: v })}
                  />
                </div>
              )}
              <p className="edit-scope">
                A still image of the page as drawn, without its map, tiles or
                cards, labelled not live. Made in this browser and saved only to
                this device: nothing is uploaded and no one gets access.
              </p>
              {share && (
                <p className="edit-scope">
                  Its share’s history will note each snapshot saved (title,
                  time and format), not the image.
                </p>
              )}
              {data ? (
                <button type="button" onClick={make}>
                  <Camera size={15} aria-hidden="true" /> Make snapshot
                </button>
              ) : (
                <p className="edit-scope">
                  No data has been read yet, so there is nothing to draw.
                </p>
              )}
              {failed && <p role="alert">{failed}</p>}
            </>
          )}
        </section>
      )}
    </>
  );
}
