package app.yuyue.reader

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import uniffi.yuyue_core.TranslateProviderKind

class WebSearchAndTranslateTest {

    @Test
    fun translateOrbMappingCoversEveryProviderKind() {
        assertEquals(TranslateOrbSource.MICROSOFT_EDGE, TranslateOrbSource.of(TranslateProviderKind.MICROSOFT_EDGE))
        assertEquals(TranslateOrbSource.GOOGLE_FREE, TranslateOrbSource.of(TranslateProviderKind.GOOGLE_FREE))
        assertEquals(TranslateOrbSource.BILIBILI_TRANSLATE, TranslateOrbSource.of(TranslateProviderKind.BILIBILI_TRANSLATE))
        assertEquals(TranslateOrbSource.MY_MEMORY, TranslateOrbSource.of(TranslateProviderKind.MY_MEMORY))
        assertEquals(TranslateOrbSource.LINGVA, TranslateOrbSource.of(TranslateProviderKind.LINGVA))
        assertEquals(TranslateOrbSource.ZHIPU_FREE, TranslateOrbSource.of(TranslateProviderKind.ZHIPU_FREE))
        assertEquals(TranslateOrbSource.SILICON_FLOW_FREE, TranslateOrbSource.of(TranslateProviderKind.SILICON_FLOW_FREE))
        assertEquals(TranslateOrbSource.XIAOMI_MIMO, TranslateOrbSource.of(TranslateProviderKind.XIAOMI_MIMO))
        assertEquals(TranslateOrbSource.TENCENT_HUNYUAN, TranslateOrbSource.of(TranslateProviderKind.TENCENT_HUNYUAN))
        assertEquals(TranslateOrbSource.TENCENT_TMT, TranslateOrbSource.of(TranslateProviderKind.TENCENT_TMT))
        assertEquals(TranslateOrbSource.VOLCENGINE_MT, TranslateOrbSource.of(TranslateProviderKind.VOLCENGINE_MT))
        assertEquals(TranslateOrbSource.ALIYUN_MT, TranslateOrbSource.of(TranslateProviderKind.ALIYUN_MT))
        assertEquals(TranslateOrbSource.CAIYUN_FANYI, TranslateOrbSource.of(TranslateProviderKind.CAIYUN_FANYI))
        assertEquals(TranslateOrbSource.NIU_TRANS, TranslateOrbSource.of(TranslateProviderKind.NIU_TRANS))
        assertEquals(TranslateOrbSource.YOUDAO_FANYI, TranslateOrbSource.of(TranslateProviderKind.YOUDAO_FANYI))
        assertEquals(TranslateOrbSource.BAIDU_FANYI, TranslateOrbSource.of(TranslateProviderKind.BAIDU_FANYI))
        assertEquals(TranslateOrbSource.DEEPL_FREE, TranslateOrbSource.of(TranslateProviderKind.DEEP_L_FREE))
        assertEquals(TranslateOrbSource.DEEP_LX, TranslateOrbSource.of(TranslateProviderKind.DEEP_LX))
        assertEquals(TranslateOrbSource.OPEN_AI_COMPATIBLE, TranslateOrbSource.of(TranslateProviderKind.OPEN_AI_COMPATIBLE))
        assertEquals(TranslateOrbSource.CUSTOM_HTTP, TranslateOrbSource.of(TranslateProviderKind.CUSTOM_HTTP))
    }

    @Test
    fun neuTtsModelMetadataAndAirTrafficEngineClassificationWork() {
        assertTrue(app.yuyue.speech.NeuTtsModel.supportsLanguage("zh-Hans"))
        assertTrue(app.yuyue.speech.NeuTtsModel.supportsLanguage("en-GB"))
        assertTrue(app.yuyue.speech.NeuTtsModel.supportsLanguage("ja"))
        assertFalse(app.yuyue.speech.NeuTtsModel.supportsLanguage("th"))
        assertEquals("local_neutts", app.yuyue.analytics.AirTraffic.ttsEngineForVoiceId("neutts.mei"))
        assertEquals("local_neutts", app.yuyue.analytics.AirTraffic.normalizeTtsEngine("neutts"))
    }

    @Test
    fun webSearchAndTranslatePrefKeysStayDistinct() {
        val keys = setOf(
            WebSearchPrefs.PLACEMENT,
            WebSearchPrefs.OPEN_MODE,
            WebSearchPrefs.SMART_LANG,
            TranslatePrefs.AI_MODE,
            TranslatePrefs.BILINGUAL_ENGINE,
        )
        assertEquals(5, keys.size)
        assertNotEquals(WebSearchPrefs.PLACEMENT, TranslatePrefs.BILINGUAL_ENGINE)
    }

    @Test
    fun webSearchDefaultPlacementAndGenericFallbackStyle() {
        assertEquals("off", WebSearchPrefs.DEFAULT_PLACEMENT)
        assertEquals("www.bing.com", extractSearchHost("https://www.bing.com/search?q={q}"))
        assertEquals("dict.eudic.net", extractSearchHost("https://dict.eudic.net/dicts/en/%s"))
        assertEquals("www.zdic.net", extractSearchHost("https://www.zdic.net/hans/@"))

        val wiki = uniffi.yuyue_core.WebSearchEngine(
            id = "wiki",
            name = "维基百科",
            urlTemplate = "https://zh.wikipedia.org/w/index.php?search={q}",
            scope = uniffi.yuyue_core.WebSearchScope.ALL,
            enabled = true,
        )
        assertEquals("维", fallbackBrandStyle(wiki).glyph)

        val emojiEngine = uniffi.yuyue_core.WebSearchEngine(
            id = "custom-emoji",
            name = "🔍百科",
            urlTemplate = "https://example.com/?q={q}",
            scope = uniffi.yuyue_core.WebSearchScope.ALL,
            enabled = true,
        )
        assertEquals("🔍", fallbackBrandStyle(emojiEngine).glyph)
    }

    @Test
    fun webViewSchemeGuardAllowsHttpHttpsAndBlocksUnknownSchemes() {
        assertTrue(shouldAllowWebViewNavigation("https://www.bing.com/search?q=book"))
        assertTrue(shouldAllowWebViewNavigation("http://example.com"))
        assertTrue(shouldAllowWebViewNavigation("about:blank"))
        assertFalse(shouldAllowWebViewNavigation("baiduboxapp://search"))
        assertFalse(shouldAllowWebViewNavigation("zhihu://question/123"))
        assertFalse(shouldAllowWebViewNavigation("intent://scan/#Intent;end"))
        assertFalse(shouldAllowWebViewNavigation(null))

        assertTrue(isAllowedWebUrl("https://en.wikipedia.org/wiki/Reading"))
        assertFalse(isAllowedWebUrl("about:blank"))
        assertFalse(isAllowedWebUrl("javascript:alert(1)"))
    }

    @Test
    fun processTextFilterUsesWordBoundariesAndPrioritizesTranslateApps() {
        val own = "app.yuyue"
        // Exclude own package and real TTS/speech components
        assertTrue(isExcludedProcessTextTarget(own, "app.yuyue.MainActivity", own))
        assertTrue(isExcludedProcessTextTarget("com.google.android.tts", "com.google.android.tts.SpeakActivity", own))
        assertTrue(isExcludedProcessTextTarget("com.example.reader", "com.example.reader.TextToSpeechActivity", own))
        assertTrue(isExcludedProcessTextTarget("com.example.speech", "com.example.speech.MainActivity", own))

        // Must NOT false-exclude unrelated words containing short substrings
        assertFalse(isExcludedProcessTextTarget("com.example.settings", "com.example.settings.AssetsActivity", own))
        assertFalse(isExcludedProcessTextTarget("com.google.android.apps.translate", "com.google.android.apps.translate.TranslateActivity", own))
        assertFalse(isExcludedProcessTextTarget("com.deepl.mobiletranslator", "com.deepl.mobiletranslator.MainActivity", own))

        // Translate / dictionary apps sort before generic browsers or notes
        assertEquals(0, translateAppPriority("com.google.android.apps.translate", "TranslateActivity"))
        assertEquals(0, translateAppPriority("com.deepl.mobiletranslator", "MainActivity"))
        assertEquals(0, translateAppPriority("com.eusoft.eudic", "MainActivity"))
        assertEquals(0, translateAppPriority("com.youdao.dict", "DictActivity"))
        assertEquals(1, translateAppPriority("com.android.chrome", "org.chromium.chrome.browser.ChromeTabbedActivity"))
    }
}
