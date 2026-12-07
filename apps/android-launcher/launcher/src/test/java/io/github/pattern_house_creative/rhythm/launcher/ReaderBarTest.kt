package io.github.pattern_house_creative.rhythm.launcher

import org.junit.Assert.*
import org.junit.Test

class ReaderBarTest {
    private val origin = "https://household.example"
    private fun item(id: String, title: String) = RhythmItem(id, title, true)
    private fun board(id: String, title: String = id) = ReaderPage(origin, webDestination(origin, Tile(TileKind.DASHBOARD, id)), title)
    private fun place(name: String, title: String) = ReaderPage(origin, "$origin/$LAUNCHER_READER#rhythm-launcher=place:$name", title)
    private val garden = board("garden", "Garden plan")
    private val reading = board("reading", "Reading list")
    private val walks = board("walks", "Weekend walks")
    private val memories = place("memories", "Memories")
    private val sky = place("sky", "Sky")
    private val all = KnownPages(origin, null, listOf(item("walks", "Weekend walks"), item("garden", "Garden plan"),
        item("kitchen", "kitchen notes"), item("reading", "Reading list"), item("budget", "Budget")), setOf("memories", "sky", "search"))
    private fun List<BarPage>.names() = map { it.name }

    @Test fun theBarStandsInTheOrderOpenedWithNothingPastEitherEnd() {
        val open = listOf(reading, garden, walks)
        val middle = barPages(garden, open, all)
        assertEquals("Reading list", middle.beside(Side.PREVIOUS)?.name)
        assertEquals("Garden plan, 2 of 3 open", middle.place)
        assertEquals("Weekend walks", middle.beside(Side.NEXT)?.name)
        val first = barPages(reading, open, all)
        assertNull(first.beside(Side.PREVIOUS))
        assertEquals(garden, first.beside(Side.NEXT)?.page)
        val last = barPages(walks, open, all)
        assertNull(last.beside(Side.NEXT))
        assertEquals(garden, last.beside(Side.PREVIOUS)?.page)
        val alone = barPages(garden, listOf(garden), all)
        assertNull(alone.beside(Side.PREVIOUS)); assertNull(alone.beside(Side.NEXT))
        assertEquals("Garden plan, 1 of 1 open", alone.place)
        // Shown before Android's list names it: the newest.
        assertEquals("Weekend walks, 3 of 3 open", barPages(walks, listOf(reading, garden), all).place)
    }

    @Test fun theListHasTheOpenOnesThenMemoriesSearchAndEveryOtherDashboardByName() {
        val pages = barPages(garden, listOf(reading, garden), all)
        assertEquals(listOf("Reading list", "Garden plan"), pages.open.names())
        assertEquals("Memories", pages.memories?.name)
        assertEquals("Search", pages.search?.name)
        assertEquals(listOf("Budget", "kitchen notes", "Weekend walks"), pages.others.names())
        // What a row opens is a page the launcher shows, each on a card of its own.
        val rows = pages.others + listOfNotNull(pages.memories, pages.search)
        assertTrue(rows.all { it.page.allowedFor(origin) })
        assertEquals(rows.size, rows.map { it.page.document }.toSet().size)
        // Open, Memories is among the open ones and not offered twice. Search always is.
        val withMemories = barPages(garden, listOf(garden, memories, sky), all)
        assertEquals(listOf("Garden plan", "Memories", "Sky"), withMemories.open.names())
        assertNull(withMemories.memories)
        assertEquals(sky.card, withMemories.search?.page?.card)
    }

    @Test fun aPageHasItsSavedNameNowAndAStarOrASearchIsTheSky() {
        val renamed = all.copy(dashboards = listOf(item("garden", "Garden  and\nbeds https://household.example/x")))
        assertEquals("Garden and beds", barPages(garden, listOf(garden), renamed).shown.name)
        assertEquals("Garden plan", barPages(garden, listOf(garden), null).shown.name)
        assertEquals("Dashboard", barPages(garden.copy(title = " "), emptyList(), null).shown.name)
        val star = ReaderPage(origin, webDestination(origin, Tile(TileKind.STAR, "note")), "A note")
        assertEquals("Sky", barPages(star, listOf(star), all).shown.name)
        assertEquals("Sky", barPages(place("search", ""), emptyList(), all).shown.name)
        val glucose = ReaderPage(origin, webDestination(origin, Tile(TileKind.DASHBOARD, BUILTIN_GLUCOSE)), "Glucose")
        val builtin = all.copy(dashboards = listOf(item(BUILTIN_GLUCOSE, "Glucose"), item("garden", "Garden plan")))
        assertEquals(listOf("Glucose"), barPages(garden, listOf(garden), builtin).others.names())
        assertEquals(glucose, barPages(garden, listOf(garden), builtin).others.single().page)
    }

    @Test fun closingTheOneShownShowsTheNextElseThePreviousElseHome() {
        assertEquals(walks, barPages(garden, listOf(reading, garden, walks), all).afterClosing?.page)
        assertEquals(garden, barPages(walks, listOf(reading, garden, walks), all).afterClosing?.page)
        assertEquals(garden, barPages(reading, listOf(reading, garden, walks), all).afterClosing?.page)
        assertNull(barPages(garden, listOf(garden), all).afterClosing)
    }

    @Test fun anOldInstallHasNoPlacesAndWithoutSignalTheOpenOnesAreStillThere() {
        val old = barPages(garden, listOf(garden), all.copy(places = emptySet()))
        assertNull(old.memories); assertNull(old.search)
        assertEquals(listOf("Budget", "kitchen notes", "Reading list", "Weekend walks"), old.others.names())
        // One place known and not the other: only that row.
        val partly = barPages(garden, listOf(garden), all.copy(places = setOf("memories", "settings")))
        assertNotNull(partly.memories); assertNull(partly.search)
        // An engine that keeps no memories.
        assertNull(barPages(garden, listOf(garden), all.copy(memories = false)).memories)
        // Nothing read yet, or only another household's: what is open, and nothing else.
        for (known in listOf(null, all.copy(origin = "https://other.example"))) {
            val bare = barPages(garden, listOf(reading, garden), known)
            assertEquals(listOf("Reading list", "Garden plan"), bare.open.names())
            assertNull(bare.memories); assertNull(bare.search)
            assertTrue(bare.others.isEmpty())
        }
    }

    // The web bar's own numbers (app/tests/open-places.test.ts): both bars let go alike.
    @Test fun aThirdOfTheWidthOrAFlickMovesOnePageAndLessGoesBack() {
        assertEquals(Side.NEXT, settleSlide(-130f, 0f, 390f))
        assertEquals(Side.PREVIOUS, settleSlide(130f, 0f, 390f))
        assertNull(settleSlide(-129f, 0f, 390f))
        assertEquals(Side.NEXT, settleSlide(-30f, -.5f, 390f))
        assertEquals(Side.PREVIOUS, settleSlide(30f, .5f, 390f))
        // Too short for a flick, too slow, or pulled back as it lifted.
        assertNull(settleSlide(-20f, -2f, 390f))
        assertNull(settleSlide(-100f, -.3f, 390f))
        assertNull(settleSlide(-200f, .5f, 390f))
        assertNull(settleSlide(0f, 0f, 390f))
        assertNull(settleSlide(-10f, 0f, 0f))
    }

    @Test fun aQuickSlideThatEasesToAStopStillMovesOnePage() {
        fun let(vararg places: Pair<Long, Float>): Side? {
            val (at, x) = places.last()
            return settleSlide(x, slideSpeed(places.dropLast(1), at, x), 390f)
        }
        // The finger's places every 17 ms, and where it lifted: at the last of them.
        assertEquals(Side.NEXT, let(17L to -92f, 33L to -127f, 50L to -170f, 67L to -200f, 83L to -219f, 100L to -228f, 117L to -230f, 125L to -230f))
        assertEquals(Side.PREVIOUS, let(17L to 92f, 33L to 127f, 50L to 170f, 67L to 200f, 83L to 219f, 100L to 228f, 117L to 230f, 150L to 230f))
        // Lifted on the way, a short flick, and one that slid far and was pulled back in its last moments.
        assertEquals(Side.NEXT, let(17L to -40f, 33L to -80f, 50L to -120f, 67L to -160f, 70L to -160f))
        assertEquals(Side.NEXT, let(17L to -10f, 33L to -30f, 50L to -50f, 55L to -50f))
        assertNull(let(100L to -200f, 200L to -260f, 217L to -230f, 233L to -200f, 250L to -170f, 267L to -150f, 283L to -140f, 290L to -140f))
        // A finger that held still for a while has no speed, however fast it came.
        assertEquals(0f, slideSpeed(listOf(0L to 0f, 50L to -100f), 400, -100f), 0f)
        assertEquals(0f, slideSpeed(emptyList(), 10, -100f), 0f)
    }

    @Test fun anEndGivesLessAndLessAndNeverFar() {
        assertEquals(0f, give(0f), 0f)
        assertTrue(give(40f) in 1f..40f)
        assertTrue(give(200f) > give(100f) && give(200f) - give(100f) < give(100f))
        assertTrue(give(2000f) <= 28f)
        assertEquals(-give(60f), give(-60f), .001f)
    }
}
