package app.yuyue.design

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class CustomTintTest {
    @Test
    fun resolvesPresetsAndFallbacks() {
        assertEquals("camel", resolveYYTint("camel").id)
        assertEquals("sage", resolveYYTint("sage").id)
        assertEquals("mist", resolveYYTint("mist").id)
        assertEquals("blush", resolveYYTint("blush").id)
        assertEquals("camel", resolveYYTint("winblue").id)
        assertEquals("camel", resolveYYTint("unknown").id)
        assertEquals("camel", resolveYYTint(null).id)

        assertFalse(isCustomTint("camel"))
        assertFalse(isCustomTint("2563EB"))
        assertTrue(isCustomTint("#2563eb"))

        val (presetAttr, presetStyle) = readerTintArgs("sage")
        assertEquals("sage", presetAttr)
        assertNull(presetStyle)
    }

    @Test
    fun resolvesCustomHexAndButtonPalette() {
        val custom = resolveYYTint("#2563eb")
        assertEquals("#2563EB", custom.id)
        assertEquals(tintHexColor("#2563EB"), custom.light.accent)

        val (attr, style) = readerTintArgs("#2563eb")
        assertEquals("custom", attr)
        assertTrue(style?.contains("--yy-tc-accent-l:#2563EB") == true)
        assertTrue(style?.contains("--yy-tc-mk-line-d:") == true)

        val lightBp = yyButtonPalette("#2563EB", dark = false)
        val darkBp = yyButtonPalette("#2563EB", dark = true)
        val camelLightBp = yyButtonPalette("camel", dark = false)
        assertNotEquals(camelLightBp.ink, lightBp.ink)
        assertNotEquals(yyButtonPalette("camel", dark = true).ink, darkBp.ink)
    }
}
