import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

// On an upright phone the sky folds what a wider screen shows at once: the modes, the filters and
// Memories behind View, a star's links and its other actions behind Connections and More
// (docs/dev/design-system.md, "The sky on a phone"). These unfold what a test is after, and change
// nothing where it is in sight already, so one test covers both sizes.
const onPhone = async () =>
  (
    await screen.findByRole("region", { name: "Knowledge explorer" })
  ).classList.contains("phone");

export async function openView() {
  if (!(await onPhone())) return;
  const view = screen.getByRole("button", { name: "View" });
  if (view.getAttribute("aria-expanded") !== "true")
    await userEvent.click(view);
  const more = screen.getByText("Filters and more");
  if (!more.closest("details")!.open) await userEvent.click(more);
}

export async function fromView(name: string) {
  await openView();
  return screen.findByRole("button", { name });
}

export async function openPart(name: "Connections" | "More") {
  if (!(await onPhone())) return;
  const button = screen.getByRole("button", { name });
  if (button.getAttribute("aria-expanded") !== "true")
    await userEvent.click(button);
}
