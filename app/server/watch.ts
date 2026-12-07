import { createHash, timingSafeEqual } from "node:crypto";
import { settings } from "./config.js";
import { callTool, engineMode, EngineError } from "./engine.js";
import { json, requestGuard } from "./http.js";
import { signInFirst } from "./viewer.js";
import { runAs } from "./viewerScope.js";
import { isWatchScreen, watchSession, watchSetting } from "./watchSession.js";
import type { WatchFeature } from "./watchSession.js";

// A separate, revocable, read-only key for each projection. The app's engine
// credential and its visibility rules stay server-side. Nothing selects a person by URL.
function watchGuard(request: Request, feature: WatchFeature) {
  const denied = requestGuard(request, "GET");
  if (denied) return denied;
  const url = new URL(request.url);
  if (url.protocol !== "https:" || url.search) return json({}, 400);
  const expected = process.env[watchSetting(feature, "SHA256")];
  const supplied = /^Bearer ([a-zA-Z0-9_-]{43})$/.exec(
    request.headers.get("authorization") ?? "",
  );
  if (
    !expected ||
    !/^[a-f0-9]{64}$/.test(expected) ||
    !supplied ||
    !timingSafeEqual(
      createHash("sha256").update(supplied[1]).digest(),
      Buffer.from(expected, "hex"),
    )
  )
    return json({}, 401);
  return null;
}

type Projection = (
  request: Request,
  fetcher: typeof fetch,
  clock: () => number,
) => Promise<Response>;

export function watchProjection(feature: WatchFeature, read: Projection) {
  return async (request: Request, fetcher = fetch, clock = Date.now) => {
    try {
      const { viewers, viewersRequired } = settings();
      if (viewersRequired && !request.headers.has("authorization"))
        return signInFirst();
      const denied = watchGuard(request, feature);
      if (denied) return denied;
      if (!viewersRequired) {
        if (viewers || engineMode() !== "live")
          return json({}, feature === "glucose-now" ? 403 : 503);
        return (await runAs(null, () => read(request, fetcher, clock))).value;
      }
      const session = watchSession(
        feature,
        process.env[watchSetting(feature, "ENROLLMENT")] ?? "",
      );
      if (!session || engineMode() !== "live") return json({}, 403);
      // The watch never supplies a session. Verify the operator's enrolled screen on every
      // request, then keep that same credential on all reads, including parallel/optional ones.
      const { value, ended } = await runAs(session, async () => {
        const who = await callTool(
          "app_viewer",
          { op: "whoami" },
          request.signal,
          fetcher,
        );
        if (!isWatchScreen(who, feature) || who.admin !== false)
          return json({}, 403);
        return read(request, fetcher, clock);
      });
      return ended ? json({}, 403) : value;
    } catch (error) {
      // A required-mode engine without app_viewer cannot vouch for a watch screen.
      if (error instanceof EngineError && error.reason === "not_connected")
        return json({}, 403);
      return watchReadError(error);
    }
  };
}

// A cache may be shown offline after a transport failure. Loss of read access
// must be sent to the watch as a denial so that it discards the old projection.
export function watchReadError(error: unknown) {
  const denied =
    error instanceof EngineError &&
    ["engine_auth", "forbidden", "credential_expired", "not_found"].includes(
      error.reason,
    );
  return json({}, denied ? 403 : 503);
}
