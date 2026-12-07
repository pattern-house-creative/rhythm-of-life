"""Used by perf-viewer-dashboards.mjs --browser. Disposable accounts and a loopback facade only."""
import asyncio
import json
import runpy
import sys
import time
from pathlib import Path
from urllib.parse import urlsplit
from playwright.async_api import async_playwright, TimeoutError as PlaywrightTimeout

pct = runpy.run_path(str(Path(__file__).with_name("perf-baseline.py")))["pct"]
CARD = "[data-preview-kind=generated] .preview-value"
READER = "iframe.dashboard-frame.drawn"


async def run(fixture):
    base = fixture["base"]
    assert urlsplit(base).hostname == "127.0.0.1"
    ids = fixture["ids"]

    async def login(context, person):
        response = await context.request.post(base + "/api/viewer", data={
            "op": "enrol", "code": fixture[person].pop()}, headers={"Origin": base})
        assert response.status == 200, f"Fixture enrol returned {response.status}"

    async def web_reader(context):
        page = await context.new_page()
        started = time.monotonic()
        await page.goto(base + "/#/dashboards/" + ids[0], wait_until="commit")
        await page.locator(READER).first.wait_for(timeout=20000)
        elapsed = round((time.monotonic() - started) * 1000)
        await page.close()
        return elapsed

    async with async_playwright() as p:
        browser = await p.chromium.launch(channel="msedge")
        if fixture["webReaders"]:
            for width, mobile in ((1280, False), (390, True)):
                readings = {"cold": [], "warm": []}
                for _ in range(5):
                    ctx = await browser.new_context(viewport={"width": width, "height": 844}, is_mobile=mobile)
                    await login(ctx, "alex")
                    for times in readings.values():
                        times.append(await web_reader(ctx))
                    await ctx.close()
                for cache, times in readings.items():
                    print(json.dumps({"web_reader_width": width, "cache": cache, "success": len(times),
                                      "p50_ms": pct(times, .5), "p95_ms": pct(times, .95)}), flush=True)
            await browser.close()
            return
        for rtt in (() if fixture["functionalOnly"] else (0, 80)):
            samples = {}
            for _ in range(5):
                ctx = await browser.new_context(viewport={"width": 390, "height": 844}, is_mobile=True)
                await login(ctx, "alex")
                async def measure(page, path, selector):
                    started = time.monotonic()
                    await page.goto(base + path, wait_until="commit")
                    await page.locator(selector).first.wait_for(timeout=15000)
                    return round((time.monotonic() - started) * 1000)
                for cache in ("cold", "warm"):
                    pages = [await ctx.new_page() for _ in ids]
                    for page in pages:
                        cdp = await ctx.new_cdp_session(page)
                        if rtt:
                            await cdp.send("Network.emulateNetworkConditions", {
                                "offline": False, "latency": rtt, "downloadThroughput": 1500000, "uploadThroughput": 500000})
                    # Open both cards together, then tap through to a fresh reader document.
                    cards = await asyncio.gather(*(measure(page, "/launcher-card.html#dashboard=" + key, CARD)
                                                   for page, key in zip(pages[:2], ids)))
                    reader = await measure(pages[2], "/launcher.html#rhythm-launcher=dashboard:" + ids[0], READER)
                    for surface, elapsed in zip(("card_a", "card_b", "reader"), [*cards, reader]):
                        samples.setdefault((cache, surface), []).append(elapsed)
                    for page in pages:
                        await page.close()
                await ctx.close()
            for (cache, surface), times in samples.items():
                print(json.dumps({"rtt_ms": rtt, "cache": cache, "surface": surface, "success": len(times),
                                  "p50_ms": pct(times, .5), "p95_ms": pct(times, .95)}), flush=True)

        ctx = await browser.new_context()
        ctx.set_default_timeout(15000)
        await login(ctx, "alex")
        a, b = await ctx.new_page(), await ctx.new_page()
        # Drop only the first card's version read. The other card still uses the real signed-in facade.
        async def unavailable(route):
            await route.fulfill(status=503, content_type="application/json", body="{}")
        await a.route("**/api/dashboards?*", unavailable)
        await asyncio.gather(a.goto(base + "/launcher-card.html#dashboard=" + ids[0]),
                             b.goto(base + "/launcher-card.html#dashboard=" + ids[1]))
        await a.get_by_text("Preview unavailable", exact=False).wait_for()
        await b.locator(CARD).wait_for()
        await a.unroute("**/api/dashboards?*", unavailable)
        started = time.monotonic()
        try:
            await a.locator(CARD).wait_for(timeout=8500)
            recovery = round((time.monotonic() - started) * 1000)
        except PlaywrightTimeout:
            recovery = None
        print(json.dumps({"other_card_ready": True, "automatic_recovery_ms": recovery}), flush=True)
        if not fixture["baseline"]:
            assert recovery is not None, "Card failed to recover within the retry window"
        await ctx.set_offline(True)
        await b.locator(CARD).wait_for(state="detached")
        await ctx.set_offline(False)
        await b.locator(CARD).wait_for()
        if fixture["baseline"]:
            await login(ctx, "sam")
            await a.reload(wait_until="domcontentloaded")
            await b.reload(wait_until="domcontentloaded")
        else:
            reader = await ctx.new_page()
            await reader.goto(base + "/launcher.html#rhythm-launcher=dashboard:" + ids[0], wait_until="commit")
            await reader.locator(READER).wait_for()
            ended = await ctx.request.post(base + "/api/viewer", data={"op": "end"}, headers={"Origin": base})
            assert ended.status == 200
            signin = await ctx.new_page()
            await signin.goto(base + "/#sign-in", wait_until="commit")
            await signin.get_by_label("Code", exact=True).wait_for()
            await reader.locator(READER).wait_for(state="detached")
            await b.locator(CARD).wait_for(state="detached")
            await signin.get_by_label("Code", exact=True).fill(fixture["sam"].pop())
            await signin.get_by_role("button", name="Sign in", exact=True).click()
            await b.locator(CARD).wait_for()
            await reader.get_by_role("heading", name="Dashboard access unavailable").wait_for()
            assert not await reader.locator(READER).count()
        denied = await ctx.request.get(base + "/api/dashboards?id=" + ids[0])
        if fixture["baseline"]:
            assert denied.status >= 400
        else:
            assert denied.status == 404
        await a.locator(".preview-state").wait_for()
        assert not await a.locator(CARD).count()
        await b.locator(CARD).wait_for()
        ended = await ctx.request.post(base + "/api/viewer", data={"op": "end"}, headers={"Origin": base})
        assert ended.status == 200
        assert (await ctx.request.get(base + "/api/instance")).status == 401
        await b.reload(wait_until="domcontentloaded")
        await b.locator("[role=status]").first.wait_for(timeout=5000)
        assert not await b.locator(CARD).count()
        print("Offline recovery, account switch, dashboard refusal and ended session checked.", flush=True)
        await ctx.close()
        for width, mobile in ((1280, False), (390, True)):
            ctx = await browser.new_context(viewport={"width": width, "height": 844}, is_mobile=mobile)
            await login(ctx, "alex")
            print(json.dumps({"web_reader_width": width, "drawn_ms": await web_reader(ctx)}), flush=True)
            await ctx.close()
        await browser.close()


if __name__ == "__main__":
    asyncio.run(run(json.load(sys.stdin)))
