package io.github.pattern_house_creative.rhythm.launcher

import android.webkit.CookieManager
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URL

data class RhythmItem(val id: String, val title: String, val dashboard: Boolean, val type: String = if (dashboard) "dashboard" else "resource")
internal data class SearchPage(val items: List<RhythmItem> = emptyList(), val next: String? = null) {
    fun append(page: SearchPage) = SearchPage((items + page.items).distinctBy { it.id }, page.next)
}
data class SkyLink(val from: String, val to: String, val verified: Boolean = true)
data class Household(val dashboards: List<RhythmItem>, val stars: List<RhythmItem>, val links: List<SkyLink>, val coverage: String = "Server discovery view; not all household records.", val previewsReady: Boolean = true, val warning: String = "", val builtins: List<RhythmItem> = emptyList(), val previewActions: Boolean = false)

/**
 * What can be opened at [origin], for the reader's bar ([ReaderWithBar]): the household's dashboards (the built-in ones
 * too), which of the app's own places its launcher pages open (none on an install from before them) and whether its engine
 * serves [memories], read for the login with this [scope].
 */
internal data class KnownPages(val origin: String, val scope: String?, val dashboards: List<RhythmItem>, val places: Set<String>,
    val memories: Boolean = true)

internal class HouseholdAccessDenied : Exception()
/** Something answered at the household's address, but not as the live household: a front door's sign-in, or no install. */
internal class HouseholdUnverified : IllegalStateException("Not the household's answer")

class HouseholdClient(
    private val origin: String,
    private val now: () -> Long = android.os.SystemClock::elapsedRealtime,
) {
    init { require(householdOrigin(origin) == origin) }
    private fun connect(path: String, body: JSONObject?, cookies: String? = withWebProvider { CookieManager.getInstance().getCookie(origin) },
        accept: String = "application/json"): HttpURLConnection {
        val connection = URL(origin + path).openConnection() as HttpURLConnection
        connection.instanceFollowRedirects = false
        connection.connectTimeout = 8000; connection.readTimeout = 22000
        connection.useCaches = false
        connection.setRequestProperty("Accept", accept)
        connection.setRequestProperty("Cache-Control", "no-store")
        connection.setRequestProperty("Origin", origin)
        if (!cookies.isNullOrEmpty()) connection.setRequestProperty("Cookie", cookies)
        if (body != null) {
            connection.requestMethod = "POST"; connection.doOutput = true
            connection.setRequestProperty("Content-Type", "application/json")
            connection.outputStream.use { it.write(body.toString().toByteArray(Charsets.UTF_8)) }
        }
        return connection
    }
    private fun HttpURLConnection.body(): ByteArray = inputStream.use {
        val output = java.io.ByteArrayOutputStream()
        val chunk = ByteArray(8192)
        while (true) {
            val count = it.read(chunk)
            if (count < 0) break
            check(output.size() + count <= 2_000_000)
            output.write(chunk, 0, count)
        }
        output.toByteArray().also { bytes -> check(bytes.size <= 2_000_000) }
    }
    private suspend fun read(path: String, body: JSONObject? = null): String = withContext(Dispatchers.IO) {
        val connection = connect(path, body)
        try {
            val status = connection.responseCode
            if (status in listOf(401, 403)) { forgetKnown(origin); throw HouseholdAccessDenied() }
            // Restarting or busy is as good as no answer.
            if (status >= 500 || status in listOf(408, 429)) throw java.io.IOException("Household unavailable ($status)")
            if (status != 200 || connection.contentType?.startsWith("application/json") != true) throw HouseholdUnverified()
            connection.body().toString(Charsets.UTF_8)
        } finally { connection.disconnect() }
    }
    /** A page's own GET, read ahead of it for [EarlyReads]: its content type and body, or null for any answer but 200 JSON. */
    internal suspend fun early(path: String, cookies: String): Pair<String, ByteArray>? = withContext(Dispatchers.IO) {
        val connection = connect(path, null, cookies)
        try {
            val type: String? = connection.contentType
            if (connection.responseCode != 200 || type == null || !type.startsWith("application/json")) null
            else type to connection.body()
        } finally { connection.disconnect() }
    }
    /**
     * A launcher page itself, read ahead of its WebView for [EarlyReads]: its content type, body and the headers the
     * page is to keep ([pageHeaders]), or null for any answer but 200 HTML, and for one that sets a cookie, which only
     * the WebView's own read may take.
     */
    internal suspend fun earlyPage(path: String, cookies: String): EarlyReads.Page? = withContext(Dispatchers.IO) {
        val connection = connect(path, null, cookies, accept = "text/html")
        try {
            val type: String? = connection.contentType
            val fields = connection.headerFields.orEmpty()
            if (connection.responseCode != 200 || type == null || !type.startsWith("text/html") ||
                fields.keys.any { it.equals("Set-Cookie", true) || it.equals("Set-Cookie2", true) }) null
            else EarlyReads.Page(type, connection.body(), pageHeaders(fields))
        } finally { connection.disconnect() }
    }
    /**
     * What the household's GET /api/viewer says: whether it offers signing in, and who this phone is signed in as, in
     * words. Null when it can't say (unreachable, or an answer that is not 200 JSON).
     */
    internal suspend fun signedIn(): HouseholdViewer? = withContext(Dispatchers.IO) {
        val connection = connect("/api/viewer", null)
        try {
            if (connection.responseCode != 200 || connection.contentType?.startsWith("application/json") != true) null
            else JSONObject(connection.body().toString(Charsets.UTF_8)).let { answer ->
                val person = answer.optJSONObject("person")
                householdViewer(answer.opt("available"), person?.opt("id") as? String, person?.opt("name") as? String,
                    answer.opt("screen") as? String)
            }
        } finally { connection.disconnect() }
    }
    /**
     * Ends this phone's session at the household (POST /api/viewer {op: "end"}), while its cookie is still here to say
     * which. True when the household says it ended the session (its answer's ended), or answers 404 (it offers no
     * signing in, so there is none to end); false otherwise ([sessionEnded]).
     */
    internal suspend fun endSession(): Boolean = withContext(Dispatchers.IO) {
        val connection = connect("/api/viewer", JSONObject().put("op", "end"))
        try {
            val status = connection.responseCode
            val ended = if (status == 200 && connection.contentType?.startsWith("application/json") == true)
                JSONObject(connection.body().toString(Charsets.UTF_8)).opt("ended") else null
            sessionEnded(status, ended)
        } finally { connection.disconnect() }
    }
    internal suspend fun memoryCall(request: JSONObject): JSONObject =
        JSONObject(read("/api/memories", request)).also { check(it.optBoolean("available") && it.optBoolean("ok")) }

    private fun items(array: JSONArray?, board: Boolean): List<RhythmItem> = (0 until minOf(array?.length() ?: 0, 2000)).mapNotNull { i ->
        val row = array!!.optJSONObject(i) ?: return@mapNotNull null
        if (!board) {
            val resource = row.optJSONObject("resource") ?: return@mapNotNull null
            if (resource.optJSONObject("access")?.optBoolean("canRead") != true ||
                resource.optString("availability") !in listOf("available", "stale")) return@mapNotNull null
        }
        val id = row.optString("id"); val title = row.optString("title")
        if (id.length !in 1..1000 || title.length !in 1..1000) return@mapNotNull null
        if (board) return@mapNotNull RhythmItem(id, title, true)
        val identity = row.optJSONObject("resource")?.optJSONObject("identity")
        if (row.optBoolean("catalogOnly") && identity?.optString("account") == "dashboard") {
            val dashboard = identity.optString("externalId")
            val provider = identity.optString("provider")
            if (provider.isNotBlank() && id == "$provider:dashboard:$dashboard" &&
                runCatching { java.util.UUID.fromString(dashboard).toString() }.getOrNull() == dashboard)
                return@mapNotNull RhythmItem(dashboard, title, true)
        }
        RhythmItem(id, title, false, row.optString("type", "resource"))
    }
    /**
     * Whether the household serves the launcher's pages ([requiredBuiltin] and preview actions too, when asked). A marker
     * Home's household read found within the last [MARKER_MS] answers at once, so each preview and the reader do not ask
     * again one after the other before their WebViews are made; an older one is read again.
     */
    suspend fun companionReady(requiredBuiltin: String? = null, requireActions: Boolean = false): Boolean {
        val marker = marker()
        return marker.optInt("version") == 1 && (!requireActions || marker.optBoolean("previewActions")) && (requiredBuiltin == null ||
            marker.optJSONArray("builtins")?.let { a -> (0 until a.length()).any { a.optString(it) == requiredBuiltin } } == true)
    }

    private suspend fun marker(): JSONObject = markers[origin]?.takeIf { now() - it.second in 0 until MARKER_MS }?.first
        ?: JSONObject(read("/launcher-companion.json")).also { markers[origin] = it to now() }

    /**
     * Whether the household's pages read the launcher's return mark (`returns`) and, which came with it, say when they have
     * drawn (`data-rhythm-drawn`). An install from before both does neither.
     */
    suspend fun bringsPagesBack(): Boolean = marker().optBoolean("returns")

    /**
     * Whether the household vouches for [link], a T3 session's (SessionLinks.kt). Prefixes read within [LINKS_MS] answer
     * a link they cover at once; any other is checked against a fresh read, so a connection added since is found.
     */
    internal suspend fun vouches(link: String): Boolean {
        links[origin]?.takeIf { now() - it.second in 0 until LINKS_MS }?.let { if (isSessionLink(link, it.first)) return true }
        return isSessionLink(link, linkPrefixes())
    }

    /**
     * Where the household's links to T3 sessions start: each T3 connection's `runtime.linkPrefix` in its Connections list
     * (GET /api/connections), read only when a page asks to open such a link. An install whose connections carry none (an
     * older engine, or no T3) vouches for none; a list that is unavailable or cannot be read throws, so nothing opens.
     */
    internal suspend fun linkPrefixes(): List<String> {
        val listed = JSONObject(read("/api/connections"))
        check(listed.optBoolean("available")) { "Connections unavailable" }
        val rows = listed.getJSONArray("connections")
        val prefixes = (0 until minOf(rows.length(), 500)).mapNotNull { i ->
            val row = rows.optJSONObject(i) ?: return@mapNotNull null
            if (row.optString("connector") != "t3") return@mapNotNull null
            (row.optJSONObject("runtime")?.opt("linkPrefix") as? String)?.takeIf(::isLinkPrefix)
        }.distinct().take(20)
        links[origin] = prefixes to now()
        return prefixes
    }

    private suspend fun optional(path: String, body: JSONObject? = null): JSONObject? = try { JSONObject(read(path, body)) }
        catch (e: kotlinx.coroutines.CancellationException) { throw e }
        catch (e: HouseholdAccessDenied) { throw e }
        catch (_: Exception) { null }

    internal var accessGeneration = 0L
        private set

    /** [unreachable]: nobody answered, which says nothing about what this login may open: that stays known. */
    internal fun clearDiscovery(unreachable: Boolean = false) {
        accessGeneration++
        forget(origin, keepKnown = unreachable)
    }

    suspend fun load(onDashboards: (Household) -> Unit = {}): Household = try {
        loadCurrent(onDashboards)
    } catch (denied: HouseholdAccessDenied) {
        clearDiscovery()
        throw denied
    }

    /**
     * Checks access and answers the read scope of the login it was checked for (null on an install without sign-in). Throws
     * [HouseholdAccessDenied] when the household refuses, [HouseholdUnverified] when the answer is not the live household's,
     * and an IOException when nobody answers.
     */
    internal suspend fun verifyAccess(): String? {
        val instance = try { JSONObject(read("/api/instance")) } catch (_: org.json.JSONException) { throw HouseholdUnverified() }
        // Never show an unconfigured server's fictional sky as the household.
        if (instance.optString("mode") != "live") throw HouseholdUnverified()
        return instance.opt("readScope") as? String
    }

    private fun builtins(marker: JSONObject?): List<RhythmItem> =
        if (marker?.optInt("version") == 1 && names(marker, "builtins").contains("glucose"))
            listOf(RhythmItem(BUILTIN_GLUCOSE, "Glucose", true)) else emptyList()
    private fun names(marker: JSONObject, key: String): Set<String> =
        marker.optJSONArray(key)?.let { a -> (0 until minOf(a.length(), 50)).map { a.optString(it) }.toSet() }.orEmpty()

    /** Keeps what was just read for the bar; what could not be read, or was not asked, stays as it was last known. */
    private fun keepKnown(scope: String?, boards: JSONObject, marker: JSONObject?, memories: Boolean? = null): KnownPages {
        val before = known.value?.takeIf { it.origin == origin && it.scope == scope }
        val own = if (marker != null) builtins(marker) else before?.dashboards.orEmpty().filter { it.id == BUILTIN_GLUCOSE }
        val places = if (marker != null) names(marker, "places").takeIf { marker.optInt("version") == 1 }.orEmpty()
            else before?.places.orEmpty()
        return KnownPages(origin, scope, own + items(boards.optJSONArray("dashboards"), true), places,
            memories ?: before?.memories ?: true).also { lastKnown.value = it }
    }

    /** Reads again what can be opened here ([known]), with the check [verifyAccess] makes and its exceptions. */
    internal suspend fun readKnown(): KnownPages = coroutineScope {
        val boards = async { JSONObject(read("/api/dashboards")) }
        val marker = async { optional("/launcher-companion.json") }
        // As the web app asks before it offers Memories. No answer, or a login that may not ask, says nothing.
        val memories = async {
            try { JSONObject(read("/api/memories", JSONObject().put("op", "settings"))).opt("available") as? Boolean }
            catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (_: Exception) { null }
        }
        val scope = verifyAccess()
        keepKnown(scope, boards.await(), marker.await(), memories.await())
    }

    private suspend fun loadCurrent(onDashboards: (Household) -> Unit): Household = coroutineScope {
        val generation = accessGeneration
        // Asked for together, used only once the household is verified live: three reads in the time of one.
        val boardsRead = async { optional("/api/dashboards") }
        val markerRead = async { optional("/launcher-companion.json") }
        val scope = verifyAccess()
        val boards = boardsRead.await()
        val marker = markerRead.await()
        if (marker != null) markers[origin] = marker to now()
        val ready = marker?.optInt("version") == 1
        val actions = ready && marker?.optBoolean("previewActions") == true
        val builtins = builtins(marker)
        val dashboardItems = items(boards?.optJSONArray("dashboards"), true)
        val warning = if (boards == null) "Dashboard previews unavailable" else if (!ready) "Household companion update or access required." else ""
        // A slow/unavailable graph must not withhold dashboards already read.
        if (generation != accessGeneration) throw kotlinx.coroutines.CancellationException("Household changed")
        if (boards != null) keepKnown(scope, boards, marker)
        if (boards != null) onDashboards(Household(dashboardItems, emptyList(), emptyList(), "Loading the household sky.", ready, warning, builtins, actions))
        // Item visibility can change while the login and dashboard list stay the same.
        val discovered = optional("/api/graph", JSONObject().put("operation", "discover"))
        if (generation != accessGeneration) throw kotlinx.coroutines.CancellationException("Household changed")
        val graph = discovered ?: JSONObject()
        val stars = items(graph.optJSONArray("nodes"), false)
        val ids = (stars + dashboardItems).map { it.id }.toSet()
        val edges = graph.optJSONArray("edges") ?: JSONArray()
        val links = (0 until minOf(edges.length(), 4000)).mapNotNull { i ->
            val edge = edges.optJSONObject(i) ?: return@mapNotNull null
            val from = edge.optString("source"); val to = edge.optString("target")
            if (from in ids && to in ids) SkyLink(from, to, edge.optString("verification") == "verified") else null
        }
        val received = graph.optJSONArray("nodes")?.length() ?: 0
        val processed = minOf(received, 2000)
        val more = graph.optString("nextCursor").let { it.isNotEmpty() && it != "null" } || graph.optString("completeness") != "complete"
        val coverage = "${dashboardItems.size} dashboards and ${stars.size} readable records from $received returned records; ${processed-stars.size} processed records excluded by access, availability or invalid metadata. " +
            "${maxOf(0,received-processed)} records beyond the local 2,000-record limit. ${links.size} relationships loaded from ${edges.length()} returned; at most 4,000 relationships processed, and both endpoints must be readable. " +
            "${if(more) "The server reports more or incomplete results. " else ""}Discovery is a server overview, not an inventory of all household stars. Search can find records outside this view."
        Household(dashboardItems, stars, links, coverage, ready, if (discovered == null) "Sky unavailable; dashboard previews remain available." else warning, builtins, actions)
    }
    internal companion object {
        /**
         * Headers that describe a connection, its transfer or its caching, not the page, and its type, which the answer
         * sets itself: a page read ahead keeps every other one.
         */
        private val transferHeaders = setOf("connection", "keep-alive", "transfer-encoding", "content-encoding",
            "content-length", "content-type", "cache-control", "expires", "pragma", "etag", "last-modified", "age", "date",
            "vary", "set-cookie", "set-cookie2", "alt-svc", "strict-transport-security")
        /**
         * The headers a page read ahead keeps when its WebView is answered with it: the household's own (its security
         * headers among them, and any its front door adds), each once, without those of the transfer or of Android's.
         */
        internal fun pageHeaders(fields: Map<String?, List<String>>): Map<String, String> = fields.mapNotNull { (name, values) ->
            if (name == null || name.lowercase() in transferHeaders || name.startsWith("X-Android-", true) || values.isEmpty()) null
            else name to values.joinToString(", ")
        }.toMap()
        /** How long a companion marker Home read answers the previews' and the reader's checks. */
        const val MARKER_MS = 60_000L
        /** How long the household's session link prefixes answer the next link a page asks to open. */
        const val LINKS_MS = 300_000L
        private val markers = java.util.concurrent.ConcurrentHashMap<String, Pair<JSONObject, Long>>()
        private val links = java.util.concurrent.ConcurrentHashMap<String, Pair<List<String>, Long>>()
        private val lastKnown = kotlinx.coroutines.flow.MutableStateFlow<KnownPages?>(null)
        /**
         * What the household could open when it was last read, by Home or the bar's list; in memory only. It stays while
         * nobody answers and is forgotten with access, a sign-out or another household.
         */
        val known: kotlinx.coroutines.flow.StateFlow<KnownPages?> = lastKnown
        private fun forgetKnown(origin: String? = null) {
            if (origin == null || lastKnown.value?.origin == origin) lastKnown.value = null
        }
        /** Lost access, a sign-out or another household: its marker, link prefixes and early reads are forgotten. */
        fun forget(origin: String? = null, keepKnown: Boolean = false) {
            if (!keepKnown) forgetKnown(origin)
            if (origin == null) { markers.clear(); links.clear() } else { markers.remove(origin); links.remove(origin) }
            EarlyReads.forget(origin)
        }
    }

    internal suspend fun search(query: String, cursor: String? = null): SearchPage {
        require(query.trim().length in 1..200)
        val request = JSONObject().put("operation", "search").put("value", query.trim())
        if (cursor != null) request.put("cursors", JSONObject().put("rhythm", cursor))
        val page = JSONObject(read("/api/graph", request))
        val rows = page.getJSONArray("nodes")
        check(rows.length() > 0 || (page.optJSONArray("issues")?.length() ?: 0) == 0)
        val next = if (page.isNull("nextCursor")) null else page.getString("nextCursor")
        check(next == null || (next.matches(Regex("o:[0-9]{1,5}")) &&
            next.substring(2).toInt() > (cursor?.substring(2)?.toInt() ?: 0)))
        return SearchPage(items(rows, false), next)
    }

    internal suspend fun insights(): List<DailyInsight> {
        check(JSONObject(read("/api/instance")).optString("mode") == "live")
        val rows=JSONObject(read("/api/insights")).getJSONArray("insights")
        check(rows.length() <= 50)
        fun instant(value:String)=runCatching { java.time.Instant.parse(value).toEpochMilli() }.getOrNull()
        return (0 until rows.length()).mapNotNull { index ->
            runCatching {
                val row=rows.getJSONObject(index)
                fun text(name:String,max:Int):String = row.getString(name).also { check(it.length <= max) }
                val id=text("id",100).also { check(it.matches(Regex("[A-Za-z0-9_-]{1,100}"))) }
                val kind=text("kind",20).also { check(it in listOf("focus","discovery","suggestion")) }
                val title=text("title",120).also { check(it.isNotBlank()) }
                val status=text("status",20).also { check(it in listOf("new","saved","explored","snoozed","dismissed","superseded","handled")) }
                val feedback = row.optJSONObject("feedback")
                val points=row.getJSONArray("points");check(points.length() <= 30)
                val sources=row.getJSONArray("sources");check(sources.length() <= 30)
                DailyInsight(id,kind,title,text("summary",600),text("whyItMatters",600),text("nextStep",600),
                    text("limitations",1000),text("evidenceLevel",20),
                    instant(row.getString("generatedAt")) ?: error("Invalid date"),status,
                    row.optString("supersedes").takeIf { it.isNotBlank() && it != "null" },
                    instant(feedback?.optString("until").orEmpty()),
                    (0 until points.length()).map {
                        val point=points.getJSONObject(it)
                        val type=point.getString("type").also { t -> check(t in listOf("observed","sourced","inferred","hypothesis")) }
                        type.replaceFirstChar { it.uppercase() }+": "+point.getString("text").also { s -> check(s.length<=1200) }
                    },
                    (0 until sources.length()).map { sources.getJSONObject(it).getString("title").also { s -> check(s.length<=500) } },
                    InsightChoice.entries.firstOrNull { it.value == feedback?.optString("value") },
                    (feedback?.opt("note") as? String).orEmpty().also { check(it.length <= 500) })
            }.getOrNull()
        }
    }

    internal suspend fun saveInsightFeedback(id: String, choice: InsightChoice, note: String, until: java.time.Instant?) {
        require(id.matches(Regex("[A-Za-z0-9_-]{1,100}")) && note.length <= 500)
        require(choice != InsightChoice.Handled || note.isNotBlank())
        require((choice == InsightChoice.Later) == (until != null))
        val body = JSONObject().put("id", id).put("value", choice.value)
        if (note.isNotBlank()) body.put("note", note.trim())
        if (until != null) body.put("until", until.toString())
        val saved = JSONObject(read("/api/insights", body))
        val feedback = saved.getJSONObject("feedback")
        check(saved.getString("id") == id && saved.getString("status") == choice.status &&
            feedback.getString("value") == choice.value && (feedback.opt("note") as? String).orEmpty() == note.trim())
        if (until != null) check(java.time.Instant.parse(feedback.getString("until")) == until)
    }
}
