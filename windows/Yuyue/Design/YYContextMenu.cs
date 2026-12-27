using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;
using Yuyue.Core;

namespace Yuyue.Design;

/// <summary>
/// Unified Yuyue floating context menu card (1:1 with macOS <c>BookMenuCard</c> / <c>MenuCardRow</c>):
/// clean rounded card surface, inset group dividers, left-aligned text, right-aligned crisp vector
/// icons (<see cref="YYIcons"/>), optional header (book title/author/progress), destructive red
/// rows, in-place subpages, deferred post-close actions, and keyboard Up/Down/Enter/Escape navigation.
/// </summary>
public static class YYContextMenu
{
    public const double DefaultMinWidth = 196.0;
    public const double BookHeaderMinWidth = 218.0;
    public const double DefaultMaxWidth = 284.0;

    /// <summary>
    /// Builds an immediately populated context menu <see cref="Flyout"/> (returns <c>null</c> when empty).
    /// </summary>
    public static Flyout? BuildIfNonEmpty(
        bool dark,
        YYTint tint,
        Action<YYContextMenuBuilder> populate,
        FlyoutPlacementMode placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
        double minWidth = DefaultMinWidth)
    {
        var session = new MenuSession(placement, minWidth);
        if (!session.BuildNow(dark, tint, populate))
            return null;
        return session.Flyout;
    }

    /// <summary>
    /// Builds an immediately populated context menu <see cref="Flyout"/>.
    /// </summary>
    public static Flyout Build(
        bool dark,
        YYTint tint,
        Action<YYContextMenuBuilder> populate,
        FlyoutPlacementMode placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
        double minWidth = DefaultMinWidth)
    {
        var session = new MenuSession(placement, minWidth);
        session.BuildNow(dark, tint, populate);
        return session.Flyout;
    }

    /// <summary>
    /// Creates a lazy <see cref="Flyout"/> suitable for attaching to <c>ContextFlyout</c> or <c>Button.Flyout</c>
    /// on many cards. Rebuilds fresh items and theme chrome every time the menu opens.
    /// </summary>
    public static Flyout CreateLazy(
        Func<bool> isDark,
        Func<YYTint> getTint,
        Action<YYContextMenuBuilder> populate,
        FlyoutPlacementMode placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
        double minWidth = DefaultMinWidth)
    {
        var session = new MenuSession(placement, minWidth);
        session.ConfigureLazy(isDark, getTint, populate);
        return session.Flyout;
    }

    /// <summary>
    /// Standard icon name for each <see cref="ReadingStatus"/> (matches macOS <c>BookMenuCard</c>).
    /// </summary>
    public static string ReadingStatusIcon(ReadingStatus status) => status switch
    {
        ReadingStatus.Reading => "book-open",
        ReadingStatus.Want => "bookmark",
        ReadingStatus.Finished => "check-circle",
        ReadingStatus.Paused => "pause-circle",
        ReadingStatus.Dropped => "xmark-circle",
        _ => "bookmark",
    };

    /// <summary>
    /// Formats book remaining time / state string matching macOS <c>BookSummary.remaining</c>.
    /// </summary>
    public static string FormatBookRemaining(BookSummary book)
    {
        if (!book.Available) return L10n.T("在别的设备上");
        bool audio = book.Format == BookFormat.Audio;
        if (book.Status == ReadingStatus.Finished)
            return L10n.T(audio ? "已听完" : "已读完");
        if (book.Status == ReadingStatus.Want && book.Progress <= 0.001)
            return L10n.T("未开始");

        uint totalMins = audio ? book.ListenMinutes : book.ReadMinutes;
        if (totalMins == 0)
        {
            int pct = (int)Math.Round(Math.Clamp(book.Progress, 0.0, 1.0) * 100.0);
            return pct > 0 ? $"{pct}%" : L10n.T("未开始");
        }

        int minutes = Math.Max(1, (int)Math.Round(totalMins * (1.0 - Math.Clamp(book.Progress, 0.0, 1.0))));
        int h = minutes / 60;
        int m = minutes % 60;
        if (h == 0) return L10n.T($"还剩 {m} 分");
        return m == 0 ? L10n.T($"还剩 {h} 小时") : L10n.T($"还剩 {h} 小时 {m} 分");
    }

    /// <summary>
    /// Builds the macOS <c>BookMenuCard</c> header: bold book title + muted author + progress bar + remaining text.
    /// </summary>
    public static UIElement BuildBookHeader(BookSummary book, bool dark, YYTint tint)
    {
        var p = ThemeHelper.Palette(dark);
        var tc = ThemeHelper.TintColors(tint, dark);

        var header = new StackPanel
        {
            Spacing = 7,
            Padding = new Thickness(14, 11, 14, 10),
        };

        var titleRow = new Grid { ColumnSpacing = 6 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var titleTb = L10n.Skip(new TextBlock
        {
            Text = book.Title,
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            Foreground = ThemeHelper.Brush(p.T1),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            MaxWidth = 148,
            VerticalAlignment = VerticalAlignment.Bottom,
        });
        titleRow.Children.Add(titleTb);

        string? author = book.Authors.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a));
        if (!string.IsNullOrWhiteSpace(author))
        {
            var authorTb = L10n.Skip(new TextBlock
            {
                Text = author.Trim(),
                FontSize = 10.5,
                Foreground = ThemeHelper.Brush(p.T3),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 1),
            });
            Grid.SetColumn(authorTb, 1);
            titleRow.Children.Add(authorTb);
        }
        header.Children.Add(titleRow);

        if (book.Record)
        {
            var recRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
            };
            recRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(4),
                Background = ThemeHelper.Brush(p.Inset),
                Padding = new Thickness(5, 1, 5, 1),
                Child = new TextBlock
                {
                    Text = L10n.T("纸书"),
                    FontSize = 10,
                    Foreground = ThemeHelper.Brush(p.T2),
                },
            });
            string statusLabel = book.Status switch
            {
                ReadingStatus.Reading => "在读",
                ReadingStatus.Finished => "读过",
                ReadingStatus.Paused => "搁置",
                ReadingStatus.Dropped => "弃读",
                _ => "想读",
            };
            recRow.Children.Add(new TextBlock
            {
                Text = L10n.T(statusLabel),
                FontSize = 10.5,
                Foreground = ThemeHelper.Brush(p.T2),
                VerticalAlignment = VerticalAlignment.Center,
            });
            header.Children.Add(recRow);
        }
        else
        {
            double frac = Math.Clamp(book.Progress, 0.0, 1.0);
            var progRow = new Grid { ColumnSpacing = 8 };
            if (frac > 0.001)
            {
                progRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                progRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var track = new Grid
                {
                    Height = 3,
                    CornerRadius = new CornerRadius(1.5),
                    Background = ThemeHelper.Brush(p.Inset),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.02, frac), GridUnitType.Star) });
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0, 1.0 - frac), GridUnitType.Star) });

                var fill = new Border
                {
                    CornerRadius = new CornerRadius(1.5),
                    Background = ThemeHelper.Brush(tc.Accent),
                };
                Grid.SetColumn(fill, 0);
                track.Children.Add(fill);

                Grid.SetColumn(track, 0);
                progRow.Children.Add(track);

                var remTb = L10n.Skip(new TextBlock
                {
                    Text = FormatBookRemaining(book),
                    FontSize = 10.5,
                    Foreground = ThemeHelper.Brush(p.T2),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                Grid.SetColumn(remTb, 1);
                progRow.Children.Add(remTb);
            }
            else
            {
                progRow.Children.Add(L10n.Skip(new TextBlock
                {
                    Text = FormatBookRemaining(book),
                    FontSize = 10.5,
                    Foreground = ThemeHelper.Brush(p.T2),
                    VerticalAlignment = VerticalAlignment.Center,
                }));
            }
            header.Children.Add(progRow);
        }

        return header;
    }

    internal static Style BuildPresenterStyle(bool dark, YYPalette p)
    {
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, dark ? ElementTheme.Dark : ElementTheme.Light));
        style.Setters.Add(new Setter(Control.BackgroundProperty, ThemeHelper.Brush(p.Card)));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, ThemeHelper.Brush(p.Line)));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(12)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0.0));
        style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0.0));
        style.Setters.Add(new Setter(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled));
        style.Setters.Add(new Setter(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto));
        return style;
    }

    internal sealed class MenuSession
    {
        private readonly ContentControl _host;
        private readonly double _defaultMinWidth;
        private Action? _pendingAfterClose;
        private Action? _backToRoot;
        private bool _currentDark;
        private YYPalette _currentPalette = ThemeHelper.Palette(false);

        public Flyout Flyout { get; }

        public MenuSession(FlyoutPlacementMode placement, double minWidth)
        {
            _defaultMinWidth = minWidth;
            _host = new ContentControl
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                IsTabStop = false,
            };
            Flyout = new Flyout
            {
                Placement = placement,
                ShouldConstrainToRootBounds = true,
                Content = _host,
            };

            _host.Loaded += (_, _) => SyncPresenterChrome();
            Flyout.Closed += (_, _) =>
            {
                _backToRoot = null;
                var pending = _pendingAfterClose;
                _pendingAfterClose = null;
                pending?.Invoke();
            };
        }

        public bool BuildNow(bool dark, YYTint tint, Action<YYContextMenuBuilder> populate)
        {
            _currentDark = dark;
            _currentPalette = ThemeHelper.Palette(dark);
            Flyout.FlyoutPresenterStyle = BuildPresenterStyle(dark, _currentPalette);
            _host.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;

            var builder = new YYContextMenuBuilder(this, dark, tint, _defaultMinWidth);
            populate(builder);
            if (!builder.HasItems)
                return false;

            _backToRoot = null;
            _host.Content = builder.BuildVisualTree(subpageTitle: null, onBack: null);
            SyncPresenterChrome();
            return true;
        }

        public void ConfigureLazy(Func<bool> isDark, Func<YYTint> getTint, Action<YYContextMenuBuilder> populate)
        {
            bool initialDark = false;
            try { initialDark = isDark(); } catch { }
            _currentDark = initialDark;
            _currentPalette = ThemeHelper.Palette(initialDark);
            Flyout.FlyoutPresenterStyle = BuildPresenterStyle(initialDark, _currentPalette);

            Flyout.Opening += (_, _) =>
            {
                bool dark = false;
                YYTint tint = YYTints.Default;
                try { dark = isDark(); } catch { }
                try { tint = getTint(); } catch { }
                BuildNow(dark, tint, populate);
            };
        }

        internal void ShowSubPage(string title, bool dark, YYTint tint, double minWidth, Action<YYContextMenuBuilder> populateSub, Func<UIElement> rebuildRoot)
        {
            void Back()
            {
                _backToRoot = null;
                _host.Content = rebuildRoot();
            }

            _backToRoot = Back;
            var subBuilder = new YYContextMenuBuilder(this, dark, tint, minWidth);
            populateSub(subBuilder);
            _host.Content = subBuilder.BuildVisualTree(subpageTitle: title, onBack: Back);
        }

        internal bool TryHandleBack()
        {
            if (_backToRoot is null) return false;
            _backToRoot();
            return true;
        }

        internal void InvokeItem(Action onClick, bool runAfterClose)
        {
            if (runAfterClose)
            {
                _pendingAfterClose = onClick;
                Flyout.Hide();
            }
            else
            {
                Flyout.Hide();
                onClick();
            }
        }

        private void SyncPresenterChrome()
        {
            if (VisualTreeHelper.GetParent(_host) is FlyoutPresenter fp)
            {
                fp.RequestedTheme = _currentDark ? ElementTheme.Dark : ElementTheme.Light;
                fp.Background = ThemeHelper.Brush(_currentPalette.Card);
                fp.BorderBrush = ThemeHelper.Brush(_currentPalette.Line);
                fp.BorderThickness = new Thickness(1);
                fp.CornerRadius = new CornerRadius(12);
                fp.Padding = new Thickness(0);
            }
        }
    }
}

/// <summary>
/// Fluent builder for populating rows, headers, separators, and in-place subpages inside a <see cref="YYContextMenu"/>.
/// Every item displays left-aligned text and right-aligned icon (matching macOS <c>BookMenuCard</c>).
/// </summary>
public sealed class YYContextMenuBuilder
{
    private abstract record Entry;
    private sealed record SeparatorEntry : Entry;
    private sealed record ItemEntry(
        string Text,
        string? IconName,
        UIElement? CustomIcon,
        Action? OnClick,
        Action<YYContextMenuBuilder>? SubMenuPopulator,
        bool IsBold,
        bool Danger,
        bool Enabled,
        bool IconFilled,
        string? Shortcut,
        bool RawText,
        bool RunAfterClose) : Entry;

    private readonly YYContextMenu.MenuSession _session;
    private readonly List<Entry> _entries = [];
    private UIElement? _header;

    public bool IsDark { get; }
    public YYTint Tint { get; }
    public YYPalette Palette { get; }
    public Flyout Flyout => _session.Flyout;
    public double MinWidth { get; set; }
    public double MaxWidth { get; set; } = YYContextMenu.DefaultMaxWidth;

    public bool HasItems => _entries.Any(e => e is ItemEntry);

    internal YYContextMenuBuilder(YYContextMenu.MenuSession session, bool dark, YYTint tint, double minWidth)
    {
        _session = session;
        IsDark = dark;
        Tint = tint;
        Palette = ThemeHelper.Palette(dark);
        MinWidth = minWidth;
    }

    public YYContextMenuBuilder SetHeader(UIElement header, double? minWidth = null)
    {
        _header = header;
        if (minWidth is { } mw) MinWidth = Math.Max(MinWidth, mw);
        else MinWidth = Math.Max(MinWidth, YYContextMenu.BookHeaderMinWidth);
        return this;
    }

    public YYContextMenuBuilder AddSeparator()
    {
        _entries.Add(new SeparatorEntry());
        return this;
    }

    public YYContextMenuBuilder AddItem(
        string text,
        string? icon,
        Action onClick,
        bool isBold = false,
        bool danger = false,
        bool enabled = true,
        bool iconFilled = false,
        string? shortcut = null,
        bool rawText = false,
        bool runAfterClose = false)
    {
        _entries.Add(new ItemEntry(
            Text: text,
            IconName: icon,
            CustomIcon: null,
            OnClick: onClick,
            SubMenuPopulator: null,
            IsBold: isBold,
            Danger: danger,
            Enabled: enabled,
            IconFilled: iconFilled,
            Shortcut: shortcut,
            RawText: rawText,
            RunAfterClose: runAfterClose));
        return this;
    }

    public YYContextMenuBuilder AddItem(
        string text,
        UIElement? customIcon,
        Action onClick,
        bool isBold = false,
        bool danger = false,
        bool enabled = true,
        string? shortcut = null,
        bool rawText = false,
        bool runAfterClose = false)
    {
        _entries.Add(new ItemEntry(
            Text: text,
            IconName: null,
            CustomIcon: customIcon,
            OnClick: onClick,
            SubMenuPopulator: null,
            IsBold: isBold,
            Danger: danger,
            Enabled: enabled,
            IconFilled: false,
            Shortcut: shortcut,
            RawText: rawText,
            RunAfterClose: runAfterClose));
        return this;
    }

    public YYContextMenuBuilder AddSubMenu(
        string text,
        string? icon,
        Action<YYContextMenuBuilder> populateSub,
        bool enabled = true,
        bool rawText = false)
    {
        _entries.Add(new ItemEntry(
            Text: text,
            IconName: icon,
            CustomIcon: null,
            OnClick: null,
            SubMenuPopulator: populateSub,
            IsBold: false,
            Danger: false,
            Enabled: enabled,
            IconFilled: false,
            Shortcut: null,
            RawText: rawText,
            RunAfterClose: false));
        return this;
    }

    /// <summary>
    /// Adds the 5 standard reading-status rows (在读 / 想读 / 读过 / 搁置 / 弃读) with right-side icons,
    /// marking the active status with bold text + checkmark (1:1 with macOS <c>BookMenuCard</c>).
    /// </summary>
    public YYContextMenuBuilder AddReadingStatusGroup(
        ReadingStatus? currentStatus,
        Action<ReadingStatus, string> onSelect)
    {
        foreach (var (st, lbl) in new[]
        {
            (ReadingStatus.Reading, "在读"),
            (ReadingStatus.Want, "想读"),
            (ReadingStatus.Finished, "读过"),
            (ReadingStatus.Paused, "搁置"),
            (ReadingStatus.Dropped, "弃读"),
        })
        {
            var sCap = st;
            var lblCap = lbl;
            bool isCurrent = currentStatus == st;
            AddItem(
                text: lbl,
                icon: isCurrent ? "checkmark" : YYContextMenu.ReadingStatusIcon(st),
                onClick: () => onSelect(sCap, lblCap),
                isBold: isCurrent);
        }
        return this;
    }

    internal UIElement BuildVisualTree(string? subpageTitle, Action? onBack)
    {
        var p = Palette;
        var root = new StackPanel
        {
            MinWidth = MinWidth,
            MaxWidth = MaxWidth,
            Spacing = 0,
            Padding = new Thickness(0, (_header is not null || onBack is not null) ? 0 : 5, 0, 5),
            Background = ThemeHelper.Brush(p.Card),
            RequestedTheme = IsDark ? ElementTheme.Dark : ElementTheme.Light,
        };
        ThemeHelper.ApplyControlThemeResources(root.Resources, IsDark, Tint);

        var rowStyle = Application.Current.Resources.TryGetValue("YYMenuRowButtonStyle", out var styleObj) && styleObj is Style s
            ? s
            : null;
        var transparentBrush = new SolidColorBrush(Colors.Transparent);
        var keyboardHighlightBrush = ThemeHelper.Brush(IsDark
            ? Color.FromArgb(18, 255, 255, 255)
            : Color.FromArgb(14, 42, 43, 46));
        var dividerBrush = ThemeHelper.Brush(p.Line);
        var focusableRows = new List<Button>();

        UIElement MakeDivider() => new Border
        {
            Height = 1,
            Background = dividerBrush,
            Opacity = IsDark ? 0.85 : 0.72,
            Margin = new Thickness(12, 4, 12, 4),
            IsHitTestVisible = false,
        };

        void WireRowFocus(Button btn)
        {
            btn.GotFocus += (_, _) =>
            {
                if (btn.FocusState == FocusState.Keyboard)
                    btn.Background = keyboardHighlightBrush;
            };
            btn.LostFocus += (_, _) => btn.Background = transparentBrush;
            if (btn.IsEnabled) focusableRows.Add(btn);
        }

        if (onBack is not null)
        {
            var backGrid = new Grid { ColumnSpacing = 6 };
            backGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            backGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var backIcon = YYIcons.Make("chevron-left", 12, ThemeHelper.Brush(p.T2));
            backIcon.VerticalAlignment = VerticalAlignment.Center;
            backGrid.Children.Add(backIcon);

            var backTb = L10n.Skip(new TextBlock
            {
                Text = subpageTitle ?? L10n.T("返回"),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeHelper.Brush(p.T2),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            });
            Grid.SetColumn(backTb, 1);
            backGrid.Children.Add(backTb);

            var backBtn = new Button
            {
                Style = rowStyle,
                Background = transparentBrush,
                Margin = new Thickness(5, 5, 5, 1),
                Content = backGrid,
            };
            AutomationProperties.SetName(backBtn, subpageTitle ?? L10n.T("返回"));
            backBtn.Click += (_, _) => onBack();
            WireRowFocus(backBtn);
            root.Children.Add(backBtn);
            root.Children.Add(MakeDivider());
        }
        else if (_header is not null)
        {
            root.Children.Add(_header);
            root.Children.Add(MakeDivider());
        }

        // Normalize entries: skip leading, trailing, and duplicate separators.
        var normalized = new List<Entry>(_entries.Count);
        foreach (var entry in _entries)
        {
            if (entry is SeparatorEntry)
            {
                if (normalized.Count == 0 || normalized[^1] is SeparatorEntry)
                    continue;
            }
            normalized.Add(entry);
        }
        while (normalized.Count > 0 && normalized[^1] is SeparatorEntry)
            normalized.RemoveAt(normalized.Count - 1);

        foreach (var entry in normalized)
        {
            if (entry is SeparatorEntry)
            {
                root.Children.Add(MakeDivider());
                continue;
            }

            var item = (ItemEntry)entry;
            string displayText = item.RawText ? item.Text : L10n.T(item.Text);
            Color fgColor = !item.Enabled
                ? p.T3
                : (item.Danger ? p.Danger : p.T1);
            var fgBrush = ThemeHelper.Brush(fgColor);

            var rowGrid = new Grid { ColumnSpacing = 12 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var labelTb = new TextBlock
            {
                Text = displayText,
                FontSize = 12.5,
                FontWeight = item.IsBold ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = fgBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            };
            if (item.RawText) L10n.Skip(labelTb);
            Grid.SetColumn(labelTb, 0);
            rowGrid.Children.Add(labelTb);

            int nextCol = 1;
            if (!string.IsNullOrEmpty(item.Shortcut))
            {
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var scTb = L10n.Skip(new TextBlock
                {
                    Text = item.Shortcut,
                    FontSize = 10.5,
                    Foreground = ThemeHelper.Brush(p.T3),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                Grid.SetColumn(scTb, nextCol++);
                rowGrid.Children.Add(scTb);
            }

            if (item.SubMenuPopulator is not null)
            {
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var trail = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                };
                if (!string.IsNullOrEmpty(item.IconName))
                {
                    var subIc = YYIcons.Make(item.IconName, 13.5, fgBrush, item.IconFilled);
                    subIc.VerticalAlignment = VerticalAlignment.Center;
                    trail.Children.Add(subIc);
                }
                var chev = YYIcons.Make("chevron-right", 11.5, ThemeHelper.Brush(p.T3));
                chev.VerticalAlignment = VerticalAlignment.Center;
                trail.Children.Add(chev);
                Grid.SetColumn(trail, nextCol++);
                rowGrid.Children.Add(trail);
            }
            else if (item.CustomIcon is not null || !string.IsNullOrEmpty(item.IconName))
            {
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                UIElement iconEl = item.CustomIcon ?? YYIcons.Make(item.IconName!, 13.5, fgBrush, item.IconFilled);
                if (iconEl is FrameworkElement fe)
                {
                    fe.VerticalAlignment = VerticalAlignment.Center;
                    fe.HorizontalAlignment = HorizontalAlignment.Center;
                }
                var iconBox = new Grid
                {
                    Width = 16,
                    Height = 16,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                };
                iconBox.Children.Add(iconEl);
                Grid.SetColumn(iconBox, nextCol++);
                rowGrid.Children.Add(iconBox);
            }

            var btn = new Button
            {
                Style = rowStyle,
                Background = transparentBrush,
                Foreground = fgBrush,
                IsEnabled = item.Enabled,
                Margin = new Thickness(5, 0.5, 5, 0.5),
                Content = rowGrid,
            };
            AutomationProperties.SetName(btn, displayText);

            if (item.SubMenuPopulator is { } subPop)
            {
                string subTitle = displayText;
                btn.Click += (_, _) => _session.ShowSubPage(
                    subTitle,
                    IsDark,
                    Tint,
                    MinWidth,
                    subPop,
                    () => BuildVisualTree(subpageTitle: null, onBack: null));
            }
            else if (item.OnClick is { } clickAct)
            {
                bool afterClose = item.RunAfterClose;
                btn.Click += (_, _) => _session.InvokeItem(clickAct, afterClose);
            }

            WireRowFocus(btn);
            root.Children.Add(btn);
        }

        root.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape && _session.TryHandleBack())
            {
                e.Handled = true;
                return;
            }
            if (focusableRows.Count == 0) return;
            if (e.Key is VirtualKey.Down or VirtualKey.Up)
            {
                int cur = -1;
                for (int i = 0; i < focusableRows.Count; i++)
                {
                    if (focusableRows[i].FocusState != FocusState.Unfocused)
                    {
                        cur = i;
                        break;
                    }
                }
                int next = e.Key == VirtualKey.Down
                    ? (cur < 0 ? 0 : (cur + 1) % focusableRows.Count)
                    : (cur < 0 ? focusableRows.Count - 1 : (cur - 1 + focusableRows.Count) % focusableRows.Count);
                focusableRows[next].Focus(FocusState.Keyboard);
                e.Handled = true;
            }
        };

        UiTypography.ApplyTree(root);
        return root;
    }
}
