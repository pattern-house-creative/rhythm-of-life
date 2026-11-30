package io.github.pattern_house_creative.rhythm.launcher

import android.app.ActivityManager
import android.content.Context
import android.content.Intent
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.CustomAccessibilityAction
import androidx.compose.ui.semantics.customActions
import androidx.compose.ui.semantics.isTraversalGroup
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.currentStateAsState
import androidx.lifecycle.repeatOnLifecycle
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update
import java.lang.ref.WeakReference

/**
 * What the reader shows: a dashboard, a star or the household's sign-in page, the household address it belongs to,
 * and its title for Recents. This is all the reader keeps when Android recreates it; the page's own state (form
 * values, history, its session) is never saved with it.
 */
internal data class ReaderPage(val origin: String, val url: String, val title: String) {
    /** Shown only while Home is connected to the same household, and only a page of that household. */
    fun allowedFor(current: String): Boolean {
        if (origin != current || householdOrigin(origin) != origin) return false
        if (signIn) return true
        // Restore the launch destination, never a URL a page navigated to (which could include sign-in parameters).
        val prefix = "$origin/$LAUNCHER_READER#rhythm-launcher="
        if (!url.startsWith(prefix)) return false
        val target = url.removePrefix(prefix)
        return target == "builtin:glucose" || (
            target.substringBefore(':') in setOf("dashboard", "star") && target.substringAfter(':', "").isNotBlank()
        )
    }
    /** The household's own sign-in, which stays open when Home finds access lost. */
    val signIn get() = url == origin
    fun intent(context: Context): Intent = Intent(context, ReaderActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        .putExtra(ORIGIN, origin).putExtra(URL, url).putExtra(TITLE, title)
    fun save(out: Bundle) { out.putString(ORIGIN, origin); out.putString(URL, url); out.putString(TITLE, title) }
    companion object {
        private const val ORIGIN = "reader.origin"
        private const val URL = "reader.url"
        private const val TITLE = "reader.title"
        fun from(saved: Bundle?): ReaderPage? {
            val origin = saved?.getString(ORIGIN) ?: return null
            val url = saved.getString(URL) ?: return null
            return ReaderPage(origin, url, saved.getString(TITLE).orEmpty())
        }
    }
}

/** Access the reader found lost, for Home: a count that rises once per loss. */
internal object ReaderEvents {
    val accessLost = MutableStateFlow(0)
}

/**
 * The dashboard reader. It is an activity in a task of its own, so Home, the Home gesture and switching apps leave it
 * waiting in Recents with its page as it was; Back and Return to Home close it and take it out of Recents. There is
 * one at most (singleTask), with one WebView: opening another dashboard replaces its page. Turning the phone keeps the
 * page (the manifest handles those changes in place). When Android ends the process, the reader comes back from Recents
 * on the same page, which checks access again before it shows anything.
 */
class ReaderActivity : ComponentActivity() {
    private var page by mutableStateOf<ReaderPage?>(null)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge(statusBarStyle = SystemBarStyle.dark(android.graphics.Color.TRANSPARENT),
            navigationBarStyle = SystemBarStyle.dark(android.graphics.Color.TRANSPARENT))
        val opened = ReaderPage.from(savedInstanceState) ?: ReaderPage.from(intent.extras)
        if (opened == null || !opened.allowedFor(LauncherStore(this).origin)) { finishAndRemoveTask(); return }
        show(opened)
        setContent { MaterialTheme(typography = ObservatoryTypography, colorScheme = ObservatoryColors) {
            CompositionLocalProvider(LocalContentColor provides Ui.ink) {
                page?.let { shown -> ReaderScreen(shown, accessLost = {
                    ReaderEvents.accessLost.update { it + 1 }
                    if (!shown.signIn) close()
                }, close = ::returnHome) }
            }
        } }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        val next = ReaderPage.from(intent.extras) ?: return
        if (!next.allowedFor(LauncherStore(this).origin)) return
        setIntent(intent)
        show(next)
    }

    override fun onResume() {
        super.onResume()
        // Signed out, or connected to another household, while this waited in Recents: never show the old page.
        // Checked on every return: a quick return resumes the reader without stopping and starting it again.
        if (page?.allowedFor(LauncherStore(this).origin) == false) close()
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        page?.save(outState)
    }

    override fun onDestroy() {
        if (current?.get() === this) current = null
        super.onDestroy()
    }

    private fun show(next: ReaderPage) {
        // Opened from Recents or another dashboard: its first reads go out now (EarlyReads); a tap on Home already asked.
        if (!next.signIn) EarlyReads.start(next.origin, EarlyReads.planFor(next.origin, next.url))
        page = next
        current = WeakReference(this)
        val label = next.title.ifBlank { null }
        @Suppress("DEPRECATION")
        setTaskDescription(if (android.os.Build.VERSION.SDK_INT >= 33)
            ActivityManager.TaskDescription.Builder().setLabel(label).setBackgroundColor(Ui.night.toArgb()).build()
            else ActivityManager.TaskDescription(label))
    }

    private fun close() = finishAndRemoveTask()

    private fun returnHome() {
        // Recents may have brought the reader forward over a different app.
        startActivity(Intent(this, MainActivity::class.java).setAction(Intent.ACTION_MAIN)
            .addCategory(Intent.CATEGORY_HOME).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        close()
    }

    internal companion object {
        @Volatile private var current: WeakReference<ReaderActivity>? = null

        fun open(context: Context, page: ReaderPage) = context.startActivity(page.intent(context))

        /** The page the reader shows now, if it runs. */
        fun shown(): ReaderPage? = current?.get()?.page

        /**
         * Ends the reader and takes it out of Recents, whether it runs or Recents only keeps it after Android ended the
         * process. With [keepSignIn], a reader showing the household's sign-in stays.
         */
        fun closeAll(context: Context, keepSignIn: Boolean = false) {
            if (keepSignIn && shown()?.signIn == true) return
            val name = ReaderActivity::class.java.name
            context.getSystemService(ActivityManager::class.java)?.appTasks.orEmpty().forEach { task ->
                runCatching {
                    val info = task.taskInfo
                    if (info.baseIntent.component?.className == name || info.baseActivity?.className == name) task.finishAndRemoveTask()
                }
            }
        }
    }
}

@Composable
internal fun ReaderScreen(page: ReaderPage, accessLost: () -> Unit, close: () -> Unit) {
    val context = LocalContext.current
    val store = remember { LauncherStore(context) }
    val systemStill = android.provider.Settings.Global.getFloat(context.contentResolver,
        android.provider.Settings.Global.ANIMATOR_DURATION_SCALE, 1f) == 0f
    val still = store.still || systemStill
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val state by lifecycle.currentStateAsState()
    val visible = state.isAtLeast(Lifecycle.State.RESUMED)
    var online by remember { mutableStateOf(true) }
    DisposableEffect(context) {
        val manager = context.getSystemService(android.net.ConnectivityManager::class.java)
        val handler = android.os.Handler(android.os.Looper.getMainLooper())
        val callback = object : android.net.ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: android.net.Network) { handler.post { online = true } }
            override fun onLost(network: android.net.Network) { handler.post { online = manager.activeNetwork != null } }
        }
        online = manager.activeNetwork != null
        manager.registerDefaultNetworkCallback(callback)
        onDispose { manager.unregisterNetworkCallback(callback) }
    }
    val entering = remember(page.url) { Animatable(if (still) 1f else 0f) }
    val onDenied by rememberUpdatedState(accessLost)
    var checked by remember(page.url, online) { mutableStateOf(false) }
    var mounted by remember(page.url, online) { mutableStateOf(false) }
    var checkFailed by remember(page.url, online) { mutableStateOf(false) }
    var retry by remember { mutableIntStateOf(0) }
    LaunchedEffect(lifecycle, page.url, online, retry) {
        if (!online || page.signIn) return@LaunchedEffect
        val client = HouseholdClient(page.origin)
        // A quick switch can pause and resume between two Compose frames. Observe each lifecycle transition.
        lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
            checkFailed = false
            try {
                client.verifyAccess()
                checked = true
                mounted = true
                awaitCancellation()
            } catch (e: CancellationException) {
                throw e
            } catch (_: HouseholdAccessDenied) {
                onDenied()
            } catch (_: Exception) {
                checkFailed = true
            } finally {
                checked = false
            }
        }
    }
    LaunchedEffect(page.url, still) { entering.animateTo(1f, tween(if (still) 0 else 500, easing = ObservatoryEase)) }
    Column(Modifier.testTag("full-household").semantics {
        isTraversalGroup = true
        customActions = listOf(CustomAccessibilityAction("Return to Home") { close(); true })
    }.fillMaxSize().graphicsLayer { alpha = entering.value; translationY = (1f - entering.value) * 35.dp.toPx() }
        .background(Ui.night).safeDrawingPadding()) {
        if (online && sameOrigin(page.origin, page.url)) key(page.url) {
            Box(Modifier.weight(1f).fillMaxWidth()) {
                if (mounted || page.signIn) {
                    RestrictedWeb(page.origin, page.url, Modifier.fillMaxSize(),
                        active = visible && (checked || page.signIn), accessLost = accessLost)
                }
                if (!checked && !page.signIn) Column(Modifier.fillMaxSize().background(Ui.night).padding(Ui.space6)) {
                    Text(if (checkFailed) "Cannot verify household access" else "Opening household…", color = Ui.ink)
                    if (checkFailed) TextButton(onClick = { retry++ }) { Text("Try again") }
                }
            }
        }
        else Column(Modifier.padding(Ui.space6)) {
            Text("Offline · reconnect to open this view", fontSize = Ui.textLead, lineHeight = 22.sp, color = Ui.ink)
            TextButton(onClick = close, modifier = Modifier.padding(top = Ui.space2)) { Text("Return to Home", fontSize = Ui.textBody) }
        }
    }
}
