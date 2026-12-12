using System.Text.Json.Nodes;
using Xunit;
using Yuyue.Core;
using Yuyue.UI.Shell;

namespace Yuyue.Tests;

public sealed class DesktopCaptionTests
{
    [Fact]
    public void All17CaptionStylesHaveUniqueJsKeys()
    {
        Assert.Equal(17, DesktopCaptionService.AllStyles.Count);
        Assert.Equal(17, DesktopCaptionService.AllStyles.Select(s => s.JsKey).Distinct().Count());
        Assert.True(DesktopCaptionService.GetStyleMeta(CaptionStyleId.Margin).IsVertical);
        Assert.False(DesktopCaptionService.GetStyleMeta(CaptionStyleId.Classic).IsVertical);
    }

    [Fact]
    public void CoreCaptionSettingsTokensClampAndSpeakerColorRoundTrip()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"yuyue-caption-win-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            using var core = YuyueCore.Open(dir, "WinTest", "windows");
            var def = YuyueCoreMethods.CaptionDefaultSettings();
            Assert.Equal(def, core.CaptionSettings());

            var updated = def with
            {
                Enabled = true,
                Style = CaptionStyleId.Prism,
                FontId = "serif",
                FontSize = 34,
            };
            core.SetCaptionSettings(updated);
            var loaded = core.CaptionSettings();
            Assert.True(loaded.Enabled);
            Assert.Equal(CaptionStyleId.Prism, loaded.Style);
            Assert.Equal("serif", loaded.FontId);
            Assert.Equal((ushort)34, loaded.FontSize);

            const string sentence = "天下真有这样标致的人物，我今儿才算见了！";
            var spans = YuyueCoreMethods.CaptionTokenTimings(sentence);
            Assert.Equal(sentence, string.Concat(spans.Select(s => s.Text)));
            Assert.Equal(0.0, spans[0].StartRatio, 6);
            Assert.Equal(1.0, spans[^1].EndRatio, 6);

            var frame = YuyueCoreMethods.CaptionClampFrame(0.502, 0.782, 640, 140, 1920, 1080, 0, 48, true);
            Assert.True(frame.SnappedX);
            Assert.True(frame.SnappedY);

            string c1 = YuyueCoreMethods.CaptionSpeakerColorHex("王熙凤");
            string c2 = YuyueCoreMethods.CaptionSpeakerColorHex("王熙凤");
            Assert.Equal(c1, c2);
            Assert.StartsWith("#", c1);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void CaptionSettingsWidthFontSizeAndOpacityClampToBounds()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"yuyue-caption-bounds-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            using var core = YuyueCore.Open(dir, "WinBoundsTest", "windows");
            var def = YuyueCoreMethods.CaptionDefaultSettings();

            core.SetCaptionSettings(def with
            {
                WidthPx = 200,
                FontSize = 6,
                UnreadOpacity = 3,
                StyleParamsJson = """{"outline":true,"cloud":1,"eyebrow":true}""",
            });
            var low = core.CaptionSettings();
            Assert.Equal((ushort)556, low.WidthPx);
            Assert.Equal((ushort)14, low.FontSize);
            Assert.Equal((byte)15, low.UnreadOpacity);
            Assert.DoesNotContain("outline", low.StyleParamsJson);
            Assert.DoesNotContain("cloud", low.StyleParamsJson);
            Assert.Contains("eyebrow", low.StyleParamsJson);

            core.SetCaptionSettings(def with
            {
                WidthPx = 1280,
                FontSize = 99,
                UnreadOpacity = 99,
            });
            var high = core.CaptionSettings();
            Assert.Equal((ushort)860, high.WidthPx);
            Assert.Equal((ushort)56, high.FontSize);
            Assert.Equal((byte)88, high.UnreadOpacity);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SafeFirstTextElementHandlesEmojiAndSurrogatePairs()
    {
        Assert.Equal("🦊", DesktopCaptionService.SafeFirstTextElement("🦊狐狸"));
        Assert.Equal("王", DesktopCaptionService.SafeFirstTextElement("王熙凤"));
        Assert.Equal("", DesktopCaptionService.SafeFirstTextElement("   "));
        Assert.Equal("📚红", DesktopCaptionService.SafeFirstTextElements("📚红楼梦", 2));
    }

    [Fact]
    public void BridgeJsonOmitsRetiredV1KeysAndIncludesLocalizedLabels()
    {
        var svc = DesktopCaptionService.Shared;
        var emojiLine = new CaptionLiveLine(
            Source: CaptionSourceKind.Book,
            BookId: "b1",
            BookTitle: "The Little Prince",
            ChapterTitle: "Ch. XXI",
            Text: "It is only with the heart that one can see rightly.",
            Translation: "只有用心才能看得清。",
            Speaker: "🦊Fox");

        string json = svc.BuildBridgeJson(
            lightBg: true,
            lit: false,
            previewMode: true,
            overrideLine: emojiLine);

        var root = JsonNode.Parse(json) as JsonObject;
        Assert.NotNull(root);
        Assert.Null(root!["cardHosted"]);

        var cfg = root["config"] as JsonObject;
        Assert.NotNull(cfg);
        Assert.Null(cfg!["autoContrast"]);
        Assert.Null(cfg["widthPx"]);

        var labels = root["labels"] as JsonObject;
        Assert.NotNull(labels);
        Assert.False(string.IsNullOrEmpty(labels!["prismPeek"]?.GetValue<string>()));
        Assert.False(string.IsNullOrEmpty(labels["prismBilingual"]?.GetValue<string>()));
        Assert.False(string.IsNullOrEmpty(labels["nextLine"]?.GetValue<string>()));
        Assert.False(string.IsNullOrEmpty(labels["reading"]?.GetValue<string>()));
        Assert.False(string.IsNullOrEmpty(labels["prevLine"]?.GetValue<string>()));
        Assert.False(string.IsNullOrEmpty(labels["brand"]?.GetValue<string>()));

        var line = root["line"] as JsonObject;
        Assert.NotNull(line);
        Assert.Equal("🦊", line!["speakerAvatar"]?.GetValue<string>());
    }
}
