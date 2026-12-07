"""A dashboard the launcher had to open again comes back at the same place (docs/dev/screens.md 10.9, Place), in a real
browser at 390 x 844: the launcher's own page (launcher.html) with every answer of the app's server made up here.

npx vite --host 127.0.0.1 --port 5391 --strictPort
python tests/page-place-browser.py http://127.0.0.1:5391 [--channel msedge] [--shots <folder>]
"""
import argparse
import json
import pathlib
import subprocess
from urllib.parse import parse_qs, urlparse

from playwright.sync_api import sync_playwright

ROOT = pathlib.Path(__file__).resolve().parents[2]
AT = "2026-12-06T12:00:00+00:00"
BOARD = "abcdabcd-0000-4000-8000-0000000000%02d"
# A page that keeps nothing and knows nothing of places: as any author's, before and after this.
PLAIN = """<main></main><script>rhythm.onData((d) => {
  const m = document.querySelector("main"); m.replaceChildren();
  for (let i = 0; i < d.feeds.rows.memories.length; i++) { const p = document.createElement("p"); p.textContent = "DEMO line " + (i + 1); p.style.cssText = "height:40px;margin:0"; m.append(p); }
});</script>"""
# The same, drawn a third of a second after its data came.
LATE = PLAIN.replace("rhythm.onData((d) => {", "rhythm.onData((d) => { setTimeout(() => {").replace("\n});</script>", "\n}, 300); });</script>")


class Household:
    """The app's server, made up: what it answers now, for every page of one browser context."""

    def __init__(self, context, origin):
        self.origin, self.boards, self.scope, self.denied, self.down = origin, {}, None, False, False
        context.route("**/api/**", self.answer)

    def save(self, n, title, html, feeds, layout=None):
        board = BOARD % n
        self.boards[board] = {"title": title, "html": html, "feeds": feeds, "layout": layout}
        return board

    def answer(self, route):
        url = urlparse(route.request.url)
        asked = {k: v[0] for k, v in parse_qs(url.query).items()}
        tag = {"readScope": self.scope} if self.scope else {}
        if self.down:
            return route.abort()
        if self.denied:
            return route.fulfill(status=401, json={"error": "DEMO denied"})
        if url.path == "/api/instance":
            return route.fulfill(json={"name": "DEMO household", "people": [{"id": "alex", "name": "Alex"}], "timezone": "UTC", "mode": "live", "catalogProvider": "rhythm", **tag})
        if url.path != "/api/dashboards":
            return route.fulfill(status=503, json={"error": "DEMO: not here"})
        if "id" not in asked:
            return route.fulfill(json={"dashboards": []})
        board = self.boards.get(asked["id"])
        if not board:
            return route.fulfill(status=404, json={"error": "DEMO: none"})
        if "data" in asked:
            return route.fulfill(json={"asOf": AT, "dashboard": {"id": asked["id"], "version": 1}, "feeds": board["feeds"], **tag})
        feeds = [{"name": k, "kind": v["kind"]} for k, v in board["feeds"].items()]
        one = {"version": 1, "note": "DEMO", "restoredFrom": None, "savedAt": AT}
        route.fulfill(json={"dashboard": {"id": asked["id"], "latest": 1, "title": board["title"], "description": "", "stars": [], "createdAt": AT, "updatedAt": AT,
            "writes": [], "editsAllowed": False, "corners": [], "versions": [one], "layout": board["layout"], "layoutRevision": 1 if board["layout"] else 0,
            "layoutNote": None, "layoutSavedAt": None, "feeds": feeds, "html": board["html"], **one}, **tag})


def rows(n):
    return {"rows": {"kind": "memories", "status": "ok", "asOf": AT, "memories": [{"id": str(i)} for i in range(n)]}}


class Reader:
    """The launcher's reader: each opening is a document of its own, as after Android ended the process."""

    def __init__(self, context, origin):
        self.context, self.origin, self.page = context, origin, None

    def open(self, board, returning=False, drawn=True):
        self.end()
        self.page = self.context.new_page()
        self.page.on("pageerror", lambda e: print("page error:", e))
        self.page.goto(f"{self.origin}/launcher.html#rhythm-launcher=dashboard:{board}" + ("&return=1" if returning else ""))
        if drawn:
            self.page.locator(".dashboard-frame.drawn").wait_for(timeout=60_000)
        return self

    def end(self):
        if self.page:
            self.page.close()
        self.page = None

    @property
    def frame(self):
        return next(f for f in self.page.frames if f.parent_frame and f.parent_frame.parent_frame)

    def top(self):
        return self.frame.evaluate("Math.round(scrollY)")

    def scroll(self, to):
        self.frame.evaluate("(y) => scrollTo(0, y)", to)
        self.page.wait_for_timeout(350)


def same(got, wanted, what):
    if got != wanted:
        raise AssertionError(f"{what}: {got!r}, not {wanted!r}")
    print(f"  ok: {what}")


def plain_pages(reader, home, shot):
    long = home.save(1, "DEMO long", PLAIN, rows(80))
    end = 80 * 40 - reader.open(long).frame.evaluate("innerHeight")
    same(reader.top(), 0, "a long page opens at its start")
    reader.scroll(1500)
    same(reader.open(long, returning=True).top(), 1500, "with the mark it draws where it was left")
    same(reader.open(long, returning=True).top(), 1500, "and again, when Android ends it before anything is touched")
    reader.page.wait_for_timeout(300)
    home.boards[long]["feeds"] = rows(30)
    reader.open(long, returning=True)
    short = 30 * 40 - reader.frame.evaluate("innerHeight")
    same(reader.top(), short, "a page that grew shorter lands at its end")
    reader.page.wait_for_timeout(2500)
    home.boards[long]["feeds"] = rows(80)
    same(reader.open(long, returning=True).top(), 1500, "and one that grew back, where it was left")
    same(reader.open(long).top(), 0, "without the mark it opens at its start")
    same(reader.open(long, returning=True).top(), 0, "and that opening is the one a return finds")
    reader.scroll(99_999)
    same(reader.open(long, returning=True).top(), end, "left at its end, it comes back at its end")
    # Left while the scroll still ran: said as the page is hidden, before the process can be ended.
    reader.frame.evaluate("scrollTo(0, 777)")
    reader.page.wait_for_timeout(50)
    for f in reader.page.frames:
        f.evaluate("Object.defineProperty(document, 'hidden', {value: true, configurable: true}); document.dispatchEvent(new Event('visibilitychange'))")
    reader.page.wait_for_timeout(50)
    same(reader.open(long, returning=True).top(), 777, "left in the middle of a scroll, it comes back there")
    # A page whose own style scrolls smoothly goes back at once all the same.
    smooth = home.save(2, "DEMO smooth", "<style>html{scroll-behavior:smooth}</style>" + PLAIN, rows(80))
    reader.open(smooth).scroll(1200)
    reader.page.wait_for_timeout(900)
    same(reader.open(smooth, returning=True).top(), 1200, "a page that scrolls smoothly goes back at once")
    late = home.save(3, "DEMO late", LATE, rows(80))
    reader.open(late)
    reader.page.wait_for_timeout(500)
    reader.scroll(1000)
    reader.open(late, returning=True).page.wait_for_timeout(700)
    same(reader.top(), 1000, "one that draws after its data came goes back once it is tall enough")
    home.boards[late]["html"] = LATE.replace("}, 300)", "}, 1500)")
    reader.open(late, returning=True)
    reader.frame.evaluate("document.body.dispatchEvent(new Event('pointerdown', {bubbles: true}))")
    same(reader.frame.evaluate("document.querySelectorAll('p').length"), 0, "(not drawn yet)")
    reader.page.wait_for_timeout(1900)
    same(reader.frame.evaluate("document.querySelectorAll('p').length"), 80, "(drawn now)")
    same(reader.top(), 0, "and stays where it is once the person touched it")


def covered(reader, home, shot):
    """A page put out of sight in its own document has no scroll to read: that is not where the person was."""
    long = home.save(1, "DEMO long", PLAIN, rows(80))
    reader.open(long).scroll(1500)
    reader.page.evaluate("document.querySelector('#root').style.display = 'none'")
    reader.page.wait_for_timeout(600)
    kept = reader.page.evaluate("(id) => JSON.parse(localStorage.getItem('rhythm-of-life.place.' + id)).top", long)
    reader.page.evaluate("document.querySelector('#root').style.display = ''")
    reader.page.wait_for_timeout(600)
    print("  note: scroll of the same document after it was covered and shown again:", reader.top())
    same(kept, 1500, "a page that is covered keeps its place")


def arranged(reader, home, shot):
    parts = [{"id": "page", "kind": "page", "x": 0, "y": 0, "w": 6, "h": 12}, {"id": "insights", "kind": "insights", "x": 6, "y": 0, "w": 6, "h": 6}, {"id": "glucose", "kind": "glucose", "x": 6, "y": 6, "w": 6, "h": 6}]
    board = home.save(4, "DEMO arranged", PLAIN, rows(80), {"parts": parts})
    try:
        reader.open(board)
    except Exception:
        print(reader.page.inner_text("body")[:400])
        raise
    column = reader.page.locator(".parts")
    print("  note: fold", column.get_attribute("class"), column.evaluate("e => [e.scrollHeight, e.clientHeight]"))
    reader.scroll(900)
    column.evaluate("e => { e.scrollTop = 120 }")
    reader.page.wait_for_timeout(350)
    left = column.evaluate("e => e.scrollTop")
    reader.open(board, returning=True).page.wait_for_timeout(400)
    same([reader.top(), reader.page.locator(".parts").evaluate("e => e.scrollTop")], [900, left], "a dashboard arranged with Home's parts: its page and its column")
    same([reader.open(board).top(), reader.page.locator(".parts").evaluate("e => e.scrollTop")], [0, 0], "and both at their start without the mark")


def forgotten(reader, home, shot):
    long = home.save(1, "DEMO long", PLAIN, rows(80))
    other = home.save(2, "DEMO other", PLAIN, rows(80))
    places = lambda: reader.page.evaluate("Object.keys(localStorage).filter(k => k.startsWith('rhythm-of-life.place.')).length")
    home.scope = "a" * 32
    for board in (other, long):
        reader.open(board).scroll(1500)
    same(places(), 2, "two places kept")
    home.denied = True
    reader.page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
    reader.page.evaluate("fetch('/api/dashboards?id=x')")
    reader.open(long, returning=True, drawn=False).page.wait_for_timeout(1500)
    same([places(), reader.page.locator(".dashboard-frame").count()], [0, 0], "lost access forgets every place and shows nothing")
    home.denied = False
    same(reader.open(long, returning=True).top(), 0, "and the page opens at its start once access is back")
    for board in (other, long):
        reader.open(board).scroll(1500)
    home.scope = "b" * 32
    same(reader.open(long, returning=True).top(), 0, "another login finds no place, its own mark or not")
    same(reader.open(other, returning=True).top(), 0, "nor in any other dashboard")
    reader.scroll(600)
    del home.boards[long]
    reader.open(long, returning=True, drawn=False).page.get_by_text("Dashboard access unavailable").wait_for()
    same(places(), 0, "a dashboard that may no longer be read forgets them too")
    home.scope = None


def unanswered(reader, home, shot):
    """Brought back with no signal: nothing is shown, and once somebody answers the person is where they were."""
    long = home.save(1, "DEMO long", PLAIN, rows(80))
    for again in (lambda page: page.get_by_role("button", name="Try again").click(), lambda page: page.evaluate("dispatchEvent(new Event('online'))")):
        reader.open(long).scroll(1500)
        home.down = True
        page = reader.open(long, returning=True, drawn=False).page
        page.get_by_text("Household unavailable").wait_for()
        same(page.locator(".dashboard-frame").count(), 0, "nobody answers: nothing is shown")
        home.down = False
        again(page)
        page.locator(".dashboard-frame.drawn").wait_for(timeout=60_000)
        same(reader.top(), 1500, "and it comes back where it was once the household answers")


# ---- The starter's own pages, as it saves them, on the engine tests' made-up feeds ----


def starter(home, n, name, feeds):
    ask = f"import('./scripts/starter-page.mjs').then((m) => process.stdout.write(m.starterPage('{name}')))"
    html = subprocess.run(["node", "-e", ask], cwd=ROOT, capture_output=True, encoding="utf-8", check=True).stdout
    given = json.loads((ROOT / "engine/tests/fixtures" / feeds).read_text(encoding="utf-8"))["feeds"]
    return home.save(n, f"DEMO {name}", html, given)


def projects(reader, home, shot):
    board = starter(home, 5, "projects", "projects-feed-v5.json")
    at = lambda: reader.frame.evaluate("""[document.querySelector('nav button[aria-pressed="true"]').textContent,
        document.querySelector('#panel').hidden ? null : document.querySelector('#panel-title').textContent, Math.round(scrollY)]""")
    # Each ticket with enough words to scroll.
    for m in home.boards[board]["feeds"]["work"]["memories"]:
        m["preview"] += "\n" + "\n\n".join(f"DEMO line {i + 1} of what this ticket asks for, made up for this check." for i in range(16))
    start = ["Work", None, 0]
    same(reader.open(board) and at(), start, "Projects opens at Work, with nothing open")
    # Down the board, into its last card, and down that ticket.
    card = reader.frame.locator("button[data-open]").last
    card.scroll_into_view_if_needed()
    reader.page.wait_for_timeout(350)
    high = reader.top()
    card.tap()
    reader.page.wait_for_timeout(350)
    reader.scroll(260)
    left = at()
    print("  note: the board at", high, "then", left)
    if not (high and left[1] and left[2]):
        raise AssertionError("The made-up board and ticket are too short to scroll.")
    shot("projects-1-left")
    same(reader.open(board, returning=True) and at(), left, "with the mark it draws at the open ticket, as far down as it was read")
    shot("projects-2-back")
    reader.frame.get_by_role("button", name="Back to the board").tap()
    reader.page.wait_for_timeout(350)
    same(at(), ["Work", None, high], "and Back returns the board to where it was")
    reader.frame.locator("button[data-open]").first.tap()
    reader.page.wait_for_timeout(350)
    gone = at()[1]
    work = home.boards[board]["feeds"]["work"]
    all_of_it = work["memories"]
    work["memories"] = [m for m in all_of_it if not m["preview"].startswith(gone)]
    same(len(work["memories"]), len(all_of_it) - 1, f"({gone!r} is deleted)")
    same(reader.open(board, returning=True) and at()[:2], start[:2], "a ticket that is gone opens the board")
    work["memories"] = all_of_it
    reader.frame.get_by_role("button", name="Ideas inbox").tap()
    reader.page.wait_for_timeout(350)
    same(reader.open(board, returning=True) and at()[:2], ["Ideas inbox", None], "another view comes back too")
    same(reader.open(board) and at(), start, "without the mark it opens at its start")
    shot("projects-3-afresh")


def team(reader, home, shot, name, n):
    board = starter(home, n, name, "team-feed-v16.json")
    feeds = home.boards[board]["feeds"]
    at = lambda: reader.frame.evaluate("""[document.querySelector('[role="tab"][aria-selected="true"]').id, document.querySelector('#crumbs').textContent,
        document.querySelector('#detail h2')?.textContent, Math.round(scrollY)]""")
    tap = lambda selector: (reader.frame.locator(selector).first.tap(), reader.page.wait_for_timeout(350))
    start = reader.open(board) and at()
    same([start[0], start[3]], ["tabPic", 0], f"{name} opens on its picture")
    # A project in the list under the picture, then its first agent, and down.
    tap("#detail .team-go")
    project = at()
    tap("#detail .team-go")
    reader.scroll(reader.top() + 200)
    left = at()
    if left[1] == project[1] or not left[3]:
        raise AssertionError(f"No agent is open: {left}")
    shot(f"{name}-1-left")
    same(reader.open(board, returning=True) and at(), left, f"with the mark it draws at the same agent and scroll: {left}")
    shot(f"{name}-2-back")
    thread = reader.frame.evaluate("window.__rhythmTeam.view.a")
    tap("#tabModels")
    reader.scroll(300)
    models = at()
    same(reader.open(board, returning=True) and at(), models, f"and at another tab: {models}")
    tap("#tabPic")
    same(at()[1:3], left[1:3], "with the agent still open behind it")
    reader.page.wait_for_timeout(350)
    sessions = feeds["sessions"]["sessions"]
    feeds["sessions"]["sessions"] = [s for s in sessions if s["thread"] != thread]
    same(len(feeds["sessions"]["sessions"]), len(sessions) - 1, "(that session is archived)")
    same(reader.open(board, returning=True) and at()[:3], project[:3], "an agent that is gone opens its project")
    feeds["sessions"]["sessions"] = sessions
    same(reader.open(board) and at(), start, "without the mark it opens at its start")
    shot(f"{name}-3-afresh")


def sky(reader, home, shot):
    team(reader, home, shot, "agents", 6)


def tower(reader, home, shot):
    team(reader, home, shot, "tower", 7)
    # A robot's card, far enough down that the page is scrolled to it.
    board = BOARD % 7
    robot = reader.frame.locator("#twFloors [data-key]:not(.tw-empty)").last
    robot.scroll_into_view_if_needed()
    robot.tap()
    reader.page.wait_for_timeout(600)
    card = lambda: reader.frame.evaluate("""(() => { const c = document.querySelector('#twCard'), r = c.getBoundingClientRect();
        return [c.hidden, c.querySelector('b')?.textContent, Math.round(r.left), Math.round(r.top), Math.round(scrollY)]; })()""")
    left = card()
    same([left[0], 0 <= left[3] < 844], [False, True], f"a robot's card is open: {left}")
    shot("tower-4-card-left")
    reader.open(board, returning=True).page.wait_for_timeout(300)
    same(card(), left, "and comes back beside its robot, at the same place on the screen")
    shot("tower-5-card-back")


def planets(reader, home, shot):
    team(reader, home, shot, "planets", 8)
    board = BOARD % 8
    reader.frame.locator('#plSys [data-k^="planet:"]').first.tap()
    reader.page.wait_for_timeout(900)
    reader.frame.locator("#plBots .pl-bot").first.tap(force=True)
    reader.page.wait_for_timeout(600)
    card = lambda: reader.frame.evaluate("[window.__rhythmTeam.planets.view(), window.__rhythmTeam.planets.cur(), document.querySelector('#plCard h3').textContent, Math.round(scrollY)]")
    left = card()
    same(left[0], "planet", f"a robot of a planet is open: {left}")
    shot("planets-4-card-left")
    same(reader.open(board, returning=True) and card(), left, "and the same planet comes back with it")
    shot("planets-5-card-back")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("origin")
    parser.add_argument("--channel")
    parser.add_argument("--shots")
    parser.add_argument("--only")
    args = parser.parse_args()
    if urlparse(args.origin).hostname not in ("127.0.0.1", "localhost", "::1"):
        parser.error("Use a local server.")
    with sync_playwright() as playwright:
        # A sealed frame in a process of its own is one Playwright does not list; in this one it is the same page.
        browser = playwright.chromium.launch(channel=args.channel, args=["--disable-features=IsolateSandboxedIframes"])
        try:
            for check in (plain_pages, covered, arranged, forgotten, unanswered, projects, sky, tower, planets):
                if args.only and check.__name__ not in args.only.split(","):
                    continue
                print(check.__name__)
                with browser.new_context(viewport={"width": 390, "height": 844}, has_touch=True, reduced_motion="reduce") as context:
                    origin = args.origin.rstrip("/")
                    reader = Reader(context, origin)
                    shot = lambda name: args.shots and reader.page.screenshot(path=pathlib.Path(args.shots) / f"{name}.png")
                    check(reader, Household(context, origin), shot)
        finally:
            browser.close()
