package io.github.pattern_house_creative.rhythm.launcher

import android.content.Intent
import android.net.Uri
import java.net.URI

// A T3 session's link, which a dashboard's Open in T3 asks for, leaves the launcher only when the household itself vouches
// for where it goes. The household's Connections list gives, for each T3 environment, where every link to one of its
// sessions starts (`runtime.linkPrefix`: T3's web app address, /threads/, the environment and a slash; the engine builds
// each session's link from the same address, T3Runtime.DeepLink). A link opens only when it is exactly one of those and
// one thread after it: https, the same host and port, no user name, query or fragment, nothing more in its path. The page
// that asked never says where a link may go.

/** One path segment: unreserved characters and percent escapes, never `.` or `..` however they are written. */
private val segment = Regex("(?:[A-Za-z0-9._~-]|%[0-9A-Fa-f]{2}){1,400}")

private fun plainSegment(value: String) =
    segment.matches(value) && value.lowercase().replace("%2e", ".") !in setOf(".", "..")

private fun port(uri: URI) = if (uri.port == -1) 443 else uri.port

/** An https address with a host and nothing a link must not carry: no user name, query or fragment. */
private fun httpsAddress(value: String): URI? {
    if (value.length > 1000) return null
    val uri = try { URI(value) } catch (_: java.net.URISyntaxException) { return null }
    return uri.takeIf {
        it.scheme == "https" && !it.host.isNullOrBlank() && it.rawUserInfo == null && it.rawQuery == null &&
            it.rawFragment == null && it.port in -1..65535 && it.port != 0 && it.rawPath != null
    }
}

/** Whether [value] reads as where session links start: an https address whose path ends `/threads/<environment>/`. */
internal fun isLinkPrefix(value: String): Boolean {
    val path = httpsAddress(value)?.rawPath ?: return false
    if (!path.endsWith("/")) return false
    val parts = path.removeSuffix("/").split('/').drop(1)
    return parts.size >= 2 && parts[parts.size - 2] == "threads" && parts.all(::plainSegment)
}

/** Whether [destination] could be a session's link at all, before the household is asked which ones it vouches for. */
internal fun mayBeSessionLink(destination: String): Boolean {
    val path = httpsAddress(destination)?.rawPath ?: return false
    val parts = path.split('/').drop(1)
    return parts.size >= 3 && parts[parts.size - 3] == "threads" && parts.all(::plainSegment)
}

/** Whether [destination] is one thread under one of [prefixes], the household's own (isLinkPrefix). */
internal fun isSessionLink(destination: String, prefixes: Collection<String>): Boolean {
    val target = httpsAddress(destination) ?: return false
    return prefixes.any { prefix ->
        val start = if (isLinkPrefix(prefix)) httpsAddress(prefix) else null
        start != null && start.host.equals(target.host, ignoreCase = true) && port(start) == port(target) &&
            target.rawPath.startsWith(start.rawPath) && plainSegment(target.rawPath.removePrefix(start.rawPath))
    }
}

/** Hands a vouched link to Android, which opens it as a browser would: the app that takes that address, else a browser. */
internal fun outsideIntent(link: String): Intent =
    Intent(Intent.ACTION_VIEW, Uri.parse(link)).addCategory(Intent.CATEGORY_BROWSABLE)

// What a page's tap on a link the launcher does not open says, under the page, which stays as it was.
internal const val LINK_REFUSED = "That link leaves your household, so it was not opened."
internal const val LINK_UNCONFIRMED = "That link was not opened: your household could not confirm it."
internal const val LINK_NO_APP = "No app on this phone can open that link."
internal const val LINK_RESTRICTED = "Android did not allow that link to open."
