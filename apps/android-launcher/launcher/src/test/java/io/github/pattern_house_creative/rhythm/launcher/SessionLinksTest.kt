package io.github.pattern_house_creative.rhythm.launcher

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class SessionLinksTest {
    private val household = listOf("https://app.t3.example.invalid/threads/env-demo/")

    @Test fun aLinkTheHouseholdVouchesForOpens() {
        listOf(
            "https://app.t3.example.invalid/threads/env-demo/thread-1",
            "https://APP.t3.example.invalid/threads/env-demo/thread-1",
            "https://app.t3.example.invalid:443/threads/env-demo/thread-1",
            // T3's thread ids, escaped as the engine escapes them (Uri.EscapeDataString).
            "https://app.t3.example.invalid/threads/env-demo/mcp%3Alaunch%3A0123abcd",
            "https://app.t3.example.invalid/threads/env-demo/00000000-0000-4000-8000-000000000001",
        ).forEach {
            assertTrue(it, mayBeSessionLink(it))
            assertTrue(it, isSessionLink(it, household))
        }
        // An app address with a path and a port of its own, and an environment id with escapes.
        val own = listOf("https://t3.example.invalid:8443/web/threads/env%3Ademo/")
        assertTrue(isSessionLink("https://t3.example.invalid:8443/web/threads/env%3Ademo/t1", own))
    }

    @Test fun anyOtherAddressIsStillRefused() {
        listOf(
            "https://elsewhere.example.invalid/threads/env-demo/thread-1",
            "https://app.t3.example.invalid.elsewhere.example/threads/env-demo/thread-1",
            "http://app.t3.example.invalid/threads/env-demo/thread-1",
            "https://app.t3.example.invalid:8443/threads/env-demo/thread-1",
            "https://user@app.t3.example.invalid/threads/env-demo/thread-1",
            "https://app.t3.example.invalid/threads/env-other/thread-1",
            "https://app.t3.example.invalid/threads/env-demo/",
            "https://app.t3.example.invalid/threads/env-demo/thread-1/",
            "https://app.t3.example.invalid/threads/env-demo/thread-1/more",
            "https://app.t3.example.invalid/threads/env-demo/thread-1?next=https://elsewhere.example.invalid",
            "https://app.t3.example.invalid/threads/env-demo/thread-1#fragment",
            "https://app.t3.example.invalid/threads/env-demo/..",
            "https://app.t3.example.invalid/threads/env-demo/%2e%2E",
            "https://app.t3.example.invalid/threads/env-demo/.",
            "https://app.t3.example.invalid/threads/env-demo/a b",
            "https://app.t3.example.invalid/settings",
            "intent://app.t3.example.invalid/threads/env-demo/thread-1#Intent;scheme=https;end",
            "javascript:alert(1)",
            "",
        ).forEach { assertFalse(it, isSessionLink(it, household)) }
        // Nothing vouched for, nothing opens.
        assertFalse(isSessionLink("https://app.t3.example.invalid/threads/env-demo/thread-1", emptyList()))
    }

    @Test fun onlyAnAddressThatReadsAsWhereLinksStartCounts() {
        assertTrue(isLinkPrefix("https://app.t3.example.invalid/threads/env-demo/"))
        assertTrue(isLinkPrefix("https://t3.example.invalid:8443/web/threads/env%3Ademo/"))
        listOf(
            "http://app.t3.example.invalid/threads/env-demo/",
            "https://app.t3.example.invalid/threads/env-demo",
            "https://app.t3.example.invalid/threads/",
            "https://app.t3.example.invalid/",
            "https://app.t3.example.invalid/elsewhere/env-demo/",
            "https://app.t3.example.invalid/threads/../",
            "https://app.t3.example.invalid//threads/env-demo/",
            "https://user@app.t3.example.invalid/threads/env-demo/",
            "https://app.t3.example.invalid/threads/env-demo/?x=1",
            "https://app.t3.example.invalid/threads/env-demo/#x",
            "https://app.t3.example.invalid/threads/" + "e".repeat(1000) + "/",
        ).forEach { assertFalse(it, isLinkPrefix(it)) }
        // A prefix that does not read as one vouches for nothing, even a link under it.
        assertFalse(isSessionLink("https://app.t3.example.invalid/elsewhere/env-demo/t1", listOf("https://app.t3.example.invalid/elsewhere/env-demo/")))
    }

    @Test fun onlyAShapeLikeASessionLinkAsksTheHousehold() {
        listOf(
            "https://elsewhere.example.invalid/page",
            "https://docs.google.com/document/d/example/edit",
            "https://app.t3.example.invalid/threads/env-demo/thread-1?x=1",
            "http://app.t3.example.invalid/threads/env-demo/thread-1",
        ).forEach { assertFalse(it, mayBeSessionLink(it)) }
    }
}
