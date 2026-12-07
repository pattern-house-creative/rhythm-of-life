// A version to open a dashboard at, asked for from elsewhere in the app: Settings › Sharing's "View version N" on a share
// whose newer version waits for a person (docs/dev/sharing.md). The app holds it here, for that dashboard, for a minute;
// the next reader of that dashboard to open takes it and shows that version, as choosing it from the reader's own
// version list does. It lives in this browser's memory only: nothing is written, and the person confirms or keeps the
// version back in Settings, as before.
const held = new Map<string, { version: number; at: number }>();

// How long an asked version waits for its dashboard to open.
export const versionAskMs = 60_000;

export function askVersion(dashboard: string, version: number, now = Date.now()) {
  if (Number.isInteger(version) && version >= 1) held.set(dashboard, { version, at: now });
}

// The version asked for a dashboard, once: taken, it is gone. Null when none was asked, or too long ago.
export function takeVersion(dashboard: string, now = Date.now()): number | null {
  const asked = held.get(dashboard);
  held.delete(dashboard);
  return asked && now - asked.at <= versionAskMs ? asked.version : null;
}
