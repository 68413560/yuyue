package app.yuyue.design

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class PredictiveBackMathTest {

    @Test
    fun zeroProgressProducesIdentityWithZeroOverdraw() {
        val tx = PredictiveBackMath.evaluate(
            progress = 0f,
            swipeFromRight = false,
            widthPx = 1080f,
            density = 3f,
            style = PredictiveBackStyle.ReaderCard,
        )
        assertEquals(1f, tx.scale, 1e-6f)
        assertEquals(0f, tx.translationXPx, 1e-6f)
        assertEquals(0f, tx.cornerDp, 1e-6f)
        assertEquals(0f, tx.shadowDp, 1e-6f)
        assertEquals(0f, tx.scrimAlpha, 1e-6f)
        assertEquals(0f, tx.borderAlpha, 1e-6f)
    }

    @Test
    fun readerCardMatchesPrototypeD3ScaleCornersAndScrim() {
        val fullLeft = PredictiveBackMath.evaluate(
            progress = 1f,
            swipeFromRight = false,
            widthPx = 1080f,
            density = 3f,
            style = PredictiveBackStyle.ReaderCard,
        )
        assertEquals(0.88f, fullLeft.scale, 1e-5f)
        assertEquals(32f, fullLeft.cornerDp, 1e-5f)
        assertEquals(18f, fullLeft.shadowDp, 1e-5f)
        assertEquals(0.22f, fullLeft.scrimAlpha, 1e-5f)
        assertEquals(0.08f, fullLeft.borderAlpha, 1e-5f)
        assertTrue(fullLeft.translationXPx > 0f)

        val fullRight = PredictiveBackMath.evaluate(
            progress = 1f,
            swipeFromRight = true,
            widthPx = 1080f,
            density = 3f,
            style = PredictiveBackStyle.ReaderCard,
        )
        assertEquals(-fullLeft.translationXPx, fullRight.translationXPx, 1e-5f)
        assertEquals(fullLeft.scale, fullRight.scale, 1e-5f)
    }

    @Test
    fun progressIsClampedAndMonotonicAcrossHalfwayDrag() {
        val mid = PredictiveBackMath.evaluate(
            progress = 0.5f,
            swipeFromRight = false,
            widthPx = 1080f,
            density = 3f,
            style = PredictiveBackStyle.ReaderCard,
        )
        assertEquals(0.94f, mid.scale, 1e-5f)
        assertEquals(16f, mid.cornerDp, 1e-5f)
        assertEquals(0.11f, mid.scrimAlpha, 1e-5f)

        val over = PredictiveBackMath.evaluate(
            progress = 1.8f,
            swipeFromRight = false,
            widthPx = 1080f,
            density = 3f,
            style = PredictiveBackStyle.ReaderCard,
        )
        assertEquals(0.88f, over.scale, 1e-5f)
        assertEquals(32f, over.cornerDp, 1e-5f)

        val under = PredictiveBackMath.evaluate(
            progress = -0.3f,
            swipeFromRight = true,
            widthPx = 1080f,
            density = 3f,
            style = PredictiveBackStyle.SubPage,
        )
        assertEquals(1f, under.scale, 1e-6f)
        assertEquals(0f, under.scrimAlpha, 1e-6f)
    }

    @Test
    fun subPageStyleSlidesFurtherWithGentlerShrink() {
        val sub = PredictiveBackMath.evaluate(
            progress = 1f,
            swipeFromRight = false,
            widthPx = 1000f,
            density = 3f,
            style = PredictiveBackStyle.SubPage,
        )
        val card = PredictiveBackMath.evaluate(
            progress = 1f,
            swipeFromRight = false,
            widthPx = 1000f,
            density = 3f,
            style = PredictiveBackStyle.ReaderCard,
        )
        assertEquals(0.94f, sub.scale, 1e-5f)
        assertEquals(220f, sub.translationXPx, 1e-5f)
        assertTrue(sub.translationXPx > card.translationXPx)
        assertTrue(card.scale < sub.scale)
    }
}
