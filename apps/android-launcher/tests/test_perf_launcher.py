"""What perf-launcher.py counts as a preview's first content, and how it watches several at once.

python -m unittest discover -s apps/android-launcher/tests -p "test_*.py"

Needs no emulator: a stand-in device lists the WebView pages and a stand-in DevTools answers each probe.
"""
import asyncio
import importlib.util
import json
import sys
import time
import types
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]

if "websockets" not in sys.modules:
    try:
        import websockets  # noqa: F401
    except ImportError:  # only the DevTools connection needs it, and the tests replace that
        stub = types.ModuleType("websockets")
        stub.ConnectionClosed = type("ConnectionClosed", (Exception,), {})
        sys.modules["websockets"] = stub

spec = importlib.util.spec_from_file_location("perf_launcher", HERE / "perf-launcher.py")
perf = importlib.util.module_from_spec(spec)
spec.loader.exec_module(perf)

LEFT = {"screenX": 42, "screenY": 286, "width": 485, "height": 389, "visible": True}
RIGHT = {"screenX": 553, "screenY": 286, "width": 485, "height": 389, "visible": True}
TAPS = [(284, 480), (795, 480)]


def page(tid, geometry, path="/launcher-card.html"):
    return {"id": tid, "type": "page", "url": f"https://10.0.2.2:9443{path}?id=x",
            "webSocketDebuggerUrl": f"ws://{tid}", "description": json.dumps(geometry)}


class FakeDevice:
    def __init__(self, listings):
        self.listings = listings

    def pages(self):
        return self.listings.pop(0) if len(self.listings) > 1 else self.listings[0]


class Selectors(unittest.TestCase):
    def test_a_placeholder_never_counts_as_first_content(self):
        card = [selector for _, selector in perf.SELECTORS["card"]]
        self.assertFalse(any("preview-state" in s for s in card))
        # The value counts only on a generated summary: a fallback summary's value is a message, not a reading.
        self.assertIn("[data-preview-kind=generated] .preview-value", card)

    def test_the_selectors_name_what_the_preview_draws(self):
        preview = (ROOT / "app/src/LauncherPreview.tsx").read_text(encoding="utf-8")
        model = (ROOT / "app/src/launcherPreviewModel.ts").read_text(encoding="utf-8")
        glucose = (ROOT / "app/src/LauncherGlucose.tsx").read_text(encoding="utf-8")
        self.assertIn('className="preview-state"', preview)  # what loading, errors and access loss draw
        self.assertIn("data-preview-kind={summary.kind}", preview)
        self.assertIn('className="preview-value"', preview)
        self.assertIn('launcher-authored${drawn ? " drawn" : ""}', preview)
        self.assertIn('kind: "generated" | "fallback"', model)
        self.assertIn("launcher-glucose", glucose)
        self.assertIn('className="glucose-preview-reading"', glucose)
        self.assertIn("{available && <span>{reading.unit}</span>}", glucose)  # the unit is drawn only with a reading


class Watching(unittest.TestCase):
    def setUp(self):
        self.settle, perf.SETTLE_S = perf.SETTLE_S, 0
        self.evaluate = perf.evaluate

    def tearDown(self):
        perf.SETTLE_S, perf.evaluate = self.settle, self.evaluate

    def run_pages(self, device, count, content_after, taps=TAPS):
        started = {}

        async def evaluate(ws_url, expression):
            if expression.startswith("new Promise"):
                self.assertNotIn("SELECTORS", expression)
                self.assertNotIn("TIMEOUT_MS", expression)
                started[ws_url] = time.monotonic()
                await asyncio.sleep(content_after[ws_url])
                return {"kind": "value", "attached": 1000, "alreadyPresent": False,
                        "time": 1000 + content_after[ws_url] * 1000}
            return {"origin": 900, "html_request": 5, "html_end": 9,
                    "res": [{"path": "/assets/", "bytes": 0}, {"path": "/api/dashboards", "bytes": 700}]}

        perf.evaluate = evaluate
        began = time.monotonic()
        results = asyncio.run(perf.new_pages(device, set(), "card", count, 0, timeout=5, taps=taps))
        return results, started, time.monotonic() - began

    def test_previews_are_watched_together_not_one_after_another(self):
        device = FakeDevice([[page("a", LEFT), page("b", RIGHT)]])
        results, started, took = self.run_pages(device, 2, {"ws://a": 0.4, "ws://b": 0.4})
        self.assertLess(abs(started["ws://a"] - started["ws://b"]), 0.2)
        self.assertLess(took, 0.7)  # one after the other would take at least 0.8 s
        self.assertEqual([r["useful_ms"] for r in results], [1400, 1400])

    def test_slots_follow_the_taps_not_the_order_pages_appear(self):
        # The right-hand preview's page is listed first, and the left-hand one only on the next listing.
        device = FakeDevice([[page("b", RIGHT)], [page("b", RIGHT), page("a", LEFT)]])
        results, _, _ = self.run_pages(device, 2, {"ws://a": 0.1, "ws://b": 0.3})
        self.assertEqual([(r["slot"], r["left"], r["useful_ms"]) for r in results], [(1, 42, 1100), (2, 553, 1300)])
        self.assertEqual([(r["static_files"], r["static_bytes"], r["api_requests"], r["api_bytes"]) for r in results],
                         [(1, 0, 1, 700)] * 2)

    def test_hidden_pages_other_pages_and_pages_outside_the_taps_are_not_counted(self):
        hidden = dict(LEFT, visible=False)
        elsewhere = dict(LEFT, screenY=1400)
        device = FakeDevice([[page("h", hidden), page("r", LEFT, "/launcher.html"), page("e", elsewhere)],
                             [page("h", hidden), page("r", LEFT, "/launcher.html"), page("e", elsewhere),
                              page("a", LEFT), page("b", RIGHT)]])
        results, started, _ = self.run_pages(device, 2, {"ws://a": 0.1, "ws://b": 0.1})
        self.assertEqual(set(started), {"ws://a", "ws://b"})
        self.assertEqual([r["slot"] for r in results], [1, 2])

    def test_a_reader_without_taps_takes_the_first_new_page(self):
        device = FakeDevice([[page("r", LEFT, "/launcher.html")]])
        started = {}

        async def evaluate(ws_url, expression):
            if expression.startswith("new Promise"):
                started[ws_url] = expression
                return {"kind": "reader", "attached": 1000, "alreadyPresent": False, "time": 1250}
            return {"origin": 900, "html_request": 5, "html_end": 9, "res": []}

        perf.evaluate = evaluate
        results = asyncio.run(perf.new_pages(device, set(), "reader", 1, 0, timeout=5))
        self.assertIn("iframe.dashboard-frame.drawn", started["ws://r"])
        self.assertEqual([(r["slot"], r["kind"], r["useful_ms"]) for r in results], [(1, "reader", 1250)])


class Report(unittest.TestCase):
    def test_a_cold_start_missing_a_preview_or_its_content_fails_the_run(self):
        good = {"scenario": "cold-start", "previews": [{"useful_ms": 2100}, {"useful_ms": 2900}]}
        self.assertTrue(perf.startup_complete({"runs": [good]}, 2))
        self.assertFalse(perf.startup_complete({"runs": [good, dict(good, previews=good["previews"][:1])]}, 2))
        self.assertFalse(perf.startup_complete({"runs": [dict(good, previews=[{"useful_ms": None}, {"useful_ms": 2900}])]}, 2))
        # Other scenarios report a missing page in their own rows and do not fail the run.
        self.assertTrue(perf.startup_complete({"runs": [good, {"scenario": "network-restored", "previews": []}]}, 2))

    def test_the_clock_is_read_in_the_same_shell_as_the_command(self):
        device = perf.Device("emulator-5554", "example.invalid", 9557)
        calls = []
        device.adb = lambda *args, check=True: calls.append(args) or "1700000000123\nStatus: ok\nTotalTime: 640"
        stamp, output = device.stamped("am start -W -n x/y")
        self.assertEqual(calls, [("shell", "date +%s%3N; am start -W -n x/y")])
        self.assertEqual((stamp, output), (1700000000123, "Status: ok\nTotalTime: 640"))
        device.adb = lambda *args, check=True: "1700000000456"
        self.assertEqual(device.stamped("input tap 1 2"), (1700000000456, ""))

    def test_only_the_readers_own_cards_are_closed_between_openings(self):
        device = perf.Device("emulator-5554", "example.invalid", 9557)
        record = "    Hist  #0: ActivityRecord{1a2b3c u0 %s/io.github.pattern_house_creative.rhythm.launcher.%s t%d}"
        calls = []

        def closed(*records):
            calls.clear()
            listing = "\n".join(record % r for r in records)
            device.adb = lambda *args, check=True: calls.append(args[1]) or listing
            return device.close_readers(), calls[1:]

        self.assertEqual(closed(("example.invalid", "MainActivity", 7), ("example.invalid", "ReaderActivity", 12),
                                ("example.invalid", "ReaderActivity", 9), ("other.invalid", "ReaderActivity", 3)),
                         (2, ["am stack remove 9", "am stack remove 12"]))
        # A launcher that shows its reader over Home, in Home's own task: that task is never closed.
        self.assertEqual(closed(("example.invalid", "MainActivity", 7), ("example.invalid", "ReaderActivity", 7)), (0, []))


class Returning(unittest.TestCase):
    def setUp(self):
        self.evaluate, self.sleep = perf.evaluate, asyncio.sleep

    def tearDown(self):
        perf.evaluate, asyncio.sleep = self.evaluate, self.sleep

    def test_a_return_is_timed_on_the_document_that_was_left(self):
        left = page("r", LEFT, "/launcher.html")
        device = FakeDevice([[left]])
        device.stamped = lambda command: (1000, "")

        async def answer(ws_url, expression):
            return 1180 if expression == "window.__back" else None

        async def at_once(_):
            return None

        perf.evaluate, asyncio.sleep = answer, at_once
        self.assertEqual(asyncio.run(perf.returned(device, {"r": left}, (1, 2))), {"visible_ms": 180, "loaded_again": 0})
        device.listings = [[left, page("n", LEFT, "/launcher.html")]]
        self.assertEqual(asyncio.run(perf.returned(device, {"r": left}, (1, 2)))["loaded_again"], 1)


if __name__ == "__main__":
    unittest.main()
