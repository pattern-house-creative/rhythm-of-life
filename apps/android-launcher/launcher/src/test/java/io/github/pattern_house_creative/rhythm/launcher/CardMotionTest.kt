package io.github.pattern_house_creative.rhythm.launcher

import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import org.junit.Assert.*
import org.junit.Test

class CardMotionTest {
    private val origin = "https://household.example"
    private fun page(tile: Tile) = ReaderPage(origin, webDestination(origin, tile), "A page")
    private val garden = Tile(TileKind.DASHBOARD, "garden")
    private val places = OpenPlaces()
    private fun place(tile: Tile, look: Look, box: Rect, onHome: Boolean = true) = OpenPlaces.Place(look).also {
        it.tile = tile; it.onHome = onHome; it.stands = { box }; places.add(it)
    }

    @Test fun aDashboardsPreviewItsIconAndAStackThatShowsItAllOpenItsPage() {
        val page = page(garden)
        assertTrue(garden.opens(page))
        assertTrue(Tile(TileKind.PREVIEW, "garden").opens(page))
        val stack = Tile(TileKind.STACK, "stack", members = listOf("garden", "reading"))
        assertTrue(stack.opens(page))
        assertFalse(stack.copy(position = 1).opens(page))
        assertTrue(Tile(TileKind.PREVIEW, BUILTIN_GLUCOSE).opens(page(Tile(TileKind.DASHBOARD, BUILTIN_GLUCOSE))))
        // A star with a dashboard's id is another page, and an app, a widget and a folder are none.
        assertFalse(Tile(TileKind.STAR, "garden").opens(page))
        for (kind in listOf(TileKind.APP, TileKind.WIDGET, TileKind.FOLDER)) assertFalse(Tile(kind, "garden").opens(page))
        assertFalse(garden.opens(page.copy(origin = "https://other.example")))
        assertFalse(garden.opens(ReaderPage(origin, "$origin/$LAUNCHER_READER#rhythm-launcher=place:sky", "Sky")))
    }

    @Test fun aPageGrowsFromThePlaceThatWasTouched() {
        val preview = Tile(TileKind.PREVIEW, "garden")
        place(preview, Look.CARD, Rect(40f, 200f, 500f, 600f)).drawn = true
        place(garden, Look.ICON, Rect(600f, 200f, 720f, 320f))
        place(garden, Look.ROW, Rect(0f, 900f, 1080f, 1060f), onHome = false)
        places.touched(Offset(650f, 400f), 1_000)
        // A name under an icon is nearest to it.
        assertEquals(Rect(600f, 200f, 720f, 320f), places.tapped(garden, 1_200, 2f)!!.box)
        places.touched(Offset(500f, 1_000f), 2_000)
        assertEquals(Look.ROW, places.tapped(garden, 2_100, 2f)!!.look)
        // A preview and an icon of the same dashboard are one tile to the layout: the touch says which it was.
        places.touched(Offset(200f, 300f), 3_000)
        val card = places.tapped(preview, 3_100, 2f)!!
        assertEquals(Look.CARD, card.look)
        assertEquals(28f, card.corner, 0f)
    }

    @Test fun aKeyOrAScreenReaderTouchesNothingAndTheDrawerIsInFront() {
        place(garden, Look.ICON, Rect(600f, 200f, 720f, 320f))
        val row = place(garden, Look.ROW, Rect(0f, 900f, 1080f, 1060f), onHome = false)
        assertEquals(Look.ROW, places.tapped(garden, 5_000, 2f)!!.look)
        // The drawer is closed: its row is nowhere.
        row.stands = { Rect.Zero }
        assertEquals(Look.ICON, places.tapped(garden, 5_000, 2f)!!.look)
        assertNull(places.tapped(Tile(TileKind.STAR, "note"), 5_000, 2f))
    }

    @Test fun whatHasNoPlaceGrowsFromTheTouchItself() {
        val star = Tile(TileKind.STAR, "note")
        places.touched(Offset(300f, 400f), 1_000)
        val spot = places.tapped(star, 1_100, 2f)!!
        assertEquals(Rect(252f, 352f, 348f, 448f), spot.box)
        assertNotEquals(Look.CARD, spot.look)
        // A touch from before says nothing about this one.
        assertNull(places.tapped(star, 9_000, 2f))
    }

    @Test fun aPreviewThatShowsNoDashboardYetHasNoPictureToGrow() {
        val preview = Tile(TileKind.PREVIEW, "garden")
        val place = place(preview, Look.CARD, Rect(40f, 200f, 500f, 600f))
        assertNotEquals(Look.CARD, places.tapped(preview, 1_000, 2f)!!.look)
        place.drawn = true
        assertEquals(Look.CARD, places.tapped(preview, 1_000, 2f)!!.look)
    }

    @Test fun aPageShrinksIntoItsPreviewThenItsIconAndOnlyOnTheHomePageInView() {
        val page = page(garden)
        assertNull(places.showing(page))
        val drawer = place(garden, Look.ICON, Rect(0f, 0f, 100f, 100f), onHome = false)
        assertNull(places.showing(page))
        val icon = place(garden, Look.ICON, Rect(600f, 200f, 720f, 320f))
        assertSame(icon, places.showing(page))
        val preview = place(Tile(TileKind.PREVIEW, "garden"), Look.CARD, Rect(40f, 200f, 500f, 600f))
        assertSame(preview, places.showing(page))
        // Swiped to another Home page: its tiles stay, out of view.
        preview.onHome = false; icon.stands = { Rect.Zero }
        assertNull(places.showing(page))
        assertNull(places.showing(page(Tile(TileKind.DASHBOARD, "reading"))))
        places.remove(drawer)
    }

    @Test fun stepsAreMeasuredFromTheirEnds() {
        assertEquals(0f, ramp(.1f, .2f, .6f), 0f)
        assertEquals(.5f, ramp(.4f, .2f, .6f), .001f)
        assertEquals(1f, ramp(.9f, .2f, .6f), 0f)
        assertEquals(Rect(10f, 20f, 110f, 70f), along(Rect(10f, 20f, 110f, 900f), 2f))
        assertEquals(0f, Rect(0f, 0f, 10f, 10f).distanceTo(Offset(5f, 5f)), 0f)
        assertEquals(5f, Rect(0f, 0f, 10f, 10f).distanceTo(Offset(13f, 14f)), .001f)
    }

    @Test fun aPageWithoutATitleIsCalledADashboard() {
        assertEquals("A page", page(garden).name)
        assertEquals("Dashboard", page(garden).copy(title = " ").name)
    }
}
