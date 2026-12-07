import type { Dashboard } from "./dashboards";
import { instance, personName } from "./instance";

// What the declared writes let a dashboard do, in words, for its Edit settings (DashboardEdits.tsx):
// each write as the operations the engine allows it (DashboardWrite in engine/src/Core/Dashboards.cs,
// Adapters/Drive/DriveWrites.cs). A log write adds entries; a sheet write sets cells within its
// range and adds rows to the end of a tab; a doc write replaces the text under one heading or in
// a cell of one table, or adds to the end; an action write asks an installed connector provider for
// its action on one of its stars (docs/dev/connectors.md); a session or team write is what its verb
// does to an agent session or on Agent Team (docs/dev/agent-sessions.md, docs/dev/agent-team.md).
//
// It comes in two lengths. Each thing the page may change (a file, a log, a connected item, agent
// sessions, Agent Team) is named once in a short summary beside the Allow edits switch, and its
// exact operations, every range and heading, wait under View permissions. A budget sheet that
// declares dozens of ranges then reads as one line until someone asks to see them.
export interface EditTarget {
  // What it may change, as a heading in View permissions.
  title: string;
  // How the short summary says it.
  short: string;
  // Its operations as the engine allows them, each once, in the order declared.
  exact: string[];
}

const verbChanges: Record<string, string> = {
  "session:steer": "message an agent session",
  "session:interrupt": "interrupt an agent session's run",
  "session:model": "switch an agent session's model",
  "session:launch": "start an agent session",
  "session:release": "release a launch whose outcome is unknown",
  "session:resume": "resume an agent session",
  "session:archive": "archive an agent session in T3, ending the work it holds, or bring it back",
  "session:fresh": "start the orchestrator or a lead fresh with its own brief",
  "team:answer": "answer an agent's question or a check",
  "team:dispatch": "pause or resume dispatch",
  "team:handoff": "continue or close a hand-off",
  "team:pool": "change the model pool's order, efforts, reserve and the orchestrator's pin",
  "team:limit": "mark a model out of usage or clear it",
  "team:rules": "change a project's ship rule, lead pin and worker pin",
  "team:close": "close a ticket in Review that is yours to close, with one line on what it delivered",
};

// Whether a version declares a write that keeps a history with Undo (a session or team write has
// its own record and no Undo).
export const undoable = (d: Dashboard) =>
  d.writes.some((w) => w.kind !== "session" && w.kind !== "team");

const capital = (s: string) => s.charAt(0).toUpperCase() + s.slice(1);

export function editTargets(d: Dashboard): EditTarget[] {
  // In the order declared; a thing where its first write is.
  const targets: EditTarget[] = [];
  const seen = new Map<
    string,
    {
      target: EditTarget;
      cells: boolean;
      rows: boolean;
      text: boolean;
      end: boolean;
    }
  >();
  const take = (key: string, title: string) => {
    let kept = seen.get(key);
    if (!kept) {
      kept = {
        target: { title, short: "", exact: [] },
        cells: false,
        rows: false,
        text: false,
        end: false,
      };
      seen.set(key, kept);
      targets.push(kept.target);
    }
    return kept;
  };
  const add = (list: string[], item: string) => {
    if (!list.includes(item)) list.push(item);
  };
  const titleOf = (star?: string) =>
    d.stars.find((s) => s.graphId === star)?.title;
  for (const w of d.writes) {
    if (w.kind === "log") {
      const whose =
        w.subject && instance().people.length > 1
          ? ` for ${personName(w.subject)}`
          : "";
      const { target } = take(
        `log:${w.log}:${w.subject ?? ""}`,
        `${capital(`${w.log} log`)}${whose}`,
      );
      target.short = `add to the ${w.log} log${whose}`;
      add(target.exact, "add entries");
      continue;
    }
    if (w.kind === "action") {
      const title = titleOf(w.star) ?? "a connected account's item";
      const { target } = take(`action:${w.star}`, capital(title));
      target.short = `ask for changes to ${title}`;
      add(target.exact, `ask for ${w.action}`);
      continue;
    }
    if (w.kind === "session" || w.kind === "team") {
      const said = verbChanges[`${w.kind}:${w.verb}`];
      if (!said) continue;
      const { target } =
        w.kind === "session"
          ? take("session", "Agent sessions")
          : take("team", "Agent Team");
      target.short =
        w.kind === "session"
          ? "manage agent sessions"
          : "manage Agent Team's tickets and hand-offs";
      add(target.exact, said);
      continue;
    }
    const title = titleOf(w.star) ?? "a file";
    const kept = take(`${w.kind}:${w.star ?? w.name}`, capital(title));
    if (w.kind === "sheet") {
      // A declared range is a tab and its cells: 'My tab'!B2:D40 or Budget!B2:D40.
      const range = w.range?.match(/^(?:'((?:[^']|'')+)'|([^!]+))!(.+)$/);
      if (range)
        add(
          kept.target.exact,
          `set cells ${range[3]} on the ${range[1]?.replace(/''/g, "'") ?? range[2]} tab`,
        );
      else if (w.range) add(kept.target.exact, `set cells ${w.range}`);
      if (w.range) kept.cells = true;
      if (w.appendTo) {
        add(kept.target.exact, `add rows to the ${w.appendTo} tab`);
        kept.rows = true;
      }
      kept.target.short =
        kept.cells && kept.rows
          ? `change cells and add rows in ${title}`
          : kept.rows
            ? `add rows to ${title}`
            : `change cells in ${title}`;
      continue;
    }
    if (w.section !== undefined) {
      add(kept.target.exact, `replace the text under “${w.section}”`);
      kept.text = true;
    } else if (w.table !== undefined) {
      add(
        kept.target.exact,
        `replace the text in a cell of table ${w.table + 1}`,
      );
      kept.text = true;
    } else {
      add(kept.target.exact, "add to its end");
      kept.end = true;
    }
    kept.target.short =
      kept.text && kept.end
        ? `change the text of ${title} and add to its end`
        : kept.text
          ? `change the text of ${title}`
          : `add to the end of ${title}`;
  }
  return targets;
}

// The short summary beside the switch: at most three things named, then how many more.
export function editSummary(d: Dashboard, on: boolean) {
  const targets = editTargets(d);
  const shown =
    targets.length > 3
      ? [
          ...targets.slice(0, 2).map((t) => t.short),
          `${targets.length - 2} more things`,
        ]
      : targets.map((t) => t.short);
  // Its parts may hold an "and" of their own, so three are kept apart by semicolons.
  const can =
    shown.length > 2
      ? `${shown.slice(0, -1).join("; ")}; and ${shown.at(-1)}`
      : shown.length === 2
        ? `${shown[0]}, and ${shown[1]}`
        : (shown[0] ?? "make the changes it declares");
  return `${on ? "It can" : "When on, it can"} ${can}.${
    on && undoable(d)
      ? " Changes are kept in its history; the latest made here has Undo."
      : ""
  }`;
}
