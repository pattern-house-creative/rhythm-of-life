package io.github.pattern_house_creative.rhythm.launcher

import android.content.Intent
import android.os.SystemClock
import android.view.WindowManager
import android.webkit.CookieManager
import androidx.test.platform.app.InstrumentationRegistry
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.*
import org.junit.Assume
import org.junit.Before
import org.junit.Test
import java.net.URL
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

/**
 * Locked things on the launcher (VaultActivity.kt; docs/security.md, Locked things), against the fixture install's
 * vault stand-in (tests/fixture-vault.mjs): each made-up adult opens their own locked note and file with their
 * passphrase through the APK's own page and vault code, alex locks a Private note there and the request carries no word
 * of it, leaving the page drops the key, and no session, the other adult or a refused session opens nothing.
 */
class VaultFixtureTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val context = instrumentation.targetContext
    private val port = InstrumentationRegistry.getArguments().getString("fixturePort", "9443").toInt()
    private val host = if (InstrumentationRegistry.getArguments().getString("fixtureLoopback") == "true") "127.0.0.1" else "10.0.2.2"
    private val origin = "https://$host:$port"
    private lateinit var store: LauncherStore
    private var savedOrigin = ""
    private var active = false

    @Before fun start() {
        Assume.assumeTrue(context.packageName.endsWith(".fixture"))
        assertTrue(android.os.Build.FINGERPRINT.contains("generic") || android.os.Build.MODEL.contains("sdk"))
        active = true
        store = LauncherStore(context)
        savedOrigin = store.origin
        store.origin = origin
        fixture("/__fixture/control?mode=normal")
        fixture("/__fixture/vault?reset=1")
    }
    @After fun finish() {
        if (!active) return
        as_(null)
        fixture("/__fixture/control?mode=normal")
        store.origin = savedOrigin
    }

    private fun fixture(path: String) = URL("$origin$path").openConnection().run {
        connectTimeout = 5000; readTimeout = 20000; getInputStream().use { it.readBytes().toString(Charsets.UTF_8) }
    }
    private fun as_(person: String?) = instrumentation.runOnMainSync {
        val cookies = CookieManager.getInstance()
        cookies.setCookie(origin, if (person == null) "rhythm-fixture-vault=; Max-Age=0" else "rhythm-fixture-vault=$person; Secure")
        cookies.flush()
    }
    private fun launch(): VaultActivity =
        instrumentation.startActivitySync(Intent(context, VaultActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) as VaultActivity

    /** Runs a script in the page and gives its result as JSON text. */
    private fun VaultActivity.js(script: String): String {
        val latch = CountDownLatch(1)
        var result = "null"
        runOnUiThread { web.evaluateJavascript("(function(){ return $script; })()") { result = it; latch.countDown() } }
        assertTrue("the page didn't answer", latch.await(10, TimeUnit.SECONDS))
        return result
    }
    private fun VaultActivity.text(id: String) = JSONObject("{\"v\":${js("document.getElementById('$id') ? document.getElementById('$id').innerText : ''")}}").getString("v")
    private fun VaultActivity.waitFor(what: String, timeout: Long = 30000, check: VaultActivity.() -> Boolean) {
        val end = SystemClock.uptimeMillis() + timeout
        while (!check()) {
            assertTrue("timed out waiting for $what: ${text("said")}", SystemClock.uptimeMillis() < end)
            Thread.sleep(200)
        }
    }
    private fun VaultActivity.open(passphrase: String) {
        waitFor("the passphrase field") { js("!document.getElementById('open-form').hidden") == "true" }
        js("(document.getElementById('passphrase').value = ${JSONObject.quote(passphrase)}, document.getElementById('open').click(), true)")
    }
    private fun VaultActivity.rows(list: String): List<String> {
        val raw = js("JSON.stringify([...document.querySelectorAll('#$list li[data-id]')].map(li => li.dataset.id))")
        val array = org.json.JSONArray(JSONObject("{\"v\":$raw}").getString("v"))
        return (0 until array.length()).map { array.getString(it) }
    }
    private fun VaultActivity.openRow(id: String) =
        js("(document.querySelector('#locked li[data-id=\"$id\"] button').click(), true)")
    // What Home and the Home gesture do: the page stops, and stopping ends it with its key.
    private fun VaultActivity.leave() {
        context.startActivity(Intent(context, MainActivity::class.java).setAction(Intent.ACTION_MAIN)
            .addCategory(Intent.CATEGORY_HOME).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        val end = SystemClock.uptimeMillis() + 15000
        while (!isDestroyed) { assertTrue(SystemClock.uptimeMillis() < end); Thread.sleep(100) }
    }

    @Test fun eachAdultOpensTheirOwnLockedThingsAndAlexLocksANoteWithTheLaunchersOwnCode() {
        as_("alex")
        var page = launch()
        // What is open is never captured in a screenshot or Recents.
        assertNotEquals(0, page.window.attributes.flags and WindowManager.LayoutParams.FLAG_SECURE)
        page.open("not the passphrase")
        page.waitFor("the wrong passphrase refused") { text("said").contains("didn’t open your vault") }
        page.open("DEMO alex launcher passphrase")
        page.waitFor("alex's locked things") { rows("locked").size == 2 }
        val (note, file) = page.rows("locked")
        assertEquals(listOf("6b1f0c3e-2a4d-4e8f-9a1b-3c5d7e9f1a20", "6b1f0c3e-2a4d-4e8f-9a1b-3c5d7e9f1a21"), listOf(note, file))
        // Listed as a lock mark, its kind and its dates: no word of it until it is opened.
        assertFalse(page.text("locked").contains("DEMO-LAUNCHER"))
        page.openRow(note)
        page.waitFor("alex's note opened") { text("opened").contains("DEMO-LAUNCHER-NOTE-alex the gate code is 2468") }
        page.openRow(file)
        page.waitFor("alex's file opened") { text("opened").contains("DEMO-LAUNCHER-FILE-alex boiler service on Friday") }
        assertTrue(page.text("opened").contains("DEMO alex boiler.txt"))

        // A note a connected source keeps in step is listed without Lock, with the engine's reason; asking carried ids only.
        val plain = "6b1f0c3e-2a4d-4e8f-9a1b-3c5d7e9f1a23"
        val kept = "6b1f0c3e-2a4d-4e8f-9a1b-3c5d7e9f1a24"
        page.waitFor("alex's two notes") { rows("notes") == listOf(plain, kept) && js("!!document.querySelector('#notes li[data-id=\"$plain\"] button')") == "true" }
        assertEquals("false", page.js("!!document.querySelector('#notes li[data-id=\"$kept\"] button')"))
        assertTrue(page.text("notes").contains("Can’t be locked: It is kept in step with a connected source, which would bring it back"))
        val asked = JSONObject(fixture("/__fixture/vault")).getJSONArray("asked")
        assertEquals("[\"ids\",\"op\"]", asked.getJSONObject(0).getJSONArray("keys").toString())
        assertEquals("[\"$plain\",\"$kept\"]", asked.getJSONObject(0).getJSONArray("ids").toString())

        // Lock a Private note here: the request carries only ciphertext, and it is listed locked at once.
        page.js("(document.querySelector('#notes li[data-id=\"$plain\"] button').click(), true)")
        page.waitFor("the new lock") { rows("locked").size == 3 }
        val locks = JSONObject(fixture("/__fixture/vault")).getJSONArray("locks")
        assertEquals(1, locks.length())
        assertEquals("alex", locks.getJSONObject(0).getString("person"))
        assertFalse("the lock carried a word of the note", locks.getJSONObject(0).getBoolean("carriedWords"))
        assertEquals("[\"ciphertext\",\"expected\",\"id\",\"op\"]", locks.getJSONObject(0).getJSONArray("keys").toString())
        page.openRow(plain)
        page.waitFor("the note locked here opened") { text("opened").contains("DEMO-LAUNCHER-PLAIN-alex") }
        page.waitFor("only the kept note left to lock") { rows("notes") == listOf(kept) }

        // Leaving the page drops the key: coming back asks for the passphrase again.
        page.leave()
        page = launch()
        page.waitFor("the passphrase asked again") { js("!document.getElementById('open-form').hidden") == "true" }
        assertTrue(page.rows("locked").isEmpty())
        page.leave()

        // sam opens sam's own, and nothing of alex's is listed or opens with sam's key.
        as_("sam")
        page = launch()
        page.open("DEMO sam launcher passphrase")
        page.waitFor("sam's locked note") { rows("locked") == listOf("6b1f0c3e-2a4d-4e8f-9a1b-3c5d7e9f1a22") }
        page.openRow("6b1f0c3e-2a4d-4e8f-9a1b-3c5d7e9f1a22")
        page.waitFor("sam's note opened") { text("opened").contains("DEMO-LAUNCHER-NOTE-sam") }
        assertTrue(page.rows("notes").isEmpty())
        page.leave()
    }

    @Test fun noSessionOrARefusedSessionOpensNothing() {
        as_(null)
        var page = launch()
        page.waitFor("the page says it can't open") { text("said").contains("own signed-in session") }
        assertEquals("true", page.js("document.getElementById('open-form').hidden"))
        page.leave()
        as_("alex")
        fixture("/__fixture/control?mode=denied")
        page = launch()
        page.waitFor("a refused session") { text("said").contains("own signed-in session") || text("said").contains("No answer") }
        assertEquals("true", page.js("document.getElementById('open-form').hidden"))
        page.leave()
    }

    @Test fun thePageReachesOnlyItsOwnFilesAndTheVaultsRequests() {
        assertTrue(VaultActivity.memoryRead("{\"op\":\"list\",\"scope\":\"private\"}"))
        assertTrue(VaultActivity.memoryRead("{\"op\":\"get\",\"id\":\"6b1f0c3e-2a4d-4e8f-9a1b-3c5d7e9f1a23\"}"))
        for (body in listOf("{\"op\":\"list\"}", "{\"op\":\"list\",\"scope\":\"shared\"}", "{\"op\":\"capture\",\"content\":\"x\"}",
                "{\"op\":\"forget\",\"id\":\"6b1f0c3e-2a4d-4e8f-9a1b-3c5d7e9f1a23\"}", "not json"))
            assertFalse(body, VaultActivity.memoryRead(body))
        val assets = context.assets
        assertEquals(200, VaultActivity.serve(assets, android.net.Uri.parse("${VaultActivity.PAGE}/crypto.js"), "GET").statusCode)
        for (url in listOf("${VaultActivity.PAGE}/../AndroidManifest.xml", "${VaultActivity.PAGE}/fonts/x.ttf",
                "https://household.example.invalid/vault.js", "http://vault.rhythm.invalid/index.html", "${VaultActivity.PAGE}/index.html?x=1"))
            assertEquals(url, 404, VaultActivity.serve(assets, android.net.Uri.parse(url), "GET").statusCode)
        assertEquals(404, VaultActivity.serve(assets, android.net.Uri.parse("${VaultActivity.PAGE}/index.html"), "POST").statusCode)
    }
}
