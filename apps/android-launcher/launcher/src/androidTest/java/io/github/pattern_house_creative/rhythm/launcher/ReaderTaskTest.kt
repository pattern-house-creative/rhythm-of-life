package io.github.pattern_house_creative.rhythm.launcher

import android.app.Activity
import android.app.ActivityManager
import android.content.Intent
import android.content.pm.ActivityInfo
import android.content.res.Configuration
import android.os.SystemClock
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithText
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.runner.lifecycle.ActivityLifecycleMonitorRegistry
import androidx.test.runner.lifecycle.Stage
import org.junit.After
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import java.lang.ref.WeakReference

// The reader's task and lifetime, with no household: the pages fail to load (the address is reserved and never
// resolves), which changes nothing about which activity runs, in which task, and for how long.
class ReaderTaskTest {
    @get:Rule val rule = createAndroidComposeRule<MainActivity>()
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val context = instrumentation.targetContext
    private val origin = "https://household.example.invalid"
    private val first = ReaderPage(origin, webDestination(origin, Tile(TileKind.DASHBOARD, "garden")), "Garden plan")
    private val second = ReaderPage(origin, webDestination(origin, Tile(TileKind.DASHBOARD, "reading")), "Reading list")
    private lateinit var store: LauncherStore
    private var savedOrigin = ""
    private lateinit var layout: HomeLayout

    @Before fun start() {
        store = LauncherStore(context)
        rule.waitUntil(10000) { store.initialized }
        savedOrigin = store.origin; layout = store.load()
        store.origin = origin
    }
    @After fun finish() {
        ReaderActivity.closeAll(context)
        waitFor { readerTasks().isEmpty() }
        store.origin = savedOrigin
    }

    private fun waitFor(timeout: Long = 10000, check: () -> Boolean) {
        val end = SystemClock.uptimeMillis() + timeout
        while (!check()) { assertTrue("timed out", SystemClock.uptimeMillis() < end); Thread.sleep(100) }
    }
    private fun inStage(stage: Stage): List<Activity> {
        var found = emptyList<Activity>()
        instrumentation.runOnMainSync { found = ActivityLifecycleMonitorRegistry.getInstance().getActivitiesInStage(stage).toList() }
        return found
    }
    private fun resumedReader(): ReaderActivity? = inStage(Stage.RESUMED).filterIsInstance<ReaderActivity>().singleOrNull()
    private fun homeResumed() = inStage(Stage.RESUMED).any { it is MainActivity }
    private fun readerTasks() = context.getSystemService(ActivityManager::class.java).appTasks.filter {
        runCatching { it.taskInfo.baseIntent.component?.className == ReaderActivity::class.java.name }.getOrDefault(false)
    }
    private fun open(page: ReaderPage): ReaderActivity {
        ReaderActivity.open(context, page)
        waitFor { resumedReader() != null && ReaderActivity.shown() == page }
        return resumedReader()!!
    }
    // What Home and the Home gesture deliver to the launcher.
    private fun pressHome() {
        context.startActivity(Intent(context, MainActivity::class.java).setAction(Intent.ACTION_MAIN)
            .addCategory(Intent.CATEGORY_HOME).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        waitFor { homeResumed() }
    }
    // What Recents and quick-switch do: bring the reader's own task to the front.
    private fun returnFromRecents() {
        readerTasks().single().moveToFront()
        waitFor { resumedReader() != null }
    }
    private fun collected(reference: WeakReference<*>): Boolean {
        val end = SystemClock.uptimeMillis() + 10000
        while (reference.get() != null && SystemClock.uptimeMillis() < end) {
            Runtime.getRuntime().gc(); System.runFinalization(); Thread.sleep(200)
        }
        return reference.get() == null
    }

    @Test fun homeLeavesTheReaderWaitingInItsOwnTaskAndRecentsReturnsToTheSameOne() {
        val reader = open(first)
        val homeTask = rule.activity.taskId
        assertNotEquals(homeTask, reader.taskId)
        repeat(3) { round ->
            pressHome()
            assertEquals("round $round", 1, readerTasks().size)
            assertFalse(reader.isDestroyed)
            assertEquals(first, ReaderActivity.shown())
            returnFromRecents()
            assertSame("round $round", reader, resumedReader())
            assertEquals(first, ReaderActivity.shown())
        }
        // Nothing else moved: still one reader task, Home's task as it was, and Home's pins untouched.
        assertEquals(1, readerTasks().size)
        assertEquals(homeTask, rule.activity.taskId)
        assertEquals(layout, store.load())
    }

    @Test fun backClosesTheReaderTakesItOutOfRecentsAndReleasesIt() {
        repeat(2) { round ->
            val reader = WeakReference(open(first))
            instrumentation.sendKeyDownUpSync(android.view.KeyEvent.KEYCODE_BACK)
            waitFor { homeResumed() && readerTasks().isEmpty() }
            assertNull(ReaderActivity.shown())
            assertTrue("round $round: the closed reader is still held", collected(reader))
        }
        assertEquals(layout, store.load())
    }

    @Test fun anotherDashboardReplacesThePageInTheOneReader() {
        val reader = open(first)
        pressHome()
        assertSame(reader, open(second))
        assertEquals(1, readerTasks().size)
        // Opening the page already shown keeps it as it is.
        pressHome()
        assertSame(reader, open(second))
        assertEquals(second, ReaderActivity.shown())
        assertEquals(1, readerTasks().size)
    }

    @Test fun turningThePhoneKeepsTheSameReader() {
        val reader = open(first)
        for (turn in listOf(ActivityInfo.SCREEN_ORIENTATION_LANDSCAPE, ActivityInfo.SCREEN_ORIENTATION_PORTRAIT)) {
            instrumentation.runOnMainSync { reader.requestedOrientation = turn }
            val wanted = if (turn == ActivityInfo.SCREEN_ORIENTATION_LANDSCAPE) Configuration.ORIENTATION_LANDSCAPE
                else Configuration.ORIENTATION_PORTRAIT
            waitFor { reader.resources.configuration.orientation == wanted }
            instrumentation.waitForIdleSync()
            assertSame(reader, resumedReader())
            assertFalse(reader.isDestroyed)
            assertEquals(first, ReaderActivity.shown())
        }
        instrumentation.runOnMainSync { reader.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED }
        assertEquals(1, readerTasks().size)
    }

    @Test fun aRecreatedReaderReopensTheLastPageUnlessTheHouseholdChanged() {
        val reader = open(first)
        pressHome()
        open(second)
        // Android recreating the reader (as after it ended the process) brings back the page it showed last.
        instrumentation.runOnMainSync { reader.recreate() }
        waitFor { resumedReader().let { it != null && it !== reader } }
        assertEquals(second, ReaderActivity.shown())
        assertEquals(1, readerTasks().size)
        // Signed out while it waited: recreated, it closes instead of showing the old household's page.
        val again = resumedReader()!!
        pressHome()
        store.origin = ""
        instrumentation.runOnMainSync { again.recreate() }
        waitFor { readerTasks().isEmpty() }
        assertNull(ReaderActivity.shown())
    }

    @Test fun signingOutOrSwitchingHouseholdClosesAWaitingReader() {
        open(first)
        pressHome()
        ReaderActivity.closeAll(context)
        waitFor { readerTasks().isEmpty() }
        // Connected to another household while the reader waited: it closes as it comes back.
        val reader = WeakReference(open(first))
        pressHome()
        store.origin = "https://other.example.invalid"
        readerTasks().single().moveToFront()
        waitFor { readerTasks().isEmpty() }
        waitFor { homeResumed() }
        assertTrue(collected(reader))
        store.origin = origin
        // Access lost: a dashboard closes, the household's sign-in stays open until signing out.
        open(ReaderPage(origin, origin, "Household sign-in"))
        pressHome()
        ReaderActivity.closeAll(context, keepSignIn = true)
        Thread.sleep(500)
        assertEquals(1, readerTasks().size)
        ReaderActivity.closeAll(context)
        waitFor { readerTasks().isEmpty() }
    }

    @Test fun accessTheReaderFoundLostShowsOnHome() {
        val before = ReaderEvents.accessLost.value
        ReaderEvents.accessLost.value = before + 1
        rule.waitUntil(5000) { rule.onAllNodesWithText("Household access denied").fetchSemanticsNodes().isNotEmpty() }
        assertEquals(before + 1, ReaderEvents.accessLost.value)
        assertEquals(layout, store.load())
    }
}
