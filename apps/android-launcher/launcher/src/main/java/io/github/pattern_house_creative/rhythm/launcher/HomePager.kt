package io.github.pattern_house_creative.rhythm.launcher

import androidx.compose.animation.core.animate
import androidx.compose.animation.core.tween
import androidx.compose.runtime.*
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import kotlin.math.abs
import kotlin.math.floor

/** Height of one Home row and of the grid's top and bottom margin, in dp. A preview takes two rows. */
internal const val HOME_ROW_DP = 88
internal const val HOME_GRID_MARGIN_DP = 16
/** Room kept under the grid for the page dots. */
internal const val HOME_INDICATOR_DP = 14

/** Clear sky kept between a page's cells and the page dots. */
internal const val HOME_INDICATOR_GAP_DP = 8

/** How many rows of icons fit on a fixed-height page [heightDp] tall. Never fewer than a preview needs. */
internal fun homePageRows(heightDp: Float, pitch: Float = HOME_ROW_DP.toFloat()): Int =
    floor((heightDp - HOME_GRID_MARGIN_DP - HOME_INDICATOR_DP) / pitch).toInt().coerceAtLeast(2)

/** Widget rows retain the space provided to already-bound widgets by the original grid. */
internal class HomeRowSizes(private val nativeRows: Set<Int>, val normal: Float, val widget: Float) {
    fun top(row: Int): Float = row * normal + nativeRows.count { it < row } * (widget - normal)

    /** More sky hides incomplete rows above the page dots. The clip lands within the next row's gap. */
    fun clipBottom(height: Float): Float {
        val line = (height - HOME_INDICATOR_DP - HOME_INDICATOR_GAP_DP).coerceAtLeast(0f)
        var rows = (line / normal).toInt()
        while (rows > 0 && top(rows) > line) rows--
        return minOf(line, top(rows) + 4f)
    }
}

private fun nativeRows(tiles: List<Tile>): Set<Int> = packHomeCells(tiles)
    .filter { it.tile.kind == TileKind.WIDGET }
    .flatMapTo(mutableSetOf()) { it.row until it.row + it.rows }

internal data class HomeGridSize(val height: Float = 0f, val count: Int = 0, val fontScale: Float = 1f) {
    private val usable get() = height - HOME_GRID_MARGIN_DP - HOME_INDICATOR_DP
    private val minimum get() = 60f + 16f * fontScale.coerceAtLeast(1f)
    val widgetPitch get() = maxOf(HOME_ROW_DP.toFloat(), minimum)

    fun rows(tiles: List<Tile>): HomeRowSizes {
        val native = nativeRows(tiles)
        val ordinary = count - native.size
        val pitch = if (ordinary <= 0) widgetPitch else
            ((usable - native.size * widgetPitch) / ordinary).coerceIn(minimum, widgetPitch)
        return HomeRowSizes(native, pitch, widgetPitch)
    }

    fun fit(layout: HomeLayout): HomeGridSize {
        val usual = homePageRows(height, widgetPitch)
        val candidate = minOf(usual + 1, homePageRows(height, minimum))
        if (candidate <= usual || layout.tiles.none { it.kind == TileKind.WIDGET }) return copy(count = candidate)
        val mostNative = layout.fit(candidate).pageLists().maxOfOrNull { nativeRows(it).size } ?: 0
        val required = mostNative * widgetPitch + (candidate - mostNative) * minimum
        return copy(count = if (required <= usable) candidate else usual)
    }
}

/**
 * Which Home page shows and how far a swipe has moved it. Horizontal swipes come from the one gesture
 * owner (launcherGestures); this only keeps the position and animates it to rest. A finger moving left
 * ([drag] with a negative distance) brings the next page in.
 */
@Stable internal class HomePager(private val scope: CoroutineScope, initial: Int = 0, pages: Int = 1) {
    var page by mutableIntStateOf(initial); private set
    /** Pages that can be shown: Home's pages, plus an empty one after them while a tile is being dragged. */
    var count by mutableIntStateOf(pages)
    var onChoose: (Int) -> Unit = {}
    var width = 1f
    var reduced = false
    private var offset by mutableFloatStateOf(0f)
    private var settling: Job? = null
    /** The page in view, fractional while a swipe or animation is under way. */
    val position: Float get() = page - offset / width.coerceAtLeast(1f)
    val moving: Boolean get() = offset != 0f

    fun begin() { settling?.cancel() }
    fun drag(dx: Float) {
        val next = offset + dx
        // Resist past the first and last page.
        val beyond = (page == 0 && next > 0f) || (page >= count - 1 && next < 0f)
        offset = (offset + if (beyond) dx * .3f else dx).coerceIn(-width, width)
    }
    /** Ends a swipe: a quarter of the width or a quick flick turns the page. [velocity] is in px per second. */
    fun release(velocity: Float, density: Float) {
        val fling = 400 * density
        val step = when {
            offset < -width * .25f || velocity < -fling -> 1
            offset > width * .25f || velocity > fling -> -1
            else -> 0
        }
        go(page + step)
    }
    /** Animates to [target] from wherever the view is now. */
    fun go(target: Int) {
        settling?.cancel()
        val from = position
        page = target.coerceIn(0, (count - 1).coerceAtLeast(0))
        onChoose(page)
        offset = (page - from) * width
        if (offset == 0f) return
        settling = scope.launch {
            animate(offset, 0f, animationSpec = tween(if (reduced) 0 else (180 + 120 * abs(offset / width)).toInt(), easing = ObservatoryEase)) { value, _ ->
                offset = value
            }
        }
    }
    fun snap(target: Int) { settling?.cancel(); page = target.coerceIn(0, (count - 1).coerceAtLeast(0)); offset = 0f }
}

@Composable internal fun rememberHomePager(profile: String, initial: () -> Pair<Int, Int>): HomePager {
    val scope = rememberCoroutineScope()
    return remember(profile) { val (page, count) = initial(); HomePager(scope, page, count) }
}
