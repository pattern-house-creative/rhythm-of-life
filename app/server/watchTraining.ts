import { activityName, workoutDistance } from "../src/activity.js";
import { cleanDashboardData, dashboardIdValid } from "../src/dashboards.js";
import { mapAdditionalHealth } from "./additionalHealth.js";
import { settings } from "./config.js";
import { callTool } from "./engine.js";
import { json } from "./http.js";
import { watchProjection, watchReadError } from "./watch.js";
import { watchSubject } from "./watchSession.js";
import { watchDay, wristText } from "./watchDay.js";
import { sessionOn } from "./watchTrainingPlan.js";

export const handleWatchTraining = watchProjection("training", readTraining);
async function readTraining(
  request: Request,
  fetcher: typeof fetch,
  clock: () => number,
) {
  const id = process.env.RHYTHM_WATCH_TRAINING_DASHBOARD,
    subject = watchSubject();
  if (!id || !dashboardIdValid(id) || !subject) return json({}, 503);
  const [planResult, garmin] = await Promise.allSettled([
    callTool("app_dashboards", { id, data: true }, request.signal, fetcher),
    callTool("app_garmin_summary", { subject }, request.signal, fetcher),
  ]);
  const now = clock(),
    zone = settings().timezone,
    schedule = watchDay(now, zone);
  try {
    if (
      garmin.status === "rejected" &&
      settings().viewersRequired &&
      watchReadError(garmin.reason).status === 403
    )
      return json({}, 403);
    if (planResult.status === "rejected")
      return watchReadError(planResult.reason);
    const dashboard = cleanDashboardData(planResult.value);
    const plan =
      dashboard && dashboard.dashboard.id === id && dashboard.feeds.plan;
    if (
      !plan ||
      plan.kind !== "contents" ||
      plan.format !== "markdown" ||
      plan.status !== "ok" ||
      plan.truncated !== false ||
      typeof plan.text !== "string" ||
      typeof plan.title !== "string"
    )
      return json({}, 503);
    const planned = sessionOn(plan.text, plan.title, schedule.day);
    let detail = "Garmin unavailable",
      recovery = "",
      sync = "";
    if (
      garmin.status === "fulfilled" &&
      garmin.value.subject === subject &&
      garmin.value.today === schedule.day
    ) {
      try {
        const data = mapAdditionalHealth(
          garmin.value,
          "garmin",
          new Date(now).toISOString(),
        );
        const today = data.workouts.filter(
          (w) =>
            w.multisport !== "parent" &&
            w.provenance.calendarDate === schedule.day,
        );
        const last = today[0];
        if (last) {
          const distance = workoutDistance(last, false);
          detail =
            "Logged: " +
            activityName(last) +
            (distance ? " " + distance : "") +
            (today.length > 1 ? " +" + (today.length - 1) : "");
        } else if (data.workoutsCoverage?.complete) detail = "None logged";
        else detail = "Log incomplete";
        const hr = data.recovery.metrics?.restingHeartRate;
        if (
          hr?.status === "available" &&
          hr.value !== null &&
          hr.value > 0 &&
          hr.value <= 250 &&
          hr.provenance.calendarDate === schedule.day
        )
          recovery = "Resting HR " + Math.round(hr.value) + " bpm";
        const synced = garmin.value.lastSyncedAt;
        if (typeof synced === "string" && Date.parse(synced) <= now) {
          const stamp = new Intl.DateTimeFormat("en-GB", {
            timeZone: zone,
            month: "short",
            day: "numeric",
            hour: "2-digit",
            minute: "2-digit",
          }).format(Date.parse(synced));
          sync = "Sync " + stamp;
        }
      } catch {
        /* Keep the readable plan if Garmin cannot verify its summary. */
      }
    }
    return json({
      ...schedule,
      asOf: schedule.checked,
      title: planned ? "Plan: " + planned : "No plan today",
      detail: wristText(detail, 52),
      recovery,
      sync,
    });
  } catch {
    return json({}, 503);
  }
}
