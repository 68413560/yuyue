package app.yuyue.speech

import app.yuyue.reader.DoNotDisturb
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class PlaybackNotificationTest {

    @Test
    fun headerTitleCombinesBookAndChapterLikePrototypeD2() {
        assertEquals(
            "背影 · 第一章",
            PlaybackNotificationFormatter.formatHeaderTitle("背影", "第一章"),
        )
        assertEquals(
            "背影",
            PlaybackNotificationFormatter.formatHeaderTitle("背影", null),
        )
        assertEquals(
            "背影",
            PlaybackNotificationFormatter.formatHeaderTitle("背影", "   "),
        )
        // Avoid "背影 · 背影" when single-chapter title repeats the book title.
        assertEquals(
            "背影",
            PlaybackNotificationFormatter.formatHeaderTitle("背影", "背影"),
        )
        assertEquals(
            "第一章",
            PlaybackNotificationFormatter.formatHeaderTitle("  ", "第一章"),
        )
    }

    @Test
    fun subtitlePrefersCurrentSpokenSentenceOverAuthorAndFallback() {
        assertEquals(
            "那年冬天，祖母死了，父亲的差使也交卸了，正是祸不单行的日子。",
            PlaybackNotificationFormatter.formatSubtitle(
                line = "  那年冬天，祖母死了，父亲的差使也交卸了，正是祸不单行的日子。 ",
                author = "朱自清",
                fallback = "背影",
            ),
        )
        assertEquals(
            "The quick brown fox jumps over.",
            PlaybackNotificationFormatter.formatSubtitle(
                line = "The quick\n  brown\tfox jumps over.",
                author = "Author",
                fallback = "Book",
            ),
        )
        assertEquals(
            "朱自清",
            PlaybackNotificationFormatter.formatSubtitle(
                line = "   ",
                author = "朱自清",
                fallback = "背影",
            ),
        )
        assertEquals(
            "背影",
            PlaybackNotificationFormatter.formatSubtitle(
                line = null,
                author = "",
                fallback = "背影",
            ),
        )
    }

    @Test
    fun chapterTimelineProducesSeekableDurationAndClampedPosition() {
        val timeline = PlaybackNotificationFormatter.computeChapterTimeline(
            sectionDurationSec = 180.0,
            elapsedSec = 61.2,
            sentenceIndex = 2,
            sentenceCount = 24,
        )
        assertEquals(180_000L, timeline.durationMs)
        assertEquals(61_200L, timeline.positionMs)

        // Position is clamped within [0, duration].
        val clamped = PlaybackNotificationFormatter.computeChapterTimeline(
            sectionDurationSec = 12.0,
            elapsedSec = 99.0,
            sentenceIndex = 5,
            sentenceCount = 6,
        )
        assertEquals(12_000L, clamped.durationMs)
        assertEquals(12_000L, clamped.positionMs)

        // Falls back to sentence-based duration when section units are missing (e.g. PDF scripts).
        val fallback = PlaybackNotificationFormatter.computeChapterTimeline(
            sectionDurationSec = 0.0,
            elapsedSec = 0.0,
            sentenceIndex = 3,
            sentenceCount = 10,
        )
        assertEquals(100_000L, fallback.durationMs)
        assertEquals(30_000L, fallback.positionMs)

        val empty = PlaybackNotificationFormatter.computeChapterTimeline(
            sectionDurationSec = 0.0,
            elapsedSec = 0.0,
            sentenceIndex = 0,
            sentenceCount = 0,
        )
        assertEquals(0L, empty.durationMs)
        assertEquals(0L, empty.positionMs)
    }

    @Test
    fun sentenceIndexForProgressMapsScrubFractionByCharPrefix() {
        // Three sentences of lengths 10, 20, 10 -> total 40 chars.
        val prefixes = intArrayOf(0, 10, 30, 40)
        assertEquals(0, PlaybackNotificationFormatter.sentenceIndexForProgress(prefixes, 0.0))
        assertEquals(0, PlaybackNotificationFormatter.sentenceIndexForProgress(prefixes, 0.24))
        assertEquals(1, PlaybackNotificationFormatter.sentenceIndexForProgress(prefixes, 0.25))
        assertEquals(1, PlaybackNotificationFormatter.sentenceIndexForProgress(prefixes, 0.50))
        assertEquals(2, PlaybackNotificationFormatter.sentenceIndexForProgress(prefixes, 0.75))
        assertEquals(2, PlaybackNotificationFormatter.sentenceIndexForProgress(prefixes, 1.0))

        // Empty chapter returns null.
        assertNull(PlaybackNotificationFormatter.sentenceIndexForProgress(intArrayOf(0), 0.5))
    }

    @Test
    fun doNotDisturbRuleOnlyEnablesDuringForegroundImmersiveReading() {
        assertTrue(DoNotDisturb.shouldEnable(immersive = true, quiet = true, foreground = true))
        assertFalse(DoNotDisturb.shouldEnable(immersive = false, quiet = true, foreground = true))
        assertFalse(DoNotDisturb.shouldEnable(immersive = true, quiet = false, foreground = true))
        assertFalse(DoNotDisturb.shouldEnable(immersive = true, quiet = true, foreground = false))
    }
}
