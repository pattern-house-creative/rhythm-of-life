package io.github.pattern_house_creative.rhythm.launcher

import org.junit.Assert.*
import org.junit.Test

// One person per phone (docs/security.md, Signing in; docs/dev/family-accounts.md section 6, Launcher). Fictional people
// and screens only.
class HouseholdSignInTest {
    private val origin = "https://household.example"

    @Test fun openHouseholdSignInShowsTheAppsSignInPageAndStaysTheSignIn() {
        assertEquals("https://household.example/#sign-in", householdSignIn(origin))
        val page = ReaderPage(origin, householdSignIn(origin), "Household sign-in")
        assertTrue(page.signIn)
        assertTrue(page.allowedFor(origin))
        assertFalse(page.allowedFor("https://other.example"))
        // Another household's sign-in page is not this one's.
        assertFalse(ReaderPage(origin, householdSignIn("https://other.example"), "").signIn)
    }

    @Test fun settingsSaysWhoThisPhoneIsSignedInAsAndNobodyOtherwise() {
        assertEquals("Sam", signedInLabel(true, "sam", "Sam", null))
        assertEquals("alex", signedInLabel(true, "alex", " ", null))
        assertEquals("the kitchen screen", signedInLabel(true, null, null, "kitchen"))
        // A person is read before a screen; a malformed id or name is nobody.
        assertEquals("Sam", signedInLabel(true, "sam", "Sam", "kitchen"))
        assertNull(signedInLabel(true, "Sam Example", "Sam", null))
        assertNull(signedInLabel(true, null, null, "Kitchen Screen"))
        assertNull(signedInLabel(true, null, null, null))
        // Signing in off at the household: nothing is said.
        assertNull(signedInLabel(false, "sam", "Sam", null))
        assertEquals(60, signedInLabel(true, "sam", "S".repeat(200), null)!!.length)
    }

    @Test fun signingOutKeepsTheAppsAndForgetsEveryHouseholdTile() {
        val apps = listOf(Tile(TileKind.APP, "example/.Mail"), Tile(TileKind.APP, "example/.Maps"))
        val household = listOf(Tile(TileKind.PREVIEW, "garden"), Tile(TileKind.STAR, "note"),
            Tile(TileKind.DASHBOARD, "chores"), Tile(TileKind.STACK, "week"))
        val before = HomeLayout(listOf(apps[0]) + household + apps[1], dock = apps.take(1))
        val after = before.withoutHousehold()
        assertEquals(apps, after.tiles)
        assertTrue(after.tiles.none { it.kind in householdKinds })
        assertEquals(before.dock, after.dock)
        assertEquals(after, after.withoutHousehold())
    }

    @Test fun theNoticeSaysPlainlyWhenTheHouseholdCouldNotBeTold() {
        assertTrue(signedOutNotice(true).startsWith("Signed out."))
        assertTrue(signedOutNotice(false).contains("Members page"))
    }

    @Test fun signOutReadsWhetherTheHouseholdEndedTheSession() {
        assertTrue(sessionEnded(200, true))
        // The household answered but couldn't end it at the engine: Settings then says what is left.
        assertFalse(sessionEnded(200, false))
        assertFalse(sessionEnded(200, null))
        assertFalse(sessionEnded(200, "true"))
        // Signing in off at the household: there is no session for it to end.
        assertTrue(sessionEnded(404, null))
        // Settings it can't read, a refusal, a server error.
        for (status in listOf(401, 403, 500, 502, 503)) assertFalse(sessionEnded(status, true))
    }

    @Test fun signOutIsOfferedOnlyWhereTheHouseholdOffersSigningIn() {
        assertEquals(HouseholdViewer(true, "Sam"), householdViewer(true, "sam", "Sam", null))
        assertEquals(HouseholdViewer(true, null), householdViewer(true, null, null, null))
        // Off at the household (app.viewers off), or an answer that doesn't say true: no Sign out, nobody named.
        assertEquals(HouseholdViewer(false, null), householdViewer(false, "sam", "Sam", null))
        assertEquals(HouseholdViewer(false, null), householdViewer(null, null, null, null))
        assertEquals(HouseholdViewer(false, null), householdViewer("true", "sam", "Sam", null))
    }
}
