package io.github.pattern_house_creative.rhythm.launcher

import java.time.ZonedDateTime
import org.junit.Assert.*
import org.junit.Test

class SmartRotationTest {
    private val morning = ZonedDateTime.of(2020, 1, 1, 8, 0, 0, 0, java.time.ZoneOffset.UTC)
    private val stack = Tile(TileKind.STACK, "stack", members = listOf("a", "b", "c"))
    private fun choices(vararg positions: Int): Tile {
        var tile = stack.withSmartRotation(true)
        positions.forEachIndexed { day, position ->
            tile = tile.cycle(position - tile.position, morning.plusDays(day.toLong()))
        }
        return tile
    }

    @Test fun needsThreeDistinctDaysAndAnUnambiguousPreference() {
        for (tile in listOf(choices(1, 1), choices(1, 1, 2, 2), choices(1, 1, 1, 2, 2))) {
            assertEquals(0, tile.copy(position = 0).forContext(morning.plusDays(7)).position)
        }
        val trained = choices(1, 1, 1).copy(position = 0)
        assertEquals(1, trained.forContext(morning.plusDays(3)).position)
        assertEquals(0, trained.forContext(morning.plusDays(3).plusHours(6)).position)
        assertEquals(0, trained.forContext(morning.plusDays(35)).position)
        assertTrue(trained.forContext(morning.plusDays(35)).smart!!.choices.isEmpty())
    }

    @Test fun manualChoiceAndLockSurviveFurtherEvaluations() {
        val tile = choices(1, 1, 1).cycle(-1, morning.plusDays(3))
        assertEquals(0, tile.forContext(morning.plusDays(3).plusHours(2)).position)
        val locked = tile.copy(smart = tile.smart!!.copy(locked = true))
        assertEquals(0, locked.forContext(morning.plusDays(4)).position)
        assertEquals(1, tile.forContext(morning.plusDays(4)).position)
        val repeated = choices(1).cycle(1, morning.plusMinutes(1)).cycle(-1, morning.plusMinutes(2))
        assertEquals(1, repeated.smart!!.choices.size)
    }

    @Test fun modesAreExclusiveAndMemberIdentitySurvivesReordering() {
        val trained = choices(1, 1, 1)
        assertEquals(2, trained.copy(members = listOf("a", "c", "b")).forContext(morning.plusDays(3)).position)
        assertTrue(trained.copy(members = listOf("a", "c")).forContext(morning.plusDays(3)).smart!!.choices.isEmpty())
        assertNull(trained.withRotation(true, morning).smart)
        assertFalse(stack.withRotation(true, morning).withSmartRotation(true).rotate)
        assertNull(trained.withSmartRotation(false).smart)
        assertNull(stack.cycle(1, morning).smart)
    }
}
