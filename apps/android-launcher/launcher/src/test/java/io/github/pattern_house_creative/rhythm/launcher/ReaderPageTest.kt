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

    @Test fun builtinAndEncodedResourceDestinationsCanBeRestored() {
        for (tile in listOf(Tile(TileKind.DASHBOARD, BUILTIN_GLUCOSE), Tile(TileKind.STAR, "source:a/b c?#"))) {
            assertTrue(ReaderPage(origin, webDestination(origin, tile), "").allowedFor(origin))
        }
    }
}
