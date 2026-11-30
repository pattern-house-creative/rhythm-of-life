import { createHash, timingSafeEqual } from "node:crypto";
import { settings } from "./config.js";
import { engineMode, EngineError } from "./engine.js";
import { json, requestGuard } from "./http.js";

// A separate, revocable, read-only key for each projection. The app's engine
// credential and its visibility rules stay server-side. Nothing selects a person by URL.
export function watchGuard(request: Request, feature: string) {
  const denied = requestGuard(request, "GET");
  if (denied) return denied;
  const url = new URL(request.url);
  if (url.protocol !== "https:" || url.search) return json({}, 400);
  const expected = process.env[`RHYTHM_WATCH_${feature}_SHA256`];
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
  // An explicitly enabled household projection only. Never fall back from a viewer identity.
  if (settings().viewers || engineMode() !== "live") return json({}, 503);
  return null;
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

export function watchSubject() {
  const id = process.env.RHYTHM_WATCH_SUBJECT;
  return settings().people.some((person) => person.id === id) ? id : undefined;
}
