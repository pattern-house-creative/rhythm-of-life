import { readFileSync } from "node:fs";
import { describe, expect, it } from "vitest";
import { copy, launcherCopy } from "../scripts/launcherVault.mjs";
import * as web from "../src/vault/crypto";
import * as launcherModule from "../../apps/android-launcher/launcher/src/main/assets/vault/crypto.js";

// The launcher carries its own copy of the vault code in its APK (docs/security.md, Locked things; Delivered code). It
// is the web app's crypto.ts with only its types taken out: this fails while the two differ, and says how to write it
// again. Fictional values only.
describe("the launcher's copy of the vault code", () => {
  it("is the web app's, with only its types taken out", () => {
    expect(readFileSync(copy, "utf8"), "run: node app/scripts/launcherVault.mjs").toBe(launcherCopy());
  });

  it("opens what the web app locks, and the web app opens what it locks", async () => {
    const launcher = launcherModule as unknown as typeof web;
    const raw = web.newRawKey();
    const w = await web.wrapUnder("DEMO alex example passphrase", raw, "alex", 1000);
    const key = await launcher.openKey("DEMO alex example passphrase", w.salt, 1000, w.wrapped, "alex");
    const id = "5f6d1a54-3f0e-4d43-9a3c-6c4f1b2a7e10";
    const header = { v: 1, kind: "note", created: "", updated: "", tags: [], memoryKind: null, importance: null } as const;
    const sealed = await launcher.lockItem(key, id, header, new TextEncoder().encode("DEMO launcher note"));
    const opened = await web.openItem(await web.keyOf(raw), id, "note", sealed);
    expect(new TextDecoder().decode(opened.body)).toBe("DEMO launcher note");
  });
});
