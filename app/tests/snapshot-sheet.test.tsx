import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";
import type { ComponentProps } from "react";
import { SnapshotItem } from "../src/SnapshotSheet";
import type { PageFrame } from "../src/PageFrame";
import type { Dashboard, DashboardData } from "../src/dashboards";
import type { SharingState } from "../src/sharingStore";
import type { Control } from "../src/studioProtocol";

// The Snapshot sheet in a dashboard's settings menu (SnapshotSheet.tsx; docs/dev/screens.md 10.13). The still frame and
// the browser's own image work are stood in for here (a real browser runs them: the lane's browser sweep); what is tested
// is the sheet: the width and the page's controls, the frame it makes, the label, the preview before anything is saved,
// saving to the device, the note in a share's history only for a dashboard shared now, and the words when nothing can be
// made. Everything is made up.

type FrameProps = ComponentProps<typeof PageFrame>;
let frame: FrameProps | null = null;
vi.mock("../src/PageFrame", () => ({
  PageFrame: (props: FrameProps) => {
    frame = props;
    return <iframe title={`${props.dashboard.title} dashboard`} />;
  },
}));
const made = {
  png: new Blob([new Uint8Array([137, 80, 78, 71])], { type: "image/png" }),
  rgb: new Uint8Array(3),
  pixels: { width: 1, height: 1 },
  css: { width: 390, height: 960 },
  cut: false,
};
const pdf = new Blob(["%PDF-1.4"], { type: "application/pdf" });
const compose = vi.fn(async (_answer: unknown, label: string, _background: string) => ({ ...made, label }));
const save = vi.fn();
vi.mock("../src/snapshot", async (original) => ({
  ...(await original<typeof import("../src/snapshot")>()),
  composeSnapshot: (a: unknown, l: string, b: string) => compose(a, l, b),
  snapshotPdf: async () => pdf,
  canMakePdf: () => true,
  saveSnapshot: (file: Blob, name: string) => save(file, name),
}));
const shareOp = vi.fn(async (_request: unknown) => ({ enabled: true, ok: true, recorded: true }));
vi.mock("../src/sharingStore", async (original) => ({
  ...(await original<typeof import("../src/sharingStore")>()),
  shareOp: (r: unknown) => shareOp(r),
}));

const id = "abcdabcd-0000-4000-8000-0000000000d2";
const dashboard = {
  id,
  version: 3,
  latest: 3,
  title: "Race Week",
  html: "<p>DEMO</p>",
  feeds: [],
  stars: [],
} as unknown as Dashboard;
const data: DashboardData = {
  asOf: "2026-11-30T12:00:00Z",
  dashboard: { id, version: 3 },
  feeds: {},
};
const tab: Control = { id: "view", label: "View", kind: "tab", options: ["Week", "Month"], initial: "Week" } as Control;
const off: SharingState = { phase: "off" };
const shared = {
  phase: "on",
  status: { address: "https://share.example.invalid", days: 30, maxDays: 90, allowList: { state: "off", checkedAt: null, reason: null } },
  shares: [{ id: "abcdabcd-0000-4000-8000-0000000000e2", dashboard: id, state: "live" }],
  stale: false,
} as unknown as SharingState;

beforeEach(() => {
  frame = null;
  compose.mockClear();
  save.mockClear();
  shareOp.mockClear();
  URL.createObjectURL = vi.fn(() => "blob:made-up");
  URL.revokeObjectURL = vi.fn();
  Element.prototype.scrollIntoView = vi.fn();
});
afterEach(() => vi.useRealTimers());

function sheet(more: { sharing?: SharingState; controls?: Control[]; data?: DashboardData | null; key?: string } = {}) {
  return render(
    <SnapshotItem
      dashboard={{ ...dashboard, id: more.key ?? id }}
      data={more.data === undefined ? data : more.data}
      edits={false}
      controls={more.controls ?? []}
      values={{ view: "Week" }}
      sharing={more.sharing ?? off}
    />,
  );
}
// The frame drew; once it has settled, the sheet asks it, and it answers.
async function draws(answer: (ask: { id: number; scale: number }) => unknown) {
  await waitFor(() => expect(frame).not.toBeNull());
  act(() => frame!.onDrawn());
  await waitFor(() => expect(frame!.snapshotAsk).toBeDefined(), { timeout: 3000 });
  const ask = frame!.snapshotAsk!;
  await act(async () => frame!.onSnapshot!(answer(ask)));
  return ask;
}
const image = (width: number) => (ask: { id: number }) => ({
  type: "snapshot", id: ask.id, ok: true, image: new Blob([new Uint8Array(16)], { type: "image/png" }),
  width, height: 900, full: 900, scale: 2,
});

describe("the Snapshot sheet", () => {
  it("offers a width and the page's own controls, draws a still frame of them, and shows the labelled image before anything is saved", async () => {
    sheet({ controls: [tab], key: "abcdabcd-0000-4000-8000-0000000000a1" });
    fireEvent.click(screen.getByRole("button", { name: "Snapshot" }));
    expect(screen.getByRole("radio", { name: /Phone/ })).toBeChecked();
    fireEvent.click(screen.getByRole("radio", { name: /Desktop/ }));
    fireEvent.change(screen.getByRole("combobox", { name: "View" }), { target: { value: "Month" } });
    expect(screen.getByText(/nothing is uploaded and no one gets access/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Make snapshot" }));
    await waitFor(() => expect(frame).not.toBeNull());
    expect(frame).toMatchObject({ still: true, data, edits: false, selection: { revision: 1, values: { view: "Month" } } });
    expect(screen.getByRole("status")).toHaveTextContent("Drawing Race Week at desktop width");
    // The page's writes are refused; it opens nothing.
    const reply = vi.fn();
    frame!.onWrite("log", { note: "made up" }, reply);
    expect(reply).toHaveBeenCalledWith({ ok: false, reason: "A snapshot changes nothing." });
    await draws(image(1280));
    const preview = await screen.findByRole("img");
    expect(preview).toHaveAttribute("alt", "Snapshot of Race Week, 30 Nov 2026, 12:00, not live");
    expect(compose).toHaveBeenCalledWith(expect.objectContaining({ ok: true, width: 1280 }), "Snapshot of Race Week, 30 Nov 2026, 12:00, not live", expect.any(String));
    expect(save).not.toHaveBeenCalled();
    expect(shareOp).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Save PNG" }));
    expect(save).toHaveBeenCalledWith(made.png, "Snapshot of Race Week 2026-11-30 1200.png");
    fireEvent.click(screen.getByRole("button", { name: "Save PDF" }));
    expect(save).toHaveBeenLastCalledWith(pdf, "Snapshot of Race Week 2026-11-30 1200.pdf");
    // Not shared: nothing is asked of any server.
    expect(shareOp).not.toHaveBeenCalled();
    expect(screen.getByRole("status")).toHaveTextContent("Saved the PDF to this device.");
  });

  it("notes a saved snapshot in its share's history, only for a dashboard shared now", async () => {
    sheet({ sharing: shared });
    fireEvent.click(screen.getByRole("button", { name: "Snapshot" }));
    expect(screen.getByText(/history will note each snapshot saved \(title, time and format\), not the image/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Make snapshot" }));
    await draws(image(390));
    fireEvent.click(await screen.findByRole("button", { name: "Save PDF" }));
    await waitFor(() => expect(shareOp).toHaveBeenCalledWith({ op: "snapshot", dashboard: id, version: 3, format: "pdf", width: "phone" }));
    await waitFor(() => expect(screen.getByRole("status")).toHaveTextContent("Saved the PDF to this device. Its share’s history notes it."));
  });

  it("says why when this browser can't make a faithful image, or the answer isn't one, and makes nothing", async () => {
    sheet({ key: "abcdabcd-0000-4000-8000-0000000000a3" });
    fireEvent.click(screen.getByRole("button", { name: "Snapshot" }));
    fireEvent.click(screen.getByRole("button", { name: "Make snapshot" }));
    await draws((ask) => ({ type: "snapshot", id: ask.id, ok: false, why: "test" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("This browser can't make a faithful snapshot");
    frame = null;
    fireEvent.click(screen.getByRole("button", { name: "Make snapshot" }));
    // Drawn at the wrong width: not taken.
    await draws(image(1280));
    expect(await screen.findByRole("alert")).toHaveTextContent("wasn't an image of the size asked");
    expect(compose).not.toHaveBeenCalled();
    expect(screen.queryByRole("img")).toBeNull();
  });

  it("with no data read yet, offers nothing to draw", () => {
    sheet({ data: null, key: "abcdabcd-0000-4000-8000-0000000000a4" });
    fireEvent.click(screen.getByRole("button", { name: "Snapshot" }));
    expect(screen.queryByRole("button", { name: "Make snapshot" })).toBeNull();
    expect(screen.getByText("No data has been read yet, so there is nothing to draw.")).toBeInTheDocument();
  });
});
