package io.github.pattern_house_creative.rhythm.launcher

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapShader
import android.graphics.Canvas
import android.graphics.LinearGradient
import android.graphics.Matrix
import android.graphics.Paint
import android.graphics.Path
import android.graphics.PorterDuff
import android.graphics.Shader
import android.provider.Settings
import androidx.compose.foundation.IndicationNodeFactory
import androidx.compose.foundation.interaction.FocusInteraction
import androidx.compose.foundation.interaction.Interaction
import androidx.compose.foundation.interaction.InteractionSource
import androidx.compose.foundation.interaction.PressInteraction
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.remember
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.lerp
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.ContentDrawScope
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.node.DelegatableNode
import androidx.compose.ui.node.DrawModifierNode
import androidx.compose.ui.node.invalidateDraw
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.text.TextPainter
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import kotlinx.coroutines.launch

// The motion between Home and a page (README, "Opening a page"): a tapped card grows to the whole screen, and a page left
// for Home shrinks back into its card. Where it starts and ends, and how each step of it looks, is here. Home's window
// draws it (HomeMotion.kt), and the reader goes on from its last step (PageCover.kt).

/** No motion: Android's animations are off, or the launcher is set to Still. */
internal fun keepsStill(context: Context): Boolean = LauncherStore(context).still ||
    Settings.Global.getFloat(context.contentResolver, Settings.Global.ANIMATOR_DURATION_SCALE, 1f) == 0f

/** What a page grows from: a [CARD] is the dashboard's live preview; the other looks give way to its name as they grow. */
internal enum class Look(val corner: Dp) { CARD(Ui.radiusCard), STACK(Ui.radiusCard), ICON(15.dp), ROW(Ui.radiusControl) }

/** A place on Home as it stands now, in its window's pixels. */
internal class Spot(val box: Rect, val corner: Float, val look: Look)

/** The places on Home that open a page. [touched] is the last touch, for what opens from somewhere that is none of them. */
internal class OpenPlaces {
    class Place(val look: Look) {
        var tile: Tile? = null
        /** On the Home page in view, where a page can shrink back to; not in the drawer. */
        var onHome = false
        /** A preview that shows its dashboard; one that still opens, or cannot, has no picture worth growing. */
        var drawn = false
        /** Where it stands now, and nowhere while it is out of sight. */
        internal var stands: () -> Rect = { Rect.Zero }
        val box get() = stands()
        /** A keyboard's focus comes back here with the page. */
        val focus = FocusRequester()
    }
    private val places = mutableListOf<Place>()
    private var touch: Offset? = null
    private var touchedAt = 0L

    fun add(place: Place) { places += place }
    fun remove(place: Place) { places -= place }
    fun touched(at: Offset, now: Long) { touch = at; touchedAt = now }

    /** Where [tile] was tapped: its place nearest to the touch. A key or a screen reader touches nothing. */
    fun tapped(tile: Tile, now: Long, density: Float): Spot? {
        val finger = touch.takeIf { now - touchedAt < RECENT_MS }
        val here = places.filter { it.tile?.key == tile.key && it.box.seen }
        val place = if (finger != null) here.minByOrNull { it.box.distanceTo(finger) } else here.minByOrNull { it.onHome }
        if (place != null) return Spot(place.box, place.look.corner.value * density,
            if (place.look == Look.CARD && !place.drawn) Look.STACK else place.look)
        val side = Ui.target.value * density
        return finger?.let { Spot(Rect(it, side / 2), side / 2, Look.ROW) }
    }

    /** The box of what a finger at [at] may open. */
    fun at(at: Offset): Rect? = places.map { it.box }.filter { it.seen }.minByOrNull { it.distanceTo(at) }?.takeIf { it.distanceTo(at) < it.height }

    /** The place on the Home page in view that opens [page]: its preview before its icon. */
    fun showing(page: ReaderPage): Place? = places.filter { it.onHome && it.box.seen && it.tile?.opens(page) == true }
        .minByOrNull { it.look.ordinal }

    private companion object { const val RECENT_MS = 1_000L }
}

private val Rect.seen get() = width > 1 && height > 1
internal fun Rect.distanceTo(at: Offset): Float = Offset(
    maxOf(left - at.x, 0f, at.x - right), maxOf(top - at.y, 0f, at.y - bottom)).getDistance()

/** Whether a tap on this tile opens [page]. A stack opens the dashboard it shows. */
internal fun Tile.opens(page: ReaderPage): Boolean {
    val one = when (kind) {
        TileKind.APP, TileKind.WIDGET, TileKind.FOLDER -> return false
        TileKind.STACK -> Tile(TileKind.DASHBOARD, currentMember ?: return false)
        else -> this
    }
    return householdOrigin(page.origin) == page.origin && webDestination(page.origin, one) == page.url
}

internal val LocalOpenPlaces = staticCompositionLocalOf<OpenPlaces?> { null }
/** Whether what is drawn here is on the Home page in view. */
internal val LocalOnHome = staticCompositionLocalOf { false }

/** [tile] grows from here, and its page shrinks back here. */
@Composable
internal fun openPlace(tile: Tile, look: Look): OpenPlaces.Place? {
    val places = LocalOpenPlaces.current ?: return null
    val onHome = LocalOnHome.current
    val place = remember(places, look) { OpenPlaces.Place(look) }
    SideEffect { place.tile = tile; place.onHome = onHome }
    DisposableEffect(places, place) {
        places.add(place)
        onDispose { places.remove(place) }
    }
    return place
}
internal fun Modifier.standsAt(place: OpenPlaces.Place?): Modifier =
    if (place == null) this else onGloballyPositioned { at -> place.stands = { if (at.isAttached) at.boundsInWindow() else Rect.Zero } }

/**
 * The light on what a finger holds or a keyboard is on, for what grows into a page. Android's ripple would go on for most of
 * a second behind the page, drawn by the one thread that the page's first frames wait for.
 */
internal object StillLight : IndicationNodeFactory {
    private const val STRENGTH = .1f
    override fun create(interactionSource: InteractionSource): DelegatableNode = Light(interactionSource)
    override fun equals(other: Any?) = other === this
    override fun hashCode() = STRENGTH.hashCode()

    private class Light(private val source: InteractionSource) : Modifier.Node(), DrawModifierNode {
        private val on = mutableSetOf<Interaction>()
        override fun onAttach() {
            coroutineScope.launch {
                source.interactions.collect { now ->
                    when (now) {
                        is PressInteraction.Press, is FocusInteraction.Focus -> on += now
                        is PressInteraction.Release -> on -= now.press
                        is PressInteraction.Cancel -> on -= now.press
                        is FocusInteraction.Unfocus -> on -= now.focus
                    }
                    invalidateDraw()
                }
            }
        }
        override fun onDetach() = on.clear()
        override fun ContentDrawScope.draw() {
            drawContent()
            if (on.isNotEmpty()) drawRect(Ui.ink, alpha = STRENGTH)
        }
    }
}

/** A page's name on the launcher's night, where its page will stand. The bar's neighbour without a picture has the same. */
internal val PageName = TextStyle(color = Ui.soft, fontFamily = ObservatoryTitle, fontWeight = TitleWeight, fontSize = Ui.textSection,
    lineHeight = 1.3.em, textAlign = TextAlign.Center)
internal const val PAGE_NAME_LINES = 3
internal val PAGE_NAME_INSET = Ui.space6

internal fun TextLayoutResult.toBitmap(): Bitmap = Bitmap.createBitmap(maxOf(1, size.width), maxOf(1, size.height), Bitmap.Config.ARGB_8888)
    .also { TextPainter.paint(androidx.compose.ui.graphics.Canvas(Canvas(it)), this) }

/** 0 until [from], 1 from [to] on. */
internal fun ramp(at: Float, from: Float, to: Float): Float = ((at - from) / (to - from)).coerceIn(0f, 1f)

/** The box of a picture this wide for its height, standing along the top of [box]. */
internal fun along(box: Rect, wide: Float): Rect = Rect(box.left, box.top, box.right, box.top + box.width / wide)

private fun shade(color: Color, alpha: Float) = color.copy(alpha = color.alpha * alpha.coerceIn(0f, 1f)).toArgb()
/** How dark Home gets behind a page that fills the screen. */
private const val DIM = .6f

/** Draws one picture scaled, with its own rounded corners, without a layer or a clip. */
private class Pictured(val bitmap: Bitmap) {
    private val shader = BitmapShader(bitmap, Shader.TileMode.CLAMP, Shader.TileMode.CLAMP)
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG or Paint.FILTER_BITMAP_FLAG).also { it.shader = shader }
    private val matrix = Matrix()
    val wide get() = bitmap.width / bitmap.height.toFloat()

    /** [whole] is where the picture stands, and [cut] the part of it that is drawn. */
    fun draw(canvas: Canvas, whole: Rect, cut: Rect, corner: Float, alpha: Float) {
        if (alpha <= 0f || cut.width <= 0 || cut.height <= 0) return
        matrix.setScale(whole.width / bitmap.width, whole.height / bitmap.height)
        matrix.postTranslate(whole.left, whole.top)
        shader.setLocalMatrix(matrix)
        paint.alpha = (alpha * 255).toInt()
        canvas.drawRoundRect(cut.left, cut.top, cut.right, cut.bottom, corner, corner, paint)
    }
}

/**
 * A page that grows out of [spot], step by step: from the place as it was tapped (0) to the whole [window] (1), where the
 * page will stand in [box]. A page that was open before grows into its last picture ([left]); a card's own picture grows
 * with it and stays; anything else gives way to the page's [name]. From no spot it fades in where it will stand.
 *
 * The last step is what the reader has in front until its page has drawn, so one draws on where the other stopped.
 */
internal class Growth(val page: ReaderPage, val spot: Spot?, val window: Rect, val box: Rect, private val density: Float,
    name: Bitmap?, left: Bitmap?) {
    private val name = name?.let(::Pictured)
    private val left = left?.let(::Pictured)
    /** The place as it was tapped; it comes a moment after the tap. */
    @Volatile private var place: Pictured? = null
    /** What a card's fill is at its foot: its page goes on in it, and turns to night. */
    @Volatile private var foot = Ui.night.toArgb()
    private val shape = Path()
    private val fill = Paint(Paint.ANTI_ALIAS_FLAG)
    private val line = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeWidth = density }

    /** A picture of the page stands there at the end, not its name. */
    val pictured get() = left != null || spot?.look == Look.CARD && place != null

    fun tapped(picture: Bitmap) {
        // A card grows without its edge, and square: grown, its line would be a frame around nothing, and what lies outside
        // its corners is Home's. Its own fill goes there, as it is at the top and at the foot.
        spot?.takeIf { it.look == Look.CARD }?.let { card ->
            val wide = picture.width.toFloat(); val high = picture.height.toFloat(); val line = 2 * density
            val corner = card.corner.coerceAtMost(minOf(wide, high) / 2f - line)
            if (corner <= 2) return@let
            val top = picture.getPixel(corner.toInt(), (line * 1.5f).toInt())
            val end = picture.getPixel(corner.toInt(), (high - line * 1.5f).toInt())
            foot = end
            Canvas(picture).drawPath(Path().apply {
                fillType = Path.FillType.INVERSE_WINDING
                addRoundRect(line, line, wide - line, high - line, corner, corner, Path.Direction.CW)
            }, Paint(Paint.ANTI_ALIAS_FLAG).apply { shader = LinearGradient(0f, 0f, 0f, high, top, end, Shader.TileMode.CLAMP) })
        }
        place = Pictured(picture)
    }

    fun draw(canvas: Canvas, at: Float) {
        val from = spot ?: return canvas.run {
            saveLayerAlpha(null, (at * 255).toInt())
            inside(this, window, window, 1f)
            restore()
        }
        val now = lerp(from.box, window, at)
        val corner = from.corner * (1 - at)
        if (at < 1) canvas.drawColor(shade(Ui.sky, DIM * at))
        canvas.save()
        shape.rewind()
        shape.addRoundRect(now.left, now.top, now.right, now.bottom, corner, corner, Path.Direction.CW)
        canvas.clipPath(shape)
        inside(canvas, from.box, now, at)
        canvas.restore()
        if (from.look == Look.CARD && at < 1) {
            line.color = shade(Ui.edge, 1 - at)
            val half = density / 2
            canvas.drawRoundRect(now.left + half, now.top + half, now.right - half, now.bottom - half, corner, corner, line)
        }
    }

    private fun inside(canvas: Canvas, from: Rect, now: Rect, at: Float) {
        // Only the place itself is see-through, an icon or a row, and only as it starts.
        val card = spot?.look == Look.CARD
        val under = androidx.compose.ui.graphics.lerp(Color(foot), Ui.night, ramp(at, 0f, .6f))
        canvas.drawColor(if (card) under.toArgb() else shade(Ui.night, ramp(at, 0f, .2f)))
        place?.takeIf { left == null || at < .6f }?.let { picture ->
            val whole = lerp(along(from, picture.wide), along(box, picture.wide), at)
            val cut = whole.intersect(Rect(now.left, maxOf(now.top, box.top * at), now.right, now.bottom))
            picture.draw(canvas, whole, cut, 0f, if (card) 1f else 1 - ramp(at, 0f, .35f))
            // Where the card's picture ends, its page goes on: the end is soft.
            if (card && at > 0 && whole.bottom < now.bottom + 1) {
                val soft = whole.height * .3f
                fill.shader = LinearGradient(0f, whole.bottom - soft, 0f, whole.bottom, shade(under, 0f), shade(under, ramp(at, 0f, .3f)), Shader.TileMode.CLAMP)
                canvas.drawRect(now.left, whole.bottom - soft, now.right, whole.bottom + 1, fill)
                fill.shader = null
            }
        }
        left?.let { picture ->
            val whole = lerp(along(from, picture.wide), along(box, picture.wide), at)
            val cut = whole.intersect(Rect(now.left, now.top, now.right, if (at < 1) now.bottom else box.bottom))
            picture.draw(canvas, whole, cut, 0f, ramp(at, .05f, .45f))
        }
        name?.takeIf { !pictured }?.let { words ->
            val centre = lerp(now, box, at).center
            val whole = Rect(Offset(kotlin.math.round(centre.x - words.bitmap.width / 2f), kotlin.math.round(centre.y - words.bitmap.height / 2f)),
                androidx.compose.ui.geometry.Size(words.bitmap.width.toFloat(), words.bitmap.height.toFloat()))
            words.draw(canvas, whole, whole, 0f, ramp(at, .35f, .8f))
        }
    }
}

/**
 * A page that goes back: from the whole [window] (0), as its window looked when it was left, into [spot] (1), whose card or
 * icon stands there by itself as the picture goes. Into no spot it fades where it stands.
 */
internal class Shrinkage(val window: Rect, private val top: Float, val spot: Spot?, picture: Bitmap) {
    private val page = Pictured(picture)

    fun draw(canvas: Canvas, at: Float) {
        if (at >= 1) return
        val to = spot ?: return page.draw(canvas, window, window, 0f, 1 - at)
        canvas.drawColor(shade(Ui.sky, DIM * (1 - at)))
        val now = lerp(window, to.box, at)
        val scale = now.width / window.width
        // The status bar's strip at its top is no part of the page.
        val whole = Rect(now.left, now.top - top * scale * at, now.right, now.top - top * scale * at + window.height * scale)
        page.draw(canvas, whole, now, to.corner * at, 1 - ramp(at, .6f, 1f))
    }
}

/** Wipes the pane: what was drawn there last shows through a step that draws less. */
internal fun Canvas.wipe() = drawColor(0, PorterDuff.Mode.CLEAR)
