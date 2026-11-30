package io.github.pattern_house_creative.rhythm.launcher

import android.appwidget.AppWidgetHost
import android.appwidget.AppWidgetHostView
import android.appwidget.AppWidgetManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.graphics.Rect
import android.os.Build
import android.os.ParcelFileDescriptor
import android.os.SystemClock
import android.util.SizeF
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.widget.TextView
import androidx.activity.compose.setContent
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.size
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.*
import org.junit.Assert.*
import org.junit.rules.TestName

class ResponsiveWidgetTest {
    @get:Rule val rule = createAndroidComposeRule<MainActivity>()
    @get:Rule val testName = TestName()
    private val instrumentation get() = InstrumentationRegistry.getInstrumentation()
    private val context get() = instrumentation.targetContext
    private val manager get() = AppWidgetManager.getInstance(context)
    private val density get() = context.resources.displayMetrics.density
    private lateinit var host: AppWidgetHost
    private lateinit var pin: Tile
    private var id = -1

    @Before fun bind() {
        Assume.assumeTrue(context.packageName.endsWith(".fixture") && Build.VERSION.SDK_INT >= 31)
        val provider = if (testName.methodName == "installedChatGptProviderRespondsToBothDimensions") {
            Assume.assumeTrue(InstrumentationRegistry.getArguments().getString("installedChatWidget") == "true")
            manager.installedProviders.single { it.provider.packageName == "com.openai.chatgpt" }.provider
        } else ComponentName(context.packageName, "io.github.pattern_house_creative.rhythm.launcher.ResponsiveActionsProvider")
        host = AppWidgetHost(context, 1081)
        fun permission(verb: String) {
            ParcelFileDescriptor.AutoCloseInputStream(instrumentation.uiAutomation.executeShellCommand(
                "appwidget " + verb + "bind --package " + context.packageName + " --user 0")).use { it.readBytes() }
        }
        id = host.allocateAppWidgetId()
        permission("grant")
        try { assertTrue(manager.bindAppWidgetIdIfAllowed(id, provider)) } finally { permission("revoke") }
        pin = Tile(TileKind.WIDGET, id.toString(), "Responsive actions", width = 4, height = 1)
    }

    @After fun dispose() {
        if (id >= 0) {
            host.deleteAppWidgetId(id)
            context.getSharedPreferences("fixture-widget-actions", Context.MODE_PRIVATE).edit().remove(id.toString()).commit()
        }
    }

    private fun descendants(view: View): List<View> = listOf(view) + if (view is ViewGroup)
        (0 until view.childCount).flatMap { descendants(view.getChildAt(it)) } else emptyList()

    private fun hostView() = descendants(rule.activity.window.decorView).filterIsInstance<AppWidgetHostView>()
        .firstOrNull { it.appWidgetId == id }

    private fun visibleActions(view: AppWidgetHostView) = descendants(view).filterIsInstance<TextView>().filter { it.isShown }

    private fun checkLayout(width: Float? = null, height: Float? = null, wide: Boolean) {
        val labels = if (wide) listOf("Type", "Voice", "Camera", "Files") else listOf("Voice")
        try { rule.waitUntil(10000) { rule.runOnUiThread {
            hostView()?.let { view ->
                val w = (view.width - view.paddingLeft - view.paddingRight) / density
                val h = (view.height - view.paddingTop - view.paddingBottom) / density
                val options = manager.getAppWidgetOptions(id)
                val dimensionsMatch = kotlin.math.abs(options.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_WIDTH) - w) <= 1 &&
                    kotlin.math.abs(options.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_HEIGHT) - h) <= 1
                dimensionsMatch && (width == null || kotlin.math.abs(width - view.width / density) < 1) &&
                    (height == null || kotlin.math.abs(height - view.height / density) < 1) &&
                    visibleActions(view).map { it.text.toString() } == labels
            } ?: false
        } } } catch (failure: androidx.compose.ui.test.ComposeTimeoutException) {
            val measured = rule.runOnUiThread { hostView()?.let { view ->
                val options = manager.getAppWidgetOptions(id)
                "outer=" + view.width / density + "x" + view.height / density + " reported=" +
                    options.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_WIDTH) + "x" +
                    options.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_HEIGHT) + " actions=" +
                    visibleActions(view).map { it.text.toString() }
            } }
            throw AssertionError("Responsive provider timed out: " + measured, failure)
        }
        rule.runOnUiThread {
            val view = requireNotNull(hostView())
            val options = manager.getAppWidgetOptions(id)
            android.util.Log.i("WidgetGeometryQA", "outer=" + view.width / density + "x" + view.height / density +
                " content=" + options.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_WIDTH) + "x" +
                options.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_HEIGHT) + " actions=" + labels.size)
            if (wide) visibleActions(view).forEach { action ->
                val box = Rect()
                assertTrue(action.getGlobalVisibleRect(box))
                assertEquals(action.height, box.height())
                assertEquals(action.width, box.width())
            }
        }
    }

    @Test fun widthAndHeightIndependentlyChooseTheActionLayoutOnOneBinding() {
        val size = mutableStateOf(320 to 80)
        try {
            rule.activityRule.scenario.onActivity { activity -> activity.setContent {
                Box { CompositionLocalProvider(LocalWidgetHost provides host) {
                    WidgetContent(pin, Modifier.size(size.value.first.dp, size.value.second.dp)) {}
                } }
            } }
            rule.waitForIdle()
            host.startListening()
            checkLayout(320f, 80f, true)
            rule.runOnIdle { size.value = 320 to 68 }
            checkLayout(320f, 68f, false)
            rule.runOnIdle { size.value = 160 to 80 }
            checkLayout(160f, 80f, false)
            rule.runOnIdle { size.value = 320 to 80 }
            checkLayout(320f, 80f, true)
            @Suppress("DEPRECATION")
            val sizes = manager.getAppWidgetOptions(id).getParcelableArrayList<SizeF>(AppWidgetManager.OPTION_APPWIDGET_SIZES)
            val contentSize = rule.runOnUiThread { requireNotNull(hostView()).let { view ->
                SizeF((view.width - view.paddingLeft - view.paddingRight) / density,
                    (view.height - view.paddingTop - view.paddingBottom) / density)
            } }
            assertEquals(listOf(contentSize), sizes)
        } finally { host.stopListening() }
    }

    @Test fun populatedHomeRetainsThePinAndAllFourTappableActions() {
        val store = LauncherStore(context)
        val previous = store.load()
        val originalOrigin = store.origin
        val anchor = store.homeAnchor
        val still = store.still
        val previews = (1..4).map { Tile(TileKind.PREVIEW, "widget-geometry-$it", "Synthetic preview $it") }
        val apps = context.packageManager.queryIntentActivities(Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER), 0)
            .map { Tile(TileKind.APP, ComponentName(it.activityInfo.packageName, it.activityInfo.name).flattenToString()) }
            .distinctBy { it.key }.take(12)
        try {
            store.origin = ""; store.still = true; store.homeAnchor = pin.key
            val firstPage = listOf(pin) + previews + apps
            val overflow = Tile(TileKind.PREVIEW, "widget-geometry-overflow", "Synthetic overflow")
            store.save(HomeLayout(firstPage + overflow, previous.dock, breaks = listOf(firstPage.size)))
            rule.activityRule.scenario.recreate()
            rule.waitUntil(10000) { rule.runOnUiThread { hostView()?.height?.let { it > 0 } == true } }
            val grid = rule.onNodeWithTag("home-grid").fetchSemanticsNode().boundsInRoot
            val last = apps.mapNotNull { app -> rule.onAllNodesWithTag("tile:" + app.key).fetchSemanticsNodes()
                .firstOrNull()?.boundsInRoot?.bottom }.maxOrNull()
            val dots = rule.onAllNodesWithTag("home-page-indicator").fetchSemanticsNodes().firstOrNull()?.boundsInRoot
            val insight = rule.onNodeWithTag("daily-insight").fetchSemanticsNode().boundsInRoot
            val lastLabel = apps.flatMap { app -> rule.onAllNodes(hasAnyAncestor(hasTestTag("tile:" + app.key)) and
                SemanticsMatcher.keyIsDefined(SemanticsProperties.Text), useUnmergedTree = true).fetchSemanticsNodes() }
                .maxOfOrNull { it.boundsInRoot.bottom }
            assertNotNull("The deliberately separate overflow page has an indicator", dots)
            assertTrue(requireNotNull(dots).bottom <= insight.top + 1)
            if (last != null) assertTrue(last <= dots.top + 1)
            val measured = rule.runOnUiThread { requireNotNull(hostView()).let {
                "widget=" + it.width / density + "x" + it.height / density +
                    " padding=" + it.paddingTop / density + "+" + it.paddingBottom / density
            } }
            android.util.Log.i("WidgetGeometryQA", measured + " gridHeight=" + grid.height / density +
                " lastAppBottom=" + last?.div(density) + " lastLabelBottom=" + lastLabel?.div(density) +
                " dotsTop=" + dots.top / density + " insightTop=" + insight.top / density)
            checkLayout(wide = true)
            rule.activityRule.scenario.recreate()
            checkLayout(wide = true)
            assertEquals(pin, store.load().tiles.single { it.kind == TileKind.WIDGET })
            val actions = rule.runOnUiThread { visibleActions(requireNotNull(hostView())).associate { v ->
                v.text.toString() to Rect().also { assertTrue(v.getGlobalVisibleRect(it)) }
            } }
            val prefs = context.getSharedPreferences("fixture-widget-actions", Context.MODE_PRIVATE)
            for ((action, box) in actions) {
                val now = SystemClock.uptimeMillis()
                for (event in listOf(MotionEvent.ACTION_DOWN, MotionEvent.ACTION_UP)) {
                    val tap = MotionEvent.obtain(now, SystemClock.uptimeMillis(), event, box.exactCenterX(), box.exactCenterY(), 0)
                    try { instrumentation.sendPointerSync(tap) } finally { tap.recycle() }
                }
                rule.waitUntil(3000) { prefs.getString(id.toString(), "") == action }
            }
        } finally {
            store.save(previous); store.origin = originalOrigin; store.still = still; store.homeAnchor = anchor
        }
    }

    /** Opt in on an emulator with the official Play provider. Inspect its controls without opening a personal chat. */
    @Test fun installedChatGptProviderRespondsToBothDimensions() {
        val size = mutableStateOf(380 to 80)
        rule.activityRule.scenario.onActivity { activity -> activity.setContent {
            Box { CompositionLocalProvider(LocalWidgetHost provides host) {
                WidgetContent(pin, Modifier.size(size.value.first.dp, size.value.second.dp)) {}
            } }
        } }
        rule.waitForIdle()
        host.startListening()
        try {
            val expected = setOf("Message ChatGPT…", "Take a photo", "Choose a photo", "Start dictation")
            fun measure(width: Int, height: Int): Set<String> {
                rule.runOnIdle { size.value = width to height }
                rule.waitUntil(8000) { rule.runOnUiThread { hostView()?.let {
                    kotlin.math.abs(it.width / density - width) < 1 && kotlin.math.abs(it.height / density - height) < 1
                } == true } }
                rule.waitUntil(12000) { rule.runOnUiThread { hostView()?.let { view ->
                    descendants(view).any { it.isShown && !it.contentDescription.isNullOrEmpty() }
                } == true } }
                // Glance updates its RemoteViews asynchronously after the options broadcast.
                SystemClock.sleep(1000)
                return rule.runOnUiThread {
                    val view = requireNotNull(hostView())
                    val controls = descendants(view).filter { it.isShown && it.contentDescription?.toString() in expected }
                    if (width == 380 && height == 80) controls.forEach {
                        val bounds = Rect()
                        assertTrue(it.getGlobalVisibleRect(bounds))
                        assertEquals(it.height, bounds.height())
                        assertEquals(it.width, bounds.width())
                    }
                    val labels = controls.map { it.contentDescription.toString() }.toSet()
                    android.util.Log.i("WidgetGeometryQA", "ChatGPT outer=" + width + "x" + height +
                        " controls=" + labels.size + " labels=" + labels)
                    labels
                }
            }
            val short = measure(380, 72)
            val narrow = measure(160, 80)
            val restored = measure(380, 80)
            assertEquals(expected, restored)
            assertTrue(short.size < restored.size && narrow.size < restored.size)
        } finally { host.stopListening() }
    }
}
