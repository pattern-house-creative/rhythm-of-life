package io.github.pattern_house_creative.rhythm.launcher

import android.content.Context
import android.content.ActivityNotFoundException
import android.content.Intent
import android.graphics.Matrix
import android.net.Uri
import android.widget.Toast
import android.widget.FrameLayout
import android.widget.ImageView
import android.net.http.SslError
import android.webkit.*
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.EnterTransition
import androidx.compose.animation.ExitTransition
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.testTag
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import androidx.lifecycle.withStarted
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.first
import java.io.ByteArrayInputStream

// The WebView provider can be temporarily missing while Android updates it.
internal inline fun <T> withWebProvider(action: () -> T): T = try {
    action()
} catch (failure: LinkageError) {
    throw IllegalStateException("Android System WebView unavailable", failure)
}

/** The household's pages that have a WebView now: Home's previews and the open readers'. Changed on the main thread. */
internal val livePages = kotlinx.coroutines.flow.MutableStateFlow(0)
private fun WebView.end() { destroy(); livePages.value-- }
/** How long signing out waits for the pages it closed. They go within a few frames, and it clears after this either way. */
private const val PAGES_GO_MS = 2_000L

/**
 * Signing out: the household's cookies, web storage and the WebViews' HTTP cache (the app's scripts and styles). The caller
 * has closed the pages. This clears once they are gone, since one that still runs can put something back behind it. There is
 * no service worker and no Cache Storage to clear (ServiceWorkers.kt).
 */
internal suspend fun clearWebSession(context: Context) {
    withTimeoutOrNull(PAGES_GO_MS) { livePages.first { it == 0 } }
    clearWebSessionNow(context)
}

private suspend fun clearWebSessionNow(context: Context) = suspendCancellableCoroutine<Unit> { continuation ->
    HouseholdClient.forget()
    try {
        withWebProvider {
            // The cache is the app's, shared by every WebView: one made for this clears it for all of them.
            WebView(context.applicationContext).apply { clearCache(true); destroy() }
            WebStorage.getInstance().deleteAllData()
            CookieManager.getInstance().removeAllCookies {
                if (continuation.isActive) continuation.resumeWith(Result.success(Unit))
            }
        }
    } catch (failure: RuntimeException) {
        if (continuation.isActive) continuation.resumeWith(Result.failure(failure))
    }
}

/** Returns once this view's window has drawn a frame: at once when it has, else just after its first draw. */
internal suspend fun android.view.View.awaitDrawn() {
    if (drawingTime > 0L) return
    suspendCancellableCoroutine<Unit> { done ->
        val tree = viewTreeObserver
        val listener = object : android.view.ViewTreeObserver.OnDrawListener {
            // A listener cannot remove itself while the window draws: it goes, and the wait ends, just after.
            override fun onDraw() {
                post {
                    if (tree.isAlive) tree.removeOnDrawListener(this)
                    if (done.isActive) done.resumeWith(Result.success(Unit))
                }
            }
        }
        tree.addOnDrawListener(listener)
        done.invokeOnCancellation { post { if (tree.isAlive) tree.removeOnDrawListener(listener) } }
    }
}

/**
 * The context a WebView is made with: its activity's, except that the UI mode service comes from the application. Android
 * 14's UiModeManager, made the first time a context asks for it, registers a callback with the system and keeps that
 * context for as long as the process lives; the WebView asks its context for it, so every closed reader stayed in memory.
 * The application's own lasts as long as the process anyway. Everything else, the window and its pop-ups included, is
 * the activity's.
 */
internal class WebViewContext(activity: Context) : android.content.ContextWrapper(activity) {
    override fun getSystemService(name: String): Any? =
        if (name == Context.UI_MODE_SERVICE) applicationContext.getSystemService(name) else super.getSystemService(name)
}

/**
 * A reader's hold on its page: its WebView while there is one, and whether the page is there to be seen. The page stays
 * drawn while the reader waits in Recents, so a return and its card show it as it was left, and only its work stops, from
 * when Android stops the reader until it starts it again ([lifecycle]).
 *
 * The WebView can go while the card stays: given back for memory ([drop], OpenPages.makeRoom), or ended with the renderer,
 * which all of the launcher's WebViews share. The page then loads again once its reader is seen, [returning] to its place,
 * behind its last picture.
 */
internal class ReaderWeb(val lifecycle: Lifecycle) {
    internal var view: WebView? = null
    /** The page shows what it was opened for. */
    internal var drawn = false
    /** Nobody answered the page: it is opened again once the household does. */
    internal var unanswered = false
    /** The reader has something of its own in front of the page. */
    internal var covered = false
    /** The list of pages stands over the page: no key and no screen reader goes into it meanwhile (ReaderBar). */
    internal var behind by mutableStateOf(false)
    /** The page was open and has to load again: until it has drawn, this is a return and not an opening. */
    internal var returning = false
    /** Whether the phone has a network. A page that has to load again waits for one. */
    internal var online by mutableStateOf(true)
    /** Counts the times the page's WebView went while the card stayed: each makes a new one. */
    internal var losses by mutableIntStateOf(0)
        private set
    internal var letGo: (() -> Unit)? = null
    private var ended = 0L
    private var since = android.os.SystemClock.uptimeMillis()
    init { lifecycle.addObserver(LifecycleEventObserver { _, event ->
        if (event == Lifecycle.Event.ON_START) since = android.os.SystemClock.uptimeMillis()
    }) }
    /** How long someone has looked at a page that is not there: from when its card came to the front, or it was lost there. */
    internal val waited get() = if (lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)) android.os.SystemClock.uptimeMillis() - since else 0L

    /** The page's box in its window; empty while there is none to see. */
    internal val box: android.graphics.Rect get() {
        val page = view?.takeIf { drawn && !covered && it.isAttachedToWindow } ?: return android.graphics.Rect()
        val at = IntArray(2).also(page::getLocationInWindow)
        return android.graphics.Rect(at[0], at[1], at[0] + page.width, at[1] + page.height)
    }
    /** With a keyboard, a page opened from Home has the focus once it is there. */
    internal fun focus() { view?.takeIf { !it.isInTouchMode && !it.hasFocus() }?.requestFocus() }
    /** Gives the page's memory back. Its card stays, and the page loads again when the reader is next seen. */
    internal fun drop() { letGo?.invoke() }
    internal fun lost() {
        view = null; letGo = null
        // One that had not drawn yet is still being opened, from the start.
        if (drawn) returning = true
        drawn = false
        since = android.os.SystemClock.uptimeMillis()
        losses++
    }
    /**
     * The renderer ended: whether the page loads again by itself. Not a second time within a minute while it is looked at:
     * a page that ends the renderer each time is the person's to open again.
     */
    internal fun loadsAgain(): Boolean {
        val now = android.os.SystemClock.uptimeMillis()
        val soon = ended != 0L && now - ended < 60_000 && lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)
        ended = now
        return !soon
    }
}

/**
 * Fixed questions to a page, and all the launcher asks one: no source content, bridge or privilege. A Home preview is there
 * once it has put anything on the page. The reader's page says itself when it shows what it was opened for (2), and answers
 * 1 before that, as one from before that mark always does.
 */
private const val PREVIEW_SHOWN = "Boolean(document.getElementById('root')?.firstElementChild)"
private const val READER_SHOWN = "document.documentElement.hasAttribute('data-rhythm-drawn') ? 2 : " +
    "document.getElementById('root')?.firstElementChild ? 1 : 0"
/** Whether the page shows what it was opened for and no failure of its own, so that how it looks is worth keeping. */
internal const val READER_WHOLE =
    "!document.querySelector('main.boot, [role=\"alert\"], .dashboard-unavailable, iframe.dashboard-frame[hidden]') && $PREVIEW_SHOWN"
/** How long the reader waits for a page that is there to say it has drawn, then shows it as it is. */
private const val DRAWN_MS = 8_000L
/** How long a page may take to open, and how long its last picture may stand for it. Then the reader says what is wrong. */
internal const val OPEN_MS = 25_000L
/** Over the last picture of a page that has to load again: what keeps it, and that this is not the page. */
internal const val NO_SIGNAL = "Offline. Showing your last view. This page reopens when you're back online."
internal const val NO_ANSWER = "Your household isn't answering. Showing your last view. This page reopens when it answers."
/** Nothing keeps it, and it takes longer than [LATE_MS]. */
internal const val REOPENING = "Showing your last view while this page reopens."
/** The picture's time is up, or there was none. */
internal const val NO_SIGNAL_NO_VIEW = "Offline. This page reopens when you're back online."

// What failed, in one line, and under it what to do about it ([PageFailure]).
/** The household refused this phone. */
internal const val ACCESS_LOST = "Household access lost"
/** Nobody answered, or the answer was not the household's. */
internal const val ACCESS_UNCHECKED = "Couldn't check your household access\nCheck your connection and try again."

// The WebView stays on the household origin. Another dashboard or a star that the reader's page leads to opens in a card of
// its own, at the page's asking (CARD_ASK), and the page stays. A tapped Google original opens in a browser; a tapped T3 session's link
// opens where Android sends it, when the household vouches for it (SessionLinks.kt). Any other link a tap asks for is
// refused with a short notice, and the page stays as it was.
@Composable
internal fun RestrictedWeb(
    origin: String,
    url: String,
    modifier: Modifier,
    active: Boolean = true,
    createWebView: (Context) -> WebView = { WebView(it) },
    /** What shows while the page starts or after it fails: the reader's night, or a preview card's own fill. */
    backdrop: Brush = SolidColor(Ui.night),
    /** A Home preview: its WebView is made only after its screen has drawn a frame. */
    afterFirstFrame: Boolean = false,
    /** The reader's hold on this page; null for a Home preview, which is hidden as well while it is not [active]. */
    reader: ReaderWeb? = null,
    /** How the page looked when it was last left: in front, in place of the spinner, until the page has drawn. */
    picture: () -> android.graphics.Bitmap? = { null },
    /** The same page as a return, for a household that puts it back where it was ([ReaderWeb.returning]). */
    returnUrl: String = url,
    /** The reader's own, in front until the page has drawn, in place of the spinner and its words; it fades unless [still]. */
    cover: (@Composable () -> Unit)? = null,
    still: Boolean = false,
    /** Where a page that failed goes besides trying again: the reader's way Home. */
    home: (() -> Unit)? = null,
    /** Told whether the page is there to be seen. */
    drawn: (Boolean) -> Unit = {},
    /** A dashboard or a star that a tap on the reader's page asks a card of its own for ([askedTile]). */
    open: (Tile) -> Unit = {},
    accessLost: () -> Unit,
) {
    val lost by rememberUpdatedState(accessLost)
    val opens by rememberUpdatedState(open)
    var attempt by remember(url) { mutableIntStateOf(0) }
    // Each loading of the page: opened, tried again, or its WebView went and it is seen again.
    val load = attempt + (reader?.losses ?: 0)
    var ready by remember(url, load) { mutableStateOf(false) }
    var loading by remember(url, load) { mutableStateOf(true) }
    var error by remember(url, load) { mutableStateOf<String?>(null) }
    // The error is that nobody answered.
    var unanswered by remember(url, load) { mutableStateOf(false) }
    var address by remember(url, load) { mutableStateOf(url) }
    // A link a tap asked for and the launcher did not open: said under the page for a few seconds.
    var notice by remember(url) { mutableStateOf<String?>(null) }
    var noticed by remember(url) { mutableIntStateOf(0) }
    fun say(words: String) { notice = words; noticed++ }
    LaunchedEffect(noticed) { if (notice != null) { delay(5_000); notice = null } }
    val scope = rememberCoroutineScope()
    val view = androidx.compose.ui.platform.LocalView.current
    val companion = url != origin
    // Whether this household's reader pages say when they have drawn; null until it is known.
    val saysDrawn = remember(url, load) { java.util.concurrent.atomic.AtomicReference<Boolean?>(null) }
    if (reader != null) SideEffect {
        reader.drawn = !loading && error == null
        reader.unanswered = unanswered
        if (reader.drawn) reader.returning = false
    }
    SideEffect { drawn(!loading && error == null) }
    var standIn by remember(url, load) { mutableStateOf(picture()) }
    LaunchedEffect(url, load, loading) {
        if (!loading || reader == null) { standIn = null; return@LaunchedEffect }
        // An old picture never passes for the page: it goes when its time is up, without signal too.
        reader.lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) { delay(OPEN_MS); standIn = null }
    }
    LaunchedEffect(url, load) {
        // A Home preview starts once its screen has drawn a frame, so making its WebView never holds Home's first one.
        if (afterFirstFrame) view.awaitDrawn()
        // A page dropped while it waits loads once its reader is seen, and not before.
        reader?.lifecycle?.withStarted { }
        // Without signal a page that comes back keeps its picture, and loads as soon as there is some.
        if (reader?.returning == true) snapshotFlow { reader.online }.first { it }
        // The page's first reads go out now, beside the check below and the WebView's start (EarlyReads).
        if (attempt == 0) EarlyReads.start(origin, EarlyReads.planFor(origin, url))
        // Only an install that reads the mark gets it: an older one would take it for part of the dashboard's id. When
        // nobody answers, the check below says so.
        if (reader?.returning == true && returnUrl != url) try {
            if (HouseholdClient(origin).bringsPagesBack()) address = returnUrl
        } catch (e: CancellationException) { throw e } catch (_: Exception) { }
        // The WebView is made and opens the page now. The household's companion is checked beside it, not before it:
        // a page the check refuses is taken down again and the reason shown in its place.
        ready = true
        if (companion) {
            try {
                val requiredBuiltin = if (java.net.URI(url).fragment in listOf("builtin=glucose", "rhythm-launcher=builtin:glucose")) "glucose" else null
                if (!HouseholdClient(origin).companionReady(requiredBuiltin, requireActions = url.endsWith("&actions=1"))) {
                    error = "Household companion update required"; loading = false
                }
                if (reader != null) saysDrawn.set(HouseholdClient(origin).bringsPagesBack())
            } catch (e: CancellationException) { throw e }
            catch (_: HouseholdAccessDenied) {
                error = "$ACCESS_LOST\nConnect again in Settings."
                loading = false; lost()
            }
            catch (_: Exception) {
                error = ACCESS_UNCHECKED
                unanswered = true; loading = false
            }
        }
    }
    LaunchedEffect(ready, loading, load) {
        if (ready && loading) {
            // Only the time is known here; a WebView that fails says so through its own branches below.
            suspend fun limit() {
                delay(OPEN_MS)
                error = "The page took too long to open."; unanswered = true; loading = false
            }
            // A page left while it opens may stand still (OpenPages.follow), and has its time again once its reader is seen.
            if (reader == null) limit() else reader.lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) { limit() }
        }
    }
    Box(modifier) {
        if (ready && error == null) key(url, load) {
            val alive = remember { java.util.concurrent.atomic.AtomicBoolean(true) }
            val stage = reader?.lifecycle ?: LocalLifecycleOwner.current.lifecycle
            val works by rememberUpdatedState(active)
            val box = remember { arrayOfNulls<FrameLayout>(1) }
            // Straight from the lifecycle: Compose draws nothing more once its window is stopped. The page stays drawn, so
            // it is there in the window's first frame. A preview does not outlive what the launcher forgot meanwhile: it
            // is gone before that frame, and loads again if Home still shows it.
            DisposableEffect(stage) {
                var known = OpenPages.forgotten
                val observer = LifecycleEventObserver { _, event ->
                    val page = box[0]?.getChildAt(0) as? WebView
                    if (event == Lifecycle.Event.ON_STOP) { known = OpenPages.forgotten; page?.onPause() }
                    if (event == Lifecycle.Event.ON_START) {
                        if (reader == null && known != OpenPages.forgotten) { page?.visibility = android.view.View.INVISIBLE; attempt++ }
                        else if (works) page?.onResume()
                    }
                }
                stage.addObserver(observer)
                onDispose { stage.removeObserver(observer) }
            }
            AndroidView(factory = { viewContext ->
                val host = FrameLayout(viewContext).also { box[0] = it }
                // The WebView goes and the page is to load again once its reader is seen. Its picture is put here too:
                // Compose draws nothing more while the reader is stopped, and this is what a return shows first.
                fun give(reader: ReaderWeb, page: WebView) {
                    alive.set(false)
                    host.removeView(page)
                    page.end()
                    picture()?.let { left -> host.addView(ImageView(viewContext).apply {
                        setImageBitmap(left)
                        scaleType = ImageView.ScaleType.MATRIX
                        imageMatrix = Matrix().apply { val wide = host.width.toFloat() / left.width; setScale(wide, wide) }
                    }) }
                    reader.lost()
                }
                try {
                    withWebProvider {
                        refuseServiceWorkers()
                        val page = createWebView(WebViewContext(viewContext))
                        livePages.value++
                        host.addView(page)
                        page.apply {
                            setBackgroundColor(android.graphics.Color.TRANSPARENT)
                            settings.javaScriptEnabled = true; settings.domStorageEnabled = true
                            // Honor the companion's device-width meta viewport for media queries,
                            // including the 170dp card viewport and the phone reader's sheet layout.
                            settings.useWideViewPort = true; settings.loadWithOverviewMode = true
                            settings.allowFileAccess = false; settings.allowContentAccess = false
                            // The household's own caching applies: its pages are no-cache and its answers no-store,
                            // so only the app's hashed scripts and styles are kept, and a preview or reader reuses them.
                            settings.cacheMode = WebSettings.LOAD_DEFAULT
                            settings.mixedContentMode = WebSettings.MIXED_CONTENT_NEVER_ALLOW
                            settings.javaScriptCanOpenWindowsAutomatically = false
                            CookieManager.getInstance().setAcceptThirdPartyCookies(this, false)
                            webChromeClient = object : WebChromeClient() {
                                override fun onPermissionRequest(request: PermissionRequest) { request.deny() }
                            }
                            webViewClient = object : WebViewClient() {
                                override fun onRenderProcessGone(view: WebView, detail: RenderProcessGoneDetail): Boolean {
                                    if (reader != null && reader.loadsAgain()) { give(reader, view); return true }
                                    alive.set(false)
                                    reader?.view = null; reader?.letGo = null
                                    host.removeView(view)
                                    view.end()
                                    error = "Android System WebView stopped. Your apps are still available."
                                    loading = false
                                    return true
                                }
                                override fun onPageCommitVisible(view: WebView, destination: String) { if (!companion) loading = false }
                                private fun confirmRendered(view: WebView) {
                                    if (!alive.get() || !loading || error != null) return
                                    view.evaluateJavascript(PREVIEW_SHOWN) {
                                        if (!alive.get()) return@evaluateJavascript
                                        if (it == "true") loading = false
                                        else view.postDelayed({ confirmRendered(view) }, 250)
                                    }
                                }
                                private fun confirmDrawn(view: WebView, reader: ReaderWeb, since: Long) {
                                    if (!alive.get() || !loading || error != null) return
                                    view.evaluateJavascript(READER_SHOWN) { shown ->
                                        if (!alive.get()) return@evaluateJavascript
                                        val waited = android.os.SystemClock.uptimeMillis() - since
                                        val seen = reader.lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)
                                        when {
                                            // Uncovered with the frame that has it, not the one before.
                                            shown == "2" && seen ->
                                                view.postVisualStateCallback(0, object : WebView.VisualStateCallback() {
                                                    override fun onComplete(id: Long) { if (alive.get()) loading = false }
                                                })
                                            shown == "2" || shown == "1" && (saysDrawn.get() == false || waited > DRAWN_MS) ->
                                                loading = false
                                            else -> view.postDelayed({ confirmDrawn(view, reader, since) }, if (seen) 100 else 2_000)
                                        }
                                    }
                                }
                                override fun onPageFinished(view: WebView, destination: String) {
                                    if (!companion || !sameOrigin(origin, destination)) return
                                    if (reader == null) confirmRendered(view)
                                    else confirmDrawn(view, reader, android.os.SystemClock.uptimeMillis())
                                }
                                override fun onReceivedError(view: WebView, request: WebResourceRequest, detail: WebResourceError) {
                                    if (request.isForMainFrame) {
                                        error = "Page unavailable\nCheck your connection and try again."
                                        unanswered = true; loading = false
                                    }
                                }
                                override fun onReceivedSslError(view: WebView, handler: SslErrorHandler, detail: SslError) {
                                    handler.cancel(); error = "Secure connection could not be verified"; loading = false
                                }
                                override fun onReceivedHttpError(view: WebView, request: WebResourceRequest, response: WebResourceResponse) {
                                    if (response.statusCode == 401 || response.statusCode == 403) {
                                        error = "$ACCESS_LOST\nConnect again in Settings."; loading = false; lost()
                                    } else if (request.isForMainFrame) {
                                        error = "Page unavailable (HTTP ${response.statusCode})"
                                        unanswered = response.statusCode >= 500; loading = false
                                    }
                                }
                                /**
                                 * A T3 session's link, handed to Android only once the household vouches for it, read now
                                 * (HouseholdClient.vouches); the page's word never counts. The page stays either way: a
                                 * check that fails, refused access included, only says so (the reader checks access itself).
                                 */
                                private fun handOff(view: WebView, destination: String) = scope.launch {
                                    val vouched = try {
                                        HouseholdClient(origin).vouches(destination)
                                    } catch (e: CancellationException) { throw e }
                                    catch (_: Exception) { if (alive.get()) say(LINK_UNCONFIRMED); return@launch }
                                    // Gone while the household answered: nothing opens behind the person's back.
                                    if (!alive.get() || !view.isShown) return@launch
                                    if (!vouched) { say(LINK_REFUSED); return@launch }
                                    try {
                                        view.context.startActivity(outsideIntent(destination))
                                    } catch (_: ActivityNotFoundException) {
                                        say(LINK_NO_APP)
                                    } catch (_: SecurityException) {
                                        say(LINK_RESTRICTED)
                                    }
                                }
                                override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
                                    val destination = request.url.toString()
                                    val asks = destination.substringBefore('#') == "$origin/$CARD_ASK"
                                    if (!asks && sameOrigin(origin, destination)) return false
                                    val reader = "$origin/$LAUNCHER_READER"
                                    // A tap on the page shown, in its main frame: a plain GET, never a redirect.
                                    val tapped = view.isShown && request.isForMainFrame && request.hasGesture() && !request.isRedirect &&
                                        request.method == "GET"
                                    val fromReader = tapped && url.substringBefore('#') == reader && view.url?.substringBefore('#') == reader
                                    // Taken whether or not it opens anything: the page that asked stays as it is.
                                    if (asks) {
                                        if (fromReader) askedTile(origin, destination)?.let(opens)
                                        return true
                                    }
                                    if (fromReader && mayBeSessionLink(destination)) {
                                        handOff(view, destination)
                                        return true
                                    }
                                    if (fromReader && isGoogleFile(destination)) {
                                        // Resolve a generic HTTPS link to select a browser even if Drive owns this file's app link.
                                        val intent = Intent(Intent.ACTION_VIEW, request.url).addCategory(Intent.CATEGORY_BROWSABLE)
                                        intent.selector = Intent(Intent.ACTION_VIEW, Uri.parse("https://browser.invalid/"))
                                            .addCategory(Intent.CATEGORY_BROWSABLE)
                                        try {
                                            view.context.startActivity(intent)
                                        } catch (_: ActivityNotFoundException) {
                                            Toast.makeText(view.context, "No browser available. Copy the file link below.", Toast.LENGTH_LONG).show()
                                        } catch (_: SecurityException) {
                                            Toast.makeText(view.context, "Browser access is restricted. Copy the file link below.", Toast.LENGTH_LONG).show()
                                        }
                                        return true
                                    }
                                    // A tap on a household page that has opened costs it nothing: it stays, and says so.
                                    if (tapped && !loading && error == null && view.url?.let { sameOrigin(origin, it) } == true) {
                                        say(LINK_REFUSED)
                                        return true
                                    }
                                    if (request.isForMainFrame) {
                                        error = "This sign-in or link leaves your household. External navigation is not supported."; loading = false
                                    }
                                    return true
                                }
                                override fun shouldInterceptRequest(view: WebView, request: WebResourceRequest): WebResourceResponse? {
                                    val destination = request.url.toString()
                                    // A read the launcher already made for this page answers it once (EarlyReads).
                                    return if (sameOrigin(origin, destination)) EarlyReads.take(origin, url, destination, request.method)
                                    else if (destination == "about:blank") null
                                    else WebResourceResponse("text/plain", "utf-8", ByteArrayInputStream(ByteArray(0)))
                                }
                            }
                            loadUrl(address)
                            reader?.let { it.view = this; it.letGo = { give(it, this) } }
                            if(!active){visibility=android.view.View.INVISIBLE;onPause()}
                        }
                    }
                } catch (_: RuntimeException) {
                    alive.set(false)
                    reader?.view = null; reader?.letGo = null
                    val page = host.getChildAt(0) as? WebView
                    host.removeAllViews()
                    page?.end()
                    error = "Android System WebView unavailable. Your apps are still available."
                    loading = false
                }
                host
            }, update = { host ->
                val page = host.getChildAt(0) as? WebView
                val visibility = if (active) android.view.View.VISIBLE else android.view.View.INVISIBLE
                if (page != null && page.visibility != visibility) {
                    page.visibility = visibility
                    if (active) page.onResume() else page.onPause()
                }
                // A screen reader does not go into a page that stands behind something else, nor a key into one behind the list.
                val behind = reader?.behind == true
                if (cover != null) host.importantForAccessibility = if (loading || behind) android.view.View.IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS
                    else android.view.View.IMPORTANT_FOR_ACCESSIBILITY_AUTO
                if (reader != null) host.descendantFocusability = if (behind) android.view.ViewGroup.FOCUS_BLOCK_DESCENDANTS
                    else android.view.ViewGroup.FOCUS_BEFORE_DESCENDANTS
            }, modifier = Modifier.fillMaxSize().testTag("household-web"), onReset = null,
                onRelease = { host ->
                    alive.set(false)
                    val page = host.getChildAt(0) as? WebView
                    if (page != null && reader?.view === page) { reader.view = null; reader.letGo = null }
                    host.removeAllViews()
                    page?.apply { stopLoading(); end() }
                })
        }
        val words = notice
        if (words != null && error == null) ReaderNotice(words)
        val left = standIn?.takeIf { loading && error == null }
        val waits = reader?.returning == true && !reader.online
        val failed = error
        if (left != null && reader != null) PagePicture(left, reader, NO_SIGNAL.takeIf { waits })
        else if (home != null && failed != null) PageFailure(failed, { attempt++ }, home)
        else if (cover != null && !waits) AnimatedVisibility(loading, enter = EnterTransition.None,
            exit = if (still) ExitTransition.None else fadeOut(tween(Ui.calm, easing = ObservatoryEase))) { cover() }
        else if (loading || error != null) Column(Modifier.fillMaxSize().background(backdrop).padding(Ui.space3),
            horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.Center) {
            if (loading) {
                if (!waits) CircularProgressIndicator(Modifier.size(22.dp), color = Ui.mint, trackColor = Ui.line, strokeWidth = 2.dp)
                Text(if (waits) NO_SIGNAL_NO_VIEW else "Opening household…", fontSize = Ui.textMeta, color = Ui.soft, modifier = Modifier.padding(top = Ui.space3))
            } else {
                Text(error.orEmpty(), fontSize = Ui.textSmall, lineHeight = 18.sp, color = Ui.ink, textAlign = TextAlign.Center)
                TextButton(onClick = { attempt++ }, modifier = Modifier.padding(top = Ui.space1)) { Text("Try again", fontSize = Ui.textBody) }
            }
        }
    }
}

/**
 * How a page looked when it was last left, in the box it comes back to. It never passes for the page: it says what
 * [keeps] the page, or that it reopens once that takes longer than [LATE_MS], so an ordinary return has no words. A phone
 * turned since keeps its width and its top. It takes the touches: the page behind it may not be the one seen.
 */
@Composable
internal fun PagePicture(picture: android.graphics.Bitmap, web: ReaderWeb, keeps: String? = null) {
    var late by remember(web) { mutableStateOf(web.waited >= LATE_MS) }
    LaunchedEffect(web) {
        web.lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            try { delay(LATE_MS - web.waited); late = true; awaitCancellation() } finally { late = false }
        }
    }
    val words = keeps ?: REOPENING.takeIf { late }
    // A screen reader is told those words, by the box that is there before them, and nothing about the picture.
    Box(Modifier.fillMaxSize().background(Ui.night).pointerInput(Unit) { }.testTag("page-picture").semantics {
        liveRegion = LiveRegionMode.Polite
        if (words != null) contentDescription = words
    }) {
        Image(remember(picture) { picture.asImageBitmap() }, contentDescription = null,
            modifier = Modifier.fillMaxSize(), alignment = Alignment.TopStart, contentScale = ContentScale.FillWidth)
        if (words != null) ReaderNotice(words, Modifier.clearAndSetSemantics { testTag = "picture-notice" })
    }
}

/** A few words of the reader's own over the foot of the page. */
@Composable
private fun BoxScope.ReaderNotice(words: String, modifier: Modifier = Modifier) = Text(words, fontSize = Ui.textSmall, lineHeight = 18.sp, color = Ui.ink,
    textAlign = TextAlign.Center, modifier = modifier.align(Alignment.BottomCenter).padding(Ui.space3)
        .background(Ui.raised, RoundedCornerShape(Ui.radiusControl))
        .border(1.dp, Ui.line, RoundedCornerShape(Ui.radiusControl))
        .padding(horizontal = Ui.space3, vertical = Ui.space2)
        .testTag("link-notice").semantics { liveRegion = LiveRegionMode.Polite })
