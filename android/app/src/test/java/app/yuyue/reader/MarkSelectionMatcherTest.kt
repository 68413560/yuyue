package app.yuyue.reader

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test
import uniffi.yuyue_core.Mark
import uniffi.yuyue_core.MarkStyle
import uniffi.yuyue_core.TextPoint as CoreTextPoint

class MarkSelectionMatcherTest {
    private fun sampleMark(id: String, sec: UInt, s0: UInt, o0: UInt, s1: UInt, o1: UInt, text: String) = Mark(
        id = id,
        section = sec,
        start = CoreTextPoint(s0, o0),
        end = CoreTextPoint(s1, o1),
        text = text,
        style = MarkStyle.BLUE,
        note = null,
        at = 1L,
        heard = false,
    )

    @Test
    fun findsExactAndOverlappingMarksOnSameSection() {
        val m1 = sampleMark("m1", 0u, 4u, 6u, 4u, 7u, "充")
        val m2 = sampleMark("m2", 0u, 5u, 10u, 5u, 17u, "以便测试翻页与")
        val otherSec = sampleMark("m3", 1u, 4u, 6u, 4u, 7u, "充")
        val marks = listOf(m1, m2, otherSec)

        // Exact re-selection of 1-char mark opens the mark directly.
        val exact = MarkSelectionMatcher.findMatch(marks, 0u, CoreTextPoint(4u, 6u), CoreTextPoint(4u, 7u), "充")
        assertEquals("m1", exact.exactOrContained?.id)
        assertEquals("m1", exact.overlapping?.id)

        // Partial overlap returns overlapping mark without replacing selection.
        val partial = MarkSelectionMatcher.findMatch(marks, 0u, CoreTextPoint(5u, 8u), CoreTextPoint(5u, 14u), "多页，以便测试")
        assertNull(partial.exactOrContained)
        assertEquals("m2", partial.overlapping?.id)

        // Adjacent non-overlapping selection matches nothing.
        val adjacent = MarkSelectionMatcher.findMatch(marks, 0u, CoreTextPoint(4u, 7u), CoreTextPoint(4u, 9u), "文字")
        assertNull(adjacent.exactOrContained)
        assertNull(adjacent.overlapping)
    }
}
