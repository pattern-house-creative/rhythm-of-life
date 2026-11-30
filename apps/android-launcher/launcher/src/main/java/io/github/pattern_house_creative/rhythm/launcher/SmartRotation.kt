package io.github.pattern_house_creative.rhythm.launcher

import java.time.ZonedDateTime

/** One explicit choice per six-hour period and local date. Stored only with this profile and stack. */
data class SmartRotation(val locked: Boolean = false, val choices: Map<Long, String> = emptyMap()) {
    internal fun select(member: String, now: ZonedDateTime): SmartRotation {
        val period = period(now)
        return copy(choices = recent(period) + (period to member))
    }

    private fun recent(period: Long) = choices.filterKeys { it in (period - 111)..period }

    internal fun evaluate(tile: Tile, now: ZonedDateTime): Pair<Tile, String> {
        val period = period(now)
        val recent = recent(period).filterValues { it in tile.members }
        val cleaned = if (recent == choices) tile else tile.copy(smart = copy(choices = recent))
        if (locked) return cleaned to "Locked on this dashboard."
        if (period in recent) return cleaned to "Keeping your choice for the rest of this time of day."
        val counts = recent.filterKeys { Math.floorMod(it, 4L) == Math.floorMod(period, 4L) }
            .values.groupingBy { it }.eachCount().entries.sortedByDescending { it.value }
        val first = counts.firstOrNull()
        if (first == null || first.value < 3 || first.value * 3 < counts.sumOf { it.value } * 2 ||
            first.value - (counts.getOrNull(1)?.value ?: 0) < 2)
            return cleaned to "Keeping this dashboard until a clear pattern develops."
        val time = listOf("at night", "in the morning", "in the afternoon", "in the evening")[now.hour / 6]
        return cleaned.copy(position = tile.members.indexOf(first.key)) to
            "You chose this dashboard $time on ${first.value} recent days."
    }

    private fun period(now: ZonedDateTime) = now.toLocalDate().toEpochDay() * 4 + now.hour / 6
}
