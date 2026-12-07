// The launcher's own copy of the vault code (docs/security.md, Locked things; Delivered code): app/src/vault/crypto.ts
// with its types taken out by TypeScript's own transpiler and nothing else changed, written into the launcher's assets
// so the APK carries it and never loads it from the NAS. `node scripts/launcherVault.mjs` writes it after a change to
// crypto.ts; tests/vault-launcher-copy.test.ts fails while the copy differs.
import { readFileSync, writeFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import ts from "typescript";

const here = dirname(fileURLToPath(import.meta.url));
export const source = resolve(here, "../src/vault/crypto.ts");
export const copy = resolve(here, "../../apps/android-launcher/launcher/src/main/assets/vault/crypto.js");

export function launcherCopy(text = readFileSync(source, "utf8")) {
  const { outputText } = ts.transpileModule(text, {
    compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.ESNext, removeComments: false },
    fileName: "crypto.ts",
  });
  return (
    "// Generated from app/src/vault/crypto.ts by app/scripts/launcherVault.mjs: edit that file, not this one.\n" +
    outputText.replace(/\r\n/g, "\n")
  );
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  writeFileSync(copy, launcherCopy());
  console.log("Wrote the launcher's copy of the vault code.");
}
