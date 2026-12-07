import { cleanInsights, currentInsight, shownSince } from "../src/insights.js";
import { dayIn } from "../src/timeLabel.js";
import { settings } from "./config.js";
import { callTool } from "./engine.js";
import { json } from "./http.js";
import { watchProjection, watchReadError } from "./watch.js";
import { watchDay, wristText } from "./watchDay.js";

// The daily insight is the household's already-curated single focus. Return
// only its title and short summary; feedback and linked source records stay off the watch.
export const handleWatchDaily = watchProjection("daily", readDaily);
async function readDaily(
  request: Request,
  fetcher: typeof fetch,
  clock: () => number,
) {
  try {
    const result = await callTool(
      "app_insights",
      { limit: 50 },
      request.signal,
      fetcher,
    );
    const insights = cleanInsights(result);
    if (
      !Array.isArray(result.insights) ||
      insights.length !== result.insights.length
    )
      return json({}, 502);
    const now = clock(),
      zone = settings().timezone,
      schedule = watchDay(now, zone);
    const insight = currentInsight(insights, now);
    const since = insight && shownSince(insight, now);
    if (
      insight &&
      since !== null &&
      since <= now &&
      dayIn(since, zone) === schedule.day
    )
      return json({
        ...schedule,
        asOf: Math.floor(since / 1000),
        title: wristText(insight.title, 60),
        detail: wristText(insight.summary, 96),
      });
    return json({
      ...schedule,
      asOf: schedule.checked,
      title: "No insight today",
      detail: "",
    });
  } catch (error) {
    return watchReadError(error);
  }
}
