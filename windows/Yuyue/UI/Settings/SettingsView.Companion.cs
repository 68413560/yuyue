using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Color = Windows.UI.Color;
using Yuyue.Core;
using Yuyue.Design;
using Yuyue.UI.Controls;

namespace Yuyue.UI.Settings;

/// <summary>
/// 1:1 macOS <c>MacCompanionSettings</c> + <c>MacCompanionConnect</c> + <c>CompanionProviders</c>
/// master-detail experience on Windows 11:
/// middle column lists services, prompts, and cost controls cleanly;
/// right inspector column edits the selected service, its model list, or prompt without coupling
/// selection to the active provider; adding a provider walks through a two-step verified dialog.
/// </summary>
public sealed partial class SettingsView
{
    private enum CompanionInspectorMode
    {
        Service,
        Models,
        GlobalPrompt,
        Prompt,
    }

    private sealed record CompanionTestState(bool Checking, bool? Ok, string? StatusText);

    private CompanionInspectorMode _companionInspectorMode = CompanionInspectorMode.Service;
    private string? _companionSelectedProviderId;
    private string? _companionSelectedPromptId;
    private string? _companionEditingKeyProviderId;
    private readonly Dictionary<string, CompanionTestState> _companionTestStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Key, Action<bool> ApplySelected)> _companionSelectableRows = [];
    private int _companionModelsLoadGen;

    private List<string> CollectAddedCompanionProviderIds()
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfValid(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            string clean = id.Trim();
            if (string.Equals(clean, "custom", StringComparison.OrdinalIgnoreCase)) return;
            if (seen.Add(clean)) list.Add(clean);
        }

        string activeId = string.IsNullOrWhiteSpace(_library.Prefs.AiProvider)
            ? CompanionClient.Presets[0].Id
            : _library.Prefs.AiProvider.Trim();

        foreach (var id in _library.Prefs.ConfiguredAiProviders) AddIfValid(id);
        AddIfValid(activeId);

        foreach (var pr in CompanionClient.Presets)
        {
            if (string.Equals(pr.Id, "custom", StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrWhiteSpace(_library.Secrets.Get($"ai.key.{pr.Id}")))
                AddIfValid(pr.Id);
        }
        foreach (var kv in _library.Prefs.AiCustomProviderNames)
            AddIfValid(kv.Key);

        if (list.Count == 0)
            list.Add("deepseek");

        return list;
    }

    private string ResolveCompanionProviderName(string providerId)
    {
        if (CompanionClient.FindPreset(providerId) is { } pr) return pr.Name;
        if (_library.Prefs.AiCustomProviderNames.TryGetValue(providerId, out var cn) && !string.IsNullOrWhiteSpace(cn))
            return cn.Trim();
        return providerId;
    }

    private string ResolveCompanionProviderUrl(string providerId)
    {
        var preset = CompanionClient.FindPreset(providerId);
        bool isActive = string.Equals(providerId, _library.Prefs.AiProvider, StringComparison.OrdinalIgnoreCase);
        if (isActive && !string.IsNullOrWhiteSpace(_library.Prefs.AiBaseUrl))
            return _library.Prefs.AiBaseUrl.Trim();
        if (_library.Prefs.AiProviderUrls.TryGetValue(providerId, out var saved) && !string.IsNullOrWhiteSpace(saved))
            return saved.Trim();
        return preset?.BaseUrl ?? "";
    }

    private string ResolveCompanionProviderModel(string providerId)
    {
        var preset = CompanionClient.FindPreset(providerId);
        bool isActive = string.Equals(providerId, _library.Prefs.AiProvider, StringComparison.OrdinalIgnoreCase);
        if (isActive && !string.IsNullOrWhiteSpace(_library.Prefs.AiModel))
            return _library.Prefs.AiModel.Trim();
        if (_library.Prefs.AiProviderModels.TryGetValue(providerId, out var saved) && !string.IsNullOrWhiteSpace(saved))
            return saved.Trim();
        return preset?.DefaultModel ?? "";
    }

    private bool IsCompanionProviderReady(string providerId)
    {
        var preset = CompanionClient.FindPreset(providerId);
        bool isLocal = preset is { NeedsKey: false };
        bool hasKey = !string.IsNullOrWhiteSpace(_library.Secrets.Get($"ai.key.{providerId}"));
        string url = ResolveCompanionProviderUrl(providerId);
        string model = ResolveCompanionProviderModel(providerId);
        return !string.IsNullOrWhiteSpace(url)
            && !string.IsNullOrWhiteSpace(model)
            && (isLocal || preset is null || hasKey);
    }

    private static string MaskCompanionKey(string key)
    {
        string clean = (key ?? "").Trim();
        if (string.IsNullOrEmpty(clean)) return "";
        if (clean.Length <= 8) return "••••";
        int prefix = Math.Min(4, clean.Length - 4);
        return $"{clean[..prefix]}…{clean[^4..]}";
    }

    private void SwitchCompanionProvider(string providerId)
    {
        var preset = CompanionClient.FindPreset(providerId);
        if (!_library.Prefs.ConfiguredAiProviders.Contains(providerId, StringComparer.OrdinalIgnoreCase))
            _library.Prefs.ConfiguredAiProviders.Add(providerId);

        _library.Prefs.AiProvider = providerId;
        _library.Prefs.AiBaseUrl = _library.Prefs.AiProviderUrls.TryGetValue(providerId, out var savedUrl) && !string.IsNullOrWhiteSpace(savedUrl)
            ? savedUrl
            : (preset?.BaseUrl ?? "");
        _library.Prefs.AiModel = _library.Prefs.AiProviderModels.TryGetValue(providerId, out var savedModel) && !string.IsNullOrWhiteSpace(savedModel)
            ? savedModel
            : (preset?.DefaultModel ?? "");
        _library.SavePrefs();
    }

    private void SaveCompanionProviderModel(string providerId, string modelId)
    {
        string clean = (modelId ?? "").Trim();
        _library.Prefs.AiProviderModels[providerId] = clean;
        if (string.Equals(_library.Prefs.AiProvider, providerId, StringComparison.OrdinalIgnoreCase))
            _library.Prefs.AiModel = clean;
        _library.SavePrefs();
        if (!string.IsNullOrEmpty(clean))
            _library.Companion.RecordModelUsed(providerId, clean);
    }

    private void SaveCompanionProviderUrl(string providerId, string url)
    {
        string clean = (url ?? "").Trim();
        _library.Prefs.AiProviderUrls[providerId] = clean;
        if (string.Equals(_library.Prefs.AiProvider, providerId, StringComparison.OrdinalIgnoreCase))
            _library.Prefs.AiBaseUrl = clean;
        _library.SavePrefs();
    }

    private string CurrentCompanionSelectionKey() => _companionInspectorMode switch
    {
        CompanionInspectorMode.GlobalPrompt => "globalPrompt",
        CompanionInspectorMode.Prompt => $"prompt:{_companionSelectedPromptId ?? "new"}",
        _ => $"service:{_companionSelectedProviderId ?? _library.Prefs.AiProvider}",
    };

    private void SyncCompanionSelectionAndInspector(bool dark)
    {
        string activeKey = CurrentCompanionSelectionKey();
        foreach (var (key, apply) in _companionSelectableRows)
            apply(string.Equals(key, activeKey, StringComparison.OrdinalIgnoreCase));
        RenderCompanionInspector(dark);
        UiTypography.ApplyTree(InspectorStack);
        L10n.ApplyTree(InspectorStack);
    }

    // ---------- Grouped Card & Tile Primitives (macOS SettingsCard / PanelCard feel) ----------

    private static Border MakeCompanionGroupCard(IReadOnlyList<UIElement> rows, bool dark)
    {
        var p = ThemeHelper.Palette(dark);
        var stack = new StackPanel { Spacing = 0 };
        for (int i = 0; i < rows.Count; i++)
        {
            if (i > 0)
            {
                stack.Children.Add(new Border
                {
                    Height = 1,
                    Background = ThemeHelper.Brush(p.Line),
                    Margin = new Thickness(12, 0, 12, 0),
                    Opacity = dark ? 0.65 : 0.85,
                });
            }
            stack.Children.Add(rows[i]);
        }
        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = ThemeHelper.Brush(p.Card),
            BorderBrush = ThemeHelper.Brush(p.Line),
            BorderThickness = new Thickness(1),
            Child = stack,
        };
    }

    private static Border MakeCompanionServiceTile(string? providerId, string fallbackIcon, bool dark, double size = 28, bool dashed = false)
    {
        var p = ThemeHelper.Palette(dark);
        FrameworkElement content;
        if (!string.IsNullOrEmpty(providerId) && ThemeHelper.CreateBrandLogoImage(providerId, dark, Math.Round(size * 0.64)) is { } img)
            content = img;
        else
            content = YYIcons.Make(fallbackIcon, Math.Round(size * 0.5), ThemeHelper.Brush(p.T2));

        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(Math.Round(size * 0.25)),
            Background = ThemeHelper.Brush(dashed ? Colors.Transparent : p.Card),
            BorderBrush = ThemeHelper.Brush(dashed ? p.Tint : p.Line),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = content,
        };
    }

    private static Border MakeCompanionPill(string text, Color tintColor, bool dark) => new()
    {
        CornerRadius = new CornerRadius(4),
        Background = ThemeHelper.Brush(Color.FromArgb(dark ? (byte)36 : (byte)24, tintColor.R, tintColor.G, tintColor.B)),
        BorderBrush = ThemeHelper.Brush(Color.FromArgb(dark ? (byte)80 : (byte)64, tintColor.R, tintColor.G, tintColor.B)),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(6, 1.5, 6, 1.5),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = L10n.T(text),
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeHelper.Brush(tintColor),
        },
    };

    private UIElement MakeCompanionSelectableRow(
        string? selectionKey,
        UIElement content,
        Action onClick,
        bool dark,
        string? automationId = null,
        Thickness? innerPadding = null)
    {
        Color selBg = dark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(15, 42, 43, 46);
        Color hoverBg = dark ? Color.FromArgb(14, 255, 255, 255) : Color.FromArgb(9, 42, 43, 46);

        bool isSelected = selectionKey is not null
            && string.Equals(selectionKey, CurrentCompanionSelectionKey(), StringComparison.OrdinalIgnoreCase);
        bool hovering = false;

        var inner = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = innerPadding ?? new Thickness(10, 8, 10, 8),
            Background = new SolidColorBrush(isSelected ? selBg : Colors.Transparent),
            Child = content,
        };
        if (!string.IsNullOrEmpty(automationId))
            AutomationProperties.SetAutomationId(inner, automationId);

        void RefreshBg()
        {
            inner.Background = new SolidColorBrush(isSelected ? selBg : (hovering ? hoverBg : Colors.Transparent));
        }

        if (selectionKey is not null)
        {
            _companionSelectableRows.Add((selectionKey, next =>
            {
                isSelected = next;
                RefreshBg();
            }));
        }

        bool pressed = false;
        inner.PointerEntered += (_, _) => { hovering = true; RefreshBg(); };
        inner.PointerExited += (_, _) =>
        {
            hovering = false;
            if (pressed)
            {
                pressed = false;
                YYMotion.AnimatePressScale(inner, pressed: false, reduced: YYMotion.IsReducedMotion(_library.Prefs.GlobalEinkMode), pressedScale: 0.99f);
            }
            RefreshBg();
        };
        inner.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(inner).Properties.IsLeftButtonPressed)
            {
                pressed = true;
                YYMotion.AnimatePressScale(inner, pressed: true, reduced: YYMotion.IsReducedMotion(_library.Prefs.GlobalEinkMode), pressedScale: 0.99f);
                e.Handled = true;
            }
        };
        inner.PointerReleased += (_, e) =>
        {
            if (!pressed) return;
            pressed = false;
            YYMotion.AnimatePressScale(inner, pressed: false, reduced: YYMotion.IsReducedMotion(_library.Prefs.GlobalEinkMode), pressedScale: 0.99f);
            onClick();
            e.Handled = true;
        };
        inner.PointerCaptureLost += (_, _) =>
        {
            if (!pressed) return;
            pressed = false;
            YYMotion.AnimatePressScale(inner, pressed: false, reduced: YYMotion.IsReducedMotion(_library.Prefs.GlobalEinkMode), pressedScale: 0.99f);
        };

        return new Border
        {
            Padding = new Thickness(4),
            Child = inner,
        };
    }

    private static TextBlock MakeCompanionNote(string text, bool dark) => new()
    {
        Text = L10n.T(text),
        FontSize = 11.5,
        Foreground = ThemeHelper.Brush(ThemeHelper.Palette(dark).T3),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(4, -2, 4, 4),
        LineHeight = 17,
    };

    // ---------- Middle Column: 1:1 macOS CompanionSettings ----------

    private void BuildCompanionPage(bool dark)
    {
        var p = ThemeHelper.Palette(dark);
        var tc = ThemeHelper.TintColors(_library.Prefs.Tint, dark);

        var addedIds = CollectAddedCompanionProviderIds();
        string activePid = string.IsNullOrWhiteSpace(_library.Prefs.AiProvider) ? addedIds[0] : _library.Prefs.AiProvider;
        if (!addedIds.Contains(activePid, StringComparer.OrdinalIgnoreCase))
            activePid = addedIds[0];

        if (string.IsNullOrWhiteSpace(_companionSelectedProviderId)
            || !addedIds.Contains(_companionSelectedProviderId, StringComparer.OrdinalIgnoreCase))
        {
            _companionSelectedProviderId = activePid;
        }
        if (_companionInspectorMode == CompanionInspectorMode.Prompt
            && _companionSelectedPromptId != "new"
            && !CompanionPromptsHelper.GetItems(_library.Prefs).Any(x => string.Equals(x.Id, _companionSelectedPromptId, StringComparison.Ordinal)))
        {
            _companionInspectorMode = CompanionInspectorMode.Service;
            _companionSelectedPromptId = null;
        }

        // 1. 模型服务 (macOS SettingsCard: clean selectable rows + 添加服务商)
        PageBodyStack.Children.Add(MakeSectionHeader("模型服务", dark, first: true));

        var providerRows = new List<UIElement>();
        foreach (var pid in addedIds)
        {
            string pidCap = pid;
            var preset = CompanionClient.FindPreset(pidCap);
            bool isCustom = preset is null;
            bool isLocal = preset is { NeedsKey: false };
            bool isActive = string.Equals(pidCap, activePid, StringComparison.OrdinalIgnoreCase);
            string displayName = ResolveCompanionProviderName(pidCap);
            string savedModel = ResolveCompanionProviderModel(pidCap);
            string savedKey = _library.Secrets.Get($"ai.key.{pidCap}") ?? "";
            bool hasKey = !string.IsNullOrWhiteSpace(savedKey);
            bool needsKey = !isLocal && !isCustom;
            bool isReady = isLocal || isCustom || hasKey;

            var rowGrid = new Grid { ColumnSpacing = 12 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var tile = MakeCompanionServiceTile(pidCap, isLocal ? "server" : "sparkle", dark, size: 28);
            Grid.SetColumn(tile, 0);
            rowGrid.Children.Add(tile);

            var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(L10n.Skip(new TextBlock
            {
                Text = displayName,
                FontSize = 13.5,
                FontWeight = FontWeights.Medium,
                Foreground = ThemeHelper.Brush(p.T1),
                VerticalAlignment = VerticalAlignment.Center,
            }));
            if (isCustom)
                titleRow.Children.Add(MakeCompanionPill("自定义", p.T2, dark));
            if (isActive)
                titleRow.Children.Add(isReady
                    ? MakeCompanionPill("当前使用", p.Ok, dark)
                    : MakeCompanionPill("待填密钥", p.Warn, dark));

            string modelPart = string.IsNullOrWhiteSpace(savedModel) ? L10n.T("未选择模型") : savedModel;
            string authPart = isLocal
                ? L10n.T("本机免密钥")
                : hasKey
                    ? $"{L10n.T("密钥")} {MaskCompanionKey(savedKey)}"
                    : (isCustom ? L10n.T("自定义接口") : L10n.T("未填密钥"));
            var detailTb = L10n.Skip(new TextBlock
            {
                Text = $"{modelPart} · {authPart}",
                FontSize = 11.5,
                Foreground = ThemeHelper.Brush(needsKey && !hasKey ? p.Warn : p.T2),
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            textStack.Children.Add(titleRow);
            textStack.Children.Add(detailTb);
            Grid.SetColumn(textStack, 1);
            rowGrid.Children.Add(textStack);

            providerRows.Add(MakeCompanionSelectableRow(
                $"service:{pidCap}",
                rowGrid,
                () =>
                {
                    _companionSelectedProviderId = pidCap;
                    _companionInspectorMode = CompanionInspectorMode.Service;
                    _companionEditingKeyProviderId = null;
                    SyncCompanionSelectionAndInspector(dark);
                },
                dark));
        }

        // Bottom "+ 添加服务商…" row inside the same grouped card
        int catalogPresetCount = CompanionClient.Presets.Count(x => !string.Equals(x.Id, "custom", StringComparison.OrdinalIgnoreCase));
        var addRowGrid = new Grid { ColumnSpacing = 12 };
        addRowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        addRowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addRowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var plusTile = MakeCompanionServiceTile(null, "plus", dark, size: 28, dashed: true);
        Grid.SetColumn(plusTile, 0);
        addRowGrid.Children.Add(plusTile);

        var addTextStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        addTextStack.Children.Add(new TextBlock
        {
            Text = L10n.T("添加服务商…"),
            FontSize = 13.5,
            FontWeight = FontWeights.Medium,
            Foreground = ThemeHelper.Brush(p.T2),
        });
        addTextStack.Children.Add(new TextBlock
        {
            Text = L10n.T("Claude、OpenAI、DeepSeek、Gemini、Kimi、通义千问、本机 Ollama…"),
            FontSize = 11.5,
            Foreground = ThemeHelper.Brush(p.T3),
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(addTextStack, 1);
        addRowGrid.Children.Add(addTextStack);

        var addTrailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        addTrailing.Children.Add(L10n.Skip(new TextBlock
        {
            Text = $"{catalogPresetCount}+",
            FontSize = 11.5,
            Foreground = ThemeHelper.Brush(p.T3),
            VerticalAlignment = VerticalAlignment.Center,
        }));
        addTrailing.Children.Add(YYIcons.Make("chevron-right", 12, ThemeHelper.Brush(p.T3)));
        Grid.SetColumn(addTrailing, 2);
        addRowGrid.Children.Add(addTrailing);

        providerRows.Add(MakeCompanionSelectableRow(
            null,
            addRowGrid,
            () => _ = ShowCompanionProviderCatalogDialogAsync(dark),
            dark,
            automationId: "yy.settings.companion.addProvider"));

        PageBodyStack.Children.Add(MakeCompanionGroupCard(providerRows, dark));
        PageBodyStack.Children.Add(MakeCompanionNote(
            "API 密钥仅保存在这台设备上，不同步、不上传；调用费用由服务商直接结算。播客文稿生成同样使用此处所选模型。",
            dark));

        // 2. 提问与约束 (macOS CompanionQuickPromptsSection)
        PageBodyStack.Children.Add(MakeSectionHeader("提问与约束", dark));

        var constraintRows = new List<UIElement>();
        string curGlobalPrompt = CompanionPromptsHelper.GetGlobalPrompt(_library.Prefs);
        string gpSummary = string.IsNullOrEmpty(curGlobalPrompt)
            ? L10n.T("未设置 · 统一约束回答风格")
            : L10n.T($"已设 · {curGlobalPrompt.Length} 字");

        var gpRow = new Grid { ColumnSpacing = 12 };
        gpRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        gpRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        gpRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var gpIcon = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(6),
            Background = ThemeHelper.Brush(p.Inset),
            Child = YYIcons.Make("sliders", 13.5, ThemeHelper.Brush(p.T2)),
        };
        Grid.SetColumn(gpIcon, 0);
        gpRow.Children.Add(gpIcon);

        var gpText = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        gpText.Children.Add(new TextBlock
        {
            Text = L10n.T("全局提示词"),
            FontSize = 13.5,
            FontWeight = FontWeights.Medium,
            Foreground = ThemeHelper.Brush(p.T1),
        });
        gpText.Children.Add(new TextBlock
        {
            Text = gpSummary,
            FontSize = 11.5,
            Foreground = ThemeHelper.Brush(string.IsNullOrEmpty(curGlobalPrompt) ? p.T3 : p.T2),
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(gpText, 1);
        gpRow.Children.Add(gpText);

        var gpChev = YYIcons.Make("chevron-right", 12, ThemeHelper.Brush(p.T3));
        gpChev.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(gpChev, 2);
        gpRow.Children.Add(gpChev);

        constraintRows.Add(MakeCompanionSelectableRow(
            "globalPrompt",
            gpRow,
            () =>
            {
                _companionInspectorMode = CompanionInspectorMode.GlobalPrompt;
                SyncCompanionSelectionAndInspector(dark);
            },
            dark));

        // 划词点「问书伴」
        var qpItems = CompanionPromptsHelper.GetItems(_library.Prefs);
        var selActionCombo = new ComboBox { MinWidth = 176, MaxWidth = 220 };
        var selActionOptions = new List<(string Tag, string Label)>
        {
            ("", L10n.T("先放入输入框（默认）")),
            (CompanionPromptsHelper.SelectionActionExplain, L10n.T("直接发送：结合前文解读")),
        };
        foreach (var qp in qpItems)
            selActionOptions.Add((CompanionPromptsHelper.SelectionActionPromptPrefix + qp.Id, L10n.T($"直接发送：/{qp.Command} · {qp.DisplayTitle}")));
        string curSelAction = (_library.Prefs.CompanionSelectionAction ?? "").Trim();
        int selActionIdx = 0;
        for (int i = 0; i < selActionOptions.Count; i++)
        {
            selActionCombo.Items.Add(new ComboBoxItem { Content = selActionOptions[i].Label, Tag = selActionOptions[i].Tag });
            if (string.Equals(selActionOptions[i].Tag, curSelAction, StringComparison.Ordinal))
                selActionIdx = i;
        }
        selActionCombo.SelectedIndex = selActionIdx;
        selActionCombo.SelectionChanged += (_, _) =>
        {
            if (selActionCombo.SelectedItem is ComboBoxItem ci && ci.Tag is string tag)
            {
                _library.Prefs.CompanionSelectionAction = tag;
                _library.SavePrefs();
                ShowSettingsSavedToast("已更新划词「问书伴」默认行为");
            }
        };
        constraintRows.Add(MakeCompanionStaticRow(
            "划词点「问书伴」",
            "选中正文点击「问书伴」时的默认行为",
            selActionCombo,
            dark));

        // 查阅我的划线与想法
        var includeNotesSw = new ToggleSwitch
        {
            IsOn = _library.Prefs.CompanionIncludeNotes,
            MinWidth = 0,
            OnContent = null,
            OffContent = null,
        };
        includeNotesSw.Toggled += (_, _) =>
        {
            _library.Prefs.CompanionIncludeNotes = includeNotesSw.IsOn;
            _library.SavePrefs();
        };
        constraintRows.Add(MakeCompanionStaticRow(
            "查阅我的划线与想法",
            "允许书伴在已授权阅读范围内自动检索你写下的想法与划线",
            includeNotesSw,
            dark));

        PageBodyStack.Children.Add(MakeCompanionGroupCard(constraintRows, dark));
        PageBodyStack.Children.Add(MakeCompanionNote(
            "全局提示词会自动附在每次书伴对话的系统指令后，不占聊天气泡版面。",
            dark));

        // 3. 常用提问 (macOS PromptListRow + AddPromptListRow -> edits in right inspector)
        var qpHeadRow = new Grid { Margin = new Thickness(2, 10, 0, 2) };
        qpHeadRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        qpHeadRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        qpHeadRow.Children.Add(new TextBlock
        {
            Text = L10n.T("常用提问"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeHelper.Brush(p.T2),
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (!CompanionPromptsHelper.IsDefault(_library.Prefs))
        {
            var resetQpBtn = new Button
            {
                Style = (Style)Application.Current.Resources["YYTextActionButtonStyle"],
                Content = L10n.T("恢复默认"),
                FontSize = 11.5,
                Foreground = ThemeHelper.Brush(p.T3),
                MinHeight = 22,
                Padding = new Thickness(6, 0, 6, 0),
            };
            resetQpBtn.Click += (_, _) =>
            {
                CompanionPromptsHelper.ResetDefaults(_library.Prefs);
                _library.SavePrefs();
                if (_companionInspectorMode == CompanionInspectorMode.Prompt)
                    _companionInspectorMode = CompanionInspectorMode.Service;
                ShowSettingsSavedToast("已恢复默认常用提问");
                RenderActivePage();
            };
            Grid.SetColumn(resetQpBtn, 1);
            qpHeadRow.Children.Add(resetQpBtn);
        }
        PageBodyStack.Children.Add(qpHeadRow);

        var promptRows = new List<UIElement>();
        foreach (var qp in qpItems)
        {
            var qpCap = qp;
            var pRow = new Grid { ColumnSpacing = 10 };
            pRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cmdBadge = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = ThemeHelper.Brush(p.Inset),
                Padding = new Thickness(7, 2.5, 7, 2.5),
                VerticalAlignment = VerticalAlignment.Center,
                Child = L10n.Skip(new TextBlock
                {
                    Text = $"/{qpCap.Command}",
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    FontSize = 11,
                    FontWeight = FontWeights.Medium,
                    Foreground = ThemeHelper.Brush(p.T2),
                }),
            };
            Grid.SetColumn(cmdBadge, 0);
            pRow.Children.Add(cmdBadge);

            var titleTb = L10n.Skip(new TextBlock
            {
                Text = qpCap.DisplayTitle,
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Foreground = ThemeHelper.Brush(p.T1),
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });
            Grid.SetColumn(titleTb, 1);
            pRow.Children.Add(titleTb);

            var chev = YYIcons.Make("chevron-right", 11.5, ThemeHelper.Brush(p.T3));
            chev.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(chev, 2);
            pRow.Children.Add(chev);

            promptRows.Add(MakeCompanionSelectableRow(
                $"prompt:{qpCap.Id}",
                pRow,
                () =>
                {
                    _companionSelectedPromptId = qpCap.Id;
                    _companionInspectorMode = CompanionInspectorMode.Prompt;
                    SyncCompanionSelectionAndInspector(dark);
                },
                dark));
        }

        if (qpItems.Count < CompanionPromptsHelper.MaxCount)
        {
            var addQpRow = new Grid { ColumnSpacing = 10 };
            addQpRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            addQpRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            addQpRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var plus = MakeCompanionServiceTile(null, "plus", dark, size: 22, dashed: true);
            Grid.SetColumn(plus, 0);
            addQpRow.Children.Add(plus);

            var lbl = new TextBlock
            {
                Text = L10n.T("添加常用提问"),
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Foreground = ThemeHelper.Brush(p.T2),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(lbl, 1);
            addQpRow.Children.Add(lbl);

            var trail = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            trail.Children.Add(new TextBlock
            {
                Text = L10n.T($"最多 {CompanionPromptsHelper.MaxCount} 条"),
                FontSize = 11,
                Foreground = ThemeHelper.Brush(p.T3),
                VerticalAlignment = VerticalAlignment.Center,
            });
            trail.Children.Add(YYIcons.Make("chevron-right", 11.5, ThemeHelper.Brush(p.T3)));
            Grid.SetColumn(trail, 2);
            addQpRow.Children.Add(trail);

            promptRows.Add(MakeCompanionSelectableRow(
                "prompt:new",
                addQpRow,
                () =>
                {
                    _companionSelectedPromptId = "new";
                    _companionInspectorMode = CompanionInspectorMode.Prompt;
                    SyncCompanionSelectionAndInspector(dark);
                },
                dark));
        }

        PageBodyStack.Children.Add(MakeCompanionGroupCard(promptRows, dark));
        PageBodyStack.Children.Add(MakeCompanionNote(
            "点选右侧可修改 / 指令名、短名称与提问内容；正文不限字数，在书伴输入框输入 / 即可快速触发。",
            dark));

        // 4. 省费与用量
        PageBodyStack.Children.Add(MakeSectionHeader("省费与用量", dark));

        var tierSw = new ToggleSwitch { IsOn = _library.Prefs.AiTierRoutingEnabled, MinWidth = 0, OnContent = null, OffContent = null };
        tierSw.Toggled += (_, _) => { _library.Prefs.AiTierRoutingEnabled = tierSw.IsOn; _library.SavePrefs(); };
        PageBodyStack.Children.Add(new FluentSettingsCard("批量任务自动用轻量模型", "角色识别、错字整理和章节提要优先使用轻量模型并启用缓存", "sliders", tierSw, dark: dark));

        var llmCapSeg = YYChrome.MakeSegmentedBar(
            [("0", "不限"), ("200000", "20 万"), ("500000", "50 万"), ("1000000", "100 万")],
            _library.Prefs.AiDailyLlmTokenCap.ToString(),
            s =>
            {
                _library.Prefs.AiDailyLlmTokenCap = long.TryParse(s, out long v) ? v : 0;
                _library.SavePrefs();
                RenderActivePage();
            },
            dark,
            fontSize: 11.5,
            height: 28);
        PageBodyStack.Children.Add(new FluentSettingsCard("每日用量上限", "达到后自动暂停后台批量任务", "lock", llmCapSeg, dark: dark));

        var today = _library.Usage.GetToday();
        var snap30 = _library.Usage.Snapshot30Days();
        PageBodyStack.Children.Add(new FluentSettingsCard(
            "Token 用量",
            $"今日 {today.Requests} 次请求（{CompanionUsageLedger.FormatCount(today.TotalTokens)} tokens）· 近 30 天累计 {CompanionUsageLedger.FormatCount(snap30.TotalTokens)} tokens",
            "clock",
            dark: dark));

        // Finally render the right inspector column for the selected item
        RenderCompanionInspector(dark);
    }

    private static UIElement MakeCompanionStaticRow(string title, string detail, FrameworkElement trailing, bool dark)
    {
        var p = ThemeHelper.Palette(dark);
        var grid = new Grid { ColumnSpacing = 12, Padding = new Thickness(14, 11, 14, 11) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var stack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new TextBlock
        {
            Text = L10n.T(title),
            FontSize = 13.5,
            FontWeight = FontWeights.Medium,
            Foreground = ThemeHelper.Brush(p.T1),
            TextWrapping = TextWrapping.Wrap,
        });
        stack.Children.Add(new TextBlock
        {
            Text = L10n.T(detail),
            FontSize = 11.5,
            Foreground = ThemeHelper.Brush(p.T2),
            TextWrapping = TextWrapping.Wrap,
        });
        Grid.SetColumn(stack, 0);
        grid.Children.Add(stack);

        trailing.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(trailing, 1);
        grid.Children.Add(trailing);
        return grid;
    }

    // ---------- Right Column Inspector: 1:1 macOS CompanionInspector ----------

    private void RenderCompanionInspector(bool dark)
    {
        InspectorStack.Children.Clear();

        switch (_companionInspectorMode)
        {
            case CompanionInspectorMode.Models:
                RenderCompanionModelsInspector(ResolveInspectedProviderId(), dark);
                break;
            case CompanionInspectorMode.GlobalPrompt:
                RenderCompanionGlobalPromptInspector(dark);
                break;
            case CompanionInspectorMode.Prompt:
                RenderCompanionPromptInspector(_companionSelectedPromptId ?? "new", dark);
                break;
            default:
                RenderCompanionServiceInspector(ResolveInspectedProviderId(), dark);
                break;
        }
    }

    private string ResolveInspectedProviderId()
    {
        var added = CollectAddedCompanionProviderIds();
        if (!string.IsNullOrWhiteSpace(_companionSelectedProviderId)
            && added.Contains(_companionSelectedProviderId, StringComparer.OrdinalIgnoreCase))
            return _companionSelectedProviderId;
        if (!string.IsNullOrWhiteSpace(_library.Prefs.AiProvider)
            && added.Contains(_library.Prefs.AiProvider, StringComparer.OrdinalIgnoreCase))
            return _library.Prefs.AiProvider;
        return added[0];
    }

    private static Grid MakeInspectorHeader(string title, string detail, FrameworkElement leading, bool dark, FrameworkElement? trailing = null)
    {
        var p = ThemeHelper.Palette(dark);
        var grid = new Grid { ColumnSpacing = 10, Margin = new Thickness(2, 0, 2, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(leading, 0);
        grid.Children.Add(leading);

        var stack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(L10n.Skip(new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeHelper.Brush(p.T1),
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        }));
        stack.Children.Add(new TextBlock
        {
            Text = L10n.T(detail),
            FontSize = 11.5,
            Foreground = ThemeHelper.Brush(p.T3),
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(stack, 1);
        grid.Children.Add(stack);

        if (trailing is not null)
        {
            trailing.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(trailing, 2);
            grid.Children.Add(trailing);
        }
        return grid;
    }

    private void RenderCompanionServiceInspector(string pid, bool dark)
    {
        var p = ThemeHelper.Palette(dark);
        var tc = ThemeHelper.TintColors(_library.Prefs.Tint, dark);
        var addedIds = CollectAddedCompanionProviderIds();
        var preset = CompanionClient.FindPreset(pid);
        bool isCustom = preset is null;
        bool isLocal = preset is { NeedsKey: false };
        bool needsKey = !isLocal && !isCustom;
        bool isActive = string.Equals(_library.Prefs.AiProvider, pid, StringComparison.OrdinalIgnoreCase);
        string displayName = ResolveCompanionProviderName(pid);
        string savedKey = _library.Secrets.Get($"ai.key.{pid}") ?? "";
        bool hasKey = !string.IsNullOrWhiteSpace(savedKey);
        string savedUrl = ResolveCompanionProviderUrl(pid);
        string savedModel = ResolveCompanionProviderModel(pid);
        bool isReady = IsCompanionProviderReady(pid);

        // Header
        Button? renameBtn = null;
        if (isCustom)
        {
            renameBtn = new Button
            {
                Style = (Style)Application.Current.Resources["YYTextActionButtonStyle"],
                Content = L10n.T("重命名"),
                FontSize = 11.5,
                MinHeight = 24,
                Padding = new Thickness(6, 0, 6, 0),
            };
            renameBtn.Click += async (_, _) =>
            {
                if (RootGrid.XamlRoot is not { } xr) return;
                string? nn = await YYChrome.ShowPromptAsync(
                    xr, dark, "重命名服务商", initialText: displayName, confirmText: "保存", tint: _library.Prefs.Tint);
                if (_disposed || string.IsNullOrWhiteSpace(nn)) return;
                _library.Prefs.AiCustomProviderNames[pid] = nn.Trim();
                _library.SavePrefs();
                RenderActivePage();
            };
        }

        string headerDetail = isActive
            ? (isReady ? "当前使用" : "待填密钥")
            : (isLocal ? "本机服务" : (isCustom ? "自定义接口" : "已添加的服务商"));
        InspectorStack.Children.Add(MakeInspectorHeader(
            displayName,
            headerDetail,
            MakeCompanionServiceTile(pid, isLocal ? "server" : "sparkle", dark, size: 30),
            dark,
            trailing: renameBtn));

        // Card 1: 模型 + 设为当前服务 (1:1 macOS ServicePanel top PanelCard)
        var modelRowContent = new Grid { ColumnSpacing = 8 };
        modelRowContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        modelRowContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        modelRowContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        modelRowContent.Children.Add(new TextBlock
        {
            Text = L10n.T("模型"),
            FontSize = 12.5,
            Foreground = ThemeHelper.Brush(p.T1),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var modelValueTb = L10n.Skip(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(savedModel) ? L10n.T("选择…") : savedModel,
            FontSize = 12,
            Foreground = ThemeHelper.Brush(string.IsNullOrWhiteSpace(savedModel) ? p.T3 : p.T2),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(modelValueTb, 1);
        modelRowContent.Children.Add(modelValueTb);
        var modelChev = YYIcons.Make("chevron-right", 11, ThemeHelper.Brush(p.T3));
        modelChev.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(modelChev, 2);
        modelRowContent.Children.Add(modelChev);

        var modelRow = MakeCompanionSelectableRow(
            null,
            modelRowContent,
            () =>
            {
                _companionInspectorMode = CompanionInspectorMode.Models;
                RenderCompanionInspector(dark);
                UiTypography.ApplyTree(InspectorStack);
                L10n.ApplyTree(InspectorStack);
            },
            dark,
            automationId: "yy.settings.companion.modelRow",
            innerPadding: new Thickness(10, 8, 10, 8));

        var activeRowGrid = new Grid { ColumnSpacing = 8, Padding = new Thickness(14, 9, 12, 9) };
        activeRowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        activeRowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        activeRowGrid.Children.Add(new TextBlock
        {
            Text = L10n.T("设为当前服务"),
            FontSize = 12.5,
            Foreground = ThemeHelper.Brush(p.T1),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var activeSw = new ToggleSwitch
        {
            IsOn = isActive && isReady,
            IsEnabled = isReady && !isActive,
            MinWidth = 0,
            OnContent = null,
            OffContent = null,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(activeSw, "yy.settings.companion.setActive");
        activeSw.Toggled += (_, _) =>
        {
            if (!activeSw.IsOn || isActive || !IsCompanionProviderReady(pid)) return;
            SwitchCompanionProvider(pid);
            ShowSettingsSavedToast($"已切换至「{displayName}」");
            RenderActivePage();
        };
        Grid.SetColumn(activeSw, 1);
        activeRowGrid.Children.Add(activeSw);

        InspectorStack.Children.Add(MakeCompanionGroupCard([modelRow, activeRowGrid], dark));

        // Optional OpenRouter OAuth sign-in card
        if (string.Equals(pid, "openrouter", StringComparison.OrdinalIgnoreCase))
        {
            var orRow = new Grid { ColumnSpacing = 8, Padding = new Thickness(12, 9, 12, 9) };
            orRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            orRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            orRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var orGlobe = YYIcons.Make("globe", 14, ThemeHelper.Brush(p.T2));
            orGlobe.VerticalAlignment = VerticalAlignment.Center;
            orRow.Children.Add(orGlobe);

            var orTitle = new TextBlock
            {
                Text = L10n.T("用 OpenRouter 账号登录"),
                FontSize = 12.5,
                Foreground = ThemeHelper.Brush(p.T1),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(orTitle, 1);
            orRow.Children.Add(orTitle);

            var orActs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            var orCancelBtn = new Button
            {
                Style = (Style)Application.Current.Resources["YYTextActionButtonStyle"],
                Content = L10n.T("取消"),
                FontSize = 11.5,
                MinHeight = 24,
                Visibility = Visibility.Collapsed,
            };
            orCancelBtn.Click += (_, _) => { try { _openRouterAuthCts?.Cancel(); } catch { } };
            var orSignBtn = new Button
            {
                Style = (Style)Application.Current.Resources["YYFluentSoftAccentButtonStyle"],
                Content = YYChrome.MakeOpenContent("登录", dark, iconSize: 8, fontSize: 11.5),
                Height = 26,
                MinHeight = 26,
                Padding = new Thickness(10, 0, 10, 0),
            };
            orSignBtn.Click += async (_, _) =>
            {
                try { _openRouterAuthCts?.Cancel(); _openRouterAuthCts?.Dispose(); } catch { }
                var cts = new CancellationTokenSource();
                _openRouterAuthCts = cts;
                orSignBtn.IsEnabled = false;
                orSignBtn.Content = L10n.T("等待授权…");
                orCancelBtn.Visibility = Visibility.Visible;
                try
                {
                    string gotKey = await CompanionClient.SignInWithOpenRouterAsync(cts.Token);
                    if (_disposed) return;
                    _library.Secrets.Set("ai.key.openrouter", gotKey);
                    if (!_library.Prefs.ConfiguredAiProviders.Contains("openrouter", StringComparer.OrdinalIgnoreCase))
                        _library.Prefs.ConfiguredAiProviders.Insert(0, "openrouter");
                    _library.SavePrefs();
                    _companionEditingKeyProviderId = null;
                    _ownerWindow.ShowToast("OpenRouter 账号授权成功，已加密保存 API 密钥");
                }
                catch (OperationCanceledException)
                {
                    if (!_disposed) _ownerWindow.ShowToast("已取消 OpenRouter 授权");
                }
                catch (Exception ex)
                {
                    if (!_disposed) _ownerWindow.ShowToast(UserErrorFormatter.Format(ex, "OpenRouter 授权失败，请重试"));
                }
                finally
                {
                    if (ReferenceEquals(_openRouterAuthCts, cts))
                    {
                        try { cts.Dispose(); } catch { }
                        _openRouterAuthCts = null;
                    }
                    orSignBtn.IsEnabled = true;
                    orSignBtn.Content = YYChrome.MakeOpenContent("登录", dark, iconSize: 8, fontSize: 11.5);
                    orCancelBtn.Visibility = Visibility.Collapsed;
                    if (!_disposed && _activePage == "companion") RenderActivePage();
                }
            };
            orActs.Children.Add(orCancelBtn);
            orActs.Children.Add(orSignBtn);
            Grid.SetColumn(orActs, 2);
            orRow.Children.Add(orActs);

            InspectorStack.Children.Add(MakeCompanionGroupCard([orRow], dark));
        }

        // Card 2: Credentials & Endpoint (macOS ServiceKeyCard + 轻量模型)
        bool editingKey = string.Equals(_companionEditingKeyProviderId, pid, StringComparison.OrdinalIgnoreCase)
            || (needsKey && !hasKey);
        var credRows = new List<UIElement>();

        if (!editingKey)
        {
            var keyDisplay = new Grid { ColumnSpacing = 8 };
            keyDisplay.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            keyDisplay.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            keyDisplay.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            keyDisplay.Children.Add(new TextBlock
            {
                Text = L10n.T("密钥"),
                FontSize = 12.5,
                Foreground = ThemeHelper.Brush(p.T1),
                VerticalAlignment = VerticalAlignment.Center,
            });
            var maskedTb = L10n.Skip(new TextBlock
            {
                Text = hasKey ? MaskCompanionKey(savedKey) : L10n.T("选填"),
                FontSize = 11.5,
                Foreground = ThemeHelper.Brush(hasKey ? p.T2 : p.T3),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (hasKey) maskedTb.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            Grid.SetColumn(maskedTb, 1);
            keyDisplay.Children.Add(maskedTb);
            var keyChev = YYIcons.Make("chevron-right", 11, ThemeHelper.Brush(p.T3));
            keyChev.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(keyChev, 2);
            keyDisplay.Children.Add(keyChev);

            credRows.Add(MakeCompanionSelectableRow(
                null,
                keyDisplay,
                () =>
                {
                    _companionEditingKeyProviderId = pid;
                    RenderCompanionInspector(dark);
                    UiTypography.ApplyTree(InspectorStack);
                    L10n.ApplyTree(InspectorStack);
                },
                dark,
                innerPadding: new Thickness(10, 8, 10, 8)));
        }
        else
        {
            var keyEditor = new StackPanel { Spacing = 6, Padding = new Thickness(12, 10, 12, 10) };
            var keyHeader = new Grid();
            keyHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            keyHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            keyHeader.Children.Add(new TextBlock
            {
                Text = L10n.T("API 密钥"),
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = ThemeHelper.Brush(p.T1),
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (!string.IsNullOrWhiteSpace(preset?.KeyUrl))
            {
                string keyUrl = preset.KeyUrl;
                var getKeyBtn = new Button
                {
                    Style = (Style)Application.Current.Resources["YYTextActionButtonStyle"],
                    Content = L10n.T("获取 ↗"),
                    FontSize = 11,
                    MinHeight = 20,
                    Padding = new Thickness(4, 0, 4, 0),
                };
                ToolTipService.SetToolTip(getKeyBtn, L10n.T("在浏览器打开服务商控制台获取 API 密钥"));
                getKeyBtn.Click += (_, _) =>
                {
                    try { Process.Start(new ProcessStartInfo(keyUrl) { UseShellExecute = true }); } catch { }
                };
                Grid.SetColumn(getKeyBtn, 1);
                keyHeader.Children.Add(getKeyBtn);
            }
            keyEditor.Children.Add(keyHeader);

            var keyBox = new PasswordBox
            {
                Style = (Style)Application.Current.Resources["YYCompactPasswordBoxStyle"],
                HorizontalAlignment = HorizontalAlignment.Stretch,
                PlaceholderText = hasKey
                    ? L10n.T("粘贴新密钥")
                    : (string.IsNullOrWhiteSpace(preset?.KeyHint) ? "sk-…" : preset.KeyHint),
            };
            keyEditor.Children.Add(keyBox);

            var keyActRow = new Grid { ColumnSpacing = 6 };
            keyActRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            keyActRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            keyActRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var forceBtn = new Button
            {
                Style = (Style)Application.Current.Resources["YYTextActionButtonStyle"],
                Content = L10n.T("仍要保存"),
                FontSize = 11,
                Foreground = ThemeHelper.Brush(p.T3),
                MinHeight = 26,
                Padding = new Thickness(4, 0, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Visibility = Visibility.Collapsed,
            };
            forceBtn.Click += (_, _) =>
            {
                string raw = (keyBox.Password ?? "").Trim();
                if (string.IsNullOrEmpty(raw)) return;
                _library.Secrets.Set($"ai.key.{pid}", raw);
                if (!_library.Prefs.ConfiguredAiProviders.Contains(pid, StringComparer.OrdinalIgnoreCase))
                {
                    _library.Prefs.ConfiguredAiProviders.Add(pid);
                    _library.SavePrefs();
                }
                _companionEditingKeyProviderId = null;
                ShowSettingsSavedToast("已保存密钥");
                RenderActivePage();
            };
            Grid.SetColumn(forceBtn, 0);
            keyActRow.Children.Add(forceBtn);

            if (hasKey)
            {
                var cancelKeyBtn = new Button
                {
                    Style = (Style)Application.Current.Resources["YYTextActionButtonStyle"],
                    Content = L10n.T("取消"),
                    FontSize = 11.5,
                    MinHeight = 26,
                    Padding = new Thickness(8, 0, 8, 0),
                };
                cancelKeyBtn.Click += (_, _) =>
                {
                    _companionEditingKeyProviderId = null;
                    RenderCompanionInspector(dark);
                    UiTypography.ApplyTree(InspectorStack);
                    L10n.ApplyTree(InspectorStack);
                };
                Grid.SetColumn(cancelKeyBtn, 1);
                keyActRow.Children.Add(cancelKeyBtn);
            }

            var keyErrTb = new TextBlock
            {
                FontSize = 11,
                Foreground = ThemeHelper.Brush(p.Danger),
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed,
            };

            var verifySaveBtn = new Button
            {
                Style = (Style)Application.Current.Resources["YYFluentAccentButtonStyle"],
                Content = L10n.T("验证并保存"),
                FontSize = 11.5,
                Height = 26,
                MinHeight = 26,
                Padding = new Thickness(12, 0, 12, 0),
            };
            async Task VerifyAndSaveKeyAsync()
            {
                string raw = (keyBox.Password ?? "").Trim();
                if (string.IsNullOrEmpty(raw))
                {
                    if (!needsKey)
                    {
                        _library.Secrets.Set($"ai.key.{pid}", "");
                        _companionEditingKeyProviderId = null;
                        RenderActivePage();
                    }
                    else
                    {
                        keyErrTb.Text = L10n.T("请先填写 API 密钥");
                        keyErrTb.Visibility = Visibility.Visible;
                    }
                    return;
                }
                verifySaveBtn.IsEnabled = false;
                verifySaveBtn.Content = L10n.T("正在验证…");
                keyErrTb.Visibility = Visibility.Collapsed;
                forceBtn.Visibility = Visibility.Collapsed;
                var sw = Stopwatch.StartNew();
                try
                {
                    string testUrl = ResolveCompanionProviderUrl(pid);
                    string testModel = ResolveCompanionProviderModel(pid);
                    try
                    {
                        var fetched = await _library.Companion.FetchModelListAsync(pid, testUrl, raw);
                        if (fetched.Models.Length > 0
                            && (string.IsNullOrEmpty(testModel)
                                || (string.Equals(testModel, preset?.DefaultModel, StringComparison.OrdinalIgnoreCase)
                                    && !fetched.Models.Contains(testModel, StringComparer.OrdinalIgnoreCase)))
                            && !string.IsNullOrWhiteSpace(fetched.SuggestedModel))
                        {
                            testModel = fetched.SuggestedModel;
                        }
                    }
                    catch { }

                    var (ok, msg) = await _library.Companion.TestProviderAsync(pid, testUrl, testModel, raw);
                    sw.Stop();
                    if (_disposed) return;
                    if (ok)
                    {
                        _library.Secrets.Set($"ai.key.{pid}", raw);
                        if (!string.IsNullOrEmpty(testModel) && !string.Equals(testModel, savedModel, StringComparison.Ordinal))
                            SaveCompanionProviderModel(pid, testModel);
                        if (!_library.Prefs.ConfiguredAiProviders.Contains(pid, StringComparer.OrdinalIgnoreCase))
                        {
                            _library.Prefs.ConfiguredAiProviders.Add(pid);
                            _library.SavePrefs();
                        }
                        _companionEditingKeyProviderId = null;
                        _companionTestStates[pid] = new CompanionTestState(false, true, L10n.T($"正常 · {sw.Elapsed.TotalSeconds:0.0} 秒"));
                        ShowSettingsSavedToast($"「{displayName}」密钥验证通过并已保存");
                        RenderActivePage();
                    }
                    else
                    {
                        keyErrTb.Text = msg;
                        keyErrTb.Visibility = Visibility.Visible;
                        forceBtn.Visibility = Visibility.Visible;
                        verifySaveBtn.IsEnabled = true;
                        verifySaveBtn.Content = L10n.T("验证并保存");
                    }
                }
                catch (Exception ex)
                {
                    if (_disposed) return;
                    keyErrTb.Text = CompanionClient.FormatErrorMessage(ex);
                    keyErrTb.Visibility = Visibility.Visible;
                    forceBtn.Visibility = Visibility.Visible;
                    verifySaveBtn.IsEnabled = true;
                    verifySaveBtn.Content = L10n.T("验证并保存");
                }
            }

            verifySaveBtn.Click += (_, _) => _ = VerifyAndSaveKeyAsync();
            keyBox.KeyDown += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter)
                {
                    e.Handled = true;
                    _ = VerifyAndSaveKeyAsync();
                }
                else if (e.Key == Windows.System.VirtualKey.Escape && hasKey)
                {
                    e.Handled = true;
                    _companionEditingKeyProviderId = null;
                    RenderCompanionInspector(dark);
                    UiTypography.ApplyTree(InspectorStack);
                    L10n.ApplyTree(InspectorStack);
                }
            };
            Grid.SetColumn(verifySaveBtn, 2);
            keyActRow.Children.Add(verifySaveBtn);
            keyEditor.Children.Add(keyActRow);
            keyEditor.Children.Add(keyErrTb);
            credRows.Add(keyEditor);
        }

        // 接口地址 row
        var urlSection = new StackPanel { Spacing = 5, Padding = new Thickness(12, 9, 12, 10) };
        var urlHead = new Grid();
        urlHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        urlHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        urlHead.Children.Add(new TextBlock
        {
            Text = L10n.T("接口地址"),
            FontSize = 12,
            Foreground = ThemeHelper.Brush(p.T1),
            VerticalAlignment = VerticalAlignment.Center,
        });
        string presetDefaultUrl = preset?.BaseUrl ?? "";
        if (!string.IsNullOrEmpty(presetDefaultUrl)
            && !string.Equals(savedUrl.TrimEnd('/'), presetDefaultUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
        {
            var resetUrlBtn = new Button
            {
                Style = (Style)Application.Current.Resources["YYTextActionButtonStyle"],
                Content = L10n.T("恢复默认"),
                FontSize = 11,
                Foreground = ThemeHelper.Brush(tc.Accent),
                MinHeight = 20,
                Padding = new Thickness(4, 0, 4, 0),
            };
            resetUrlBtn.Click += (_, _) =>
            {
                SaveCompanionProviderUrl(pid, presetDefaultUrl);
                ShowSettingsSavedToast("已恢复默认接口地址");
                RenderActivePage();
            };
            Grid.SetColumn(resetUrlBtn, 1);
            urlHead.Children.Add(resetUrlBtn);
        }
        urlSection.Children.Add(urlHead);

        var urlBox = new TextBox
        {
            Style = (Style)Application.Current.Resources["YYSingleLineTextBoxStyle"],
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 11.5,
            Text = savedUrl,
            PlaceholderText = string.IsNullOrEmpty(presetDefaultUrl) ? "https://api.openai.com/v1" : presetDefaultUrl,
        };
        urlBox.TextChanged += (_, _) => SaveCompanionProviderUrl(pid, urlBox.Text ?? "");
        urlSection.Children.Add(urlBox);
        credRows.Add(urlSection);

        // 轻量模型 row
        var fastSection = new StackPanel { Spacing = 5, Padding = new Thickness(12, 9, 12, 10) };
        var fastHead = new Grid();
        fastHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fastHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        fastHead.Children.Add(new TextBlock
        {
            Text = L10n.T("轻量模型"),
            FontSize = 12,
            Foreground = ThemeHelper.Brush(p.T1),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var fastHint = new TextBlock
        {
            Text = L10n.T("提要与认人"),
            FontSize = 10.5,
            Foreground = ThemeHelper.Brush(p.T3),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(fastHint, 1);
        fastHead.Children.Add(fastHint);
        fastSection.Children.Add(fastHead);

        string defaultFast = preset?.DefaultFastModel ?? "";
        var fastModelBox = new TextBox
        {
            Style = (Style)Application.Current.Resources["YYSingleLineTextBoxStyle"],
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 11.5,
            Text = _library.Prefs.AiProviderFastModels.GetValueOrDefault(pid, ""),
            PlaceholderText = string.IsNullOrWhiteSpace(defaultFast) ? L10n.T("留空则自动跟随主力模型") : defaultFast,
        };
        fastModelBox.TextChanged += (_, _) =>
        {
            string val = (fastModelBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(val)) _library.Prefs.AiProviderFastModels.Remove(pid);
            else _library.Prefs.AiProviderFastModels[pid] = val;
            _library.SavePrefs();
        };
        fastSection.Children.Add(fastModelBox);
        credRows.Add(fastSection);

        InspectorStack.Children.Add(MakeCompanionGroupCard(credRows, dark));
        if (editingKey)
        {
            InspectorStack.Children.Add(MakeCompanionNote(
                hasKey
                    ? "输入新密钥后点击「验证并保存」或按回车；验证通过后才会替换，按 Esc 取消。"
                    : "API 密钥仅在本机加密保存，验证通过后即可启用此服务商。",
                dark));
        }

        // Card 3: 检查连接 (1:1 macOS green waveform-ecg row)
        _companionTestStates.TryGetValue(pid, out var testState);
        var checkStack = new StackPanel { Spacing = 6 };
        var checkRow = new Grid { ColumnSpacing = 8 };
        checkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        checkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        checkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var ecgIcon = YYIcons.Make("waveform-ecg", 14, ThemeHelper.Brush(p.Ok));
        ecgIcon.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(ecgIcon, 0);
        checkRow.Children.Add(ecgIcon);

        var checkLbl = new TextBlock
        {
            Text = L10n.T("检查连接"),
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            Foreground = ThemeHelper.Brush(p.Ok),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(checkLbl, 1);
        checkRow.Children.Add(checkLbl);

        if (testState is { Checking: true })
        {
            var ring = new ProgressRing { Width = 14, Height = 14, IsActive = true, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(ring, 2);
            checkRow.Children.Add(ring);
        }
        else if (testState is { Ok: true, StatusText.Length: > 0 })
        {
            var okPill = MakeCompanionPill(testState.StatusText, p.Ok, dark);
            Grid.SetColumn(okPill, 2);
            checkRow.Children.Add(okPill);
        }
        else if (!isReady)
        {
            var unready = new TextBlock
            {
                Text = L10n.T(string.IsNullOrWhiteSpace(savedModel) ? "先选模型" : "未填写完整"),
                FontSize = 11,
                Foreground = ThemeHelper.Brush(p.T3),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(unready, 2);
            checkRow.Children.Add(unready);
        }
        checkStack.Children.Add(checkRow);

        if (testState is { Ok: false, StatusText.Length: > 0 })
        {
            checkStack.Children.Add(new TextBlock
            {
                Text = testState.StatusText,
                FontSize = 11,
                Foreground = ThemeHelper.Brush(p.Danger),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        var checkCardRow = MakeCompanionSelectableRow(
            null,
            checkStack,
            () =>
            {
                if (!IsCompanionProviderReady(pid)) return;
                if (_companionTestStates.TryGetValue(pid, out var curSt) && curSt.Checking) return;
                _ = RunCompanionConnectionCheckAsync(pid, dark);
            },
            dark,
            automationId: "yy.settings.companion.checkConnection",
            innerPadding: new Thickness(10, 9, 10, 9));
        InspectorStack.Children.Add(MakeCompanionGroupCard([checkCardRow], dark));

        // Card 4: 移除 (1:1 macOS PanelDestructive + confirmation dialog!)
        if (addedIds.Count > 1 || isCustom || hasKey)
        {
            var rmText = new TextBlock
            {
                Text = L10n.T($"移除 {displayName}"),
                FontSize = 12.5,
                Foreground = ThemeHelper.Brush(p.Danger),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var rmRow = MakeCompanionSelectableRow(
                null,
                rmText,
                () => _ = ConfirmAndRemoveCompanionProviderAsync(pid, displayName, isCustom, dark),
                dark,
                automationId: "yy.settings.companion.removeProvider",
                innerPadding: new Thickness(10, 9, 10, 9));
            InspectorStack.Children.Add(MakeCompanionGroupCard([rmRow], dark));
        }
    }

    private async Task RunCompanionConnectionCheckAsync(string pid, bool dark)
    {
        _companionTestStates[pid] = new CompanionTestState(true, null, null);
        RenderCompanionInspector(dark);
        UiTypography.ApplyTree(InspectorStack);
        L10n.ApplyTree(InspectorStack);

        var sw = Stopwatch.StartNew();
        try
        {
            string url = ResolveCompanionProviderUrl(pid);
            string model = ResolveCompanionProviderModel(pid);
            string key = _library.Secrets.Get($"ai.key.{pid}") ?? "";
            var (ok, msg) = await _library.Companion.TestProviderAsync(pid, url, model, key);
            sw.Stop();
            if (_disposed) return;
            _companionTestStates[pid] = ok
                ? new CompanionTestState(false, true, L10n.T($"正常 · {sw.Elapsed.TotalSeconds:0.0} 秒"))
                : new CompanionTestState(false, false, msg);
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            _companionTestStates[pid] = new CompanionTestState(false, false, CompanionClient.FormatErrorMessage(ex));
        }

        if (!_disposed && _activePage == "companion")
        {
            RenderCompanionInspector(dark);
            UiTypography.ApplyTree(InspectorStack);
            L10n.ApplyTree(InspectorStack);
        }
    }

    private async Task ConfirmAndRemoveCompanionProviderAsync(string pid, string displayName, bool isCustom, bool dark)
    {
        if (RootGrid.XamlRoot is not { } xr) return;
        bool confirmed = await YYChrome.ShowConfirmAsync(
            xr,
            dark,
            $"移除「{displayName}」？",
            "对应的 API 密钥也将一并删除。",
            confirmText: "移除",
            cancelText: "取消",
            destructive: true,
            tint: _library.Prefs.Tint);
        if (_disposed || !confirmed) return;

        bool wasActive = string.Equals(_library.Prefs.AiProvider, pid, StringComparison.OrdinalIgnoreCase);
        _library.Prefs.ConfiguredAiProviders.RemoveAll(x => string.Equals(x, pid, StringComparison.OrdinalIgnoreCase));
        _library.Secrets.Set($"ai.key.{pid}", "");
        _companionTestStates.Remove(pid);
        if (isCustom)
        {
            _library.Prefs.AiCustomProviderNames.Remove(pid);
            _library.Prefs.AiProviderUrls.Remove(pid);
            _library.Prefs.AiProviderModels.Remove(pid);
            _library.Prefs.AiProviderFastModels.Remove(pid);
        }

        var remaining = CollectAddedCompanionProviderIds();
        if (wasActive)
        {
            string nextId = remaining.FirstOrDefault(x => !string.Equals(x, pid, StringComparison.OrdinalIgnoreCase) && IsCompanionProviderReady(x))
                ?? remaining.FirstOrDefault(x => !string.Equals(x, pid, StringComparison.OrdinalIgnoreCase))
                ?? "deepseek";
            SwitchCompanionProvider(nextId);
            _companionSelectedProviderId = nextId;
        }
        else
        {
            _library.SavePrefs();
            _companionSelectedProviderId = remaining.FirstOrDefault(x => !string.Equals(x, pid, StringComparison.OrdinalIgnoreCase));
        }

        _companionEditingKeyProviderId = null;
        _companionInspectorMode = CompanionInspectorMode.Service;
        ShowSettingsSavedToast($"已移除「{displayName}」");
        RenderActivePage();
    }

    // ---------- Right Column: In-place ModelList (1:1 macOS ModelList) ----------

    private void RenderCompanionModelsInspector(string pid, bool dark)
    {
        var p = ThemeHelper.Palette(dark);
        var tc = ThemeHelper.TintColors(_library.Prefs.Tint, dark);
        var preset = CompanionClient.FindPreset(pid);
        string displayName = ResolveCompanionProviderName(pid);
        string currentModel = ResolveCompanionProviderModel(pid);
        int loadGen = ++_companionModelsLoadGen;

        var liveModels = new List<string>(_library.Companion.GetCachedModels(pid));
        string? selectedMaker = null;

        // Top bar: ‹ back + logo + 选择模型 + refresh
        var headGrid = new Grid { ColumnSpacing = 6 };
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var backBtn = new Button
        {
            Style = (Style)Application.Current.Resources["YYTextActionButtonStyle"],
            Width = 26,
            Height = 26,
            MinWidth = 26,
            MinHeight = 26,
            Padding = new Thickness(0),
            Content = YYIcons.Make("chevron-left", 12, ThemeHelper.Brush(p.T2)),
        };
        ToolTipService.SetToolTip(backBtn, L10n.T($"回到 {displayName}"));
        backBtn.Click += (_, _) =>
        {
            _companionInspectorMode = CompanionInspectorMode.Service;
            RenderCompanionInspector(dark);
            UiTypography.ApplyTree(InspectorStack);
            L10n.ApplyTree(InspectorStack);
        };
        Grid.SetColumn(backBtn, 0);
        headGrid.Children.Add(backBtn);

        var logo = MakeCompanionServiceTile(pid, preset is { NeedsKey: false } ? "server" : "sparkle", dark, size: 22);
        Grid.SetColumn(logo, 1);
        headGrid.Children.Add(logo);

        var titleTb = new TextBlock
        {
            Text = L10n.T("选择模型"),
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeHelper.Brush(p.T1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(titleTb, 2);
        headGrid.Children.Add(titleTb);

        var refreshBtn = new Button
        {
            Style = (Style)Application.Current.Resources["YYTextActionButtonStyle"],
            Width = 26,
            Height = 26,
            MinWidth = 26,
            MinHeight = 26,
            Padding = new Thickness(0),
            Content = YYIcons.Make("refresh", 12.5, ThemeHelper.Brush(p.T2)),
        };
        ToolTipService.SetToolTip(refreshBtn, L10n.T("刷新模型列表"));
        Grid.SetColumn(refreshBtn, 3);
        headGrid.Children.Add(refreshBtn);
        InspectorStack.Children.Add(headGrid);

        // Search input
        var searchBox = YYChrome.MakeSearchBox("搜模型名或输入模型 ID 按回车");
        InspectorStack.Children.Add(searchBox);

        var statusTb = new TextBlock
        {
            FontSize = 11,
            Foreground = ThemeHelper.Brush(p.T3),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, -4, 2, 0),
        };
        InspectorStack.Children.Add(statusTb);

        var makerBarHost = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Visibility = Visibility.Collapsed,
        };
        InspectorStack.Children.Add(makerBarHost);

        var listHost = new StackPanel { Spacing = 8 };
        InspectorStack.Children.Add(listHost);

        void ChooseModel(string modelId)
        {
            string clean = (modelId ?? "").Trim();
            if (string.IsNullOrEmpty(clean)) return;
            SaveCompanionProviderModel(pid, clean);
            _companionInspectorMode = CompanionInspectorMode.Service;
            ShowSettingsSavedToast($"模型已设为 {clean}");
            RenderActivePage();
        }

        void RebuildModels()
        {
            if (_disposed || loadGen != _companionModelsLoadGen) return;
            listHost.Children.Clear();
            string query = (searchBox.Text ?? "").Trim();

            var pool = new List<string>();
            var poolSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddPool(string? m)
            {
                if (!string.IsNullOrWhiteSpace(m) && poolSet.Add(m.Trim()))
                    pool.Add(m.Trim());
            }

            AddPool(currentModel);
            foreach (var st in _library.Prefs.StarredAiModels)
            {
                string pref = pid + ":";
                if (st.StartsWith(pref, StringComparison.OrdinalIgnoreCase)) AddPool(st[pref.Length..]);
            }
            if (_library.Prefs.AiRecentModels.TryGetValue(pid, out var recents))
                foreach (var r in recents) AddPool(r);
            AddPool(preset?.DefaultModel);
            AddPool(preset?.DefaultFastModel);
            foreach (var m in liveModels) AddPool(m);

            // Build maker filter chips when >= 2 makers exist
            var makerCounts = pool
                .GroupBy(CompanionClient.InferModelMaker, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Key != "其他")
                .OrderByDescending(g => g.Count())
                .ToList();
            if (string.IsNullOrEmpty(query) && makerCounts.Count >= 2)
            {
                var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
                void AddChip(string? makerKey, string label, int count)
                {
                    bool active = string.Equals(selectedMaker, makerKey, StringComparison.OrdinalIgnoreCase);
                    var chip = new Button
                    {
                        Style = (Style)Application.Current.Resources[active ? "YYFluentActiveButtonStyle" : "YYFluentButtonStyle"],
                        Height = 24,
                        MinHeight = 24,
                        Padding = new Thickness(8, 0, 8, 0),
                        FontSize = 11,
                        Content = L10n.Skip(new TextBlock
                        {
                            Text = $"{label} {count}",
                            FontSize = 11,
                            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                        }),
                    };
                    chip.Click += (_, _) =>
                    {
                        selectedMaker = active ? null : makerKey;
                        RebuildModels();
                    };
                    chips.Children.Add(chip);
                }
                AddChip(null, L10n.T("全部"), pool.Count);
                foreach (var mg in makerCounts.Take(8))
                    AddChip(mg.Key, mg.Key, mg.Count());
                makerBarHost.Content = chips;
                makerBarHost.Visibility = Visibility.Visible;
            }
            else
            {
                makerBarHost.Visibility = Visibility.Collapsed;
            }

            var filtered = pool.Where(m =>
            {
                if (!string.IsNullOrEmpty(query))
                {
                    return m.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || CompanionClient.InferModelMaker(m).Contains(query, StringComparison.OrdinalIgnoreCase);
                }
                if (!string.IsNullOrEmpty(selectedMaker))
                    return string.Equals(CompanionClient.InferModelMaker(m), selectedMaker, StringComparison.OrdinalIgnoreCase);
                return true;
            }).ToList();

            if (!string.IsNullOrEmpty(query) && !pool.Contains(query, StringComparer.OrdinalIgnoreCase))
            {
                string customCap = query;
                var useCustomBtn = new Button
                {
                    Style = (Style)Application.Current.Resources["YYFluentSoftAccentButtonStyle"],
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Height = 32,
                    MinHeight = 32,
                    Content = L10n.Skip(new TextBlock
                    {
                        Text = $"{L10n.T("直接使用：")}{customCap}",
                        FontSize = 12,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    }),
                };
                useCustomBtn.Click += (_, _) => ChooseModel(customCap);
                listHost.Children.Add(useCustomBtn);
            }

            var rendered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddSection(string label, IEnumerable<string> items, int cap = 80)
            {
                var batch = items.Where(m => !rendered.Contains(m)).Take(cap).ToList();
                if (batch.Count == 0) return;

                listHost.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeHelper.Brush(p.T3),
                    Margin = new Thickness(4, 2, 0, -4),
                });

                var rows = new List<UIElement>();
                foreach (var mid in batch)
                {
                    rendered.Add(mid);
                    string mCap = mid;
                    bool isCur = string.Equals(currentModel, mCap, StringComparison.OrdinalIgnoreCase);
                    bool starred = _library.Companion.IsModelStarred(pid, mCap);

                    var rGrid = new Grid { ColumnSpacing = 6 };
                    rGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    rGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var starBtn = new Button
                    {
                        Style = (Style)Application.Current.Resources["YYTextActionButtonStyle"],
                        Width = 22,
                        Height = 22,
                        MinWidth = 22,
                        MinHeight = 22,
                        Padding = new Thickness(0),
                        Content = L10n.Skip(new TextBlock
                        {
                            Text = starred ? "★" : "☆",
                            FontSize = 11.5,
                            Foreground = ThemeHelper.Brush(starred ? tc.Accent : p.T3),
                        }),
                    };
                    starBtn.Click += (_, _) =>
                    {
                        _library.Companion.ToggleStarModel(pid, mCap);
                        RebuildModels();
                    };
                    Grid.SetColumn(starBtn, 0);
                    rGrid.Children.Add(starBtn);

                    var nameBtn = new Button
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Background = new SolidColorBrush(Colors.Transparent),
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(2, 4, 2, 4),
                        UseSystemFocusVisuals = false,
                        Content = L10n.Skip(new TextBlock
                        {
                            Text = mCap,
                            FontSize = 12,
                            FontWeight = isCur ? FontWeights.SemiBold : FontWeights.Normal,
                            Foreground = ThemeHelper.Brush(isCur ? tc.Accent : p.T1),
                            MaxLines = 1,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                        }),
                    };
                    nameBtn.Click += (_, _) => ChooseModel(mCap);
                    Grid.SetColumn(nameBtn, 1);
                    rGrid.Children.Add(nameBtn);

                    if (isCur)
                    {
                        var tick = L10n.Skip(new TextBlock
                        {
                            Text = "✓",
                            FontSize = 12,
                            FontWeight = FontWeights.Bold,
                            Foreground = ThemeHelper.Brush(tc.Accent),
                            VerticalAlignment = VerticalAlignment.Center,
                        });
                        Grid.SetColumn(tick, 2);
                        rGrid.Children.Add(tick);
                    }

                    rows.Add(new Border
                    {
                        Padding = new Thickness(6, 2, 8, 2),
                        Background = isCur ? ThemeHelper.Brush(tc.Soft) : null,
                        Child = rGrid,
                    });
                }
                listHost.Children.Add(MakeCompanionGroupCard(rows, dark));
            }

            if (!string.IsNullOrEmpty(selectedMaker))
            {
                AddSection($"{selectedMaker} · {filtered.Count}", filtered, cap: 120);
            }
            else
            {
                if (!string.IsNullOrEmpty(currentModel) && filtered.Contains(currentModel, StringComparer.OrdinalIgnoreCase))
                    AddSection(L10n.T("在用"), [currentModel]);
                AddSection(L10n.T("已星标"), filtered.Where(m => _library.Companion.IsModelStarred(pid, m)));
                if (_library.Prefs.AiRecentModels.TryGetValue(pid, out var rList) && rList.Count > 0)
                {
                    var rSet = new HashSet<string>(rList, StringComparer.OrdinalIgnoreCase);
                    AddSection(L10n.T("最近用过"), filtered.Where(m => rSet.Contains(m)));
                }
                var recs = new List<string>();
                if (!string.IsNullOrWhiteSpace(preset?.DefaultModel) && filtered.Contains(preset.DefaultModel, StringComparer.OrdinalIgnoreCase))
                    recs.Add(preset.DefaultModel);
                if (!string.IsNullOrWhiteSpace(preset?.DefaultFastModel) && filtered.Contains(preset.DefaultFastModel, StringComparer.OrdinalIgnoreCase))
                    recs.Add(preset.DefaultFastModel);
                AddSection(L10n.T("推荐"), recs);
                AddSection(L10n.T($"全部 {filtered.Count} 个"), filtered, cap: 80);
            }
            UiTypography.ApplyTree(listHost);
        }

        async Task RefreshModelsAsync()
        {
            refreshBtn.IsEnabled = false;
            statusTb.Text = L10n.T("正在获取模型列表…");
            try
            {
                var fetched = await _library.Companion.FetchModelListAsync(pid, ResolveCompanionProviderUrl(pid), _library.Secrets.Get($"ai.key.{pid}"));
                if (_disposed || loadGen != _companionModelsLoadGen) return;
                if (fetched.Models.Length > 0)
                {
                    liveModels.Clear();
                    liveModels.AddRange(fetched.Models);
                    statusTb.Text = L10n.T($"已获取 {fetched.Models.Length} 个模型");
                    RebuildModels();
                }
                else
                {
                    statusTb.Text = liveModels.Count > 0
                        ? L10n.T($"当前展示 {liveModels.Count} 个缓存模型")
                        : L10n.T("未返回在线列表，可选推荐模型或直接输入 ID 按回车");
                }
            }
            catch (Exception ex)
            {
                if (!_disposed && loadGen == _companionModelsLoadGen)
                    statusTb.Text = CompanionClient.FormatErrorMessage(ex);
            }
            finally
            {
                if (!_disposed && loadGen == _companionModelsLoadGen)
                    refreshBtn.IsEnabled = true;
            }
        }

        refreshBtn.Click += (_, _) => _ = RefreshModelsAsync();
        searchBox.TextChanged += (_, _) => RebuildModels();
        searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                string q = (searchBox.Text ?? "").Trim();
                if (!string.IsNullOrEmpty(q))
                {
                    ChooseModel(q);
                    e.Handled = true;
                }
            }
            else if (e.Key == Windows.System.VirtualKey.Escape)
            {
                if (!string.IsNullOrEmpty(searchBox.Text)) searchBox.Text = "";
                else
                {
                    _companionInspectorMode = CompanionInspectorMode.Service;
                    RenderCompanionInspector(dark);
                    UiTypography.ApplyTree(InspectorStack);
                }
                e.Handled = true;
            }
        };

        statusTb.Text = liveModels.Count > 0
            ? L10n.T($"已缓存 {liveModels.Count} 个模型")
            : L10n.T("正在获取模型列表…");
        RebuildModels();
        if (liveModels.Count == 0) _ = RefreshModelsAsync();
    }

    // ---------- Right Column: Global Prompt Panel (1:1 macOS CompanionGlobalPromptPanel) ----------

    private void RenderCompanionGlobalPromptInspector(bool dark)
    {
        var p = ThemeHelper.Palette(dark);
        var tc = ThemeHelper.TintColors(_library.Prefs.Tint, dark);
        string saved = CompanionPromptsHelper.GetGlobalPrompt(_library.Prefs);

        var iconTile = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(7),
            Background = ThemeHelper.Brush(tc.Soft),
            Child = YYIcons.Make("sliders", 14, ThemeHelper.Brush(tc.Accent)),
        };
        InspectorStack.Children.Add(MakeInspectorHeader(L10n.T("全局提示词"), "自动附在每次书伴对话的系统指令后", iconTile, dark));

        var cardInner = new StackPanel { Spacing = 8, Padding = new Thickness(12, 10, 12, 12) };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock
        {
            Text = L10n.T("回答风格与约束"),
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = ThemeHelper.Brush(p.T1),
        });
        var statsTb = new TextBlock { FontSize = 10.5, Foreground = ThemeHelper.Brush(p.T3), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(statsTb, 1);
        head.Children.Add(statsTb);
        cardInner.Children.Add(head);

        var box = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Text = YYChrome.NormalizeNewlines(saved),
            PlaceholderText = L10n.T("例如：直接给结论，不要寒暄客套；分要点阐述；遇到专有名词举生活例子；未提及的内容不要编造。"),
            MinHeight = 160,
            MaxHeight = 280,
            MaxLength = CompanionPromptsHelper.MaxLength,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        cardInner.Children.Add(box);

        var saveBtn = new Button
        {
            Style = (Style)Application.Current.Resources["YYFluentAccentButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 32,
            MinHeight = 32,
            Content = L10n.T("已保存"),
            IsEnabled = false,
        };

        void RefreshStats()
        {
            string trimmed = YYChrome.GetNormalizedText(box).Trim();
            bool changed = !string.Equals(trimmed, saved, StringComparison.Ordinal);
            saveBtn.IsEnabled = changed;
            saveBtn.Content = L10n.T(changed ? "保存全局提示词" : "已保存");
            if (trimmed.Length == 0)
            {
                statsTb.Text = "";
            }
            else
            {
                int est = CompanionClient.EstimateTokens(trimmed);
                statsTb.Text = L10n.T($"{trimmed.Length} 字 · 约 {est} tokens");
                statsTb.Foreground = ThemeHelper.Brush(trimmed.Length > 2000 ? p.Warn : p.T3);
            }
        }
        box.TextChanged += (_, _) => RefreshStats();
        RefreshStats();

        saveBtn.Click += (_, _) =>
        {
            CompanionPromptsHelper.SetGlobalPrompt(_library.Prefs, YYChrome.GetNormalizedText(box));
            _library.SavePrefs();
            ShowSettingsSavedToast("已保存全局提示词");
            RenderActivePage();
        };

        InspectorStack.Children.Add(MakeCompanionGroupCard([cardInner], dark));
        InspectorStack.Children.Add(MakeCompanionNote(
            "不设低字数限制，也不会显示在聊天气泡中；修改后会自动避开旧缓存。",
            dark));
        InspectorStack.Children.Add(saveBtn);

        if (!string.IsNullOrEmpty(saved))
        {
            var clearRow = MakeCompanionSelectableRow(
                null,
                new TextBlock { Text = L10n.T("清空全局提示词"), FontSize = 12.5, Foreground = ThemeHelper.Brush(p.Danger) },
                () =>
                {
                    CompanionPromptsHelper.SetGlobalPrompt(_library.Prefs, "");
                    _library.SavePrefs();
                    ShowSettingsSavedToast("已清空全局提示词");
                    RenderActivePage();
                },
                dark,
                innerPadding: new Thickness(10, 9, 10, 9));
            InspectorStack.Children.Add(MakeCompanionGroupCard([clearRow], dark));
        }
    }

    // ---------- Right Column: Quick Prompt Panel (1:1 macOS CompanionPromptPanel) ----------

    private void RenderCompanionPromptInspector(string promptId, bool dark)
    {
        var p = ThemeHelper.Palette(dark);
        var currentItems = CompanionPromptsHelper.GetItems(_library.Prefs);
        var existing = promptId == "new"
            ? null
            : currentItems.FirstOrDefault(x => string.Equals(x.Id, promptId, StringComparison.Ordinal));
        string fallbackCmd = existing?.Command ?? CompanionPromptsHelper.NextDefaultCommand(currentItems);

        var leadTile = existing is null
            ? MakeCompanionServiceTile(null, "plus", dark, size: 28, dashed: true)
            : new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = ThemeHelper.Brush(p.Inset),
                Padding = new Thickness(7, 4, 7, 4),
                VerticalAlignment = VerticalAlignment.Center,
                Child = L10n.Skip(new TextBlock
                {
                    Text = $"/{existing.Command}",
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeHelper.Brush(p.T2),
                }),
            };
        InspectorStack.Children.Add(MakeInspectorHeader(
            L10n.T(existing is null ? "添加常用提问" : "编辑常用提问"),
            "在书伴输入框键入 / 快速触发",
            leadTile,
            dark));

        var formStack = new StackPanel { Spacing = 8, Padding = new Thickness(12, 10, 12, 12) };
        formStack.Children.Add(new TextBlock { Text = L10n.T("快捷指令名（不含 /）"), FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = ThemeHelper.Brush(p.T2) });
        var cmdBox = new TextBox
        {
            Style = (Style)Application.Current.Resources["YYSingleLineTextBoxStyle"],
            Text = existing?.Command ?? fallbackCmd,
            PlaceholderText = fallbackCmd,
            MaxLength = CompanionPromptsHelper.MaxCommandLength,
        };
        formStack.Children.Add(cmdBox);
        var previewTb = new TextBlock { FontSize = 11, Foreground = ThemeHelper.Brush(p.T3) };
        formStack.Children.Add(previewTb);

        formStack.Children.Add(new TextBlock { Text = L10n.T("短名称（可选）"), FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = ThemeHelper.Brush(p.T2), Margin = new Thickness(0, 2, 0, 0) });
        var titleBox = new TextBox
        {
            Style = (Style)Application.Current.Resources["YYSingleLineTextBoxStyle"],
            Text = existing?.Title ?? "",
            PlaceholderText = L10n.T("用于菜单展示，留空默认取提问前文"),
            MaxLength = CompanionPromptsHelper.MaxTitleLength,
        };
        formStack.Children.Add(titleBox);

        var pHead = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        pHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pHead.Children.Add(new TextBlock { Text = L10n.T("提问内容"), FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = ThemeHelper.Brush(p.T2) });
        var lenTb = new TextBlock { FontSize = 10.5, Foreground = ThemeHelper.Brush(p.T3), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(lenTb, 1);
        pHead.Children.Add(lenTb);
        formStack.Children.Add(pHead);

        var promptBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Text = YYChrome.NormalizeNewlines(existing?.Prompt),
            PlaceholderText = L10n.T("如：用通俗的话总结这段的核心观点（不限字数）"),
            MinHeight = 110,
            MaxHeight = 220,
            MaxLength = CompanionPromptsHelper.MaxLength,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(promptBox, ScrollBarVisibility.Auto);
        formStack.Children.Add(promptBox);

        void RefreshMeta()
        {
            string resolved = CompanionPromptsHelper.SanitizeCommand(cmdBox.Text, fallbackCmd, currentItems, existing?.Id);
            previewTb.Text = L10n.T($"在书伴输入框里键入 /{resolved} 即可触发");
            string trimmed = YYChrome.GetNormalizedText(promptBox).Trim();
            if (trimmed.Length == 0)
            {
                lenTb.Text = "";
            }
            else
            {
                int est = CompanionClient.EstimateTokens(trimmed);
                lenTb.Text = L10n.T($"{trimmed.Length} 字 · 约 {est} tokens");
                lenTb.Foreground = ThemeHelper.Brush(trimmed.Length > 2000 ? p.Warn : p.T3);
            }
        }
        cmdBox.TextChanged += (_, _) => RefreshMeta();
        promptBox.TextChanged += (_, _) => RefreshMeta();
        RefreshMeta();

        InspectorStack.Children.Add(MakeCompanionGroupCard([formStack], dark));

        var saveBtn = new Button
        {
            Style = (Style)Application.Current.Resources["YYFluentAccentButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 32,
            MinHeight = 32,
            Content = L10n.T(existing is null ? "添加常用提问" : "保存常用提问"),
        };
        saveBtn.Click += (_, _) =>
        {
            string text = YYChrome.GetNormalizedText(promptBox).Trim();
            if (string.IsNullOrEmpty(text))
            {
                _ownerWindow.ShowToast("请输入提问内容");
                return;
            }
            var item = new CompanionPromptItem
            {
                Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
                Command = cmdBox.Text ?? fallbackCmd,
                Title = titleBox.Text ?? "",
                Prompt = text,
            };
            if (CompanionPromptsHelper.Upsert(_library.Prefs, item))
            {
                _library.SavePrefs();
                _companionSelectedPromptId = item.Id;
                ShowSettingsSavedToast(existing is null ? "已添加常用提问" : "已保存常用提问");
                RenderActivePage();
            }
            else
            {
                _ownerWindow.ShowToast("已有相同的提问内容或已达上限");
            }
        };
        InspectorStack.Children.Add(saveBtn);

        if (existing is not null)
        {
            var delRow = MakeCompanionSelectableRow(
                null,
                new TextBlock { Text = L10n.T("删除此常用提问"), FontSize = 12.5, Foreground = ThemeHelper.Brush(p.Danger) },
                () =>
                {
                    CompanionPromptsHelper.Remove(_library.Prefs, existing.Id);
                    _library.SavePrefs();
                    _companionInspectorMode = CompanionInspectorMode.Service;
                    _companionSelectedPromptId = null;
                    ShowSettingsSavedToast("已删除常用提问");
                    RenderActivePage();
                },
                dark,
                innerPadding: new Thickness(10, 9, 10, 9));
            InspectorStack.Children.Add(MakeCompanionGroupCard([delRow], dark));
        }
    }

    // ---------- Two-Step Verified Add Provider Dialog (1:1 macOS CompanionProviderSheet -> MacProviderForm) ----------

    private async Task ShowCompanionProviderCatalogDialogAsync(bool dark)
    {
        if (RootGrid.XamlRoot is not { } xr) return;
        var p = ThemeHelper.Palette(dark);
        var tc = ThemeHelper.TintColors(_library.Prefs.Tint, dark);
        var addedSet = new HashSet<string>(CollectAddedCompanionProviderIds(), StringComparer.OrdinalIgnoreCase);
        var liveLocals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ContentDialog? dlgRef = null;
        bool dialogOpen = true;
        var hostGrid = new Grid();

        // Step 1: Catalog picker view (cached once so returning from Step 2 never re-parents controls)
        var searchBox = YYChrome.MakeSearchBox("搜索服务商，如 千问、Kimi、Claude、DeepSeek、Ollama…");
        var catalogStack = new StackPanel { Spacing = 8, Padding = new Thickness(0, 2, 10, 4) };
        UIElement? step1View = null;

        void ShowStep1()
        {
            step1View ??= BuildStep1View();
            hostGrid.Children.Clear();
            hostGrid.Children.Add(step1View);
            searchBox.Focus(FocusState.Programmatic);
        }

        void ShowStep2(AiProviderPreset? preset)
        {
            hostGrid.Children.Clear();
            hostGrid.Children.Add(BuildStep2Form(preset));
        }

        bool Matches(AiProviderPreset pr, string[] terms)
        {
            if (terms.Length == 0) return true;
            string hay = $"{pr.Name} {pr.Id} {pr.Aliases} {pr.Blurb ?? ""}";
            return terms.All(t => hay.Contains(t, StringComparison.OrdinalIgnoreCase));
        }

        Button MakeTile(AiProviderPreset pr)
        {
            var prCap = pr;
            bool isAdded = addedSet.Contains(prCap.Id);
            bool isLive = liveLocals.Contains(prCap.Id);

            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            FrameworkElement icon = (FrameworkElement?)ThemeHelper.CreateBrandLogoImage(prCap.Id, dark, 18)
                ?? YYIcons.Make(prCap.Group == "local" ? "server" : "sparkle", 14, ThemeHelper.Brush(p.T2));
            Grid.SetColumn(icon, 0);
            row.Children.Add(icon);

            var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            nameStack.Children.Add(L10n.Skip(new TextBlock
            {
                Text = prCap.Name,
                FontSize = 12.5,
                FontWeight = isAdded ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = ThemeHelper.Brush(p.T1),
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            }));
            if (isLive)
            {
                nameStack.Children.Add(new TextBlock
                {
                    Text = L10n.T("运行中"),
                    FontSize = 10,
                    Foreground = ThemeHelper.Brush(p.Ok),
                });
            }
            Grid.SetColumn(nameStack, 1);
            row.Children.Add(nameStack);

            if (isAdded || isLive)
            {
                var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
                {
                    Width = 6,
                    Height = 6,
                    Fill = ThemeHelper.Brush(isLive ? p.Ok : tc.Accent),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(dot, 2);
                row.Children.Add(dot);
            }

            var btn = new Button
            {
                Style = (Style)Application.Current.Resources["YYFluentButtonStyle"],
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Height = 38,
                MinHeight = 38,
                Padding = new Thickness(10, 0, 10, 0),
                Content = row,
            };
            if (isAdded)
            {
                btn.Background = ThemeHelper.Brush(tc.Soft);
                btn.BorderBrush = ThemeHelper.Brush(tc.Edge);
            }
            string tip = !string.IsNullOrWhiteSpace(prCap.Blurb)
                ? prCap.Blurb
                : (!string.IsNullOrWhiteSpace(prCap.DefaultModel)
                    ? $"{L10n.T("推荐模型：")}{prCap.DefaultModel}"
                    : prCap.BaseUrl);
            if (isAdded) tip = $"{L10n.T("已添加")} · {tip}";
            ToolTipService.SetToolTip(btn, tip);
            btn.Click += (_, _) => ShowStep2(prCap);
            return btn;
        }

        void RebuildCatalog()
        {
            if (!dialogOpen) return;
            catalogStack.Children.Clear();
            string[] terms = (searchBox.Text ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);

            var allPresets = CompanionClient.Presets.Where(x => !string.Equals(x.Id, "custom", StringComparison.OrdinalIgnoreCase)).ToList();
            var signIns = allPresets.Where(x => x.Group == "signIn" && Matches(x, terms)).ToList();
            var keys = allPresets.Where(x => x.Group == "key" && Matches(x, terms)).ToList();
            var locals = allPresets.Where(x => x.Group == "local" && Matches(x, terms)).ToList();

            if (signIns.Count > 0)
            {
                catalogStack.Children.Add(new TextBlock
                {
                    Text = L10n.T("登录账号"),
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeHelper.Brush(p.T3),
                    Margin = new Thickness(2, 0, 0, -2),
                });
                foreach (var pr in signIns)
                {
                    var prCap = pr;
                    bool isAdded = addedSet.Contains(prCap.Id);
                    var cardGrid = new Grid { ColumnSpacing = 12 };
                    cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                    cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    FrameworkElement icon = (FrameworkElement?)ThemeHelper.CreateBrandLogoImage(prCap.Id, dark, 22)
                        ?? YYIcons.Make("globe", 18, ThemeHelper.Brush(p.T2));
                    Grid.SetColumn(icon, 0);
                    cardGrid.Children.Add(icon);

                    var meta = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                    meta.Children.Add(L10n.Skip(new TextBlock
                    {
                        Text = prCap.Name,
                        FontSize = 13,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = ThemeHelper.Brush(p.T1),
                    }));
                    meta.Children.Add(new TextBlock
                    {
                        Text = L10n.T(prCap.Blurb ?? "登录即可使用，一个账号支持数百款模型"),
                        FontSize = 11.5,
                        Foreground = ThemeHelper.Brush(p.T2),
                    });
                    Grid.SetColumn(meta, 1);
                    cardGrid.Children.Add(meta);

                    var badge = new TextBlock
                    {
                        Text = L10n.T(isAdded ? "已添加 ›" : "选用 ›"),
                        FontSize = 11.5,
                        FontWeight = FontWeights.Medium,
                        Foreground = ThemeHelper.Brush(tc.Accent),
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    Grid.SetColumn(badge, 2);
                    cardGrid.Children.Add(badge);

                    var heroBtn = new Button
                    {
                        Style = (Style)Application.Current.Resources["YYFluentButtonStyle"],
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Height = 48,
                        MinHeight = 48,
                        Padding = new Thickness(12, 0, 12, 0),
                        Background = ThemeHelper.Brush(isAdded ? tc.Soft : p.Card),
                        BorderBrush = ThemeHelper.Brush(isAdded ? tc.Edge : p.Line),
                        Content = cardGrid,
                    };
                    heroBtn.Click += (_, _) => ShowStep2(prCap);
                    catalogStack.Children.Add(heroBtn);
                }
            }

            void AddGridGroup(string title, List<AiProviderPreset> items)
            {
                if (items.Count == 0) return;
                catalogStack.Children.Add(new TextBlock
                {
                    Text = L10n.T(title),
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeHelper.Brush(p.T3),
                    Margin = new Thickness(2, 2, 0, -2),
                });
                var grid = new Grid { ColumnSpacing = 7, RowSpacing = 6 };
                for (int c = 0; c < 3; c++)
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                int rows = (items.Count + 2) / 3;
                for (int r = 0; r < rows; r++)
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                for (int i = 0; i < items.Count; i++)
                {
                    var tile = MakeTile(items[i]);
                    Grid.SetRow(tile, i / 3);
                    Grid.SetColumn(tile, i % 3);
                    grid.Children.Add(tile);
                }
                catalogStack.Children.Add(grid);
            }

            AddGridGroup("模型服务", keys);
            AddGridGroup("本机与局域网", locals);

            if (signIns.Count == 0 && keys.Count == 0 && locals.Count == 0)
            {
                catalogStack.Children.Add(new TextBlock
                {
                    Text = L10n.T("未找到匹配服务商，可点击下方「自定义添加」填写接口地址"),
                    FontSize = 12,
                    Foreground = ThemeHelper.Brush(p.T3),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 28, 0, 28),
                });
            }
        }

        searchBox.TextChanged += (_, _) => RebuildCatalog();
        RebuildCatalog();

        UIElement BuildStep1View()
        {
            var customFooterRow = new Grid { ColumnSpacing = 8 };
            customFooterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            customFooterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            customFooterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var plusIcon = YYIcons.Make("plus", 14, ThemeHelper.Brush(p.T2));
            Grid.SetColumn(plusIcon, 0);
            customFooterRow.Children.Add(plusIcon);

            var customLbl = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            customLbl.Children.Add(new TextBlock
            {
                Text = L10n.T("自定义添加"),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeHelper.Brush(p.T1),
            });
            customLbl.Children.Add(new TextBlock
            {
                Text = L10n.T("任何 OpenAI 兼容接口（vLLM / OneAPI / 中转站）"),
                FontSize = 11.5,
                Foreground = ThemeHelper.Brush(p.T3),
                VerticalAlignment = VerticalAlignment.Center,
            });
            Grid.SetColumn(customLbl, 1);
            customFooterRow.Children.Add(customLbl);

            var chevron = YYIcons.Make("chevron-right", 12, ThemeHelper.Brush(p.T3));
            Grid.SetColumn(chevron, 2);
            customFooterRow.Children.Add(chevron);

            var customBtn = new Button
            {
                Style = (Style)Application.Current.Resources["YYFluentButtonStyle"],
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Height = 40,
                MinHeight = 40,
                Padding = new Thickness(12, 0, 12, 0),
                Content = customFooterRow,
            };
            customBtn.Click += (_, _) => ShowStep2(null);

            var root = new StackPanel { Spacing = 8, Padding = new Thickness(20, 14, 20, 14) };
            root.Children.Add(YYChrome.MakeDialogHeader(
                L10n.T("添加书伴服务商"),
                L10n.T("搜索或按分类挑选，支持保留多个随时切换"),
                () => { dialogOpen = false; dlgRef?.Hide(); },
                dark,
                titleSize: 16));
            root.Children.Add(searchBox);
            root.Children.Add(new ScrollViewer
            {
                MaxHeight = 420,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = catalogStack,
            });
            root.Children.Add(new Border { Height = 1, Background = ThemeHelper.Brush(p.Line) });
            root.Children.Add(customBtn);
            return root;
        }

        UIElement BuildStep2Form(AiProviderPreset? preset)
        {
            bool isCustom = preset is null;
            bool isLocal = preset is { NeedsKey: false };
            bool needsKey = !isCustom && !isLocal;
            string existingPid = preset?.Id ?? "";
            string savedKey = isCustom ? "" : (_library.Secrets.Get($"ai.key.{existingPid}") ?? "");
            string savedUrl = isCustom
                ? "https://api.openai.com/v1"
                : ResolveCompanionProviderUrl(existingPid);
            string savedModel = isCustom ? "" : ResolveCompanionProviderModel(existingPid);

            var root = new StackPanel { Spacing = 10, Padding = new Thickness(20, 14, 20, 16) };

            // Header with ‹ back + brand icon + title + × close
            var backLead = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            var backBtn = new Button
            {
                Style = (Style)Application.Current.Resources["YYTextActionButtonStyle"],
                Width = 28,
                Height = 28,
                MinWidth = 28,
                MinHeight = 28,
                Padding = new Thickness(0),
                Content = YYIcons.Make("chevron-left", 13, ThemeHelper.Brush(p.T2)),
            };
            ToolTipService.SetToolTip(backBtn, L10n.T("返回服务商列表"));
            backBtn.Click += (_, _) => ShowStep1();
            backLead.Children.Add(backBtn);
            if (!isCustom)
                backLead.Children.Add(MakeCompanionServiceTile(preset!.Id, isLocal ? "server" : "sparkle", dark, size: 26));

            root.Children.Add(YYChrome.MakeDialogHeader(
                isCustom ? L10n.T("自定义添加") : preset!.Name,
                isLocal ? L10n.T("填写地址并验证连接后加入列表") : L10n.T("填写密钥并验证连接后加入列表"),
                () => { dialogOpen = false; dlgRef?.Hide(); },
                dark,
                leading: backLead,
                titleSize: 16));

            var formBody = new StackPanel { Spacing = 10 };

            // Inputs
            TextBox? nameBox = null;
            if (isCustom)
            {
                formBody.Children.Add(new TextBlock { Text = L10n.T("名称"), FontSize = 12, FontWeight = FontWeights.Medium, Foreground = ThemeHelper.Brush(p.T2) });
                nameBox = new TextBox
                {
                    Style = (Style)Application.Current.Resources["YYSingleLineTextBoxStyle"],
                    PlaceholderText = L10n.T("如：公司自建 vLLM / OneAPI / 中转站"),
                };
                formBody.Children.Add(nameBox);
            }

            var keyBox = new PasswordBox
            {
                Style = (Style)Application.Current.Resources["YYCompactPasswordBoxStyle"],
                Password = savedKey,
                PlaceholderText = needsKey
                    ? (string.IsNullOrWhiteSpace(preset?.KeyHint) ? "sk-…" : preset.KeyHint)
                    : L10n.T("可不填"),
            };

            var urlBox = new TextBox
            {
                Style = (Style)Application.Current.Resources["YYSingleLineTextBoxStyle"],
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 12,
                Text = savedUrl,
                PlaceholderText = "https://api.openai.com/v1",
            };

            var modelBox = new TextBox
            {
                Style = (Style)Application.Current.Resources["YYSingleLineTextBoxStyle"],
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 12,
                Text = savedModel,
                PlaceholderText = L10n.T("留空则自动匹配可用模型"),
            };

            var setActiveCheck = new CheckBox
            {
                Content = L10n.T("添加后设为当前服务"),
                IsChecked = true,
                FontSize = 12,
                MinWidth = 0,
            };

            var statusTb = new TextBlock
            {
                FontSize = 11.5,
                Foreground = ThemeHelper.Brush(p.T3),
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed,
            };

            void CommitAndFinish(string finalPid, string finalName, string finalUrl, string finalModel, string finalKey, double? elapsedSec)
            {
                if (isCustom)
                    _library.Prefs.AiCustomProviderNames[finalPid] = finalName;
                if (!string.IsNullOrWhiteSpace(finalKey))
                    _library.Secrets.Set($"ai.key.{finalPid}", finalKey);
                _library.Prefs.AiProviderUrls[finalPid] = finalUrl;
                _library.Prefs.AiProviderModels[finalPid] = finalModel;
                if (!_library.Prefs.ConfiguredAiProviders.Contains(finalPid, StringComparer.OrdinalIgnoreCase))
                    _library.Prefs.ConfiguredAiProviders.Add(finalPid);

                if (setActiveCheck.IsChecked == true)
                {
                    SwitchCompanionProvider(finalPid);
                }
                else
                {
                    if (string.Equals(_library.Prefs.AiProvider, finalPid, StringComparison.OrdinalIgnoreCase))
                    {
                        _library.Prefs.AiBaseUrl = finalUrl;
                        _library.Prefs.AiModel = finalModel;
                    }
                    _library.SavePrefs();
                }

                if (elapsedSec is double sec)
                    _companionTestStates[finalPid] = new CompanionTestState(false, true, L10n.T($"正常 · {sec:0.0} 秒"));

                _companionSelectedProviderId = finalPid;
                _companionInspectorMode = CompanionInspectorMode.Service;
                _companionEditingKeyProviderId = null;
                dialogOpen = false;
                dlgRef?.Hide();
                ShowSettingsSavedToast($"已添加「{finalName}」");
                RenderActivePage();
            }

            async Task VerifyAndAddAsync(Button submitBtn, Button skipBtn)
            {
                string finalName = isCustom ? (nameBox?.Text ?? "").Trim() : preset!.Name;
                string finalUrl = (urlBox.Text ?? "").Trim();
                string finalModel = (modelBox.Text ?? "").Trim();
                string finalKey = (keyBox.Password ?? "").Trim();

                if (isCustom && string.IsNullOrEmpty(finalName))
                {
                    statusTb.Foreground = ThemeHelper.Brush(p.Danger);
                    statusTb.Text = L10n.T("请先填写服务商名称");
                    statusTb.Visibility = Visibility.Visible;
                    return;
                }
                if (needsKey && string.IsNullOrEmpty(finalKey))
                {
                    statusTb.Foreground = ThemeHelper.Brush(p.Danger);
                    statusTb.Text = L10n.T("请先填写 API 密钥");
                    statusTb.Visibility = Visibility.Visible;
                    return;
                }
                if (string.IsNullOrEmpty(finalUrl))
                {
                    statusTb.Foreground = ThemeHelper.Brush(p.Danger);
                    statusTb.Text = L10n.T("请先填写接口地址");
                    statusTb.Visibility = Visibility.Visible;
                    return;
                }

                string finalPid = isCustom ? $"custom_{Guid.NewGuid():N}"[..16] : preset!.Id;
                submitBtn.IsEnabled = false;
                skipBtn.IsEnabled = false;
                backBtn.IsEnabled = false;
                statusTb.Foreground = ThemeHelper.Brush(p.T2);
                statusTb.Text = L10n.T($"正在连接 {finalName} 并检查模型响应…");
                statusTb.Visibility = Visibility.Visible;

                var sw = Stopwatch.StartNew();
                try
                {
                    try
                    {
                        var fetched = await _library.Companion.FetchModelListAsync(finalPid, finalUrl, finalKey);
                        if (fetched.Models.Length > 0)
                        {
                            if (string.IsNullOrEmpty(finalModel)
                                || (string.Equals(finalModel, preset?.DefaultModel, StringComparison.OrdinalIgnoreCase)
                                    && !fetched.Models.Contains(finalModel, StringComparer.OrdinalIgnoreCase)))
                            {
                                finalModel = fetched.SuggestedModel ?? fetched.Models[0];
                                modelBox.Text = finalModel;
                            }
                        }
                    }
                    catch { }

                    if (string.IsNullOrEmpty(finalModel))
                    {
                        statusTb.Foreground = ThemeHelper.Brush(p.Danger);
                        statusTb.Text = L10n.T("未获取到可用模型，请手动填写模型 ID 后重试");
                        statusTb.Visibility = Visibility.Visible;
                        return;
                    }

                    var (ok, msg) = await _library.Companion.TestProviderAsync(finalPid, finalUrl, finalModel, finalKey);
                    sw.Stop();
                    if (_disposed || !dialogOpen) return;

                    if (ok)
                    {
                        CommitAndFinish(finalPid, finalName, finalUrl, finalModel, finalKey, sw.Elapsed.TotalSeconds);
                    }
                    else
                    {
                        statusTb.Foreground = ThemeHelper.Brush(p.Danger);
                        statusTb.Text = msg;
                        statusTb.Visibility = Visibility.Visible;
                    }
                }
                catch (Exception ex)
                {
                    if (_disposed || !dialogOpen) return;
                    statusTb.Foreground = ThemeHelper.Brush(p.Danger);
                    statusTb.Text = CompanionClient.FormatErrorMessage(ex);
                    statusTb.Visibility = Visibility.Visible;
                }
                finally
                {
                    if (!_disposed && dialogOpen)
                    {
                        submitBtn.IsEnabled = true;
                        skipBtn.IsEnabled = true;
                        backBtn.IsEnabled = true;
                    }
                }
            }

            // OpenRouter OAuth button at top of Step 2 (1:1 macOS MacProviderForm)
            if (string.Equals(preset?.Id, "openrouter", StringComparison.OrdinalIgnoreCase))
            {
                var oauthRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                var orCancelBtn = new Button
                {
                    Style = (Style)Application.Current.Resources["YYTextActionButtonStyle"],
                    Content = L10n.T("取消"),
                    Visibility = Visibility.Collapsed,
                };
                orCancelBtn.Click += (_, _) => { try { _openRouterAuthCts?.Cancel(); } catch { } };
                var orSignBtn = new Button
                {
                    Style = (Style)Application.Current.Resources["YYFluentAccentButtonStyle"],
                    Content = L10n.T("用 OpenRouter 账号登录"),
                    Height = 32,
                    MinHeight = 32,
                };
                orSignBtn.Click += async (_, _) =>
                {
                    try { _openRouterAuthCts?.Cancel(); _openRouterAuthCts?.Dispose(); } catch { }
                    var cts = new CancellationTokenSource();
                    _openRouterAuthCts = cts;
                    orSignBtn.IsEnabled = false;
                    orSignBtn.Content = L10n.T("等待浏览器授权…");
                    orCancelBtn.Visibility = Visibility.Visible;
                    try
                    {
                        string gotKey = await CompanionClient.SignInWithOpenRouterAsync(cts.Token);
                        if (_disposed || !dialogOpen) return;
                        keyBox.Password = gotKey;
                        CommitAndFinish("openrouter", "OpenRouter", (urlBox.Text ?? "").Trim(),
                            string.IsNullOrWhiteSpace(modelBox.Text) ? "openrouter/auto" : modelBox.Text.Trim(),
                            gotKey, null);
                    }
                    catch (OperationCanceledException)
                    {
                        if (!_disposed && dialogOpen)
                        {
                            statusTb.Foreground = ThemeHelper.Brush(p.T3);
                            statusTb.Text = L10n.T("已取消 OpenRouter 授权");
                            statusTb.Visibility = Visibility.Visible;
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!_disposed && dialogOpen)
                        {
                            statusTb.Foreground = ThemeHelper.Brush(p.Danger);
                            statusTb.Text = UserErrorFormatter.Format(ex, "OpenRouter 授权失败，请重试");
                            statusTb.Visibility = Visibility.Visible;
                        }
                    }
                    finally
                    {
                        if (ReferenceEquals(_openRouterAuthCts, cts))
                        {
                            try { cts.Dispose(); } catch { }
                            _openRouterAuthCts = null;
                        }
                        orSignBtn.IsEnabled = true;
                        orSignBtn.Content = L10n.T("用 OpenRouter 账号登录");
                        orCancelBtn.Visibility = Visibility.Collapsed;
                    }
                };
                oauthRow.Children.Add(orSignBtn);
                oauthRow.Children.Add(orCancelBtn);
                formBody.Children.Add(oauthRow);
                formBody.Children.Add(new TextBlock
                {
                    Text = L10n.T("或粘贴已有密钥"),
                    FontSize = 11.5,
                    Foreground = ThemeHelper.Brush(p.T3),
                    Margin = new Thickness(0, 2, 0, -4),
                });
            }

            // API 密钥 field
            var keyLblRow = new Grid();
            keyLblRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            keyLblRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            keyLblRow.Children.Add(new TextBlock
            {
                Text = L10n.T("API 密钥"),
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = ThemeHelper.Brush(p.T2),
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (!string.IsNullOrWhiteSpace(preset?.KeyUrl))
            {
                string keyUrl = preset.KeyUrl;
                var getKeyBtn = new Button
                {
                    Style = (Style)Application.Current.Resources["YYTextActionButtonStyle"],
                    Content = L10n.T("获取 ↗"),
                    FontSize = 11.5,
                    MinHeight = 22,
                    Padding = new Thickness(4, 0, 4, 0),
                };
                getKeyBtn.Click += (_, _) =>
                {
                    try { Process.Start(new ProcessStartInfo(keyUrl) { UseShellExecute = true }); } catch { }
                };
                Grid.SetColumn(getKeyBtn, 1);
                keyLblRow.Children.Add(getKeyBtn);
            }
            formBody.Children.Add(keyLblRow);
            formBody.Children.Add(keyBox);

            // 接口地址 field
            formBody.Children.Add(new TextBlock { Text = L10n.T("接口地址"), FontSize = 12, FontWeight = FontWeights.Medium, Foreground = ThemeHelper.Brush(p.T2) });
            formBody.Children.Add(urlBox);

            // 模型 field + 获取模型列表
            formBody.Children.Add(new TextBlock { Text = L10n.T("模型"), FontSize = 12, FontWeight = FontWeights.Medium, Foreground = ThemeHelper.Brush(p.T2) });
            var modelInputRow = new Grid { ColumnSpacing = 8 };
            modelInputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            modelInputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(modelBox, 0);
            modelInputRow.Children.Add(modelBox);
            var fetchModelsBtn = new Button
            {
                Style = (Style)Application.Current.Resources["YYFluentButtonStyle"],
                Height = 32,
                MinHeight = 32,
                Content = L10n.T("获取模型列表"),
            };
            fetchModelsBtn.Click += async (_, _) =>
            {
                string probeId = isCustom ? "custom" : preset!.Id;
                string u = (urlBox.Text ?? "").Trim();
                string k = (keyBox.Password ?? "").Trim();
                if (string.IsNullOrEmpty(u))
                {
                    statusTb.Foreground = ThemeHelper.Brush(p.Danger);
                    statusTb.Text = L10n.T("请先填写接口地址");
                    statusTb.Visibility = Visibility.Visible;
                    return;
                }
                fetchModelsBtn.IsEnabled = false;
                statusTb.Foreground = ThemeHelper.Brush(p.T2);
                statusTb.Text = L10n.T("正在获取模型列表…");
                statusTb.Visibility = Visibility.Visible;
                try
                {
                    var res = await _library.Companion.FetchModelListAsync(probeId, u, k);
                    if (_disposed || !dialogOpen) return;
                    if (res.Models.Length > 0)
                    {
                        string picked = res.SuggestedModel ?? res.Models[0];
                        if (string.IsNullOrWhiteSpace(modelBox.Text)
                            || (string.Equals(modelBox.Text.Trim(), preset?.DefaultModel, StringComparison.OrdinalIgnoreCase)
                                && !res.Models.Contains(modelBox.Text.Trim(), StringComparer.OrdinalIgnoreCase)))
                        {
                            modelBox.Text = picked;
                        }
                        statusTb.Foreground = ThemeHelper.Brush(p.Ok);
                        statusTb.Text = L10n.T($"已获取 {res.Models.Length} 个模型，添加后可在右侧切换");
                    }
                    else
                    {
                        statusTb.Foreground = ThemeHelper.Brush(p.T3);
                        statusTb.Text = L10n.T("服务商未返回模型列表，可手动输入模型 ID");
                    }
                }
                catch (Exception ex)
                {
                    if (!_disposed && dialogOpen)
                    {
                        statusTb.Foreground = ThemeHelper.Brush(p.Danger);
                        statusTb.Text = CompanionClient.FormatErrorMessage(ex);
                    }
                }
                finally
                {
                    if (!_disposed && dialogOpen) fetchModelsBtn.IsEnabled = true;
                }
            };
            Grid.SetColumn(fetchModelsBtn, 1);
            modelInputRow.Children.Add(fetchModelsBtn);
            formBody.Children.Add(modelInputRow);

            formBody.Children.Add(setActiveCheck);
            formBody.Children.Add(statusTb);

            root.Children.Add(new ScrollViewer
            {
                MaxHeight = 380,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = formBody,
            });

            // Footer: skip verify on left; cancel + 检查并添加 on right
            var footGrid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            footGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var skipBtn = new Button
            {
                Style = (Style)Application.Current.Resources["YYTextActionButtonStyle"],
                Content = L10n.T("暂不验证直接添加"),
                FontSize = 11.5,
                Foreground = ThemeHelper.Brush(p.T3),
                MinHeight = 30,
                Padding = new Thickness(4, 0, 4, 0),
            };
            skipBtn.Click += (_, _) =>
            {
                string finalName = isCustom ? (nameBox?.Text ?? "").Trim() : preset!.Name;
                string finalUrl = (urlBox.Text ?? "").Trim();
                string finalModel = (modelBox.Text ?? "").Trim();
                string finalKey = (keyBox.Password ?? "").Trim();
                if (isCustom && string.IsNullOrEmpty(finalName))
                {
                    statusTb.Foreground = ThemeHelper.Brush(p.Danger);
                    statusTb.Text = L10n.T("请先填写服务商名称");
                    statusTb.Visibility = Visibility.Visible;
                    return;
                }
                string finalPid = isCustom ? $"custom_{Guid.NewGuid():N}"[..16] : preset!.Id;
                CommitAndFinish(finalPid, finalName, finalUrl, finalModel, finalKey, null);
            };
            Grid.SetColumn(skipBtn, 0);
            footGrid.Children.Add(skipBtn);

            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            rightBtns.Children.Add(YYChrome.MakeDialogButton("取消", () => { dialogOpen = false; dlgRef?.Hide(); }, dark, _library.Prefs.Tint, "secondary"));
            Button? submitBtnRef = null;
            submitBtnRef = YYChrome.MakeDialogButton("检查并添加", () => _ = VerifyAndAddAsync(submitBtnRef!, skipBtn), dark, _library.Prefs.Tint, "primary");
            rightBtns.Children.Add(submitBtnRef);
            Grid.SetColumn(rightBtns, 2);
            footGrid.Children.Add(rightBtns);
            root.Children.Add(footGrid);

            keyBox.KeyDown += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter)
                {
                    e.Handled = true;
                    _ = VerifyAndAddAsync(submitBtnRef!, skipBtn);
                }
            };
            UiTypography.ApplyTree(root);
            L10n.ApplyTree(root);
            return root;
        }

        step1View = BuildStep1View();
        hostGrid.Children.Add(step1View);

        dlgRef = YYChrome.CreateFluentDialog(xr, dark, 560, hostGrid, tint: _library.Prefs.Tint);
        dlgRef.Closed += (_, _) => dialogOpen = false;
        dlgRef.Opened += (_, _) =>
        {
            searchBox.Focus(FocusState.Programmatic);
            _ = Task.Run(async () =>
            {
                try
                {
                    var found = await CompanionClient.ProbeLocalProvidersAsync();
                    if (found.Count > 0 && !_disposed)
                    {
                        _uiQueue.TryEnqueue(() =>
                        {
                            if (!dialogOpen || _disposed) return;
                            foreach (var k in found.Keys) liveLocals.Add(k);
                            RebuildCatalog();
                        });
                    }
                }
                catch { }
            });
        };
        await dlgRef.ShowSafeAsync(_library.Prefs.Tint);
    }
}
