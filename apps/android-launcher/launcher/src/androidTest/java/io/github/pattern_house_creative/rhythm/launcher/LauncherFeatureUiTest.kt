package io.github.pattern_house_creative.rhythm.launcher

import androidx.activity.compose.setContent
import androidx.compose.foundation.layout.size
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class LauncherFeatureUiTest {
    @get:Rule val rule = createAndroidComposeRule<MainActivity>()

    @Test fun notificationBadgeExposesTheFullCountWithTheCorrectNoun() {
        val count = mutableIntStateOf(0)
        val app = Tile(TileKind.APP, "clock/.Main")
        rule.activityRule.scenario.onActivity { activity ->
            activity.setContent {
                LauncherTile(app, "Clock", null, "", false, false, Modifier.size(100.dp),
                    onOpen = {}, onEdit = {}, onEarlier = null, onLater = null, onAccessLost = {},
                    noticeCount = count.intValue)
            }
        }
        val tile = rule.onNodeWithTag("tile:" + app.key)
        val noBadge = SemanticsMatcher.keyNotDefined(SemanticsProperties.ContentDescription)
        tile.assertHasClickAction().assert(noBadge)
        for ((number, description) in listOf(1 to "1 notification", 2 to "2 notifications", 103 to "103 notifications")) {
            rule.runOnIdle { count.intValue = number }
            tile.assertContentDescriptionEquals(description)
            tile.assert(hasText(number.coerceAtMost(99).toString()))
        }
        rule.runOnIdle { count.intValue = 0 }
        tile.assert(noBadge).assert(hasText("Clock")).assert(!hasText("0")).assert(!hasText("99"))
    }

    @Test fun enlargedStackControlsWrapBetweenButtons() {
        val tile = Tile(TileKind.STACK, "test-stack", members = listOf("one", "two"))
        rule.activityRule.scenario.onActivity { activity ->
            activity.setContent {
                val density = androidx.compose.ui.platform.LocalDensity.current.density
                androidx.compose.runtime.CompositionLocalProvider(
                    androidx.compose.ui.platform.LocalDensity provides androidx.compose.ui.unit.Density(density, 1.8f)
                ) {
                    androidx.compose.foundation.layout.Column(Modifier.size(320.dp, 500.dp)) {
                        StackEditor(tile, emptyList(), {}, {}, {}, true, {})
                    }
                }
            }
        }
        val previous = rule.onNodeWithText("Previous dashboard").fetchSemanticsNode().boundsInRoot
        val next = rule.onNodeWithText("Next dashboard").fetchSemanticsNode().boundsInRoot
        assertTrue("A second button should move onto its own row at large text", next.top >= previous.bottom - 1)
        for (label in listOf("Previous dashboard", "Next dashboard")) {
            rule.onNodeWithText(label, useUnmergedTree = true)
                .performSemanticsAction(androidx.compose.ui.semantics.SemanticsActions.GetTextLayoutResult) { getLayout ->
                    val lines = mutableListOf<androidx.compose.ui.text.TextLayoutResult>()
                    assertTrue(getLayout(lines))
                    assertEquals(1, lines.single().lineCount)
                }
        }
    }

    @Test fun categoryManagerUpdatesAssignmentsNamesAndVisibilityWhileOpen() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val store = LauncherStore(context)
        val app = installed(context).first()
        val original = store.overrides
        val categories = store.categories
        try {
            store.overrides = emptyMap()
            store.categories = true
            rule.activityRule.scenario.recreate()
            rule.onNodeWithContentDescription("Settings").performClick()
            rule.onNodeWithText("Drawer categories").performClick()
            val toggle = rule.onNodeWithText("Group apps by category")
            toggle.performClick()
            rule.onNodeWithText("App assignments").assertDoesNotExist()
            toggle.performClick()
            rule.onNode(hasText(app.title) and hasAnyAncestor(isDialog())).performScrollTo().performClick()
            rule.onNodeWithText("New category").performScrollTo().performTextInput("Studio")
            rule.onNodeWithText("Assign category").performScrollTo().performClick()
            assertEquals("Studio", store.overrides[app.tile.target])
            rule.onAllNodesWithText("Studio").assertCountEquals(2)[0].performScrollTo().performClick()
            rule.onNodeWithText("Category name").performTextReplacement("Timers")
            rule.onNodeWithText("Save").performScrollTo().performClick()
            rule.onAllNodesWithText("Studio").assertCountEquals(0)
            rule.onAllNodesWithText("Timers").assertCountEquals(2)[0].performScrollTo().performClick()
            rule.onNodeWithText("Remove").performScrollTo().performClick()
            assertFalse(store.overrides.containsKey(app.tile.target))
            rule.onAllNodesWithText("Timers").assertCountEquals(0)
            rule.onNodeWithText("Choose an app below to create a category.").assertExists()
        } finally {
            store.overrides = original
            store.categories = categories
        }
    }

    @Test fun memberActionsSeparateAppsAndDashboardsWithoutRemovingPins() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val store = LauncherStore(context)
        val before = store.load()
        val apps = installed(context).take(2)
        val folder = Tile(TileKind.FOLDER, "two-apps", "Everyday", apps.map { it.tile.target })
        val stack = Tile(TileKind.STACK, "three-boards", members = listOf("one", "two", "three"), position = 1)
        try {
            store.save(HomeLayout(listOf(folder, stack), listOf(apps.last().tile)))
            rule.activityRule.scenario.recreate()
            rule.onNodeWithTag("tile:" + folder.key).performClick()
            rule.onNodeWithText("Remove from Home").assertDoesNotExist()
            rule.onNodeWithText(apps.first().title).performTouchInput { longClick() }
            rule.onNodeWithText("Move to Home").assertIsDisplayed()
            rule.onNodeWithText("Back").performClick()
            val actions = rule.onNodeWithText(apps.first().title).fetchSemanticsNode().config[androidx.compose.ui.semantics.SemanticsActions.CustomActions]
            rule.runOnIdle { assertTrue(actions.single { it.label == "Move to Home" }.action()) }
            assertEquals(listOf(apps.last().tile, apps.first().tile, stack), store.load().tiles)
            rule.onNodeWithContentDescription("Manage stack").performClick()
            rule.onNodeWithText("Dashboard 2").performClick()
            rule.onNodeWithText("Move to Home").performClick()
            assertEquals(listOf("one", "three"), store.load().tiles.first { it.kind == TileKind.STACK }.members)
            rule.onNodeWithContentDescription("Manage stack").performClick()
            rule.onNodeWithText("Unstack all to Home").performClick()
            assertEquals(setOf("one", "two", "three"), store.load().tiles.filter { it.kind == TileKind.PREVIEW }.map { it.target }.toSet())
            assertEquals(listOf(apps.last().tile), store.load().dock)
        } finally { store.save(before) }
    }

    @Test fun folderStackAndSearchRemainUsableAcrossRecreationAndOffline() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val store = LauncherStore(context)
        val appList = installed(context).take(4)
        assertTrue(appList.size >= 2)
        val original = store.load()
        val originalMotion = store.still
        val originalCategories = store.categories
        val oldGesture = store.doubleTap
        val a = appList.first().tile
        val b = appList[1].tile
        val stack = Tile(TileKind.STACK, "synthetic-stack", members = listOf("first", "second"))
        fun home() = rule.onNodeWithTag("home-grid")
        try {
            store.still = true; store.categories = true; store.doubleTap = "Search"
            store.save(HomeLayout(listOf(a, b, stack), appList.map { it.tile }))
            rule.activityRule.scenario.recreate()
            val source = rule.onNodeWithTag("tile:" + a.key).fetchSemanticsNode().boundsInRoot.center
            val destination = rule.onNodeWithTag("tile:" + b.key).fetchSemanticsNode().boundsInRoot.center
            rule.onNodeWithTag("launcher-root").performTouchInput { down(source); advanceEventTime(700); moveTo(destination); up() }
            rule.waitUntil(5000) { store.load().tiles.any { it.kind == TileKind.FOLDER } }
            val folder = store.load().tiles.first { it.kind == TileKind.FOLDER }
            assertEquals(listOf(b.target, a.target), folder.members)
            rule.onNodeWithTag("tile:" + folder.key).performClick()
            rule.onNodeWithContentDescription("Edit folder").performClick()
            rule.onNodeWithText(appList.first().title).performClick()
            rule.onNodeWithContentDescription("Move " + appList.first().title + " earlier").assertHasClickAction()
            rule.onNodeWithText("Move to Home").assertHasClickAction()
            rule.onNodeWithText("Back").performClick()
            rule.onNodeWithText("Folder name").performTextReplacement("Garden")
            rule.onNodeWithText("Save folder").performClick()
            rule.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
            rule.onNodeWithTag("tile:" + stack.key).performTouchInput { swipeUp() }
            rule.waitUntil(5000) { store.load().tiles.last().currentMember == "second" }
            rule.activityRule.scenario.recreate()
            assertEquals("Garden", store.load().tiles.first().label)
            assertEquals("second", store.load().tiles.last().currentMember)
            rule.onNodeWithTag("swipe-search").performClick()
            rule.onNodeWithTag("search-input").performTextReplacement("Wi-Fi")
            rule.onNodeWithText("Wi-Fi settings · Android settings").assertExists()
            rule.onNodeWithTag("search-input").performTextReplacement(appList.first().title)
            rule.onNodeWithTag("tile:" + a.key).assertExists()
            rule.onNodeWithTag("drawer-handle").performClick()
            val bounds = home().fetchSemanticsNode().boundsInRoot
            rule.onNodeWithTag("launcher-root").performTouchInput {
                doubleClick(androidx.compose.ui.geometry.Offset(bounds.right - 18f, bounds.bottom - 18f))
            }
            rule.onNodeWithTag("search-input").assertExists()
        } finally {
            store.still = originalMotion; store.categories = originalCategories; store.doubleTap = oldGesture
            store.save(original)
        }
    }
}
