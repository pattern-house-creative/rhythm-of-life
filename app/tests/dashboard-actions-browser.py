"""Run against a local built demo with Python Playwright and its Chromium browser.

python tests/dashboard-actions-browser.py http://127.0.0.1:8080 [--channel msedge]
"""
import argparse
from urllib.parse import urlparse

from playwright.sync_api import expect, sync_playwright


def check_header(host, viewport, heading):
    gear = host.get_by_role("button", name="Dashboard settings", exact=True)
    expand = host.get_by_role("button", name="Full screen", exact=True)
    expect(gear).to_have_attribute("title", "Dashboard settings")
    expect(expand).to_have_attribute("title", "Full screen")
    boxes = [control.bounding_box() for control in [expand, gear]]
    assert all(box["width"] >= 44 and box["height"] >= 44 for box in boxes), boxes
    left, right = boxes
    assert abs(left["y"] - right["y"]) <= 1 and left["x"] + left["width"] <= right["x"] + 1, boxes
    title = heading.bounding_box()
    assert title["y"] >= right["y"] + right["height"] - 1 or title["x"] + title["width"] <= left["x"] + 1, title

    gear.click()
    menu = host.get_by_role("group", name="Dashboard settings")
    expect(menu.get_by_role("switch", name="Allow edits")).to_be_focused()
    bounds = menu.bounding_box()
    assert 0 <= bounds["x"] <= viewport["width"] - bounds["width"] + 1, bounds
    assert 0 <= bounds["y"] <= viewport["height"] - bounds["height"] + 1, bounds
    assert menu.evaluate("""el => {
        const r = el.getBoundingClientRect();
        return [[r.left+2,r.top+8],[r.right-2,r.bottom-8]].every(
          ([x,y]) => el.contains(document.elementFromPoint(x,y)));
    }"""), "Menu clipped or covered by another layer"
    menu.press("Escape")
    expect(gear).to_be_focused()
    expect(menu).to_have_count(0)


def check_viewport(browser, origin, width, height):
    viewport = {"width": width, "height": height}
    context = browser.new_context(viewport=viewport, has_touch=width < 1000,
                                  reduced_motion="reduce", service_workers="block")
    try:
        assert context.request.get(origin + "/api/instance").json()["mode"] == "demo"
        page = context.new_page()
        page.goto(origin)
        page.get_by_role("button", name="Open the Sample training week dashboard").click()
        panel = page.get_by_role("dialog", name="Sample training week")
        panel.locator(".dashboard-frame").wait_for()
        check_header(panel, viewport, panel.get_by_role("heading", name="Sample training week"))
        panel.get_by_role("button", name="Dashboard settings").click()
        panel.get_by_role("button", name="Open in the explorer").click()

        reader = page.get_by_role("region", name="Source reader")
        reader.locator(".dashboard-frame").wait_for()
        check_header(reader, viewport, reader.get_by_role("heading", name="Sample training week"))
        reader.get_by_role("button", name="Full screen", exact=True).click()
        full = page.get_by_role("region", name="Sample training week, full screen")
        exit_button = full.get_by_role("button", name="Exit full screen")
        frame = full.locator(".dashboard-frame").bounding_box()
        exit_box = exit_button.bounding_box()
        assert exit_box["y"] + exit_box["height"] <= frame["y"] + 1, (exit_box, frame)
        fresh = full.locator(".dashboard-freshness").bounding_box()
        assert fresh["x"] + fresh["width"] <= exit_box["x"] + 1, fresh
        exit_button.click()
        expect(reader.get_by_role("button", name="Full screen", exact=True)).to_be_focused()
        print(f"{width}x{height} panel, reader and full screen passed")
    finally:
        context.close()


def check_launcher_navigation(browser, origin):
    with browser.new_context() as context:
        page = context.new_page()
        page.goto(origin)
        page.wait_for_function("async () => !!(await navigator.serviceWorker.getRegistration())?.active")
        page.reload()
        page.wait_for_function("!!navigator.serviceWorker.controller")

        # Workbox matches pathname plus query. Check the same URL the Android launcher opens.
        page.goto(origin + "/launcher.html?openOriginal=1#rhythm-launcher=builtin:glucose")
        expect(page.locator("body")).to_have_class("launcher-entry")
        page.goto(origin + "/launcher-card.html?openOriginal=1")
        expect(page).to_have_title("Rhythm dashboard card")
        print("Service-worker-controlled navigation preserved both launcher entries")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("origin")
    parser.add_argument("--channel")
    args = parser.parse_args()
    if urlparse(args.origin).hostname not in ("127.0.0.1", "localhost", "::1"):
        parser.error("Use the local demo server.")
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(channel=args.channel)
        for size in [(320, 698), (390, 844), (844, 390), (1366, 900)]:
            check_viewport(browser, args.origin.rstrip("/"), *size)
        check_launcher_navigation(browser, args.origin.rstrip("/"))
        browser.close()
