import { useEffect, useId, useRef, useState } from "react";
import { PlaceLink } from "./PlaceLink";
import {
  ChevronLeft,
  ChevronRight,
  Clock3,
  Download,
  ListChecks,
  Pause,
  Play,
  Spline,
} from "lucide-react";
import { connectHints, isDemo, stamp, statusLabel, sourceDayZone } from "./health";
import { ConnectHint } from "./ConnectHint";
import { Connections } from "./ConnectionsSection";
import { SharingSection } from "./SharingSection";
import { EngineModels } from "./EngineModels";
import { SyncNow } from "./SyncNow";
import { When } from "./When";
import { instance } from "./instance";
import { cornerNames, corners } from "./dashboards";
import type { Corner, DashboardCards, DashboardSummary } from "./dashboards";
import { cleanName } from "./screens";
import type { Layout } from "./screens";
import type { DemoState, ObservatoryData } from "./model";
import { restoreScroll } from "./places";
import type { Place, Section } from "./places";
import { MembersSection } from "./SignIn";
import { VaultSection } from "./Vault";
import { signedIn } from "./signInState";

type InstallEvent = Event & {
  prompt: () => Promise<void>;
  userChoice: Promise<{ outcome: string }>;
};

// Settings (docs/dev/screens.md, "Settings and Dashboards"): a place the app navigates to, with a section for each
// kind of thing it holds, each at an address of its own (places.ts). Only what exists is grouped: a section shows
// only where it has something (Connections, Sharing and Models only with an engine), and every control is in one
// section alone. The sources' freshness stays exact: a short time and the source's state on each row, and the whole
// of its times, its access and how to connect it one tap away.
export interface SettingsProps {
  section: Section | null;
  go: (place: Place | null) => void;
  data: ObservatoryData;
  state: DemoState;
  setState: (s: DemoState) => void;
  paused: boolean;
  setPaused: (p: boolean) => void;
  idleReturn: boolean;
  setIdleReturn: (on: boolean) => void;
  automaticLinks: boolean;
  setAutomaticLinks: (on: boolean) => void;
  workItems: boolean;
  // Offered only while the map has a work item, or while they are hidden on this screen.
  setWorkItems?: (on: boolean) => void;
  layout: Layout;
  setLayout: (layout: Layout) => void;
  // This screen's Home is arranged by hand (a Home grid): choosing a layout puts that layout's design back.
  arranged: boolean;
  home: {
    dashboard: { title: string | null; missing: boolean; failed?: boolean } | null;
    onRestore: () => void;
  };
  screenName?: { name: string; onRename: (name: string) => Promise<boolean> };
  // Which dashboard's card each Home corner shows, with an engine that keeps them.
  cards?: {
    dashboards: DashboardSummary[];
    chosen: DashboardCards;
    onChoose: (corner: Corner, dashboard: string | null) => Promise<void>;
  };
  // How many dashboards are saved, for Dashboards' line in the navigation.
  dashboardCount: number;
  onChanged?: () => void;
}

interface SectionInfo {
  id: Section;
  title: string;
  summary: string;
}

// The sections this app has now, in order, with what each holds.
function settingsSections(live: boolean): SectionInfo[] {
  return [
    {
      id: "sources",
      title: "Sources",
      summary: "Each source’s state and when it last observed something",
    },
    ...(live
      ? [
          {
            id: "connections" as const,
            title: "Connections",
            summary: "Accounts Rhythm reads, their providers, and T3",
          },
          {
            id: "sharing" as const,
            title: "Sharing",
            summary: "Invited guests and their dashboard permissions",
          },
        ]
      : []),
    // A Family admin's own session alone (docs/security.md, Signing in).
    ...(live && signedIn().admin
      ? [
          {
            id: "members" as const,
            title: "Members",
            summary: "Who signs in here, their codes and sessions, and shared screens",
          },
        ]
      : []),
    // A person's own session alone (docs/security.md, Locked things).
    ...(live && signedIn().person
      ? [
          {
            id: "vault" as const,
            title: "Locked things",
            summary: "Your vault for Private notes and files, its passphrase and recovery",
          },
        ]
      : []),
    {
      id: "home",
      title: "Home & this screen",
      summary: "Layout, what Home shows, and this screen’s name",
    },
    {
      id: "display",
      title: "Display",
      summary: "Motion, the idle return and what the sky draws",
    },
    ...(live
      ? [
          {
            id: "models" as const,
            title: "Models",
            summary: "The engine’s models and what each is for",
          },
        ]
      : []),
    {
      id: "device",
      title: "This device",
      summary: "Install the app, and what this browser keeps",
    },
  ];
}


export function Settings(props: SettingsProps) {
  const { section, go } = props;
  const live = instance().mode === "live";
  const all = settingsSections(live);
  // An address naming a section this app doesn't have (Connections in the demo) shows the overview.
  const open = all.find((s) => s.id === section) ?? null;
  const heading = useRef<HTMLHeadingElement>(null);
  // A section opened, or the overview again: its heading takes focus and it starts at its top, so a keyboard or a
  // screen reader lands on what was asked for.
  const shown = open?.id ?? null;
  useEffect(() => {
    restoreScroll();
    heading.current?.focus({ preventScroll: true });
  }, [shown]);
  return (
    <div className="settings-place" data-section={open?.id ?? "overview"}>
      <nav className="settings-nav" aria-label="Settings">
        <PlaceLink
          to={{ kind: "settings", section: null }}
          go={go}
          current={!open}
          className="settings-nav-title"
        >
          Settings
        </PlaceLink>
        <ul>
          <li>
            <PlaceLink to={{ kind: "dashboards", dashboard: null }} go={go}>
              <span>Dashboards</span>
              <small>{props.dashboardCount ? `${props.dashboardCount} saved` : "None saved yet"}</small>
            </PlaceLink>
          </li>
          {all.map((s) => (
            <li key={s.id}>
              <PlaceLink
                to={{ kind: "settings", section: s.id }}
                go={go}
                current={open?.id === s.id}
              >
                <span>{s.title}</span>
              </PlaceLink>
            </li>
          ))}
        </ul>
      </nav>
      <div className="settings-body">
        {open ? (
          <div className="settings-section" role="region" aria-label={open.title + " settings"}>
            <PlaceLink
              to={{ kind: "settings", section: null }}
              go={go}
              className="settings-back"
            >
              <ChevronLeft size={16} aria-hidden="true" /> Settings
            </PlaceLink>
            <h2 id="settings-heading" ref={heading} tabIndex={-1}>
              {open.title}
            </h2>
            <SectionBody {...props} section={open.id} />
          </div>
        ) : (
          <section aria-labelledby="settings-heading" className="settings-overview">
            <h2 id="settings-heading" ref={heading} tabIndex={-1}>
              Settings
            </h2>
            <ul className="settings-index">
              <li>
                <PlaceLink to={{ kind: "dashboards", dashboard: null }} go={go}>
                  <span>
                    <b>Dashboards</b>
                    <small>
                      {props.dashboardCount
                        ? `Find and open your ${props.dashboardCount} saved ${props.dashboardCount === 1 ? "dashboard" : "dashboards"}`
                        : "Your saved dashboards, once your assistant makes one"}
                    </small>
                  </span>
                  <ChevronRight size={16} aria-hidden="true" />
                </PlaceLink>
              </li>
              {all.map((s) => (
                <li key={s.id}>
                  <PlaceLink to={{ kind: "settings", section: s.id }} go={go}>
                    <span>
                      <b>{s.title}</b>
                      <small>{overviewLine(s.id, props) ?? s.summary}</small>
                    </span>
                    <ChevronRight size={16} aria-hidden="true" />
                  </PlaceLink>
                </li>
              ))}
            </ul>
          </section>
        )}
      </div>
    </div>
  );
}

// What a section's row in the overview says about where it stands now, where that can be told without reading
// anything more.
function overviewLine(id: Section, p: SettingsProps): string | null {
  if (id === "sources") {
    if (isDemo(p.data)) return "Fictional sample sources";
    const sources = p.data.sources;
    const connected = sources.filter(s => s.connected).length;
    const checking = sources.filter(s => s.checking).length;
    const stale = sources.filter(s => !s.checking && (s.status === "unavailable" || s.status === "stale")).length;
    return [connected + " connected", checking && checking + " checking", stale && stale + " stale or unavailable"]
      .filter(Boolean).join(" · ");
  }
  if (id === "home") {
    const layout = layoutNames[p.layout];
    return p.home.dashboard
      ? `Home: ${p.home.dashboard.title ?? "a saved dashboard"} · ${layout} layout`
      : `Home: the sky and tiles · ${layout} layout`;
  }
  if (id === "display")
    return [
      p.paused ? "Motion paused" : "Motion on",
      p.idleReturn ? "idle return on" : "idle return off",
      p.automaticLinks ? "automatic links on" : "automatic links off",
    ].join(" · ");
  return null;
}

const layoutNames: Record<Layout, string> = {
  corners: "Corners",
  hero: "Tall column",
  band: "Rhythm band",
};

function SectionBody(props: SettingsProps & { section: Section }) {
  switch (props.section) {
    case "sources":
      return <SourcesSection {...props} />;
    case "connections":
      // Each connector and connected account, with health apart from data age (docs/dev/connectors.md).
      return <Connections />;
    case "sharing":
      // Each shared dashboard, its people and its history, or what turning sharing on needs (docs/dev/sharing.md).
      return <SharingSection go={props.go} />;
    case "members":
      // Sign-in codes and sessions, for a Family admin's own session (SignIn.tsx).
      return <MembersSection />;
    case "vault":
      // A person's vault: set up, open, a new passphrase, and a Family admin's recovery (Vault.tsx).
      return <VaultSection />;
    case "home":
      return <HomeSection {...props} />;
    case "display":
      return <DisplaySection {...props} />;
    case "models":
      // Each model's job and state, from the engine.
      return <EngineModels />;
    case "device":
      return <DeviceSection />;
  }
}

function SourcesSection({ data, state, setState, onChanged }: SettingsProps) {
  const demo = isDemo(data);
  return (
    <>
      <p className="settings-lead">
        {demo
          ? "Every signal here is fictional. No account is connected."
          : "Measurements keep their source, observation time and availability. Missing readings are never replaced with demo data."}
      </p>
      <div className="sources-list settings-sources">
        {onChanged && <button onClick={onChanged}>Open Changed lately</button>}
        {data.sources.map((s) => (
          <details key={s.id} className="source-row">
            <summary>
              <span>
                <b>{s.name}</b>
                <small>
                  {s.status === "disconnected" ? (
                    "Not connected"
                  ) : s.calendarDate || s.sampleAt ? (
                    <>
                      Observed{" "}
                      <When
                        verb="observed"
                        at={s.sampleAt}
                        calendarDate={s.calendarDate}
                        timeZone={sourceDayZone(data, s)}
                      />
                    </>
                  ) : (
                    "No observation yet"
                  )}
                </small>
              </span>
              <span className="source-status">{statusLabel(s).toUpperCase()}</span>
            </summary>
            {/* Two facts: the source's state, and only what is known of its access (a successful read proves it; a
                failed one says nothing either way). */}
            <div className="source-detail">
              {s.detail && <small>{s.detail}</small>}
              <small>
                {s.calendarDate
                  ? `Source day: ${s.calendarDate}`
                  : s.sampleAt && Number.isFinite(Date.parse(s.sampleAt))
                    ? `Observed: ${stamp(s.sampleAt)}`
                    : stamp(s.sampleAt)}
              </small>
              {s.lastSyncedAt && <small>Last successful sync: {stamp(s.lastSyncedAt)}</small>}
              {s.retrievedAt && <small>Retrieved: {stamp(s.retrievedAt)}</small>}
              {s.status === "disconnected" && connectHints[s.id] && (
                <small>
                  <ConnectHint slot={s.id} />
                </small>
              )}
              <small className="source-access">
                {s.status === "demo"
                  ? "No account connected"
                  : s.status !== "disconnected" && s.connected
                    ? "Access authorized"
                    : "Access not checked by a read yet"}
              </small>
            </div>
          </details>
        ))}
      </div>
      {/* Sync now for each source on the engine's clock (SB-P6-09); the demo has none. */}
      {instance().mode === "live" && <SyncNow />}
      {demo && (
        <label className="state-picker">
          Preview data state
          <select
            value={state}
            onChange={(e) => setState(e.target.value as DemoState)}
            aria-label="Preview data state"
          >
            <option value="ready">Ready demo</option>
            <option value="stale">Stale readings</option>
            <option value="empty">Empty data</option>
            <option value="loading">Loading</option>
            <option value="error">Source error</option>
          </select>
        </label>
      )}
      {demo && (
        <p className="chart-note">
          State previews demonstrate unavailable data without connecting to any provider. Browser connectivity is
          reported separately.
        </p>
      )}
      <div className="capability-note">
        <h3>Designed around available signals</h3>
        <p>
          What your sources record, each with its observation time: numbers from your own files, such as sleep, steps,
          heart rate or mood, and once connected, glucose readings and a watch’s sleep, heart rate, steps and workouts.
        </p>
        <p>
          {demo ? "All values here remain fictional." : "Readings may be missing or stale."} Field availability can
          vary by day. Sleep scores, readiness assessments, scheduled workouts and automatic knowledge relationships are
          not assumed.
        </p>
      </div>
    </>
  );
}

function HomeSection({ layout, setLayout, arranged, home, screenName, cards }: SettingsProps) {
  const layoutNote = useId();
  return (
    <>
      <div className="layout-choice">
        <h3>Wide-screen layout</h3>
        <div
          className="segmented"
          role="group"
          aria-label="Wide-screen layout of Home"
          aria-describedby={layoutNote}
        >
          {(Object.keys(layoutNames) as Layout[]).map((id) => (
            <button key={id} aria-pressed={!arranged && layout === id} onClick={() => setLayout(id)}>
              {layoutNames[id]}
            </button>
          ))}
        </div>
        {/* Phones and upright tablets keep their own arrangement (App.tsx: wide), so the choice says where it
            applies. */}
        <p className="chart-note" id={layoutNote}>
          This choice applies when there’s room for the wide layout.
        </p>
        {arranged && (
          <p className="chart-note">
            This screen's Home is arranged by hand. Choosing a layout puts that layout's design back.
          </p>
        )}
      </div>
      <HomeChoice {...home} />
      {cards && <CornerCards dashboards={cards.dashboards} chosen={cards.chosen} onChoose={cards.onChoose} />}
      {screenName && <ScreenName name={screenName.name} onRename={screenName.onRename} />}
    </>
  );
}

function DisplaySection({
  paused,
  setPaused,
  idleReturn,
  setIdleReturn,
  automaticLinks,
  setAutomaticLinks,
  workItems,
  setWorkItems,
}: SettingsProps) {
  const automaticNote = useId();
  const workNote = useId();
  return (
    <>
      <div className="settings-actions">
        <button onClick={() => setPaused(!paused)}>
          {paused ? <Play size={16} /> : <Pause size={16} />}{" "}
          {paused ? "Resume ambient motion" : "Pause ambient motion"}
        </button>
        <button aria-pressed={idleReturn} onClick={() => setIdleReturn(!idleReturn)}>
          <Clock3 size={16} />{" "}
          {idleReturn ? "Return to the sky after 2 idle minutes: on" : "Return to the sky after 2 idle minutes: off"}
        </button>
        {/* Display only: off hides the dashed links on the skies, never from the map or a star's panel. */}
        <button
          aria-pressed={automaticLinks}
          aria-describedby={automaticNote}
          onClick={() => setAutomaticLinks(!automaticLinks)}
        >
          <Spline size={16} aria-hidden="true" />{" "}
          {automaticLinks ? "Automatic links on the sky: on" : "Automatic links on the sky: off"}
        </button>
        {/* Display only: off leaves work items' stars off the skies, never out of the map or the Memories view. */}
        {setWorkItems && (
          <button aria-pressed={workItems} aria-describedby={workNote} onClick={() => setWorkItems(!workItems)}>
            <ListChecks size={16} aria-hidden="true" />{" "}
            {workItems ? "Work items on the sky: on" : "Work items on the sky: off"}
          </button>
        )}
      </div>
      <p className="chart-note" id={automaticNote}>
        {automaticLinks
          ? "Automatic links are the dashed lines nobody has confirmed: stars alike in meaning, topics, plugins' and Second Brain's links, and suggestions."
          : "Automatic links are hidden on the sky. A star you choose still shows all of its own, and its panel still lists them."}
      </p>
      {setWorkItems && (
        <p className="chart-note" id={workNote}>
          {workItems
            ? "Work items are a project's tasks, bugs, features and improvements: stars drawn as a small box."
            : "Work items are hidden on the sky. Nothing is deleted: the Memories view still lists them, and one you choose still shows."}
        </p>
      )}
    </>
  );
}

function DeviceSection() {
  const [installMessage, setInstallMessage] = useState("");
  const requestInstall = async () => {
    const event = (window as Window & { observatoryInstall?: InstallEvent }).observatoryInstall;
    if (event) {
      await event.prompt();
      const choice = await event.userChoice;
      setInstallMessage(
        choice.outcome === "accepted"
          ? "Installation accepted."
          : "Installation dismissed. Try again from your browser menu.",
      );
      delete (window as Window & { observatoryInstall?: InstallEvent }).observatoryInstall;
    } else
      setInstallMessage(
        "Use your browser’s “Install app” or “Add to Home Screen” option. On iPhone, open in Safari, tap Share, then Add to Home Screen. Availability depends on your browser.",
      );
  };
  return (
    <>
      <div className="settings-actions">
        <button onClick={requestInstall}>
          <Download size={16} /> Install Rhythm of Life
        </button>
      </div>
      {installMessage && (
        <p className="install-message" role="status">
          {installMessage}
        </p>
      )}
      <div className="origin">
        <p>
          Only static interface assets are cached. Measurements require an authenticated connection and are kept in
          memory only. While the tab is hidden they are covered, and they show again only once access is checked
          again; losing access clears them.
        </p>
      </div>
    </>
  );
}

// What a corner shows with no dashboard chosen for it.
const cornerTiles: Record<Corner, string> = {
  main: "Glucose tile when connected, else a hint",
  recovery: "Garmin recovery when connected",
  training: "Garmin training when connected",
  changed: "Changed lately",
};
// Each corner of the ambient screen shows its own tile, or a dashboard's card: tall in the main slot, compact in the
// others. Tapping a card opens its dashboard.
function CornerCards({
  dashboards,
  chosen,
  onChoose,
}: {
  dashboards: DashboardSummary[];
  chosen: DashboardCards;
  onChoose: (corner: Corner, dashboard: string | null) => Promise<void>;
}) {
  const [saving, setSaving] = useState<Corner | null>(null);
  const [failed, setFailed] = useState("");
  const choose = async (corner: Corner, value: string) => {
    setSaving(corner);
    setFailed("");
    try {
      await onChoose(corner, value || null);
    } catch {
      setFailed(`The ${cornerNames[corner]} corner couldn't be changed right now.`);
    } finally {
      setSaving(null);
    }
  };
  return (
    <div className="corner-cards">
      <h3>Home previews</h3>
      <p className="chart-note">
        {dashboards.length
          ? "Choose what appears in each Home position. A dashboard preview opens the full dashboard."
          : "After your assistant saves a dashboard, you can choose its preview for Home."}
      </p>
      {dashboards.length > 0 &&
        corners.map((corner) => (
          <label key={corner} className="corner-card">
            <span>{cornerNames[corner]}</span>
            <select
              aria-label={`${cornerNames[corner]} corner`}
              value={chosen[corner] ?? ""}
              disabled={saving !== null}
              onChange={(e) => void choose(corner, e.target.value)}
            >
              <option value="">{cornerTiles[corner]}</option>
              {dashboards.map((d) => (
                <option key={d.id} value={d.id}>
                  {d.title}
                </option>
              ))}
            </select>
          </label>
        ))}
      {failed && (
        <p className="chart-note" role="status">
          {failed}
        </p>
      )}
    </div>
  );
}

// This screen's Home, next to the layout it keeps: the sky and tiles, or a dashboard it shows full screen each time
// it goes Home (chosen from the dashboard itself, Set as Home here).
function HomeChoice({ dashboard, onRestore }: SettingsProps["home"]) {
  return (
    <div className="home-choice">
      <h3>Home</h3>
      <p className="chart-note">
        {!dashboard
          ? "This screen's Home is the sky and tiles. To show a dashboard here instead, open it and choose Set as Home here."
          : dashboard.missing
            ? "This screen's Home dashboard was deleted, so it shows the sky and tiles."
            : dashboard.failed
              ? "This screen's Home dashboard couldn't be opened here, so it shows the sky and tiles until the app is reloaded."
              : `This screen's Home is ${dashboard.title ?? "a saved dashboard"}, full screen: it shows each time this screen goes Home.`}
      </p>
      {dashboard && (
        <button className="dashboard-full" onClick={onRestore}>
          Restore default Home
        </button>
      )}
    </div>
  );
}

// This screen's name, next to the layout it keeps: what "Show on…" on another screen and an assistant call it. Saved
// on Enter or when the field is left. A rename made in another tab shows here unless someone is changing the name
// here, so leaving the field never puts the old name back.
export function ScreenName({
  name,
  onRename,
}: {
  name: string;
  onRename: (name: string) => Promise<boolean>;
}) {
  const [value, setValue] = useState(name);
  const [from, setFrom] = useState(name);
  if (name !== from) {
    setFrom(name);
    if (value.trim() === from) setValue(name);
  }
  const [said, setSaid] = useState("");
  const save = async () => {
    // Counted in characters, as the engine counts them: an emoji is one.
    const next = cleanName(value);
    if (next === name) return;
    if (!next) {
      setSaid("A name takes 1 to 60 characters.");
      return;
    }
    setSaid((await onRename(next)) ? "Saved." : "Saved on this screen; other screens see it once it reaches them.");
  };
  return (
    <form
      className="screen-name"
      onSubmit={(e) => {
        e.preventDefault();
        void save();
      }}
    >
      <label>
        <span>This screen's name</span>
        <input
          value={value}
          onChange={(e) => {
            setValue(Array.from(e.target.value).slice(0, 60).join(""));
            setSaid("");
          }}
          onBlur={() => void save()}
        />
      </label>
      {said && (
        <p className="chart-note" role="status">
          {said}
        </p>
      )}
    </form>
  );
}
