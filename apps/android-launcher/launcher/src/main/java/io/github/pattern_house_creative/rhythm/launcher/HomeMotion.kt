package io.github.pattern_house_creative.rhythm.launcher

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.PixelFormat
import android.graphics.drawable.BitmapDrawable
import android.graphics.Rect as Box
import android.os.Build
import android.os.Handler
import android.os.HandlerThread
import android.os.Looper
import android.os.Process
import android.os.SystemClock
import android.view.Choreographer
import android.view.MotionEvent
import android.view.PixelCopy
import android.view.SurfaceHolder
import android.view.SurfaceView
import android.view.View
import android.view.ViewGroup.LayoutParams.MATCH_PARENT
import android.view.Window
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.text.TextLayoutResult
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver

private const val GROW_MS = 320
private const val SHRINK_MS = 280
private const val FADE_MS = 180
/** A reader that has not come by now is not coming: nothing stays in front of Home. */
private const val LOST_MS = 2_500L
private const val COMES_MS = 170L
/** Home's window is drawn again well before this, or it is too busy to wait for. */
private const val AGAIN_MS = 120L
/** The pane has half as many pixels each way as the screen. */
private const val FINE = .5f
/** A finger that is still down by now taps nothing. */
private const val AHEAD_MS = 1_000L

/** The thread the motion is drawn from. */
private val pace: Handler by lazy { Handler(HandlerThread("card-motion", Process.THREAD_PRIORITY_DISPLAY).apply { start() }.looper) }
private val main = Handler(Looper.getMainLooper())

/** How [box] of [window] looks now, or null; from any thread, answered on [answer]. */
private fun picture(window: Window, box: Box, answer: Handler, done: (Bitmap?) -> Unit) {
    runCatching {
        val into = Bitmap.createBitmap(box.width(), box.height(), Bitmap.Config.ARGB_8888)
        PixelCopy.request(window, box, into, { code -> done(if (code == PixelCopy.SUCCESS) into else null) }, answer)
    }.onFailure { answer.post { done(null) } }
}

/**
 * The pane over Home that the motion is drawn in. It has a surface and a thread of its own: a tap starts the reader, the
 * reader is made on this app's main thread, and a card drawn from there would stand still just while it should grow. The
 * app's one render thread is as busy then, so the pane is drawn by the processor, at half size ([FINE]). On an emulator a
 * first opening had 19 steps in its 320 ms that way, and 4 through the render thread.
 * It is empty, and takes no touch and no focus, except while something moves.
 */
@SuppressLint("ViewConstructor") // Made in HomeMotion alone, never from a layout.
private class MotionPane(context: Context, private val drawnFirst: () -> Unit) : SurfaceView(context), SurfaceHolder.Callback2 {
    class Run(val ms: Int, val draw: (Canvas, Float) -> Unit, val ended: () -> Unit) {
        var started = 0L
        @Volatile var over = false
    }

    private val lock = Any()
    private var there = false
    private var used = false
    @Volatile private var run: Run? = null
    private val frame = Choreographer.FrameCallback(::step)

    init {
        setZOrderOnTop(true)
        holder.setFormat(PixelFormat.TRANSLUCENT)
        holder.addCallback(this)
        importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS
        isFocusable = false
    }

    override fun onSizeChanged(wide: Int, high: Int, wasWide: Int, wasHigh: Int) {
        super.onSizeChanged(wide, high, wasWide, wasHigh)
        if (wide > 0 && high > 0) holder.setFixedSize((wide * FINE).toInt(), (high * FINE).toInt())
    }

    /** There is something to draw on: its window is not stopped. */
    val ready get() = synchronized(lock) { there }

    /** From any thread. What ran before it stops where it is. */
    fun play(next: Run) {
        run = next
        pace.post { Choreographer.getInstance().run { removeFrameCallback(frame); postFrameCallback(frame) } }
    }

    private fun step(now: Long) {
        val run = run ?: return
        if (run.started == 0L) run.started = now
        val at = ((now - run.started) / 1e6f / run.ms).coerceIn(0f, 1f)
        val drawn = paint { if (this.run === run) run.draw(it, ObservatoryEase.transform(at)) }
        if (at < 1 && drawn) Choreographer.getInstance().postFrameCallback(frame)
        else { run.over = true; main.post(run.ended) }
    }

    /** One step now; false when there is nothing to draw on. */
    fun paint(draw: (Canvas) -> Unit): Boolean = synchronized(lock) {
        if (!there) return false
        used = true
        val canvas = runCatching { holder.lockCanvas() }.getOrNull() ?: return false
        try { canvas.wipe(); canvas.scale(FINE, FINE); draw(canvas) } finally { runCatching { holder.unlockCanvasAndPost(canvas) } }
        true
    }

    /** Empty again, and the memory of what was drawn given back with its surface. */
    fun empty() {
        run = null
        // Not while a step is being drawn, and the next one finds nothing to draw.
        if (!synchronized(lock) { used.also { if (it) { paint { }; used = false } } }) return
        visibility = INVISIBLE
        post { visibility = VISIBLE }
    }

    override fun surfaceCreated(holder: SurfaceHolder) { synchronized(lock) { there = true } }
    override fun surfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) {}
    /** Android shows Home once this has returned, with what is drawn here. */
    override fun surfaceRedrawNeeded(holder: SurfaceHolder) = drawnFirst()
    override fun surfaceDestroyed(holder: SurfaceHolder) {
        synchronized(lock) { there = false; used = false }
        run?.over = true
        run = null
    }
}

/**
 * The motion between this Home and its pages. A tap starts the page at once and the card grows meanwhile: the reader is
 * there by the time it has grown, shows its own first frame only then ([grows]), and goes on from the last step
 * ([grown]). On the way back the page's window is taken as a picture, Home comes forward with that picture in front of it,
 * and the picture shrinks into the card that shows the page.
 *
 * Android's own animations can't do this between tasks: they start with the reader's first frame, squash what they grow,
 * and never end in a card. Asked for none, it slides them. So both tasks change places behind what is drawn here, in the
 * one animation that moves nothing ([OpenPages.inPlace]).
 */
internal class HomeMotion(private val home: MainActivity) {
    val places = OpenPlaces()
    private val pane = MotionPane(home, ::firstFrame)
    private val decor get() = home.window.decorView
    private var growth: Growth? = null
    private var run: MotionPane.Run? = null
    private val inFront get() = home.lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)
    /** The page that comes back and its window's picture, until it starts to shrink. */
    private var left: Pair<ReaderPage, Bitmap>? = null
    private var shrink: Shrinkage? = null
    private var cover: BitmapDrawable? = null
    private class Ahead(val box: Rect) { @Volatile var picture: Bitmap? = null }
    private var ahead: Ahead? = null
    private val Rect.pixels get() = Box(left.toInt(), top.toInt(), right.toInt(), bottom.toInt())

    init {
        home.addContentView(pane, android.view.ViewGroup.LayoutParams(MATCH_PARENT, MATCH_PARENT))
        home.lifecycle.addObserver(LifecycleEventObserver { _, event ->
            when (event) {
                Lifecycle.Event.ON_START -> current = this
                // Home is in front again while a page still grew into the reader: something else brought it back.
                Lifecycle.Event.ON_RESUME -> if (growth != null) empty() else if (shrink != null) soon()
                // Left so shortly after it was opened that Home stops only now: the page still comes back.
                Lifecycle.Event.ON_STOP -> if (left == null) empty()
                Lifecycle.Event.ON_DESTROY -> if (current === this) current = null
                else -> {}
            }
        })
    }

    /**
     * A finger comes down, maybe to open what is there: how that looks now, before Android lights up the place under the
     * finger. It is kept for as long as a tap takes.
     */
    fun touched(event: MotionEvent) {
        val at = Offset(event.x, event.y)
        places.touched(at, event.eventTime)
        if (event.actionMasked != MotionEvent.ACTION_DOWN) return
        ahead = null
        val box = places.at(at)?.takeIf { !keepsStill(home) } ?: return
        val next = Ahead(box)
        ahead = next
        pace.post { picture(home.window, box.pixels, pace) { next.picture = it } }
        main.postDelayed({ if (ahead === next) ahead = null }, AHEAD_MS)
    }

    private fun whole() = Rect(0f, 0f, decor.width.toFloat(), decor.height.toFloat())

    /** Where the reader puts its page in a window like this one: inside the bars, above its own bar. */
    private fun pageBox(): Rect {
        val all = ViewCompat.getRootWindowInsets(decor) ?: return whole()
        val bars = all.getInsets(WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.displayCutout())
        val foot = all.getInsets(WindowInsetsCompat.Type.navigationBars() or WindowInsetsCompat.Type.mandatorySystemGestures()).bottom
        val bar = Ui.target.value * home.resources.displayMetrics.density
        return Rect(bars.left.toFloat(), bars.top.toFloat(), (decor.width - bars.right).toFloat(),
            kotlin.math.round(decor.height - maxOf(foot + bar, bars.bottom.toFloat())))
    }

    /**
     * [page] grows from where [tile] was tapped, or fades in. Right before it is started; answers whether it moves, and
     * Android's own animation is left out. [name] measures the page's name for the width it has.
     */
    fun open(page: ReaderPage, tile: Tile?, name: (Int) -> TextLayoutResult): Boolean {
        val finger = ahead
        empty()
        opened = page.document
        if (page.signIn || keepsStill(home) || !decor.isAttachedToWindow || decor.width == 0) return false
        val density = home.resources.displayMetrics.density
        val spot = tile?.let { places.tapped(it, SystemClock.uptimeMillis(), density) }
        val box = pageBox()
        val before = OpenPages.picture(page)
        val growth = Growth(page, spot, whole(), box, density,
            if (before == null) name((box.width - 2 * PAGE_NAME_INSET.value * density).toInt()).toBitmap() else null, before)
        val run = MotionPane.Run(if (spot == null) FADE_MS else GROW_MS, growth::draw) {}
        this.growth = growth
        this.run = run
        val early = finger?.takeIf { it.box == spot?.box }
        // A key or a screen reader touched nothing: copied as it is on the screen now, which the main thread is about to change.
        if (spot == null) pane.play(run) else pace.post {
            fun go(tapped: Bitmap?) {
                tapped?.let(growth::tapped)
                if (!run.over) pane.play(run)
            }
            early?.picture?.let(::go) ?: picture(home.window, spot.box.pixels, pace, ::go)
        }
        main.postDelayed({ if (this.growth === growth && inFront) empty() }, LOST_MS)
        return true
    }

    /** Nothing in front of Home, and no picture kept. */
    fun empty() {
        run?.over = true
        run = null; growth = null; shrink = null; left = null; ahead = null
        cover(null)
        pane.empty()
    }

    /** Home comes back with [page] in front of it. */
    private fun firstFrame() {
        val (page, picture) = left ?: return
        // Turned since: the picture is of another screen.
        if (picture.width != decor.width || picture.height != decor.height) { left = null; return }
        val place = places.showing(page)
        val density = home.resources.displayMetrics.density
        val shrink = Shrinkage(whole(), pageBox().top, place?.let { Spot(it.box, it.look.corner.value * density, it.look) }, picture)
        this.shrink = shrink
        pane.paint { shrink.draw(it, 0f) }
        cover(picture)
        if (inFront) soon()
        place?.let { back -> decor.post { if (!decor.isInTouchMode) runCatching { back.focus.requestFocus() } } }
    }

    /**
     * Android fades Home's window and the pane over it each for itself, so Home would show through the page while it comes
     * in. Until the page starts to shrink, its picture stands in the window too.
     */
    private fun cover(picture: Bitmap?) {
        cover?.let(decor.overlay::remove)
        cover = picture?.let { BitmapDrawable(home.resources, it).apply { setBounds(0, 0, decor.width, decor.height) } }?.also(decor.overlay::add)
    }

    /** Home has come in this long after its first frame, as far as an eye can tell. Android says so only later, or at once when it animates nothing. */
    private fun soon() { main.postDelayed({ seen() }, COMES_MS) }

    /** Home has come in. */
    fun seen() {
        if (!inFront) return
        if (shrink == null) firstFrame()
        val shrink = shrink ?: return
        this.shrink = null
        left = null
        cover(null)
        val run = MotionPane.Run(if (shrink.spot == null) FADE_MS else SHRINK_MS, shrink::draw) { if (growth == null) empty() }
        this.run = run
        // Not before the window is drawn without the picture: a smaller page would stand in front of the whole one.
        drawnAgain { if (this.run === run) pane.play(run) }
    }

    private fun drawnAgain(then: () -> Unit) {
        var waits = true
        val go = Runnable { if (waits) { waits = false; then() } }
        decor.invalidate()
        if (Build.VERSION.SDK_INT >= 29) decor.viewTreeObserver.registerFrameCommitCallback { main.postAtFrontOfQueue(go) }
        else decor.postOnAnimation { decor.postOnAnimation(go) }
        main.postDelayed(go, AGAIN_MS)
    }

    companion object {
        /** The Home started last; there is one. */
        private var current: HomeMotion? = null

        private var opened: String? = null
        /** Whether [page] was opened from Home, once: a keyboard's focus goes into it then. */
        fun takeOpened(page: ReaderPage): Boolean = (opened == page.document).also { if (it) opened = null }

        /** The growth that [page]'s reader goes on from, while its card stands in front of Home. */
        fun grown(page: ReaderPage): Growth? = current?.growth?.takeIf { it.page.origin == page.origin && it.page.url == page.url }

        /** Whether [page] still grows: its reader's first frame would cut it short. */
        fun grows(page: ReaderPage): Boolean = current?.run { growth?.page?.card == page.card && run?.over == false } == true

        /**
         * [reader]'s page goes back into Home. [show] brings Home forward, and is told whether the page moves, so that
         * Android's own animation is left out.
         */
        fun close(reader: ReaderActivity, page: ReaderPage, show: (Boolean) -> Unit) {
            val motion = current
            val window = reader.window.decorView
            if (motion == null || page.signIn || window.width == 0 || keepsStill(reader)) return show(false)
            motion.empty()
            var shown = false
            fun go(picture: Bitmap?) {
                if (shown) return
                shown = true
                motion.left = picture?.let { page to it }
                // Home has not stopped yet, when a page is left as soon as it was opened: Android asks it for no first frame
                // then. The page goes in front of it now, unseen behind this window.
                if (motion.pane.ready) motion.firstFrame()
                show(picture != null)
                // Home did not come: its picture is not kept for another time.
                if (picture != null) main.postDelayed({ if (motion.left?.second === picture) motion.empty() }, LOST_MS)
            }
            val all = Box(0, 0, window.width, window.height)
            pace.post { picture(reader.window, all, main) { go(it) } }
            main.postDelayed({ go(null) }, 200)
        }

        /** Access is lost, or the person signed out: nothing of a page stays. */
        fun forget() { current?.empty() }
    }
}
