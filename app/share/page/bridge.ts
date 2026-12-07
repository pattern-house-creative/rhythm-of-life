import type { WriteAnswer } from "../../src/PageFrame";

// What a shared page hears when it asks for what a guest can't have (docs/dev/sharing.md, Guest
// bridge): a write while the share's guest changes are off is refused with this, before anything
// is sent (useShare.ts), and an openStar only shows "Not available here" this long.
export const guestWriteRefusal: WriteAnswer = {
  ok: false,
  reason: "Changes are off for guests.",
};
export const notHereMs = 3_000;
