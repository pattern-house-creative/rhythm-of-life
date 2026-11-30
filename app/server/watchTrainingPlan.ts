import { wristText } from "./watchDay.js";

const months = "Jan Feb Mar Apr May Jun Jul Aug Sep Oct Nov Dec".split(" ");
const weekdays = "Sun Mon Tue Wed Thu Fri Sat".split(" ");
const cells = (line: string) =>
  line
    .slice(1, -1)
    .split("|")
    .map((c) =>
      c
        .replace(/\\([+()[\]#-])/g, "$1")
        .replace(/\*\*/g, "")
        .trim(),
    );

function calendar(year: number, month: string, day: string) {
  const m = months.indexOf(month),
    d = Number(day);
  const date = new Date(Date.UTC(year, m, d));
  return m >= 0 && date.getUTCMonth() === m && date.getUTCDate() === d
    ? date.toISOString().slice(0, 10)
    : "";
}

// A plan document may have a weekday template, dated week ranges, and
// explicitly dated overrides. Read table headers, never prose, race demands or weekly totals.
export function sessionOn(
  markdown: string,
  name: string,
  day: string,
): string | null {
  const span = /\b(20\d\d)\s*[-–]\s*(20\d\d)\b/.exec(name);
  const weekday = weekdays[new Date(day + "T12:00:00Z").getUTCDay()];
  let header: string[] = [],
    year = span ? Number(span[1]) : 0,
    lastMonth = -1;
  let sectionYear = 0,
    activeWeek = false,
    recognized = false;
  const scheduled: string[] = [],
    overrides: string[] = [];
  for (const raw of markdown.split(/\r?\n/)) {
    const line = raw.trim();
    if (/^#/.test(line))
      sectionYear = Number(/\b(20\d\d)\b/.exec(line)?.[1] ?? 0);
    if (!(line.startsWith("|") && line.endsWith("|"))) {
      header = [];
      continue;
    }
    const row = cells(line);
    if (!header.length) {
      header = row;
      continue;
    }
    if (row.length !== header.length || /^:?-{2,}/.test(row[0])) continue;
    const [first, second] = header;
    if (first === "Wk" && second === "Dates" && span && /^\d+$/.test(row[0])) {
      const range =
        /^([A-Z][a-z]{2}) (\d{1,2})\s*[–-]\s*([A-Z][a-z]{2}) (\d{1,2})$/.exec(
          row[1],
        );
      if (!range) continue;
      const startMonth = months.indexOf(range[1]),
        endMonth = months.indexOf(range[3]);
      if (startMonth < 0 || endMonth < 0) continue;
      if (startMonth < lastMonth) year++;
      lastMonth = startMonth;
      const start = calendar(year, range[1], range[2]);
      const end = calendar(
        year + Number(endMonth < startMonth),
        range[3],
        range[4],
      );
      if (start && end && year <= Number(span[2]) && start <= end) {
        recognized = true;
        if (start <= day && day <= end) activeWeek = true;
      }
    }
    const distanceIndex = header.findIndex((h) =>
      /^(target distance|distance target|distance)$/i.test(h),
    );
    const target = distanceIndex > 1 ? row[distanceIndex] : "";
    const session = target ? target + " " + row[1] : row[1];
    if (
      first === "Day" &&
      second === "Workouts" &&
      row[0] === weekday &&
      row[1]
    ) {
      scheduled.push(session);
    }
    if (
      (first === "Day" || first === "Date") &&
      (second === "Plan" || second === "Session")
    ) {
      recognized = true;
      const named =
        /^(Sun|Mon|Tue|Wed|Thu|Fri|Sat) ([A-Z][a-z]{2}) (\d{1,2})$/.exec(
          row[0],
        );
      const on =
        named && sectionYear && named[1] === weekday
          ? calendar(sectionYear, named[2], named[3])
          : row[0];
      if (on === day && row[1]) overrides.push(session);
    }
  }
  if (overrides.length) return wristText(overrides.join(" + "), 80);
  if (activeWeek && scheduled.length === 1) return wristText(scheduled[0], 80);
  if (activeWeek || !recognized) throw new Error("Unrecognized session table");
  return null;
}
