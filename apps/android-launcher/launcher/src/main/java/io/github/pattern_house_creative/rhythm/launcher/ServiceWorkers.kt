package io.github.pattern_house_creative.rhythm.launcher

import android.app.Application
import android.webkit.ServiceWorkerClient
import android.webkit.ServiceWorkerController
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import java.io.ByteArrayInputStream
import java.io.File

/*
 * The launcher has no service worker. The household's web app registers one for its whole address, and the household's
 * sign-in page is that app. In the launcher such a worker could answer a Home card from its own stored files, and signing out
 * would leave it: WebStorage.deleteAllData takes neither workers nor Cache Storage. So none is let in (refuseServiceWorkers),
 * and one that a launcher before 0.1.38 let in goes when the app starts (removeServiceWorkers).
 */

/** Whether a request fetches a service worker's script: the browser itself puts this header on every such request. */
internal fun isServiceWorkerScript(headers: Map<String, String>): Boolean = headers.keys.any { it.equals("Service-Worker", ignoreCase = true) }

/** From now on no page of the launcher gets a service worker: registering one fails, and the page goes on without it. */
internal fun refuseServiceWorkers() = ServiceWorkerController.getInstance().setServiceWorkerClient(object : ServiceWorkerClient() {
    override fun shouldInterceptRequest(request: WebResourceRequest): WebResourceResponse? =
        if (!isServiceWorkerScript(request.requestHeaders.orEmpty())) null
        else WebResourceResponse("text/plain", "utf-8", 403, "Forbidden", emptyMap(), ByteArrayInputStream(ByteArray(0)))
})

/**
 * Deletes the service workers kept in WebView's folder, with their scripts and Cache Storage, for every address: WebView keeps
 * all of it in one folder of its profile, and kept it beside the profile in old versions. Cookies and page storage stay.
 * Only while WebView has not started in this process, since it holds those files open from then on.
 */
internal fun removeServiceWorkers(webView: File) =
    listOf(File(webView, "Default"), webView).forEach { File(it, "Service Worker").deleteRecursively() }

/** Starts before any screen, service or tile of the launcher, and so before WebView. */
class LauncherApplication : Application() {
    override fun onCreate() {
        super.onCreate()
        removeServiceWorkers(File(dataDir, "app_webview"))
    }
}
