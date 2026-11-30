package io.github.pattern_house_creative.rhythm.launcher

import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.semantics.getOrNull
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.*
import org.junit.Assert.*

/** Home is a set of fixed-height pages that swipe sideways; nothing on Home scrolls vertically. */
class HomePagingTest {
    @get:Rule val rule=createAndroidComposeRule<MainActivity>()
    private val context get()=InstrumentationRegistry.getInstrumentation().targetContext
    private lateinit var store:LauncherStore
    private lateinit var before:HomeLayout
    private var still=false
    private var origin=""
    private var originalAnchor: String? = null

    @Before fun prepare() {
        assertTrue(android.os.Build.MODEL.contains("sdk"))
        store=LauncherStore(context)
        rule.waitUntil(15000){store.load().tiles.count{it.kind==TileKind.APP}>=2}
        originalAnchor=store.homeAnchor;before=store.load();still=store.still;origin=store.origin
    }
    @After fun restore(){if(::before.isInitialized){store.save(before);store.still=still;store.origin=origin;store.homeAnchor=originalAnchor}}

    private fun installedApps()=context.packageManager.queryIntentActivities(android.content.Intent(android.content.Intent.ACTION_MAIN).addCategory(android.content.Intent.CATEGORY_LAUNCHER),0)
        .filter{!it.activityInfo.packageName.startsWith("io.github.pattern_house_creative.rhythm.launcher")}
        .map{Tile(TileKind.APP,android.content.ComponentName(it.activityInfo.packageName,it.activityInfo.name).flattenToString())}.distinctBy{it.key}
    /** Synthetic previews (offline, so no web content loads) and apps: more than one page holds. */
    private fun crowded():HomeLayout {
        val apps=installedApps()
        val previews=(0 until 10).map{Tile(TileKind.PREVIEW,"synthetic-page-$it")}
        return HomeLayout(previews.take(2)+apps.take(4)+previews.drop(2)+apps.drop(4).take(8),apps.take(6))
    }
    private fun seed(layout:HomeLayout){store.homeAnchor=null;store.origin="";store.save(layout);store.still=true;rule.activityRule.scenario.recreate();rule.waitForIdle()}
    private fun waitPaged()=rule.waitUntil(5000){currentPage()?.startsWith("Home page 1 of ") == true}
    private fun bounds(tag:String)=rule.onNodeWithTag(tag).fetchSemanticsNode().boundsInRoot
    private fun shown(tag:String)=rule.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty()
    private fun currentPage()=rule.onNodeWithTag("home-grid").fetchSemanticsNode().config.getOrNull(SemanticsProperties.StateDescription)

    @Test fun bothStackIndicatorsStayBesideTheirFramesAndInsideTheGrid() {
        val stacks = listOf("one","two").map { Tile(TileKind.STACK, it, members = listOf("demo-a", "demo-b")) }
        seed(HomeLayout(stacks))
        val grid = bounds("home-grid")
        for (stack in stacks) {
            val preview = rule.onNodeWithTag("stack-preview:" + stack.key, true).fetchSemanticsNode().boundsInRoot
            val dots = rule.onNodeWithTag("stack-indicator:" + stack.key, true).fetchSemanticsNode().boundsInRoot
            assertTrue("Dots outside the card", dots.left >= preview.right - 1f)
            assertTrue("Dots within Home", dots.right <= grid.right)
            assertTrue(preview.width > dots.width * 5)
        }
    }

    @Test fun emptyHomePickerSearchesAndPlacesAnInstalledWidgetAcrossRestart() {
        Assume.assumeTrue(context.packageName.endsWith(".fixture"))
        val automation = InstrumentationRegistry.getInstrumentation().uiAutomation
        val manager = android.appwidget.AppWidgetManager.getInstance(context)
        val pm = context.packageManager
        val density = context.resources.displayMetrics.density
        val provider = manager.installedProviders.first { it.configure == null &&
            it.provider.packageName != context.packageName && widgetSpan(it, 84 * density, 76 * density, 4) != null }
        val appName = context.getSystemService(android.content.pm.LauncherApps::class.java)
            .getApplicationInfo(provider.provider.packageName, 0, provider.profile).loadLabel(pm).toString()
        fun bindPermission(verb: String) {
            android.os.ParcelFileDescriptor.AutoCloseInputStream(automation.executeShellCommand(
                "appwidget " + verb + "bind --package " + context.packageName + " --user 0")).use { it.readBytes() }
        }
        var id: Int? = null
        try {
            seed(HomeLayout(installedApps().take(2)))
            bindPermission("grant")
            rule.onNodeWithTag("home-grid").performTouchInput { longClick(center) }
            rule.onNodeWithText("Dashboard previews").assertExists()
            rule.onNodeWithText("Android widgets").performClick()
            rule.onNodeWithText("Search").performTextInput("missing-synthetic-widget")
            rule.onNodeWithText("No matching widgets").assertExists()
            rule.onNodeWithText("Search").performTextReplacement(appName)
            val tag = "widget-choice:" + provider.profile + ":" + provider.provider.flattenToString()
            rule.onNodeWithTag("widget-choices").performScrollToNode(hasTestTag(tag))
            rule.onNodeWithTag(tag).performClick()
            rule.waitUntil(10000) { store.load().tiles.any { it.kind == TileKind.WIDGET } }
            val tile = store.load().tiles.single { it.kind == TileKind.WIDGET }
            id = tile.target.toInt()
            assertEquals(provider.provider, manager.getAppWidgetInfo(id).provider)
            rule.activityRule.scenario.recreate()
            rule.onNodeWithTag("tile:" + tile.key).assertExists()
            assertEquals(tile, store.load().tiles.single { it.kind == TileKind.WIDGET })
        } finally {
            id?.let { android.appwidget.AppWidgetHost(context, 1081).deleteAppWidgetId(it) }
            bindPermission("revoke")
        }
    }

    @Test fun overflowGoesToAnotherPageWithNoVerticalScrollOrClipping() {
        val seeded=crowded();seed(seeded);waitPaged()
        val count = currentPage()!!.substringAfterLast(' ').toInt()
        val seen = mutableListOf<Tile>()
        assertEquals("Measurement must preserve the committed layout", seeded, store.load())
        val grid=rule.onNodeWithTag("home-grid").fetchSemanticsNode()
        assertNull("Home must not scroll vertically",grid.config.getOrNull(SemanticsActions.ScrollBy))
        assertEquals("Home page 1 of $count",currentPage())
        rule.onNodeWithTag("home-page-indicator").assertExists()
        val dock=bounds("home-dock");val insight=bounds("daily-insight")
        for (page in 0 until count) {
            val visible = seeded.tiles.filter { shown("tile:" + it.key) }
            assertTrue(visible.isNotEmpty())
            seen += visible
            visible.forEach { tile->
                val cell=bounds("tile:${tile.key}")
                assertTrue("${tile.key} lies inside Home",cell.top>=grid.boundsInRoot.top-.5f && cell.bottom<=grid.boundsInRoot.bottom+.5f)
                assertTrue("${tile.key} clears Daily Insight and the dock",cell.bottom<=insight.top && cell.bottom<=dock.top)
            }
            if (page < count - 1) assertTrue(rule.homePageAction("Next Home page"))
        }
        assertEquals("Every pin is exposed on exactly one page, in order", seeded.tiles, seen)
        assertEquals(seeded, store.load())
    }

    @Test fun swipesTurnPagesWithoutOpeningPreviewsAndUpStillOpensTheDrawer() {
        seed(crowded().fit(4));waitPaged()
        val paged=store.load()
        val first=paged.page(0).first{it.kind==TileKind.PREVIEW}
        val second=paged.page(1).first()
        // A swipe that starts on a preview turns the page and does not open it.
        val start=bounds("tile:${first.key}").center
        rule.onNodeWithTag("launcher-root").performTouchInput{swipe(start,start-Offset(width*.6f,0f),220)}
        rule.waitForIdle()
        rule.onNodeWithTag("full-household").assertDoesNotExist()
        assertEquals("Home page 2 of ${paged.pageCount}",currentPage())
        assertTrue(shown("tile:${second.key}"));assertFalse(shown("tile:${first.key}"))
        // Right returns to the earlier page.
        val grid=bounds("home-grid")
        rule.onNodeWithTag("launcher-root").performTouchInput{swipe(Offset(grid.left+40f,grid.center.y),Offset(grid.right-40f,grid.center.y),220)}
        rule.waitForIdle()
        assertEquals("Home page 1 of ${paged.pageCount}",currentPage())
        // A short sideways wobble stays on the page.
        rule.onNodeWithTag("launcher-root").performTouchInput{swipe(grid.center,grid.center-Offset(30f,0f),300)}
        rule.waitForIdle();assertEquals("Home page 1 of ${paged.pageCount}",currentPage())
        // No page before the first.
        rule.onNodeWithTag("launcher-root").performTouchInput{swipe(Offset(grid.left+40f,grid.center.y),Offset(grid.right-40f,grid.center.y),220)}
        rule.waitForIdle();assertEquals("Home page 1 of ${paged.pageCount}",currentPage())
        // Swipe up from the grid still opens the drawer.
        rule.onNodeWithTag("launcher-root").performTouchInput{swipe(grid.center,grid.center-Offset(0f,500f),220)}
        rule.waitUntil(3000){shown("search-input")}
        assertEquals(paged,store.load())
    }

    @Test fun swipingPastLastPageOpensCategoriesAndBackLeavesSwipeUpPreferenceIntact() {
        val pins = installedApps().take(3)
        val layout = HomeLayout(pins, breaks = listOf(2))
        val groupedBefore = store.categories
        try {
            store.categories = false
            seed(layout)
            val grid = bounds("home-grid")
            fun swipeLeft() = rule.onNodeWithTag("launcher-root").performTouchInput {
                swipe(Offset(grid.right - 40f, grid.center.y), Offset(grid.left + 40f, grid.center.y), 220)
            }
            swipeLeft()
            assertEquals("Home page 2 of 2", currentPage())
            swipeLeft()
            rule.onNodeWithText("App library").assertIsDisplayed()
            rule.onNodeWithText("Manage categories").assertExists()
            assertFalse(store.categories)
            rule.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
            assertEquals("Home page 2 of 2", currentPage())
            val actions = rule.onNodeWithTag("home-grid").fetchSemanticsNode().config[androidx.compose.ui.semantics.SemanticsActions.CustomActions]
            rule.runOnIdle { assertTrue(actions.single { it.label == "Open app library" }.action()) }
            rule.onNodeWithText("App library").assertIsDisplayed()
            rule.onNodeWithTag("drawer-handle").performClick()
            rule.onNodeWithTag("swipe-search").performClick()
            rule.onNodeWithText("App library").assertDoesNotExist()
            rule.onNodeWithTag("search-input").assertExists()
            assertEquals(layout, store.load())
        } finally { store.categories = groupedBefore }
    }

    @Test fun stackGesturesKeepTheSelectedDashboardAndLibraryUsesCategoryOverrides() {
        val apps = installedApps().take(6)
        assertTrue(apps.size >= 5)
        val priorOverrides = store.overrides
        val stack = Tile(TileKind.STACK, "test-stack", members = listOf("garden", "library", "studio")).withRotation(true)
        try {
            val small = apps.last()
            val overflow = apps.dropLast(1)
            store.overrides = overflow.associate { it.target to "Test apps" } + (small.target to "One app")
            seed(HomeLayout(listOf(apps.first(), stack), apps.take(3), listOf(1)))
            assertTrue(rule.homePageAction("Next Home page"))
            val card = rule.onNodeWithTag("tile:" + stack.key)
            card.performTouchInput { swipeUp() }
            rule.waitUntil { store.load().tiles.last().position == 1 }
            card.performTouchInput { swipeDown() }
            rule.waitUntil { store.load().tiles.last().position == 0 }
            card.performTouchInput { swipeUp() }
            val chosen = store.load().tiles.last()
            assertTrue(chosen.rotate)
            assertEquals(chosen, decodeLayout(encodeLayout(store.load()), strict = true).tiles.last())
            card.performTouchInput { swipeRight(durationMillis = 110) }
            assertEquals("Home page 1 of 2", currentPage())
            assertTrue(rule.homePageAction("Next Home page"))
            card.performTouchInput { swipeLeft(durationMillis = 110) }
            rule.onNodeWithText("App library").assertIsDisplayed()
            val grid = rule.onNodeWithTag("library-grid")
            grid.performScrollToNode(hasTestTag("category-title:category:One app"))
            rule.onNodeWithTag("expand:category:One app").assertDoesNotExist()
            rule.onNodeWithTag("featured:category:One app:" + small.key).assertHasClickAction()
            rule.onNodeWithTag("category-title:category:One app").performClick()
            rule.onNodeWithTag("tile:" + small.key).assertIsDisplayed()
            rule.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
            grid.performScrollToNode(hasTestTag("expand:category:Test apps"))
            rule.onNodeWithTag("expand:category:Test apps").performClick()
            rule.onNodeWithTag("alphabet-index").assertDoesNotExist()
            overflow.forEach { rule.onNodeWithTag("category-members").performScrollToNode(hasTestTag("tile:" + it.key)) }
            rule.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
            grid.assertIsDisplayed()
            rule.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
            assertEquals("Home page 2 of 2", currentPage())
            rule.activityRule.scenario.recreate()
            assertEquals(chosen, store.load().tiles.last())
        } finally { store.overrides = priorOverrides }
    }

    @Test fun pagesSurviveRelaunchAndAnOldSingleListUpgrades() {
        val seeded=crowded()
        store.homeAnchor=null
        // Saved as by an earlier build: one list, no pages.
        context.getSharedPreferences("phone-home-v1",android.content.Context.MODE_PRIVATE).edit().putString("layout",
            org.json.JSONObject().put("tiles",org.json.JSONArray().apply{seeded.tiles.forEach{put(org.json.JSONObject().put("kind",it.kind.name).put("target",it.target))}})
                .put("dock",org.json.JSONArray().apply{seeded.dock.forEach{put(org.json.JSONObject().put("kind",it.kind.name).put("target",it.target))}}).toString()).commit()
        store.origin="";store.still=true;rule.activityRule.scenario.recreate();rule.waitForIdle();waitPaged()
        val upgraded=store.load()
        assertEquals(seeded.tiles,upgraded.tiles);assertEquals(seeded.dock,upgraded.dock)
        // Move a pin to the next page through its accessible action; the arrangement survives a relaunch.
        val moved=upgraded.page(0).first{it.kind==TileKind.APP}
        val action=rule.onNodeWithTag("tile:${moved.key}").fetchSemanticsNode().config[SemanticsActions.CustomActions].first{it.label=="Move to next page"}
        rule.runOnIdle{assertTrue(action.action())}
        rule.waitForIdle()
        val arranged=store.load()
        assertEquals(1,arranged.pageOf(moved.key))
        assertEquals("Home follows the moved pin","Home page 2 of ${arranged.pageCount}",currentPage())
        rule.activityRule.scenario.recreate();rule.waitForIdle()
        assertEquals("Home page 2 of ${arranged.pageCount}",currentPage())
        assertEquals(arranged,store.load())
        assertEquals(arranged.pageLists(),LauncherStore(context).load().pageLists())
    }

    @Test fun smartSelectionAndPageSurviveActivityRecreationAndBackupOmitsChoices() {
        val stack = Tile(TileKind.STACK, "qa", members = listOf("one", "two"), smart = SmartRotation())
        seed(HomeLayout(installedApps().take(2) + stack, breaks = listOf(2)))
        assertTrue(rule.homePageAction("Next Home page"))
        val actions = rule.onNodeWithTag("tile:" + stack.key).fetchSemanticsNode().config[SemanticsActions.CustomActions]
        rule.runOnIdle { assertTrue(actions.first { it.label == "Next dashboard" }.action()) }
        rule.waitForIdle()
        val saved = store.load().tiles.last()
        assertEquals("two", saved.currentMember)
        assertEquals(1, saved.smart!!.choices.size)
        rule.activityRule.scenario.recreate();rule.waitForIdle()
        assertEquals("Home page 2 of 2", currentPage())
        assertEquals(saved, store.load().tiles.last())
        val restored = parseBackup(store.exportHome()).profiles.getValue(store.activeProfile).tiles.last()
        assertEquals(saved.copy(smart = SmartRotation()), restored)
    }

    @Test fun aHeldTileAtTheEdgeMovesToTheNextPage() {
        seed(crowded().fit(4));waitPaged()
        val paged=store.load()
        val tile=paged.page(0).first{it.kind==TileKind.APP}
        val source=bounds("tile:${tile.key}").center
        val grid=bounds("home-grid")
        val root=rule.onNodeWithTag("launcher-root")
        root.performTouchInput{down(source);advanceEventTime(700);moveTo(source+Offset(0f,40f))}
        rule.waitForIdle();rule.onNodeWithTag("drag-lifted").assertExists()
        root.performTouchInput{moveTo(Offset(grid.right-6f,grid.center.y))}
        val expectedPage = "Home page 2 of ${paged.pageCount + 1}"
        var observedPage: String? = null
        try {
            rule.waitUntil(6000) {
                observedPage = currentPage()
                observedPage == expectedPage
            }
        } catch (e: androidx.compose.ui.test.ComposeTimeoutException) {
            throw AssertionError("Expected $expectedPage during edge drag, last observed $observedPage", e)
        }
        root.performTouchInput{moveTo(grid.center)}
        rule.waitForIdle()
        root.performTouchInput{up()}
        rule.waitForIdle()
        val after=store.load()
        assertEquals(1,after.pageOf(tile.key))
        assertEquals(paged.tiles.toSet(),after.tiles.toSet());assertEquals(paged.dock,after.dock)
    }
}
