import { instanceTimeZone } from "./instance.js";

// When something was observed, said one way wherever a card shows a time
// (docs/dev/design-system.md, "Times"). Nothing here changes a time; it only says it.
//
// - shortWhen is what a card shows: "Today, 9:05 AM", "Yesterday, 10:41 PM", "Nov 21, 1:48 PM",
//   with the year only when it is not this year's. A daily figure the source gives a day for says
//   its day alone ("Today", "Nov 21") when its time is that day's start or falls on another day:
//   that time says which day, not when it was measured. The zone is named (its standard or
//   daylight abbreviation, from the date itself, as Intl's en-US names have it) only when the
//   time is not the viewer's own clock; an IANA name never shows here.
// - fullWhen is the whole time, for a tooltip or a details view: the source day with its zone,
//   then the weekday, date, year and time to the second with the zone's abbreviation and IANA
//   name, and the viewer's own time as well when their clock differs.
export interface WhenInput {
  // An instant, ISO 8601.
  at?: string | null;
  // The source's own day for a daily figure, YYYY-MM-DD.
  calendarDate?: string | null;
  // The zone that day belongs to (an IANA name).
  timeZone?: string | null;
}

const usable = (zone: string | null | undefined): zone is string => {
  if (!zone) return false;
  try {
    new Intl.DateTimeFormat("en-US", { timeZone: zone });
    return true;
  } catch {
    return false;
  }
};
// The viewer's own zone, as their device has it.
export const viewerZone = () =>
  Intl.DateTimeFormat().resolvedOptions().timeZone || "UTC";

const instant = (iso: string | null | undefined) => {
  const t = Date.parse(iso ?? "");
  return Number.isFinite(t) ? t : null;
};
const isDay = (day: string | null | undefined): day is string =>
  !!day &&
  /^\d{4}-\d{2}-\d{2}$/.test(day) &&
  Number.isFinite(Date.parse(`${day}T12:00:00Z`));

// The zone a time is said in: the source's own for its day, else the install's for a day
// without one, else the viewer's.
function zoneOf(input: WhenInput, viewer: string) {
  if (usable(input.timeZone)) return input.timeZone;
  if (isDay(input.calendarDate) && usable(instanceTimeZone()))
    return instanceTimeZone();
  return viewer;
}

// The day an instant falls on in a zone, YYYY-MM-DD.
export const dayIn = (t: number, zone: string) =>
  new Intl.DateTimeFormat("en-CA", {
    timeZone: zone,
    year: "numeric",
    month: "2-digit",
    day: "2-digit",
  }).format(t);
const dayBefore = (day: string) => {
  const d = new Date(`${day}T12:00:00Z`);
  d.setUTCDate(d.getUTCDate() - 1);
  return d.toISOString().slice(0, 10);
};
// "Today", "Yesterday", "Nov 21", or "Nov 21, 2025" in another year.
export function dayWord(day: string, today: string) {
  if (day === today) return "Today";
  if (day === dayBefore(today)) return "Yesterday";
  return new Date(`${day}T12:00:00Z`).toLocaleDateString("en-US", {
    month: "short",
    day: "numeric",
    ...(day.slice(0, 4) === today.slice(0, 4) ? {} : { year: "numeric" }),
    timeZone: "UTC",
  });
}
const clock = (t: number, zone: string) =>
  new Date(t).toLocaleTimeString("en-US", {
    hour: "numeric",
    minute: "2-digit",
    timeZone: zone,
  });
const startOfDay = (t: number, zone: string) =>
  new Intl.DateTimeFormat("en-GB", {
    timeZone: zone,
    hour: "2-digit",
    minute: "2-digit",
    second: "2-digit",
    hourCycle: "h23",
  }).format(t) === "00:00:00";
// The zone's short name at that instant, as the date has it: standard or daylight time (GMT
// or GMT+1 for London, which en-US has no letters for). Never a fixed offset written in here.
export const zoneAbbreviation = (t: number, zone: string) =>
  new Intl.DateTimeFormat("en-US", { timeZone: zone, timeZoneName: "short" })
    .formatToParts(t)
    .find((p) => p.type === "timeZoneName")?.value ?? zone;
// Whether two zones' clocks read the same at that instant.
const sameClock = (t: number, a: string, b: string) =>
  a === b || `${dayIn(t, a)} ${clock(t, a)}` === `${dayIn(t, b)} ${clock(t, b)}`;

export function shortWhen(
  input: WhenInput,
  now = Date.now(),
  viewer = viewerZone(),
) {
  const zone = zoneOf(input, viewer);
  const today = dayIn(now, zone);
  const day = isDay(input.calendarDate) ? input.calendarDate : null;
  const t = instant(input.at);
  if (t === null) return day ? dayWord(day, today) : "Time not reported";
  const on = dayIn(t, zone);
  if (day && (on !== day || startOfDay(t, zone))) return dayWord(day, today);
  const said = `${dayWord(on, today)}, ${clock(t, zone)}`;
  return sameClock(t, zone, viewer)
    ? said
    : `${said} ${zoneAbbreviation(t, zone)}`;
}

const longDay = (day: string) =>
  new Date(`${day}T12:00:00Z`).toLocaleDateString("en-US", {
    weekday: "short",
    year: "numeric",
    month: "short",
    day: "numeric",
    timeZone: "UTC",
  });
const longInstant = (t: number, zone: string) =>
  `${new Date(t).toLocaleString("en-US", {
    weekday: "short",
    year: "numeric",
    month: "short",
    day: "numeric",
    hour: "numeric",
    minute: "2-digit",
    second: "2-digit",
    timeZone: zone,
  })} ${zoneAbbreviation(t, zone)} (${zone})`;

// verb names what happened at the instant ("observed"), so the whole time keeps its subject.
export function fullWhen(
  input: WhenInput,
  verb = "",
  viewer = viewerZone(),
) {
  const zone = zoneOf(input, viewer);
  const t = instant(input.at);
  const parts: string[] = [];
  if (isDay(input.calendarDate))
    parts.push(`Source day ${longDay(input.calendarDate)} (${zone})`);
  if (t !== null) {
    const said = sameClock(t, zone, viewer)
      ? longInstant(t, zone)
      : `${longInstant(t, zone)}; your time ${longInstant(t, viewer)}`;
    parts.push(verb ? `${verb} ${said}` : said);
  } else if (parts.length) parts.push("exact time not supplied");
  const text = parts.length ? parts.join(" · ") : "Time not reported";
  return text.charAt(0).toUpperCase() + text.slice(1);
}

// The value a <time> element's dateTime takes: the instant, else the source day.
export const machineWhen = (input: WhenInput) =>
  instant(input.at) !== null
    ? (input.at as string)
    : isDay(input.calendarDate)
      ? input.calendarDate
      : undefined;
