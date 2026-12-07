package io.github.pattern_house_creative.rhythm.launcher

import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test

class HomeComposerTest {
    @get:Rule val rule = createAndroidComposeRule<MainActivity>()

    @Test fun completionFromOneEntryPointPreservesEditsMadeInTheOther() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        assumeTrue(context.packageName.endsWith(".fixture"))
        val prefs = context.getSharedPreferences("launcher-capture-draft", android.content.Context.MODE_PRIVATE)
        val previous = prefs.all
        val origin = "https://10.0.2.2:9444"
        val home = CaptureStore(context, origin)
        val tile = CaptureStore(context, origin)
        try {
            // Older installations can have a draft with no persisted retry key.
            prefs.edit().clear().putString("origin", origin).putString("words", "Synthetic draft").commit()
            val submitted = tile.read()
            assertEquals(submitted, home.read())
            val edited = CaptureDraft(words = "Synthetic second edit", kind = CaptureKind.IDEA)
            home.save(edited)
            tile.clearSaved(submitted)
            assertEquals(edited, tile.read())
            tile.clearSaved(edited)
            assertTrue(home.read().words.isEmpty())
        } finally {
            val restore = prefs.edit().clear()
            previous.forEach { (key, value) ->
                when (value) {
                    is String -> restore.putString(key, value)
                    is Boolean -> restore.putBoolean(key, value)
                }
            }
            restore.commit()
        }
    }

    @Test fun capturingAProjectTaskReturnsToHomeAndClearsItsVerifiedDraft() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        assumeTrue(context.packageName.endsWith(".fixture"))
        val arguments = InstrumentationRegistry.getArguments()
        val host = if (arguments.getString("fixtureLoopback") == "true") "127.0.0.1" else "10.0.2.2"
        val origin = "https://$host:${arguments.getString("fixturePort", "9443")}"
        val store = LauncherStore(context)
        val oldOrigin = store.origin
        val old = store.load()
        val gesture = store.doubleTap
        val drafts = CaptureStore(context, origin)
        val previous = drafts.read()
        try {
            drafts.clear()
            store.origin = origin; store.doubleTap = "Quick capture"
            store.save(HomeLayout(old.tiles.filter { it.kind == TileKind.APP }.take(2), old.dock))
            rule.activityRule.scenario.recreate()
            rule.onNodeWithTag("home-grid").performTouchInput { doubleClick(center) }
            rule.onNodeWithText("Task").performClick()
            rule.onNodeWithText("Draft on this phone").performTextInput("Synthetic project acceptance")
            rule.waitUntil(10000) { rule.onAllNodesWithText("Personal task").fetchSemanticsNodes().isNotEmpty() }
            rule.onNodeWithText("Personal task").performScrollTo().performClick()
            rule.onNodeWithText("Demo garden · shared").performClick()
            rule.onNodeWithText("Capture").performScrollTo().performClick()
            rule.waitUntil(10000) { rule.onAllNodesWithTag("capture-panel").fetchSemanticsNodes().isEmpty() }
            rule.onNodeWithTag("home-dock").assertIsDisplayed()
            rule.onNodeWithText("Task saved to Demo garden").assertExists()
            assertTrue(drafts.read().words.isEmpty())
        } finally {
            drafts.save(previous); store.origin = oldOrigin; store.doubleTap = gesture; store.save(old)
        }
    }

    @Test fun homeGestureFocusesFloatingComposerAndReopensAnOfflineIdea() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        assumeTrue(context.packageName.endsWith(".fixture"))
        val store = LauncherStore(context)
        val old = store.load()
        val oldGesture = store.doubleTap
        val oldOrigin = store.origin
        val drafts = CaptureStore(context, "")
        val oldDraft = drafts.read()
        try {
            drafts.clear()
            store.origin = ""; store.doubleTap = "Quick capture"
            store.save(HomeLayout(old.tiles.filter { it.kind == TileKind.APP }.take(2), old.dock))
            rule.activityRule.scenario.recreate()
            fun invoke() = rule.onNodeWithTag("home-grid").performTouchInput { doubleClick(center) }
            invoke()
            rule.onNodeWithTag("capture-panel").assertIsDisplayed()
            rule.onNodeWithText("Draft on this phone").assertIsFocused().performTextInput("Synthetic idea")
            rule.onNodeWithText("Idea").performClick()
            rule.onNodeWithText("Capture").assertIsNotEnabled()
            rule.onNodeWithText("Close").performClick()
            rule.onNodeWithTag("home-dock").assertIsDisplayed()
            invoke()
            rule.onNodeWithText("Synthetic idea").assertExists()
            rule.onNodeWithText("Idea").assertIsSelected()
            assertEquals(CaptureKind.IDEA, drafts.read().kind)
        } finally {
            drafts.save(oldDraft); store.origin = oldOrigin; store.doubleTap = oldGesture; store.save(old)
        }
    }
}
