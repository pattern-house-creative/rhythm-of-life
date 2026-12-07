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
    private const val CARD_PAGE = "/launcher-card.html"
    /** How long a page waits for a read still in flight before it reads for itself. */
    private const val WAIT_MS = 30_000L

    internal class Answer(val type: String, val body: ByteArray, val at: Long, val viewer: ByteArray,
        val headers: Map<String, String> = emptyMap())
    /** A launcher page read ahead: its content type, body and the headers it keeps (HouseholdClient.pageHeaders). */
    internal class Page(val type: String, val body: ByteArray, val headers: Map<String, String>)
    private class Read(val origin: String, val started: Long) {
        val future = CompletableFuture<Answer?>()
        val taken = java.util.concurrent.atomic.AtomicBoolean(false)
    }

    private val reads = ConcurrentHashMap<String, Read>()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    internal var clock: () -> Long = SystemClock::elapsedRealtime
    // Compare the WebView's current cookie jar without keeping cookie contents in the read cache.
    internal var cookiesFor: (String) -> String? = { origin ->
        runCatching { withWebProvider { android.webkit.CookieManager.getInstance().getCookie(origin) }.orEmpty() }.getOrNull()
    }
    private fun viewer(cookies: String): ByteArray =
        java.security.MessageDigest.getInstance("SHA-256").digest(cookies.toByteArray(Charsets.UTF_8))
    /** One read: its content type and body when the household answered 200 with JSON, else null. */
    internal var fetch: suspend (origin: String, path: String, cookies: String) -> Pair<String, ByteArray>? =
        { origin, path, cookies -> HouseholdClient(origin).early(path, cookies) }
    /** A page's own document: 200 HTML that sets no cookie, else null (HouseholdClient.earlyPage). */
    internal var fetchPage: suspend (origin: String, path: String, cookies: String) -> Page? =
        { origin, path, cookies -> HouseholdClient(origin).earlyPage(path, cookies) }

    /**
     * A read made ahead of a page, and the one its answer leads to (a version's data, once the version is known).
     * [page]: the page's own document rather than one of its reads.
     */
    internal class Ahead(val path: String, val page: Boolean = false, val next: ((ByteArray) -> String?)? = null)
    /** The version a dashboard read names, or null. */
    internal var versionOf: (ByteArray) -> Int? = { body ->
        runCatching { org.json.JSONObject(body.toString(Charsets.UTF_8)).getJSONObject("dashboard").getInt("version") }
            .getOrNull()?.takeIf { it in 1..10_000 }
    }

    /** One page's reads ahead: the page they belong to ("card:<id>" or "reader:<id>") and the reads. */
    internal class Plan(val page: String, val reads: List<Ahead>)

    /**
     * What a card for [dashboard] asks for first: the card page itself, the household's settings, the latest version, then
     * its preview data. With the page read here too, a card that opens as Home starts needs no connection of its own
     * before it draws: its scripts and styles come from the WebView's cache.
     */
    fun cardReads(dashboard: String) =
        Plan("card:$dashboard", listOf(Ahead(CARD_PAGE, page = true)) + dashboardReads(dashboard, "&data=1&preview=1"))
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
            card != null && page == CARD_PAGE -> cardReads(id)
            reader != null && page == "/$LAUNCHER_READER" -> readerReads(id)
            else -> null
        }
    }
    private fun key(origin: String, page: String, path: String) = "$origin|$page|$path"

    /** Starts each of [plan]'s reads not in flight or answered recently for its page, and each read an answer leads to. */
    fun start(origin: String, plan: Plan?) {
        if (plan == null || householdOrigin(origin) != origin) return
        startReads(origin, plan)
    }

    @Synchronized private fun startReads(origin: String, plan: Plan) {
        val now = clock()
        for (read in plan.reads) {
            val key = key(origin, plan.page, read.path)
            val kept = reads[key]
            if (kept != null && (!kept.future.isDone || kept.future.getNow(null)?.let { now - it.at < FRESH_MS } == true)) continue
            val flight = Read(origin, now)
            reads[key] = flight
            scope.launch {
                // CookieManager may initialize WebView on first use. Keep it off Home's UI thread.
                val cookies = cookiesFor(origin)
                val answer = try { cookies?.let { sent ->
                    if (read.page) fetchPage(origin, read.path, sent)?.let { Answer(it.type, it.body, clock(), viewer(sent), it.headers) }
                    else fetch(origin, read.path, sent)?.let { (type, body) -> Answer(type, body, clock(), viewer(sent)) }
                } }
                    catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (_: Exception) { null }
                // What it leads to is asked for before the page can see this answer, so the page's next ask finds it.
                synchronized(this@EarlyReads) {
                    if (answer != null && reads[key] === flight)
                        read.next?.invoke(answer.body)?.let { startReads(origin, Plan(plan.page, listOf(Ahead(it)))) }
                    flight.future.complete(answer.takeIf { reads[key] === flight })
                }
                if (answer == null) reads.remove(key, flight)
                // An answer no page took in time is let go, so a large read is not held for nothing.
                else { kotlinx.coroutines.delay(FRESH_MS); reads.remove(key, flight) }
            }
        }
    }

    /** The answer read ahead for the GET of [url] by the page at [pageUrl] on [origin], at most once; null: the page reads it. */
    fun take(origin: String, pageUrl: String, url: String, method: String): WebResourceResponse? {
        val answer = answer(origin, pageUrl, url, method) ?: return null
        val charset = Regex("charset=\"?([A-Za-z0-9._-]{1,40})", RegexOption.IGNORE_CASE).find(answer.type)?.groupValues?.get(1) ?: "utf-8"
        return WebResourceResponse(answer.type.substringBefore(';').trim(), charset, 200, "OK",
            answer.headers + mapOf("Content-Type" to answer.type, "Cache-Control" to "private, no-store, max-age=0"),
            ByteArrayInputStream(answer.body))
    }

    internal fun answer(origin: String, pageUrl: String, url: String, method: String): Answer? {
        if (method != "GET" || !sameOrigin(origin, url)) return null
        val page = planFor(origin, pageUrl)?.page ?: return null
        val key = key(origin, page, url.removePrefix(origin).substringBefore('#'))
        val read = reads[key] ?: return null
        if (!read.taken.compareAndSet(false, true)) return null
        val answer = try {
            read.future.get(maxOf(0L, read.started + WAIT_MS - clock()), TimeUnit.MILLISECONDS)
        } catch (_: Exception) { null }
        val viewer = answer?.let { cookiesFor(origin)?.let(::viewer) }
        return synchronized(this) {
            val current = reads.remove(key, read)
            answer?.takeIf { current && viewer != null && it.viewer.contentEquals(viewer) && clock() - it.at < FRESH_MS }
        }
    }

    private val homeStarted = java.util.concurrent.atomic.AtomicBoolean(false)
    /** True the first time Home asks in this process: its previews' pages are new then, never on a return. */
    fun firstHome() = homeStarted.compareAndSet(false, true)

    /** Forgets every read for [origin] (all of them without one). */
    @Synchronized fun forget(origin: String? = null) {
        for ((key, read) in reads) {
            if ((origin == null || read.origin == origin) && reads.remove(key, read)) read.future.complete(null)
        }
    }

    internal fun pending() = reads.keys.toSet()
}
