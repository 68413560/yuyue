package app.yuyue.reader

import app.yuyue.me.General
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import uniffi.yuyue_core.LayoutMode

class PagerSettleMathTest {

    @Test
    fun forwardChapterBoundaryResolvesNextSectionEvenWhenSpringUndershoots() {
        // Critically damped spring from page 4 -> 5 stops at ~4.9787f at t=0.32s.
        assertEquals(
            PagerSettleMath.Landing.NextSection,
            PagerSettleMath.resolveLanding(position = 4.9787f, pageCount = 5, hasPrev = true, hasNext = true),
        )
        assertEquals(
            PagerSettleMath.Landing.NextSection,
            PagerSettleMath.resolveLanding(position = 5.0f, pageCount = 5, hasPrev = true, hasNext = true),
        )
    }

    @Test
    fun backwardChapterBoundaryResolvesPreviousSectionEvenWhenSpringUndershoots() {
        assertEquals(
            PagerSettleMath.Landing.PreviousSection,
            PagerSettleMath.resolveLanding(position = -0.9787f, pageCount = 5, hasPrev = true, hasNext = true),
        )
        assertEquals(
            PagerSettleMath.Landing.PreviousSection,
            PagerSettleMath.resolveLanding(position = -1.0f, pageCount = 5, hasPrev = true, hasNext = true),
        )
    }

    @Test
    fun missingNeighboursClampInsideValidPageRange() {
        assertEquals(
            PagerSettleMath.Landing.Page(4),
            PagerSettleMath.resolveLanding(position = 5.0f, pageCount = 5, hasPrev = false, hasNext = false),
        )
        assertEquals(
            PagerSettleMath.Landing.Page(0),
            PagerSettleMath.resolveLanding(position = -1.0f, pageCount = 5, hasPrev = false, hasNext = false),
        )
    }

    @Test
    fun normalPageSettlesStayInsideCurrentSection() {
        assertEquals(
            PagerSettleMath.Landing.Page(2),
            PagerSettleMath.resolveLanding(position = 1.98f, pageCount = 5, hasPrev = true, hasNext = true),
        )
        assertEquals(
            PagerSettleMath.Landing.Page(0),
            PagerSettleMath.resolveLanding(position = 0.02f, pageCount = 1, hasPrev = true, hasNext = true),
        )
    }

    @Test
    fun reopenLastBookDefaultsOnAndOnlyReopensWhenExitedInAvailableBook() {
        assertTrue(General.REOPEN_LAST_DEFAULT)
        assertEquals(
            "book-1",
            General.bookToReopen(reopenLast = General.REOPEN_LAST_DEFAULT, lastBook = "book-1", availableIds = setOf("book-1", "book-2")),
        )
        assertNull(
            General.bookToReopen(reopenLast = true, lastBook = "", availableIds = setOf("book-1")),
        )
        assertNull(
            General.bookToReopen(reopenLast = false, lastBook = "book-1", availableIds = setOf("book-1")),
        )
        assertNull(
            General.bookToReopen(reopenLast = true, lastBook = "deleted-book", availableIds = setOf("book-1")),
        )
    }

    @Test
    fun paginatedModeIgnoresSpuriousChildDisallowInterceptWhenIdle() {
        assertFalse(
            PagerTouchPolicy.shouldYieldHorizontalToWebView(
                hasTextSelection = false,
                isDraggingMark = false,
                actionModeInTouch = false,
                overScrollableTable = false,
            ),
        )
        assertFalse(
            PagerTouchPolicy.shouldAllowChildDisallowIntercept(
                mode = LayoutMode.PAGINATED,
                disallowIntercept = true,
                shouldYieldHorizontal = false,
            ),
        )
        // Releasing disallow-intercept is always allowed.
        assertTrue(
            PagerTouchPolicy.shouldAllowChildDisallowIntercept(
                mode = LayoutMode.PAGINATED,
                disallowIntercept = false,
                shouldYieldHorizontal = false,
            ),
        )
    }

    @Test
    fun paginatedModeYieldsHorizontalTouchForSelectionMarkDragActionModeOrTable() {
        assertTrue(PagerTouchPolicy.shouldYieldHorizontalToWebView(hasTextSelection = true, isDraggingMark = false, actionModeInTouch = false, overScrollableTable = false))
        assertTrue(PagerTouchPolicy.shouldYieldHorizontalToWebView(hasTextSelection = false, isDraggingMark = true, actionModeInTouch = false, overScrollableTable = false))
        assertTrue(PagerTouchPolicy.shouldYieldHorizontalToWebView(hasTextSelection = false, isDraggingMark = false, actionModeInTouch = true, overScrollableTable = false))
        assertTrue(PagerTouchPolicy.shouldYieldHorizontalToWebView(hasTextSelection = false, isDraggingMark = false, actionModeInTouch = false, overScrollableTable = true))
        assertTrue(
            PagerTouchPolicy.shouldAllowChildDisallowIntercept(
                mode = LayoutMode.PAGINATED,
                disallowIntercept = true,
                shouldYieldHorizontal = true,
            ),
        )
    }

    @Test
    fun scrolledModeAlwaysAllowsChildDisallowIntercept() {
        assertTrue(
            PagerTouchPolicy.shouldAllowChildDisallowIntercept(
                mode = LayoutMode.SCROLLED,
                disallowIntercept = true,
                shouldYieldHorizontal = false,
            ),
        )
    }

    @Test
    fun resumeReconcilesStaleSelectionAndMarkDragFlags() {
        assertEquals(
            PagerTouchPolicy.ReconciledFlags(keepTextSelection = false, keepMarkDrag = false),
            PagerTouchPolicy.reconcileWebViewFlags(hasActiveSelection = false, isDraggingMark = false),
        )
        assertEquals(
            PagerTouchPolicy.ReconciledFlags(keepTextSelection = true, keepMarkDrag = false),
            PagerTouchPolicy.reconcileWebViewFlags(hasActiveSelection = true, isDraggingMark = false),
        )
        assertEquals(
            PagerTouchPolicy.ReconciledFlags(keepTextSelection = false, keepMarkDrag = true),
            PagerTouchPolicy.reconcileWebViewFlags(hasActiveSelection = false, isDraggingMark = true),
        )
    }

    @Test
    fun cancelPositionClampsNonFiniteAndOutOfRangeValues() {
        assertEquals(2f, PagerTouchPolicy.resolveCancelPosition(startPosition = 2.0f, currentPage = 0, pageCount = 5))
        assertEquals(3f, PagerTouchPolicy.resolveCancelPosition(startPosition = Float.NaN, currentPage = 3, pageCount = 5))
        assertEquals(4f, PagerTouchPolicy.resolveCancelPosition(startPosition = Float.POSITIVE_INFINITY, currentPage = 9, pageCount = 5))
        assertEquals(0f, PagerTouchPolicy.resolveCancelPosition(startPosition = -2f, currentPage = 1, pageCount = 5))
    }
}
