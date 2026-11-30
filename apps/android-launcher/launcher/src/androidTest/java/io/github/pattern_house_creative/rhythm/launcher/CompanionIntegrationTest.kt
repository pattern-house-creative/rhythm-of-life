package io.github.pattern_house_creative.rhythm.launcher

import android.graphics.Bitmap
import android.view.View
import android.view.ViewGroup
import android.view.WindowManager
import android.webkit.WebView
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.runBlocking
import org.junit.*
import org.junit.Assert.*
import java.net.ConnectException
import java.net.URL
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicReference

// These tests require a separately installed .fixture variant, loopback HTTPS
// server, and its exact test CA. No SSL error handler is ever allowed to proceed.
class CompanionIntegrationTest {
    @get:Rule val rule = createAndroidComposeRule<MainActivity>()
    private val fixturePort = InstrumentationRegistry.getArguments().getString("fixturePort", "9443").toInt()
    private val fixtureHost = if (InstrumentationRegistry.getArguments().getString("fixtureLoopback") == "true") "127.0.0.1" else "10.0.2.2"
    private val origin = "https://$fixtureHost:$fixturePort"
    private val star = "second-brain:fixture:note-0"
    private val board = "00000000-0000-4000-8000-000000000001"
    private lateinit var store: LauncherStore
    private lateinit var previous: HomeLayout
    private var previousAnchor: String? = null
    private var active = false
    @Before fun start() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        Assume.assumeTrue(context.packageName.endsWith(".fixture"))
        assertTrue(android.os.Build.FINGERPRINT.contains("generic") || android.os.Build.MODEL.contains("sdk"))
        store = LauncherStore(context)
        assertTrue(store.origin.isEmpty())
        rule.waitUntil(10000) { store.load().tiles.size >= 4 }
        previous = store.load(); active = true
        previousAnchor = store.homeAnchor
        store.homeAnchor = null
        control("normal")
        store.origin = origin
        store.save(previous.copy(tiles = previous.tiles.take(4) + listOf(Tile(TileKind.PREVIEW,board),
            Tile(TileKind.PREVIEW,"00000000-0000-4000-8000-000000000002"), Tile(TileKind.STAR,star))))
        onMain { it.recreate() }
        rule.waitUntil(15000) { rule.onAllNodesWithTag("tile:DASHBOARD:$board").fetchSemanticsNodes().isNotEmpty() }
    }
    @After fun finish() {
        if (!active) return
        try { control("normal") } finally {
            // No reader waits in Recents for the next test.
            ReaderActivity.closeAll(InstrumentationRegistry.getInstrumentation().targetContext)
            rule.waitUntil(10000) { readerTasks().isEmpty() }
            store.origin = ""; store.still=false; store.save(previous); store.homeAnchor = previousAnchor
            onMain { assertTrue(it.window.attributes.flags and WindowManager.LayoutParams.FLAG_SECURE == 0) }
        }
    }
    // The launcher activity in front: Home, or the dashboard reader, which runs in a task of its own.
    private fun front(): androidx.activity.ComponentActivity {
        val deadline = android.os.SystemClock.uptimeMillis() + 10000
        while (true) {
            var shown = emptyList<android.app.Activity>()
            InstrumentationRegistry.getInstrumentation().runOnMainSync {
                shown = androidx.test.runner.lifecycle.ActivityLifecycleMonitorRegistry.getInstance()
                    .getActivitiesInStage(androidx.test.runner.lifecycle.Stage.RESUMED).filter { it is MainActivity || it is ReaderActivity }
            }
            (shown.singleOrNull() as? androidx.activity.ComponentActivity)?.let { return it }
            assertTrue("No launcher activity in front", android.os.SystemClock.uptimeMillis() < deadline)
            Thread.sleep(50)
        }
    }
    private fun onMain(action: (androidx.activity.ComponentActivity) -> Unit) {
        // ActivityScenario waits for Android's message queue to become entirely
        // idle, which an animating web reader need not do. Post directly instead.
        val activity = front()
        InstrumentationRegistry.getInstrumentation().runOnMainSync { action(activity) }
    }
    private fun readerTasks() = InstrumentationRegistry.getInstrumentation().targetContext
        .getSystemService(android.app.ActivityManager::class.java).appTasks.filter {
            runCatching { it.taskInfo.baseIntent.component?.className == ReaderActivity::class.java.name }.getOrDefault(false)
        }
    // What Home and the Home gesture deliver: the reader waits in Recents.
    private fun home() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        context.startActivity(android.content.Intent(context, MainActivity::class.java).setAction(android.content.Intent.ACTION_MAIN)
            .addCategory(android.content.Intent.CATEGORY_HOME).addFlags(android.content.Intent.FLAG_ACTIVITY_NEW_TASK))
        rule.waitUntil(10000) { front() is MainActivity }
    }
    // What Recents and quick-switch do: bring the reader's own task back.
    private fun fromRecents() {
        readerTasks().single().moveToFront()
        rule.waitUntil(10000) { front() is ReaderActivity }
    }
    private fun control(mode: String) {
        // Another fixture mode is another household state: nothing the launcher read before it answers after it.
        HouseholdClient.forget()
        // The emulator's loopback route can take a moment to return after radio changes.
        val url = URL("$origin/__fixture/control?mode=$mode")
        val deadline = android.os.SystemClock.uptimeMillis() + 10000
        while (true) {
            val connection = url.openConnection()
            connection.connectTimeout = 3000
            connection.readTimeout = 3000
            try {
                connection.getInputStream().use { it.readBytes() }
                return
            } catch (e: ConnectException) {
                if (android.os.SystemClock.uptimeMillis() >= deadline) throw e
                Thread.sleep(250)
            }
        }
    }
    private fun webViews(view: View): List<WebView> = when (view) {
        is WebView -> listOf(view)
        is ViewGroup -> (0 until view.childCount).flatMap { webViews(view.getChildAt(it)) }
        else -> emptyList()
    }
    private fun pageText(): String {
        val answer = AtomicReference("")
        onMain { a ->
            webViews(a.window.decorView).lastOrNull()?.evaluateJavascript("document.body.innerText") { answer.set(it.orEmpty()) }
        }
        Thread.sleep(80)
        return answer.get()
    }
    private fun waitText(text: String) {
        // Web readers animate independently of Compose's test clock. Do not ask
        // Compose to advance until this continuously drawing AndroidView is idle.
        rule.mainClock.autoAdvance = false
        val deadline = android.os.SystemClock.uptimeMillis() + 25000
        while (android.os.SystemClock.uptimeMillis() < deadline) {
            rule.mainClock.advanceTimeBy(100)
            if (pageText().contains(text)) { Thread.sleep(500); rule.mainClock.advanceTimeBy(100); return }
            Thread.sleep(100)
        }
        capture("reader-failure")
        fail("Reader did not show: $text; synthetic page: "+pageText().take(1600))
    }
    private fun back() {
        val shown = front()
        InstrumentationRegistry.getInstrumentation().runOnMainSync { shown.onBackPressedDispatcher.onBackPressed() }
        rule.mainClock.autoAdvance = true
        // Back closes the reader and takes it out of Recents; Home comes back.
        if (shown is ReaderActivity) rule.waitUntil(10000) { shown.isDestroyed && readerTasks().isEmpty() }
        rule.waitForIdle()
    }
    private fun waitPreviewText(text: String) {
        rule.mainClock.autoAdvance=false
        val deadline=android.os.SystemClock.uptimeMillis()+25000
        while(android.os.SystemClock.uptimeMillis()<deadline) {
            val answers=java.util.concurrent.ConcurrentLinkedQueue<String>()
            onMain { a -> webViews(a.window.decorView).forEach { v -> v.evaluateJavascript("document.body.innerText") { answers.add(it.orEmpty()) } } }
            Thread.sleep(100);rule.mainClock.advanceTimeBy(100)
            if(answers.any{it.contains(text)})return
        }
        fail("Preview did not show: $text")
    }
    private fun postFixture(path:String, body:String="{}"):String {
        val c=URL("$origin$path").openConnection() as java.net.HttpURLConnection
        c.requestMethod="POST";c.doOutput=true;c.connectTimeout=3000;c.readTimeout=3000
        c.setRequestProperty("Content-Type","application/json")
        c.outputStream.use{it.write(body.toByteArray())}
        return c.inputStream.use{String(it.readBytes())}
    }
    @Test fun builtinGlucosePickerReadsStatesAndOpensTheBuiltinPanelWithoutChangingOtherPins() {
        val before=store.load();val key="DASHBOARD:$BUILTIN_GLUCOSE"
        assertTrue(before.tiles.none { it.target==BUILTIN_GLUCOSE })
        assertEquals(listOf(BUILTIN_GLUCOSE),runBlocking{HouseholdClient(origin).load()}.builtins.map{it.id})
        assertTrue(runBlocking{HouseholdClient(origin).load()}.dashboards.none{it.id==BUILTIN_GLUCOSE})
        control("glucose-fresh");onMain{it.recreate()};rule.mainClock.autoAdvance=true
        rule.onNodeWithTag("swipe-search").performClick()
            rule.onNodeWithTag("add-preview").performClick()
        rule.waitUntil(15000){rule.onAllNodesWithTag("preview-choice:$BUILTIN_GLUCOSE").fetchSemanticsNodes().isNotEmpty()}
        rule.onNodeWithText("Glucose \u00b7 built-in").assertExists()
        rule.onNodeWithTag("preview-choice:$BUILTIN_GLUCOSE").performClick()
        val pinned=store.load();assertEquals(before.tiles,pinned.tiles.filterNot{it.target==BUILTIN_GLUCOSE});assertEquals(before.dock,pinned.dock)
        waitPreviewText("123");waitPreviewText("mg/dL");waitPreviewText("2 min ago");capture("glucose-fresh")
        repeat(3) {
            rule.mainClock.autoAdvance=true;rule.onNodeWithTag("tile:$key").performClick()
            waitText("HEALTH / GLUCOSE");assertReaderViewport()
            val fullWidth=AtomicReference("false")
            onMain { a -> webViews(a.window.decorView).last().evaluateJavascript("Boolean(document.querySelector('.detail-glucose .detail-panel')?.getBoundingClientRect().width >= innerWidth - 2)") { fullWidth.set(it) } }
            Thread.sleep(100);assertEquals("true",fullWidth.get())
            if(it==0)capture("glucose-detail")
            back();waitPreviewText("123")
        }
        for((mode,expected) in listOf("glucose-stale" to "Stale reading","glucose-mmol" to "mmol/L","glucose-missing" to "No reading","glucose-error" to "Glucose unavailable")) {
            control(mode);onMain{it.recreate()};waitPreviewText(expected);capture(mode)
            assertEquals(pinned,store.load())
        }
        // An unreachable household and a refused one are told apart on Home's status line.
        for((mode,status) in listOf("offline" to "Household unavailable · you can still open apps","denied" to "Household access denied")) {
            control(mode);onMain{it.recreate()};rule.mainClock.autoAdvance=true
            rule.waitUntil(15000){rule.onAllNodesWithText(status).fetchSemanticsNodes().isNotEmpty()}
            assertEquals(pinned,store.load())
            control("glucose-fresh");onMain{it.recreate()};waitPreviewText("123")
        }
        control("old-builtins");onMain{it.recreate()};rule.mainClock.autoAdvance=true
        rule.waitUntil(15000){rule.onAllNodesWithText("Household companion update required").fetchSemanticsNodes().isNotEmpty()}
        assertEquals(pinned,store.load());assertFalse(runBlocking{HouseholdClient(origin).companionReady("glucose")})
        control("glucose-fresh");onMain{it.recreate()};waitPreviewText("123")
        rule.mainClock.autoAdvance=true
        rule.onNodeWithTag("tile:$key").performTouchInput { longClick(center) }
        rule.onNodeWithText("Remove from Home").performClick()
        assertEquals(before,store.load())
        onMain{it.recreate()};rule.waitForIdle()
        rule.waitUntil(15000){rule.onAllNodesWithTag("swipe-search").fetchSemanticsNodes().isNotEmpty()}
        assertTrue(store.load().tiles.none{it.target==BUILTIN_GLUCOSE})
        rule.onNodeWithTag("swipe-search").performClick()
            rule.onNodeWithTag("add-preview").performClick()
        rule.waitUntil(15000){rule.onAllNodesWithTag("preview-choice:$BUILTIN_GLUCOSE").fetchSemanticsNodes().isNotEmpty()}
        rule.onNodeWithTag("preview-choice:$BUILTIN_GLUCOSE").performClick()
        waitPreviewText("123");assertEquals(pinned,store.load())
    }
    private fun assertReaderViewport(dashboard:Boolean=false) {
        // The reader translates into place for 500 ms on the Compose clock, independent of WebView readiness.
        rule.mainClock.advanceTimeBy(600)
        rule.onNodeWithText("Close · Home").assertDoesNotExist()
        onMain { a ->
            val v=webViews(a.window.decorView).last()
            val insets=a.window.decorView.rootWindowInsets.getInsets(android.view.WindowInsets.Type.systemBars() or android.view.WindowInsets.Type.displayCutout())
            val location=IntArray(2);v.getLocationOnScreen(location)
            assertEquals(insets.left.toFloat(),location[0].toFloat(),3f)
            assertEquals("No native header may consume the reader viewport",insets.top.toFloat(),location[1].toFloat(),3f)
            assertEquals((a.window.decorView.width-insets.left-insets.right).toFloat(),v.width.toFloat(),3f)
            assertEquals((a.window.decorView.height-insets.top-insets.bottom).toFloat(),v.height.toFloat(),3f)
            assertTrue(a.window.decorView.rootWindowInsets.isVisible(android.view.WindowInsets.Type.statusBars()))
            assertTrue(a.window.decorView.rootWindowInsets.isVisible(android.view.WindowInsets.Type.navigationBars()))
        }
        if (dashboard) rule.waitUntil(10000) {
            readerBoolean("Boolean(document.querySelector('.full-screen.native-reader') && !document.querySelector('.full-screen-bar,.full-screen-wake') && getComputedStyle(document.querySelector('.full-screen')).paddingTop==='0px' && document.querySelector('.dashboard-frame')?.getBoundingClientRect().bottom<=innerHeight+2)")
        }
    }
    private fun evaluateReader(script: String): String {
        val result = ArrayBlockingQueue<String>(1)
        onMain { activity ->
            val reader = webViews(activity.window.decorView).lastOrNull()
            if (reader == null) {
                // The resumed reader can still be waiting for its WebView to attach.
                result.offer("")
            } else {
                reader.evaluateJavascript(script) { result.offer(it.orEmpty()) }
            }
        }
        return requireNotNull(result.poll(5, TimeUnit.SECONDS)) { "WebView did not answer the test script" }
    }
    private fun readerBoolean(script: String) = evaluateReader(script) == "true"
    private fun nativeStroke(from:Offset,to:Offset,duration:Int=80) {
        val automation=InstrumentationRegistry.getInstrumentation().uiAutomation
        val start=android.os.SystemClock.uptimeMillis()
        fun send(action:Int,point:Offset) {
            val event=android.view.MotionEvent.obtain(start,android.os.SystemClock.uptimeMillis(),action,point.x,point.y,0)
            event.source=android.view.InputDevice.SOURCE_TOUCHSCREEN
            try{assertTrue(automation.injectInputEvent(event,true))}finally{event.recycle()}
        }
        send(android.view.MotionEvent.ACTION_DOWN,from)
        val steps=(duration/16).coerceAtLeast(1)
        for(i in 1..steps){Thread.sleep(16);send(android.view.MotionEvent.ACTION_MOVE,from+(to-from)*(i.toFloat()/steps))}
        send(android.view.MotionEvent.ACTION_UP,to)
    }
    @Test fun dashboardSettingsStayInTheNativeReaderAndRespectTheSelectedBoard() {
        control("action-controls")
        val gear = "document.querySelector('.native-reader button[aria-label^=\"Dashboard settings\"]')"
        val menu = "document.querySelector('.dashboard-settings-menu')"
        val toggle = "document.querySelector('.dashboard-settings-menu [role=switch]')"
        for ((index, id) in listOf(board, "00000000-0000-4000-8000-000000000002").withIndex()) {
            rule.showOnHome("tile:DASHBOARD:$id")
            rule.onNodeWithTag("tile:DASHBOARD:$id").performClick()
            waitText(if (index == 0) "Garden overview" else "Reading overview")
            rule.waitUntil(10000) { readerBoolean("Boolean(document.querySelector('.dashboard-frame'))") }
            assertReaderViewport(true)
            capture("dashboard-" + if (index == 0) "writable" else "readonly")
            if (index == 0) {
                assertTrue(readerBoolean("""(() => {
                    const button = $gear, target = button.getBoundingClientRect();
                    const fresh = document.querySelector('.dashboard-freshness').getBoundingClientRect();
                    if (target.width < 44 || target.height < 44 || target.left < fresh.right) return false;
                    button.click(); return true;
                })()"""))
                rule.waitUntil(5000) { readerBoolean("Boolean($toggle)") }
                assertTrue(readerBoolean("""(() => {
                    const r = $menu.getBoundingClientRect();
                    return r.left >= 0 && r.right <= innerWidth && r.bottom <= innerHeight
                        && $toggle.getAttribute('aria-checked') === 'false'
                        && !document.querySelector('.dashboard-settings-menu details').open;
                })()"""))
                capture("dashboard-settings")
                for (on in listOf(true, false)) {
                    assertTrue(readerBoolean("($toggle.click(), true)"))
                    rule.waitUntil(5000) { readerBoolean("$toggle.getAttribute('aria-checked') === '$on'") }
                    assertTrue(readerBoolean("$gear.getAttribute('aria-label').includes('edits on') === $on"))
                }
                assertTrue(readerBoolean("($gear.click(), true)"))
                rule.waitUntil(5000) { readerBoolean("!$menu") }
            } else {
                assertTrue(readerBoolean("!$gear && !$toggle"))
            }
            back()
            rule.onNodeWithTag("full-household").assertDoesNotExist()
        }
    }
    @Test fun nativeReadersHaveNoDuplicateChromeKeepSafeInsetsAndAcceptFirstTouchAndScroll() {
        val saved=store.load()
        try {
            for((index,id) in listOf(board,"00000000-0000-4000-8000-000000000002").withIndex()) {
                repeat(2) { round ->
                    rule.mainClock.autoAdvance=true
                    rule.showOnHome("tile:DASHBOARD:$id")
                    rule.onNodeWithTag("tile:DASHBOARD:$id").performClick()
                    waitText(if(index==0)"Garden overview" else "Reading overview")
                    assertReaderViewport(true)
                    if(round==0)capture("reader-no-chrome-$index")
                    when {
                        index==0 && round==0 -> back()
                        round==0 -> {
                            // Home leaves the reader waiting in Recents; coming back shows the same page, then Back closes it.
                            home(); assertEquals(1,readerTasks().size)
                            fromRecents(); waitText(if(index==0)"Garden overview" else "Reading overview"); back()
                        }
                        else -> {
                            val actions=rule.onNodeWithTag("full-household").fetchSemanticsNode().config[androidx.compose.ui.semantics.SemanticsActions.CustomActions]
                            rule.runOnIdle{assertTrue(actions.first{it.label=="Return to Home"}.action())}
                        }
                    }
                    rule.mainClock.autoAdvance=true;rule.waitForIdle()
                    rule.waitUntil(10000){rule.onAllNodesWithTag("full-household").fetchSemanticsNodes().isEmpty()}
                    rule.onNodeWithTag("full-household").assertDoesNotExist()
                    assertEquals(saved,store.load())
                }
            }
            val id="00000000-0000-4000-8000-000000000003"
            val html="""<style>body{margin:0;padding:16px 16px 80px;color:#e4efe8;background:#14252b}button{position:fixed;left:16px;top:80px;width:160px;height:48px}nav{position:fixed;bottom:0;left:0;right:0;height:56px;background:#284139;display:flex;align-items:center;justify-content:center}</style><h1>Reader viewport test</h1><button>Tap dashboard</button><div style="height:1000px">Scrollable synthetic dashboard</div><p id="end">End of dashboard content</p><nav>Dashboard navigation</nav><script>document.querySelector('button').addEventListener('click',()=>{document.querySelector('button').textContent='First tap reached dashboard';top.postMessage({fixtureReader:'tap'},'*')});addEventListener('scroll',()=>{const end=document.getElementById('end').getBoundingClientRect(),nav=document.querySelector('nav').getBoundingClientRect();top.postMessage({fixtureReader:'scroll',y:scrollY,endBottom:end.bottom,navTop:nav.top,navBottom:nav.bottom,height:innerHeight},'*')});rhythm.onData(()=>{})</script>"""
            val draft=org.json.JSONObject().put("title","Reader viewport test").put("description","Synthetic touch and insets test").put("html",html)
                .put("feeds",org.json.JSONArray().put(org.json.JSONObject().put("name","progress").put("kind","contents").put("star","second-brain:fixture:note-2")))
            postFixture("/__fixture/create",draft.toString())
            store.save(saved.showPreview(id));onMain{it.recreate()};rule.mainClock.autoAdvance=true
            rule.showOnHome("tile:DASHBOARD:$id");rule.onNodeWithTag("tile:DASHBOARD:$id").performClick()
            waitText("Reader viewport test");assertReaderViewport(true)
            rule.mainClock.autoAdvance=true;rule.waitForIdle();Thread.sleep(1200)
            capture("reader-before-first-touch")
            val frame=android.graphics.Rect()
            onMain { a -> webViews(a.window.decorView).last().getGlobalVisibleRect(frame) }
            // Test-only receiver accepts telemetry from this sealed synthetic iframe.
            val point=evaluateReader("""(()=>{window.__fixtureReader={taps:0};const f=document.querySelector('.full-screen.native-reader .dashboard-frame');addEventListener('message',e=>{if(e.source!==f.contentWindow[0])return;if(e.data?.fixtureReader==='tap')window.__fixtureReader.taps++;if(e.data?.fixtureReader==='scroll')window.__fixtureReader.scroll=e.data});const r=f.getBoundingClientRect();return JSON.stringify({x:r.left+96,y:r.top+104,w:innerWidth})})()""")
            val position=org.json.JSONObject(org.json.JSONTokener(point).nextValue().toString())
            val scale=frame.width()/position.getDouble("w").toFloat()
            val target=Offset(frame.left+position.getDouble("x").toFloat()*scale,frame.top+position.getDouble("y").toFloat()*scale)
            android.util.Log.e("RhythmReader","Synthetic touch point=$target frame=$frame expression=$point")
            nativeStroke(target,target)
            Thread.sleep(250);capture("reader-after-first-touch")
            rule.waitUntil(10000){readerBoolean("window.__fixtureReader?.taps===1")}
            repeat(6){nativeStroke(Offset(frame.exactCenterX(),frame.top+frame.height()*.75f),Offset(frame.exactCenterX(),frame.top+frame.height()*.25f),300)}
            capture("reader-after-scroll")
            onMain{a->webViews(a.window.decorView).last().evaluateJavascript("JSON.stringify(window.__fixtureReader)"){android.util.Log.e("RhythmReader","Synthetic scroll telemetry=$it")}}
            rule.waitUntil(10000){readerBoolean("Boolean(window.__fixtureReader?.scroll && window.__fixtureReader.scroll.y>0 && window.__fixtureReader.scroll.endBottom<=window.__fixtureReader.scroll.navTop+2 && window.__fixtureReader.scroll.navBottom<=window.__fixtureReader.scroll.height+2)")}
            capture("reader-scrolled-footer");back()
        } finally {store.save(saved);postFixture("/__fixture/reset-created");control("normal");rule.mainClock.autoAdvance=true}
    }

    @Test fun newDashboardAutomaticallyHasPreviewWithoutChangingPinsAndFailuresStayTruthful() {
        val newId="00000000-0000-4000-8000-000000000003"
        val oldLayout=store.load()
        try {
            waitPreviewText("28 min")
            // The real engine's saved-draft shape, validated by cleanDashboard in
            // a synthetic in-memory catalog. This is not a real database write.
            val draft=org.json.JSONObject().put("title","Weekend plan").put("description","Synthetic creation test")
                .put("html","<h1>Weekend plan</h1><script>rhythm.onData(()=>{})</script>")
                .put("feeds",org.json.JSONArray().put(org.json.JSONObject().put("name","progress").put("kind","contents").put("star","second-brain:fixture:note-2")))
            assertEquals(newId,org.json.JSONObject(postFixture("/__fixture/create",draft.toString())).getString("id"))
            assertTrue(runBlocking{HouseholdClient(origin).load().dashboards}.any{it.id==newId})
            onMain{it.recreate()};rule.mainClock.autoAdvance=true;rule.waitForIdle()
            assertEquals(oldLayout,store.load())
            rule.onNodeWithTag("swipe-search").performClick()
            rule.onNodeWithTag("add-preview").performClick()
            rule.waitUntil(15000){rule.onAllNodesWithTag("preview-choice:$newId").fetchSemanticsNodes().isNotEmpty()}
            rule.onNodeWithTag("preview-choice:$newId").performClick()
            val key="DASHBOARD:$newId"
            rule.showOnHome("tile:$key")
            waitPreviewText("Meet at the lake entrance")
            capture("created-preview")
            repeat(2) {
                rule.mainClock.autoAdvance=true
                rule.onNodeWithTag("tile:$key").performClick();waitText("Weekend plan");back()
                rule.showOnHome("tile:$key")
                waitPreviewText("Meet at the lake entrance")
            }
            // Existing dashboards with no preview metadata, missing supported
            // data, a throwing authored renderer and a failed data endpoint.
            store.save(oldLayout)
            for((mode,expected) in listOf("preview-absent" to "Basic preview","preview-broken" to "authored preview failed","preview-error" to "Preview unavailable","preview-denied" to "Dashboard data unavailable")) {
                control(mode);onMain{it.recreate()};waitPreviewText(expected);capture(mode)
            }
            control("normal");onMain{it.recreate()};waitPreviewText("28 min")
            assertEquals(oldLayout,store.load())
        } finally { postFixture("/__fixture/reset-created");control("normal");store.save(oldLayout);rule.mainClock.autoAdvance=true }
    }
    @Test fun stackPreservesDashboardViewportSelectionAndAccessibleNavigation() {
        val first = Tile(TileKind.PREVIEW, board)
        val second = "00000000-0000-4000-8000-000000000002"
        val stack = Tile(TileKind.STACK, "review-stack", members = listOf(board, second))
        val apps = previous.tiles.filter { it.kind == TileKind.APP }.take(4)
        fun show(tile: Tile) {
            store.save(HomeLayout(listOf(tile) + apps, previous.dock))
            onMain { it.recreate() }
            rule.waitUntil(20000) {
                val drawn = AtomicReference(false)
                onMain { activity ->
                    webViews(activity.window.decorView).firstOrNull { it.url == webDestination(origin, first, true) }
                        ?.evaluateJavascript("Boolean(document.querySelector('[data-preview-ready=true],.launcher-authored.drawn'))") { drawn.set(it == "true") }
                }
                Thread.sleep(80)
                drawn.get()
            }
        }
        fun viewport(): List<Int> {
            var bounds = emptyList<Int>()
            onMain { activity ->
                val renderer = webViews(activity.window.decorView).single { it.url == webDestination(origin, first, true) }
                val xy = IntArray(2)
                renderer.getLocationOnScreen(xy)
                bounds = listOf(xy[0], xy[1], renderer.width, renderer.height)
            }
            return bounds
        }
        store.still = true
        show(first)
        val single = viewport()
        assertTrue(single[2] > 0 && single[3] > 0)
        capture("live-single")
        show(stack)
        val stackViewport = viewport()
        val frame = rule.onNodeWithTag("stack-preview:" + stack.key, true).fetchSemanticsNode().boundsInRoot
        val dots = rule.onNodeWithTag("stack-indicator:" + stack.key, true).fetchSemanticsNode().boundsInRoot
        assertEquals(single.take(2), stackViewport.take(2))
        assertEquals(single[3], stackViewport[3])
        assertEquals(frame.width, stackViewport[2].toFloat(), 1f)
        assertTrue(stackViewport[2] < single[2] && frame.right <= dots.left + 1f)
        capture("live-stack")
        rule.mainClock.autoAdvance = true
        val card = rule.onNodeWithTag("tile:" + stack.key)
        card.performTouchInput { swipeUp() }
        rule.waitUntil(5000) { store.load().tiles.first().currentMember == second }
        waitPreviewText("28 min")
        card.performClick()
        waitText("Reading overview")
        back()
        assertEquals(second, store.load().tiles.first().currentMember)
        waitPreviewText("28 min")
        capture("live-stack-after-back")
        rule.mainClock.autoAdvance = true
        val actions = card.fetchSemanticsNode().config[androidx.compose.ui.semantics.SemanticsActions.CustomActions]
        rule.runOnIdle { assertTrue(actions.single { it.label == "Previous dashboard" }.action()) }
        rule.waitUntil(5000) { store.load().tiles.first().currentMember == board }
        assertEquals(apps, store.load().tiles.drop(1))
        assertEquals(previous.dock, store.load().dock)
    }

    @Test fun mixedLivePreviewsUseTwoCellRowsAndOpenRepeatedly() {
        val newId="00000000-0000-4000-8000-000000000003"
        val saved=store.load()
        try {
            val draft=org.json.JSONObject().put("title","Weekend plan").put("description","Synthetic layout fixture")
                .put("html","<h1>Weekend plan</h1><script>rhythm.onData(()=>{})</script>")
                .put("feeds",org.json.JSONArray().put(org.json.JSONObject().put("name","progress").put("kind","contents").put("star","second-brain:fixture:note-2")))
            postFixture("/__fixture/create",draft.toString())
            val apps=saved.tiles.filter{it.kind==TileKind.APP}.take(4)
            val pins=listOf(Tile(TileKind.PREVIEW,board),Tile(TileKind.PREVIEW,"00000000-0000-4000-8000-000000000002"),Tile(TileKind.PREVIEW,newId))+apps
            store.save(saved.copy(tiles=pins));onMain{it.recreate()}
            waitPreviewText("Meet at the lake entrance");waitPreviewText("28 min")
            val preview=rule.onNodeWithTag("tile:DASHBOARD:$newId").fetchSemanticsNode().boundsInRoot
            val cells=apps.map{rule.onNodeWithTag("tile:"+it.key).fetchSemanticsNode().boundsInRoot}
            assertEquals(preview.top,cells.first().top,1f);assertEquals(preview.bottom,cells.last().bottom,1f)
            rule.onNodeWithText("Open dashboard").assertDoesNotExist()
            capture("live-mixed-cells")
            repeat(2) {
                rule.mainClock.autoAdvance=true
                rule.onNodeWithTag("tile:DASHBOARD:$newId").performClick();waitText("Weekend plan");back()
                waitPreviewText("Meet at the lake entrance")
            }
            assertEquals(pins,store.load().tiles)
        } finally {postFixture("/__fixture/reset-created");store.save(saved);rule.mainClock.autoAdvance=true}
    }
    private fun capture(name: String) {
        if (rule.mainClock.autoAdvance) { rule.mainClock.advanceTimeBy(600); rule.waitForIdle() }
        onMain { a ->
            webViews(a.window.decorView).forEach { v -> v.evaluateJavascript("JSON.stringify({error:document.documentElement.dataset.fixtureError,text:document.body.innerText,hidden:document.hidden,w:innerWidth,h:innerHeight,phone:matchMedia('(max-width:760px) and (min-height:501px)').matches,range:matchMedia('(width<=760px) and (height>=501px)').matches,right:document.querySelector('.explorer-reader')&&getComputedStyle(document.querySelector('.explorer-reader')).right,frame:document.querySelector('.dashboard-card-frame')?.getBoundingClientRect().toJSON(),drawn:Boolean(document.querySelector('[data-preview-ready=true],.launcher-authored.drawn'))})") { android.util.Log.i("RhythmFixture", it) } }
        }
        onMain {
            assertTrue(it.window.attributes.flags and WindowManager.LayoutParams.FLAG_SECURE == 0)
            assertTrue(it.window.attributes.flags and WindowManager.LayoutParams.FLAG_SECURE == 0)
        }
        try {
            Thread.sleep(350)
            rule.mainClock.advanceTimeBy(32)
            onMain { it.window.decorView.invalidate() }
            Thread.sleep(100)
            val context = InstrumentationRegistry.getInstrumentation().targetContext
            val values = android.content.ContentValues().apply {
                val phase=InstrumentationRegistry.getArguments().getString("geometryPhase") ?: "v019"
                put(android.provider.MediaStore.Images.Media.DISPLAY_NAME, "$phase-$name.png")
                put(android.provider.MediaStore.Images.Media.MIME_TYPE,"image/png")
                put(android.provider.MediaStore.Images.Media.RELATIVE_PATH,"Pictures/RhythmIntegration")
            }
            val uri = context.contentResolver.insert(android.provider.MediaStore.Images.Media.EXTERNAL_CONTENT_URI,values)!!
            context.contentResolver.openOutputStream(uri)!!.use { InstrumentationRegistry.getInstrumentation().uiAutomation.takeScreenshot().compress(Bitmap.CompressFormat.PNG,100,it) }
        } finally { onMain { assertTrue(it.window.attributes.flags and WindowManager.LayoutParams.FLAG_SECURE == 0) } }
    }
    @Test fun portraitGeometryEvidenceKeepsPinsAndAllLoadedRecords() {
        val pins=store.load()
        store.still=true
        for((mode,count) in listOf("dense" to 86,"hub" to 86,"normal" to 12,"disconnected" to 66)) {
            control(mode);onMain{it.recreate()}
            waitPreviewText("28 min")
            rule.mainClock.autoAdvance=true
            rule.onNodeWithText("More sky").performClick()
            rule.waitUntil(20000){rule.onAllNodesWithTag("sky-map").fetchSemanticsNodes().any { it.config[androidx.compose.ui.semantics.SemanticsProperties.StateDescription].startsWith("$count stars shown") }}
            capture("geometry-$mode-sky")
            if(mode=="hub") {
                rule.onNodeWithText("Stars").performClick()
                rule.onNodeWithText("Garden 1").performClick()
                rule.onNodeWithTag("sky:second-brain:fixture:large-0").assertExists()
                rule.onNodeWithTag("open-sky-selection").assertExists()
                capture("geometry-hub-focused")
                back();rule.onNodeWithContentDescription("Fit sky").performClick()
            }
            rule.onNodeWithText("Less sky").performClick()
            rule.mainClock.advanceTimeBy(1000);waitPreviewText("28 min");capture("geometry-$mode-home")
            assertEquals(pins,store.load())
        }
    }
    @Test fun skyGesturesOpenRealReadersAndReturnHome() {
        // Native facade parses actual HTTPS responses, then full web readers load the built companion.
        assertEquals(10, runBlocking { HouseholdClient(origin).load().stars.size })
        rule.waitUntil(15000) { rule.onAllNodesWithText("Opening household…", substring = true).fetchSemanticsNodes().isEmpty() }
        rule.waitUntil(15000) {
            val drawn = java.util.concurrent.atomic.AtomicInteger(0)
            onMain { a -> webViews(a.window.decorView).forEach { v ->
                v.evaluateJavascript("Boolean(document.querySelector('[data-preview-ready=true],.launcher-authored.drawn') && document.querySelector('#root').getBoundingClientRect().height > 100 && document.querySelector('#root').getBoundingClientRect().width <= innerWidth + 1)") { if (it == "true") drawn.incrementAndGet() }
            } }
            Thread.sleep(100)
            drawn.get() == 2
        }
        capture("home-previews")
        rule.onNodeWithText("More sky").performClick(); rule.waitForIdle()
        capture("small-overview")
        val tile = rule.onNodeWithTag("tile:${previous.tiles.first().key}")
        val top = tile.fetchSemanticsNode().boundsInRoot.top
        val map = rule.onNodeWithTag("sky-map")
        val target = rule.onNodeWithTag("sky:second-brain:fixture:note-2")
        val start = target.fetchSemanticsNode().boundsInRoot.center
        map.performTouchInput { pinch(Offset(width*.25f,height*.4f),Offset(width*.75f,height*.4f),Offset(width*.12f,height*.4f),Offset(width*.88f,height*.4f)) }
        rule.waitForIdle()
        val afterZoom=rule.onAllNodesWithTag("sky:second-brain:fixture:note-2").fetchSemanticsNodes()
        assertTrue(afterZoom.isEmpty() || start!=afterZoom.first().boundsInRoot.center)
        map.performTouchInput { swipe(Offset(width*.6f,height*.6f),Offset(width*.35f,height*.4f),400) }
        rule.waitForIdle()
        assertEquals(top,tile.fetchSemanticsNode().boundsInRoot.top)
        rule.onNodeWithTag("full-household").assertDoesNotExist()
        rule.onNodeWithContentDescription("Fit sky").performClick(); rule.waitForIdle()
        capture("sky")
        rule.onNodeWithTag("sky:$star").performTouchInput { click(center) }; rule.waitForIdle()
        capture("selection")
        rule.onNodeWithTag("open-sky-selection").performClick()
        waitText("Fixture source opened successfully")
        rule.waitUntil(10000) {
            readerBoolean("Boolean(document.querySelector('.explorer-reader') && document.querySelector('.explorer-reader').getBoundingClientRect().width >= innerWidth - 2)")
        }
        capture("star-reader")
        back(); rule.onNodeWithText("Less sky").assertExists()
        rule.onNodeWithContentDescription("Fit sky").performClick(); rule.waitForIdle()
        rule.waitUntil(15000) { rule.onAllNodesWithTag("sky:$board").fetchSemanticsNodes().isNotEmpty() }
        rule.onNodeWithTag("sky:$board").performTouchInput { click(center) }; rule.waitForIdle()
        rule.onNodeWithTag("open-sky-selection").performTouchInput { doubleClick(center) }
        waitText("Garden overview"); Thread.sleep(1800); capture("dashboard")
        back(); back(); back(); rule.onNodeWithText("More sky").assertExists()
        // A preview opens the full dashboard through the same validated route.
        rule.onNodeWithTag("tile:DASHBOARD:$board").performTouchInput { click(center) }
        waitText("Garden overview"); back()
    }
    @Test fun navigationKeepsTheSamePreviewDocuments() {
        waitPreviewText("28 min")
        fun cardViews(): List<WebView> {
            var cards = emptyList<WebView>()
            onMain { activity -> cards = webViews(activity.window.decorView).filter { it.url?.contains("launcher-card.html") == true } }
            return cards
        }
        val original = cardViews()
        assertEquals(2, original.size)
        rule.mainClock.autoAdvance = true
        repeat(2) {
            rule.onNodeWithTag("swipe-search").performClick()
            rule.onNodeWithTag("drawer-handle").performClick()
        }
        rule.onNodeWithTag("tile:DASHBOARD:$board").performClick()
        waitText("Garden overview")
        back()
        waitPreviewText("28 min")
        assertEquals("Returning from the reader should preserve both WebViews", original, cardViews())
        rule.mainClock.autoAdvance = true
        rule.activityRule.scenario.moveToState(androidx.lifecycle.Lifecycle.State.CREATED)
        rule.activityRule.scenario.moveToState(androidx.lifecycle.Lifecycle.State.RESUMED)
        waitPreviewText("28 min")
        assertEquals("Backgrounding should pause the same documents", original, cardViews())
    }

    @Test fun swipingHomePagesKeepsLoadedPreviewDocuments() {
        val preview = Tile(TileKind.PREVIEW, "00000000-0000-4000-8000-000000000002")
        val other = Tile(TileKind.PREVIEW, board)
        store.save(HomeLayout(listOf(preview, previous.tiles.first { it.kind == TileKind.APP }, other),
            dock = previous.dock, breaks = listOf(1, 2)))
        store.homeAnchor = preview.key
        store.still = true
        onMain { it.recreate() }
        waitPreviewText("28 min")

        fun previewView(tile: Tile): WebView? {
            var view: WebView? = null
            onMain { activity -> view = webViews(activity.window.decorView).find { it.url == webDestination(origin, tile, true) } }
            return view
        }
        fun evaluate(view: WebView, script: String): String {
            val result = java.util.concurrent.CompletableFuture<String>()
            onMain { view.evaluateJavascript(script) { value -> result.complete(value) } }
            return result.get(5, java.util.concurrent.TimeUnit.SECONDS)
        }
        fun swipe(forward: Boolean) {
            rule.mainClock.autoAdvance = true
            rule.onNodeWithTag("home-grid").performTouchInput {
                if (forward) swipeLeft() else swipeRight()
            }
            rule.waitForIdle()
        }

        val first = requireNotNull(previewView(preview))
        assertNull("An unvisited page should load on demand", previewView(other))
        assertEquals("true", evaluate(first, "window.__swipeMarker = true"))
        swipe(true)
        rule.onNodeWithTag("tile:${preview.key}").assertDoesNotExist()
        onMain { assertEquals("The offscreen preview must be paused and hidden", View.INVISIBLE, first.visibility) }
        swipe(true)
        rule.waitUntil(15000) { previewView(other) != null }
        val third = requireNotNull(previewView(other))
        rule.waitUntil(15000) {
            evaluate(third, "Boolean(document.querySelector('[data-preview-ready=true],.launcher-authored.drawn'))") == "true"
        }
        assertEquals("true", evaluate(third, "window.__swipeMarker = true"))
        repeat(2) {
            swipe(false)
            swipe(false)
            assertSame("Swiping back should keep the first WebView", first, previewView(preview))
            assertEquals("true", evaluate(first, "window.__swipeMarker === true && !document.hidden"))
            swipe(true)
            swipe(true)
            assertSame("The other dashboard should also stay warm", third, previewView(other))
            assertEquals("true", evaluate(third, "window.__swipeMarker === true && !document.hidden"))
        }
    }

    private fun addresses(): Map<String, Int> {
        val rows = org.json.JSONObject(URL("$origin/__fixture/state").readText()).getJSONObject("addresses")
        return rows.keys().asSequence().associateWith { rows.getInt(it) }
    }
    private fun Map<String, Int>.since(before: Map<String, Int>) =
        mapValues { (k, v) -> v - (before[k] ?: 0) }.filterValues { it > 0 }

    @Test fun readerDrawsItsDashboardFirstWithItsOwnReadsOnlyAndEachOnce() {
        waitPreviewText("28 min")
        rule.mainClock.autoAdvance = true
        repeat(2) { round ->
            val before = addresses()
            rule.onNodeWithTag("tile:DASHBOARD:$board").performClick()
            waitText("Garden overview")
            Thread.sleep(1500)
            val read = addresses().since(before)
            // Its version and data, each once (the launcher read them ahead; the page took them), the dashboard's own controls
            // (/api/screens?studio=1, as the app's full screen asks), and nothing of Home's: no map, insights, health
            // sources, pins, cards or Home's screen.
            assertEquals("round $round: $read", 1, read["/api/dashboards?id=$board"])
            assertEquals("round $round: $read", 1, read["/api/dashboards?id=$board&version=1&data=1"])
            assertTrue("round $round: $read", read.keys.none { k ->
                listOf("/api/graph", "/api/insights", "/api/observatory").any { k.startsWith(it) } ||
                    (k.startsWith("/api/screens") && k != "/api/screens?studio=1") || k.contains("pins=1") || k.contains("cards=1") })
            back()
            assertTrue(readerTasks().isEmpty())
            waitPreviewText("28 min")
        }
    }

    @Test fun readerWaitsInRecentsWithItsDocumentAndChecksAccessOnReturn() {
        rule.onNodeWithTag("tile:DASHBOARD:$board").performClick()
        waitText("Garden overview")
        fun reader(): WebView {
            lateinit var page: WebView
            onMain { activity -> page = webViews(activity.window.decorView).last() }
            return page
        }
        val original = reader()
        onMain { original.evaluateJavascript("document.documentElement.dataset.retained = 'yes'", null) }
        rule.mainClock.autoAdvance = true
        repeat(2) { round ->
            home()
            assertEquals("round $round", 1, readerTasks().size)
            fromRecents()
            waitText("Garden overview")
            assertSame("round $round", original, reader())
            assertTrue(readerBoolean("document.documentElement.dataset.retained === 'yes'"))
        }
        // Recreated, as after Android ends the process, the reader opens the same dashboard again.
        rule.mainClock.autoAdvance = true
        onMain { it.recreate() }
        waitText("Garden overview")
        assertNotSame(original, reader())
        assertEquals(1, readerTasks().size)
        rule.mainClock.autoAdvance = true
        // Leave another app in front so Home's own access refresh cannot remove the task first.
        val waiting = front()
        onMain { it.startActivity(android.content.Intent(android.provider.Settings.ACTION_SETTINGS)
            .addFlags(android.content.Intent.FLAG_ACTIVITY_NEW_TASK)) }
        rule.waitUntil(10000) { waiting.lifecycle.currentState == androidx.lifecycle.Lifecycle.State.CREATED }
        control("denied")
        // A fast 403 can finish the reader between frames. The observable result is a removed task.
        readerTasks().single().moveToFront()
        rule.waitUntil(15000) { readerTasks().isEmpty() }
        home()
        rule.onNodeWithText("Rhythm OS").assertExists()
        rule.waitUntil(15000) { rule.onAllNodesWithText("Household access denied").fetchSemanticsNodes().isNotEmpty() }
    }

    @Test fun readerDropsOfflineContentAndReopensItsDashboardOnReconnect() {
        val automation = InstrumentationRegistry.getInstrumentation().uiAutomation
        fun shell(command: String): String =
            android.os.ParcelFileDescriptor.AutoCloseInputStream(automation.executeShellCommand(command))
                .bufferedReader().use { it.readText().trim() }
        val wifiOn = shell("settings get global wifi_on") == "1"
        val dataOn = shell("settings get global mobile_data") != "0"
        rule.onNodeWithTag("tile:DASHBOARD:$board").performClick()
        waitText("Garden overview")
        rule.mainClock.autoAdvance = true
        val task = front().taskId
        try {
            shell("svc data disable")
            shell("svc wifi disable")
            rule.waitUntil(15000) {
                rule.onAllNodesWithText("Offline · reconnect to open this view").fetchSemanticsNodes().isNotEmpty()
            }
            onMain { assertTrue(webViews(it.window.decorView).isEmpty()) }
            capture("reader-network-lost")
        } finally {
            if (wifiOn) shell("svc wifi enable")
            if (dataOn) shell("svc data enable")
        }
        waitText("Garden overview")
        assertEquals(task, front().taskId)
        assertEquals(1, readerTasks().size)
        capture("reader-network-restored")
        back()
    }

    @Test fun disconnectingOnHomeRemovesTheDashboardFromRecents() {
        rule.onNodeWithTag("tile:DASHBOARD:$board").performClick()
        waitText("Garden overview")
        rule.mainClock.autoAdvance = true
        home()
        assertEquals(1, readerTasks().size)
        rule.onNodeWithContentDescription("Settings").performClick()
        rule.onNodeWithText("Household connection").performClick()
        rule.onNodeWithText("Disconnect and clear web session").performScrollTo().performClick()
        rule.waitUntil(10000) { store.origin.isEmpty() && readerTasks().isEmpty() }
        rule.waitUntil(10000) { rule.onAllNodesWithContentDescription("Settings").fetchSemanticsNodes().isNotEmpty() }
        assertTrue(readerTasks().isEmpty())
    }

    @Test fun crashingRendererLeavesLocalAppsUsable() {
        Assume.assumeTrue(android.os.Build.VERSION.SDK_INT >= 29)
        waitPreviewText("28 min")
        var terminated = false
        onMain { activity ->
            val page = webViews(activity.window.decorView).first()
            terminated = page.webViewRenderProcess?.terminate() == true
        }
        assertTrue(terminated)
        rule.mainClock.autoAdvance = true
        rule.waitUntil(15000) {
            rule.onAllNodesWithText("Android System WebView stopped. Your apps are still available.").fetchSemanticsNodes().isNotEmpty()
        }
        rule.onNodeWithTag("swipe-search").performClick()
        rule.onNodeWithTag("search-input").assertExists()
        rule.onNodeWithTag("drawer-handle").performClick()
        rule.onNodeWithText("Rhythm OS").assertExists()
    }

    @Test fun drawerRetainsTheFirstPageAndOpensAResultFromTheRetriedSecondPage() {
        waitPreviewText("28 min")
        rule.mainClock.autoAdvance = true
        control("paged-search-error")
        rule.onNodeWithTag("swipe-search").performClick()
        rule.onNodeWithTag("search-input").performTextInput("Saffron")
        rule.waitUntil(15000) { rule.onAllNodesWithText("More Rhythm results").fetchSemanticsNodes().isNotEmpty() }
        rule.onNodeWithText("Saffron calendar").assertDoesNotExist()
        rule.onNodeWithText("More Rhythm results").performClick()
        rule.waitUntil(15000) { rule.onAllNodesWithText("Retry").fetchSemanticsNodes().isNotEmpty() }
        rule.onNodeWithText("Saffron notes").assertExists()
        capture("drawer-catalog-retry")
        control("paged-search")
        rule.onNodeWithText("Retry").performClick()
        rule.waitUntil(15000) { rule.onAllNodesWithText("Saffron calendar").fetchSemanticsNodes().isNotEmpty() }
        rule.onAllNodesWithText("Saffron notes").assertCountEquals(1)
        rule.onNodeWithText("More Rhythm results").assertDoesNotExist()
        capture("drawer-catalog-second-page")
        rule.onNodeWithText("Saffron calendar").performClick()
        waitText("Fictional catalog record.")
        assertTrue(pageText().contains("Saffron calendar"))
        capture("drawer-catalog-star")
        back()
    }

    @Test fun drawerOpensAnOlderDashboardOutsideTheDashboardList() {
        waitPreviewText("28 min")
        rule.mainClock.autoAdvance = true
        control("paged-search")
        rule.onNodeWithTag("swipe-search").performClick()
        rule.onNodeWithTag("search-input").performTextInput("Saffron")
        rule.waitUntil(15000) { rule.onAllNodesWithText("More Rhythm results").fetchSemanticsNodes().isNotEmpty() }
        rule.onNodeWithText("More Rhythm results").performClick()
        rule.waitUntil(15000) { rule.onAllNodesWithText("Saffron dashboard").fetchSemanticsNodes().isNotEmpty() }
        rule.onNodeWithText("Saffron dashboard").performClick()
        rule.mainClock.autoAdvance = false
        rule.waitUntil(25000) {
            rule.mainClock.advanceTimeBy(100)
            readerBoolean("document.querySelector('iframe.dashboard-frame.drawn')?.title === 'Saffron dashboard dashboard'")
        }
        capture("drawer-catalog-dashboard")
        back()
    }

    @Test fun searchFailureKeepsPreviewsButDenialClearsThem() {
        waitPreviewText("28 min")
        rule.mainClock.autoAdvance = true
        control("graph-error")
        rule.onNodeWithTag("swipe-search").performClick()
        rule.onNodeWithTag("search-input").performTextInput("garden")
        rule.waitUntil(15000) { rule.onAllNodesWithText("Rhythm search unavailable").fetchSemanticsNodes().isNotEmpty() }
        rule.onNodeWithTag("drawer-handle").performClick()
        waitPreviewText("28 min")
        rule.mainClock.autoAdvance = true
        control("graph-denied")
        rule.onNodeWithTag("swipe-search").performClick()
        rule.onNodeWithTag("search-input").performTextInput("garden")
        rule.waitUntil(15000) { rule.onAllNodesWithText("Household access denied").fetchSemanticsNodes().isNotEmpty() }
        rule.onNodeWithTag("drawer-handle").performClick()
        onMain { assertTrue(webViews(it.window.decorView).isEmpty()) }
    }

    @Test fun driveSheetOpensInBrowserAndBackReturnsToItsReader() {
        val sheet = Tile(TileKind.STAR, "drive:fixture:synthetic-sheet")
        control("drive-preview")
        store.save(previous.copy(tiles = listOf(sheet)))
        onMain { it.recreate() }
        rule.onNodeWithTag("tile:${sheet.key}").performClick()
        waitText("Open original")
        val original = "https://docs.google.com/spreadsheets/d/synthetic-sheet/edit"
        assertTrue(readerBoolean("document.querySelector('.explorer-reader input').value === '$original' && !document.querySelector('.explorer-reader iframe')"))
        val target = AtomicReference<Offset>()
        onMain { activity ->
            val view = webViews(activity.window.decorView).last()
            val frame = android.graphics.Rect()
            view.getGlobalVisibleRect(frame)
            view.evaluateJavascript("""(() => {
              const link = document.querySelector('.explorer-reader a[href="$original"]');
              link.scrollIntoView({block:'center'});
              const r = link.getBoundingClientRect();
              return [r.x + r.width / 2, r.y + r.height / 2, innerWidth];
            })()""") { result ->
                val point = org.json.JSONArray(result)
                val scale = frame.width() / point.getDouble(2)
                target.set(Offset(frame.left + (point.getDouble(0) * scale).toFloat(),
                    frame.top + (point.getDouble(1) * scale).toFloat()))
            }
        }
        rule.waitUntil(5000) { target.get() != null }
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val automation = instrumentation.uiAutomation
        val received = AtomicReference<android.content.Intent>()
        val monitor = object : android.app.Instrumentation.ActivityMonitor() {
            override fun onStartActivity(intent: android.content.Intent): android.app.Instrumentation.ActivityResult? {
                if (intent.action == android.content.Intent.ACTION_VIEW) received.set(intent)
                return null // Let Android launch the actual browser.
            }
        }
        instrumentation.addMonitor(monitor)
        try {
            nativeStroke(target.get(), target.get())
            rule.waitUntil(5000) { received.get() != null }
            val outgoing = received.get()
            assertEquals(original, outgoing.dataString)
            val browser = outgoing.selector!!.resolveActivity(instrumentation.targetContext.packageManager)
            assertNotNull("The test emulator needs a browser", browser)
            rule.waitUntil(15000) { automation.rootInActiveWindow?.packageName == browser.packageName }
            assertTrue(automation.performGlobalAction(android.accessibilityservice.AccessibilityService.GLOBAL_ACTION_BACK))
            rule.waitUntil(15000) { automation.rootInActiveWindow?.packageName == instrumentation.targetContext.packageName }
            waitText("Open original")
            assertTrue(readerBoolean("document.querySelector('.explorer-reader input').value === '$original'"))
        } finally {
            instrumentation.removeMonitor(monitor)
        }
        back()
        rule.onNodeWithTag("tile:${sheet.key}").assertExists()
    }

    @Test fun failuresLoadingAndInterruptedOpenStayRecoverable() {
        control("slow")
        rule.showOnHome("tile:STAR:$star");rule.onNodeWithTag("tile:STAR:$star").performTouchInput { click(center) }
        rule.onAllNodesWithText("Opening household…").onLast().assertExists(); capture("loading")
        back(); Thread.sleep(2200)
        rule.onNodeWithText("Rhythm OS").assertExists()
        control("old")
        rule.onNodeWithTag("tile:STAR:$star").performTouchInput { click(center) }
        rule.waitUntil(10000) { rule.onAllNodesWithText("Household companion update required").fetchSemanticsNodes().isNotEmpty() }
        capture("server-update-required"); back()
        control("error")
        rule.onNodeWithTag("tile:STAR:$star").performTouchInput { click(center) }
        rule.waitUntil(10000) { rule.onAllNodesWithText("Page unavailable (HTTP 503)").fetchSemanticsNodes().isNotEmpty() }
        capture("error"); control("normal")
        rule.onNode(hasText("Try again") and hasAnyAncestor(hasTestTag("full-household"))).performClick(); waitText("Fixture source opened successfully"); back()
        control("offline")
        rule.onNodeWithTag("tile:STAR:$star").performTouchInput { click(center) }
        rule.waitUntil(12000) { rule.onAllNodesWithText("Cannot verify household access").fetchSemanticsNodes().isNotEmpty() }
        capture("offline")
        control("normal")
        rule.onNode(hasText("Try again") and hasAnyAncestor(hasTestTag("full-household"))).performClick()
        waitText("Fixture source opened successfully"); back(); rule.onNodeWithText("Rhythm OS").assertExists()
    }
    private fun measureFrames(action: () -> Unit) {
        val samples=java.util.Collections.synchronizedList(mutableListOf<Long>())
        val thread=android.os.HandlerThread("fixture-frame-metrics").apply { start() }
        val listener=android.view.Window.OnFrameMetricsAvailableListener { _,metrics,_ -> samples.add(metrics.getMetric(android.view.FrameMetrics.TOTAL_DURATION)) }
        onMain { it.window.addOnFrameMetricsAvailableListener(listener,android.os.Handler(thread.looper)) }
        try { action();repeat(100) { rule.mainClock.advanceTimeBy(32);Thread.sleep(32) } } finally { onMain { it.window.removeOnFrameMetricsAvailableListener(listener) };thread.quitSafely() }
        val sorted=synchronized(samples){samples.toList().sorted()}
        android.util.Log.i("RhythmPerf","Frame callback count=${sorted.size}")
        assertTrue("Expected rendered frames",sorted.size>10)
        android.util.Log.i("RhythmPerf","360 records; frames=${sorted.size}; p50ms=${sorted[sorted.size/2]/1e6}; p95ms=${sorted[(sorted.size*.95).toInt()]/1e6}; over16ms=${sorted.count { it>16666667 }}; maxms=${sorted.last()/1e6}")
    }
    @Test fun ambientBreathingAndReducedMotionEvidence() {
        rule.mainClock.autoAdvance=false
        control("large");store.still=false;onMain { it.recreate() }
        fun ready() {
            rule.waitUntil(25000) {
                rule.mainClock.advanceTimeBy(100)
                val drawn=java.util.concurrent.atomic.AtomicInteger(0)
                onMain { a -> webViews(a.window.decorView).forEach { v -> v.evaluateJavascript("Boolean(document.querySelector('[data-preview-ready=true],.launcher-authored.drawn'))") { if(it=="true")drawn.incrementAndGet() } } }
                Thread.sleep(100);drawn.get()==2
            }
            repeat(10){rule.mainClock.advanceTimeBy(32);Thread.sleep(32)}
        }
        ready();capture("ambient-a");measureFrames { };capture("ambient-b")
        store.still=true;onMain { it.recreate() };ready();capture("ambient-reduced-a")
        repeat(100){rule.mainClock.advanceTimeBy(32);Thread.sleep(32)}
        capture("ambient-reduced-b")
    }
    @Test fun largeDisconnectedAndAccessLossKeepTheSkyHonest() {
        control("large"); onMain { it.recreate() }
        rule.onNodeWithText("More sky").performClick()
        rule.waitUntil(20000) { rule.onAllNodesWithText("362 stars shown").fetchSemanticsNodes().isNotEmpty() }
        capture("large-graph"); Thread.sleep(2000);rule.mainClock.advanceTimeBy(64); Thread.sleep(50); capture("large-breath")
        val map=rule.onNodeWithTag("sky-map")
        rule.onNodeWithText("Stars").performClick()
        rule.onNodeWithTag("sky-catalogue").performScrollToNode(hasText("Library 360"))
        rule.onNodeWithText("Library 360").assertExists()
        rule.onNodeWithText("Close").performClick()
        measureFrames {
            map.performTouchInput { pinch(Offset(width*.3f,height*.5f),Offset(width*.7f,height*.5f),Offset(width*.1f,height*.5f),Offset(width*.9f,height*.5f)) }
            repeat(4) { map.performTouchInput { swipe(Offset(width*.6f,height*.6f),Offset(width*.4f,height*.4f),350) };Thread.sleep(150) }
        }
        rule.onNodeWithTag("open-sky-selection").assertDoesNotExist()
        map.performTouchInput { down(center);moveBy(Offset(30f,20f));cancel() }
        rule.onNodeWithTag("open-sky-selection").assertDoesNotExist()
        capture("large-zoom")
        rule.onNodeWithContentDescription("Fit sky").performClick()
        rule.onNodeWithText("362 stars shown").performClick()
        rule.onNodeWithText("The server reports more or incomplete results.",substring=true).assertExists()
        rule.onNodeWithText("Close").performClick()
        control("disconnected"); onMain { it.recreate() }
        rule.onNodeWithText("More sky").performClick()
        rule.waitUntil(20000) { rule.onAllNodesWithText("66 stars shown").fetchSemanticsNodes().isNotEmpty() }
        capture("disconnected")
        store.still=true; onMain { it.recreate() }
        rule.onNodeWithText("More sky").performClick()
        rule.waitUntil(20000) { rule.onAllNodesWithText("66 stars shown").fetchSemanticsNodes().isNotEmpty() }
        capture("reduced-motion")
        store.still=false
        control("denied"); onMain { it.recreate() }
        rule.onNodeWithText("More sky").performClick()
        rule.waitUntil(15000) { rule.onAllNodesWithText("0 stars shown").fetchSemanticsNodes().isNotEmpty() }
        rule.onNodeWithTag("sky:second-brain:fixture:large-1").assertDoesNotExist()
        capture("access-loss")
    }

    @Test fun insightFeedbackSurvivesRetryAndIsReadBackFromHousehold() {
        fun open() {
            rule.waitUntil(15000){rule.onAllNodesWithText("A small window for your garden").fetchSemanticsNodes().isNotEmpty()}
            rule.onNodeWithTag("daily-insight").performClick()
        }
        fun tap(text: String) = rule.onNodeWithText(text).performScrollTo().performClick()
        fun saved() = runBlocking { HouseholdClient(origin).insights().single() }
        open()
        tap("Already handled")
        rule.onNodeWithText("Save feedback").assertIsNotEnabled()
        tap("Interesting")
        rule.onNodeWithTag("insight-note").performScrollTo().performTextInput("Try this in the garden")
        control("insight-feedback-error")
        tap("Save feedback")
        rule.waitUntil(10000){rule.onAllNodesWithText("Couldn’t confirm the save.",substring=true).fetchSemanticsNodes().isNotEmpty()}
        rule.onNodeWithTag("insight-note").assertTextContains("Try this in the garden")
        assertNull(saved().feedback)
        control("normal")
        tap("Save feedback")
        rule.waitUntil(10000){rule.onAllNodesWithTag("insight-detail").fetchSemanticsNodes().isEmpty()}
        assertEquals(InsightChoice.Interesting,saved().feedback)
        open()
        rule.onNodeWithText("Interesting").assertIsSelected()
        rule.onNodeWithTag("insight-note").assertTextContains("Try this in the garden")
        tap("Remind me later")
        rule.onNodeWithText("Save feedback").assertIsNotEnabled()
        tap("Tomorrow morning")
        tap("Save feedback")
        rule.waitUntil(15000){rule.onAllNodesWithText("No current insight available").fetchSemanticsNodes().isNotEmpty()}
        val snoozed=saved()
        assertEquals(InsightChoice.Later,snoozed.feedback)
        assertEquals("Try this in the garden",snoozed.feedbackNote)
        assertTrue(requireNotNull(snoozed.until)>System.currentTimeMillis())
    }
    @Test fun insightChoicesSaveTheExpectedOutcome() {
        for (choice in listOf(InsightChoice.Explore, InsightChoice.NotUseful, InsightChoice.Handled, InsightChoice.Later)) {
            control("normal"); onMain { it.recreate() }
            rule.waitUntil(15000){rule.onAllNodesWithText("A small window for your garden").fetchSemanticsNodes().isNotEmpty()}
            rule.onNodeWithTag("daily-insight").performClick()
            rule.onNodeWithText(choice.label).performScrollTo().performClick()
            if (choice == InsightChoice.Handled)
                rule.onNodeWithTag("insight-note").performScrollTo().performTextInput("Finished planting")
            if (choice == InsightChoice.Later) rule.onNodeWithText("Next week").performScrollTo().performClick()
            rule.onNodeWithText("Save feedback").performScrollTo().performClick()
            rule.waitUntil(15000){rule.onAllNodesWithText("No current insight available").fetchSemanticsNodes().isNotEmpty()}
            val saved=runBlocking { HouseholdClient(origin).insights().single() }
            assertEquals(choice,saved.feedback)
            assertEquals(choice.status,saved.status)
            assertEquals(if (choice == InsightChoice.Handled) "Finished planting" else "",saved.feedbackNote)
        }
    }
    @Test fun insightStatesAndRepeatedDetailStayTruthful() {
        val before=store.load()
        rule.waitUntil(15000){rule.onAllNodesWithText("A small window for your garden").fetchSemanticsNodes().isNotEmpty()}
        assertEquals("fixture-daily",runBlocking{HouseholdClient(origin).insights()}.single().id)
        capture("insight-home")
        repeat(3) {
            rule.onNodeWithTag("daily-insight").performTouchInput { click(center) }
            rule.onNodeWithTag("insight-detail").assertExists()
            rule.onNodeWithText("This fixture tests the real insight contract without household data.").assertExists()
            if(it==0)capture("insight-detail")
            back()
        }
        for((mode,text) in listOf("insight-slow" to "A small window for your garden",
            "insight-empty" to "No current insight available","insight-old" to "No current insight available",
            "insight-dismissed" to "No current insight available","insight-error" to "Daily insight unavailable",
            "insight-long" to "A little time outside can make room for the next chapter in your garden plan",
            "normal" to "A small window for your garden")) {
            control(mode);onMain{it.recreate()}
            rule.waitUntil(20000){rule.onAllNodesWithText(text).fetchSemanticsNodes().isNotEmpty()}
            assertEquals(before,store.load());capture(mode)
        }
        control("denied");onMain{it.recreate()}
        rule.waitUntil(15000){rule.onAllNodesWithText("Household access denied").fetchSemanticsNodes().isNotEmpty()}
        rule.onNodeWithText("A small window for your garden").assertDoesNotExist()
        control("normal");onMain{it.recreate()}
        rule.waitUntil(15000){rule.onAllNodesWithText("A small window for your garden").fetchSemanticsNodes().isNotEmpty()}
    }
    @Test fun holdDragCancelAndSwipeSearchAreDistinct() {
        rule.waitUntil(15000){rule.onAllNodesWithText("A small window for your garden").fetchSemanticsNodes().isNotEmpty()}
        val before=store.load()
        val preview=rule.onNodeWithTag("tile:DASHBOARD:$board")
        val other=rule.onNodeWithTag("tile:DASHBOARD:00000000-0000-4000-8000-000000000002")
        repeat(2) {
            preview.performTouchInput { longClick(center) }
            rule.onNodeWithTag("tile-actions").assertExists();capture("tile-actions")
            rule.onNodeWithText("Add to Home",substring=true).assertDoesNotExist()
            back();assertEquals(before,store.load())
        }
        var delta=other.fetchSemanticsNode().boundsInRoot.center-preview.fetchSemanticsNode().boundsInRoot.center
        preview.performTouchInput{down(center);advanceEventTime(700);moveBy(delta);cancel()}
        rule.waitForIdle();assertEquals(before,store.load())
        preview.performTouchInput{down(center);advanceEventTime(700);moveBy(delta);up()}
        rule.waitForIdle();assertNotEquals(before,store.load());capture("reordered")
        val moved=store.load()
        onMain{it.recreate()};rule.waitForIdle();assertEquals(moved,store.load())
        repeat(3) {
            val dock=rule.onNodeWithTag("home-dock")
            dock.performTouchInput { swipe(center,Offset(center.x,-height*2f),250) }
            rule.onNodeWithTag("search-input").assertExists()
            rule.onNodeWithTag("search-input").performTextInput("Reading")
            rule.onNodeWithTag("tile:DASHBOARD:00000000-0000-4000-8000-000000000002").assertExists()
            if(it==0)capture("search")
            back()
            rule.onNodeWithTag("search-input").assertDoesNotExist()
            assertEquals(moved,store.load())
        }
        // An ordinary preview tap still opens the actual dashboard.
        preview.performTouchInput{click(center)}
        waitText("Garden overview");back()
        store.save(before);onMain{it.recreate()}
    }

    // ----- Launcher speed: cached scripts, previews through a return, closed readers freed.

    private val instrumentation get() = InstrumentationRegistry.getInstrumentation()
    private fun previewCards(): List<WebView> {
        var cards = emptyList<WebView>()
        instrumentation.runOnMainSync {
            cards = androidx.test.runner.lifecycle.ActivityLifecycleMonitorRegistry.getInstance()
                .getActivitiesInStage(androidx.test.runner.lifecycle.Stage.RESUMED).filterIsInstance<MainActivity>()
                .flatMap { webViews(it.window.decorView) }.filter { it.url?.contains("launcher-card.html") == true }
        }
        return cards
    }
    private fun evaluateIn(view: WebView, script: String): String {
        val result = java.util.concurrent.CompletableFuture<String>()
        instrumentation.runOnMainSync { view.evaluateJavascript(script) { result.complete(it) } }
        return result.get(5, TimeUnit.SECONDS)
    }
    // How many times the fixture was asked for `path`.
    private fun fixtureReads(path: String): Int =
        org.json.JSONObject(URL("$origin/__fixture/state").readText()).getJSONObject("reads").optInt(path)
    // Whether the WebViews' shared HTTP cache holds `url`: a WebView that may not use the network loads it, or fails.
    private fun cachedOnly(url: String): Boolean {
        val loaded = java.util.concurrent.CompletableFuture<Boolean>()
        instrumentation.runOnMainSync {
            val view = WebView(instrumentation.targetContext)
            view.settings.cacheMode = android.webkit.WebSettings.LOAD_CACHE_ONLY
            view.webViewClient = object : android.webkit.WebViewClient() {
                override fun onReceivedError(v: WebView, request: android.webkit.WebResourceRequest, error: android.webkit.WebResourceError) {
                    if (request.isForMainFrame) loaded.complete(false)
                }
                override fun onPageFinished(v: WebView, url: String) { loaded.complete(true) }
            }
            loaded.whenComplete { _, _ -> view.post { view.destroy() } }
            view.loadUrl(url)
        }
        return loaded.get(15, TimeUnit.SECONDS)
    }
    private fun shell(command: String): String =
        android.os.ParcelFileDescriptor.AutoCloseInputStream(instrumentation.uiAutomation.executeShellCommand(command))
            .bufferedReader().use { it.readText().trim() }
    // How many of `readers` are still held once collected. Each is looked at in a call of its own (alive), so this
    // test's own frames never hold one.
    private fun held(readers: List<java.lang.ref.WeakReference<android.app.Activity>>): Int {
        val end = android.os.SystemClock.uptimeMillis() + 15000
        while (readers.count(::alive) > 0 && android.os.SystemClock.uptimeMillis() < end) {
            Runtime.getRuntime().gc(); System.runFinalization(); Thread.sleep(200)
        }
        return readers.count(::alive)
    }
    private fun alive(reference: java.lang.ref.WeakReference<android.app.Activity>) = reference.get() != null
    private abstract class Lifecycles : android.app.Application.ActivityLifecycleCallbacks {
        override fun onActivityCreated(activity: android.app.Activity, state: android.os.Bundle?) {}
        override fun onActivityStarted(activity: android.app.Activity) {}
        override fun onActivityResumed(activity: android.app.Activity) {}
        override fun onActivityPaused(activity: android.app.Activity) {}
        override fun onActivityStopped(activity: android.app.Activity) {}
        override fun onActivitySaveInstanceState(activity: android.app.Activity, state: android.os.Bundle) {}
        override fun onActivityDestroyed(activity: android.app.Activity) {}
    }

    @Test fun previewsTakeTheirScriptsFromTheCacheAndSignOutEmptiesIt() {
        waitPreviewText("28 min")
        rule.mainClock.autoAdvance = true
        val script = evaluateIn(previewCards().first(),
            "performance.getEntriesByType('resource').map(e => e.name).find(n => /\\/assets\\/[^?#]+\\.js$/.test(n)) || ''").trim('"')
        assertTrue(script, script.startsWith("$origin/assets/"))
        assertTrue("A script the previews loaded is kept", cachedOnly(script))
        // New preview documents take the app's scripts and styles from the cache: under 20 KB of them over the network.
        repeat(2) { round ->
            onMain { it.recreate() }
            waitPreviewText("28 min")
            rule.mainClock.autoAdvance = true
            val cards = previewCards()
            assertEquals(2, cards.size)
            cards.forEach { card ->
                val bytes = evaluateIn(card, "performance.getEntriesByType('resource').filter(e => e.name.includes('/assets/'))" +
                    ".reduce((sum, e) => sum + e.transferSize, 0)").toDouble()
                assertTrue("round $round: $bytes bytes of scripts and styles over the network", bytes < 20_000)
            }
        }
        // Signing out clears the cache with the cookies and web storage.
        rule.onNodeWithContentDescription("Settings").performClick()
        rule.onNodeWithText("Household connection").performClick()
        rule.onNodeWithText("Disconnect and clear web session").performScrollTo().performClick()
        rule.waitUntil(10000) { store.origin.isEmpty() }
        val end = android.os.SystemClock.uptimeMillis() + 15000
        while (cachedOnly(script)) {
            assertTrue("The cache still holds the household's scripts after signing out", android.os.SystemClock.uptimeMillis() < end)
            Thread.sleep(250)
        }
    }

    @Test fun returningHomeShowsThePreviewsAtOnceAndOnlyLostAccessOrOfflineClearsThem() {
        waitPreviewText("28 min")
        rule.mainClock.autoAdvance = true
        val scenario = rule.activityRule.scenario
        val cards = previewCards()
        assertEquals(2, cards.size)
        val app = instrumentation.targetContext.applicationContext as android.app.Application
        val resumedAt = java.util.concurrent.atomic.AtomicLong()
        val watch = object : Lifecycles() {
            override fun onActivityResumed(activity: android.app.Activity) {
                if (activity is MainActivity) resumedAt.set(android.os.SystemClock.uptimeMillis())
            }
        }
        app.registerActivityLifecycleCallbacks(watch)
        try {
            repeat(2) { round ->
                val maps = fixtureReads("/api/graph")
                // The household answers slowly (1.8 s for its companion check): the previews do not wait for it.
                control("slow")
                // Compose draws here only as the test clock moves: it is moved on while waiting, as frames come on a phone.
                fun shownWithin(ms: Long, visibility: Int): Boolean {
                    val deadline = android.os.SystemClock.uptimeMillis() + ms
                    while (true) {
                        var all = false
                        instrumentation.runOnMainSync { all = cards.all { it.isAttachedToWindow && it.visibility == visibility } }
                        if (all) return true
                        if (android.os.SystemClock.uptimeMillis() >= deadline) return false
                        rule.mainClock.advanceTimeBy(16)
                        Thread.sleep(2)
                    }
                }
                scenario.moveToState(androidx.lifecycle.Lifecycle.State.CREATED)
                assertTrue("round $round: paused and hidden", shownWithin(3000, View.INVISIBLE))
                // Home is brought back on another thread while this one keeps the frames coming, as a phone's display does.
                resumedAt.set(0)
                val back = Thread { scenario.moveToState(androidx.lifecycle.Lifecycle.State.RESUMED) }.apply { start() }
                val visible = shownWithin(3000, View.VISIBLE)
                val shown = if (visible && resumedAt.get() > 0) android.os.SystemClock.uptimeMillis() - resumedAt.get() else -1L
                back.join(10000)
                // Shown long before the household's check answers (1.8 s): they no longer wait for it. This harness's frames
                // come later than a phone's; perf-launcher.py times the return itself (docs/dev/performance.md).
                assertTrue("round $round: previews shown $shown ms after Home resumed", shown in 0..1000)
                assertEquals("round $round: the same preview documents", cards, previewCards())
                control("normal")
                // The household is read again behind them; the map, read under five minutes ago, is not.
                Thread.sleep(2500)
                rule.waitForIdle()
                assertEquals("round $round: no map read on a quick return", maps, fixtureReads("/api/graph"))
                assertEquals("round $round: nothing else moved", cards, previewCards())
            }
        } finally { app.unregisterActivityLifecycleCallbacks(watch) }
        // Lost access while away still clears them on return.
        scenario.moveToState(androidx.lifecycle.Lifecycle.State.CREATED)
        control("denied")
        scenario.moveToState(androidx.lifecycle.Lifecycle.State.RESUMED)
        rule.waitUntil(15000) { rule.onAllNodesWithText("Household access denied").fetchSemanticsNodes().isNotEmpty() }
        rule.waitUntil(10000) { previewCards().isEmpty() }
        control("normal")
        scenario.moveToState(androidx.lifecycle.Lifecycle.State.CREATED)
        scenario.moveToState(androidx.lifecycle.Lifecycle.State.RESUMED)
        waitPreviewText("28 min")
        rule.mainClock.autoAdvance = true
        // Going offline while away clears them too; they come back with the network.
        val wifiOn = shell("settings get global wifi_on") == "1"
        val dataOn = shell("settings get global mobile_data") != "0"
        try {
            scenario.moveToState(androidx.lifecycle.Lifecycle.State.CREATED)
            shell("svc data disable")
            shell("svc wifi disable")
            scenario.moveToState(androidx.lifecycle.Lifecycle.State.RESUMED)
            // The cards say why (only while Home knows it is offline); the status line may name the failed read instead.
            rule.waitUntil(15000) { rule.onAllNodesWithText("Reconnect to load live data").fetchSemanticsNodes().size == 2 }
            rule.waitUntil(10000) { previewCards().isEmpty() }
        } finally {
            if (wifiOn) shell("svc wifi enable")
            if (dataOn) shell("svc data enable")
        }
        waitPreviewText("28 min")
    }

    @Test fun closedReadersAreFreedFromMemory() {
        waitPreviewText("28 min")
        rule.mainClock.autoAdvance = true
        val cards = previewCards()
        val app = instrumentation.targetContext.applicationContext as android.app.Application
        val readers = java.util.concurrent.CopyOnWriteArrayList<java.lang.ref.WeakReference<android.app.Activity>>()
        val watch = object : Lifecycles() {
            override fun onActivityCreated(activity: android.app.Activity, state: android.os.Bundle?) {
                if (activity is ReaderActivity) readers.add(java.lang.ref.WeakReference(activity))
            }
        }
        app.registerActivityLifecycleCallbacks(watch)
        try {
            repeat(5) {
                rule.onNodeWithTag("tile:DASHBOARD:$board").performClick()
                waitText("Garden overview")
                back()
            }
        } finally { app.unregisterActivityLifecycleCallbacks(watch) }
        assertEquals(5, readers.size)
        // Once collected, none of the five closed readers is held: live activities are Home alone.
        assertEquals("closed readers still held", 0, held(readers))
        val live = Regex("""Activities:\s+(\d+)""").find(shell("dumpsys meminfo ${instrumentation.targetContext.packageName}"))
        assertEquals("live activities: Home and no open reader", 1, live!!.groupValues[1].toInt())
        // Nothing else moved: Home keeps its previews, and a reader still opens and closes.
        assertEquals(cards, previewCards())
        rule.onNodeWithTag("tile:DASHBOARD:$board").performClick()
        waitText("Garden overview")
        back()
        assertTrue(readerTasks().isEmpty())
    }
}
