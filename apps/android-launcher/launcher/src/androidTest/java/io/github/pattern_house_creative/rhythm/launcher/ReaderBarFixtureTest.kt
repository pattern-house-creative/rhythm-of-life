package io.github.pattern_house_creative.rhythm.launcher

import android.accessibilityservice.AccessibilityServiceInfo
import android.app.ActivityManager
import android.content.Intent
import android.graphics.Rect
import android.os.SystemClock
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.accessibility.AccessibilityNodeInfo
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.runner.lifecycle.ActivityLifecycleMonitorRegistry
import androidx.test.runner.lifecycle.Stage
import org.json.JSONObject
import org.junit.*
import org.junit.Assert.*
import java.net.URL

/**
 * The bar under a page against the fixture household (README, Tests), from outside the app: a finger's own touches, and
 * the nodes and actions Android gives a screen reader. Nothing holds Compose's clock, so a slide and the change of card
 * at its end run as they do on a phone.
 */
class ReaderBarFixtureTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val context = instrumentation.targetContext
    private val arguments = InstrumentationRegistry.getArguments()
    private val host = if (arguments.getString("fixtureLoopback") == "true") "127.0.0.1" else "10.0.2.2"
    private val origin = "https://$host:${arguments.getString("fixturePort", "9443")}"
    private val density = context.resources.displayMetrics.density
    private lateinit var store: LauncherStore
    private var savedOrigin = ""
    private var active = false
    private fun board(n: Int) = ReaderPage(origin,
        webDestination(origin, Tile(TileKind.DASHBOARD, "00000000-0000-4000-8000-0000000001%02d".format(n))), "Waiting board $n")

    @Before fun start() {
        Assume.assumeTrue(context.packageName.endsWith(".fixture"))
        assertTrue(android.os.Build.FINGERPRINT.contains("generic") || android.os.Build.MODEL.contains("sdk"))
        active = true
        // Every node a screen reader would see, the WebView's own left out.
        instrumentation.uiAutomation.serviceInfo = instrumentation.uiAutomation.serviceInfo.apply {
            flags = flags or AccessibilityServiceInfo.FLAG_RETRIEVE_INTERACTIVE_WINDOWS or AccessibilityServiceInfo.FLAG_REPORT_VIEW_IDS
        }
        store = LauncherStore(context)
        savedOrigin = store.origin
        HouseholdClient.forget()
        mode("signed-in")
        store.origin = origin
        home()
        waitFor { store.initialized }
    }
    @After fun finish() {
        if (!active) return
        shell("settings put system font_scale 1.0")
        onMain { OpenPages.closeAll(context) }
        waitFor { readers().isEmpty() }
        mode("normal")
        HouseholdClient.forget()
        store.still = false
        store.origin = savedOrigin
        home()
    }

    private fun onMain(action: () -> Unit) = instrumentation.runOnMainSync(action)
    private fun shell(command: String) = instrumentation.uiAutomation.executeShellCommand(command).use {
        android.os.ParcelFileDescriptor.AutoCloseInputStream(it).readBytes()
    }
    private fun ask(path: String) = JSONObject(URL("$origin$path").openConnection()
        .apply { connectTimeout = 5000; readTimeout = 5000 }.getInputStream().use { String(it.readBytes()) })
    private fun mode(name: String) { ask("/__fixture/control?mode=$name") }
    /** How often the household was asked for a reader's page: once for each one loaded. */
    private fun loads() = ask("/__fixture/state").getJSONObject("reads").optInt("/launcher.html")
    private fun <T : Any> waitFor(what: String = "timed out", timeout: Long = 15000, find: () -> T?): T {
        val end = SystemClock.uptimeMillis() + timeout
        while (true) {
            val found = find()
            if (found != null && found != false) return found
            if (SystemClock.uptimeMillis() > end) fail("$what; on screen: ${labels()}")
            Thread.sleep(50)
        }
    }
    private fun home() {
        context.startActivity(Intent(context, MainActivity::class.java).setAction(Intent.ACTION_MAIN)
            .addCategory(Intent.CATEGORY_HOME).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        waitFor("Home") { front() is MainActivity }
    }
    private fun front(): android.app.Activity? {
        var shown = emptyList<android.app.Activity>()
        onMain { shown = ActivityLifecycleMonitorRegistry.getInstance().getActivitiesInStage(Stage.RESUMED).toList() }
        return shown.singleOrNull()
    }
    private fun readers() = context.getSystemService(ActivityManager::class.java).appTasks.mapNotNull { runCatching { it.taskInfo }.getOrNull() }
        .filter { it.baseIntent.component?.className == ReaderActivity::class.java.name }
    private fun openPages(): List<ReaderPage> { var pages = emptyList<ReaderPage>(); onMain { pages = OpenPages.list(context) }; return pages }
    private fun shown() = (front() as? ReaderActivity)?.page
    /** Opens each page, waits until its dashboard is there, and answers their readers. */
    private fun open(vararg pages: ReaderPage): List<ReaderActivity> = pages.map { page ->
        val before = loads()
        onMain { OpenPages.show(context, page) }
        waitFor("${page.title} in front") { shown() == page }
        waitFor("${page.title} asked for") { loads() > before }
        waitFor("${page.title}'s bar") { described("${page.title}, ") }
        Thread.sleep(1500)
        front() as ReaderActivity
    }

    // What a screen reader is given, outside the page.
    private fun nodes(page: Boolean = false): List<AccessibilityNodeInfo> {
        val all = mutableListOf<AccessibilityNodeInfo>()
        fun add(node: AccessibilityNodeInfo?) {
            if (node == null) return
            if (node.className == PAGE) { if (page) all += node; return }
            all += node
            for (i in 0 until node.childCount) add(node.getChild(i))
        }
        // Set again only to empty the cache: Compose tells a test of no change to its nodes.
        instrumentation.uiAutomation.apply { serviceInfo = serviceInfo }
        add(instrumentation.uiAutomation.rootInActiveWindow)
        return all
    }
    private fun AccessibilityNodeInfo.label() = (contentDescription ?: text)?.toString().orEmpty()
    private fun AccessibilityNodeInfo.says(): String = label().ifEmpty {
        (0 until childCount).firstNotNullOfOrNull { at -> getChild(at)?.says()?.ifEmpty { null } }.orEmpty()
    }
    /** What has the focus, the page itself as [PAGE]. */
    private fun focused() = nodes(page = true).lastOrNull { it.isFocused }?.let { if (it.className == PAGE) PAGE else it.says() }
    private fun focusGoesTo(name: String, how: String) {
        runCatching { waitFor(how) { focused() == name } }
        assertEquals(how, name, focused())
    }
    private fun key(code: Int) = instrumentation.sendKeyDownUpSync(code)
    private fun labels() = nodes().map { it.label() }.filter { it.isNotEmpty() }
    private fun described(start: String) = nodes().firstOrNull { it.label().startsWith(start) }
    private fun AccessibilityNodeInfo.box() = Rect().also(::getBoundsInScreen)
    private fun AccessibilityNodeInfo.button(): AccessibilityNodeInfo = if (isClickable) this else parent.button()
    private fun press(start: String) = waitFor("\"$start\" to press") { described(start) }.let { touch(it.box().exactCenterX(), it.box().exactCenterY()) }

    private fun send(action: Int, x: Float, y: Float, down: Long) {
        val event = MotionEvent.obtain(down, SystemClock.uptimeMillis(), action, x, y, 0)
        event.source = android.view.InputDevice.SOURCE_TOUCHSCREEN
        assertTrue(instrumentation.uiAutomation.injectInputEvent(event, true))
        event.recycle()
    }
    private fun touch(x: Float, y: Float) {
        val down = SystemClock.uptimeMillis()
        send(MotionEvent.ACTION_DOWN, x, y, down); Thread.sleep(40); send(MotionEvent.ACTION_UP, x, y, down)
    }
    /** A finger along the bar over [dp], slowly enough to be no flick, held a moment before it lifts. */
    private fun slide(dp: Float) {
        val bar = waitFor("the bar") { described("Open pages") }.box()
        val y = bar.exactCenterY(); val from = bar.exactCenterX() - dp * density / 2; val down = SystemClock.uptimeMillis()
        send(MotionEvent.ACTION_DOWN, from, y, down)
        for (i in 1..20) { Thread.sleep(12); send(MotionEvent.ACTION_MOVE, from + dp * density * i / 20, y, down) }
        repeat(8) { Thread.sleep(16); send(MotionEvent.ACTION_MOVE, from + dp * density, y, down) }
        send(MotionEvent.ACTION_UP, from + dp * density, y, down)
    }
    /** A quick finger over [dp] that eases to a stop and lifts there, in an eighth of a second. */
    private fun swipe(dp: Float) {
        val bar = waitFor("the bar") { described("Open pages") }.box()
        val y = bar.exactCenterY(); val from = bar.exactCenterX() - dp * density / 2; val down = SystemClock.uptimeMillis()
        fun send(after: Long, action: Int, share: Float) {
            SystemClock.sleep((down + after - SystemClock.uptimeMillis()).coerceAtLeast(0))
            val event = MotionEvent.obtain(down, down + after, action, from + dp * density * share, y, 0)
            event.source = android.view.InputDevice.SOURCE_TOUCHSCREEN
            assertTrue(instrumentation.uiAutomation.injectInputEvent(event, false))
            event.recycle()
        }
        send(0, MotionEvent.ACTION_DOWN, 0f)
        for (i in 1..14) { val left = 1 - i / 14f; send(i * 117L / 14, MotionEvent.ACTION_MOVE, 1 - left * left * kotlin.math.sqrt(left)) }
        send(125, MotionEvent.ACTION_UP, 1f)
    }
    /** Every row of the unfolded list from top to bottom, scrolling as a screen reader does. */
    private fun rows(): List<String> {
        val seen = LinkedHashSet<String>()
        waitFor("the list") { described("Home") }
        while (true) {
            val list = nodes().firstOrNull { it.isScrollable }
            val scope = list ?: nodes().first { it.label() == "Home" }.button().parent
            fun add(node: AccessibilityNodeInfo) { if (node.label().isNotEmpty()) seen += node.label(); for (i in 0 until node.childCount) add(node.getChild(i)) }
            add(scope)
            if (list?.performAction(AccessibilityNodeInfo.ACTION_SCROLL_FORWARD) != true) return seen.toList()
            Thread.sleep(500)
        }
    }

    @Test fun aSlideAndASideNameMoveAlongTheOpenPagesAndNothingLoadsAgain() {
        val pages = listOf(board(1), board(2), board(3))
        val readers = open(*pages.toTypedArray())
        var before = loads()
        fun at(n: Int) { waitFor("board ${n + 1} in front") { front() === readers[n] }; waitFor { described("Waiting board ${n + 1}, ${n + 1} of 3 open") }; Thread.sleep(700) }
        at(2)
        // The end of a slide bares the card under the one it leaves for a moment. A page the phone dropped there goes on
        // waiting, and loads once it is in front.
        val told = mutableListOf<Lifecycle.Event>()
        onMain {
            readers[0].web.drop()
            readers[0].web.lifecycle.addObserver(LifecycleEventObserver { _, event -> told += event })
            // What it was told on being asked: where it stands now.
            told.clear()
        }
        slide(200f); at(1); Thread.sleep(2500)
        assertEquals("the page under the slide was told it is seen", emptyList<Lifecycle.Event>(), told.toList())
        assertNull("the dropped page loaded under the slide", readers[0].web.view)
        assertEquals("pages loaded again", before, loads())
        slide(200f); at(0)
        waitFor("the dropped page in front") { loads() == before + 1 }
        Thread.sleep(1500)
        before++
        // The first has nothing before it, and a short slide goes back.
        slide(200f); Thread.sleep(800); at(0)
        slide(-60f); Thread.sleep(800); at(0)
        slide(-200f); at(1)
        press("Next: Waiting board 3"); at(2)
        assertNull(described("Next: "))
        slide(-200f); Thread.sleep(800); at(2)
        press("Previous: Waiting board 2"); at(1)
        press("Previous: Waiting board 1"); at(0)
        // With reduced motion it simply appears, along the bar too.
        store.still = true
        slide(-200f); at(1)
        press("Next: Waiting board 3"); at(2)
        assertEquals("pages loaded again", before, loads())
        assertEquals(pages, openPages())
        assertTrue(readers.none { it.isDestroyed })
    }

    @Test fun aQuickSwipeThatEasesToAStopMovesOnePageEveryTime() {
        val readers = open(board(1), board(2), board(3))
        fun at(n: Int, how: String) { waitFor("$how: board ${n + 1} in front") { front() === readers[n] }; waitFor { described("Waiting board ${n + 1}, ${n + 1} of 3 open") }; Thread.sleep(700) }
        at(2, "opened")
        repeat(3) { round ->
            swipe(230f); at(1, "back from the last, round $round")
            swipe(230f); at(0, "back to the first, round $round")
            swipe(-230f); at(1, "on from the first, round $round")
            swipe(-230f); at(2, "on to the last, round $round")
        }
    }

    @Test fun theListOpensMemoriesSearchAndAnotherDashboardOnCardsOfTheirOwnAndClosesThem() {
        open(board(2), board(1))
        press("Waiting board 1, 2 of 2 open")
        val others = listOf("Garden overview", "Glucose", "Reading overview") + (3..10).map { "Waiting board $it" }.sorted()
        assertEquals(listOf("Waiting board 2", "Close Waiting board 2", "Waiting board 1", "Close Waiting board 1", "Memories", "Search") +
            others.sortedWith(java.text.Collator.getInstance()), rows())
        // Back folds the list and stays on the page.
        instrumentation.sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
        waitFor("folded") { if (described("Memories") == null) true else null }
        assertEquals(board(1), shown())

        press("Waiting board 1, 2 of 2 open"); press("Memories")
        waitFor("Memories in front") { if (shown()?.card == "place:memories") true else null }
        press("Memories, 3 of 3 open"); press("Search")
        waitFor("the sky's card in front") { if (shown()?.card == "place:sky") true else null }
        press("Sky, 4 of 4 open"); press("Garden overview")
        waitFor("the dashboard in front") { if (shown()?.title == "Garden overview") true else null }
        assertEquals(5, readers().map { it.baseIntent.data }.toSet().size)

        // Another one closes where it stands; the one shown gives way to the one after it, then before it, then Home.
        press("Garden overview, 5 of 5 open"); press("Close Memories")
        waitFor { if (readers().size == 4 && described("Garden overview, 4 of 4 open") != null) true else null }
        press("Close Garden overview")
        waitFor("the one before it") { if (shown()?.card == "place:sky" && readers().size == 3) true else null }
        // The list is still unfolded there.
        press("Close Waiting board 2"); press("Close Waiting board 1")
        waitFor { if (readers().size == 1 && described("Sky, 1 of 1 open") != null) true else null }
        press("Close Sky")
        waitFor("Home") { front() is MainActivity && readers().isEmpty() }
    }

    @Test fun everyMoveHasANamedActionAndEveryTargetIsLargeEnoughAtTheLargestText() {
        val readers = open(board(1), board(2), board(3))
        fun act(label: String) {
            val bar = waitFor("the bar") { described("Open pages") }
            val action = bar.actionList.firstOrNull { it.label == label } ?: throw AssertionError("$label: ${bar.actionList.map { it.label }}")
            assertTrue(bar.performAction(action.id))
        }
        waitFor { if (described("Open pages")?.stateDescription == "Waiting board 3, 3 of 3 open") true else null }
        act("Previous: Waiting board 2"); waitFor { front() === readers[1] }
        assertEquals("Waiting board 2, 2 of 3 open", readers[1].title)
        act("Next: Waiting board 3"); waitFor { front() === readers[2] }
        fun targets() {
            for (node in nodes().filter { it.isClickable && it.isVisibleToUser }) {
                val box = node.box()
                // One that the list's edge cuts is measured where it is whole.
                if (nodes().any { it.isScrollable && (box.top <= it.box().top || box.bottom >= it.box().bottom) && Rect.intersects(box, it.box()) }) continue
                assertTrue("${node.label()} $box", box.width() >= 48 * density - 1 && box.height() >= 48 * density - 1)
            }
        }
        targets()
        act("List of pages"); waitFor { described("Memories") }
        targets()
        act("Fold the list of pages"); waitFor { if (described("Memories") == null) true else null }
        shell("settings put system font_scale 2.0")
        waitFor { if (context.resources.configuration.fontScale == 2f || front()!!.resources.configuration.fontScale == 2f) true else null }
        Thread.sleep(1000)
        act("List of pages"); waitFor { described("Memories") }
        targets()
        assertNotNull(described("Home"))
        assertEquals(board(3), shown())
        assertSame("made again: ${readers.map { it.isDestroyed }}", readers[2], front())
    }

    @Test fun theUnfoldedListKeepsAKeyboardAndAScreenReaderAndGivesThemBackToTheBar() {
        val readers = open(board(1), board(2), board(3))
        press("Previous: Waiting board 2"); waitFor { front() === readers[1] }; Thread.sleep(700)
        val toggle = "Waiting board 2, 2 of 3 open. List of pages"
        fun inTree() = nodes(page = true).any { it.className == PAGE }
        fun actions() = waitFor("the bar") { described("Open pages") }.actionList.mapNotNull { it.label?.toString() }
        fun folds(how: String) {
            waitFor("$how folds it") { if (described("Memories") == null) true else null }
            focusGoesTo(toggle, "$how gives the focus back")
            waitFor("the page is there again") { inTree() }
            assertTrue(actions().containsAll(listOf("Next: Waiting board 3", "Previous: Waiting board 1", "List of pages")))
        }
        waitFor("the page for a screen reader") { inTree() }
        // With keys: from the bar's middle into the list, at the page shown.
        key(KeyEvent.KEYCODE_TAB)
        Thread.sleep(300)
        // The first key after a move along the bar may have put it there already.
        val before = focused()
        if (before != toggle) assertTrue("from $before", waitFor { described(toggle) }.button().performAction(AccessibilityNodeInfo.ACTION_FOCUS))
        focusGoesTo(toggle, "the middle")
        key(KeyEvent.KEYCODE_ENTER)
        waitFor("the list") { described("Memories") }
        focusGoesTo("Waiting board 2", "the page shown, as the list unfolds")
        assertFalse("the page is behind the list", inTree())
        assertEquals(listOf("Fold the list of pages"), actions().filter { it.startsWith("Next") || it.startsWith("Previous") || it.endsWith("list of pages") })
        // Round and round: the list, Home and the toggle, and never the page.
        val seen = LinkedHashSet<String?>()
        repeat(30) { key(KeyEvent.KEYCODE_TAB); seen += focused() }
        assertTrue("$seen", seen.containsAll(listOf("Close Waiting board 2", "Memories", "Home", toggle)))
        assertFalse("$seen", PAGE in seen || seen.any { it != null && (it.startsWith("Next: ") || it.startsWith("Previous: ")) })
        var inPage = true
        onMain { inPage = readers[1].web.view?.hasFocus() == true }
        assertFalse("the page took the focus", inPage)
        key(KeyEvent.KEYCODE_BACK); folds("Back")
        assertEquals(board(2), shown())
        key(KeyEvent.KEYCODE_ENTER); focusGoesTo("Waiting board 2", "the page shown, again")
        assertTrue(waitFor { described(toggle) }.button().performAction(AccessibilityNodeInfo.ACTION_CLICK)); folds("The toggle")
        // With a finger, after the page had the focus: the next key goes on from the list, and after it from the bar.
        val page = waitFor { nodes(page = true).firstOrNull { it.className == PAGE } }.box()
        touch(page.exactCenterX(), page.exactCenterY())
        press(toggle); waitFor("the list") { described("Memories") }
        assertFalse("the page is behind the list", inTree())
        key(KeyEvent.KEYCODE_TAB)
        focusGoesTo("Waiting board 2", "the first key after a finger")
        touch(page.exactCenterX(), page.top + 60 * density); folds("A tap beside it")
        assertSame(readers[1], front())
    }

    @Test fun anOlderInstallHasNoPlacesAndWithoutSignalTheLastListStays() {
        open(board(1))
        press("Waiting board 1, 1 of 1 open")
        waitFor { described("Memories") }
        // Nobody answers: what was read stays, however often it is unfolded.
        mode("offline")
        repeat(2) {
            instrumentation.sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
            waitFor { if (described("Memories") == null) true else null }
            press("Waiting board 1, 1 of 1 open")
            waitFor { described("Memories") }
            Thread.sleep(1500)
            assertNotNull(described("Garden overview"))
        }
        // Nothing read yet, as after Android ended the app: the open ones, and a word about the rest.
        HouseholdClient.forget()
        waitFor { described("Your other dashboards can’t be read right now.") }
        assertNotNull(described("Close Waiting board 1")); assertNull(described("Memories")); assertNotNull(described("Home"))
        instrumentation.sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
        mode("signed-in-old")
        press("Waiting board 1, 1 of 1 open")
        waitFor { described("Garden overview") }
        assertNull(described("Memories")); assertNull(described("Search"))
    }
}

private const val PAGE = "android.webkit.WebView"
