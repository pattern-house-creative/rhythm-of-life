package io.github.pattern_house_creative.rhythm.launcher

import android.app.Activity
import android.app.ActivityManager
import android.app.Application
import android.content.ComponentCallbacks2
import android.content.Context
import android.content.res.Configuration
import android.graphics.Bitmap
import android.graphics.Rect
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.view.PixelCopy
import android.webkit.WebView
import androidx.lifecycle.Lifecycle
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/**
 * The reader's open pages: the one place that knows them. Each has a task of its own, and so one card in Android's
 * Recents ([ReaderPage.card]), from the moment it is opened until the person swipes it away or something closes it here.
 *
 * Android's own list of this app's tasks is the record: it is what Recents shows, it outlives this process, and a card
 * swiped away is gone from it whether the launcher ran or not. Nothing is written down beside it but each card's last
 * picture ([PagePictures]). A task's number rises with each new one, so their order is the order the pages were opened in,
 * and bringing one forward does not move it.
 *
 * The household's sign-in page is a reader too, but never one of the open pages: [pages] leaves it out, and closing
 * everything because access was lost leaves it open.
 *
 * Called on the main thread.
 */
internal object OpenPages {
    /** Readers that run in this process, by their task; a page Android ended with the process has a card and no entry. */
    private val running = mutableMapOf<Int, ReaderActivity>()
    private val listed = MutableStateFlow<List<ReaderPage>>(emptyList())

    private val pictures = PagePictures()
    /**
     * Counts the times everything shown of the household was forgotten: lost access, another login, signing out, the sign-in
     * page. A reader that was open then leaves no picture until the household has answered a check asked after it
     * ([ReaderActivity.cleared]), whatever order its pause and the forgetting come in, and Home's previews are not seen again.
     */
    internal var forgotten = 0
        private set

    /** The open pages in the order they were opened, kept up to date while a reader runs. */
    val pages: StateFlow<List<ReaderPage>> = listed.asStateFlow()

    private class Card(val task: ActivityManager.AppTask, val id: Int, val page: ReaderPage?)

    private fun cards(context: Context): List<Card> {
        val name = ReaderActivity::class.java.name
        return context.getSystemService(ActivityManager::class.java)?.appTasks.orEmpty().mapNotNull { task ->
            // A task that ended between the two calls has no info any more.
            val info = runCatching { task.taskInfo }.getOrNull() ?: return@mapNotNull null
            if (info.baseIntent.component?.className != name && info.baseActivity?.className != name) return@mapNotNull null
            @Suppress("DEPRECATION")
            val id = if (Build.VERSION.SDK_INT >= 29) info.taskId else info.persistentId
            // What it shows now, or what it was opened with: the sky's card can have moved on to another star.
            Card(task, id, running[id]?.page ?: ReaderPage.from(info.baseIntent.extras))
        }.sortedBy { it.id }
    }

    /** Reads the open pages again from Android's list, in the order they were opened. */
    fun list(context: Context): List<ReaderPage> {
        val origin = LauncherStore(context).origin
        return cards(context).mapNotNull { it.page }.filter { !it.signIn && it.allowedFor(origin) }.also { open ->
            listed.value = open
            pictures.only(open)
        }
    }

    /**
     * How [page] looked when it last went to the back, or null: it was never left, it had not drawn, or it is closed. The
     * page's own box in the window, without the system bars or anything the launcher draws beside it, scaled down
     * ([PagePictures]). It goes with its card, and all of them go with lost access, with signing out and with the
     * household's sign-in page, where another login may come. The sign-in page never has one.
     */
    fun picture(page: ReaderPage): Bitmap? = pictures.of(page)

    /**
     * [reader] leaves the front with its page drawn and uncovered in [box] of its window: keeps how it looks, unless the
     * page itself shows a failure there or the reader may leave no picture ([mayLeavePicture]).
     */
    internal fun left(reader: ReaderActivity, box: Rect) {
        val page = reader.page?.takeIf { !it.signIn } ?: return
        val view = reader.web.view ?: return
        if (box.isEmpty || !mayLeavePicture(reader)) return
        val scale = minOf(1f, PagePictures.SIDE.toFloat() / maxOf(box.width(), box.height()))
        // A window without a surface any more has nothing to copy.
        runCatching {
            val into = Bitmap.createBitmap(maxOf(1, (box.width() * scale).toInt()), maxOf(1, (box.height() * scale).toInt()),
                Bitmap.Config.ARGB_8888)
            var copied = false
            var whole = false
            fun keep() {
                if (copied && whole && mayLeavePicture(reader) && reader.page == page && reader in running.values) pictures.keep(page, into)
            }
            view.evaluateJavascript(READER_WHOLE) { whole = it == "true"; keep() }
            PixelCopy.request(reader.window, box, into, { copied = it == PixelCopy.SUCCESS; keep() }, Handler(Looper.getMainLooper()))
        }
    }

    /** The household let this page be shown when it was last asked, nothing was forgotten since, and the reader stays open. */
    private fun mayLeavePicture(reader: ReaderActivity) =
        reader.cleared == forgotten && !reader.isFinishing && !reader.web.covered

    private fun forgetPictures() { forgotten++; pictures.forget(); HomeMotion.forget() }

    /**
     * Shows [page]: brings its card forward as it was left when it is open, else opens it as a new one. A star or a search
     * opens in the sky's card. [options] are the launch's own, for how the change looks ([inPlace]).
     */
    fun show(context: Context, page: ReaderPage, options: Bundle? = null) = context.startActivity(page.intent(context), options)

    /**
     * For a start from [window]: what comes fades in where it stands, for a moment and with no motion. Between tasks Android
     * plays its own slide whatever an app asks for, no animation at all included, except one that grows from a given place:
     * from the whole window there is nothing left to grow.
     */
    fun inPlace(window: android.view.View): Bundle =
        android.app.ActivityOptions.makeScaleUpAnimation(window, 0, 0, window.width, window.height).toBundle()

    /** The reader that runs for [page]'s card; null when Android ended it and Recents only keeps the card. */
    fun reader(page: ReaderPage): ReaderActivity? =
        running.values.firstOrNull { it.page?.origin == page.origin && it.page?.card == page.card }

    /** Whether [show] would bring [page] back as it was left, so nothing has to be read for it ahead. */
    fun isLoaded(page: ReaderPage): Boolean = running.values.any { it.page?.staysFor(page) == true && it.web.view != null }

    /**
     * How many pages stay loaded whatever happens to memory, the ones used last, and how many while there is room. Measured
     * on an emulator with 2 GB: a plain dashboard takes about 9 MB and a heavy one (300,000 objects and a canvas of the whole
     * screen) about 41 MB, nearly all of it in the one renderer they share, so eight heavy ones hold some 330 MB.
     */
    internal const val KEPT = 3
    internal const val MOST = 8

    /**
     * Gives back the memory of the open pages used longest ago when more are loaded than may be: [KEPT] while the phone is
     * [short] of memory, else [MOST]. Never one that is on the screen. Their cards stay, and each loads again behind its
     * picture when it is returned to ([ReaderWeb.drop]).
     */
    internal fun makeRoom(context: Context, short: Boolean = isShort(context)) {
        running.values.filter { it.web.view != null && it.page?.signIn == false }.sortedByDescending { it.used }
            .drop(if (short) KEPT else MOST).filterNot { it.lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED) }
            .forEach { it.web.drop() }
    }

    /** Less than an eighth of the phone's memory is free: Android is about to end apps for more, or does already. */
    private fun isShort(context: Context): Boolean {
        val memory = ActivityManager.MemoryInfo()
        context.getSystemService(ActivityManager::class.java)?.getMemoryInfo(memory) ?: return false
        return memory.lowMemory || memory.availMem < memory.totalMem / 8
    }

    /**
     * Android's word on memory. Being in the background says nothing about it by itself, so there it is looked at; the
     * levels that say the phone runs out keep only the pages used last.
     */
    private class Memory(private val context: Context) : ComponentCallbacks2 {
        override fun onConfigurationChanged(now: Configuration) {}
        @Deprecated("Android still calls it") override fun onLowMemory() = makeRoom(context, short = true)
        @Suppress("DEPRECATION")
        override fun onTrimMemory(level: Int) = makeRoom(context, level >= ComponentCallbacks2.TRIM_MEMORY_MODERATE ||
            level == ComponentCallbacks2.TRIM_MEMORY_RUNNING_LOW || level == ComponentCallbacks2.TRIM_MEMORY_RUNNING_CRITICAL ||
            isShort(context))
    }

    /**
     * The pages' own timers stand still while nothing of the launcher is on the screen: a page that waits ticks on, if only
     * once a second. Android has one switch for all of an app's WebViews, so it goes on again with the first screen seen,
     * whichever it is and whether or not a page is left.
     */
    private object WebTimers : Application.ActivityLifecycleCallbacks {
        private val seen = mutableSetOf<Activity>()
        private var still = false
        override fun onActivityStarted(activity: Activity) {
            seen += activity
            if (!still) return
            still = false
            val page = running.values.firstNotNullOfOrNull { it.web.view }
            runCatching { withWebProvider {
                if (page != null) page.resumeTimers() else WebView(activity.applicationContext).apply { resumeTimers(); destroy() }
            } }
        }
        override fun onActivityStopped(activity: Activity) {
            seen -= activity
            if (seen.isEmpty()) running.values.firstNotNullOfOrNull { it.web.view }?.let { it.pauseTimers(); still = true }
        }
        override fun onActivityCreated(activity: Activity, saved: Bundle?) {}
        override fun onActivityResumed(activity: Activity) {}
        override fun onActivityPaused(activity: Activity) {}
        override fun onActivitySaveInstanceState(activity: Activity, out: Bundle) {}
        override fun onActivityDestroyed(activity: Activity) { seen -= activity }
    }

    private var followed = false
    /**
     * From Home and from each reader as it is made. The first one finds what an earlier process of the app left, and from
     * then on the phone's memory and what is on the screen are followed.
     */
    fun follow(context: Context) {
        if (followed) return
        followed = true
        val app = context.applicationContext as Application
        pictures.follow(app, cards(app).mapNotNull { it.page })
        list(app)
        app.registerComponentCallbacks(Memory(app))
        app.registerActivityLifecycleCallbacks(WebTimers)
    }

    /** Closes [page]'s card: out of Recents, with its WebView freed. */
    fun close(context: Context, page: ReaderPage) {
        running.values.filter { it.page?.origin == page.origin && it.page?.card == page.card }.forEach { it.cleared = -1 }
        cards(context).filter { it.page?.origin == page.origin && it.page.card == page.card }
            .forEach { card -> runCatching { card.task.finishAndRemoveTask() } }
        list(context)
    }

    /**
     * Closes every card, whether its reader runs or Recents only keeps it after Android ended the process. With
     * [keepSignIn], the household's sign-in page stays.
     */
    fun closeAll(context: Context, keepSignIn: Boolean = false) {
        forgetPictures()
        cards(context).filterNot { keepSignIn && it.page?.signIn == true }
            .forEach { card -> runCatching { card.task.finishAndRemoveTask() } }
        list(context)
    }

    /**
     * The household answered [reader]'s check, for the login with this [scope] (null on an install without sign-in). What
     * the reader shows may have been read for another login: then every open page closes and this answers false. A page
     * opened for the login here now stays, and only those still open from another close. [asked]: what [forgotten] was when
     * the reader's own check was asked; another read that names the login says nothing about its picture.
     */
    fun verified(reader: ReaderActivity, scope: String?, asked: Int? = null): Boolean {
        val now = ReaderActivity.Login(scope)
        val before = reader.login
        if (before != null && before != now) {
            reader.page?.let { HouseholdClient.forget(it.origin) }
            closeAll(reader, keepSignIn = true)
            return false
        }
        reader.login = now
        val others = running.values.filter { it.login != null && it.login != now }
        val current = asked == forgotten
        if (others.isNotEmpty()) forgetPictures()
        others.forEach { it.finishAndRemoveTask() }
        if (current) reader.cleared = forgotten
        return true
    }

    /** A reader started, or shows another page. */
    internal fun started(reader: ReaderActivity) {
        running[reader.taskId] = reader
        if (reader.page?.signIn == true) forgetPictures()
        list(reader)
    }

    /** A reader ended: swiped away, closed, or Android is making it again. */
    internal fun ended(reader: ReaderActivity) {
        // By the reader itself: Android no longer names the task of one that ended.
        running.values.remove(reader)
        if (reader.page?.signIn == true) forgetPictures()
        list(reader)
    }
}
