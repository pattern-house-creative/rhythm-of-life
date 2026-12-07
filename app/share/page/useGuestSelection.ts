import { useCallback, useMemo, useState } from "react";
import { accepts } from "../../src/studioProtocol";
import type { Control } from "../../src/studioProtocol";
import type { SharedView } from "./reads";

type Values = Record<string, unknown>;

// The guest's own choice of the page's Studio controls (tabs, filters, weeks, date ranges), in this
// browser only: the same typed selection the app hands a page (src/dashboardControls.tsx), checked
// the same way (accepts), but never sent anywhere and never asked of the household's Studio. It
// starts from each control's initial value for each version, and a choice the page couldn't draw is
// put back.
export function useGuestSelection(view: SharedView | null) {
  const version = view?.page.version ?? 0;
  const controls: Control[] = useMemo(() => view?.page.controls ?? [], [view]);
  const [chosen, setChosen] = useState<{
    version: number;
    revision: number;
    values: Values;
    before: Values | null;
  } | null>(null);
  const [notice, setNotice] = useState("");
  const selection = useMemo(
    () =>
      chosen?.version === version
        ? { revision: chosen.revision, values: chosen.values }
        : {
            revision: 0,
            values: Object.fromEntries(controls.map((c) => [c.id, c.initial])),
          },
    [chosen, version, controls],
  );
  const choose = useCallback(
    (c: Control, value: unknown) => {
      if (!controls.includes(c) || !accepts(c, value)) return;
      setNotice("");
      setChosen({
        version,
        revision: selection.revision + 1,
        values: { ...selection.values, [c.id]: value },
        before: selection.values,
      });
    },
    [controls, version, selection],
  );
  // The page's answer to a selection: drawn, or not, which puts the one before back.
  const drawn = useCallback(
    (revision: number, ok: boolean) => {
      if (ok || chosen?.revision !== revision || !chosen.before) return;
      setChosen({
        ...chosen,
        revision: revision + 1,
        values: chosen.before,
        before: null,
      });
      setNotice("The page couldn't show that choice.");
    },
    [chosen],
  );
  return { controls, selection, choose, drawn, notice };
}
