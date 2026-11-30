package io.github.pattern_house_creative.rhythm.launcher

import android.os.SystemClock
import android.webkit.WebResourceResponse
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import java.io.ByteArrayInputStream
import java.util.concurrent.CompletableFuture
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit

/**
 * The reads a launcher page asks for first, asked for by the launcher before the page exists (docs/dev/performance.md,
 * the launcher's order of reads): a Home preview's while Home starts, a reader's as it opens. Each is the same GET the
 * page makes (launcherCard.tsx and launcherPage.tsx ask for the install's settings and a dashboard's version, then that
 * version's data), read with the household's own cookie. Each belongs to the one page it was read for (a dashboard's
 * card, or its reader): when that page then asks, its WebView is answered with the read already made ([RestrictedWeb]'s
 * request check), once. A second ask (a page checking the household again on a return, a refresh, Try again), another
 * page's ask and anything not read here go to the household as before.
 *
 * Only a 200 JSON answer is ever handed over, and only for [FRESH_MS] after it arrived; anything else (lost access, an
 * error, a redirect to a sign-in, an old answer) is left for the page to read itself, so it sees what the household
 * says now. Lost access, a sign-out, going offline and another household address forget everything here ([forget]).
 */
internal object EarlyReads {
    /** How long an answer may wait for its page. A page asks within a second or two of its read. */
    const val FRESH_MS = 15_000L
    private const val INSTANCE = "/api/instance"
    /** How long a page waits for a read still in flight before it reads for itself. */
    private const val WAIT_MS = 30_000L

    internal class Answer(val type: String, val body: ByteArray, val at: Long)
    private class Read(val origin: String, val future: CompletableFuture<Answer?>, val started: Long)

    private val reads = ConcurrentHashMap<String, Read>()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    internal var clock: () -> Long = SystemClock::elapsedRealtime
    /** One read: its content type and body when the household answered 200 with JSON, else null. */
    internal var fetch: suspend (origin: String, path: String) -> Pair<String, ByteArray>? = { origin, path -> HouseholdClient(origin).early(path) }

    /** A read made ahead of a page, and the one its answer leads to (a version's data, once the version is known). */
    internal class Ahead(val path: String, val next: ((ByteArray) -> String?)? = null)
    /** The version a dashboard read names, or null. */
    internal var versionOf: (ByteArray) -> Int? = { body ->
        runCatching { org.json.JSONObject(body.toString(Charsets.UTF_8)).getJSONObject("dashboard").getInt("version") }
            .getOrNull()?.takeIf { it in 1..10_000 }
    }

    /** One page's reads ahead: the page they belong to ("card:<id>" or "reader:<id>") and the reads. */
    internal class Plan(val page: String, val reads: List<Ahead>)

    /** What a card for [dashboard] asks for first: the household's settings, the latest version, then its preview data. */
    fun cardReads(dashboard: String) = Plan("card:$dashboard", dashboardReads(dashboard, "&data=1&preview=1"))
    /** What the reader asks for first for [dashboard]: the settings, the latest version, then all of its data. */
    fun readerReads(dashboard: String) = Plan("reader:$dashboard", dashboardReads(dashboard, "&data=1"))
    // The addresses the pages' own reads use (apiClient.ts dashboardPath), so an answer read here matches the page's ask.
    private fun dashboardReads(id: String, data: String): List<Ahead> {
        val version = "/api/dashboards?id=" + component(id)
        return listOf(Ahead(INSTANCE), Ahead(version) { body -> versionOf(body)?.let { "$version&version=$it$data" } })
    }
    /** JavaScript's encodeURIComponent, which the pages' reads use (apiClient.ts), so both name the same address. */
    internal fun component(value: String): String = buildString {
        for (byte in value.toByteArray(Charsets.UTF_8)) {
            val c = (byte.toInt() and 0xff).toChar()
            if (c in 'A'..'Z' || c in 'a'..'z' || c in '0'..'9' || c in "-_.!~*'()") append(c)
            else append('%').append("0123456789ABCDEF"[c.code shr 4]).append("0123456789ABCDEF"[c.code and 15])
        }
    }
    /** What the launcher page at [url] asks for first: a dashboard card's or a dashboard reader's reads, else null. */
    fun planFor(origin: String, url: String): Plan? {
        if (!sameOrigin(origin, url)) return null
        val page = url.removePrefix(origin).substringBefore('#')
        val fragment = url.substringAfter('#', "")
        val card = Regex("^dashboard=([^&]{1,3000})(&actions=1)?$").find(fragment)
        val reader = Regex("^rhythm-launcher=dashboard:(.{1,3000})$").find(fragment)
        val id = runCatching { java.net.URLDecoder.decode((card ?: reader)!!.groupValues[1].replace("+", "%2B"), "UTF-8") }.getOrNull()
            ?.takeIf { it.isNotBlank() && it.length <= 1000 && it.none { c -> c < ' ' } } ?: return null
        return when {
            card != null && page == "/launcher-card.html" -> cardReads(id)
            reader != null && page == "/$LAUNCHER_READER" -> readerReads(id)
            else -> null
        }
    }
    private fun key(origin: String, page: String, path: String) = "$origin|$page|$path"

    /** Starts each of [plan]'s reads not in flight or answered recently for its page, and each read an answer leads to. */
    fun start(origin: String, plan: Plan?) {
        if (plan == null || householdOrigin(origin) != origin) return
        val now = clock()
        for (read in plan.reads) {
            val key = key(origin, plan.page, read.path)
            val kept = reads[key]
            if (kept != null && (!kept.future.isDone || kept.future.getNow(null)?.let { now - it.at < FRESH_MS } == true)) continue
            val flight = Read(origin, CompletableFuture(), now)
            reads[key] = flight
            scope.launch {
                val answer = try { fetch(origin, read.path)?.let { (type, body) -> Answer(type, body, clock()) } }
                    catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (_: Exception) { null }
                // What it leads to is asked for before the page can see this answer, so the page's next ask finds it.
                if (answer != null && reads[key] === flight)
                    read.next?.invoke(answer.body)?.let { start(origin, Plan(plan.page, listOf(Ahead(it)))) }
                flight.future.complete(answer)
                if (answer == null) reads.remove(key, flight)
                // An answer no page took in time is let go, so a large read is not held for nothing.
                else { kotlinx.coroutines.delay(FRESH_MS); reads.remove(key, flight) }
            }
        }
    }

    /** The answer read ahead for the GET of [url] by the page at [pageUrl] on [origin], at most once; null: the page reads it. */
    fun take(origin: String, pageUrl: String, url: String, method: String): WebResourceResponse? {
        val answer = answer(origin, pageUrl, url, method) ?: return null
        return WebResourceResponse(answer.type.substringBefore(';').trim(), "utf-8", 200, "OK",
            mapOf("Content-Type" to answer.type, "Cache-Control" to "private, no-store, max-age=0"),
            ByteArrayInputStream(answer.body))
    }

    internal fun answer(origin: String, pageUrl: String, url: String, method: String): Answer? {
        if (method != "GET" || !sameOrigin(origin, url)) return null
        val page = planFor(origin, pageUrl)?.page ?: return null
        val read = reads.remove(key(origin, page, url.removePrefix(origin).substringBefore('#'))) ?: return null
        val answer = try {
            read.future.get(maxOf(0L, read.started + WAIT_MS - clock()), TimeUnit.MILLISECONDS)
        } catch (_: Exception) { null } ?: return null
        return answer.takeIf { clock() - it.at < FRESH_MS }
    }

    private val homeStarted = java.util.concurrent.atomic.AtomicBoolean(false)
    /** True the first time Home asks in this process: its previews' pages are new then, never on a return. */
    fun firstHome() = homeStarted.compareAndSet(false, true)

    /** Forgets every read for [origin] (all of them without one). */
    fun forget(origin: String? = null) {
        reads.entries.removeIf { origin == null || it.value.origin == origin }
    }

    internal fun pending() = reads.keys.toSet()
}
