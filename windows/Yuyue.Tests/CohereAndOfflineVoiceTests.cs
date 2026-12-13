using System.Text.Json;
using Xunit;
using Yuyue.Core;
using Yuyue.Reader;
using Yuyue.Speech;

namespace Yuyue.Tests;

public sealed class CohereAndOfflineVoiceTests
{
    [Fact]
    public void ShadowingTextSplitterDistinguishesHanKanaHangulAndLatin()
    {
        Assert.True(ShadowingTextSplitter.ContainsHan("天下真有这样标致的人物"));
        Assert.True(ShadowingTextSplitter.ContainsKana("こんにちは世界"));
        Assert.True(ShadowingTextSplitter.ContainsHangul("안녕하세요 반갑습니다"));

        // Unspaced CJK excludes space-separated Korean Hangul
        Assert.True(ShadowingTextSplitter.ContainsCjk("你好世界"));
        Assert.True(ShadowingTextSplitter.ContainsCjk("こんにちは"));
        Assert.False(ShadowingTextSplitter.ContainsCjk("안녕하세요 반갑습니다"));

        Assert.True(ShadowingTextSplitter.IsUnspacedLanguage("auto", "你好世界"));
        Assert.True(ShadowingTextSplitter.IsUnspacedLanguage("auto", "日本語です"));
        Assert.False(ShadowingTextSplitter.IsUnspacedLanguage("auto", "안녕하세요 반갑습니다"));
        Assert.False(ShadowingTextSplitter.IsUnspacedLanguage("ko", "한국어"));

        Assert.Equal("ja", ShadowingTextSplitter.EffectiveLanguage("auto", "こんにちは世界"));
        Assert.Equal("ko", ShadowingTextSplitter.EffectiveLanguage("auto", "안녕하세요"));
        Assert.Equal("zh", ShadowingTextSplitter.EffectiveLanguage("auto", "天下真有这样标致的人物"));
        Assert.Equal("en", ShadowingTextSplitter.EffectiveLanguage("auto", "Hello world"));
        Assert.Equal("fr", ShadowingTextSplitter.EffectiveLanguage("fr-FR", "你好"));

        Assert.True(ShadowingTextSplitter.IsSingleWord("안녕하세요"));
        Assert.False(ShadowingTextSplitter.IsSingleWord("안녕하세요 반갑습니다"));
        Assert.True(ShadowingTextSplitter.IsSingleWord("书词"));
        Assert.True(ShadowingTextSplitter.IsSingleWord("Hello"));
        Assert.False(ShadowingTextSplitter.IsSingleWord("Hello world"));
    }

    [Fact]
    public void WinRtSpeechTagResolvesMultiLanguageCodes()
    {
        Assert.Equal("ja-JP", WindowsTranscriber.ResolveWinRtSpeechTag("ja"));
        Assert.Equal("ko-KR", WindowsTranscriber.ResolveWinRtSpeechTag("ko"));
        Assert.Equal("fr-FR", WindowsTranscriber.ResolveWinRtSpeechTag("fr"));
        Assert.Equal("de-DE", WindowsTranscriber.ResolveWinRtSpeechTag("de"));
        Assert.Equal("zh-HK", WindowsTranscriber.ResolveWinRtSpeechTag("yue"));
        Assert.Equal("en-GB", WindowsTranscriber.ResolveWinRtSpeechTag("en-GB"));
    }

    [Fact]
    public void WebSearchHostMatchingRejectsSubstringsAndPreservesEmojiGlyph()
    {
        Assert.True(WebSearchUI.HostMatchesDomain("www.bing.com", "bing.com"));
        Assert.True(WebSearchUI.HostMatchesDomain("bing.com", "bing.com"));
        Assert.False(WebSearchUI.HostMatchesDomain("notbing.com", "bing.com"));
        Assert.False(WebSearchUI.HostMatchesDomain("bing.com.evil.org", "bing.com"));

        Assert.True(WebSearchUI.HostMatchesGoogle("www.google.com"));
        Assert.True(WebSearchUI.HostMatchesGoogle("google.co.jp"));
        Assert.False(WebSearchUI.HostMatchesGoogle("notgoogle.evil.com"));

        var emojiEngine = new WebSearchEngine("custom-emoji", "🔍百科", "https://example.com/?q={q}", WebSearchScope.All, true);
        Assert.Equal("🔍", WebSearchUI.StyleFor(emojiEngine, dark: false).Glyph);
    }

    [Fact]
    public void LegacyTranslateSecretsMigrateToDpapiSecretStoreAndClearPrefs()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"yuyue-tr-secret-mig-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var secrets = new SecretStore(dir);
            var prefs = new DevicePrefs
            {
                TranslateApiKeys = new Dictionary<string, string> { ["tencent"] = "ak-legacy-123" },
                TranslateApiSecrets = new Dictionary<string, string> { ["tencent"] = "sk-legacy-456" },
            };

            bool migrated = LibraryService.MigrateLegacyTranslateSecrets(prefs, secrets);
            Assert.True(migrated);
            Assert.Null(prefs.TranslateApiKeys);
            Assert.Null(prefs.TranslateApiSecrets);
            Assert.Equal("ak-legacy-123", secrets.Get(LibraryService.TranslateApiKeySecretKey("tencent")));
            Assert.Equal("sk-legacy-456", secrets.Get(LibraryService.TranslateApiSecretSecretKey("tencent")));

            // Re-serialized prefs JSON must contain zero plaintext keys/secrets
            string prefsJson = JsonSerializer.Serialize(prefs);
            Assert.DoesNotContain("ak-legacy-123", prefsJson);
            Assert.DoesNotContain("sk-legacy-456", prefsJson);

            // Second pass is a no-op
            Assert.False(LibraryService.MigrateLegacyTranslateSecrets(prefs, secrets));

            // Fresh SecretStore instance decrypts migrated credentials
            var reloaded = new SecretStore(dir);
            Assert.Equal("ak-legacy-123", reloaded.Get(LibraryService.TranslateApiKeySecretKey("tencent")));
            Assert.Equal("sk-legacy-456", reloaded.Get(LibraryService.TranslateApiSecretSecretKey("tencent")));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void CohereTierRawSpecAndInstalledBytesAreExact()
    {
        Assert.Equal(CohereListener.FullSpec.FileName, CohereListener.RawSpec(AsrModelTier.Full).FileName);
        Assert.Equal(CohereListener.NanoSpec.FileName, CohereListener.RawSpec(AsrModelTier.Nano).FileName);

        string dir = Path.Combine(Path.GetTempPath(), $"yuyue-cohere-size-{Guid.NewGuid():N}");
        string modelsDir = Path.Combine(dir, "models");
        Directory.CreateDirectory(modelsDir);
        try
        {
            File.WriteAllBytes(Path.Combine(modelsDir, CohereListener.NanoSpec.FileName), new byte[2048]);
            File.WriteAllBytes(Path.Combine(modelsDir, CohereListener.VadFileName), new byte[512]);
            Assert.Equal(2560L, CohereListener.InstalledTotalBytes(dir));
            Assert.True(CohereListener.IsInstalled(dir, AsrModelTier.Nano));
            Assert.False(CohereListener.IsInstalled(dir, AsrModelTier.Full));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
