package io.github.pattern_house_creative.rhythm.launcher

import java.time.ZonedDateTime
import org.junit.Assert.*
import org.junit.Test

class StackRotationTest {
    private val stack = Tile(TileKind.STACK, "sample", members = listOf("a", "b", "c"))
    private val clock = ZonedDateTime.parse("2026-06-12T10:42:20+02:00[Europe/Berlin]")

    @Test fun manualSelectionSurvivesUntilTheNextLocalHour() {
        val manual = stack.withRotation(true, clock).cycle(1, clock)
        assertTrue(manual.rotate)
        assertEquals("b", manual.atHour(clock.withMinute(59).withSecond(59)).currentMember)
        val next = manual.atHour(clock.withHour(11).withMinute(0).withSecond(0))
        assertEquals("c", next.currentMember)
        assertEquals(next, next.atHour(clock.withHour(11)))
        assertEquals("a", manual.atHour(clock.plusHours(5)).currentMember)
        val locked = manual.withRotation(false, clock).cycle(-1, clock)
        assertEquals(locked, locked.atHour(clock.plusDays(1)))
        assertEquals(1, stack.copy(rotate = true, position = 1).atHour(clock).position)
    }

    @Test fun repeatedAndSkippedHoursUseActualLocalBoundaries() {
        val first = ZonedDateTime.parse("2026-10-25T02:40+02:00[Europe/Berlin]")
        val chosen = stack.withRotation(true, first).cycle(1, first)
        val second = first.plusHours(1).withMinute(0)
        assertNotEquals(hourStart(first), hourStart(second))
        assertEquals(2, chosen.atHour(second).position)
        val spring = ZonedDateTime.parse("2026-03-29T01:59+01:00[Europe/Berlin]")
        assertEquals(0, chosen.withRotation(true, spring).atHour(spring.plusMinutes(1)).position)
    }
}
