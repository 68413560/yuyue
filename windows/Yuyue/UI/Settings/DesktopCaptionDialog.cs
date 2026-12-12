using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.UI;
using Yuyue.Core;
using Yuyue.Design;
using Yuyue.Reader;
using Yuyue.UI.Shell;

namespace Yuyue.UI.Settings;

/// <summary>
/// Windows 11 Desktop Book-Lyrics Studio Dialog (素宣 · 松烟 palette, zero warm-paper yellow).
/// Provides live 60fps <see cref="WebView2"/> <c>样张</c> preview, all 17 styles, native font choices,
/// typography/trigger/sub-line/double-click/source/pass-through controls, and 4 curated literary presets.
/// </summary>
internal static class DesktopCaptionDialog
{
    public static async Task ShowAsync(XamlRoot xamlRoot, LibraryService library, bool dark)
    {
        var service = DesktopCaptionService.Shared;
        var p = ThemeHelper.Palette(dark);
        bool lightPreview = !dark;
        bool dialogClosed = false;
        bool syncing = false;

        var previewWeb = new WebView2
        {
            Height = 140,
            DefaultBackgroundColor = Colors.Transparent,
        };
        bool previewReady = false;

        async Task RefreshPreviewAsync()
        {
            if (!previewReady || dialogClosed) return;
            string json = service.BuildBridgeJson(
                lightBg: lightPreview,
                lit: false,
                previewMode: true,
                overridePlaying: true);
            try
            {
                await previewWeb.CoreWebView2.ExecuteScriptAsync(
                    $"window.yyCaption&&window.yyCaption.updateState({json});window.yyCaption&&window.yyCaption.setDemo(true);");
            }
            catch { }
        }

        Color PreviewCardBg(bool light) =>
            light ? Colors.White : Color.FromArgb(255, 22, 23, 26);

        var root = new StackPanel { Spacing = 14, Width = 580 };

        // Live 样张 container matching DesktopCaptionWindow card palette
        var previewFrame = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(10),
            BorderThickness = new Thickness(1),
            BorderBrush = ThemeHelper.Brush(p.Line),
            Background = new SolidColorBrush(PreviewCardBg(lightPreview)),
            Child = previewWeb,
        };
        root.Children.Add(previewFrame);

        var previewActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var toggleBgBtn = new Button
        {
            Style = (Style)Application.Current.Resources["YYFluentButtonStyle"],
            Content = L10n.T(lightPreview ? "浅色卡片" : "深色卡片"),
        };
        toggleBgBtn.Click += (_, _) =>
        {
            lightPreview = !lightPreview;
            toggleBgBtn.Content = L10n.T(lightPreview ? "浅色卡片" : "深色卡片");
            previewFrame.Background = new SolidColorBrush(PreviewCardBg(lightPreview));
            _ = RefreshPreviewAsync();
        };
        var floatBtn = new Button
        {
            Style = (Style)Application.Current.Resources["YYFluentButtonStyle"],
            Content = L10n.T("显示 / 隐藏桌面浮窗"),
        };
        floatBtn.Click += (_, _) => App.CurrentApp.ToggleDesktopCaption();
        var resetBtn = new Button
        {
            Style = (Style)Application.Current.Resources["YYFluentButtonStyle"],
            Content = L10n.T("恢复本样式默认参数"),
        };
        previewActions.Children.Add(toggleBgBtn);
        previewActions.Children.Add(floatBtn);
        previewActions.Children.Add(resetBtn);
        root.Children.Add(previewActions);

        // Section 1: all styles in one 4-column grid (shared with the quick sheet)
        root.Children.Add(SectionLabel(L10n.T("样式"), p));
        var styleHost = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        Action syncControls = () => { };
        void RebuildStyleGrid()
        {
            styleHost.Content = CaptionStylePicker.Build(dark, columns: 4, () =>
            {
                RebuildStyleGrid();
                syncControls();
                _ = RefreshPreviewAsync();
            });
            // 竖排 needs a taller sample; the canvas relays out at the new size.
            previewWeb.Height = DesktopCaptionService.GetStyleMeta(service.Settings.Style).IsVertical ? 210 : 140;
        }
        RebuildStyleGrid();
        root.Children.Add(styleHost);

        // Section 2: Typography & Layout
        root.Children.Add(SectionLabel(L10n.T("字形与排版"), p));
        var fontButtons = new List<(string Id, Button Btn)>();
        var fontRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var (fid, fname) in new[] { ("system", "系统"), ("serif", "宋体"), ("kai", "楷体"), ("wenkai", "霞鹜文楷") })
        {
            var fidCap = fid;
            var btn = new Button
            {
                Style = (Style)Application.Current.Resources["YYFluentButtonStyle"],
                Content = L10n.T(fname),
            };
            btn.Click += (_, _) =>
            {
                service.UpdateSettings(s => s with { FontId = fidCap });
                syncControls();
                _ = RefreshPreviewAsync();
            };
            fontButtons.Add((fidCap, btn));
            fontRow.Children.Add(btn);
        }
        root.Children.Add(fontRow);

        var sizeSlider = new Slider { Minimum = 14, Maximum = 56, Value = service.Settings.FontSize, Header = L10n.T("字号 (px)") };
        sizeSlider.ValueChanged += (_, e) =>
        {
            if (syncing) return;
            service.UpdateSettings(s => s with { FontSize = (ushort)Math.Clamp((int)Math.Round(e.NewValue), 14, 56) });
            _ = RefreshPreviewAsync();
        };
        root.Children.Add(sizeSlider);

        var widthSlider = new Slider { Minimum = 556, Maximum = 860, StepFrequency = 10, Value = Math.Clamp(service.Settings.WidthPx, 556, 860), Header = L10n.T("书词宽度 (px)") };
        widthSlider.ValueChanged += (_, e) =>
        {
            if (syncing) return;
            service.UpdateSettings(s => s with { WidthPx = (ushort)Math.Clamp((int)Math.Round(e.NewValue), 556, 860) });
            _ = RefreshPreviewAsync();
        };
        root.Children.Add(widthSlider);

        var unreadSlider = new Slider { Minimum = 15, Maximum = 88, Value = Math.Clamp(service.Settings.UnreadOpacity, 15, 88), Header = L10n.T("未读字不透明度 (%)") };
        unreadSlider.ValueChanged += (_, e) =>
        {
            if (syncing) return;
            service.UpdateSettings(s => s with { UnreadOpacity = (byte)Math.Clamp((int)Math.Round(e.NewValue), 15, 88) });
            _ = RefreshPreviewAsync();
        };
        root.Children.Add(unreadSlider);

        var subRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        var dualRowCb = new CheckBox { Content = L10n.T("双行显示（译文 / 下句）"), IsChecked = service.Settings.Rows >= 2, VerticalAlignment = VerticalAlignment.Center };
        dualRowCb.Checked += (_, _) => { if (syncing) return; service.UpdateSettings(s => s with { Rows = 2 }); _ = RefreshPreviewAsync(); };
        dualRowCb.Unchecked += (_, _) => { if (syncing) return; service.UpdateSettings(s => s with { Rows = 1 }); _ = RefreshPreviewAsync(); };

        (CaptionSubMode Mode, string Label)[] subModeOptions =
        [
            (CaptionSubMode.Auto, "自动（外文译文 / 中文下句）"),
            (CaptionSubMode.Translation, "优先显示译文"),
            (CaptionSubMode.NextLine, "始终预告下一句"),
            (CaptionSubMode.Meta, "显示书名与章节"),
        ];
        var subModeCombo = new ComboBox { Header = L10n.T("副行内容"), MinWidth = 220 };
        foreach (var (_, lbl) in subModeOptions) subModeCombo.Items.Add(L10n.T(lbl));
        subModeCombo.SelectionChanged += (_, _) =>
        {
            if (syncing || subModeCombo.SelectedIndex < 0 || subModeCombo.SelectedIndex >= subModeOptions.Length) return;
            var picked = subModeOptions[subModeCombo.SelectedIndex].Mode;
            service.UpdateSettings(s => s with { SubMode = picked });
            _ = RefreshPreviewAsync();
        };
        subRow.Children.Add(dualRowCb);
        subRow.Children.Add(subModeCombo);
        root.Children.Add(subRow);

        // Section 3: Companion, Trigger & Pass-Through
        root.Children.Add(SectionLabel(L10n.T("伴听与穿透"), p));
        var triggerAndClickRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };

        (CaptionTriggerMode Mode, string Label)[] triggerOptions =
        [
            (CaptionTriggerMode.WhenReaderBackground, "离开书页时自动浮现"),
            (CaptionTriggerMode.AlwaysWhilePlaying, "播放时始终显示"),
            (CaptionTriggerMode.ManualOnly, "仅手动开关显示"),
        ];
        var triggerCombo = new ComboBox { Header = L10n.T("触发时机"), MinWidth = 220 };
        foreach (var (_, lbl) in triggerOptions) triggerCombo.Items.Add(L10n.T(lbl));
        triggerCombo.SelectionChanged += (_, _) =>
        {
            if (syncing || triggerCombo.SelectedIndex < 0 || triggerCombo.SelectedIndex >= triggerOptions.Length) return;
            var picked = triggerOptions[triggerCombo.SelectedIndex].Mode;
            service.UpdateSettings(s => s with { TriggerMode = picked });
        };

        (CaptionDoubleClickAction Action, string Label)[] dblClickOptions =
        [
            (CaptionDoubleClickAction.JumpToBook, "回到原书当前句"),
            (CaptionDoubleClickAction.MarkHeard, "金句划线收藏"),
            (CaptionDoubleClickAction.PlayPause, "播放 / 暂停"),
        ];
        var dblClickCombo = new ComboBox { Header = L10n.T("双击书词动作"), MinWidth = 200 };
        foreach (var (_, lbl) in dblClickOptions) dblClickCombo.Items.Add(L10n.T(lbl));
        dblClickCombo.SelectionChanged += (_, _) =>
        {
            if (syncing || dblClickCombo.SelectedIndex < 0 || dblClickCombo.SelectedIndex >= dblClickOptions.Length) return;
            var picked = dblClickOptions[dblClickCombo.SelectedIndex].Action;
            service.UpdateSettings(s => s with { DoubleClick = picked });
        };

        triggerAndClickRow.Children.Add(triggerCombo);
        triggerAndClickRow.Children.Add(dblClickCombo);
        root.Children.Add(triggerAndClickRow);

        var behRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        var pauseHideCb = new CheckBox { Content = L10n.T("暂停 8 秒自动淡隐"), IsChecked = service.Settings.HideOnPause };
        pauseHideCb.Checked += (_, _) => { if (!syncing) service.UpdateSettings(s => s with { HideOnPause = true }); };
        pauseHideCb.Unchecked += (_, _) => { if (!syncing) service.UpdateSettings(s => s with { HideOnPause = false }); };
        var dodgeCb = new CheckBox { Content = L10n.T("穿透时鼠标避让"), IsChecked = service.Settings.CursorDodge };
        dodgeCb.Checked += (_, _) => { if (!syncing) service.UpdateSettings(s => s with { CursorDodge = true }); };
        dodgeCb.Unchecked += (_, _) => { if (!syncing) service.UpdateSettings(s => s with { CursorDodge = false }); };
        var lockCb = new CheckBox { Content = L10n.T("锁定鼠标穿透 (Alt+Shift+L)"), IsChecked = service.Locked };
        lockCb.Checked += (_, _) => { if (!syncing) service.SetLocked(true); };
        lockCb.Unchecked += (_, _) => { if (!syncing) service.SetLocked(false); };
        behRow.Children.Add(pauseHideCb);
        behRow.Children.Add(dodgeCb);
        behRow.Children.Add(lockCb);
        root.Children.Add(behRow);

        // Section 4: Audio Sources
        root.Children.Add(SectionLabel(L10n.T("启用音源"), p));
        var srcRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        var srcBookCb = new CheckBox { Content = L10n.T("电子书朗读"), IsChecked = service.Settings.SourceBook };
        srcBookCb.Checked += (_, _) => { if (!syncing) service.UpdateSettings(s => s with { SourceBook = true }); };
        srcBookCb.Unchecked += (_, _) => { if (!syncing) service.UpdateSettings(s => s with { SourceBook = false }); };
        var srcAudioCb = new CheckBox { Content = L10n.T("有声书"), IsChecked = service.Settings.SourceAudiobook };
        srcAudioCb.Checked += (_, _) => { if (!syncing) service.UpdateSettings(s => s with { SourceAudiobook = true }); };
        srcAudioCb.Unchecked += (_, _) => { if (!syncing) service.UpdateSettings(s => s with { SourceAudiobook = false }); };
        var srcPodcastCb = new CheckBox { Content = L10n.T("播客"), IsChecked = service.Settings.SourcePodcast };
        srcPodcastCb.Checked += (_, _) => { if (!syncing) service.UpdateSettings(s => s with { SourcePodcast = true }); };
        srcPodcastCb.Unchecked += (_, _) => { if (!syncing) service.UpdateSettings(s => s with { SourcePodcast = false }); };
        var srcPdfCb = new CheckBox { Content = L10n.T("PDF 朗读"), IsChecked = service.Settings.SourcePdf };
        srcPdfCb.Checked += (_, _) => { if (!syncing) service.UpdateSettings(s => s with { SourcePdf = true }); };
        srcPdfCb.Unchecked += (_, _) => { if (!syncing) service.UpdateSettings(s => s with { SourcePdf = false }); };
        srcRow.Children.Add(srcBookCb);
        srcRow.Children.Add(srcAudioCb);
        srcRow.Children.Add(srcPodcastCb);
        srcRow.Children.Add(srcPdfCb);
        root.Children.Add(srcRow);

        syncControls = () =>
        {
            syncing = true;
            try
            {
                var cur = service.Settings;
                foreach (var (fid, btn) in fontButtons)
                {
                    bool active = string.Equals(cur.FontId, fid, StringComparison.OrdinalIgnoreCase);
                    btn.Style = (Style)Application.Current.Resources[active ? "YYFluentAccentButtonStyle" : "YYFluentButtonStyle"];
                }
                sizeSlider.Value = Math.Clamp(cur.FontSize, 14, 56);
                widthSlider.Value = Math.Clamp(cur.WidthPx, 556, 860);
                unreadSlider.Value = Math.Clamp(cur.UnreadOpacity, 15, 88);
                dualRowCb.IsChecked = cur.Rows >= 2;
                int subIdx = Array.FindIndex(subModeOptions, x => x.Mode == cur.SubMode);
                subModeCombo.SelectedIndex = subIdx >= 0 ? subIdx : 0;
                int trigIdx = Array.FindIndex(triggerOptions, x => x.Mode == cur.TriggerMode);
                triggerCombo.SelectedIndex = trigIdx >= 0 ? trigIdx : 0;
                int dblIdx = Array.FindIndex(dblClickOptions, x => x.Action == cur.DoubleClick);
                dblClickCombo.SelectedIndex = dblIdx >= 0 ? dblIdx : 0;
                pauseHideCb.IsChecked = cur.HideOnPause;
                dodgeCb.IsChecked = cur.CursorDodge;
                lockCb.IsChecked = service.Locked;
                srcBookCb.IsChecked = cur.SourceBook;
                srcAudioCb.IsChecked = cur.SourceAudiobook;
                srcPodcastCb.IsChecked = cur.SourcePodcast;
                srcPdfCb.IsChecked = cur.SourcePdf;
            }
            finally
            {
                syncing = false;
            }
        };
        syncControls();

        resetBtn.Click += (_, _) =>
        {
            var def = YuyueCoreMethods.CaptionDefaultSettings();
            service.UpdateSettings(s => s with
            {
                FontId = def.FontId,
                FontSize = def.FontSize,
                WeightMode = def.WeightMode,
                Tracking = def.Tracking,
                WidthPx = def.WidthPx,
                Rows = def.Rows,
                SubMode = def.SubMode,
                UnreadOpacity = def.UnreadOpacity,
                AccentHex = def.AccentHex,
                StyleParamsJson = def.StyleParamsJson,
            });
            RebuildStyleGrid();
            syncControls();
            _ = RefreshPreviewAsync();
        };

        // Section 5: 4 Presets + Shortcuts
        root.Children.Add(SectionLabel(L10n.T("书斋预设与快捷键"), p));
        var presetRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var pr in DesktopCaptionService.Presets)
        {
            var prCap = pr;
            var btn = new Button
            {
                Style = (Style)Application.Current.Resources["YYFluentButtonStyle"],
                Content = L10n.T(prCap.Name),
            };
            btn.Click += (_, _) =>
            {
                service.UpdateSettings(prCap.Apply);
                RebuildStyleGrid();
                syncControls();
                _ = RefreshPreviewAsync();
            };
            presetRow.Children.Add(btn);
        }
        root.Children.Add(presetRow);
        root.Children.Add(new TextBlock
        {
            Text = L10n.T("快捷键：Alt+Shift+D 显示/隐藏 · Alt+Shift+L 锁定穿透 · Alt+Shift+M 金句划线 · Alt+Shift+B 回原书 · 按住 Alt 双语破雾"),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeHelper.Brush(p.T3),
        });

        var scroll = new ScrollViewer { Content = root, MaxHeight = 620 };
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = L10n.T("桌面书词"),
            Content = scroll,
            CloseButtonText = L10n.T("完成"),
            DefaultButton = ContentDialogButton.Close,
        };

        dialog.Opened += async (_, _) =>
        {
            try
            {
                var core = await ReaderWebViewHost.EnsureInitializedCoreWebView2Async(previewWeb, library.DataDir);
                if (dialogClosed) return;
                string readerDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Reader");
                core.SetVirtualHostNameToFolderMapping(
                    "yuyue-caption-preview.local",
                    readerDir,
                    CoreWebView2HostResourceAccessKind.Allow);
                core.NavigationCompleted += (_, _) =>
                {
                    if (dialogClosed) return;
                    previewReady = true;
                    _ = RefreshPreviewAsync();
                };
                core.Navigate("https://yuyue-caption-preview.local/caption.html");
            }
            catch { }
        };

        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            dialogClosed = true;
            if (previewReady)
            {
                try { _ = previewWeb.CoreWebView2?.ExecuteScriptAsync("window.yyCaption&&window.yyCaption.setDemo(false);"); } catch { }
            }
            previewReady = false;
            try { previewWeb.Close(); } catch { }
        }
    }

    private static TextBlock SectionLabel(string title, YYPalette p) => new()
    {
        Text = title,
        FontSize = 12.5,
        FontWeight = FontWeights.SemiBold,
        Foreground = ThemeHelper.Brush(p.T1),
        Margin = new Thickness(0, 4, 0, 0),
    };
}
