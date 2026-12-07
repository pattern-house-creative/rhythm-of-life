import { readFileSync } from "node:fs";
import { pathToFileURL } from "node:url";
import { callTool, sharedToken } from "./engine.js";
import { credentialOf, newSession, runAs } from "./viewerScope.js";
import {
  isWatchScreen,
  watchFeatures,
  watchSession,
  watchSetting,
} from "./watchSession.js";
import type { WatchFeature } from "./watchSession.js";

class EnrollmentError extends Error {}

// Operator-only, inside the app container. Read the CLI's named screen invite via stdin so the code
// does not enter process arguments, command history or logs. Output only the public enrollment id.
export async function enrolWatch(
  feature: WatchFeature,
  invitation: string,
  fetcher = fetch,
) {
  const codeLine = invitation
    .split(/\r?\n/)
    .find((line) => line.startsWith("Code for "));
  const prefix = `Code for the screen watch-${feature}: `;
  const code = codeLine?.startsWith(prefix)
    ? codeLine.slice(prefix.length)
    : "";
  if (!/^[A-Z0-9]{4}(?:-[A-Z0-9]{4}){2}$/.test(code))
    throw new EnrollmentError(
      `Expected the output of rhythm viewer invite --screen watch-${feature}.`,
    );
  const fresh = newSession();
  const enrollment = `${fresh.issued}.${fresh.handle}`;
  const session = watchSession(feature, enrollment);
  const token = sharedToken();
  if (!token || !session)
    throw new EnrollmentError(
      "Check the app's engine configuration, unique watch digest and fixed sources.",
    );
  const registered = await callTool(
    "app_viewer",
    {
      op: "enrol",
      code,
      credential: credentialOf(token, session),
    },
    undefined,
    fetcher,
  );
  if (!isWatchScreen(registered, feature)) {
    // A mislabeled invite can have opened an actual login. End it with its own new credential.
    if (registered.person || registered.screen)
      await runAs(session, () =>
        callTool("app_viewer", { op: "end" }, undefined, fetcher),
      );
    throw new EnrollmentError(
      "The engine did not enroll the requested watch screen.",
    );
  }
  return `${watchSetting(feature, "ENROLLMENT")}=${enrollment}`;
}

if (
  process.argv[1] &&
  import.meta.url === pathToFileURL(process.argv[1]).href
) {
  const feature = watchFeatures.find((name) => name === process.argv[2]);
  if (process.argv.length !== 3 || !feature || process.stdin.isTTY) {
    console.error(
      "Pipe a named screen invite into enrolWatch.js with one projection: " +
        watchFeatures.join(", "),
    );
    process.exitCode = 1;
  } else {
    try {
      console.log(await enrolWatch(feature, readFileSync(0, "utf8")));
    } catch (error) {
      // Neither a config parser nor the engine may print the operator's input here.
      console.error(
        error instanceof EnrollmentError
          ? error.message
          : "Watch enrollment failed. Check the app configuration and the engine's sign-in service.",
      );
      process.exitCode = 1;
    }
  }
}
