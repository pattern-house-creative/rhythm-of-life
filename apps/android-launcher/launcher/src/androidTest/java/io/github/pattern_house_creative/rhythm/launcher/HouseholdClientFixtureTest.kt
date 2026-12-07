package io.github.pattern_house_creative.rhythm.launcher

import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.runBlocking
import org.junit.*
import org.junit.Assert.*
import java.net.URL

class HouseholdClientFixtureTest {
    private var active=false
    private val arguments = InstrumentationRegistry.getArguments()
    private val host = if (arguments.getString("fixtureLoopback") == "true") "127.0.0.1" else "10.0.2.2"
    private val origin = "https://$host:${arguments.getString("fixturePort", "9443")}"
    @Before fun boundary() {
        Assume.assumeTrue(InstrumentationRegistry.getInstrumentation().targetContext.packageName.endsWith(".fixture"))
        assertTrue(android.os.Build.FINGERPRINT.contains("generic")||android.os.Build.MODEL.contains("sdk"));active=true
    }
    private fun mode(value:String) { HouseholdClient.forget(); URL("$origin/__fixture/control?mode=$value").openConnection().apply { connectTimeout=3000;readTimeout=3000 }.getInputStream().use{it.readBytes()} }
    @After fun reset(){ if(active) mode("normal") }
    @Test fun quickCaptureVerifiesTheScopeAndDeduplicatesRetries() = runBlocking {
        mode("normal")
        val client = HouseholdClient(origin)
        val before = org.json.JSONObject(URL("$origin/__fixture/state").readText()).getInt("captures")
        val note = CaptureDraft("Synthetic garden note")
        val task = CaptureDraft("Water the synthetic garden", CaptureKind.TASK)
        val idea = CaptureDraft("A synthetic garden idea", CaptureKind.IDEA)
        val project = client.captureProjects().single()
        val backlog = CaptureDraft("Plant the synthetic garden", CaptureKind.TASK, project)
        assertEquals("private", client.captureScope())
        client.capture(note, "private"); client.capture(note, "private"); client.capture(task, "private")
        client.capture(idea, "private")
        client.capture(backlog, project.scope); client.capture(backlog, project.scope)
        assertEquals(before + 4, org.json.JSONObject(URL("$origin/__fixture/state").readText()).getInt("captures"))
        mode("denied")
        assertTrue(runCatching { client.capture(task, "private") }.exceptionOrNull() is HouseholdAccessDenied)
    }

    @Test fun dashboardsArriveBeforeSlowGraphAndSurviveGraphFailure()=runBlocking {
        mode("graph-slow")
        var delivered=0L;val start=android.os.SystemClock.elapsedRealtime()
        val loaded=HouseholdClient(origin).load { assertEquals(2,it.dashboards.size);assertTrue(it.previewsReady);delivered=android.os.SystemClock.elapsedRealtime() }
        assertEquals(10,loaded.stars.size);assertTrue(delivered>=start)
        assertTrue("Graph must still be in flight after previews are ready",android.os.SystemClock.elapsedRealtime()-delivered>=1300)
        mode("graph-error")
        val partial=HouseholdClient(origin).load()
        assertEquals(2,partial.dashboards.size);assertTrue(partial.stars.isEmpty());assertTrue(partial.warning.contains("Sky unavailable"))
        mode("boards-error")
        val sky=HouseholdClient(origin).load()
        assertTrue(sky.dashboards.isEmpty());assertEquals(10,sky.stars.size);assertTrue(sky.warning.contains("Dashboard previews unavailable"))
    }
    @Test fun rediscoveryDropsAnItemThatWentPrivateWithTheSameDashboardList() = runBlocking {
        mode("normal")
        val client = HouseholdClient(origin) { 100L }
        val before = client.load()
        assertEquals(10, before.stars.size)
        assertTrue(client.search("Garden plan").items.any { it.id == before.stars.first().id })
        mode("collection-private")
        val after = client.load()
        assertEquals(before.dashboards, after.dashboards)
        assertEquals(9, after.stars.size)
        val removed = (before.stars.map { it.id } - after.stars.map { it.id }.toSet()).single()
        assertFalse(after.links.any { it.from == removed || it.to == removed })
        assertTrue(client.search("Garden plan").items.isEmpty())
        mode("denied")
        assertTrue(runCatching { client.load() }.exceptionOrNull() is HouseholdAccessDenied)
    }

    @Test fun graphAccessDenialFailsClosedAndOldCompanionCannotSeedPreviews()=runBlocking {
        mode("graph-denied")
        assertTrue(runCatching { HouseholdClient(origin).load() }.isFailure)
        mode("old")
        val old=HouseholdClient(origin).load()
        assertFalse(old.previewsReady);assertTrue(old.warning.contains("update or access"))
    }
}
