"""The performance baseline of the web app and its API (docs/dev/performance.md), read-only.

python tests/perf-baseline.py http://127.0.0.1:5173 [--rounds 3] [--out baseline.json] [--channel msedge] [--sky-stars 300]
    [--late-dashboards 14]

Runs against the demo (npm run dev) or an install's address. It only reads: it opens pages, waits, pans and zooms the
sky and taps a star; in the browser every POST other than the map's read (/api/graph) is aborted before it leaves, so
no screen is registered and nothing is written. It records timings, counts and sizes, never content. The launcher's
own pages (launcher.html and launcher-card.html) need an install whose mode is live and are skipped on the demo.
On the demo, --sky-stars N measures the sky on N fictional stars instead of the demo's few: the browser's map read is
answered with the demo's own stars copied and renamed, linked in chains, the last six with no link, as an install's
overview of 300 is, with cross-links around the hubs; everything else is the demo's. With --late-dashboards N it also
answers the dashboard list with N fictional dashboards (all but two naming four of those stars) once the first star is
drawn, as an install's list arrives after its map, so the sky lays out again with them, as the deployed sky does.
"""
import argparse
import copy
import gzip
import http.client
import json
import ssl
import statistics
import time
from urllib.parse import urlparse

from playwright.sync_api import sync_playwright

INIT = """window.__perf = {long: [], frames: []};
try { new PerformanceObserver(l => { for (const e of l.getEntries()) window.__perf.long.push([e.startTime, e.duration]); })
  .observe({type: 'longtask', buffered: true}); } catch (e) {}"""


def pct(values, q):
    v = sorted(values)
    if not v:
        return None
    k = (len(v) - 1) * q
    f = int(k)
    c = min(f + 1, len(v) - 1)
    return round(v[f] + (v[c] - v[f]) * (k - f))


class Api:
    """One kept-alive connection, so a sample measures the server and the payload, not the TLS handshake."""

    def __init__(self, base):
        u = urlparse(base)
        self.base = base.rstrip("/")
        conn = http.client.HTTPSConnection if u.scheme == "https" else http.client.HTTPConnection
        kwargs = {"context": ssl.create_default_context()} if u.scheme == "https" else {}
        self.c = conn(u.hostname, u.port or (443 if u.scheme == "https" else 80), timeout=40, **kwargs)

    def call(self, method, path, body=None, encoding="identity"):
        data = None if body is None else json.dumps(body).encode()
        headers = {"Accept": "application/json", "Origin": self.base, "Accept-Encoding": encoding}
        if data:
            headers["Content-Type"] = "application/json"
        t = time.perf_counter()
        self.c.request(method, path, body=data, headers=headers)
        r = self.c.getresponse()
        raw = r.read()
        return {"status": r.status, "ms": (time.perf_counter() - t) * 1000, "bytes": len(raw),
                "encoding": r.getheader("Content-Encoding"), "cache": r.getheader("Cache-Control"), "raw": raw}


def api_baseline(base, rounds):
    api = Api(base)
    reads = [("instance", "GET", "/api/instance", None), ("dashboards", "GET", "/api/dashboards", None),
             ("insights", "GET", "/api/insights", None), ("map", "POST", "/api/graph", {"operation": "discover"})]
    first = api.call("GET", "/api/dashboards")
    boards = json.loads(first["raw"]).get("dashboards", []) if first["status"] == 200 else []
    if boards:
        b = boards[0]
        reads += [("dashboard", "GET", f"/api/dashboards?id={b['id']}", None),
                  ("dashboard-data", "GET", f"/api/dashboards?id={b['id']}&version={b['version']}&data=1", None)]
    out = {}
    for name, method, path, body in reads:
        samples = []
        last = None
        for _ in range(rounds):
            last = api.call(method, path, body)
            samples.append(last["ms"])
            time.sleep(0.3)
        offered = api.call(method, path, body, "gzip, br")
        out[name] = {"status": last["status"], "p50_ms": pct(samples, 0.5), "p95_ms": pct(samples, 0.95), "bytes": last["bytes"],
                     "gzip_bytes_if_compressed": len(gzip.compress(last["raw"])), "encoding_when_offered": offered["encoding"],
                     "bytes_when_offered": offered["bytes"], "cache_control": last["cache"],
                     "cache_control_when_offered": offered["cache"]}
    return out


def guard(base):
    blocked = {"n": 0}

    def route(r):
        if r.request.method == "POST" and not r.request.url.startswith(base + "/api/graph"):
            blocked["n"] += 1
            return r.abort()
        return r.continue_()
    return route, blocked


def page_load(browser, base, route, url, marks, viewport, scale=1, nocache=False):
    ctx = browser.new_context(viewport=viewport, device_scale_factor=scale, service_workers="block" if nocache else "allow")
    ctx.route("**/*", route)
    ctx.add_init_script(INIT)
    page = ctx.new_page()
    cdp = ctx.new_cdp_session(page)
    cdp.send("Performance.enable")
    if nocache:
        cdp.send("Network.enable")
        cdp.send("Network.setCacheDisabled", {"cacheDisabled": True})
    sizes = []
    page.on("requestfinished", lambda q: sizes.append((q.url.startswith(base + "/api/"), q.sizes().get("responseBodySize", 0))))
    start = time.perf_counter()
    page.goto(url, wait_until="commit")
    times = {}
    for name, selector in marks:
        try:
            page.wait_for_selector(selector, state="attached", timeout=30000)
            times[name] = round((time.perf_counter() - start) * 1000)
        except Exception:
            times[name] = None
    page.wait_for_timeout(2500)
    long = page.evaluate("() => window.__perf.long")
    heap = {m["name"]: m["value"] for m in cdp.send("Performance.getMetrics")["metrics"]}.get("JSHeapUsedSize", 0)
    ctx.close()
    return {"marks": times, "requests": len(sizes), "bytes": sum(s for _, s in sizes), "api_requests": sum(1 for a, _ in sizes if a),
            "api_bytes": sum(s for a, s in sizes if a), "long_tasks": len(long), "long_ms": round(sum(d for _, d in long)),
            "heap_mb": round(heap / 1e6, 1)}


def many_stars(base, count):
    """The demo's map page grown to `count` fictional stars (see the module's note)."""
    demo = json.loads(Api(base).call("POST", "/api/graph", {"operation": "discover"})["raw"])
    by_type = {}
    for n in demo["nodes"]:
        by_type.setdefault(n["type"], n)
    plan = ["project"] * 12 + ["theme"] * 6 + ["document"] * 10 + ["record"] * 8
    plan += ["memory"] * max(0, count - len(plan))
    nodes, edges = [], []
    for i, kind in enumerate(plan[:count]):
        n = copy.deepcopy(by_type.get(kind) or by_type.get("memory") or demo["nodes"][0])
        n.update({"id": f"demo:fictional-household:many-{i}", "title": f"Fictional {kind} {i}", "overview": ""})
        n["provenance"]["recordId"] = f"many-{i}"
        n["resource"]["identity"]["externalId"] = f"many-{i}"
        n["resource"]["sourceModifiedAt"] = f"2026-10-{1 + i % 28:02d}T12:00:00Z"
        # The last six have no link and no cluster: the quiet ring an install's sky has (data stars, new saves).
        n["groups"] = [] if i >= count - 6 else [{"id": f"demo:cluster-{i % 9}", "label": f"Fictional cluster {i % 9}"}]
        nodes.append(n)
    linked = len(nodes) - 6
    pairs = [(i, i // 3) for i in range(1, linked)] + [(i, i % 11) for i in range(19, linked, 2)]
    for k, (a, b) in enumerate(pairs):
        e = copy.deepcopy(demo["edges"][0])
        e.update({"id": f"demo:fictional-household:many-edge-{k}", "source": nodes[a]["id"], "target": nodes[b]["id"],
                  "origin": {"provider": "demo", "account": "fictional-household", "externalId": f"many-edge-{k}"}})
        e["evidence"][0]["resourceId"] = nodes[a]["id"]
        edges.append(e)
    return json.dumps({**{k: v for k, v in demo.items() if k not in ("nodes", "edges")}, "nodes": nodes, "edges": edges})


def late_boards(stars, count):
    """`count` fictional dashboards over the many-star page (all but two naming four of its stars), and the demo's
    observatory read without its demo source, so the app reads its dashboard list over HTTP as an install does."""
    nodes = json.loads(stars)["nodes"]
    span = max(1, len(nodes) - 15)
    boards = []
    for i in range(count):
        named = [nodes[(i * 17 + j * 31) % span] for j in range(4)] if i < count - 2 else []
        boards.append({"id": f"00000000-0000-4000-8000-{i + 1:012d}", "version": 1, "latest": 1,
                       "title": f"Fictional dashboard {i}", "description": "", "note": "Fixture", "restoredFrom": None,
                       "stars": [{"graphId": n["id"], "title": n["title"]} for n in named], "versions": [],
                       "savedAt": "2026-10-01T12:00:00Z", "createdAt": "2026-10-01T12:00:00Z",
                       "updatedAt": "2026-10-01T12:00:00Z"})
    return json.dumps({"dashboards": boards})


def sky(browser, base, route, viewport, stars=None, boards=None):
    ctx = browser.new_context(viewport=viewport)
    if stars:
        health = None
        if boards:
            health = json.loads(Api(base).call("GET", "/api/observatory")["raw"])
            health["sources"] = [s for s in health.get("sources", []) if s.get("status") != "demo"]
            health = json.dumps(health)

        def answer(r):
            q = r.request
            path, _, query = q.url[len(base):].partition("?")
            if q.method == "POST" and path == "/api/graph":
                return r.fulfill(status=200, content_type="application/json", body=stars)
            if boards and q.method == "GET" and path == "/api/observatory":
                return r.fulfill(status=200, content_type="application/json", body=health)
            if boards and q.method == "GET" and path == "/api/dashboards" and not query:
                # The list arrives once the map is drawn, as two independent reads can on an install.
                q.frame.page.wait_for_selector(".observatory g.graph-node", state="attached", timeout=30000)
                return r.fulfill(status=200, content_type="application/json", body=boards)
            if boards and q.method == "GET" and path == "/api/dashboards" and query in ("pins=1", "cards=1"):
                return r.fulfill(status=200, content_type="application/json", body='{"pins": [], "cards": {}}')
            return route(r)
        ctx.route("**/*", answer)
    else:
        ctx.route("**/*", route)
    ctx.add_init_script(INIT)
    page = ctx.new_page()
    cdp = ctx.new_cdp_session(page)
    cdp.send("Performance.enable")
    page.goto(base + "/", wait_until="commit")
    page.wait_for_selector(".observatory g.graph-node", state="attached", timeout=30000)
    page.wait_for_timeout(6000)
    task = lambda: {m["name"]: m["value"] for m in cdp.send("Performance.getMetrics")["metrics"]}["TaskDuration"]
    t0 = task()
    page.wait_for_timeout(5000)
    idle = (task() - t0) * 1000 / 5
    page.evaluate("""() => { window.__perf.frames = []; let last = performance.now();
      const tick = t => { window.__perf.frames.push(t - last); last = t; if (window.__perf.frames.length < 2000) requestAnimationFrame(tick); };
      requestAnimationFrame(tick); }""")
    box = page.locator(".observatory svg").first.bounding_box()
    cx, cy = box["x"] + box["width"] / 2, box["y"] + box["height"] / 2
    page.mouse.move(cx, cy)
    page.mouse.down()
    for i in range(60):
        page.mouse.move(cx + (i % 30) * 6 - 90, cy + (i % 20) * 3 - 30)
        page.wait_for_timeout(16)
    page.mouse.up()
    for i in range(10):
        page.mouse.wheel(0, -120 if i < 5 else 120)
        page.wait_for_timeout(80)
    frames = page.evaluate("() => window.__perf.frames.slice(1)")
    stars = page.locator(".observatory g.graph-node").count()
    nodes = {m["name"]: m["value"] for m in cdp.send("Performance.getMetrics")["metrics"]}["Nodes"]
    t = time.perf_counter()
    tap = None
    try:
        page.locator('.observatory g.graph-node[role="button"]').nth(1).dispatch_event("click")
        page.get_by_role("region", name="Knowledge explorer").wait_for(timeout=15000)
        tap = round((time.perf_counter() - t) * 1000)
    except Exception:
        pass
    ctx.close()
    return {"viewport": viewport["width"], "stars": stars, "dom_nodes": nodes, "idle_main_thread_ms_per_s": round(idle),
            "pan_frame_p50_ms": round(statistics.median(frames), 1) if frames else None,
            "pan_frame_p95_ms": pct(frames, 0.95), "pan_frames_over_50ms": sum(1 for f in frames if f > 50),
            "tap_to_explorer_ms": tap}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("base")
    ap.add_argument("--rounds", type=int, default=3)
    ap.add_argument("--out")
    ap.add_argument("--channel", default="msedge", help="msedge or chrome; a Chromium-based browser is needed for the metrics")
    ap.add_argument("--sky-stars", type=int, help="on the demo only: measure the sky on this many fictional stars")
    ap.add_argument("--late-dashboards", type=int, default=0,
                    help="with --sky-stars: this many fictional dashboards, listed after the map is drawn")
    a = ap.parse_args()
    base = a.base.rstrip("/")
    api = Api(base)
    live = json.loads(api.call("GET", "/api/instance")["raw"] or b"{}").get("mode") == "live"
    if a.sky_stars and live:
        ap.error("--sky-stars is for the demo: an install's own sky is measured as it is")
    if a.late_dashboards and not a.sky_stars:
        ap.error("--late-dashboards needs --sky-stars")
    stars = many_stars(base, a.sky_stars) if a.sky_stars else None
    boards = late_boards(stars, a.late_dashboards) if stars and a.late_dashboards else None
    report = {"base_is_live": live, "api": api_baseline(base, a.rounds * 4), "pages": [], "sky": []}
    route, blocked = guard(base)
    phone, desk = {"width": 390, "height": 844}, {"width": 1440, "height": 900}
    with sync_playwright() as p:
        browser = p.chromium.launch(channel=a.channel, headless=True)
        report["browser"] = browser.version
        # The first dashboard the dashboard list links to, in the demo or the install.
        ctx = browser.new_context()
        ctx.route("**/*", route)
        page = ctx.new_page()
        page.goto(base + "/#/dashboards", wait_until="commit")
        href = page.locator("a.dashboard-row").first.get_attribute("href", timeout=30000)
        ctx.close()
        board = href.rsplit("/", 1)[-1]
        plans = [("home-desktop", base + "/", [("first_star", ".observatory g.graph-node")], desk, 1, False),
                 ("home-phone", base + "/", [("first_star", ".observatory g.graph-node")], phone, 3, False),
                 ("reader-web-phone", base + f"/#/dashboards/{board}", [("frame", "iframe.dashboard-frame"), ("drawn", "iframe.dashboard-frame.drawn")], phone, 3, False)]
        if live:
            # Each in a fresh context, as a launcher's first preview or reader loads them; after that the launcher's
            # WebViews take the app's scripts from their cache (perf-launcher.py measures that on the emulator).
            plans += [("launcher-reader-page", base + f"/launcher.html?openOriginal=1#rhythm-launcher=dashboard:{board}",
                       [("frame", "iframe.dashboard-frame"), ("drawn", "iframe.dashboard-frame.drawn")], phone, 3, False),
                      ("launcher-card-page", base + f"/launcher-card.html#dashboard={board}",
                       [("useful", ".preview-value, .launcher-authored.drawn")], {"width": 170, "height": 170}, 2.6, False)]
        for _ in range(a.rounds):
            for name, url, marks, vp, scale, nocache in plans:
                report["pages"].append({"scenario": name, **page_load(browser, base, route, url, marks, vp, scale, nocache)})
                time.sleep(1.5)
        for vp in (desk, phone):
            report["sky"].append(sky(browser, base, route, vp, stars, boards))
        browser.close()
    report["blocked_posts"] = blocked["n"]
    text = json.dumps(report, indent=1)
    if a.out:
        open(a.out, "w").write(text)
    print(text)


if __name__ == "__main__":
    main()
