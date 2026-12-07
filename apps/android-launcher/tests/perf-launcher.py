"""The launcher's performance baseline on a connected emulator (docs/dev/performance.md).

python apps/android-launcher/tests/perf-launcher.py --serial emulator-5554 --package <id> --tap 285,732 --tap 795,732
    [--rounds 3] [--startup-only] [--initial-cache empty|primed] [--clear-fixture-cache] [--out launcher.json]

Needs an emulator system image whose WebViews expose DevTools (the Google APIs images, which are userdebug), or a
debug build, with the launcher already connected to a household (the instrumented tests' fixture server will do) and
the Home previews to measure in place. Each --tap is the centre of one Home preview that is not interactive (the whole
card opens its reader). It only reads from the household: it starts the launcher, goes to Clock and back, opens each
preview's reader and presses Back, opens it once more while its card is still open, closes that card, turns mobile data
off and on, and reads each WebView's own timing over DevTools. It records timings, counts and sizes, never content.
Emulator numbers are not handset numbers.
"""
import argparse
import asyncio
import json
import re
import subprocess
import time
import urllib.parse
import urllib.request

import websockets

# Record the first rendering opportunity with real content in this document.
# Discovery order is not Home order, and a loading/error/fallback message is never a value.
OBSERVE = """new Promise(resolve => {
  const selectors = SELECTORS;
  const attached = performance.timeOrigin + performance.now();
  const alreadyPresent = selectors.some(([, sel]) => document.querySelector(sel));
  let frame;
  const finish = result => {
    clearTimeout(timer);
    cancelAnimationFrame(frame);
    observer.disconnect();
    document.removeEventListener('visibilitychange', sample);
    resolve(result);
  };
  const sample = () => {
    if (document.hidden || frame) return;
    const hit = selectors.find(([_, selector]) => document.querySelector(selector));
    if (!hit) return;
    frame = requestAnimationFrame(() => {
      frame = undefined;
      const el = document.querySelector(hit[1]);
      if (!el || document.hidden) return;
      const style = getComputedStyle(el);
      if (!el.getClientRects().length || style.visibility !== 'visible' || Number(style.opacity) === 0) {
        sample();
        return;
      }
      finish({kind: hit[0], attached, alreadyPresent, time: performance.timeOrigin + performance.now()});
    });
  };
  const observer = new MutationObserver(sample);
  const timer = setTimeout(() => finish(null), TIMEOUT_MS);
  observer.observe(document, {attributes:true, childList:true, subtree:true});
  document.addEventListener('visibilitychange', sample);
  sample();
})"""
SELECTORS = {
    "card": [["value", "[data-preview-kind=generated] .preview-value"], ["authored", ".launcher-authored.drawn"],
             ["glucose", ".launcher-glucose .glucose-preview-reading > span"]],
    "reader": [["reader", "iframe.dashboard-frame.drawn"]],
}

# Keep endpoint names and timing only, even for a reader with private query parameters.
RESOURCES = """(() => ({origin: performance.timeOrigin,
  html_request: Math.round(performance.getEntriesByType('navigation')[0].requestStart),
  html_end: Math.round(performance.getEntriesByType('navigation')[0].responseEnd),
  res: performance.getEntriesByType('resource').flatMap(e => {
    const u = new URL(e.name);
    if (u.origin !== location.origin) return [];
    const asset = u.pathname.startsWith('/assets/');
    if (!asset && !u.pathname.startsWith('/api/') && u.pathname !== '/launcher-companion.json') return [];
    const allowed = ['/api/instance', '/api/dashboards', '/api/graph', '/api/insights', '/api/screens',
                     '/api/observatory', '/launcher-companion.json'];
    const path = asset ? '/assets/' : allowed.includes(u.pathname) ? u.pathname : '/api/other';
    return [{path, data: u.searchParams.has('data'), preview: u.searchParams.get('preview') === '1',
      request: Math.round(e.requestStart), first_byte: Math.round(e.responseStart),
      start: Math.round(e.startTime), end: Math.round(e.responseEnd), bytes: e.transferSize}];
  })}))()"""
# Wait this long after the last first-content before reading each page's request list, so late reads are counted.
SETTLE_S = 2


class Device:
    def __init__(self, serial, package, port):
        self.serial, self.package, self.port = serial, package, port
        self.main = package + "/io.github.pattern_house_creative.rhythm.launcher.MainActivity"

    def adb(self, *args, check=True):
        return subprocess.run(["adb", "-s", self.serial, *args], capture_output=True, text=True, check=check).stdout.strip()

    def stamped(self, command):
        """Run a device command, returning the device clock read in the same shell just before it, and its output.
        A separate `date` call would start the clock one adb round trip early."""
        stamp, _, output = self.adb("shell", f"date +%s%3N; {command}").partition("\n")
        return int(stamp), output

    def forward(self):
        pid = self.adb("shell", f"pidof {self.package}", check=False).split()
        subprocess.run(["adb", "-s", self.serial, "forward", "--remove", f"tcp:{self.port}"], capture_output=True)
        if pid:
            self.adb("forward", f"tcp:{self.port}", f"localabstract:webview_devtools_remote_{pid[0]}")

    def pages(self):
        try:
            with urllib.request.urlopen(f"http://127.0.0.1:{self.port}/json/list", timeout=2) as r:
                return [t for t in json.loads(r.read()) if t["type"] == "page"]
        except Exception:
            return []

    def memory(self):
        raw = self.adb("shell", f"dumpsys meminfo {self.package}")
        find = lambda pattern: int(m.group(1)) if (m := re.search(pattern, raw)) else None
        return {"pss_kb": find(r"TOTAL PSS:\s+(\d+)"), "webviews": find(r"WebViews:\s+(\d+)"), "activities": find(r"Activities:\s+(\d+)")}

    def close_readers(self):
        """Close the pages left open, so the next tap opens one anew. Only tasks that hold a reader and not Home: on a
        launcher whose reader ends with Back there are none."""
        shown = self.adb("shell", "dumpsys activity activities", check=False)
        tasks = lambda activity: set(re.findall(rf"{re.escape(self.package)}/\S*\.{activity} t(\d+)", shown))
        left = sorted(tasks("ReaderActivity") - tasks("MainActivity"), key=int)
        for task in left:
            self.adb("shell", f"am stack remove {task}", check=False)
        return len(left)

    def reset_frames(self):
        self.adb("shell", f"dumpsys gfxinfo {self.package} reset")

    def frames(self):
        shown = self.adb("shell", f"dumpsys gfxinfo {self.package}")
        return {k: (re.search(k + r":\s*([^\n]+)", shown) or [None, None])[1]
                for k in ["Total frames rendered", "Janky frames", "50th percentile", "90th percentile", "99th percentile"]}

    def cpu_ticks(self):
        pids = (self.adb("shell", f"pidof {self.package}", check=False) + " "
                + self.adb("shell", "ps -A -o PID,NAME | grep sandboxed_process | awk '{print $1}'", check=False)).split()
        total = 0
        for pid in pids:
            stat = self.adb("shell", f"cat /proc/{pid}/stat", check=False)
            if stat:
                fields = stat.rsplit(")", 1)[1].split()
                total += int(fields[11]) + int(fields[12])
        return total


def kind(url):
    return {"/launcher.html": "reader", "/launcher-card.html": "card"}.get(urllib.parse.urlsplit(url).path, "other")


async def command(ws_url, method, params):
    async with websockets.connect(ws_url, max_size=2**24, open_timeout=5) as ws:
        await ws.send(json.dumps({"id": 1, "method": method, "params": params}))
        while True:
            message = json.loads(await ws.recv())
            if message.get("id") == 1:
                if "error" in message:
                    raise RuntimeError(f"{method} failed")
                return message["result"]


async def evaluate(ws_url, expression):
    result = await command(ws_url, "Runtime.evaluate", {"expression": expression, "returnByValue": True, "awaitPromise": True})
    return result.get("result", {}).get("value")


def slot_at(geometry, taps):
    left, top = geometry.get("screenX", 0), geometry.get("screenY", 0)
    for index, (x, y) in enumerate(taps):
        if left <= x < left + geometry.get("width", 0) and top <= y < top + geometry.get("height", 0):
            return index
    return None


async def new_pages(device, before, want, count, t0, timeout=40, taps=None):
    """Observe each new page immediately, then collect the settled resource counts together."""
    end = time.monotonic() + timeout
    tasks = {}
    seen = set(before)

    async def observe(page):
        expression = OBSERVE.replace("SELECTORS", json.dumps(SELECTORS[want]))
        while time.monotonic() < end:
            try:
                remaining = end - time.monotonic()
                probe = expression.replace("TIMEOUT_MS", str(max(1, round(remaining * 1000))))
                hit = await asyncio.wait_for(evaluate(page["webSocketDebuggerUrl"], probe), remaining)
                if hit:
                    return hit
            except (OSError, TimeoutError, RuntimeError, websockets.ConnectionClosed):
                pass
            await asyncio.sleep(0.025)
        return None

    while len(tasks) < count and time.monotonic() < end:
        for page in await asyncio.to_thread(device.pages):
            tid = page["id"]
            if tid not in seen and kind(page["url"]) == want:
                geometry = json.loads(page.get("description") or "{}")
                if geometry.get("visible") is False:
                    continue
                slot = slot_at(geometry, taps) if taps else len(tasks)
                if slot is None or slot in tasks:
                    continue
                seen.add(tid)
                tasks[slot] = (geometry, page, asyncio.create_task(observe(page)))
        if len(tasks) < count:
            await asyncio.sleep(0.025)
    slots = sorted(tasks)
    ordered = [tasks[slot] for slot in slots]
    hits = await asyncio.gather(*(t[2] for t in ordered))
    await asyncio.sleep(SETTLE_S)
    results = []
    for slot, (geometry, page, _), hit in zip(slots, ordered, hits):
        v = await evaluate(page["webSocketDebuggerUrl"], RESOURCES)
        static = [r for r in v["res"] if r["path"] == "/assets/"]
        api = [r for r in v["res"] if r["path"] != "/assets/"]
        results.append({"slot": slot + 1, "left": geometry.get("screenX"), "top": geometry.get("screenY"),
                        "webview_created_ms": round(v["origin"] - t0),
                        "useful_ms": round(hit["time"] - t0) if hit else None,
                        "observer_ms": round(hit["attached"] - t0) if hit else None,
                        "already_present": hit["alreadyPresent"] if hit else None,
                        "html_request_ms": v["html_request"], "html_end_ms": v["html_end"],
                        "kind": hit["kind"] if hit else None,
                        "static_files": len(static), "static_bytes": sum(r["bytes"] for r in static),
                        "api_requests": len(api), "api_bytes": sum(r["bytes"] for r in api), "api": api})
    return results


async def returned(device, before, tap):
    """Tap a preview whose page is still open: when that same document is seen again, and how many were loaded instead."""
    for page in before.values():
        await evaluate(page["webSocketDebuggerUrl"], "(() => { window.__back = null; document.addEventListener('visibilitychange',"
                       " () => { if (!document.hidden) window.__back ??= performance.timeOrigin + performance.now(); }); })()")
    t0, _ = device.stamped(f"input tap {tap[0]} {tap[1]}")
    await asyncio.sleep(4)
    seen = [await evaluate(page["webSocketDebuggerUrl"], "window.__back") for page in before.values()]
    seen = [at for at in seen if at]
    return {"visible_ms": round(min(seen) - t0) if seen else None,
            "loaded_again": len([p for p in device.pages() if kind(p["url"]) == "reader" and p["id"] not in before])}


async def run(device, taps, rounds, startup_only=False, initial_cache="unspecified", clear_cache=False):
    report = {"android": device.adb("shell", "getprop ro.build.version.release"),
              "webview": (re.search(r"\(com.google.android.webview, ([\d.]+)\)", device.adb("shell", "dumpsys webviewupdate")) or [None, None])[1],
              "launcher": device.adb("shell", f"dumpsys package {device.package} | grep -m1 versionName", check=False), "runs": []}
    add = lambda **row: report["runs"].append(row)
    if clear_cache:
        device.forward()
        pages = [p for p in device.pages() if kind(p["url"]) == "card"]
        if not pages:
            raise SystemExit("Open the fixture Home with a connected preview before clearing its HTTP cache.")
        await command(pages[0]["webSocketDebuggerUrl"], "Network.clearBrowserCache", {})
        initial_cache = "empty"
    for round_ in range(rounds):
        device.adb("shell", f"am force-stop {device.package}")
        time.sleep(2)
        t0, launch = device.stamped(f"am start -W -n {device.main}")
        device.forward()
        add(scenario="cold-start", round=round_, http_cache=initial_cache if round_ == 0 else "retained", activity_ms=int(re.search(r"TotalTime: (\d+)", launch).group(1)),
            previews=await new_pages(device, set(), "card", len(taps), t0, taps=taps), memory=device.memory())
        if startup_only:
            continue
        time.sleep(3)
        cards = {t["id"]: t for t in device.pages() if kind(t["url"]) == "card"}
        for t in cards.values():
            await evaluate(t["webSocketDebuggerUrl"], "(() => { window.__shown = []; window.__seen = performance.getEntriesByType('resource').length;"
                           " document.addEventListener('visibilitychange', () => window.__shown.push([document.visibilityState, performance.timeOrigin + performance.now()])); })()")
        device.adb("shell", "am start -a android.intent.action.SHOW_ALARMS")
        time.sleep(4)
        # -W answers once Home's window is drawn again; TotalTime is how long that took.
        t0, back = device.stamped(f"am start -W -n {device.main}")
        drawn = re.search(r"TotalTime: (\d+)", back)
        await asyncio.sleep(8)
        resumed = []
        for tid, t in {t["id"]: t for t in device.pages() if kind(t["url"]) == "card"}.items():
            v = await evaluate(t["webSocketDebuggerUrl"], "(() => ({shown: window.__shown || [], more: performance.getEntriesByType('resource').length - (window.__seen ?? 0)}))()")
            visible = [s for s in v["shown"] if s[0] == "visible"]
            resumed.append({"same_document": tid in cards, "visible_ms": round(visible[-1][1] - t0) if visible else None,
                            "home_drawn_ms": int(drawn.group(1)) if drawn else None, "new_requests": v["more"]})
        add(scenario="resume-from-clock", round=round_, previews=resumed)
        for i, (x, y) in enumerate(taps):
            for repeat in range(2):
                before = {t["id"] for t in device.pages()}
                device.reset_frames()
                t0, _ = device.stamped(f"input tap {x} {y}")
                reader = await new_pages(device, before, "reader", 1, t0, timeout=30)
                opening, memory = device.frames(), device.memory()
                device.reset_frames()
                device.adb("shell", "input keyevent 4")
                time.sleep(3)
                add(scenario=f"open-reader-{i}", round=round_, repeat=repeat, reader=reader, memory=memory,
                    frames={"opening": opening, "closing": device.frames()})
                left = {t["id"]: t for t in device.pages() if kind(t["url"]) == "reader"}
                if repeat and left:
                    add(scenario=f"return-to-reader-{i}", round=round_, reader=await returned(device, left, (x, y)))
                    device.adb("shell", "input keyevent 4")
                    time.sleep(3)
                if device.close_readers():
                    time.sleep(1)
        device.adb("shell", "svc data disable")
        time.sleep(5)
        before = {t["id"] for t in device.pages()}
        t0, _ = device.stamped("svc data enable")
        add(scenario="network-restored", round=round_, previews=await new_pages(device, before, "card", len(taps), t0, timeout=30, taps=taps))
        time.sleep(4)
    if startup_only:
        return report
    device.adb("shell", f"am start -n {device.main}")
    time.sleep(10)
    c0, w0 = device.cpu_ticks(), time.monotonic()
    time.sleep(60)
    c1, w1 = device.cpu_ticks(), time.monotonic()
    report["idle_home"] = {"cpu_ms_per_s": round((c1 - c0) * 10 / (w1 - w0), 1), "memory": device.memory()}
    device.reset_frames()
    for _ in range(4):
        device.adb("shell", "input swipe 540 2000 540 600 250")
        time.sleep(1.2)
        device.adb("shell", "input keyevent 4")
        time.sleep(1.2)
    report["drawer_frames"] = device.frames()
    return report


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--serial", required=True)
    ap.add_argument("--package", required=True)
    ap.add_argument("--tap", action="append", required=True, help="x,y of a Home preview that is not interactive")
    ap.add_argument("--rounds", type=int, default=3)
    ap.add_argument("--port", type=int, default=9557)
    ap.add_argument("--startup-only", action="store_true", help="only run the cold process starts")
    ap.add_argument("--initial-cache", choices=["empty", "primed", "unspecified"], default="unspecified",
                    help="record how the operator prepared the HTTP cache before round one")
    ap.add_argument("--clear-fixture-cache", action="store_true",
                    help="clear only the disposable fixture WebViews' HTTP cache before round one")
    ap.add_argument("--out")
    a = ap.parse_args()
    if a.rounds < 1:
        ap.error("--rounds must be positive")
    if a.clear_fixture_cache and (not a.serial.startswith("emulator-") or
                                  a.package != "io.github.pattern_house_creative.rhythm.launcher.fixture"):
        ap.error("--clear-fixture-cache requires the emulator fixture")
    taps = [tuple(int(v) for v in t.split(",")) for t in a.tap]
    report = asyncio.run(run(Device(a.serial, a.package, a.port), taps, a.rounds, a.startup_only, a.initial_cache, a.clear_fixture_cache))
    text = json.dumps(report, indent=1)
    if a.out:
        open(a.out, "w").write(text)
    print(text)
    if not startup_complete(report, len(taps)):
        raise SystemExit("A requested startup preview did not show useful content.")


def startup_complete(report, count):
    """Every cold start found each tapped preview, and each showed content, so no number stands for a missing one."""
    return all(len(row["previews"]) == count and all(p["useful_ms"] is not None for p in row["previews"])
               for row in report["runs"] if row["scenario"] == "cold-start")


if __name__ == "__main__":
    main()
