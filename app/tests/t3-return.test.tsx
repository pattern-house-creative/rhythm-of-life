import { render, screen, waitFor } from "@testing-library/react";
import { StrictMode } from "react";
import { afterEach, expect, it, vi } from "vitest";
import { captureReturn, forgetSignIn, pendingSignIn, rememberSignIn, takeReturn } from "../src/t3Return";
import { Connections } from "../src/ConnectionsSection";
import type { ConnectionReply } from "../src/connections";

const id = "00000000-0000-4000-8000-0000000000d1";
const existing = "00000000-0000-4000-8000-0000000000d2";
function attempt(row: string) {
  const redirect = location.origin + "/?rhythm-t3-sign-in=" + id;
  expect(rememberSignIn({ id, redirect, url: "https://t3.example.invalid/approve?state=fixture-state",
    expiresAt: new Date(Date.now() + 600000).toISOString() }, row)).toBe(true);
  return redirect;
}
afterEach(() => { forgetSignIn(); history.replaceState(null, "", "/"); vi.useRealTimers(); });

it.each(["provider:t3", existing])("finishes a return once and keeps the destination for %s", async row => {
  const returned = attempt(row) + "&code=fixture-answer&state=fixture-state";
  expect(JSON.stringify(sessionStorage)).not.toMatch(/fixture-answer|fixture-state|approve/);
  history.replaceState(null, "", returned);
  captureReturn();
  expect(location.search).toBe("");
  expect(location.hash).toBe("#/settings/connections");
  expect(pendingSignIn()).toBeNull();
  const ask = vi.fn(async (): Promise<ConnectionReply> => ({ available: true, ok: true, op: "finish", connection: null, disconnected: null }));
  const load = vi.fn(async () => ({ available: true as const, engine: {version: "1", build: "test"}, protocols: [], connectors: [], connections: [] }));
  const draw = () => <StrictMode><Connections ask={ask} load={load} /></StrictMode>;
  const mounted = render(draw());
  await screen.findByText("Signed in.");
  mounted.rerender(draw());
  await waitFor(() => expect(ask).toHaveBeenCalledTimes(1));
  expect(ask.mock.calls[0][0]).toEqual({ op: "finish", signIn: id, returned });
  captureReturn();
  expect(takeReturn()).toBeNull();
});

it.each(["expired", "cancelled", "mismatched"])("scrubs a %s return without submitting it", reason => {
  vi.useFakeTimers();
  let returned = attempt(existing);
  if (reason === "expired") vi.advanceTimersByTime(600001);
  if (reason === "cancelled") forgetSignIn();
  if (reason === "mismatched") returned = returned.replace(id, existing);
  history.replaceState(null, "", returned + "&code=fixture-answer");
  captureReturn();
  expect(takeReturn()).toHaveProperty("message");
  expect(takeReturn()).toBeNull();
  expect(location.href).not.toContain("fixture-answer");
  expect(JSON.stringify(sessionStorage)).not.toContain("fixture-answer");
});
