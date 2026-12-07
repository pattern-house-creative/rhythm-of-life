package io.github.pattern_house_creative.rhythm.launcher

import android.os.Build
import android.webkit.WebView
import androidx.activity.compose.BackHandler
import androidx.activity.compose.LocalActivity
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.EnterTransition
import androidx.compose.animation.ExitTransition
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.slideInVertically
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.focusable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsFocusedAsState
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.systemGestureExclusion
import androidx.compose.material3.Text
import androidx.compose.material3.ripple
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusProperties
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.InputMode
import androidx.compose.ui.input.pointer.PointerInputScope
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalInputModeManager
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.*
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.lifecycle.lifecycleScope
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.android.awaitFrame
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import kotlin.math.abs
import kotlin.math.exp
import kotlin.math.sign

// The bar under every open page (README, "The bar under a page"): the page opened before this one, this one and the one
// after it, in the order they were opened. A slide along it follows the finger and moves one page, a tap on a side name
// does the same, and the middle unfolds the list in place: the open ones, then what else the household has, with Home at
// its foot. Which pages are open is OpenPages' alone. The words, the order and the look are the web app's own bar
// (app/src/PhoneBar.tsx), and so are the numbers here (app/src/openPlaces.ts): change both together.

/** Where a page lies beside the one shown, along the bar. */
internal enum class Side { PREVIOUS, NEXT }

/** Letting go after this share of the width moves one page; less goes back. */
private const val SLIDE_SHARE = 1f / 3f
/** A flick: this fast as the finger lifted (dp a millisecond), the way it slid, over at least [FLICK_LEAST] dp. */
private const val FLICK_SPEED = .35f
private const val FLICK_LEAST = 24f
private const val SLIDE_MS = 240
/** How long before it lifted the finger's speed is read over. */
private const val SPEED_MS = 100L
/** How high the list's last rows fade while there are more below them: a row, so that there is always a name in it. */
private val LIST_FADE = Ui.target

/** What letting go of the bar does after [dx] dp at [speed] dp/ms: a finger going left brings the next page in. */
internal fun settleSlide(dx: Float, speed: Float, width: Float): Side? {
    val far = width > 0 && abs(dx) >= width * SLIDE_SHARE
    val flick = abs(dx) >= FLICK_LEAST && abs(speed) >= FLICK_SPEED && sign(speed) == sign(dx)
    // Pulled back as it lifted: it stays.
    val back = abs(speed) >= FLICK_SPEED && sign(speed) == -sign(dx)
    return if (dx == 0f || back || (!far && !flick)) null else if (dx < 0) Side.NEXT else Side.PREVIOUS
}

/**
 * The finger's speed as it lifts at [x] (pixels a millisecond) from its last places and their times: how far it went over them,
 * as on the web's bar. A VelocityTracker lays a curve through them, which turns back where a quick finger eases to a stop.
 */
internal fun slideSpeed(trail: List<Pair<Long, Float>>, at: Long, x: Float): Float {
    val (since, from) = trail.firstOrNull { at - it.first <= SPEED_MS } ?: return 0f
    return if (at > since) (x - from) / (at - since) else 0f
}

/** At an end the bar gives a little (in dp), less and less, and stays. */
internal fun give(dx: Float): Float = sign(dx) * 28 * (1 - exp(-abs(dx) / 90))

/** A page by the name the bar and its list give it. */
internal data class BarPage(val page: ReaderPage, val name: String)

/** What the bar and its list hold while [open]`[at]` is shown. */
internal class BarPages(val open: List<BarPage>, val at: Int, val memories: BarPage?, val search: BarPage?, val others: List<BarPage>) {
    val shown get() = open[at]
    fun beside(side: Side): BarPage? = open.getOrNull(if (side == Side.NEXT) at + 1 else at - 1)
    /** What shows once the page shown is closed: the one after it, else the one before it, else nothing (Home). */
    val afterClosing get() = beside(Side.NEXT) ?: beside(Side.PREVIOUS)
    /** "Garden plan, 2 of 3 open". */
    val place get() = "${shown.name}, ${at + 1} of ${open.size} open"
}

private fun place(origin: String, place: String, title: String) =
    ReaderPage(origin, "$origin/$LAUNCHER_READER#rhythm-launcher=place:$place", title)

/** A title as one line of a list, without an address in it, as the web app's displayTitle has it. */
private fun plain(title: String): String = title.replace(Regex("\\bhttps?://\\S+", RegexOption.IGNORE_CASE), " ")
    .replace(Regex("\\s+"), " ").trim().ifEmpty { title.replace(Regex("\\s+"), " ").trim() }

/**
 * The bar's pages while [shown] is the one in front: [open] in the order opened, then, of what the household is [known]
 * to have, Memories and Search (an install from before them has neither) and every other dashboard by name. A star or a
 * search shows in the sky's card, so its name is the sky's.
 */
internal fun barPages(shown: ReaderPage, open: List<ReaderPage>, known: KnownPages?): BarPages {
    val origin = shown.origin
    val memories = place(origin, "memories", "Memories")
    val sky = place(origin, "sky", "Sky")
    val here = known?.takeIf { it.origin == origin }
    val boards = here?.dashboards.orEmpty().map { ReaderPage(origin, webDestination(origin, Tile(TileKind.DASHBOARD, it.id)), it.title) }
    val titles = boards.associate { it.card to it.title }
    fun named(page: ReaderPage) = BarPage(page, when (page.card) {
        memories.card -> memories.title
        sky.card -> sky.title
        // Renamed since it was opened: the name it has now.
        else -> plain(titles[page.card] ?: page.title).ifEmpty { "Dashboard" }
    })
    val pages = if (open.any { it.card == shown.card }) open else open + shown
    val cards = pages.map { it.card }.toSet()
    val byName = java.text.Collator.getInstance().apply { strength = java.text.Collator.SECONDARY }
    return BarPages(pages.map(::named), pages.indexOfFirst { it.card == shown.card },
        memories.takeIf { here != null && here.memories && "memories" in here.places && it.card !in cards }?.let(::named),
        // The sky with its search field ready to type.
        place(origin, "search", "Sky").takeIf { here != null && "search" in here.places }?.let { BarPage(it, "Search") },
        boards.filter { it.card !in cards }.distinctBy { it.card }.map(::named).sortedWith(compareBy(byName) { it.name }))
}

/** What a page's bar leaves for the next page's, which is another window: both by the card it is for. */
private object Handed {
    /** The list is to be unfolded there: the page shown was closed from it, or it was asked for as the page came in. */
    var unfolded by mutableStateOf<String?>(null)
    /** Reached along the bar: a screen reader or a keyboard goes on from the bar there. */
    var along: String? = null
    /** Reached by a slide while no reader runs for it yet: it leaves what is under it in sight at first ([handOver]). */
    var under: String? = null
    /** The last slide's end ([handOver]). The next move waits for it: until then the page left still shows the other one. */
    var over: Job? = null
    fun takeUnfolded(page: ReaderPage) = (unfolded == page.card).also { if (it) unfolded = null }
    fun takeAlong(page: ReaderPage) = (along == page.card).also { if (it) along = null }
    fun takeUnder(page: ReaderPage) = (under == page.card).also { if (it) under = null }
}

/**
 * [content], the page, with the bar under it. The bar is outside the page: the page ends above it, and a slide moves the
 * page as a whole. While the keyboard is open there is no bar. The household's sign-in page has none.
 *
 * Each page is a task of its own, and Android plays no slide of an app's between tasks. So a slide is drawn here, in the
 * window of the page it leaves: the page follows the finger with its neighbour's last picture beside it, and once that
 * picture fills the screen its card fades in over it, standing where its picture stands ([handOver]).
 */
@Composable
internal fun ReaderWithBar(page: ReaderPage, verified: (String?) -> Boolean, accessLost: () -> Unit, home: () -> Unit,
    content: @Composable () -> Unit) {
    val reader = LocalActivity.current as? ReaderActivity
    val scope = rememberCoroutineScope()
    val density = LocalDensity.current
    val open by OpenPages.pages.collectAsState()
    val known by HouseholdClient.known.collectAsState()
    var unfolded by remember { mutableStateOf(Handed.takeUnfolded(page)) }
    // Answers the list's own read of the household: null while it is asked, then whether it was answered.
    var answered by remember { mutableStateOf<Boolean?>(null) }
    val slide = remember { BarSlide() }
    var size by remember { mutableStateOf(IntSize.Zero) }
    val keyboard = WindowInsets.ime
    val typing by remember(keyboard, density) { derivedStateOf { keyboard.getBottom(density) > 0 } }
    // Android's own strip along the bottom, where its gestures start, is under the bar and never part of it.
    // Asked as the page is laid out: composed before its window knows the strip, it would stand too low for its first frames.
    val foot = WindowInsets.navigationBars.union(WindowInsets.mandatorySystemGestures).only(WindowInsetsSides.Bottom)
    // A list read for another login than this page's is not this page's to show.
    val listed = known?.takeIf { reader?.login == null || reader.login?.scope == it.scope }
    val pages = remember(page, slide.gone, open, listed) { barPages(slide.gone?.page ?: page, open, listed) }
    val still = remember(reader) { { reader == null || LauncherStore(reader).still || android.provider.Settings.Global.getFloat(
        reader.contentResolver, android.provider.Settings.Global.ANIMATOR_DURATION_SCALE, 1f) == 0f } }

    // Runs as the first composition is applied, before this window draws anything.
    SideEffect { if (Build.VERSION.SDK_INT >= 30 && Handed.takeUnder(page)) reader?.leaveUnder() }
    // A picture of this window is the page's only while the page stands in it alone.
    SideEffect { reader?.pageAlone = { !unfolded && slide.home } }
    val view = LocalView.current
    val whole = remember { FocusRequester() }
    val middle = remember { FocusRequester() }
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) {
        if (Handed.takeAlong(page)) runCatching {
            if (readsAloud(view.context)) whole.requestFocus() else if (!view.isInTouchMode) middle.requestFocus()
        }
    }
    /** Back, the toggle and a tap beside the list: whoever was in it goes on from the name that unfolded it. */
    fun fold() { runCatching { middle.requestFocus() }; unfolded = false }
    // Said by a screen reader as this page's window comes to the front.
    SideEffect { if (!page.signIn && slide.gone == null) reader?.title = pages.place }
    LifecycleEventEffect(Lifecycle.Event.ON_START) { if (Handed.takeUnfolded(page)) unfolded = true }
    LaunchedEffect(Handed.unfolded) { if (Handed.takeUnfolded(page)) unfolded = true }
    // Left with the list unfolded: what comes back is the page.
    LifecycleEventEffect(Lifecycle.Event.ON_STOP) { unfolded = false }
    LaunchedEffect(typing) { if (typing) unfolded = false }
    BackHandler(unfolded) { fold() }
    // Behind its list the page is out of reach of a key and of a screen reader, and gives back the focus it had.
    SideEffect { reader?.web?.behind = unfolded }
    LaunchedEffect(unfolded) { if (unfolded) { awaitFrame(); reader?.web?.view?.clearFocus() } }
    LaunchedEffect(unfolded, page.origin) {
        if (!unfolded) return@LaunchedEffect
        answered = null
        answered = try {
            verified(HouseholdClient(page.origin).readKnown().scope)
        } catch (e: CancellationException) { throw e }
        catch (_: HouseholdAccessDenied) { accessLost(); false }
        // Nobody answered: what was known stays.
        catch (_: Exception) { false }
    }

    /** One page along the bar, from where the finger left it. With reduced motion it simply appears. */
    fun along(side: Side) {
        val to = pages.beside(side)
        if (to == null || reader == null || slide.gone != null) return
        Handed.along = to.page.card
        scope.launch {
            // Before Android 11 the page left behind would keep the other one's picture in Recents (handOver).
            if (still() || Build.VERSION.SDK_INT < 30) {
                slide.back(0)
                settled(to.page)
                show(reader, to.page)
                return@launch
            }
            slide.leave(to, side)
            slide.moved.animateTo(if (side == Side.NEXT) -size.width.toFloat() else size.width.toFloat(),
                tween(SLIDE_MS, easing = ObservatoryEase))
            slide.landed()
            // The reader's own scope: this window may be out of sight, and draw nothing more, before it is done.
            settled(to.page)
            Handed.over = reader.lifecycleScope.launch { handOver(reader, to.page) { slide.reset() } }
        }
    }
    /** A row of the list: folded first, so the card this page leaves in Recents shows the page. */
    fun choose(to: ReaderPage) {
        if (reader == null || to.url == page.url) return fold()
        unfolded = false
        reader.lifecycleScope.launch {
            repeat(2) { awaitFrame() }
            settled(to)
            show(reader, to)
        }
    }
    fun close(row: BarPage) {
        reader?.lifecycleScope?.launch {
            Handed.over?.join()
            if (row.page.card == page.card) {
                // What is open now: another one may have closed since this list was drawn.
                val then = barPages(page, OpenPages.list(reader), listed).afterClosing
                if (then == null) home() else {
                    settled(then.page)
                    Handed.unfolded = then.page.card
                    show(reader, then.page)
                }
            }
            OpenPages.close(reader, row.page)
        }
    }

    Box(Modifier.fillMaxSize().background(Ui.night).onSizeChanged { size = it }) {
        // The page ends above the bar, or above the keyboard once that is the higher one.
        Box(Modifier.fillMaxSize().windowInsetsPadding(if (page.signIn) WindowInsets.ime else foot.add(WindowInsets(bottom = Ui.target)).union(WindowInsets.ime)).clipToBounds()
            .focusProperties { if (unfolded) canFocus = false }.then(if (unfolded) Modifier.clearAndSetSemantics { } else Modifier)) {
            Box(Modifier.fillMaxSize().graphicsLayer { translationX = slide.page }) { content() }
            slide.beside?.let { (neighbour, side) ->
                Neighbour(neighbour, Modifier.graphicsLayer { translationX = slide.moved.value + if (side == Side.NEXT) size.width else -size.width })
            }
        }
        if (!page.signIn && !typing) {
            // Nothing dims behind the list: a tap beside it folds it, and is not the page's.
            if (unfolded) Box(Modifier.fillMaxSize().pointerInput(Unit) { detectTapGestures { fold() } })
            // Left is the page before and right the one after, whichever way the phone's language is written.
            CompositionLocalProvider(LocalLayoutDirection provides LayoutDirection.Ltr) {
                Column(Modifier.align(Alignment.BottomCenter).graphicsLayer { alpha = reader?.bar ?: 1f }.semantics { isTraversalGroup = true }) {
                    AnimatedVisibility(unfolded, exit = ExitTransition.None, enter = if (still()) EnterTransition.None else
                        fadeIn(tween(Ui.calm, easing = ObservatoryEase)) + slideInVertically(tween(Ui.calm, easing = ObservatoryEase)) { with(density) { 12.dp.roundToPx() } }) {
                        PageList(pages, with(density) { (size.height * .66f).toDp() } - Ui.target,
                            when { listed != null -> null; answered == null -> "Reading your dashboards…"; else -> "Your other dashboards can’t be read right now." },
                            ::choose, ::close, home = {
                                unfolded = false
                                // Folded first, so the picture that goes back to Home's card is the page's.
                                reader?.lifecycleScope?.launch { repeat(2) { awaitFrame() }; home() } ?: home()
                            })
                    }
                    Strip(pages, unfolded, foot, whole, middle, names = { slide.names(size.width) }, along = ::along, unfold = {
                        // Already the bar of the page that comes in, which is another window's.
                        val gone = slide.gone
                        if (gone != null) Handed.unfolded = gone.page.card else if (unfolded) fold() else unfolded = true
                    },
                        gestures = Modifier.pointerInput(pages, unfolded) {
                            if (!unfolded) slides(
                                follow = { dx ->
                                    val side = if (dx < 0) Side.NEXT else Side.PREVIOUS
                                    val to = pages.beside(side)
                                    if (!still()) scope.launch {
                                        slide.follow(if (to == null) give(dx.toDp().value).dp.toPx() else dx, to?.let { it to side })
                                    }
                                },
                                end = { dx, speed ->
                                    val side = settleSlide(dx.toDp().value, speed.toDp().value, size.width.toDp().value)
                                    if (side != null && pages.beside(side) != null) along(side) else scope.launch { slide.back(SLIDE_MS) }
                                })
                        })
                }
            }
        }
    }
}

/** How far the page is slid, what comes in beside it, and where it has gone once let go. */
@Stable private class BarSlide {
    val moved = Animatable(0f)
    /** The page that comes in as this one leaves, and from which side. */
    var beside by mutableStateOf<Pair<BarPage, Side>?>(null)
        private set
    /** The page gone to, from when the finger let go until its card stands in front: the bar is already there. */
    var gone by mutableStateOf<BarPage?>(null)
        private set

    /**
     * The page that leaves goes with the finger, and back to its place behind the one that covers it: a page kept out of
     * sight forgets what it had drawn.
     */
    val page get() = if (covered) 0f else moved.value
    private var covered by mutableStateOf(false)
    /** The page stands in its place, alone. */
    val home get() = gone == null && beside == null && moved.value == 0f

    suspend fun follow(dx: Float, to: Pair<BarPage, Side>?) {
        if (gone != null) return
        beside = to
        moved.snapTo(dx)
    }
    fun leave(to: BarPage, side: Side) { beside = to to side; gone = to }
    suspend fun back(ms: Int) {
        if (gone != null) return
        if (ms == 0) moved.snapTo(0f) else moved.animateTo(0f, tween(ms, easing = ObservatoryEase))
        beside = null
    }
    fun landed() { covered = true }
    suspend fun reset() { moved.snapTo(0f); beside = null; gone = null; covered = false }
    /** The names go a third as far as the pages, and once let go the new ones come in from where they would have been. */
    fun names(width: Int): Float {
        val from = if (gone == null) 0 else if (beside?.second == Side.NEXT) width else -width
        return (moved.value + from) / 3
    }
}

/** One finger along the bar: its way and its speed in pixels (a millisecond). Up and down, or a second finger, is none. */
private suspend fun PointerInputScope.slides(follow: PointerInputScope.(Float) -> Unit, end: PointerInputScope.(Float, Float) -> Unit) = awaitEachGesture {
    val down = awaitFirstDown(requireUnconsumed = false)
    // Its last moments from where it became a slide, for how fast it was going as it lifted.
    val trail = ArrayDeque<Pair<Long, Float>>()
    while (true) {
        val event = awaitPointerEvent()
        val change = event.changes.firstOrNull { it.id == down.id } ?: return@awaitEachGesture
        if (!change.pressed || change.isConsumed || event.changes.count { it.pressed } > 1) return@awaitEachGesture
        val way = change.position - down.position
        // Consumed, so the name the finger started on is not pressed as it lifts.
        if (abs(way.x) >= viewConfiguration.touchSlop && abs(way.x) >= abs(way.y)) {
            change.consume()
            trail += change.uptimeMillis to change.position.x
            break
        }
        if (abs(way.y) >= viewConfiguration.touchSlop) return@awaitEachGesture
    }
    while (true) {
        val event = awaitPointerEvent()
        val change = event.changes.firstOrNull { it.id == down.id }
        // Taken back by Android, or a second finger: where it began.
        if (change == null || (!change.pressed && change.isConsumed) || event.changes.count { it.pressed } > 1) {
            end(this@slides, 0f, 0f)
            return@awaitEachGesture
        }
        val dx = change.position.x - down.position.x
        if (!change.pressed) { end(this@slides, dx, slideSpeed(trail, change.uptimeMillis, change.position.x)); return@awaitEachGesture }
        trail += change.uptimeMillis to change.position.x
        while (change.uptimeMillis - trail.first().first > SPEED_MS) trail.removeFirst()
        change.consume()
        follow(this@slides, dx)
    }
}

/** Shows [page] where it stands, with a short fade and no motion, and answers whether Android took it. */
private fun show(reader: ReaderActivity, page: ReaderPage): Boolean {
    // A page not open yet asks for its first reads now, as a tap on Home does (EarlyReads).
    if (!OpenPages.isLoaded(page)) EarlyReads.start(page.origin, EarlyReads.planFor(page.origin, page.url))
    return runCatching { OpenPages.show(reader, page, OpenPages.inPlace(reader.window.decorView)) }.isSuccess
}

/**
 * A dashboard or a star the page in front leads to: in its own card, as it was left when it is open already. A star opens in the
 * sky's. The page that asked keeps its card and everything in it.
 */
internal fun openAsked(reader: ReaderActivity, asked: Tile) {
    val from = reader.page ?: return
    val known = HouseholdClient.known.value?.takeIf { it.origin == from.origin && (reader.login == null || reader.login?.scope == it.scope) }
    val title = if (asked.kind == TileKind.STAR) "Sky" else known?.dashboards?.firstOrNull { it.id == asked.target }?.title ?: "Dashboard"
    val to = ReaderPage(from.origin, webDestination(from.origin, asked), title)
    if (to.url == from.url) return
    reader.lifecycleScope.launch {
        settled(to)
        // Left meanwhile, for Home or along the bar: the tap no longer counts.
        if (reader.lifecycle.currentState == Lifecycle.State.RESUMED) show(reader, to)
    }
}

/** Waits until the last move is over and [to]'s card is not on its way to the back: asked for then, it might still go there. */
private suspend fun settled(to: ReaderPage) {
    Handed.over?.join()
    withTimeoutOrNull(1_500) { while (OpenPages.reader(to)?.leaving == true) awaitFrame() }
}

/**
 * The end of a slide: [to]'s card fades in over the picture of it that fills this window, in the same place.
 *
 * Android takes a card's picture for Recents as another one covers it, and what this window shows then is the other page.
 * So the one that comes is told to leave what is under it in sight, this window goes back to its own page there, unseen
 * behind it, and only then does it cover this one, whose picture is its own again.
 */
private suspend fun handOver(reader: ReaderActivity, to: ReaderPage, reset: suspend () -> Unit) {
    if (Build.VERSION.SDK_INT < 30) return reset()
    val before = OpenPages.reader(to)?.entered ?: 0
    OpenPages.reader(to)?.setTranslucent(true) ?: run { Handed.under = to.card }
    try {
        if (show(reader, to)) withTimeoutOrNull(2_000) {
            while ((OpenPages.reader(to)?.entered ?: 0) <= before) awaitFrame()
        }
    } finally {
        withContext(NonCancellable) {
            reset()
            reader.web.view?.let { page ->
                val drawn = CompletableDeferred<Unit>()
                page.postVisualStateCallback(0, object : WebView.VisualStateCallback() { override fun onComplete(id: Long) { drawn.complete(Unit) } })
                withTimeoutOrNull(500) { drawn.await() }
            }
            repeat(3) { awaitFrame() }
            reader.keepPicture()
            repeat(2) { awaitFrame() }
            Handed.takeUnder(to)
            // Covering this window is no change that Android takes a picture for once the other one stands. Going back is.
            if (reader.lifecycle.currentState != Lifecycle.State.RESUMED) reader.leaving = reader.moveTaskToBack(true)
            OpenPages.reader(to)?.setTranslucent(false)
        }
    }
}

private fun readsAloud(context: android.content.Context) =
    context.getSystemService(android.view.accessibility.AccessibilityManager::class.java)?.isTouchExplorationEnabled == true

/** Where [asked] puts the focus. A button has none of its own while the screen is [touched], which is how a screen reader is used. */
private fun Modifier.focusFrom(asked: FocusRequester, touched: Boolean) = focusRequester(asked).focusProperties { if (touched) canFocus = true }

/** The page that comes in: its last picture where the page itself will stand, or its name on the paper when there is none. */
@Composable private fun Neighbour(next: BarPage, modifier: Modifier) {
    val picture = remember(next.page) { OpenPages.picture(next.page)?.asImageBitmap() }
    Box(modifier.fillMaxSize().background(Ui.night).safeDrawingPadding(), contentAlignment = Alignment.Center) {
        if (picture != null) Image(picture, null, Modifier.fillMaxSize(), alignment = Alignment.TopCenter, contentScale = ContentScale.FillWidth)
        else Text(next.name, style = PageName, maxLines = PAGE_NAME_LINES, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(PAGE_NAME_INSET))
    }
}

@Composable private fun Strip(pages: BarPages, unfolded: Boolean, foot: WindowInsets, whole: FocusRequester, middle: FocusRequester,
    names: () -> Float, along: (Side) -> Unit, unfold: () -> Unit, gestures: Modifier) {
    val previous = pages.beside(Side.PREVIOUS)
    val next = pages.beside(Side.NEXT)
    val list = if (unfolded) "Fold the list of pages" else "List of pages"
    // Read before the list, which stands above it and comes next.
    Box(Modifier.semantics { isTraversalGroup = true; traversalIndex = -1f }.fillMaxWidth().background(Ui.surface).rule(Ui.line)
        .windowInsetsPadding(foot).windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Horizontal)).height(Ui.target)
        // Inside the bar its own slides win over Android's Back from the screen's edges. Android's strip below it is not ours.
        .systemGestureExclusion().then(gestures).clipToBounds().testTag("reader-bar")) {
        // The whole bar for a screen reader, beside its buttons: what a slide does, by name.
        Box(Modifier.matchParentSize().focusRequester(whole).focusable(readsAloud(LocalContext.current)).testTag("reader-bar-actions").semantics {
            contentDescription = "Open pages"
            stateDescription = pages.place
            traversalIndex = -1f
            // Under its list the bar only folds it.
            customActions = listOfNotNull(
                next?.takeUnless { unfolded }?.let { CustomAccessibilityAction("Next: ${it.name}") { along(Side.NEXT); true } },
                previous?.takeUnless { unfolded }?.let { CustomAccessibilityAction("Previous: ${it.name}") { along(Side.PREVIOUS); true } },
                CustomAccessibilityAction(list) { unfold(); true })
        })
        Row(Modifier.fillMaxSize().padding(horizontal = Ui.space1).graphicsLayer { translationX = names() }) {
            // Unfolded, or with nothing else open, the bar names only the page shown, at its full length.
            val alone = unfolded || (previous == null && next == null)
            if (!alone) SideName(previous, Side.PREVIOUS, Modifier.weight(1f), along)
            Box(Modifier.weight(1.2f).fillMaxHeight().focusFrom(middle, touched = true).barButton(inBar = true, onClick = unfold).testTag("reader-bar-shown").semantics {
                contentDescription = "${pages.place}. List of pages"
                if (unfolded) collapse { unfold(); true } else expand { unfold(); true }
            }.padding(horizontal = Ui.space2), contentAlignment = Alignment.Center) {
                Name(pages.shown.name, Ui.mint, Modifier.clearAndSetSemantics { }, shown = true)
            }
            if (!alone) SideName(next, Side.NEXT, Modifier.weight(1f), along)
        }
    }
}

@Composable private fun SideName(page: BarPage?, side: Side, modifier: Modifier, along: (Side) -> Unit) {
    if (page == null) { Spacer(modifier); return }
    val next = side == Side.NEXT
    Row(modifier.fillMaxHeight().barButton(inBar = true) { along(side) }.testTag(if (next) "reader-bar-next" else "reader-bar-previous")
        .semantics { contentDescription = "${if (next) "Next" else "Previous"}: ${page.name}" }.padding(horizontal = Ui.space2),
        horizontalArrangement = Arrangement.spacedBy(Ui.space1, if (next) Alignment.End else Alignment.Start), verticalAlignment = Alignment.CenterVertically) {
        if (!next) BarGlyph(Glyph.LEFT, 16.dp, Ui.soft)
        Name(page.name, Ui.soft, Modifier.weight(1f, fill = false).clearAndSetSemantics { })
        if (next) BarGlyph(Glyph.RIGHT, 16.dp, Ui.soft)
    }
}

@Composable private fun Name(name: String, color: Color, modifier: Modifier = Modifier, shown: Boolean = false, row: Boolean = false) = Text(name, modifier,
    color = color, lineHeight = 1.3.em, overflow = TextOverflow.Ellipsis,
    fontFamily = if (shown) ObservatoryTitle else ObservatoryBody, fontWeight = if (shown) TitleWeight else FontWeight.Medium,
    fontSize = if (shown || row) Ui.textTitle else Ui.textSmall,
    // A row has room for a second line when the phone's text is set large.
    maxLines = if (row && LocalDensity.current.fontScale > 1.3f) 2 else 1)

/**
 * The list, in place over the page and up to [most] high: the open ones, then what else there is, its rows scrolling in it,
 * and Home in view at its foot. [note] stands where the other dashboards would while none are known. A keyboard and a
 * screen reader start at the page shown. While there is more below, the last rows fade into the list's own colour.
 */
@Composable private fun PageList(pages: BarPages, most: Dp, note: String?, choose: (ReaderPage) -> Unit, close: (BarPage) -> Unit, home: () -> Unit) {
    val sides = WindowInsets.safeDrawing.only(WindowInsetsSides.Horizontal)
    // From the first one, or far enough down that the page shown is in view with one after it.
    val rows = (most / Ui.target).toInt() - 3
    val state = rememberLazyListState(maxOf(0, pages.at - rows))
    val here = remember { FocusRequester() }
    val aloud = readsAloud(LocalContext.current)
    val keys = LocalInputModeManager.current.inputMode == InputMode.Keyboard
    // Again when a page was closed here, whose row had the focus and is gone, and at the first key after a touch.
    LaunchedEffect(pages.open.size, keys) {
        if (!aloud && !keys) return@LaunchedEffect
        awaitFrame()
        if (state.layoutInfo.visibleItemsInfo.none { it.index == pages.at }) state.scrollToItem(pages.at)
        runCatching { here.requestFocus() }
    }
    Column(Modifier.fillMaxWidth().heightIn(max = most.coerceAtLeast(Ui.target * 2)).background(Ui.surface).rule(Ui.line)
        // A tap between two rows is the list's, not the page's.
        .pointerInput(Unit) { detectTapGestures { } }
        .testTag("reader-bar-list").semantics { isTraversalGroup = true; paneTitle = "List of pages" }) {
        LazyColumn(Modifier.weight(1f, fill = false).fadesBelow(Ui.surface) { !keys && state.canScrollForward }.windowInsetsPadding(sides), state = state,
            contentPadding = PaddingValues(horizontal = Ui.space3, vertical = Ui.space2)) {
            items(pages.open, key = { "open ${it.page.card}" }) { row ->
                val shown = row.page.card == pages.shown.page.card
                val shape = RoundedCornerShape(Ui.radiusControl)
                Row(Modifier.fillMaxWidth().then(if (shown) Modifier.background(Ui.mintFill, shape).border(1.dp, Ui.mintEdge, shape) else Modifier),
                    verticalAlignment = Alignment.CenterVertically) {
                    ListRow(row.name, Modifier.weight(1f).then(if (shown) Modifier.focusFrom(here, aloud) else Modifier).semantics { selected = shown }) { choose(row.page) }
                    Box(Modifier.size(Ui.target).barButton { close(row) }.semantics { contentDescription = "Close ${row.name}" },
                        contentAlignment = Alignment.Center) { BarGlyph(Glyph.CLOSE, 18.dp, Ui.faint) }
                }
            }
            val others = listOfNotNull(pages.memories, pages.search) + pages.others
            if (others.isNotEmpty() || note != null) item(key = "rule") {
                Spacer(Modifier.padding(vertical = Ui.space2).fillMaxWidth().height(1.dp).background(Ui.divider))
            }
            items(others, key = { "other ${it.name} ${it.page.url}" }) { row ->
                ListRow(row.name, Modifier.fillMaxWidth(), Glyph.SEARCH.takeIf { row === pages.search }) { choose(row.page) }
            }
            if (note != null) item(key = "note") {
                Text(note, color = Ui.soft, fontSize = Ui.textSmall, lineHeight = 1.4.em, modifier = Modifier.padding(Ui.space3)
                    .semantics { liveRegion = LiveRegionMode.Polite })
            }
        }
        Box(Modifier.fillMaxWidth().rule(Ui.line).windowInsetsPadding(sides)) {
            ListRow("Home", Modifier.fillMaxWidth().testTag("reader-bar-home"), Glyph.HOME, Ui.mint, inset = Ui.space3, onClick = home)
        }
    }
}

@Composable private fun ListRow(name: String, modifier: Modifier, glyph: Glyph? = null, color: Color = Ui.ink, inset: Dp = 0.dp, onClick: () -> Unit) =
    Row(modifier.heightIn(min = Ui.target).barButton(onClick = onClick).padding(horizontal = Ui.space3 + inset, vertical = Ui.space2),
        horizontalArrangement = Arrangement.spacedBy(Ui.space2), verticalAlignment = Alignment.CenterVertically) {
        if (glyph != null) BarGlyph(glyph, 17.dp, color)
        Name(name, color, row = true)
    }

/** The lowest [LIST_FADE] go into [color] while there is [more] below. */
private fun Modifier.fadesBelow(color: Color, more: () -> Boolean) = drawWithContent {
    drawContent()
    val from = size.height - LIST_FADE.toPx()
    if (more()) drawRect(Brush.verticalGradient(listOf(color.copy(alpha = 0f), color), from, size.height), Offset(0f, from), size.copy(height = LIST_FADE.toPx()))
}

/** A rule along the top edge, inside the box. */
private fun Modifier.rule(color: Color) = drawBehind { drawRect(color, size = size.copy(height = 1.dp.toPx())) }

/** [inBar]: a slide may start on it, so it lights up only while it is pressed, where Android's ripple would go on through the slide. */
@Composable private fun Modifier.barButton(inBar: Boolean = false, onClick: () -> Unit): Modifier {
    val source = remember { MutableInteractionSource() }
    val pressed by source.collectIsPressedAsState()
    val focused by source.collectIsFocusedAsState()
    // Seen by whoever uses keys. A finger may leave the focus here too (focusFrom).
    val keys = LocalInputModeManager.current.inputMode == InputMode.Keyboard
    val shape = RoundedCornerShape(Ui.radiusControl)
    return clip(shape).clickable(source, if (inBar) null else ripple(), role = Role.Button, onClick = onClick)
        .then(if (inBar && pressed) Modifier.background(Ui.mintFill) else Modifier)
        .then(if (focused && keys) Modifier.border(Ui.focusRing, Ui.focus, shape) else Modifier)
}

private enum class Glyph { LEFT, RIGHT, CLOSE, SEARCH, HOME }

@Composable private fun BarGlyph(glyph: Glyph, side: Dp, color: Color) = Canvas(Modifier.size(side)) {
    val s = size.width / 24
    val path = Path()
    fun line(vararg at: Float) { path.moveTo(at[0] * s, at[1] * s); for (i in 2 until at.size step 2) path.lineTo(at[i] * s, at[i + 1] * s) }
    when (glyph) {
        Glyph.LEFT -> line(15f, 6f, 9f, 12f, 15f, 18f)
        Glyph.RIGHT -> line(9f, 6f, 15f, 12f, 9f, 18f)
        Glyph.CLOSE -> { line(6f, 6f, 18f, 18f); line(18f, 6f, 6f, 18f) }
        Glyph.SEARCH -> { path.addOval(Rect(Offset(11 * s, 11 * s), 7.5f * s)); line(16.5f, 16.5f, 21f, 21f) }
        Glyph.HOME -> { line(3f, 11f, 12f, 3.5f, 21f, 11f); line(5.5f, 9f, 5.5f, 20.5f, 18.5f, 20.5f, 18.5f, 9f); line(9.5f, 20.5f, 9.5f, 14f, 14.5f, 14f, 14.5f, 20.5f) }
    }
    drawPath(path, color, style = Stroke(2 * s, cap = StrokeCap.Round, join = StrokeJoin.Round))
}
