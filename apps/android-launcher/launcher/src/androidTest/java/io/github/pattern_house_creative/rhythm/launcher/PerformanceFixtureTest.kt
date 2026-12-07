package io.github.pattern_house_creative.rhythm.launcher

import android.os.Build
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assume.assumeTrue
import org.junit.Test

/** Explicit setup for perf-launcher.py. Only the disposable fixture on an emulator has this option. */
class PerformanceFixtureTest {
    @Test fun prepareTwoCards() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.getString("preparePerformanceFixture") == "true")
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        require(context.packageName.endsWith(".fixture") && Build.MODEL.contains("sdk"))
        val port = args.getString("fixturePort", "9443").toInt()
        require(port in 1024..65535)
        val store = LauncherStore(context)
        store.origin = "https://127.0.0.1:$port"
        store.homeAnchor = null
        val cards = (1..2).map { Tile(TileKind.PREVIEW, "00000000-0000-4000-8000-00000000000$it") }
        store.save(HomeLayout(tiles = cards))
        // The runner exits immediately; wait for the store's asynchronous preference writes.
        check(context.getSharedPreferences("phone-home-v1", 0).edit().commit())
    }
}
