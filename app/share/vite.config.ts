import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import react from "@vitejs/plugin-react";
import { defineConfig } from "vite";
import type { Plugin } from "vite";
import { thirdPartyLicences } from "../scripts/thirdPartyLicences.js";

// The guest page of the share container (docs/dev/sharing.md): its own entry and its own output,
// build/share/page, which the share server serves. Built by `npm run build:share`; the app's build
// never includes it. No service worker and no manifest: a guest's page keeps nothing offline.
const here = (path: string) => fileURLToPath(new URL(path, import.meta.url));

// The fonts' own copyright notices and OFL, with the fonts it ships (its own and the sealed frame's).
function fontLicences(): Plugin {
  return {
    name: "rhythm-share-font-licences",
    apply: "build",
    generateBundle() {
      for (const font of ["dm-sans", "manrope"])
        this.emitFile({
          type: "asset",
          fileName: `assets/LICENSE-${font}.txt`,
          source: readFileSync(
            here(`../node_modules/@fontsource-variable/${font}/LICENSE`),
          ),
        });
    },
  };
}

export default defineConfig({
  root: here("./page"),
  publicDir: false,
  build: {
    outDir: here("../build/share/page"),
    emptyOutDir: true,
  },
  plugins: [fontLicences(), thirdPartyLicences(), react()],
});
