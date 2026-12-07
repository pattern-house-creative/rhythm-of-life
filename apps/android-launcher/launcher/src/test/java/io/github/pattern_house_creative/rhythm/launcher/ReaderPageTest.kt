package io.github.pattern_house_creative.rhythm.launcher

import org.junit.Assert.*
import org.junit.Test

class ReaderPageTest {
    private val origin = "https://household.example"
    private val board = ReaderPage(origin, webDestination(origin, Tile(TileKind.DASHBOARD, "board")), "Garden plan")

    @Test fun aSavedPageShowsOnlyForTheHouseholdHomeIsConnectedToNow() {
        assertTrue(board.allowedFor(origin))
        assertTrue(ReaderPage(origin, webDestination(origin, Tile(TileKind.STAR, "note")), "").allowedFor(origin))
        // Signed out, or connected to another household, while the reader waited in Recents.
        assertFalse(board.allowedFor(""))
        assertFalse(board.allowedFor("https://other.example"))
        // The same household spelled differently is a different saved origin: Home always saves the clean form.
        assertFalse(board.allowedFor("https://household.example:443"))
    }

    @Test fun aPageOffTheHouseholdOrAMalformedOriginNeverShows() {
        for (url in listOf("https://other.example/launcher.html", "http://household.example/launcher.html",
            "https://sam@household.example/launcher.html", "https://household.example.other.example/launcher.html",
            "https://household.exampleother/launcher.html", "$origin/sign-in?code=example", "$origin/$LAUNCHER_READER#rhythm-launcher=star:",
            "about:blank", ""))
            assertFalse(url, ReaderPage(origin, url, "").allowedFor(origin))
        for (bad in listOf("http://household.example", "https://household.example/", "https://household.example/app"))
            assertFalse(bad, ReaderPage(bad, "$bad/launcher.html", "").allowedFor(bad))
    }

    @Test fun onlyTheHouseholdsOwnAddressIsTheSignIn() {
        val signIn = ReaderPage(origin, origin, "Household sign-in")
        assertTrue(signIn.allowedFor(origin))
        assertTrue(signIn.signIn)
        assertFalse(board.signIn)
    }

    @Test fun aPageAsksACardForADashboardOrAStarOfItsOwnHouseholdAndNothingElse() {
        val ask = "$origin/$CARD_ASK#rhythm-launcher="
        assertEquals(Tile(TileKind.DASHBOARD, "board"), askedTile(origin, ask + "dashboard:board"))
        // The same address as Home's tile opens, so its card is found when it is open already.
        assertEquals(board.url, webDestination(origin, askedTile(origin, ask + "dashboard:board")!!))
        assertEquals(Tile(TileKind.STAR, "memory:memory:a b+c&d"), askedTile(origin, ask + "star:memory%3Amemory%3Aa%20b%2Bc%26d"))
        for (other in listOf(ask, ask + "dashboard:", ask + "dashboard:%20", ask + "dashboard:a%0Ab", ask + "dashboard:%zz", ask + "star:" + "a".repeat(1001),
            ask + "place:memories", ask + "builtin:glucose", "$origin/$CARD_ASK", "$origin/$LAUNCHER_READER#rhythm-launcher=dashboard:board",
            "https://other.example/$CARD_ASK#rhythm-launcher=dashboard:board"))
            assertNull(other, askedTile(origin, other))
    }

    @Test fun aCardOpenedBeforeThisLauncherKeepsItsPageAndItsPlaceInRecents() {
        val before = "$origin/launcher.html?openOriginal=1#rhythm-launcher=dashboard:board"
        assertEquals(board.url, currentReader(origin, before))
        assertEquals(board.copy(title = "Garden plan"), ReaderPage(origin, currentReader(origin, before), "Garden plan"))
        for (same in listOf(board.url, origin, householdSignIn(origin), "https://other.example/launcher.html?openOriginal=1#rhythm-launcher=dashboard:board"))
            assertEquals(same, currentReader(origin, same))
    }

    private fun place(name: String) = ReaderPage(origin, "$origin/$LAUNCHER_READER#rhythm-launcher=place:$name", name)
    private fun star(id: String) = ReaderPage(origin, webDestination(origin, Tile(TileKind.STAR, id)), id)

    @Test fun onlyTheThreePlacesOpenBesideDashboardsAndStars() {
        for (name in listOf("memories", "sky", "search")) assertTrue(name, place(name).allowedFor(origin))
        for (name in listOf("settings", "", "memories&return=1", "Memories")) assertFalse(name, place(name).allowedFor(origin))
    }

    @Test fun everyPageHasOneCardAndAStarOrASearchOpensInTheSkys() {
        val other = ReaderPage(origin, webDestination(origin, Tile(TileKind.DASHBOARD, "other")), "Other")
        val glucose = ReaderPage(origin, webDestination(origin, Tile(TileKind.DASHBOARD, BUILTIN_GLUCOSE)), "Glucose")
        val signIn = ReaderPage(origin, householdSignIn(origin), "Household sign-in")
        val cards = listOf(board, other, glucose, place("memories"), place("sky"), signIn)
        assertEquals(cards.size, cards.map { it.card }.toSet().size)
        assertEquals(cards.size, cards.map { it.document }.toSet().size)
        // The title is not part of it: a dashboard renamed since is the same card.
        assertEquals(board.document, board.copy(title = "Renamed").document)
        for (page in listOf(star("note"), star("another"), place("search"))) assertEquals(place("sky").document, page.document)
        // What Android is told names neither the household nor the dashboard.
        assertTrue(board.document.matches(Regex("rhythm-page:[0-9a-f]{32}")))
        val elsewhere = "https://other.example"
        assertNotEquals(board.document, ReaderPage(elsewhere, webDestination(elsewhere, Tile(TileKind.DASHBOARD, "board")), "").document)
    }

    @Test fun aCardStaysAsItWasLeftUnlessAnotherStarOrASearchIsAskedForInTheSky() {
        assertTrue(board.staysFor(board.copy(title = "Renamed")))
        assertTrue(star("note").staysFor(star("note")))
        assertTrue(star("note").staysFor(place("sky")))
        assertTrue(place("search").staysFor(place("sky")))
        assertFalse(star("note").staysFor(star("another")))
        assertFalse(place("sky").staysFor(star("note")))
        assertFalse(place("sky").staysFor(place("search")))
        assertFalse(board.staysFor(place("sky")))
    }

    @Test fun onlyADashboardsAddressSaysThatThisIsAReturn() {
        assertEquals("${board.url}&return=1", board.returnUrl)
        // The glucose reader opens for its exact address alone, and the other places have no place to go back to.
        val glucose = ReaderPage(origin, webDestination(origin, Tile(TileKind.DASHBOARD, BUILTIN_GLUCOSE)), "Glucose")
        for (page in listOf(glucose, star("note"), place("sky"), place("memories"), ReaderPage(origin, origin, "")))
            assertEquals(page.url, page.returnUrl)
    }

    @Test fun builtinAndEncodedResourceDestinationsCanBeRestored() {
        for (tile in listOf(Tile(TileKind.DASHBOARD, BUILTIN_GLUCOSE), Tile(TileKind.STAR, "source:a/b c?#"))) {
            assertTrue(ReaderPage(origin, webDestination(origin, tile), "").allowedFor(origin))
        }
    }
}
