package io.github.pattern_house_creative.rhythm.launcher

import android.content.Context
import android.content.ActivityNotFoundException
import android.content.Intent
import android.net.Uri
import android.widget.Toast
import android.widget.FrameLayout
import android.net.http.SslError
import android.webkit.*
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import kotlinx.coroutines.*
import java.io.ByteArrayInputStream

// The WebView provider can be temporarily missing while Android updates it.
internal inline fun <T> withWebProvider(action: () -> T): T = try {
    action()
} catch (failure: LinkageError) {
    throw IllegalStateException("Android System WebView unavailable", failure)
}

/** Signing out: the household's cookies, web storage and the WebViews' HTTP cache (the app's scripts and styles). */
internal suspend fun clearWebSession(context: Context) = suspendCancellableCoroutine<Unit> { continuation ->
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

// The WebView stays on the household origin. A tapped Google original opens in a browser.
@Composable
internal fun RestrictedWeb(
    origin: String,
    url: String,
    modifier: Modifier,
    active: Boolean = true,
    createWebView: (Context) -> WebView = { WebView(it) },
    /** What shows while the page starts or after it fails: the reader's night, or a preview card's own fill. */
    backdrop: Brush = SolidColor(Ui.night),
    accessLost: () -> Unit,
) {
    val lost by rememberUpdatedState(accessLost)
    var attempt by remember(url) { mutableIntStateOf(0) }
    var ready by remember(url, attempt) { mutableStateOf(false) }
    var loading by remember(url, attempt) { mutableStateOf(true) }
    var error by remember(url, attempt) { mutableStateOf<String?>(null) }
    val companion = url != origin
    LaunchedEffect(url, attempt) {
        // The page's first reads go out now, beside the check below and the WebView's start (EarlyReads).
        if (attempt == 0) EarlyReads.start(origin, EarlyReads.planFor(origin, url))
        if (companion) {
            try {
                val requiredBuiltin = if (java.net.URI(url).fragment in listOf("builtin=glucose", "rhythm-launcher=builtin:glucose")) "glucose" else null
                if (!HouseholdClient(origin).companionReady(requiredBuiltin, requireActions = url.endsWith("&actions=1"))) {
                    error = "Household companion update required"; loading = false; return@LaunchedEffect
                }
            } catch (e: CancellationException) { throw e }
            catch (_: HouseholdAccessDenied) {
                error = "Household access denied. Open household sign-in in Settings."
                loading = false; lost(); return@LaunchedEffect
            }
            catch (_: Exception) {
                error = "Cannot verify household companion. Check access, connection, and server update."
                loading = false; return@LaunchedEffect
            }
        }
        ready = true
    }
    LaunchedEffect(ready, loading, attempt) {
        if (ready && loading) {
            // Only the time is known here; a WebView that fails says so through its own branches below.
            delay(25_000)
            error = "The page took too long to open."; loading = false
        }
    }
    Box(modifier) {
        if (ready && error == null) key(url, attempt) {
            val alive = remember { java.util.concurrent.atomic.AtomicBoolean(true) }
            AndroidView(factory = { viewContext ->
                val host = FrameLayout(viewContext)
                try {
                    withWebProvider {
                        val page = createWebView(WebViewContext(viewContext))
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
                                    alive.set(false)
                                    host.removeView(view)
                                    view.destroy()
                                    error = "Android System WebView stopped. Your apps are still available."
                                    loading = false
                                    return true
                                }
                                override fun onPageCommitVisible(view: WebView, destination: String) { if (!companion) loading = false }
                                private fun confirmRendered(view: WebView) {
                                    if (!alive.get() || !loading || error != null) return
                                    // Fixed readiness query only: no source content, bridge or privilege.
                                    view.evaluateJavascript("Boolean(document.getElementById('root')?.firstElementChild)") {
                                        if (!alive.get()) return@evaluateJavascript
                                        if (it == "true") loading = false
                                        else view.postDelayed({ confirmRendered(view) }, 250)
                                    }
                                }
                                override fun onPageFinished(view: WebView, destination: String) {
                                    if (companion && sameOrigin(origin, destination)) confirmRendered(view)
                                }
                                override fun onReceivedError(view: WebView, request: WebResourceRequest, detail: WebResourceError) {
                                    if (request.isForMainFrame) { error = "Page unavailable. Check your connection and try again."; loading = false }
                                }
                                override fun onReceivedSslError(view: WebView, handler: SslErrorHandler, detail: SslError) {
                                    handler.cancel(); error = "Secure connection could not be verified"; loading = false
                                }
                                override fun onReceivedHttpError(view: WebView, request: WebResourceRequest, response: WebResourceResponse) {
                                    if (response.statusCode == 401 || response.statusCode == 403) {
                                        error = "Household access denied. Open household sign-in in Settings."; loading = false; lost()
                                    } else if (request.isForMainFrame) {
                                        error = "Page unavailable (HTTP ${response.statusCode})"; loading = false
                                    }
                                }
                                override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
                                    if (sameOrigin(origin, request.url.toString())) return false
                                    val reader = "$origin/$LAUNCHER_READER"
                                    if (url.substringBefore('#') == reader && view.url?.substringBefore('#') == reader &&
                                        view.isShown && request.isForMainFrame && request.hasGesture() && !request.isRedirect &&
                                        request.method == "GET" && isGoogleFile(request.url.toString())) {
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
                            loadUrl(url)
                            if(!active){visibility=android.view.View.INVISIBLE;onPause()}
                        }
                    }
                } catch (_: RuntimeException) {
                    alive.set(false)
                    val page = host.getChildAt(0) as? WebView
                    host.removeAllViews()
                    page?.destroy()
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
            }, modifier = Modifier.fillMaxSize().testTag("household-web"), onReset = null,
                onRelease = { host ->
                    alive.set(false)
                    val page = host.getChildAt(0) as? WebView
                    host.removeAllViews()
                    page?.apply { stopLoading(); destroy() }
                })
        }
        if (loading || error != null) Column(Modifier.fillMaxSize().background(backdrop).padding(Ui.space3),
            horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.Center) {
            if (loading) {
                CircularProgressIndicator(Modifier.size(22.dp), color = Ui.mint, trackColor = Ui.line, strokeWidth = 2.dp)
                Text("Opening household…", fontSize = Ui.textMeta, color = Ui.soft, modifier = Modifier.padding(top = Ui.space3))
            } else {
                Text(error.orEmpty(), fontSize = Ui.textSmall, lineHeight = 18.sp, color = Ui.ink, textAlign = TextAlign.Center)
                TextButton(onClick = { attempt++ }, modifier = Modifier.padding(top = Ui.space1)) { Text("Try again", fontSize = Ui.textBody) }
            }
        }
    }
}
