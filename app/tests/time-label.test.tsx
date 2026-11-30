import { render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { fullWhen, shortWhen } from "../src/timeLabel";
import { When } from "../src/When";
import { RecoveryPart } from "../src/parts/RecoveryPart";
import { TrainingPart } from "../src/parts/TrainingPart";
import { GlucosePart } from "../src/parts/GlucosePart";
import { FreshnessNote } from "../src/ChangedLately";
import {
  observationDetail,
  observationLabel,
  sourceDayZone,
} from "../src/health";
import { Origin } from "../src/panels/Origin";
import type { HealthProvenance, ObservatoryData } from "../src/model";
import { glucoseSlot } from "../server/healthState";
import { sampleHealth } from "./sampleHealth";

// Times as the cards say them (src/timeLabel.ts). The tests' device runs in UTC
// (vitest.config.ts); the source zone here is Europe/London, whose clock matches UTC in
// winter (GMT) and runs an hour ahead in summer (BST, which en-US names "GMT+1"), so both
// sides of a DST change show.
const London = "Europe/London";
// Node's ICU puts a narrow no-break space before AM and PM.
const plain = (s: string) => s.replace(/[\u202f\u00a0]/g, " ");
const short = (...args: Parameters<typeof shortWhen>) =>
  plain(shortWhen(...args));
const full = (...args: Parameters<typeof fullWhen>) => plain(fullWhen(...args));
const iana = /\b[A-Z][a-z]+\/[A-Z][A-Za-z_]+/;
const isoDay = /\d{4}-\d{2}-\d{2}/;

afterEach(() => {
  vi.useRealTimers();
});

describe("shortWhen", () => {
  const now = Date.parse("2026-11-24T15:00:00Z");
  it("says today, yesterday, a date this year and a date in another year", () => {
    expect(short({ at: "2026-11-24T09:05:00Z" }, now, "UTC")).toBe(
      "Today, 9:05 AM",
    );
    expect(short({ at: "2026-11-23T22:41:00Z" }, now, "UTC")).toBe(
      "Yesterday, 10:41 PM",
    );
    expect(short({ at: "2026-11-21T13:48:00Z" }, now, "UTC")).toBe(
      "Nov 21, 1:48 PM",
    );
    expect(short({ at: "2025-11-21T13:48:00Z" }, now, "UTC")).toBe(
      "Nov 21, 2025, 1:48 PM",
    );
  });
  it("never makes an old reading look fresh: its own day stays", () => {
    expect(short({ at: "2026-11-20T23:59:00Z" }, now, "UTC")).toBe(
      "Nov 20, 11:59 PM",
    );
  });
  it("says a daily figure's own day when its time is the day's start or another day", () => {
    // The source's day starts at midnight in its zone: a day marker, not a measurement time.
    expect(
      short(
        {
          at: "2026-11-24T00:00:00Z",
          calendarDate: "2026-11-24",
          timeZone: London,
        },
        now,
        "UTC",
      ),
    ).toBe("Today");
    // Summer: London's midnight is 23:00 UTC the evening before.
    expect(
      short(
        {
          at: "2026-06-30T23:00:00Z",
          calendarDate: "2026-07-01",
          timeZone: London,
        },
        Date.parse("2026-07-03T12:00:00Z"),
        "UTC",
      ),
    ).toBe("Jul 1");
    // A night's sleep that began the evening before keeps the source's day.
    expect(
      short(
        {
          at: "2026-11-23T22:30:00Z",
          calendarDate: "2026-11-24",
          timeZone: London,
        },
        now,
        "UTC",
      ),
    ).toBe("Today");
    // A day with no time at all.
    expect(
      short({ calendarDate: "2026-11-23", timeZone: London }, now, "UTC"),
    ).toBe("Yesterday");
  });
  it("names the zone only when the time is not the viewer's own clock, from the date itself", () => {
    const run = { calendarDate: "2026-07-01", timeZone: London };
    // Summer in London is BST, an hour from the viewer's UTC clock ("GMT+1" in en-US).
    expect(
      short(
        { ...run, at: "2026-07-01T12:30:00Z" },
        Date.parse("2026-07-03T12:00:00Z"),
        "UTC",
      ),
    ).toBe("Jul 1, 1:30 PM GMT+1");
    // The same viewer in London's own zone reads it without one.
    expect(
      short(
        { ...run, at: "2026-07-01T12:30:00Z" },
        Date.parse("2026-07-03T12:00:00Z"),
        London,
      ),
    ).toBe("Jul 1, 1:30 PM");
    // Winter in London is GMT, the viewer's UTC clock: nothing to tell apart.
    expect(
      short(
        {
          at: "2026-11-21T13:48:00Z",
          calendarDate: "2026-11-21",
          timeZone: London,
        },
        now,
        "UTC",
      ),
    ).toBe("Nov 21, 1:48 PM");
  });
  it("puts an instant on the viewer's own day and clock, across midnight and DST", () => {
    // 23:30 UTC on 30 June is already 1 July, 00:30, in London.
    expect(
      short(
        { at: "2026-06-30T23:30:00Z" },
        Date.parse("2026-07-05T12:00:00Z"),
        London,
      ),
    ).toBe("Jul 1, 12:30 AM");
    expect(
      short(
        { at: "2026-06-30T23:30:00Z" },
        Date.parse("2026-07-05T12:00:00Z"),
        "UTC",
      ),
    ).toBe("Jun 30, 11:30 PM");
  });
  it("never shows an IANA name or an ISO date", () => {
    for (const at of [
      "2026-11-24T00:00:00Z",
      "2026-07-01T12:30:00Z",
      "2025-01-02T03:04:05Z",
    ])
      for (const viewer of ["UTC", London])
        for (const input of [
          { at },
          { at, calendarDate: at.slice(0, 10), timeZone: London },
        ]) {
          const said = short(input, now, viewer);
          expect(said).not.toMatch(iana);
          expect(said).not.toMatch(isoDay);
        }
  });
  it("says so when no time is known", () => {
    expect(short({}, now, "UTC")).toBe("Time not reported");
    expect(short({ at: "not a time" }, now, "UTC")).toBe("Time not reported");
  });
});

describe("fullWhen", () => {
  it("gives the whole time: source day, zone, seconds, and the viewer's own time when it differs", () => {
    expect(
      full(
        {
          at: "2026-07-01T12:30:15Z",
          calendarDate: "2026-07-01",
          timeZone: London,
        },
        "observed",
        "UTC",
      ),
    ).toBe(
      "Source day Wed, Jul 1, 2026 (Europe/London) · observed Wed, Jul 1, 2026, 1:30:15 PM GMT+1 (Europe/London); your time Wed, Jul 1, 2026, 12:30:15 PM UTC (UTC)",
    );
    expect(full({ at: "2026-11-21T13:48:00Z" }, "observed", London)).toBe(
      "Observed Sat, Nov 21, 2026, 1:48:00 PM GMT (Europe/London)",
    );
    expect(
      full({ calendarDate: "2026-11-23", timeZone: London }, "observed", "UTC"),
    ).toBe(
      "Source day Mon, Nov 23, 2026 (Europe/London) · exact time not supplied",
    );
    expect(full({}, "", "UTC")).toBe("Time not reported");
  });
});

describe("When", () => {
  it("keeps the machine time and the whole time beside the short words", () => {
    render(
      <When
        verb="observed"
        at="2026-11-24T09:05:00Z"
        now={Date.parse("2026-11-24T15:00:00Z")}
      />,
    );
    const time = screen.getByText(/^Today, 9:05/);
    expect(time.tagName).toBe("TIME");
    expect(time).toHaveAttribute("datetime", "2026-11-24T09:05:00Z");
    expect(plain(time.getAttribute("title")!)).toBe(
      "Observed Tue, Nov 24, 2026, 9:05:00 AM UTC (UTC)",
    );
  });
  it("gives a day-only figure its day as the machine time", () => {
    render(<When calendarDate="2026-11-23" timeZone={London} />);
    expect(document.querySelector("time")).toHaveAttribute(
      "datetime",
      "2026-11-23",
    );
  });
});

// The screenshot's Home cards: daily Garmin figures with their source day and zone, a
// workout with its start, and a glucose reading. None prints an ISO date or a zone's IANA
// name; each time keeps its whole form in its tooltip, and states stay apart from times.
describe("Home's cards", () => {
  const now = "2026-11-24T15:00:00Z";
  const daily = (
    calendarDate: string,
    at: string | null,
  ): HealthProvenance => ({
    sourceId: "garmin",
    recordId: "demo:daily",
    observedAt: at,
    calendarDate,
    timeZone: London,
    demo: false,
    kind: "recorded",
  });
  const metric = (
    id: string,
    value: number,
    provenance: HealthProvenance,
    status: "available" | "stale" = "available",
  ) => ({ id, label: id, value, unit: "", provenance, status });
  const data: ObservatoryData = {
    ...sampleHealth,
    sources: sampleHealth.sources.map((s) =>
      s.id === "garmin"
        ? {
            ...s,
            connected: true,
            status: "available" as const,
            calendarDate: "2026-11-24",
            sampleAt: "2026-11-24T00:00:00Z",
          }
        : s.id === glucoseSlot
          ? {
              ...s,
              connected: true,
              status: "stale" as const,
              sampleAt: "2026-11-23T21:05:00Z",
            }
          : s,
    ),
    current: {
      ...sampleHealth.current,
      provenance: {
        sourceId: "demo",
        recordId: "demo:glucose",
        observedAt: "2026-11-24T14:55:00Z",
        retrievedAt: now,
        demo: false,
        kind: "live",
      },
    },
    steps: metric("steps", 8000, daily("2026-11-24", "2026-11-24T00:00:00Z")),
    recovery: {
      sleepMinutes: 450,
      restingHeartRate: 54,
      overnightHrvMs: 48,
      provenance: daily("2026-11-24", "2026-11-24T00:00:00Z"),
      metrics: {
        sleep: metric("sleep", 450, daily("2026-11-24", null)),
        restingHeartRate: metric(
          "rhr",
          54,
          daily("2026-11-24", "2026-11-24T00:00:00Z"),
        ),
        overnightHrv: metric(
          "hrv",
          48,
          daily("2026-11-23", "2026-11-23T00:00:00Z"),
          "stale",
        ),
      },
    },
    workouts: [
      {
        ...sampleHealth.workouts[0],
        startedAt: "2026-11-21T13:48:00Z",
        provenance: daily("2026-11-21", "2026-11-21T13:48:00Z"),
      },
    ],
  };
  const noWalls = (el: HTMLElement) => {
    const text = plain(el.textContent ?? "");
    expect(text).not.toMatch(iana);
    expect(text).not.toMatch(isoDay);
    expect(text).not.toMatch(/(AM|PM|GMT|UTC|\+1)[a-z]/);
    for (const time of el.querySelectorAll("time")) {
      expect(time.getAttribute("datetime")).toBeTruthy();
      expect(time.getAttribute("title")).toMatch(/\d:\d{2}:\d{2}|Source day/);
    }
  };
  const at = () => {
    vi.useFakeTimers({ toFake: ["Date"] });
    vi.setSystemTime(new Date(now));
  };
  it("recovery: each signal's day, and a stale one says so apart from its time", () => {
    at();
    const { container } = render(
      <RecoveryPart data={data} blocked={false} onOpen={() => {}} />,
    );
    noWalls(container);
    const pair = container.querySelector(".recovery-pair")!;
    const [heart, hrv] = [...pair.querySelectorAll(":scope > span > small")];
    expect(plain(heart.textContent!)).toBe("Today");
    expect(plain(hrv.textContent!)).toBe("Yesterday · stale");
    expect(heart.querySelector("time")!.getAttribute("title")).toContain(
      "Source day Tue, Nov 24, 2026 (Europe/London)",
    );
    expect(container.querySelector(".sleep-observation")).toHaveTextContent(
      "sleep · Today",
    );
  });
  it("training: the run's day and start, and the day's steps", () => {
    at();
    const { container } = render(
      <TrainingPart data={data} blocked={false} demo={false} onOpen={() => {}} />,
    );
    noWalls(container);
    expect(
      plain(container.querySelector(".workout-observation")!.textContent!),
    ).toBe("52 min · load 142 · Nov 21, 1:48 PM");
    expect(container).toHaveTextContent("8,000 steps · Today");
  });
  it("glucose: one time, in the caption, and the source at the foot", () => {
    at();
    const { container } = render(
      <GlucosePart
        data={data}
        state="ready"
        blocked={false}
        onOpen={() => {}}
      />,
    );
    noWalls(container);
    const caption = container.querySelector(".metric-caption")!;
    expect(caption.querySelector("span")).toHaveTextContent("Recorded reading");
    expect(caption.querySelectorAll("time")).toHaveLength(1);
    expect(plain(caption.querySelector("time")!.textContent!)).toBe(
      "Today, 2:55 PM",
    );
    // The time is said once on the tile; the panel's foot has the whole of it.
    expect(container.querySelectorAll("time")).toHaveLength(1);
    expect(container.querySelector(".tile-footer")).toHaveTextContent(
      "Sample data",
    );
  });
  it("the stale-source note says when, briefly", () => {
    at();
    render(<FreshnessNote sources={data.sources} onSources={() => {}} />);
    const note = screen.getByRole("button");
    expect(plain(note.textContent!)).toMatch(
      /stale · last observed Yesterday, 9:05 PM$/,
    );
    noWalls(note);
  });
  it("the source strip finds a source day's zone from that source's own readings", () => {
    const garmin = data.sources.find((s) => s.id === "garmin")!;
    expect(sourceDayZone(data, garmin)).toBe(London);
    expect(sourceDayZone(data, { id: "garmin" })).toBeUndefined();
    expect(
      sourceDayZone(data, { id: "garmin", calendarDate: "2020-01-01" }),
    ).toBeUndefined();
  });
  it("the panel a tile opens gives the whole time at its foot", () => {
    at();
    const { container } = render(
      <Origin value={daily("2026-11-24", "2026-11-24T00:00:00Z")} />,
    );
    expect(plain(container.querySelector(".origin p")!.textContent!)).toBe(
      "Garmin · Source day Tue, Nov 24, 2026 (Europe/London) · observed Tue, Nov 24, 2026, 12:00:00 AM GMT (Europe/London)",
    );
  });
  it("a panel's foot keeps the whole time; the card's label is the short one", () => {
    at();
    const provenance = daily("2026-11-21", "2026-11-21T13:48:00Z");
    expect(plain(observationLabel(provenance))).toBe("Nov 21, 1:48 PM");
    expect(plain(observationDetail(provenance))).toBe(
      "Source day Sat, Nov 21, 2026 (Europe/London) · observed Sat, Nov 21, 2026, 1:48:00 PM GMT (Europe/London)",
    );
  });
});
