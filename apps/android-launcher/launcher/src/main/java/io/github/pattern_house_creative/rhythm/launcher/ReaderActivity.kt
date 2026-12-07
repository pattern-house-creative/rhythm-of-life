package io.github.pattern_house_creative.rhythm.launcher

import android.animation.ValueAnimator
import android.app.ActivityManager
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.SystemClock
import android.view.ViewTreeObserver
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.addCallback
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.annotation.RequiresApi
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.CustomAccessibilityAction
import androidx.compose.ui.semantics.customActions
import androidx.compose.ui.semantics.isTraversalGroup
import androidx.compose.ui.semantics.semantics
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.LifecycleRegistry
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update

/**
 * What a reader shows: a dashboard, a star, a place (Memories, the sky, a search) or the household's sign-in page, the
 * household address it belongs to, and its title for Recents. This is all the reader keeps when Android recreates it; the
 * page's own state (form values, history, its session) is never saved with it.
 */
internal data class ReaderPage(val origin: String, val url: String, val title: String) {
    // The launch destination, never a URL a page navigated to (which could include sign-in parameters).
    private val target: String? get() = url.removePrefix("$origin/$LAUNCHER_READER#rhythm-launcher=").takeIf { it != url }

    /** Shown only while Home is connected to the same household, and only a page of that household. */
    fun allowedFor(current: String): Boolean {
        if (origin != current || householdOrigin(origin) != origin) return false
        if (signIn) return true
        val target = target ?: return false
        return target == "builtin:glucose" || target in PLACES || (
            target.substringBefore(':') in setOf("dashboard", "star") && target.substringAfter(':', "").isNotBlank()
        )
    }
    /**
     * The household's own sign-in, which stays open when Home finds access lost: its address, or the app's sign-in page
     * ([householdSignIn]), which a reader saved before that page existed may still name as the address alone.
     */
    val signIn get() = url == origin || url == householdSignIn(origin)
    /**
     * Which card of Recents the page belongs to: one for each dashboard, one for the glucose reader, one for Memories and
     * one for the sky, where a star and a search open too.
     */
    val card: String get() = when {
        signIn -> "sign-in"
        target?.startsWith("dashboard:") == true || target == "builtin:glucose" || target == MEMORIES -> target.orEmpty()
        else -> SKY
    }
    /**
     * The card's name for Android, which keeps one task for each (documentLaunchMode in the manifest). It says nothing:
     * neither the household's address nor the dashboard's id stands in a list of tasks.
     */
    val document: String get() = "rhythm-page:" + java.security.MessageDigest.getInstance("SHA-256")
        .digest("$origin $card".toByteArray(Charsets.UTF_8)).take(16).joinToString("") { "%02x".format(it) }
    /**
     * The address that brings this page back where it was left, for a household that reads the mark
     * ([HouseholdClient.bringsPagesBack]): a dashboard's. Any other page is the same address again.
     */
    val returnUrl: String get() = if (target?.startsWith("dashboard:") == true) "$url&return=1" else url
    /** Whether a card showing this page stays as it was left when [next] is asked for: the same page, or the sky itself. */
    fun staysFor(next: ReaderPage): Boolean = origin == next.origin && card == next.card && (url == next.url || next.target == SKY)

    fun intent(context: Context): Intent = Intent(context, ReaderActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        .setData(Uri.parse(document)).putExtra(ORIGIN, origin).putExtra(URL, url).putExtra(TITLE, title)
    fun save(out: Bundle) { out.putString(ORIGIN, origin); out.putString(URL, url); out.putString(TITLE, title) }
    companion object {
        private const val ORIGIN = "reader.origin"
        private const val URL = "reader.url"
        private const val TITLE = "reader.title"
        private const val MEMORIES = "place:memories"
        private const val SKY = "place:sky"
        private val PLACES = setOf(MEMORIES, SKY, "place:search")
        fun from(saved: Bundle?): ReaderPage? {
            val origin = saved?.getString(ORIGIN) ?: return null
            val url = saved.getString(URL) ?: return null
            return ReaderPage(origin, currentReader(origin, url), saved.getString(TITLE).orEmpty())
        }
    }
}

/** Access the reader found lost, for Home: a count that rises once per loss. */
internal object ReaderEvents {
    val accessLost = MutableStateFlow(0)
}

/**
 * The reader: one for each open page, each in a task of its own ([OpenPages]), so every page opened is a card in Recents
 * until it is swiped away. Home, Back, Return to Home and switching apps leave it there with its page as it was; opening
 * the same page again brings that card forward. Turning the phone keeps the page (the manifest handles those changes in
 * place). A page the phone had to drop, with the process, with the WebView's renderer or for its memory, keeps its card
 * and loads again when it is returned to, at its place when the household can put it back there. The household's sign-in
 * page alone closes with Back, as it always has.
 */
class ReaderActivity : ComponentActivity() {
    internal var page by mutableStateOf<ReaderPage?>(null)
        private set
    /** Who the household's last answered check was for; null until one answers. What is shown was read for that login. */
    internal var login: Login? = null
    internal data class Login(val scope: String?)
    /**
     * What [OpenPages.forgotten] was when the household was last asked about this page and let it be shown; -1 before that,
     * and once the card is closed. The page leaves a picture only while the two are the same.
     */
    internal var cleared = -1
    /**
     * The page's own time, from when its card comes to the front until Android stops it. A card that a slide bares for a
     * moment as another one leaves (ReaderBar) is started too, and its page goes on waiting, dropped or not.
     */
    private val seen = LifecycleRegistry(this)
    init { lifecycle.addObserver(LifecycleEventObserver { _, event -> if (event != Lifecycle.Event.ON_START) seen.handleLifecycleEvent(event) }) }
    internal val web = ReaderWeb(seen)
    /** When the page was last in front: the ones used last stay loaded ([OpenPages.makeRoom]). */
    internal var used = 0L
        private set
    /** Counts the times Android said that this card has come in and stands in front. */
    internal var entered = 0
        private set
    /** Sent to the back, behind the page that took its place (ReaderBar), and not stopped yet. */
    internal var leaving = false
    /** Whether the window shows the page alone: nothing unfolded over it and not slid aside (ReaderBar). */
    internal var pageAlone: () -> Boolean = { true }
    /** How much of the bar is there: it comes in once its page has grown out of Home. */
    internal var bar by mutableFloatStateOf(1f)
        private set
    /** Made see-through, so that what it grows out of stays in sight until its first frame (res/values-v31/reader.xml). */
    private var seeThrough = Build.VERSION.SDK_INT >= 31
    /** Asked to go Home, and still here. */
    private var goingHome = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge(statusBarStyle = SystemBarStyle.dark(android.graphics.Color.TRANSPARENT),
            navigationBarStyle = SystemBarStyle.dark(android.graphics.Color.TRANSPARENT))
        val opened = ReaderPage.from(savedInstanceState) ?: ReaderPage.from(intent.extras)
        if (opened == null || !opened.allowedFor(LauncherStore(this).origin)) { finishAndRemoveTask(); return }
        OpenPages.follow(this)
        // Android made the reader again for a page that was open: this is a return to it.
        web.returning = savedInstanceState != null || intent.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY != 0
        show(opened)
        // Asked last: anything unfolded on the screen that Back should fold first adds a BackHandler of its own.
        onBackPressedDispatcher.addCallback(this) { returnHome() }
        setContent { MaterialTheme(typography = ObservatoryTypography, colorScheme = ObservatoryColors) {
            CompositionLocalProvider(LocalContentColor provides Ui.ink) {
                page?.let { shown ->
                    ReaderWithBar(shown, verified = { scope -> verified(scope) }, accessLost = ::accessLost, home = ::returnHome) {
                        ReaderScreen(shown, web, verified = { scope, asked -> verified(scope, asked) },
                            accessLost = ::accessLost, close = ::returnHome)
                    }
                }
            }
        } }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        val next = ReaderPage.from(intent.extras) ?: return
        if (!next.allowedFor(LauncherStore(this).origin)) return
        if (page?.staysFor(next) == true) return
        setIntent(intent)
        web.returning = false
        show(next)
    }

    override fun onStart() {
        super.onStart()
        goingHome = false
        val page = page ?: return
        val grows = HomeMotion.grows(page)
        if (grows) bar = 0f
        val window = window.decorView
        val latest = SystemClock.uptimeMillis() + 1_000
        window.viewTreeObserver.addOnPreDrawListener(object : ViewTreeObserver.OnPreDrawListener {
            override fun onPreDraw(): Boolean {
                // A first frame now would cut the growing card short (HomeMotion). What it opens goes on meanwhile.
                if (HomeMotion.grows(page) && SystemClock.uptimeMillis() < latest) return false
                window.viewTreeObserver.removeOnPreDrawListener(this)
                if (Build.VERSION.SDK_INT >= 31 && seeThrough) window.viewTreeObserver.registerFrameCommitCallback {
                    window.post { if (seeThrough) { seeThrough = false; setTranslucent(false) } }
                }
                if (grows) ValueAnimator.ofFloat(0f, 1f).apply {
                    duration = Ui.calm.toLong()
                    addUpdateListener { bar = it.animatedFraction }
                }.start()
                return true
            }
        })
    }

    /** A slide put this card in front: what is under it stays in sight until the slide is over, and says so (ReaderBar). */
    @RequiresApi(30) internal fun leaveUnder() { seeThrough = false; setTranslucent(true) }

    override fun onResume() {
        super.onResume()
        used = android.os.SystemClock.uptimeMillis()
        // Signed out, or connected to another household, while this waited in Recents: never show the old page.
        // Checked on every return: a quick return resumes the reader without stopping and starting it again.
        if (page?.allowedFor(LauncherStore(this).origin) == false) finishAndRemoveTask() else OpenPages.list(this)
    }

    override fun onEnterAnimationComplete() { super.onEnterAnimationComplete(); entered++ }

    override fun onPause() {
        if (!isFinishing) keepPicture()
        super.onPause()
    }

    /** Still on the screen: how the page looks now is how it was left. */
    internal fun keepPicture() { if (pageAlone()) OpenPages.left(this, web.box) }

    override fun onStop() {
        super.onStop()
        leaving = false
        OpenPages.makeRoom(this)
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        page?.save(outState)
    }

    override fun onDestroy() {
        super.onDestroy()
        OpenPages.ended(this)
    }

    private fun show(next: ReaderPage) {
        // Opened from Recents or another page: its first reads go out now (EarlyReads); a tap on Home already asked.
        if (!next.signIn) EarlyReads.start(next.origin, EarlyReads.planFor(next.origin, next.url))
        page = next
        OpenPages.started(this)
        val label = next.title.ifBlank { null }
        @Suppress("DEPRECATION")
        setTaskDescription(if (android.os.Build.VERSION.SDK_INT >= 33)
            ActivityManager.TaskDescription.Builder().setLabel(label).setBackgroundColor(Ui.night.toArgb()).build()
            else ActivityManager.TaskDescription(label))
    }

    private fun verified(scope: String?, asked: Int? = null): Boolean {
        if (OpenPages.verified(this, scope, asked)) return true
        showHome(inPlace = true)
        return false
    }

    private fun accessLost() {
        ReaderEvents.accessLost.update { it + 1 }
        if (page?.signIn == true) return
        showHome(inPlace = true)
        OpenPages.closeAll(this, keepSignIn = true)
    }

    /** Home, whatever app was in front before this one. The page stays in Recents; the sign-in page closes. */
    private fun returnHome() {
        val page = page
        if (page == null || page.signIn) { showHome(); finishAndRemoveTask(); return }
        if (goingHome) return
        goingHome = true
        // Should Home not come, Back works again.
        window.decorView.postDelayed({ goingHome = false }, 1_000)
        HomeMotion.close(this, page) { moves -> showHome(inPlace = moves || keepsStill(this)) }
    }

    /** [inPlace]: without Android's own slide between two tasks. */
    private fun showHome(inPlace: Boolean = false) {
        // Only from the front: a page that closes while another app is used leaves that app alone.
        if (!lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)) return
        // The Home that is open, as it was left. Asked for as Android's Home instead, a launcher that is not the phone's
        // Home app would be started a second time.
        val home = getSystemService(ActivityManager::class.java)?.appTasks.orEmpty().firstOrNull { task ->
            runCatching { task.taskInfo.baseIntent.component?.className }.getOrNull() == MainActivity::class.java.name
        }
        if (home != null && inPlace && runCatching {
                // Android finds the open Home only when it is asked for as what it is: the phone's Home, or an app's screen.
                val asked = Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_HOME)
                val phones = home.taskInfo.baseIntent.hasCategory(Intent.CATEGORY_HOME) &&
                    packageManager.resolveActivity(asked, PackageManager.MATCH_DEFAULT_ONLY)?.activityInfo?.packageName == packageName
                startActivity((if (phones) asked.setPackage(packageName) else Intent(this, MainActivity::class.java))
                    .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK).putExtra(MainActivity.BACK, true), OpenPages.inPlace(window.decorView))
            }.isSuccess) return
        if (home != null && runCatching { home.moveToFront() }.isSuccess) return
        startActivity(Intent(this, MainActivity::class.java).setAction(Intent.ACTION_MAIN)
            .addCategory(Intent.CATEGORY_HOME).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
    }
}

/** How long an open page waits before it asks the household again when nobody answered, doubling up to a minute. */
private const val RECHECK_MS = 5_000L

/**
 * One page and the check behind it. A page not open yet is checked before its WebView is made. An open one is there at
 * once on every return, as it was left, with or without signal: nothing covers it while the household is asked, and
 * nobody answering changes nothing, since a page says itself when its data was read. It is covered when the household
 * answers that it may not be shown: access refused or another login ([verified] answers false), which close every open
 * page, or an answer that is not the household's, which offers to ask again. A page Android ended with the process is a
 * return too, and stands behind its last picture, when there is one, from the first moment and for [OPEN_MS] at most.
 */
@Composable
internal fun ReaderScreen(page: ReaderPage, web: ReaderWeb, verified: (String?, Int) -> Boolean, accessLost: () -> Unit, close: () -> Unit) {
    val context = LocalContext.current
    val activity = androidx.activity.compose.LocalActivity.current
    val still = keepsStill(context)
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    var online by web::online
    DisposableEffect(context) {
        val manager = context.getSystemService(android.net.ConnectivityManager::class.java)
        val handler = android.os.Handler(android.os.Looper.getMainLooper())
        val callback = object : android.net.ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: android.net.Network) { handler.post { online = true } }
            // The default network's callback: lost means no other took its place. Asking for the active one here races.
            override fun onLost(network: android.net.Network) { handler.post { online = false } }
        }
        online = manager.activeNetwork != null
        manager.registerDefaultNetworkCallback(callback)
        onDispose { manager.unregisterNetworkCallback(callback) }
    }
    // What grew out of Home stays in front until the page has drawn, and is not kept after that.
    var grown by remember(page.url) { mutableStateOf(HomeMotion.grown(page)) }
    val fromHome = remember(page.url) { HomeMotion.takeOpened(page) }
    val since = remember(page.url) { SystemClock.uptimeMillis() }
    val onVerified by rememberUpdatedState(verified)
    val onDenied by rememberUpdatedState(accessLost)
    var mounted by remember(page.url) { mutableStateOf(page.signIn) }
    var revoked by remember(page.url) { mutableStateOf(false) }
    var denied by remember(page.url) { mutableStateOf(false) }
    var checkFailed by remember(page.url) { mutableStateOf(false) }
    // Asked again from the cover, which stays until the household answered.
    var asking by remember(page.url) { mutableStateOf(false) }
    // A page that was covered got the same answer and cleared itself, so it loads again once the household answers.
    var loaded by remember(page.url) { mutableIntStateOf(0) }
    var retry by remember { mutableIntStateOf(0) }
    // A page that comes back with its process: how it was left, until its WebView is there with the same picture.
    var left by remember(page.url) { mutableStateOf(if (web.returning) OpenPages.picture(page) else null) }
    var missed by remember(page.url) { mutableStateOf(false) }
    LaunchedEffect(page.url) {
        // It never passes for the page: when its time is up, the reader says what is wrong.
        if (left != null) lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            delay(OPEN_MS)
            if (left != null) { left = null; if (missed) checkFailed = true }
        }
    }
    LaunchedEffect(lifecycle, page.url, online, retry) {
        if (!online || page.signIn) return@LaunchedEffect
        val client = HouseholdClient(page.origin)
        // A quick switch can pause and resume between two Compose frames. Observe each lifecycle transition.
        lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
            var wait = RECHECK_MS
            while (true) {
                try {
                    val asked = OpenPages.forgotten
                    val scope = client.verifyAccess()
                    // One nobody answered is opened again too, now that somebody does.
                    if (mounted && (checkFailed || web.unanswered)) loaded++
                    if (onVerified(scope, asked)) mounted = true else { revoked = true; web.covered = true }
                    checkFailed = false
                    asking = false
                    missed = false
                    left = null
                    awaitCancellation()
                } catch (e: CancellationException) {
                    throw e
                } catch (_: HouseholdAccessDenied) {
                    // Covered from this moment, and not only once the cover is drawn: no picture is taken in between.
                    revoked = true; denied = true; web.covered = true
                    onDenied()
                    awaitCancellation()
                } catch (_: HouseholdUnverified) {
                    checkFailed = true; web.covered = true
                    asking = false
                    awaitCancellation()
                } catch (_: Exception) {
                    // Nobody answered. A page not open yet says so; an open one, or one behind its picture, stays and is
                    // checked as soon as it can be.
                    if (!mounted && left == null || checkFailed) { checkFailed = true; asking = false; awaitCancellation() }
                    missed = true
                }
                delay(wait)
                wait = minOf(wait * 2, 60_000L)
            }
        }
    }
    SideEffect { web.covered = !mounted || checkFailed || revoked }
    Column(Modifier.testTag("full-household").semantics {
        isTraversalGroup = true
        customActions = listOf(CustomAccessibilityAction("Return to Home") { close(); true })
    }.fillMaxSize().background(Ui.night).safeDrawingPadding()) {
        if ((mounted || online || left != null) && sameOrigin(page.origin, page.url)) key(page.url) {
            Box(Modifier.weight(1f).fillMaxWidth()) {
                if (mounted) key(loaded) {
                    RestrictedWeb(page.origin, page.url, Modifier.fillMaxSize(), reader = web, picture = { OpenPages.picture(page) },
                        returnUrl = page.returnUrl, still = still, home = close,
                        cover = {
                            PageCover(page, grown, since, still)
                            DisposableEffect(Unit) { onDispose { grown = null } }
                        },
                        drawn = { if (it && fromHome) web.focus() }, open = { asked -> (activity as? ReaderActivity)?.let { openAsked(it, asked) } },
                        accessLost = { revoked = true; denied = true; accessLost() })
                }
                val waits = left.takeIf { !mounted && !checkFailed && !revoked }
                if (waits != null) PagePicture(waits, web, if (!online) NO_SIGNAL else if (missed) NO_ANSWER else null)
                else if (checkFailed && !asking) PageFailure(ACCESS_UNCHECKED, { asking = true; retry++ }, close)
                else if (revoked && !page.signIn) PageRefused(if (denied) ACCESS_LOST else "")
                else if (!mounted || checkFailed) PageCover(page, grown, since, still)
            }
        }
        // It opens by itself once there is signal; asked now, it looks again whether there is.
        else PageFailure("Offline · reconnect to open this view", {
            online = context.getSystemService(android.net.ConnectivityManager::class.java).activeNetwork != null
        }, close)
    }
}
