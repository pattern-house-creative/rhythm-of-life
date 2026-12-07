import { fireEvent, screen } from "@testing-library/react";

// The way to a control a phone keeps folded (docs/dev/design-system.md, Memories on a phone), for tests that run at a phone's size and a
// desktop's alike: each unfolds its line if it is folded, and does nothing at a desktop's size, where the same control stands open.
function unfold(name: RegExp) {
  const line = screen
    .queryAllByRole("button", { name })
    .find((b) => b.hasAttribute("aria-controls"));
  if (line?.getAttribute("aria-expanded") === "false") fireEvent.click(line);
}

// The list's filters, with the count.
export const openFilter = () => unfold(/^Filter/);
// The form that saves a memory, with Save pages from your browser.
export const openSave = () => unfold(/^Save a memory/);
// What an open memory offers beyond Edit and Add a note, once it has been read.
export async function openMore() {
  await screen.findByRole("article", { name: "Memory" });
  unfold(/^More$/);
}
// The box on each row of the list.
export function chooseSeveral() {
  openFilter();
  const several = screen.queryByRole("checkbox", { name: "Choose several" });
  if (several && !(several as HTMLInputElement).checked)
    fireEvent.click(several);
}

// Names that differ between the two sizes.
export const backToList = /^Back to (the list|Memories)$/;
export const addWords = /^Add (an update|a note)$/;
export const addIt = /^Add (update|note)$/;
export const findBox = /^Search (memory text|memories)$/;
// The group the steps beyond Edit and Add a note are in.
export const memorySteps = (size: "phone" | "desktop") =>
  size === "phone" ? "More for this memory" : "This memory";
