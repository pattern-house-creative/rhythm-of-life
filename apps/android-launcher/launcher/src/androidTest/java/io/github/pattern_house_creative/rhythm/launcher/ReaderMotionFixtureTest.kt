package io.github.pattern_house_creative.rhythm.launcher

import android.accessibilityservice.AccessibilityServiceInfo
import android.app.Activity
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Rect
import android.os.SystemClock
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.accessibility.AccessibilityNodeInfo
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.runner.lifecycle.ActivityLifecycleMonitorRegistry
import androidx.test.runner.lifecycle.Stage
import org.json.JSONObject
import org.junit.*
import org.junit.Assert.*
import java.net.URL

/**
 * A page opened from Home and left for it, against the fixture household (README, Tests) and from outside the app: a
 * finger's own touches, the nodes Android gives a screen reader, and pictures of the screen. Nothing holds Compose's clock,
 * so the motion runs as it does on a phone.
 */
class ReaderMotionFixtureTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val context = instrumentation.targetContext
    private val arguments = InstrumentationRegistry.getArguments()
    private val host = if (arguments.getString("fixtureLoopback") == "true") "127.0.0.1" else "10.0.2.2"
    private val origin = "https://$host:${arguments.getString("fixturePort", "9443")}"
    private val garden = "00000000-0000-4000-8000-000000000001"
    private val reading = "00000000-0000-4000-8000-000000000002"
    private val gone = "00000000-0000-4000-8000-0000000000ff"
    private lateinit var store: LauncherStore
    private var savedOrigin = ""
    private var savedLayout = HomeLayout()
    private var active = false

    @Before fun start() {
        Assume.assumeTrue(context.packageName.endsWith(".fixture"))
        assertTrue(android.os.Build.FINGERPRINT.contains("generic") || android.os.Build.MODEL.contains("sdk"))
        active = true
        instrumentation.uiAutomation.serviceInfo = instrumentation.uiAutomation.serviceInfo.apply {
            flags = flags or AccessibilityServiceInfo.FLAG_RETRIEVE_INTERACTIVE_WINDOWS
        }
        store = LauncherStore(context)
        savedOrigin = store.origin; savedLayout = store.load()
        HouseholdClient.forget()
        mode("normal")
        store.origin = origin
        store.homeAnchor = null
        store.save(HomeLayout(tiles = listOf(Tile(TileKind.PREVIEW, garden), Tile(TileKind.DASHBOARD, reading), Tile(TileKind.DASHBOARD, gone))))
        home().let { old -> onMain { old.recreate() }; waitFor("Home with these tiles") { (front() as? MainActivity)?.takeIf { it !== old } } }
        waitFor("the preview") { if (previewDrawn()) true else null }
    }
    @After fun finish() {
        if (!active) return
        mode("normal")
        onMain { OpenPages.closeAll(context) }
        HouseholdClient.forget()
        store.still = false
        store.origin = savedOrigin
        store.save(savedLayout)
        home().let { old -> onMain { old.recreate() } }
    }

    private fun onMain(action: () -> Unit) = instrumentation.runOnMainSync(action)
    private fun ask(path: String) = JSONObject(URL("$origin$path").openConnection()
        .apply { connectTimeout = 5000; readTimeout = 5000 }.getInputStream().use { String(it.readBytes()) })
    /** Another state of the household: nothing read before it answers after it. */
    private fun mode(name: String) { HouseholdClient.forget(); ask("/__fixture/control?mode=$name") }
    private fun loads() = ask("/__fixture/state").getJSONObject("reads").optInt("/launcher.html")
    private fun <T : Any> waitFor(what: String, timeout: Long = 20000, find: () -> T?): T {
        val end = SystemClock.uptimeMillis() + timeout
        while (true) {
            find()?.let { return it }
            if (SystemClock.uptimeMillis() > end) fail("$what; on screen: ${labels()}")
            Thread.sleep(40)
        }
    }
    /** Asked for again when it does not come: between two tests the runner finishes every activity, also one just asked for. */
    private fun home(): MainActivity {
        var asked = 0L
        return waitFor("Home") {
            (front() as? MainActivity)?.takeIf { !it.isFinishing } ?: run {
                if (SystemClock.uptimeMillis() - asked > 2000) {
                    asked = SystemClock.uptimeMillis()
                    context.startActivity(Intent(context, MainActivity::class.java).setAction(Intent.ACTION_MAIN)
                        .addCategory(Intent.CATEGORY_HOME).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
                }
                null
            }
        }
    }
    private fun front(): Activity? {
        var shown = emptyList<Activity>()
        onMain { shown = ActivityLifecycleMonitorRegistry.getInstance().getActivitiesInStage(Stage.RESUMED).toList() }
        return shown.singleOrNull()
    }
    private fun reader() = front() as? ReaderActivity
    private fun backHome(): MainActivity = waitFor("Home in front") { front() as? MainActivity }
    private fun nodes(): List<AccessibilityNodeInfo> {
        val all = mutableListOf<AccessibilityNodeInfo>()
        fun add(node: AccessibilityNodeInfo?) {
            if (node == null) return
            all += node
            for (i in 0 until node.childCount) add(node.getChild(i))
        }
        // Set again only to empty the cache: Compose tells a test of no change to its nodes.
        instrumentation.uiAutomation.apply { serviceInfo = serviceInfo }
        add(instrumentation.uiAutomation.rootInActiveWindow)
        return all
    }
    private fun AccessibilityNodeInfo.label() = (contentDescription ?: text)?.toString().orEmpty()
    private fun labels() = nodes().map { it.label() }.filter { it.isNotEmpty() }
    private fun named(name: String) = nodes().firstOrNull { it.label() == name && Rect().also(it::getBoundsInScreen).width() > 0 }
    private fun previewDrawn(): Boolean {
        val home = front() as? MainActivity ?: return false
        var drawn = false
        onMain { drawn = home.motion.places.showing(page(garden, ""))?.drawn == true }
        return drawn
    }
    private fun page(id: String, title: String) = ReaderPage(origin, webDestination(origin, Tile(TileKind.DASHBOARD, id)), title)
    private fun box(name: String) = Rect().also(waitFor("\"$name\" to press") { named(name) }::getBoundsInScreen)
    private fun press(name: String) = press(box(name))
    /** Not waited for: Android answers a touch that is waited for only once every animation has ended. */
    private fun press(box: Rect) {
        val down = SystemClock.uptimeMillis()
        for (action in listOf(MotionEvent.ACTION_DOWN, MotionEvent.ACTION_UP)) {
            val event = MotionEvent.obtain(down, SystemClock.uptimeMillis(), action, box.exactCenterX(), box.exactCenterY(), 0)
            event.source = android.view.InputDevice.SOURCE_TOUCHSCREEN
            assertTrue(instrumentation.uiAutomation.injectInputEvent(event, false))
            event.recycle()
            if (action == MotionEvent.ACTION_DOWN) Thread.sleep(40)
        }
    }
    private fun pressBack() {
        val down = SystemClock.uptimeMillis()
        for (action in listOf(KeyEvent.ACTION_DOWN, KeyEvent.ACTION_UP)) assertTrue(instrumentation.uiAutomation.injectInputEvent(
            KeyEvent(down, SystemClock.uptimeMillis(), action, KeyEvent.KEYCODE_BACK, 0), false))
    }
    /** Whether [page] had a card growing for it when its reader was made. */
    private fun grows(page: ReaderPage, press: () -> Unit): Boolean {
        val grew = java.util.concurrent.CompletableFuture<Boolean>()
        val watch = object : Watch() {
            override fun onActivityCreated(activity: Activity, saved: android.os.Bundle?) {
                if (activity is ReaderActivity) grew.complete(HomeMotion.grown(page) != null)
            }
        }
        val app = context.applicationContext as android.app.Application
        app.registerActivityLifecycleCallbacks(watch)
        try { press(); return grew.get(10, java.util.concurrent.TimeUnit.SECONDS) } finally { app.unregisterActivityLifecycleCallbacks(watch) }
    }
    private open class Watch : android.app.Application.ActivityLifecycleCallbacks {
        override fun onActivityCreated(activity: Activity, saved: android.os.Bundle?) {}
        override fun onActivityStarted(activity: Activity) {}
        override fun onActivityResumed(activity: Activity) {}
        override fun onActivityPaused(activity: Activity) {}
        override fun onActivityStopped(activity: Activity) {}
        override fun onActivitySaveInstanceState(activity: Activity, out: android.os.Bundle) {}
        override fun onActivityDestroyed(activity: Activity) {}
    }

    /** Whether nothing stands on the screen between the system bars: not even a name or a line of a dashboard. */
    private fun isBlank(screen: Bitmap): Boolean {
        val picture = screen.copy(Bitmap.Config.ARGB_8888, false)
        val from = picture.height / 12
        val dots = IntArray(picture.width * (picture.height * 10 / 12))
        picture.getPixels(dots, 0, picture.width, 0, from, picture.width, dots.size / picture.width)
        val most = dots.toList().filterIndexed { i, _ -> i % 7 == 0 }.groupingBy { it }.eachCount()
        // A name alone is about one dot in five hundred.
        return most.values.max() > .9995f * most.values.sum()
    }
    /** Looks at the screen again and again until [done], and at what a screen reader would be told. */
    private fun watch(what: String, done: () -> Boolean) {
        val end = SystemClock.uptimeMillis() + 20000
        while (true) {
            val finished = done()
            instrumentation.uiAutomation.takeScreenshot()?.let { assertFalse("$what: a blank screen", isBlank(it)) }
            labels().let { said -> assertFalse("$what: $said", said.any { it.startsWith("Opening household") || it.startsWith("Opening this dashboard") }) }
            if (finished) return
            assertTrue("$what did not end: ${labels()}", SystemClock.uptimeMillis() < end)
        }
    }
    private fun drawn(reader: ReaderActivity?): Boolean { var is_ = false; onMain { is_ = reader?.web?.drawn == true }; return is_ }

    @Test fun aPreviewGrowsIntoItsPageAndThePageGoesBackIntoIt() {
        val home = front()
        // It moves with the tap, and the reader is on its way meanwhile.
        assertTrue("nothing grew", grows(page(garden, "")) { press("Garden overview") })
        waitFor("the reader") { reader() }
        watch("opening") { drawn(reader()) }
        Thread.sleep(400)
        assertNull(named("Opening Garden overview"))
        val first = reader()!!
        val before = loads()
        pressBack()
        watch("going back") { front() is MainActivity }
        assertSame("a second Home", home, backHome())
        Thread.sleep(600)
        // It comes back as it was left: the same reader, nothing loaded again, nothing in front of it.
        press("Garden overview")
        watch("coming back") { reader() != null }
        assertSame(first, reader())
        assertTrue(drawn(first))
        assertNull(named("Opening Garden overview"))
        assertEquals("loaded again", before, loads())
        pressBack()
        assertSame(home, backHome())
        assertFalse(first.isDestroyed)
    }

    @Test fun aSlowPageSaysWhatOpensAndThatItTakesItsTime() {
        mode("slow")
        press("Reading overview")
        waitFor("the reader") { reader() }
        waitFor("its name") { named("Opening Reading overview") }
        // The page behind it is out of a screen reader's way until it is seen.
        waitFor("the page") { if (drawn(reader())) true else { assertNotNull(named("Opening Reading overview")); null } }
        waitFor("nothing in front") { if (named("Opening Reading overview") == null) true else null }
    }

    @Test fun withReducedMotionItSimplyAppearsAndGoes() {
        store.still = true
        assertFalse("it grew", grows(page(garden, "")) { press("Garden overview") })
        waitFor("the page") { if (drawn(reader())) true else null }
        assertNull(named("Opening Garden overview"))
        pressBack()
        val home = backHome()
        assertNotNull(waitFor("Home's preview") { named("Garden overview") })
        Thread.sleep(300)
        assertSame(home, front())
    }

    @Test fun aPageThatCannotOpenSaysSoWithAWayHome() {
        // Where it is on Home: while nobody answers, Home does not know its name.
        val tile = box("Reading overview")
        // Nobody answers.
        mode("offline")
        press(tile)
        waitFor("the words") { named("Couldn't check your household access") }
        assertNotNull(named("Check your connection and try again."))
        assertNotNull(named("Try again"))
        press("Return to Home")
        backHome()
        // The household answers, and its page does not.
        mode("error")
        onMain { OpenPages.closeAll(context) }
        press(tile)
        waitFor("the words") { named("Page unavailable (HTTP 503)") }
        assertNotNull(named("Return to Home"))
        mode("normal")
        press("Try again")
        waitFor("the page") { if (drawn(reader())) true else null }
        pressBack(); backHome()
        // A dashboard that is gone: the page says so itself, and the way Home is in the bar.
        press("Dashboard")
        waitFor("the page's own words") {
            var shown = emptyList<android.webkit.WebView>()
            reader()?.let { onMain { shown = pages(it.window.decorView) } }
            shown.firstOrNull { ask(it, "document.body.innerText").contains("Dashboard unavailable") }
        }
        waitFor("nothing in front") { if (named("Opening Dashboard") == null) true else null }
        val gone = reader()!!.page!!
        press(waitFor("the bar") { labels().firstOrNull { it.endsWith("List of pages") } })
        press("Home")
        backHome()
        // How a failure looked is worth no picture.
        Thread.sleep(1000)
        var picture: Bitmap? = null
        onMain { picture = OpenPages.picture(gone) }
        assertNull(picture)
    }

    @Test fun aPageLeftAsSoonAsItWasOpenedStillGoesBackAndLeavesNothingInFront() {
        val home = front()
        for (wait in listOf(0L, 150L, 400L)) {
            press("Garden overview")
            waitFor("the reader") { reader() }
            Thread.sleep(wait)
            pressBack()
            assertSame("after $wait ms: a second Home", home, backHome())
            // Home is whole again and takes touches.
            Thread.sleep(700)
            assertNotNull("after $wait ms", waitFor("the preview") { named("Garden overview") })
        }
        press("Garden overview")
        waitFor("the page") { if (drawn(reader())) true else null }
        pressBack(); backHome()
    }

    private fun pages(view: android.view.View): List<android.webkit.WebView> = when (view) {
        is android.webkit.WebView -> listOf(view)
        is android.view.ViewGroup -> (0 until view.childCount).flatMap { pages(view.getChildAt(it)) }
        else -> emptyList()
    }
    private fun ask(page: android.webkit.WebView, script: String): String {
        val answer = java.util.concurrent.CompletableFuture<String>()
        onMain { page.evaluateJavascript(script, answer::complete) }
        return answer.get(5, java.util.concurrent.TimeUnit.SECONDS)
    }

    @Test fun previewsStandStillBehindAPageAndAnOldOneIsNeverSeenAfterAccessWasLost() {
        val home = front()!!
        var old = emptyList<android.webkit.WebView>()
        onMain { old = pages(home.window.decorView) }
        assertEquals(1, old.size)
        press("Reading overview")
        waitFor("the page") { if (drawn(reader())) true else null }
        waitFor("Home stopped") { if (ask(old[0], "document.hidden") == "true") true else null }
        onMain { assertEquals("it stays drawn", android.view.View.VISIBLE, old[0].visibility) }
        pressBack(); backHome()
        waitFor("it goes on") { if (ask(old[0], "document.hidden") == "false") true else null }
        press("Reading overview")
        waitFor("the reader") { reader() }
        waitFor("Home stopped") { if (ask(old[0], "document.hidden") == "true") true else null }
        // What Home's first frame has of them, before anything is drawn.
        val seen = java.util.concurrent.CopyOnWriteArrayList<Int>()
        val app = context.applicationContext as android.app.Application
        val watch = object : Watch() {
            override fun onActivityStarted(activity: Activity) {
                if (activity is MainActivity) activity.window.decorView.viewTreeObserver.addOnDrawListener {
                    seen += old.count { it.isAttachedToWindow && it.visibility == android.view.View.VISIBLE }
                }
            }
        }
        app.registerActivityLifecycleCallbacks(watch)
        try {
            mode("denied")
            context.startActivity(Intent(android.provider.Settings.ACTION_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
            Thread.sleep(1500)
            onMain { OpenPages.show(context, page(reading, "Reading overview")) }
            waitFor("the words") { named(CONNECT_AGAIN) }
            assertTrue("Home was drawn", seen.isNotEmpty())
            assertEquals("an old preview was seen: $seen", 0, seen.max())
        } finally { app.unregisterActivityLifecycleCallbacks(watch) }
    }

    @Test fun refusedAccessEndsOnHomeWhichSaysSo() {
        mode("denied")
        press("Reading overview")
        // The reader says it until Home is there, which may be very soon.
        waitFor("the reader or the words") { if (reader() != null || named(CONNECT_AGAIN) != null) true else null }
        watch("refused") { front() is MainActivity }
        val home = backHome()
        waitFor("the words") { named(CONNECT_AGAIN) }
        waitFor("no page left") { var open = 1; onMain { open = OpenPages.list(context).size }; if (open == 0) true else null }
        assertSame(home, front())
    }
}
