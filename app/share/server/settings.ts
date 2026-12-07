import { readFileSync } from "node:fs";
import { parse } from "yaml";

// The two settings the share container reads from rhythm.yaml (docs/dev/sharing.md, Settings): whether
// sharing is on, and the share address guests open. Nothing else in the file is read here, and nothing
// in it is secret. It refuses to start unless both are there, so the container never runs while
// sharing is off. Messages name the key, never its value.
export interface ShareSettings {
  // The share address as a browser names its origin: https://share.example.invalid
  origin: string;
  // Its host name, lower case and without a port: the one name this container answers to.
  host: string;
}

export class ShareSettingsError extends Error {}

// As contracts/rhythm.schema.json has it: https, a host name, perhaps a port, no path.
const addressPattern = /^https:\/\/[A-Za-z0-9.-]+(?::[0-9]{1,5})?\/?$/;

const record = (v: unknown): v is Record<string, unknown> =>
  typeof v === "object" && v !== null && !Array.isArray(v);

export function parseShareSettings(text: string): ShareSettings {
  let doc: unknown;
  try {
    doc = parse(text, { maxAliasCount: 0 });
  } catch {
    throw new ShareSettingsError("rhythm.yaml is not readable as YAML");
  }
  const sharing = record(doc) ? doc.sharing : undefined;
  // Absent, empty or off all mean off; only the word on turns it on.
  if (!record(sharing) || sharing.enabled !== "on")
    throw new ShareSettingsError(
      "Sharing is off (sharing.enabled in rhythm.yaml is not on), so the share container does not start",
    );
  const address = sharing.address;
  if (typeof address !== "string" || !addressPattern.test(address))
    throw new ShareSettingsError(
      "sharing.address in rhythm.yaml is missing, or is not an https address without a path",
    );
  let url: URL;
  try {
    url = new URL(address);
  } catch {
    throw new ShareSettingsError(
      "sharing.address in rhythm.yaml is not a valid address",
    );
  }
  const host = url.hostname.toLowerCase().replace(/\.$/, "");
  if (!host)
    throw new ShareSettingsError(
      "sharing.address in rhythm.yaml names no host",
    );
  return { origin: url.origin, host };
}

// RHYTHM_CONFIG names the file (default /etc/rhythm/rhythm.yaml, where compose mounts it).
export function readShareSettings(
  path = process.env.RHYTHM_CONFIG || "/etc/rhythm/rhythm.yaml",
): ShareSettings {
  let text: string;
  try {
    text = readFileSync(path, "utf8");
  } catch {
    throw new ShareSettingsError(
      "rhythm.yaml could not be read (RHYTHM_CONFIG)",
    );
  }
  return parseShareSettings(text);
}
