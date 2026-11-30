package io.github.pattern_house_creative.rhythm.launcher

import android.appwidget.AppWidgetHost
import android.appwidget.AppWidgetManager
import android.content.Context
import android.content.ContextWrapper
import android.content.SharedPreferences
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.*
import org.junit.Test

class HomeFeatureTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val context = instrumentation.targetContext
    private fun isolated(): Context = object : ContextWrapper(context) {
        val testId = java.util.UUID.randomUUID().toString()
        override fun getSharedPreferences(name: String, mode: Int): SharedPreferences =
            baseContext.getSharedPreferences(testId + name, mode)
    }
    @Test fun legacyPinsProfilesAndStacksRoundTripWithoutConnectionOrDraftContent() {
        val phone = isolated()
        val prefs = phone.getSharedPreferences("phone-home-v1", Context.MODE_PRIVATE)
        prefs.edit().putString("layout", """{"tiles":[{"kind":"APP","target":"garden/.Main"}],"dock":[]}""").commit()
        val store = LauncherStore(phone)
        val app = store.load().tiles.single()
        val workCopy = app.copy(target = "profile-12:garden/.Main")
        val stack = Tile(TileKind.STACK, "fixture", members = listOf("one","two"), actionMembers = setOf("one")).cycle(1)
        val grouped = HomeLayout(listOf(app, workCopy, stack), listOf(workCopy)).group(app, workCopy, "folder")
        assertEquals(listOf(workCopy.target, app.target), grouped.tiles.first().members)
        store.origin = "https://example.invalid"
        CaptureStore(phone, store.origin).save(CaptureDraft("Synthetic unsent draft"))
        store.save(grouped)
        store.switchProfile("Work", HomeLayout(listOf(stack)))
        store.doubleTap = "Search"
        val exported = store.exportHome()
        assertFalse(exported.contains(store.origin))
        assertFalse(exported.contains("Synthetic unsent draft"))
        val restored = LauncherStore(isolated())
        val staged = parseBackup(exported)
        assertFalse(restored.initialized)
        restored.restore(staged)
        assertEquals("Work", restored.activeProfile)
        assertEquals("two", restored.load().tiles.single().currentMember)
        assertEquals(grouped, restored.profiles()[DEFAULT_PROFILE])
        assertEquals("Search", restored.doubleTap)
        restored.switchProfile(DEFAULT_PROFILE, restored.profiles().getValue(DEFAULT_PROFILE))
        assertEquals(grouped, restored.load())
        restored.forgetHouseholdPins()
        assertEquals(listOf(TileKind.FOLDER), restored.load().tiles.map { it.kind })
        assertTrue(restored.profiles().getValue("Work").tiles.isEmpty())
        val broken = org.json.JSONObject(exported).put("version", 99)
        assertTrue(runCatching { parseBackup(broken.toString()) }.isFailure)
        assertEquals(grouped.tiles.first(), restored.load().tiles.single())
    }

    @Test fun copiedProfilesStartWithIndependentLearningAndHomePage() {
        val store = LauncherStore(isolated())
        val trained = Tile(TileKind.STACK, "stack", members = listOf("one", "two"),
            smart = SmartRotation(locked = true)).cycle(1)
        val layout = HomeLayout(listOf(trained))
        store.save(layout)
        store.homeAnchor = trained.key
        store.switchProfile("Second", layout)
        assertNull(store.homeAnchor)
        assertEquals(trained.copy(smart = SmartRotation(locked = true)), store.load().tiles.single())
        store.homeAnchor = "another-page"
        store.renameProfile("Renamed")
        assertEquals("another-page", store.homeAnchor)
        store.switchProfile(DEFAULT_PROFILE, store.profiles().getValue(DEFAULT_PROFILE))
        assertEquals(trained.key, store.homeAnchor)
        assertEquals(trained, store.load().tiles.single())
    }

    @Test fun installedProviderBindsSizesPersistsAndUnbindsIndependentlyOfRhythm() {
        org.junit.Assume.assumeTrue(context.packageName.endsWith(".fixture"))
        val automation = instrumentation.uiAutomation
        val userId = android.os.ParcelFileDescriptor.AutoCloseInputStream(automation.executeShellCommand("am get-current-user")).bufferedReader().use { it.readText().trim().toInt() }
        fun binding(verb: String) {
            android.os.ParcelFileDescriptor.AutoCloseInputStream(automation.executeShellCommand(
                "appwidget " + verb + "bind --package " + context.packageName + " --user " + userId)).use { it.readBytes() }
        }
        binding("grant")
        val manager = AppWidgetManager.getInstance(context)
        val host = AppWidgetHost(context, 3415)
        val id = host.allocateAppWidgetId()
        val phone = isolated()
        try {
            val width = 100 * context.resources.displayMetrics.density
            val height = 80 * context.resources.displayMetrics.density
            val provider = manager.installedProviders.first { it.provider.packageName != context.packageName &&
                widgetSpan(it, width, height, 4) != null }
            val size = widgetSpan(provider, width, height, 4)!!
            assertTrue("Test emulator must permit this test package to bind widgets",
                manager.bindAppWidgetIdIfAllowed(id, provider.provider))
            instrumentation.runOnMainSync {
                val view = host.createView(context, id, manager.getAppWidgetInfo(id))
                assertEquals(provider.provider, view.appWidgetInfo.provider)
            }
            val app = Tile(TileKind.APP, "garden/.Main")
            val widget = Tile(TileKind.WIDGET, id.toString(), "Widget", width = size.width, height = size.height)
            val store = LauncherStore(phone)
            val page = HomeLayout(listOf(app)).add(widget, 4)
            store.save(page)
            assertEquals(page, LauncherStore(phone).load())
            assertTrue(packHomeCells(page.tiles).first { it.tile == widget }.rows == size.height)
            assertTrue(page.moveToPage(widget.key, page.pageCount, 4).tiles.contains(app))
            assertFalse(parseBackup(store.exportHome()).profiles.getValue(DEFAULT_PROFILE).tiles.last().target == id.toString())
            store.retireWidgets(setOf(id), host)
            store.save(page.removeHome(widget.key))
            store.retireWidgets(emptySet(), host)
            assertNull(manager.getAppWidgetInfo(id))
            assertEquals(listOf(app), store.load().tiles)
        } finally { host.deleteHost(); binding("revoke") }
    }
}
