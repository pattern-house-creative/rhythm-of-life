package io.github.pattern_house_creative.rhythm.launcher

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.toArgb
import org.junit.Assert.*
import org.junit.Test

/** How each step of a growing and a shrinking page looks, on a bitmap: its ends are what Home and the reader draw there. */
class CardMotionDrawTest {
    private val window = Rect(0f, 0f, 400f, 800f)
    private val box = Rect(0f, 40f, 400f, 700f)
    private val card = Spot(Rect(20f, 200f, 220f, 350f), 14f, Look.CARD)
    private val page = ReaderPage("https://household.example", "https://household.example/launcher.html", "Garden plan")
    private val night = Ui.night.toArgb()
    private fun filled(width: Int, height: Int, color: Int) = Bitmap.createBitmap(width, height, Bitmap.Config.ARGB_8888).apply { eraseColor(color) }
    private fun drawn(draw: (Canvas) -> Unit): Bitmap = filled(400, 800, Color.MAGENTA).also { draw(Canvas(it)) }
    private fun near(expected: Int, actual: Int) = listOf<(Int) -> Int>(Color::red, Color::green, Color::blue)
        .all { kotlin.math.abs(it(expected) - it(actual)) <= 3 }
    private fun assertColor(what: String, expected: Int, picture: Bitmap, x: Int, y: Int) =
        assertTrue("$what at $x,$y: ${Integer.toHexString(picture.getPixel(x, y))}", near(expected, picture.getPixel(x, y)))

    @Test fun aCardStartsWhereItStandsAndEndsAlongTheTopOfItsPage() {
        val growth = Growth(page, card, window, box, 1f, null, null).apply { tapped(filled(200, 150, Color.GREEN)) }
        val start = drawn { growth.draw(it, 0f) }
        assertColor("the card", Color.GREEN, start, 120, 270)
        assertColor("Home around it", Color.MAGENTA, start, 300, 270)
        assertColor("Home at its corner", Color.MAGENTA, start, 21, 201)
        for (at in listOf(.2f, .5f, .9f)) drawn { growth.draw(it, at) }.let {
            // It only ever grows: what it covered stays covered.
            assertColor("step $at", Color.GREEN, it, 120, 240)
            assertFalse("Home is as light as before at $at", near(Color.MAGENTA, it.getPixel(395, 795)))
        }
        val end = drawn { growth.draw(it, 1f) }
        assertColor("over the status bar", night, end, 200, 20)
        assertColor("the card, as wide as the page", Color.GREEN, end, 2, 60)
        assertColor("the card, as wide as the page", Color.GREEN, end, 397, 60)
        // 150 high for 200 wide: 300 for 400, and the rest is the page's night.
        assertColor("under it", night, end, 200, 345)
        assertColor("the foot", night, end, 200, 795)
        assertTrue(growth.pictured)
    }

    @Test fun anIconGivesWayToTheNameInTheMiddleOfItsPage() {
        val icon = Spot(Rect(40f, 100f, 86f, 146f), 15f, Look.ICON)
        val growth = Growth(page, icon, window, box, 1f, filled(60, 20, Color.WHITE), null).apply { tapped(filled(46, 46, Color.GREEN)) }
        assertColor("the icon", Color.GREEN, drawn { growth.draw(it, 0f) }, 63, 123)
        val end = drawn { growth.draw(it, 1f) }
        assertColor("the name", Color.WHITE, end, 200, 370)
        for ((x, y) in listOf(63 to 123, 200 to 340, 200 to 400, 10 to 10, 390 to 790)) assertColor("the night", night, end, x, y)
        assertFalse(growth.pictured)
    }

    @Test fun aPageOpenBeforeGrowsIntoItsLastPictureWhereThePageStands() {
        val growth = Growth(page, card, window, box, 1f, null, filled(400, 660, Color.BLUE)).apply { tapped(filled(200, 150, Color.GREEN)) }
        assertColor("the card", Color.GREEN, drawn { growth.draw(it, 0f) }, 120, 270)
        val end = drawn { growth.draw(it, 1f) }
        for ((x, y) in listOf(2 to 42, 397 to 42, 200 to 400, 2 to 697, 397 to 697)) assertColor("the page", Color.BLUE, end, x, y)
        assertColor("over it", night, end, 200, 20)
        assertColor("where the bar comes", night, end, 200, 750)
        assertTrue(growth.pictured)
    }

    @Test fun withNoPlaceToGrowFromThePageFadesInWhereItStands() {
        val growth = Growth(page, null, window, box, 1f, filled(60, 20, Color.WHITE), null)
        assertColor("Home", Color.MAGENTA, drawn { growth.draw(it, 0f) }, 200, 370)
        val half = drawn { growth.draw(it, .5f) }.getPixel(10, 10)
        assertFalse(near(Color.MAGENTA, half) || near(night, half))
        assertColor("the name", Color.WHITE, drawn { growth.draw(it, 1f) }, 200, 370)
    }

    @Test fun aPageShrinksFromTheWholeScreenAndLeavesItsCardToHome() {
        val shrink = Shrinkage(window, 40f, card, filled(400, 800, Color.BLUE))
        val start = drawn { shrink.draw(it, 0f) }
        for ((x, y) in listOf(0 to 0, 399 to 0, 200 to 400, 0 to 799, 399 to 799)) assertColor("the page", Color.BLUE, start, x, y)
        val half = drawn { shrink.draw(it, .5f) }
        assertColor("the page, smaller", Color.BLUE, half, 150, 300)
        assertFalse(near(Color.BLUE, half.getPixel(395, 795)))
        val end = drawn { shrink.draw(it, 1f) }
        for ((x, y) in listOf(120 to 270, 10 to 10)) assertColor("Home", Color.MAGENTA, end, x, y)
        // Home shows neither its card nor its icon.
        val fade = Shrinkage(window, 40f, null, filled(400, 800, Color.BLUE))
        assertColor("the page", Color.BLUE, drawn { fade.draw(it, 0f) }, 200, 400)
        assertColor("Home", Color.MAGENTA, drawn { fade.draw(it, 1f) }, 200, 400)
    }
}
