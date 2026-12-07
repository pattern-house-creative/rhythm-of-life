package io.github.pattern_house_creative.rhythm.launcher

/*
 * Signing in to the household (docs/security.md, Signing in): one person per phone. Settings > Household opens the
 * household's sign-in page in the reader, says who this phone is signed in as, and signs out: the household ends the
 * session first, then the phone forgets its cookies, web storage, the WebViews' cache, Home's previews and pinned
 * stars, and an unsent quick capture. Its apps stay on Home.
 */

/** The household's sign-in page: the app opens its sign-in form at this address (app/src/main.tsx). */
internal fun householdSignIn(origin: String) = "$origin/#sign-in"

private val PERSON_ID = Regex("[a-z][a-z0-9-]{0,31}")
private val SCREEN_NAME = Regex("[a-z0-9][a-z0-9-]{0,23}")

/**
 * Who the household's GET /api/viewer says this phone is signed in as, in words for Settings: a person's name, a shared
 * screen's, or null for nobody (the household view) or a household that does not offer signing in.
 */
internal fun signedInLabel(available: Boolean, personId: String?, personName: String?, screen: String?): String? = when {
    !available -> null
    personId != null && PERSON_ID.matches(personId) -> personName?.trim()?.takeIf { it.isNotEmpty() }?.take(60) ?: personId
    screen != null && SCREEN_NAME.matches(screen) -> "the $screen screen"
    else -> null
}

/**
 * What the household's GET /api/viewer said: whether it offers signing in (Settings shows Open household sign-in and
 * Sign out only then), and who this phone is signed in as, in words ([signedInLabel]).
 */
internal data class HouseholdViewer(val offered: Boolean, val label: String?)

internal fun householdViewer(available: Any?, personId: String?, personName: String?, screen: String?): HouseholdViewer {
    val offered = available == true
    return HouseholdViewer(offered, signedInLabel(offered, personId, personName, screen))
}

/**
 * Whether the household ended this phone's session, from its answer to POST /api/viewer {op: "end"}: a 200 whose ended
 * is true, or a 404 (it offers no signing in, so it holds no session to end). Anything else, an unreachable household
 * included, is false: the phone signs out all the same and Settings says what is left ([signedOutNotice]).
 */
internal fun sessionEnded(status: Int, ended: Any?): Boolean = when (status) {
    200 -> ended == true
    404 -> true
    else -> false
}

/** What Home keeps when this phone signs out or changes household: its apps and their folders, never a household tile. */
internal fun HomeLayout.withoutHousehold(): HomeLayout =
    tiles.filter { it.kind in householdKinds }.fold(this) { kept, tile -> kept.removeHome(tile.key) }

/** What Settings says once this phone signed out: plainly, and what is left when the household couldn't be told. */
internal fun signedOutNotice(endedThere: Boolean): String =
    if (endedThere) "Signed out. Home keeps your apps; the household's previews and stars are gone from this phone."
    else "Signed out on this phone. The household couldn't be reached to end the session there: a Family admin can sign " +
        "it out on the Members page."
