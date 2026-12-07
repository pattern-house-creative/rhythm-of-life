package io.github.pattern_house_creative.rhythm.launcher

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.*
import org.junit.Before
import org.junit.Test
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicInteger

class EarlyReadsTest {
    private val origin = "https://household.example"
    private val board = "6d3c2a10-0000-4000-8000-0000000d0002"
    private val version = "/api/dashboards?id=$board"
    private val page = "/launcher-card.html"
    private val card = webDestination(origin, Tile(TileKind.PREVIEW, board), true)
    private val reader = webDestination(origin, Tile(TileKind.DASHBOARD, board))
    private var now = 1_000L
    private val asked = ConcurrentHashMap<String, AtomicInteger>()
    private val gates = ConcurrentHashMap<String, CompletableDeferred<Pair<String, ByteArray>?>>()

    @Before fun household() {
        EarlyReads.forget()
        EarlyReads.clock = { now }
        EarlyReads.cookiesFor = { "fixture" }
        // The household's version answer names version 3; any other read answers its own address.
        EarlyReads.versionOf = { body -> Regex("\"version\":(\\d+)").find(body.toString(Charsets.UTF_8))?.groupValues?.get(1)?.toInt() }
        EarlyReads.fetch = { _, path, _ ->
            asked.getOrPut(path) { AtomicInteger() }.incrementAndGet()
            if (gates.containsKey(path)) gates.getValue(path).await()
            else "application/json; charset=utf-8" to
                (if (path == version) "{\"dashboard\":{\"version\":3}}" else "{\"path\":\"$path\"}").toByteArray()
        }
        EarlyReads.fetchPage = { _, path, _ ->
            asked.getOrPut(path) { AtomicInteger() }.incrementAndGet()
            if (pageGate != null) pageGate!!.await()
            else EarlyReads.Page("text/html; charset=utf-8", "<p>$path</p>".toByteArray(), mapOf("X-Frame-Options" to "DENY"))
        }
    }
    private var pageGate: CompletableDeferred<EarlyReads.Page?>? = null
    @After fun clear() = EarlyReads.forget()

    private fun body(path: String, page: String = card) = EarlyReads.answer(origin, page, origin + path, "GET")?.body?.toString(Charsets.UTF_8)
    private fun settle() = runBlocking { kotlinx.coroutines.delay(80) }
    private fun paths(url: String) = EarlyReads.planFor(origin, url)?.reads?.map { it.path }

    @Test fun aCardAndAReaderAskForWhatTheirPagesAskForFirst() {
        assertEquals(listOf(page, "/api/instance", version), paths(card))
        assertEquals("card:$board", EarlyReads.planFor(origin, card)?.page)
        assertEquals("A card with its actions is the same card", "card:$board", EarlyReads.planFor(origin, "$card&actions=1")?.page)
        assertEquals(listOf("/api/instance", version), paths(reader))
        assertEquals("reader:$board", EarlyReads.planFor(origin, reader)?.page)
        // A star, the glucose reader, the sign-in, another household and a stray page read nothing ahead.
        for (url in listOf(webDestination(origin, Tile(TileKind.STAR, "notes:a")), webDestination(origin, Tile(TileKind.PREVIEW, BUILTIN_GLUCOSE), true),
            origin, "https://other.example/launcher-card.html#dashboard=$board", "$origin/index.html#dashboard=$board"))
            assertNull(url, paths(url))
        // The address is the one encodeURIComponent writes.
        assertEquals("a%20b%2Fc!~*'()%C3%A9", EarlyReads.component("a b/c!~*'()é"))
    }

    @Test fun theVersionLeadsToThatVersionsDataAtTheAddressThePageAsksFor() {
        EarlyReads.start(origin, EarlyReads.planFor(origin, card))
        settle()
        assertEquals(setOf(page, "/api/instance", version, "$version&version=3&data=1&preview=1"), asked.keys)
        EarlyReads.forget(); asked.clear()
        EarlyReads.start(origin, EarlyReads.planFor(origin, reader))
        settle()
        assertEquals(setOf("/api/instance", version, "$version&version=3&data=1"), asked.keys)
        // The data read is known before the page can see the version: its ask always finds it.
        assertNotNull(body(version, reader))
        assertEquals("{\"path\":\"$version&version=3&data=1\"}", body("$version&version=3&data=1", reader))
    }

    @Test fun eachAnswerGoesOnceToThePageItWasReadFor() {
        val data = "$version&version=3&data=1&preview=1"
        EarlyReads.start(origin, EarlyReads.planFor(origin, card))
        // Asked again before the first answers, or while fresh: nothing more is read.
        EarlyReads.start(origin, EarlyReads.planFor(origin, "$card&actions=1"))
        settle()
        EarlyReads.start(origin, EarlyReads.planFor(origin, card))
        settle()
        assertTrue(asked.toString(), asked.values.all { it.get() == 1 })
        // Another page (the same dashboard's reader) never gets the card's reads.
        assertNull(body("/api/instance", reader))
        assertNull(body(version, reader))
        assertEquals("{\"path\":\"$data\"}", body(data))
        assertNull("A second ask reads for itself", body(data))
        // The settings answer the page's first check only: its check again on a return asks the household.
        assertNotNull(body("/api/instance"))
        assertNull(body("/api/instance"))
        // Nothing for a POST, another household or a read never asked for.
        assertNull(EarlyReads.answer(origin, card, origin + version, "POST"))
        assertNull(EarlyReads.answer("https://other.example", card.replace(origin, "https://other.example"), "https://other.example$version", "GET"))
        assertNull(body("/api/graph"))
        assertNull(body("$version&version=2&data=1&preview=1"))
        assertNotNull(body(version))
        // One more pass after the change: nothing else was read.
        settle()
        assertTrue(asked.values.all { it.get() == 1 })
    }

    @Test fun anOldAnswerAndAFailureAreLeftForThePageToRead() {
        gates[version] = CompletableDeferred<Pair<String, ByteArray>?>().apply { complete(null) }
        EarlyReads.start(origin, EarlyReads.planFor(origin, card))
        settle()
        assertNull("A refused or failed read is never handed over", body(version))
        assertEquals("A failed version leads to no data read", setOf(page, "/api/instance", version), asked.keys)
        now += EarlyReads.FRESH_MS
        assertNull("An answer older than its freshness is not handed over", body("/api/instance"))
        // Asked again once stale, it is read again.
        gates.clear()
        EarlyReads.start(origin, EarlyReads.planFor(origin, card))
        settle()
        assertEquals(2, asked.getValue("/api/instance").get())
        assertNotNull(body("/api/instance"))
        assertNotNull(body("$version&version=3&data=1&preview=1"))
    }

    @Test fun aPageWaitsForAReadStillInFlight() {
        val data = "$version&version=3&data=1"
        val gate = CompletableDeferred<Pair<String, ByteArray>?>()
        gates[data] = gate
        EarlyReads.start(origin, EarlyReads.planFor(origin, reader))
        settle()
        val waited = Thread { assertEquals("late", body(data, reader)) }
        waited.start()
        Thread.sleep(100)
        assertTrue(waited.isAlive)
        gate.complete("application/json" to "late".toByteArray())
        waited.join(2000)
        assertFalse(waited.isAlive)
    }

    @Test fun lostAccessSignOutAndAnotherHouseholdForgetEverything() {
        val other = "https://other.example"
        EarlyReads.start(origin, EarlyReads.planFor(origin, card))
        EarlyReads.start(other, EarlyReads.planFor(other, card.replace(origin, other)))
        settle()
        HouseholdClient.forget(origin)
        assertTrue(EarlyReads.pending().none { it.startsWith("$origin|") })
        assertTrue(EarlyReads.pending().any { it.startsWith("$other|") })
        HouseholdClient.forget()
        assertTrue(EarlyReads.pending().isEmpty())
        assertNull(body("/api/instance"))
    }

    @Test fun waitingForTheVersionStillStartsItsDataBeforeReturning() {
        val gate = CompletableDeferred<Pair<String, ByteArray>?>()
        gates[version] = gate
        EarlyReads.start(origin, EarlyReads.planFor(origin, reader))
        val result = java.util.concurrent.CompletableFuture<String?>()
        val waiter = Thread { result.complete(body(version, reader)) }.apply { start() }
        val deadline = System.nanoTime() + java.util.concurrent.TimeUnit.SECONDS.toNanos(2)
        while (waiter.state != Thread.State.TIMED_WAITING && System.nanoTime() < deadline) Thread.yield()
        assertEquals(Thread.State.TIMED_WAITING, waiter.state)
        gate.complete("application/json" to "{\"version\":3}".toByteArray())
        assertNotNull(result.get(2, java.util.concurrent.TimeUnit.SECONDS))
        assertNotNull(body("$version&version=3&data=1", reader))
    }

    @Test fun aNewLoginMakesFreshReadsOfTheSamePage() {
        EarlyReads.start(origin, EarlyReads.planFor(origin, card))
        settle()
        EarlyReads.cookiesFor = { "next fixture login" }
        assertNull(body(version))
        assertNull(body("$version&version=3&data=1&preview=1"))
        EarlyReads.start(origin, EarlyReads.planFor(origin, card))
        assertNotNull(body(version))
    }

    @Test fun aCardsOwnPageIsHandedOverOnceWithTheHeadersItKeeps() {
        EarlyReads.start(origin, EarlyReads.planFor(origin, card))
        settle()
        // The reader is another page: it never gets the card's document.
        assertNull(EarlyReads.answer(origin, reader, origin + page, "GET"))
        val answer = EarlyReads.answer(origin, "$card&actions=1", origin + page, "GET")
        assertEquals("<p>$page</p>", answer?.body?.toString(Charsets.UTF_8))
        assertEquals("text/html; charset=utf-8", answer?.type)
        assertEquals(mapOf("X-Frame-Options" to "DENY"), answer?.headers)
        assertNull("A reload of the page reads it itself", EarlyReads.answer(origin, card, origin + page, "GET"))
        // A page the household did not answer with plain HTML is the WebView's own to read.
        EarlyReads.forget(); pageGate = CompletableDeferred<EarlyReads.Page?>().apply { complete(null) }
        EarlyReads.start(origin, EarlyReads.planFor(origin, card))
        settle()
        assertNull(EarlyReads.answer(origin, card, origin + page, "GET"))
        assertNotNull("The card's reads still go ahead", body(version))
    }

    @Test fun aPageReadAheadKeepsTheHouseholdsHeadersButNotTheTransfers() {
        val kept = HouseholdClient.pageHeaders(mapOf(null to listOf("HTTP/1.1 200 OK"),
            "Content-Security-Policy" to listOf("default-src 'self'", "frame-ancestors 'none'"),
            "X-Content-Type-Options" to listOf("nosniff"), "Referrer-Policy" to listOf("no-referrer"),
            "Content-Type" to listOf("text/html"), "Content-Length" to listOf("812"), "Cache-Control" to listOf("no-cache"),
            "ETag" to listOf("\"a\""), "Vary" to listOf("Accept-Encoding"), "set-cookie" to listOf("a=b"),
            "X-Android-Received-Millis" to listOf("1"), "Strict-Transport-Security" to listOf("max-age=1"), "X-Empty" to emptyList()))
        assertEquals(mapOf("Content-Security-Policy" to "default-src 'self', frame-ancestors 'none'",
            "X-Content-Type-Options" to "nosniff", "Referrer-Policy" to "no-referrer"), kept)
    }

    @Test fun homeAsksForItsPreviewsOncePerProcess() {
        // The flag belongs to the process: the first ask in this test run may have come from another test.
        EarlyReads.firstHome()
        assertFalse(EarlyReads.firstHome())
    }
}
