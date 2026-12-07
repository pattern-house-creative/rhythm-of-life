package io.github.pattern_house_creative.rhythm.launcher

import android.annotation.SuppressLint
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.view.WindowManager
import android.webkit.CookieManager
import android.webkit.JavascriptInterface
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.activity.ComponentActivity
import org.json.JSONObject
import java.io.ByteArrayInputStream
import java.net.HttpURLConnection
import java.net.URL
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors

/**
 * Locked things on this phone (docs/security.md, Locked things). A page of the APK's own, `assets/vault/`, with the
 * launcher's copy of the web app's vault code (`crypto.js`, kept equal to `app/src/vault/crypto.ts` by the app's
 * tests): it opens the person's locked notes and files and locks a Private note, and never loads code from the NAS.
 * The page is served at a made-up address this activity answers itself; it may navigate nowhere and fetch nothing.
 * It reaches the household only through [Bridge], which asks the household this launcher is connected to with the
 * phone's session cookie, and takes only `/api/vault` and the two reads of `/api/memories` the page needs.
 *
 * The vault key lives in the page's memory alone. Leaving this screen ends the activity and the page with it, so the
 * key goes; the page drops it after 5 idle minutes too. A screenshot or Recents thumbnail never shows what is open.
 */
class VaultActivity : ComponentActivity() {
    internal lateinit var web: WebView
    private val pool: ExecutorService = Executors.newSingleThreadExecutor()
    private var origin = ""

    @SuppressLint("SetJavaScriptEnabled")
    override fun onCreate(savedInstanceState: Bundle?) {
        // Never restored: a page's state, and its key above all, is never saved with the activity.
        super.onCreate(null)
        window.setFlags(WindowManager.LayoutParams.FLAG_SECURE, WindowManager.LayoutParams.FLAG_SECURE)
        origin = LauncherStore(this).origin
        web = withWebProvider { WebView(this) }
        web.settings.apply {
            javaScriptEnabled = true
            domStorageEnabled = false
            allowFileAccess = false
            allowContentAccess = false
            cacheMode = WebSettings.LOAD_NO_CACHE
            javaScriptCanOpenWindowsAutomatically = false
            setSupportMultipleWindows(false)
            setGeolocationEnabled(false)
        }
        web.webViewClient = object : WebViewClient() {
            override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest) = true
            override fun shouldInterceptRequest(view: WebView, request: WebResourceRequest): WebResourceResponse =
                serve(assets, request.url, request.method)
        }
        web.addJavascriptInterface(Bridge(), BRIDGE)
        setContentView(web)
        web.loadUrl("$PAGE/index.html")
    }

    override fun onStop() {
        super.onStop()
        // Leaving the screen closes the vault: the page, and the key in it, end with the activity.
        if (!isChangingConfigurations) finish()
    }

    override fun onDestroy() {
        pool.shutdownNow()
        if (::web.isInitialized) {
            web.removeJavascriptInterface(BRIDGE)
            web.destroy()
        }
        super.onDestroy()
    }

    /** What the page may ask of the household: one request at a time, answered through rhythmVaultAnswer. */
    inner class Bridge {
        @JavascriptInterface
        fun send(id: Int, path: String, body: String) {
            val allowed = id > 0 && body.length <= MAX_REQUEST && origin.isNotEmpty() &&
                (path == "/api/vault" || (path == "/api/memories" && memoryRead(body)))
            if (!allowed) { answer(id, 400, ""); return }
            try { pool.execute { val (status, text) = request(path, body); answer(id, status, text) } }
            catch (_: java.util.concurrent.RejectedExecutionException) { }
        }
    }

    private fun answer(id: Int, status: Int, text: String) = runOnUiThread {
        if (!isDestroyed && ::web.isInitialized)
            web.evaluateJavascript("window.rhythmVaultAnswer($id,$status,${JSONObject.quote(text)})", null)
    }

    private fun request(path: String, body: String): Pair<Int, String> = try {
        val connection = URL(origin + path).openConnection() as HttpURLConnection
        try {
            connection.instanceFollowRedirects = false
            connection.connectTimeout = 8000; connection.readTimeout = 40000
            connection.useCaches = false
            connection.setRequestProperty("Accept", "application/json")
            connection.setRequestProperty("Cache-Control", "no-store")
            connection.setRequestProperty("Origin", origin)
            withWebProvider { CookieManager.getInstance().getCookie(origin) }?.let { connection.setRequestProperty("Cookie", it) }
            if (body.isNotEmpty()) {
                connection.requestMethod = "POST"; connection.doOutput = true
                connection.setRequestProperty("Content-Type", "application/json")
                connection.outputStream.use { it.write(body.toByteArray(Charsets.UTF_8)) }
            }
            val status = connection.responseCode
            if (status != 200 || connection.contentType?.startsWith("application/json") != true) status to ""
            else status to connection.inputStream.use { input ->
                val output = java.io.ByteArrayOutputStream()
                val chunk = ByteArray(65536)
                while (true) {
                    val count = input.read(chunk)
                    if (count < 0) break
                    check(output.size() + count <= MAX_ANSWER)
                    output.write(chunk, 0, count)
                }
                output.toString(Charsets.UTF_8.name())
            }
        } finally { connection.disconnect() }
    } catch (_: Exception) { 0 to "" }

    companion object {
        private const val BRIDGE = "RhythmVaultBridge"
        private const val HOST = "vault.rhythm.invalid"
        internal const val PAGE = "https://$HOST"
        // One file's ciphertext as base64 (7,001,432 characters) and the rest of a step or an answer.
        private const val MAX_REQUEST = 7_400_000
        private const val MAX_ANSWER = 7_500_000
        private val files = mapOf(
            "/index.html" to "text/html", "/vault.js" to "text/javascript", "/crypto.js" to "text/javascript",
            "/vault.css" to "text/css",
        )

        fun open(context: Context) = context.startActivity(Intent(context, VaultActivity::class.java))

        /** The page's own files, from the APK, at the page's made-up address; nothing else answers but 404. */
        internal fun serve(assets: android.content.res.AssetManager, url: Uri, method: String): WebResourceResponse {
            val type = files[url.path]
            val ours = method == "GET" && url.scheme == "https" && url.authority == HOST && url.query == null
            val headers = mapOf("Cache-Control" to "no-store", "X-Content-Type-Options" to "nosniff")
            if (!ours || type == null) return WebResourceResponse("text/plain", "utf-8", 404, "Not found", headers, ByteArrayInputStream(ByteArray(0)))
            return WebResourceResponse(type, "utf-8", 200, "OK", headers, assets.open("vault${url.path}"))
        }

        /** The memory reads the page may make: its person's Private list, and one memory whole before it is locked. */
        internal fun memoryRead(body: String): Boolean = runCatching {
            val request = JSONObject(body)
            val keys = request.keys().asSequence().toSet()
            when (request.optString("op")) {
                "list" -> keys == setOf("op", "scope") && request.optString("scope") == "private"
                "get" -> keys == setOf("op", "id") && request.optString("id").matches(Regex("^[0-9a-f-]{36}$"))
                else -> false
            }
        }.getOrDefault(false)
    }
}
