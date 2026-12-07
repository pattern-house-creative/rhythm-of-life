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
    private val third = ReaderPage(origin, "$origin/$LAUNCHER_READER#rhythm-launcher=place:memories", "Memories")
    private fun star(id: String) = ReaderPage(origin, webDestination(origin, Tile(TileKind.STAR, id)), "Star $id")
    private val sky = ReaderPage(origin, "$origin/$LAUNCHER_READER#rhythm-launcher=place:sky", "Sky")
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
        onMain { OpenPages.closeAll(context) }
        waitFor { readerTasks().isEmpty() }
        store.origin = savedOrigin
    }

    private fun waitFor(timeout: Long = 10000, check: () -> Boolean) {
        val end = SystemClock.uptimeMillis() + timeout
        while (!check()) { assertTrue("timed out", SystemClock.uptimeMillis() < end); Thread.sleep(100) }
    }
    private fun onMain(action: () -> Unit) = instrumentation.runOnMainSync(action)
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
    private fun listed(): List<ReaderPage> {
        var pages = emptyList<ReaderPage>()
        onMain { pages = OpenPages.list(context) }
        assertEquals(pages, OpenPages.pages.value)
        return pages
    }
    private fun open(page: ReaderPage): ReaderActivity {
        onMain { OpenPages.show(context, page) }
        waitFor { resumedReader()?.page == page }
        return resumedReader()!!
    }
    // What Home and the Home gesture deliver to the launcher.
    private fun pressHome() {
        context.startActivity(Intent(context, MainActivity::class.java).setAction(Intent.ACTION_MAIN)
            .addCategory(Intent.CATEGORY_HOME).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        waitFor { homeResumed() }
    }
    private fun pressBack() = instrumentation.sendKeyDownUpSync(android.view.KeyEvent.KEYCODE_BACK)
    // What Recents and quick-switch do: bring one card's own task to the front.
    private fun returnFromRecents(reader: ReaderActivity) {
        readerTasks().single { it.taskInfo.taskId == reader.taskId }.moveToFront()
        waitFor { resumedReader() === reader }
    }
    private fun collected(reference: WeakReference<*>): Boolean {
        val end = SystemClock.uptimeMillis() + 10000
        while (reference.get() != null && SystemClock.uptimeMillis() < end) {
            Runtime.getRuntime().gc(); System.runFinalization(); Thread.sleep(200)
        }
        return reference.get() == null
    }

    @Test fun eachOpenedPageIsACardOfItsOwnAndComesBackAsTheSameOne() {
        val opened = listOf(first, second, third)
        val homeTask = rule.activity.taskId
        val readers = opened.map { page -> open(page).also { pressHome() } }
        assertEquals(opened.size + 1, (readers.map { it.taskId } + homeTask).toSet().size)
        assertEquals(opened, listed())
        // From Recents, and opened again from Home: the same card either way, and the order is still the one they opened in.
        readers.forEach { returnFromRecents(it); pressHome() }
        for ((page, reader) in opened.zip(readers).reversed()) {
            assertSame(reader, open(page.copy(title = page.title)))
            pressHome()
        }
        // From one page straight to another, as the bar does.
        returnFromRecents(readers[0])
        assertSame(readers[2], open(third))
        assertSame(readers[1], open(second))
        assertTrue(readers.none { it.isDestroyed })
        assertEquals(opened, listed())
        assertEquals(opened.size, readerTasks().size)
        // Nothing else moved: Home's task as it was, and Home's pins untouched.
        assertEquals(homeTask, rule.activity.taskId)
        assertEquals(layout, store.load())
    }

    @Test fun backGoesHomeAndLeavesTheCardAndOnlyTheSignInPageCloses() {
        val reader = open(first)
        open(second)
        pressBack()
        waitFor { homeResumed() }
        // Home, not the page that was in front before this one, and the Home that was open, not a second one.
        Thread.sleep(500)
        assertSame(rule.activity, inStage(Stage.RESUMED).single())
        assertEquals(listOf(first, second), listed())
        returnFromRecents(reader)
        pressBack()
        waitFor { homeResumed() }
        assertSame(rule.activity, inStage(Stage.RESUMED).single())
        assertFalse(reader.isDestroyed)
        // The sign-in page is no open page, and Back closes it as it always has.
        val signIn = open(ReaderPage(origin, householdSignIn(origin), "Household sign-in"))
        assertEquals(listOf(first, second), listed())
        pressBack()
        waitFor { homeResumed() && signIn.isDestroyed && readerTasks().size == 2 }
    }

    @Test fun aClosedCardIsGoneFromRecentsAndReleasedAndTheOthersStay() {
        val kept = open(first)
        repeat(2) { round ->
            val reader = WeakReference(open(second))
            pressHome()
            // Swiped away in Recents, then closed by the launcher: the same end.
            if (round == 0) readerTasks().single { it.taskInfo.taskId != kept.taskId }.finishAndRemoveTask()
            else onMain { OpenPages.close(context, second) }
            waitFor { readerTasks().size == 1 && OpenPages.pages.value == listOf(first) }
            assertTrue("round $round: the closed reader is still held", collected(reader))
            assertFalse(kept.isDestroyed)
        }
        // Opened again, it is the newest.
        open(second)
        onMain { OpenPages.close(context, first) }
        waitFor { kept.isDestroyed }
        pressHome()
        open(first)
        assertEquals(listOf(second, first), listed())
    }

    @Test fun aStarOpensInTheSkysCardWhichOtherwiseStaysAsItWasLeft() {
        val reader = open(sky)
        pressHome()
        assertSame(reader, open(star("one")))
        pressHome()
        assertSame(reader, open(star("two")))
        pressHome()
        // The sky itself, asked for again, is as it was left: at the second star.
        onMain { OpenPages.show(context, sky) }
        waitFor { resumedReader() === reader }
        assertEquals(star("two"), reader.page)
        assertEquals(listOf(star("two")), listed())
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
            assertEquals(first, reader.page)
        }
        instrumentation.runOnMainSync { reader.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED }
        assertEquals(1, readerTasks().size)
    }

    @Test fun aRecreatedReaderReopensTheLastPageUnlessTheHouseholdChanged() {
        val reader = open(star("one"))
        open(star("two"))
        // Android recreating the reader (as after it ended the process) brings back the page it showed last.
        instrumentation.runOnMainSync { reader.recreate() }
        waitFor { resumedReader().let { it != null && it !== reader } }
        assertEquals(listOf(star("two")), listed())
        assertEquals(1, readerTasks().size)
        // Signed out while it waited: recreated, it closes instead of showing the old household's page.
        val again = resumedReader()!!
        pressHome()
        store.origin = ""
        instrumentation.runOnMainSync { again.recreate() }
        waitFor { readerTasks().isEmpty() }
        assertTrue(listed().isEmpty())
    }

    @Test fun signingOutOrSwitchingHouseholdClosesEveryWaitingCard() {
        listOf(first, second, third).forEach { open(it); pressHome() }
        onMain { OpenPages.closeAll(context) }
        waitFor { readerTasks().isEmpty() && OpenPages.pages.value.isEmpty() }
        // Connected to another household while the reader waited: it closes as it comes back.
        val reader = WeakReference(open(first))
        pressHome()
        store.origin = "https://other.example.invalid"
        assertTrue("another household's page is not listed", listed().isEmpty())
        readerTasks().single().moveToFront()
        waitFor { readerTasks().isEmpty() }
        waitFor { homeResumed() }
        assertTrue(collected(reader))
        store.origin = origin
        // Access lost: every page closes, the household's sign-in stays open until signing out.
        open(first); open(second)
        open(ReaderPage(origin, origin, "Household sign-in"))
        pressHome()
        onMain { OpenPages.closeAll(context, keepSignIn = true) }
        waitFor { readerTasks().size == 1 }
        Thread.sleep(500)
        assertEquals(1, readerTasks().size)
        onMain { OpenPages.closeAll(context) }
        waitFor { readerTasks().isEmpty() }
    }

    @Test fun anotherLoginFoundByOneCheckClosesThePagesReadForTheLastOne() {
        val before = open(first)
        val waiting = open(second)
        onMain { assertTrue(OpenPages.verified(before, "a")); assertTrue(OpenPages.verified(waiting, "a")) }
        // A page opened for the login here now stays, and takes the others' cards away.
        val new = open(third)
        onMain { assertTrue(OpenPages.verified(new, "b")) }
        waitFor { before.isDestroyed && waiting.isDestroyed }
        assertEquals(listOf(third), listed())
        // A page that was read for someone else never stays.
        onMain { assertFalse(OpenPages.verified(new, "a")) }
        waitFor { readerTasks().isEmpty() }
    }

    @Test fun accessTheReaderFoundLostShowsOnHome() {
        val before = ReaderEvents.accessLost.value
        ReaderEvents.accessLost.value = before + 1
        rule.waitUntil(5000) { rule.onAllNodesWithText(CONNECT_AGAIN).fetchSemanticsNodes().isNotEmpty() }
        assertEquals(before + 1, ReaderEvents.accessLost.value)
        assertEquals(layout, store.load())
    }
}
