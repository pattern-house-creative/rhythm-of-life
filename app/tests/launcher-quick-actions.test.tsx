import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { expect, it, vi } from "vitest";
import fixture from "../../contracts/fixtures/app_dashboards.dashboard.example.json";
import { cleanDashboard, type DashboardWriteRecord } from "../src/dashboards";
import LauncherPreview from "../src/LauncherPreview";
import * as studio from "../src/studioProtocol";

const base = cleanDashboard(fixture)!;
const board = { ...base, html: '<meta name="rhythm-launcher-check" content="garden:watered">',
  editsAllowed: true, writes: [{ name: "garden", kind: "log" as const, log: "garden", subject: "household" }] };
const data = { asOf: board.savedAt, dashboard: { id: board.id, version: board.version }, feeds: {} };
const write: DashboardWriteRecord = { id: "check-1", dashboard: board.id, version: board.version, kind: "log", name: "garden",
  summary: "Garden watered", writtenAt: data.asOf, undoneAt: null };

it("gates the declared check by version permission, reports the server result, and undoes the exact record", async () => {
  const session = {
    dashboard: vi.fn(async () => board), dashboardData: vi.fn(async () => data),
    dashboardWrite: vi.fn(async () => ({ ok: true as const, write })),
    dashboardUndo: vi.fn(async () => ({ ok: true as const, write: { ...write, undoneAt: data.asOf } })),
  };
  const readonly = render(<LauncherPreview id={board.id} session={session}/>);
  await screen.findByText(board.title);
  expect(screen.queryByRole("button", { name: /check off/i })).toBeNull();
  readonly.unmount();
  session.dashboard.mockResolvedValueOnce({ ...board, editsAllowed: false });
  const disabled = render(<LauncherPreview interactive id={board.id} session={session}/>);
  expect(await screen.findByRole("button", { name: /check off/i })).toBeDisabled();
  disabled.unmount();
  render(<LauncherPreview interactive id={board.id} session={session}/>);
  const check = await screen.findByRole("button", { name: /check off watered/i });
  fireEvent.click(check);
  expect(await screen.findByText("Garden watered")).toBeVisible();
  expect(session.dashboardWrite).toHaveBeenCalledWith(board.id, board.version, "garden", { check: "watered" });
  fireEvent.click(screen.getByRole("button", { name: "Undo" }));
  expect(await screen.findByText("Undone · Garden watered")).toBeVisible();
  expect(session.dashboardUndo).toHaveBeenCalledWith(write.id);
  session.dashboardWrite.mockRejectedValueOnce(new Error("offline"));
  fireEvent.click(screen.getByRole("button", { name: /check off watered/i }));
  expect(await screen.findByText(/result unconfirmed/i)).toBeVisible();
  expect(screen.queryByRole("button", { name: "Undo" })).toBeNull();
});

it("applies a declared read-only filter only after the preview acknowledges its revision", async () => {
  vi.spyOn(studio, "studioCall").mockResolvedValue([{id:"period",label:"Period",kind:"filter",options:["Week","Month"],initial:"Week"}]);
  const ports: { onmessage: ((e: {data: unknown}) => void) | null; postMessage: ReturnType<typeof vi.fn> }[] = [];
  vi.stubGlobal("MessageChannel", class {
    port1 = {onmessage:null, postMessage:vi.fn(), close:vi.fn()};
    port2 = {};
    constructor() { ports.push(this.port1); }
  });
  const session = { dashboard: async () => ({ ...board, html:'<meta name="rhythm-launcher-preview" content="1">' }),
    dashboardData: async () => data };
  render(<LauncherPreview interactive id={board.id} session={session}/>);
  const frame = await screen.findByTitle(board.title + " launcher preview");
  if (!ports.length) fireEvent.load(frame);
  const port = ports.at(-1)!;
  await act(() => port.onmessage?.({data:{type:"ready", selectionRevision:0}}));
  fireEvent.change(await screen.findByLabelText("Period"), {target:{value:"Month"}});
  await waitFor(() => expect(port.postMessage).toHaveBeenCalledWith(expect.objectContaining({
    payload:expect.objectContaining({edits:false, selection:{revision:1,values:{period:"Month"}}})
  })));
  expect(screen.queryByText("Changed dashboard selection")).toBeNull();
  await act(() => port.onmessage?.({data:{type:"ready",selectionRevision:1}}));
  expect(await screen.findByText("Changed dashboard selection")).toBeVisible();
});
