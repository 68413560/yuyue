package app.yuyue.reader

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import uniffi.yuyue_core.LayoutMode

class SectionPageTest {

    @Test
    fun `generationOfUrl extracts g parameter and rejects about-blank or missing generation`() {
        assertEquals(1, SectionPage.generationOfUrl("https://appassets.androidplatform.net/book/abc/s/0.html?g=1"))
        assertEquals(42, SectionPage.generationOfUrl("https://appassets.androidplatform.net/book/abc/s/3.html?g=42#fn1"))
        assertEquals(7, SectionPage.generationOfUrl("https://appassets.androidplatform.net/book/abc/s/3.html?foo=1&g=7&bar=2#"))
        assertNull(SectionPage.generationOfUrl("about:blank"))
        assertNull(SectionPage.generationOfUrl("https://appassets.androidplatform.net/book/abc/s/0.html"))
        assertNull(SectionPage.generationOfUrl("https://appassets.androidplatform.net/book/abc/s/0.html?g=abc"))
        assertNull(SectionPage.generationOfUrl(null))
        assertNull(SectionPage.generationOfUrl(""))
    }

    @Test
    fun `shouldAcceptMessage prefers posting frame href over lagging WebView url and rejects closed pages`() {
        val gen1 = "https://appassets.androidplatform.net/book/abc/s/3.html?g=1"
        val gen2 = "https://appassets.androidplatform.net/book/abc/s/3.html?g=2"

        // Frame href carries the exact posting document generation even if WebView.url still shows an older load or null.
        assertTrue(SectionPage.shouldAcceptMessage(href = gen2, webViewUrl = gen1, currentGeneration = 2, closed = false))
        assertTrue(SectionPage.shouldAcceptMessage(href = gen2, webViewUrl = null, currentGeneration = 2, closed = false))
        // Stale frame href must still be rejected even if WebView.url already updated.
        assertFalse(SectionPage.shouldAcceptMessage(href = gen1, webViewUrl = gen2, currentGeneration = 2, closed = false))
        // Legacy 1-arg bridge fallback uses webViewUrl.
        assertTrue(SectionPage.shouldAcceptMessage(href = null, webViewUrl = gen2, currentGeneration = 2, closed = false))
        assertFalse(SectionPage.shouldAcceptMessage(href = null, webViewUrl = "about:blank", currentGeneration = 2, closed = false))
        // Closed pages never accept messages.
        assertFalse(SectionPage.shouldAcceptMessage(href = gen2, webViewUrl = gen2, currentGeneration = 2, closed = true))
    }

    @Test
    fun `resolveRecoveryTarget preserves pending target before ready and scrolled sentence after ready`() {
        val pendingSentence = Target.Sentence(84, "top")
        assertEquals(
            pendingSentence,
            SectionPage.resolveRecoveryTarget(
                isReady = false,
                mode = LayoutMode.PAGINATED,
                page = 0,
                scrolledTo = null,
                pendingTarget = pendingSentence,
            ),
        )
        assertEquals(
            Target.Start,
            SectionPage.resolveRecoveryTarget(
                isReady = false,
                mode = LayoutMode.PAGINATED,
                page = 0,
                scrolledTo = null,
                pendingTarget = null,
            ),
        )
        assertEquals(
            Target.Page(5),
            SectionPage.resolveRecoveryTarget(
                isReady = true,
                mode = LayoutMode.PAGINATED,
                page = 5,
                scrolledTo = null,
                pendingTarget = null,
            ),
        )
        assertEquals(
            Target.Sentence(112, "top"),
            SectionPage.resolveRecoveryTarget(
                isReady = true,
                mode = LayoutMode.SCROLLED,
                page = 0,
                scrolledTo = 112,
                pendingTarget = null,
            ),
        )
    }

    @Test
    fun `renderer recovery policy caps consecutive retries`() {
        assertTrue(RendererRecoveryPolicy.shouldRetry(0))
        assertTrue(RendererRecoveryPolicy.shouldRetry(1))
        assertFalse(RendererRecoveryPolicy.shouldRetry(2))
        assertFalse(RendererRecoveryPolicy.shouldRetry(5))
    }

    @Test
    fun `paper texture tile sizing is quantized and bounded regardless of screen size`() {
        assertEquals(2, PaperTextureTiles.quantizeScaleHalf(0.5f))
        assertEquals(4, PaperTextureTiles.quantizeScaleHalf(2.0f))
        assertEquals(6, PaperTextureTiles.quantizeScaleHalf(3.0f))
        assertEquals(6, PaperTextureTiles.quantizeScaleHalf(4.5f))
        assertEquals(4, PaperTextureTiles.quantizeScaleHalf(Float.NaN))
        assertEquals(120, PaperTextureTiles.tilePixelSide(2))
        assertEquals(240, PaperTextureTiles.tilePixelSide(4))
        assertEquals(360, PaperTextureTiles.tilePixelSide(6))
    }
}
