import { createHash } from "node:crypto";
import { dashboardIdValid } from "../src/dashboards.js";
import { settings } from "./config.js";
import { maxAgeSeconds } from "./viewerScope.js";
import type { ViewerSession } from "./viewerScope.js";

export const watchFeatures = [
  "glucose",
  "glucose-now",
  "daily",
  "training",
] as const;
export type WatchFeature = (typeof watchFeatures)[number];

export const watchSetting = (
  feature: WatchFeature,
  setting: "SHA256" | "ENROLLMENT",
) => `RHYTHM_WATCH_${feature.toUpperCase().replace("-", "_")}_${setting}`;

export function watchSubject() {
  const id = process.env.RHYTHM_WATCH_SUBJECT;
  return settings().people.some((person) => person.id === id) ? id : undefined;
}

// The operator enrolls a separate screen for each projection. Its handle binds the existing
// digest and the operator's source selection to a fresh enrollment. The public enrollment id
// alone is neither a browser cookie nor the engine credential (credentialOf needs the app token).
export function watchSession(
  feature: WatchFeature,
  enrollment: string,
): ViewerSession | null {
  const match = /^(\d{1,12})\.([A-Za-z0-9_-]{43})$/.exec(enrollment);
  if (!match) return null;
  const issued = Number(match[1]);
  const age = Math.floor(Date.now() / 1000) - issued;
  if (age < -300 || age >= maxAgeSeconds) return null;
  const digest = process.env[watchSetting(feature, "SHA256")];
  if (!digest || !/^[a-f0-9]{64}$/.test(digest)) return null;
  if (
    watchFeatures.some(
      (other) =>
        other !== feature &&
        process.env[watchSetting(other, "SHA256")] === digest,
    )
  )
    return null;
  const subject = feature === "daily" ? null : watchSubject();
  if (feature !== "daily" && !subject) return null;
  const dashboard =
    feature === "training" ? process.env.RHYTHM_WATCH_TRAINING_DASHBOARD : null;
  if (feature === "training" && (!dashboard || !dashboardIdValid(dashboard)))
    return null;
  const handle = createHash("sha256")
    .update(
      JSON.stringify([
        "rhythm-watch-screen-v1",
        feature,
        digest,
        subject,
        dashboard,
        match[2],
      ]),
    )
    .digest("base64url");
  return { issued, handle };
}

export function isWatchScreen(
  identity: Record<string, unknown>,
  feature: WatchFeature,
) {
  return identity.person === null && identity.screen === `watch-${feature}`;
}
