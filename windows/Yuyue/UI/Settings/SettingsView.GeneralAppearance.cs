using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Yuyue.Core;
using Yuyue.Design;
using Yuyue.Shelf;
using Yuyue.UI.Controls;

namespace Yuyue.UI.Settings;

public sealed partial class SettingsView
{
    private void BuildGeneralPage(bool dark)
    {
        var p = ThemeHelper.Palette(dark);

        PageBodyStack.Children.Add(MakeSectionHeader("Windows 11 窗口与标签页", dark, first: true));

        var winExp = new FluentSettingsExpander(
            "窗口与多标签行为",
            "控制开书方式、会话恢复与点击右上角 × 时的托盘行为",
            "split-view",
            initiallyExpanded: true,
            dark: dark);

        var openInTabSw = new ToggleSwitch { IsOn = _library.Prefs.OpenBookInTab };
        openInTabSw.Toggled += (_, _) => { _library.Prefs.OpenBookInTab = openInTabSw.IsOn; _library.SavePrefs(); };
        winExp.AddKeyValueRow("默认在新标签页中打开书籍", "关闭则每次在独立窗口打开（也随时支持拖拽标签移至独立窗口）", openInTabSw);

        var restoreTabsSw = new ToggleSwitch { IsOn = _library.Prefs.RestoreLastTabs };
        restoreTabsSw.Toggled += (_, _) => { _library.Prefs.RestoreLastTabs = restoreTabsSw.IsOn; _library.SavePrefs(); };
        winExp.AddKeyValueRow("下次启动时恢复上次打开的标签页", "保留未关闭的书籍标签与左右分屏对照", restoreTabsSw);

        var closeCombo = new ComboBox { Width = 264 };
        (string Key, string Label)[] closeModes =
        [
            ("tray_when_playing", "听书时最小化到托盘，否则退出"),
            ("always_tray", "始终最小化到系统托盘"),
            ("exit", "直接退出语阅"),
        ];
        foreach (var (_, lbl) in closeModes) closeCombo.Items.Add(L10n.T(lbl));
        closeCombo.SelectedIndex = Math.Max(0, Array.FindIndex(closeModes, x => x.Key == _library.Prefs.CloseWindowBehavior));
        closeCombo.SelectionChanged += (_, _) =>
        {
            if (closeCombo.SelectedIndex >= 0)
            {
                _library.Prefs.CloseWindowBehavior = closeModes[closeCombo.SelectedIndex].Key;
                _library.SavePrefs();
            }
        };
        winExp.AddKeyValueRow("点击主窗口关闭按钮 (×) 时", "避免边办公边听书时误关导致朗读中断", closeCombo);
        PageBodyStack.Children.Add(winExp);

        PageBodyStack.Children.Add(MakeSectionHeader("鼠键习惯与快捷键", dark));

        var clickCombo = new ComboBox { Width = 264 };
        clickCombo.Items.Add(L10n.T("单击选中、双击打开（推荐）"));
        clickCombo.Items.Add(L10n.T("单击直接打开书籍"));
        clickCombo.SelectedIndex = _library.Prefs.ShelfSingleClickOpen ? 1 : 0;
        clickCombo.SelectionChanged += (_, _) =>
        {
            _library.Prefs.ShelfSingleClickOpen = clickCombo.SelectedIndex == 1;
            _library.SavePrefs();
            App.CurrentApp.NotifyShelfRefresh();
        };
        PageBodyStack.Children.Add(new FluentSettingsCard(
            "书库封面点击习惯",
            "「单击选中 + 双击打开」贴合 Windows 资源管理器直觉，支持 Ctrl 多选批量整理",
            "shelf",
            clickCombo,
            dark: dark));

        var spaceCombo = new ComboBox { Width = 264 };
        spaceCombo.Items.Add(L10n.T("智能空格：静读翻页 / 听书暂停"));
        spaceCombo.Items.Add(L10n.T("始终控制朗读 / 暂停"));
        spaceCombo.SelectedIndex = _library.Prefs.ReaderSpaceAction == "listen" ? 1 : 0;
        spaceCombo.SelectionChanged += (_, _) =>
        {
            _library.Prefs.ReaderSpaceAction = spaceCombo.SelectedIndex == 1 ? "listen" : "smart";
            _library.SavePrefs();
        };
        PageBodyStack.Children.Add(new FluentSettingsCard(
            "阅读器空格键行为",
            "静读时按空格自然下翻页；朗读或听书播放中按空格立即暂停/继续",
            "keyboard",
            spaceCombo,
            dark: dark));

        var scExp = new FluentSettingsExpander(
            "Windows 快捷键速查表",
            "浏览全部已内置的 Windows 11 桌面快捷键与鼠标手势",
            "keyboard",
            initiallyExpanded: false,
            dark: dark);
        (string Keys, string Desc)[] shortcuts =
        [
            ("Ctrl + 1..9 / Ctrl + Tab", "快速切换顶部标签页（Ctrl+1 回到书架）"),
            ("Ctrl + W / 鼠标中键", "关闭当前书籍标签页"),
            ("Ctrl + Shift + T", "恢复刚刚关闭的书籍标签页"),
            ("Ctrl + K", "全局搜索书名、原文、笔记或直接问书伴"),
            ("F11", "进入或退出无边框沉浸全屏（移至顶边唤出）"),
            ("Ctrl + 鼠标滚轮", "阅读器实时调整正文字号 / PDF 缩放"),
            ("Alt + ← / → 或鼠标侧键", "阅读跳转历史后退与前进"),
            ("Ctrl + Alt + T / N", "阅读器开关目录栏 / 笔记栏（Esc 关闭右侧栏）"),
            ("Ctrl + Alt + ↑ / ↓", "阅读器切换上一章 / 下一章"),
            ("Ctrl + [ / ]", "朗读中切换上一句 / 下一句"),
            ("Ctrl + I", "查看当前书籍信息"),
            ("Ctrl + F / F3 / Shift + F3", "书内全文搜索与跳转下一处 / 上一处"),
            ("Ctrl + B / Ctrl + E", "书架折叠侧栏导航 / 聚焦内联筛选框"),
            ("Ctrl + Z / Ctrl + Y", "在设置页撤销或还原最近改动"),
            ("F2 / Delete", "书架选中书后编辑信息 / 删除"),
        ];
        foreach (var (k, d) in shortcuts)
        {
            var badge = new Border
            {
                CornerRadius = new CornerRadius(4),
                Background = ThemeHelper.Brush(p.Inset),
                BorderBrush = ThemeHelper.Brush(p.Line),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 3, 8, 3),
                Child = new TextBlock { Text = L10n.T(k), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11, Foreground = ThemeHelper.Brush(p.T1) },
            };
            scExp.AddKeyValueRow(d, null, badge);
        }
        PageBodyStack.Children.Add(scExp);

        PageBodyStack.Children.Add(MakeSectionHeader("系统集成、语言与导入", dark));

        var assocBtn = new Button
        {
            Style = (Style)Application.Current.Resources["YYFluentButtonStyle"],
            Content = L10n.T("一键注册文件关联"),
        };
        assocBtn.Click += (_, _) => RegisterWindowsFileAssociations();
        PageBodyStack.Children.Add(new FluentSettingsCard(
            "Windows 文件格式关联 (.epub / .pdf / .txt / .md / .mobi / .azw3)",
            "注册当前用户打开方式，在资源管理器双击电子书可直接用语阅新标签打开",
            "folder",
            assocBtn,
            dark: dark));

        var autoStartSw = new ToggleSwitch { IsOn = _library.Prefs.AutoLaunchOnLogin };
        autoStartSw.Toggled += (_, _) =>
        {
            _library.Prefs.AutoLaunchOnLogin = autoStartSw.IsOn;
            _library.SavePrefs();
            SystemIntegrationService.SyncLoginStartup(autoStartSw.IsOn);
        };
        PageBodyStack.Children.Add(new FluentSettingsCard(
            "登录 Windows 时静默启动",
            "开机后自动在系统托盘后台运行，并保持同步与文件夹自动导入",
            "laptop",
            autoStartSw,
            dark: dark));

        var awakeSw = new ToggleSwitch { IsOn = _library.Prefs.KeepAwakeWhileListening };
        awakeSw.Toggled += (_, _) =>
        {
            _library.Prefs.KeepAwakeWhileListening = awakeSw.IsOn;
            _library.SystemIntegration.ApplyPowerStayAwake();
            _library.SavePrefs();
        };
        PageBodyStack.Children.Add(new FluentSettingsCard(
            "朗读时防止系统休眠",
            "朗读或播放有声书期间保持电脑唤醒",
            "clock",
            awakeSw,
            dark: dark));

        var langCombo = new ComboBox { Width = 180 };
        (string Key, string Label)[] langs = [("system", "跟随系统"), ("zh-Hans", "简体中文"), ("zh-Hant", "繁體中文"), ("en", "English")];
        foreach (var (_, lbl) in langs) langCombo.Items.Add(lbl is "跟随系统" or "简体中文" or "繁體中文" ? L10n.T(lbl) : lbl);
        langCombo.SelectedIndex = Math.Max(0, Array.FindIndex(langs, x => x.Key == _library.Prefs.UiLanguage));
        langCombo.SelectionChanged += (_, _) =>
        {
            if (langCombo.SelectedIndex >= 0)
            {
                _library.Prefs.UiLanguage = langs[langCombo.SelectedIndex].Key;
                _library.SavePrefs();
                _library.ApplyUiLanguage();
                App.CurrentApp.BroadcastAppearanceChanged();
            }
        };
        PageBodyStack.Children.Add(new FluentSettingsCard("语言", "即时切换简体中文、繁體中文与英文界面", "globe", langCombo, dark: dark));

        bool hasWatchedFolder = !string.IsNullOrWhiteSpace(_library.Prefs.WatchedFolder);
        var watchActs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var watchBtn = new Button
        {
            Style = (Style)Application.Current.Resources["YYFluentButtonStyle"],
            Content = !hasWatchedFolder ? L10n.T("选择文件夹") : Path.GetFileName(_library.Prefs.WatchedFolder),
        };
        watchBtn.Click += async (_, _) =>
        {
            string? folder = await NativePickerHelper.PickSingleFolderAsync(_ownerWindow);
            if (!string.IsNullOrEmpty(folder))
            {
                _library.Prefs.WatchedFolder = folder;
                _library.SavePrefs();
                _library.WatchedFolder.Reload();
                RenderActivePage();
            }
        };
        watchActs.Children.Add(watchBtn);
        if (hasWatchedFolder)
        {
            var clearWatchBtn = new Button
            {
                Style = (Style)Application.Current.Resources["YYTextActionButtonStyle"],
                Content = L10n.T("停止自动导入"),
                Foreground = ThemeHelper.Brush(p.Danger),
            };
            clearWatchBtn.Click += (_, _) =>
            {
                _library.Prefs.WatchedFolder = "";
                _library.SavePrefs();
                _library.WatchedFolder.Reload();
                RenderActivePage();
            };
            watchActs.Children.Add(clearWatchBtn);
        }
        PageBodyStack.Children.Add(new FluentSettingsCard(
            "自动导入文件夹",
            !hasWatchedFolder ? "放进这个文件夹的书，下次打开语阅时自动导入" : _library.Prefs.WatchedFolder,
            "folder-plus",
            watchActs,
            dark: dark));

        if (hasWatchedFolder)
        {
            var watchLinkSw = new ToggleSwitch { IsOn = _library.Prefs.WatchedFolderLinkSource };
            watchLinkSw.Toggled += (_, _) =>
            {
                _library.Prefs.WatchedFolderLinkSource = watchLinkSw.IsOn;
                _library.SavePrefs();
            };
            PageBodyStack.Children.Add(new FluentSettingsCard(
                "仅关联原文件（不复制）",
                "自动导入时保留书籍在原文件夹中，支持 EPUB / PDF / TXT / MD / MOBI 与 ZIP 压缩包；移除书籍不会删除原文件",
                "link-chain",
                watchLinkSw,
                dark: dark));
        }

        var wifiBtn = new Button { Style = (Style)Application.Current.Resources["YYFluentButtonStyle"], Content = L10n.T("打开") };
        wifiBtn.Click += (_, _) =>
        {
            if (RootGrid.XamlRoot is { } xr)
                _ = ShelfFeaturesDialogs.ShowWifiTransferDialogAsync(xr, _library, () => App.CurrentApp.NotifyShelfRefresh());
        };
        PageBodyStack.Children.Add(new FluentSettingsCard("Wi‑Fi 传书", "同 Wi-Fi 下从手机或平板浏览器直接传书到电脑", "wifi", wifiBtn, dark: dark));
    }

    private void RegisterWindowsFileAssociations()
    {
        try
        {
            string exe = Environment.ProcessPath ?? "";
            if (string.IsNullOrEmpty(exe)) return;
            WindowsFileAssociations.RegisterCurrentUser(exe);
            _ownerWindow.ShowToast("已将 .epub / .pdf / .txt / .md / .mobi / .azw3 / .m4b / .yuyue 注册到 Windows 打开方式（已使用独立格式文档图标）");
        }
        catch (Exception ex)
        {
            _ownerWindow.ShowToast(UserErrorFormatter.Format(ex, "注册文件关联失败，请稍后重试"));
        }
    }

    private void BuildAppearancePage(bool dark)
    {
        var p = ThemeHelper.Palette(dark);
        var tc = ThemeHelper.TintColors(_library.Prefs.Tint, dark);

        PageBodyStack.Children.Add(MakeSectionHeader("主题与背景材质", dark, first: true));

        var themeSeg = YYChrome.MakeSegmentedBar(
            [("light", "浅色"), ("dark", "深色"), ("system", "跟随系统")],
            _library.Prefs.ThemeMode,
            cap =>
            {
                _library.Prefs.ThemeMode = cap;
                _library.SavePrefs();
                App.CurrentApp.BroadcastAppearanceChanged();
            },
            dark,
            fontSize: 12,
            height: 32);
        PageBodyStack.Children.Add(new FluentSettingsCard("界面", "可随时跟随 Windows 11 浅色或深色主题", "sun", themeSeg, dark: dark));

        var micaSw = new ToggleSwitch { IsOn = _library.Prefs.UseWarmMica };
        micaSw.Toggled += (_, _) =>
        {
            _library.Prefs.UseWarmMica = micaSw.IsOn;
            _library.SavePrefs();
            App.CurrentApp.BroadcastAppearanceChanged();
        };
        PageBodyStack.Children.Add(new FluentSettingsCard(
            "窗口云母质感",
            "在标题栏与左侧导航栏叠加 Windows 11 暖调云母半透明效果",
            "circles-venn",
            micaSw,
            dark: dark));

        // Refined Windows 11 circular color swatches (clean accent ring + checkmark + compact label)
        var tintRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        foreach (var tint in ThemeHelper.AllTints)
        {
            var c = ThemeHelper.TintColors(tint, dark);
            bool sel = string.Equals(_library.Prefs.Tint.Id, tint.Id, StringComparison.OrdinalIgnoreCase);
            string capId = tint.Id;

            var swatchInner = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = ThemeHelper.Brush(c.Fill),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = sel ? YYIcons.Make("checkmark", 11, ThemeHelper.Brush(Microsoft.UI.Colors.White)) : null,
            };
            var swatchRing = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                BorderBrush = sel ? ThemeHelper.Brush(c.Accent) : ThemeHelper.Brush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(2),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = swatchInner,
            };

            var col = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center };
            col.Children.Add(swatchRing);
            col.Children.Add(new TextBlock
            {
                Text = L10n.T(tint.Name),
                FontSize = 10.5,
                FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = ThemeHelper.Brush(sel ? c.Accent : p.T2),
                HorizontalAlignment = HorizontalAlignment.Center,
            });

            var swatchBtn = new Button
            {
                Padding = new Thickness(4, 2, 4, 2),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                UseSystemFocusVisuals = false,
                Content = col,
            };
            ToolTipService.SetToolTip(swatchBtn, L10n.T(tint.Name));
            swatchBtn.Click += (_, _) =>
            {
                _library.Prefs.TintId = capId;
                _library.SavePrefs();
                App.CurrentApp.BroadcastAppearanceChanged();
            };
            tintRow.Children.Add(swatchBtn);
        }

        // Custom theme color circular swatch + native ColorPicker Flyout with live Light/Dark preview
        bool customTintSel = ThemeHelper.IsCustomTint(_library.Prefs.TintId);
        string initialCustomHex = customTintSel
            ? _library.Prefs.TintId.ToUpperInvariant()
            : (ThemeHelper.IsCustomTint(_library.Prefs.LastCustomTintHex) ? _library.Prefs.LastCustomTintHex.ToUpperInvariant() : "#3B6EA5");
        var customTintInner = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Background = customTintSel
                ? ThemeHelper.Brush(tc.Fill)
                : new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Windows.UI.Color.FromArgb(255, 232, 106, 94), Offset = 0.0 },
                        new GradientStop { Color = Windows.UI.Color.FromArgb(255, 232, 176, 92), Offset = 0.25 },
                        new GradientStop { Color = Windows.UI.Color.FromArgb(255, 93, 187, 136), Offset = 0.5 },
                        new GradientStop { Color = Windows.UI.Color.FromArgb(255, 75, 156, 226), Offset = 0.75 },
                        new GradientStop { Color = Windows.UI.Color.FromArgb(255, 155, 114, 207), Offset = 1.0 },
                    },
                },
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = customTintSel
                ? YYIcons.Make("checkmark", 11, ThemeHelper.Brush(Microsoft.UI.Colors.White))
                : YYIcons.Make("plus", 11, ThemeHelper.Brush(Microsoft.UI.Colors.White)),
        };
        var customTintRing = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            BorderBrush = customTintSel ? ThemeHelper.Brush(tc.Accent) : ThemeHelper.Brush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = customTintInner,
        };
        var customTintCol = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center };
        customTintCol.Children.Add(customTintRing);
        customTintCol.Children.Add(new TextBlock
        {
            Text = L10n.T("自选"),
            FontSize = 10.5,
            FontWeight = customTintSel ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = ThemeHelper.Brush(customTintSel ? tc.Accent : p.T2),
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        var customTintBtn = new Button
        {
            Padding = new Thickness(4, 2, 4, 2),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            UseSystemFocusVisuals = false,
            Content = customTintCol,
        };
        ToolTipService.SetToolTip(
            customTintBtn,
            customTintSel ? $"{L10n.T("自定义主题色")} {initialCustomHex}" : L10n.T("自定义主题色"));
        customTintBtn.Click += (_, _) =>
        {
            Flyout? fly = null;
            var startColor = ThemeHelper.ParseTintHex(initialCustomHex, Windows.UI.Color.FromArgb(255, 59, 110, 165));
            var picker = new ColorPicker
            {
                Color = startColor,
                ColorSpectrumShape = ColorSpectrumShape.Ring,
                IsAlphaEnabled = false,
                IsColorSliderVisible = true,
                IsColorChannelTextInputVisible = false,
                IsHexInputVisible = true,
                IsMoreButtonVisible = false,
                MinWidth = 240,
            };

            // Live Light + Dark mini preview strip backed by Core resolve_tint
            var lightBtnPreview = new Border
            {
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 2, 7, 2),
                Background = ThemeHelper.Brush(Microsoft.UI.Colors.White),
            };
            var lightBtnText = new TextBlock { Text = L10n.T("预览"), FontSize = 10.5, FontWeight = FontWeights.SemiBold };
            lightBtnPreview.Child = lightBtnText;
            var lightSwitchPreview = new Border
            {
                Width = 24,
                Height = 14,
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(2),
                Child = new Border
                {
                    Width = 10,
                    Height = 10,
                    CornerRadius = new CornerRadius(5),
                    Background = ThemeHelper.Brush(Microsoft.UI.Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Right,
                },
            };
            var lightTile = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 8, 6),
                Background = ThemeHelper.Brush(Windows.UI.Color.FromArgb(255, 248, 245, 240)),
                Child = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new Grid
                        {
                            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
                            Children =
                            {
                                new TextBlock { Text = L10n.T("浅色"), FontSize = 10, Foreground = ThemeHelper.Brush(Windows.UI.Color.FromArgb(255, 110, 107, 104)), VerticalAlignment = VerticalAlignment.Center },
                            },
                        },
                        lightBtnPreview,
                    },
                },
            };
            if (lightTile.Child is StackPanel lsp && lsp.Children[0] is Grid lg)
            {
                Grid.SetColumn(lightSwitchPreview, 1);
                lg.Children.Add(lightSwitchPreview);
            }

            var darkBtnPreview = new Border
            {
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 2, 7, 2),
                Background = ThemeHelper.Brush(Windows.UI.Color.FromArgb(255, 27, 28, 30)),
            };
            var darkBtnText = new TextBlock { Text = L10n.T("预览"), FontSize = 10.5, FontWeight = FontWeights.SemiBold };
            darkBtnPreview.Child = darkBtnText;
            var darkSwitchPreview = new Border
            {
                Width = 24,
                Height = 14,
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(2),
                Child = new Border
                {
                    Width = 10,
                    Height = 10,
                    CornerRadius = new CornerRadius(5),
                    Background = ThemeHelper.Brush(Microsoft.UI.Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Right,
                },
            };
            var darkTile = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 8, 6),
                Background = ThemeHelper.Brush(Windows.UI.Color.FromArgb(255, 26, 22, 19)),
                Child = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new Grid
                        {
                            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
                            Children =
                            {
                                new TextBlock { Text = L10n.T("深色"), FontSize = 10, Foreground = ThemeHelper.Brush(Windows.UI.Color.FromArgb(255, 154, 152, 149)), VerticalAlignment = VerticalAlignment.Center },
                            },
                        },
                        darkBtnPreview,
                    },
                },
            };
            if (darkTile.Child is StackPanel dsp && dsp.Children[0] is Grid dg)
            {
                Grid.SetColumn(darkSwitchPreview, 1);
                dg.Children.Add(darkSwitchPreview);
            }

            void RefreshPreview(Windows.UI.Color col)
            {
                string hex = $"#{col.R:X2}{col.G:X2}{col.B:X2}";
                var pal = ThemeHelper.ResolveTintPalette(hex);
                var lInk = ThemeHelper.ParseTintHex(pal.Light.ButtonInk, tc.Accent);
                var lStroke = ThemeHelper.ParseTintHex(pal.Light.ButtonStroke, tc.Edge);
                var lFill = ThemeHelper.ParseTintHex(pal.Light.Fill, tc.Fill);
                lightBtnText.Foreground = ThemeHelper.Brush(lInk);
                lightBtnPreview.BorderBrush = ThemeHelper.Brush(lStroke);
                lightTile.BorderBrush = ThemeHelper.Brush(Windows.UI.Color.FromArgb(120, lStroke.R, lStroke.G, lStroke.B));
                lightSwitchPreview.Background = ThemeHelper.Brush(lFill);

                var dInk = ThemeHelper.ParseTintHex(pal.Dark.ButtonInk, tc.Accent);
                var dStroke = Windows.UI.Color.FromArgb(112, dInk.R, dInk.G, dInk.B);
                var dFill = ThemeHelper.ParseTintHex(pal.Dark.Fill, tc.Fill);
                darkBtnText.Foreground = ThemeHelper.Brush(dInk);
                darkBtnPreview.BorderBrush = ThemeHelper.Brush(dStroke);
                darkTile.BorderBrush = ThemeHelper.Brush(dStroke);
                darkSwitchPreview.Background = ThemeHelper.Brush(dFill);
            }

            RefreshPreview(startColor);
            picker.ColorChanged += (_, args) => RefreshPreview(args.NewColor);

            var previewGrid = new Grid { ColumnSpacing = 8 };
            previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(lightTile, 0);
            Grid.SetColumn(darkTile, 1);
            previewGrid.Children.Add(lightTile);
            previewGrid.Children.Add(darkTile);

            var applyBtn = YYChrome.MakeDialogButton(L10n.T("应用颜色"), () =>
            {
                var c = picker.Color;
                string hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                fly?.Hide();
                _library.Prefs.LastCustomTintHex = hex;
                _library.Prefs.TintId = hex;
                _library.SavePrefs();
                App.CurrentApp.BroadcastAppearanceChanged();
            }, dark, _library.Prefs.Tint, "primary", height: 32, horizontalPadding: 14, stretch: true);

            var panel = new StackPanel
            {
                Spacing = 10,
                Padding = new Thickness(12),
                Background = ThemeHelper.Brush(p.Card),
                RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light,
                Children = { previewGrid, picker, applyBtn },
            };
            fly = new Flyout
            {
                ShouldConstrainToRootBounds = true,
                FlyoutPresenterStyle = (Style)Application.Current.Resources["YYFloatFlyoutPresenterStyle"],
                Content = panel,
            };
            fly.ShowAt(customTintBtn);
        };
        tintRow.Children.Add(customTintBtn);

        FrameworkElement tintControl = tintRow;
        if (customTintSel)
        {
            var hexPill = new Border
            {
                CornerRadius = new CornerRadius(999),
                Padding = new Thickness(7, 2, 7, 2),
                Background = ThemeHelper.Brush(tc.AccentSoft),
                BorderBrush = ThemeHelper.Brush(Windows.UI.Color.FromArgb(150, tc.Edge.R, tc.Edge.G, tc.Edge.B)),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = initialCustomHex,
                    FontSize = 10.5,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
                    FontWeight = FontWeights.Medium,
                    Foreground = ThemeHelper.Brush(tc.Accent),
                },
            };
            var wrap = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            wrap.Children.Add(hexPill);
            wrap.Children.Add(tintRow);
            tintControl = wrap;
        }
        PageBodyStack.Children.Add(new FluentSettingsCard(
            "主题色",
            "用于按钮、开关与进度标记",
            "sparkle",
            tintControl,
            dark: dark));

        PageBodyStack.Children.Add(MakeSectionHeader("界面字体与文字大小", dark));

        string activeUiFont = string.IsNullOrWhiteSpace(_library.Prefs.UiFont)
            ? UiTypography.DefaultFontId
            : _library.Prefs.UiFont.Trim();
        _fontTilesCard = WindowsFontPicker.BuildFontTilesCardHandle(
            _ownerWindow,
            _library,
            () => RootGrid.XamlRoot,
            title: "界面字体",
            description: "用于书架、设置、弹窗与控制栏；书页正文排版在「阅读」中设置",
            selectedId: activeUiFont,
            dark: dark,
            onChoose: faceId =>
            {
                if (string.Equals(_library.Prefs.UiFont, faceId, StringComparison.OrdinalIgnoreCase) && _library.Fonts.IsReady(faceId))
                    return;
                _library.Prefs.UiFont = faceId;
                _library.SavePrefs();
                if (!_library.Fonts.IsReady(faceId) && !_library.Fonts.IsDownloading(faceId) && _library.Fonts.FindPack(faceId) is { } pack)
                {
                    _ = _library.Fonts.DownloadPackAsync(pack.Id);
                    _ownerWindow.ShowToast($"正在下载开源字体：{pack.Name}…");
                }
                BroadcastAppearanceInPlace();
                RefreshActiveFontCard();
            },
            onRemoveFromRow: faceId =>
            {
                FontShelfService.RemoveFromUiFontRow(_library.Prefs, faceId);
                bool wasActive = string.Equals(_library.Prefs.UiFont, faceId, StringComparison.OrdinalIgnoreCase);
                if (wasActive) _library.Prefs.UiFont = UiTypography.DefaultFontId;
                _library.SavePrefs();
                if (wasActive) BroadcastAppearanceInPlace();
                RefreshActiveFontCard();
            },
            onDeleteFont: DeleteFontAndFallback,
            onRefreshPage: () => RefreshActiveFontCard(),
            isUiFont: true);
        PageBodyStack.Children.Add(_fontTilesCard.Root);

        int curStopIndex = UiTypography.StopIndex(_library.Prefs.UiTextScale);
        var scaleRow = BuildFluentTextSizeSlider(
            curStopIndex,
            dark,
            onSelectStop: idx =>
            {
                double next = UiTypography.Stops[Math.Clamp(idx, 0, UiTypography.Stops.Length - 1)];
                if (Math.Abs(_library.Prefs.UiTextScale - next) < 0.001) return;
                _library.Prefs.UiTextScale = next;
                _library.SavePrefs();
                BroadcastAppearanceInPlace();
            });
        PageBodyStack.Children.Add(new FluentSettingsCard(
            "文字大小",
            "调整书架、设置、弹窗与控制栏的文字大小；书页正文排版在「阅读」中设置",
            "sliders",
            scaleRow,
            dark: dark));

        PageBodyStack.Children.Add(MakeSectionHeader("图标与护眼", dark));

        // Visual app icon preview selector
        string curIconId = ThemeHelper.NormalizeAppIconId(_library.Prefs.AppIconId);
        var iconRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (iconId, iconTitle) in ThemeHelper.AppIcons)
        {
            string capId = iconId;
            bool sel = string.Equals(curIconId, capId, StringComparison.OrdinalIgnoreCase);

            var previewImg = ThemeHelper.CreateAppIconPreviewImage(capId, dark, size: 36);
            var imgTile = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(8),
                BorderBrush = ThemeHelper.Brush(sel ? Microsoft.UI.Colors.Transparent : p.Line),
                BorderThickness = new Thickness(sel ? 0 : 1),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = previewImg,
            };
            var iconRing = new Border
            {
                Width = 42,
                Height = 42,
                CornerRadius = new CornerRadius(10),
                BorderBrush = ThemeHelper.Brush(sel ? tc.Accent : Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(2),
                Padding = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = imgTile,
            };

            var col = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center };
            col.Children.Add(iconRing);
            col.Children.Add(new TextBlock
            {
                Text = L10n.T(iconTitle),
                FontSize = 10.5,
                FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = ThemeHelper.Brush(sel ? tc.Accent : p.T2),
                HorizontalAlignment = HorizontalAlignment.Center,
            });

            var iconBtn = new Button
            {
                Padding = new Thickness(3, 2, 3, 2),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                UseSystemFocusVisuals = false,
                Content = col,
            };
            ToolTipService.SetToolTip(iconBtn, L10n.T(iconTitle));
            iconBtn.Click += (_, _) =>
            {
                if (string.Equals(_library.Prefs.AppIconId, capId, StringComparison.OrdinalIgnoreCase)) return;
                _library.Prefs.AppIconId = capId;
                _library.SavePrefs();
                App.CurrentApp.BroadcastAppearanceChanged();
            };
            iconRow.Children.Add(iconBtn);
        }
        PageBodyStack.Children.Add(new FluentSettingsCard("应用图标", "切换任务栏图标", "photo", iconRow, dark: dark));

        var einkSw = new ToggleSwitch { IsOn = _library.Prefs.GlobalEinkMode };
        einkSw.Toggled += (_, _) =>
        {
            _library.Prefs.GlobalEinkMode = einkSw.IsOn;
            _library.SavePrefs();
            BroadcastReaderSettingsWithoutSelfRefresh();
            App.CurrentApp.BroadcastAppearanceChanged();
        };
        PageBodyStack.Children.Add(new FluentSettingsCard(
            "全局墨水屏护眼模式",
            "减少动效与柔和灰阶显示，适合长时间深度文字阅读",
            "eye",
            einkSw,
            dark: dark));
    }

    /// <summary>
    /// Windows 11 Fluent 2 discrete 5-stop ticked text-size control (<c>A ──┼──◉──┼──┼── A</c>)
    /// with <c>标准</c> anchored beneath the default stop, supporting both click-to-jump and smooth pointer drag.
    /// </summary>
    private FrameworkElement BuildFluentTextSizeSlider(int initialIndex, bool dark, Action<int> onSelectStop)
    {
        var p = ThemeHelper.Palette(dark);
        var tc = ThemeHelper.TintColors(_library.Prefs.Tint, dark);
        int count = UiTypography.Stops.Length;
        int selected = Math.Clamp(initialIndex, 0, count - 1);

        const double canvasWidth = 196;
        const double canvasHeight = 34;
        const double inset = 10;
        const double usable = canvasWidth - inset * 2;
        double stepPx = usable / Math.Max(1, count - 1);

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var smallA = UiTypography.PreserveAll(L10n.Skip(new Border
        {
            Height = 20,
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = "A",
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                Foreground = ThemeHelper.Brush(p.T3),
                VerticalAlignment = VerticalAlignment.Center,
            },
        }));

        var trackCanvas = new Canvas
        {
            Width = canvasWidth,
            Height = canvasHeight,
            Background = new SolidColorBrush(Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var baseTrack = new Border
        {
            Width = usable,
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = ThemeHelper.Brush(p.Line),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(baseTrack, inset);
        Canvas.SetTop(baseTrack, 8.5);
        trackCanvas.Children.Add(baseTrack);

        var activeTrack = new Border
        {
            Width = 0,
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = ThemeHelper.Brush(tc.Fill),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(activeTrack, inset);
        Canvas.SetTop(activeTrack, 8.5);
        trackCanvas.Children.Add(activeTrack);

        var ticks = new Border[count];
        for (int i = 0; i < count; i++)
        {
            double th = i == UiTypography.DefaultStopIndex ? 11 : 9;
            var tick = new Border
            {
                Width = 2.5,
                Height = th,
                CornerRadius = new CornerRadius(1.25),
                Background = ThemeHelper.Brush(p.Line),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(tick, inset + stepPx * i - 1.25);
            Canvas.SetTop(tick, 10 - th / 2.0);
            ticks[i] = tick;
            trackCanvas.Children.Add(tick);
        }

        var knob = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            Background = ThemeHelper.Brush(dark ? Windows.UI.Color.FromArgb(255, 236, 236, 236) : Colors.White),
            BorderBrush = ThemeHelper.Brush(tc.Fill),
            BorderThickness = new Thickness(2),
            IsHitTestVisible = false,
        };
        Canvas.SetTop(knob, 2);
        trackCanvas.Children.Add(knob);

        double defaultCenter = inset + stepPx * UiTypography.DefaultStopIndex;
        var stdLabel = UiTypography.PreserveSize(new TextBlock
        {
            Text = L10n.T("标准"),
            FontSize = 10,
            Width = 44,
            TextAlignment = TextAlignment.Center,
            IsHitTestVisible = false,
        });
        Canvas.SetLeft(stdLabel, defaultCenter - 22);
        Canvas.SetTop(stdLabel, 19);
        trackCanvas.Children.Add(stdLabel);

        void RefreshVisuals()
        {
            double activeX = inset + stepPx * selected;
            activeTrack.Width = Math.Max(0, activeX - inset);
            for (int i = 0; i < count; i++)
                ticks[i].Background = ThemeHelper.Brush(i <= selected ? tc.Fill : p.Line);
            Canvas.SetLeft(knob, activeX - 8);
            bool isStd = selected == UiTypography.DefaultStopIndex;
            stdLabel.FontWeight = isStd ? FontWeights.Medium : FontWeights.Normal;
            stdLabel.Foreground = ThemeHelper.Brush(isStd ? p.T2 : p.T3);
            ToolTipService.SetToolTip(trackCanvas, UiTypography.FormatScaleLabel(UiTypography.Stops[selected]));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(
                trackCanvas,
                UiTypography.FormatScaleLabel(UiTypography.Stops[selected]));
        }

        int XToIndex(double x)
        {
            double frac = Math.Clamp((x - inset) / usable, 0.0, 1.0);
            return Math.Clamp((int)Math.Round(frac * (count - 1)), 0, count - 1);
        }

        bool dragging = false;
        trackCanvas.PointerPressed += (_, e) =>
        {
            var pt = e.GetCurrentPoint(trackCanvas);
            if (!pt.Properties.IsLeftButtonPressed) return;
            dragging = true;
            trackCanvas.CapturePointer(e.Pointer);
            int next = XToIndex(pt.Position.X);
            if (next != selected)
            {
                selected = next;
                RefreshVisuals();
                onSelectStop(next);
            }
            e.Handled = true;
        };
        trackCanvas.PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            int next = XToIndex(e.GetCurrentPoint(trackCanvas).Position.X);
            if (next != selected)
            {
                selected = next;
                RefreshVisuals();
                onSelectStop(next);
            }
        };
        trackCanvas.PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            trackCanvas.ReleasePointerCapture(e.Pointer);
        };
        trackCanvas.PointerCaptureLost += (_, _) => dragging = false;

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(trackCanvas, L10n.T("文字大小"));
        RefreshVisuals();

        var largeA = UiTypography.PreserveAll(L10n.Skip(new Border
        {
            Height = 20,
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = "A",
                FontSize = 15.5,
                FontWeight = FontWeights.Medium,
                Foreground = ThemeHelper.Brush(p.T2),
                VerticalAlignment = VerticalAlignment.Center,
            },
        }));

        row.Children.Add(smallA);
        row.Children.Add(trackCanvas);
        row.Children.Add(largeA);
        return row;
    }

}
