import { glucoseTrend } from "../src/trend.js";
import { object } from "../src/validation.js";
import { callTool } from "./engine.js";
import { mapLiveGlucose } from "./glucose.js";
import { mapAdditionalHealth } from "./additionalHealth.js";
import { json } from "./http.js";
import { watchGuard, watchReadError, watchSubject } from "./watch.js";

export function handleWatchGlucose(
  request: Request,
  fetcher = fetch,
  clock = Date.now,
) {
  return readWatchGlucose(request, "GLUCOSE", fetcher, clock);
}

export function handleWatchGlucoseNow(
  request: Request,
  fetcher = fetch,
  clock = Date.now,
) {
  return readWatchGlucose(request, "GLUCOSE_NOW", fetcher, clock);
}

// One exact reading per five-minute slot, ending at the latest observation.
// Preserve real times so the watch can leave gaps in the line.
function recentChart(
  samples: { timestamp: string; value: number }[],
  at: number,
  value: number,
) {
  const slots = new Map<number, [number, number]>();
  for (const sample of samples) {
    const seconds = Math.floor(Date.parse(sample.timestamp) / 1000);
    const age = at - seconds;
    if (age < 0 || age > 3600) continue;
    slots.set(Math.floor(age / 300), [seconds, Math.round(sample.value)]);
  }
  slots.set(0, [at, value]);
  return slots.size >= 2 ? [...slots.values()] : [];
}

async function readWatchGlucose(
  request: Request,
  feature: "GLUCOSE" | "GLUCOSE_NOW",
  fetcher: typeof fetch,
  clock: () => number,
) {
  const denied = watchGuard(request, feature);
  if (denied)
    return feature === "GLUCOSE_NOW" && denied.status === 503
      ? json({}, 403)
      : denied;
  const subject = watchSubject();
  const widget = feature === "GLUCOSE_NOW";
  if (!subject) return json({}, widget ? 403 : 503);
  const read = (tool: "app_latest_glucose" | "app_recent_glucose") =>
    callTool(tool, { subject }, request.signal, fetcher);
  try {
    const latest = await read("app_latest_glucose");
    const now = clock(),
      iso = new Date(now).toISOString();
    if (
      latest.complete !== true ||
      latest.demo === true ||
      latest.selection !== "latest" ||
      latest.subject !== subject ||
      !Array.isArray(latest.rows) ||
      latest.rows.length > 1
    )
      return json({}, 502);
    const current = mapLiveGlucose(latest.rows, subject, iso, true);
    const timestamp = current.provenance.observedAt;
    if (
      !timestamp ||
      Date.parse(timestamp) > now ||
      current.value === null ||
      current.value < 40 ||
      current.value > 400 ||
      current.provenance.demo
    )
      return json({ source: "missing" });
    const observed = Math.floor(Date.parse(timestamp) / 1000);
    const mgdl = Math.round(current.value);
    let trend = null;
    let chart: [number, number][] = [];
    const showChart = widget && now - Date.parse(timestamp) < 3600000;
    if (!current.limit && (current.status === "available" || showChart)) {
      try {
        const h = await read("app_recent_glucose");
        if (
          h.complete === true &&
          h.subject === subject &&
          h.demo !== true &&
          !("series" in h) &&
          Array.isArray(h.rows)
        ) {
          const rows = h.rows.filter(
            (r) =>
              object(r) &&
              r.provider === current.provenance.sourceId &&
              r.demo !== true &&
              typeof r.quality === "string" &&
              !r.quality.includes("comparison="),
          );
          const history = mapAdditionalHealth({ ...h, rows }, "history", iso);
          const samples = history.glucose.samples.filter(
            (s) => s.value >= 40 && s.value <= 400,
          );
          if (
            samples.some(
              (s) =>
                Date.parse(s.timestamp) === Date.parse(timestamp) &&
                s.value !== current.value,
            )
          )
            throw new Error("Inconsistent latest and history");
          if (widget) chart = recentChart(samples, observed, mgdl);
          trend = glucoseTrend({ timestamp, value: current.value }, samples, {
            now,
          });
        }
      } catch (error) {
        if (widget && watchReadError(error).status === 403)
          return json({}, 403);
        /* An unavailable comparison leaves just the observed value. */
      }
    }
    return json({
      source: "available",
      mgdl,
      ...(current.limit ? { limit: current.limit } : {}),
      observed,
      trend: trend ? (trend.direction ?? "steady") : null,
      arrows: trend?.arrows ?? 0,
      ...(widget && chart.length ? { chart } : {}),
    });
  } catch (error) {
    return watchReadError(error);
  }
}
